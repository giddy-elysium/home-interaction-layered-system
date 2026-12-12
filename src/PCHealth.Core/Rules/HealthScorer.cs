using PCHealth.Core.Models;
using PCHealth.Core.Settings;

namespace PCHealth.Core.Rules;

public enum OverallHealth
{
    Good,
    NeedsAttention,
    Problem,
}

public sealed record Recommendation(
    Severity Severity,
    string Title,
    string Explanation,
    string Action,
    char? DriveLetter = null);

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
    public static HealthReport Evaluate(IReadOnlyList<VolumeInfo> volumes, HealthSettings settings)
    {
        var assessments = volumes
            .OrderBy(v => v.DriveLetter)
            .Select(v => SpaceRule.Evaluate(v, settings))
            .ToList();

        var ranked = new List<(int Rank, Recommendation Rec)>();

        // Disk hardware health: one entry per physical disk, even if it holds several volumes.
        var disks = volumes
            .Where(v => v.Disk is not null)
            .GroupBy(v => v.Disk!.DiskNumber);
        foreach (var group in disks)
        {
            var disk = group.First().Disk!;
            string letters = string.Join(", ", group.Select(v => v.Root).Order());
            switch (disk.Health)
            {
                case DiskHealth.Unhealthy:
                    ranked.Add((0, new Recommendation(Severity.Critical,
                        $"Windows reports {disk.FriendlyName} ({letters}) as unhealthy.",
                        "The drive itself is reporting a fault. It may fail soon and data on it is at risk.",
                        "Back up everything on this drive now, then plan to replace it.",
                        group.First().DriveLetter)));
                    break;
                case DiskHealth.Warning:
                    ranked.Add((3, new Recommendation(Severity.Warning,
                        $"Windows reports a health warning on {disk.FriendlyName} ({letters}).",
                        "The drive has passed a warning threshold, such as wear level or error count. It still works, but this is often an early sign of trouble.",
                        "Make sure this drive is backed up. Phase 2 (Drive health) will show the exact counters.",
                        group.First().DriveLetter)));
                    break;
            }
        }

        foreach (var a in assessments.Where(a => a.Severity != Severity.Ok))
        {
            int rank = (a.Severity, a.Volume.IsBoot) switch
            {
                (Severity.Critical, true) => 1,
                (Severity.Critical, false) => 2,
                (Severity.Warning, true) => 4,
                _ => 5,
            };
            ranked.Add((rank, new Recommendation(a.Severity, a.Headline, a.Explanation, a.Action, a.Volume.DriveLetter)));
        }

        var recommendations = ranked
            .OrderBy(r => r.Rank)
            .ThenBy(r => r.Rec.DriveLetter)
            .Select(r => r.Rec)
            .ToList();

        var overall = recommendations.Any(r => r.Severity == Severity.Critical) ? OverallHealth.Problem
            : recommendations.Any(r => r.Severity == Severity.Warning) ? OverallHealth.NeedsAttention
            : OverallHealth.Good;

        return new HealthReport(overall, assessments, recommendations);
    }
}
