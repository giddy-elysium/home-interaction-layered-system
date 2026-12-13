using CommunityToolkit.Mvvm.ComponentModel;

namespace PCHealth.App.ViewModels;

/// <summary>Screens that load something the first time they're opened.</summary>
public interface IActivatable
{
    Task ActivateAsync();
}

/// <summary>Space &amp; cleanup screen: three tabs.</summary>
public sealed partial class SpaceViewModel(CleanupViewModel cleanup, SpaceScanViewModel scan, SystemFilesViewModel systemFiles)
    : ObservableObject, IActivatable
{
    public CleanupViewModel Cleanup { get; } = cleanup;
    public SpaceScanViewModel Scan { get; } = scan;
    public SystemFilesViewModel SystemFiles { get; } = systemFiles;

    [ObservableProperty] private int _selectedTab;

    public Task ActivateAsync() => Task.WhenAll(Cleanup.ActivateAsync(), SystemFiles.ActivateAsync());
}
