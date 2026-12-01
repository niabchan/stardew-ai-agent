using System;
using System.Collections.Generic;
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

    private const PendingDisposition Clear = PendingDisposition.NoUnresolvedWork;

    [Fact]
    public void ContextStayHoldsDespiteRecallAndDescriptiveChanges()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(10);
        Assert.Null(SunnyIndoorDecisionContext.TryCreate(session));
        Open(session.Observe(facts, Clear), Stay, SitA);
        var context = ReadContext(session, Interest(SunnyIndoorInterest.Seating), Stay, SitA);

        Assert.Equal(SelectionResult.StayRecorded, context.SubmitScripted(session, Stay));
        var alternate = Interest(SunnyIndoorInterest.Television);
        Assert.Null(SunnyIndoorDecisionContext.TryCreate(session, alternate));
        AssertNoBatch(RoundStatus.HeldByStay,
            session.Observe(facts with { Revision = 11, FarmDay = 2, Clock = 900, MorningCue = true }, Clear));
        Assert.Null(SunnyIndoorDecisionContext.TryCreate(session, alternate));
        Assert.Null(SunnyIndoorDecisionContext.TryCreate(session, Interest(SunnyIndoorInterest.Seating)));
    }

    [Fact]
    public void ContextReadsTheReplacementObservationAndOffersWithoutStartingARound()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(10);
        Open(session.Observe(facts, Clear), Stay, SitA);
        Assert.Equal(SelectionResult.StayRecorded, ReadContext(session, null, Stay, SitA).SubmitScripted(session, Stay));
        AssertNoBatch(RoundStatus.HeldByStay, session.Observe(facts with { Revision = 11 }, Clear));

        var changed = facts with { Revision = 12, CandidateChairId = "B", FarmDay = 3, Clock = 800, MorningCue = true };
        var batch = Open(session.Observe(changed, Clear), Stay, SitB);
        var plain = ReadContext(session, null, Stay, SitB);
        var recalled = ReadContext(session, Interest(SunnyIndoorInterest.Seating), Stay, SitB);

        var round = session.ReadOpenRound() ?? throw new InvalidOperationException("Expected an open round.");
        Assert.Same(batch, round.Batch);
        Assert.Equal(12, round.Observation.Revision);
        Assert.Equal(new SunnyIndoorCurrentView(3, 800, true, true, true, changed.Tv, round.Observation.ChoiceFacts),
            plain.View.Current);
        Assert.Equal("B", plain.View.Current.ChoiceFacts.CandidateChairId);
        Assert.Equal(plain.View.Current, recalled.View.Current);
        Assert.Equal(plain.View.Offers, recalled.View.Offers);
        Assert.Equal(SelectionResult.StayRecorded, recalled.SubmitScripted(session, Stay));
        Assert.Equal(SelectionResult.Rejected, plain.SubmitScripted(session, SitB));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContextInterestsLeaveBothScriptedChoicesAvailable(bool swapInterests)
    {
        var facts = Standing(12) with { CandidateChairId = "B" };
        var staySession = new SunnyIndoorDecisionSession(Scope);
        var sitSession = new SunnyIndoorDecisionSession(Scope);
        Open(staySession.Observe(facts, Clear), Stay, SitB);
        Open(sitSession.Observe(facts, Clear), Stay, SitB);
        var seating = Interest(SunnyIndoorInterest.Seating);
        var television = Interest(SunnyIndoorInterest.Television);
        var stay = ReadContext(staySession, swapInterests ? television : seating, Stay, SitB);
        var alternative = ReadContext(staySession, swapInterests ? seating : television, Stay, SitB);
        var sit = ReadContext(sitSession, swapInterests ? seating : television, Stay, SitB);

        Assert.Equal(alternative.View.Interests, sit.View.Interests);
        Assert.NotEqual(Assert.Single(stay.View.Interests), Assert.Single(alternative.View.Interests));
        Assert.Equal(stay.View.Current, alternative.View.Current);
        Assert.Equal(stay.View.Offers, alternative.View.Offers);
        Assert.Equal(stay.View.Current, sit.View.Current);
        Assert.Equal(SelectionResult.StayRecorded, stay.SubmitScripted(staySession, Stay));
        Assert.Equal(SelectionResult.PostureSelectedNotExecuted, sit.SubmitScripted(sitSession, SitB));
    }

    [Fact]
    public void ContextRequiresSeparateHistoricalPostureEvidence()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        Open(session.Observe(Standing(12) with { CandidateChairId = "B" }, Clear), Stay, SitB);
        var selection = new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit);
        var evidence = new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1);
        var selected = ReadContext(session, Recall(selection), Stay, SitB);
        var observed = ReadContext(session, Recall(selection, evidence), Stay, SitB);

        Assert.Same(selection, Assert.Single(selected.View.History));
        Assert.Equal(SunnyHistoricalSelectionDisposition.SelectedNotExecuted, selection.Disposition);
        Assert.Collection(observed.View.History, entry => Assert.Same(selection, entry), entry => Assert.Same(evidence, entry));
        Assert.Equal(SunnyPosture.Standing, observed.View.Current.ChoiceFacts.Posture);
        Assert.Equal(selected.View.Current, observed.View.Current);
        Assert.Equal(selected.View.Offers, observed.View.Offers);
    }

    [Fact]
    public void ContextDescribesTvUnavailabilityWithoutOfferingTv()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(12) with { CandidateChairId = "B", Tv = new(false, null) };
        Open(session.Observe(facts, Clear), Stay, SitB);
        var context = ReadContext(session, Interest(SunnyIndoorInterest.Television), Stay, SitB);

        Assert.Equal(SunnyIndoorInterest.Television, Assert.Single(context.View.Interests));
        Assert.Equal(SunnyTvAvailability.Unavailable, context.View.Current.ChoiceFacts.TvAvailability);
        Assert.Equal(facts.Tv, context.View.Current.Tv);
        Assert.Equal(SelectionResult.Rejected, context.SubmitScripted(session, new((IndoorIntent)(-1), null)));
        Assert.Equal(SelectionResult.StayRecorded, context.SubmitScripted(session, Stay));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContextHistoricalSeatingCannotClearPendingOrReleaseStay(bool unresolved)
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(12) with { CandidateChairId = "B" };
        var pending = unresolved ? PendingDisposition.Unresolved : PendingDisposition.Unknown;
        var recall = Recall(new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated));
        Open(session.Observe(facts, pending), Stay);
        var context = ReadContext(session, recall, Stay);

        Assert.Equal(SunnyPosture.Standing, context.View.Current.ChoiceFacts.Posture);
        Assert.Equal(SelectionResult.Rejected, context.SubmitScripted(session, SitB));
        Assert.Equal(SelectionResult.StayRecorded, context.SubmitScripted(session, Stay));
        AssertNoBatch(RoundStatus.HeldByStay, session.Observe(facts with { Revision = 13 }, Clear));
        Assert.Null(SunnyIndoorDecisionContext.TryCreate(session, recall));
    }

    [Theory]
    [InlineData("newer")]
    [InlineData("missing")]
    [InlineData("replay")]
    [InlineData("conflict")]
    [InlineData("older")]
    [InlineData("foreign")]
    [InlineData("nonfresh")]
    public void ContextExpiresOnAnySubsequentObservation(string nextSample)
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(20) with { CandidateChairId = "B" };
        Open(session.Observe(facts, Clear), Stay, SitB);
        var original = ReadContext(session, null, Stay, SitB);
        var next = nextSample switch
        {
            "newer" => facts with { Revision = 21, Clock = 800 },
            "missing" => null,
            "replay" => facts with { },
            "conflict" => facts with { Clock = 900 },
            "older" => facts with { Revision = 19 },
            "foreign" => facts with { Revision = 21, Scope = Scope with { LoadId = "other" } },
            "nonfresh" => facts with { Revision = 21, Fresh = false },
            _ => throw new ArgumentOutOfRangeException(nameof(nextSample))
        };

        var round = session.Observe(next, Clear);
        Assert.Equal(SelectionResult.Rejected, original.SubmitScripted(session, SitB));
        Assert.Equal(600, original.View.Current.Clock);
        Assert.Equal<IndoorIntention>(new[] { Stay, SitB }, original.View.Offers);
        if (nextSample == "newer")
        {
            Open(round, Stay, SitB);
            Assert.Equal(800, ReadContext(session, null, Stay, SitB).View.Current.Clock);
        }
        else
        {
            AssertNoBatch(RoundStatus.Unavailable, round);
            Assert.Null(SunnyIndoorDecisionContext.TryCreate(session));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContextSubmissionsShareBatchLifetimeAndRejectForeignBatches(bool sit)
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var other = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing(20) with { CandidateChairId = "B" };
        Open(session.Observe(facts, Clear), Stay, SitB);
        Open(other.Observe(facts, Clear), Stay, SitB);
        var own = ReadContext(session, null, Stay, SitB);
        var sibling = ReadContext(session, null, Stay, SitB);
        var foreign = ReadContext(other, null, Stay, SitB);

        Assert.Equal(own.View.Current, foreign.View.Current);
        Assert.Equal(own.View.Offers, foreign.View.Offers);
        Assert.Equal(SelectionResult.Rejected, foreign.SubmitScripted(session, Stay));
        Assert.Equal(sit ? SelectionResult.PostureSelectedNotExecuted : SelectionResult.StayRecorded,
            own.SubmitScripted(session, sit ? SitB : Stay));
        Assert.Equal(SelectionResult.Rejected, own.SubmitScripted(session, sit ? SitB : Stay));
        Assert.Equal(SelectionResult.Rejected, sibling.SubmitScripted(session, Stay));
        Assert.Null(SunnyIndoorDecisionContext.TryCreate(session));
        if (sit)
        {
            AssertNoBatch(RoundStatus.Unavailable, session.Observe(facts with { Revision = 21 }, Clear));
            Assert.Null(SunnyIndoorDecisionContext.TryCreate(session));
        }
    }

    [Fact]
    public void ContextPreservesUnknownsAndSnapshotsBoundedRecallInOrder()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        Open(session.Observe(new(Scope, Indoors: true, Revision: 1, Fresh: true, InTransition: false), Clear), Stay);
        var empty = ReadContext(session, Recall(), Stay).View;
        var current = empty.Current;

        Assert.Empty(empty.History);
        Assert.Empty(empty.Interests);
        Assert.Null(current.FarmDay);
        Assert.Null(current.Clock);
        Assert.Null(current.MorningCue);
        Assert.Null(current.WorldReady);
        Assert.Null(current.InteractionReady);
        Assert.Equal(default, current.Tv);
        Assert.Equal(new SunnyIndoorChoiceFacts(SunnyReadiness.Unknown, SunnyPosture.Unknown, default, null,
            default, SunnyWeather.Unknown, SunnyTvAvailability.Unknown), current.ChoiceFacts);

        SunnyIndoorHistoricalEntry[] history =
        {
            new SunnyIndoorHistoricalEntry.Observation(3, 10, SunnyWeather.Unknown, SunnyPosture.Unknown),
            new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit),
            new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1),
            new SunnyIndoorHistoricalEntry.Observation(0, 5, SunnyWeather.Rain, SunnyPosture.Standing, 1)
        };
        var interests = new[] { SunnyIndoorInterest.Television, SunnyIndoorInterest.Seating };
        var expectedHistory = (SunnyIndoorHistoricalEntry[])history.Clone();
        var expectedInterests = (SunnyIndoorInterest[])interests.Clone();
        var recall = new SunnyIndoorRecall(history, interests);
        var context = ReadContext(session, recall, Stay).View;

        history[0] = history[1];
        interests[0] = interests[1];
        Assert.Equal<SunnyIndoorHistoricalEntry>(expectedHistory, context.History);
        Assert.Equal<SunnyIndoorInterest>(expectedInterests, context.Interests);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<SunnyIndoorHistoricalEntry>)context.History)[0] = history[0]);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<SunnyIndoorInterest>)context.Interests)[0] = interests[0]);

        Assert.Throws<ArgumentException>("history", () =>
            Recall(history[0], history[1], history[2], history[3], history[0]));
        Assert.Throws<ArgumentException>("interests", () =>
            new SunnyIndoorRecall(history, new[] { interests[0], interests[1], interests[0] }));
    }

    private static SunnyIndoorDecisionContext ReadContext(SunnyIndoorDecisionSession session, SunnyIndoorRecall? recall,
        params IndoorIntention[] offers)
    {
        var context = Assert.IsType<SunnyIndoorDecisionContext>(SunnyIndoorDecisionContext.TryCreate(session, recall));
        Assert.Equal<IndoorIntention>(offers, context.View.Offers);
        return context;
    }

    private static SunnyIndoorRecall Interest(SunnyIndoorInterest interest) =>
        new(Array.Empty<SunnyIndoorHistoricalEntry>(), new[] { interest });

    private static SunnyIndoorRecall Recall(params SunnyIndoorHistoricalEntry[] history) =>
        new(history, Array.Empty<SunnyIndoorInterest>());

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
