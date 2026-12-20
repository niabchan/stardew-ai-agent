using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley.GameData.Characters;
using StardewValley.GameData.Locations;
using Sunny.Companion.Core;
using xTile;

namespace Sunny.Companion.Mod;

// Compile-only candidate. No manifest or deployment target. The game owns the NPC.
public sealed partial class ModEntry : StardewModdingAPI.Mod
{
    private static readonly TrialGate Gate = new();

    public override void Entry(IModHelper helper)
    {
        // No trusted pre-load evidence or approval is wired. Stay inert.
        if (!Gate.Begin(null, null))
            return;
        helper.Events.Content.AssetRequested += OnAssetRequested;
    }

    private void OnAssetRequested(object? sender, AssetRequestedEventArgs e)
    {
        if (!Gate.Check(null))
            return;
        var name = e.NameWithoutLocale;
        if (name.IsEquivalentTo("Data/Buildings"))
            e.Edit(asset => RegisterBuilding(asset));
        else if (name.IsEquivalentTo(ArchLayout.Texture))
            e.LoadFrom(() => Checked(LoadGate), AssetLoadPriority.Exclusive);
        else if (name.IsEquivalentTo("Data/Locations"))
            e.Edit(asset =>
            {
                var locations = asset.AsDictionary<string, LocationData>().Data;
                if (locations.ContainsKey(Cottage.Home) || locations.ContainsKey(Cottage.Yard))
                    throw new InvalidOperationException("Sunny location ID collision.");
                locations.Add(Cottage.Home, Location(Cottage.Home));
                locations.Add(Cottage.Yard, Location(Cottage.Yard));
            });
        else if (name.IsEquivalentTo("Data/Characters"))
            e.Edit(asset => asset.AsDictionary<string, CharacterData>().Data.Add(Cottage.Actor, new CharacterData
            {
                DisplayName = "Sunny",
                TextureName = Cottage.Actor,
                CanBeRomanced = false,
                CanReceiveGifts = false,
                CanSocialize = "FALSE",
                CanVisitIsland = "FALSE",
                SpawnIfMissing = true,
                Home = new List<CharacterHomeData>
                {
                    new()
                    {
                        Id = "Cottage",
                        Location = Cottage.Home,
                        Tile = new Point(Cottage.X, Cottage.HomeY),
                        Direction = "down"
                    }
                }
            }));
        else if (name.IsEquivalentTo($"Maps/{Cottage.Home}"))
            e.LoadFromModFile<Map>("assets/Home.tmx", AssetLoadPriority.Exclusive);
        else if (name.IsEquivalentTo($"Maps/{Cottage.Yard}"))
            RequestYard(e);
        else if (name.IsEquivalentTo($"Characters/{Cottage.Actor}"))
            e.LoadFromModFile<Texture2D>("assets/Sunny.png", AssetLoadPriority.Exclusive);
        else if (name.IsEquivalentTo($"Portraits/{Cottage.Actor}"))
            e.LoadFromModFile<Texture2D>("assets/Portrait.png", AssetLoadPriority.Exclusive);
        else if (name.IsEquivalentTo($"Characters/schedules/{Cottage.Actor}"))
            e.LoadFrom(() => new Dictionary<string, string> { ["spring"] = Cottage.Schedule },
                AssetLoadPriority.Exclusive);
        else if (name.IsEquivalentTo($"Characters/Dialogue/{Cottage.Actor}"))
            e.LoadFrom(() => new Dictionary<string, string> { ["Introduction"] = "Hello! I'm Sunny." },
                AssetLoadPriority.Exclusive);
    }

    private static LocationData Location(string id) => new()
    {
        CreateOnLoad = new CreateLocationData { MapPath = $"Maps/{id}" },
        ExcludeFromNpcPathfinding = false
    };
}
