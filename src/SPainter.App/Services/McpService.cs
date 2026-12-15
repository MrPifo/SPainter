using System.Text.Json;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SPainter.Application;
using SPainter.Mcp;
using SPainter.Rendering;

namespace SPainter.App.Services;

/// <summary>Connects the MCP tools to the running app (UI thread, viewport, GPU).</summary>
sealed class AppBridge : IAppBridge
{
    public EditorSession Session => AppServices.Session;
    public Task<T> OnUi<T>(Func<T> work) => Dispatcher.UIThread.InvokeAsync(work).GetTask();
    public Task<T> OnUiAsync<T>(Func<Task<T>> work) => Dispatcher.UIThread.InvokeAsync(work);
    public void ReplaceSession(EditorSession session) => AppServices.ReplaceSession(session);
    public string MeshCacheDir => Path.Combine(AppServices.DataDir, "meshes");
    public byte[]? RenderPng(int width, int height) => AppServices.Viewport?.RenderPng(width, height);
    public byte[]? RenderUvPng(int width, int height) => (AppServices.UvView ?? AppServices.Viewport)?.RenderPng(width, height, uv: true);
    public ViewportSettings? Viewport => AppServices.Viewport?.Settings;
    public OrbitCamera? Camera => AppServices.Viewport?.Camera;
    public void RequestFrame() => Dispatcher.UIThread.Post(() => AppServices.Viewport?.RequestFrame());
    public void FrameModel() => Dispatcher.UIThread.Post(() => AppServices.Viewport?.FrameModel());
    public IReadOnlyList<string> Environments => AppServices.Environments.Entries.Select(e => e.Name).ToList();
    public SPainter.Engine.MaterialEngine? Engine => AppServices.Gpu?.Engine;

    public string PaintStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase) =>
        AppServices.Viewport?.ScriptStroke(points, erase) ?? "The viewport is not ready yet.";

    public (System.Numerics.Vector3 Position, System.Numerics.Vector3 Normal, string? Set)? PickSurface(float x, float y) => AppServices.Viewport?.PickSurface(x, y);
    public SPainter.Core.Document.PaintLayer? ApplyObjects(SPainter.Core.Document.ObjectLayer layer) => ViewModels.ObjectActions.Apply(AppServices.Session, layer);

    public (string File, float Stretch) RenderText(string text) => TextStamp.Render(text);

    public string PaintUvStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase) =>
        AppServices.Viewport?.ScriptUvStroke(points, erase) ?? "The viewport is not ready yet.";

    public string CloneStroke(float fromX, float fromY, IReadOnlyList<(float X, float Y, float Pressure)> points) =>
        AppServices.Viewport?.ScriptClone(fromX, fromY, points) ?? "The viewport is not ready yet.";
    public void SetStencil(string path, float scale, float x, float y)
    {
        var b = AppServices.Brush;
        (b.Stencil, b.StencilScale, b.StencilX, b.StencilY) = (path, scale, x, y);
    }

    public string SmudgeStroke(IReadOnlyList<(float X, float Y, float Pressure)> points)
    {
        if (AppServices.Viewport is not { } view) return "The viewport is not ready yet.";
        var tool = AppServices.Brush.Tool;
        AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Smudge;
        try { return view.ScriptStroke(points, false); }
        finally { AppServices.Brush.Tool = tool; }
    }

    public string Spray(IReadOnlyList<(float X, float Y)> points) => AppServices.Viewport?.ScriptSpray(points) ?? "The viewport is not ready yet.";

    public void StartBake() => AppServices.Gpu?.StartBake(AppServices.Session.Project);

    public bool BakeBusy
    {
        get
        {
            // Drives the sync (BuildDraws starts the high-poly load), then reports whether it is still pending.
            AppServices.Viewport?.RenderPng(16, 16);
            return AppServices.Gpu?.BakeBusy ?? false;
        }
    }

    public string PaintFill(float x, float y) => AppServices.Viewport?.ScriptFill(x, y) ?? "The viewport is not ready yet.";

    static readonly JsonSerializerOptions BrushJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public string BrushJson()
    {
        var b = AppServices.Brush;
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(b.ToSettings(), BrushJsonOptions))!.AsObject();
        node["particles"] = b.Particles; node["particleAmount"] = b.ParticleAmount; node["particleGravity"] = b.ParticleGravity; node["particleLength"] = b.ParticleLength;
        node["symmetry"] = b.Symmetry; node["fillMode"] = b.Fill; node["tool"] = b.CurrentTool.ToString();
        return node.ToJsonString();
    }

    public SPainter.Application.Library.LibraryIndex Library => AppServices.Library;

    public void SetBrush(string json)
    {
        var b = AppServices.Brush;
        var changes = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject ?? throw new ModelContextProtocol.McpException("Expected a JSON object.");
        // A preset loads first; other keys then change it.
        if ((string?)changes["preset"] is { } preset) { b.Preset = preset; changes.Remove("preset"); if (changes.Count == 0) return; }
        var merged = System.Text.Json.Nodes.JsonNode.Parse(BrushJson())!.AsObject();
        foreach (var (k, v) in changes) merged[k] = v?.DeepClone();
        var s = JsonSerializer.Deserialize<SPainter.Application.Painting.BrushSettings>(merged.ToJsonString(), BrushJsonOptions)!;
        b.Size = s.Size; b.Hardness = s.Hardness; b.Flow = s.Flow; b.Opacity = s.Opacity; b.Spacing = s.Spacing; b.SizeJitter = s.SizeJitter; b.AngleJitter = s.AngleJitter * 180;
        b.Smoothing = s.Smoothing; b.PressureSize = s.PressureSize; b.PressureFlow = s.PressureFlow; b.Occlusion = s.Occlusion; b.FollowStroke = s.FollowStroke;
        b.Alpha = s.Alpha.Length == 0 ? ViewModels.BrushToolViewModel.RoundAlpha : s.Alpha;
        b.ColorHex = s.Color; b.Roughness = s.Roughness; b.Metallic = s.Metallic; b.HeightValue = s.Height; b.EmissionHex = s.Emission; b.SpecularHex = s.Specular;
        b.UseColor = s.UseColor; b.UseRoughness = s.UseRoughness; b.UseMetallic = s.UseMetallic; b.UseHeight = s.UseHeight; b.UseEmission = s.UseEmission;
        // Kind first: it sets its own amount, gravity and length, which explicit values then replace.
        if ((string?)changes["particles"] is { } kind) b.Particles = kind;
        if (changes["particleAmount"] is { } amount) b.ParticleAmount = (double)amount;
        if (changes["particleGravity"] is { } gravity) b.ParticleGravity = (double)gravity;
        if (changes["particleLength"] is { } length) b.ParticleLength = (double)length;
        if ((string?)merged["symmetry"] is { } sym) b.Symmetry = sym;
        if ((string?)merged["fillMode"] is { } fm) b.Fill = fm;
    }

    public async Task<bool> SetEnvironmentAsync(string name)
    {
        if (AppServices.Environments.Find(name) is not { } entry || AppServices.Gpu is not { } gpu) return false;
        await gpu.SetEnvironmentAsync(entry);
        AppServices.Viewport?.RequestFrame();
        return true;
    }

    public string SetLighting(bool? sun, float? sunIntensity, float? sunAzimuthDegrees, float? exposure, string? tonemapper, bool? shadowCatcher, bool? ao)
    {
        string? tone = null;
        if (tonemapper != null)
            tone = Enum.TryParse<SPainter.Rendering.Tonemapper>(tonemapper, true, out var t) ? t.ToString()
                : throw new ArgumentException($"Unknown tonemapper '{tonemapper}'. Use: {string.Join(", ", Enum.GetNames<SPainter.Rendering.Tonemapper>())}.");
        ViewportPrefs.ChangeOutside(p =>
        {
            p.SunEnabled = sun ?? p.SunEnabled; p.SunIntensity = sunIntensity ?? p.SunIntensity;
            p.SunAzimuth = sunAzimuthDegrees is { } deg ? (deg % 360 + 360) % 360 * MathF.PI / 180 : p.SunAzimuth;
            p.Exposure = exposure ?? p.Exposure; p.Tonemapper = tone ?? p.Tonemapper;
            p.ShadowCatcher = shadowCatcher ?? p.ShadowCatcher; p.AoEnabled = ao ?? p.AoEnabled;
        });
        AppServices.Viewport?.RequestFrame();
        var c = ViewportPrefs.Current;
        return $"Sun {(c.SunEnabled ? "on" : "off")}, intensity {c.SunIntensity:0.##}, azimuth {c.SunAzimuth * 180 / MathF.PI:0}°, exposure {c.Exposure:0.##}, tonemapper {c.Tonemapper}, shadow catcher {(c.ShadowCatcher ? "on" : "off")}, AO {(c.AoEnabled ? "on" : "off")}";
    }
}

/// <summary>Starts and stops the in-app MCP server. Off by default; the choice is remembered in settings.json.</summary>
public static class McpService
{
    static McpHost? _host;
    static readonly string SettingsFile = Path.Combine(AppServices.DataDir, "settings.json");
    public static bool IsRunning => _host != null;
    public static string? Url => _host?.Url;
    public static string Token => McpHost.LoadOrCreateToken(AppServices.DataDir);
    public static event Action? Changed;

    public static bool WantedAtStartup
    {
        get
        {
            try { return File.Exists(SettingsFile) && JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement.TryGetProperty("mcpEnabled", out var v) && v.GetBoolean(); }
            catch (Exception) { return false; }
        }
    }

    public static async Task<string> SetEnabledAsync(bool enabled)
    {
        try
        {
            if (enabled && _host == null) _host = await McpHost.StartAsync(new AppBridge(), Token, AppServices.Logging, McpHost.DefaultPort);
            else if (!enabled && _host != null) { await _host.DisposeAsync(); _host = null; }
            // Test runs (SPAINTER_MCP=1) do not change the user's setting. Other keys (updateUrl, ...) stay.
            if (Environment.GetEnvironmentVariable("SPAINTER_MCP") != "1")
            {
                var settings = File.Exists(SettingsFile) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsFile)) as System.Text.Json.Nodes.JsonObject ?? [] : [];
                settings["mcpEnabled"] = enabled;
                File.WriteAllText(SettingsFile, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            return enabled ? $"MCP server on {Url}. Copy the Claude config from Help." : "MCP server stopped.";
        }
        catch (Exception e)
        {
            AppServices.Log<AppBridge>().LogError(e, "MCP server failed");
            _host = null;
            return $"MCP server could not start: {e.Message}";
        }
        finally { Changed?.Invoke(); }
    }

    /// <summary>JSON for Claude's MCP config (works also when the server is off).</summary>
    public static string ClaudeConfig() =>
        System.Text.Json.JsonSerializer.Serialize(new { mcpServers = new { spainter = new { type = "http", url = $"http://127.0.0.1:{McpHost.DefaultPort}/mcp", headers = new { Authorization = "Bearer " + Token } } } });

    public static async Task StopAsync() { if (_host != null) { await _host.DisposeAsync(); _host = null; } }
}
