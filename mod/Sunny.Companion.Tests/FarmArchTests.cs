using System.Xml.Linq;
using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class FarmArchTests
{
    private static readonly ArchBuilding Arch = new("one", "Farm", Cottage.Yard, new(4, 2));

    private static ArchScene Scene()
    {
        var map = XElement.Load(Path.Combine(AppContext.BaseDirectory, "assets", "Yard.tmx"));
        var layers = map.Elements("layer").ToDictionary(l => (string)l.Attribute("name")!,
            l => l.Element("data")!.Value.Split(',').Select(int.Parse).ToArray());
        var yard = Enumerable.Range(0, 120)
            .Where(i => layers["Back"][i] > 0 && layers["Buildings"][i] == 0)
            .Select(i => new ArchTile(i % 12, i / 12)).ToHashSet();
        var farm = Enumerable.Range(1, 8).Select(x => new ArchTile(x, 3)).ToHashSet();
        return new(1, new[] { Arch }, 1, 1, new(1, 3), farm, yard);
    }

    [Fact]
    public void RehearsesBothDirectionsWithSunnyInYard()
    {
        var scene = Scene();
        var floor = scene.YardFloor.ToHashSet();
        Assert.True(floor.Remove(new(Cottage.X, Cottage.YardY)));
        // A direct binding to the existing first warp would land on a wall.
        Assert.DoesNotContain(new ArchTile(5, 0), floor);
        var plan = Assert.IsType<ArchVisit>(FarmArch.Plan(scene with { YardFloor = floor }));
        Assert.Equal(new ArchTile(4, 3), plan.FarmLanding);
        Assert.Equal((3, 7, 7), (plan.FarmSteps, plan.ToCottage, plan.ToExit));
    }

    [Fact]
    public void RepeatedPlanningIsStableAndReloadInvalidatesOldVisit()
    {
        var scene = Scene();
        var plan = Assert.IsType<ArchVisit>(FarmArch.Plan(scene));
        Assert.True(FarmArch.StillMatches(plan, Scene()));
        var next = scene with { Load = 2 };
        Assert.False(FarmArch.StillMatches(plan, next));
        Assert.NotNull(FarmArch.Plan(next));
        Assert.False(FarmArch.StillMatches(null, null));
    }

    [Fact]
    public void MovingRecomputesFrontTileAndDemolitionDoesNotReuseOldDoor()
    {
        var scene = Scene();
        var first = FarmArch.Plan(scene);
        var moved = scene with { Owners = new[] { Arch with { Door = new(7, 2) } } };
        Assert.False(FarmArch.StillMatches(first, moved));
        Assert.Equal(new ArchTile(7, 3), Assert.IsType<ArchVisit>(FarmArch.Plan(moved)).FarmLanding);
        var gone = scene with { Owners = Array.Empty<ArchBuilding>() };
        Assert.False(FarmArch.StillMatches(first, gone));
        Assert.Null(FarmArch.Plan(gone));
    }

    [Fact]
    public void RejectsAmbiguousOrWrongBinding()
    {
        var scene = Scene();
        Assert.Null(FarmArch.Plan(scene with { Owners = new[] { Arch, Arch with { Id = "two" } } }));
        foreach (var bad in new[] { Arch with { Interior = Cottage.Home }, Arch with { Parent = "Forest" },
                     Arch with { Id = "" }, Arch with { Door = new(4, -1) }, Arch with { Door = new(4, int.MaxValue) } })
            Assert.Null(FarmArch.Plan(scene with { Owners = new[] { bad } }));
        foreach (var count in new[] { 0, 2 })
        {
            Assert.Null(FarmArch.Plan(scene with { YardCount = count }));
            Assert.Null(FarmArch.Plan(scene with { SunnyCount = count }));
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void BlockedFarmApproachOrLandingInvalidatesVisit(int x)
    {
        var scene = Scene();
        var changed = scene with { FarmFloor = scene.FarmFloor.Where(p => p.X != x).ToHashSet() };
        Assert.False(FarmArch.StillMatches(FarmArch.Plan(scene), changed));
        Assert.Null(FarmArch.Plan(changed));
    }

    [Theory]
    [InlineData(6, 7)]
    [InlineData(6, 8)]
    [InlineData(5, 1)]
    [InlineData(5, 2)]
    public void BlockedYardEndpointsRejectWholeTrip(int x, int y)
    {
        var scene = Scene();
        var floor = scene.YardFloor.ToHashSet();
        Assert.True(floor.Remove(new(x, y)));
        Assert.Null(FarmArch.Plan(scene with { YardFloor = floor }));
    }
}
