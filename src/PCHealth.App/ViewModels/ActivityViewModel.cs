using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core.Activity;
using PCHealth.Core.Formatting;

namespace PCHealth.App.ViewModels;

public sealed record ActivityRow(ActivityEntry Entry)
{
    public string When => Entry.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
    public string Area => Entry.Area;
    public string Action => Entry.Action + (Entry.Target is { } t ? $" ({t})" : "");
    public string ResultText => Entry.Result switch
    {
        ActivityResult.Succeeded => "Done",
        ActivityResult.PartlyDone => "Partly done",
        ActivityResult.Failed => "Failed",
        _ => "Cancelled",
    };
    public string ResultKind => Entry.Result switch
    {
        ActivityResult.Succeeded => "Ok",
        ActivityResult.PartlyDone => "Warning",
        ActivityResult.Failed => "Critical",
        _ => "Unknown",
    };
    public string Freed => Entry.BytesFreed is > 0 ? ByteSize.Format(Entry.BytesFreed.Value) : "";
    public string Details => (Entry.Elevated ? "Admin · " : "") + (Entry.Details ?? "");
}

/// <summary>Activity history: everything PC Health did, newest first. Kept only on this PC.</summary>
public sealed partial class ActivityViewModel : ObservableObject, IActivatable
{
    private readonly ActionService _actions;

    public ActivityViewModel(ActionService actions)
    {
        _actions = actions;
        _actions.Logged += async (_, _) => await LoadAsync();
    }

    public ObservableCollection<ActivityRow> Rows { get; } = [];

    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private bool _isEmpty = true;

    public Task ActivateAsync() => LoadAsync();

    [RelayCommand]
    private async Task LoadAsync()
    {
        IReadOnlyList<ActivityEntry> entries;
        try
        {
            entries = await _actions.Log.GetRecentAsync(500);
        }
        catch (Exception ex)
        {
            SummaryText = "Couldn't read the activity history: " + ex.Message;
            return;
        }
        Rows.Clear();
        foreach (var e in entries) Rows.Add(new ActivityRow(e));
        IsEmpty = Rows.Count == 0;
        long freed = entries.Where(e => e.BytesFreed is > 0).Sum(e => e.BytesFreed!.Value);
        SummaryText = IsEmpty
            ? "Nothing yet. Every cleanup, maintenance task and setting change PC Health makes will be listed here."
            : $"{entries.Count:N0} actions · {ByteSize.Format(freed)} freed in total";
    }
}
