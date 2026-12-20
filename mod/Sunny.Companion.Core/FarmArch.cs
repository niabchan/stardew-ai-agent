namespace Sunny.Companion.Core;

public readonly record struct ArchTile(int X, int Y);
public sealed record ArchBuilding(string Id, string Parent, string Interior, ArchTile Door);

// Immutable values plus caller-owned, stable tile sets for a single offline observation.
// FarmFloor excludes building footprints. Both floors exclude actors and obstacles.
public sealed record ArchScene(long Load, IReadOnlyList<ArchBuilding> Owners,
    int YardCount, int SunnyCount, ArchTile FarmAnchor,
    IReadOnlySet<ArchTile> FarmFloor, IReadOnlySet<ArchTile> YardFloor);

public sealed record ArchVisit(long Load, ArchBuilding Building, ArchTile Anchor,
    ArchTile FarmLanding, int FarmSteps, int ToCottage, int ToExit);

/// <summary>Prototype 01B. Geometry only. Never admits a save or dispatches a warp.</summary>
public static class FarmArch
{
    public static readonly ArchTile Arrival = new(6, 7);
    public static readonly ArchTile Exit = new(6, 8);
    public static readonly ArchTile CottageDoor = new(5, 1);
    public static readonly ArchTile FromCottage = new(5, 2);

    public static ArchVisit? Plan(ArchScene? scene)
    {
        if (scene is not { Load: > 0, Owners: { Count: 1 }, YardCount: 1, SunnyCount: 1,
            FarmFloor: not null, YardFloor: not null })
            return null;

        var arch = scene.Owners[0];
        if (arch is null || string.IsNullOrWhiteSpace(arch.Id) || arch.Parent != "Farm"
            || arch.Interior != Cottage.Yard || !Valid(arch.Door)
            || scene.FarmFloor.Contains(arch.Door))
            return null;

        var landing = new ArchTile(arch.Door.X, arch.Door.Y + 1);
        int farm = Steps(scene.FarmFloor, scene.FarmAnchor, landing, arch.Door);
        int enter = Steps(scene.YardFloor, Arrival, CottageDoor, Exit);
        int leave = Steps(scene.YardFloor, FromCottage, Exit, CottageDoor);
        if (farm <= 0 || enter < 0 || leave < 0)
            return null;
        return new ArchVisit(scene.Load, arch, scene.FarmAnchor, landing, farm, enter, leave);
    }

    // Movement or a reload invalidates the original plan even if the old landing is clear.
    public static bool StillMatches(ArchVisit? original, ArchScene? now) =>
        original is not null && Plan(now) == original;

    private static bool Valid(ArchTile p) =>
        p.X >= 0 && p.Y >= 0 && p.X < int.MaxValue && p.Y < int.MaxValue;

    private static int Steps(IReadOnlySet<ArchTile> floor, ArchTile start, ArchTile goal, ArchTile forbidden)
    {
        bool Open(ArchTile tile) => Valid(tile) && tile != forbidden && floor.Contains(tile);
        if (!Open(start) || !Open(goal))
            return -1;

        var seen = new HashSet<ArchTile> { start };
        var queue = new Queue<(ArchTile, int)>();
        queue.Enqueue((start, 0));
        while (queue.Count > 0)
        {
            var (p, steps) = queue.Dequeue();
            if (p == goal)
                return steps;
            foreach (var n in new[] { new ArchTile(p.X - 1, p.Y), new ArchTile(p.X + 1, p.Y),
                         new ArchTile(p.X, p.Y - 1), new ArchTile(p.X, p.Y + 1) })
                if (Open(n) && seen.Add(n))
                    queue.Enqueue((n, steps + 1));
        }
        return -1;
    }
}
