using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.App.Services;
using SPainter.Application;
using SPainter.Application.Library;
using SPainter.Core.Commands;
using SPainter.Core.Document;

namespace SPainter.App.ViewModels;

/// <summary>A short text input (object name, decal set).</summary>
public sealed partial class TextRowViewModel : PropertyRowViewModel
{
    readonly Func<string> _get;
    readonly Action<string> _set;
    public string Label { get; }
    [ObservableProperty] public partial string Value { get; set; } = "";
    public TextRowViewModel(string label, Func<string> get, Action<string> set)
    {
        Label = label; _get = get; _set = set;
        Sync();
    }
    public override void Sync() { Syncing = true; Value = _get(); Syncing = false; }
    partial void OnValueChanged(string value) { if (!Syncing && value != _get()) _set(value); }
}

/// <summary>A button in the properties panel.</summary>
public sealed partial class ActionViewModel(string label, string description, Action run) : PropertyRowViewModel
{
    public string Label => label;
    public string Description => description;
    public override void Sync() { }
    [RelayCommand] void Run() => run();
}

/// <summary>Object layer actions shared by the panel and MCP.</summary>
public static class ObjectActions
{
    /// <summary>Every object gets a layer of its own, named after it, above <paramref name="above"/> or on top of the set. An empty object layer is used first.</summary>
    public static void Add(EditorSession session, TextureSet set, SurfaceObject obj, Layer? above)
    {
        if (above is ObjectLayer { Objects.Count: 0 } empty && Project.SetOf(empty) == set)
        {
            using (session.Bus.BeginGroup($"Add {obj.Name}"))
            {
                session.Select(empty);
                session.Bus.Execute(LayerCommands.Rename(empty, obj.Name));
                session.Bus.Execute(new AddObjectCommand(empty, obj));
            }
            return;
        }
        var layer = ObjectLayer.Create(obj.Name);
        var (container, index) = above?.Parent is ILayerContainer parent && Project.SetOf(above) == set
            ? (parent, parent.Layers.IndexOf(above) + 1) : (set.Stack, -1);
        using (session.Bus.BeginGroup($"Add {obj.Name}"))
        {
            session.Bus.Execute(new AddLayerCommand(container, layer, index));
            session.Bus.Execute(new AddObjectCommand(layer, obj));
        }
    }

    public static void Duplicate(EditorSession session, SurfaceObject obj)
    {
        if (obj.Parent is not ObjectLayer layer || Project.SetOf(layer) is not { } set) return;
        var (bmin, bmax) = session.Project.Mesh.Model.Bounds();
        var normal = obj.Placement.Normal;
        var side = Vector3.Cross(MathF.Abs(normal.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY, normal);
        var step = Vector3.Normalize(side) * obj.Parameters.GetFloat("size") * (bmax - bmin).Length();
        var placement = new Placement(obj.Placement.Position + step, normal, obj.Placement.Points.Select(p => p with { Position = p.Position + step }).ToArray());
        Add(session, set, obj.Clone(placement), layer);
    }

    /// <summary>The layer carries the name of its only object.</summary>
    public static void Rename(EditorSession session, SurfaceObject obj, string name)
    {
        using var group = session.Bus.BeginGroup($"Rename {obj.Name}");
        session.Bus.Execute(LayerCommands.Rename(obj, name));
        if (obj.Parent is ObjectLayer { Objects.Count: 1 } layer) session.Bus.Execute(LayerCommands.Rename(layer, name));
    }

    /// <summary>One layer per object, same place in the stack, same settings and masks (one undo step).</summary>
    public static void Split(EditorSession session, ObjectLayer layer)
    {
        if (layer.Parent is not ILayerContainer container) return;
        using var group = session.Bus.BeginGroup($"Split {layer.Name}");
        var below = (Layer)layer;
        foreach (var obj in layer.Objects.Skip(1).ToList())
        {
            var own = ObjectLayer.Create(obj.Name);
            session.Bus.Execute(new AddLayerCommand(container, own, container.Layers.IndexOf(below) + 1));
            session.Bus.Execute(LayerCommands.SetOpacity(own, layer.Opacity));
            session.Bus.Execute(LayerCommands.SetBlend(own, layer.Blend));
            if (!layer.Visible) session.Bus.Execute(LayerCommands.SetVisible(own, false));
            foreach (var mask in layer.Masks) session.Bus.Execute(new AddMaskCommand(own, CopyMask(mask)));
            session.Bus.Execute(new RemoveObjectCommand(obj));
            session.Bus.Execute(new AddObjectCommand(own, obj));
            below = own;
        }
        session.Bus.Execute(LayerCommands.Rename(layer, layer.Objects[0].Name));
    }

    static MaskEffect CopyMask(MaskEffect mask)
    {
        var (copy, ids) = SPainter.IO.ProjectFiles.DocumentJson.Clone(mask);
        if (AppServices.Gpu is { } gpu)
            foreach (var (from, to) in ids) gpu.Engine.CopyPaint(new SPainter.Core.Document.EntityId(from), new SPainter.Core.Document.EntityId(to));
        return copy;
    }

    /// <summary>The set new decals are saved into.</summary>
    public static string DecalSet { get; set; } = DecalLibrary.DefaultSet;

    public static void SaveDecal(EditorSession session, SurfaceObject obj)
    {
        try
        {
            DecalLibrary.Save(obj, DecalSet, obj.Name);
            AppServices.Brush.ReloadShapes();
            session.ReportStatus($"Saved decal '{obj.Name}' in set '{DecalSet}'. Drag it from the library onto the model.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { session.ReportStatus($"Decal not saved: {e.Message}"); }
    }

    /// <summary>Replaces an object layer by a paint layer with the same pixels, opacity, blend and masks (one undo step).</summary>
    public static PaintLayer? Apply(EditorSession session, ObjectLayer layer)
    {
        if (AppServices.Gpu is not { } gpu || layer.Parent is not ILayerContainer container || Project.SetOf(layer) is not { } set) return null;
        var paint = PaintLayer.Create(layer.Name);
        using (session.Bus.BeginGroup($"Apply {layer.Name}"))
        {
            session.Bus.Execute(new AddLayerCommand(container, paint, container.Layers.IndexOf(layer) + 1));
            session.Bus.Execute(LayerCommands.SetOpacity(paint, layer.Opacity));
            session.Bus.Execute(LayerCommands.SetBlend(paint, layer.Blend));
            if (!layer.Visible) session.Bus.Execute(LayerCommands.SetVisible(paint, false));
            foreach (var mask in layer.Masks.ToList())
            {
                session.Bus.Execute(new RemoveMaskCommand(mask));
                session.Bus.Execute(new AddMaskCommand(paint, mask));
            }
            gpu.Engine.ApplyObjects(layer, set, paint);
            session.Bus.Execute(new RemoveLayerCommand(layer));
        }
        session.Select(paint);
        AppServices.Viewport?.RequestFrame();
        AppServices.UvView?.RequestFrame();
        return paint;
    }
}
