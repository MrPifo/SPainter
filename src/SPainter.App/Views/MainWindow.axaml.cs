using SPainter.Core.Config;
using System.Diagnostics;
using Avalonia.Controls;
using SPainter.App.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SPainter.App.Dialogs;
using SPainter.App.Services;
using SPainter.App.ViewModels;
using SPainter.Application;
using SPainter.Application.Library;
using SPainter.Core.Commands;
using SPainter.Export;
using SPainter.IO.Mesh;
using SPainter.IO.ProjectFiles;

namespace SPainter.App.Views;

public partial class MainWindow : Window, IShortcutHandler
{
    static readonly FilePickerFileType ProjectType = new("SPainter Project") { Patterns = ["*" + ProjectFile.Extension] };
    bool _closingConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        WindowPlacement.Restore(this);
        WindowPlacement.Track(this);
        _shortcuts = new()
        {
            ["project.new"] = NewAsync, ["project.open"] = OpenAsync, ["project.save"] = () => SaveAsync(false), ["project.saveAs"] = () => SaveAsync(true),
            ["mesh.bake"] = BakeAsync,
            ["edit.undo"] = () => { Vm?.UndoCommand.Execute(null); return Task.CompletedTask; },
            ["edit.redo"] = () => { Vm?.RedoCommand.Execute(null); return Task.CompletedTask; },
        };
        BindShortcuts();
        WireBakeProcess();
        WireLayout();
        Shortcuts.Changed += BindShortcuts;
        AddHandler(DragDrop.DropEvent, OnDrop);
        AppServices.SessionReplaced += s => DataContext = new MainWindowViewModel(s);
        Opened += async (_, _) =>
        {
            await OfferRecoveryAsync();
            if (McpService.WantedAtStartup || System.Environment.GetEnvironmentVariable("SPAINTER_MCP") == "1") Vm!.McpEnabled = true;
            if (System.Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT") is { Length: > 0 } snap) await UiSnapshot.RunAsync(this, snap);
        };
    }

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    readonly Dictionary<string, Func<Task>> _shortcuts;

    public IReadOnlyList<string> ShortcutIds => [.. _shortcuts.Keys];

    public async void RunShortcut(string id) => await _shortcuts[id]();

    /// <summary>Window shortcuts from the shortcut table (user-editable), also shown in the menus and tooltips.</summary>
    void BindShortcuts()
    {
        KeyBindings.Clear();
        foreach (var id in ShortcutIds)
            if (Shortcuts.Gesture(id) is { } g) KeyBindings.Add(new KeyBinding { Gesture = g, Command = new RelayCommand(() => RunShortcut(id)) });
        foreach (var (item, id) in new[] { (NewItem, "project.new"), (OpenItem, "project.open"), (SaveItem, "project.save"), (SaveAsItem, "project.saveAs"),
                     (BakeItem, "mesh.bake"), (UndoItem, "edit.undo"), (RedoItem, "edit.redo") })
            item.InputGesture = Shortcuts.Gesture(id);
        ToolTip.SetTip(BakeButton, $"Bake the mesh maps now{KeyHint("mesh.bake")}");
        BakeHint.Text = $"The mesh maps are missing or outdated. Bake{KeyHint("mesh.bake")} to update AO, curvature and the other maps.";
        static string KeyHint(string id) => Shortcuts.GestureText(id) is { Length: > 0 } k ? $" ({Shortcuts.Display(k)})" : "";
    }

    /// <summary>Opens a project file (command line, file association).</summary>
    public Task OpenFileAsync(string path) => OpenPathAsync(path);

    async void OnSettings(object? s, RoutedEventArgs e) => await SettingsAsync();
    Task SettingsAsync() => new SettingsDialog().ShowDialog<bool>(this);

    async void OnCheckUpdates(object? s, RoutedEventArgs e)
    {
        try
        {
            var (message, apply) = await Updates.CheckAsync();
            if (apply == null) { await ConfirmDialog.AskAsync(this, "Updates", message, "OK", cancel: false); return; }
            if (await ConfirmDialog.AskAsync(this, "Update available", message + " Install now? SPainter restarts.", "Update") == ConfirmResult.Primary)
            {
                if (await ConfirmDiscardAsync()) await apply();
            }
        }
        catch (Exception ex) { await ConfirmDialog.AskAsync(this, "Update check failed", ex.Message, "OK", cancel: false); }
    }

    void OnAssociate(object? s, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        FileAssociation.Register(Environment.ProcessPath!);
        Vm!.Status = ".spt files now open with this SPainter.";
    }

    async void OnUnityAssign(object? s, RoutedEventArgs e)
    {
        var p = Session.Project;
        var status = await UnityLink.PingAsync();
        if (!status.Connected) { Vm!.Status = "Unity is not connected. Install the SPainter Link package and keep the editor open."; return; }
        var mesh = p.Mesh.IsDefaultMesh ? Session.DisplayName : Path.GetFileNameWithoutExtension(p.Mesh.SourcePath);
        var material = Path.Combine(p.ExportFolder, $"{mesh}_{Session.ActiveTextureSet.Name}.mat").Replace(' ', '_');
        Vm!.Status = $"Unity: {await UnityLink.AssignAsync(material)}";
    }
    static EditorSession Session => AppServices.Session;

    void OnExit(object? s, RoutedEventArgs e) => Close();
    void OnOpenLogs(object? s, RoutedEventArgs e) => OpenFolder(Path.Combine(AppServices.DataDir, "logs"));
    void OnOpenHdriFolder(object? s, RoutedEventArgs e) => OpenFolder(LibraryPaths.Hdri);
    void OnOpenBuiltInHdriFolder(object? s, RoutedEventArgs e) => OpenFolder(LibraryPaths.BuiltInHdri);
    void OnOpenLibrary(object? s, RoutedEventArgs e) => OpenFolder(LibraryPaths.Root);
    void OnOpenTemplatesFolder(object? s, RoutedEventArgs e) => OpenFolder(LibraryPaths.ExportTemplates);
    async void OnImportMesh(object? s, RoutedEventArgs e) => await ImportMeshAsync();
    async void OnNew(object? s, RoutedEventArgs e) => await NewAsync();
    async void OnOpen(object? s, RoutedEventArgs e) => await OpenAsync();
    async void OnSave(object? s, RoutedEventArgs e) => await SaveAsync(false);
    async void OnSaveAs(object? s, RoutedEventArgs e) => await SaveAsync(true);
    async void OnExport(object? s, RoutedEventArgs e) => await ExportAsync();
    async void OnQuickExport(object? s, RoutedEventArgs e) => await QuickExportAsync();
    async void OnBake(object? s, RoutedEventArgs e) => await BakeAsync();

    /// <summary>Bakes now with the project's settings (no dialog).</summary>
    Task BakeAsync()
    {
        if (AppServices.Gpu is not { } gpu) { Vm!.Status = "The viewport is not ready yet."; return Task.CompletedTask; }
        if (AppServices.IsBaking) return Task.CompletedTask;
        gpu.StartBake(Session.Project);
        return Task.CompletedTask;
    }

    void OnBakeOptions(object? s, RoutedEventArgs e) => BakePanel.ShowFor(this, Session.Project.Bake);

    /// <summary>Locks everything but the views while a bake runs and shows the progress. Esc cancels (no button).</summary>
    void WireBakeProcess()
    {
        AppServices.BakeActiveChanged += active => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            BakeLock.IsVisible = active;
            LeftPanel.IsEnabled = RightPanel.IsEnabled = Tools.IsEnabled = StatusBar.IsEnabled = MenuBar.IsEnabled = !active;
            if (active) UpdateBakeProgress();
            RefreshBakeHint();
        });
        AppServices.BakeProgressChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateBakeProgress);
        // Keys do nothing during a bake, except Esc.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!AppServices.IsBaking) return;
            if (e.Key == Avalonia.Input.Key.Escape) AppServices.Gpu?.CancelBake();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var hint = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AppConfig.Behavior.App.HintRefreshMs) };
        hint.Tick += (_, _) => { RefreshBakeHint(); RefreshStatusBar(); };
        hint.Start();
    }

    static readonly string[] MapNames = ["Normal", "Height", "Ambient Occlusion", "Bent Normal", "Curvature", "Thickness", "ID"];

    void UpdateBakeProgress()
    {
        if (AppServices.Gpu?.Engine is not { } engine) return;
        // One bar for the whole bake: it never jumps back between the maps.
        var map = (int)engine.CurrentMap;
        var total = engine.MapProgress.Sum() / MapNames.Length;
        BakeMapText.Text = $"Baking {MapNames[map]}";
        BakeCountText.Text = $"{map + 1}/{MapNames.Length}  ·  {total * 100:0}%";
        BakeBar.Value = total;
    }

    /// <summary>Subtle hint next to the Bake button when the maps do not match the bake settings.</summary>
    void RefreshBakeHint() => BakeHint.IsVisible = OutdatedStatus.IsVisible = !AppServices.IsBaking && AppServices.Gpu is { } gpu && gpu.BakeOutdated(Session.Project);

    void RefreshStatusBar()
    {
        var res = Session.ActiveTextureSet.Resolution;
        var shown = AppServices.Gpu?.Engine.SizeOf(Session.ActiveTextureSet) ?? res;
        ResolutionText.Text = shown < res ? $"{res} x {res} (view {shown})" : $"{res} x {res}";
        if (AppServices.Viewport is not { } view) return;
        VramText.Text = $"VRAM {view.VramMb():0} MB";
        FpsText.Text = $"{view.Fps()} fps";
    }

    // ---------- Layout ----------

    /// <summary>Fixed panels; only their sizes can be dragged and are remembered. A tool choice opens the brush settings.</summary>
    void WireLayout()
    {
        ApplyLayout();
        AppServices.Brush.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BrushToolViewModel.Tool) && Vm is { } vm && AppServices.Brush.Tool != SPainter.Application.Painting.PaintTool.Navigate) vm.ShowBrush = true;
        };
    }

    void ApplyLayout()
    {
        var style = AppConfig.Style.Size;
        var state = AppState.Current;
        WorkArea.ColumnDefinitions[0].Width = new GridLength(state.LeftWidth > 0 ? state.LeftWidth : style.LeftPanel);
        WorkArea.ColumnDefinitions[4].Width = new GridLength(state.RightWidth > 0 ? state.RightWidth : style.RightPanel);
        WorkArea.ColumnDefinitions[2].MinWidth = style.CenterMin;
        LeftColumn.RowDefinitions[2].Height = new GridLength(state.LibraryHeight > 0 ? state.LibraryHeight : style.Library);
        var share = state.UvShare is > 0 and < 1 ? state.UvShare : 0.5;
        ViewSplit.ColumnDefinitions[0].Width = new GridLength(1 - share, GridUnitType.Star);
        ViewSplit.ColumnDefinitions[2].Width = new GridLength(share, GridUnitType.Star);
    }

    void OnSplit(object? s, VectorEventArgs e) => AppState.Change(state =>
    {
        state.LeftWidth = WorkArea.ColumnDefinitions[0].ActualWidth;
        state.RightWidth = WorkArea.ColumnDefinitions[4].ActualWidth;
        state.LibraryHeight = LeftColumn.RowDefinitions[2].ActualHeight;
        var (a, b) = (ViewSplit.ColumnDefinitions[0].ActualWidth, ViewSplit.ColumnDefinitions[2].ActualWidth);
        if (a + b > 0) state.UvShare = b / (a + b);
    });

    void OnResetLayout(object? s, RoutedEventArgs e)
    {
        AppState.Change(state => { state.LeftWidth = state.RightWidth = state.LibraryHeight = state.UvShare = 0; });
        ApplyLayout();
    }

    async void OnCopyMcpConfig(object? s, RoutedEventArgs e)
    {
        if (Clipboard == null) return;
        await Clipboard.SetTextAsync(McpService.ClaudeConfig());
        Vm!.Status = "Claude MCP config copied. Paste it into your Claude MCP settings, then turn on MCP.";
    }

    static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    // ---------- Project files ----------

    /// <summary>Asks to save unsaved changes. False = the user cancelled.</summary>
    async Task<bool> ConfirmDiscardAsync()
    {
        if (!Session.IsDirty) return true;
        var r = await ConfirmDialog.AskAsync(this, "Unsaved changes", $"Save the changes to '{Session.DisplayName}' first?", "Save", "Don't save");
        return r switch { ConfirmResult.Primary => await SaveAsync(false), ConfirmResult.Secondary => true, _ => false };
    }

    async Task NewAsync()
    {
        if (await ConfirmDiscardAsync()) AppServices.ReplaceSession(EditorSession.CreateDefault(AppServices.Log<EditorSession>()));
    }

    async Task OpenAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open Project", FileTypeFilter = [ProjectType] });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await OpenPathAsync(path);
    }

    async Task OpenPathAsync(string path, bool recovery = false)
    {
        try
        {
            var cache = Path.Combine(AppServices.DataDir, "meshes");
            var loaded = await Task.Run(() => EditorSession.Read(path, cache));
            var session = EditorSession.FromLoaded(path, loaded, AppServices.Log<EditorSession>()); // the command bus must be created on the UI thread
            if (recovery) session.RestoreFile(AppServices.RecoveryOrigin);
            AppServices.ReplaceSession(session);
            Vm!.Status = recovery ? "Recovered unsaved work. Save it to keep it." : $"Opened {Path.GetFileName(path)}";
            if (loaded.Warnings.Count > 0) ToastHost.Show($"Parts of the file could not be read ({loaded.Warnings.Count}). Details in the log.", ToastKind.Error);
        }
        catch (Exception e)
        {
            AppServices.Log<MainWindow>().LogError(e, "Open failed: {Path}", path);
            if (!File.Exists(path)) AppState.RemoveRecent(path);
            await ConfirmDialog.AskAsync(this, "Could not open project", $"{Path.GetFileName(path)}: {e.Message}", "OK", cancel: false);
        }
    }

    async Task<bool> SaveAsync(bool saveAs)
    {
        var path = Session.FilePath;
        if (saveAs || path == null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Project", DefaultExtension = ProjectFile.Extension, FileTypeChoices = [ProjectType], SuggestedFileName = Session.DisplayName,
            });
            path = file?.TryGetLocalPath();
            if (path == null) return false;
        }
        try { await Session.SaveAsync(path); ToastHost.Show($"Saved {Path.GetFileName(path)}"); return true; }
        catch (Exception e)
        {
            AppServices.Log<MainWindow>().LogError(e, "Save failed: {Path}", path);
            await ConfirmDialog.AskAsync(this, "Could not save", e.Message, "OK", cancel: false);
            return false;
        }
    }

    async Task OfferRecoveryAsync()
    {
        if (!AppServices.CrashRecoveryAvailable || System.Environment.GetEnvironmentVariable("SPAINTER_MESH") != null) return;
        var r = await ConfirmDialog.AskAsync(this, "Recover unsaved work?", "SPainter did not close normally last time. A recovery copy of your work exists.", "Recover", "Discard", cancel: false);
        if (r == ConfirmResult.Primary) await OpenPathAsync(AppServices.RecoveryFile, recovery: true);
        else AppServices.DeleteRecovery();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // A save that is still running finishes first; if it fails, the project is dirty again and asks below.
        if (!EditorSession.PendingWrites.IsCompleted) { e.Cancel = true; await EditorSession.PendingWrites; Close(); return; }
        if (_closingConfirmed || !Session.IsDirty) { SaveState(); return; }
        e.Cancel = true;
        if (await ConfirmDiscardAsync()) { _closingConfirmed = true; Close(); }
    }

    static void SaveState() { AppState.SaveNow(); ViewportPrefs.SaveNow(); }

    /// <summary>Fills File > Open Recent when it opens (missing files are dropped).</summary>
    void OnRecentOpened(object? s, RoutedEventArgs e)
    {
        AppState.Change(st => st.Recent.RemoveAll(p => !File.Exists(p)));
        var items = RecentMenu.Items;
        items.Clear();
        foreach (var path in AppState.Current.Recent)
        {
            var item = new MenuItem { Header = Path.GetFileName(path) };
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) => { if (await ConfirmDiscardAsync()) await OpenPathAsync(path); };
            items.Add(item);
        }
        if (items.Count == 0) items.Add(new MenuItem { Header = "(no recent projects)", IsEnabled = false });
        else
        {
            items.Add(new Separator());
            var clear = new MenuItem { Header = "Clear Recent" };
            clear.Click += (_, _) => AppState.Change(st => st.Recent.Clear());
            items.Add(clear);
        }
    }

    // ---------- Mesh ----------

    async Task ImportMeshAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Mesh",
            FileTypeFilter = [new FilePickerFileType("Meshes") { Patterns = MeshImporter.Extensions.Select(e => "*" + e).ToList() }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await Session.ImportMeshAsync(path);
    }

    /// <summary>Dropping a mesh imports it, dropping a .spt opens it.</summary>
    async void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.FirstOrDefault(p => p.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase)) is { } spt)
        {
            if (await ConfirmDiscardAsync()) await OpenPathAsync(spt);
        }
        else if (paths.FirstOrDefault(MeshImporter.IsSupported) is { } mesh) await Session.ImportMeshAsync(mesh);
    }

    // ---------- Export ----------

    async Task ExportAsync()
    {
        var templates = ExportTemplates.Load(LibraryPaths.ExportTemplates, m => Vm!.Status = m);
        var p = Session.Project;
        var choice = await ExportDialog.AskAsync(this, templates, p.ExportTemplateId, p.ExportFolder);
        if (choice == null) return;
        using (Session.Bus.BeginGroup("Export Settings"))
        {
            if (p.ExportFolder != choice.Folder) Session.Bus.Execute(LayerCommands.SetExportFolder(p, choice.Folder));
            if (p.ExportTemplateId != choice.Template.Id) Session.Bus.Execute(LayerCommands.SetExportTemplate(p, choice.Template.Id));
        }
        await RunExportAsync(choice.Template, choice.Folder);
    }

    async Task QuickExportAsync()
    {
        var p = Session.Project;
        var template = ExportTemplates.Load(LibraryPaths.ExportTemplates).FirstOrDefault(t => t.Id == p.ExportTemplateId);
        if (p.ExportFolder.Length == 0 || template == null) { await ExportAsync(); return; }
        await RunExportAsync(template, p.ExportFolder);
    }

    async Task RunExportAsync(ExportTemplate template, string folder)
    {
        if (AppServices.Gpu is not { } gpu) { Vm!.Status = "The viewport is not ready yet."; return; }
        try
        {
            Vm!.Status = "Exporting...";
            var report = await new Exporter(gpu.Engine, AppServices.Log<Exporter>()).ExportAsync(Session.Project, template, folder);
            Vm.Status = $"Exported to {Path.GetFileName(folder.TrimEnd('\\', '/'))}: {report}";
        }
        catch (Exception e)
        {
            AppServices.Log<MainWindow>().LogError(e, "Export failed");
            Vm!.Status = $"Export failed: {e.Message}";
        }
        AppServices.TrimMemory();
    }
}
