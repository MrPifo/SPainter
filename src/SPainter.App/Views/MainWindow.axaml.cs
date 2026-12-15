using SPainter.Core.Document;
using SPainter.Core.Layout;
using Avalonia.Data;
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
            ["layer.delete"] = () => { Vm?.Layers.RemoveCommand.Execute(null); return Task.CompletedTask; },
            ["edit.undo"] = () => { Vm?.UndoCommand.Execute(null); return Task.CompletedTask; },
            ["edit.redo"] = () => { Vm?.RedoCommand.Execute(null); return Task.CompletedTask; },
        };
        BindShortcuts();
        // Not a key binding: those come before the focused control, and a text field needs its Delete key.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Source is TextBox || Shortcuts.Gesture("layer.delete") is not { } g || !g.Matches(e)) return;
            e.Handled = true;
            RunShortcut("layer.delete");
        });
        WireBakeProcess();
        WireLayout();
        Shortcuts.Changed += BindShortcuts;
        AddHandler(DragDrop.DropEvent, OnDrop);
        ToolMemory.Start(); // before the views: they subscribe to the new session after the tool is back
        AppServices.SessionReplaced += s => { DataContext = new MainWindowViewModel(s); Start.IsVisible = false; };
        WireStart();
        Opened += async (_, _) =>
        {
            await OfferRecoveryAsync();
            if (WantsStartScreen()) Start.Show();
            if (McpService.WantedAtStartup || System.Environment.GetEnvironmentVariable("SPAINTER_MCP") == "1") Vm!.McpEnabled = true;
            if (System.Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT") is { Length: > 0 } snap) await UiSnapshot.RunAsync(this, snap);
        };
    }

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    readonly Dictionary<string, Func<Task>> _shortcuts;

    public IReadOnlyList<string> ShortcutIds => [.. _shortcuts.Keys];

    public async void RunShortcut(string id)
    {
        if (Start.IsVisible && id is not ("project.new" or "project.open")) return; // nothing behind the start screen changes
        await _shortcuts[id]();
    }

    /// <summary>Window shortcuts from the shortcut table (user-editable), also shown in the menus and tooltips.</summary>
    void BindShortcuts()
    {
        KeyBindings.Clear();
        foreach (var id in ShortcutIds)
            if (id != "layer.delete" && Shortcuts.Gesture(id) is { } g) KeyBindings.Add(new KeyBinding { Gesture = g, Command = new RelayCommand(() => RunShortcut(id)) });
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
            StatusBar.IsEnabled = MenuBar.IsEnabled = !active;
            Areas.Lock(active, v => v.Id is "view3d" or "uv"); // the camera stays free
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
        SetupAreas();
        // The menu bar opens on clicks only: hovering another title does not switch menus.
        foreach (var item in MainMenu.Items.OfType<MenuItem>())
            item.AddHandler(MenuItem.PointerEnteredItemEvent, (sender, e) => { if (MainMenu.IsOpen && e.Source == sender) e.Handled = true; });
        AppServices.Brush.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BrushToolViewModel.Tool) && Vm is { } vm && AppServices.Brush.Tool != SPainter.Application.Painting.PaintTool.Navigate) vm.ShowBrush = true;
        };
    }

    #region Areas
    /// <summary>What an area can show. The views of the view model get their part of it as data context.</summary>
    static IReadOnlyList<AreaView> AreaViews =>
    [
        new("view3d", "3D View", "box", () => (new ViewportView(), null), Single: true),
        new("uv", "UV View", "grid-2x2", () => (new ViewportView { Is2D = true }, null), Single: true),
        new("layers", "Layers", "layers", () => Panel(new LayersView(), "Layers")),
        new("sets", "Project", "folder", () => Panel(new TextureSetsView(), "TextureSets")),
        new("library", "Library", "library", () => Panel(new ShelfView(), "Shelf")),
        new("properties", "Properties", "sliders-horizontal", () => Panel(new InspectorView(), null)),
        new("brush", "Brush", "paintbrush", () => Panel(new BrushView(), "Brush")),
        new("preview", "Brush Preview", "eye", () => Panel(new BrushPreviewView(), "Brush")),
        new("history", "History", "clock", () => Panel(new HistoryView(), "History")),
        new("log", "Log", "list", () => Panel(new LogView(), "Log")),
    ];

    /// <summary>A view as area content. Its title bar goes away; the buttons of it move into the area header.</summary>
    static (Control, Control?) Panel(Control view, string? part)
    {
        if (part != null) view.Bind(DataContextProperty, new Binding(part));
        var panel = new Border { Child = view };
        panel.Classes.Add("panel");
        if (view.FindControl<Border>("TitleBar") is not { } title || view.FindControl<StackPanel>("Actions") is not { } actions) return (panel, null);
        ((Avalonia.Controls.Panel)actions.Parent!).Children.Remove(actions);
        title.IsVisible = false;
        actions.Bind(DataContextProperty, Avalonia.AvaloniaObjectExtensions.GetObservable(view, DataContextProperty));
        return (panel, actions);
    }

    void SetupAreas()
    {
        Areas.Setup(AreaViews, AppState.Current.Areas ?? DefaultAreas());
        Areas.LayoutChanged += (before, after) =>
        {
            AppState.Change(s => s.Areas = after);
            Session.Bus.Execute(new LayoutCommand(before, after, ShowAreas));
        };
        foreach (var view in Areas.Views)
        {
            var item = new MenuItem { Header = view.Title, Icon = AreaHost.Icon(view) };
            item.Click += (_, _) => { if (!Areas.Add(view.Id)) Vm!.Status = $"{view.Title} is already open."; };
            NewWindowMenu.Items.Add(item);
        }
    }

    void ShowAreas(List<Area> areas)
    {
        Areas.Show(areas);
        AppState.Change(s => s.Areas = AreaLayout.Copy(areas));
    }

    static List<Area> DefaultAreas()
    {
        static Area A(string view, double l, double t, double r, double b) => new() { View = view, L = l, T = t, R = r, B = b };
        return
        [
            A("sets", 0, 0, 0.17, 0.3), A("layers", 0, 0.3, 0.17, 0.66), A("library", 0, 0.66, 0.17, 1),
            A("view3d", 0.17, 0, 0.5, 1), A("uv", 0.5, 0, 0.81, 1),
            A("properties", 0.81, 0, 1, 0.72), A("preview", 0.81, 0.72, 1, 1),
        ];
    }

    void OnResetLayout(object? s, RoutedEventArgs e)
    {
        var before = AppState.Current.Areas ?? DefaultAreas();
        var after = DefaultAreas();
        ShowAreas(after);
        Session.Bus.Execute(new LayoutCommand(before, after, ShowAreas));
    }
    #endregion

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

    // ---------- Start screen ----------

    void WireStart()
    {
        Start.CreateRequested += async options => { if (await ConfirmDiscardAsync()) await CreateAsync(options); };
        Start.OpenRequested += async () => await OpenAsync();
        Start.ProjectRequested += async project => { if (await ConfirmDiscardAsync()) await OpenPathAsync(project.Path); };
        Start.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Workspace.IsEnabled = !Start.IsVisible; };
        AddHandler(KeyDownEvent, (_, e) => { if (Start.IsVisible && e.Key == Avalonia.Input.Key.Escape) { Start.IsVisible = false; e.Handled = true; } }, RoutingStrategies.Tunnel);
    }

    void OnStartScreen(object? s, RoutedEventArgs e) => Start.Show();

    async Task CreateAsync(NewProjectOptions options)
    {
        await ShowLoadingAsync("Creating project...", null);
        try
        {
            AppServices.ReplaceSession(EditorSession.CreateDefault(AppServices.Log<EditorSession>(), options.Workflow));
            if (options.Mesh is { } mesh) await Session.ImportMeshAsync(mesh);
            foreach (var set in Session.Project.ActiveSets.Where(t => t.Resolution != options.Resolution).ToList()) Session.Bus.Execute(LayerCommands.SetResolution(set, options.Resolution));
            await FirstFrameAsync();
        }
        finally { Loading.IsVisible = false; }
    }

    /// <summary>Puts the loading card up and waits until it is on screen.</summary>
    async Task ShowLoadingAsync(string text, Avalonia.Media.Imaging.Bitmap? picture)
    {
        (LoadingText.Text, LoadingPicture.Source, LoadingFrame.IsVisible) = (text, picture, picture != null);
        Loading.IsVisible = true;
        await Task.Delay(80);
    }

    /// <summary>The model and textures go to the graphics card with the first frame: the card stays until then.</summary>
    static async Task FirstFrameAsync()
    {
        await Task.Delay(30);
        if (AppServices.Viewport is { } view) await view.NextFrame();
    }

    /// <summary>At a normal start only: not when a file was opened or recovered, and not in test runs.</summary>
    bool WantsStartScreen()
    {
        if (System.Environment.GetEnvironmentVariable("SPAINTER_START") == "1") return true;
        if (new[] { "SPAINTER_MESH", "SPAINTER_SNAPSHOT", "SPAINTER_MCP" }.Any(v => !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(v)))) return false;
        if (System.Environment.GetCommandLineArgs().Skip(1).Any(a => a.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))) return false;
        return Session.FilePath == null && !Session.IsDirty;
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
        if (!await ConfirmDiscardAsync()) return;
        var answer = await ConfirmDialog.AskAsync(this, "New Project", "Which material workflow does the project follow?", "Metallic", "Specular");
        if (answer == ConfirmResult.Cancel) return;
        AppServices.ReplaceSession(EditorSession.CreateDefault(AppServices.Log<EditorSession>(), answer == ConfirmResult.Secondary ? MaterialWorkflow.Specular : MaterialWorkflow.Metallic));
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
            await ShowLoadingAsync($"Opening {(recovery ? "recovered work" : Path.GetFileNameWithoutExtension(path))}...", recovery ? null : ProjectPreviews.Load(path).Picture);
            var cache = Path.Combine(AppServices.DataDir, "meshes");
            var loaded = await Task.Run(() => EditorSession.Read(path, cache));
            var session = EditorSession.FromLoaded(path, loaded, AppServices.Log<EditorSession>()); // the command bus must be created on the UI thread
            if (recovery) session.RestoreFile(AppServices.RecoveryOrigin);
            AppServices.ReplaceSession(session);
            await FirstFrameAsync();
            Loading.IsVisible = false;
            Vm!.Status = recovery ? "Recovered unsaved work. Save it to keep it." : $"Opened {Path.GetFileName(path)}";
            if (loaded.Warnings.Count > 0) ToastHost.Show($"Parts of the file could not be read ({loaded.Warnings.Count}). Details in the log.", ToastKind.Error);
        }
        catch (Exception e)
        {
            Loading.IsVisible = false;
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

    static void SaveState() { AppState.SaveNow(); ViewportPrefs.SaveNow(); ToolMemory.SaveNow(); }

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
        else DropMaterials(paths);
    }

    /// <summary>Dropped images become fill layers (one per texture set), triplanar so that tiles have no seams.</summary>
    void DropMaterials(List<string> paths)
    {
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories) : [p]);
        var items = TextureSetScanner.Group(files, plainAsColor: true).ToList();
        if (items.Count == 0) return;
        if (items.Count > AppConfig.Limits.Layers.MaxDroppedSets) { Session.ReportStatus($"{items.Count} texture sets: too many for one drop. Use Library > Import."); return; }
        using (Session.Bus.BeginGroup("Drop Material"))
            foreach (var item in items)
                StackSpec.AddLayer(Session.Bus, Session.ActiveTextureSet.Stack, TextureSetScanner.ToLayerSpec(item, "Triplanar"), CommandOrigin.Ui);
        Session.ReportStatus($"Added {items.Count} material layer(s): {string.Join(", ", items.Select(i => i.Name))}");
    }

    // ---------- Export ----------

    async Task ExportAsync()
    {
        var p = Session.Project;
        var templates = ExportTemplates.Load(LibraryPaths.ExportTemplates, m => Vm!.Status = m).Where(t => t.Workflow == p.Workflow).ToList();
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
        var template = ExportTemplates.Load(LibraryPaths.ExportTemplates).FirstOrDefault(t => t.Id == p.ExportTemplateId && t.Workflow == p.Workflow);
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
