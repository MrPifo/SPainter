using System.Diagnostics;
using System.IO.Hashing;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SPainter.Core.Document;
using SPainter.Engine;

namespace SPainter.Export;

/// <summary>Manifest per texture set, read by the Unity link package (com.sperlich.spainter-link).</summary>
public sealed record ExportManifest
{
    public int Schema { get; init; } = 1;
    public string App { get; init; } = "SPainter";
    public required string Mesh { get; init; }
    public required string Set { get; init; }
    public required string Material { get; init; }
    public string? Shader { get; init; }
    public required string Template { get; init; }
    public required string NormalConvention { get; init; }
    public required List<ManifestMap> Maps { get; init; }
    public string Exported { get; init; } = DateTime.UtcNow.ToString("O");
}

public sealed record ManifestMap(string Name, string File, string Hash, bool Srgb, bool NormalMap, string? Property, string? Keyword, int BitDepth);

public sealed record ExportReport(int Written, int Skipped, TimeSpan Gpu, TimeSpan Total, IReadOnlyList<string> Files)
{
    /// <summary>Manifests written (one per texture set).</summary>
    public IReadOnlyList<string> Manifests { get; init; } = [];
    /// <summary>Result of the Unity live link, or null when not used.</summary>
    public string? Unity { get; init; }
    public override string ToString() => $"{Written} maps written, {Skipped} unchanged, {Total.TotalMilliseconds:0} ms (GPU {Gpu.TotalMilliseconds:0} ms){(Unity != null ? $", Unity: {Unity}" : "")}";
}

/// <summary>
/// Writes all maps of all texture sets with a template. GPU packing (with dilation) runs on the caller's thread,
/// encoding runs in parallel on the thread pool. Unchanged maps (same pixel hash) are not rewritten, so Unity
/// does not reimport them. Files are written to a temp name and moved into place (no half-written textures).
/// </summary>
public sealed class Exporter(MaterialEngine engine, ILogger log)
{
    /// <summary>The user's bit depth for all PNG maps, 0 = as the template says. TGA only holds 8 bit and stays.</summary>
    public static int BitDepth { get; set; }
    public async Task<ExportReport> ExportAsync(Project project, ExportTemplate template, string folder, CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        var gpu = TimeSpan.Zero;
        Directory.CreateDirectory(folder);
        var meshName = Sanitize(project.Mesh.IsDefaultMesh ? project.Name : Path.GetFileNameWithoutExtension(project.Mesh.SourcePath));
        var encodes = new List<Task<(string File, bool Written)>>();
        var manifests = new List<(string Path, ExportManifest Manifest)>();
        foreach (var set in project.ActiveSets)
        {
            ct.ThrowIfCancellationRequested();
            using var full = engine.FullResolution(set); // the viewport may work on smaller maps
            var setName = Sanitize(set.Name);
            var manifestPath = Path.Combine(folder, $"{meshName}_{setName}.spainter.json");
            var previous = ReadManifest(manifestPath);
            var mapEntries = new List<ManifestMap>();
            foreach (var map in template.Maps)
            {
                var spec = BitDepth != 0 && map.Format == ImageFormat.Png ? map with { BitDepth = BitDepth } : map;
                if (spec.Optional && !UsesEmission(set)) continue;
                var sw = Stopwatch.StartNew();
                var rgba = engine.Pack(set, new ExportChannels(spec.Sources[0], spec.Sources[1], spec.Sources[2], spec.Sources[3]),
                    spec.Srgb, template.Normal == NormalConvention.DirectX, spec.BitDepth == 16);
                gpu += sw.Elapsed;
                var size = set.Resolution;
                var file = template.FileNamePattern.Replace("{mesh}", meshName).Replace("{set}", setName).Replace("{map}", spec.Name)
                           + (spec.Format == ImageFormat.Png ? ".png" : ".tga");
                var path = Path.Combine(folder, file);
                var hash = Convert.ToHexString(BitConverter.GetBytes(XxHash3.HashToUInt64(rgba))) + $"-{spec.Channels}-{spec.BitDepth}";
                mapEntries.Add(new ManifestMap(spec.Name, file, hash, spec.Srgb, spec.UnityNormalMap, spec.UnityProperty, spec.UnityKeyword, spec.BitDepth));
                var unchanged = previous?.Maps.FirstOrDefault(m => m.File == file)?.Hash == hash && File.Exists(path);
                if (unchanged) { encodes.Add(Task.FromResult((file, false))); continue; }
                encodes.Add(Task.Run(() => { Write(path, rgba, size, spec); return (file, true); }, ct));
            }
            manifests.Add((manifestPath, new ExportManifest
            {
                Mesh = meshName, Set = set.Name, Material = $"{meshName}_{setName}", Shader = template.UnityShader, Template = template.Id,
                NormalConvention = template.Normal.ToString(), Maps = mapEntries,
            }));
        }
        var results = await Task.WhenAll(encodes);
        // Manifests last: the Unity link reacts to them, so all textures must be in place first.
        foreach (var (path, manifest) in manifests) WriteAtomic(path, s => JsonSerializer.Serialize(s, manifest, ExportTemplate.Json));
        var report = new ExportReport(results.Count(r => r.Written), results.Count(r => !r.Written), gpu, total.Elapsed, results.Select(r => r.File).ToList())
        { Manifests = manifests.Select(m => m.Path).ToList() };
        // Unity live link: import right away when Unity listens and the folder is inside its project.
        if (template.UnityShader != null && report.Written > 0 && UnityLink.IsInUnityProject(folder))
        {
            var status = await UnityLink.PingAsync();
            if (status.Connected)
            {
                var sw = Stopwatch.StartNew();
                foreach (var m in report.Manifests) await UnityLink.ReimportAsync(m);
                report = report with { Unity = $"reimported in {sw.Elapsed.TotalMilliseconds:0} ms", Total = total.Elapsed };
            }
            else report = report with { Unity = "not connected (imports when Unity gets focus)" };
        }
        log.LogInformation("Export {Template} to {Folder}: {Report}", template.Id, folder, report);
        return report;
    }

    static bool UsesEmission(TextureSet set)
    {
        bool Walk(ILayerContainer c) => c.Layers.Any(l => l.Visible && (l is FillLayer f && f.Parameters.Get<bool>("useEmission") || l is ObjectLayer o && o.Objects.Any(x => x.Parameters.Get<bool>("useEmission")) || l is GroupLayer g && Walk(g)));
        return Walk(set.Stack);
    }

    static void Write(string path, byte[] rgba, int size, ExportMapSpec spec)
    {
        var bpc = spec.BitDepth == 16 ? 2 : 1;
        var px = Extract(rgba, size * size, spec.Channels, bpc);
        WriteAtomic(path, s =>
        {
            if (spec.Format == ImageFormat.Png) Encoders.WritePng(s, px, size, size, spec.Channels, bpc, System.IO.Compression.CompressionLevel.Fastest, 1);
            else if (bpc == 1) Encoders.WriteTga(s, px, size, size, spec.Channels);
            else throw new InvalidOperationException($"TGA cannot store {spec.BitDepth}-bit data. Use PNG for map '{spec.Name}'.");
        });
    }

    /// <summary>RGBA (8 or 16 bit per channel) to 1, 3 or 4 channels.</summary>
    static byte[] Extract(byte[] rgba, int texels, int channels, int bpc)
    {
        if (channels == 4) return rgba;
        var dst = new byte[texels * channels * bpc];
        var stride = 4 * bpc;
        for (var i = 0; i < texels; i++)
            Buffer.BlockCopy(rgba, i * stride, dst, i * channels * bpc, channels * bpc);
        return dst;
    }

    static void WriteAtomic(string path, Action<Stream> write)
    {
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) write(fs);
        File.Move(tmp, path, true);
    }

    static ExportManifest? ReadManifest(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ExportManifest>(File.ReadAllText(path), ExportTemplate.Json) : null; }
        catch (Exception) { return null; }
    }

    static string Sanitize(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return s.Length == 0 ? "Untitled" : s;
    }
}
