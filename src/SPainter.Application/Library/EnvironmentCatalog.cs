using SPainter.Rendering;

namespace SPainter.Application.Library;

/// <summary>One selectable environment: a built-in procedural sky (Path null) or an .hdr file from the HDRI folder.</summary>
public sealed record EnvironmentEntry(string Name, string? Path)
{
    public bool IsFile => Path != null;
    public override string ToString() => Name;
}

/// <summary>
/// Built-in skies, then the HDRIs shipped with the app, then the user's own HDRI folder.
/// Watches the folders and raises Changed (on a worker thread). Names are unique; the first folder wins.
/// </summary>
public sealed class EnvironmentCatalog : IDisposable
{
    readonly List<FileSystemWatcher> _watchers = [];
    readonly Timer _debounce;
    public IReadOnlyList<EnvironmentEntry> Entries { get; private set; } = [];
    public IReadOnlyList<string> Folders { get; }
    public event Action? Changed;

    public EnvironmentCatalog(params string[] folders)
    {
        Folders = folders;
        _debounce = new Timer(_ => { Scan(); Changed?.Invoke(); });
        Scan();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            var w = new FileSystemWatcher(folder, "*.hdr") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            w.Created += Poke; w.Deleted += Poke; w.Renamed += Poke; w.Changed += Poke;
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    void Poke(object? s, FileSystemEventArgs e) => _debounce.Change(400, Timeout.Infinite);

    void Scan()
    {
        var entries = EnvironmentPresets.Names.Select(n => new EnvironmentEntry(n, null)).ToList();
        foreach (var folder in Folders.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(folder, "*.hdr", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(f);
                if (entries.All(e => !e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) entries.Add(new EnvironmentEntry(name, f));
            }
        Entries = entries;
    }

    public EnvironmentEntry? Find(string name) => Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _debounce.Dispose();
    }
}
