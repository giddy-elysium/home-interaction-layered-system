using System.Text.Json;
using PCHealth.Core.Cleanup;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class HelperProtocolTests
{
    [Fact]
    public void Result_SurvivesJsonRoundTrip()
    {
        var original = HelperMessage.Done(new HelperResult(true,
            Snapshots:
            [
                Snapshots.Samsung980(),
                Snapshots.IronWolf() with { FailingAttributes = ["5 Reallocated sectors"], SmartPredictsFailure = true },
            ],
            Previews: [new CleanupPreview("windows-temp", 1234, 1, [new CleanupItem(@"C:\Windows\Temp\a.tmp", 1234)])],
            Tool: new ToolRun("defrag.exe E: /L /U", 0, "OK"),
            RestorePoint: new RestorePointOutcome(RestorePointStatus.Created, DateTimeOffset.Now, "made"),
            BytesFreed: 42,
            RestartNeeded: true));

        var json = JsonSerializer.Serialize(original, HelperProtocol.Json);
        Assert.DoesNotContain('\n', json); // one message per line
        var back = JsonSerializer.Deserialize<HelperMessage>(json, HelperProtocol.Json)!;

        Assert.Equal(HelperMessage.ResultType, back.Type);
        var r = back.Result!;
        Assert.True(r.Ok);
        Assert.Equal(2, r.Snapshots!.Count);
        Assert.Equivalent(original.Result!.Snapshots![0], r.Snapshots[0], strict: true);
        Assert.Equal(["5 Reallocated sectors"], r.Snapshots[1].FailingAttributes);
        Assert.True(r.Snapshots[1].SmartPredictsFailure);
        Assert.Equal(@"C:\Windows\Temp\a.tmp", r.Previews![0].Items[0].Path);
        Assert.Equal(RestorePointStatus.Created, r.RestorePoint!.Status);
        Assert.Equal(42, r.BytesFreed);
        Assert.True(r.RestartNeeded);
    }

    [Fact]
    public void Request_SurvivesJsonRoundTrip()
    {
        var req = new HelperRequest(HelperProtocol.MovePagefile, Volume: 'E', Categories: ["a", "b"], Option: "off", RestorePointFirst: true);
        var back = JsonSerializer.Deserialize<HelperRequest>(JsonSerializer.Serialize(req, HelperProtocol.Json), HelperProtocol.Json)!;
        Assert.Equal(req.Command, back.Command);
        Assert.Equal('E', back.Volume);
        Assert.Equal(["a", "b"], back.Categories);
        Assert.True(back.RestorePointFirst);
        Assert.False(back.AllowWithoutRestorePoint);
    }

    [Theory]
    [InlineData("PCHealth-0123456789abcdef0123456789abcdef", true)]
    [InlineData("PCHealth-not-a-guid", false)]
    [InlineData("SomeOtherApp-0123456789abcdef0123456789abcdef", false)]
    [InlineData(@"..\pipe\PCHealth-0123456789abcdef0123456789abcdef", false)]
    [InlineData(null, false)]
    public void PipeName_MustBeOurs(string? name, bool valid) =>
        Assert.Equal(valid, HelperProtocol.IsValidPipeName(name));

    [Theory]
    [InlineData('C', true)]
    [InlineData('Z', true)]
    [InlineData('c', false)]
    [InlineData('1', false)]
    [InlineData(null, false)]
    public void Volume_MustBeAnUppercaseLetter(char? v, bool valid) => Assert.Equal(valid, HelperProtocol.IsValidVolume(v));

    [Fact]
    public void AllowList_IsExactlyTheKnownCommands() =>
        Assert.Equal(
            new[]
            {
                "read-health", "preview-system-cleanup", "analyze-fragmentation", "chkdsk-scan",
                "apply-system-cleanup", "create-restore-point", "retrim", "optimize-hdd", "schedule-boot-check",
                "set-hibernation", "move-pagefile", "reset-pagefile", "cancel", "exit",
            }.Order(),
            HelperProtocol.AllowedCommands.Order());

    [Theory]
    [InlineData(HelperProtocol.SetHibernation, true)]
    [InlineData(HelperProtocol.MovePagefile, true)]
    [InlineData(HelperProtocol.ResetPagefile, true)]
    [InlineData(HelperProtocol.Retrim, false)]
    [InlineData(HelperProtocol.ReadHealth, false)]
    public void ConfigurationChanges_AlwaysGetARestorePoint(string command, bool always) =>
        Assert.Equal(always, HelperProtocol.AlwaysNeedsRestorePoint(command));
}
