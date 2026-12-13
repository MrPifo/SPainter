namespace SPainter.IO.ProjectFiles;

/// <summary>
/// The packed mesh maps live here, not in the project: one file per bake, named by <see cref="BakeData.Id"/>. A project only keeps the id,
/// so it stays small. A missing file (other PC, cleared cache) means the maps have to be baked again.
/// </summary>
public static class BakeCache
{
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPainter", "cache", "bakes");

    static string FileOf(Guid id) => Path.Combine(Folder, id.ToString("N") + ".bake");

    /// <summary>A bake never changes, so an existing file is kept. Data without maps (not found on load) writes nothing.</summary>
    public static void Write(BakeData bake)
    {
        var file = FileOf(bake.Id);
        if (bake.Maps.Length == 0 || File.Exists(file)) return;
        Directory.CreateDirectory(Folder);
        var tmp = file + ".tmp";
        using (var w = new BinaryWriter(File.Create(tmp)))
        {
            w.Write(bake.Maps.Length);
            foreach (var map in bake.Maps) { w.Write(map.Length); w.Write(map); }
        }
        File.Move(tmp, file, true);
    }

    /// <summary>The maps of a bake, empty if they are not (or no longer) in the cache.</summary>
    public static byte[][] Read(Guid id)
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(FileOf(id)));
            var maps = new byte[r.ReadInt32()][];
            for (var i = 0; i < maps.Length; i++)
            {
                var length = r.ReadInt32();
                maps[i] = r.ReadBytes(length);
                if (maps[i].Length != length) return [];
            }
            return maps;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OverflowException) { return []; }
    }

    public static long Bytes => Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles().Sum(f => f.Length) : 0;

    public static void Clear()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.EnumerateFiles(Folder))
            try { File.Delete(file); } catch (IOException) { }
    }
}
