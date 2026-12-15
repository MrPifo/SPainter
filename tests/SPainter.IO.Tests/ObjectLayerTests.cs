using System.Numerics;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;
using SPainter.IO.ProjectFiles;
using Xunit;

namespace SPainter.IO.Tests;

public class ObjectLayerTests
{
    [Fact]
    public void ObjectsSurviveSaveAndUndo()
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var layer = ObjectLayer.Create("Rivets");
        bus.Execute(new AddLayerCommand(project.TextureSets[0].Stack, layer));
        var path = new Placement(Vector3.One, Vector3.UnitY, [new PathPoint(Vector3.Zero, Vector3.UnitY), new PathPoint(Vector3.One, Vector3.UnitX)]);
        var obj = SurfaceObject.Create(SurfaceObject.Path, path, "Seam");
        bus.Execute(new AddObjectCommand(layer, obj));
        bus.Execute(new SetParameterCommand(obj, "spacing", 2f));
        var read = DocumentJson.Read(DocumentJson.Write(project)).TextureSets[0].Stack.Layers.OfType<ObjectLayer>().Single();
        var copy = Assert.Single(read.Objects);
        Assert.Equal(obj.Id, copy.Id);
        Assert.Equal(SurfaceObject.Path, copy.Parameters.Get<string>("shape"));
        Assert.Equal(2f, copy.Parameters.GetFloat("spacing"));
        Assert.Equal(path.Points, copy.Placement.Points);
        Assert.Same(read, copy.Parent);
        bus.Undo(); bus.Undo();
        Assert.Empty(layer.Objects);
    }
}
