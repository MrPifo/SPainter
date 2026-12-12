using System.IO.Compression;

namespace SPainter.IO.ProjectFiles;

/// <summary>Baked mesh maps of one texture set as stored in the project: one packed blob per map (see <see cref="BakeCodec"/>).</summary>
public sealed record BakeData(string Set, int Size, float CurvatureGain, string Settings, byte[][] Maps);

/// <summary>
/// Packs the mesh maps small: every channel on its own, scaled between its lowest and highest value into 4, 8 or 16 bits,
/// stored as differences to the previous texel and compressed. ID colors stay exact.
/// </summary>
public static class BakeCodec
{
    /// <summary>The maps in the engine's order: channel count, half floats or bytes, and which channels are color (the rest is mono).</summary>
    static readonly (int Channels, bool Half, int Color)[] Layout =
    [
        (4, true, 3),  // tangent normal + height
        (2, true, 0),  // ambient occlusion + curvature
        (1, true, 0),  // thickness
        (4, false, 0), // ID colors
        (4, true, 3),  // bent normal
    ];

    public static int MapCount => Layout.Length;

    public static byte[][] Encode(int size, IReadOnlyList<byte[]> maps, int colorBits, int monoBits)
    {
        var result = new byte[Layout.Length][];
        Parallel.For(0, Layout.Length, m =>
        {
            var (channels, half, color) = Layout[m];
            var texels = size * size;
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            using (var w = new BinaryWriter(z))
                for (var c = 0; c < channels; c++)
                {
                    if (!half)
                    {
                        var plane = new byte[texels];
                        for (var i = 0; i < texels; i++) plane[i] = maps[m][i * channels + c];
                        Delta(plane);
                        w.Write(plane);
                        continue;
                    }
                    var values = new float[texels];
                    float min = float.MaxValue, max = float.MinValue;
                    for (var i = 0; i < texels; i++)
                    {
                        var v = (float)BitConverter.ToHalf(maps[m], (i * channels + c) * 2);
                        if (!float.IsFinite(v)) v = 0;
                        values[i] = v;
                        min = MathF.Min(min, v);
                        max = MathF.Max(max, v);
                    }
                    var bits = c < color ? colorBits : monoBits;
                    var packed = Quantize(values, min, max, bits);
                    Delta(packed);
                    w.Write((byte)bits);
                    w.Write(min);
                    w.Write(max);
                    w.Write(packed);
                }
            result[m] = ms.ToArray();
        });
        return result;
    }

    public static byte[][] Decode(int size, IReadOnlyList<byte[]> blobs)
    {
        if (blobs.Count != Layout.Length) throw new InvalidDataException("The stored mesh maps do not fit this version.");
        var result = new byte[Layout.Length][];
        Parallel.For(0, Layout.Length, m =>
        {
            var (channels, half, _) = Layout[m];
            var texels = size * size;
            var raw = new byte[texels * channels * (half ? 2 : 1)];
            using var z = new ZLibStream(new MemoryStream(blobs[m]), CompressionMode.Decompress);
            using var r = new BinaryReader(z);
            for (var c = 0; c < channels; c++)
            {
                if (!half)
                {
                    var plane = Read(r, texels);
                    for (var i = 0; i < texels; i++) raw[i * channels + c] = plane[i];
                    continue;
                }
                int bits = r.ReadByte();
                float min = r.ReadSingle(), max = r.ReadSingle();
                var packed = Read(r, (texels * bits + 7) / 8);
                var step = (max - min) / ((1 << bits) - 1);
                for (var i = 0; i < texels; i++)
                {
                    var q = bits switch { 16 => packed[i * 2] | packed[i * 2 + 1] << 8, 8 => packed[i], _ => packed[i / 2] >> (i % 2 * 4) & 15 };
                    BitConverter.TryWriteBytes(raw.AsSpan((i * channels + c) * 2, 2), (Half)(min + q * step));
                }
            }
            result[m] = raw;
        });
        return result;
    }

    static byte[] Quantize(float[] values, float min, float max, int bits)
    {
        var packed = new byte[(values.Length * bits + 7) / 8];
        var scale = max > min ? ((1 << bits) - 1) / (max - min) : 0;
        for (var i = 0; i < values.Length; i++)
        {
            var q = (int)MathF.Round((values[i] - min) * scale);
            if (bits == 16) { packed[i * 2] = (byte)q; packed[i * 2 + 1] = (byte)(q >> 8); }
            else if (bits == 8) packed[i] = (byte)q;
            else packed[i / 2] |= (byte)(q << (i % 2 * 4));
        }
        return packed;
    }

    static void Delta(byte[] data)
    {
        for (var i = data.Length - 1; i > 0; i--) data[i] -= data[i - 1];
    }

    /// <summary>Reads a plane and undoes <see cref="Delta"/>.</summary>
    static byte[] Read(BinaryReader r, int count)
    {
        var data = r.ReadBytes(count);
        if (data.Length != count) throw new InvalidDataException("The stored mesh maps are cut off.");
        for (var i = 1; i < count; i++) data[i] += data[i - 1];
        return data;
    }
}
