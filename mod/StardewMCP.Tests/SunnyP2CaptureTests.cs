using System;
using StardewMCP.Agent;
using SunnyP2Capture;
using Xunit;

namespace StardewMCP.Tests;

public sealed class SunnyP2CaptureTests
{
    private static readonly SunnyIndoorScope Scope = new(2, "player-alias", "scene-alias", "load-alias");

    [Fact]
    public void OnlyTheP2ScreenCanAdmitAndCapture()
    {
        var window = new CaptureWindow();
        Assert.False(window.TryOpen(0, Scope, At(0)));
        Assert.False(window.TryOpen(2, Scope, At(0)));
        Assert.False(window.TryOpen(1, Scope with { PlayerId = null }, At(0)));
        Assert.True(window.TryOpen(1, Scope, At(0)));
        Assert.False(window.TryOpen(1, Scope, At(0)));
        Assert.False(window.Observe(0, Facts() with { Scope = default }, At(100), At(100)));
        Assert.Null(window.Latest);
        Assert.True(window.Observe(1, Facts(), At(100), At(100), chairPresent: true, tvPresent: false));
        Assert.Equal(new CaptureDiagnostic(3, 610, SunnyWeather.Rain, SunnyReadiness.Unknown,
            SunnyPosture.Unknown, null, true, false), window.Latest);
    }

    [Theory]
    [InlineData("farmer")]
    [InlineData("scene")]
    [InlineData("load")]
    [InlineData("warp")]
    [InlineData("unknown transition")]
    [InlineData("outdoors")]
    public void ScopeLossClosesAndDiscardsTheDiagnostic(string change)
    {
        var window = Open();
        Assert.True(window.Observe(1, Facts(), At(100), At(100)));
        var facts = change switch
        {
            "farmer" => Facts() with { Scope = Scope with { PlayerId = "other" } },
            "scene" => Facts() with { Scope = Scope with { SceneId = "other" } },
            "load" => Facts() with { Scope = Scope with { LoadId = "previous" } },
            "warp" => Facts() with { InTransition = true },
            "unknown transition" => Facts() with { InTransition = null },
            _ => Facts() with { Indoors = false }
        };
        Assert.False(window.Observe(1, facts with { Revision = 2 }, At(200), At(200)));
        AssertTerminal(window);
    }

    [Fact]
    public void RejectsDuplicateOlderFutureAndStaleSamples()
    {
        var window = Open();
        Assert.True(window.Observe(1, Facts() with { Revision = 10 }, At(300), At(300)));
        Assert.False(window.Observe(1, Facts() with { Revision = 10 }, At(400), At(400)));
        Assert.False(window.Observe(1, Facts() with { Revision = 9 }, At(400), At(400)));
        Assert.False(window.Observe(1, Facts() with { Revision = 11, Fresh = false }, At(400), At(400)));
        Assert.False(window.Observe(1, Facts() with { Revision = 11 }, At(400), At(399)));
        Assert.False(window.Observe(1, Facts() with { Revision = 11 }, At(299), At(400)));
        Assert.False(window.Observe(1, Facts() with { Revision = 11 }, At(300), At(1301)));
        AssertTerminal(window);
    }

    [Fact]
    public void FifthAcceptedSampleClosesAndClearsTheSingleDiagnosticSlot()
    {
        var window = Open();
        for (int i = 1; i <= 4; i++)
        {
            Assert.True(window.Observe(1, Facts() with { Revision = i, Clock = 600 + i }, At(i), At(i)));
            Assert.Equal(600 + i, window.Latest?.Clock);
        }

        Assert.True(window.Observe(1, Facts() with { Revision = 5 }, At(5), At(5)));
        AssertTerminal(window);
    }

    [Fact]
    public void UnknownFactsAndContradictoryPostureSurviveAsUnknown()
    {
        var window = Open();
        var facts = new SunnyIndoorFacts(Scope, Indoors: true, Revision: 1, InTransition: false,
            Posture: SunnyPosture.Seated, IsSitting: false, CurrentChair: new("private-chair", true));
        Assert.True(window.Observe(1, facts, At(100), At(100)));
        Assert.Equal(new CaptureDiagnostic(null, null, SunnyWeather.Unknown, SunnyReadiness.Unknown,
            SunnyPosture.Unknown, null, null, null), window.Latest);

        facts = facts with { Revision = 2, IsSitting = true };
        Assert.True(window.Observe(1, facts, At(200), At(200)));
        Assert.Equal(new CaptureDiagnostic(null, null, SunnyWeather.Unknown, SunnyReadiness.Unknown,
            SunnyPosture.Seated, true, null, null), window.Latest);
    }

    [Theory]
    [InlineData("Sun", (int)SunnyWeather.Sunny)]
    [InlineData("Rain", (int)SunnyWeather.Rain)]
    [InlineData("Storm", (int)SunnyWeather.Storm)]
    [InlineData("Snow", (int)SunnyWeather.Snow)]
    [InlineData("Wind", (int)SunnyWeather.Windy)]
    [InlineData("Festival", (int)SunnyWeather.Unknown)]
    [InlineData("GreenRain", (int)SunnyWeather.Unknown)]
    [InlineData(null, (int)SunnyWeather.Unknown)]
    public void WeatherRequiresAKnownGameWeatherValue(string? weather, int expected)
    {
        Assert.Equal((SunnyWeather)expected, CaptureWindow.MapWeather(weather));
    }

    [Theory]
    [InlineData(1001)]
    [InlineData(30000)]
    public void DeadlineCleanupIsTerminal(int milliseconds)
    {
        var window = Open();
        Assert.True(window.Observe(1, Facts(), At(0), At(0)));
        window.CheckDeadline(At(milliseconds));
        AssertTerminal(window);
    }

    [Fact]
    public void ExplicitStopIsTerminalAndIdempotent()
    {
        var window = Open();
        Assert.True(window.Observe(1, Facts(), At(0), At(0)));
        window.Close();
        window.Close();
        AssertTerminal(window);
    }

    private static SunnyIndoorFacts Facts() =>
        new(Scope, Indoors: true, Revision: 1, InTransition: false,
            WorldReady: true, FarmDay: 3, Clock: 610, IsSitting: false, Weather: SunnyWeather.Rain);

    private static TimeSpan At(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    private static CaptureWindow Open()
    {
        var window = new CaptureWindow();
        Assert.True(window.TryOpen(1, Scope, At(0)));
        return window;
    }

    private static void AssertTerminal(CaptureWindow window)
    {
        Assert.False(window.Active);
        Assert.True(window.Closed);
        Assert.Null(window.Latest);
        Assert.False(window.TryOpen(1, Scope, At(0)));
        Assert.False(window.Observe(1, Facts(), At(0), At(0)));
    }
}
