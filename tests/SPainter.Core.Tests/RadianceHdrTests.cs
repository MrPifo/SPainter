using System.Text;
using SPainter.Core.Imaging;
using Xunit;

namespace SPainter.Core.Tests;

public class RadianceHdrTests
{
    static byte[] Header(int w, int h) => Encoding.ASCII.GetBytes($"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y {h} +X {w}\n");

    static (byte, byte, byte, byte) Rgbe(float r, float g, float b)
    {
        var m = MathF.Max(r, MathF.Max(g, b));
        if (m < 1e-32f) return (0, 0, 0, 0);
        var e = (int)MathF.Ceiling(MathF.Log2(m) + 1e-6f);
        var f = MathF.ScaleB(256f, -e);
        return ((byte)(r * f), (byte)(g * f), (byte)(b * f), (byte)(e + 128));
    }

    [Fact]
    public void Decodes_FlatScanlines()
    {
        var bytes = new List<byte>(Header(2, 1));
        foreach (var (r, g, b) in new[] { (1f, 0.5f, 0.25f), (4f, 2f, 0f) })
        {
            var p = Rgbe(r, g, b);
            bytes.AddRange([p.Item1, p.Item2, p.Item3, p.Item4]);
        }
        var img = RadianceHdr.Decode(bytes.ToArray());
        Assert.Equal(2, img.Width);
        Assert.Equal(1, img.Height);
        Assert.InRange(img.Pixels[0], 0.99f, 1.01f);
        Assert.InRange(img.Pixels[1], 0.49f, 0.51f);
        Assert.InRange(img.Pixels[4], 3.95f, 4.05f);
        Assert.Equal(1f, img.Pixels[3]);
    }

    [Fact]
    public void Decodes_RleScanlines()
    {
        const int w = 16;
        var bytes = new List<byte>(Header(w, 1)) { 2, 2, 0, w };
        var p = Rgbe(2f, 1f, 0.5f);
        // Each channel: one run of 16 equal bytes.
        foreach (var v in new[] { p.Item1, p.Item2, p.Item3, p.Item4 }) bytes.AddRange([(byte)(128 + w), v]);
        var img = RadianceHdr.Decode(bytes.ToArray());
        Assert.Equal(w, img.Width);
        Assert.InRange(img.Pixels[(w - 1) * 4], 1.97f, 2.03f);
        Assert.InRange(img.Pixels[(w - 1) * 4 + 2], 0.49f, 0.51f);
    }

    [Fact]
    public void Rejects_OtherFiles() => Assert.Throws<FormatException>(() => RadianceHdr.Decode("PNG"u8.ToArray()));

    [Fact]
    public void Downscale_KeepsAverage()
    {
        var src = new ImageRgba32F(4, 2, [.. Enumerable.Range(0, 8).SelectMany(i => new[] { (float)i, 0f, 0f, 1f })]);
        var dst = RadianceHdr.Downscale(src, 2);
        Assert.Equal(1, dst.Height);
        Assert.Equal((0 + 1 + 4 + 5) / 4f, dst.Pixels[0], 3);
    }
}
