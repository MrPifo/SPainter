using SPainter.Application;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using Xunit;

namespace SPainter.Architecture.Tests;

public class StackCleanupTests
{
    [Fact]
    public void Removes_DeadLayersAndEffects_KeepsAnchorsAndSources()
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var set = project.TextureSets[0];
        var baseLayer = set.Stack.Layers[0];
        var group = GroupLayer.Create("Details");
        bus.Execute(new AddLayerCommand(set.Stack, group));
        var invisible = FillLayer.Create("Invisible");
        bus.Execute(new AddLayerCommand(group, invisible));
        bus.Execute(LayerCommands.SetOpacity(invisible, 0));
        var source = FillLayer.Create("Source");
        bus.Execute(new AddLayerCommand(set.Stack, source));
        bus.Execute(LayerCommands.SetVisible(source, false));
        bus.Execute(new AddLayerCommand(set.Stack, InstanceLayer.Create(source)));
        var anchor = FillLayer.Create("Anchor");
        bus.Execute(new AddLayerCommand(set.Stack, anchor));
        bus.Execute(LayerCommands.SetAnchor(anchor, true));
        bus.Execute(LayerCommands.SetVisible(anchor, false));
        var hidden = MaskEffect.Create("sp.mask.invert");
        bus.Execute(new AddMaskCommand(baseLayer, hidden));
        bus.Execute(LayerCommands.SetMaskVisible(hidden, false));

        var items = StackCleanup.Find(project, set);
        Assert.Equal(new Node[] { hidden, group }, items.Select(i => i.Node));
        StackCleanup.Apply(bus, items);
        Assert.DoesNotContain(group, set.Stack.Layers);
        Assert.Contains(source, set.Stack.Layers);
        Assert.Contains(anchor, set.Stack.Layers);
        Assert.Empty(baseLayer.Masks);
        bus.Undo();
        Assert.Contains(group, set.Stack.Layers);
        Assert.Contains(hidden, baseLayer.Masks);
    }

    [Fact]
    public void Instance_InsideItsOwnSource_IsDetected()
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var stack = project.TextureSets[0].Stack;
        var outer = GroupLayer.Create("Outer");
        bus.Execute(new AddLayerCommand(stack, outer));
        var inner = GroupLayer.Create("Inner");
        bus.Execute(new AddLayerCommand(outer, inner));
        Assert.True(Instances.WouldRecurse(project, outer, inner));
        Assert.False(Instances.WouldRecurse(project, inner, stack));
    }

    [Fact]
    public void Selection_LeavesALayerWhoseGroupIsRemoved()
    {
        using var session = EditorSession.CreateDefault();
        var stack = session.ActiveTextureSet.Stack;
        var outer = GroupLayer.Create("Outer");
        session.Bus.Execute(new AddLayerCommand(stack, outer));
        var inner = GroupLayer.Create("Inner");
        session.Bus.Execute(new AddLayerCommand(outer, inner));
        var deep = FillLayer.Create("Deep");
        session.Bus.Execute(new AddLayerCommand(inner, deep));
        Assert.Same(deep, session.ActiveLayer);
        session.Bus.Execute(new RemoveLayerCommand(outer));
        Assert.Same(stack.Layers[^1], session.ActiveLayer);
    }

    [Fact]
    public void SmartMaterial_CopiesInstances_AndAppliesAgain()
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var stack = project.TextureSets[0].Stack;
        var group = GroupLayer.Create("Details");
        bus.Execute(new AddLayerCommand(stack, group));
        bus.Execute(new AddLayerCommand(group, FillLayer.Create("Rust")));
        var instance = InstanceLayer.Create(group);
        bus.Execute(new AddLayerCommand(stack, instance));
        bus.Execute(LayerCommands.SetOpacity(instance, 0.5f));
        bus.Execute(new AddMaskCommand(instance, MaskEffect.Create("sp.mask.noise")));

        var spec = (System.Text.Json.Nodes.JsonObject)SPainter.Application.Library.StackSpec.SmartLayers([instance])[0]!;
        Assert.Equal("group", (string?)spec["type"]);
        Assert.Equal(instance.Name, (string?)spec["name"]);
        var copy = (GroupLayer)SPainter.Application.Library.StackSpec.AddLayer(bus, stack, spec, CommandOrigin.Ui);
        Assert.Equal(0.5f, copy.Opacity);
        Assert.Equal("Rust", Assert.Single(copy.Layers).Name);
        Assert.Equal("sp.mask.noise", Assert.Single(copy.Masks).Type.TypeId);
    }
}
