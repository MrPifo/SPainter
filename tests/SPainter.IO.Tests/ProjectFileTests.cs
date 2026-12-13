using System.Text.Json.Nodes;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.IO.Mesh;
using SPainter.IO.ProjectFiles;
using Xunit;

namespace SPainter.IO.Tests;

public class ProjectFileTests
{
    static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "assets", name);

    [Fact]
    public void Load_SkipsUnknownMasksAndValues()
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var layer = project.TextureSets[0].Stack.Layers[0];
        bus.Execute(new AddMaskCommand(layer, MaskEffect.Create("sp.mask.noise")));
        bus.Execute(new AddMaskCommand(layer, MaskEffect.Create("sp.mask.invert")));
        var json = JsonNode.Parse(DocumentJson.Write(project))!;
        var masks = json["textureSets"]![0]!["layers"]![0]!["masks"]!.AsArray();
        masks[0]!["parameters"]!["rotationAxis"] = "Gone";
        masks[1]!["type"] = "sp.mask.gone";

        var warnings = new List<string>();
        var loaded = DocumentJson.Read(json.ToJsonString(), warnings);

        var mask = Assert.Single(loaded.TextureSets[0].Stack.Layers[0].Masks);
        Assert.Equal("Y", mask.Parameters.Get<string>("rotationAxis"));
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void SaveLoad_KeepsBreakupGenerator()
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var layer = project.TextureSets[0].Stack.Layers[0];
        var wear = MaskEffect.Create("sp.mask.edgeWear");
        bus.Execute(new AddMaskCommand(layer, wear));
        var cells = MaskEffect.Create("sp.mask.cells");
        bus.Execute(new SetBreakupCommand(wear, cells));
        bus.Execute(new SetParameterCommand(cells, "scale", 33f));
        var dirt = MaskEffect.Create("sp.mask.dirt");
        bus.Execute(new AddMaskCommand(layer, dirt));
        bus.Execute(new SetBreakupCommand(dirt, null));

        var masks = DocumentJson.Read(DocumentJson.Write(project)).TextureSets[0].Stack.Layers[0].Masks;

        Assert.Equal("sp.mask.cells", masks[0].Breakup!.Type.TypeId);
        Assert.Equal(33f, masks[0].Breakup!.Parameters.GetFloat("scale"));
        Assert.Same(masks[0], masks[0].Breakup!.Parent);
        Assert.Null(masks[1].Breakup);
    }

    [Fact]
    public void SaveLoad_RoundTripsStackMasksAndMesh()
    {
        var dir = Directory.CreateTempSubdirectory("spt-test").FullName;
        var meshCopy = Path.Combine(dir, "model.fbx");
        File.Copy(Asset("test.fbx"), meshCopy);
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        bus.Execute(new LoadMeshCommand(project, MeshImporter.Load(meshCopy)));
        var set = project.TextureSets[0];
        var group = GroupLayer.Create("Wear");
        bus.Execute(new AddLayerCommand(set.Stack, group));
        var rust = FillLayer.Create("Rust");
        bus.Execute(new AddLayerCommand(group, rust));
        bus.Execute(new SetParameterCommand(rust, "baseColor", "#8B4513"));
        bus.Execute(new SetParameterCommand(rust, "useEmission", true));
        var noise = MaskEffect.Create("sp.mask.noise");
        bus.Execute(new AddMaskCommand(rust, noise));
        bus.Execute(new SetParameterCommand(noise, "octaves", 6));
        bus.Execute(LayerCommands.SetMaskBlend(noise, MaskBlend.Multiply));
        bus.Execute(LayerCommands.SetPartVisible(project.Mesh.Parts[1], false));
        bus.Execute(LayerCommands.SetResolution(set, 1024));
        bus.Execute(LayerCommands.SetExportFolder(project, "C:/Unity/Assets/Textures"));

        var file = Path.Combine(dir, "test.spt");
        ProjectFile.Save(project, file);
        var loaded = ProjectFile.Load(file, Path.Combine(dir, "cache"));

        Assert.Equal(DocumentJson.Write(project), DocumentJson.Write(loaded));
        var lset = loaded.TextureSets[0];
        var lrust = (FillLayer)((GroupLayer)lset.Stack.Layers[1]).Layers[0];
        Assert.Equal(rust.Parameters.GetColor("baseColor"), lrust.Parameters.GetColor("baseColor"));
        Assert.Equal(6, lrust.Masks[0].Parameters.Get<int>("octaves"));
        Assert.Same(lset, Project.SetOf(lrust));
        Assert.Equal(project.Mesh.Model.Parts.Count, loaded.Mesh.Model.Parts.Count);

        // Original mesh gone: the embedded copy is used.
        File.Delete(meshCopy);
        var fromCopy = ProjectFile.Load(file, Path.Combine(dir, "cache"));
        Assert.StartsWith(Path.Combine(dir, "cache"), fromCopy.Mesh.SourcePath);
        Assert.Equal(project.Mesh.Model.Parts.Count, fromCopy.Mesh.Model.Parts.Count);
    }

    [Fact]
    public void SaveLoad_RoundTripsPaintAnchorAndInstance()
    {
        var dir = Directory.CreateTempSubdirectory("spt-test").FullName;
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        var stack = project.TextureSets[0].Stack;
        var paint = PaintLayer.Create("Bumps");
        bus.Execute(new AddLayerCommand(stack, paint));
        bus.Execute(LayerCommands.SetAnchor(paint, true));
        var fill = FillLayer.Create("OnBumps");
        bus.Execute(new AddLayerCommand(stack, fill));
        bus.Execute(new AddMaskCommand(fill, MaskEffect.Create("sp.mask.anchor")));
        bus.Execute(new AddLayerCommand(stack, InstanceLayer.Create(fill)));

        var file = Path.Combine(dir, "anchor.spt");
        ProjectFile.Save(project, file);
        var loaded = ProjectFile.Load(file, dir).TextureSets[0].Stack.Layers;
        var bumps = Assert.IsType<PaintLayer>(loaded.Single(l => l.Name == "Bumps"));
        var onBumps = loaded.Single(l => l.Name == "OnBumps");
        var inst = Assert.IsType<InstanceLayer>(loaded.Single(l => l is InstanceLayer));

        Assert.True(bumps.IsAnchor);
        Assert.Equal(paint.Id, bumps.Id);
        Assert.Equal("sp.mask.anchor", onBumps.Masks[0].Type.TypeId);
        Assert.Equal(onBumps.Id, inst.SourceId);
    }

    [Fact]
    public void DefaultMeshProject_RoundTrips()
    {
        var dir = Directory.CreateTempSubdirectory("spt-test").FullName;
        var file = Path.Combine(dir, "sphere.spt");
        ProjectFile.Save(Project.CreateDefault(), file);
        var loaded = ProjectFile.Load(file, dir);
        Assert.True(loaded.Mesh.IsDefaultMesh);
        Assert.Single(loaded.TextureSets);
    }

    [Fact]
    public void BakeSettings_RoundTrip()
    {
        var dir = Directory.CreateTempSubdirectory("spt-test").FullName;
        var file = Path.Combine(dir, "bake.spt");
        var project = Project.CreateDefault();
        var values = new BakeValues("", 0.02f, 0.03f, 96, 0.4f, 0.001f, true, true, 0.05f, 4, 3);
        var bus = new CommandBus(project);
        bus.Execute(LayerCommands.SetBake(project.Bake, values));
        ProjectFile.Save(project, file);
        Assert.Equal(values, ProjectFile.Load(file, dir).Bake.Values);
        bus.Undo();
        Assert.Equal(new BakeValues("", 0.01f, 0.01f, 48, 0.25f), project.Bake.Values);
    }
}
