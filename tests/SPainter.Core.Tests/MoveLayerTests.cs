using SPainter.Core.Commands;
using SPainter.Core.Document;
using Xunit;

namespace SPainter.Core.Tests;

public class MoveLayerTests
{
    [Fact]
    public void Move_IntoAGroupAndBack()
    {
        var project = Project.CreateDefault();
        var stack = project.TextureSets[0].Stack;
        var bus = new CommandBus(project);
        var group = GroupLayer.Create("G");
        bus.Execute(new AddLayerCommand(stack, group));
        var layer = stack.Layers[0];
        bus.Execute(new MoveLayerCommand(layer, 0, group));
        Assert.Equal([group], stack.Layers);
        Assert.Same(group, layer.Parent);
        bus.Undo();
        Assert.Equal([layer, group], stack.Layers);
        Assert.Same(stack, layer.Parent);
        Assert.Throws<InvalidOperationException>(() => bus.Execute(new MoveLayerCommand(group, 0, group)));
    }
}
