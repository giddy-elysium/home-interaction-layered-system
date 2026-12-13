using PCHealth.Core;
using PCHealth.Core.Models;
using PCHealth.Platform.Processes;
using PCHealth.Platform.Storage;

namespace PCHealth.Platform.Actions;

/// <summary>
/// Runs Windows' own drive tools (admin). Each re-checks the drive itself: retrim only on SSDs,
/// defragment only on hard drives, never on removable or network drives.
/// </summary>
public static class MaintenanceTools
{
    public static async Task<HelperResult> RunAsync(HelperRequest req, Action<string> progress, CancellationToken ct)
    {
        if (!HelperProtocol.IsValidVolume(req.Volume))
            return new HelperResult(false, "No valid drive letter was given.");
        char v = req.Volume!.Value;

        var volume = (await new WmiDriveDetector().DetectAsync(ct)).FirstOrDefault(x => x.DriveLetter == v);
        if (volume is null || new DriveInfo($"{v}:\\") is not { DriveType: DriveType.Fixed, IsReady: true })
            return new HelperResult(false, $"{v}: isn't a local fixed drive.");
        var kind = volume.Disk?.MediaKind ?? MediaKind.Unknown;

        (string exe, string[] args, TimeSpan timeout)? run = req.Command switch
        {
            HelperProtocol.Retrim when kind.IsSsd() => ("defrag.exe", [$"{v}:", "/L", "/U"], TimeSpan.FromMinutes(30)),
            HelperProtocol.AnalyzeFragmentation when kind == MediaKind.Hdd => ("defrag.exe", [$"{v}:", "/A", "/U"], TimeSpan.FromMinutes(30)),
            HelperProtocol.OptimizeHdd when kind == MediaKind.Hdd => ("defrag.exe", [$"{v}:", "/O", "/U"], TimeSpan.FromHours(12)),
            HelperProtocol.ChkdskScan => ("chkdsk.exe", [$"{v}:", "/scan"], TimeSpan.FromHours(4)),
            HelperProtocol.ScheduleBootCheck => ("fsutil.exe", ["dirty", "set", $"{v}:"], TimeSpan.FromMinutes(1)),
            _ => null,
        };
        if (run is null)
        {
            return new HelperResult(false, req.Command switch
            {
                HelperProtocol.Retrim => $"{v}: isn't an SSD, so it isn't retrimmed.",
                HelperProtocol.AnalyzeFragmentation or HelperProtocol.OptimizeHdd => $"{v}: isn't a hard drive. SSDs are never defragmented.",
                _ => "That isn't a drive maintenance command.",
            });
        }

        var (exe, args, timeout) = run.Value;
        string commandLine = $"{exe} {string.Join(' ', args)}";
        progress($"Running {commandLine}…");
        var r = await ProcessRunner.RunAsync(ProcessRunner.System32(exe), args, timeout, line =>
        {
            string t = line.Trim();
            if (t.Length > 0 && (t.Contains('%') || t.StartsWith("Stage", StringComparison.OrdinalIgnoreCase)))
                progress(t);
        }, ct);

        var output = ProcessRunner.Tidy(r.Output + (r.Error.Length > 0 ? Environment.NewLine + r.Error : ""));
        return new HelperResult(!r.TimedOut, r.TimedOut ? "The tool took too long and was stopped." : null,
            Tool: new ToolRun(commandLine, r.ExitCode, output),
            RestartNeeded: req.Command == HelperProtocol.ScheduleBootCheck && r.ExitCode == 0);
    }
}
