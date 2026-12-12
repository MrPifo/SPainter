using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using SPainter.App.Controls;
using SPainter.App.Services;
using SPainter.Application;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.App.ViewModels;

public sealed partial class ViewportDocumentViewModel(EditorSession session, bool is2D = false) : Document
{
    public EditorSession Session { get; } = session;
    /// <summary>2D UV view of the active texture set.</summary>
    public bool Is2D { get; } = is2D;
}

public sealed partial class LayerItemViewModel(Layer layer, int depth, EditorSession session) : ObservableObject
{
    public Layer Layer { get; } = layer;
    public string Name => Layer.Name;
    public string Kind => (Layer switch { GroupLayer => "Group", FillLayer => "Fill", PaintLayer => "Paint", InstanceLayer => "Instance", _ => "Layer" })
                          + (Layer.Masks.Count > 0 ? $" · {Layer.Masks.Count} mask" : "") + (Layer.IsAnchor ? " · anchor" : "");
    /// <summary>Indent for layers inside groups.</summary>
    public Avalonia.Thickness Indent => new(depth * 16, 0, 0, 0);

    public bool Visible
    {
        get => Layer.Visible;
        set { if (value != Layer.Visible) session.Bus.Execute(LayerCommands.SetVisible(Layer, value)); }
    }

    public void Refresh() { OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Visible)); OnPropertyChanged(nameof(Kind)); }
}

/// <summary>Layer stack of the active texture set, top layer first (like Substance Painter). Groups show their children indented.</summary>
public sealed partial class LayersToolViewModel : Tool
{
    readonly EditorSession _session;
    bool _syncing;
    public ObservableCollection<LayerItemViewModel> Items { get; } = [];
    [ObservableProperty] public partial LayerItemViewModel? Selected { get; set; }

    public LayersToolViewModel(EditorSession session)
    {
        _session = session;
        session.Bus.Changed += set =>
        {
            if (set.Changes.Any(c => c is NodeAdded or NodeRemoved or NodeMoved or MeshReplaced)) Rebuild();
            else foreach (var i in Items) i.Refresh();
        };
        session.SelectionChanged += Rebuild;
        Rebuild();
    }

    void Rebuild()
    {
        _syncing = true;
        Items.Clear();
        void Add(ILayerContainer c, int depth)
        {
            foreach (var l in Enumerable.Reverse(c.Layers))
            {
                Items.Add(new LayerItemViewModel(l, depth, _session));
                if (l is GroupLayer g) Add(g, depth + 1);
            }
        }
        Add(_session.ActiveTextureSet.Stack, 0);
        _syncing = false;
        SyncSelection();
    }

    void SyncSelection()
    {
        _syncing = true;
        Selected = Items.FirstOrDefault(i => i.Layer == _session.ActiveLayer);
        _syncing = false;
    }

    partial void OnSelectedChanged(LayerItemViewModel? value) { if (!_syncing) _session.Select(value?.Layer); }

    /// <summary>New layers go above the selection, into the selected group, or on top.</summary>
    (ILayerContainer Container, int Index) InsertPoint()
    {
        if (Selected?.Layer is GroupLayer g) return (g, -1);
        if (Selected?.Layer.Parent is ILayerContainer c) return (c, c.Layers.IndexOf(Selected.Layer) + 1);
        return (_session.ActiveTextureSet.Stack, -1);
    }

    int Count => _session.Project.Descendants().OfType<Layer>().Count();

    [RelayCommand]
    void AddFill()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, FillLayer.Create($"Fill Layer {Count}"), i));
    }

    [RelayCommand]
    void AddPaint()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, PaintLayer.Create($"Paint Layer {Count}"), i));
        Services.AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Paint;
    }

    /// <summary>Instance of the selected fill or paint layer (same content, own mask).</summary>
    [RelayCommand]
    void AddInstance()
    {
        if (Selected?.Layer is not { } source || source is not (FillLayer or PaintLayer)) { _session.ReportStatus("Select a fill or paint layer to make an instance of it."); return; }
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, InstanceLayer.Create(source), i));
    }

    [RelayCommand]
    void AddGroup()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, GroupLayer.Create($"Group {Count}"), i));
    }

    [RelayCommand]
    void Remove()
    {
        if (Selected == null) return;
        if (Selected.Layer.Parent == _session.ActiveTextureSet.Stack && _session.ActiveTextureSet.Stack.Layers.Count == 1) return;
        _session.Bus.Execute(new RemoveLayerCommand(Selected.Layer));
    }

    [RelayCommand] void MoveUp() => Move(+1);
    [RelayCommand] void MoveDown() => Move(-1);

    void Move(int step)
    {
        if (Selected?.Layer is not { Parent: ILayerContainer c } layer) return;
        var to = c.Layers.IndexOf(layer) + step;
        if (to >= 0 && to < c.Layers.Count) _session.Bus.Execute(new MoveLayerCommand(layer, to));
    }
}

/// <summary>Properties of the selected layer: layer settings, channels, mask effects. Generated from the schemas.</summary>
public sealed partial class PropertiesToolViewModel : Tool
{
    readonly EditorSession _session;
    public ObservableCollection<PropertyRowViewModel> Rows { get; } = [];
    /// <summary>What the panel shows: the rows, those after a section header collected in a collapsible group.</summary>
    public ObservableCollection<object> Items { get; } = [];

    public PropertiesToolViewModel(EditorSession session)
    {
        _session = session;
        session.SelectionChanged += Rebuild;
        session.Bus.Changed += set =>
        {
            if (set.Changes.Any(c => c is NodeAdded or NodeRemoved or NodeMoved or MeshReplaced)) Rebuild();
            else foreach (var r in Rows) r.Sync();
        };
        Rebuild();
    }

    void Rebuild()
    {
        Rows.Clear();
        AddRows();
        Group();
    }

    /// <summary>A section header with rows below it becomes a group; a header alone (title, note) stays a row.</summary>
    void Group()
    {
        Items.Clear();
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i] is not SectionViewModel { Kind: HeaderKind.Section } header || i + 1 == Rows.Count || Rows[i + 1] is SectionViewModel) { Items.Add(Rows[i]); continue; }
            var rows = new List<PropertyRowViewModel>();
            while (i + 1 < Rows.Count && Rows[i + 1] is not SectionViewModel) rows.Add(Rows[++i]);
            Items.Add(new PropertyGroupViewModel(header.Title, rows));
        }
    }

    void AddRows()
    {
        var layer = _session.ActiveLayer;
        var s = _session;
        Rows.Add(new SectionViewModel(layer?.Name ?? "No layer selected", HeaderKind.Title));
        if (layer == null) return;
        Rows.Add(new SectionViewModel("Layer"));
        Rows.Add(new NumberViewModel(s, "Opacity", "Layer opacity.", 0, 1, () => layer.Opacity, v => LayerCommands.SetOpacity(layer, (float)v)));
        Rows.Add(new ToggleViewModel(s, "Anchor Point", "Masks of layers above can read the stack here (mask effect 'Anchor').", () => layer.IsAnchor, v => LayerCommands.SetAnchor(layer, v)));
        if (layer is InstanceLayer instance)
        {
            var src = s.Project.Descendants().OfType<Layer>().FirstOrDefault(l => l.Id == instance.SourceId);
            Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => instance.Blend, b => LayerCommands.SetBlend(instance, b)));
            Rows.Add(new SectionViewModel(src == null ? "Source missing" : $"Instance of {src.Name}"));
        }
        if (layer is PaintLayer paintLayer)
        {
            Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => paintLayer.Blend, b => LayerCommands.SetBlend(paintLayer, b)));
            Rows.Add(new ToggleGroupViewModel("Channels", paintLayer.Parameters.Schema.Parameters.Select(d => ToggleViewModel.ForParameter(s, paintLayer, d)).ToList()));
        }
        if (layer is FillLayer fill)
        {
            Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => fill.Blend, b => LayerCommands.SetBlend(fill, b)));
            var schema = fill.Parameters.Schema.Parameters;
            Rows.Add(new ToggleGroupViewModel("Channels", schema.Where(d => d.Type == ParameterType.Bool && d.Id.StartsWith("use")).Select(d => ToggleViewModel.ForParameter(s, fill, d)).ToList()));
            string[] imageSettings = ["projection", "tiling", "triplanarBlend", "normalStrength", "normalFlipY"];
            Rows.Add(new SectionViewModel("Material"));
            foreach (var d in schema.Where(d => d.Type is not (ParameterType.Bool or ParameterType.Texture) && !imageSettings.Contains(d.Id))) Rows.Add(RowFor(fill, d));
            Rows.Add(new SectionViewModel("Images"));
            foreach (var d in schema.Where(d => d.Type == ParameterType.Texture || imageSettings.Contains(d.Id))) Rows.Add(RowFor(fill, d));
        }
        Rows.Add(new SectionViewModel("Mask"));
        foreach (var m in Enumerable.Reverse(layer.Masks))
        {
            Rows.Add(new MaskHeaderViewModel(s, m));
            Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How this effect combines with the effects below.", () => m.Blend, b => LayerCommands.SetMaskBlend(m, b)));
            Rows.Add(new NumberViewModel(s, "Opacity", "Strength of this effect.", 0, 1, () => m.Opacity, v => LayerCommands.SetMaskOpacity(m, (float)v)));
            foreach (var d in m.Parameters.Schema.Parameters) Rows.Add(RowFor(m, d));
        }
        Rows.Add(new AddMaskViewModel(s, layer));
    }

    PropertyRowViewModel RowFor(IParameterOwner owner, ParameterDescriptor d) => d.Type switch
    {
        ParameterType.Color => new ColorViewModel(_session, owner, d),
        ParameterType.Bool => ToggleViewModel.ForParameter(_session, owner, d),
        ParameterType.Enum => ChoiceViewModel.ForParameter(_session, owner, d),
        ParameterType.Texture => new TextureViewModel(_session, owner, d),
        _ => NumberViewModel.ForParameter(_session, owner, d),
    };
}

public sealed partial class TextureSetItemViewModel(TextureSet set) : ObservableObject
{
    public TextureSet Set { get; } = set;
    public string Name => Set.Name;
    public string Detail => $"{Set.Resolution}";
}

public sealed partial class PartItemViewModel(MeshPartNode part, EditorSession session) : ObservableObject
{
    public MeshPartNode Part { get; } = part;
    public string Name => Part.Name;
    public bool Visible
    {
        get => Part.Visible;
        set { if (value != Part.Visible) session.Bus.Execute(LayerCommands.SetPartVisible(Part, value)); }
    }
    public void Refresh() => OnPropertyChanged(nameof(Visible));
}

/// <summary>Texture sets (one per material slot) and mesh parts of the loaded model.</summary>
public sealed partial class TextureSetsToolViewModel : Tool
{
    readonly EditorSession _session;
    bool _syncing;
    public static IReadOnlyList<string> Resolutions { get; } = ["512", "1024", "2048", "4096"];
    public ObservableCollection<TextureSetItemViewModel> Sets { get; } = [];
    public ObservableCollection<PartItemViewModel> Parts { get; } = [];
    [ObservableProperty] public partial TextureSetItemViewModel? Selected { get; set; }
    [ObservableProperty] public partial string? Resolution { get; set; }
    [ObservableProperty] public partial string MeshName { get; set; } = "";

    public TextureSetsToolViewModel(EditorSession session)
    {
        _session = session;
        session.Bus.Changed += set =>
        {
            if (set.Changes.Any(c => c is MeshReplaced || c.Node is TextureSet)) Rebuild();
            else foreach (var p in Parts) p.Refresh();
        };
        session.SelectionChanged += SyncSelection;
        Rebuild();
    }

    void Rebuild()
    {
        _syncing = true;
        Sets.Clear();
        foreach (var s in _session.Project.ActiveSets) Sets.Add(new TextureSetItemViewModel(s));
        Parts.Clear();
        foreach (var p in _session.Project.Mesh.Parts) Parts.Add(new PartItemViewModel(p, _session));
        var mesh = _session.Project.Mesh;
        MeshName = mesh.IsDefaultMesh ? "Default preview mesh" : Path.GetFileName(mesh.SourcePath);
        _syncing = false;
        SyncSelection();
    }

    void SyncSelection()
    {
        _syncing = true;
        Selected = Sets.FirstOrDefault(i => i.Set == _session.ActiveTextureSet);
        Resolution = _session.ActiveTextureSet.Resolution.ToString();
        _syncing = false;
    }

    partial void OnSelectedChanged(TextureSetItemViewModel? value) { if (!_syncing && value != null) _session.SelectTextureSet(value.Set); }

    partial void OnResolutionChanged(string? value)
    {
        if (_syncing || value == null || int.Parse(value) == _session.ActiveTextureSet.Resolution) return;
        _session.Bus.Execute(LayerCommands.SetResolution(_session.ActiveTextureSet, int.Parse(value)));
    }
}

public sealed partial class HistoryToolViewModel : Tool
{
    readonly EditorSession _session;
    public ObservableCollection<string> Entries { get; } = [];

    public HistoryToolViewModel(EditorSession session)
    {
        _session = session;
        session.Bus.Changed += _ => Refresh();
        Refresh();
    }

    void Refresh()
    {
        Entries.Clear();
        Entries.Add("Open project");
        foreach (var l in _session.Bus.UndoLabels) Entries.Add(l);
    }
}

public sealed partial class LogToolViewModel : Tool
{
    public ObservableCollection<string> Entries => AppServices.UiLog.Entries;
}
