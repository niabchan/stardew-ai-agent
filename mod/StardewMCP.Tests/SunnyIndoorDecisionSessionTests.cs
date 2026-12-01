using StardewMCP.Agent;
using Xunit;

namespace StardewMCP.Tests;

public class SunnyIndoorDecisionSessionTests
{
    private static readonly SunnyIndoorScope Scope = new(2, "P2", "house", "load");
    private static readonly IndoorIntention Stay = new(IndoorIntent.Stay, null);
    private static readonly IndoorIntention SitA = new(IndoorIntent.Sit, "A");
    private static readonly IndoorIntention SitB = new(IndoorIntent.Sit, "B");
    private static readonly IndoorIntention StandA = new(IndoorIntent.Stand, "A");

    [Fact]
    public void StayHoldsAcrossEquivalentFactsAndGapThenRetiresOnChairChange()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var r10 = Standing(10);
        const PendingDisposition clear = PendingDisposition.NoUnresolvedWork;

        var initial = Open(session.Observe(r10, clear), Stay, SitA);
        Assert.Equal(SelectionResult.StayRecorded, session.Select(initial, Stay));
        Assert.Equal(SelectionResult.Rejected, session.Select(initial, Stay));

        var r11 = r10 with { Revision = 11, FarmDay = 2, Clock = 900, MorningCue = true };
        AssertNoBatch(RoundStatus.HeldByStay, session.Observe(r11, clear));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(null, clear));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(r11, clear));
        AssertNoBatch(RoundStatus.HeldByStay, session.Observe(r11 with { Revision = 12 }, clear));

        var changed = Open(session.Observe(r10 with { Revision = 13, CandidateChairId = "B" }, clear), Stay, SitB);
        var returned = Open(session.Observe(r10 with { Revision = 14 }, clear), Stay, SitA);
        Assert.Equal(SelectionResult.Rejected, session.Select(changed, SitB));
        Assert.Equal(SelectionResult.Rejected, session.Select(returned, SitB));
        Assert.Equal(SelectionResult.PostureSelectedNotExecuted, session.Select(returned, SitA));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(r10 with { Revision = 15 }, clear));
        Assert.Equal(SelectionResult.Rejected, session.Select(returned, SitA));
    }

    [Fact]
    public void ConflictReplayOlderAndForeignLoadCannotAdvanceTheSession()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var r20 = Standing(20);
        var initial = Open(session.Observe(r20), Stay);
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(r20 with { Clock = 900 }));
        Assert.Equal(SelectionResult.Rejected, session.Select(initial, Stay));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(r20 with { }));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(r20 with { Revision = 19 }));

        var r21 = r20 with { Revision = 21 };
        var current = Open(session.Observe(r21), Stay);
        var otherScope = Scope with { LoadId = "other" };
        var foreign = r20 with { Scope = otherScope, Revision = 100 };
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(foreign));
        Assert.Equal(SelectionResult.Rejected, session.Select(current, Stay));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(r21));
        Open(session.Observe(r21 with { Revision = 22 }), Stay);

        var other = new SunnyIndoorDecisionSession(otherScope);
        var otherBatch = Open(other.Observe(foreign with { Revision = 0 }), Stay);
        Assert.Equal(SelectionResult.Rejected, other.Select(current, Stay));
        Assert.Equal(SelectionResult.StayRecorded, other.Select(otherBatch, Stay));
    }

    [Fact]
    public void UncertainPendingSuppressesPostureUntilSuppliedClearanceAndStandEndsSession()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var seated = Standing(30) with
        {
            Posture = SunnyPosture.Seated,
            CurrentChair = new("A", true)
        };

        var unknown = Open(session.Observe(seated), Stay);
        var unresolved = Open(session.Observe(seated with { Revision = 31 }, PendingDisposition.Unresolved), Stay);
        Assert.Equal(SelectionResult.Rejected, session.Select(unknown, Stay));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(seated with { Revision = 99, Fresh = false }));
        Assert.Equal(SelectionResult.Rejected, session.Select(unresolved, Stay));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(seated with { Revision = 31 }));

        var cleared = Open(session.Observe(seated with { Revision = 32 }, PendingDisposition.NoUnresolvedWork), Stay, StandA);
        Assert.Equal(SelectionResult.PostureSelectedNotExecuted, session.Select(cleared, StandA));
        Assert.Equal(SelectionResult.Rejected, session.Select(cleared, Stay));
        AssertNoBatch(RoundStatus.Unavailable,
            session.Observe(seated with { Revision = 33 }, PendingDisposition.NoUnresolvedWork));
        Assert.Equal(SelectionResult.Rejected, session.Select(cleared, StandA));
    }

    [Fact]
    public void ReplacementStayHoldsThroughPendingChangesAndAnUnusableSample()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var a = Standing(1);
        Assert.Equal(SelectionResult.StayRecorded, session.Select(Open(session.Observe(a), Stay), Stay));

        var b = a with { Revision = 2, CandidateChairId = "B" };
        var replacement = Open(session.Observe(b, PendingDisposition.Unresolved), Stay);
        Assert.Equal(SelectionResult.StayRecorded, session.Select(replacement, Stay));
        AssertNoBatch(RoundStatus.HeldByStay,
            session.Observe(b with { Revision = 3 }, PendingDisposition.NoUnresolvedWork));
        AssertNoBatch(RoundStatus.Unavailable, session.Observe(a with { Revision = 100, InTransition = true }));
        AssertNoBatch(RoundStatus.HeldByStay, session.Observe(b with { Revision = 4 }));
        AssertNoBatch(RoundStatus.HeldByStay,
            session.Observe(b with { Revision = 5 }, PendingDisposition.Unresolved));
    }

    [Fact]
    public void EqualBatchesAndNonmembersAreRejectedWithoutConsumingTheCurrentBatch()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var other = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(1);
        const PendingDisposition clear = PendingDisposition.NoUnresolvedWork;
        var foreign = Open(other.Observe(facts, clear), Stay, SitA);
        var current = Open(session.Observe(facts, clear), Stay, SitA);
        var copy = current with { };

        Assert.Equal(current, copy);
        Assert.Equal(SelectionResult.Rejected, session.Select(copy, Stay));
        Assert.Equal(SelectionResult.Rejected, session.Select(foreign, Stay));
        Assert.Equal(SelectionResult.Rejected, session.Select(current, new(IndoorIntent.Stay, "A")));
        Assert.Equal(SelectionResult.Rejected, session.Select(current, StandA));
        Assert.Equal(SelectionResult.Rejected, session.Select(current, new(IndoorIntent.Sit, "a")));
        Assert.Equal(SelectionResult.StayRecorded, session.Select(current, Stay));
        Assert.Equal(SelectionResult.Rejected, session.Select(current, SitA));
    }

    private static SunnyIndoorFacts Standing(long revision) => new(Scope, Indoors: true,
        Revision: revision, Fresh: true, InTransition: false, WorldReady: true, InteractionReady: true,
        FarmDay: 1, Clock: 600, MorningCue: false, Posture: SunnyPosture.Standing,
        CurrentChair: new(null, false), CandidateChairId: "A", CandidateChair: new(true, true));

    private static IndoorOfferBatch Open(IndoorRound round, params IndoorIntention[] intentions)
    {
        Assert.Equal(RoundStatus.Open, round.Status);
        var batch = Assert.IsType<IndoorOfferBatch>(round.Batch);
        Assert.Equal<IndoorIntention>(intentions, batch.Intentions);
        return batch;
    }

    private static void AssertNoBatch(RoundStatus status, IndoorRound round)
    {
        Assert.Equal(status, round.Status);
        Assert.Null(round.Batch);
    }
}
