using System.Text.Json;
using Velopack;
using Velopack.Sources;

namespace SPainter.App.Services;

/// <summary>
/// Update check through Velopack. The feed is a folder or URL with the releases (vpk output), set as "updateUrl"
/// in %LOCALAPPDATA%\SPainter\settings.json. Works only in an installed copy.
/// </summary>
public static class Updates
{
    static string SettingsFile => Path.Combine(AppServices.DataDir, "settings.json");

    public static string? FeedUrl
    {
        get
        {
            try { return File.Exists(SettingsFile) && JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement.TryGetProperty("updateUrl", out var v) ? v.GetString() : null; }
            catch (Exception) { return null; }
        }
    }

    /// <summary>Checks the feed. Returns a message, and the update to apply when there is one.</summary>
    public static async Task<(string Message, Func<Task>? Apply)> CheckAsync()
    {
        if (string.IsNullOrWhiteSpace(FeedUrl)) return ("No update source set. Add \"updateUrl\" to settings.json (a folder or URL with the release files).", null);
        var mgr = new UpdateManager(new SimpleWebSource(FeedUrl));
        if (!mgr.IsInstalled) return ("Updates work only in the installed app (not in a dev build).", null);
        var info = await mgr.CheckForUpdatesAsync();
        if (info == null) return ($"SPainter {mgr.CurrentVersion} is up to date.", null);
        return ($"Version {info.TargetFullRelease.Version} is available.", async () =>
        {
            await mgr.DownloadUpdatesAsync(info);
            mgr.ApplyUpdatesAndRestart(info);
        });
    }
}
