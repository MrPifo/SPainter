using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.App.Services;
using SPainter.Application.Library;
using SPainter.Application.Painting;
using SPainter.Core.Document;
using SPainter.Core.Parameters;
using SPainter.Engine;

namespace SPainter.App.ViewModels;

/// <summary>
/// Brush panel and paint tool state (app state, not undoable). One instance for the app (AppServices.Brush), so the
/// viewport reads the same brush the panel shows.
/// </summary>
public sealed partial class BrushToolViewModel : ObservableObject
{
    public static IReadOnlyList<string> Tools { get; } = Enum.GetNames<PaintTool>();
    public static IReadOnlyList<string> FillModes { get; } = Enum.GetNames<FillMode>();
    public static IReadOnlyList<string> SymmetryAxes { get; } = Enum.GetNames<SymmetryAxis>();
    public const string RoundAlpha = "Round";

    [ObservableProperty] public partial PaintTool Tool { get; set; } = PaintTool.Navigate;
    [ObservableProperty] public partial IReadOnlyList<string> Presets { get; set; } = [];
    [ObservableProperty] public partial string? Preset { get; set; }
    [ObservableProperty] public partial string? Alpha { get; set; } = RoundAlpha;
    [ObservableProperty] public partial double Size { get; set; } = 40;
    [ObservableProperty] public partial double Hardness { get; set; } = 0.6;
    [ObservableProperty] public partial double Flow { get; set; } = 0.6;
    [ObservableProperty] public partial double Opacity { get; set; } = 1;
    [ObservableProperty] public partial double Spacing { get; set; } = 0.12;
    [ObservableProperty] public partial double SizeJitter { get; set; }
    /// <summary>Degrees each way (the preset stores 0..1 = 0..180).</summary>
    [ObservableProperty] public partial double AngleJitter { get; set; }
    [ObservableProperty] public partial double Smoothing { get; set; } = 0.3;
    [ObservableProperty] public partial bool PressureSize { get; set; } = true;
    [ObservableProperty] public partial bool PressureFlow { get; set; } = true;
    [ObservableProperty] public partial bool Occlusion { get; set; } = true;
    [ObservableProperty] public partial bool FollowStroke { get; set; }
    [ObservableProperty] public partial string? Symmetry { get; set; } = nameof(SymmetryAxis.None);
    [ObservableProperty] public partial string? Fill { get; set; } = nameof(FillMode.Island);
    [ObservableProperty] public partial string ColorHex { get; set; } = "#B0B0B0";
    [ObservableProperty] public partial Avalonia.Media.Color ColorSwatch { get; set; } = Avalonia.Media.Color.Parse("#B0B0B0");
    [ObservableProperty] public partial string? ColorError { get; set; }
    [ObservableProperty] public partial double Roughness { get; set; } = 0.5;
    [ObservableProperty] public partial double Metallic { get; set; }
    /// <summary>The project follows the specular workflow: specular color instead of metallic, smoothness instead of roughness.</summary>
    [ObservableProperty] public partial bool IsSpecular { get; set; }
    public string SpecularLabel => IsSpecular ? "Spec" : "Metal";
    partial void OnIsSpecularChanged(bool value) => OnPropertyChanged(nameof(SpecularLabel));
    public double Smoothness { get => 1 - Roughness; set => Roughness = Math.Round(1 - value, 4); }
    partial void OnRoughnessChanged(double value) => OnPropertyChanged(nameof(Smoothness));
    [ObservableProperty] public partial string SpecularHex { get; set; } = "#383838";
    [ObservableProperty] public partial Avalonia.Media.Color SpecularSwatch { get; set; } = Avalonia.Media.Color.Parse("#383838");
    partial void OnSpecularHexChanged(string value) { if (Avalonia.Media.Color.TryParse(value, out var c)) SpecularSwatch = c; }
    [ObservableProperty] public partial double HeightValue { get; set; }
    [ObservableProperty] public partial string EmissionHex { get; set; } = "#000000";
    [ObservableProperty] public partial Avalonia.Media.Color EmissionSwatch { get; set; } = Avalonia.Media.Colors.Black;
    [ObservableProperty] public partial bool UseColor { get; set; } = true;
    [ObservableProperty] public partial bool UseRoughness { get; set; } = true;
    [ObservableProperty] public partial bool UseMetallic { get; set; } = true;
    [ObservableProperty] public partial bool UseHeight { get; set; }
    [ObservableProperty] public partial bool UseEmission { get; set; }
    [ObservableProperty] public partial string Target { get; set; } = "";
    [ObservableProperty] public partial string? ToolName { get; set; } = nameof(PaintTool.Navigate);

    /// <summary>What the object tool places next.</summary>
    [ObservableProperty] public partial string? NewShape { get; set; } = SurfaceObject.Circle;
    public const string TextShape = "Text";
    [ObservableProperty] public partial IReadOnlyList<string> Shapes { get; set; } = [];
    [ObservableProperty] public partial string Text { get; set; } = "07";
    public bool IsText => NewShape == TextShape;
    public void ReloadShapes() => Shapes = [.. SurfaceObject.Shapes, TextShape, .. DecalLibrary.All().Select(d => d.Key)];
    partial void OnNewShapeChanged(string? value) => OnPropertyChanged(nameof(IsText));

    public static IReadOnlyList<string> ParticleKinds { get; } = Enum.GetNames<Application.Painting.ParticleKind>();
    [ObservableProperty] public partial string? Particles { get; set; } = nameof(Application.Painting.ParticleKind.Spray);
    [ObservableProperty] public partial double ParticleAmount { get; set; } = 80;
    [ObservableProperty] public partial double ParticleGravity { get; set; } = 1;
    [ObservableProperty] public partial double ParticleLength { get; set; } = 20;
    public ParticleKind ParticleKind => Enum.TryParse<ParticleKind>(Particles, out var k) ? k : ParticleKind.Spray;
    /// <summary>Each kind starts with values that look like its name.</summary>
    partial void OnParticlesChanged(string? value)
    {
        (ParticleAmount, ParticleGravity, ParticleLength) = ParticleKind switch
        {
            ParticleKind.Rain => (14, 1, 24), ParticleKind.Drips => (12, 1.4, 60), ParticleKind.Sparks => (30, 0.25, 10), _ => (80, 0, 1),
        };
    }

    /// <summary>Image the paint tool reveals, fixed on the screen. Position and size in half screen heights.</summary>
    [ObservableProperty] public partial string Stencil { get; set; } = "";
    [ObservableProperty] public partial double StencilScale { get; set; } = 0.5;
    [ObservableProperty] public partial double StencilX { get; set; }
    [ObservableProperty] public partial double StencilY { get; set; }
    partial void OnStencilChanged(string value) => Changed?.Invoke();
    partial void OnStencilScaleChanged(double value) => Changed?.Invoke();
    partial void OnStencilXChanged(double value) => Changed?.Invoke();
    partial void OnStencilYChanged(double value) => Changed?.Invoke();

    public event Action? Changed;

    /// <summary>Picture of the brush (material on a sphere, one press on a plate).</summary>
    [ObservableProperty] public partial Avalonia.Media.Imaging.Bitmap? Preview { get; set; }
    bool _previewQueued;
    static readonly HashSet<string> PreviewInputs = [nameof(Alpha), nameof(Hardness), nameof(Flow), nameof(Opacity), nameof(ColorHex), nameof(Roughness), nameof(Metallic), nameof(HeightValue), nameof(SpecularHex), nameof(IsSpecular),
        nameof(EmissionHex), nameof(UseColor), nameof(UseRoughness), nameof(UseMetallic), nameof(UseHeight), nameof(UseEmission),
        nameof(Spacing), nameof(SizeJitter), nameof(AngleJitter), nameof(FollowStroke), nameof(PressureSize), nameof(PressureFlow), nameof(Smoothing)];
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName != null && PreviewInputs.Contains(e.PropertyName)) QueuePreview();
    }
    void QueuePreview()
    {
        if (_previewQueued) return;
        _previewQueued = true;
        // Once after all changes of this moment (a preset sets many values).
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { _previewQueued = false; Preview = BrushPreview.Render(ToSettings(), IsSpecular); }, Avalonia.Threading.DispatcherPriority.Background);
    }

    public BrushToolViewModel()
    {
        ReloadPresets();
        Preset = "Round";
        ReloadShapes();
        QueuePreview();
    }

    public void ReloadPresets()
    {
        // One list for the user: the presets, then every own stamp image that no preset uses yet.
        var presets = BrushSettings.LoadPresets();
        Presets = [.. presets.Select(p => p.Name), .. BrushAlphas.Names().Where(a => !presets.Any(p => p.Alpha == a || p.Name == a))];
    }

    public PaintTool CurrentTool => Tool;
    public SymmetryAxis SymmetryAxis => Enum.TryParse<SymmetryAxis>(Symmetry, out var a) ? a : SymmetryAxis.None;
    public FillMode FillMode => Enum.TryParse<FillMode>(Fill, out var f) ? f : FillMode.Island;

    partial void OnToolChanged(PaintTool value)
    {
        ToolName = value.ToString();
        foreach (var n in new[] { nameof(IsNavigate), nameof(IsPaint), nameof(IsErase), nameof(IsFill), nameof(IsPicker), nameof(IsObject), nameof(IsParticles), nameof(IsClone), nameof(IsSmudge) }) OnPropertyChanged(n);
        Changed?.Invoke();
    }

    public bool IsNavigate => Tool == PaintTool.Navigate;
    public bool IsPaint => Tool == PaintTool.Paint;
    public bool IsErase => Tool == PaintTool.Erase;
    public bool IsFill => Tool == PaintTool.Fill;
    public bool IsPicker => Tool == PaintTool.Picker;
    public bool IsObject => Tool == PaintTool.Object;
    public bool IsParticles => Tool == PaintTool.Particles;
    public bool IsClone => Tool == PaintTool.Clone;
    public bool IsSmudge => Tool == PaintTool.Smudge;
    partial void OnToolNameChanged(string? value) { if (Enum.TryParse<PaintTool>(value, out var t) && t != Tool) Tool = t; }
    partial void OnSizeChanged(double value) => Changed?.Invoke();

    partial void OnPresetChanged(string? value)
    {
        if (value == null) return;
        var b = BrushSettings.LoadPresets().FirstOrDefault(p => p.Name == value) ?? new BrushSettings { Name = value, Alpha = value }; // a stamp image
        Size = b.Size; Hardness = b.Hardness; Flow = b.Flow; Opacity = b.Opacity; Spacing = b.Spacing;
        SizeJitter = b.SizeJitter; AngleJitter = Math.Round(b.AngleJitter * 180); FollowStroke = b.FollowStroke;
        Alpha = string.IsNullOrEmpty(b.Alpha) ? RoundAlpha : b.Alpha;
        // Material, pen pressure, smoothing and visibility are the user's settings and stay when the brush changes.
    }

    partial void OnColorHexChanged(string value)
    {
        try { var c = ColorRgba.FromSrgbHex(value); ColorSwatch = Avalonia.Media.Color.Parse(c.ToSrgbHex()[..7]); ColorError = null; }
        catch (FormatException e) { ColorError = e.Message; }
    }

    partial void OnEmissionHexChanged(string value)
    {
        try { EmissionSwatch = Avalonia.Media.Color.Parse(ColorRgba.FromSrgbHex(value).ToSrgbHex()[..7]); } catch (FormatException) { }
    }

    [RelayCommand] void Navigate() => Tool = PaintTool.Navigate;
    [RelayCommand] void Paint() => Toggle(PaintTool.Paint);
    [RelayCommand] void Erase() => Toggle(PaintTool.Erase);
    [RelayCommand] void FillTool() => Toggle(PaintTool.Fill);
    [RelayCommand] void Picker() => Toggle(PaintTool.Picker);
    [RelayCommand] void ObjectTool() => Toggle(PaintTool.Object);
    [RelayCommand] void ParticleTool() => Toggle(PaintTool.Particles);
    [RelayCommand] void CloneTool() => Toggle(PaintTool.Clone);
    [RelayCommand] void SmudgeTool() => Toggle(PaintTool.Smudge);
    /// <summary>Clicking the active tool again goes back to navigating.</summary>
    void Toggle(PaintTool tool) => Tool = Tool == tool ? PaintTool.Navigate : tool;

    [RelayCommand]
    void SavePreset()
    {
        var name = Preset is { Length: > 0 } p && !BrushSettings.BuiltIn.Any(b => b.Name == p) ? p : $"My Brush {DateTime.Now:HHmmss}";
        var file = (ToSettings() with { Name = name }).Save();
        AppServices.Session.ReportStatus($"Brush preset saved: {file}");
        ReloadPresets();
        Preset = name;
    }

    public BrushSettings ToSettings() => new()
    {
        Name = Preset ?? "Custom", Size = (float)Size, Hardness = (float)Hardness, Flow = (float)Flow, Opacity = (float)Opacity, Spacing = (float)Spacing,
        SizeJitter = (float)SizeJitter, AngleJitter = (float)(AngleJitter / 180), FollowStroke = FollowStroke, Smoothing = (float)Smoothing,
        Alpha = Alpha == RoundAlpha ? "" : Alpha ?? "", PressureSize = PressureSize, PressureFlow = PressureFlow, Occlusion = Occlusion,
        Color = ColorError == null ? ColorHex : "#B0B0B0", Roughness = (float)Roughness, Metallic = (float)Metallic, Height = (float)HeightValue, Emission = EmissionHex,
        Specular = Avalonia.Media.Color.TryParse(SpecularHex, out _) ? SpecularHex : "#383838",
        UseColor = UseColor, UseRoughness = UseRoughness, UseMetallic = UseMetallic, UseHeight = UseHeight, UseEmission = UseEmission,
    };

    /// <summary>The brush as the engine needs it (alpha resolved through the GPU cache).</summary>
    public BrushMaterial ToMaterial(bool erase)
    {
        var s = ToSettings();
        var c = s.ColorLinear; var e = s.EmissionLinear; var sp = s.SpecularLinear;
        var ch = PaintChannels.None;
        if (s.UseColor) ch |= PaintChannels.Color;
        if (s.UseRoughness) ch |= PaintChannels.Roughness;
        if (s.UseMetallic) ch |= PaintChannels.Metallic;
        if (s.UseHeight) ch |= PaintChannels.Height;
        if (s.UseEmission) ch |= PaintChannels.Emission;
        return new BrushMaterial
        {
            Color = new Vector3(c.R, c.G, c.B), Specular = new Vector3(sp.R, sp.G, sp.B), Roughness = s.Roughness, Metallic = s.Metallic, Height = s.Height, Emission = new Vector3(e.R, e.G, e.B),
            Channels = ch, Opacity = s.Opacity, Hardness = s.Hardness, Erase = erase, Occlusion = s.Occlusion, Alpha = AlphaTexture(s.Alpha),
        };
    }

    readonly Dictionary<string, BrushAlpha?> _alphas = [];

    BrushAlpha? AlphaTexture(string name)
    {
        if (name.Length == 0 || AppServices.Gpu is not { } gpu) return null;
        if (_alphas.TryGetValue(name, out var a)) return a;
        var px = BrushAlphas.Load(name);
        return _alphas[name] = px == null ? null : gpu.Engine.CreateAlpha(name, px, BrushAlphas.Size);
    }

    /// <summary>Sets the brush color from the eyedropper (linear color).</summary>
    public void SetPickedColor(Vector4 linear) => ColorHex = new ColorRgba(linear.X, linear.Y, linear.Z).ToSrgbHex()[..7];

    /// <summary>Short text for the panel: what a stroke would change.</summary>
    public void UpdateTarget(Node? target) => Target = target switch
    {
        MaskEffect m => $"Painting into mask '{m.Name}' of '{m.Parent?.Name}'",
        PaintLayer l => $"Painting on layer '{l.Name}'",
        _ => "Select a paint layer or a paint mask to paint",
    };
}
