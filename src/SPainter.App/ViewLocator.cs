using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Dock.Model.Core;
using SPainter.App.ViewModels;
using SPainter.App.Views;

namespace SPainter.App;

/// <summary>Maps dock view models to views. Explicit table, no reflection.</summary>
public sealed class ViewLocator : IDataTemplate
{
    static readonly Dictionary<Type, Func<Control>> Views = new()
    {
        [typeof(ViewportDocumentViewModel)] = () => new ViewportView(),
        [typeof(TextureSetsToolViewModel)] = () => new TextureSetsView(),
        [typeof(BrushToolViewModel)] = () => new BrushView(),
        [typeof(ShelfToolViewModel)] = () => new ShelfView(),
        [typeof(LayersToolViewModel)] = () => new LayersView(),
        [typeof(PropertiesToolViewModel)] = () => new PropertiesView(),
        [typeof(HistoryToolViewModel)] = () => new HistoryView(),
        [typeof(LogToolViewModel)] = () => new LogView(),
        [typeof(PlaceholderToolViewModel)] = () => new PlaceholderView(),
    };

    public Control? Build(object? data) => data != null && Views.TryGetValue(data.GetType(), out var f) ? f() : new TextBlock { Text = data?.GetType().Name };
    public bool Match(object? data) => data is IDockable && Views.ContainsKey(data.GetType());
}
