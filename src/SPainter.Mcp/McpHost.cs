using SPainter.Core.Config;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SPainter.Application;
using SPainter.Rendering;

namespace SPainter.Mcp;

/// <summary>What the MCP tools need from the running app. Implemented by the Avalonia app (UI thread, viewport, GPU).</summary>
public interface IAppBridge
{
    /// <summary>Current session. Read and change it only inside <see cref="OnUi{T}"/>.</summary>
    EditorSession Session { get; }
    Task<T> OnUi<T>(Func<T> work);
    Task<T> OnUiAsync<T>(Func<Task<T>> work);
    void ReplaceSession(EditorSession session);
    string MeshCacheDir { get; }
    /// <summary>Renders the viewport offscreen. Null when the GPU is not ready.</summary>
    byte[]? RenderPng(int width, int height);
    /// <summary>Renders the 2D UV view of the active texture set (shows the current view mode).</summary>
    byte[]? RenderUvPng(int width, int height);
    ViewportSettings? Viewport { get; }
    OrbitCamera? Camera { get; }
    void RequestFrame();
    void FrameModel();
    IReadOnlyList<string> Environments { get; }
    Task<bool> SetEnvironmentAsync(string name);
    /// <summary>Changes the saved viewport look (null keeps a value) and returns the look after the change.</summary>
    string SetLighting(bool? sun, float? sunIntensity, float? sunAzimuthDegrees, float? exposure, string? tonemapper, bool? shadowCatcher, bool? ao);
    Engine.MaterialEngine? Engine { get; }
    /// <summary>Paint stroke through normalized viewport points (x, y in 0..1 from top-left, pressure 0..1).</summary>
    string PaintStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase);
    string PaintFill(float x, float y);
    /// <summary>Particle bursts at normalized viewport points.</summary>
    /// <summary>Paint stroke through UV points of the active texture set.</summary>
    string PaintUvStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase);
    /// <summary>Stroke that copies from a viewport point (clone).</summary>
    string CloneStroke(float fromX, float fromY, IReadOnlyList<(float X, float Y, float Pressure)> points);
    /// <summary>Stencil image for later strokes, fixed on the screen ("" = none).</summary>
    void SetStencil(string path, float scale, float x, float y);
    /// <summary>Stroke that pulls the paint of the layer along.</summary>
    string SmudgeStroke(IReadOnlyList<(float X, float Y, float Pressure)> points);
    string Spray(IReadOnlyList<(float X, float Y)> points);
    /// <summary>Surface under a normalized viewport point: position, normal and texture set. Null when nothing is there.</summary>
    (System.Numerics.Vector3 Position, System.Numerics.Vector3 Normal, string? Set)? PickSurface(float x, float y);
    /// <summary>Turns an object layer into a paint layer.</summary>
    Core.Document.PaintLayer? ApplyObjects(Core.Document.ObjectLayer layer);
    /// <summary>Text as a white-on-transparent image: file and height divided by width.</summary>
    (string File, float Stretch) RenderText(string text);
    /// <summary>Brush settings as JSON (read) and partial update (write).</summary>
    string BrushJson();
    void SetBrush(string json);
    /// <summary>True while a high poly is loading for a bake.</summary>
    bool BakeBusy { get; }
    /// <summary>Starts a bake with the project's current settings.</summary>
    void StartBake();
    /// <summary>The library (smart materials, materials, texture sets, brushes, alphas, HDRIs).</summary>
    Application.Library.LibraryIndex Library { get; }
}

/// <summary>
/// MCP server inside the app (plan E7): Kestrel on 127.0.0.1 only, bearer token, Host and Origin checks (DNS rebinding),
/// off by default. The token is kept in %LOCALAPPDATA%\SPainter so the Claude config stays valid across restarts.
/// </summary>
public sealed class McpHost : IAsyncDisposable
{
    public static int DefaultPort { get; } = AppConfig.Limits.Network.McpPort;
    readonly WebApplication _app;
    public string Url { get; }
    public string Token { get; }

    McpHost(WebApplication app, string url, string token) { _app = app; Url = url; Token = token; }

    public static string LoadOrCreateToken(string dataDir)
    {
        var file = Path.Combine(dataDir, "mcp-token.txt");
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: >= 32 } existing) return existing;
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(file, token);
        return token;
    }

    public static async Task<McpHost> StartAsync(IAppBridge bridge, string token, ILoggerFactory logs, int? port = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, (port ?? DefaultPort)));
        builder.Services.AddSingleton(bridge);
        builder.Services.AddSingleton(logs);
        builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "spainter", Version = typeof(McpHost).Assembly.GetName().Version?.ToString(3) ?? "0" })
            .WithHttpTransport()
            .WithTools<ProjectTools>()
            .WithTools<LayerTools>()
            .WithTools<ViewportTools>()
            .WithTools<ExportTools>()
            .WithTools<PaintTools>()
            .WithTools<ObjectTools>()
            .WithTools<BakeTools>()
            .WithTools<LibraryTools>()
            .WithResources<ProjectResources>();
        var app = builder.Build();
        var log = logs.CreateLogger<McpHost>();
        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Host;
            if (host is not ("127.0.0.1" or "localhost")) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("Host not allowed."); return; }
            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Host is "127.0.0.1" or "localhost"))
            { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("Origin not allowed."); return; }
            if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString()), System.Text.Encoding.UTF8.GetBytes("Bearer " + token)))
            { ctx.Response.StatusCode = 401; log.LogWarning("MCP request with a wrong or missing token"); return; }
            await next();
        });
        app.MapMcp("/mcp");
        await app.StartAsync();
        log.LogInformation("MCP server on http://127.0.0.1:{Port}/mcp", (port ?? DefaultPort));
        return new McpHost(app, $"http://127.0.0.1:{(port ?? DefaultPort)}/mcp", token);
    }

    /// <summary>The JSON to paste into Claude's MCP config.</summary>
    public string ClaudeConfig() =>
        System.Text.Json.JsonSerializer.Serialize(new { mcpServers = new { spainter = new { type = "http", url = Url, headers = new { Authorization = "Bearer " + Token } } } });

    public async ValueTask DisposeAsync() { await _app.StopAsync(); await _app.DisposeAsync(); }
}
