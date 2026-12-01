using System;
using System.Collections.Generic;
using System.Linq;

namespace StardewMCP.Agent;

internal enum SunnyIndoorInterest { Seating, Television }
internal enum SunnyHistoricalPostureIntention { Sit, Stand }
internal enum SunnyHistoricalSelectionDisposition { SelectedNotExecuted }
internal enum SunnyObservedPosture { Standing, Seated }

internal abstract class SunnyIndoorHistoricalEntry
{
    private SunnyIndoorHistoricalEntry(long sourceKey, long sourceRevision)
    {
        SourceKey = sourceKey;
        SourceRevision = sourceRevision;
    }

    public long SourceKey { get; }
    public long SourceRevision { get; }

    public sealed class Observation : SunnyIndoorHistoricalEntry
    {
        public Observation(long sourceKey, long sourceRevision, SunnyWeather weather, SunnyPosture posture,
            int? farmDay = null) : base(sourceKey, sourceRevision)
        {
            Weather = weather;
            Posture = posture;
            FarmDay = farmDay;
        }

        public SunnyWeather Weather { get; }
        public SunnyPosture Posture { get; }
        public int? FarmDay { get; }
    }

    public sealed class Selection : SunnyIndoorHistoricalEntry
    {
        public Selection(long sourceKey, long sourceRevision, SunnyHistoricalPostureIntention intention)
            : base(sourceKey, sourceRevision)
        {
            Intention = intention;
        }

        public SunnyHistoricalPostureIntention Intention { get; }
        public SunnyHistoricalSelectionDisposition Disposition => SunnyHistoricalSelectionDisposition.SelectedNotExecuted;
    }

    // An independently supplied posture observation. The optional key associates
    // records without establishing that the selection caused the observed posture.
    public sealed class ObservedPosture : SunnyIndoorHistoricalEntry
    {
        public ObservedPosture(long sourceKey, long sourceRevision, SunnyObservedPosture posture,
            long? relatedSelectionKey = null) : base(sourceKey, sourceRevision)
        {
            Posture = posture;
            RelatedSelectionKey = relatedSelectionKey;
        }

        public SunnyObservedPosture Posture { get; }
        public long? RelatedSelectionKey { get; }
    }
}

internal sealed class SunnyIndoorRecall
{
    public SunnyIndoorRecall(IEnumerable<SunnyIndoorHistoricalEntry> history, IEnumerable<SunnyIndoorInterest> interests)
    {
        History = Snapshot(history, 4, nameof(history));
        Interests = Snapshot(interests, 2, nameof(interests));
    }

    public IReadOnlyList<SunnyIndoorHistoricalEntry> History { get; }
    public IReadOnlyList<SunnyIndoorInterest> Interests { get; }

    private static IReadOnlyList<T> Snapshot<T>(IEnumerable<T> supplied, int limit, string parameter)
    {
        var snapshot = supplied.Take(limit + 1).ToArray();
        if (snapshot.Length > limit)
            throw new ArgumentException($"Supply at most {limit} entries.", parameter);

        return Array.AsReadOnly(snapshot);
    }
}

internal sealed record SunnyIndoorCurrentView(
    int? FarmDay,
    int? Clock,
    bool? MorningCue,
    bool? WorldReady,
    bool? InteractionReady,
    SunnyAffordance Tv,
    SunnyIndoorChoiceFacts ChoiceFacts);

internal sealed record SunnyIndoorDecisionView(
    SunnyIndoorCurrentView Current,
    IReadOnlyList<IndoorIntention> Offers,
    IReadOnlyList<SunnyIndoorHistoricalEntry> History,
    IReadOnlyList<SunnyIndoorInterest> Interests);

internal sealed class SunnyIndoorDecisionContext
{
    private readonly IndoorOfferBatch originalBatch;

    private SunnyIndoorDecisionContext(SunnyIndoorObservation observation, IndoorOfferBatch batch, SunnyIndoorRecall? recall)
    {
        originalBatch = batch;
        var current = new SunnyIndoorCurrentView(observation.FarmDay, observation.Clock, observation.MorningCue,
            observation.WorldReady, observation.InteractionReady, observation.Tv, observation.ChoiceFacts);
        View = new(current, batch.Intentions, recall?.History ?? Array.Empty<SunnyIndoorHistoricalEntry>(),
            recall?.Interests ?? Array.Empty<SunnyIndoorInterest>());
    }

    public SunnyIndoorDecisionView View { get; }

    public static SunnyIndoorDecisionContext? TryCreate(SunnyIndoorDecisionSession session, SunnyIndoorRecall? recall = null)
    {
        return session.ReadOpenRound() is { } round ? new(round.Observation, round.Batch, recall) : null;
    }

    public SelectionResult SubmitScripted(SunnyIndoorDecisionSession session, IndoorIntention intention)
        => session.Select(originalBatch, intention);
}
