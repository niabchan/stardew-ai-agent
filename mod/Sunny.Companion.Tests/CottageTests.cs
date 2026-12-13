using System.Buffers.Binary;
using System.Xml.Linq;
using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class CottageTests
{
    private static string Asset(string file) => Path.Combine(AppContext.BaseDirectory, "assets", file);

    [Theory]
    [InlineData("Home", "5 8 Niabchan_SunnyYard 5 2", 3, 8)]
    [InlineData("Yard", "5 1 Niabchan_SunnyHome 5 7", 1, 6)]
    public void MapHasOnePairedDoorAndClearCorridor(string name, string warp, int first, int last)
    {
        var map = XElement.Load(Asset(name + ".tmx"));
        Assert.Equal(12, (int)map.Attribute("width")!);
        Assert.Equal(10, (int)map.Attribute("height")!);
        Assert.Equal(16, (int)map.Attribute("tilewidth")!);
        Assert.Equal(16, (int)map.Attribute("tileheight")!);
        Assert.Equal("CottageTiles.png", (string?)map.Descendants("image").Single().Attribute("source"));
        var properties = map.Descendants("property").ToDictionary(
            p => (string)p.Attribute("name")!, p => (string)p.Attribute("value")!);
        Assert.Equal(warp, properties["Warp"]);
        Assert.Equal(name == "Yard", properties.ContainsKey("Outdoors"));
        var layers = map.Elements("layer").ToDictionary(
            l => (string)l.Attribute("name")!, l => l.Element("data")!.Value.Split(',').Select(int.Parse).ToArray());
        Assert.Equal(new[] { "Back", "Buildings", "Front", "AlwaysFront" }, layers.Keys.ToArray());
        foreach (var layer in layers.Values)
        {
            Assert.Equal(120, layer.Length);
            Assert.All(layer, id => Assert.InRange(id, 0, 16));
        }
        Assert.DoesNotContain(0, layers["Back"]);
        for (int y = first; y <= last; y++)
            Assert.Equal(0, layers["Buildings"][12 * y + Cottage.X]);
        for (int i = 0; i < 120; i++)
            if (i < 12 || i >= 108 || i % 12 is 0 or 11)
                Assert.NotEqual(0, layers["Buildings"][i]);
    }

    [Fact]
    public void TimetableAndTraceUseTheSameTiles()
    {
        Assert.Equal($"800 {Cottage.Yard} {Cottage.X} {Cottage.YardY} 2/1600 {Cottage.Home} {Cottage.X} {Cottage.HomeY} 2",
            Cottage.Schedule);
        var binding = new Scope(Guid.NewGuid(), 1, Cottage.Actor, Guid.NewGuid(), 1);
        var steps = Enumerable.Range(Cottage.HomeY, 9 - Cottage.HomeY).Select(y => (Area.Home, y))
            .Concat(Enumerable.Range(2, Cottage.YardY - 1).Select(y => (Area.Yard, y)))
            .Append((Area.Yard, Cottage.YardY));
        var samples = steps.Select((step, tick) => new Sample(binding, tick, 480,
            new Position(step.Item1, Cottage.X * 64, step.Item2 * 64),
            step == (Area.Yard, Cottage.YardY), null));
        Assert.Equal(Evidence.RouteObserved, YardTrace.Evaluate(binding, Source.Fixture, samples, 64).Evidence);
    }

    [Theory]
    [InlineData("Sunny.png", 64, 128)]
    [InlineData("Portrait.png", 64, 64)]
    [InlineData("CottageTiles.png", 256, 16)]
    public void AssetHeaderMatchesLayout(string file, int width, int height)
    {
        var bytes = File.ReadAllBytes(Asset(file));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, bytes[..8]);
        Assert.Equal(width, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)));
        Assert.Equal(height, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)));
    }
}
