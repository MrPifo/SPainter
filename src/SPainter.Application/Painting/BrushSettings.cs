using System.Text.Json;
using System.Text.Json.Serialization;
using SPainter.Application.Library;
using SPainter.Core.Parameters;

namespace SPainter.Application.Painting;

public enum PaintTool { Navigate, Paint, Erase, Fill, Picker, Object, Particles, Clone, Smudge }
public enum ParticleKind { Spray, Rain, Drips, Sparks }
public enum FillMode { Part, Triangle, Island, TextureSet }
public enum SymmetryAxis { None, X, Y, Z }

/// <summary>
/// The brush (app state, not part of the document, not undoable). Presets are JSON files in the Brushes library folder.
/// Sizes are screen pixels; the stroke turns them into world radii at the hit distance.
/// </summary>
public sealed record BrushSettings
{
    public string Name { get; init; } = "Round";
    public float Size { get; init; } = 40;
    public float Hardness { get; init; } = 0.6f;
    public float Flow { get; init; } = 0.6f;
    public float Opacity { get; init; } = 1f;
    /// <summary>Distance between dabs in brush diameters.</summary>
    public float Spacing { get; init; } = 0.12f;
    public float SizeJitter { get; init; }
    public float AngleJitter { get; init; }
    public bool FollowStroke { get; init; }
    /// <summary>Alpha (stamp) name, or empty for a round brush.</summary>
    public string Alpha { get; init; } = "";
    public bool PressureSize { get; init; } = true;
    public bool PressureFlow { get; init; } = true;
    /// <summary>0 = off, 1 = heavy smoothing (lazy mouse).</summary>
    public float Smoothing { get; init; } = 0.3f;
    public bool Occlusion { get; init; } = true;

    // Material the brush puts down (sRGB hex colors).
    public string Color { get; init; } = "#B0B0B0";
    public float Roughness { get; init; } = 0.5f;
    public float Metallic { get; init; }
    /// <summary>Specular color (sRGB), used instead of metallic in specular projects.</summary>
    public string Specular { get; init; } = "#383838";
    public float Height { get; init; }
    public string Emission { get; init; } = "#000000";
    public bool UseColor { get; init; } = true;
    public bool UseRoughness { get; init; } = true;
    public bool UseMetallic { get; init; } = true;
    public bool UseHeight { get; init; }
    public bool UseEmission { get; init; }

    public ColorRgba ColorLinear => ColorRgba.FromSrgbHex(Color);
    public ColorRgba EmissionLinear => ColorRgba.FromSrgbHex(Emission);
    public ColorRgba SpecularLinear => ColorRgba.FromSrgbHex(Specular);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };

    public static IReadOnlyList<BrushSettings> BuiltIn { get; } =
    [
        new() { Name = "Round" },
        new() { Name = "Round Soft", Hardness = 0.05f, Flow = 0.35f },
        new() { Name = "Round Hard", Hardness = 0.95f, Flow = 1f, Spacing = 0.08f },
        new() { Name = "Splatter", Alpha = "Splatter", Size = 80, Flow = 0.8f, AngleJitter = 1f, SizeJitter = 0.4f, Spacing = 0.5f },
        new() { Name = "Grunge", Alpha = "Grunge", Size = 120, Flow = 0.5f, AngleJitter = 1f, Spacing = 0.35f },
        new() { Name = "Scratches", Alpha = "Scratches", Size = 90, Flow = 0.9f, AngleJitter = 1f, Spacing = 0.6f },
    ];

    /// <summary>Built-in presets plus *.json in the Brushes folder (user wins on equal names).</summary>
    public static IReadOnlyList<BrushSettings> LoadPresets()
    {
        var all = BuiltIn.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(LibraryPaths.Brushes))
            foreach (var f in Directory.EnumerateFiles(LibraryPaths.Brushes, "*.json"))
                try { if (JsonSerializer.Deserialize<BrushSettings>(File.ReadAllText(f), Json) is { } b) all[b.Name] = b; }
                catch (Exception) { /* broken preset files are skipped */ }
        return [.. all.Values];
    }

    public string Save()
    {
        Directory.CreateDirectory(LibraryPaths.Brushes);
        var file = Path.Combine(LibraryPaths.Brushes, string.Concat(Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json");
        File.WriteAllText(file, JsonSerializer.Serialize(this, Json));
        return file;
    }
}
