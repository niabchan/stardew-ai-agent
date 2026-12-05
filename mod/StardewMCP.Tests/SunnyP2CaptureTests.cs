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

    [Fact]
    public void HostIntentAndIndependentEvidenceAreRequiredBeforeOneP2Take()
    {
        var admission = new PilotAdmission();
        admission.Record(1, "wrong evidence screen", 123, At(0));
        Assert.Null(admission.Take(1, At(0)));
        admission.Record(0, "this-load", 245, At(1));
        Assert.Null(admission.Take(1, At(2)));
        Assert.False(admission.Request(1, true, At(3)));
        Assert.Null(admission.Take(1, At(4)));
        Assert.True(admission.Request(0, true, At(5)));
        Assert.Null(admission.Take(0, At(6)));
        Assert.Null(admission.Take(2, At(6)));
        Assert.Equal(("this-load", 245L), admission.Take(1, At(7)).GetValueOrDefault());
        Assert.True(admission.Closed);
        Assert.Null(admission.Take(1, At(8)));
        Assert.False(admission.Request(0, true, At(9)));
    }

    [Theory]
    [InlineData(null, "this-load", true)]
    [InlineData(0L, "this-load", true)]
    [InlineData(245L, null, true)]
    [InlineData(245L, "this-load", false)]
    public void MissingEvidenceOrWrongScopeClosesAdmission(long? farmer, string? load, bool ready)
    {
        var admission = new PilotAdmission();
        admission.Record(0, load, farmer, At(1));
        Assert.False(admission.Request(0, ready, At(2)));
        Assert.True(admission.Closed);
        Assert.Null(admission.Take(1, At(3)));
    }

    [Theory]
    [InlineData("duplicate request")]
    [InlineData("second load")]
    [InlineData("operator stop")]
    [InlineData("expired request")]
    public void PendingAdmissionCanOnlyClose(string reason)
    {
        var admission = new PilotAdmission();
        admission.Record(0, "first-load", 245, At(1));
        Assert.True(admission.Request(0, true, At(2)));
        switch (reason)
        {
            case "duplicate request":
                Assert.False(admission.Request(0, true, At(3)));
                break;
            case "second load":
                admission.Record(0, "second-load", 245, At(3));
                break;
            case "operator stop":
                admission.Close();
                break;
            default:
                Assert.False(admission.Check(At(1003)));
                break;
        }

        Assert.Null(admission.Take(1, At(1003)));
        Assert.True(admission.Closed);
    }

    [Fact]
    public void NoAdmissionWaitsAtMostTwoMinutes()
    {
        var admission = new PilotAdmission();
        Assert.True(admission.Check(At(119999)));
        Assert.False(admission.Check(At(120000)));
        admission.Record(0, "late-load", 245, At(120001));
        Assert.False(admission.Request(0, true, At(120002)));
    }

    [Fact]
    public void ReadoutIsScreenBoundAndExpiresWhenRenderOutrunsUpdates()
    {
        var window = Open();
        Assert.True(window.Observe(1, Facts(), At(100), At(100)));
        Assert.Null(window.ReadLatest(0, At(100)));
        Assert.Null(window.ReadLatest(2, At(100)));
        Assert.NotNull(window.ReadLatest(1, At(1100)));
        Assert.Null(window.ReadLatest(1, At(1101)));
        AssertTerminal(window);
    }

    [Fact]
    public void NominalCadenceGivesFourFreshIntervalsAndClearsOnFifthSample()
    {
        var window = Open();
        Assert.Equal(45u, CaptureWindow.SampleCadenceTicks);
        for (int revision = 1; revision <= 5; revision++)
        {
            var sampledAt = At(revision * 750);
            Assert.True(window.Observe(1, Facts() with { Revision = revision }, sampledAt, sampledAt));
            if (revision < 5)
                Assert.NotNull(window.ReadLatest(1, sampledAt + At(749)));
        }

        AssertTerminal(window);
    }

    [Fact]
    public void ReadoutHasOnlyClosedFactsAndPreservesUnknown()
    {
        var window = Open();
        var facts = Facts() with { CurrentChair = new("private-chair", true) };
        Assert.True(window.Observe(1, facts, At(100), At(100), chairPresent: true, tvPresent: false));
        Assert.Equal("Day 3   Time 0610\nWeather RAIN   Ready UNKNOWN\nPosture UNKNOWN\n" +
            "Current chair present UNKNOWN\nChair present YES   TV present NO",
            PilotReadout.Format(window.ReadLatest(1, At(100)).GetValueOrDefault()));
        Assert.Equal("Day UNKNOWN   Time UNKNOWN\nWeather UNKNOWN   Ready UNKNOWN\nPosture UNKNOWN\n" +
            "Current chair present UNKNOWN\nChair present UNKNOWN   TV present UNKNOWN",
            PilotReadout.Format(default));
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
