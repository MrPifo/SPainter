using SPainter.Core.Config;
using System.Text.Json;
using Avalonia.Input;

namespace SPainter.App.Services;

/// <summary>A part of the app that runs shortcuts. It says which ids it owns; keys and editing stay in <see cref="Shortcuts"/>.</summary>
public interface IShortcutHandler
{
    IReadOnlyList<string> ShortcutIds { get; }
    void RunShortcut(string id);
}

/// <summary>
/// The app's shortcut table. Default keys in config/shortcuts.toml, user changes (Settings > Shortcuts) in
/// %LOCALAPPDATA%\SPainter\shortcuts.json. Menus, tooltips and handlers all read it.
/// </summary>
public static class Shortcuts
{
    public sealed record Shortcut(string Id, string Category, string Label, string Default);

    public static IReadOnlyList<Shortcut> All { get; } =
    [
        Entry("project.new", "File", "New Project"), Entry("project.open", "File", "Open Project"),
        Entry("project.save", "File", "Save"), Entry("project.saveAs", "File", "Save As"),
        Entry("edit.undo", "Edit", "Undo"), Entry("edit.redo", "Edit", "Redo"),
        Entry("layer.delete", "Layers", "Delete Layer"),
        Entry("mesh.bake", "Bake", "Quick Bake"),
        Entry("view.frame", "Viewport", "Frame Model"),
    ];

    static Shortcut Entry(string id, string category, string label) => new(id, category, label, AppConfig.Shortcuts.Keys[id]);
    static Dictionary<string, string>? _overrides;
    static string File_ => Path.Combine(AppServices.DataDir, "shortcuts.json");
    public static event Action? Changed;

    static Dictionary<string, string> Overrides
    {
        get
        {
            if (_overrides != null) return _overrides;
            try { _overrides = File.Exists(File_) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(File_)) ?? [] : []; }
            catch (Exception) { _overrides = []; }
            return _overrides;
        }
    }

    public static string GestureText(string id) => Overrides.TryGetValue(id, out var g) ? g : All.First(a => a.Id == id).Default;

    /// <summary>A stored gesture as people write it ("Ctrl+,"), or "Not set".</summary>
    public static string Display(string gesture)
    {
        if (gesture.Length == 0) return "Not set";
        KeyGesture g;
        try { g = KeyGesture.Parse(gesture); } catch (Exception) { return gesture; }
        var key = g.Key switch
        {
            Key.OemComma => ",", Key.OemPeriod => ".", Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]", Key.OemPlus => "+", Key.OemMinus => "-",
            >= Key.D0 and <= Key.D9 => (g.Key - Key.D0).ToString(), _ => g.Key.ToString(),
        };
        var held = new[] { (KeyModifiers.Control, "Ctrl+"), (KeyModifiers.Shift, "Shift+"), (KeyModifiers.Alt, "Alt+"), (KeyModifiers.Meta, "Win+") };
        return string.Concat(held.Where(m => g.KeyModifiers.HasFlag(m.Item1)).Select(m => m.Item2)) + key;
    }

    public static KeyGesture? Gesture(string id)
    {
        try { var t = GestureText(id); return t.Length == 0 ? null : KeyGesture.Parse(t); } catch (Exception) { return null; }
    }

    /// <summary>The handler's shortcut that matches the key event, or null.</summary>
    public static string? Find(IShortcutHandler handler, KeyEventArgs e) => handler.ShortcutIds.FirstOrDefault(id => Gesture(id) is { } g && g.Matches(e));

    public static void Save(IReadOnlyDictionary<string, string> gestures)
    {
        _overrides = gestures.Where(kv => kv.Value != All.First(a => a.Id == kv.Key).Default).ToDictionary(kv => kv.Key, kv => kv.Value);
        File.WriteAllText(File_, JsonSerializer.Serialize(_overrides, new JsonSerializerOptions { WriteIndented = true }));
        Changed?.Invoke();
    }
}
