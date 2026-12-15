using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;
using Xunit;

namespace SPainter.Core.Tests;

public class WorkflowTests
{
    [Fact]
    public void Switch_ConvertsMetalAndUndoRestores()
    {
        var bus = new CommandBus(Project.CreateDefault());
        var fill = (FillLayer)bus.Project.TextureSets[0].Stack.Layers[0];
        var gold = new ColorRgba(1, 0.7f, 0.3f);
        bus.Execute(new SetParameterCommand(fill, "baseColor", gold));
        bus.Execute(new SetParameterCommand(fill, "metallic", 1f));

        WorkflowCommands.Switch(bus, MaterialWorkflow.Specular);
        Assert.Equal(gold, fill.Parameters.GetColor("specularColor"));
        Assert.Equal(new ColorRgba(0, 0, 0), fill.Parameters.GetColor("baseColor"));
        Assert.Equal("unity-urp-lit-specular", bus.Project.ExportTemplateId);

        bus.Undo();
        Assert.Equal(MaterialWorkflow.Metallic, bus.Project.Workflow);
        Assert.Equal(gold, fill.Parameters.GetColor("baseColor"));
        Assert.Equal(1f, fill.Parameters.GetFloat("metallic"));
        Assert.Equal("unity-urp-lit", bus.Project.ExportTemplateId);
    }
}
