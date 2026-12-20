using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class ArchLayoutTests
{
    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "assets", name);

    [Fact]
    public void BuildingEntryMatchesArtAndPlanner()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Asset("FarmArch.json")));
        var entry = Assert.Single(doc.RootElement.EnumerateObject());
        Assert.Equal(ArchLayout.TypeId, entry.Name);
        var data = entry.Value;
        Assert.Equal("FALSE", data.GetProperty("BuildCondition").GetString());
        Assert.Equal(Cottage.Yard, data.GetProperty("NonInstancedIndoorLocation").GetString());
        Assert.False(data.TryGetProperty("IndoorMap", out _));
        Assert.Equal(ArchLayout.Texture, data.GetProperty("Texture").GetString());
        ArchTile Point(string key) => new(data.GetProperty(key).GetProperty("X").GetInt32(),
            data.GetProperty(key).GetProperty("Y").GetInt32());
        Assert.Equal(new ArchTile(ArchLayout.Width, ArchLayout.Height), Point("Size"));
        Assert.Equal(ArchLayout.HumanDoor, Point("HumanDoor"));
        Assert.Equal(new ArchTile(0, 0), Point("SourceRect"));
        var png = File.ReadAllBytes(Asset(ArchLayout.Image));
        Assert.Equal("1800351DFF47BB6323A74995CE106E0D3DB9355029E917AFB579B25390E43063",
            Convert.ToHexString(SHA256.HashData(png)));
        int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        int h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        Assert.Equal(16 * ArchLayout.Width, w);
        Assert.Equal(64, h);
        Assert.Equal(w, data.GetProperty("SourceRect").GetProperty("Width").GetInt32());
        Assert.Equal(h, data.GetProperty("SourceRect").GetProperty("Height").GetInt32());
    }

    private static HashSet<ArchTile> Space(int x) =>
        new() { new(x, 4), new(x + 1, 4), new(x + 2, 4), new(x + 1, 5) };

    [Theory]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    [InlineData(5, 4)]
    [InlineData(4, 5)]
    public void NeedsBothPostsDoorAndApproach(int x, int y)
    {
        var cells = Space(3);
        Assert.True(cells.Remove(new ArchTile(x, y)));
        Assert.Null(ArchLayout.Place("one", new(3, 4), cells));
    }

    [Fact]
    public void RehearsesWarpOrderWithoutChangingTheMap()
    {
        var map = XElement.Load(Asset("Yard.tmx"));
        var warp = map.Descendants("property").Single(p => (string?)p.Attribute("name") == "Warp");
        string current = (string)warp.Attribute("value")!;
        var layers = map.Elements("layer").ToDictionary(l => (string)l.Attribute("name")!,
            l => l.Element("data")!.Value.Split(',').Select(int.Parse).ToArray());
        var yard = Enumerable.Range(0, 120)
            .Where(i => layers["Back"][i] != 0 && layers["Buildings"][i] == 0)
            .Select(i => new ArchTile(i % 12, i / 12)).ToHashSet();
        var farm = Enumerable.Range(1, 9).Select(x => new ArchTile(x, 5)).ToHashSet();
        ArchScene Build(int x) => new(1, new[] { Assert.IsType<ArchBuilding>(
            ArchLayout.Place("one", new(x, 4), Space(x))) }, 1, 1, new(1, 5), farm, yard);
        var scene = Build(3);
        var visit = Assert.IsType<ArchVisit>(FarmArch.Plan(scene));
        var preview = ArchLayout.PreviewWarps(current, visit, scene);
        Assert.Equal("6 8 Farm 4 5 5 1 Niabchan_SunnyHome 5 7", preview);
        Assert.Equal(FarmArch.Arrival, new ArchTile(FarmArch.Exit.X, FarmArch.Exit.Y - 1));
        Assert.Null(ArchLayout.PreviewWarps(preview!, visit, scene));
        var moved = Build(7);
        Assert.Null(ArchLayout.PreviewWarps(current, visit, moved));
        var next = Assert.IsType<ArchVisit>(FarmArch.Plan(moved));
        Assert.Equal("6 8 Farm 8 5 " + current, ArchLayout.PreviewWarps(current, next, moved));
        Assert.Equal(current, (string?)warp.Attribute("value"));
    }
}
