using System.Text.Json;
using Avalonia.Input;

namespace SPainter.App.Services;

/// <summary>
/// Keyboard shortcuts as data (plan: shortcuts are JSON). Defaults here; user changes in
/// %LOCALAPPDATA%\SPainter\shortcuts.json. Window commands and viewport tools both read this table.
/// </summary>
public static class Shortcuts
{
    public sealed record Action(string Id, string Label, string Default);

    public static IReadOnlyList<Action> All { get; } =
    [
        new("project.new", "New Project", "Ctrl+N"), new("project.open", "Open Project", "Ctrl+O"),
        new("project.save", "Save", "Ctrl+S"), new("project.saveAs", "Save As", "Ctrl+Shift+S"),
        new("mesh.import", "Import Mesh", "Ctrl+I"), new("mesh.bake", "Bake Mesh Maps", "Ctrl+Shift+B"),
        new("export.dialog", "Export Textures", "Ctrl+E"), new("export.quick", "Quick Export", "Ctrl+Shift+E"),
        new("edit.undo", "Undo", "Ctrl+Z"), new("edit.redo", "Redo", "Ctrl+Y"),
        new("tool.navigate", "Tool: Navigate", "N"), new("tool.paint", "Tool: Paint", "B"), new("tool.erase", "Tool: Erase", "E"),
        new("tool.fill", "Tool: Polygon Fill", "G"), new("tool.picker", "Tool: Color Picker", "I"),
        new("brush.smaller", "Brush Smaller", "OemOpenBrackets"), new("brush.bigger", "Brush Bigger", "OemCloseBrackets"),
        new("view.frame", "Frame Model", "F"),
    ];

    static Dictionary<string, string>? _overrides;
    static string File_ => Path.Combine(AppServices.DataDir, "shortcuts.json");
    public static event System.Action? Changed;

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

    public static KeyGesture? Gesture(string id)
    {
        try { var t = GestureText(id); return t.Length == 0 ? null : KeyGesture.Parse(t); } catch (Exception) { return null; }
    }

    /// <summary>True when the key event matches the action's shortcut.</summary>
    public static bool Matches(string id, KeyEventArgs e) => Gesture(id) is { } g && g.Matches(e);

    public static void Save(IReadOnlyDictionary<string, string> gestures)
    {
        _overrides = gestures.Where(kv => kv.Value != All.First(a => a.Id == kv.Key).Default).ToDictionary(kv => kv.Key, kv => kv.Value);
        File.WriteAllText(File_, JsonSerializer.Serialize(_overrides, new JsonSerializerOptions { WriteIndented = true }));
        Changed?.Invoke();
    }
}
