using PCHealth.Core;
using PCHealth.Core.Activity;

namespace PCHealth.App.Services;

/// <summary>What happened to one admin request.</summary>
public sealed record ActionRun(ElevatedOutcome Outcome, HelperResult? Result, string? Message)
{
    public bool Ok => Outcome == ElevatedOutcome.Success && Result?.Ok == true;
}

/// <summary>
/// Runs admin actions through the elevated helper and writes every action, including ones the
/// user declined or cancelled, to the Activity history.
/// Before the first UAC prompt of a session it explains why permission is needed; the helper then
/// stays open (up to 10 idle minutes) so a batch of steps asks only once.
/// </summary>
public sealed class ActionService : IAsyncDisposable
{
    private readonly IElevatedSessionFactory _factory;
    private readonly IActivityLog _log;
    private readonly Func<string, string, bool> _confirm;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private IElevatedSession? _session;

    public ActionService(IElevatedSessionFactory factory, IActivityLog log, Func<string, string, bool> confirm)
    {
        _factory = factory;
        _log = log;
        _confirm = confirm;
    }

    /// <summary>Counts helper sessions. Machine cleanup previews belong to one session.</summary>
    public int SessionNumber { get; private set; }

    public bool HasLiveSession => _session?.IsAlive == true;

    public IActivityLog Log => _log;

    /// <summary>Raised after anything is written to the Activity history.</summary>
    public event EventHandler? Logged;

    public async Task LogAsync(ActivityEntry entry)
    {
        try
        {
            await _log.AddAsync(entry);
        }
        catch (Exception)
        {
            // The history is important but must never stop an action from reporting its result.
        }
        Logged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Runs <paramref name="request"/> elevated. <paramref name="why"/> is shown before a UAC prompt.
    /// The result is logged under <paramref name="area"/>/<paramref name="action"/> unless <paramref name="log"/> is false
    /// (read-only steps such as previews).
    /// </summary>
    public async Task<ActionRun> RunAsync(HelperRequest request, string why, string area, string action, string? target = null,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default, bool log = true,
        Func<HelperResult, string?>? describe = null)
    {
        var (outcome, session, message) = await EnsureSessionAsync(why, cancellationToken);
        if (session is null)
        {
            if (log)
                await LogAsync(new ActivityEntry(DateTimeOffset.Now, area, action,
                    outcome == ElevatedOutcome.Declined ? ActivityResult.Cancelled : ActivityResult.Failed, target,
                    Details: message, Elevated: true));
            return new ActionRun(outcome, null, message);
        }

        var result = await session.RunAsync(request, progress, cancellationToken);

        // A restore point couldn't be made: ask before going ahead without one.
        if (!result.Ok && result.RestorePoint?.Status == RestorePointStatus.Failed && !request.AllowWithoutRestorePoint
            && !cancellationToken.IsCancellationRequested)
        {
            bool goAhead = _confirm("No restore point",
                $"Windows couldn't create a restore point:\n\n{result.RestorePoint.Message}\n\n" +
                "Without one, you can't roll this change back with System Restore. Nothing has been changed yet.\n\n" +
                "Go ahead anyway?");
            if (goAhead)
                result = await session.RunAsync(request with { AllowWithoutRestorePoint = true }, progress, cancellationToken);
        }

        if (result.RestorePoint is { } rp && log)
        {
            await LogAsync(new ActivityEntry(DateTimeOffset.Now, ActivityAreas.RestorePoint,
                rp.Status == RestorePointStatus.Created ? "Created a restore point" : "Restore point check",
                rp.Status == RestorePointStatus.Failed ? ActivityResult.Failed : ActivityResult.Succeeded,
                Details: rp.Message, Elevated: true));
        }

        if (log)
        {
            var activityResult = cancellationToken.IsCancellationRequested ? ActivityResult.Cancelled
                : result.Ok ? ActivityResult.Succeeded
                : result.Cleanup?.Any(c => c.Ok) == true ? ActivityResult.PartlyDone
                : ActivityResult.Failed;
            await LogAsync(new ActivityEntry(DateTimeOffset.Now, area, action, activityResult, target,
                result.BytesFreed, Join(describe?.Invoke(result), Details(result)), Elevated: true));
        }
        return new ActionRun(ElevatedOutcome.Success, result, result.Error);
    }

    private static string? Join(string? a, string? b) => a is null ? b : b is null ? a : a + " · " + b;

    private static string? Details(HelperResult r)
    {
        var parts = new List<string>();
        if (r.Error is { Length: > 0 } e) parts.Add(e);
        if (r.Tool is { } t) parts.Add($"{t.CommandLine} (exit code {t.ExitCode})");
        if (r.Cleanup is { } c)
            parts.AddRange(c.Where(o => o.Message is not null).Select(o => $"{o.CategoryId}: {o.Message}"));
        if (r.RestartNeeded) parts.Add("Takes effect after a restart.");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private async Task<(ElevatedOutcome, IElevatedSession?, string?)> EnsureSessionAsync(string why, CancellationToken ct)
    {
        await _startGate.WaitAsync(ct);
        try
        {
            if (_session is { IsAlive: true } live) return (ElevatedOutcome.Success, live, null);
            if (_session is not null)
            {
                await _session.DisposeAsync();
                _session = null;
            }

            bool ok = _confirm("Administrator permission needed",
                why + "\n\n" +
                "PC Health itself never runs as administrator. It starts its small helper program, PCHealth.Helper.exe, " +
                "and Windows will ask you for permission. The helper only does what PC Health asks, one listed task at a time, " +
                "and closes after 10 minutes of not being used.\n\nContinue?");
            if (!ok) return (ElevatedOutcome.Declined, null, "You chose not to continue. Nothing was changed.");

            var start = await _factory.StartAsync(ct);
            if (start.Session is null) return (start.Outcome, null, start.Message);
            _session = start.Session;
            SessionNumber++;
            return (ElevatedOutcome.Success, _session, null);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        _session = null;
    }
}
