using System.Numerics;
using SPainter.Core.Geometry;
using Xunit;

namespace SPainter.Core.Tests;

public class UvOverlapTests
{
    static MeshData Triangle(string name, float u) => new()
    {
        Name = name,
        Vertices = [.. new[] { new Vector2(u, 0), new Vector2(u + 0.4f, 0), new Vector2(u, 0.4f) }.Select(uv => new MeshVertex(default, Vector3.UnitY, default, uv))],
        Indices = [0, 1, 2],
    };

    [Fact]
    public void Find_ReportsPartsThatShareTexels()
    {
        var stacked = new ModelData { SourcePath = "", Parts = [Triangle("A", 0), Triangle("B", 0)] };
        var apart = new ModelData { SourcePath = "", Parts = [Triangle("A", 0), Triangle("B", 0.5f)] };

        var overlap = Assert.Single(UvOverlaps.Find(stacked));
        Assert.Equal(("A", "B"), (overlap.PartA, overlap.PartB));
        Assert.InRange(overlap.Share, 0.9f, 1f);
        Assert.Empty(UvOverlaps.Find(apart));
    }
}
