using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Vortice.Dxc;

namespace SPainter.Gpu;

/// <summary>Where HLSL text comes from: the repo's shaders folder in development (hot reload) or embedded resources in release.</summary>
public interface IShaderSource
{
    string Read(string name);
    event Action<string>? Changed;
}

public sealed class DirectoryShaderSource : IShaderSource, IDisposable
{
    readonly string _dir;
    readonly FileSystemWatcher _watcher;
    public event Action<string>? Changed;

    public DirectoryShaderSource(string dir)
    {
        _dir = dir;
        _watcher = new FileSystemWatcher(dir) { IncludeSubdirectories = true, EnableRaisingEvents = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
        _watcher.Changed += (_, e) => Changed?.Invoke(Path.GetRelativePath(dir, e.FullPath).Replace('\\', '/'));
        _watcher.Renamed += (_, e) => Changed?.Invoke(Path.GetRelativePath(dir, e.FullPath).Replace('\\', '/'));
    }

    public string Read(string name)
    {
        for (var i = 0; ; i++)
        {
            try { return File.ReadAllText(Path.Combine(_dir, name)); }
            catch (IOException) when (i < 5) { Thread.Sleep(30); } // editor still writing
        }
    }

    /// <summary>Finds "shaders" next to SPainter.slnx above the app folder (dev builds only).</summary>
    public static string? FindRepoShaders()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SPainter.slnx")) && Directory.Exists(Path.Combine(d.FullName, "shaders")))
                return Path.Combine(d.FullName, "shaders");
        return null;
    }

    public void Dispose() => _watcher.Dispose();
}

public sealed class EmbeddedShaderSource(Assembly assembly) : IShaderSource
{
    public event Action<string>? Changed { add { } remove { } }

    public string Read(string name)
    {
        var res = assembly.GetManifestResourceNames().FirstOrDefault(r => r.EndsWith("." + name.Replace('/', '.'), StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"Embedded shader '{name}' not found.");
        using var s = assembly.GetManifestResourceStream(res)!;
        return new StreamReader(s).ReadToEnd();
    }
}

/// <summary>Compiled shader. <see cref="Version"/> changes on hot reload so pipelines can rebuild.</summary>
public sealed class ShaderProgram
{
    public byte[] Bytecode { get; internal set; } = [];
    public int Version { get; internal set; }
    public string? Error { get; internal set; }
    internal HashSet<string> Files { get; } = [];
    public string Name { get; init; } = "";
    public string Entry { get; init; } = "";
    public DxcShaderStage Stage { get; init; }
    public string[] Defines { get; init; } = [];
}

/// <summary>Compiles HLSL with DXC (SM 6.6). Resolves #include itself. Recompiles on source change and keeps the old bytecode on errors.</summary>
public sealed partial class ShaderLibrary
{
    readonly IShaderSource _source;
    readonly ILogger _log;
    readonly Dictionary<string, ShaderProgram> _cache = [];
    readonly Lock _lock = new();
    public event Action<ShaderProgram>? Reloaded;

    public ShaderLibrary(IShaderSource source, ILogger logger)
    {
        _source = source;
        _log = logger;
        _source.Changed += OnChanged;
    }

    public ShaderProgram Get(string file, string entry, DxcShaderStage stage, params string[] defines)
    {
        var key = $"{file}|{entry}|{stage}|{string.Join(";", defines)}";
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var p)) return p;
            p = new ShaderProgram { Name = file, Entry = entry, Stage = stage, Defines = defines };
            Compile(p);
            if (p.Error != null) throw new InvalidOperationException(p.Error);
            _cache[key] = p;
            return p;
        }
    }

    void Compile(ShaderProgram p)
    {
        try
        {
            p.Files.Clear();
            var src = Expand(p.Name, p.Files, 0);
            var options = new DxcCompilerOptions { ShaderModel = DxcShaderModel.Model6_6, HLSLVersion = 2021 };
            var defines = p.Defines.Select(d => d.Split('=') is var kv && kv.Length == 2 ? new DxcDefine { Name = kv[0], Value = kv[1] } : new DxcDefine { Name = d, Value = "1" }).ToArray();
            using var result = DxcCompiler.Compile(p.Stage, src, p.Entry, options, p.Name, defines);
            if (result.GetStatus().Failure)
            {
                p.Error = $"{p.Name}:{p.Entry} {result.GetErrors()}";
                _log.LogError("Shader compile failed: {Error}", p.Error);
                return;
            }
            p.Bytecode = result.GetObjectBytecodeArray();
            p.Error = null;
            p.Version++;
        }
        catch (Exception e)
        {
            p.Error = $"{p.Name}:{p.Entry} {e.Message}";
            _log.LogError(e, "Shader load failed");
        }
    }

    string Expand(string name, HashSet<string> files, int depth)
    {
        if (depth > 16) throw new InvalidOperationException("Include depth exceeded at " + name);
        files.Add(name);
        var dir = Path.GetDirectoryName(name)?.Replace('\\', '/') ?? "";
        var text = _source.Read(name);
        return IncludeRegex().Replace(text, m =>
        {
            var inc = string.IsNullOrEmpty(dir) ? m.Groups[1].Value : $"{dir}/{m.Groups[1].Value}";
            return files.Contains(inc) ? "" : Expand(inc, files, depth + 1);
        });
    }

    void OnChanged(string file)
    {
        List<ShaderProgram> hit;
        lock (_lock) hit = _cache.Values.Where(p => p.Files.Contains(file)).ToList();
        foreach (var p in hit)
        {
            lock (_lock) Compile(p);
            if (p.Error == null)
            {
                _log.LogInformation("Shader reloaded: {Name}:{Entry} v{Version}", p.Name, p.Entry, p.Version);
                Reloaded?.Invoke(p);
            }
        }
    }

    [GeneratedRegex("""^\s*#include\s+"([^"]+)"\s*$""", RegexOptions.Multiline)]
    private static partial Regex IncludeRegex();
}
