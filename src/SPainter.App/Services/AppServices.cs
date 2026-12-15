using SPainter.Core.Config;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Serilog;
using SPainter.Application;
using SPainter.Application.Library;
using SPainter.Core.Imaging;
using SPainter.Core.Document;
using SPainter.Core.Geometry;
using SPainter.Engine;
using SPainter.Gpu;
using SPainter.Rendering;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace SPainter.App.Services;

/// <summary>Composition root: logging, session, GPU context. Created once at startup.</summary>
public static class AppServices
{
    public static string DataDir { get; } = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "SPainter");
    public static ILoggerFactory Logging { get; private set; } = null!;
    public static UiLogSink UiLog { get; } = new();
    public static EditorSession Session { get; private set; } = null!;
    public static string RecoveryFile => Path.Combine(DataDir, "autosave", "recovery.spt");
    static string RunningMarker => Path.Combine(DataDir, "autosave", "running");
    /// <summary>True when the last run did not end cleanly and left a recovery file.</summary>
    public static bool CrashRecoveryAvailable { get; private set; }
    public static event Action<EditorSession>? SessionReplaced;
    /// <summary>The open project follows the other material workflow now (switched, undone or another project).</summary>
    public static event Action? WorkflowChanged;
    static void WireWorkflow()
    {
        var session = Session;
        void Sync()
        {
            var specular = session.Project.Workflow == MaterialWorkflow.Specular;
            if (session != Session || Brush.IsSpecular == specular) return;
            Brush.IsSpecular = specular;
            WorkflowChanged?.Invoke();
        }
        session.Bus.Changed += _ => Sync();
        Sync();
    }
    static System.Threading.Timer? _autosave;
    public static GpuContext? Gpu { get; private set; }
    /// <summary>The live 3D viewport (camera, settings, offscreen render). Null until it has initialized.</summary>
    public static Viewport.ViewportControl? Viewport
    {
        get => _viewport;
        set { _viewport = value; if (value != null) GpuReady?.Invoke(); }
    }
    static Viewport.ViewportControl? _viewport;
    /// <summary>The 2D UV view beside the 3D view.</summary>
    public static Viewport.ViewportControl? UvView { get; set; }

    /// <summary>Another part of the app (bake panel) asks both viewports to show a channel or bake map.</summary>
    public static event Action<SPainter.Rendering.ViewMode>? ViewRequested;
    public static void RequestView(SPainter.Rendering.ViewMode mode) => ViewRequested?.Invoke(mode);
    /// <summary>A bake is running (the window locks, the views show the bake result).</summary>
    public static bool IsBaking { get; private set; }
    public static event Action<bool>? BakeActiveChanged;
    public static event Action? BakeProgressChanged;
    /// <summary>Raised when the viewport (and with it the GPU) is ready. GPU thumbnails wait for it.</summary>
    public static event Action? GpuReady;
    /// <summary>The brush and paint tool (shared by the brush panel and the viewport).</summary>
    public static ViewModels.BrushToolViewModel Brush { get; } = new();
    /// <summary>Library index behind the shelf (created after the library folders exist).</summary>
    public static LibraryIndex Library { get; private set; } = null!;
    public static EnvironmentCatalog Environments { get; private set; } = null!;

    static ModelData? _previewMesh;
    static bool _previewTried;

    /// <summary>The shipped default mesh (Preview\PreviewBall.obj next to the exe). Loaded once; null = sphere.</summary>
    static ModelData? LoadPreviewMesh()
    {
        if (_previewTried) return _previewMesh;
        _previewTried = true;
        var file = Path.Combine(AppContext.BaseDirectory, "Preview", "PreviewBall.obj");
        try
        {
            if (File.Exists(file)) _previewMesh = new ModelData { SourcePath = "", Parts = SPainter.IO.Mesh.MeshImporter.Load(file).Parts };
        }
        catch (Exception e) { Log<EditorSession>().LogWarning(e, "Preview mesh not loaded, using the sphere"); }
        return _previewMesh;
    }

    public static void Init()
    {
        var logDir = Path.Combine(DataDir, "logs");
        Directory.CreateDirectory(logDir);
        var serilog = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(Path.Combine(logDir, "spainter-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 10)
            .CreateLogger();
        Logging = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Debug).AddSerilog(serilog, dispose: true).AddProvider(UiLog));
        Directory.CreateDirectory(Path.GetDirectoryName(RecoveryFile)!);
        CrashRecoveryAvailable = File.Exists(RunningMarker) && File.Exists(RecoveryFile);
        File.WriteAllText(RunningMarker, Environment.ProcessId.ToString());
        ModelData.DefaultProvider = LoadPreviewMesh;
        SPainter.Export.Exporter.BitDepth = AppState.Current.ExportBits;
        Session = EditorSession.CreateDefault(Log<EditorSession>());
        ApplyUndoSteps();
        Session.Post = a => Avalonia.Threading.Dispatcher.UIThread.Post(a);
        WirePaint();
        WireRecent();
        WireWorkflow();
        // Autosave: a recovery copy every 2 minutes while there are unsaved changes (on the UI thread, document owner).
        _autosave = new System.Threading.Timer(_ => Avalonia.Threading.Dispatcher.UIThread.Post(Autosave), null, TimeSpan.FromMinutes(AppConfig.Behavior.App.AutosaveMinutes), TimeSpan.FromMinutes(AppConfig.Behavior.App.AutosaveMinutes));
        LibraryPaths.EnsureCreated();
        Environments = new EnvironmentCatalog(LibraryPaths.BuiltInHdri, LibraryPaths.Hdri);
        Library = new LibraryIndex();
        Log<EnvironmentCatalog>().LogInformation("Environments: {Names} (shipped {BuiltIn}, user {User})",
            string.Join(", ", Environments.Entries.Select(e => e.Name)), LibraryPaths.BuiltInHdri, LibraryPaths.Hdri);
    }

    public static ILogger Log<T>() => Logging.CreateLogger<T>();

    /// <summary>Switches to another project (new or opened). Views rebuild from the new session.</summary>
    public static void ReplaceSession(EditorSession session)
    {
        session.Post = a => Avalonia.Threading.Dispatcher.UIThread.Post(a);
        var old = Session;
        Session = session;
        ApplyUndoSteps();
        Gpu?.Engine.ResetPaint();
        Gpu?.ResetBake();
        _bakeCache.Clear();
        WirePaint();
        WireRecent();
        WireWorkflow();
        SessionReplaced?.Invoke(session);
        old.Dispose();
        TrimMemory();
    }

    /// <summary>
    /// Gives the memory of big one-off work (save, open, export, bake) back to Windows. Without it the GC keeps the freed
    /// readback buffers committed until the next large allocation, often hundreds of MB.
    /// </summary>
    public static void TrimMemory() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }, Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>Opened and saved projects go to File > Open Recent (also when MCP opens or saves). Not the recovery copy.</summary>
    static void WireRecent()
    {
        var s = Session;
        void Add() { if (s.FilePath is { } f && !string.Equals(Path.GetFullPath(f), Path.GetFullPath(RecoveryFile), StringComparison.OrdinalIgnoreCase)) AppState.AddRecent(f); }
        Add();
        s.FileStateChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(Add);
        // Everything is on disk: an older recovery copy must not be offered after a killed or hung run.
        s.Saved += () => { if (!s.IsDirty) DeleteRecovery(); };
        s.Saved += () => ProjectPreviews.Capture(s);
    }

    /// <summary>Connects the session (document, file) with the GPU paint store: loading feeds it, saving reads it back.</summary>
    static void WirePaint()
    {
        var session = Session;
        session.PaintProvider = () => Gpu == null ? session.LoadedPaint.Values
            : Gpu.Engine.ExportPaint(session.Project.Descendants().Select(n => n.Id)).Select(b => new SPainter.IO.ProjectFiles.PaintData(b.Target.Value, b.Size, b.IsMask, b.Textures))
                .Concat(session.LoadedPaint.Values.Where(p => !Gpu.Engine.HasPaint(new SPainter.Core.Document.EntityId(p.Target)))).ToList();
        session.BakeProvider = () => Gpu == null ? session.LoadedBake.Values : CollectBakes(session, Gpu);
        session.SelectionChanged += () => Brush.UpdateTarget(session.PaintTarget);
        session.Saved += TrimMemory;
        Brush.UpdateTarget(session.PaintTarget);
        if (Gpu != null) Gpu.Engine.PaintSource = PaintSource;
        if (Gpu != null) Gpu.Engine.BakeSource = BakeSource;
        if (Gpu != null) Gpu.Engine.PreviewLimit = AppState.Current.PreviewSize;
    }

    internal static SPainter.Engine.PaintBlob? PaintSource(SPainter.Core.Document.EntityId id) =>
        Session.TakePaint(id.Value) is { } p ? new SPainter.Engine.PaintBlob(id, p.Size, p.IsMask, p.Textures) : null;

    // ---------- Baked maps in the project file ----------

    // Packing takes a moment, so it happens once per bake and set (autosave reuses it).
    static readonly Dictionary<string, (long Stamp, SPainter.IO.ProjectFiles.BakeData Data)> _bakeCache = [];
    static long _restored;

    static List<SPainter.IO.ProjectFiles.BakeData> CollectBakes(EditorSession session, GpuContext gpu)
    {
        var result = new List<SPainter.IO.ProjectFiles.BakeData>();
        var settings = System.Text.Json.JsonSerializer.Serialize(gpu.AppliedBake);
        var bits = AppConfig.Behavior.Bake;
        foreach (var set in session.Project.ActiveSets)
        {
            if (gpu.Engine.BakeStamp(set) is not { } stamp)
            {
                if (session.LoadedBake.TryGetValue(set.Name, out var untouched)) result.Add(untouched);
                continue;
            }
            if (!_bakeCache.TryGetValue(set.Name, out var cached) || cached.Stamp != stamp)
            {
                var bake = gpu.Engine.ExportBake(set)!;
                var size = bake.Size;
                int colorBits = AppState.Current.CacheColorBits is > 0 and var c ? c : bits.StoredColorBits;
                int monoBits = AppState.Current.CacheMonoBits is > 0 and var m ? m : bits.StoredMonoBits;
                _bakeCache[set.Name] = cached = (stamp, new(set.Name, size, bake.CurvatureGain, settings,
                    () => SPainter.IO.ProjectFiles.BakeCodec.Encode(size, bake.Maps, colorBits, monoBits)));
            }
            result.Add(cached.Data);
        }
        return result;
    }

    static SPainter.Engine.BakedSet? BakeSource(SPainter.Core.Document.TextureSet set, int size)
    {
        if (Session.TakeBake(set.Name) is not { } data) return null;
        try
        {
            var maps = SPainter.IO.ProjectFiles.BakeCodec.Decode(data.Size, data.Maps);
            var stamp = --_restored; // negative: never collides with a fresh bake
            _bakeCache[set.Name] = (stamp, data);
            if (System.Text.Json.JsonSerializer.Deserialize<SPainter.Core.Document.BakeValues>(data.Settings) is { } values) Gpu?.RestoreBakeSettings(values);
            return new(data.Size, data.CurvatureGain, maps, stamp);
        }
        catch (Exception e)
        {
            Log<EditorSession>().LogWarning(e, "Stored mesh maps of {Set} could not be read", set.Name);
            return null;
        }
    }

    static async void Autosave()
    {
        if (!Session.IsDirty || !EditorSession.PendingWrites.IsCompleted) return;
        var origin = Session.FilePath;
        try { await Session.SaveRecoveryCopyAsync(RecoveryFile); File.WriteAllText(RecoveryOriginFile, origin ?? ""); Log<EditorSession>().LogInformation("Recovery copy written"); }
        catch (Exception e) { Log<EditorSession>().LogWarning(e, "Autosave failed"); }
    }

    static string ThumbnailDir => Path.Combine(DataDir, "thumbs");
    /// <summary>What "Clear Cache" removes: baked mesh maps and thumbnails. Everything in there is rebuilt when needed.</summary>
    public static long CacheBytes => SPainter.IO.ProjectFiles.BakeCache.Bytes
        + (Directory.Exists(ThumbnailDir) ? new DirectoryInfo(ThumbnailDir).EnumerateFiles().Sum(f => f.Length) : 0);
    /// <summary>After the setting changed: the engine resizes the maps when the views draw again.</summary>
    public static void ApplyUndoSteps() => Session.Bus.UndoLimit = AppState.Current.UndoSteps is > 0 and var n ? n : AppConfig.Limits.History.UndoSteps;
    public static void ApplyPreviewSize() => Gpu?.SetPreviewLimit(AppState.Current.PreviewSize);
    public static void ClearCache()
    {
        SPainter.IO.ProjectFiles.BakeCache.Clear();
        if (!Directory.Exists(ThumbnailDir)) return;
        foreach (var file in Directory.EnumerateFiles(ThumbnailDir))
            try { File.Delete(file); } catch (IOException) { }
    }

    /// <summary>Holds the path of the project the recovery copy was made from.</summary>
    static string RecoveryOriginFile => RecoveryFile + ".origin";
    public static string? RecoveryOrigin => File.Exists(RecoveryOriginFile) && File.ReadAllText(RecoveryOriginFile) is { Length: > 0 } path ? path : null;
    public static void DeleteRecovery()
    {
        try { File.Delete(RecoveryFile); File.Delete(RecoveryOriginFile); } catch (IOException) { }
    }

    /// <summary>Clean exit: no recovery needed next time.</summary>
    static void ClearRecovery()
    {
        DeleteRecovery();
        try { File.Delete(RunningMarker); } catch (IOException) { }
    }

    /// <summary>Creates the GPU context on first use, on the compositor's adapter.</summary>
    public static GpuContext EnsureGpu(byte[]? compositorLuid)
    {
        if (Gpu != null) return Gpu;
#if DEBUG
        const bool debug = true;
#else
        const bool debug = false;
#endif
        var env = Environments.Find(System.Environment.GetEnvironmentVariable("SPAINTER_ENV") ?? ViewportPrefs.Current.Environment ?? AppConfig.Limits.Environment.DefaultSky) ?? Environments.Entries[0];
        Gpu = new GpuContext(compositorLuid, debug && System.Environment.GetEnvironmentVariable("SPAINTER_GPU_DEBUG") == "1", Logging, env);
        Gpu.Engine.PaintSource = PaintSource;
        Gpu.Engine.BakeSource = BakeSource;
        Gpu.Engine.PreviewLimit = AppState.Current.PreviewSize;
        Gpu.BakeActiveChanged += active => { IsBaking = active; if (!active) { Session.MarkDirty(); TrimMemory(); } BakeActiveChanged?.Invoke(active); };
        Gpu.BakeProgressChanged += () => BakeProgressChanged?.Invoke();
        Gpu.Engine.ImageLoader = path =>
        {
            if (!File.Exists(path)) return null;
            var img = SPainter.IO.Images.ImageFile.LoadRgba(path);
            return (img.Width, img.Height, img.Pixels);
        };
        return Gpu;
    }

    public static void Shutdown()
    {
        try { McpService.StopAsync().Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        _autosave?.Dispose();
        EditorSession.PendingWrites.Wait();
        ClearRecovery();
        Gpu?.Dispose();
        Environments.Dispose();
        Logging.Dispose();
    }
}

/// <summary>Device, shaders, shared resources (environment, default mesh). One per process.</summary>
public sealed class GpuContext : IDisposable
{
    public GpuDevice Device { get; }
    public ShaderLibrary Shaders { get; }
    public SharedTextureBridge Bridge { get; }
    public MaterialEngine Engine { get; }
    public EnvironmentLight Environment { get; private set; }
    readonly IDisposable? _sourceOwner;
    readonly ILoggerFactory _logs;
    public event Action? ResourcesChanged;

    public GpuContext(byte[]? luid, bool debug, ILoggerFactory logs, EnvironmentEntry environment)
    {
        _logs = logs;
        Device = new GpuDevice(luid, debug, logs.CreateLogger<GpuDevice>());
        var dir = DirectoryShaderSource.FindRepoShaders();
        IShaderSource source = dir != null ? new DirectoryShaderSource(dir) : new EmbeddedShaderSource(typeof(ViewportRenderer).Assembly);
        _sourceOwner = source as IDisposable;
        Shaders = new ShaderLibrary(source, logs.CreateLogger<ShaderLibrary>());
        Shaders.Reloaded += _ => ResourcesChanged?.Invoke();
        logs.CreateLogger<GpuContext>().LogInformation("Shaders from {Source}", dir ?? "embedded resources");
        Bridge = new SharedTextureBridge(Device);
        Engine = new MaterialEngine(Device, Shaders, logs.CreateLogger<MaterialEngine>());
        var img = Decode(environment);
        Environment = new EnvironmentLight(Device, Shaders, environment.Name, img.Pixels, img.Width, img.Height);
    }

    public string EnvironmentName => Environment.Name;
    public void SetPreviewLimit(int size) { Engine.PreviewLimit = size; ResourcesChanged?.Invoke(); }
    string? _lastEngineError;
    string _highPolyPath = "";
    SPainter.Core.Geometry.ModelData? _highPolyModel;
    Task? _highPolyLoad;
    BakeValues? _bakeApplied;
    bool _bakeRequested, _pumping;

    /// <summary>The bake settings the maps were (or are being) baked with. Null before the first bake.</summary>
    public BakeValues? AppliedBake => _bakeApplied;
    /// <summary>A bake is waiting for the high poly or running.</summary>
    public bool BakeBusy => _bakeRequested || Engine.IsBaking || _highPolyLoad is { IsCompleted: false };
    /// <summary>Raised when a bake starts (true) and ends (false). The UI locks and shows the result while it runs.</summary>
    public event Action<bool>? BakeActiveChanged;
    /// <summary>Raised after every bake step.</summary>
    public event Action? BakeProgressChanged;

    /// <summary>The settings the maps of an opened project were baked with, so the outdated hint stays right.</summary>
    public void RestoreBakeSettings(BakeValues values) { if (_bakeApplied == null) Apply(values); }

    /// <summary>Forgets what was baked (another project was opened). The next sync takes the new project's settings.</summary>
    public void ResetBake() { _bakeApplied = null; _bakeRequested = false; }

    /// <summary>True when the mesh maps are missing or incomplete, or the bake settings changed since the last bake.</summary>
    public bool BakeOutdated(Project project) =>
        (_bakeApplied != null && project.Bake.Values != _bakeApplied) || Engine.NeedsBake(project.ActiveSets);

    /// <summary>Starts a bake with the project's current settings. This is the only way a bake starts.</summary>
    public void StartBake(Project project)
    {
        if (BakeBusy) return;
        Apply(project.Bake.Values);
        _bakeRequested = true;
        ResourcesChanged?.Invoke();
    }

    void Apply(BakeValues v)
    {
        _bakeApplied = v;
        var eb = Engine.Bake;
        eb.AoSamples = v.AoSamples; eb.AoDistance = v.AoDistance; eb.AoBias = v.AoBias; eb.AoUniform = v.AoUniform; eb.IgnoreBackfaces = v.IgnoreBackfaces;
        eb.CurvatureRadius = v.CurvatureRadius; eb.CurvatureGain = v.CurvatureGain; eb.Smooth = v.Smooth;
    }

    /// <summary>Starts a requested bake. The high poly loads in the background first.</summary>
    void SyncBake(Project project)
    {
        if (!_bakeRequested) return;
        var b = _bakeApplied!;
        if (b.HighPoly != _highPolyPath)
        {
            _highPolyPath = b.HighPoly;
            _highPolyModel = null;
            if (b.HighPoly.Length > 0 && File.Exists(b.HighPoly))
            {
                var path = b.HighPoly;
                var log = _logs.CreateLogger<GpuContext>();
                _highPolyLoad = Task.Run(() => SPainter.IO.Mesh.MeshImporter.Load(path)).ContinueWith(t => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (path != _highPolyPath) return;
                    if (t.IsFaulted) { _bakeRequested = false; _highPolyPath = ""; log.LogError(t.Exception, "High poly could not be loaded: {Path}", path); AppServices.Session.ReportStatus($"High poly could not be loaded: {t.Exception?.InnerException?.Message}"); return; }
                    _highPolyModel = t.Result;
                    ResourcesChanged?.Invoke();
                }));
            }
        }
        Engine.HighPoly = _highPolyModel == null ? null : new HighPolyBake(_highPolyModel, b.Front, b.Rear, b.AoSamples, b.AoDistance);
        if (HighPolyPending()) return;
        _bakeRequested = false;
        Engine.StartBake(project.ActiveSets);
    }

    /// <summary>Runs the queued bake one step per UI tick (below input and paint priority), so the app stays responsive and shows the progress.</summary>
    void EnsurePump()
    {
        if (_pumping) return;
        _pumping = true;
        BakeActiveChanged?.Invoke(true);
        Avalonia.Threading.Dispatcher.UIThread.Post(PumpTick, Avalonia.Threading.DispatcherPriority.Background);
    }

    void PumpTick()
    {
        var more = false;
        try { more = Engine.PumpBake(); }
        catch (Exception e) { _logs.CreateLogger<GpuContext>().LogError(e, "Bake step failed"); Engine.CancelBake(); }
        BakeProgressChanged?.Invoke();
        ResourcesChanged?.Invoke(); // the viewport shows the maps filling up
        if (more)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(PumpTick, Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        _pumping = false;
        BakeActiveChanged?.Invoke(false);
        ResourcesChanged?.Invoke();
    }

    /// <summary>Stops the running bake. The maps stay partly filled; the project shows the "bake needed" hint.</summary>
    public void CancelBake() { _bakeRequested = false; Engine.CancelBake(); }

    bool HighPolyPending() => _bakeApplied is { HighPoly.Length: > 0 } b && File.Exists(b.HighPoly) && (_highPolyPath != b.HighPoly || _highPolyModel == null);

    /// <summary>Brings the GPU model and all texture set maps up to date and lists what the viewport draws.</summary>
    public IReadOnlyList<DrawItem> BuildDraws(Project project)
    {
        Engine.SetModel(project.Mesh.Model);
        SyncBake(project);
        Engine.Retain(project.ActiveSets);
        Engine.ParkRemovedPaint(project);
        var maps = new Dictionary<string, MaterialMaps>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in project.ActiveSets)
        {
            try { maps[set.Name] = Engine.Update(set)?.Maps ?? MaterialMaps.Empty; }
            catch (Exception e)
            {
                // A shader error must not stop the viewport: show constant material until it is fixed (hot reload).
                if (_lastEngineError != e.Message) _logs.CreateLogger<GpuContext>().LogError(e, "Material engine failed for {Set}", set.Name);
                _lastEngineError = e.Message;
                maps[set.Name] = MaterialMaps.Empty;
            }
        }
        if (Engine.IsBaking) EnsurePump();
        var draws = new List<DrawItem>();
        var model = Engine.Model!;
        foreach (var part in model.Parts)
        {
            var node = project.Mesh.Parts.FirstOrDefault(p => p.Name == part.Source.Name);
            if (node is { Visible: false }) continue;
            foreach (var sub in part.Source.SubmeshesOrAll)
                draws.Add(new DrawItem(part, sub, maps.GetValueOrDefault(sub.Material, MaterialMaps.Empty)));
        }
        return draws;
    }

    /// <summary>Shadow data for the viewport (ground texture and TLAS). Null when off or on error.</summary>
    public GroundInfo? Ground(ViewportSettings settings)
    {
        if (!settings.SunEnabled && !settings.ShadowCatcher) return null;
        try { return Engine.Ground(settings.ToSun, settings.SunSoftness); }
        catch (Exception e)
        {
            if (_lastEngineError != e.Message) _logs.CreateLogger<GpuContext>().LogError(e, "Ground shadow failed");
            _lastEngineError = e.Message;
            return null;
        }
    }

    /// <summary>Switches the IBL. HDR files are decoded off the UI thread; the GPU work runs on the caller (UI) thread.</summary>
    public async Task SetEnvironmentAsync(EnvironmentEntry entry)
    {
        if (entry.Name == Environment.Name) return;
        var log = _logs.CreateLogger<GpuContext>();
        ImageRgba32F img;
        try
        {
            img = await Task.Run(() => Decode(entry));
        }
        catch (Exception e)
        {
            log.LogError(e, "HDRI {Path} could not be loaded", entry.Path);
            return;
        }
        var old = Environment;
        Environment = new EnvironmentLight(Device, Shaders, entry.Name, img.Pixels, img.Width, img.Height);
        Device.Queue.Flush();
        old.Dispose();
        log.LogInformation("Environment {Name} ({W}x{H})", entry.Name, img.Width, img.Height);
        ResourcesChanged?.Invoke();
    }

    /// <summary>Equirect width used for IBL. The source cube is 512, so more detail is not visible.</summary>
    static readonly int MaxEquirectWidth = AppConfig.Limits.Environment.MaxHdriWidth;

    static ImageRgba32F Decode(EnvironmentEntry entry) => entry.Path is { } path
        ? RadianceHdr.Load(path, MaxEquirectWidth)
        : new ImageRgba32F(1024, 512, EnvironmentPresets.Create(entry.Name));

    public void Dispose()
    {
        Device.Queue.Flush();
        Environment.Dispose(); Engine.Dispose(); Bridge.Dispose();
        _sourceOwner?.Dispose();
        Device.Dispose();
    }
}

/// <summary>Keeps the last log entries for the in-app Log panel.</summary>
public sealed class UiLogSink : ILoggerProvider
{
    public ObservableCollection<string> Entries { get; } = [];
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName.Split('.').Last());
    public void Dispose() { }

    void Add(string line) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        Entries.Insert(0, line);
        while (Entries.Count > 500) Entries.RemoveAt(Entries.Count - 1);
    });

    sealed class Logger(UiLogSink sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var lvl = logLevel switch { LogLevel.Warning => "WRN", LogLevel.Error => "ERR", LogLevel.Critical => "CRT", _ => "INF" };
            sink.Add($"{DateTime.Now:HH:mm:ss} {lvl} {category}: {formatter(state, exception)}{(exception != null ? " — " + exception.Message : "")}");
        }
    }
}
