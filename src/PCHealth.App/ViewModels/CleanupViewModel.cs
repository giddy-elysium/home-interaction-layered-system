using System.IO;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core;
using PCHealth.Core.Activity;
using PCHealth.Core.Cleanup;
using PCHealth.Core.Formatting;
using PCHealth.Platform.Cleanup;

namespace PCHealth.App.ViewModels;

/// <summary>One cleanup category with its checkbox and measured size.</summary>
public sealed partial class CleanupCategoryViewModel(CleanupCategory category) : ObservableObject
{
    public CleanupCategory Category { get; } = category;
    public string Name => Category.Name;
    public string Description => Category.Description;
    public string? Warning => Category.Warning;
    public bool NeedsAdmin => Category.Scope == CleanupScope.Machine;

    [ObservableProperty] private bool _isSelected = category.DefaultSelected;
    [ObservableProperty] private string _sizeText = category.Scope == CleanupScope.Machine ? "Needs admin to measure" : "Not measured";
    [ObservableProperty] private string? _detailText;
    [ObservableProperty] private CleanupPreview? _preview;
    [ObservableProperty] private bool _hasItems;

    public ObservableCollection<string> TopItems { get; } = [];

    public void SetMeasuring()
    {
        SizeText = "Measuring…";
        DetailText = null;
    }

    public void SetPreview(CleanupPreview p)
    {
        Preview = p;
        SizeText = !p.SizeKnown ? "Size shown after cleaning" : p.IsEmpty ? "Nothing to clean" : ByteSize.Format(p.TotalBytes);
        var c = CultureInfo.CurrentCulture;
        string? count = p.ItemCount > 0 && Category.Kind == CleanupKind.Files
            ? string.Format(c, "{0:N0} files", p.ItemCount) + (p.ItemCount > p.Items.Count ? string.Format(c, " (largest {0:N0} listed below)", p.Items.Count) : "")
            : null;
        DetailText = count is null ? p.Note : p.Note is null ? count : count + ". " + p.Note;
        TopItems.Clear();
        foreach (var i in p.Items.Take(50)) TopItems.Add($"{ByteSize.Format(i.Bytes),10}   {i.Path}");
        HasItems = TopItems.Count > 0;
    }

    public void SetFailed(string message) => SetUnmeasured("Couldn't measure", message);

    public void SetUnmeasured(string sizeText, string? message)
    {
        Preview = null;
        SizeText = sizeText;
        DetailText = message;
        TopItems.Clear();
        HasItems = false;
    }
}

/// <summary>
/// Cleanup tab: every category is measured and listed before anything is removed, and only the
/// files the preview listed are removed. User-folder categories run in the app; system folders
/// run in the elevated helper.
/// </summary>
public sealed partial class CleanupViewModel : ObservableObject
{
    private readonly CleanupEngine _userEngine;
    private readonly ActionService _actions;
    private readonly MonitorService _monitor;
    private readonly Func<string, string, bool> _confirm;
    private int _machineSession = -1;
    private CancellationTokenSource? _cts;

    public CleanupViewModel(ActionService actions, MonitorService monitor, Func<string, string, bool> confirm)
    {
        _actions = actions;
        _monitor = monitor;
        _confirm = confirm;
        var paths = KnownPaths.Current;
        _userEngine = new CleanupEngine(paths, PathGuard.Default(paths), CleanupScope.User);

        foreach (var c in CleanupCatalog.All(paths).Where(c => IsRelevant(c, paths)))
            (c.Scope == CleanupScope.User ? UserCategories : SystemCategories).Add(new CleanupCategoryViewModel(c));
        foreach (var c in UserCategories.Concat(SystemCategories)) c.PropertyChanged += (_, _) => UpdateTotals();
    }

    public ObservableCollection<CleanupCategoryViewModel> UserCategories { get; } = [];
    public ObservableCollection<CleanupCategoryViewModel> SystemCategories { get; } = [];

    [ObservableProperty] private string _selectedTotalText = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _statusDetail;
    [ObservableProperty] private string _statusKind = "Unknown";

    private IEnumerable<CleanupCategoryViewModel> All => UserCategories.Concat(SystemCategories);

    /// <summary>Hide categories for browsers that aren't installed and for a Windows.old that doesn't exist.</summary>
    private static bool IsRelevant(CleanupCategory c, KnownPaths p)
    {
        if (CleanupCatalog.BrowserProfileRoot(c.Id, p) is { } root) return Directory.Exists(root);
        if (c.Id == CleanupCatalog.WindowsOld) return Directory.Exists(Path.Combine(p.SystemDrive, "Windows.old"));
        return true;
    }

    private bool _measuredOnce;

    public async Task ActivateAsync()
    {
        if (_measuredOnce) return;
        _measuredOnce = true;
        await MeasureAsync();
    }

    [RelayCommand]
    private async Task MeasureAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            foreach (var c in UserCategories)
            {
                c.SetMeasuring();
                try { c.SetPreview(await _userEngine.PreviewAsync(c.Category.Id)); }
                catch (Exception ex) { c.SetFailed(ex.Message); }
            }
        }
        finally
        {
            Busy = false;
            UpdateTotals();
        }
    }

    [RelayCommand]
    private async Task MeasureSystemAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            foreach (var c in SystemCategories) c.SetMeasuring();
            StatusKind = "Unknown";
            StatusMessage = "Measuring system folders…";
            StatusDetail = null;
            var run = await _actions.RunAsync(
                new HelperRequest(HelperProtocol.PreviewSystemCleanup, Categories: SystemCategories.Select(c => c.Category.Id).ToList()),
                "Windows' own temp folder, crash dumps and update caches belong to the system, so only an administrator program can measure and clean them.",
                ActivityAreas.Cleanup, "Measured system folders", log: false,
                progress: new Progress<string>(t => StatusDetail = t));

            if (run.Ok && run.Result?.Previews is { } previews)
            {
                _machineSession = _actions.SessionNumber;
                foreach (var c in SystemCategories)
                {
                    var p = previews.FirstOrDefault(x => x.CategoryId == c.Category.Id);
                    if (p is null) c.SetFailed("Not measured.");
                    else c.SetPreview(p);
                }
                (StatusKind, StatusMessage, StatusDetail) = ("Ok", "System folders measured.", "Nothing has been removed. Tick what you want and choose Clean selected.");
            }
            else
            {
                foreach (var c in SystemCategories) c.SetFailed(run.Outcome == ElevatedOutcome.Declined ? "Not measured (permission wasn't given)." : "Couldn't measure.");
                (StatusKind, StatusMessage, StatusDetail) = run.Outcome == ElevatedOutcome.Declined
                    ? ("Warning", "System folders weren't measured.", "Permission wasn't given. Your own folders can still be cleaned.")
                    : ("Critical", "Couldn't measure system folders.", run.Message ?? run.Result?.Error);
            }
        }
        finally
        {
            Busy = false;
            UpdateTotals();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task CleanSelectedAsync()
    {
        if (Busy) return;
        var selected = All.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            (StatusKind, StatusMessage, StatusDetail) = ("Info", "Nothing is ticked.", "Tick the categories you want to clean.");
            return;
        }
        var unmeasured = selected.Where(c => c.Preview is null).ToList();
        if (unmeasured.Count > 0)
        {
            (StatusKind, StatusMessage, StatusDetail) = ("Warning", "Some ticked items haven't been measured yet.",
                "PC Health always shows what it will remove first. Measure them (or untick them): " + string.Join(", ", unmeasured.Select(c => c.Name)) + ".");
            return;
        }
        var work = selected.Where(c => c.Preview is { } p && (!p.IsEmpty || !p.SizeKnown)).ToList();
        if (work.Count == 0)
        {
            (StatusKind, StatusMessage, StatusDetail) = ("Ok", "Nothing to clean in the ticked items.", null);
            return;
        }

        if (!_confirm("Clean selected items?", ConfirmText(work))) return;

        Busy = true;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        long freed = 0;
        var problems = new List<string>();
        try
        {
            StatusKind = "Unknown";
            foreach (var c in work.Where(c => !c.NeedsAdmin))
            {
                if (cts.IsCancellationRequested) break;
                StatusMessage = $"Cleaning {c.Name}…";
                StatusDetail = null;
                CleanupOutcome o;
                try { o = await _userEngine.ApplyAsync(c.Category.Id, null, cts.Token); }
                catch (OperationCanceledException) { o = new CleanupOutcome(c.Category.Id, false, 0, 0, 0, "Cancelled."); }
                freed += o.BytesFreed;
                if (!o.Ok && o.Message is not null) problems.Add($"{c.Name}: {o.Message}");
                await _actions.LogAsync(new ActivityEntry(DateTimeOffset.Now, ActivityAreas.Cleanup, "Cleaned " + c.Name,
                    cts.IsCancellationRequested ? ActivityResult.Cancelled : o.Ok ? (o.Skipped > 0 ? ActivityResult.PartlyDone : ActivityResult.Succeeded) : ActivityResult.Failed,
                    BytesFreed: o.BytesFreed,
                    Details: $"{o.Deleted:N0} removed, {o.Skipped:N0} skipped" + (o.Message is null ? "" : " · " + o.Message)));
            }

            var system = work.Where(c => c.NeedsAdmin).ToList();
            if (system.Count > 0 && !cts.IsCancellationRequested)
            {
                if (!_actions.HasLiveSession || _actions.SessionNumber != _machineSession)
                {
                    problems.Add("System items: the admin helper closed after measuring (it closes after 10 idle minutes). Measure system folders again to see exactly what will be removed, then clean.");
                    foreach (var c in system) c.SetUnmeasured("Measure again", "Nothing was removed from here.");
                }
                else
                {
                    StatusMessage = "Cleaning system items…";
                    bool needsRp = system.Any(c => c.Category.NeedsRestorePoint);
                    var run = await _actions.RunAsync(
                        new HelperRequest(HelperProtocol.ApplySystemCleanup, Categories: system.Select(c => c.Category.Id).ToList(), RestorePointFirst: needsRp),
                        "Cleaning system folders needs administrator permission.",
                        ActivityAreas.Cleanup, "Cleaned system items: " + string.Join(", ", system.Select(c => c.Name)),
                        progress: new Progress<string>(t => StatusDetail = t), cancellationToken: cts.Token);
                    freed += run.Result?.BytesFreed ?? 0;
                    if (run.Result?.Cleanup is { } outcomes)
                        problems.AddRange(outcomes.Where(o => !o.Ok || o.Skipped > 0).Select(o => $"{NameOf(o.CategoryId)}: {o.Message ?? "some files were skipped."}"));
                    else if (!run.Ok)
                        problems.Add("System items: " + (run.Message ?? run.Result?.Error ?? "not cleaned."));
                    foreach (var c in system) c.SetUnmeasured(c.IsSelected ? "Cleaned" : "Measure again", "Measure system folders again to see what's left.");
                }
            }

            StatusKind = cts.IsCancellationRequested ? "Warning" : problems.Count == 0 ? "Ok" : "Warning";
            StatusMessage = (cts.IsCancellationRequested ? "Stopped. " : "Done. ") + $"Freed {ByteSize.Format(freed)}.";
            StatusDetail = problems.Count == 0 ? "Every action is listed in Activity." : string.Join("\n", problems);
        }
        finally
        {
            _cts = null;
            Busy = false;
        }
        await MeasureAsync();
        await _monitor.RefreshAsync();
    }

    private string NameOf(string id) => All.FirstOrDefault(c => c.Category.Id == id)?.Name ?? id;

    private static string ConfirmText(IReadOnlyList<CleanupCategoryViewModel> work)
    {
        var sb = new StringBuilder("PC Health will permanently remove (not to the Recycle Bin):\n\n");
        foreach (var c in work)
        {
            var p = c.Preview!;
            sb.Append("• ").Append(c.Name).Append(" — ")
              .Append(p.SizeKnown ? ByteSize.Format(p.TotalBytes) : "size measured while it runs");
            if (c.Category.Kind == CleanupKind.Files) sb.Append($" ({p.ItemCount:N0} files)");
            sb.Append('\n');
        }
        long total = work.Where(c => c.Preview!.SizeKnown).Sum(c => c.Preview!.TotalBytes);
        sb.Append($"\nAbout {ByteSize.Format(total)} in total.\n");
        foreach (var c in work.Where(c => c.Warning is not null))
            sb.Append($"\n⚠ {c.Name}: {c.Warning}");
        if (work.Any(c => c.Category.NeedsRestorePoint))
            sb.Append("\n\nA System Restore point will be created first.");
        if (work.Any(c => c.NeedsAdmin))
            sb.Append("\n\nSystem items are cleaned by PC Health's administrator helper.");
        sb.Append("\n\nFiles that are in use are skipped. Your documents, pictures, downloads and other personal files are never touched.\n\nContinue?");
        return sb.ToString();
    }

    private void UpdateTotals()
    {
        var sel = All.Where(c => c.IsSelected).ToList();
        long known = sel.Where(c => c.Preview is { SizeKnown: true }).Sum(c => c.Preview!.TotalBytes);
        int unknown = sel.Count(c => c.Preview is { SizeKnown: false });
        int notMeasured = sel.Count(c => c.Preview is null);
        SelectedTotalText = $"Selected: {ByteSize.Format(known)}"
            + (unknown > 0 ? $" + {unknown} measured while cleaning" : "")
            + (notMeasured > 0 ? $" · {notMeasured} not measured yet" : "");
    }
}
