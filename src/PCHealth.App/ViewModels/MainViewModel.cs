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
    public MainViewModel(DashboardViewModel dashboard, DriveHealthViewModel driveHealth, SpaceViewModel space, ActivityViewModel activity)
    {
        Items =
        [
            new("Dashboard", dashboard),
            new("Drive health", driveHealth),
            new("Space & cleanup", space),
            new("Updates", null, "Phase 4"),
            new("Performance", null, "Phase 4"),
            new("Activity", activity),
        ];
        _selected = Items[0];
    }

    public IReadOnlyList<NavItem> Items { get; }

    [ObservableProperty]
    private NavItem _selected;

    partial void OnSelectedChanged(NavItem value)
    {
        if (value.Page is IActivatable a) _ = a.ActivateAsync();
    }
}
