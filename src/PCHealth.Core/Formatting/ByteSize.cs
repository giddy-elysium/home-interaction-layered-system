using System.Globalization;

namespace PCHealth.Core.Formatting;

/// <summary>Formats byte counts the way File Explorer does (1 GB = 1024³ bytes).</summary>
public static class ByteSize
{
    public const double GB = 1024d * 1024 * 1024;
    public const double TB = GB * 1024;

    public static double ToGb(long bytes) => bytes / GB;

    public static string Format(long bytes)
    {
        var c = CultureInfo.CurrentCulture;
        if (bytes >= TB) return (bytes / TB).ToString("0.0", c) + " TB";
        if (bytes >= GB) return (bytes / GB).ToString(bytes >= 100 * GB ? "0" : "0.0", c) + " GB";
        if (bytes >= 1024 * 1024) return (bytes / (1024d * 1024)).ToString("0", c) + " MB";
        if (bytes >= 1024) return (bytes / 1024d).ToString("0", c) + " KB";
        return bytes.ToString(c) + " bytes";
    }
}
