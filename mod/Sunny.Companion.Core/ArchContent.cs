using System.Security.Cryptography;
using System.Text.Json;

namespace Sunny.Companion.Core;

// Only the reviewed pair of files can describe the dormant 01B building.
public sealed class ArchContent
{
    public string Name { get; }
    public string Description { get; }

    private ArchContent(JsonElement row)
    {
        Name = row.GetProperty("Name").GetString()!;
        Description = row.GetProperty("Description").GetString()!;
    }

    public static ArchContent? Read(byte[]? json, byte[]? image)
    {
        if (json is null || image is null ||
            Convert.ToHexString(SHA256.HashData(json)) != "A37089C6793F89AC9A3E461BA6910E784C76939871E825D1FAAB3A7410239347" ||
            Convert.ToHexString(SHA256.HashData(image)) != "1800351DFF47BB6323A74995CE106E0D3DB9355029E917AFB579B25390E43063")
            return null;
        using var doc = JsonDocument.Parse(json);
        return new ArchContent(doc.RootElement.GetProperty(ArchLayout.TypeId));
    }

    public bool CanAdd(IEnumerable<string> keys) =>
        !keys.Contains(ArchLayout.TypeId, StringComparer.OrdinalIgnoreCase);

    public string? Bind(string? current, ArchVisit? original, ArchScene? observed)
    {
        if (current is null || original is null || observed?.FarmFloor is null)
            return null;
        // A synthetic visit from #138 alone doesn't prove a three-tile footprint.
        var door = original.Building.Door;
        if (door.X < 1 || door.X >= int.MaxValue - 1 ||
            observed.FarmFloor.Contains(new ArchTile(door.X - 1, door.Y)) ||
            observed.FarmFloor.Contains(new ArchTile(door.X + 1, door.Y)))
            return null;
        return ArchLayout.PreviewWarps(current, original, observed);
    }
}
