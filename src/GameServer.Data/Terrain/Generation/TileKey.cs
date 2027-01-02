using System.Runtime.CompilerServices;

namespace GameServer.Data.Terrain.Generation;

/// <summary>Zero-allocation value-type lookup key mirroring <see cref="TileKey"/> for <see cref="TileStore"/>.</summary>
internal readonly struct CompactTileKey : IEquatable<CompactTileKey>
{
    public readonly string? E0, E1, E2, E3;
    public readonly string? G0, G1, G2, G3;
    public readonly uint Heights;
    public readonly uint PointA;
    public readonly uint PointB;
    public readonly ushort Size;
    public readonly int Hash;

    CompactTileKey(string? e0, string? e1, string? e2, string? e3,
        string? g0, string? g1, string? g2, string? g3,
        uint heights, uint pointA, uint pointB, ushort size)
    {
        E0 = e0; E1 = e1; E2 = e2; E3 = e3;
        G0 = g0; G1 = g1; G2 = g2; G3 = g3;
        Heights = heights;
        PointA = pointA;
        PointB = pointB;
        Size = size;
        var h = new HashCode();
        h.Add(size);
        h.Add(heights);
        h.Add(pointA);
        h.Add(pointB);
        h.Add(e0, StringComparer.Ordinal);
        h.Add(e1, StringComparer.Ordinal);
        h.Add(e2, StringComparer.Ordinal);
        h.Add(e3, StringComparer.Ordinal);
        h.Add(g0, StringComparer.Ordinal);
        h.Add(g1, StringComparer.Ordinal);
        h.Add(g2, StringComparer.Ordinal);
        h.Add(g3, StringComparer.Ordinal);
        Hash = h.ToHashCode();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Pack(sbyte[] a) => (uint)(byte)a[0] | ((uint)(byte)a[1] << 8) | ((uint)(byte)a[2] << 16) | ((uint)(byte)a[3] << 24);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Pack(byte[] a) => a[0] | ((uint)a[1] << 8) | ((uint)a[2] << 16) | ((uint)a[3] << 24);

    public static CompactTileKey From(TileKey k) => new(
        k.Edges[0], k.Edges[1], k.Edges[2], k.Edges[3],
        k.Grounds[0], k.Grounds[1], k.Grounds[2], k.Grounds[3],
        Pack(k.Heights), Pack(k.PointA), Pack(k.PointB),
        (ushort)(k.Width | (k.Height << 8)));

    public static CompactTileKey ForLookup(TileKey k, TerrainCache files)
    {
        string? g0 = k.Grounds[0]; if (g0 is not null && files.Ground(g0) is { IgnoredInKeys: true }) g0 = null;
        string? g1 = k.Grounds[1]; if (g1 is not null && files.Ground(g1) is { IgnoredInKeys: true }) g1 = null;
        string? g2 = k.Grounds[2]; if (g2 is not null && files.Ground(g2) is { IgnoredInKeys: true }) g2 = null;
        string? g3 = k.Grounds[3]; if (g3 is not null && files.Ground(g3) is { IgnoredInKeys: true }) g3 = null;
        return new(k.Edges[0], k.Edges[1], k.Edges[2], k.Edges[3], g0, g1, g2, g3,
            Pack(k.Heights), Pack(k.PointA), Pack(k.PointB), (ushort)(k.Width | (k.Height << 8)));
    }

    public bool TryClearNonFlag1Heights(TerrainCache files, out CompactTileKey cleared)
    {
        uint h = Heights;
        if (h == 0) { cleared = default; return false; }
        uint nh = h;
        if ((nh & 0x0000_00ffu) != 0 && G0 is not null && ((files.Ground(G0)?.Flags ?? 0) & 1) == 0) nh &= ~0x0000_00ffu;
        if ((nh & 0x0000_ff00u) != 0 && G1 is not null && ((files.Ground(G1)?.Flags ?? 0) & 1) == 0) nh &= ~0x0000_ff00u;
        if ((nh & 0x00ff_0000u) != 0 && G2 is not null && ((files.Ground(G2)?.Flags ?? 0) & 1) == 0) nh &= ~0x00ff_0000u;
        if ((nh & 0xff00_0000u) != 0 && G3 is not null && ((files.Ground(G3)?.Flags ?? 0) & 1) == 0) nh &= ~0xff00_0000u;
        if (nh == h) { cleared = default; return false; }
        cleared = new(E0, E1, E2, E3, G0, G1, G2, G3, nh, PointA, PointB, Size);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(CompactTileKey o) =>
        Hash == o.Hash && Size == o.Size && Heights == o.Heights && PointA == o.PointA && PointB == o.PointB
        && string.Equals(E0, o.E0, StringComparison.Ordinal)
        && string.Equals(E1, o.E1, StringComparison.Ordinal)
        && string.Equals(E2, o.E2, StringComparison.Ordinal)
        && string.Equals(E3, o.E3, StringComparison.Ordinal)
        && string.Equals(G0, o.G0, StringComparison.Ordinal)
        && string.Equals(G1, o.G1, StringComparison.Ordinal)
        && string.Equals(G2, o.G2, StringComparison.Ordinal)
        && string.Equals(G3, o.G3, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is CompactTileKey o && Equals(o);
    public override int GetHashCode() => Hash;
}

/// <summary>What a tile slot asks for and what a tile offers (the client's 0x4e-byte key, built by <c>0x141d84a50</c>
/// from a .tdt and by the room parser from an .arm slot): per edge (top, right, bottom, left) the edge type (.et path)
/// and two edge points; the size in tiles; per corner ((0,0), (W,0), (W,H), (0,H)) the ground type (.gt path) and a
/// height. A tile fits a slot when its key turned by an orientation equals the slot's key turned by the room's.</summary>
public sealed class TileKey : IEquatable<TileKey>
{
    public readonly string?[] Edges = new string?[4];
    public readonly string?[] Grounds = new string?[4];
    public readonly sbyte[] Heights = new sbyte[4];
    public readonly byte[] PointA = new byte[4];
    public readonly byte[] PointB = new byte[4];
    public byte Width, Height;

    // 0x142fc84c0 (edges) and 0x142fc8468 (corners): for orientation code c, new index i takes old index T[c][i].
    static readonly byte[] EdgeFrom = [0, 1, 2, 3, 3, 0, 1, 2, 2, 3, 0, 1, 1, 2, 3, 0, 0, 3, 2, 1, 1, 0, 3, 2, 2, 1, 0, 3, 3, 2, 1, 0];
    static readonly byte[] CornerFrom = [0, 1, 2, 3, 3, 0, 1, 2, 2, 3, 0, 1, 1, 2, 3, 0, 1, 0, 3, 2, 2, 1, 0, 3, 3, 2, 1, 0, 0, 3, 2, 1];

    public TileKey Clone()
    {
        var k = new TileKey { Width = Width, Height = Height };
        Edges.CopyTo(k.Edges, 0);
        Grounds.CopyTo(k.Grounds, 0);
        Heights.CopyTo(k.Heights, 0);
        PointA.CopyTo(k.PointA, 0);
        PointB.CopyTo(k.PointB, 0);
        return k;
    }

    /// <summary><c>0x141d83b10</c>: the key turned by orientation code 0..7 (odd codes swap the size; codes 4..7 mirror
    /// the edge points, a point equal to the edge's length (3 per tile) meaning none).</summary>
    public TileKey Rotate(int code)
    {
        if (code is 0 or >= 8) return Clone();
        var k = new TileKey { Width = Width, Height = Height };
        if ((code & 1) != 0) (k.Width, k.Height) = (Height, Width);
        for (int i = 0; i < 4; i++)
        {
            int e = EdgeFrom[code * 4 + i], c = CornerFrom[code * 4 + i];
            k.Edges[i] = Edges[e];
            k.PointA[i] = PointA[e];
            k.PointB[i] = PointB[e];
            k.Grounds[i] = Grounds[c];
            k.Heights[i] = Heights[c];
        }
        if (code >= 4)
            for (int i = 0; i < 4; i++)
            {
                int length = ((i & 1) == 0 ? k.Width : k.Height) * 3;
                if (k.PointA[i] == length) continue;
                byte a = (byte)(length - k.PointA[i] - 1);
                k.PointA[i] = a;
                if (k.PointB[i] != length)
                {
                    k.PointA[i] = (byte)(length - k.PointB[i] - 1);
                    k.PointB[i] = a;
                }
            }
        return k;
    }

    public bool Equals(TileKey? o) => o is not null && Width == o.Width && Height == o.Height &&
        Edges.AsSpan().SequenceEqual(o.Edges) && Grounds.AsSpan().SequenceEqual(o.Grounds) &&
        Heights.AsSpan().SequenceEqual(o.Heights) && PointA.AsSpan().SequenceEqual(o.PointA) && PointB.AsSpan().SequenceEqual(o.PointB);

    public override bool Equals(object? obj) => Equals(obj as TileKey);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Width); h.Add(Height);
        for (int i = 0; i < 4; i++)
        {
            h.Add(Edges[i]); h.Add(Grounds[i]); h.Add(Heights[i]); h.Add(PointA[i]); h.Add(PointB[i]);
        }
        return h.ToHashCode();
    }

    public override string ToString() =>
        $"{Width}x{Height} E[{string.Join(",", Edges.Select(Short))}] G[{string.Join(",", Grounds.Select(Short))}] " +
        $"H[{string.Join(",", Heights)}] A[{string.Join(",", PointA)}] B[{string.Join(",", PointB)}]";

    static string Short(string? path) => path is null ? "-" : Path.GetFileNameWithoutExtension(path);
}

/// <summary>Orientation codes (the client's placement codes, <c>0x142faa4d8</c>): 0..3 turn by quarter turns, 4..7
/// mirror. <see cref="Map"/> places cell (x, y) of a w × h block.</summary>
public static class Orientation
{
    /// <summary>Per code, three bytes: x and y swapped, x mirrored, y mirrored (as <see cref="Map"/> reads them).</summary>
    public static readonly byte[] Table = [0, 1, 1, 1, 0, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1, 1];

    /// <summary>Where cell (x, y) of a w × h block lands, relative to the turned block's origin.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (int X, int Y) Map(int code, int x, int y, int w, int h) => code switch
    {
        0 => (x, y),
        1 => (h - y - 1, x),
        2 => (w - x - 1, h - y - 1),
        3 => (y, w - x - 1),
        4 => (w - x - 1, y),
        5 => (h - y - 1, w - x - 1),
        6 => (x, h - y - 1),
        7 => (y, x),
        _ => (x, y),
    };

    /// <summary>Where vertex (u, v) of a w × h block lands, relative to the turned block's origin (<c>0x141d86a70</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (int X, int Y) MapVertex(int code, int u, int v, int w, int h) => code switch
    {
        0 => (u, v),
        1 => (h - v, u),
        2 => (w - u, h - v),
        3 => (v, w - u),
        4 => (w - u, v),
        5 => (h - v, w - u),
        6 => (u, h - v),
        7 => (v, u),
        _ => (u, v),
    };

    /// <summary>The size of a w × h block turned by a code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (int W, int H) Size(int code, int w, int h) => (code & 1) != 0 && code < 8 ? (h, w) : (w, h);

    /// <summary>A graph node's rotation word (I, R90, R180, R270, F…) as a code.</summary>
    public static int Parse(string word) => word switch
    {
        "I" or "R0" => 0, "R90" => 1, "R180" => 2, "R270" => 3,
        "F" or "FI" or "F0" or "FR0" => 4, "FR90" => 5, "FR180" => 6, "FR270" => 7,
        _ => 8,
    };

    // 0x14202bc90 / 0x14202c950: the orientation that mirrors o across a vertical seam [0] (left/right neighbour) or a
    // horizontal one [1] (up/down neighbour).
    static readonly byte[] Mirror = [4, 6, 7, 5, 6, 4, 5, 7, 0, 2, 3, 1, 2, 0, 1, 3, 8, 8];

    public static int MirrorAcross(int o, int direction) => Mirror[Math.Min(o, 8) * 2 + (~direction & 1)];

    /// <summary>Neighbour directions as the seam passes walk them: up, right, down, left.</summary>
    public static readonly (int X, int Y)[] Directions = [(0, -1), (1, 0), (0, 1), (-1, 0)];
}
