namespace SpellBrigadeMonsters.Core;

using System;
using System.IO;

/// <summary>
/// A creature mesh plus its baked vertex animation, as written by tools/anim/vat.py (format described there and in
/// docs/vat-format.md). Pure data: no Unity types, so it is unit-tested.
/// </summary>
public sealed class SbmFile
{
    public const int Version = 1;

    public int VertexCount { get; private set; }
    public int Frames { get; private set; }
    public float Framerate { get; private set; }

    /// <summary>_BakedAnimationCenter (object space, Unity axes).</summary>
    public float[] Center { get; private set; } = new float[3];

    /// <summary>_BakedAnimationScale: half the extent of all frames on each axis.</summary>
    public float[] Scale { get; private set; } = new float[3];

    public float[] Positions { get; private set; } = Array.Empty<float>(); // 3 per vertex, frame 0
    public float[] Normals { get; private set; } = Array.Empty<float>();
    public float[] Uvs { get; private set; } = Array.Empty<float>(); // 2 per vertex
    public int[] Indices { get; private set; } = Array.Empty<int>();

    /// <summary>RGB24 texels, width = VertexCount, height = Frames, row 0 = frame 0 (Unity's raw texture order).</summary>
    public byte[] Vat { get; private set; } = Array.Empty<byte>();

    public float LoopSeconds => Frames / Framerate;

    public static SbmFile Parse(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        if (data.Length < 48 || r.ReadByte() != 'S' || r.ReadByte() != 'B' || r.ReadByte() != 'M' || r.ReadByte() != '1')
            throw new InvalidDataException("not an SBM1 file");
        var f = new SbmFile();
        var ver = r.ReadInt32();
        if (ver != Version) throw new InvalidDataException($"SBM version {ver}, expected {Version}");
        f.VertexCount = r.ReadInt32();
        var indexCount = r.ReadInt32();
        f.Frames = r.ReadInt32();
        f.Framerate = r.ReadSingle();
        if (f.VertexCount <= 0 || indexCount <= 0 || indexCount % 3 != 0 || f.Frames <= 0 || !(f.Framerate > 0))
            throw new InvalidDataException("SBM header is invalid");
        long expected = 48L + 32L * f.VertexCount + 4L * indexCount + 3L * f.VertexCount * f.Frames;
        if (data.Length != expected) throw new InvalidDataException($"SBM size {data.Length}, expected {expected}");
        f.Center = Floats(r, 3);
        f.Scale = Floats(r, 3);
        f.Positions = Floats(r, 3 * f.VertexCount);
        f.Normals = Floats(r, 3 * f.VertexCount);
        f.Uvs = Floats(r, 2 * f.VertexCount);
        f.Indices = new int[indexCount];
        for (int i = 0; i < indexCount; i++)
        {
            var v = r.ReadInt32();
            if (v < 0 || v >= f.VertexCount) throw new InvalidDataException($"index {v} out of range");
            f.Indices[i] = v;
        }

        f.Vat = r.ReadBytes(3 * f.VertexCount * f.Frames);
        return f;
    }

    private static float[] Floats(BinaryReader r, int n)
    {
        var a = new float[n];
        for (int i = 0; i < n; i++) a[i] = r.ReadSingle();
        return a;
    }

    /// <summary>The position the game shader computes for vertex v in frame f (for tests and bounds).</summary>
    public (float x, float y, float z) Decode(int frame, int vertex)
    {
        int o = 3 * (frame * VertexCount + vertex);
        float D(int axis) => Center[axis] + (Vat[o + axis] / 255f * 2f - 1f) * Scale[axis];
        return (D(0), D(1), D(2));
    }

    /// <summary>Height of the tallest frame (ground is y = 0).</summary>
    public float Height => Center[1] + Scale[1];
}
