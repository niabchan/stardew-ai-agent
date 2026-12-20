using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley.GameData.Buildings;
using Sunny.Companion.Core;
using xTile;

namespace Sunny.Companion.Mod;

// Compile-only adapter. No production scene source, placement, or save handling.
public sealed partial class ModEntry
{
    private static ArchScene? ObserveArch() => null;

    private ArchContent ReadGate()
    {
        string root = Path.Combine(Helper.DirectoryPath, "assets");
        return ArchContent.Read(File.ReadAllBytes(Path.Combine(root, "FarmArch.json")),
            File.ReadAllBytes(Path.Combine(root, ArchLayout.Image)))
            ?? throw new InvalidDataException("Unreviewed gate assets.");
    }

    private static T Checked<T>(Func<T> read)
    {
        if (!Gate.Check(null))
            throw new InvalidOperationException("No trial evidence at content callback.");
        try { return read(); }
        catch
        {
            Gate.Stop();
            throw;
        }
    }

    private void RegisterBuilding(IAssetData asset)
    {
        Checked(() =>
        {
            var content = ReadGate();
            var rows = asset.AsDictionary<string, BuildingData>().Data;
            if (!content.CanAdd(rows.Keys))
                throw new InvalidOperationException("Garden gate ID conflict.");
            rows.Add(ArchLayout.TypeId, new BuildingData
            {
                Name = content.Name,
                Description = content.Description,
                Texture = ArchLayout.Texture,
                SourceRect = new Rectangle(0, 0, 48, 64),
                Size = new Point(ArchLayout.Width, ArchLayout.Height),
                HumanDoor = new Point(ArchLayout.HumanDoor.X, ArchLayout.HumanDoor.Y),
                NonInstancedIndoorLocation = Cottage.Yard,
                BuildCondition = "FALSE",
                DrawShadow = false
            });
            return true;
        });
    }

    private Texture2D LoadGate()
    {
        ReadGate();
        var image = Helper.ModContent.Load<Texture2D>("assets/" + ArchLayout.Image);
        if (image.Width != 48 || image.Height != 64)
            throw new InvalidDataException("Unexpected garden gate dimensions.");
        return image;
    }

    private void RequestYard(AssetRequestedEventArgs request)
    {
        var visit = FarmArch.Plan(ObserveArch());
        if (visit is null)
        {
            Gate.Stop();
            return;
        }
        request.LoadFrom(() => Checked(() => Helper.ModContent.Load<Map>("assets/Yard.tmx")),
            AssetLoadPriority.Exclusive);
        request.Edit(asset =>
        {
            Checked(() =>
            {
                var properties = asset.AsMap().Data.Properties;
                var current = properties["Warp"]?.ToString();
                var next = ReadGate().Bind(current, visit, ObserveArch())
                    ?? throw new InvalidOperationException("Yard or farm arch changed.");
                properties["Warp"] = next;
                return true;
            });
        });
    }
}
