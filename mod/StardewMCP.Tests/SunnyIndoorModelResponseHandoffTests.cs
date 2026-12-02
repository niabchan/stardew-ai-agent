using System;
using System.Collections.Generic;
using StardewMCP.Agent;
using Xunit;

namespace StardewMCP.Tests;

public class SunnyIndoorModelResponseHandoffTests
{
    private const string ChooseFirst = "{\"choice\":\"q1\"}";
    private const string ChooseSecond = "{\"choice\":\"q2\"}";
    private const PendingDisposition Clear = PendingDisposition.NoUnresolvedWork;
    private static readonly SunnyIndoorScope Scope = new(2, "P2", "house", "load");
    private static readonly IndoorIntention Stay = new(IndoorIntent.Stay, null);
    private static readonly IndoorIntention SitB = new(IndoorIntent.Sit, "chair-b");

    [Theory]
    [InlineData("Seating")]
    [InlineData("Television")]
    public void ManualTrialsAAndBSelectOriginalChair(string interestName)
    {
        var interest = Enum.Parse<SunnyIndoorInterest>(interestName);
        var selection = new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit);
        var evidence = new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1);
        var recall = new SunnyIndoorRecall(new SunnyIndoorHistoricalEntry[] { selection, evidence }, new[] { interest });
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing();
        var batch = AssertOpen(session.Observe(facts, Clear));
        var handoff = Create(session, recall);

        Assert.Equal(session.ReadOpenRound()!.Value.Observation.ChoiceFacts, handoff.View.Current.ChoiceFacts);
        Assert.Equal(SunnyPosture.Standing, handoff.View.Current.ChoiceFacts.Posture);
        Assert.Same(recall.History, handoff.View.History);
        Assert.Same(recall.Interests, handoff.View.Interests);
        Assert.Equal(new[] { ("q1", Stay), ("q2", SitB) }, handoff.View.Offers);
        Assert.Same(batch.Intentions[1], handoff.View.Offers[1].Intention);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<(string, IndoorIntention)>)handoff.View.Offers)[1] = ("q2", Stay));
        Assert.Same(batch, session.ReadOpenRound()?.Batch);

        AssertSubmitted(SelectionResult.PostureSelectedNotExecuted, handoff.Complete(ChooseSecond));
        Assert.Null(session.ReadOpenRound());
        Assert.Equal(RoundStatus.Unavailable, session.Observe(facts with { Revision = 13 }, Clear).Status);
        Assert.Null(SunnyIndoorModelResponseHandoff.TryCreate(session));
    }

    [Fact]
    public void ManualTrialCRecordsExplicitStayWithUnknownPending()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing();
        var evidence = new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated);
        var recall = new SunnyIndoorRecall(new[] { evidence }, Array.Empty<SunnyIndoorInterest>());
        AssertOpen(session.Observe(facts, PendingDisposition.Unknown));
        var handoff = Create(session, recall);

        Assert.Equal(("q1", Stay), Assert.Single(handoff.View.Offers));
        Assert.Same(evidence, Assert.Single(handoff.View.History));
        Assert.Empty(handoff.View.Interests);
        Assert.Equal(SunnyPosture.Standing, handoff.View.Current.ChoiceFacts.Posture);
        AssertSubmitted(SelectionResult.StayRecorded, handoff.Complete(ChooseFirst));
        Assert.Equal(RoundStatus.HeldByStay, session.Observe(facts with { Revision = 13 }, Clear).Status);
    }

    [Fact]
    public void VoluntaryStayHoldsAndTheSameHandoffCannotCompleteAgain()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        Assert.Null(SunnyIndoorModelResponseHandoff.TryCreate(session));

        var facts = Standing();
        var batch = AssertOpen(session.Observe(facts, Clear));
        var handoff = Create(session);
        Assert.Equal(new[] { ("q1", Stay), ("q2", SitB) }, handoff.View.Offers);
        Assert.Same(batch, session.ReadOpenRound()?.Batch);

        AssertSubmitted(SelectionResult.StayRecorded, handoff.Complete(ChooseFirst));
        Assert.Equal(new ModelResponseResult(ModelResponseStatus.AlreadyAttempted), handoff.Complete(ChooseSecond));
        Assert.Equal(RoundStatus.HeldByStay, session.Observe(facts with { Revision = 13 }, Clear).Status);
        Assert.Null(SunnyIndoorModelResponseHandoff.TryCreate(session));
    }

    [Fact]
    public void StandUsesTheOriginalCurrentChair()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var seated = Standing() with { Posture = SunnyPosture.Seated, CurrentChair = new("chair-a", true) };
        var batch = AssertOpen(session.Observe(seated, Clear));
        var handoff = Create(session);

        Assert.Equal(new[] { ("q1", Stay), ("q2", new IndoorIntention(IndoorIntent.Stand, "chair-a")) },
            handoff.View.Offers);
        Assert.Same(batch.Intentions[1], handoff.View.Offers[1].Intention);
        AssertSubmitted(SelectionResult.PostureSelectedNotExecuted, handoff.Complete(ChooseSecond));
    }

    [Theory]
    [InlineData(null, "Absent")]
    [InlineData("", "Absent")]
    [InlineData(" \t\r\n", "Absent")]
    [InlineData("\u00a0", "MalformedJson")]
    [InlineData("{\"choice\":\"q1\"", "MalformedJson")]
    [InlineData("```json\n{\"choice\":\"q1\"}\n```", "MalformedJson")]
    [InlineData(ChooseFirst + " done", "MalformedJson")]
    [InlineData(ChooseFirst + " null", "MalformedJson")]
    [InlineData("/* comment */" + ChooseFirst, "MalformedJson")]
    [InlineData("{\"choice\":\"q1\",}", "MalformedJson")]
    [InlineData("{\"choice\":[[]]}", "MalformedJson")]
    [InlineData("[]", "InvalidChoice")]
    [InlineData("\"q1\"", "InvalidChoice")]
    [InlineData("null", "InvalidChoice")]
    [InlineData("true", "InvalidChoice")]
    [InlineData("1", "InvalidChoice")]
    [InlineData("{}", "InvalidChoice")]
    [InlineData("{\"label\":\"q1\"}", "InvalidChoice")]
    [InlineData("{\"Choice\":\"q1\"}", "InvalidChoice")]
    [InlineData("{\"choice\":\"q1\",\"other\":null}", "InvalidChoice")]
    [InlineData("{\"choice\":1}", "InvalidChoice")]
    [InlineData("{\"choice\":true}", "InvalidChoice")]
    [InlineData("{\"choice\":null}", "InvalidChoice")]
    [InlineData("{\"choice\":[]}", "InvalidChoice")]
    [InlineData("{\"choice\":{}}", "InvalidChoice")]
    [InlineData("{\"choice\":\"q1\",\"choice\":\"q1\"}", "InvalidChoice")]
    [InlineData("{\"choice\":\"q1\",\"cho\\u0069ce\":\"q1\"}", "InvalidChoice")]
    [InlineData("{\"choice\":\"Q1\"}", "InvalidChoice")]
    [InlineData("{\"choice\":\" q1 \"}", "InvalidChoice")]
    [InlineData("{\"choice\":\"q3\"}", "InvalidChoice")]
    [InlineData("{\"choice\":\"\\uD800\"}", "InvalidChoice")]
    [InlineData("{\"cho\\uD800ice\":\"q1\"}", "InvalidChoice")]
    [InlineData("{\"choice\":\"\\uDC00\"}", "InvalidChoice")]
    [InlineData("{\"cho\\uDC00ice\":\"q1\"}", "InvalidChoice")]
    public void FailedResponsesLeaveTheBatchOpenAndRecordNoStay(string? response, string status)
    {
        AssertNoSelection(response, Enum.Parse<ModelResponseStatus>(status), Clear);
    }

    [Theory]
    [InlineData(0xD800, true)]
    [InlineData(0xDC00, true)]
    [InlineData(0xD800, false)]
    [InlineData(0xDC00, false)]
    public void LiteralUnpairedSurrogateIsMalformedUnlessOversized(int codeUnit, bool inPropertyName)
    {
        var surrogate = (char)codeUnit;
        var response = inPropertyName
            ? "{\"cho" + surrogate + "ice\":\"q1\"}"
            : "{\"choice\":\"" + surrogate + "\"}";

        AssertNoSelection(response, ModelResponseStatus.MalformedJson, Clear);
        AssertNoSelection(response.PadRight(257), ModelResponseStatus.Oversized, Clear);
    }

    [Fact]
    public void StayOnlyRoundRejectsSecondLabel()
    {
        AssertNoSelection(ChooseSecond, ModelResponseStatus.InvalidChoice, PendingDisposition.Unknown);
    }

    [Fact]
    public void ExactLengthLimitAcceptsJsonWhitespaceAndDecodedNamesAndLabels()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        AssertOpen(session.Observe(Standing(), Clear));
        var response = "\r\n{\"cho\\u0069ce\":\"\\u00712\"}\t".PadRight(256);

        Assert.Equal(256, response.Length);
        AssertSubmitted(SelectionResult.PostureSelectedNotExecuted, Create(session).Complete(response));
    }

    [Fact]
    public void BoundaryLengthWhitespaceIsAbsent()
    {
        AssertNoSelection(new string(' ', 256), ModelResponseStatus.Absent, Clear);
    }

    [Theory]
    [InlineData(ChooseFirst)]
    [InlineData("")]
    public void AboveLimitIsOversizedBeforeParsingOrWhitespaceClassification(string prefix)
    {
        AssertNoSelection(prefix.PadRight(257), ModelResponseStatus.Oversized, Clear);
    }

    [Fact]
    public void LimitCountsUtf16UnitsRatherThanUtf8Bytes()
    {
        var response = "{\"choice\":\"\U0001F600\"}";
        AssertNoSelection(response.PadRight(256), ModelResponseStatus.InvalidChoice, Clear);
        AssertNoSelection(response.PadRight(257), ModelResponseStatus.Oversized, Clear);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExpiredBatchRejectsMappedSelection(bool replaceBatch)
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing();
        var originalBatch = AssertOpen(session.Observe(facts, Clear));
        var handoff = Create(session);
        IndoorOfferBatch? replacement = null;
        if (replaceBatch)
        {
            replacement = AssertOpen(session.Observe(facts with { Revision = 13 }, Clear));
            Assert.NotSame(originalBatch, replacement);
            Assert.Equal(handoff.View.Offers, Create(session).View.Offers);
        }
        else
        {
            Assert.Equal(RoundStatus.Unavailable, session.Observe(null, Clear).Status);
        }

        AssertSubmitted(SelectionResult.Rejected, handoff.Complete(ChooseSecond));
        Assert.Equal(new ModelResponseResult(ModelResponseStatus.AlreadyAttempted), handoff.Complete(ChooseFirst));
        Assert.Same(replacement, session.ReadOpenRound()?.Batch);
    }

    [Fact]
    public void ConsumedBatchRejectsMappedSelection()
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing();
        var batch = AssertOpen(session.Observe(facts, Clear));
        var handoff = Create(session);

        Assert.Equal(SelectionResult.StayRecorded, session.Select(batch, Stay));
        AssertSubmitted(SelectionResult.Rejected, handoff.Complete(ChooseSecond));
        Assert.Null(session.ReadOpenRound());
        Assert.Equal(RoundStatus.HeldByStay, session.Observe(facts with { Revision = 13 }, Clear).Status);
    }

    [Fact]
    public void CompletionBindsToTheOriginatingSession()
    {
        var origin = new SunnyIndoorDecisionSession(Scope);
        var foreign = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing();
        var originBatch = AssertOpen(origin.Observe(facts, Clear));
        var foreignBatch = AssertOpen(foreign.Observe(facts, Clear));
        var handoff = Create(origin);
        var context = Assert.IsType<SunnyIndoorDecisionContext>(SunnyIndoorDecisionContext.TryCreate(origin));

        Assert.Equal(handoff.View.Offers, Create(foreign).View.Offers);
        Assert.NotSame(originBatch, foreignBatch);
        Assert.Equal(SelectionResult.Rejected, context.SubmitScripted(foreign, Stay));
        Assert.Same(foreignBatch, foreign.ReadOpenRound()?.Batch);
        AssertSubmitted(SelectionResult.StayRecorded, handoff.Complete(ChooseFirst));
        Assert.Null(origin.ReadOpenRound());
        Assert.Same(foreignBatch, foreign.ReadOpenRound()?.Batch);
        Assert.Equal(RoundStatus.HeldByStay, origin.Observe(facts with { Revision = 13 }, Clear).Status);
        AssertOpen(foreign.Observe(facts with { Revision = 13 }, Clear));
    }

    private static void AssertNoSelection(string? response, ModelResponseStatus status, PendingDisposition pending)
    {
        var session = new SunnyIndoorDecisionSession(Scope);
        var facts = Standing();
        var batch = AssertOpen(session.Observe(facts, pending));
        var handoff = Create(session);

        Assert.Equal(new ModelResponseResult(status), handoff.Complete(response));
        Assert.Same(batch, session.ReadOpenRound()?.Batch);
        Assert.Equal(new ModelResponseResult(ModelResponseStatus.AlreadyAttempted), handoff.Complete(ChooseFirst));
        Assert.Same(batch, session.ReadOpenRound()?.Batch);
        AssertOpen(session.Observe(facts with { Revision = 13 }, pending));
    }

    private static void AssertSubmitted(SelectionResult selection, ModelResponseResult result)
        => Assert.Equal(new ModelResponseResult(ModelResponseStatus.Submitted, selection), result);

    private static IndoorOfferBatch AssertOpen(IndoorRound round)
    {
        Assert.Equal(RoundStatus.Open, round.Status);
        return Assert.IsType<IndoorOfferBatch>(round.Batch);
    }

    private static SunnyIndoorModelResponseHandoff Create(SunnyIndoorDecisionSession session, SunnyIndoorRecall? recall = null)
        => Assert.IsType<SunnyIndoorModelResponseHandoff>(SunnyIndoorModelResponseHandoff.TryCreate(session, recall));

    private static SunnyIndoorFacts Standing() => new(Scope, Indoors: true, Revision: 12, Fresh: true,
        InTransition: false, WorldReady: true, InteractionReady: true, FarmDay: 1, Clock: 600, MorningCue: false,
        Posture: SunnyPosture.Standing, CurrentChair: new(null, false), CandidateChairId: "chair-b",
        CandidateChair: new(true, true));
}
