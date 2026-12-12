using CommunityToolkit.Mvvm.ComponentModel;

namespace PCHealth.App.ViewModels;

/// <summary>A sidebar entry. Page is null for screens not built yet.</summary>
public sealed record NavItem(string Title, object? Page, string? ComingIn = null)
{
    public bool IsAvailable => Page is not null;
    public string? Tip => ComingIn is null ? null : $"Coming in {ComingIn}";

    /// <summary>What screen readers announce.</summary>
    public override string ToString() => ComingIn is null ? Title : $"{Title} (coming in {ComingIn})";
}

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(DashboardViewModel dashboard, DriveHealthViewModel driveHealth)
    {
        Items =
        [
            new("Dashboard", dashboard),
            new("Drive health", driveHealth),
            new("Space & cleanup", null, "Phase 3"),
            new("Updates", null, "Phase 4"),
            new("Performance", null, "Phase 4"),
            new("Activity", null, "Phase 3"),
        ];
        _selected = Items[0];
    }

    public IReadOnlyList<NavItem> Items { get; }

    [ObservableProperty]
    private NavItem _selected;
}
