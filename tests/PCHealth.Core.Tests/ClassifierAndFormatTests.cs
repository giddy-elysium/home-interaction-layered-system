using System.Globalization;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;

namespace PCHealth.Core.Tests;

public class ClassifierAndFormatTests
{
    public ClassifierAndFormatTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(4, 17, MediaKind.NvmeSsd)]   // Samsung 980 (E:)
    [InlineData(4, 11, MediaKind.SataSsd)]   // SATA3 240GB (C:, D:)
    [InlineData(3, 11, MediaKind.Hdd)]       // IronWolf (F:)
    [InlineData(0, 17, MediaKind.NvmeSsd)]   // NVMe with unreported media type
    [InlineData(4, 7, MediaKind.Usb)]
    [InlineData(4, 10, MediaKind.OtherSsd)]  // SAS SSD
    [InlineData(0, 11, MediaKind.Unknown)]
    public void Classify_MediaKind(int mediaType, int busType, MediaKind expected) =>
        Assert.Equal(expected, MediaKindClassifier.Classify(mediaType, busType));

    [Theory]
    [InlineData(0, DiskHealth.Healthy)]
    [InlineData(1, DiskHealth.Warning)]
    [InlineData(2, DiskHealth.Unhealthy)]
    [InlineData(5, DiskHealth.Unknown)]
    public void Classify_Health(int status, DiskHealth expected) =>
        Assert.Equal(expected, MediaKindClassifier.ClassifyHealth(status));

    [Theory]
    [InlineData(15_791_271_936L, "14.7 GB")]
    [InlineData(239_410_868_224L, "223 GB")]
    [InlineData(4_000_768_323_584L, "3.6 TB")]
    [InlineData(5_242_880L, "5 MB")]
    [InlineData(512L, "512 bytes")]
    public void ByteSize_FormatsLikeExplorer(long bytes, string expected) =>
        Assert.Equal(expected, ByteSize.Format(bytes));
}
