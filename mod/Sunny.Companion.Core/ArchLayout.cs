namespace Sunny.Companion.Core;

/// <summary>Game-free geometry for the single garden gate design. No registration or map writes.</summary>
public static class ArchLayout
{
    public const string TypeId = "Niabchan_SunnyArch";
    public const string Texture = "Buildings/" + TypeId;
    public const string Image = "FarmArch.png";
    public const int Width = 3;
    public const int Height = 1;
    public static readonly ArchTile HumanDoor = new(1, 0);

    // The caller supplies the origin of the footprint, not the top of the roof.
    public static ArchBuilding? Place(string id, ArchTile origin, IReadOnlySet<ArchTile> vacant)
    {
        if (string.IsNullOrWhiteSpace(id) || vacant is null || origin.X < 0 || origin.Y < 0
            || origin.X > int.MaxValue - Width || origin.Y >= int.MaxValue - Height)
            return null;
        for (int x = 0; x < Width; x++)
            if (!vacant.Contains(new ArchTile(origin.X + x, origin.Y)))
                return null;

        var door = new ArchTile(origin.X + HumanDoor.X, origin.Y + HumanDoor.Y);
        return vacant.Contains(new ArchTile(door.X, door.Y + 1))
            ? new ArchBuilding(id, "Farm", Cottage.Yard, door) : null;
    }

    // Only a proposal. Preserve the cottage warp and reject drift or a second application.
    public static string? PreviewWarps(string current, ArchVisit visit, ArchScene latest)
    {
        var entry = FarmArch.CottageDoor;
        string original = $"{entry.X} {entry.Y} {Cottage.Home} 5 7";
        if (current != original || !FarmArch.StillMatches(visit, latest))
            return null;
        var exit = FarmArch.Exit;
        var target = visit.FarmLanding;
        return $"{exit.X} {exit.Y} Farm {target.X} {target.Y} {original}";
    }
}
