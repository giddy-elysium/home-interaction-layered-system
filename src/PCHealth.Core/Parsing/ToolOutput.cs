using System.Text.RegularExpressions;
using PCHealth.Core.Rules;

namespace PCHealth.Core.Parsing;

/// <summary>A Windows tool's result in plain English.</summary>
public sealed record ToolSummary(Severity Severity, string Headline, string Explanation);

/// <summary>Turns defrag / chkdsk / DISM / powercfg output into plain-English summaries.</summary>
public static class ToolOutput
{
    public static ToolSummary Retrim(char volume, int exitCode, string output) => exitCode == 0
        ? new(Severity.Ok, $"{volume}: was retrimmed.",
            "Windows told the SSD which blocks are free, so it can tidy them up in the background and keep writes fast.")
        : Failed($"Retrim of {volume}:", exitCode, output);

    public static ToolSummary FragmentationAnalysis(char volume, int exitCode, string output)
    {
        if (exitCode != 0) return Failed($"Fragmentation check of {volume}:", exitCode, output);
        var pct = Regex.Match(output, @"Fragmented space\s*=\s*(\d+)\s*%", RegexOptions.IgnoreCase);
        string amount = pct.Success ? $"{pct.Groups[1].Value}% of the used space is fragmented." : "";
        bool recommended = Regex.IsMatch(output, @"recommended that you defragment", RegexOptions.IgnoreCase);
        return recommended
            ? new(Severity.Warning, $"{volume}: would benefit from optimizing. {amount}".Trim(),
                "Files are scattered across the hard drive, which makes it slower to read them. Use Optimize now, or let Windows' weekly schedule handle it.")
            : new(Severity.Ok, $"{volume}: doesn't need defragmenting. {amount}".Trim(),
                "Files are stored in large enough pieces that the hard drive can read them efficiently.");
    }

    public static ToolSummary Optimize(char volume, int exitCode, string output) => exitCode == 0
        ? new(Severity.Ok, $"{volume}: was optimized.",
            "Files on the hard drive were rearranged into continuous pieces so they read faster.")
        : Failed($"Optimizing {volume}:", exitCode, output);

    /// <summary>chkdsk exit codes: 0 no errors, 1 errors fixed, 2 cleanup only, 3 couldn't check or errors need an offline fix.</summary>
    public static ToolSummary ChkdskScan(char volume, int exitCode, string output)
    {
        bool noProblems = Regex.IsMatch(output, @"found no problems", RegexOptions.IgnoreCase);
        bool needsOffline = Regex.IsMatch(output, @"(must be fixed offline|run ""?chkdsk /spotfix|found problems)", RegexOptions.IgnoreCase);
        if (needsOffline || (exitCode == 3 && !noProblems))
            return new(Severity.Warning, $"{volume}: file system has problems that need fixing.",
                "Some of the drive's bookkeeping (folder entries, free-space records) is inconsistent. This usually follows a crash or power cut. " +
                "Use \"Repair at next restart\" so Windows can fix it before it starts. Back up important files on this drive first.");
        if (exitCode == 0 || noProblems)
            return new(Severity.Ok, $"{volume}: file system is healthy.",
                "Windows checked the folder structure on this drive and found no problems. Nothing was changed.");
        if (exitCode is 1 or 2)
            return new(Severity.Ok, $"{volume}: minor issues were tidied up.",
                "Windows found small inconsistencies and cleaned them up while the drive stayed online.");
        return Failed($"Checking {volume}:", exitCode, output);
    }

    public static ToolSummary ScheduleBootCheck(char volume, int exitCode, string output) => exitCode == 0
        ? new(Severity.Info, $"A full check of {volume}: will run at the next restart.",
            "Before Windows starts, it will check and repair the file system. It can take a long time on big drives (hours on a multi-terabyte hard drive). Don't switch the PC off while it runs.")
        : Failed($"Scheduling a check of {volume}:", exitCode, output);

    public static ToolSummary ComponentCleanup(int exitCode, string output) => exitCode == 0
        ? new(Severity.Ok, "Old Windows Update files were removed.",
            "Superseded system components were cleaned up. Updates that are already installed can no longer be uninstalled.")
        : Failed("Windows Update cleanup", exitCode, output);

    public static ToolSummary Hibernation(string option, int exitCode, string output) => exitCode != 0
        ? Failed("Changing hibernation", exitCode, output)
        : option switch
        {
            "off" => new(Severity.Ok, "Hibernation is off and hiberfil.sys has been removed.",
                "Sleep still works. Hibernate and Fast Startup are no longer available. Turn it back on here any time."),
            "reduced" => new(Severity.Ok, "Hibernation file shrunk to Fast Startup size.",
                "Fast Startup still works; the Hibernate option is no longer offered."),
            _ => new(Severity.Ok, "Hibernation is on.", "Hibernate and Fast Startup are available again."),
        };

    private static ToolSummary Failed(string what, int exitCode, string output)
    {
        string last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .LastOrDefault(l => l.Length > 3) ?? "";
        string hint = exitCode == 5 || output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
            ? " Windows refused access."
            : "";
        return new(Severity.Warning, $"{what} didn't complete (code {exitCode}).",
            $"The tool reported a problem.{hint} {(last.Length > 0 ? "Its last message was: \"" + last + "\"" : "")}".Trim());
    }
}
