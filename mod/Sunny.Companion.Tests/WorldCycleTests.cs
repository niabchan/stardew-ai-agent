using System.Xml.Linq;
using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class WorldCycleTests
{
    private static readonly TrialBinding Pin = new("Test_Spring_42", 42, new string('a', 64), new string('b', 64));
    private static readonly TrialEvidence Good = new(Pin, 1, true, true, true, true, true);
    private static readonly Guid Id = Guid.NewGuid();
    private static string FilePath(string file) => Path.Combine(AppContext.BaseDirectory, "assets", file);
    private static readonly ArchContent Content = ArchContent.Read(
        File.ReadAllBytes(FilePath("FarmArch.json")), File.ReadAllBytes(FilePath("FarmArch.png")))!;

    private static WorldCycle Start(bool loaded = true)
    {
        var gate = new TrialGate();
        Assert.True(gate.Begin(Pin, Good));
        var cycle = new WorldCycle(gate);
        if (loaded)
            Assert.True(cycle.Loaded(1, Good));
        return cycle;
    }

    private static WorldSample Observe(int x = 5)
    {
        var map = XElement.Load(FilePath("Yard.tmx"));
        var original = (string)map.Descendants("property").Single(p => (string?)p.Attribute("name") == "Warp").Attribute("value")!;
        var layers = map.Elements("layer").ToDictionary(l => (string)l.Attribute("name")!,
            l => l.Element("data")!.Value.Split(',').Select(int.Parse).ToArray());
        var yard = Enumerable.Range(0,120)
            .Where(i => layers["Back"][i] != 0 && layers["Buildings"][i] == 0)
            .Select(i => new ArchTile(i % 12, i / 12)).ToHashSet();
        yard.Remove(new(Cottage.X, Cottage.YardY));
        var owner = new GateReading(Id, ArchLayout.TypeId, "Farm", Cottage.Yard, false, false,
            new(x - 1, 2), new(3, 1), new(1, 0));
        var reading = FarmObservation.Inspect(1, 1, 1, 1, new[] { owner }, _ => FrontTile.Clear);
        var building = new ArchBuilding(Id.ToString("D"), "Farm", Cottage.Yard, new(x, 2));
        var farm = new HashSet<ArchTile> { new(x, 3), new(x, 4) };
        return new(reading, new ArchScene(1, new[] { building }, 1, 1, new(x, 4), farm, yard), original);
    }

    [Fact]
    public void LoadMoveAndTitleNeverReuseOldTarget()
    {
        var cycle = Start(false);
        var sample = Observe();
        Assert.Null(cycle.Sample(Good, sample, Content));
        Assert.True(cycle.Loaded(1, Good));
        Assert.Null(cycle.Sample(Good, sample, Content));
        Assert.Equal("6 8 Farm 5 3 " + sample.YardWarp, cycle.Sample(Good, Observe(), Content));
        Assert.Null(cycle.Sample(Good, Observe(8), Content));
        Assert.Equal("6 8 Farm 8 3 " + sample.YardWarp, cycle.Sample(Good, Observe(8), Content));
        cycle.Invalidate();
        Assert.Null(cycle.Sample(Good, Observe(8), Content));
        cycle.Stop();
        Assert.False(cycle.Loaded(2, Good));
        Assert.Null(cycle.Sample(Good, sample, Content));
        Assert.Equal(WorldPhase.Stopped, cycle.Phase);
    }

    [Fact]
    public void DetachedFloorCopyDetectsSameDistanceChanges()
    {
        var cycle = Start();
        var sample = Observe();
        Assert.Null(cycle.Sample(Good, sample, Content));
        var floor = (HashSet<ArchTile>)sample.Scene.YardFloor;
        Assert.True(floor.Remove(new(1, 8)));
        Assert.Null(cycle.Sample(Good, sample, Content));
        Assert.NotNull(cycle.Sample(Good, sample, Content));
    }

    [Fact]
    public void MissingOrConflictingInputForgetsBothSamples()
    {
        var s = Observe();
        var blocked = s.Scene.YardFloor.ToHashSet();
        blocked.Remove(FarmArch.Exit);
        foreach (var bad in new WorldSample?[] { null, s with { YardWarp = "other" },
            s with { Observation = s.Observation with { Owner = Guid.NewGuid() } },
            s with { Observation = s.Observation with { Finding = FarmFinding.Blocked } },
            s with { Scene = s.Scene with { YardFloor = blocked } },
            s with { Scene = s.Scene with { SunnyCount = 2 } },
            s with { Scene = s.Scene with { Owners = Array.Empty<ArchBuilding>() } } })
        {
            var cycle = Start();
            Assert.Null(cycle.Sample(Good, s, Content));
            Assert.NotNull(cycle.Sample(Good, s, Content));
            Assert.Null(cycle.Sample(Good, bad, Content));
            Assert.Equal(WorldPhase.Waiting, cycle.Phase);
            Assert.Null(cycle.Sample(Good, s, Content));
            Assert.Null(cycle.Sample(Good, s, null));
            Assert.Null(cycle.Sample(Good, s, Content));
        }
    }

    [Fact]
    public void SecondLoadOrEvidenceLossIsTerminal()
    {
        var cycle = Start();
        var s = Observe();
        Assert.False(cycle.Loaded(2, Good));
        Assert.Equal(WorldPhase.Stopped, cycle.Phase);
        cycle = Start();
        Assert.Null(cycle.Sample(Good, s, Content));
        Assert.Null(cycle.Sample(Good with { CloudOff = false }, s, Content));
        Assert.Equal(WorldPhase.Stopped, cycle.Phase);
        cycle = Start();
        Assert.Null(cycle.Sample(Good, s with { Scene = s.Scene with { Load = 2 } }, Content));
        Assert.Equal(WorldPhase.Stopped, cycle.Phase);
    }
}
