using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace SpikeS5;

/// <summary>Kestrel + MCP inside the desktop process. Loopback only, bearer token, Host/Origin check.</summary>
public sealed class McpHost : IAsyncDisposable
{
    readonly WebApplication _app;
    public string Url { get; }
    public string Token { get; }

    McpHost(WebApplication app, string url, string token) { _app = app; Url = url; Token = token; }

    public static async Task<McpHost> StartAsync(MainWindow window, int port)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "mcp-token.txt"), token);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        builder.Services.AddSingleton(window);
        builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "spainter", Version = "0.0.1-spike" })
            .WithHttpTransport()
            .WithTools<SpainterTools>();
        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Host;
            if (host is not ("127.0.0.1" or "localhost")) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("bad host"); return; }
            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Host is "127.0.0.1" or "localhost"))
            { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("bad origin"); return; }
            if (ctx.Request.Headers.Authorization.ToString() != "Bearer " + token) { ctx.Response.StatusCode = 401; return; }
            await next();
        });
        app.MapMcp("/mcp");
        await app.StartAsync();
        return new McpHost(app, $"http://127.0.0.1:{port}/mcp", token);
    }

    public async ValueTask DisposeAsync() { await _app.StopAsync(); await _app.DisposeAsync(); }
}

[McpServerToolType]
public sealed class SpainterTools(MainWindow window)
{
    static async Task<T> Ui<T>(MainWindow w, string tool, Func<T> f)
    {
        var sw = Stopwatch.StartNew();
        var r = await Dispatcher.UIThread.InvokeAsync(f);
        var ms = sw.Elapsed.TotalMilliseconds;
        Dispatcher.UIThread.Post(() => w.Log($"{tool,-22} {ms,6:0.00} ms (UI hop)"));
        return r;
    }

    [McpServerTool(Name = "ping"), Description("Health check. Does not touch the UI thread.")]
    public static string Ping() => "pong";

    [McpServerTool(Name = "app_info"), Description("App and document summary: uptime, layer count, UI thread id.")]
    public Task<string> AppInfo() => Ui(window, "app_info", () => JsonSerializer.Serialize(new
    {
        uptimeMs = Program.Uptime.ElapsedMilliseconds, layers = window.Layers.Count, uiThread = Environment.CurrentManagedThreadId
    }));

    [McpServerTool(Name = "layer_add"), Description("Adds a fill layer on top of the stack. Returns the new layer as JSON.")]
    public Task<string> LayerAdd([Description("Layer name")] string name, [Description("Base color as hex, e.g. #8B4513")] string color)
        => Ui(window, "layer_add", () => JsonSerializer.Serialize(window.AddLayer(name, color)));

    [McpServerTool(Name = "layer_list"), Description("Lists all layers, bottom to top.")]
    public Task<string> LayerList() => Ui(window, "layer_list", () => JsonSerializer.Serialize(window.Layers));

    [McpServerTool(Name = "layer_remove"), Description("Removes a layer by id.")]
    public Task<string> LayerRemove(string id) => Ui(window, "layer_remove", () =>
    {
        var l = window.Layers.FirstOrDefault(x => x.Id == id);
        if (l == null) throw new ModelContextProtocol.McpException($"Layer '{id}' not found. Existing ids: {string.Join(", ", window.Layers.Select(x => x.Id))}");
        window.Layers.Remove(l);
        return $"removed {id}";
    });

    [McpServerTool(Name = "viewport_screenshot"), Description("Renders the app window offscreen and returns a PNG image.")]
    public async Task<IEnumerable<AIContent>> ViewportScreenshot(int width = 640, int height = 400)
    {
        var png = await Ui(window, "viewport_screenshot", () =>
        {
            var scale = Math.Min(width / window.Bounds.Width, height / window.Bounds.Height);
            using var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96 * scale, 96 * scale));
            rtb.Render(window);
            using var ms = new MemoryStream();
            rtb.Save(ms);
            return ms.ToArray();
        });
        return [new TextContent($"Screenshot {width}x{height}, {png.Length / 1024} KB"), new DataContent(png, "image/png")];
    }
}
