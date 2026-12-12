namespace SPainter.App.Services;

/// <summary>
/// Viewport look settings that survive a restart (%LOCALAPPDATA%\SPainter\viewport.json).
/// </summary>
public sealed class ViewportPrefs
{
    public string? Environment { get; set; }
    public string Tonemapper { get; set; } = "Neutral";
    public float Exposure { get; set; }
    public bool SunEnabled { get; set; } = true;
    public float SunIntensity { get; set; } = 1.5f;
    public float SunAzimuth { get; set; } = 0.9f;
    public bool ShadowCatcher { get; set; } = true;
    public bool AoEnabled { get; set; } = true;
    public bool Fxaa { get; set; } = true;

    static readonly JsonStore<ViewportPrefs> Store = new("viewport.json");
    public static ViewportPrefs Current => Store.Value;
    public static void Change(Action<ViewportPrefs> change) => Store.Change(change);
    public static void SaveNow() => Store.Save();
}
