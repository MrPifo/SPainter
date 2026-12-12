using System.Numerics;
using SPainter.IO.Mesh;
using Xunit;

namespace SPainter.IO.Tests;

/// <summary>Test model from spike S3: several objects, 2 material slots in one object, parenting, odd scale, mirrored UVs.</summary>
public class MeshImporterTests
{
    static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "assets", name);

    [Theory]
    [InlineData("test.fbx")]
    [InlineData("test.obj")]
    [InlineData("test.glb")]
    public void Loads_PartsWithTangentsAndSlots(string file)
    {
        var model = MeshImporter.Load(Asset(file));
        Assert.NotEmpty(model.Parts);
        Assert.True(model.MaterialSlots.Count() >= 2, "Test model has two material slots.");
        foreach (var p in model.Parts)
        {
            Assert.Equal(p.Indices.Length, p.Submeshes.Sum(s => s.IndexCount));
            Assert.All(p.Indices, i => Assert.True(i < p.Vertices.Length));
            Assert.All(p.Vertices, v =>
            {
                Assert.InRange(v.Normal.Length(), 0.99f, 1.01f);
                Assert.True(MathF.Abs(v.Tangent.W) == 1f);
            });
        }
    }

    [Fact]
    public void AllFormats_AgreeOnSizeInMeters()
    {
        // Blender's default FBX export is 100x too big without the manual UnitScaleFactor.
        var sizes = new[] { "test.fbx", "test.obj", "test.glb" }.Select(f => { var b = MeshImporter.Load(Asset(f)).Bounds(); return b.Max - b.Min; }).ToArray();
        foreach (var s in sizes) Assert.True(Vector3.Distance(s, sizes[0]) < 0.01f * sizes[0].Length(), $"Size {s} differs from {sizes[0]}");
        Assert.InRange(sizes[0].Length(), 0.5f, 50f);
    }

    [Fact]
    public void Rejects_UnknownFile() => Assert.ThrowsAny<Exception>(() => MeshImporter.Load(Asset("missing.fbx")));
}
