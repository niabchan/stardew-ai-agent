using System.Linq;

namespace StardewMCP.Agent;

internal enum SelectionResult { Rejected, StayRecorded, PostureSelectedNotExecuted }

/// <summary>
/// Owns one supplied P2 scope. The caller serializes calls and supplies observation
/// scope, revision and freshness. Pending disposition comes from independent caller
/// evidence on each observation. This session establishes neither runtime authority
/// nor independent proof of clearance.
/// </summary>
internal sealed class SunnyIndoorDecisionSession
{
    private IndoorHistory history;
    private SunnyIndoorFacts? lastAcceptedFacts;
    private (SunnyIndoorObservation Observation, IndoorOfferBatch Batch)? currentOffer;
    private bool terminal;

    public SunnyIndoorDecisionSession(SunnyIndoorScope scope)
    {
        history = new(scope, null, null);
    }

    public IndoorRound Observe(SunnyIndoorFacts? facts, PendingDisposition pending = PendingDisposition.Unknown)
    {
        currentOffer = null;
        if (terminal || facts is null)
            return new(RoundStatus.Unavailable, null);

        var observation = SunnyIndoorObservation.Project(history.Scope, facts);
        if (observation is null || facts == lastAcceptedFacts)
            return new(RoundStatus.Unavailable, null);

        // A different sample at the accepted revision is a conflict, even if its
        // normalized choice facts match. Older samples also leave history intact.
        if (observation.Revision <= history.LastAcceptedRevision)
            return new(RoundStatus.Unavailable, null);

        var round = SunnyIndoorChoices.Evaluate(observation, history, pending);
        if (round.Status == RoundStatus.Unavailable)
            return round;

        lastAcceptedFacts = facts;
        history = history with { LastAcceptedRevision = observation.Revision };
        if (round.Batch is { } batch)
        {
            history = history with { Stay = null };
            currentOffer = (observation, batch);
        }

        return round;
    }

    public (SunnyIndoorObservation Observation, IndoorOfferBatch Batch)? ReadOpenRound() => currentOffer;

    public SelectionResult Select(IndoorOfferBatch batch, IndoorIntention intention)
    {
        if (currentOffer is not { } offer || !ReferenceEquals(batch, offer.Batch) ||
            !offer.Batch.Intentions.Contains(intention))
            return SelectionResult.Rejected;

        currentOffer = null;
        if (intention.Intent == IndoorIntent.Stay)
        {
            history = history with { Stay = new(batch.Revision, offer.Observation.ChoiceFacts) };
            return SelectionResult.StayRecorded;
        }

        terminal = true;
        return SelectionResult.PostureSelectedNotExecuted;
    }
}
