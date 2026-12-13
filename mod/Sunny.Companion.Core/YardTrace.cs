namespace Sunny.Companion.Core;

public enum Area { Home, Yard }
public enum Result { Unknown, Interrupted, NotArrived, Arrived }
public enum Evidence { None, EndpointOnly, RouteObserved }
public readonly record struct Position(Area Area, int X, int Y);
public sealed record Sample(Scope Scope, long Tick, int Minute, Position Position,
    bool Stopped, Area? ObserverLocation, bool IdentityConfirmed = true);

// Perspective deliberately cannot expose observer-only presence or invent a reason.
public sealed record Perspective(Source Source, Result Result, Evidence Evidence,
    Position? LastSeen, int? LastMinute);

public static class YardTrace
{
    // Synthetic 12 x 10 maps. Coordinates in pixels, origin at the top left of a tile.
    private const int Tile = 64;
    private static readonly Position Start = new(Area.Home, 5 * Tile, 3 * Tile);
    private static readonly Position Exit = new(Area.Home, 5 * Tile, 8 * Tile);
    private static readonly Position Entry = new(Area.Yard, 5 * Tile, 2 * Tile);
    private static readonly Position Goal = new(Area.Yard, 5 * Tile, 6 * Tile);

    // Evaluate one completed observation window. The caller reports lost buffer data.
    // A missing calibrated speed limit permits only endpoint evidence.
    public static Perspective Evaluate(Scope expected, Source source, IEnumerable<Sample> samples,
        int? maxPixelsPerTick = null, bool overflow = false, bool interrupted = false)
    {
        Perspective Empty(Result result) => new(source, result, Evidence.None, null, null);
        if (interrupted)
            return Empty(Result.Interrupted);
        if (expected is not { Valid: true } || !Enum.IsDefined(typeof(Source), source))
            return Empty(Result.Unknown);

        bool continuous = !overflow && maxPixelsPerTick is > 0 and <= Tile;
        bool settled = false;
        Sample? previous = null;
        foreach (var sample in samples)
        {
            var point = sample.Position;
            if (!sample.IdentityConfirmed || sample.Scope != expected || sample.Tick < 0 ||
                sample.Minute is < 0 or > 1560 || point.Area is not (Area.Home or Area.Yard) ||
                point.X < 0 || point.X >= 12 * Tile || point.Y < 0 || point.Y >= 10 * Tile)
                return Empty(Result.Unknown);

            if (previous == null)
                continuous &= point == Start;
            else
            {
                if (sample.Tick <= previous.Tick || sample.Minute < previous.Minute)
                    return Empty(Result.Unknown);
                bool adjacent = sample.Tick - previous.Tick == 1;
                settled = adjacent && previous.Stopped && sample.Stopped &&
                    previous.Position == Goal && point == Goal;
                continuous &= adjacent && ValidStep(previous.Position, point, maxPixelsPerTick ?? 0);
            }
            previous = sample;
        }

        if (previous == null)
            return Empty(Result.Unknown);
        if (!settled)
            return new(source, previous.Position == Goal ? Result.Unknown : Result.NotArrived,
                Evidence.None, previous.Position, previous.Minute);
        return new(source, Result.Arrived, continuous ? Evidence.RouteObserved : Evidence.EndpointOnly,
            previous.Position, previous.Minute);
    }

    // Only the outbound, straight fixture corridor is supported. Its two checkpoints
    // (H 5,5 and Y 5,4) must be crossed in order. Only the paired door can change maps.
    private static bool ValidStep(Position from, Position to, int limit)
    {
        if (from.Area != to.Area)
            return from == Exit && to == Entry;
        int delta = to.Y - from.Y;
        return from.X == Start.X && to.X == Start.X && delta >= 0 && delta <= limit;
    }
}
