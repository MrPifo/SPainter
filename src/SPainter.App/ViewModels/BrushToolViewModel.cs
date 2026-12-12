using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.App.Services;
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
    [ObservableProperty] public partial IReadOnlyList<string> Alphas { get; set; } = [];
    [ObservableProperty] public partial string? Alpha { get; set; } = RoundAlpha;
    [ObservableProperty] public partial double Size { get; set; } = 40;
    [ObservableProperty] public partial double Hardness { get; set; } = 0.6;
    [ObservableProperty] public partial double Flow { get; set; } = 0.6;
    [ObservableProperty] public partial double Opacity { get; set; } = 1;
    [ObservableProperty] public partial double Spacing { get; set; } = 0.12;
    [ObservableProperty] public partial double SizeJitter { get; set; }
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

    public event Action? Changed;

    public BrushToolViewModel()
    {
        ReloadPresets();
        Preset = "Round";
    }

    public void ReloadPresets()
    {
        Presets = BrushSettings.LoadPresets().Select(p => p.Name).ToList();
        Alphas = [RoundAlpha, .. BrushAlphas.Names()];
    }

    public PaintTool CurrentTool => Tool;
    public SymmetryAxis SymmetryAxis => Enum.TryParse<SymmetryAxis>(Symmetry, out var a) ? a : SymmetryAxis.None;
    public FillMode FillMode => Enum.TryParse<FillMode>(Fill, out var f) ? f : FillMode.Island;

    partial void OnToolChanged(PaintTool value)
    {
        ToolName = value.ToString();
        foreach (var n in new[] { nameof(IsNavigate), nameof(IsPaint), nameof(IsErase), nameof(IsFill), nameof(IsPicker) }) OnPropertyChanged(n);
        Changed?.Invoke();
    }

    public bool IsNavigate => Tool == PaintTool.Navigate;
    public bool IsPaint => Tool == PaintTool.Paint;
    public bool IsErase => Tool == PaintTool.Erase;
    public bool IsFill => Tool == PaintTool.Fill;
    public bool IsPicker => Tool == PaintTool.Picker;
    partial void OnToolNameChanged(string? value) { if (Enum.TryParse<PaintTool>(value, out var t) && t != Tool) Tool = t; }
    partial void OnSizeChanged(double value) => Changed?.Invoke();

    partial void OnPresetChanged(string? value)
    {
        if (value == null || BrushSettings.LoadPresets().FirstOrDefault(p => p.Name == value) is not { } b) return;
        Size = b.Size; Hardness = b.Hardness; Flow = b.Flow; Opacity = b.Opacity; Spacing = b.Spacing;
        SizeJitter = b.SizeJitter; AngleJitter = b.AngleJitter; FollowStroke = b.FollowStroke; Smoothing = b.Smoothing;
        PressureSize = b.PressureSize; PressureFlow = b.PressureFlow; Occlusion = b.Occlusion;
        Alpha = string.IsNullOrEmpty(b.Alpha) ? RoundAlpha : b.Alpha;
        ColorHex = b.Color; Roughness = b.Roughness; Metallic = b.Metallic; HeightValue = b.Height; EmissionHex = b.Emission;
        UseColor = b.UseColor; UseRoughness = b.UseRoughness; UseMetallic = b.UseMetallic; UseHeight = b.UseHeight; UseEmission = b.UseEmission;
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
        SizeJitter = (float)SizeJitter, AngleJitter = (float)AngleJitter, FollowStroke = FollowStroke, Smoothing = (float)Smoothing,
        Alpha = Alpha == RoundAlpha ? "" : Alpha ?? "", PressureSize = PressureSize, PressureFlow = PressureFlow, Occlusion = Occlusion,
        Color = ColorError == null ? ColorHex : "#B0B0B0", Roughness = (float)Roughness, Metallic = (float)Metallic, Height = (float)HeightValue, Emission = EmissionHex,
        UseColor = UseColor, UseRoughness = UseRoughness, UseMetallic = UseMetallic, UseHeight = UseHeight, UseEmission = UseEmission,
    };

    /// <summary>The brush as the engine needs it (alpha resolved through the GPU cache).</summary>
    public BrushMaterial ToMaterial(bool erase)
    {
        var s = ToSettings();
        var c = s.ColorLinear; var e = s.EmissionLinear;
        var ch = PaintChannels.None;
        if (s.UseColor) ch |= PaintChannels.Color;
        if (s.UseRoughness) ch |= PaintChannels.Roughness;
        if (s.UseMetallic) ch |= PaintChannels.Metallic;
        if (s.UseHeight) ch |= PaintChannels.Height;
        if (s.UseEmission) ch |= PaintChannels.Emission;
        return new BrushMaterial
        {
            Color = new Vector3(c.R, c.G, c.B), Roughness = s.Roughness, Metallic = s.Metallic, Height = s.Height, Emission = new Vector3(e.R, e.G, e.B),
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
