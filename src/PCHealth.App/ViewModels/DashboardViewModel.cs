using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core;
using PCHealth.Core.Formatting;
using PCHealth.Core.Rules;

namespace PCHealth.App.ViewModels;

public sealed record RecommendationItem(string Severity, string Title, string Explanation, string Action);

/// <summary>Home screen. Read-only: it only looks at the system, it never changes anything.</summary>
public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan PerfInterval = TimeSpan.FromSeconds(1);

    private readonly MonitorService _monitor;
    private readonly IPerfSampler _sampler;
    private readonly DispatcherTimer _perfTimer;
    private bool _sampling;

    public DashboardViewModel(MonitorService monitor, IPerfSampler sampler)
    {
        _monitor = monitor;
        _sampler = sampler;
        _monitor.Updated += (_, _) => Apply();

        _perfTimer = new DispatcherTimer { Interval = PerfInterval };
        _perfTimer.Tick += async (_, _) => await SamplePerfAsync();
    }

    public ObservableCollection<VolumeCardViewModel> Volumes { get; } = [];
    public ObservableCollection<RecommendationItem> TopActions { get; } = [];

    public MetricViewModel Cpu { get; } = new("CPU", "CPU counters unavailable");
    public MetricViewModel Ram { get; } = new("Memory", "Memory status unavailable");
    public MetricViewModel Disk { get; } = new("Disk activity", "Disk counters unavailable");
    public MetricViewModel Gpu { get; } = new("GPU", "No GPU counters on this PC");

    /// <summary>"Good" / "NeedsAttention" / "Problem" / "Unknown".</summary>
    [ObservableProperty]
    private string _overallKind = "Unknown";

    [ObservableProperty]
    private string _overallText = "Checking…";

    [ObservableProperty]
    private string _overallSummary = "";

    [ObservableProperty]
    private bool _hasNoActions;

    [ObservableProperty]
    private string _lastUpdatedText = "";

    [ObservableProperty]
    private string? _errorText;

    public void Start() => _perfTimer.Start();

    [RelayCommand]
    private Task RefreshAsync() => _monitor.RefreshAsync();

    private void Apply()
    {
        ErrorText = _monitor.LastError is null ? null : _monitor.LastError + ". Click Refresh to try again.";
        if (_monitor.State is not { } state) return;

        var report = state.Report;
        Volumes.Clear();
        foreach (var a in report.Volumes)
        {
            var disk = state.Disks.FirstOrDefault(d => d.Disk.DiskNumber == a.Volume.Disk?.DiskNumber);
            Volumes.Add(new VolumeCardViewModel(a, _monitor.Settings, disk));
        }

        TopActions.Clear();
        foreach (var r in report.TopActions)
            TopActions.Add(new RecommendationItem(r.Severity.ToString(), r.Title, r.Explanation, r.Action));
        HasNoActions = TopActions.Count == 0;

        int problems = report.Recommendations.Count(r => r.Severity >= Severity.Warning);
        int tips = report.Recommendations.Count(r => r.Severity == Severity.Info);
        OverallKind = report.Overall.ToString();
        (OverallText, OverallSummary) = report.Overall switch
        {
            OverallHealth.Good => ("Good", tips == 0 ? "Everything checked so far looks fine." : $"Nothing wrong. {Plural(tips, "suggestion")} below."),
            OverallHealth.NeedsAttention => ("Needs attention", Plural(problems, "thing") + " to look at soon. Nothing urgent."),
            _ => ("Problem", Plural(problems, "issue") + " found, at least one needs action now."),
        };
        LastUpdatedText = "Drives checked at " + state.CheckedAt.LocalDateTime.ToString("t", CultureInfo.CurrentCulture);
    }

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    private async Task SamplePerfAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var s = await Task.Run(_sampler.Sample);
            Cpu.Push(s.CpuPercent);
            Ram.Push(s.RamPercent, s.RamTotalBytes > 0
                ? $"{ByteSize.Format(s.RamUsedBytes)} of {ByteSize.Format(s.RamTotalBytes)}"
                : null);
            Disk.Push(s.DiskActivePercent, "busiest drive");
            Gpu.Push(s.GpuPercent, "busiest engine");
        }
        catch (Exception)
        {
            // A missed sample just leaves a gap; the next tick tries again.
        }
        finally
        {
            _sampling = false;
        }
    }

    public void Dispose() => _perfTimer.Stop();
}
