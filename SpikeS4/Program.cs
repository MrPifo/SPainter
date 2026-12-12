using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.IO.Hashing;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using SpikeS4;
using Vortice.DXGI;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var outRoot = args.Length > 0 ? args[0] : "out";
var templates = new Dictionary<string, MapSpec[]>
{
    ["URP"] = [new("BaseMap", 0, Format.R8G8B8A8_UNorm, 4, 1), new("MetallicSmoothness", 1, Format.R8G8B8A8_UNorm, 4, 1),
               new("Normal", 2, Format.R8G8B8A8_UNorm, 3, 1), new("Occlusion", 3, Format.R8_UNorm, 1, 1), new("Height", 4, Format.R16_UNorm, 1, 2)],
    ["BasicPBR"] = [new("Diffuse", 0, Format.R8G8B8A8_UNorm, 3, 1), new("Normal", 2, Format.R8G8B8A8_UNorm, 3, 1), new("Roughness", 5, Format.R8_UNorm, 1, 1),
                    new("Metallic", 6, Format.R8_UNorm, 1, 1), new("AO", 3, Format.R8_UNorm, 1, 1), new("Displacement", 4, Format.R16_UNorm, 1, 2)],
};
var variants = new (string name, Func<MapSpec, string> ext, CompressionLevel level, int filter)[]
{
    ("tga", m => m.BytesPerChannel == 2 ? "png" : "tga", CompressionLevel.Fastest, 2),
    ("png-fast", _ => "png", CompressionLevel.Fastest, 2),
    ("png-fast-sub", _ => "png", CompressionLevel.Fastest, 1),
    ("png-optimal", _ => "png", CompressionLevel.Optimal, 2),
};

using var gpu = new Gpu();
Console.WriteLine($"GPU: {gpu.AdapterName}, CPU threads: {Environment.ProcessorCount}");
foreach (var size in new[] { 2048, 4096 })
{
    var channels = gpu.CreateChannels(size);
    foreach (var (tname, maps) in templates)
        foreach (var v in variants)
        {
            var runs = new List<(double gpu, double copy, double hash, double enc, double total, long bytes)>();
            var perMap = new double[maps.Length];
            for (var run = 0; run < 3; run++)
            {
                var dir = Path.Combine(outRoot, $"{tname}_{v.name}_{size}");
                Directory.CreateDirectory(dir);
                var total = Stopwatch.StartNew();
                var data = gpu.PackAndReadback(size, maps, out var gpuMs, out var copyMs);
                var hsw = Stopwatch.StartNew();
                var hashes = new ulong[maps.Length];
                Parallel.For(0, maps.Length, m => hashes[m] = XxHash3.HashToUInt64(data[m]));
                var hashMs = hsw.Elapsed.TotalMilliseconds;
                var esw = Stopwatch.StartNew();
                long bytes = 0;
                Parallel.For(0, maps.Length, m =>
                {
                    var ms = Stopwatch.StartNew();
                    var spec = maps[m];
                    var ext = v.ext(spec);
                    var path = Path.Combine(dir, $"Test_{spec.Name}.{ext}");
                    var tmp = path + ".tmp";
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        if (ext == "tga") Encoders.WriteTga(fs, data[m], size, size, spec.Channels);
                        else Encoders.WritePng(fs, data[m], size, size, spec.Channels, spec.BytesPerChannel, v.level, v.filter);
                    }
                    Interlocked.Add(ref bytes, new FileInfo(tmp).Length);
                    File.Move(tmp, path, true);
                    perMap[m] = ms.Elapsed.TotalMilliseconds;
                });
                runs.Add((gpuMs, copyMs, hashMs, esw.Elapsed.TotalMilliseconds, total.Elapsed.TotalMilliseconds, bytes));
            }
            var best = runs.OrderBy(r => r.total).Skip(1).First(); // median of 3
            Console.WriteLine($"{size} {tname,-8} {v.name,-12} total {best.total,7:0} ms | gpu+wait {best.gpu,5:0} | readback copy {best.copy,4:0} | hash {best.hash,4:0} | encode+write {best.enc,6:0} | {best.bytes / 1048576.0,6:0.0} MB | slowest map {perMap.Max(),5:0} ms ({maps[Array.IndexOf(perMap, perMap.Max())].Name})");
        }
    foreach (var c in channels) c.Dispose();
}

// CPU BC7 check (BCnEncoder.Net) on one 2K map
{
    var data = gpu.PackAndReadback(2048, [new("BaseMap", 0, Format.R8G8B8A8_UNorm, 4, 1)], out _, out _);
    foreach (var q in new[] { CompressionQuality.Fast, CompressionQuality.Balanced })
    {
        var enc = new BcEncoder { OutputOptions = { GenerateMipMaps = true, Quality = q, Format = CompressionFormat.Bc7, FileFormat = OutputFileFormat.Dds } };
        var sw = Stopwatch.StartNew();
        using var fs = File.Create(Path.Combine(outRoot, $"BaseMap_bc7_{q}.dds"));
        enc.EncodeToStream(data[0], 2048, 2048, PixelFormat.Rgba32, fs);
        Console.WriteLine($"BC7 2K CPU ({q}, with mips): {sw.Elapsed.TotalMilliseconds:0} ms");
    }
}
