using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StardewMCP.Agent;

namespace SunnyG0;

internal sealed record BoundedLifeResult(RequestStatus Status, IReadOnlyList<string> Diagnostics,
    IReadOnlyList<SunnyIndoorHistoricalEntry> History, int LocalAttempts, int SyntheticAttempts);

internal sealed partial class SunnyG0Request
{
    private const int MaxLifeDecisions = 3;

    internal static bool IsBoundedLifeMode(string[] args) =>
        args.Length == 1 && string.Equals(args[0], "--live-bounded-life", StringComparison.Ordinal);

    internal async Task<BoundedLifeResult> RunBoundedLifeAsync(
        SyntheticPostureWorld world, Func<string?> readCredential, SunnyIndoorRecall seed,
        CancellationToken cancellation = default)
    {
        var trace = new List<string>();
        var history = new List<SunnyIndoorHistoricalEntry>();
        int sends = 0, attempts = 0, episode = 1;
        BoundedLifeResult Stop(RequestStatus status, string reason)
        {
            trace.Add($"stop={reason} status={status} local_attempts={sends} synthetic_attempts={attempts}");
            return new(status, trace.AsReadOnly(), history.AsReadOnly(), sends, attempts);
        }

        lock (sessionLock)
        {
            if (started)
                return Stop(RequestStatus.AlreadyRun, "already_run");
            started = true;
        }

        if (cancellation.IsCancellationRequested)
            return Stop(RequestStatus.Cancelled, "before_initial_observation");

        var sample = world.Read();
        const string chair = "synthetic-chair-b";
        if (sample.Facts is not { Revision: 9, Weather: SunnyWeather.Unknown } initial ||
            !IsReadySample(sample, initial.Scope) ||
            SunnyIndoorObservation.Project(initial.Scope, initial)!.ChoiceFacts is not
            {
                Posture: SunnyPosture.Standing, CandidateChairId: chair,
                CandidateChair: { Available: true, Reachable: true }
            } ||
            seed.History.Count != 2 ||
            seed.History[0] is not SunnyIndoorHistoricalEntry.Selection
                { SourceKey: 1, SourceRevision: 7, Intention: SunnyHistoricalPostureIntention.Sit } ||
            seed.History[1] is not SunnyIndoorHistoricalEntry.ObservedPosture
                { SourceKey: 2, SourceRevision: 8, RelatedSelectionKey: 1, Posture: SunnyObservedPosture.Seated })
            return Stop(RequestStatus.NoOpenRound, "invalid_initial_fixture");

        history.AddRange(seed.History);
        var currentSession = session;
        var scope = initial.Scope;
        // Each continuation consumes one fixed weather pair or one independently verified effect.
        for (var decision = 1; decision <= MaxLifeDecisions; decision++)
        {
            if (cancellation.IsCancellationRequested)
                return Stop(RequestStatus.Cancelled, "before_decision");

            // A round is reachable only with complete pairs. Unresolved and final selections
            // stay in the trace, and never reach this projection.
            var recall = new SunnyIndoorRecall(history.TakeLast(4), seed.Interests);
            IndoorRound round;
            SunnyIndoorModelResponseHandoff? handoff;
            lock (sessionLock)
            {
                round = currentSession.Observe(sample.Facts, sample.Pending);
                handoff = SunnyIndoorModelResponseHandoff.TryCreate(currentSession, recall);
            }

            RecordObservation(trace, episode, sample, round.Status);
            trace.Add($"episode={episode} recall_keys={string.Join(",", recall.History.Select(entry => entry.SourceKey))}");
            var result = await SendAsync(handoff, readCredential, cancellation).ConfigureAwait(false);
            sends += result.Attempts;
            trace.Add($"decision={decision} episode={episode} {result.Diagnostic}");
            if (result.Status != RequestStatus.Accepted)
                return Stop(result.Status, "decision_failed");

            var batch = round.Batch!;
            IndoorIntention? posture = null;
            if (result.Session == SelectionResult.PostureSelectedNotExecuted)
            {
                posture = handoff!.View.Offers[1].Intention;
                var selection = posture.Intent == IndoorIntent.Sit
                    ? SunnyHistoricalPostureIntention.Sit : SunnyHistoricalPostureIntention.Stand;
                history.Add(new SunnyIndoorHistoricalEntry.Selection(history.Count + 1, batch.Revision, selection));
                trace.Add($"recall_key={history.Count} kind=Selection revision={batch.Revision} intention={selection} disposition=SelectedNotExecuted");
            }

            if (decision == MaxLifeDecisions)
                return Stop(RequestStatus.Accepted, "decision_limit");

            if (cancellation.IsCancellationRequested)
                return Stop(RequestStatus.Cancelled, "before_continuation");

            if (posture is null)
            {
                world.AdvanceEquivalentSample();
                var equivalent = world.Read();
                var facts = sample.Facts!;
                var expectedEquivalent = facts with { Revision = batch.Revision + 1 };
                if (cancellation.IsCancellationRequested)
                    return Stop(RequestStatus.Cancelled, "after_equivalent_sample");
                if (equivalent.Facts != (expectedEquivalent with { Clock = equivalent.Facts?.Clock }) ||
                    !IsReadySample(equivalent, scope))
                    return Stop(RequestStatus.NoOpenRound, "invalid_equivalent_sample");

                RoundStatus held;
                lock (sessionLock)
                    held = currentSession.Observe(equivalent.Facts, equivalent.Pending).Status;
                RecordObservation(trace, episode, equivalent, held);
                if (held != RoundStatus.HeldByStay)
                    return Stop(RequestStatus.NoOpenRound, "stay_not_held");

                if (cancellation.IsCancellationRequested)
                    return Stop(RequestStatus.Cancelled, "before_weather_change");
                if (!world.TryAdvanceWeather())
                    return Stop(RequestStatus.Accepted, "weather_events_exhausted");
                sample = world.Read();
                var weather = facts.Weather == SunnyWeather.Unknown ? SunnyWeather.Rain : SunnyWeather.Sunny;
                if (sample.Facts != (equivalent.Facts! with { Revision = batch.Revision + 2, Weather = weather }) ||
                    !IsReadySample(sample, scope))
                    return Stop(RequestStatus.NoOpenRound, "invalid_weather_sample");
                continue;
            }

            var current = world.Read();
            if (cancellation.IsCancellationRequested)
                return Stop(RequestStatus.Cancelled, "before_effect");
            if (current != sample || !IsReadySample(current, scope))
                return Stop(RequestStatus.FeedbackUnresolved, "effect_precondition");

            attempts++;
            var acknowledged = posture.Intent == IndoorIntent.Sit
                ? world.AttemptSit(new(attempts, posture, batch.Scope, batch.Revision))
                : world.AttemptStand(new(attempts, posture, batch.Scope, batch.Revision));
            trace.Add($"synthetic_attempt={attempts} episode={episode} revision={batch.Revision} intention={posture.Intent} target={SafeChair(posture.ChairId)} ack={acknowledged}");

            sample = world.Read();
            var observed = ProjectFeedback(batch, sample);
            var matched = MatchesFeedback(batch, posture, sample, observed);
            trace.Add($"feedback={(matched ? "Matched" : "Unresolved")} episode={episode} revision={observed?.Revision} posture={observed?.ChoiceFacts.Posture} chair={SafeChair(observed?.ChoiceFacts.CurrentChair.Id)} pending={sample.Pending}");
            if (matched)
            {
                var observedPosture = posture.Intent == IndoorIntent.Sit
                    ? SunnyObservedPosture.Seated : SunnyObservedPosture.Standing;
                history.Add(new SunnyIndoorHistoricalEntry.ObservedPosture(history.Count + 1, observed!.Revision,
                    observedPosture, history.Count));
                trace.Add($"recall_key={history.Count} kind=ObservedPosture revision={observed.Revision} posture={observedPosture} related_selection_key={history.Count - 1}");
            }

            if (cancellation.IsCancellationRequested)
                return Stop(RequestStatus.Cancelled, "after_effect");
            if (!matched)
                return Stop(RequestStatus.FeedbackUnresolved, "feedback_unresolved");

            currentSession = new SunnyIndoorDecisionSession(scope);
            var predecessor = episode++;
            trace.Add($"episode={episode} predecessor={predecessor} revision={observed!.Revision}");
        }

        throw new InvalidOperationException("The final decision must stop the trace.");
    }

    private static bool IsReadySample(SyntheticPostureSample sample, SunnyIndoorScope scope) =>
        sample.Pending == PendingDisposition.NoUnresolvedWork &&
        sample.Facts is { } facts &&
        SunnyIndoorObservation.Project(scope, facts) is { ChoiceFacts.ReadyForInteraction: true };

    private static void RecordObservation(List<string> trace, int episode, SyntheticPostureSample sample, RoundStatus status) =>
        trace.Add($"episode={episode} revision={sample.Facts?.Revision} weather={sample.Facts?.Weather} posture={sample.Facts?.Posture} chair={SafeChair(sample.Facts?.CurrentChair.Id)} pending={sample.Pending} round={status}");

    private static string SafeChair(string? id) => id switch
    {
        "synthetic-chair-a" => "chair-a",
        "synthetic-chair-b" => "chair-b",
        null => "none",
        _ => "unknown"
    };
}
