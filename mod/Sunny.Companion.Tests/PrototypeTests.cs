using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class PrototypeTests
{
    private static readonly Scope Binding = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
        1, "Niabchan_Sunny", Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), 1);
    private static readonly View Morning = new(Binding, 1, 8 * 60 + 50, true);

    [Theory]
    [InlineData(560)]
    [InlineData(570)]
    public void C01_RestAcrossHourAndChooseAgain(int minute)
    {
        var session = new DecisionSession(Binding);
        var offer = session.Open(Morning, Source.Script)!;
        Assert.True(offer.Allows(Choice.WalkToYard));
        Assert.Equal(Selection.ChoseStay, session.Select(offer, Choice.Stay, Morning));
        Assert.Null(session.Open(Morning with { Minute = 559 }, Source.Script));
        var later = Morning with { Minute = minute };
        var next = session.Open(later, Source.Script)!;
        Assert.True(next.RoundId > offer.RoundId);
        Assert.Equal(Selection.ChoseStay, session.Select(next, Choice.Stay, later));
    }

    [Fact]
    public void C02_OnlyOptionDoesNotImplyPreference()
    {
        var session = new DecisionSession(Binding);
        var blocked = Morning with { CanWalk = false };
        var offer = session.Open(blocked, Source.Fixture)!;
        Assert.False(offer.Allows(Choice.WalkToYard));
        Assert.Equal(Selection.StayOnly, session.Select(offer, Choice.Stay, blocked));
        Assert.Null(session.Open(blocked, Source.Fixture));
    }

    [Fact]
    public void C03_OnlyTheOriginalOfferCanSelectOnce()
    {
        var session = new DecisionSession(Binding);
        var offer = session.Open(Morning, Source.Script)!;
        Assert.Null(session.Open(Morning, Source.Script));
        Assert.Equal(Selection.Rejected, session.Select(offer with { }, Choice.WalkToYard, Morning));
        Assert.Equal(Selection.WalkSelected, session.Select(offer, Choice.WalkToYard, Morning));
        Assert.Equal(Selection.Rejected, session.Select(offer, Choice.WalkToYard, Morning));
        Assert.Null(session.Open(Morning, Source.Script));
    }

    [Fact]
    public void C03_StaleResponsesAndStopNeverSelect()
    {
        foreach (var current in new[]
        {
            Morning with { Scope = Binding with { Day = 2 } },
            Morning with { Scope = Binding with { Load = Binding.Instance } },
            Morning with { Scope = Binding with { Instance = Binding.Load } },
            Morning with { Minute = 540 },
            Morning with { Revision = 2, CanWalk = false },
            Morning with { CanWalk = false }
        })
        {
            var session = new DecisionSession(Binding);
            var offer = session.Open(Morning, Source.Script)!;
            Assert.Equal(Selection.Rejected, session.Select(offer, Choice.WalkToYard, current));
        }
        var stopped = new DecisionSession(Binding);
        var pending = stopped.Open(Morning, Source.Script)!;
        stopped.Stop();
        Assert.Equal(Selection.Rejected, stopped.Select(pending, Choice.Stay, Morning));
        Assert.Null(stopped.Open(Morning, Source.Script));
    }

    private static List<Sample> Walk()
    {
        var samples = new List<Sample>();
        void Add(Area area, int y, bool stopped = false) =>
            samples.Add(new Sample(Binding, samples.Count, 480, new Position(area, 320, y),
                stopped, Area.Home));
        for (int y = 192; y <= 512; y += 4)
            Add(Area.Home, y);
        for (int y = 128; y <= 384; y += 4)
            Add(Area.Yard, y);
        Add(Area.Yard, 384, true);
        Add(Area.Yard, 384, true);
        return samples;
    }

    private static Perspective Evaluate(IEnumerable<Sample> samples) =>
        YardTrace.Evaluate(Binding, Source.Fixture, samples, 4);

    [Fact]
    public void C04_SameDestinationDifferentEvidence()
    {
        var walk = Walk();
        var result = Evaluate(walk);
        Assert.Equal(Result.Arrived, result.Result);
        Assert.Equal(Evidence.RouteObserved, result.Evidence);
        var jump = Evaluate(new[] { walk[0], walk[^2] with { Tick = 1 }, walk[^1] with { Tick = 2 } });
        Assert.Equal(Result.Arrived, jump.Result);
        Assert.Equal(Evidence.EndpointOnly, jump.Evidence);
        Assert.Equal(Result.Unknown, Evaluate(walk.SkipLast(1)).Result);
        Assert.Equal(Evidence.EndpointOnly, YardTrace.Evaluate(Binding, Source.Script, walk).Evidence);
    }

    [Fact]
    public void C05_IncompleteOrAmbiguousTrace()
    {
        var walk = Walk();
        Assert.Equal(Evidence.EndpointOnly, Evaluate(walk.Where(s => s.Tick != 10)).Evidence);
        Assert.Equal(Evidence.EndpointOnly, YardTrace.Evaluate(Binding, Source.Script, walk, 4,
            overflow: true).Evidence);
        var entry = walk.FindIndex(s => s.Position.Area == Area.Yard);
        walk[entry] = walk[entry] with { Position = new Position(Area.Yard, 320, 132) };
        Assert.Equal(Evidence.EndpointOnly, Evaluate(walk).Evidence);
        walk[entry] = walk[entry] with { IdentityConfirmed = false };
        Assert.Equal(Result.Unknown, Evaluate(walk).Result);
        Assert.Equal(Result.Interrupted, YardTrace.Evaluate(Binding, Source.Script, walk,
            interrupted: true).Result);
    }

    [Fact]
    public void C06_EndOfTraceIsNotArrivalOrProofOfIntent()
    {
        var result = Evaluate(Walk().Take(30));
        Assert.Equal(Result.NotArrived, result.Result);
        Assert.Equal(Evidence.None, result.Evidence);
        Assert.Equal(Area.Home, result.LastSeen!.Value.Area);
    }

    [Fact]
    public void C07_UnseenVisitDoesNotChangePerspective()
    {
        var walk = Walk();
        // Player stays in Home while Sunny is outside, versus leaving both areas.
        var absent = walk.Select(s => s with { ObserverLocation = s.Position.Area == Area.Home ? Area.Home : null });
        Assert.Equal(Evaluate(walk), Evaluate(absent));
        Assert.Equal(Source.Fixture, Evaluate(walk).Source);
    }
}
