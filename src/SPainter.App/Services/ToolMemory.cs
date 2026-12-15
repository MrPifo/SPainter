using SPainter.App.ViewModels;
using Avalonia.Threading;
using SPainter.Application;
using SPainter.Application.Painting;
using SPainter.Core.Commands;
using SPainter.Core.Document;

namespace SPainter.App.Services;

/// <summary>Brush and tool as they were last used with one project.</summary>
public sealed class ToolState
{
    public BrushSettings Brush { get; set; } = new();
    public string? Preset { get; set; }
    public PaintTool Tool { get; set; }
    public string? Symmetry { get; set; }
    public string? Fill { get; set; }
    public string? Shape { get; set; }
    public string Text { get; set; } = "";
    public string? Particles { get; set; }
    public double ParticleAmount { get; set; }
    public double ParticleGravity { get; set; }
    public double ParticleLength { get; set; }
    public string Stencil { get; set; } = "";
    public double StencilScale { get; set; }
    public double StencilX { get; set; }
    public double StencilY { get; set; }
}

/// <summary>Where the user was in a project: selected layer or mask, and the open properties tab.</summary>
public sealed class SceneState
{
    public Guid Layer { get; set; }
    public Guid Mask { get; set; }
    public bool Brush { get; set; }
}

public sealed class ToolStates
{
    /// <summary>By project file path; new projects have no entry, their layers get new ids.</summary>
    public Dictionary<string, SceneState> Scenes { get; set; } = [];
    /// <summary>By project file path; "" = not saved yet.</summary>
    public Dictionary<string, ToolState> Projects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>For projects that have no entry of their own.</summary>
    public ToolState? Last { get; set; }
}

/// <summary>Keeps brush and tool per project (brushes.json, not part of the .spt file).</summary>
public static class ToolMemory
{
    static readonly JsonStore<ToolStates> Store = new("brushes.json");
    static bool _applying;
    /// <summary>The settings as the history knows them; changes to them become one undo step after a short pause.</summary>
    static ToolState? _known;
    static readonly DispatcherTimer Settle = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public static void Start()
    {
        Restore();
        Settle.Tick += (_, _) => Flush();
        AppServices.Brush.PropertyChanged += (_, e) =>
        {
            if (!_applying && e.PropertyName is not (nameof(BrushToolViewModel.Preview) or nameof(BrushToolViewModel.Target))) { Capture(); Settle.Stop(); Settle.Start(); }
        };
        AppServices.SessionReplaced += s => { Restore(); Watch(); };
        Watch();
    }
    /// <summary>"Save As" gives the project a new path: the current state belongs to it.</summary>
    static void Watch() => AppServices.Session.Saved += Capture;
    public static void SaveNow() => Store.Save();
    /// <summary>Puts a pending brush change into the undo history now.</summary>
    public static void Flush()
    {
        if (!Settle.IsEnabled) return;
        Settle.Stop();
        var now = Current();
        if (_known is { } before && Values(before) != Values(now)) AppServices.Session.Bus.Execute(new BrushCommand(before, now));
        _known = now;
    }
    /// <summary>The tool itself is not part of undo.</summary>
    static string Values(ToolState s)
    {
        var tool = s.Tool;
        s.Tool = default;
        var text = System.Text.Json.JsonSerializer.Serialize(s);
        s.Tool = tool;
        return text;
    }
    sealed class BrushCommand(ToolState before, ToolState after) : ICommand
    {
        bool _done = true; // the change is already there when the command is recorded
        public string Label => "Brush Settings";
        public void Execute(CommandContext ctx)
        {
            if (_done) { _done = false; return; }
            Apply(after, tool: false);
        }
        public void Undo(CommandContext ctx) => Apply(before, tool: false);
    }

    static string Key => AppServices.Session.FilePath is { } f ? Path.GetFullPath(f) : "";

    public static void RememberScene(EditorSession session, bool brush)
    {
        if (session.FilePath is not { } file) return;
        var state = new SceneState { Layer = session.ActiveLayer?.Id.Value ?? default, Mask = session.ActiveMask?.Id.Value ?? default, Brush = brush };
        var key = Path.GetFullPath(file).ToUpperInvariant();
        Store.Change(s => s.Scenes[key] = state);
    }

    /// <summary>Selects what was selected last in this project. Returns true when the brush tab was open.</summary>
    public static bool RestoreScene(EditorSession session)
    {
        if (session.FilePath is not { } file || !Store.Value.Scenes.TryGetValue(Path.GetFullPath(file).ToUpperInvariant(), out var state)) return false;
        if (session.Project.Descendants().OfType<Layer>().FirstOrDefault(l => l.Id.Value == state.Layer) is { } layer)
        {
            session.Select(layer);
            if (layer.Masks.FirstOrDefault(m => m.Id.Value == state.Mask) is { } mask) session.SelectMask(mask);
        }
        return state.Brush;
    }

    static ToolState Current()
    {
        var b = AppServices.Brush;
        return new ToolState
        {
            Brush = b.ToSettings(), Preset = b.Preset, Tool = b.Tool, Symmetry = b.Symmetry, Fill = b.Fill, Shape = b.NewShape, Text = b.Text,
            Particles = b.Particles, ParticleAmount = b.ParticleAmount, ParticleGravity = b.ParticleGravity, ParticleLength = b.ParticleLength,
            Stencil = b.Stencil, StencilScale = b.StencilScale, StencilX = b.StencilX, StencilY = b.StencilY,
        };
    }

    static void Capture()
    {
        var state = Current();
        var key = Key;
        Store.Change(s => { s.Projects[key] = state; s.Last = state; });
    }

    static void Restore()
    {
        // Loaded from JSON the dictionary compares case-sensitively; paths do not.
        var state = Store.Value.Projects.FirstOrDefault(p => p.Key.Equals(Key, StringComparison.OrdinalIgnoreCase)).Value ?? Store.Value.Last;
        Settle.Stop();
        if (state != null) Apply(state, tool: true);
        else _known = Current();
    }

    static void Apply(ToolState state, bool tool)
    {
        var (b, s) = (AppServices.Brush, state.Brush);
        _applying = true;
        try
        {
            b.Preset = state.Preset; // first: it sets the shape values, the saved ones then override them
            b.Alpha = s.Alpha.Length == 0 ? BrushToolViewModel.RoundAlpha : s.Alpha;
            (b.Size, b.Hardness, b.Flow, b.Opacity, b.Spacing) = (s.Size, s.Hardness, s.Flow, s.Opacity, s.Spacing);
            (b.SizeJitter, b.AngleJitter, b.Smoothing) = (s.SizeJitter, Math.Round(s.AngleJitter * 180), s.Smoothing);
            (b.PressureSize, b.PressureFlow, b.Occlusion, b.FollowStroke) = (s.PressureSize, s.PressureFlow, s.Occlusion, s.FollowStroke);
            (b.ColorHex, b.Roughness, b.Metallic, b.HeightValue, b.EmissionHex, b.SpecularHex) = (s.Color, s.Roughness, s.Metallic, s.Height, s.Emission, s.Specular);
            (b.UseColor, b.UseRoughness, b.UseMetallic, b.UseHeight, b.UseEmission) = (s.UseColor, s.UseRoughness, s.UseMetallic, s.UseHeight, s.UseEmission);
            (b.Symmetry, b.Fill, b.NewShape, b.Text) = (state.Symmetry, state.Fill, state.Shape, state.Text);
            b.Particles = state.Particles; // first: a kind sets its own defaults
            (b.ParticleAmount, b.ParticleGravity, b.ParticleLength) = (state.ParticleAmount, state.ParticleGravity, state.ParticleLength);
            (b.Stencil, b.StencilScale, b.StencilX, b.StencilY) = (state.Stencil, state.StencilScale, state.StencilX, state.StencilY);
            if (tool) b.Tool = state.Tool;
        }
        finally { _applying = false; }
        _known = Current();
        if (!tool) Capture(); // undo and redo are remembered like any change
    }
}
