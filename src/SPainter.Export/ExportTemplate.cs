using SPainter.Core.Document;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPainter.Engine;

namespace SPainter.Export;

public enum ImageFormat { Tga, Png }
public enum NormalConvention { OpenGL, DirectX }

/// <summary>One output file of a template: which sources go into R, G, B, A, the file format, and how Unity should import it.</summary>
public sealed record ExportMapSpec
{
    public required string Name { get; init; }
    public ImageFormat Format { get; init; } = ImageFormat.Tga;
    public int BitDepth { get; init; } = 8;
    /// <summary>1 = gray (from R), 3 = RGB, 4 = RGBA.</summary>
    public int Channels { get; init; } = 4;
    public bool Srgb { get; init; }
    public ExportSource[] Sources { get; init; } = [ExportSource.Zero, ExportSource.Zero, ExportSource.Zero, ExportSource.One];
    /// <summary>Only written when some visible layer writes the channel (for example emission).</summary>
    public bool Optional { get; init; }
    public string? UnityProperty { get; init; }
    public string? UnityKeyword { get; init; }
    public bool UnityNormalMap { get; init; }
    public bool IsNormal => Sources.Any(s => s is ExportSource.NormalX or ExportSource.NormalY or ExportSource.NormalZ);
}

/// <summary>Export template: the single source of truth for export and the Unity link (plan section 8). Stored as JSON.</summary>
public sealed record ExportTemplate
{
    /// <summary>Projects of this workflow are offered the template.</summary>
    public MaterialWorkflow Workflow { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string FileNamePattern { get; init; } = "{mesh}_{set}_{map}";
    public NormalConvention Normal { get; init; } = NormalConvention.OpenGL;
    /// <summary>Unity shader for the material the link creates, or null for engine-neutral templates.</summary>
    public string? UnityShader { get; init; }
    public required IReadOnlyList<ExportMapSpec> Maps { get; init; }

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static ExportTemplate FromJson(string json) => JsonSerializer.Deserialize<ExportTemplate>(json, Json) ?? throw new InvalidDataException("Empty export template.");
}

/// <summary>Built-in templates plus user templates from the library folder (JSON, user wins on equal id).</summary>
public static class ExportTemplates
{
    static ExportSource[] S(ExportSource r, ExportSource g, ExportSource b, ExportSource a) => [r, g, b, a];
    static ExportSource[] Gray(ExportSource v) => [v, v, v, ExportSource.One];

    public static readonly ExportTemplate UnityUrpLit = new()
    {
        Id = "unity-urp-lit", Name = "Unity URP Lit", UnityShader = "Universal Render Pipeline/Lit",
        Description = "Unity 6 URP Lit (metallic workflow). Smoothness in the alpha of the metallic map. OpenGL normals. Quick-export formats: TGA, height as 16-bit PNG.",
        Maps =
        [
            new() { Name = "BaseMap", Srgb = true, Sources = S(ExportSource.BaseColorR, ExportSource.BaseColorG, ExportSource.BaseColorB, ExportSource.Opacity), UnityProperty = "_BaseMap" },
            new() { Name = "MetallicSmoothness", Sources = S(ExportSource.Metallic, ExportSource.Metallic, ExportSource.Metallic, ExportSource.Smoothness), UnityProperty = "_MetallicGlossMap", UnityKeyword = "_METALLICSPECGLOSSMAP" },
            new() { Name = "Normal", Channels = 3, Sources = S(ExportSource.NormalX, ExportSource.NormalY, ExportSource.NormalZ, ExportSource.One), UnityProperty = "_BumpMap", UnityKeyword = "_NORMALMAP", UnityNormalMap = true },
            new() { Name = "Occlusion", Channels = 1, Sources = Gray(ExportSource.AmbientOcclusion), UnityProperty = "_OcclusionMap", UnityKeyword = "_OCCLUSIONMAP" },
            new() { Name = "Height", Channels = 1, Format = ImageFormat.Png, BitDepth = 16, Sources = Gray(ExportSource.Height), UnityProperty = "_ParallaxMap", UnityKeyword = "_PARALLAXMAP" },
            new() { Name = "Emission", Channels = 3, Srgb = true, Optional = true, Sources = S(ExportSource.EmissionR, ExportSource.EmissionG, ExportSource.EmissionB, ExportSource.One), UnityProperty = "_EmissionMap", UnityKeyword = "_EMISSION" },
        ],
    };

    public static readonly ExportTemplate BasicPbr = new()
    {
        Id = "basic-pbr", Name = "Basic PBR",
        Description = "Engine-neutral maps: diffuse, normal (OpenGL), roughness, metallic, AO, 16-bit displacement, optional emission.",
        Maps =
        [
            new() { Name = "Diffuse", Channels = 3, Srgb = true, Sources = S(ExportSource.BaseColorR, ExportSource.BaseColorG, ExportSource.BaseColorB, ExportSource.One) },
            new() { Name = "Normal", Channels = 3, Sources = S(ExportSource.NormalX, ExportSource.NormalY, ExportSource.NormalZ, ExportSource.One) },
            new() { Name = "Roughness", Channels = 1, Sources = Gray(ExportSource.Roughness) },
            new() { Name = "Metallic", Channels = 1, Sources = Gray(ExportSource.Metallic) },
            new() { Name = "AO", Channels = 1, Sources = Gray(ExportSource.AmbientOcclusion) },
            new() { Name = "Displacement", Channels = 1, Format = ImageFormat.Png, BitDepth = 16, Sources = Gray(ExportSource.Height) },
            new() { Name = "Emission", Channels = 3, Srgb = true, Optional = true, Sources = S(ExportSource.EmissionR, ExportSource.EmissionG, ExportSource.EmissionB, ExportSource.One) },
        ],
    };

    public static readonly ExportTemplate UnityHdrpLit = new()
    {
        Id = "unity-hdrp-lit", Name = "Unity HDRP Lit", UnityShader = "HDRP/Lit",
        Description = "Unity HDRP Lit: mask map (R metallic, G AO, B detail mask, A smoothness), OpenGL normals, 16-bit height.",
        Maps =
        [
            new() { Name = "BaseMap", Srgb = true, Sources = S(ExportSource.BaseColorR, ExportSource.BaseColorG, ExportSource.BaseColorB, ExportSource.Opacity), UnityProperty = "_BaseColorMap" },
            new() { Name = "MaskMap", Sources = S(ExportSource.Metallic, ExportSource.AmbientOcclusion, ExportSource.One, ExportSource.Smoothness), UnityProperty = "_MaskMap", UnityKeyword = "_MASKMAP" },
            new() { Name = "Normal", Channels = 3, Sources = S(ExportSource.NormalX, ExportSource.NormalY, ExportSource.NormalZ, ExportSource.One), UnityProperty = "_NormalMap", UnityKeyword = "_NORMALMAP", UnityNormalMap = true },
            new() { Name = "Height", Channels = 1, Format = ImageFormat.Png, BitDepth = 16, Sources = Gray(ExportSource.Height), UnityProperty = "_HeightMap", UnityKeyword = "_HEIGHTMAP" },
            new() { Name = "Emission", Channels = 3, Srgb = true, Optional = true, Sources = S(ExportSource.EmissionR, ExportSource.EmissionG, ExportSource.EmissionB, ExportSource.One), UnityProperty = "_EmissiveColorMap", UnityKeyword = "_EMISSIVE_COLOR_MAP" },
        ],
    };

    public static readonly ExportTemplate UnityBuiltInStandard = new()
    {
        Id = "unity-standard", Name = "Unity Built-in Standard", UnityShader = "Standard",
        Description = "Unity Built-in render pipeline, Standard (metallic): smoothness in the metallic alpha.",
        Maps =
        [
            new() { Name = "Albedo", Srgb = true, Sources = S(ExportSource.BaseColorR, ExportSource.BaseColorG, ExportSource.BaseColorB, ExportSource.Opacity), UnityProperty = "_MainTex" },
            new() { Name = "Metallic", Sources = S(ExportSource.Metallic, ExportSource.Metallic, ExportSource.Metallic, ExportSource.Smoothness), UnityProperty = "_MetallicGlossMap", UnityKeyword = "_METALLICGLOSSMAP" },
            new() { Name = "Normal", Channels = 3, Sources = S(ExportSource.NormalX, ExportSource.NormalY, ExportSource.NormalZ, ExportSource.One), UnityProperty = "_BumpMap", UnityKeyword = "_NORMALMAP", UnityNormalMap = true },
            new() { Name = "Occlusion", Channels = 1, Sources = Gray(ExportSource.AmbientOcclusion), UnityProperty = "_OcclusionMap" },
            new() { Name = "Height", Channels = 1, Format = ImageFormat.Png, BitDepth = 16, Sources = Gray(ExportSource.Height), UnityProperty = "_ParallaxMap", UnityKeyword = "_PARALLAXMAP" },
            new() { Name = "Emission", Channels = 3, Srgb = true, Optional = true, Sources = S(ExportSource.EmissionR, ExportSource.EmissionG, ExportSource.EmissionB, ExportSource.One), UnityProperty = "_EmissionMap", UnityKeyword = "_EMISSION" },
        ],
    };

    public static readonly ExportTemplate UnrealOrm = new()
    {
        Id = "unreal-orm", Name = "Unreal Engine (ORM)", Normal = NormalConvention.DirectX,
        Description = "Unreal: base color, DirectX normals, packed ORM (R occlusion, G roughness, B metallic), optional emissive.",
        Maps =
        [
            new() { Name = "BaseColor", Channels = 3, Srgb = true, Sources = S(ExportSource.BaseColorR, ExportSource.BaseColorG, ExportSource.BaseColorB, ExportSource.One) },
            new() { Name = "Normal", Channels = 3, Sources = S(ExportSource.NormalX, ExportSource.NormalY, ExportSource.NormalZ, ExportSource.One) },
            new() { Name = "OcclusionRoughnessMetallic", Channels = 3, Sources = S(ExportSource.AmbientOcclusion, ExportSource.Roughness, ExportSource.Metallic, ExportSource.One) },
            new() { Name = "Emissive", Channels = 3, Srgb = true, Optional = true, Sources = S(ExportSource.EmissionR, ExportSource.EmissionG, ExportSource.EmissionB, ExportSource.One) },
        ],
    };

    public static readonly ExportTemplate Gltf = new()
    {
        Id = "gltf", Name = "glTF 2.0",
        Description = "glTF metal-rough: base color (+alpha), metallicRoughness (G rough, B metal), OpenGL normals, occlusion, emissive. PNG.",
        Maps =
        [
            new() { Name = "baseColor", Format = ImageFormat.Png, Srgb = true, Sources = S(ExportSource.BaseColorR, ExportSource.BaseColorG, ExportSource.BaseColorB, ExportSource.Opacity) },
            new() { Name = "metallicRoughness", Format = ImageFormat.Png, Channels = 3, Sources = S(ExportSource.One, ExportSource.Roughness, ExportSource.Metallic, ExportSource.One) },
            new() { Name = "normal", Format = ImageFormat.Png, Channels = 3, Sources = S(ExportSource.NormalX, ExportSource.NormalY, ExportSource.NormalZ, ExportSource.One) },
            new() { Name = "occlusion", Format = ImageFormat.Png, Channels = 1, Sources = Gray(ExportSource.AmbientOcclusion) },
            new() { Name = "emissive", Format = ImageFormat.Png, Channels = 3, Srgb = true, Optional = true, Sources = S(ExportSource.EmissionR, ExportSource.EmissionG, ExportSource.EmissionB, ExportSource.One) },
        ],
    };

    static ExportSource[] SpecGloss => S(ExportSource.SpecularR, ExportSource.SpecularG, ExportSource.SpecularB, ExportSource.Smoothness);
    /// <summary>A metallic template with its metallic map replaced by a specular color map.</summary>
    static ExportTemplate Specular(ExportTemplate basis, string name, string description, ExportMapSpec specular, string? shader = null) => basis with
    {
        Id = basis.Id + "-specular", Name = name, Description = description, Workflow = MaterialWorkflow.Specular, UnityShader = shader ?? basis.UnityShader,
        Maps = [.. basis.Maps.Select(m => m.Sources[0] == ExportSource.Metallic ? specular : m)],
    };
    public static readonly ExportTemplate UnityUrpLitSpecular = Specular(UnityUrpLit, "Unity URP Lit (Specular)",
        "Unity URP Lit, specular workflow: specular color with smoothness in its alpha.",
        new() { Name = "SpecularSmoothness", Srgb = true, Sources = SpecGloss, UnityProperty = "_SpecGlossMap", UnityKeyword = "_METALLICSPECGLOSSMAP" });
    public static readonly ExportTemplate UnityStandardSpecular = Specular(UnityBuiltInStandard, "Unity Built-in Standard (Specular)",
        "Unity Built-in, Standard (Specular setup): specular color with smoothness in its alpha.",
        new() { Name = "Specular", Srgb = true, Sources = SpecGloss, UnityProperty = "_SpecGlossMap", UnityKeyword = "_SPECGLOSSMAP" }, "Standard (Specular setup)");
    public static readonly ExportTemplate BasicPbrSpecular = Specular(BasicPbr, "Basic PBR (Specular)",
        "Engine-neutral maps: diffuse, specular color, normal (OpenGL), roughness, AO, 16-bit displacement, optional emission.",
        new() { Name = "Specular", Channels = 3, Srgb = true, Sources = S(ExportSource.SpecularR, ExportSource.SpecularG, ExportSource.SpecularB, ExportSource.One) });

    public static IReadOnlyList<ExportTemplate> BuiltIn { get; } = [UnityUrpLit, UnityHdrpLit, UnityBuiltInStandard, BasicPbr, UnrealOrm, Gltf, UnityUrpLitSpecular, UnityStandardSpecular, BasicPbrSpecular];

    /// <summary>Built-ins plus every *.json in <paramref name="userFolder"/>. Broken files are skipped and reported.</summary>
    public static IReadOnlyList<ExportTemplate> Load(string? userFolder, Action<string>? warn = null)
    {
        var all = BuiltIn.ToDictionary(t => t.Id);
        if (userFolder != null && Directory.Exists(userFolder))
            foreach (var f in Directory.EnumerateFiles(userFolder, "*.json"))
            {
                try { var t = ExportTemplate.FromJson(File.ReadAllText(f)); all[t.Id] = t; }
                catch (Exception e) { warn?.Invoke($"Export template '{Path.GetFileName(f)}' skipped: {e.Message}"); }
            }
        return [.. all.Values];
    }
}
