using SPainter.Core.Config;
using SPainter.Application.Library;
using SPainter.IO.Images;

namespace SPainter.Application.Painting;

/// <summary>Brush alphas (stamp shapes): procedural built-ins plus gray images from the Alphas library folder.</summary>
public static class BrushAlphas
{
    public static int Size { get; } = AppConfig.Limits.Images.BrushAlphaSize;

    public static IReadOnlyList<string> Names()
    {
        var names = new List<string> { "Splatter", "Grunge", "Scratches", "Square" };
        if (Directory.Exists(LibraryPaths.Alphas))
            names.AddRange(Directory.EnumerateFiles(LibraryPaths.Alphas).Where(ImageFile.IsSupported).Select(Path.GetFileNameWithoutExtension).OfType<string>());
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Gray pixels (Size x Size) of an alpha, or null when it does not exist.</summary>
    public static byte[]? Load(string name)
    {
        switch (name)
        {
            case "Splatter": return Procedural((x, y, r) => Blob(x, y, r, 7, 0.55f));
            case "Grunge": return Procedural((x, y, r) => Smooth(1 - r) * Noise(x * 9, y * 9, 3) is var n && n > 0.35f ? MathF.Min(1, (n - 0.35f) * 3) : 0);
            case "Scratches": return Procedural((x, y, r) => Smooth(1 - r) * Scratch(x, y));
            case "Square": return Procedural((x, y, r) => MathF.Max(MathF.Abs(x), MathF.Abs(y)) < 0.9f ? 1 : 0);
        }
        var file = Directory.Exists(LibraryPaths.Alphas)
            ? Directory.EnumerateFiles(LibraryPaths.Alphas).FirstOrDefault(f => ImageFile.IsSupported(f) && Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase))
            : null;
        return file == null ? null : ImageFile.ResizeSquare(ImageFile.LoadGray(file), Size).Pixels;
    }

    static byte[] Procedural(Func<float, float, float, float> f)
    {
        var px = new byte[Size * Size];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) / Size * 2 - 1, v = (y + 0.5f) / Size * 2 - 1;
                var r = MathF.Sqrt(u * u + v * v);
                px[y * Size + x] = (byte)(Math.Clamp(r > 1 ? 0 : f(u, v, r), 0, 1) * 255);
            }
        return px;
    }

    static float Smooth(float v) => Math.Clamp(v * 3, 0, 1);

    static float Blob(float x, float y, float r, int drops, float size)
    {
        var v = r < size * 0.6f ? 1f : 0f;
        var rng = new Random(drops);
        for (var i = 0; i < drops * 3; i++)
        {
            float a = rng.NextSingle() * MathF.Tau, d = 0.3f + rng.NextSingle() * 0.6f, s = 0.04f + rng.NextSingle() * 0.12f;
            float dx = x - MathF.Cos(a) * d, dy = y - MathF.Sin(a) * d;
            if (dx * dx + dy * dy < s * s) v = 1;
        }
        return v;
    }

    static float Scratch(float x, float y)
    {
        var rng = new Random(11);
        var v = 0f;
        for (var i = 0; i < 18; i++)
        {
            float a = rng.NextSingle() * MathF.PI, c = rng.NextSingle() * 1.6f - 0.8f, w = 0.004f + rng.NextSingle() * 0.012f;
            var d = MathF.Abs(MathF.Cos(a) * y - MathF.Sin(a) * x - c);
            if (d < w) v = MathF.Max(v, 1 - d / w);
        }
        return v;
    }

    static float Noise(float x, float y, int seed)
    {
        float Hash(int ix, int iy) => ((ix * 73856093) ^ (iy * 19349663) ^ (seed * 83492791)) % 1000 / 1000f is var h && h < 0 ? -h : h;
        float sum = 0, amp = 0.5f;
        for (var o = 0; o < 4; o++)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            var n = Lerp(Lerp(Hash(ix, iy), Hash(ix + 1, iy), fx), Lerp(Hash(ix, iy + 1), Hash(ix + 1, iy + 1), fx), fy);
            sum += n * amp; amp *= 0.5f; x *= 2.1f; y *= 2.1f;
        }
        return sum / 0.9375f;
    }

    static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
