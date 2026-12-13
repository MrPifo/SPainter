using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;
using Xunit;

namespace SPainter.Core.Tests;

public class CommandBusTests
{
    readonly Project _project = Project.CreateDefault();
    readonly CommandBus _bus;
    readonly List<ChangeSet> _changes = [];
    FillLayer Base => (FillLayer)_project.TextureSets[0].Stack.Layers[0];

    public CommandBusTests()
    {
        _bus = new CommandBus(_project);
        _bus.Changed += _changes.Add;
    }

    [Fact]
    public void Execute_Undo_Redo_RestoresValues()
    {
        _bus.Execute(new SetParameterCommand(Base, "roughness", 0.9f));
        Assert.Equal(0.9f, Base.Parameters.GetFloat("roughness"));
        Assert.True(_bus.Undo());
        Assert.Equal(0.5f, Base.Parameters.GetFloat("roughness"));
        Assert.True(_bus.Redo());
        Assert.Equal(0.9f, Base.Parameters.GetFloat("roughness"));
        Assert.Equal([ChangeKind.Execute, ChangeKind.Undo, ChangeKind.Redo], _changes.Select(c => c.Kind));
    }

    [Fact]
    public void SeparateSets_AreSeparateUndoSteps()
    {
        _bus.Execute(new SetParameterCommand(Base, "roughness", 0.7f));
        _bus.Execute(new SetParameterCommand(Base, "roughness", 0.8f));
        _bus.Undo();
        Assert.Equal(0.7f, Base.Parameters.GetFloat("roughness"));
    }

    [Fact]
    public void Interaction_PreviewsLive_CommitsOneStep()
    {
        _bus.BeginInteraction("Drag Roughness");
        for (var i = 1; i <= 10; i++) _bus.Execute(new SetParameterCommand(Base, "roughness", i / 10f));
        _bus.EndInteraction();
        Assert.Equal(1f, Base.Parameters.GetFloat("roughness"));
        Assert.Single(_bus.UndoLabels);
        // Ten previews, then one commit without changes (marks the project unsaved).
        Assert.All(_changes.Take(10), c => Assert.Equal(ChangeKind.Preview, c.Kind));
        Assert.Equal(ChangeKind.Execute, _changes[10].Kind);
        Assert.Empty(_changes[10].Changes);
        _bus.Undo();
        Assert.Equal(0.5f, Base.Parameters.GetFloat("roughness"));
        _bus.Redo();
        Assert.Equal(1f, Base.Parameters.GetFloat("roughness"));
    }

    [Fact]
    public void Interaction_Cancel_RevertsWithoutUndoEntry()
    {
        _bus.BeginInteraction("Drag");
        _bus.Execute(new SetParameterCommand(Base, "metallic", 1f));
        _bus.EndInteraction(cancel: true);
        Assert.Equal(0f, Base.Parameters.GetFloat("metallic"));
        Assert.False(_bus.CanUndo);
    }

    [Fact]
    public void Group_IsOneUndoStep()
    {
        var stack = _project.TextureSets[0].Stack;
        using (_bus.BeginGroup("Apply Smart Material"))
        {
            _bus.Execute(new AddLayerCommand(stack, new FillLayer { Name = "Rust" }));
            _bus.Execute(new AddLayerCommand(stack, new FillLayer { Name = "Dust" }));
            _bus.Execute(LayerCommands.SetOpacity(stack.Layers[1], 0.5f));
        }
        Assert.Equal(3, stack.Layers.Count);
        Assert.Equal(["Apply Smart Material"], _bus.UndoLabels);
        _bus.Undo();
        Assert.Single(stack.Layers);
        _bus.Redo();
        Assert.Equal(["Base Material", "Rust", "Dust"], stack.Layers.Select(l => l.Name));
        Assert.Equal(0.5f, stack.Layers[1].Opacity);
    }

    [Fact]
    public void NewCommand_ClearsRedo()
    {
        _bus.Execute(new SetParameterCommand(Base, "ao", 0.3f));
        _bus.Undo();
        _bus.Execute(new SetParameterCommand(Base, "ao", 0.6f));
        Assert.False(_bus.CanRedo);
    }

    [Fact]
    public void RemoveAndMove_AreUndoable()
    {
        var stack = _project.TextureSets[0].Stack;
        var a = new FillLayer { Name = "A" };
        var b = new FillLayer { Name = "B" };
        _bus.Execute(new AddLayerCommand(stack, a));
        _bus.Execute(new AddLayerCommand(stack, b));
        _bus.Execute(new MoveLayerCommand(b, 0));
        Assert.Equal(["B", "Base Material", "A"], stack.Layers.Select(l => l.Name));
        _bus.Execute(new RemoveLayerCommand(a));
        _bus.Undo();
        _bus.Undo();
        Assert.Equal(["Base Material", "A", "B"], stack.Layers.Select(l => l.Name));
    }

    [Fact]
    public void WrongThread_Throws()
    {
        // A real second thread: Task.Run + GetResult may inline the task on the calling thread.
        Exception? ex = null;
        var t = new Thread(() => ex = Record.Exception(() => _bus.Execute(new SetParameterCommand(Base, "ao", 0.1f))));
        t.Start();
        t.Join();
        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public void Changes_BumpVersion()
    {
        var v = Base.Version;
        _bus.Execute(new SetParameterCommand(Base, "height", 0.2f));
        Assert.True(Base.Version > v);
    }

    [Fact]
    public void UndoLimit_DropsOldest()
    {
        var bus = new CommandBus(_project) { UndoLimit = 3 };
        for (var i = 0; i < 5; i++) bus.Execute(new SetParameterCommand(Base, "ao", i / 10f));
        Assert.Equal(3, bus.UndoLabels.Count);
    }

    sealed class Surface : IPixelSurface
    {
        public List<TileSnapshot> Written = [];
        public void WriteTiles(EntityId target, int tileSize, IReadOnlyList<TileSnapshot> tiles) => Written = [.. tiles];
    }

    [Fact]
    public void PaintStroke_KeepsTilesSmall_AndWritesThemBackExactly()
    {
        var before = new TileSnapshot(1, 2, 3, new byte[64 * 64 * 8]);
        var afterData = Enumerable.Range(0, 64 * 64 * 8).Select(i => (byte)(i % 7)).ToArray();
        var surface = new Surface();
        var stroke = new PaintStrokeCommand(Base, surface, 64, [before], [new TileSnapshot(1, 2, 3, afterData)], "Stroke");
        _bus.Execute(stroke);
        Assert.Empty(surface.Written); // the pixels are on the GPU already
        Assert.True(stroke.Bytes < afterData.Length / 4);
        _bus.Undo();
        Assert.Equal((1, 2, 3), (surface.Written[0].Texture, surface.Written[0].TileX, surface.Written[0].TileY));
        Assert.Equal(before.Data, surface.Written[0].Data);
        _bus.Redo();
        Assert.Equal(afterData, surface.Written[0].Data);
    }
}

public class ParameterTests
{
    [Fact]
    public void Float_IsClamped() => Assert.Equal(1f, FillLayer.Schema["roughness"].Coerce(5));

    [Fact]
    public void Color_ParsesSrgbHex_RoundTrips()
    {
        var c = (ColorRgba)FillLayer.Schema["baseColor"].Coerce("#8B4513");
        Assert.Equal("#8B4513", c.ToSrgbHex());
        Assert.True(c.R < 139 / 255f); // stored linear
    }

    [Fact]
    public void InvalidValue_GivesHelpfulMessage()
    {
        var ex = Assert.Throws<ParameterException>(() => FillLayer.Schema["baseColor"].Coerce("red"));
        Assert.Contains("#8B4513", ex.Message);
    }

    [Fact]
    public void UnknownParameter_ListsKnownIds()
    {
        var ex = Assert.Throws<ParameterException>(() => FillLayer.Schema["rough"]);
        Assert.Contains("roughness", ex.Message);
    }
}
