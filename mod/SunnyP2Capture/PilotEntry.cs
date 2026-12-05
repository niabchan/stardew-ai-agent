using System;
using System.Diagnostics;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace SunnyP2Capture;

public sealed class PilotEntry : Mod
{
    private readonly Stopwatch _wait = new();
    private readonly PilotAdmission _admission = new();
    private int _gameThread;
    private IModEvents? _events;
    private PassiveP2Source? _source;

    public override void Entry(IModHelper helper)
    {
        if (_events is not null || _admission.Closed || !Game1.IsOnMainThread())
            return;

        try
        {
            _gameThread = Environment.CurrentManagedThreadId;
            _wait.Start();
            _events = helper.Events;
            _source = new PassiveP2Source(_events, Stop);
            _events.GameLoop.SaveLoaded += OnLoad;
            _events.GameLoop.UpdateTicked += OnTick;
            _events.Input.ButtonPressed += OnButton;
        }
        catch
        {
            Stop();
        }
    }

    private void OnLoad(object? sender, SaveLoadedEventArgs e)
    {
        var source = _source;
        if (source is null || Context.ScreenId != 0)
            return;

        try
        {
            // Take evidence from the host's saved roster before a local farmer exists.
            long? expected = null;
            if (Context.IsMainPlayer && Context.IsWorldReady && !Context.IsMultiplayer)
            {
                var roster = Game1.getOfflineFarmhands().Take(2).ToArray();
                if (roster.Length == 1 && roster[0].isCustomized.Value)
                    expected = roster[0].UniqueMultiplayerID;
            }

            _admission.Record(0, source.HostLoad, expected, _wait.Elapsed);
            if (_admission.Closed)
                Stop();
        }
        catch
        {
            Stop();
        }
    }

    private void OnButton(object? sender, ButtonPressedEventArgs e)
    {
        if (Context.ScreenId != 0)
            return;

        try
        {
            if (e.Button == SButton.F11)
                Stop();
            else if (e.Button == SButton.F9 && _source?.Active != true &&
                !_admission.Request(0, Context.IsMainPlayer && Context.IsWorldReady &&
                    Game1.activeClickableMenu is null && PassiveP2Source.HasOnlyPilotScreens(), _wait.Elapsed))
                Stop();
        }
        catch
        {
            Stop();
        }
    }

    private void OnTick(object? sender, UpdateTickedEventArgs e)
    {
        try
        {
            var source = _source;
            if (source is null)
                return;

            int screen = Context.ScreenId;
            if (!_admission.Check(_wait.Elapsed))
            {
                Stop();
                return;
            }

            var evidence = _admission.Take(screen, _wait.Elapsed);
            if (evidence is null)
                return;

            var (load, farmerId) = evidence.Value;
            if (!source.TryArm(load, farmerId) || _events is null)
            {
                Stop();
                return;
            }

            _events.GameLoop.SaveLoaded -= OnLoad;
            _events.GameLoop.UpdateTicked -= OnTick;
            _events.Display.RenderedHud += OnHud;
            _wait.Stop();
        }
        catch
        {
            Stop();
        }
    }

    private void OnHud(object? sender, RenderedHudEventArgs e)
    {
        if (Environment.CurrentManagedThreadId != _gameThread || Context.ScreenId != CaptureWindow.P2Screen)
            return;

        try
        {
            var diagnostic = _source?.ReadDisplay();
            if (diagnostic is null)
                return;

            var game = Game1.game1;
            if (game.takingMapScreenshot)
                return;

            var targets = e.SpriteBatch.GraphicsDevice.GetRenderTargets();
            var ui = game.uiScreen;
            if (ui is null || ui.IsDisposed || targets.Length != 1 || !ReferenceEquals(targets[0].RenderTarget, ui))
            {
                Stop();
                return;
            }

            string text = PilotReadout.Format(diagnostic.Value);
            var font = Game1.smallFont;
            var size = font.MeasureString(text);
            var origin = new Vector2(16, 48);
            if (origin.X + size.X + 2 > ui.Width || origin.Y + size.Y + 2 > ui.Height)
            {
                Stop();
                return;
            }

            e.SpriteBatch.DrawString(font, text, origin + Vector2.One, Color.Black);
            e.SpriteBatch.DrawString(font, text, origin, Color.White);
        }
        catch
        {
            Stop();
        }
    }

    private void Stop()
    {
        _admission.Close();
        _wait.Stop();
        var events = _events;
        var source = _source;
        _events = null;
        _source = null;
        if (events is not null)
        {
            events.GameLoop.SaveLoaded -= OnLoad;
            events.GameLoop.UpdateTicked -= OnTick;
            events.Input.ButtonPressed -= OnButton;
            events.Display.RenderedHud -= OnHud;
        }
        source?.Dispose();
    }
}
