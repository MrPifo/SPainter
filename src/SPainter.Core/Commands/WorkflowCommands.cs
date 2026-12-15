using System.Numerics;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.Core.Commands;

/// <summary>Switching a project between the metallic and the specular workflow, as one undo step.</summary>
public static class WorkflowCommands
{
    const string SpecularSuffix = "-specular";
    static readonly string[] SpecularTemplates = ["unity-urp-lit", "unity-standard", "basic-pbr"];

    public static void Switch(CommandBus bus, MaterialWorkflow workflow, CommandOrigin origin = CommandOrigin.Ui)
    {
        var p = bus.Project;
        if (p.Workflow == workflow) return;
        using var step = bus.BeginGroup($"{workflow} Workflow");
        bus.Execute(new SetPropertyCommand<MaterialWorkflow>(p, nameof(Project.Workflow), () => p.Workflow, v => p.Workflow = v, workflow, "Workflow"), origin);
        foreach (var node in p.Descendants().ToList())
        {
            if (node is FillLayer or PaintLayer && node is IParameterOwner layer) Convert(bus, layer, workflow, origin);
            if (node is ObjectLayer objects)
                foreach (var obj in objects.Objects) Convert(bus, obj, workflow, origin);
        }
        var id = p.ExportTemplateId;
        var target = workflow == MaterialWorkflow.Metallic ? id.Replace(SpecularSuffix, "")
            : SpecularTemplates.Contains(id) ? id + SpecularSuffix : id.EndsWith(SpecularSuffix) ? id : SpecularTemplates[0] + SpecularSuffix;
        if (target != id) bus.Execute(LayerCommands.SetExportTemplate(p, target), origin);
    }

    /// <summary>
    /// Carries the material values of one owner over to the other workflow. Values that come from a metallic image stay:
    /// the compositor converts those texel by texel.
    /// </summary>
    public static void Convert(CommandBus bus, IParameterOwner owner, MaterialWorkflow to, CommandOrigin origin)
    {
        var v = owner.Parameters;
        bool Has(string id) => v.Schema.Parameters.Any(d => d.Id == id);
        void Set(string id, object value) => bus.Execute(new SetParameterCommand(owner, id, value), origin);
        var toSpecular = to == MaterialWorkflow.Specular;
        var (from, into) = toSpecular ? ("useMetallic", "useSpecular") : ("useSpecular", "useMetallic");
        if (Has(from) && Has(into))
        {
            var on = v.Get<bool>(from) || toSpecular && Has("useColor") && v.Get<bool>("useColor") && Has("specularColor");
            if (v.Get<bool>(into) != on) Set(into, on);
        }
        var color = Has("baseColor") ? "baseColor" : "color";
        if (!Has("specularColor") || !Has(color) || (Has("metallicMap") && v.Get<string>("metallicMap").Length > 0)) return;
        var c = v.GetColor(color);
        var rgb = new Vector3(c.R, c.G, c.B);
        ColorRgba Color(Vector3 x) => new(x.X, x.Y, x.Z, c.A);
        if (toSpecular)
        {
            var (albedo, specular) = Workflows.ToSpecular(rgb, v.GetFloat("metallic"));
            Set("specularColor", Color(specular));
            if (albedo != rgb) Set(color, Color(albedo));
            if (v.GetFloat("metallic") != 0) Set("metallic", 0f);
        }
        else
        {
            var s = v.GetColor("specularColor");
            var (baseColor, metallic) = Workflows.ToMetallic(rgb, new Vector3(s.R, s.G, s.B));
            if (baseColor != rgb) Set(color, Color(baseColor));
            Set("metallic", metallic);
        }
    }
}
