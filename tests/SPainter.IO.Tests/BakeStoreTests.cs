using SPainter.Core.Document;
using SPainter.IO.ProjectFiles;
using Xunit;

namespace SPainter.IO.Tests;

public class BakeStoreTests
{
    const int Size = 16;

    static byte[] Halves(int channels, Func<int, float> value)
    {
        var raw = new byte[Size * Size * channels * 2];
        for (var i = 0; i < Size * Size * channels; i++) BitConverter.TryWriteBytes(raw.AsSpan(i * 2, 2), (Half)value(i));
        return raw;
    }

    static byte[][] Maps() =>
    [
        Halves(4, i => MathF.Sin(i * 0.1f)), Halves(2, i => i % 100 / 100f), Halves(1, _ => 0.5f),
        Enumerable.Range(0, Size * Size * 4).Select(i => (byte)(i * 7)).ToArray(), Halves(4, i => i % 3 - 1),
    ];

    [Theory]
    [InlineData(8, 4, 0.14f)]
    [InlineData(8, 8, 0.01f)]
    [InlineData(16, 16, 0.001f)]
    public void Codec_KeepsValuesWithinTheBitDepth(int color, int mono, float tolerance)
    {
        var maps = Maps();
        var back = BakeCodec.Decode(Size, BakeCodec.Encode(Size, maps, color, mono));
        Assert.Equal(maps[3], back[3]);
        foreach (var m in new[] { 0, 1, 2, 4 })
            for (var i = 0; i < maps[m].Length; i += 2)
                Assert.InRange((float)BitConverter.ToHalf(back[m], i) - (float)BitConverter.ToHalf(maps[m], i), -tolerance, tolerance);
    }

    [Fact]
    public void ProjectFile_KeepsBakedMapsInTheCache()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("spt-bake").FullName, "a.spt");
        BakeCache.Folder = Path.Combine(Path.GetDirectoryName(path)!, "cache");
        var bake = new BakeData("Default", Size, 2.5f, "{}", BakeCodec.Encode(Size, Maps(), 8, 8));
        ProjectFile.Save(Project.CreateDefault(), path, [], [bake]);
        var loaded = Assert.Single(ProjectFile.LoadBakes(path));
        Assert.Equal((bake.Set, bake.Size, bake.CurvatureGain), (loaded.Set, loaded.Size, loaded.CurvatureGain));
        Assert.Equal(bake.Maps, loaded.Maps);
        BakeCache.Clear();
        var missing = Assert.Single(ProjectFile.LoadBakes(path));
        Assert.Equal(bake.Id, missing.Id);
        Assert.Empty(missing.Maps);
    }
}
