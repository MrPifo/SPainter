using SPainter.IO.ProjectFiles;
using Xunit;

namespace SPainter.IO.Tests;

public class PaintCodecTests
{
    const int Size = 600; // more than one strip
    /// <summary>A layer as painting makes it: blobs with soft edges, repeated coverage, noise, empty channels.</summary>
    static byte[][] Layer(int channels, int textures)
    {
        var rng = new Random(7);
        return [.. Enumerable.Range(0, textures).Select(t =>
        {
            var values = new ushort[Size * Size * channels];
            for (var i = 0; i < Size * Size; i++)
            {
                int dx = i % Size - 300, dy = i / Size - 480;
                var cover = (ushort)Math.Clamp((150 - Math.Sqrt(dx * dx + dy * dy)) * 400, 0, 15360);
                for (var c = 0; c < channels; c++)
                    values[i * channels + c] = t == 2 ? (ushort)0 : t == 3 ? (ushort)rng.Next(65536) : c % 2 == 1 || channels == 1 ? cover : cover == 0 ? (ushort)0 : (ushort)(12000 + rng.Next(3));
            }
            var bytes = new byte[values.Length * 2];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        })];
    }

    [Theory]
    [InlineData(4, 5)]
    [InlineData(1, 1)]
    public void PackedPaint_ComesBackBitForBit(int channels, int textures)
    {
        var layer = Layer(channels, textures);
        var packed = PaintCodec.Pack(Size, layer)!;
        var back = PaintCodec.Unpack(Size, packed);
        Assert.Equal(layer.Length, back.Length);
        for (var i = 0; i < layer.Length; i++) Assert.True(layer[i].AsSpan().SequenceEqual(back[i]), $"texture {i}");
        Assert.True(packed.Length < layer.Sum(t => t.Length) / 2);
    }

    [Fact]
    public void OtherShapes_AreNotPacked() => Assert.Null(PaintCodec.Pack(64, [new byte[10]]));
}
