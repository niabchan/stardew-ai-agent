using System;
using StardewMCP.Agent;

namespace SunnyP2Capture;

// Only closed, bounded facts are retained here. Projection scopes and chair aliases
// exist during mapping, but are never put in the diagnostic.
internal readonly record struct CaptureDiagnostic(
    int? FarmDay, int? Clock, SunnyWeather Weather, SunnyReadiness Readiness,
    SunnyPosture Posture, bool? CurrentChairPresent, bool? ChairPresent, bool? TvPresent);

internal sealed class CaptureWindow
{
    internal const int P2Screen = 1;
    internal const uint SampleCadenceTicks = 45;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(1);
    private const int SampleLimit = 5;

    private SunnyIndoorScope _scope;
    private TimeSpan _started;
    private TimeSpan _lastSeen;
    private long _lastRevision = -1;
    private int _accepted;

    internal bool Active { get; private set; }
    internal bool Closed { get; private set; }
    internal CaptureDiagnostic? Latest { get; private set; }

    internal bool TryOpen(int screen, SunnyIndoorScope scope, TimeSpan now)
    {
        if (Active || Closed || screen != P2Screen || scope.Seat != 2 ||
            string.IsNullOrWhiteSpace(scope.PlayerId) || string.IsNullOrWhiteSpace(scope.SceneId) ||
            string.IsNullOrWhiteSpace(scope.LoadId))
            return false;

        _scope = scope;
        _started = _lastSeen = now;
        Active = true;
        return true;
    }

    internal void CheckDeadline(TimeSpan now)
    {
        if (Active && (now < _lastSeen || now - _started >= Lifetime || now - _lastSeen > MaxAge))
            Close();
    }

    internal CaptureDiagnostic? ReadLatest(int screen, TimeSpan now)
    {
        if (screen != P2Screen)
            return null;

        CheckDeadline(now);
        return Active ? Latest : null;
    }

    internal bool Observe(int screen, SunnyIndoorFacts facts, TimeSpan capturedAt, TimeSpan now,
        bool? chairPresent = null, bool? tvPresent = null)
    {
        CheckDeadline(now);
        if (!Active || screen != P2Screen)
            return false;

        if (facts.Scope != _scope || facts.Indoors != true || facts.InTransition != false)
        {
            Close();
            return false;
        }

        if (facts.Fresh == false || capturedAt < _lastSeen || capturedAt > now || now - capturedAt > MaxAge ||
            facts.Revision is not long revision || revision <= _lastRevision)
            return false;

        var observation = SunnyIndoorObservation.Project(_scope, facts with { Fresh = true });
        if (observation is null)
            return false;

        _lastSeen = capturedAt;
        _lastRevision = revision;
        Latest = new(observation.FarmDay, observation.Clock, observation.ChoiceFacts.Weather,
            observation.ChoiceFacts.Readiness, observation.ChoiceFacts.Posture,
            observation.ChoiceFacts.CurrentChair.Present, chairPresent, tvPresent);
        if (++_accepted == SampleLimit)
            Close();

        return true;
    }

    internal static SunnyWeather MapWeather(string? weather) => weather switch
    {
        "Sun" => SunnyWeather.Sunny,
        "Rain" => SunnyWeather.Rain,
        "Storm" => SunnyWeather.Storm,
        "Snow" => SunnyWeather.Snow,
        "Wind" => SunnyWeather.Windy,
        _ => SunnyWeather.Unknown
    };

    internal void Close()
    {
        Active = false;
        Closed = true;
        Latest = null;
        _scope = default;
    }
}
