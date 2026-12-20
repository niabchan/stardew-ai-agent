using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using Sunny.Companion.Core;

namespace Sunny.Companion.Mod;

// Post-load compile-only probe. Main thread after world load only.
// Never call from AssetRequested. Never retain game references across reads.
internal static class FarmReader
{
    internal static FarmObservation Read()
    {
        if (!Context.IsWorldReady || Context.IsMultiplayer || Game1.eventUp)
            return new(FarmFinding.Incomplete);
        try
        {
            var pending = new Queue<GameLocation>(Game1.locations);
            var seen = new HashSet<GameLocation>(ReferenceEqualityComparer.Instance);
            var candidates = new List<GateReading>();
            GameLocation? farm = null;
            int farms = 0, homes = 0, yards = 0, actors = 0;
            while (pending.Count > 0)
            {
                var here = pending.Dequeue();
                if (!seen.Add(here))
                    return new(FarmFinding.Incomplete);
                string name = here.NameOrUniqueName;
                if (name == "Farm" || name == Cottage.Home || name == Cottage.Yard)
                {
                    // The Map getter may trigger a reload. Only inspect existing map fields.
                    if (here.map is null)
                        return new(FarmFinding.Incomplete);
                    if (name == "Farm") { farm = here; farms++; }
                    else if (name == Cottage.Home) homes++;
                    else yards++;
                }
                foreach (var actor in here.characters)
                    if (actor.Name == Cottage.Actor)
                        actors++;
                foreach (var b in here.buildings)
                {
                    var inside = b.indoors.Value;
                    if (inside is not null)
                        pending.Enqueue(inside);
                    string? target = b.nonInstancedIndoorsName.Value;
                    if (!string.Equals(b.buildingType.Value, ArchLayout.TypeId, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(target, Cottage.Yard, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(inside?.NameOrUniqueName, Cottage.Yard, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var offset = b.humanDoor.Value;
                    candidates.Add(new GateReading(b.id.Value, b.buildingType.Value, name, target,
                        inside is not null, b.isMoving || b.daysOfConstructionLeft.Value != 0 || b.daysUntilUpgrade.Value != 0,
                        new(b.tileX.Value, b.tileY.Value), new(b.tilesWide.Value, b.tilesHigh.Value),
                        new(offset.X, offset.Y)));
                }
            }
            return FarmObservation.Inspect(farms, homes, yards, actors, candidates,
                point => Front(farm!, point));
        }
        catch (Exception)
        {
            // Any failed traversal discards all partial evidence.
            return new(FarmFinding.Incomplete);
        }
    }

    internal static WorldSample? Capture(long generation)
    {
        var reading = Read();
        if (reading.Finding != FarmFinding.Observed || reading.Owner is not Guid id ||
            reading.Door is not ArchTile door || reading.Landing is not ArchTile landing)
            return null;

        var farm = Game1.locations.SingleOrDefault(l => l.NameOrUniqueName == "Farm");
        var yard = Game1.locations.SingleOrDefault(l => l.NameOrUniqueName == Cottage.Yard);
        if (farm?.map is null || yard?.map is null || yard.warps.Count != 1)
            return null;
        var warp = yard.warps.First();
        if (warp.X != 5 || warp.Y != 1 || warp.TargetName != Cottage.Home ||
            warp.TargetX != 5 || warp.TargetY != 7)
            return null;
        string? current = yard.map.Properties["Warp"]?.ToString();
        var back = yard.map.GetLayer("Back");
        if (current is null || back is null || back.LayerWidth != 12 || back.LayerHeight != 10)
            return null;

        // Only the approach immediately south of the landing is modelled.
        var anchor = new ArchTile(landing.X, landing.Y + 1);
        if (Front(farm, anchor) != FrontTile.Clear || Front(farm, landing) != FrontTile.Clear)
            return null;
        var floor = new HashSet<ArchTile>();
        for (int y = 0; y < 10; y++)
        for (int x = 0; x < 12; x++)
        {
            var tile = new ArchTile(x, y);
            if (Front(yard, tile, tile == FarmArch.CottageDoor) == FrontTile.Clear)
                floor.Add(tile);
        }
        var owner = new ArchBuilding(id.ToString("D"), "Farm", Cottage.Yard, door);
        var scene = new ArchScene(generation, new[] { owner }, 1, 1, anchor,
            new HashSet<ArchTile> { anchor, landing }, floor);
        return new WorldSample(reading, scene, current);
    }

    private static FrontTile Front(GameLocation farm, ArchTile p, bool cottageDoor = false)
    {
        var back = farm.map.GetLayer("Back");
        var buildings = farm.map.GetLayer("Buildings");
        if (back is null || buildings is null || p.X < 0 || p.Y < 0 ||
            p.X >= back.LayerWidth || p.Y >= back.LayerHeight ||
            p.X >= buildings.LayerWidth || p.Y >= buildings.LayerHeight)
            return FrontTile.Unknown;
        var ground = back.Tiles[p.X, p.Y];
        if (ground is null || buildings.Tiles[p.X, p.Y] is not null)
            return FrontTile.Blocked;
        foreach (string key in new[] { "Water", "Action", "TouchAction", "Warp", "NPCWarp" })
            if (ground.Properties.ContainsKey(key) || ground.TileIndexProperties.ContainsKey(key))
                return FrontTile.Blocked;
        foreach (var warp in farm.warps)
            if (!cottageDoor && warp.X == p.X && warp.Y == p.Y)
                return FrontTile.Blocked;
        var tile = new Vector2(p.X, p.Y);
        return !farm.isTilePassable(tile) || farm.IsTileOccupiedBy(tile)
            ? FrontTile.Blocked : FrontTile.Clear;
    }
}
