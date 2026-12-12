using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PCHealth.App.ViewModels;

/// <summary>One live metric (CPU, RAM, …): current value plus the last minute of history.</summary>
public sealed partial class MetricViewModel(string name, string unavailableReason) : ObservableObject
{
    public const int HistoryLength = 60; // one point per second

    private readonly Queue<double> _history = new();

    public string Name { get; } = name;

    [ObservableProperty]
    private IReadOnlyList<double> _values = [];

    [ObservableProperty]
    private string _currentText = "…";

    [ObservableProperty]
    private string _detail = "";

    [ObservableProperty]
    private bool _isAvailable = true;

    public void Push(double? value, string? detail = null)
    {
        if (value is null)
        {
            IsAvailable = false;
            CurrentText = "n/a";
            Detail = unavailableReason;
            return;
        }

        IsAvailable = true;
        _history.Enqueue(value.Value);
        while (_history.Count > HistoryLength) _history.Dequeue();
        Values = _history.ToArray(); // new instance → Sparkline re-renders
        CurrentText = value.Value.ToString("0", CultureInfo.CurrentCulture) + "%";
        if (detail is not null) Detail = detail;
    }
}
