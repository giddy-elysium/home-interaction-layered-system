using PCHealth.Core.Models;

namespace PCHealth.Core;

/// <summary>Finds the volumes on this PC and the physical disk behind each.</summary>
public interface IDriveDetector
{
    Task<IReadOnlyList<VolumeInfo>> DetectAsync(CancellationToken cancellationToken = default);
}

/// <summary>Takes one live CPU/RAM/disk/GPU reading. Call about once a second.</summary>
public interface IPerfSampler : IDisposable
{
    PerfSample Sample();
}
