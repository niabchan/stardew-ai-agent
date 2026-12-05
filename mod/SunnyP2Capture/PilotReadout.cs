using System.Globalization;
using StardewMCP.Agent;

namespace SunnyP2Capture;

internal static class PilotReadout
{
    internal static string Format(CaptureDiagnostic facts) =>
        $"Day {Number(facts.FarmDay)}   Time {Number(facts.Clock, "0000")}\n" +
        $"Weather {Label(facts.Weather)}   Ready {Label(facts.Readiness)}\n" +
        $"Posture {Label(facts.Posture)}\n" +
        $"Current chair present {Presence(facts.CurrentChairPresent)}\n" +
        $"Chair present {Presence(facts.ChairPresent)}   TV present {Presence(facts.TvPresent)}";

    private static string Number(int? value, string? format = null) =>
        value?.ToString(format, CultureInfo.InvariantCulture) ?? "UNKNOWN";

    private static string Presence(bool? value) => value switch
    {
        true => "YES",
        false => "NO",
        null => "UNKNOWN"
    };

    private static string Label(SunnyWeather value) => value switch
    {
        SunnyWeather.Sunny => "SUNNY",
        SunnyWeather.Rain => "RAIN",
        SunnyWeather.Storm => "STORM",
        SunnyWeather.Snow => "SNOW",
        SunnyWeather.Windy => "WINDY",
        _ => "UNKNOWN"
    };

    private static string Label(SunnyReadiness value) => value switch
    {
        SunnyReadiness.Ready => "YES",
        SunnyReadiness.NotReady => "NO",
        _ => "UNKNOWN"
    };

    private static string Label(SunnyPosture value) => value switch
    {
        SunnyPosture.Seated => "SEATED",
        SunnyPosture.Standing => "STANDING",
        _ => "UNKNOWN"
    };
}
