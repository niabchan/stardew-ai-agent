namespace Sunny.Companion.Core;

public enum FrontTile { Unknown, Blocked, Clear }
public enum FarmFinding
{
    Incomplete, LocationConflict, ActorConflict, NoArch, MultipleOwners,
    WrongBinding, Unstable, Blocked, Observed
}

public sealed record GateReading(Guid Id, string Type, string Parent, string? Interior,
    bool Instanced, bool Changing, ArchTile Origin, ArchTile Size, ArchTile DoorOffset);

public sealed record FarmObservation(FarmFinding Finding, ArchTile? Door = null,
    ArchTile? Landing = null, Guid? Owner = null)
{
    // A fresh result describes only the observed front tile, never a travel permit.
    public static FarmObservation Inspect(int farms, int homes, int yards, int actors,
        IReadOnlyList<GateReading>? candidates, Func<ArchTile, FrontTile> read)
    {
        if (farms < 1 || homes < 1 || yards < 1 || actors < 0 || candidates is null)
            return new(FarmFinding.Incomplete);
        if (farms != 1 || homes != 1 || yards != 1)
            return new(FarmFinding.LocationConflict);
        if (actors != 1)
            return new(FarmFinding.ActorConflict);
        if (candidates.Count == 0)
            return new(FarmFinding.NoArch);
        if (candidates.Count != 1)
            return new(FarmFinding.MultipleOwners);
        var gate = candidates[0];
        if (gate is null || gate.Id == Guid.Empty || gate.Changing)
            return new(FarmFinding.Unstable);
        if (gate.Type != ArchLayout.TypeId || gate.Parent != "Farm" || gate.Instanced
            || gate.Interior != Cottage.Yard || gate.DoorOffset != ArchLayout.HumanDoor
            || gate.Size != new ArchTile(ArchLayout.Width, ArchLayout.Height))
            return new(FarmFinding.WrongBinding);
        if (gate.Origin.X < 0 || gate.Origin.Y < 0 || gate.Origin.X > int.MaxValue - ArchLayout.Width
            || gate.Origin.Y >= int.MaxValue - ArchLayout.Height)
            return new(FarmFinding.Incomplete);
        var door = new ArchTile(gate.Origin.X + gate.DoorOffset.X, gate.Origin.Y + gate.DoorOffset.Y);
        var landing = new ArchTile(door.X, door.Y + 1);
        return read(landing) switch
        {
            FrontTile.Clear => new(FarmFinding.Observed, door, landing, gate.Id),
            FrontTile.Blocked => new(FarmFinding.Blocked, door, landing, gate.Id),
            _ => new(FarmFinding.Incomplete)
        };
    }
}
