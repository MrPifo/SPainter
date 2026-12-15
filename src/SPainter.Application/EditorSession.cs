using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.IO.Mesh;
using SPainter.IO.ProjectFiles;

namespace SPainter.Application;

/// <summary>
/// One open project: document, command bus, selection, mesh import and auto-reload. UI and MCP both work through this.
/// Lives on the UI thread (document owner). Background work posts back through <see cref="Post"/>.
/// </summary>
public sealed class EditorSession : IDisposable
{
    readonly ILogger _log;
    MeshWatcher? _watcher;
    public Project Project { get; }
    public CommandBus Bus { get; }
    public TextureSet ActiveTextureSet { get; private set; }
    public Layer? ActiveLayer { get; private set; }
    /// <summary>Selected mask effect (painting goes into it when it is a paint mask).</summary>
    public MaskEffect? ActiveMask { get; private set; }
    /// <summary>Where the brush paints: the selected paint mask, else the selected paint layer, else null.</summary>
    public Core.Document.Node? PaintTarget => ActiveMask is { Type.TypeId: "sp.mask.paint" } m && m.Parent == ActiveLayer ? MaskLinks.Source(m) : ActiveLayer as PaintLayer;
    /// <summary>Painted pixels of the opened file, consumed by the GPU paint store.</summary>
    public IReadOnlyDictionary<Guid, PaintData> LoadedPaint => _loadedPaint;
    readonly Dictionary<Guid, PaintData> _loadedPaint = [];
    /// <summary>Hands the pixels of a target to the GPU paint store, which owns them from then on (no second copy in RAM).</summary>
    public PaintData? TakePaint(Guid target) => _loadedPaint.Remove(target, out var p) ? p : null;
    /// <summary>Supplies painted pixels when saving. Set by the app (GPU readback).</summary>
    public Func<IEnumerable<PaintData>>? PaintProvider { get; set; }
    readonly Dictionary<string, BakeData> _loadedBake = [];
    /// <summary>Stored mesh maps of the opened file that the GPU has not taken yet (by texture set name).</summary>
    public IReadOnlyDictionary<string, BakeData> LoadedBake => _loadedBake;
    public Func<IEnumerable<BakeData>>? BakeProvider { get; set; }
    public BakeData? TakeBake(string set) => _loadedBake.TryGetValue(set, out var b) && b.Maps.Length > 0 && _loadedBake.Remove(set) ? b : null;
    /// <summary>Something outside the command bus changed what the file would contain (a bake).</summary>
    public void MarkDirty()
    {
        if (IsDirty) return;
        IsDirty = true;
        FileStateChanged?.Invoke();
    }
    /// <summary>Runs an action on the UI thread. Set by the app at startup.</summary>
    public Action<Action> Post { get; set; } = a => a();
    public event Action? SelectionChanged;
    /// <summary>Short user-facing status (import progress, reload, errors).</summary>
    public event Action<string>? Status;
    /// <summary>Path of the .spt file, or null for a new project.</summary>
    public string? FilePath { get; private set; }
    /// <summary>True when the document changed since the last save.</summary>
    public bool IsDirty { get; private set; }
    /// <summary>File name without extension, or the project name for unsaved projects.</summary>
    public string DisplayName => FilePath != null ? System.IO.Path.GetFileNameWithoutExtension(FilePath) : Project.Name;
    public event Action? FileStateChanged;

    public EditorSession(Project project, ILogger? log = null)
    {
        _log = log ?? NullLogger.Instance;
        Project = project;
        Bus = new CommandBus(project);
        ActiveTextureSet = project.ActiveSets.First();
        ActiveLayer = ActiveTextureSet.Stack.Layers.LastOrDefault();
        Bus.Changed += OnChanged;
        Bus.Changed += set => { if (set.Kind != ChangeKind.Preview && !IsDirty) { IsDirty = true; FileStateChanged?.Invoke(); } };
        if (!project.Mesh.IsDefaultMesh) WatchMesh();
    }

    public static EditorSession CreateDefault(ILogger? log = null, MaterialWorkflow workflow = MaterialWorkflow.Metallic) => new(Project.CreateDefault(workflow: workflow), log);

    /// <summary>Opens a .spt file (document + mesh) into a new session. Call on the UI thread (the command bus belongs to the creating thread).</summary>
    public static EditorSession Open(string path, string meshCache, ILogger? log = null) => FromLoaded(path, Read(path, meshCache), log);

    /// <summary>Reads the file. Safe on any thread: no session, no command bus yet.</summary>
    public static LoadedProject Read(string path, string meshCache)
    {
        var warnings = new List<string>();
        var (project, paint) = ProjectFile.LoadWithPaint(path, meshCache, warnings);
        return new LoadedProject(project, paint.ToDictionary(p => p.Target), ProjectFile.LoadBakes(path)) { Warnings = warnings };
    }

    /// <summary>Creates the session for a project read with <see cref="Read"/>. On the UI thread.</summary>
    public static EditorSession FromLoaded(string path, LoadedProject loaded, ILogger? log = null)
    {
        var session = new EditorSession(loaded.Project, log) { FilePath = path };
        foreach (var (target, paint) in loaded.Paint) session._loadedPaint[target] = paint;
        foreach (var b in loaded.Bakes) session._loadedBake[b.Set] = b;
        foreach (var w in loaded.Warnings) session._log.LogWarning("Loading {Path}: {Warning}", path, w);
        return session;
    }

    /// <summary>Saves to <paramref name="path"/> (or the current file) and waits for it. The project takes the file name.</summary>
    public void Save(string? path = null)
    {
        var (write, sw) = BeginSave(path);
        write.GetAwaiter().GetResult();
        EndSave(sw);
    }
    /// <summary>Same, but only the snapshot runs on the caller's thread (UI); packing and writing run in the background.</summary>
    public async Task SaveAsync(string? path = null)
    {
        Status?.Invoke("Saving…");
        var (write, sw) = BeginSave(path);
        try { await write; }
        catch { MarkDirty(); throw; }
        EndSave(sw);
    }
    (Task Write, System.Diagnostics.Stopwatch Time) BeginSave(string? path)
    {
        path ??= FilePath ?? throw new InvalidOperationException("No file name yet. Use Save As.");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var write = Queue(ProjectFile.Snapshot(Project, CollectPaint(), CollectBakes()), path);
        _log.LogInformation("Saving {Path}: {Ms:0} ms on the UI thread", path, sw.Elapsed.TotalMilliseconds);
        FilePath = path;
        // Changes made while the file is written mark the project dirty again.
        IsDirty = false;
        FileStateChanged?.Invoke();
        return (write, sw);
    }
    void EndSave(System.Diagnostics.Stopwatch sw)
    {
        _log.LogInformation("Saved {Path} in {Ms:0} ms", FilePath, sw.Elapsed.TotalMilliseconds);
        Status?.Invoke($"Saved {System.IO.Path.GetFileName(FilePath)}");
        Saved?.Invoke();
    }
    /// <summary>For a recovered project: it belongs to the file it was copied from (null: never saved) and counts as unsaved.</summary>
    public void RestoreFile(string? file) { FilePath = file; MarkDirty(); FileStateChanged?.Invoke(); }
    /// <summary>Writes a recovery copy in the background, without changing the file name or the dirty flag.</summary>
    public async Task SaveRecoveryCopyAsync(string path)
    {
        await Queue(ProjectFile.Snapshot(Project, CollectPaint(), CollectBakes()), path);
        Saved?.Invoke();
    }
    /// <summary>All writes of this process, one after the other. Wait for it before the process ends.</summary>
    public static Task PendingWrites { get; private set; } = Task.CompletedTask;
    static Task Queue(ProjectSnapshot snapshot, string path)
    {
        var write = PendingWrites.ContinueWith(_ => ProjectFile.Write(snapshot, path), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        // A failed write must not fail the wait of the next one.
        PendingWrites = write.ContinueWith(_ => { }, TaskScheduler.Default);
        return write;
    }
    /// <summary>A save or recovery copy was written (it read back all paint and maps).</summary>
    public event Action? Saved;
    List<BakeData> CollectBakes() => (BakeProvider?.Invoke() ?? _loadedBake.Values).ToList();

    /// <summary>Painted pixels of all paint targets still in the document.</summary>
    List<PaintData> CollectPaint()
    {
        var live = Project.Descendants().Select(n => n.Id.Value).ToHashSet();
        return (PaintProvider?.Invoke() ?? LoadedPaint.Values).Where(p => live.Contains(p.Target)).ToList();
    }

    /// <summary>The selected shape or decal of the active object layer.</summary>
    public SurfaceObject? ActiveObject { get; private set; }

    public void SelectObject(SurfaceObject? obj)
    {
        if (obj == ActiveObject) return;
        if (obj?.Parent is Layer l && l != ActiveLayer) Select(l);
        ActiveObject = obj;
        SelectionChanged?.Invoke();
    }

    public void Select(Layer? layer)
    {
        if (layer == ActiveLayer) return;
        // A layer with one object stands for that object.
        ActiveObject = layer is ObjectLayer { Objects.Count: 1 } single ? single.Objects[0] : null;
        if (layer != null && Project.SetOf(layer) is { } set && set != ActiveTextureSet) ActiveTextureSet = set;
        ActiveLayer = layer;
        ActiveMask = null;
        SelectionChanged?.Invoke();
    }

    /// <summary>Shows a short message in the status bar.</summary>
    public void ReportStatus(string message) => Status?.Invoke(message);

    public void SelectMask(MaskEffect? mask)
    {
        if (mask == ActiveMask) return;
        if (mask?.Parent is Layer l && l != ActiveLayer) { ActiveLayer = l; if (Project.SetOf(l) is { } s) ActiveTextureSet = s; }
        ActiveMask = mask;
        SelectionChanged?.Invoke();
    }

    public void SelectTextureSet(TextureSet set)
    {
        if (set == ActiveTextureSet) return;
        ActiveTextureSet = set;
        ActiveObject = null;
        ActiveLayer = set.Stack.Layers.LastOrDefault();
        SelectionChanged?.Invoke();
    }

    void OnChanged(ChangeSet set)
    {
        foreach (var c in set.Changes)
        {
            // Another mesh: the stored maps belong to the old one.
            if (c is MeshReplaced) _loadedBake.Clear();
            if (c is MeshReplaced)
            {
                if (ActiveTextureSet.IsOrphaned || !Project.TextureSets.Contains(ActiveTextureSet))
                    SelectTextureSet(Project.ActiveSets.First());
                WatchMesh();
            }
            // Also when a group further up went away: the layer still has its parent, but is no longer in the document.
            else if (c is NodeRemoved { Node: Layer } && ActiveLayer != null && !InDocument(ActiveLayer)) Select(LastLayer());
            else if (c is NodeRemoved rm && rm.Node == ActiveMask) SelectMask(null);
            else if (c is NodeRemoved gone && gone.Node == ActiveObject) SelectObject(null);
            else if (c is NodeAdded { Node: SurfaceObject added } && set.Kind != ChangeKind.Undo) SelectObject(added);
            else if (c is NodeAdded { Node: Layer l } && set.Kind != ChangeKind.Undo) Select(l);
            else if (c is NodeAdded { Node: MaskEffect { Type.TypeId: "sp.mask.paint" } pm } && set.Kind != ChangeKind.Undo) SelectMask(pm);
        }
    }

    Layer? LastLayer() => ActiveTextureSet.Stack.Layers.LastOrDefault();
    bool InDocument(Layer layer)
    {
        Core.Document.Node n = layer;
        for (; n.Parent is { } parent; n = parent)
            if (parent is ILayerContainer c && !c.Layers.Contains(n)) return false;
        return n == Project;
    }

    // ---------- Mesh import ----------

    /// <summary>Loads a mesh file in the background, then replaces the model through the command bus.</summary>
    public async Task<bool> ImportMeshAsync(string path, string label = "Import Mesh", CommandOrigin origin = CommandOrigin.Ui)
    {
        if (!MeshImporter.IsSupported(path))
        {
            Status?.Invoke($"'{Path.GetFileName(path)}' is not a supported mesh. Use {string.Join(", ", MeshImporter.Extensions)}.");
            return false;
        }
        Status?.Invoke($"Loading {Path.GetFileName(path)}...");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var model = await Task.Run(() => MeshImporter.Load(path));
            Bus.Execute(new LoadMeshCommand(Project, model, label), origin);
            var tris = model.Parts.Sum(p => p.Indices.Length / 3);
            _log.LogInformation("{Label}: {File}, {Parts} parts, {Tris} triangles, {Slots} material slots in {Ms:0} ms",
                label, path, model.Parts.Count, tris, model.MaterialSlots.Count(), sw.Elapsed.TotalMilliseconds);
            Status?.Invoke($"{Path.GetFileName(path)}: {model.Parts.Count} parts, {tris:N0} triangles ({sw.Elapsed.TotalMilliseconds:0} ms)");
            return true;
        }
        catch (Exception e)
        {
            _log.LogError(e, "Mesh import failed: {Path}", path);
            Status?.Invoke($"Could not load {Path.GetFileName(path)}: {e.Message}");
            return false;
        }
    }

    /// <summary>Auto-reload: watches the mesh file of the project and reloads after it was saved (debounced).</summary>
    void WatchMesh()
    {
        var path = Project.Mesh.SourcePath;
        if (_watcher?.Path == path) return;
        _watcher?.Dispose();
        _watcher = path.Length > 0 && File.Exists(path)
            ? new MeshWatcher(path, () => Post(() => _ = ImportMeshAsync(path, "Reload Mesh", CommandOrigin.System)))
            : null;
    }

    public void Dispose() => _watcher?.Dispose();
}

/// <summary>Watches one file. Fires once the file is stable for 300 ms and can be opened (exporters write in steps).</summary>
sealed class MeshWatcher : IDisposable
{
    readonly FileSystemWatcher _fsw;
    readonly Timer _debounce;
    readonly Action _changed;
    public string Path { get; }

    public MeshWatcher(string path, Action changed)
    {
        Path = path;
        _changed = changed;
        _debounce = new Timer(_ => Fire());
        _fsw = new FileSystemWatcher(System.IO.Path.GetDirectoryName(path)!, System.IO.Path.GetFileName(path))
        { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
        _fsw.Changed += Poke; _fsw.Created += Poke; _fsw.Renamed += Poke;
        _fsw.EnableRaisingEvents = true;
    }

    void Poke(object? s, FileSystemEventArgs e) => _debounce.Change(300, Timeout.Infinite);

    void Fire()
    {
        try { using var _ = File.Open(Path, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (IOException) { _debounce.Change(300, Timeout.Infinite); return; } // still being written
        _changed();
    }

    public void Dispose() { _fsw.Dispose(); _debounce.Dispose(); }
}

/// <summary>A project read from disk, not yet in a session.</summary>
public sealed record LoadedProject(Project Project, IReadOnlyDictionary<Guid, PaintData> Paint, IReadOnlyList<BakeData> Bakes)
{
    /// <summary>Parts of the file that could not be read and were skipped.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
