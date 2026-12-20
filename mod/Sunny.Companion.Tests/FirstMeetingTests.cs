using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class FirstMeetingTests
{
    private static readonly TrialBinding Pin = new("Test_Morning_42", 42, new string('a', 64), new string('b', 64));
    private static readonly TrialEvidence Good = new(Pin, 1, true, true, true, true, true);
    private static readonly MeetingFrame AtDoor = new(Pin.Folder, 42, "Farm", 610, true, true, 0, new(5, 5), 100);
    private static readonly MeetingFrame Near = AtDoor with { Player = new(5, 4), Milliseconds = 200 };
    private static FirstMeeting Start()
    {
        var m = new FirstMeeting();
        Assert.True(m.Begin(Pin, Good));
        return m;
    }

    [Fact]
    public void StandStillAndGreetOnlyOnceAtCardinalDistanceOne()
    {
        var m = Start();
        Assert.True(m.Observe(Good, AtDoor, _ => true));
        Assert.Equal(new ArchTile(5, 3), m.Spot!.Value);
        Assert.False(m.Greet(Good, AtDoor, _ => true));
        Assert.False(m.Greet(Good, Near with { Player = new(4, 4) }, _ => true));
        Assert.True(m.Greet(Good, Near, _ => true));
        Assert.False(m.Greet(Good, Near, _ => true));
        Assert.Equal(MeetingPhase.Greeted, m.Phase);
        Assert.Equal(new ArchTile(5, 3), m.Spot!.Value);
        m.Stop();
        m.Stop();
        Assert.Null(m.Spot);
        Assert.False(m.Begin(Pin, Good));
    }

    [Fact]
    public void ObstructedApproachTriesAnotherDirectionButNeverRelocatesDuringVisit()
    {
        var m = Start();
        Assert.True(m.Observe(Good, AtDoor, p => p != new ArchTile(5, 4)));
        Assert.Equal(new ArchTile(7, 5), m.Spot!.Value);
        Assert.False(m.Observe(Good, AtDoor, p => p != new ArchTile(7, 5)));
        Assert.Null(m.Spot);
        Assert.False(m.Observe(Good, AtDoor, _ => true));
    }

    [Fact]
    public void NoCandidateOrReadFailureStops()
    {
        Assert.False(Start().Observe(Good, AtDoor, _ => false));
        Assert.False(Start().Observe(Good, AtDoor, _ => throw new InvalidOperationException()));
        Assert.False(Start().Observe(Good, AtDoor, p => p.X == 5 && p.Y == 3));
    }

    [Fact]
    public void UnknownEvidenceOrSecondAdmissionCannotResume()
    {
        Assert.False(new FirstMeeting().Begin(null, Good));
        var m = Start();
        Assert.True(m.Observe(Good, AtDoor, _ => true));
        Assert.False(m.Greet(null, Near, _ => true));
        Assert.Null(m.Spot);
        Assert.False(m.Observe(Good, Near, _ => true));
        Assert.False(Start().Begin(Pin, Good));
    }

    [Fact]
    public void StopOnAnyLossOfIdentityPresenceOrWindow()
    {
        foreach (var f in new MeetingFrame?[] { null, Near with { Folder = "Test_Other" },
            Near with { SaveId = 41 }, Near with { ExistingSunny = 1 }, Near with { Time = 800 },
            Near with { SinglePlayer = false }, Near with { Free = false }, Near with { Location = "Town" },
            Near with { Milliseconds = 99 }, Near with { Milliseconds = 100 + FirstMeeting.LimitMs },
            Near with { Player = new(5, 3) } })
        {
            var m = Start();
            Assert.True(m.Observe(Good, AtDoor, _ => true));
            Assert.False(m.Observe(Good, f, _ => true));
            Assert.Equal(MeetingPhase.Stopped, m.Phase);
            Assert.Null(m.Spot);
        }
    }
}
