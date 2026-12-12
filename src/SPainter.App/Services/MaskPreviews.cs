using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SPainter.Core.Config;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.App.Services;

/// <summary>Gray previews of mask generators on a flat plane, rendered by the engine and kept in memory by settings.</summary>
public static class MaskPreviews
{
    const int CacheLimit = 400;
    static readonly Dictionary<string, Bitmap> Cache = [];
    static GpuContext? _hooked;

    /// <summary>Mesh and paint masks say nothing on a flat plane; image masks need their image.</summary>
    public static bool CanRender(MaskType type, ParameterBag? values) =>
        type.IsProcedural || type.Category == MaskCategory.Images && !string.IsNullOrEmpty(values?.Get<string>("image"));

    public static Bitmap? Get(MaskType type, ParameterBag? values = null)
    {
        if (AppServices.Gpu is not { } gpu || !CanRender(type, values)) return null;
        if (_hooked != gpu)
        {
            _hooked = gpu;
            gpu.Shaders.Reloaded += _ => Dispatcher.UIThread.Post(Cache.Clear);
        }
        values ??= new ParameterBag(type.Schema);
        var key = type.TypeId + "|" + string.Join("|", type.Schema.Parameters.Select(p => Convert.ToString(values[p.Id], CultureInfo.InvariantCulture)));
        if (Cache.TryGetValue(key, out var hit)) return hit;
        try
        {
            var size = AppConfig.Limits.Images.ThumbnailSize;
            var gray = gpu.Engine.PreviewMask(type, values, size);
            if (Cache.Count >= CacheLimit) Cache.Clear();
            return Cache[key] = ToBitmap(gray, size);
        }
        catch (Exception e)
        {
            AppServices.Log<MaskType>().LogWarning(e, "Mask preview failed for {Type}", type.TypeId);
            return null;
        }
    }

    static WriteableBitmap ToBitmap(byte[] gray, int size)
    {
        var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var target = bitmap.Lock();
        var row = new int[size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++) row[x] = unchecked((int)0xFF000000) | gray[y * size + x] * 0x010101;
            Marshal.Copy(row, 0, target.Address + y * target.RowBytes, size);
        }
        return bitmap;
    }
}
