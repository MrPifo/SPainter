using System.Numerics;

namespace SPainter.Core.Parameters;

public enum ParameterType { Float, Int, Bool, Color, Enum, Vector2, Vector3, Seed, Texture }

public enum ParameterHint { None, Slider, Percent, Angle }

/// <summary>
/// Describes one parameter of a layer, generator or filter. The same descriptor drives the
/// properties panel, the MCP JSON schema, serialization and validation.
/// </summary>
public sealed record ParameterDescriptor(string Id, ParameterType Type, object Default, string Description)
{
    public float? Min { get; init; }
    public float? Max { get; init; }
    public float? SoftMin { get; init; }
    public float? SoftMax { get; init; }
    public ParameterHint Hint { get; init; }
    public IReadOnlyList<string> EnumValues { get; init; } = [];
    public string DisplayName { get; init; } = "";

    public string Label => DisplayName.Length > 0 ? DisplayName : Id;

    public static ParameterDescriptor Float(string id, float def, float min, float max, string description, ParameterHint hint = ParameterHint.Slider)
        => new(id, ParameterType.Float, def, description) { Min = min, Max = max, Hint = hint };

    public static ParameterDescriptor Color(string id, ColorRgba def, string description)
        => new(id, ParameterType.Color, def, description);

    public static ParameterDescriptor Bool(string id, bool def, string description)
        => new(id, ParameterType.Bool, def, description);

    public static ParameterDescriptor Int(string id, int def, int min, int max, string description)
        => new(id, ParameterType.Int, def, description) { Min = min, Max = max };

    /// <summary>Image file path (empty = none). Saved into the project file as a resource.</summary>
    public static ParameterDescriptor Texture(string id, string description)
        => new(id, ParameterType.Texture, "", description);

    public static ParameterDescriptor Choice(string id, string def, IReadOnlyList<string> values, string description)
        => new(id, ParameterType.Enum, def, description) { EnumValues = values };

    /// <summary>Converts and validates a value for this parameter. Throws <see cref="ParameterException"/> with a helpful message.</summary>
    public object Coerce(object? value)
    {
        try
        {
            object result = Type switch
            {
                ParameterType.Float => Clamp(Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture)),
                ParameterType.Int or ParameterType.Seed => (int)Clamp(Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)),
                ParameterType.Bool => Convert.ToBoolean(value, System.Globalization.CultureInfo.InvariantCulture),
                ParameterType.Color => value switch
                {
                    ColorRgba c => c,
                    string s => ColorRgba.FromSrgbHex(s),
                    _ => throw new InvalidCastException()
                },
                ParameterType.Enum => value is string e && EnumValues.Contains(e) ? e : throw new InvalidCastException(),
                ParameterType.Texture => value as string ?? (value == null ? "" : throw new InvalidCastException()),
                ParameterType.Vector2 => value is Vector2 v2 ? v2 : throw new InvalidCastException(),
                ParameterType.Vector3 => value is Vector3 v3 ? v3 : throw new InvalidCastException(),
                _ => throw new InvalidCastException()
            };
            return result;
        }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException)
        {
            throw new ParameterException($"Invalid value '{value}' for parameter '{Id}' ({Type}). {Expectation()}");
        }
    }

    float Clamp(float v) => Math.Clamp(v, Min ?? float.MinValue, Max ?? float.MaxValue);

    string Expectation() => Type switch
    {
        ParameterType.Float or ParameterType.Int => $"Expected a number in [{Min}, {Max}].",
        ParameterType.Color => "Expected sRGB hex like #8B4513.",
        ParameterType.Enum => $"Expected one of: {string.Join(", ", EnumValues)}.",
        ParameterType.Texture => "Expected an image file path (PNG, JPG, TGA) or an empty string.",
        _ => $"Expected {Type}."
    };
}

public sealed class ParameterException(string message) : Exception(message);
