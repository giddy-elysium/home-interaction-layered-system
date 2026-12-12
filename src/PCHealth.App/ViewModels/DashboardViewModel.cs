using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;

namespace PCHealth.App.ViewModels;

public sealed record RecommendationItem(string Severity, string Title, string Explanation, string Action);

/// <summary>Home screen. Read-only: it only looks at the system, it never changes anything.</summary>
public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan PerfInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DriveInterval = TimeSpan.FromMinutes(1);

    private readonly IDriveDetector _detector;
    private readonly IPerfSampler _sampler;
    private readonly HealthSettings _settings;
    private readonly DispatcherTimer _perfTimer;
    private readonly DispatcherTimer _driveTimer;
    private bool _sampling;

    public DashboardViewModel(IDriveDetector detector, IPerfSampler sampler, HealthSettings settings)
    {
        _detector = detector;
        _sampler = sampler;
        _settings = settings;

        _perfTimer = new DispatcherTimer { Interval = PerfInterval };
        _perfTimer.Tick += async (_, _) => await SamplePerfAsync();
        _driveTimer = new DispatcherTimer { Interval = DriveInterval };
        _driveTimer.Tick += async (_, _) => await RefreshAsync();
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

    public void Start()
    {
        _ = RefreshAsync();
        _perfTimer.Start();
        _driveTimer.Start();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            var volumes = await _detector.DetectAsync();
            var report = HealthScorer.Evaluate(volumes, _settings);
            Apply(report);
            ErrorText = null;
        }
        catch (Exception ex)
        {
            ErrorText = $"Couldn't read drive information: {ex.Message}. Click Refresh to try again.";
        }
        LastUpdatedText = "Drives checked at " + DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
    }

    private void Apply(HealthReport report)
    {
        Volumes.Clear();
        foreach (var a in report.Volumes) Volumes.Add(new VolumeCardViewModel(a, _settings));

        TopActions.Clear();
        foreach (var r in report.TopActions)
            TopActions.Add(new RecommendationItem(r.Severity.ToString(), r.Title, r.Explanation, r.Action));
        HasNoActions = TopActions.Count == 0;

        OverallKind = report.Overall.ToString();
        (OverallText, OverallSummary) = report.Overall switch
        {
            OverallHealth.Good => ("Good", "Everything checked so far looks fine."),
            OverallHealth.NeedsAttention => ("Needs attention", Plural(report.Recommendations.Count, "thing") + " to look at soon. Nothing urgent."),
            _ => ("Problem", Plural(report.Recommendations.Count, "issue") + " found, at least one needs action now."),
        };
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

    public void Dispose()
    {
        _perfTimer.Stop();
        _driveTimer.Stop();
    }
}
