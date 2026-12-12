using StbImageSharp;

namespace SPainter.IO.Images;

/// <summary>Decoded 8-bit image, rows top to bottom.</summary>
public sealed record Image8(int Width, int Height, int Channels, byte[] Pixels);

/// <summary>Image loading (PNG, JPG, TGA, BMP, PSD) through StbImageSharp (public domain / MIT).</summary>
public static class ImageFile
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".tga", ".bmp", ".psd"];
    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static Image8 LoadRgba(string path)
    {
        using var s = File.OpenRead(path);
        var img = ImageResult.FromStream(s, ColorComponents.RedGreenBlueAlpha);
        return new Image8(img.Width, img.Height, 4, img.Data);
    }

    public static Image8 LoadGray(string path)
    {
        using var s = File.OpenRead(path);
        var img = ImageResult.FromStream(s, ColorComponents.Grey);
        return new Image8(img.Width, img.Height, 1, img.Data);
    }

    /// <summary>Box resize to a square power-of-two size (alphas, thumbnails).</summary>
    public static Image8 ResizeSquare(Image8 src, int size)
    {
        var dst = new byte[size * size * src.Channels];
        for (var y = 0; y < size; y++)
        {
            int y0 = y * src.Height / size, y1 = Math.Max(y0 + 1, (y + 1) * src.Height / size);
            for (var x = 0; x < size; x++)
            {
                int x0 = x * src.Width / size, x1 = Math.Max(x0 + 1, (x + 1) * src.Width / size);
                for (var c = 0; c < src.Channels; c++)
                {
                    var sum = 0;
                    for (var yy = y0; yy < y1; yy++)
                        for (var xx = x0; xx < x1; xx++) sum += src.Pixels[(yy * src.Width + xx) * src.Channels + c];
                    dst[(y * size + x) * src.Channels + c] = (byte)(sum / ((y1 - y0) * (x1 - x0)));
                }
            }
        }
        return new Image8(size, size, src.Channels, dst);
    }
}
