using System.Globalization;

namespace SPainter.Core.Parameters;

/// <summary>Linear-space RGBA color. UI shows sRGB hex, storage and math stay linear.</summary>
public readonly record struct ColorRgba(float R, float G, float B, float A = 1f)
{
    public static ColorRgba White => new(1, 1, 1);
    public static ColorRgba Black => new(0, 0, 0);

    /// <summary>Parses "#RRGGBB" or "#RRGGBBAA" as sRGB and converts to linear.</summary>
    public static ColorRgba FromSrgbHex(string hex)
    {
        var s = hex.Trim().TrimStart('#');
        if (s.Length is not (6 or 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            throw new FormatException($"Invalid color '{hex}'. Expected #RRGGBB or #RRGGBBAA.");
        if (s.Length == 6) v = (v << 8) | 0xFF;
        return new(ToLinear((v >> 24 & 0xFF) / 255f), ToLinear((v >> 16 & 0xFF) / 255f), ToLinear((v >> 8 & 0xFF) / 255f), (v & 0xFF) / 255f);
    }

    /// <summary>Formats as sRGB "#RRGGBB" (or "#RRGGBBAA" when alpha is not 1).</summary>
    public string ToSrgbHex()
    {
        static int Q(float c) => (int)MathF.Round(Math.Clamp(ToSrgb(c), 0, 1) * 255);
        var a = (int)MathF.Round(Math.Clamp(A, 0, 1) * 255);
        return a == 255 ? $"#{Q(R):X2}{Q(G):X2}{Q(B):X2}" : $"#{Q(R):X2}{Q(G):X2}{Q(B):X2}{a:X2}";
    }

    public static float ToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    public static float ToSrgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
}
