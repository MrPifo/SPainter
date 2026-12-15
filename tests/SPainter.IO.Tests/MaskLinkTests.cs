using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.IO.ProjectFiles;
using Xunit;

namespace SPainter.IO.Tests;

public class MaskLinkTests
{
    static (CommandBus Bus, FillLayer A, FillLayer B, MaskEffect Mask) Two()
    {
        var bus = new CommandBus(Project.CreateDefault());
        var stack = bus.Project.TextureSets[0].Stack;
        var a = (FillLayer)stack.Layers[0];
        var b = FillLayer.Create("B");
        bus.Execute(new AddLayerCommand(stack, b));
        var mask = MaskEffect.Create("sp.mask.noise");
        bus.Execute(new AddMaskCommand(a, mask));
        return (bus, a, b, mask);
    }

    [Fact]
    public void Link_FollowsItsOriginalAndSurvivesSaving()
    {
        var (bus, _, b, mask) = Two();
        var link = MaskLinks.CreateLink(mask);
        bus.Execute(new AddMaskCommand(b, link));
        Assert.Same(mask, MaskLinks.Source(link));
        var read = DocumentJson.Read(DocumentJson.Write(bus.Project)).TextureSets[0].Stack.Layers[1].Masks[0];
        Assert.Equal(mask.Id, read.LinkOf);
    }

    [Fact]
    public void RemovingTheOriginal_MovesItToTheLink()
    {
        var (bus, a, b, mask) = Two();
        var link = MaskLinks.CreateLink(mask);
        bus.Execute(new AddMaskCommand(b, link));
        bus.Execute(new RemoveLayerCommand(a));
        Assert.Same(mask, Assert.Single(b.Masks));
        bus.Undo();
        Assert.Same(mask, Assert.Single(a.Masks));
        Assert.Same(link, Assert.Single(b.Masks));
    }

    [Fact]
    public void Clone_GetsNewIdsAndKeepsLinksInside()
    {
        var (bus, _, _, mask) = Two();
        var group = GroupLayer.Create("G");
        var stack = bus.Project.TextureSets[0].Stack;
        bus.Execute(new AddLayerCommand(stack, group));
        var inner = FillLayer.Create("Inner");
        bus.Execute(new AddLayerCommand(group, inner));
        bus.Execute(new MoveMaskCommand(mask, inner));
        bus.Execute(new AddMaskCommand(group, MaskLinks.CreateLink(mask)));
        var (copy, _) = DocumentJson.Clone((Layer)group);
        Assert.NotEqual(group.Id, copy.Id);
        Assert.NotEqual(mask.Id, ((GroupLayer)copy).Layers[0].Masks[0].Id);
        Assert.Equal(((GroupLayer)copy).Layers[0].Masks[0].Id, copy.Masks[0].LinkOf);
    }
}
