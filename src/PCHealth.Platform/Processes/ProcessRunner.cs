using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PCHealth.Platform.Processes;

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut);

/// <summary>
/// Runs Windows tools by absolute System32 path (never via PATH, so a look-alike
/// "defrag.exe" elsewhere can't be picked up), with output captured and a timeout.
/// </summary>
public static class ProcessRunner
{
    static ProcessRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    /// <summary>Console tools (defrag, chkdsk, DISM) write in the console's OEM code page.</summary>
    private static Encoding ConsoleEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    public static Task<ProcessResult> RunAsync(string exePath, IEnumerable<string> args,
        TimeSpan timeout, CancellationToken cancellationToken = default) =>
        RunAsync(exePath, args, timeout, onLine: null, cancellationToken);

    /// <param name="onLine">Called for each output line, including progress lines that end in a bare carriage return.</param>
    public static async Task<ProcessResult> RunAsync(string exePath, IEnumerable<string> args,
        TimeSpan timeout, Action<string>? onLine, CancellationToken cancellationToken = default)
    {
        var encoding = ConsoleEncoding();
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Couldn't start {exePath}.");
        p.StandardInput.Close(); // never let a tool sit waiting for a Y/N answer

        var output = new StringBuilder();
        var stdout = PumpAsync(p.StandardOutput, output, onLine);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);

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
            return new ProcessResult(-1, output.ToString(), "", TimedOut: true);
        }
        await stdout;
        return new ProcessResult(p.ExitCode, output.ToString(), await stderr, TimedOut: false);
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder all, Action<string>? onLine)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                char ch = buffer[i];
                if (ch is '\r' or '\n')
                {
                    if (line.Length > 0)
                    {
                        string text = line.ToString();
                        onLine?.Invoke(text);
                        if (ch == '\n') all.AppendLine(text);
                        else all.Append(text).Append('\r');
                        line.Clear();
                    }
                }
                else
                {
                    line.Append(ch);
                }
            }
        }
        if (line.Length > 0)
        {
            onLine?.Invoke(line.ToString());
            all.AppendLine(line.ToString());
        }
    }

    /// <summary>Keeps only the final state of each "\r"-overwritten progress line, like a console would show it.</summary>
    public static string Tidy(string output) =>
        string.Join(Environment.NewLine, output.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l)
            .Where(l => l.Trim().Length > 0));
}
