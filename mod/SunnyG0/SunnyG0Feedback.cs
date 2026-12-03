using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StardewMCP.Agent;

namespace SunnyG0;

internal enum FeedbackDisposition { None, CancelledBeforeAttempt, Unresolved, Matched }

internal readonly record struct SyntheticPostureSample(SunnyIndoorFacts? Facts, PendingDisposition Pending);
internal sealed record SyntheticStandAttempt(int Id, IndoorIntention Selection, SunnyIndoorScope Scope, long Revision);
internal sealed record SyntheticSitAttempt(int Id, IndoorIntention Selection, SunnyIndoorScope Scope, long Revision);

// Execution mutates an isolated fixture. The observer reads that fixture and its
// pending ledger separately; the execution acknowledgement carries no posture.
internal class SyntheticPostureWorld
{
    private SunnyIndoorFacts facts;
    private bool pending;
    private static readonly SunnyWeather[] WeatherEvents = { SunnyWeather.Rain, SunnyWeather.Sunny };
    private int weatherChanges;
    private readonly string? furnitureId;
    private readonly SunnyAffordance furniture;

    public SyntheticPostureWorld(SunnyIndoorFacts initial)
    {
        facts = initial;
        furnitureId = initial.CandidateChairId;
        furniture = initial.CandidateChair;
    }

    public void AdvanceEquivalentSample() => facts = facts with { Revision = facts.Revision + 1 };

    public bool TryAdvanceWeather()
    {
        if (weatherChanges == WeatherEvents.Length)
            return false;

        facts = facts with { Revision = facts.Revision + 1, Weather = WeatherEvents[weatherChanges++] };
        return true;
    }

    public virtual bool AttemptStand(SyntheticStandAttempt attempt)
    {
        if (pending || attempt.Scope != facts.Scope || attempt.Revision != facts.Revision ||
            facts.Posture != SunnyPosture.Seated || facts.CurrentChair.Present != true ||
            attempt.Selection != new IndoorIntention(IndoorIntent.Stand, facts.CurrentChair.Id))
            return false;

        pending = true;
        facts = facts with
        {
            Revision = facts.Revision + 1,
            Posture = SunnyPosture.Standing,
            IsSitting = false,
            CurrentChair = new(null, false),
            CandidateChairId = furnitureId,
            CandidateChair = furniture
        };
        pending = false;
        return true;
    }

    public virtual SyntheticPostureSample Read() => new(facts,
        pending ? PendingDisposition.Unresolved : PendingDisposition.NoUnresolvedWork);

    public virtual bool AttemptSit(SyntheticSitAttempt attempt)
    {
        if (pending || attempt.Scope != facts.Scope || attempt.Revision != facts.Revision ||
            attempt.Selection != new IndoorIntention(IndoorIntent.Sit, facts.CandidateChairId))
            return false;

        pending = true;
        facts = facts with
        {
            Revision = facts.Revision + 1,
            Posture = SunnyPosture.Seated,
            IsSitting = true,
            CurrentChair = new(facts.CandidateChairId, true),
            CandidateChairId = null,
            CandidateChair = default
        };
        pending = false;
        return true;
    }
}

internal sealed record FeedbackResult(
    RequestResult First, RoundStatus? InitialRound = null, FeedbackDisposition Feedback = FeedbackDisposition.None,
    SyntheticSitAttempt? Attempt = null, bool? Acknowledged = null, SunnyIndoorObservation? Observed = null,
    PendingDisposition? ObservedPending = null, SunnyIndoorRecall? Recall = null,
    RoundStatus? SuccessorRound = null, RequestResult? Second = null)
{
    public RequestStatus Status => Second?.Status ?? (Feedback switch
    {
        FeedbackDisposition.Unresolved => RequestStatus.FeedbackUnresolved,
        FeedbackDisposition.CancelledBeforeAttempt => RequestStatus.Cancelled,
        _ => First.Status
    });

    public IEnumerable<string> Diagnostics
    {
        get
        {
            if (InitialRound is { } initial)
                yield return $"episode=1 revision=9 round={initial}";
            yield return $"decision=1 {First.Diagnostic}";
            if (Attempt is { } attempt)
                yield return $"synthetic_attempt={attempt.Id} episode=1 revision={attempt.Revision} intention=SIT target=chair-b ack={Acknowledged}";
            if (Observed is { } observed)
            {
                var target = observed.ChoiceFacts.CurrentChair.Id switch
                {
                    "synthetic-chair-a" => "chair-a",
                    "synthetic-chair-b" => "chair-b",
                    _ => "unknown"
                };
                yield return $"observed_revision={observed.Revision} posture={observed.ChoiceFacts.Posture} chair={target}";
            }
            if (ObservedPending is { } pending)
                yield return $"observed_pending={pending}";
            yield return $"feedback={Feedback} status={Status}";
            if (SuccessorRound is { } successor)
                yield return $"episode=2 predecessor=1 revision=10 round={successor}";
            if (Second is { } second)
                yield return $"decision=2 {second.Diagnostic}";
            yield return $"local_attempts={First.Attempts + (Second?.Attempts ?? 0)} synthetic_attempts={(Attempt is null ? 0 : 1)}";
        }
    }
}

internal sealed partial class SunnyG0Request
{
    internal static bool IsFeedbackMode(string[] args) =>
        args.Length == 1 && string.Equals(args[0], "--live-feedback-once", StringComparison.Ordinal);

    internal async Task<FeedbackResult> RunFeedbackAsync(
        SyntheticPostureWorld world, Func<string?> readCredential, SunnyIndoorRecall recall,
        CancellationToken cancellation = default)
    {
        const string chair = "synthetic-chair-b";
        RoundStatus initialRound;
        SyntheticPostureSample initial;
        IndoorOfferBatch? batch;
        SunnyIndoorModelResponseHandoff? firstHandoff;
        lock (sessionLock)
        {
            if (started)
                return new(new(RequestStatus.AlreadyRun));
            started = true;
            initial = world.Read();
            var round = session.Observe(initial.Facts, initial.Pending);
            initialRound = round.Status;
            batch = round.Batch;
            firstHandoff = batch?.Revision == 9 && batch.Intentions.Contains(new IndoorIntention(IndoorIntent.Sit, chair)) &&
                recall.History.Count == 2 && recall.History[0] is { SourceKey: 1, SourceRevision: 7 } &&
                recall.History[1] is { SourceKey: 2, SourceRevision: 8 }
                ? SunnyIndoorModelResponseHandoff.TryCreate(session, recall) : null;
        }

        var first = await SendAsync(firstHandoff, readCredential, cancellation).ConfigureAwait(false);
        var result = new FeedbackResult(first, initialRound);
        if (first.Intention != IndoorIntent.Sit)
            return result;

        var selection = new SunnyIndoorHistoricalEntry.Selection(3, batch!.Revision, SunnyHistoricalPostureIntention.Sit);
        var history = recall.History.Append(selection);
        result = result with { Recall = new SunnyIndoorRecall(history, recall.Interests) };
        var current = world.Read();
        if (cancellation.IsCancellationRequested)
            return result with { Feedback = FeedbackDisposition.CancelledBeforeAttempt };

        // A same-revision sample must still match the admitted fresh fixture and clearance.
        if (current != initial)
            return result with { Feedback = FeedbackDisposition.Unresolved };

        var sit = firstHandoff!.View.Offers[1].Intention;
        if (cancellation.IsCancellationRequested)
            return result with { Feedback = FeedbackDisposition.CancelledBeforeAttempt };

        var attempt = new SyntheticSitAttempt(1, sit, batch.Scope, batch.Revision);
        var acknowledged = world.AttemptSit(attempt);
        var feedback = world.Read();
        var observed = ProjectFeedback(batch, feedback);
        result = result with
        {
            Attempt = attempt, Acknowledged = acknowledged, Observed = observed, ObservedPending = feedback.Pending
        };
        if (!MatchesFeedback(batch, sit, feedback, observed))
            return result with { Feedback = FeedbackDisposition.Unresolved };

        var updatedRecall = new SunnyIndoorRecall(history.Append(
            new SunnyIndoorHistoricalEntry.ObservedPosture(4, observed!.Revision, SunnyObservedPosture.Seated,
                selection.SourceKey)), recall.Interests);
        result = result with { Feedback = FeedbackDisposition.Matched, Recall = updatedRecall };
        if (cancellation.IsCancellationRequested)
            return result with { Second = new(RequestStatus.Cancelled) };

        // The original session owns its terminal state and all its handoffs.
        // Episode 2 is scoped to the independently observed successor revision.
        SunnyIndoorModelResponseHandoff? successorHandoff;
        RoundStatus successorRound;
        lock (sessionLock)
        {
            var successor = new SunnyIndoorDecisionSession(batch.Scope);
            successorRound = successor.Observe(feedback.Facts, feedback.Pending).Status;
            successorHandoff = SunnyIndoorModelResponseHandoff.TryCreate(successor, updatedRecall);
        }

        var second = await SendAsync(successorHandoff, readCredential, cancellation).ConfigureAwait(false);
        return result with { SuccessorRound = successorRound, Second = second };
    }

    private static SunnyIndoorObservation? ProjectFeedback(IndoorOfferBatch batch, SyntheticPostureSample feedback) =>
        feedback.Facts is { } facts ? SunnyIndoorObservation.Project(batch.Scope, facts) : null;

    private static bool MatchesFeedback(IndoorOfferBatch batch, IndoorIntention intention,
        SyntheticPostureSample feedback, SunnyIndoorObservation? observed)
    {
        if (observed is not { ChoiceFacts.ReadyForInteraction: true } ||
            observed.Revision != batch.Revision + 1 || feedback.Pending != PendingDisposition.NoUnresolvedWork)
            return false;

        return intention.Intent == IndoorIntent.Sit
            ? observed.ChoiceFacts.Posture == SunnyPosture.Seated &&
              observed.ChoiceFacts.CurrentChair == new SunnyChair(intention.ChairId, true)
            : observed.ChoiceFacts.Posture == SunnyPosture.Standing &&
              observed.ChoiceFacts.CurrentChair == new SunnyChair(null, false);
    }
}
