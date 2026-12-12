using System.Diagnostics;
using System.Text;

namespace PCHealth.Platform.Processes;

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut);

/// <summary>
/// Runs Windows tools by absolute System32 path (never via PATH, so a look-alike
/// "fsutil.exe" elsewhere can't be picked up), with output captured and a timeout.
/// </summary>
public static class ProcessRunner
{
    public static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public static async Task<ProcessResult> RunAsync(string exePath, IEnumerable<string> args,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Couldn't start {exePath}.");
        var stdout = p.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = p.StandardError.ReadToEndAsync(cancellationToken);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessResult(-1, "", "", TimedOut: true);
        }
        return new ProcessResult(p.ExitCode, await stdout, await stderr, TimedOut: false);
    }
}
