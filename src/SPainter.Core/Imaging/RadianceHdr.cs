using System.Globalization;
using System.Text;

namespace SPainter.Core.Imaging;

/// <summary>Linear float RGBA image, row 0 at the top.</summary>
public sealed record ImageRgba32F(int Width, int Height, float[] Pixels);

/// <summary>Reader for Radiance .hdr (RGBE) files, flat and new-style RLE scanlines. Poly Haven HDRIs use this format.</summary>
public static class RadianceHdr
{
    public static ImageRgba32F Load(string path, int maxWidth = 0)
    {
        var data = File.ReadAllBytes(path);
        var img = Decode(data);
        return maxWidth > 0 && img.Width > maxWidth ? Downscale(img, maxWidth) : img;
    }

    public static ImageRgba32F Decode(ReadOnlySpan<byte> data)
    {
        var pos = 0;
        var magic = ReadLine(data, ref pos);
        if (!magic.StartsWith("#?", StringComparison.Ordinal)) throw new FormatException("Not a Radiance HDR file (missing #? header).");
        string line;
        while ((line = ReadLine(data, ref pos)).Length > 0)
            if (line.StartsWith("FORMAT=", StringComparison.Ordinal) && line != "FORMAT=32-bit_rle_rgbe")
                throw new FormatException($"Unsupported HDR pixel format '{line[7..]}'. Only RGBE is supported.");
        var size = ReadLine(data, ref pos).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (size.Length != 4 || size[0] != "-Y" || size[2] != "+X")
            throw new FormatException($"Unsupported HDR orientation '{string.Join(' ', size)}'. Expected '-Y h +X w'.");
        var h = int.Parse(size[1], CultureInfo.InvariantCulture);
        var w = int.Parse(size[3], CultureInfo.InvariantCulture);

        var rgbe = new byte[w * 4];
        var px = new float[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            ReadScanline(data, ref pos, rgbe, w);
            for (var x = 0; x < w; x++)
            {
                var e = rgbe[x * 4 + 3];
                var o = (y * w + x) * 4;
                if (e == 0) { px[o] = px[o + 1] = px[o + 2] = 0; }
                else
                {
                    var f = MathF.ScaleB(1f, e - 136); // 2^(e-128) / 256
                    px[o] = (rgbe[x * 4] + 0.5f) * f;
                    px[o + 1] = (rgbe[x * 4 + 1] + 0.5f) * f;
                    px[o + 2] = (rgbe[x * 4 + 2] + 0.5f) * f;
                }
                px[o + 3] = 1;
            }
        }
        return new ImageRgba32F(w, h, px);
    }

    static void ReadScanline(ReadOnlySpan<byte> d, ref int pos, byte[] line, int w)
    {
        if (w < 8 || w > 0x7FFF || d[pos] != 2 || d[pos + 1] != 2 || (d[pos + 2] & 0x80) != 0)
        {
            // Flat (uncompressed) scanline.
            d.Slice(pos, w * 4).CopyTo(line);
            pos += w * 4;
            return;
        }
        if ((d[pos + 2] << 8 | d[pos + 3]) != w) throw new FormatException("HDR scanline width mismatch.");
        pos += 4;
        for (var c = 0; c < 4; c++)
        {
            for (var x = 0; x < w;)
            {
                int count = d[pos++];
                if (count > 128)
                {
                    count -= 128;
                    var v = d[pos++];
                    for (var i = 0; i < count; i++) line[(x++) * 4 + c] = v;
                }
                else
                    for (var i = 0; i < count; i++) line[(x++) * 4 + c] = d[pos++];
            }
        }
    }

    static string ReadLine(ReadOnlySpan<byte> d, ref int pos)
    {
        var start = pos;
        while (pos < d.Length && d[pos] != '\n') pos++;
        var s = Encoding.ASCII.GetString(d[start..pos]).TrimEnd('\r');
        pos++;
        return s;
    }

    /// <summary>Box downscale to the given width (keeps aspect). IBL needs at most ~2K equirect.</summary>
    public static ImageRgba32F Downscale(ImageRgba32F src, int width)
    {
        var height = Math.Max(1, (int)Math.Round(src.Height * (double)width / src.Width));
        var dst = new float[width * height * 4];
        var sx = (double)src.Width / width;
        var sy = (double)src.Height / height;
        Parallel.For(0, height, y =>
        {
            int y0 = (int)(y * sy), y1 = Math.Max(y0 + 1, (int)((y + 1) * sy));
            for (var x = 0; x < width; x++)
            {
                int x0 = (int)(x * sx), x1 = Math.Max(x0 + 1, (int)((x + 1) * sx));
                float r = 0, g = 0, b = 0;
                for (var yy = y0; yy < y1; yy++)
                    for (var xx = x0; xx < x1; xx++)
                    {
                        var i = (yy * src.Width + xx) * 4;
                        r += src.Pixels[i]; g += src.Pixels[i + 1]; b += src.Pixels[i + 2];
                    }
                var n = 1f / ((y1 - y0) * (x1 - x0));
                var o = (y * width + x) * 4;
                dst[o] = r * n; dst[o + 1] = g * n; dst[o + 2] = b * n; dst[o + 3] = 1;
            }
        });
        return new ImageRgba32F(width, height, dst);
    }
}
