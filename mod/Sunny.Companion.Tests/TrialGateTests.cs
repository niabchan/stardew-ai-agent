using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class TrialGateTests
{
    private static readonly TrialBinding Pin = new("Test_Spring_42", 42, new string('a', 64), new string('b', 64));
    private static readonly TrialEvidence Good = new(Pin, 1, true, true, true, true, true);

    [Fact]
    public void NoApprovalOrEarlyRequestConsumesSession()
    {
        var gate = new TrialGate();
        Assert.False(gate.Begin(null, Good));
        Assert.False(gate.Begin(Pin, Good));
        gate = new TrialGate();
        Assert.False(gate.Check(Good));
        Assert.False(gate.Begin(Pin, Good));
    }

    [Theory]
    [InlineData("Farm_42")]
    [InlineData("Test_")]
    [InlineData("Test_../Real")]
    [InlineData("test_Spring_42")]
    public void RejectEvenMatchingInvalidFolder(string folder)
    {
        var invalid = Pin with { Folder = folder };
        Assert.False(new TrialGate().Begin(invalid, Good with { Binding = invalid }));
    }

    [Fact]
    public void RejectMalformedApproval()
    {
        foreach (var invalid in new[] { Pin with { SaveId = 0 }, Pin with { SnapshotSha256 = "" },
                     Pin with { BuildSha256 = new string('z', 64) } })
            Assert.False(new TrialGate().Begin(invalid, Good with { Binding = invalid }));
    }

    [Fact]
    public void DriftOrMissingEvidenceStopsPermanently()
    {
        foreach (var bad in new TrialEvidence?[] { null, Good with { SaveCount = 0 }, Good with { SaveCount = 2 },
            Good with { Isolated = false }, Good with { CloudOff = false }, Good with { BackupVerified = false },
            Good with { SinglePlayer = false }, Good with { ModsVerified = false },
            Good with { Binding = Pin with { Folder = "Test_Other" } },
            Good with { Binding = Pin with { SaveId = 43 } },
            Good with { Binding = Pin with { SnapshotSha256 = new string('c',64) } },
            Good with { Binding = Pin with { BuildSha256 = new string('c',64) } } })
        {
            Assert.False(new TrialGate().Begin(Pin, bad));
            var gate = new TrialGate();
            Assert.True(gate.Begin(Pin, Good));
            Assert.False(gate.Check(bad));
            Assert.False(gate.Check(Good));
        }
    }

    [Fact]
    public void StopAndSecondLoadAreTerminal()
    {
        var gate = new TrialGate();
        Assert.True(gate.Begin(Pin, Good));
        Assert.True(gate.Check(Good));
        gate.Stop();
        Assert.False(gate.Check(Good));
        Assert.False(gate.Begin(Pin, Good));
        gate = new TrialGate();
        Assert.True(gate.Begin(Pin, Good));
        Assert.False(gate.Begin(Pin, Good));
        Assert.False(gate.Check(Good));
    }
}
