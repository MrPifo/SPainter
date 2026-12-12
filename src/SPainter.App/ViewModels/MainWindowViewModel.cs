using SPainter.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using SPainter.Application;
using SPainter.Core.Commands;

namespace SPainter.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    readonly EditorSession _session;
    public Factory DockFactory { get; private set; }
    [ObservableProperty] public partial Dock.Model.Controls.IRootDock Layout { get; set; }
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
        (DockFactory, Layout) = DockLayout.Create(session);
        session.Bus.Changed += _ => Refresh();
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

    [RelayCommand(CanExecute = nameof(CanUndo))] void Undo() => _session.Bus.Undo();
    bool CanUndo() => _session.Bus.CanUndo;
    [RelayCommand(CanExecute = nameof(CanRedo))] void Redo() => _session.Bus.Redo();
    bool CanRedo() => _session.Bus.CanRedo;

    [RelayCommand]
    void ResetLayout()
    {
        (DockFactory, var root) = DockLayout.Create(_session);
        OnPropertyChanged(nameof(DockFactory));
        Layout = root;
    }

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
