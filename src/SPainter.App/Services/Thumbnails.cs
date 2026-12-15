using SPainter.Core.Config;
using System.IO.Hashing;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using SPainter.Application.Library;
using SPainter.Application.Painting;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Imaging;
using SPainter.Engine;
using SPainter.Export;
using SPainter.IO.Images;
using SPainter.Rendering;

namespace SPainter.App.Services;

/// <summary>
/// Shelf thumbnails (128 px PNG, cached in %LOCALAPPDATA%\SPainter\thumbs by content). Images, alphas and HDRIs are
/// made on the CPU; smart materials render on the GPU on a preview sphere with their own small engine.
/// </summary>
public static class Thumbnails
{
    public static int Size { get; } = AppConfig.Limits.Images.ThumbnailSize;
    static readonly string Cache = Path.Combine(AppServices.DataDir, "thumbs");
    static MaterialPreview? _preview;

    public static Bitmap? Get(LibraryItem item)
    {
        try
        {
            var file = Path.Combine(Cache, Key(item) + ".png");
            if (!File.Exists(file))
            {
                var rgba = Make(item);
                if (rgba == null) return null;
                Directory.CreateDirectory(Cache);
                using var fs = File.Create(file);
                Encoders.WritePng(fs, rgba, Size, Size, 4, 1, System.IO.Compression.CompressionLevel.Fastest, 1);
            }
            return new Bitmap(file);
        }
        catch (Exception e)
        {
            AppServices.Log<LibraryIndex>().LogWarning(e, "Thumbnail failed for {Item}", item.Name);
            return null;
        }
    }

    static string Key(LibraryItem item)
    {
        var sb = new StringBuilder(item.Key);
        foreach (var f in new[] { item.Source, item.PreviewImage }.Where(f => f != null && File.Exists(f))) sb.Append(File.GetLastWriteTimeUtc(f!).Ticks);
        if (item.Kind == LibraryKind.SmartMaterial) sb.Append(SpecJson(item));
        if (item.Kind == LibraryKind.Decal) sb.Append(Decal(item)?.Spec.ToJsonString());
        return Convert.ToHexString(XxHash3.Hash(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    static string? SpecJson(LibraryItem item) => item.BuiltIn
        ? BuiltInSmartMaterials.All.FirstOrDefault(b => b.Name == item.Name)?.Json
        : File.Exists(item.Source) ? File.ReadAllText(item.Source) : null;

    /// <summary>Layers of a smart material item (built-in or file).</summary>
    static byte[]? Make(LibraryItem item) => item.Kind switch
    {
        LibraryKind.Decal => Decal(item) is { } decal ? DecalPreview(decal) : null,
        LibraryKind.Alpha => Gray(BrushAlphas.Load(item.Name), BrushAlphas.Size),
        LibraryKind.Brush => Gray(BrushAlphas.Load(BrushSettings.LoadPresets().FirstOrDefault(b => b.Name == item.Name)?.Alpha ?? "") ?? RoundAlpha(), BrushAlphas.Size),
        LibraryKind.Hdri => Hdri(item.Source),
        LibraryKind.SmartMaterial => item.SmartLayers() is { } layers ? Preview(layers) : null,
        LibraryKind.Material when item.PreviewImage == null && File.Exists(item.Source) => JsonNode.Parse(File.ReadAllText(item.Source))?["layer"] is JsonObject l ? Preview([l.DeepClone()]) : null,
        _ => item.PreviewImage != null && File.Exists(item.PreviewImage) ? ImageFile.ResizeSquare(ImageFile.LoadRgba(item.PreviewImage), Size).Pixels : null,
    };

    static DecalLibrary.Decal? Decal(LibraryItem item) => DecalLibrary.All().FirstOrDefault(d => d.Key == item.Source);
    /// <summary>The decal large on the front of the preview sphere.</summary>
    static byte[]? DecalPreview(DecalLibrary.Decal decal)
    {
        var front = System.Numerics.Vector3.Normalize(new(0.46f, 0.3f, 0.84f)); // towards the preview camera
        var spec = StackSpec.ObjectSpec(DecalLibrary.Create(decal, Placement.At(front * MaterialPreview.Radius, front)));
        spec["parameters"]!["shape"] = decal.Spec["parameters"]!["shape"]?.DeepClone();
        spec["parameters"]!["size"] = 0.3;
        return Preview([new JsonObject { ["type"] = "fill", ["parameters"] = new JsonObject { ["baseColor"] = "#6A6E74", ["roughness"] = 0.55 } },
            new JsonObject { ["type"] = "object", ["objects"] = new JsonArray { spec } }]);
    }

    static byte[] RoundAlpha()
    {
        var px = new byte[BrushAlphas.Size * BrushAlphas.Size];
        for (var y = 0; y < BrushAlphas.Size; y++)
            for (var x = 0; x < BrushAlphas.Size; x++)
            {
                float u = (x + 0.5f) / BrushAlphas.Size * 2 - 1, v = (y + 0.5f) / BrushAlphas.Size * 2 - 1;
                px[y * BrushAlphas.Size + x] = (byte)(Math.Clamp((1 - MathF.Sqrt(u * u + v * v)) * 2.5f, 0, 1) * 255);
            }
        return px;
    }

    static byte[]? Gray(byte[]? gray, int size)
    {
        if (gray == null) return null;
        var small = ImageFile.ResizeSquare(new Image8(size, size, 1, gray), Size).Pixels;
        var rgba = new byte[Size * Size * 4];
        for (var i = 0; i < small.Length; i++)
        {
            var v = (byte)(30 + small[i] * 200 / 255);
            rgba[i * 4] = v; rgba[i * 4 + 1] = v; rgba[i * 4 + 2] = v; rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    static byte[] Hdri(string path)
    {
        var img = RadianceHdr.Load(path, 256);
        var rgba = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var sx = x * img.Width / Size; var sy = (int)((y + 0.5f) / Size * img.Height);
                var i = (sy * img.Width + sx) * 4;
                for (var c = 0; c < 3; c++)
                {
                    var v = img.Pixels[i + c];
                    v = v / (1 + v); // Reinhard
                    rgba[(y * Size + x) * 4 + c] = (byte)(Math.Clamp(MathF.Pow(v, 1 / 2.2f), 0, 1) * 255);
                }
                rgba[(y * Size + x) * 4 + 3] = 255;
            }
        return rgba;
    }

    static byte[]? Preview(JsonArray layers)
    {
        if (AppServices.Gpu is not { } gpu) return null;
        _preview ??= new MaterialPreview(gpu);
        return _preview.Render(layers);
    }
}

/// <summary>Renders a layer stack on a sphere (own engine and renderer, 256 px maps).</summary>
sealed class MaterialPreview(GpuContext gpu)
{
    readonly MaterialEngine _engine = new(gpu.Device, gpu.Shaders, AppServices.Log<MaterialPreview>()) { ImageLoader = gpu.Engine.ImageLoader };
    readonly ViewportRenderer _renderer = new(gpu.Device, gpu.Shaders, AppServices.Log<MaterialPreview>());
    readonly Project _project = Project.CreateDefault(SPainter.Core.Geometry.ModelData.Sphere());
    CommandBus? _bus;
    public static float Radius { get; } = SPainter.Core.Geometry.ModelData.Sphere().Bounds() is var (min, max) ? (max.X - min.X) / 2 : 1;

    public byte[] Render(JsonArray layers)
    {
        _bus ??= new CommandBus(_project);
        var set = _project.TextureSets[0];
        if (set.Resolution != 512) _bus.Execute(LayerCommands.SetResolution(set, 512));
        foreach (var l in set.Stack.Layers.ToList()) _bus.Execute(new RemoveLayerCommand(l));
        foreach (var spec in layers.OfType<JsonObject>()) StackSpec.AddLayer(_bus, set.Stack, (JsonObject)spec.DeepClone(), CommandOrigin.System);
        _engine.SetModel(_project.Mesh.Model);
        var maps = _engine.Update(set, true)!.Maps;
        _renderer.Environment = gpu.Environment;
        _renderer.Draws = _engine.Model!.Parts.SelectMany(p => p.Source.SubmeshesOrAll.Select(s => new DrawItem(p, s, maps))).ToList();
        _renderer.Camera.Target = System.Numerics.Vector3.Zero;
        _renderer.Camera.Distance = 2.45f;
        _renderer.Camera.Yaw = 0.5f; _renderer.Camera.Pitch = 0.3f;
        return _renderer.RenderToRgba(Thumbnails.Size, Thumbnails.Size);
    }
}
