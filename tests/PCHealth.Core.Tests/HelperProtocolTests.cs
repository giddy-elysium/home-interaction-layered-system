using System.Text.Json;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class HelperProtocolTests
{
    [Fact]
    public void Response_SurvivesJsonRoundTrip()
    {
        var original = new HelperResponse(true, null,
        [
            Snapshots.Samsung980(),
            Snapshots.IronWolf() with { FailingAttributes = ["5 Reallocated sectors"], SmartPredictsFailure = true },
        ]);

        var json = JsonSerializer.Serialize(original);
        var back = JsonSerializer.Deserialize<HelperResponse>(json)!;

        Assert.True(back.Ok);
        Assert.Equal(2, back.Snapshots.Count);
        Assert.Equivalent(original.Snapshots[0], back.Snapshots[0], strict: true);
        Assert.Equal(["5 Reallocated sectors"], back.Snapshots[1].FailingAttributes);
        Assert.True(back.Snapshots[1].SmartPredictsFailure);
    }

    [Theory]
    [InlineData("PCHealth-0123456789abcdef0123456789abcdef", true)]
    [InlineData("PCHealth-not-a-guid", false)]
    [InlineData("SomeOtherApp-0123456789abcdef0123456789abcdef", false)]
    [InlineData(@"..\pipe\PCHealth-0123456789abcdef0123456789abcdef", false)]
    [InlineData(null, false)]
    public void PipeName_MustBeOurs(string? name, bool valid) =>
        Assert.Equal(valid, HelperProtocol.IsValidPipeName(name));

    [Fact]
    public void OnlyReadOnlyCommandsAreAllowed() =>
        Assert.Equal([HelperProtocol.ReadHealth], HelperProtocol.AllowedCommands);
}
