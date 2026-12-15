using SPainter.Core.Commands;
using SPainter.Core.Document;
using Xunit;

namespace SPainter.Core.Tests;

public class MoveMaskTests
{
    [Fact]
    public void Move_TakesTheSameEffectAlongAndUndoRestores()
    {
        var bus = new CommandBus(Project.CreateDefault());
        var stack = bus.Project.TextureSets[0].Stack;
        var source = stack.Layers[0];
        var target = FillLayer.Create("Top");
        bus.Execute(new AddLayerCommand(stack, target));
        var mask = MaskEffect.Create("sp.mask.noise");
        bus.Execute(new AddMaskCommand(source, mask));

        bus.Execute(new MoveMaskCommand(mask, target));
        Assert.Empty(source.Masks);
        Assert.Same(mask, Assert.Single(target.Masks));
        Assert.Same(target, mask.Parent);

        bus.Undo();
        Assert.Same(mask, Assert.Single(source.Masks));
        Assert.Empty(target.Masks);
    }
}
