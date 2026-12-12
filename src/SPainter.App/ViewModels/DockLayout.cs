using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using SPainter.Application;

namespace SPainter.App.ViewModels;

/// <summary>Default panel layout: viewport center, texture sets / layers / properties right, shelf / history / log bottom.</summary>
public static class DockLayout
{
    public static (Factory factory, IRootDock root) Create(EditorSession session)
    {
        var f = new Factory();
        var viewport = new ViewportDocumentViewModel(session) { Id = "Viewport3D", Title = "3D View", CanClose = false, CanFloat = true };
        var uvView = new ViewportDocumentViewModel(session, true) { Id = "Viewport2D", Title = "2D View", CanClose = false, CanFloat = true };
        var sets = new TextureSetsToolViewModel(session) { Id = "TextureSets", Title = "Texture Sets" };
        var layers = new LayersToolViewModel(session) { Id = "Layers", Title = "Layers" };
        var props = new PropertiesToolViewModel(session) { Id = "Properties", Title = "Properties" };
        var shelf = new ShelfToolViewModel(Services.AppServices.Library) { Id = "Shelf", Title = "Shelf" };
        var history = new HistoryToolViewModel(session) { Id = "History", Title = "History" };
        var log = new LogToolViewModel { Id = "Log", Title = "Log" };

        var docs = new DocumentDock { Id = "Documents", IsCollapsable = false, CanCreateDocument = false, VisibleDockables = f.CreateList<IDockable>(viewport, uvView), ActiveDockable = viewport };
        ToolDock Tools(string id, double proportion, Alignment align, params IDockable[] tools) =>
            new() { Id = id, Proportion = proportion, Alignment = align, VisibleDockables = f.CreateList(tools), ActiveDockable = tools[0] };
        var right = new ProportionalDock
        {
            Id = "Right", Proportion = 0.26, Orientation = Orientation.Vertical,
            VisibleDockables = f.CreateList<IDockable>(
                Tools("SetsDock", 0.22, Alignment.Right, sets), new ProportionalDockSplitter(),
                Tools("LayersDock", 0.33, Alignment.Right, layers), new ProportionalDockSplitter(),
                Tools("PropsDock", 0.45, Alignment.Right, props, Services.AppServices.Brush))
        };
        var top = new ProportionalDock { Id = "Top", Orientation = Orientation.Horizontal, VisibleDockables = f.CreateList<IDockable>(docs, new ProportionalDockSplitter(), right) };
        var bottom = Tools("BottomDock", 0.22, Alignment.Bottom, shelf, history, log);
        var main = new ProportionalDock { Id = "Main", Orientation = Orientation.Vertical, VisibleDockables = f.CreateList<IDockable>(top, new ProportionalDockSplitter(), bottom) };
        var root = f.CreateRootDock();
        root.Id = "Root";
        root.VisibleDockables = f.CreateList<IDockable>(main);
        root.ActiveDockable = main;
        root.DefaultDockable = main;
        f.InitLayout(root);
        return (f, root);
    }
}

public sealed class PlaceholderToolViewModel(string text) : Tool
{
    public string Text { get; } = text;
}
