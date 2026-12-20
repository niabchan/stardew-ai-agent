using Sunny.Companion.Core;
using Xunit;

namespace Sunny.Companion.Tests;

public class ArchContentTests
{
    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", name));
    private static ArchContent Content() => Assert.IsType<ArchContent>(
        ArchContent.Read(Read("FarmArch.json"), Read(ArchLayout.Image)));

    [Fact]
    public void ReviewedPairAndUniqueIdRequired()
    {
        var content = Content();
        Assert.Equal("Sunny's Garden Gate", content.Name);
        Assert.True(content.CanAdd(new[] { "Shed" }));
        Assert.False(content.CanAdd(new[] { ArchLayout.TypeId.ToLowerInvariant() }));
        var data = Read("FarmArch.json");
        var image = Read(ArchLayout.Image);
        Assert.Null(ArchContent.Read(null, image));
        Assert.Null(ArchContent.Read(data, null));
        Assert.Null(ArchContent.Read(data[..^1], image));
        Assert.Null(ArchContent.Read(data, image[..^1]));
    }

    private static ArchScene Scene(int x)
    {
        var farm = Enumerable.Range(1, 10).Select(i => new ArchTile(i, 3)).ToHashSet();
        var yard = (from i in Enumerable.Range(1, 10)
                    from j in Enumerable.Range(1, 8) select new ArchTile(i, j)).ToHashSet();
        var arch = new ArchBuilding("one", "Farm", Cottage.Yard, new(x, 2));
        return new(1, new[] { arch }, 1, 1, new(1, 3), farm, yard);
    }

    [Fact]
    public void DeferredEditRequiresFreshMatchingVisit()
    {
        var content = Content();
        var scene = Scene(5);
        var plan = FarmArch.Plan(scene);
        const string original = "5 1 Niabchan_SunnyHome 5 7";
        var result = content.Bind(original, plan, Scene(5));
        Assert.Equal("6 8 Farm 5 3 " + original, result);
        Assert.Null(content.Bind(result, plan, scene));
        Assert.Null(content.Bind(null, plan, scene));
        Assert.Null(content.Bind(original, null, scene));
        Assert.Null(content.Bind(original, plan, null));
        Assert.Null(content.Bind(original, plan, Scene(6)));
        Assert.Null(content.Bind(original, plan, scene with { Load = 2 }));
        Assert.Null(content.Bind(original, plan, scene with { Owners = Array.Empty<ArchBuilding>() }));
        var changed = scene.FarmFloor.ToHashSet();
        changed.Add(new(4, 2));
        Assert.Null(content.Bind(original, plan, scene with { FarmFloor = changed }));
    }
}
