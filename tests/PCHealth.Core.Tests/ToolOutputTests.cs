using PCHealth.Core.Parsing;
using PCHealth.Core.Rules;

namespace PCHealth.Core.Tests;

public class ToolOutputTests
{
    private const string AnalyzeNeeded = """
        Invoking analysis on New Volume (F:)...
        The operation completed successfully.

        Post Defragmentation Report:
            Volume Information:
                Volume size                 = 3.63 TB
                Free space                  = 2.56 TB
                Total fragmented space      = 14%
                Largest free space size     = 1.20 TB

            Note: File fragments larger than 64MB are not included in the fragmentation statistics.

        It is recommended that you defragment this volume.
        """;

    private const string AnalyzeFine = """
        Invoking analysis on New Volume (F:)...
        The operation completed successfully.
            Volume Information:
                Fragmented space            = 2%
        You do not need to defragment this volume.
        """;

    [Fact]
    public void Analysis_RecommendsOptimize_WhenWindowsSaysSo()
    {
        var s = ToolOutput.FragmentationAnalysis('F', 0, AnalyzeNeeded);
        Assert.Equal(Severity.Warning, s.Severity);
        Assert.Contains("14%", s.Headline);
    }

    [Fact]
    public void Analysis_Ok_WhenNotNeeded()
    {
        var s = ToolOutput.FragmentationAnalysis('F', 0, AnalyzeFine);
        Assert.Equal(Severity.Ok, s.Severity);
        Assert.Contains("2%", s.Headline);
    }

    [Fact]
    public void ChkdskScan_Healthy()
    {
        const string output = """
            Stage 1: Examining basic file system structure ...
            Windows has scanned the file system and found no problems.
            No further action is required.
            """;
        Assert.Equal(Severity.Ok, ToolOutput.ChkdskScan('C', 0, output).Severity);
    }

    [Theory]
    [InlineData(3, "Windows has scanned the file system and found problems.\nPlease run chkdsk /spotfix to fix the issues.")]
    [InlineData(0, "Errors found. This volume must be fixed offline.")] // problem text wins over a 0 exit code
    public void ChkdskScan_Problems_SuggestRepairAtRestart(int exit, string output)
    {
        var s = ToolOutput.ChkdskScan('F', exit, output);
        Assert.Equal(Severity.Warning, s.Severity);
        Assert.Contains("Repair at next restart", s.Explanation);
    }

    [Fact]
    public void Failures_ArePlainEnglish_AndMentionAccessDenied()
    {
        var s = ToolOutput.Retrim('E', 5, "Access is denied.");
        Assert.Equal(Severity.Warning, s.Severity); // the tool failed; the drive isn't necessarily in trouble
        Assert.Contains("refused access", s.Explanation + s.Headline);
    }

    [Fact]
    public void Successes()
    {
        Assert.Equal(Severity.Ok, ToolOutput.Retrim('E', 0, "").Severity);
        Assert.Equal(Severity.Ok, ToolOutput.Optimize('F', 0, "").Severity);
        Assert.Equal(Severity.Info, ToolOutput.ScheduleBootCheck('F', 0, "").Severity);
        Assert.Equal(Severity.Ok, ToolOutput.ComponentCleanup(0, "").Severity);
        Assert.Contains("off", ToolOutput.Hibernation("off", 0, "").Headline);
    }
}
