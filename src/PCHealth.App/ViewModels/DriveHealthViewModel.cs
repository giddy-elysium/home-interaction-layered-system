using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core;
using PCHealth.Core.Activity;
using PCHealth.Core.Parsing;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.App.ViewModels;

/// <summary>Drive health screen: SMART data per disk, trends, maintenance checks, placement advice.</summary>
public sealed partial class DriveHealthViewModel : ObservableObject
{
    public const string SamsungToolsUrl = "https://semiconductor.samsung.com/consumer-storage/support/tools/";
    public const string WindowsDownloadUrl = "https://www.microsoft.com/software-download/windows11";

    private readonly MonitorService _monitor;
    private readonly ActionService _actions;
    private readonly Func<string, string, bool> _confirm;
    private CancellationTokenSource? _maintenanceCts;

    /// <param name="confirm">Shows a Yes/No question (title, message) and returns true for Yes.</param>
    public DriveHealthViewModel(MonitorService monitor, ActionService actions, Func<string, string, bool> confirm)
    {
        _monitor = monitor;
        _actions = actions;
        _confirm = confirm;
        _monitor.Updated += (_, _) => Apply();
    }

    public ObservableCollection<DiskCardViewModel> Disks { get; } = [];
    public ObservableCollection<string> PlacementSteps { get; } = [];
    public ObservableCollection<MaintenanceVolumeViewModel> MaintenanceVolumes { get; } = [];

    [ObservableProperty] private string? _maintenanceMessage;
    [ObservableProperty] private string? _maintenanceDetail;
    [ObservableProperty] private string _maintenanceKind = "Unknown";
    [ObservableProperty] private bool _maintenanceRunning;

    [ObservableProperty] private string _lastFullReadText = "";
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _statusKind = "Ok";

    [ObservableProperty] private string _trimText = "Checking…";
    [ObservableProperty] private string _trimKind = "Unknown";
    [ObservableProperty] private string _scheduleText = "Checking…";
    [ObservableProperty] private string _scheduleKind = "Unknown";

    [ObservableProperty] private bool _hasPlacement;
    [ObservableProperty] private string _placementTitle = "";
    [ObservableProperty] private string _placementExplanation = "";
    [ObservableProperty] private bool _placementIsSamsung;
    [ObservableProperty] private string _noPlacementText = "";

    [RelayCommand]
    private async Task ReadFullAsync()
    {
        StatusKind = "Unknown";
        StatusMessage = "Reading full SMART data…";
        var run = await _actions.RunAsync(new HelperRequest(HelperProtocol.ReadHealth),
            "Windows only lets administrator programs read a drive's detailed health counters " +
            "(reallocated sectors, error counts, and temperature on some drives). Reading them changes nothing on your PC.",
            ActivityAreas.DriveHealth, "Read full SMART data",
            describe: r => r.Snapshots is { } s ? $"Read {s.Count} drives." : null);

        if (run.Ok && run.Result?.Snapshots is { } snapshots)
        {
            await _monitor.RecordFullHealthAsync(snapshots);
            (StatusKind, StatusMessage) = ("Ok", $"Full SMART data read for {snapshots.Count} drives and saved to history.");
        }
        else
        {
            (StatusKind, StatusMessage) = run.Outcome switch
            {
                ElevatedOutcome.Declined => ("Warning", "Permission wasn't given, so only the basic data is shown. Nothing was changed."),
                _ => ("Critical", "Couldn't read full SMART data: " + (run.Message ?? "unknown error") + " Nothing was changed."),
            };
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => _monitor.RefreshAsync();

    [RelayCommand]
    private void CancelMaintenance() => _maintenanceCts?.Cancel();

    /// <summary>Runs one drive tool after explaining it. Called by the per-drive buttons.</summary>
    internal async Task RunMaintenanceAsync(VolumeInfo v, string command)
    {
        if (MaintenanceRunning)
        {
            MaintenanceMessage = "Another maintenance task is still running. Wait for it to finish or cancel it first.";
            return;
        }
        char d = v.DriveLetter;
        bool hdd = v.Disk?.MediaKind == MediaKind.Hdd;
        string size = ByteSize.Format(v.CapacityBytes);
        var (action, question) = command switch
        {
            HelperProtocol.Retrim => ($"Retrim {d}:",
                $"Retrim tells the SSD behind {d}: which blocks no longer hold data, so it can keep writes fast. " +
                "It's the same thing Windows' weekly Optimize Drives does for SSDs. Safe, and usually takes under a minute."),
            HelperProtocol.AnalyzeFragmentation => ($"Analyze {d}:",
                $"Measures how fragmented the hard drive {d}: is. It only reads, and takes a few minutes."),
            HelperProtocol.OptimizeHdd => ($"Optimize {d}:",
                $"Defragments the hard drive {d}: ({size}) so files sit in one piece and load faster. " +
                "It's safe, you can keep using the PC, and you can cancel at any time — but on a large, full drive it can take several hours."),
            HelperProtocol.ChkdskScan => ($"Check {d}: for errors",
                $"Runs \"chkdsk {d}: /scan\": Windows checks {d}:'s file system for errors while you keep working. " +
                "It only reports problems; it doesn't change anything. Takes a few minutes" + (hdd ? " (longer on a big hard drive)." : ".")),
            HelperProtocol.ScheduleBootCheck => ($"Repair {d}: at next restart",
                $"Marks {d}: so Windows checks and repairs its file system during the next restart. " +
                "Nothing happens until you restart, and that restart will take longer than usual" + (hdd ? " — possibly over an hour on a large hard drive" : "") + ". " +
                "Only worth doing if \"Check for errors\" found problems. Your files aren't touched, only file-system records."),
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };
        if (!_confirm(action + "?", question + "\n\nContinue?")) return;

        using var cts = new CancellationTokenSource();
        _maintenanceCts = cts;
        MaintenanceRunning = true;
        MaintenanceKind = "Unknown";
        MaintenanceMessage = action + "…";
        MaintenanceDetail = null;
        try
        {
            var progress = new Progress<string>(t => MaintenanceDetail = t);
            ToolSummary? summary = null;
            var run = await _actions.RunAsync(new HelperRequest(command, Volume: d),
                $"{action} uses Windows' own drive tools, which need administrator permission.",
                ActivityAreas.DriveMaintenance, action, $"{d}:", progress, cts.Token,
                describe: r => (summary = Summarize(command, d, r))?.Headline);

            if (cts.IsCancellationRequested)
                (MaintenanceKind, MaintenanceMessage, MaintenanceDetail) = ("Warning", action + " was cancelled.", "Windows' tool was stopped; anything it already did is kept and is safe.");
            else if (summary is not null)
                (MaintenanceKind, MaintenanceMessage, MaintenanceDetail) = (summary.Severity.ToString(), summary.Headline, summary.Explanation);
            else
                (MaintenanceKind, MaintenanceMessage, MaintenanceDetail) = run.Outcome == ElevatedOutcome.Declined
                    ? ("Warning", "Not run: permission wasn't given.", "Nothing was changed.")
                    : ("Critical", action + " didn't run.", run.Message ?? run.Result?.Error ?? "Unknown error.");
        }
        finally
        {
            MaintenanceRunning = false;
            _maintenanceCts = null;
        }
        if (command == HelperProtocol.Retrim) await _monitor.RefreshAsync();
    }

    private static ToolSummary? Summarize(string command, char d, HelperResult r)
    {
        if (r.Tool is not { } t) return null;
        return command switch
        {
            HelperProtocol.Retrim => ToolOutput.Retrim(d, t.ExitCode, t.Output),
            HelperProtocol.AnalyzeFragmentation => ToolOutput.FragmentationAnalysis(d, t.ExitCode, t.Output),
            HelperProtocol.OptimizeHdd => ToolOutput.Optimize(d, t.ExitCode, t.Output),
            HelperProtocol.ChkdskScan => ToolOutput.ChkdskScan(d, t.ExitCode, t.Output),
            HelperProtocol.ScheduleBootCheck => ToolOutput.ScheduleBootCheck(d, t.ExitCode, t.Output),
            _ => null,
        };
    }

    [RelayCommand]
    private void OpenLink(string url)
    {
        // Only the two links this screen shows, opened in the user's browser. PC Health itself makes no network calls.
        if (url is SamsungToolsUrl or WindowsDownloadUrl)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void Apply()
    {
        if (_monitor.State is not { } state) return;
        var c = CultureInfo.CurrentCulture;

        Disks.Clear();
        foreach (var d in state.Disks.OrderByDescending(d => d.HoldsWindows).ThenBy(d => d.Disk.DiskNumber))
            Disks.Add(new DiskCardViewModel(d, state.Maintenance, _monitor.Settings));

        MaintenanceVolumes.Clear();
        foreach (var v in state.Volumes.Where(v => v.Disk is not null && v.Disk.MediaKind != MediaKind.Usb).OrderBy(v => v.DriveLetter))
            MaintenanceVolumes.Add(new MaintenanceVolumeViewModel(this, v));

        var lastFull = state.Disks.Select(d => d.LastFullReadAt).Where(t => t is not null).Max();
        LastFullReadText = lastFull is null
            ? "Full SMART data hasn't been read yet."
            : "Last full read: " + lastFull.Value.LocalDateTime.ToString("g", c);

        var m = state.Maintenance;
        (TrimText, TrimKind) = m?.TrimEnabledNtfs switch
        {
            true => ("On. Windows tells your SSDs which blocks are free, keeping them fast.", "Ok"),
            false => ("Off. SSDs will slowly lose speed. Turn on with: fsutil behavior set DisableDeleteNotify 0 (admin).", "Warning"),
            _ => ("Couldn't check.", "Unknown"),
        };
        (ScheduleText, ScheduleKind) = m?.OptimizeSchedule switch
        {
            null => ("Couldn't check.", "Unknown"),
            { Exists: false } or { Enabled: false } =>
                ("Off. Turn on in Start → \"Defragment and Optimize Drives\" → Change settings.", "Warning"),
            var s => ("On. Windows retrims SSDs and defragments hard drives during idle maintenance" +
                      (s.LastRun is { } lr ? $"; last ran {lr.LocalDateTime.ToString("d", c)}." : "."), "Ok"),
        };

        var p = state.Placement;
        HasPlacement = p is not null;
        PlacementSteps.Clear();
        if (p is not null)
        {
            PlacementTitle = p.Title;
            PlacementExplanation = p.Explanation;
            PlacementIsSamsung = p.TargetDisk.FriendlyName.Contains("Samsung", StringComparison.OrdinalIgnoreCase);
            int i = 1;
            foreach (var step in p.Steps) PlacementSteps.Add($"{i++}. {step}");
        }
        else
        {
            var boot = state.Volumes.FirstOrDefault(v => v.IsBoot);
            NoPlacementText = boot?.Disk is { } bd
                ? $"Windows is on your {bd.MediaKind.DisplayName()} ({bd.FriendlyName}, {ByteSize.Format(bd.SizeBytes)}). No faster or roomier drive is installed, so it's in the right place."
                : "Couldn't identify the drive Windows is on.";
        }
    }
}
