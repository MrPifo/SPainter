using SPainter.Core.Geometry;
using SPainter.Core.Parameters;

namespace SPainter.Core.Document;

/// <summary>Stable identity of a document entity.</summary>
public readonly record struct EntityId(Guid Value)
{
    public static EntityId New() => new(Guid.NewGuid());
    public string Short => Value.ToString("N")[..8];
    public override string ToString() => Short;
}

/// <summary>Base of all document entities. Setters are internal: only commands change the document.</summary>
public abstract class Node
{
    public EntityId Id { get; internal set; } = EntityId.New();
    public string Name { get; internal set; } = "";
    public Node? Parent { get; internal set; }
    /// <summary>Monotonic version. Caches key on it, not on object identity.</summary>
    public long Version { get; private set; }
    internal void Touch() => Version++;
}

/// <summary>A node with schema-driven parameters (fill layers, mask generators and filters).</summary>
public interface IParameterOwner
{
    ParameterBag Parameters { get; }
    string DisplayName { get; }
}

/// <summary>A node that holds layers bottom to top (the stack of a texture set, or a group).</summary>
public interface ILayerContainer
{
    List<Layer> Layers { get; }
}

/// <summary>Root of a document.</summary>
public sealed class Project : Node
{
    public MeshInfo Mesh { get; } = new() { Name = "Mesh" };
    public List<TextureSet> TextureSets { get; } = [];
    /// <summary>Target folder of Quick Export (for Unity: a folder inside Assets). Empty = ask.</summary>
    public string ExportFolder { get; internal set; } = "";
    public string ExportTemplateId { get; internal set; } = "unity-urp-lit";
    public MaterialWorkflow Workflow { get; internal set; }
    /// <summary>Mesh-map bake settings (persisted, so maps re-bake the same way after reload).</summary>
    public BakeSettingsNode Bake { get; } = new() { Name = "Bake" };
    internal Project() { Mesh.Parent = this; Bake.Parent = this; }

    /// <summary>New project on the default preview mesh: one texture set with a base fill layer.</summary>
    public static Project CreateDefault(ModelData? model = null, MaterialWorkflow workflow = MaterialWorkflow.Metallic)
    {
        var p = new Project { Name = "Untitled", Workflow = workflow };
        if (workflow == MaterialWorkflow.Specular) p.ExportTemplateId = "unity-urp-lit-specular";
        p.Mesh.Model = model ?? ModelData.Default();
        foreach (var part in p.Mesh.Model.Parts) p.Mesh.Parts.Add(new MeshPartNode { Name = part.Name, Parent = p.Mesh });
        p.TextureSets.Add(TextureSet.CreateDefault("Default", p));
        return p;
    }

    public IEnumerable<TextureSet> ActiveSets => TextureSets.Where(s => !s.IsOrphaned);

    public IEnumerable<Node> Descendants()
    {
        yield return Bake;
        yield return Mesh;
        foreach (var part in Mesh.Parts) yield return part;
        foreach (var s in TextureSets)
        {
            yield return s;
            yield return s.Stack;
            foreach (var n in LayerTree(s.Stack)) yield return n;
        }
    }

    static IEnumerable<Node> LayerTree(ILayerContainer c)
    {
        foreach (var l in c.Layers)
        {
            yield return l;
            if (l is ObjectLayer ol) foreach (var o in ol.Objects) yield return o;
            foreach (var m in l.Masks)
            {
                yield return m;
                if (m.Breakup != null) yield return m.Breakup;
            }
            if (l is GroupLayer g) foreach (var n in LayerTree(g)) yield return n;
        }
    }

    public Node? Find(EntityId id) => id == Id ? this : Descendants().FirstOrDefault(n => n.Id == id);

    /// <summary>The texture set a node belongs to (walks up the parents).</summary>
    public static TextureSet? SetOf(Node? n)
    {
        for (; n != null; n = n.Parent) if (n is TextureSet s) return s;
        return null;
    }
}

/// <summary>How mesh maps are baked: optional high poly, cage distances (fractions of the model size), AO quality.</summary>
public sealed class BakeSettingsNode : Node
{
    public string HighPolyPath { get; internal set; } = "";
    public float Front { get; internal set; } = 0.01f;
    public float Rear { get; internal set; } = 0.01f;
    public int AoSamples { get; internal set; } = 48;
    public float AoDistance { get; internal set; } = 0.25f;
    public float AoBias { get; internal set; } = 0.0002f;
    public bool AoUniform { get; internal set; }
    public bool IgnoreBackfaces { get; internal set; }
    public float CurvatureRadius { get; internal set; } = 0.012f;
    public float CurvatureGain { get; internal set; }
    public int Smooth { get; internal set; } = 1;

    /// <summary>All settings as one value (undo step, dialog, MCP).</summary>
    public BakeValues Values => new(HighPolyPath, Front, Rear, AoSamples, AoDistance, AoBias, AoUniform, IgnoreBackfaces, CurvatureRadius, CurvatureGain, Smooth);

    internal void Apply(BakeValues v)
    {
        HighPolyPath = v.HighPoly;
        Front = Math.Clamp(v.Front, 0, 1); Rear = Math.Clamp(v.Rear, 0, 1);
        AoSamples = Math.Clamp(v.AoSamples, 1, 1024); AoDistance = Math.Clamp(v.AoDistance, 0.001f, 10);
        AoBias = Math.Clamp(v.AoBias, 1e-6f, 0.05f); AoUniform = v.AoUniform; IgnoreBackfaces = v.IgnoreBackfaces;
        CurvatureRadius = Math.Clamp(v.CurvatureRadius, 0.001f, 0.2f); CurvatureGain = Math.Clamp(v.CurvatureGain, 0, 20);
        Smooth = Math.Clamp(v.Smooth, 0, 4);
    }
}

/// <summary>
/// Mesh-map bake settings. Distances are fractions of the model's bounding box diagonal.
/// CurvatureGain 0 = automatic contrast. Smooth = number of denoise passes. AoSamples is a power of two in the UI.
/// </summary>
public sealed record BakeValues(string HighPoly, float Front, float Rear, int AoSamples, float AoDistance, float AoBias = 0.0002f,
    bool AoUniform = false, bool IgnoreBackfaces = false, float CurvatureRadius = 0.012f, float CurvatureGain = 0, int Smooth = 1);

/// <summary>The loaded model. Geometry lives in <see cref="Model"/> (runtime data, not saved in the document).</summary>
public sealed class MeshInfo : Node
{
    public string SourcePath { get; internal set; } = "";
    public List<MeshPartNode> Parts { get; } = [];
    public ModelData Model { get; internal set; } = ModelData.Default();
    public bool IsDefaultMesh => SourcePath.Length == 0;
}

/// <summary>One mesh node of the model. Hidden parts are not drawn (painting and export still cover them).</summary>
public sealed class MeshPartNode : Node
{
    public bool Visible { get; internal set; } = true;
}

/// <summary>One material slot of the mesh with its own layer stack and export maps.</summary>
public sealed class TextureSet : Node
{
    public int Resolution { get; internal set; } = 2048;
    public LayerStack Stack { get; } = new();
    /// <summary>True when the current mesh has no slot with this name. Kept (hidden) so a reload can bring it back.</summary>
    public bool IsOrphaned { get; internal set; }

    internal TextureSet() { Stack.Parent = this; }

    internal static TextureSet CreateDefault(string name, Node parent)
    {
        var set = new TextureSet { Name = name, Parent = parent };
        var baseLayer = FillLayer.Create("Base Material");
        baseLayer.Parent = set.Stack;
        set.Stack.Layers.Add(baseLayer);
        return set;
    }
}

/// <summary>Layers bottom to top.</summary>
public sealed class LayerStack : Node, ILayerContainer
{
    public List<Layer> Layers { get; } = [];
}

/// <summary>How a layer combines with what is below, per channel.</summary>
public enum BlendMode { Normal, Replace, Multiply, Screen, Overlay, Add, Subtract, Darken, Lighten, Difference }

public abstract class Layer : Node
{
    public bool Visible { get; internal set; } = true;
    public float Opacity { get; internal set; } = 1f;
    public BlendMode Blend { get; internal set; } = BlendMode.Normal;
    /// <summary>Anchor point: masks of layers above can read the stack's height and color as it is after this layer.</summary>
    public bool IsAnchor { get; internal set; }
    /// <summary>Mask effects, bottom to top. Empty = fully visible.</summary>
    public List<MaskEffect> Masks { get; } = [];
    /// <summary>The bottom mask entry when it is a generator: the "mask field" of the layer.</summary>
    public MaskEffect? Generator => Masks.Count > 0 && Masks[0].Type.Kind == MaskKind.Generator ? Masks[0] : null;
    public abstract string TypeId { get; }
}

/// <summary>Procedural layer: constant PBR values for the enabled channels.</summary>
public sealed class FillLayer : Layer, IParameterOwner
{
    public static readonly ParameterSchema Schema = new(
        ParameterDescriptor.Color("baseColor", new ColorRgba(0.5f, 0.5f, 0.5f), "Base color (albedo).") with { DisplayName = "Base Color" },
        ParameterDescriptor.Float("roughness", 0.5f, 0, 1, "Microsurface roughness. 0 = mirror, 1 = matte.") with { DisplayName = "Roughness" },
        ParameterDescriptor.Float("metallic", 0f, 0, 1, "Metalness. 0 = dielectric, 1 = metal.") with { DisplayName = "Metallic" },
        ParameterDescriptor.Float("roughnessVariation", 0f, 0, 1, "Uneven roughness from noise, so surfaces do not look like flat plastic.") with { DisplayName = "Rough Variation" },
        ParameterDescriptor.Float("variationScale", 8f, 0.5f, 100, "Size of the roughness patches: higher = smaller.") with { DisplayName = "Variation Scale" },
        ParameterDescriptor.Float("specular", 0.5f, 0, 1, "Specular level (F0 scale for dielectrics). 0.5 = 4%.") with { DisplayName = "Specular" },
        ParameterDescriptor.Color("specularColor", new ColorRgba(0.04f, 0.04f, 0.04f), "Color of the reflection. Non-metals are dark gray, metals carry their color here.") with { DisplayName = "Specular Color" },
        ParameterDescriptor.Float("ao", 1f, 0, 1, "Ambient occlusion.") with { DisplayName = "AO" },
        ParameterDescriptor.Float("height", 0f, -1, 1, "Height offset: 1 = 0.4% of the model size, paint chips need about -0.3. Turned into normal detail.") with { DisplayName = "Height" },
        ParameterDescriptor.Color("emission", ColorRgba.Black, "Emission color.") with { DisplayName = "Emission" },
        ParameterDescriptor.Float("opacityValue", 1f, 0, 1, "Opacity (alpha) the layer writes when the Opacity channel is on.") with { DisplayName = "Opacity Value" },
        ParameterDescriptor.Texture("baseColorMap", "Base color image (sRGB). Multiplies the base color.") with { DisplayName = "Color Map" },
        ParameterDescriptor.Texture("roughnessMap", "Roughness image (gray). Replaces the roughness value.") with { DisplayName = "Rough Map" },
        ParameterDescriptor.Texture("metallicMap", "Metallic image (gray). Replaces the metallic value.") with { DisplayName = "Metal Map" },
        ParameterDescriptor.Texture("specularMap", "Specular color image (sRGB). Multiplies the specular color.") with { DisplayName = "Specular Map" },
        ParameterDescriptor.Texture("normalMap", "Normal map (OpenGL, +Y up). Use 'normalFlipY' for DirectX maps.") with { DisplayName = "Normal Map" },
        ParameterDescriptor.Texture("heightMap", "Height image (gray, 0.5 = flat). Scaled by Height.") with { DisplayName = "Height Map" },
        ParameterDescriptor.Texture("aoMap", "Ambient occlusion image (gray). Multiplies AO.") with { DisplayName = "AO Map" },
        ParameterDescriptor.Texture("emissionMap", "Emission image (sRGB). Multiplies the emission color.") with { DisplayName = "Emission Map" },
        ParameterDescriptor.Texture("opacityMap", "Opacity image (gray). Multiplies the opacity value.") with { DisplayName = "Opacity Map" },
        ParameterDescriptor.Choice("projection", "UV", ["UV", "Triplanar"], "How images map onto the mesh. Triplanar has no seams and ignores UVs.") with { DisplayName = "Projection" },
        ParameterDescriptor.Float("tiling", 1f, 0.01f, 100, "Image repeats per UV unit (UV) or per model size (Triplanar).") with { DisplayName = "Tiling" },
        ParameterDescriptor.Float("triplanarBlend", 0.5f, 0, 1, "Softness of the triplanar transitions.") with { DisplayName = "Triplanar Blend" },
        ParameterDescriptor.Float("normalStrength", 1f, 0, 4, "Strength of the normal map.") with { DisplayName = "Normal Strength" },
        ParameterDescriptor.Bool("normalFlipY", false, "Flip green: for DirectX normal maps.") with { DisplayName = "Normal Flip Y" },
        ParameterDescriptor.Bool("useColor", true, "Layer writes the base color channel.") with { DisplayName = "Color" },
        ParameterDescriptor.Bool("useRoughness", true, "Layer writes roughness.") with { DisplayName = "Rough" },
        ParameterDescriptor.Bool("useMetallic", true, "Layer writes metallic.") with { DisplayName = "Metal" },
        ParameterDescriptor.Bool("useSpecular", true, "Layer writes specular.") with { DisplayName = "Spec" },
        ParameterDescriptor.Bool("useAo", false, "Layer writes ambient occlusion.") with { DisplayName = "AO" },
        ParameterDescriptor.Bool("useHeight", true, "Layer writes height.") with { DisplayName = "Height" },
        ParameterDescriptor.Bool("useEmission", false, "Layer writes emission.") with { DisplayName = "Emission" },
        ParameterDescriptor.Bool("useNormal", true, "Layer writes the normal map (when one is set).") with { DisplayName = "Normal" },
        ParameterDescriptor.Bool("useOpacity", false, "Layer writes opacity.") with { DisplayName = "Opacity" });

    public const string TypeIdValue = "sp.layer.fill";
    public static FillLayer Create(string name) => new() { Name = name };
    public override string TypeId => TypeIdValue;
    public ParameterBag Parameters { get; } = new(Schema);
    public string DisplayName => Name;
}

/// <summary>
/// Hand-painted layer. Pixels live on the GPU (see SPainter.Engine paint store), keyed by the layer id, one value plus
/// coverage per channel. The use* switches choose which channels the layer contributes.
/// </summary>
public sealed class PaintLayer : Layer, IParameterOwner
{
    public static readonly ParameterSchema Schema = new(
        ParameterDescriptor.Bool("useColor", true, "Layer writes the painted base color.") with { DisplayName = "Color" },
        ParameterDescriptor.Bool("useRoughness", true, "Layer writes the painted roughness.") with { DisplayName = "Rough" },
        ParameterDescriptor.Bool("useMetallic", true, "Layer writes the painted metallic.") with { DisplayName = "Metal" },
        ParameterDescriptor.Bool("useSpecular", true, "Layer writes the painted specular color.") with { DisplayName = "Spec" },
        ParameterDescriptor.Bool("useHeight", true, "Layer writes the painted height.") with { DisplayName = "Height" },
        ParameterDescriptor.Bool("useEmission", true, "Layer writes the painted emission.") with { DisplayName = "Emission" },
        ParameterDescriptor.Bool("useOpacity", false, "Layer writes the painted opacity (alpha).") with { DisplayName = "Opacity" });

    public const string TypeIdValue = "sp.layer.paint";
    public static PaintLayer Create(string name) => new() { Name = name };
    public override string TypeId => TypeIdValue;
    public ParameterBag Parameters { get; } = new(Schema);
    public string DisplayName => Name;
}

/// <summary>Instance of another fill or paint layer: same content (changes follow the source), own mask, opacity and blend.</summary>
public sealed class InstanceLayer : Layer
{
    public const string TypeIdValue = "sp.layer.instance";
    public EntityId SourceId { get; internal set; }
    public static InstanceLayer Create(Layer source) => new() { Name = source.Name + " (instance)", SourceId = source.Id };
    public override string TypeId => TypeIdValue;
}

/// <summary>Folder of layers. Pass-through: children blend into the stack below, limited by the group's mask and opacity.</summary>
public sealed class GroupLayer : Layer, ILayerContainer
{
    public const string TypeIdValue = "sp.layer.group";
    public static GroupLayer Create(string name) => new() { Name = name };
    public override string TypeId => TypeIdValue;
    public List<Layer> Layers { get; } = [];
}

/// <summary>How a mask effect combines with the mask below it.</summary>
public enum MaskBlend { Replace, Multiply, Add, Subtract, Min, Max }

/// <summary>One entry of a layer mask: a generator (noise, edge wear, ...) or a filter (levels, invert). Types come from <see cref="MaskTypes"/>.</summary>
public sealed class MaskEffect : Node, IParameterOwner
{
    public MaskType Type { get; internal set; }
    public ParameterBag Parameters { get; }
    /// <summary>Set for a linked effect: the id of the original that holds the settings (<see cref="MaskLinks"/>).</summary>
    public EntityId? LinkOf { get; internal set; }
    public bool Visible { get; internal set; } = true;
    public float Opacity { get; internal set; } = 1f;
    public MaskBlend Blend { get; internal set; }
    /// <summary>Generator that shapes the breakup of this effect, with all its own settings. Its strength is <see cref="MaskTypes.Breakup"/> of this effect.</summary>
    public MaskEffect? Breakup { get; internal set; }
    public string DisplayName => Name;

    MaskEffect(MaskType type)
    {
        Type = type;
        Parameters = new ParameterBag(type.Schema);
        Name = type.DisplayName;
        Blend = type.DefaultBlend;
    }

    public static MaskEffect Create(string typeId)
    {
        var effect = new MaskEffect(MaskTypes.Get(typeId));
        if (effect.Type.DefaultBreakupScale <= 0) return effect;
        effect.Breakup = new MaskEffect(MaskTypes.Get("sp.mask.noise")) { Parent = effect };
        effect.Breakup.Parameters.Set("scale", effect.Type.DefaultBreakupScale);
        return effect;
    }
}
