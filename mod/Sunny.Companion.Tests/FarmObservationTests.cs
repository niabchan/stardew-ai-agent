using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class FarmObservationTests
{
    private static readonly GateReading Gate = new(Guid.NewGuid(), ArchLayout.TypeId, "Farm",
        Cottage.Yard, false, false, new(5, 4), new(3, 1), new(1, 0));

    [Fact]
    public void MovingRecomputesLandingAndPreservesIdentity()
    {
        FarmObservation Read(int x) => FarmObservation.Inspect(1, 1, 1, 1,
            new[] { Gate with { Origin = new(x, 4) } }, p =>
            {
                Assert.Equal(new ArchTile(x + 1, 5), p);
                return FrontTile.Clear;
            });
        var first = Read(5);
        var second = Read(8);
        Assert.Equal(FarmFinding.Observed, first.Finding);
        Assert.Equal(new ArchTile(6, 4), first.Door!.Value);
        Assert.Equal(new ArchTile(9, 5), second.Landing!.Value);
        Assert.Equal(Gate.Id, second.Owner!.Value);
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(0,1,1,1,FarmFinding.Incomplete)]
    [InlineData(1,0,1,1,FarmFinding.Incomplete)]
    [InlineData(1,1,0,1,FarmFinding.Incomplete)]
    [InlineData(1,1,2,1,FarmFinding.LocationConflict)]
    [InlineData(1,1,1,0,FarmFinding.ActorConflict)]
    [InlineData(1,1,1,2,FarmFinding.ActorConflict)]
    public void InvalidWorldSkipsProbe(int farms, int homes, int yards, int actors, FarmFinding expected)
    {
        var result = FarmObservation.Inspect(farms, homes, yards, actors, new[] { Gate },
            _ => throw new InvalidOperationException());
        Assert.Equal(expected, result.Finding);
        Assert.Null(result.Landing);
    }

    [Fact]
    public void RejectsAmbiguousOrChangingOwnerBeforeReadingTile()
    {
        FarmFinding Check(params GateReading[] gates) =>
            FarmObservation.Inspect(1, 1, 1, 1, gates, _ => throw new InvalidOperationException()).Finding;
        Assert.Equal(FarmFinding.NoArch, Check());
        Assert.Equal(FarmFinding.MultipleOwners, Check(Gate, Gate));
        Assert.Equal(FarmFinding.Unstable, Check(Gate with { Changing = true }));
        Assert.Equal(FarmFinding.Unstable, Check(Gate with { Id = Guid.Empty }));
        Assert.Equal(FarmFinding.Incomplete, Check(Gate with { Origin = new(int.MaxValue, 0) }));
        foreach (var wrong in new[] { Gate with { Instanced = true }, Gate with { Parent = "Forest" },
            Gate with { Type = "Shed" }, Gate with { Interior = Cottage.Home },
            Gate with { DoorOffset = new(0, 0) }, Gate with { Size = new(1,1) } })
            Assert.Equal(FarmFinding.WrongBinding, Check(wrong));
    }

    [Fact]
    public void NoFallbackToLastClearReading()
    {
        FarmObservation Read(FrontTile tile) => FarmObservation.Inspect(1,1,1,1,new[] { Gate }, _ => tile);
        Assert.Equal(FarmFinding.Observed, Read(FrontTile.Clear).Finding);
        Assert.Equal(FarmFinding.Blocked, Read(FrontTile.Blocked).Finding);
        Assert.Null(Read(FrontTile.Unknown).Landing);
    }
}
