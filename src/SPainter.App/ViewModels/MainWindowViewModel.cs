using SPainter.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.Application;
using SPainter.Core.Commands;

namespace SPainter.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    readonly EditorSession _session;
    // The shelf lives as long as the app (it listens to the library), the rest belongs to the project.
    static ShelfToolViewModel? _shelf;
    public ShelfToolViewModel Shelf => _shelf ??= new(Services.AppServices.Library);
    public LayersToolViewModel Layers { get; }
    public TextureSetsToolViewModel TextureSets { get; }
    public PropertiesToolViewModel Properties { get; }
    public HistoryToolViewModel History { get; }
    public LogToolViewModel Log { get; } = new();
    public BrushToolViewModel Brush => Services.AppServices.Brush;
    /// <summary>Right column: false = properties of the selected layer, true = brush settings.</summary>
    [ObservableProperty] public partial bool ShowBrush { get; set; }
    [ObservableProperty] public partial string UndoTip { get; set; } = "Undo";
    [ObservableProperty] public partial string RedoTip { get; set; } = "Redo";
    [ObservableProperty] public partial bool PerfVisible { get; set; }
    /// <summary>Last short status message (import, reload, bake).</summary>
    [ObservableProperty] public partial string Status { get; set; } = "";
    public EditorSession Session => _session;
    [ObservableProperty] public partial bool McpEnabled { get; set; }
    public string McpTip => McpEnabled ? $"MCP server on {Services.McpService.Url}" : "MCP server off. Click to let Claude control SPainter.";
    public string ProjectName => _session.DisplayName;
    /// <summary>Native window caption, like AditoHub: app name plus the open project (* = unsaved changes).</summary>
    public string WindowTitle => $"SPainter - {ProjectName}{(_session.IsDirty ? " *" : "")}";
    public string Version => typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3) ?? "";

    public MainWindowViewModel(EditorSession session)
    {
        _session = session;
        Layers = new(session);
        TextureSets = new(session);
        Properties = new(session);
        History = new(session);
        ShowBrush = Services.ToolMemory.RestoreScene(session);
        session.SelectionChanged += () => { ShowBrush = false; RememberScene(); };
        session.Saved += RememberScene;
        session.Bus.HistoryChanged += Refresh;
        session.Status += m => session.Post(() => Status = m);
        McpEnabled = Services.McpService.IsRunning;
        session.FileStateChanged += () => { OnPropertyChanged(nameof(WindowTitle)); OnPropertyChanged(nameof(ProjectName)); };
        Refresh();
    }

    void Refresh()
    {
        UndoTip = _session.Bus.UndoLabel is { } u ? $"Undo {u} ({Shortcuts.Display(Shortcuts.GestureText("edit.undo"))})" : "Nothing to undo";
        RedoTip = _session.Bus.RedoLabel is { } r ? $"Redo {r} ({Shortcuts.Display(Shortcuts.GestureText("edit.redo"))})" : "Nothing to redo";
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    // Not while a brush stroke is held: its undo step only exists after the release.
    [RelayCommand(CanExecute = nameof(CanUndo))] void Undo() { if (Services.AppServices.Gpu?.Engine.IsStroking == true) return; Services.ToolMemory.Flush(); _session.Bus.Undo(); }
    bool CanUndo() => _session.Bus.CanUndo;
    [RelayCommand(CanExecute = nameof(CanRedo))] void Redo() { if (Services.AppServices.Gpu?.Engine.IsStroking == true) return; Services.ToolMemory.Flush(); _session.Bus.Redo(); }
    bool CanRedo() => _session.Bus.CanRedo;

    void RememberScene() => Services.ToolMemory.RememberScene(_session, ShowBrush);
    partial void OnShowBrushChanged(bool value) => RememberScene();
    [RelayCommand] void ShowLayerTab() => ShowBrush = false;
    [RelayCommand] void ShowBrushTab() => ShowBrush = true;
    [RelayCommand] void TogglePerf() => PerfVisible = !PerfVisible;

    bool _mcpSyncing;
    async partial void OnMcpEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(McpTip));
        if (_mcpSyncing || value == Services.McpService.IsRunning) return;
        Status = await Services.McpService.SetEnabledAsync(value);
        _mcpSyncing = true; McpEnabled = Services.McpService.IsRunning; _mcpSyncing = false;
        OnPropertyChanged(nameof(McpTip));
    }
}
