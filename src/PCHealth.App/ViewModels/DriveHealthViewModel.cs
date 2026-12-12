using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.App.ViewModels;

/// <summary>Drive health screen: SMART data per disk, trends, maintenance checks, placement advice.</summary>
public sealed partial class DriveHealthViewModel : ObservableObject
{
    public const string SamsungToolsUrl = "https://semiconductor.samsung.com/consumer-storage/support/tools/";
    public const string WindowsDownloadUrl = "https://www.microsoft.com/software-download/windows11";

    private readonly MonitorService _monitor;
    private readonly Func<string, string, bool> _confirm;

    /// <param name="confirm">Shows a Yes/No question (title, message) and returns true for Yes.</param>
    public DriveHealthViewModel(MonitorService monitor, Func<string, string, bool> confirm)
    {
        _monitor = monitor;
        _confirm = confirm;
        _monitor.Updated += (_, _) => Apply();
    }

    public ObservableCollection<DiskCardViewModel> Disks { get; } = [];
    public ObservableCollection<string> PlacementSteps { get; } = [];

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
        bool ok = _confirm("Read full SMART data?",
            "Windows only lets administrator programs read a drive's detailed health counters " +
            "(reallocated sectors, error counts, and temperature on some drives).\n\n" +
            "PC Health will start its small helper program, PCHealth.Helper.exe. Windows will ask for permission. " +
            "The helper only READS health data, sends it back to PC Health, and closes. It changes nothing on your PC.\n\n" +
            "Continue?");
        if (!ok) return;

        StatusKind = "Unknown";
        StatusMessage = "Waiting for Windows permission…";
        var result = await _monitor.ReadFullHealthAsync();
        (StatusKind, StatusMessage) = result.Outcome switch
        {
            ElevatedOutcome.Success => ("Ok", $"Full SMART data read for {result.Snapshots.Count} drives and saved to history."),
            ElevatedOutcome.Declined => ("Warning", "Permission wasn't given, so only the basic data is shown. Nothing was changed."),
            _ => ("Critical", "Couldn't read full SMART data: " + (result.Message ?? "unknown error") + ". Nothing was changed."),
        };
    }

    [RelayCommand]
    private Task RefreshAsync() => _monitor.RefreshAsync();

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
