using System;
using System.Diagnostics;
using StardewMCP.Agent;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Objects;

namespace SunnyP2Capture;

// Unwired entry point. A separately reviewed owner would attach on the game thread
// before host load, and explicitly admit a manually established P2 for that load.
internal sealed class PassiveP2Source : IDisposable
{
    private readonly IModEvents _events;
    private readonly int _gameThread = Environment.CurrentManagedThreadId;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CaptureWindow _window = new();
    private Farmer? _farmer;
    private GameLocation? _scene;
    private Furniture? _chair;
    private string? _chairAlias;
    private SunnyIndoorScope _scope;
    private long _lastTick = -1;
    private long _farmerId;

    internal PassiveP2Source(IModEvents events)
    {
        _events = events;
        events.GameLoop.SaveLoaded += OnSaveLoaded;
        events.GameLoop.ReturnedToTitle += OnTitle;
        events.GameLoop.UpdateTicked += OnTick;
        events.Player.Warped += OnWarped;
    }

    internal string? HostLoad { get; private set; }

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
        if (!Context.IsSplitScreen || !Context.HasScreenId(CaptureWindow.P2Screen) ||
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
            if (HostLoad is not null || !Context.IsMainPlayer)
                Dispose();
            else
                HostLoad = Alias();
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
            if (_window.Closed || !Context.IsSplitScreen || !Context.HasScreenId(CaptureWindow.P2Screen))
            {
                Dispose();
                return;
            }

            // Host ticks check expiry and seat disappearance only.
            if (screen != CaptureWindow.P2Screen)
                return;

            var farmer = _farmer;
            var scene = _scene;
            if (!Context.IsWorldReady || farmer is null || scene is null || !farmer.IsLocalPlayer ||
                farmer.UniqueMultiplayerID != _farmerId || !ReferenceEquals(Game1.player, farmer) || !ReferenceEquals(Game1.currentLocation, scene) ||
                scene.IsOutdoors || scene.IsTemporary || InTransition())
            {
                Dispose();
                return;
            }

            // Check scope on every P2 tick. Only collect facts on the sampled ticks.
            if (e.Ticks > _lastTick && e.IsMultipleOf(15))
            {
                _lastTick = e.Ticks;
                Capture(farmer, scene, now, e.Ticks);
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
        Game1.newDay || Game1.newDaySync?.hasInstance() == true;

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
        _events.GameLoop.SaveLoaded -= OnSaveLoaded;
        _events.GameLoop.ReturnedToTitle -= OnTitle;
        _events.GameLoop.UpdateTicked -= OnTick;
        _events.Player.Warped -= OnWarped;
        _window.Close();
        _farmer = null;
        _farmerId = 0;
        _scene = null;
        _chair = null;
        _chairAlias = null;
        HostLoad = null;
        _scope = default;
    }
}
