using System.Numerics;
using SPainter.Core.Parameters;

namespace SPainter.Core.Document;

public readonly record struct PathPoint(Vector3 Position, Vector3 Normal);

/// <summary>Where an object sits: center and surface normal in model space; paths use the points instead.</summary>
public sealed record Placement(Vector3 Position, Vector3 Normal, IReadOnlyList<PathPoint> Points)
{
    public static Placement At(Vector3 position, Vector3 normal) => new(position, Vector3.Normalize(normal), []);
}

/// <summary>
/// An editable shape, decal or path on the surface. It is never stored as pixels: the engine draws it while it
/// composites its <see cref="ObjectLayer"/>, so it can be moved and changed at any time.
/// </summary>
public sealed class SurfaceObject : Node, IParameterOwner
{
    public const string Rectangle = "Rectangle", Circle = "Circle", Polygon = "Polygon", Star = "Star", Ring = "Ring", Line = "Line", Arrow = "Arrow", Image = "Image", Path = "Path";
    /// <summary>Order matches the kind numbers in shaders/objects.hlsl.</summary>
    public static readonly string[] Shapes = [Rectangle, Circle, Polygon, Star, Ring, Line, Arrow, Image, Path];

    public static readonly ParameterSchema Schema = new(
        ParameterDescriptor.Choice("shape", Rectangle, Shapes, "What the object draws.") with { DisplayName = "Shape" },
        ParameterDescriptor.Float("size", 0.1f, 0.002f, 1, "Width as a fraction of the model size.") with { DisplayName = "Size" },
        ParameterDescriptor.Float("stretch", 1f, 0.05f, 20, "Height divided by width.") with { DisplayName = "Stretch" },
        ParameterDescriptor.Float("rotation", 0f, -180, 180, "Turn around the surface normal, in degrees.") with { DisplayName = "Rotation" },
        ParameterDescriptor.Int("sides", 6, 3, 32, "Corners of a polygon or star.") with { DisplayName = "Corners" },
        ParameterDescriptor.Float("round", 0f, 0, 1, "Rounds the corners of a rectangle or polygon.") with { DisplayName = "Rounding" },
        ParameterDescriptor.Float("inner", 0.5f, 0.05f, 0.95f, "Inner radius of a star or ring.") with { DisplayName = "Inner" },
        ParameterDescriptor.Float("width", 0.15f, 0.005f, 1, "Thickness of a line, arrow or path, relative to the size.") with { DisplayName = "Thickness" },
        ParameterDescriptor.Float("spacing", 0f, 0, 10, "Path only: 0 = solid line, above 0 = dots (rivets) this many thicknesses apart.") with { DisplayName = "Dot Spacing" },
        ParameterDescriptor.Bool("fill", true, "Fill the inside. Off = outline only.") with { DisplayName = "Fill" },
        ParameterDescriptor.Float("outline", 0f, 0, 0.5f, "Outline width relative to the size.") with { DisplayName = "Outline" },
        ParameterDescriptor.Color("outlineColor", ColorRgba.Black, "Color of the outline.") with { DisplayName = "Outline Color" },
        ParameterDescriptor.Color("color", new ColorRgba(0.8f, 0.8f, 0.8f), "Fill color, multiplies the image.") with { DisplayName = "Color" },
        ParameterDescriptor.Float("roughness", 0.5f, 0, 1, "Roughness.") with { DisplayName = "Roughness" },
        ParameterDescriptor.Float("metallic", 0f, 0, 1, "Metalness.") with { DisplayName = "Metallic" },
        ParameterDescriptor.Float("specular", 0.5f, 0, 1, "Specular level.") with { DisplayName = "Specular" },
        ParameterDescriptor.Color("specularColor", new ColorRgba(0.04f, 0.04f, 0.04f), "Color of the reflection.") with { DisplayName = "Specular Color" },
        ParameterDescriptor.Float("height", 0f, -1, 1, "Raises (positive) or sinks the surface.") with { DisplayName = "Height" },
        ParameterDescriptor.Float("bevel", 0.1f, 0, 1, "Slope of the height edge, relative to the size.") with { DisplayName = "Bevel" },
        ParameterDescriptor.Float("imageHeight", 0f, -1, 1, "Makes relief from the image: bright = high.") with { DisplayName = "Height from Image" },
        ParameterDescriptor.Color("emission", ColorRgba.Black, "Emission color.") with { DisplayName = "Emission" },
        ParameterDescriptor.Texture("image", "Decal image (sRGB). Its alpha is the shape.") with { DisplayName = "Image" },
        ParameterDescriptor.Texture("normalMap", "Normal map of the decal (OpenGL).") with { DisplayName = "Normal Map" },
        ParameterDescriptor.Texture("roughnessMap", "Roughness image (gray).") with { DisplayName = "Rough Map" },
        ParameterDescriptor.Texture("metallicMap", "Metallic image (gray).") with { DisplayName = "Metal Map" },
        ParameterDescriptor.Texture("specularMap", "Specular image: color in specular projects, gray level otherwise.") with { DisplayName = "Spec Map" },
        ParameterDescriptor.Texture("heightMap", "Height image (gray, 0.5 = flat). Scaled by Height.") with { DisplayName = "Height Map" },
        ParameterDescriptor.Float("normalStrength", 1f, 0, 4, "Strength of the normal map.") with { DisplayName = "Normal Strength" },
        ParameterDescriptor.Float("opacity", 1f, 0, 1, "Opacity of this object.") with { DisplayName = "Opacity" },
        ParameterDescriptor.Choice("mirror", "None", ["None", "X", "Y", "Z"], "Draws a copy on the other side. Images and text stay readable.") with { DisplayName = "Mirror" },
        ParameterDescriptor.Float("depth", 0.6f, 0.05f, 4, "How far the projection reaches into the surface, relative to the size.") with { DisplayName = "Depth" },
        ParameterDescriptor.Bool("useColor", true, "Writes base color.") with { DisplayName = "Color" },
        ParameterDescriptor.Bool("useRoughness", true, "Writes roughness.") with { DisplayName = "Rough" },
        ParameterDescriptor.Bool("useMetallic", true, "Writes metallic.") with { DisplayName = "Metal" },
        ParameterDescriptor.Bool("useSpecular", false, "Writes specular level.") with { DisplayName = "Spec" },
        ParameterDescriptor.Bool("useHeight", true, "Writes height.") with { DisplayName = "Height" },
        ParameterDescriptor.Bool("useNormal", true, "Writes the normal map (when one is set).") with { DisplayName = "Normal" },
        ParameterDescriptor.Bool("useEmission", false, "Writes emission.") with { DisplayName = "Emission" });

    public ParameterBag Parameters { get; } = new(Schema);
    public string DisplayName => Name;
    public Placement Placement { get; internal set; } = Placement.At(Vector3.Zero, Vector3.UnitY);

    public static SurfaceObject Create(string shape, Placement placement, string? name = null)
    {
        var o = new SurfaceObject { Name = name ?? shape, Placement = placement };
        o.Parameters.Set("shape", shape);
        return o;
    }

    /// <summary>A copy with the same settings and a new identity (decal sets, duplicate).</summary>
    public SurfaceObject Clone(Placement placement)
    {
        var o = new SurfaceObject { Name = Name, Placement = placement };
        foreach (var d in Schema.Parameters) o.Parameters.Set(d.Id, Parameters[d.Id]);
        return o;
    }
}

/// <summary>Changes everything below it: colors, roughness, blur and sharpen (limited by opacity and mask).</summary>
public sealed class AdjustLayer : Layer, IParameterOwner
{
    public static readonly ParameterSchema Schema = new(
        ParameterDescriptor.Float("hue", 0f, -180, 180, "Turns all colors around the color wheel.") with { DisplayName = "Hue" },
        ParameterDescriptor.Float("saturation", 1f, 0, 2, "0 = gray, 1 = unchanged.") with { DisplayName = "Saturation" },
        ParameterDescriptor.Float("brightness", 0f, -1, 1, "Lighter or darker.") with { DisplayName = "Brightness" },
        ParameterDescriptor.Float("contrast", 1f, 0, 3, "1 = unchanged.") with { DisplayName = "Contrast" },
        ParameterDescriptor.Float("roughness", 0f, -1, 1, "Added to the roughness.") with { DisplayName = "Roughness Shift" },
        ParameterDescriptor.Float("blur", 0f, 0, 32, "Blur radius in texels of a 2K map.") with { DisplayName = "Blur" },
        ParameterDescriptor.Float("warp", 0f, 0, 64, "Distorts everything below, in texels of a 2K map.") with { DisplayName = "Warp" },
        ParameterDescriptor.Float("warpScale", 12f, 0.5f, 100, "Size of the distortion: higher = smaller waves.") with { DisplayName = "Warp Scale" },
        ParameterDescriptor.Float("sharpen", 0f, 0, 3, "Crisper details. Ignored while blur is on.") with { DisplayName = "Sharpen" },
        ParameterDescriptor.Bool("useColor", true, "Changes base color.") with { DisplayName = "Color" },
        ParameterDescriptor.Bool("useRoughness", true, "Changes roughness and metallic maps.") with { DisplayName = "Rough" },
        ParameterDescriptor.Bool("useHeight", false, "Blurs or sharpens height.") with { DisplayName = "Height" });
    public const string TypeIdValue = "sp.layer.adjust";
    public static AdjustLayer Create(string name) => new() { Name = name };
    public override string TypeId => TypeIdValue;
    public ParameterBag Parameters { get; } = new(Schema);
    public string DisplayName => Name;
}

/// <summary>A layer of editable surface objects (shapes, decals, paths), bottom to top.</summary>
public sealed class ObjectLayer : Layer
{
    public const string TypeIdValue = "sp.layer.object";
    public List<SurfaceObject> Objects { get; } = [];
    public static ObjectLayer Create(string name) => new() { Name = name };
    public override string TypeId => TypeIdValue;
}
