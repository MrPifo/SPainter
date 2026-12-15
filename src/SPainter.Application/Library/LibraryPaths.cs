namespace SPainter.Application.Library;

/// <summary>User library folders (Documents\SPainter\Library). Created on first use so the user can drop files in.</summary>
public static class LibraryPaths
{
    /// <summary>
    /// HDRIs that ship with the app (HDRI next to the exe). In a dev build the repo's assets\hdri is used directly,
    /// so new files show up without rebuilding.
    /// </summary>
    public static string BuiltInHdri { get; } = FindRepoFolder("assets", "hdri") ?? Path.Combine(AppContext.BaseDirectory, "HDRI");

    static string? FindRepoFolder(params string[] parts)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SPainter.slnx")))
            {
                var p = Path.Combine([d.FullName, .. parts]);
                return Directory.Exists(p) ? p : null;
            }
        return null;
    }

    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SPainter", "Library");
    public static string Hdri => Path.Combine(Root, "HDRI");
    public static string Materials => Path.Combine(Root, "Materials");
    public static string SmartMaterials => Path.Combine(Root, "SmartMaterials");
    public static string ExportTemplates => Path.Combine(Root, "ExportTemplates");
    public static string Brushes => Path.Combine(Root, "Brushes");
    public static string Alphas => Path.Combine(Root, "Alphas");
    public static string Textures => Path.Combine(Root, "Textures");
    public static string Decals => Path.Combine(Root, "Decals");

    public static void EnsureCreated()
    {
        foreach (var d in new[] { Hdri, Materials, SmartMaterials, ExportTemplates, Brushes, Alphas, Textures }) Directory.CreateDirectory(d);
        var readme = Path.Combine(Hdri, "README.txt");
        if (!File.Exists(readme))
            File.WriteAllText(readme, "Your own HDRIs: put equirectangular .hdr files (Radiance RGBE, for example from polyhaven.com) here.\r\n" +
                                      "They show up in the environment list of the viewport, after the HDRIs that ship with SPainter.\r\n");
    }
}
