using SPainter.Core.Config;
using System.Net.Http.Json;
using System.Text.Json;

namespace SPainter.Export;

/// <summary>
/// Client for the Unity package's localhost channel (127.0.0.1:47812). Optional: without it, Unity picks up exports
/// through file watching when it gets focus.
/// </summary>
public static class UnityLink
{
    public static int Port { get; } = AppConfig.Limits.Network.UnityLinkPort;
    static readonly HttpClient Http = new() { BaseAddress = new Uri($"http://127.0.0.1:{Port}/"), Timeout = TimeSpan.FromSeconds(AppConfig.Limits.Network.UnityTimeoutSeconds) };

    public sealed record Status(bool Connected, string? Unity, string? Project, string? AssetsPath);

    public static async Task<Status> PingAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(AppConfig.Limits.Network.UnityPingMs));
            var r = await Http.GetFromJsonAsync<JsonElement>("ping", cts.Token);
            return new Status(true, Str(r, "unity"), Str(r, "project"), Str(r, "assets"));
        }
        catch (Exception) { return new Status(false, null, null, null); }
    }

    /// <summary>Asks Unity to import the manifest's maps now and update the material. Returns Unity's answer.</summary>
    public static async Task<string> ReimportAsync(string manifestPath)
    {
        var r = await Http.PostAsJsonAsync("reimport", new { manifest = manifestPath });
        return await r.Content.ReadAsStringAsync();
    }

    public static async Task<string> AssignAsync(string materialPath)
    {
        var r = await Http.PostAsJsonAsync("assign", new { material = materialPath });
        return await r.Content.ReadAsStringAsync();
    }

    /// <summary>True when the folder is inside a Unity project's Assets folder.</summary>
    public static bool IsInUnityProject(string folder)
    {
        for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
            if (d.Name == "Assets" && d.Parent != null && Directory.Exists(Path.Combine(d.Parent.FullName, "ProjectSettings"))) return true;
        return false;
    }

    static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
}
