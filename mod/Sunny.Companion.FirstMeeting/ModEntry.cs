using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using Sunny.Companion.Core;

namespace Sunny.Meeting;

// Separate assembly. No normal companion, building or map handlers.
public sealed class ModEntry : Mod
{
    private readonly FirstMeeting session = new();
    private NPC? visitor;
    private GameLocation? farm;
    private long greetingUntil;
    private bool loaded;
    private long loadedAt;

    // No trusted run binding or preflight source. Never infer approval from a save name.
    private static TrialEvidence? Evidence() => null;

    public override void Entry(IModHelper helper)
    {
        if (!session.Begin(null, Evidence()))
            return;
        helper.Events.GameLoop.SaveLoaded += Loaded;
        helper.Events.GameLoop.Saving += Saving;
        helper.Events.GameLoop.ReturnedToTitle += Title;
        helper.Events.GameLoop.UpdateTicked += Tick;
        helper.Events.Player.Warped += Warped;
        helper.Events.Input.ButtonPressed += Press;
        helper.Events.Display.RenderedWorld += Draw;
    }

    private void Loaded(object? sender, SaveLoadedEventArgs e)
    {
        if (loaded || !session.Verify(Evidence()) || !Context.IsWorldReady ||
            Context.IsMultiplayer || Game1.player.currentLocation.NameOrUniqueName != "FarmHouse" ||
            Convert.ToUInt64(Game1.uniqueIDForThisGame) != Evidence()?.Binding.SaveId || Constants.SaveFolderName != Evidence()?.Binding.Folder)
        {
            Stop();
            return;
        }
        loadedAt = Environment.TickCount64;
        loaded = true;
    }

    private void Warped(object? sender, WarpedEventArgs e)
    {
        if (!loaded || !e.IsLocalPlayer || farm is not null || e.OldLocation.NameOrUniqueName != "FarmHouse" ||
            e.NewLocation.NameOrUniqueName != "Farm" || !session.Verify(Evidence()))
        {
            Stop();
            return;
        }
        farm = e.NewLocation;
    }

    private bool Clear(ArchTile p)
    {
        if (farm?.map is null)
            return false;
        var back = farm.map.GetLayer("Back");
        var buildings = farm.map.GetLayer("Buildings");
        if (back is null || buildings is null || p.X < 0 || p.Y < 1 ||
            p.X >= back.LayerWidth || p.Y >= back.LayerHeight ||
            p.X >= buildings.LayerWidth || p.Y >= buildings.LayerHeight)
            return false;
        var ground = back.Tiles[p.X, p.Y];
        if (ground is null || buildings.Tiles[p.X, p.Y] is not null)
            return false;
        foreach (var key in new[] { "Water", "Action", "TouchAction", "Warp", "NPCWarp" })
            if (ground.Properties.ContainsKey(key) || ground.TileIndexProperties.ContainsKey(key))
                return false;
        foreach (var warp in farm.warps)
            if (warp.X == p.X && warp.Y == p.Y)
                return false;
        var v = new Vector2(p.X, p.Y);
        return farm.isTilePassable(v) && !farm.IsTileOccupiedBy(v);
    }

    private MeetingFrame Frame()
    {
        int count = 0;
        foreach (var location in Game1.locations)
            foreach (var npc in location.characters)
                if (npc.Name == Cottage.Actor)
                    count++;
        var player = Game1.player.TilePoint;
        return new MeetingFrame(Constants.SaveFolderName ?? "", Convert.ToUInt64(Game1.uniqueIDForThisGame),
            Game1.player.currentLocation.NameOrUniqueName, Game1.timeOfDay, !Context.IsMultiplayer,
            Context.IsPlayerFree && !Game1.eventUp && ReferenceEquals(farm, Game1.player.currentLocation),
            count, new ArchTile(player.X, player.Y), Environment.TickCount64);
    }

    private void Tick(object? sender, UpdateTickedEventArgs e)
    {
        if (!loaded)
            return;
        try
        {
            if (!Context.IsWorldReady || !session.Verify(Evidence()) || Context.IsMultiplayer ||
                Game1.timeOfDay >= 800 || Game1.eventUp ||
                Environment.TickCount64 - loadedAt >= FirstMeeting.LimitMs)
            {
                Stop();
                return;
            }
            if (farm is null || (visitor is null && !Context.IsPlayerFree))
                return;
            if (!session.Observe(Evidence(), Frame(), Clear) || session.Spot is not ArchTile p)
            {
                Stop();
                return;
            }
            if (visitor is not null)
                return;
            var name = Helper.ModContent.GetInternalAssetName("assets/Sunny.png").BaseName;
            var sprite = new AnimatedSprite(name, 0, 16, 32);
            var portrait = Helper.ModContent.Load<Texture2D>("assets/Portrait.png");
            if (sprite.Texture.Width != 64 || sprite.Texture.Height != 128 ||
                portrait.Width != 64 || portrait.Height != 64)
            {
                Stop();
                return;
            }
            visitor = new NPC(sprite, new Vector2(p.X * 64, p.Y * 64), "Farm", 2,
                Cottage.Actor, portrait, true);
        }
        catch { Stop(); throw; }
    }

    private void Draw(object? sender, RenderedWorldEventArgs e)
    {
        if (visitor is null)
            return;
        try
        {
            if (!Context.IsWorldReady || !session.Observe(Evidence(), Frame(), Clear))
            {
                Stop();
                return;
            }
            visitor.draw(e.SpriteBatch);
            if (Environment.TickCount64 < greetingUntil)
            {
                Vector2 pos = Game1.GlobalToLocal(Game1.viewport, visitor.Position) + new Vector2(-32, -116);
                const string text = "Hi! I'm Sunny.";
                e.SpriteBatch.DrawString(Game1.smallFont, text, pos + new Vector2(2, 2), Color.Black);
                e.SpriteBatch.DrawString(Game1.smallFont, text, pos, Color.White);
            }
        }
        catch { Stop(); throw; }
    }

    private void Press(object? sender, ButtonPressedEventArgs e)
    {
        if (e.Button == SButton.F11) { Stop(); return; }
        if (visitor is null || e.Button != SButton.H)
            return;
        try
        {
            if (!Context.IsWorldReady) { Stop(); return; }
            if (session.Greet(Evidence(), Frame(), Clear))
                greetingUntil = Environment.TickCount64 + 4000;
            if (session.Phase == MeetingPhase.Stopped)
                Stop();
        }
        catch { Stop(); throw; }
    }

    private void Saving(object? sender, SavingEventArgs e) => Stop();
    private void Title(object? sender, ReturnedToTitleEventArgs e) => Stop();

    private void Stop()
    {
        session.Stop();
        visitor = null;
        farm = null;
        loaded = false;
        greetingUntil = 0;
        Helper.Events.GameLoop.SaveLoaded -= Loaded;
        Helper.Events.GameLoop.Saving -= Saving;
        Helper.Events.GameLoop.ReturnedToTitle -= Title;
        Helper.Events.GameLoop.UpdateTicked -= Tick;
        Helper.Events.Player.Warped -= Warped;
        Helper.Events.Input.ButtonPressed -= Press;
        Helper.Events.Display.RenderedWorld -= Draw;
    }
}
