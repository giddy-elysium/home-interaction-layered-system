using System.Text.RegularExpressions;

namespace PCHealth.Core.Parsing;

public static class FsutilParser
{
    /// <summary>
    /// Parses "fsutil behavior query DisableDeleteNotify". 0 means TRIM is enabled.
    /// Windows 10+ prints one line per file system ("NTFS DisableDeleteNotify = 0 ...");
    /// older versions print a single unprefixed line.
    /// </summary>
    public static (bool? Ntfs, bool? Refs) ParseTrim(string output)
    {
        bool? Find(string fs)
        {
            var m = Regex.Match(output, fs + @"\s+DisableDeleteNotify\s*=\s*(\d)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value == "0" : null;
        }

        var ntfs = Find("NTFS");
        if (ntfs is null && Regex.Match(output, @"DisableDeleteNotify\s*=\s*(\d)") is { Success: true } m)
            ntfs = m.Groups[1].Value == "0";
        return (ntfs, Find("ReFS"));
    }
}
