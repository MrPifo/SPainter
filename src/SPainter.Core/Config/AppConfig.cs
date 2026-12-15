namespace SPainter.Core.Config;

/// <summary>Developer configuration from config/*.toml, read once. What a value means and what is allowed stands in the file.</summary>
public static class AppConfig
{
    public static LimitsConfig Limits { get; } = TomlConfig.Load<LimitsConfig>("limits.toml");
    public static BehaviorConfig Behavior { get; } = TomlConfig.Load<BehaviorConfig>("behavior.toml");
    public static ThemeConfig Theme { get; } = TomlConfig.Load<ThemeConfig>("theme.toml");
    public static StyleConfig Style { get; } = TomlConfig.Load<StyleConfig>("style.toml");
    public static ShortcutsConfig Shortcuts { get; } = TomlConfig.Load<ShortcutsConfig>("shortcuts.toml");
}
#region limits.toml
public sealed class LimitsConfig
{
    public PaintLimits Paint { get; set; } = null!;
    public LayerLimits Layers { get; set; } = null!;
    public EngineLimits Engine { get; set; } = null!;
    public GroundLimits Ground { get; set; } = null!;
    public EnvironmentLimits Environment { get; set; } = null!;
    public ViewportLimits Viewport { get; set; } = null!;
    public GpuLimits Gpu { get; set; } = null!;
    public NetworkLimits Network { get; set; } = null!;
    public HistoryLimits History { get; set; } = null!;
    public ImageLimits Images { get; set; } = null!;
}
public sealed class PaintLimits
{
    [In(16, 256, PowerOfTwo = true)] public int TileSize { get; set; }
    [In(256, 65536)] public int MaxDabs { get; set; }
}
public sealed class LayerLimits
{
    [In(1, 8)] public int MaxDepth { get; set; }
    [In(1, 64)] public int MaxDroppedSets { get; set; }
}
public sealed class EngineLimits
{
    [In(64, 4096)] public int FillSlots { get; set; }
    [In(64, 16384)] public int ObjectSlots { get; set; }
    [In(256, 262144)] public int PathPointSlots { get; set; }
    [In(65536, 16777216)] public int BakeBandPixels { get; set; }
    [In(65536, 16777216)] public int AoBandPixels { get; set; }
}
public sealed class GroundLimits
{
    [In(64, 2048, PowerOfTwo = true)] public int Size { get; set; }
    [In(8, 512)] public int Samples { get; set; }
}
public sealed class EnvironmentLimits
{
    [In(128, 2048, PowerOfTwo = true)] public int CubeSize { get; set; }
    [In(64, 1024, PowerOfTwo = true)] public int SpecularSize { get; set; }
    [In(16, 128, PowerOfTwo = true)] public int IrradianceSize { get; set; }
    [In(2, 7)] public int SpecularMips { get; set; }
    [In(64, 4096)] public int SpecularSamples { get; set; }
    [In(64, 8192)] public int IrradianceSamples { get; set; }
    public string DefaultSky { get; set; } = "";
    [In(512, 8192)] public int MaxHdriWidth { get; set; }
}
public sealed class ViewportLimits
{
    [In(2, 8, PowerOfTwo = true)] public int Msaa { get; set; }
    [In(3, 6)] public int FrameSlots { get; set; }
}
public sealed class GpuLimits
{
    [In(4096, 1000000)] public int BindlessDescriptors { get; set; }
    [In(64, 2048)] public int RenderTargets { get; set; }
    [In(16, 512)] public int DepthTargets { get; set; }
    [In(16, 512)] public int TimerPasses { get; set; }
}
public sealed class NetworkLimits
{
    [In(1024, 65535)] public int McpPort { get; set; }
    [In(1024, 65535)] public int UnityLinkPort { get; set; }
    [In(1, 600)] public int UnityTimeoutSeconds { get; set; }
    [In(100, 10000)] public int UnityPingMs { get; set; }
}
public sealed class HistoryLimits
{
    [In(10, 1000)] public int UndoSteps { get; set; }
}
public sealed class ImageLimits
{
    [In(32, 512)] public int ThumbnailSize { get; set; }
    [In(64, 1024)] public int BrushAlphaSize { get; set; }
    [In(256, 8192)] public int ScreenshotMax { get; set; }
}
#endregion
#region behavior.toml
public sealed class BehaviorConfig
{
    public CameraBehavior Camera { get; set; } = null!;
    public BrushBehavior Brush { get; set; } = null!;
    public View2dBehavior View2d { get; set; } = null!;
    public BakeBehavior Bake { get; set; } = null!;
    public AppBehavior App { get; set; } = null!;
}
public sealed class BrushBehavior
{
    [In(0, 400)] public float LazyRadius { get; set; }
}
public sealed class CameraBehavior
{
    [In(0.001, 0.05)] public float OrbitSpeed { get; set; }
    [In(0.5, 0.99)] public float ZoomStep { get; set; }
    [In(0.2, 2.0)] public float FieldOfView { get; set; }
    [In(2, 100)] public float Smoothing { get; set; }
    [In(0.5, 1.55)] public float PitchLimit { get; set; }
    [In(0.001, 1)] public float MinDistance { get; set; }
    [In(10, 10000)] public float MaxDistance { get; set; }
    [In(1, 3)] public float FrameMargin { get; set; }
    [In(-6.3, 6.3)] public float StartYaw { get; set; }
    [In(-1.5, 1.5)] public float StartPitch { get; set; }
    [In(-6.3, 6.3)] public float PreviewYaw { get; set; }
    [In(-1.5, 1.5)] public float PreviewPitch { get; set; }
    [In(0.1, 100)] public float StartDistance { get; set; }
}
public sealed class View2dBehavior
{
    [In(1.01, 2)] public float ZoomStep { get; set; }
    [In(0.001, 1)] public float MinZoom { get; set; }
    [In(2, 10000)] public float MaxZoom { get; set; }
    [In(0.1, 4)] public float StartZoom { get; set; }
    [In(0, 10000000)] public int WireframeMaxTriangles { get; set; }
}
public sealed class BakeBehavior
{
    [In(50, 5000)] public int HintDelayMs { get; set; }
    [In(8, 16, PowerOfTwo = true)] public int StoredColorBits { get; set; }
    [In(4, 16, PowerOfTwo = true)] public int StoredMonoBits { get; set; }
}
public sealed class AppBehavior
{
    [In(0, 50)] public int RecentFiles { get; set; }
    [In(1, 60)] public int AutosaveMinutes { get; set; }
    [In(100, 5000)] public int SaveDelayMs { get; set; }
    [In(100, 5000)] public int HintRefreshMs { get; set; }
    [In(100, 5000)] public int StatsRefreshMs { get; set; }
    [In(200, 10000)] public int ConfirmIconMs { get; set; }
}
#endregion
#region theme.toml, shortcuts.toml
/// <summary>Color sections: key = resource name without the "Color" / "Brush" ending.</summary>
public sealed class ThemeConfig
{
    public Dictionary<string, string> Accent { get; set; } = null!;
    public Dictionary<string, string> Surface { get; set; } = null!;
    public Dictionary<string, string> Line { get; set; } = null!;
    public Dictionary<string, string> Text { get; set; } = null!;
    public Dictionary<string, string> Status { get; set; } = null!;
    public Dictionary<string, string> Button { get; set; } = null!;
    public Dictionary<string, string> Shadow { get; set; } = null!;
    public Dictionary<string, string> Font { get; set; } = null!;
    public Dictionary<string, string> Palette { get; set; } = null!;
    public IEnumerable<KeyValuePair<string, string>> Colors => Accent.Concat(Surface).Concat(Line).Concat(Text).Concat(Status).Concat(Button);
}
public sealed class ShortcutsConfig
{
    public Dictionary<string, string> Keys { get; set; } = null!;
}
#endregion
#region style.toml
/// <summary>Published as resources named section + key, for example FontBody or SizeLabelColumn.</summary>
public sealed class StyleConfig
{
    public FontStyleConfig Font { get; set; } = null!;
    public SizeStyle Size { get; set; } = null!;
    public ButtonStyle Button { get; set; } = null!;
    public RadiusStyle Radius { get; set; } = null!;
    public SpaceStyle Space { get; set; } = null!;
    public MotionStyle Motion { get; set; } = null!;
}
public sealed class FontStyleConfig
{
    [In(8, 24)] public double Small { get; set; }
    [In(8, 24)] public double Body { get; set; }
    [In(8, 24)] public double Menu { get; set; }
    [In(8, 32)] public double Title { get; set; }
}
public sealed class SizeStyle
{
    [In(20, 60)] public double MenuBar { get; set; }
    [In(16, 48)] public double Input { get; set; }
    [In(16, 48)] public double InputCompact { get; set; }
    [In(20, 48)] public double Item { get; set; }
    [In(16, 48)] public double Row { get; set; }
    [In(16, 48)] public double RowEffect { get; set; }
    [In(24, 96)] public double MaskPreview { get; set; }
    [In(48, 128)] public double MaskTile { get; set; }
    [In(320, 800)] public double MaskPicker { get; set; }
    [In(240, 900)] public double MaskPickerHeight { get; set; }
    [In(2, 24)] public double Progress { get; set; }
    [In(48, 240)] public double LabelColumn { get; set; }
    [In(48, 240)] public double SettingsLabelColumn { get; set; }
    [In(32, 160)] public double ValueColumn { get; set; }
    [In(12, 48)] public double Swatch { get; set; }
    [In(120, 220)] public double Picker { get; set; }
    [In(4, 24)] public double PickerRing { get; set; }
    [In(160, 600)] public double CardWidth { get; set; }
    [In(300, 900)] public double PanelMax { get; set; }
    [In(160, 480)] public double ProjectTile { get; set; }
    [In(260, 520)] public double StartSide { get; set; }
    [In(18, 40)] public double Field { get; set; }
    [In(20, 48)] public double Header { get; set; }
    [In(18, 40)] public double IconButton { get; set; }
    [In(48, 160)] public double Tile { get; set; }
    [In(18, 40)] public double StatusBar { get; set; }
    [In(56, 200)] public double InlineField { get; set; }
    [In(60, 400)] public double AreaMin { get; set; }
}
public sealed class ButtonStyle
{
    [In(16, 64)] public double SmallHeight { get; set; }
    [In(16, 64)] public double Height { get; set; }
    [In(16, 64)] public double BigHeight { get; set; }
    [In(8, 24)] public double SmallFont { get; set; }
    [In(8, 24)] public double Font { get; set; }
    [In(8, 24)] public double BigFont { get; set; }
    [In(8, 32)] public double SmallIcon { get; set; }
    [In(8, 32)] public double Icon { get; set; }
    [In(8, 32)] public double BigIcon { get; set; }
    [In(0, 48)] public double SmallPadding { get; set; }
    [In(0, 48)] public double Padding { get; set; }
    [In(0, 48)] public double BigPadding { get; set; }
    [In(0, 16)] public double Radius { get; set; }
}
public sealed class RadiusStyle
{
    [In(0, 16)] public double Control { get; set; }
    [In(0, 16)] public double Card { get; set; }
    [In(0, 16)] public double Check { get; set; }
    [In(0, 16)] public double Progress { get; set; }
}
/// <summary>Thickness texts: "x", "x,y" or "left,top,right,bottom".</summary>
public sealed class SpaceStyle
{
    public string Picker { get; set; } = "";
    public string Row { get; set; } = "";
    public string Tooltip { get; set; } = "";
    public string Card { get; set; } = "";
    public string Overlay { get; set; } = "";
    public string Footer { get; set; } = "";
    public string Tab { get; set; } = "";
    public string Compact { get; set; } = "";
    public string Scrollbar { get; set; } = "";
    public string Panel { get; set; } = "";
    public string Group { get; set; } = "";
    public string Header { get; set; } = "";
}
public sealed class MotionStyle
{
    [In(0, 1000)] public int HoverMs { get; set; }
    [In(0, 1000)] public int PressMs { get; set; }
    [In(0, 1000)] public int TooltipMs { get; set; }
    [In(0, 1000)] public int PopupFadeMs { get; set; }
    [In(0, 1000)] public int PopupMoveMs { get; set; }
    [In(500, 20000)] public int ToastMs { get; set; }
}
#endregion
