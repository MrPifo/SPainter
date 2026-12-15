using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SPainter.Application.Library;
using SPainter.Application.Painting;

namespace SPainter.App.Services;

/// <summary>
/// Picture of the brush for the brush panel, computed on the CPU, on a clear background: a stroke of a slightly shaky
/// hand with all brush settings, below it the material on a sphere and one press. A sketch, not the viewport renderer.
/// </summary>
public static class BrushPreview
{
    const int StrokeHeight = 168, Cell = 84;
    public const int Width = 480, Height = StrokeHeight + Cell;
    const float StrokeRadius = 30;
    static readonly Vector3 Light = Vector3.Normalize(new(-0.5f, 0.6f, 0.62f)), View = Vector3.UnitZ, Plate = new(0.18f);
    static readonly Dictionary<string, byte[]?> Alphas = [];

    public static Bitmap Render(BrushSettings brush, bool specularFlow = false)
    {
        var pixels = Pixels(brush, specularFlow);
        var bitmap = new WriteableBitmap(new PixelSize(Width, Height), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
            for (var y = 0; y < Height; y++) Marshal.Copy(pixels, y * Width, buffer.Address + y * buffer.RowBytes, Width);
        return bitmap;
    }
    /// <summary>The picture as premultiplied BGRA, <see cref="Width"/> x <see cref="Height"/>.</summary>
    public static int[] Pixels(BrushSettings brush, bool specularFlow = false)
    {
        var alpha = Alpha(brush.Alpha);
        var (c, e) = (brush.ColorLinear, brush.EmissionLinear);
        var color = brush.UseColor ? new Vector3(c.R, c.G, c.B) : Plate;
        var rough = brush.UseRoughness ? brush.Roughness : 0.5f;
        var metal = brush.UseMetallic ? brush.Metallic : 0;
        var emission = brush.UseEmission ? new Vector3(e.R, e.G, e.B) : Vector3.Zero;
        var height = brush.UseHeight ? brush.Height : 0;
        var pixels = new int[Width * Height]; // transparent
        var sp = brush.SpecularLinear;
        Vector3? specular = !specularFlow ? null : brush.UseMetallic ? new Vector3(sp.R, sp.G, sp.B) : new Vector3(0.04f);
        int Painted(float k, Vector3 normal) => Pack(Shade(color, rough, metal, specular, normal) + emission, Math.Clamp(k, 0, 1));
        var cover = Stroke(brush, alpha);
        float At(int x, int y) => cover[Math.Clamp(y, 0, StrokeHeight - 1) * Width + Math.Clamp(x, 0, Width - 1)];
        for (var y = 0; y < StrokeHeight; y++)
            for (var x = 0; x < Width; x++)
                pixels[y * Width + x] = Painted(brush.Opacity * At(x, y),
                    Vector3.Normalize(new Vector3(-(At(x + 1, y) - At(x - 1, y)) * height * 3, (At(x, y + 1) - At(x, y - 1)) * height * 3, 1)));
        for (var y = 0; y < Cell; y++)
            for (var x = 0; x < Cell; x++)
            {
                var p = new Vector2((x + 0.5f) / Cell * 2 - 1, 1 - (y + 0.5f) / Cell * 2);
                var row = (StrokeHeight + y) * Width;
                // Sphere
                var rr = p.LengthSquared() / 0.81f;
                if (rr < 1)
                {
                    var n = new Vector3(p.X / 0.9f, p.Y / 0.9f, MathF.Sqrt(1 - rr));
                    pixels[row + x] = Painted((1 - MathF.Sqrt(rr)) * Cell * 0.45f, n);
                }
                // One press
                pixels[row + Cell + 12 + x] = Painted(brush.Flow * brush.Opacity * Stamp(brush, alpha, p / 0.9f), Vector3.UnitZ);
            }
        Divider(pixels, 12, StrokeHeight, Width - 24, false);
        Divider(pixels, Cell + 6, StrokeHeight + 12, Cell - 24, true);
        return pixels;
    }
    /// <summary>A soft line between the pictures that fades out at both ends.</summary>
    static void Divider(int[] pixels, int x, int y, int length, bool down)
    {
        for (var i = 0; i < length; i++)
        {
            var v = (int)(46 * MathF.Sin(MathF.PI * (i + 0.5f) / length));
            pixels[down ? (y + i) * Width + x : y * Width + x + i] = v << 24 | v << 16 | v << 8 | v;
        }
    }

    /// <summary>Coverage of an S-shaped stroke, dab by dab as painting does it. The pen is pressed hardest in the middle.</summary>
    static float[] Stroke(BrushSettings brush, byte[]? alpha)
    {
        var cover = new float[Width * StrokeHeight];
        var random = new Random(3); // the same picture for the same settings
        float Jitter() => random.NextSingle() * 2 - 1;
        // The hand: an S with a small tremor, which smoothing pulls straight like in the view.
        static Vector2 Hand(float t) => new(40 + t * (Width - 80), StrokeHeight / 2f + 40 * MathF.Sin(t * MathF.Tau) + 7 * MathF.Sin(t * MathF.Tau * 14));
        var leash = brush.Smoothing * brush.Smoothing * 48;
        var spacing = Math.Max(1, brush.Spacing * StrokeRadius * 2);
        var last = Hand(0);
        var until = 0f;
        for (var i = 1; i <= 600; i++)
        {
            var t = i / 600f;
            var at = Viewport.ViewportControl.Leash(last, Hand(t), leash);
            var direction = at - last;
            until -= direction.Length();
            last = at;
            if (until > 0) continue;
            until += spacing;
            var pressure = 0.25f + 0.75f * MathF.Sin(MathF.PI * t);
            var radius = StrokeRadius * (brush.PressureSize ? pressure : 1) * (1 + Jitter() * brush.SizeJitter);
            var angle = (brush.FollowStroke ? MathF.Atan2(direction.Y, direction.X) : 0) + Jitter() * MathF.PI * brush.AngleJitter;
            var flow = brush.Flow * (brush.PressureFlow ? pressure : 1);
            if (radius < 0.5f) continue;
            var (sin, cos) = MathF.SinCos(angle);
            var reach = radius * 1.5f; // a turned square stamp reaches past its radius
            for (var y = Math.Max(0, (int)(at.Y - reach)); y < Math.Min(StrokeHeight, at.Y + reach + 1); y++)
                for (var x = Math.Max(0, (int)(at.X - reach)); x < Math.Min(Width, at.X + reach + 1); x++)
                {
                    var v = new Vector2(x + 0.5f - at.X, at.Y - y - 0.5f) / radius;
                    if (v.LengthSquared() > 1) continue; // the engine limits a dab to its sphere
                    var a = Stamp(brush, alpha, new Vector2(cos * v.X - sin * v.Y, sin * v.X + cos * v.Y));
                    ref var c = ref cover[y * Width + x];
                    c += (1 - c) * Math.Clamp(a * flow, 0, 1);
                }
        }
        return cover;
    }

    static byte[]? Alpha(string name)
    {
        if (name.Length == 0) return null;
        if (!Alphas.TryGetValue(name, out var a)) Alphas[name] = a = BrushAlphas.Load(name);
        return a;
    }

    /// <summary>Strength of one dab at a point of the -1..1 square, as the paint shader computes it.</summary>
    static float Stamp(BrushSettings brush, byte[]? alpha, Vector2 p)
    {
        if (alpha == null) return Math.Clamp((1 - p.Length()) / Math.Max(1 - brush.Hardness, 0.03f), 0, 1);
        var (u, v) = (p.X * 0.5f + 0.5f, -p.Y * 0.5f + 0.5f);
        if (u < 0 || u >= 1 || v < 0 || v >= 1) return 0;
        return alpha[(int)(v * BrushAlphas.Size) * BrushAlphas.Size + (int)(u * BrushAlphas.Size)] / 255f;
    }

    static Vector3 Shade(Vector3 color, float rough, float metal, Vector3? specular, Vector3 n)
    {
        var half = Vector3.Normalize(Light + View);
        float nl = Math.Max(Vector3.Dot(n, Light), 0), nh = Math.Max(Vector3.Dot(n, half), 0), nv = Math.Max(n.Z, 0.05f);
        var a = Math.Max(rough * rough, 0.04f);
        var d = nh * nh * (a * a - 1) + 1;
        var spec = a * a / (d * d) * 0.25f;
        var f0 = specular ?? Vector3.Lerp(new Vector3(0.04f), color, metal);
        if (specular is { } tint) metal = Math.Max(tint.X, Math.Max(tint.Y, tint.Z)); // what is left for the diffuse part
        var fresnel = f0 + (Vector3.One - f0) * MathF.Pow(1 - nv, 5) * (1 - rough);
        // The surroundings: a bright sky above, dark ground below; rough surfaces see it blurred.
        var up = 2 * n.Z * n.Y; // height of the mirrored view ray
        var sharp = Math.Clamp((up + 0.1f) / Math.Max(rough, 0.05f) * 0.5f + 0.5f, 0, 1);
        var sky = float.Lerp(0.12f, 0.9f, sharp);
        var sky2 = float.Lerp(sky, 0.45f, rough * rough);
        var diffuse = color * (1 - metal) * (nl * 0.9f + 0.25f + n.Y * 0.08f);
        return diffuse + fresnel * sky2 + f0 * spec * nl;
    }

    static int Pack(Vector3 linear, float alpha)
    {
        static float Srgb(float v) => MathF.Pow(v / (1 + v * 0.25f), 1 / 2.2f); // soft highlights
        var a = (int)(alpha * 255);
        int B(float v) => (int)(Math.Clamp(Srgb(Math.Max(v, 0)), 0, 1) * a);
        return a << 24 | B(linear.X) << 16 | B(linear.Y) << 8 | B(linear.Z);
    }
}
