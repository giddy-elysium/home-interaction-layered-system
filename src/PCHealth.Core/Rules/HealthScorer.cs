using PCHealth.Core.Models;
using PCHealth.Core.Settings;

namespace PCHealth.Core.Rules;

public enum OverallHealth
{
    Good,
    NeedsAttention,
    Problem,
}

/// <summary>Where a recommendation came from. Within one severity, earlier categories rank first.</summary>
public enum RecommendationCategory
{
    DriveHealth,
    Space,
    Maintenance,
    Placement,
}

public sealed record Recommendation(
    Severity Severity,
    string Title,
    string Explanation,
    string Action,
    char? DriveLetter = null,
    RecommendationCategory Category = RecommendationCategory.Space,
    bool IsBootDrive = false);

public sealed record HealthReport(
    OverallHealth Overall,
    IReadOnlyList<SpaceAssessment> Volumes,
    IReadOnlyList<Recommendation> Recommendations)
{
    public IReadOnlyList<Recommendation> TopActions => Recommendations.Take(3).ToList();
}

/// <summary>Combines every check into one overall score and a ranked list of things to do.</summary>
public static class HealthScorer
{
    /// <param name="extra">Findings from other checks (drive health, placement, maintenance).</param>
    public static HealthReport Evaluate(
        IReadOnlyList<VolumeInfo> volumes,
        HealthSettings settings,
        IEnumerable<Recommendation>? extra = null)
    {
        var assessments = volumes
            .OrderBy(v => v.DriveLetter)
            .Select(v => SpaceRule.Evaluate(v, settings))
            .ToList();

        var recs = new List<Recommendation>();

        // Windows' own verdict on each physical disk: one entry per disk, even if it holds several volumes.
        foreach (var group in volumes.Where(v => v.Disk is not null).GroupBy(v => v.Disk!.DiskNumber))
        {
            var disk = group.First().Disk!;
            var first = group.OrderBy(v => v.DriveLetter).First();
            string letters = string.Join(", ", group.Select(v => v.Root).Order());
            bool boot = group.Any(v => v.IsBoot);
            switch (disk.Health)
            {
                case DiskHealth.Unhealthy:
                    recs.Add(new Recommendation(Severity.Critical,
                        $"Windows reports {disk.FriendlyName} ({letters}) as unhealthy.",
                        "The drive itself is reporting a fault. It may fail soon and data on it is at risk.",
                        "Back up everything on this drive now, then plan to replace it.",
                        first.DriveLetter, RecommendationCategory.DriveHealth, boot));
                    break;
                case DiskHealth.Warning:
                    recs.Add(new Recommendation(Severity.Warning,
                        $"Windows reports a health warning on {disk.FriendlyName} ({letters}).",
                        "The drive has passed a warning threshold, such as wear level or error count. It still works, but this is often an early sign of trouble.",
                        "Make sure this drive is backed up, and check the Drive health screen for details.",
                        first.DriveLetter, RecommendationCategory.DriveHealth, boot));
                    break;
            }
        }

        foreach (var a in assessments.Where(a => a.Severity != Severity.Ok))
            recs.Add(new Recommendation(a.Severity, a.Headline, a.Explanation, a.Action,
                a.Volume.DriveLetter, RecommendationCategory.Space, a.Volume.IsBoot));

        if (extra is not null) recs.AddRange(extra.Where(r => r.Severity != Severity.Ok));

        var ranked = recs
            .OrderByDescending(r => r.Severity)
            .ThenBy(r => r.Category)
            .ThenByDescending(r => r.IsBootDrive)
            .ThenBy(r => r.DriveLetter ?? '~')
            .ToList();

        var overall = ranked.Any(r => r.Severity == Severity.Critical) ? OverallHealth.Problem
            : ranked.Any(r => r.Severity == Severity.Warning) ? OverallHealth.NeedsAttention
            : OverallHealth.Good;

        return new HealthReport(overall, assessments, ranked);
    }
}
