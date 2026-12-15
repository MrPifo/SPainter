using System.IO.Compression;
using SPainter.Core.Document;

namespace SPainter.Engine;

/// <summary>
/// Paint of removed layers leaves the video memory: it is kept compressed in RAM until undo brings the layer back.
/// </summary>
public sealed partial class MaterialEngine
{
    readonly Dictionary<EntityId, PaintBlob> _parkedPaint = [];
    readonly HashSet<EntityId> _live = [];

    /// <summary>Moves the paint of every target that is no longer in the project out of video memory.</summary>
    public void ParkRemovedPaint(Project project)
    {
        if (_paint.Count == 0 || IsStroking) return;
        _live.Clear();
        foreach (var node in project.Descendants()) _live.Add(node.Id);
        List<EntityId>? gone = null;
        foreach (var id in _paint.Keys) if (!_live.Contains(id)) (gone ??= []).Add(id);
        if (gone == null) return;
        ReleaseStrokeBuffers();
        _gpu.Queue.Flush();
        foreach (var id in gone)
        {
            var paint = _paint[id];
            _parkedPaint[id] = new PaintBlob(id, paint.Size, paint.IsMask, [.. paint.Textures.Select(t => Pack(Readback.Texture(_gpu, t, BytesPerTexel(t))))]);
            paint.Dispose();
            _paint.Remove(id);
        }
    }

    /// <summary>Keeps a copy of the pixels of one target for another one (copied layers and masks); uploaded when first needed.</summary>
    public void CopyPaint(EntityId from, EntityId to)
    {
        PaintBlob? blob = null;
        if (_paint.TryGetValue(from, out var p))
        {
            _gpu.Queue.Flush();
            blob = new PaintBlob(from, p.Size, p.IsMask, [.. p.Textures.Select(t => Readback.Texture(_gpu, t, BytesPerTexel(t)))]);
        }
        else blob = Parked(from) ?? PaintSource?.Invoke(from);
        if (blob != null) _parkedPaint[to] = blob with { Target = to, Textures = [.. blob.Textures.Select(Pack)] };
    }

    PaintBlob? Parked(EntityId id) => _parkedPaint.TryGetValue(id, out var blob) ? blob with { Textures = [.. blob.Textures.Select(Unpack)] } : null;

    /// <summary>Uploads parked paint again. False when nothing was parked for the target.</summary>
    bool Unpark(EntityId id, string name)
    {
        if (Parked(id) is not { } blob) return false;
        var paint = CreatePaint(blob.Size, blob.IsMask, name, blob.Textures.Length);
        for (var i = 0; i < blob.Textures.Length; i++) UploadTexture(paint.Textures[i], blob.Textures[i]);
        _paint[id] = paint;
        _parkedPaint.Remove(id);
        return true;
    }

    static byte[] Pack(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) z.Write(data);
        return ms.ToArray();
    }
    static byte[] Unpack(byte[] data)
    {
        using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }
}
