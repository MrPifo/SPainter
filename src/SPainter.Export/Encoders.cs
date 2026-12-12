using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace SPainter.Export;

/// <summary>Fast image writers for export (from spike S4). TGA for quick export, PNG 8/16-bit for final.</summary>
public static class Encoders
{
    /// <summary>Uncompressed TGA. Gray (1 ch) or BGR(A). 16-bit gray not supported by TGA.</summary>
    public static void WriteTga(Stream s, byte[] px, int w, int h, int ch)
    {
        var hdr = new byte[18];
        hdr[2] = (byte)(ch == 1 ? 3 : 2);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(12), (ushort)w);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(14), (ushort)h);
        hdr[16] = (byte)(ch * 8);
        hdr[17] = (byte)((ch == 4 ? 8 : 0) | 0x20); // alpha bits, top-left origin
        s.Write(hdr);
        if (ch == 1) { s.Write(px); return; }
        var row = new byte[w * ch];
        for (var y = 0; y < h; y++)
        {
            var src = px.AsSpan(y * w * ch, w * ch);
            for (var x = 0; x < w * ch; x += ch) { row[x] = src[x + 2]; row[x + 1] = src[x + 1]; row[x + 2] = src[x]; if (ch == 4) row[x + 3] = src[x + 3]; }
            s.Write(row);
        }
    }

    /// <summary>Minimal PNG writer. Filter: 0 none, 2 up, 1 sub. bpc 1 or 2 (16-bit big endian).</summary>
    public static void WritePng(Stream s, byte[] px, int w, int h, int ch, int bpc, CompressionLevel level, int filter)
    {
        s.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = (byte)(bpc * 8);
        ihdr[9] = ch switch { 1 => 0, 3 => 2, _ => 6 };
        Chunk(s, "IHDR", ihdr);
        var stride = w * ch * bpc;
        var bpp = ch * bpc;
        using var ms = new MemoryStream(px.Length / 2);
        using (var z = new ZLibStream(ms, level, true))
        {
            var line = new byte[stride + 1];
            for (var y = 0; y < h; y++)
            {
                var cur = px.AsSpan(y * stride, stride);
                line[0] = (byte)filter;
                if (bpc == 2) for (var i = 0; i < stride; i += 2) { line[1 + i] = cur[i + 1]; line[2 + i] = cur[i]; } // little -> big endian
                else cur.CopyTo(line.AsSpan(1));
                if (filter == 2 && y > 0)
                {
                    var prev = px.AsSpan((y - 1) * stride, stride);
                    if (bpc == 2) for (var i = 0; i < stride; i += 2) { var p0 = prev[i + 1]; var p1 = prev[i]; line[1 + i] -= p0; line[2 + i] -= p1; }
                    else for (var i = 0; i < stride; i++) line[1 + i] -= prev[i];
                }
                else if (filter == 1)
                    for (var i = stride; i > bpp; i--) line[i] -= line[i - bpp];
                z.Write(line);
            }
        }
        Chunk(s, "IDAT", ms.GetBuffer().AsSpan(0, (int)ms.Length));
        Chunk(s, "IEND", []);
    }

    static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        var crc = new Crc32();
        crc.Append(t); crc.Append(data);
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc.GetCurrentHashAsUInt32());
        s.Write(c);
    }
}
