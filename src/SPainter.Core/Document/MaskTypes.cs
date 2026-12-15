using SPainter.Core.Parameters;

namespace SPainter.Core.Document;

public enum MaskKind { Generator, Filter }
/// <summary>Group of a type in the picker. Hidden types still load but are not offered.</summary>
public enum MaskCategory { Paint, Noise, Grunge, Scratches, Patterns, Images, Mesh, Filter, Hidden }

/// <summary>
/// One mask effect type. <see cref="OpCode"/> selects the shader branch. The first <see cref="OwnCount"/> parameters of the schema reach the shader in
/// schema order (floats as is, bools 0/1, ints and choice indices as float; at most <see cref="MaskTypes.MaxParams"/>). The rest is the shared block
/// (<see cref="MaskTypes.Invert"/> and friends), which the shader reads by name.
/// </summary>
public sealed record MaskType(string TypeId, string DisplayName, MaskKind Kind, MaskCategory Category, uint OpCode, ParameterSchema Schema, string Description)
{
    public int OwnCount { get; init; }
    /// <summary>A new effect of this type starts with a Perlin breakup at this scale (0 = none).</summary>
    public float DefaultBreakupScale { get; init; }
    /// <summary>Can shape the breakup of another generator: everything that needs neither painted pixels nor an anchor.</summary>
    public bool CanBreakUp => Kind == MaskKind.Generator && Category is not (MaskCategory.Paint or MaskCategory.Hidden) && TypeId != "sp.mask.anchor";
    /// <summary>Blend of an added effect. The first entry of a mask stack always computes as Replace.</summary>
    public MaskBlend DefaultBlend => Category == MaskCategory.Paint ? MaskBlend.Max : Kind == MaskKind.Generator ? MaskBlend.Multiply : MaskBlend.Replace;
    /// <summary>Computed from surface positions alone, so it can be previewed and used as breakup.</summary>
    public bool IsProcedural => Category is MaskCategory.Noise or MaskCategory.Grunge or MaskCategory.Scratches or MaskCategory.Patterns;
    public bool HasSharedBlock => Schema.Contains(MaskTypes.Invert);
}

/// <summary>Registry of mask generators and filters. New types need a descriptor here and a shader branch (mask_*.hlsli); UI and MCP follow from the schema.</summary>
public static class MaskTypes
{
    public const int MaxParams = 12;
    public const string Invert = "invert", Contrast = "contrast", Balance = "balance", Breakup = "breakupAmount", Warp = "warp", Rotation = "rotation", Stretch = "stretch", RotationAxis = "rotationAxis",
        Mapping = "mapping";
    public static readonly IReadOnlySet<string> SharedIds = new HashSet<string> { Invert, Contrast, Balance, Breakup, Warp, Rotation, Stretch, RotationAxis, Mapping };
    public static readonly string[] Mappings = ["3D", "UV"];
    public static readonly string[] Axes = ["X", "Y", "Z"];
    public static readonly string[] Directions = ["+Y (top)", "-Y (bottom)", "+X", "-X", "+Z", "-Z"];

    static ParameterDescriptor F(string id, string name, float def, float min, float max, string desc) => ParameterDescriptor.Float(id, def, min, max, desc) with { DisplayName = name };
    static ParameterDescriptor I(string id, string name, int def, int min, int max, string desc) => ParameterDescriptor.Int(id, def, min, max, desc) with { DisplayName = name };
    static ParameterDescriptor C(string id, string name, string def, IReadOnlyList<string> values, string desc) => ParameterDescriptor.Choice(id, def, values, desc) with { DisplayName = name };
    static ParameterDescriptor Scale(float def, float max = 100) => F("scale", "Scale", def, 0.1f, max, "Features per model size.");
    static ParameterDescriptor Seed() => I("seed", "Seed", 0, 0, 9999, "Random seed.");
    static ParameterDescriptor Octaves(int def = 4) => I("octaves", "Octaves", def, 1, 8, "Detail levels.");
    static ParameterDescriptor Rough(float def = 0.5f) => F("persistence", "Roughness", def, 0, 1, "Strength of the finer octaves.");
    static ParameterDescriptor Jitter(float def = 1) => F("jitter", "Jitter", def, 0, 1, "0 = regular grid, 1 = fully random.");
    static ParameterDescriptor Density(float def) => F("density", "Density", def, 0, 1, "How many of them appear.");
    static ParameterDescriptor Variation(float def = 0) => F("variation", "Variation", def, 0, 1, "Random brightness per element.");

    sealed record Source(string Id, string Name, MaskCategory Category, uint OpCode, float Contrast, string Description, params ParameterDescriptor[] Own);

    /// <summary>Position based generators. Slot 0 is the scale and slot 1 the seed of every one of them.</summary>
    static readonly Source[] Procedural =
    [
        new("sp.mask.noise", "Perlin", MaskCategory.Noise, 2, 0.4f, "Fractal Perlin noise, soft and even.", Scale(6), Seed(), Octaves(), Rough()),
        new("sp.mask.simplex", "Simplex", MaskCategory.Noise, 40, 0.4f, "Fractal simplex noise, rounder than Perlin.", Scale(6), Seed(), Octaves(), Rough()),
        new("sp.mask.value", "Value", MaskCategory.Noise, 41, 0.4f, "Blocky value noise.", Scale(8), Seed(), Octaves(), Rough()),
        new("sp.mask.ridged", "Ridged", MaskCategory.Noise, 42, 0.3f, "Sharp bright ridges.", Scale(5), Seed(), Octaves(), Rough()),
        new("sp.mask.turbulence", "Turbulence", MaskCategory.Noise, 43, 0.3f, "Billowy noise with dark creases.", Scale(5), Seed(), Octaves(), Rough()),
        new("sp.mask.domainWarp", "Domain Warp", MaskCategory.Noise, 44, 0.4f, "Noise bent by noise, marbled.", Scale(4), Seed(), Octaves(), F("strength", "Strength", 1, 0, 2, "How far the noise is bent.")),
        new("sp.mask.cells", "Cells", MaskCategory.Noise, 3, 0.3f, "3D Voronoi: bright at the cell centers.", Scale(8), Seed(), Jitter()),
        new("sp.mask.cellBorders", "Cell Borders", MaskCategory.Noise, 45, 0, "Voronoi cell edges as lines.", Scale(8), Seed(), Jitter(), F("width", "Width", 0.1f, 0.005f, 0.6f, "Line width.")),
        new("sp.mask.cellTiles", "Cell Tiles", MaskCategory.Noise, 46, 0, "One random gray per Voronoi cell.", Scale(8), Seed(), Jitter()),
        new("sp.mask.grain", "Grain", MaskCategory.Noise, 47, 0, "Very fine speckle.", Scale(300, 1000), Seed()),
        new("sp.mask.clouds", "Clouds", MaskCategory.Grunge, 60, 0.2f, "Large soft patches.", Scale(3), Seed(), F("coverage", "Coverage", 0.5f, 0, 1, "Share of the surface that is covered.")),
        new("sp.mask.stains", "Stains", MaskCategory.Grunge, 61, 0, "Irregular blotches with a darker rim.", Scale(4), Seed(), F("coverage", "Coverage", 0.4f, 0, 1, "Share of the surface that is covered."), F("softness", "Softness", 0.2f, 0, 1, "Softness of the border.")),
        new("sp.mask.smudges", "Smudges", MaskCategory.Grunge, 62, 0.2f, "Smeared greasy marks.", Scale(5), Seed(), F("smear", "Smear", 0.6f, 0, 1, "How far the marks are dragged.")),
        new("sp.mask.specks", "Dust Specks", MaskCategory.Grunge, 63, 0, "Scattered small dots.", Scale(60, 500), Seed(), Density(0.3f), F("size", "Size", 0.5f, 0.05f, 1, "Dot size.")),
        new("sp.mask.drips", "Drips", MaskCategory.Grunge, 64, 0, "Runs that flow down.", Scale(10), Seed(), Density(0.45f), F("length", "Length", 0.6f, 0, 1, "Length of the runs.")),
        new("sp.mask.cracks", "Cracks", MaskCategory.Grunge, 65, 0, "Thin branching cracks.", Scale(5), Seed(), F("width", "Width", 0.04f, 0.005f, 0.3f, "Crack width."), F("breaks", "Breaks", 0.5f, 0, 1, "How often cracks are interrupted.")),
        new("sp.mask.scratches", "Fine Scratches", MaskCategory.Scratches, 80, 0, "Many thin scratches in all directions.", Scale(6), Seed(), Density(0.6f), F("length", "Length", 0.7f, 0.05f, 1, "Scratch length."), F("width", "Width", 0.3f, 0.05f, 1, "Scratch width.")),
        new("sp.mask.gouges", "Coarse Scratches", MaskCategory.Scratches, 81, 0, "A few deep, wide scratches.", Scale(3), Seed(), Density(0.4f), F("length", "Length", 0.8f, 0.05f, 1, "Scratch length."), F("width", "Width", 0.5f, 0.05f, 1, "Scratch width.")),
        new("sp.mask.scuffs", "Scuffs", MaskCategory.Scratches, 82, 0, "Patches of short parallel marks.", Scale(5), Seed(), Density(0.45f), F("length", "Length", 0.6f, 0.05f, 1, "Mark length.")),
        new("sp.mask.brushed", "Brushed", MaskCategory.Scratches, 83, 0, "Long streaks of brushed metal.", Scale(6), Seed(), F("fineness", "Fineness", 0.6f, 0, 1, "Thinner and denser streaks."), F("length", "Length", 0.7f, 0, 1, "Streak length.")),
        new("sp.mask.tiles", "Tiles", MaskCategory.Patterns, 100, 0, "Square tiles with gaps.", Scale(6), Seed(), F("gap", "Gap", 0.05f, 0, 0.5f, "Width of the joints."), Variation()),
        new("sp.mask.bricks", "Bricks", MaskCategory.Patterns, 101, 0, "Brick wall with offset rows.", Scale(6), Seed(), F("gap", "Gap", 0.06f, 0, 0.5f, "Width of the joints."), Variation()),
        new("sp.mask.hexagons", "Hexagons", MaskCategory.Patterns, 102, 0, "Honeycomb.", Scale(8), Seed(), F("gap", "Gap", 0.08f, 0, 0.5f, "Width of the joints."), Variation()),
        new("sp.mask.dots", "Dots", MaskCategory.Patterns, 103, 0, "Rows of round dots, for rivets or grip.", Scale(10), Seed(), F("size", "Size", 0.6f, 0.05f, 1, "Dot size."), F("softness", "Softness", 0.1f, 0, 1, "Softness of the border."), Jitter(0)),
        new("sp.mask.stripes", "Stripes", MaskCategory.Patterns, 104, 0, "Parallel stripes.", Scale(10), Seed(), F("width", "Width", 0.5f, 0.02f, 0.98f, "Share of white."), F("softness", "Softness", 0.05f, 0, 1, "Softness of the border.")),
        new("sp.mask.checker", "Checker", MaskCategory.Patterns, 105, 0, "Checkerboard.", Scale(8), Seed()),
        new("sp.mask.grid", "Grid", MaskCategory.Patterns, 106, 0, "Thin grid lines.", Scale(10), Seed(), F("width", "Width", 0.08f, 0.005f, 0.6f, "Line width.")),
        new("sp.mask.weave", "Weave", MaskCategory.Patterns, 107, 0, "Woven threads.", Scale(12), Seed(), F("gap", "Gap", 0.1f, 0, 0.6f, "Space between threads.")),
    ];

    /// <summary>The settings every generator carries. Transform settings only where the pattern is computed from positions or an image.</summary>
    static List<ParameterDescriptor> Shared(MaskCategory category, bool invert, float contrast, float breakup)
    {
        var list = new List<ParameterDescriptor>
        {
            ParameterDescriptor.Bool(Invert, invert, "Swaps black and white.") with { DisplayName = "Invert" },
            F(Contrast, "Contrast", contrast, 0, 1, "Pushes values to black and white."),
            F(Balance, "Balance", 0, -1, 1, "Shifts the mask darker or brighter."),
            F(Breakup, "Breakup", breakup, 0, 1, "Strength of the breakup generator."),
        };
        if (category is MaskCategory.Mesh or MaskCategory.Paint) return list;
        // Images have their own projection setting.
        if (category != MaskCategory.Images) list.Add(C(Mapping, "Mapping", "3D", Mappings, "3D: from the position, no seams. UV: along the UV layout (follows round parts, seams at island borders); scale counts per UV square."));
        list.Add(F(Warp, "Warp", 0, 0, 1, "Distorts the pattern."));
        list.Add(F(Rotation, "Rotation", 0, 0, 360, "Turns the pattern, in degrees."));
        list.Add(F(Stretch, "Stretch", 1, 0.1f, 10, "Stretches the pattern in one direction. 1 = none."));
        if (category is MaskCategory.Noise or MaskCategory.Grunge) list.Add(C(RotationAxis, "Rotation Axis", "Y", Axes, "Axis the rotation turns around."));
        return list;
    }

    static MaskType Generator(string id, string name, MaskCategory category, uint op, string description, ParameterDescriptor[] own, bool invert = false, float contrast = 0, float breakup = 0, float breakupScale = 12) =>
        new(id, name, MaskKind.Generator, category, op, new([.. own, .. Shared(category, invert, contrast, breakup)]), description) { OwnCount = own.Length, DefaultBreakupScale = breakup > 0 ? breakupScale : 0 };
    static MaskType Plain(string id, string name, MaskKind kind, MaskCategory category, uint op, string description, params ParameterDescriptor[] own) =>
        new(id, name, kind, category, op, new(own), description) { OwnCount = own.Length };

    public static readonly IReadOnlyList<MaskType> All =
    [
        Generator("sp.mask.paint", "Paint", MaskCategory.Paint, 22, "Hand-painted mask. Select it and paint with the brush: paint adds, eraser removes.", []),
        .. Procedural.Select(s => Generator(s.Id, s.Name, s.Category, s.OpCode, s.Description, s.Own, contrast: s.Contrast)),
        Generator("sp.mask.texture", "Image", MaskCategory.Images, 10, "Mask from your own image file, e.g. a grunge map. Red channel is used.",
        [
            ParameterDescriptor.Texture("image", "Gray image (for example a grunge map). Red channel is used.") with { DisplayName = "Image" },
            C("projection", "Projection", "Triplanar", ["UV", "Triplanar"], "UV or seamless triplanar mapping."),
            F("tiling", "Tiling", 2, 0.01f, 100, "Repeats per UV unit or per model size."),
        ]),
        Generator("sp.mask.edgeWear", "Edge Wear", MaskCategory.Mesh, 4, "Convex edges from the curvature bake, broken up with noise.",
            [F("amount", "Amount", 0.5f, 0, 1, "How far the wear reaches from convex edges."), F("sharpness", "Sharpness", 0.6f, 0, 1, "Hardness of the wear border.")], breakup: 0.5f),
        Generator("sp.mask.dirt", "Dirt", MaskCategory.Mesh, 5, "Cavities and occluded areas from the curvature and AO bakes.",
        [
            F("amount", "Amount", 0.5f, 0, 1, "How far dirt reaches out of cavities."),
            F("sharpness", "Sharpness", 0.5f, 0, 1, "Hardness of the dirt border."),
            F("aoInfluence", "AO Influence", 0.6f, 0, 1, "Share of ambient occlusion versus cavities."),
        ], breakup: 0.4f, breakupScale: 10),
        Generator("sp.mask.ao", "Ambient Occlusion", MaskCategory.Mesh, 6, "The baked ambient occlusion. Inverted by default: white = occluded corners.",
        [
            F("intensity", "Intensity", 0, -1, 1, "Weakens or strengthens the occlusion."),
            F("cavity", "Cavities", 0, 0, 1, "Adds the concave edges from the curvature bake, for fine gaps."),
            F("bottom", "Ground Shade", 0, 0, 1, "Darkens the lower half of the model."),
        ], invert: true, contrast: 0.3f),
        Generator("sp.mask.curvature", "Curvature", MaskCategory.Mesh, 7, "The baked curvature. White = convex, black = concave, gray = flat.", [], contrast: 0.5f),
        Generator("sp.mask.gradient", "Position Gradient", MaskCategory.Mesh, 8, "Ramp along a world axis inside the model bounds.",
        [
            C("axis", "Axis", "Y", Axes, "Axis of the gradient."),
            F("start", "Start", 0, 0, 1, "Start of the ramp in model bounds (0 = min)."),
            F("end", "End", 1, 0, 1, "End of the ramp in model bounds (1 = max)."),
        ]),
        Generator("sp.mask.direction", "World Direction", MaskCategory.Mesh, 9, "Surfaces facing a world direction, for dust or snow.",
        [
            C("direction", "Direction", Directions[0], Directions, "Surfaces facing this way get white."),
            F("spread", "Spread", 0.5f, 0, 1, "Angle range that counts as facing."),
            F("sharpness", "Sharpness", 0.5f, 0, 1, "Hardness of the transition."),
        ]),
        Generator("sp.mask.thickness", "Thickness", MaskCategory.Mesh, 11, "The baked thickness: white = thick. Invert for thin parts.", [], contrast: 0.3f),
        Generator("sp.mask.id", "ID", MaskCategory.Mesh, 12, "Selects one part of the ID bake.",
            [I("id", "Part", 0, 0, 255, "Part number in the ID bake (view 'Id' shows the colors; parts of the high poly, or of the low poly without one).")]),
        Generator("sp.mask.anchor", "Anchor", MaskCategory.Mesh, 13, "Reads the stack at an anchor point below, e.g. wear that follows painted height details.",
        [
            I("anchor", "Anchor", 0, 0, 63, "Which anchor point (0 = the first anchor below this layer, 1 = the next one down, ...)."),
            C("channel", "Channel", "Height", ["Height", "Color"], "Read the anchor's height or the brightness of its color."),
        ], contrast: 0.5f),
        Plain("sp.mask.levels", "Levels", MaskKind.Filter, MaskCategory.Filter, 20, "Remaps the mask below.",
            F("inLow", "In Low", 0, 0, 1, "Input black point."), F("inHigh", "In High", 1, 0, 1, "Input white point."), F("gamma", "Gamma", 1, 0.1f, 4, "Midtone curve."),
            F("outLow", "Out Low", 0, 0, 1, "Output black point."), F("outHigh", "Out High", 1, 0, 1, "Output white point.")),
        Plain("sp.mask.invert", "Invert", MaskKind.Filter, MaskCategory.Filter, 21, "Inverts the mask below."),
        Plain("sp.mask.fill", "Fill", MaskKind.Generator, MaskCategory.Hidden, 1, "Constant value.", F("value", "Value", 1, 0, 1, "Constant mask value.")),
    ];

    static readonly Dictionary<string, MaskType> ById = All.ToDictionary(t => t.TypeId);

    public static MaskType Get(string typeId) => ById.TryGetValue(typeId, out var t) ? t
        : throw new ParameterException($"Unknown mask type '{typeId}'. Known: {string.Join(", ", ById.Keys)}.");
    public static MaskType? ByName(string displayName) => All.FirstOrDefault(t => t.DisplayName == displayName);

    /// <summary>The type's own parameter values in schema order as floats, for the shader.</summary>
    public static float[] Pack(MaskType type, ParameterBag bag)
    {
        var result = new float[MaxParams];
        for (var i = 0; i < type.OwnCount && i < MaxParams; i++)
        {
            var d = type.Schema.Parameters[i];
            var v = bag[d.Id];
            result[i] = d.Type switch
            {
                ParameterType.Float => (float)v,
                ParameterType.Int or ParameterType.Seed => (int)v,
                ParameterType.Bool => (bool)v ? 1 : 0,
                ParameterType.Enum => IndexOf(d.EnumValues, (string)v),
                _ => 0,
            };
        }
        return result;
    }

    public static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return 0;
    }
}
