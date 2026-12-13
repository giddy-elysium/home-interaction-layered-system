using CommunityToolkit.Mvvm.Input;
using PCHealth.Core;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.App.ViewModels;

/// <summary>One drive row in "Run a maintenance task now". Only the right tools for the drive type are shown.</summary>
public sealed partial class MaintenanceVolumeViewModel(DriveHealthViewModel owner, VolumeInfo volume)
{
    public string Letter => $"{volume.DriveLetter}:";
    public string Description =>
        $"{volume.Disk?.FriendlyName} · {volume.Disk?.MediaKind.DisplayName()} · {ByteSize.Format(volume.CapacityBytes)}"
        + (volume.IsBoot ? " · Windows" : "");
    public bool IsSsd => volume.Disk?.MediaKind.IsSsd() == true;
    public bool IsHdd => volume.Disk?.MediaKind == MediaKind.Hdd;

    [RelayCommand] private Task Retrim() => owner.RunMaintenanceAsync(volume, HelperProtocol.Retrim);
    [RelayCommand] private Task Analyze() => owner.RunMaintenanceAsync(volume, HelperProtocol.AnalyzeFragmentation);
    [RelayCommand] private Task Optimize() => owner.RunMaintenanceAsync(volume, HelperProtocol.OptimizeHdd);
    [RelayCommand] private Task Scan() => owner.RunMaintenanceAsync(volume, HelperProtocol.ChkdskScan);
    [RelayCommand] private Task ScheduleRepair() => owner.RunMaintenanceAsync(volume, HelperProtocol.ScheduleBootCheck);
}
