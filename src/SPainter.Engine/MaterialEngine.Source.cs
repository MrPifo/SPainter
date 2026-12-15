using System.Numerics;

namespace SPainter.Engine;

/// <summary>
/// A picture fixed to the screen that the brush paints with instead of one color: a stencil image, or a captured view
/// (clone). Center and half size are in units of half the screen height, y up.
/// </summary>
public sealed class ScreenSource : IDisposable
{
    readonly Action? _free;
    internal uint Color { get; }
    internal uint Rough { get; }
    internal uint Metal { get; }
    /// <summary>Width divided by height of the picture.</summary>
    public float Aspect { get; }
    public Vector2 Center { get; set; }
    public Vector2 Half { get; set; }
    /// <summary>Tangent of half the vertical field of view of the camera that looks at it.</summary>
    public float TanHalfFov { get; set; }

    internal ScreenSource(uint color, uint rough, uint metal, float aspect, Action? free)
    {
        (Color, Rough, Metal, Aspect, _free) = (color, rough, metal, aspect, free);
        Half = new Vector2(aspect, 1);
    }

    public void Dispose() => _free?.Invoke();
}

public sealed partial class MaterialEngine
{
    /// <summary>An image file as a brush source; its alpha limits the paint. Null when it cannot be read.</summary>
    public ScreenSource? ImageSource(string path)
    {
        var srv = ImageSrv(path);
        return srv == NoTexture || !_images.TryGetValue(path, out var image) || image == null ? null
            : new ScreenSource(srv, NoTexture, NoTexture, (float)image.Resource.Description.Width / image.Resource.Description.Height, null);
    }

    /// <summary>A captured view (RGBA8, sRGB encoded) as a brush source, with optional roughness and metallic views.</summary>
    public ScreenSource CaptureSource(int width, int height, byte[] color, byte[]? rough, byte[]? metal)
    {
        var textures = new List<ImageTexture>();
        uint Add(byte[]? pixels)
        {
            if (pixels == null) return NoTexture;
            var texture = UploadImage(width, height, pixels);
            textures.Add(texture);
            return texture.Srv;
        }
        return new ScreenSource(Add(color), Add(rough), Add(metal), (float)width / height, () =>
        {
            _gpu.Queue.Flush();
            foreach (var t in textures) { _gpu.Bindless.Free(t.Srv); t.Resource.Dispose(); }
        });
    }
}
