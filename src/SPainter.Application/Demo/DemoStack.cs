using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.Application.Demo;

/// <summary>Worn painted metal on the active texture set. Used by the SPAINTER_DEMO test hook and as a quick example stack.</summary>
public static class DemoStack
{
    public static void Apply(EditorSession s)
    {
        var stack = s.ActiveTextureSet.Stack;
        using var _ = s.Bus.BeginGroup("Demo: Worn Paint");
        var metal = (FillLayer)stack.Layers[0];
        Set(s, metal, ("baseColor", "#8C8C8C"), ("metallic", 1f), ("roughness", 0.32f));

        var paint = FillLayer.Create("Paint");
        s.Bus.Execute(new AddLayerCommand(stack, paint));
        Set(s, paint, ("baseColor", "#2E5E8C"), ("metallic", 0f), ("roughness", 0.5f), ("height", 0.35f));
        var fill = MaskEffect.Create("sp.mask.fill");
        s.Bus.Execute(new AddMaskCommand(paint, fill));
        var wear = MaskEffect.Create("sp.mask.edgeWear");
        s.Bus.Execute(new AddMaskCommand(paint, wear));
        s.Bus.Execute(LayerCommands.SetMaskBlend(wear, MaskBlend.Subtract));
        Set(s, wear, ("amount", 0.55f), ("sharpness", 0.75f));

        var dirt = FillLayer.Create("Dirt");
        s.Bus.Execute(new AddLayerCommand(stack, dirt));
        Set(s, dirt, ("baseColor", "#3A2E24"), ("metallic", 0f), ("roughness", 0.9f), ("useHeight", false));
        s.Bus.Execute(new AddMaskCommand(dirt, MaskEffect.Create("sp.mask.dirt")));

        var variation = FillLayer.Create("Roughness Variation");
        s.Bus.Execute(new AddLayerCommand(stack, variation));
        Set(s, variation, ("roughness", 0.8f), ("useColor", false), ("useMetallic", false), ("useSpecular", false), ("useHeight", false));
        s.Bus.Execute(LayerCommands.SetOpacity(variation, 0.35f));
        s.Bus.Execute(new AddMaskCommand(variation, MaskEffect.Create("sp.mask.noise")));
    }

    static void Set(EditorSession s, IParameterOwner owner, params (string Id, object Value)[] values)
    {
        foreach (var (id, v) in values) s.Bus.Execute(new SetParameterCommand(owner, id, v));
    }
}
