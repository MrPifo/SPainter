using SPainter.Core.Parameters;

namespace SPainter.Core.Document;

public enum MaskKind { Generator, Filter }

/// <summary>
/// One mask effect type. <see cref="OpCode"/> selects the shader branch; parameters reach the shader in schema order
/// (floats as is, bools 0/1, ints and choice indices as float). At most <see cref="MaskTypes.MaxParams"/> parameters.
/// </summary>
public sealed record MaskType(string TypeId, string DisplayName, MaskKind Kind, uint OpCode, ParameterSchema Schema, string Description)
{
    public MaskBlend DefaultBlend { get; init; } = MaskBlend.Replace;
}

/// <summary>Registry of mask generators and filters. New types need a descriptor here and a branch in mask_ops.hlsl; UI and MCP follow from the schema.</summary>
public static class MaskTypes
{
    public const int MaxParams = 12;
    public static readonly string[] Axes = ["X", "Y", "Z"];
    public static readonly string[] Directions = ["+Y (top)", "-Y (bottom)", "+X", "-X", "+Z", "-Z"];

    static ParameterDescriptor F(string id, string name, float def, float min, float max, string desc) => ParameterDescriptor.Float(id, def, min, max, desc) with { DisplayName = name };
    static ParameterDescriptor Seed() => ParameterDescriptor.Int("seed", 0, 0, 9999, "Random seed.") with { DisplayName = "Seed" };

    public static readonly IReadOnlyList<MaskType> All =
    [
        new("sp.mask.fill", "Fill", MaskKind.Generator, 1, new(
            F("value", "Value", 1, 0, 1, "Constant mask value.")), "Constant value."),
        new("sp.mask.noise", "Noise", MaskKind.Generator, 2, new(
            F("scale", "Scale", 6, 0.1f, 100, "Features per model size."),
            ParameterDescriptor.Int("octaves", 4, 1, 8, "Detail levels.") with { DisplayName = "Octaves" },
            F("persistence", "Roughness", 0.5f, 0, 1, "Strength of the finer octaves."),
            F("contrast", "Contrast", 0.4f, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter."),
            Seed()), "3D fractal noise on the surface, seamless across UV islands."),
        new("sp.mask.cells", "Cells", MaskKind.Generator, 3, new(
            F("scale", "Scale", 8, 0.1f, 100, "Cells per model size."),
            F("contrast", "Contrast", 0.3f, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter."),
            Seed()), "3D Worley cell noise."),
        new("sp.mask.edgeWear", "Edge Wear", MaskKind.Generator, 4, new(
            F("amount", "Amount", 0.5f, 0, 1, "How far the wear reaches from convex edges."),
            F("sharpness", "Sharpness", 0.6f, 0, 1, "Hardness of the wear border."),
            F("noiseScale", "Breakup Scale", 12, 0.1f, 100, "Scale of the noise that breaks up the edge."),
            F("noiseAmount", "Breakup", 0.5f, 0, 1, "Strength of the breakup noise."),
            Seed()), "Convex edges from the curvature bake, broken up with noise."),
        new("sp.mask.dirt", "Dirt", MaskKind.Generator, 5, new(
            F("amount", "Amount", 0.5f, 0, 1, "How far dirt reaches out of cavities."),
            F("sharpness", "Sharpness", 0.5f, 0, 1, "Hardness of the dirt border."),
            F("aoInfluence", "AO Influence", 0.6f, 0, 1, "Share of ambient occlusion versus cavities."),
            F("noiseScale", "Breakup Scale", 10, 0.1f, 100, "Scale of the breakup noise."),
            F("noiseAmount", "Breakup", 0.4f, 0, 1, "Strength of the breakup noise."),
            Seed()), "Cavities and occluded areas from the curvature and AO bakes."),
        new("sp.mask.ao", "Ambient Occlusion", MaskKind.Generator, 6, new(
            F("contrast", "Contrast", 0.3f, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter.")), "The baked ambient occlusion. White = open, black = occluded."),
        new("sp.mask.curvature", "Curvature", MaskKind.Generator, 7, new(
            F("contrast", "Contrast", 0.5f, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter.")), "The baked curvature. White = convex, black = concave, gray = flat."),
        new("sp.mask.gradient", "Position Gradient", MaskKind.Generator, 8, new(
            ParameterDescriptor.Choice("axis", "Y", Axes, "Axis of the gradient.") with { DisplayName = "Axis" },
            F("start", "Start", 0, 0, 1, "Start of the ramp in model bounds (0 = min)."),
            F("end", "End", 1, 0, 1, "End of the ramp in model bounds (1 = max).")), "Ramp along a world axis inside the model bounds."),
        new("sp.mask.direction", "World Direction", MaskKind.Generator, 9, new(
            ParameterDescriptor.Choice("direction", Directions[0], Directions, "Surfaces facing this way get white.") with { DisplayName = "Direction" },
            F("spread", "Spread", 0.5f, 0, 1, "Angle range that counts as facing."),
            F("sharpness", "Sharpness", 0.5f, 0, 1, "Hardness of the transition.")), "Surfaces facing a world direction, for dust or snow."),
        new("sp.mask.thickness", "Thickness", MaskKind.Generator, 11, new(
            F("contrast", "Contrast", 0.3f, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter."),
            ParameterDescriptor.Bool("invert", false, "White = thin instead of thick.") with { DisplayName = "Thin Parts" }), "The baked thickness: white = thick. For subsurface-like wear or thin-edge effects."),
        new("sp.mask.id", "ID", MaskKind.Generator, 12, new(
            ParameterDescriptor.Int("id", 0, 0, 255, "Part number in the ID bake (view 'Id' shows the colors; parts of the high poly, or of the low poly without one).") with { DisplayName = "Part" }), "Selects one part of the ID bake."),
        new("sp.mask.texture", "Image", MaskKind.Generator, 10, new(
            ParameterDescriptor.Texture("image", "Gray image (for example a grunge map). Red channel is used.") with { DisplayName = "Image" },
            ParameterDescriptor.Choice("projection", "Triplanar", ["UV", "Triplanar"], "UV or seamless triplanar mapping.") with { DisplayName = "Projection" },
            F("tiling", "Tiling", 2, 0.01f, 100, "Repeats per UV unit or per model size."),
            F("contrast", "Contrast", 0, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter.")), "Mask from an image file, e.g. grunge or scratches."),
        new("sp.mask.anchor", "Anchor", MaskKind.Generator, 13, new(
            ParameterDescriptor.Int("anchor", 0, 0, 63, "Which anchor point (0 = the first anchor below this layer, 1 = the next one down, ...).") with { DisplayName = "Anchor" },
            ParameterDescriptor.Choice("channel", "Height", ["Height", "Color"], "Read the anchor's height or the brightness of its color.") with { DisplayName = "Channel" },
            F("contrast", "Contrast", 0.5f, 0, 1, "Pushes values to black and white."),
            F("balance", "Balance", 0, -1, 1, "Shifts the mask darker or brighter.")), "Reads the stack at an anchor point below, e.g. wear that follows painted height details."),
        new("sp.mask.paint", "Paint", MaskKind.Generator, 22, new(), "Hand-painted mask. Select it and paint with the brush: paint adds, eraser removes."),
        new("sp.mask.levels", "Levels", MaskKind.Filter, 20, new(
            F("inLow", "In Low", 0, 0, 1, "Input black point."),
            F("inHigh", "In High", 1, 0, 1, "Input white point."),
            F("gamma", "Gamma", 1, 0.1f, 4, "Midtone curve."),
            F("outLow", "Out Low", 0, 0, 1, "Output black point."),
            F("outHigh", "Out High", 1, 0, 1, "Output white point.")), "Remaps the mask below."),
        new("sp.mask.invert", "Invert", MaskKind.Filter, 21, new(), "Inverts the mask below."),
    ];

    static readonly Dictionary<string, MaskType> ById = All.ToDictionary(t => t.TypeId);

    public static MaskType Get(string typeId) => ById.TryGetValue(typeId, out var t) ? t
        : throw new ParameterException($"Unknown mask type '{typeId}'. Known: {string.Join(", ", ById.Keys)}.");

    /// <summary>Parameter values in schema order as floats, for the shader.</summary>
    public static float[] Pack(ParameterBag bag)
    {
        var result = new float[MaxParams];
        var i = 0;
        foreach (var d in bag.Schema.Parameters)
        {
            if (i == MaxParams) break;
            var v = bag[d.Id];
            result[i++] = d.Type switch
            {
                ParameterType.Float => (float)v,
                ParameterType.Int or ParameterType.Seed => (int)v,
                ParameterType.Bool => (bool)v ? 1 : 0,
                ParameterType.Enum => d.EnumValues.IndexOf((string)v),
                _ => 0,
            };
        }
        return result;
    }

    static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return 0;
    }
}
