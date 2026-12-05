using System;
using System.Diagnostics;
using StardewMCP.Agent;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Objects;

namespace SunnyP2Capture;

// Passive game-thread source. Admission and rendering are owned by PilotEntry.
internal sealed class PassiveP2Source : IDisposable
{
    private readonly IModEvents _events;
    private readonly int _gameThread = Environment.CurrentManagedThreadId;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CaptureWindow _window = new();
    private Action? _stopped;
    private Game1? _instance;
    private Farmer? _farmer;
    private GameLocation? _scene;
    private Furniture? _chair;
    private string? _chairAlias;
    private SunnyIndoorScope _scope;
    private long _lastTick = -1;
    private long _farmerId;
    private ulong _saveId;

    internal PassiveP2Source(IModEvents events, Action stopped)
    {
        _events = events;
        _stopped = stopped;
        try
        {
            events.GameLoop.SaveLoaded += OnSaveLoaded;
            events.GameLoop.ReturnedToTitle += OnTitle;
            events.GameLoop.UpdateTicked += OnTick;
            events.Player.Warped += OnWarped;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal string? HostLoad { get; private set; }
    internal bool Active => _window.Active;

    // Call from the approved screen 1 game-thread context. expectedFarmerId must
    // come from independent evidence for this manually joined P2 and host load.
    internal bool TryArm(string approvedLoad, long expectedFarmerId)
    {
        RequireGameThread();
        if (_window.Active || _window.Closed || Context.ScreenId != CaptureWindow.P2Screen ||
            HostLoad is null || HostLoad != approvedLoad || expectedFarmerId == 0)
            return false;

        var farmer = Context.IsWorldReady ? Game1.player : null;
        var scene = Context.IsWorldReady ? Game1.currentLocation : null;
        if (!HasOnlyPilotScreens() || Context.IsMainPlayer || Game1.uniqueIDForThisGame != _saveId ||
            farmer is null || !farmer.IsLocalPlayer || farmer.UniqueMultiplayerID != expectedFarmerId ||
            scene is null || scene.IsOutdoors || scene.IsTemporary ||
            InTransition())
        {
            Dispose();
            return false;
        }

        _scope = new(2, Alias(), Alias(), HostLoad);
        if (!_window.TryOpen(Context.ScreenId, _scope, _clock.Elapsed))
        {
            Dispose();
            return false;
        }

        _instance = Game1.game1;
        _farmer = farmer;
        _farmerId = expectedFarmerId;
        _scene = scene;
        return true;
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        if (_window.Closed)
            return;

        if (Context.ScreenId == 0)
        {
            try
            {
                if (HostLoad is not null || !Context.IsMainPlayer || !Context.IsWorldReady ||
                    Game1.uniqueIDForThisGame == 0)
                {
                    Dispose();
                    return;
                }

                _saveId = Game1.uniqueIDForThisGame;
                HostLoad = Alias();
            }
            catch
            {
                Dispose();
            }
        }
        else if (Context.ScreenId == CaptureWindow.P2Screen && _window.Active)
            Dispose();
    }

    private void OnTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        if (Context.ScreenId is 0 or CaptureWindow.P2Screen)
            Dispose();
    }

    private void OnWarped(object? sender, WarpedEventArgs e)
    {
        if (_window.Active && Context.ScreenId == CaptureWindow.P2Screen && ReferenceEquals(e.Player, _farmer))
            Dispose();
    }

    private void OnTick(object? sender, UpdateTickedEventArgs e)
    {
        int screen = Context.ScreenId;
        if (!_window.Active || screen is not (0 or CaptureWindow.P2Screen))
            return;

        try
        {
            var now = _clock.Elapsed;
            _window.CheckDeadline(now);
            if (_window.Closed || !HasOnlyPilotScreens() ||
                (screen == 0 && (!Context.IsMainPlayer || !Context.IsWorldReady || Game1.uniqueIDForThisGame != _saveId)))
            {
                Dispose();
                return;
            }

            // Host ticks check expiry and seat disappearance only.
            if (screen != CaptureWindow.P2Screen)
                return;

            if (!MatchesBoundP2())
            {
                Dispose();
                return;
            }

            // Check scope on every P2 tick. A cadence below the freshness limit
            // allows four readable intervals without keeping the fifth sample.
            if (e.Ticks > _lastTick && e.IsMultipleOf(CaptureWindow.SampleCadenceTicks))
            {
                _lastTick = e.Ticks;
                Capture(_farmer!, _scene!, now, e.Ticks);
            }
            if (_window.Closed)
                Dispose();
        }
        catch
        {
            // A failed read cannot leave a previously accepted diagnostic in scope.
            Dispose();
        }
    }

    internal CaptureDiagnostic? ReadDisplay()
    {
        RequireGameThread();
        if (Context.ScreenId != CaptureWindow.P2Screen || !_window.Active)
            return null;

        if (!HasOnlyPilotScreens() || !MatchesBoundP2())
        {
            Dispose();
            return null;
        }

        var diagnostic = _window.ReadLatest(Context.ScreenId, _clock.Elapsed);
        if (_window.Closed)
            Dispose();
        return diagnostic;
    }

    internal static bool HasOnlyPilotScreens() =>
        Context.IsSplitScreen && Context.HasScreenId(CaptureWindow.P2Screen) &&
        GameRunner.instance.gameInstances.Count == 2 && !Context.HasRemotePlayers;

    private bool MatchesBoundP2() =>
        Context.IsWorldReady && HostLoad is not null && HostLoad == _scope.LoadId && Game1.uniqueIDForThisGame == _saveId &&
        _instance is not null && ReferenceEquals(Game1.game1, _instance) &&
        _farmer is not null && _farmer.IsLocalPlayer && _farmer.UniqueMultiplayerID == _farmerId &&
        ReferenceEquals(Game1.player, _farmer) &&
        _scene is not null && ReferenceEquals(Game1.currentLocation, _scene) &&
        !_scene.IsOutdoors && !_scene.IsTemporary && !InTransition();

    private void Capture(Farmer farmer, GameLocation scene, TimeSpan capturedAt, uint tick)
    {
        bool sitting = farmer.IsSitting();
        var furniture = farmer.sittingFurniture as Furniture;
        int currentMatches = 0;
        bool chairPresent = false;
        bool tvPresent = false;
        foreach (var item in scene.furniture)
        {
            chairPresent |= item.furniture_type.Value is Furniture.chair or Furniture.armchair;
            tvPresent |= item is TV;
            if (ReferenceEquals(item, furniture))
                currentMatches++;
        }

        var chair = sitting && currentMatches == 1 ? furniture : null;
        if (!ReferenceEquals(chair, _chair))
        {
            _chair = chair;
            _chairAlias = chair is null ? null : Alias();
        }

        var facts = new SunnyIndoorFacts(_scope, Indoors: true, Revision: tick,
            InTransition: false, WorldReady: true, InteractionReady: farmer.CanMove ? null : false,
            FarmDay: Game1.Date.TotalDays + 1, Clock: Game1.timeOfDay,
            Posture: chair is null ? SunnyPosture.Unknown : SunnyPosture.Seated, IsSitting: sitting,
            CurrentChair: chair is null ? default : new(_chairAlias, true),
            Weather: ReadWeather(scene));
        _window.Observe(CaptureWindow.P2Screen, facts, capturedAt, _clock.Elapsed, chairPresent, tvPresent);
    }

    private static bool InTransition() =>
        Game1.activeClickableMenu is not null || Game1.dialogueUp || Game1.isWarping ||
        Game1.fadeToBlack || Game1.eventUp || Game1.farmEvent is not null ||
        Game1.newDay || Game1.newDaySync?.hasInstance() == true || Game1.currentMinigame is not null;

    private static SunnyWeather ReadWeather(GameLocation scene)
    {
        // Lookup of an existing entry only. GameLocation.GetWeather may create
        // weather state, and resolving a location context may reload a map.
        var context = scene.locationContextId;
        var world = Game1.netWorldState.Value;
        if (string.IsNullOrEmpty(context) || world is null ||
            !world.LocationWeather.TryGetValue(context, out var weather))
            return SunnyWeather.Unknown;

        return CaptureWindow.MapWeather(weather?.Weather);
    }

    private static string Alias() => Guid.NewGuid().ToString("N");

    private void RequireGameThread()
    {
        if (Environment.CurrentManagedThreadId != _gameThread)
            throw new InvalidOperationException("Capture lifecycle requires the game thread.");
    }

    public void Dispose()
    {
        RequireGameThread();
        var stopped = _stopped;
        if (stopped is null)
            return;

        _stopped = null;
        _window.Close();
        _instance = null;
        _farmer = null;
        _farmerId = 0;
        _saveId = 0;
        _scene = null;
        _chair = null;
        _chairAlias = null;
        HostLoad = null;
        _scope = default;
        _events.GameLoop.SaveLoaded -= OnSaveLoaded;
        _events.GameLoop.ReturnedToTitle -= OnTitle;
        _events.GameLoop.UpdateTicked -= OnTick;
        _events.Player.Warped -= OnWarped;
        stopped();
    }
}
