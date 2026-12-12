using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Geometry;
using SPainter.Core.Parameters;
using Xunit;

namespace SPainter.Core.Tests;

public class DocumentModelTests
{
    readonly Project _project = Project.CreateDefault();
    readonly CommandBus _bus;

    public DocumentModelTests() => _bus = new CommandBus(_project);

    static ModelData Model(params (string Part, string[] Slots)[] parts) => new()
    {
        SourcePath = "C:/x/model.fbx",
        Parts = parts.Select(p => new MeshData
        {
            Name = p.Part, Vertices = [], Indices = new uint[p.Slots.Length * 3],
            Submeshes = p.Slots.Select((s, i) => new Submesh(s, i * 3, 3)).ToArray()
        }).ToList()
    };

    [Fact]
    public void LoadMesh_MovesSphereLayersToFirstSlot_AndCreatesOthers()
    {
        var baseLayer = _project.TextureSets[0].Stack.Layers[0];
        _bus.Execute(new LoadMeshCommand(_project, Model(("Body", ["Metal", "Paint"]), ("Lid", ["Metal"]))));
        Assert.Equal(["Metal", "Paint"], _project.ActiveSets.Select(s => s.Name));
        Assert.Same(baseLayer, _project.TextureSets[0].Stack.Layers[0]);
        Assert.Equal(["Body", "Lid"], _project.Mesh.Parts.Select(p => p.Name));
    }

    [Fact]
    public void Reload_KeepsSetsByName_OrphansMissing_AndUndoRestores()
    {
        _bus.Execute(new LoadMeshCommand(_project, Model(("Body", ["Metal", "Paint"]))));
        var paint = _project.TextureSets[1];
        _bus.Execute(new LoadMeshCommand(_project, Model(("Body", ["Metal"]))));
        Assert.True(paint.IsOrphaned);
        Assert.Equal(["Metal"], _project.ActiveSets.Select(s => s.Name));
        _bus.Execute(new LoadMeshCommand(_project, Model(("Body", ["Paint", "Metal"]))));
        Assert.False(paint.IsOrphaned);
        Assert.Same(paint, _project.TextureSets[0]);
        _bus.Undo(); _bus.Undo(); _bus.Undo();
        Assert.Equal(["Default"], _project.TextureSets.Select(s => s.Name));
        Assert.True(_project.Mesh.IsDefaultMesh);
    }

    [Fact]
    public void PartVisibility_SurvivesReload()
    {
        _bus.Execute(new LoadMeshCommand(_project, Model(("Body", ["A"]), ("Lid", ["A"]))));
        _bus.Execute(LayerCommands.SetPartVisible(_project.Mesh.Parts[1], false));
        _bus.Execute(new LoadMeshCommand(_project, Model(("Body", ["A"]), ("Lid", ["A"]))));
        Assert.False(_project.Mesh.Parts[1].Visible);
    }

    [Fact]
    public void Masks_AddSetRemove_Undo()
    {
        var layer = _project.TextureSets[0].Stack.Layers[0];
        var noise = MaskEffect.Create("sp.mask.noise");
        _bus.Execute(new AddMaskCommand(layer, noise));
        _bus.Execute(new SetParameterCommand(noise, "scale", 20f));
        Assert.Equal(20f, noise.Parameters.GetFloat("scale"));
        Assert.Equal(20f, MaskTypes.Pack(noise.Parameters)[0]);
        _bus.Execute(new RemoveMaskCommand(noise));
        Assert.Empty(layer.Masks);
        _bus.Undo();
        Assert.Same(noise, layer.Masks[0]);
        Assert.Contains(noise, _project.Descendants());
    }

    [Fact]
    public void Groups_HoldLayers()
    {
        var group = GroupLayer.Create("Wear");
        _bus.Execute(new AddLayerCommand(_project.TextureSets[0].Stack, group));
        var child = FillLayer.Create("Rust");
        _bus.Execute(new AddLayerCommand(group, child));
        Assert.Same(group, child.Parent);
        Assert.Same(_project.TextureSets[0], Project.SetOf(child));
        _bus.Execute(new RemoveLayerCommand(child));
        Assert.Empty(group.Layers);
    }

    [Fact]
    public void UnknownMaskType_HasHelpfulError()
    {
        var e = Assert.Throws<ParameterException>(() => MaskEffect.Create("sp.mask.nope"));
        Assert.Contains("sp.mask.noise", e.Message);
    }

    [Fact]
    public void AllMaskTypes_FitTheShaderParameterBlock() =>
        Assert.All(MaskTypes.All, t => Assert.True(t.Schema.Parameters.Count <= MaskTypes.MaxParams, t.TypeId));
}
