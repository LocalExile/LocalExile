using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace GameServer.Data.Terrain.Generation;

/// <summary>One sub-tile (one 23 × 23 cell slot of a .tdt) as the walkability build reads it: flags F (record +4) and
/// G (+5) and the LZ4-compressed hull planes (+0x20). F bit 1: walking is uniform (no hull for it), bit 2: projectiles
/// are uniform, bit 4: no byte map, bit 8: not walkable, 0x10: stops projectiles, 0x20 / 0x40 / 0x80: the hull reaches
/// 4 cells past the top / right / bottom edge; G bit 1: past the left edge. A hull is one byte per cell per plane, the
/// low nibble the walk value (0 … 5), the high nibble the projectile value.</summary>
public sealed record SubTileWalk(byte F, byte G, byte[]? Hull)
{
    public int X0 => (G & 1) != 0 ? -4 : 0;
    public int Y0 => (F & 0x20) != 0 ? -4 : 0;
    public int HullWidth => 23 + ((F & 0x40) != 0 ? 4 : 0) + ((G & 1) != 0 ? 4 : 0);
    public int HullHeight => 23 + ((F & 0x20) != 0 ? 4 : 0) + ((F & 0x80) != 0 ? 4 : 0);

    /// <summary>A tile made of sub-tiles (flags word 0x200): which of the tile's meshes (the ';' list of header u32 4)
    /// fills this slot (tile entry +0x36 bits 2–7, the first of the record's three extra bytes, <c>0x141d80ef0</c>).
    /// G bit 2 / 4 then say the slot continues the sub-tile on its left / above, bit 8 that it is empty.</summary>
    public int Mesh { get; init; }
    /// <summary>The sub-tile's placement code in the tile (+0x37 bits 5–7, the second extra byte).</summary>
    public int Code { get; init; }
    /// <summary>Offset in height steps of a mesh's .tmd objects. The natural height map already includes the slot.</summary>
    public int ObjectHeight { get; init; }

    /// <summary>The sub-tile's height byte map as the client keeps it (<c>0x1429fed00</c>): empty (all 0), one value,
    /// or 23 × 23 cells packed against a palette (<see cref="HeightAt"/>).</summary>
    public byte[] Heights { get; init; } = [];

    /// <summary><c>0x141d932d0</c>: the height of cell <paramref name="i"/> (y × 23 + x in the sub-tile's own frame).
    /// 0x45 bytes: a palette of 2 and 1 bit per cell; 0x89: 4 and 2 bits; 0x119: 16 and 4 bits; 0x211: one byte each.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte HeightAt(int i) => (sbyte)(Heights.Length switch
    {
        0 => 0,
        1 => Heights[0],
        0x45 => Heights[Heights[(i >> 3) + 2] >> (i & 7) & 1],
        0x89 => Heights[Heights[(i >> 2) + 4] >> ((i & 3) * 2) & 3],
        0x119 => Heights[Heights[(i >> 1) + 0x10] >> ((i & 1) << 2) & 0xf],
        _ => Heights[i],
    });

    byte[]? _decompressedHull;

    /// <summary>Cached LZ4-decompressed hull planes for this sub-tile (reused across all tiles and generations).</summary>
    internal byte[] DecompressedHull()
    {
        if (_decompressedHull is { } cached) return cached;
        var output = new byte[HullWidth * HullHeight * 4];
        int n = Hull is null ? -1 : Lz4.Decompress(Hull, output);
        if (n < 0) throw new InvalidOperationException("DecompressSubTileHullPlane() failed to decompress hull data");
        byte[] result = n == output.Length ? output : output[..n];
        _decompressedHull = result;
        return result;
    }
}

/// <summary>A tile's walkability data (<c>0x1429fc500</c>): the hull plane masks (tile data +0x172 count − 1, +0x173
/// masks: a plane is taken by the orientation codes in its mask, or by all when the mask is 0) and the sub-tiles in the
/// tile's own frame, row by row.</summary>
public sealed record TileWalk(byte[] PlaneMasks, SubTileWalk[] SubTiles)
{
    /// <summary>The offset of a .tdt's u16 flags word (<c>0x1429fc500</c>), with the base tile's path when it names one
    /// (u32 0) and the flags byte of its own field groups: without a base tile after the 58-byte key; with one after the
    /// flags byte (offset 4) and its own groups, bit 3 a tag and key (50 bytes), else bit 4 a size (2 bytes).</summary>
    public static int FlagsAt(byte[] data, out string? baseTile, out byte own)
    {
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        int p = 8 + 2 * length;
        uint at = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p));
        baseTile = null;
        own = 0;
        if (at != uint.MaxValue && at < length && (data[8 + 2 * at] | data[9 + 2 * at]) != 0)
        {
            var table = System.Text.Encoding.Unicode.GetString(data, 8, 2 * length);
            int end = table.IndexOf('\0', (int)at);
            baseTile = table[(int)at..(end < 0 ? table.Length : end)];
            own = data[p + 4];
            return p + 5 + ((own & 1) != 0 ? 4 : 0) + ((own & 8) != 0 ? 50 : (own & 0x10) != 0 ? 2 : 0);
        }
        return p + 58;
    }

    /// <summary>The walkability part of a .tdt (null past the end, or for a tile over a base tile without a hull of its
    /// own, flags bit 4: it has the base tile's). After the 58-byte key (a tile over a base tile: <see cref="FlagsAt"/>,
    /// and the restriction byte only with its bit 5): u16 flags (bit 0x100 from version 14, 0x200 from 13), from version 10 the orientation
    /// restriction byte and a hull plane count (0 … 4, then one mask per plane when 2 or more), with flag 0x200 a byte,
    /// then u16 sub-tile count and per sub-tile: u16 F | G &lt;&lt; 8 (u8 F before version 10), u8, with flag 0x200 three
    /// bytes, a byte map unless F has bit 4 (<c>0x1429fed00</c>), and unless F has bits 1 and 2 a u16 length and the
    /// compressed hull.</summary>
    public static TileWalk? Parse(byte[] data)
    {
        try
        {
            int version = (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
            int p = FlagsAt(data, out var baseTile, out byte own);
            if (baseTile is not null && (own & 0x10) == 0) return null;
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p));
            p += 2;
            if (version < 14) flags &= ~0x100;
            if (version < 13) flags &= ~0x200;
            if (version > 9 && (baseTile is null || (own & 0x20) != 0)) p++;
            byte[] masks = [0];
            if (version >= 10)
            {
                int planes = data[p++];
                if (planes >= 2) { masks = data[p..(p + planes)]; p += planes; }
            }
            int stepScale = (flags & 0x200) != 0 ? data[p++] : 0;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p));
            p += 2;
            var subs = new SubTileWalk[count];
            for (int i = 0; i < count; i++)
            {
                byte f = data[p++], g = version >= 10 ? data[p++] : (byte)0;
                p++;
                // 0x141d80ef0 stores the signed height step in the low five bits of +0x37.
                int mesh = 0, code = 0, step = 0;
                if ((flags & 0x200) != 0)
                {
                    mesh = data[p++];
                    code = data[p++] & 7;
                    step = data[p++] & 31;
                    if (step >= 16) step -= 32;
                }
                byte[] heights = [];
                if ((f & 4) == 0)
                {
                    if (version < 10) { heights = data[p..(p + 0x211)]; p += 0x211; }
                    else
                    {
                        // 0x1429fed00: bits 0-2 compression (0: one value), bits 3-4 extra length bytes, bits 5-7 the
                        // low bits of the value (mode 0: the value itself, none when 0; else the compressed length,
                        // LZ4 into 0x45 / 0x89 / 0x119 / 0x211 bytes for modes 1 … 4).
                        byte head = data[p++];
                        int value = head >> 5;
                        for (int k = 0; k < ((head >> 3) & 3); k++) value |= data[p++] << (3 + 8 * k);
                        int mode = head & 7;
                        if (mode == 0) heights = value == 0 ? [] : [(byte)value];
                        else
                        {
                            int size = mode switch
                            {
                                1 => 0x45, 2 => 0x89, 3 => 0x119, 4 => 0x211,
                                _ => throw new InvalidDataException("Unknown data compression"),
                            };
                            heights = new byte[size];
                            if (Lz4.Decompress(data[p..(p + value)], heights) != size) throw new InvalidDataException("Failed to decompress byte map");
                            p += value;
                        }
                    }
                }
                if (version < 10 && (f & 3) != 3) { f |= 0xe0; g |= 1; }
                byte[]? hull = null;
                if ((f & 3) != 3)
                {
                    int n = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p));
                    hull = data[(p + 2)..(p + 2 + n)];
                    p += 2 + n;
                }
                subs[i] = new SubTileWalk(f, g, hull) { Mesh = mesh, Code = code, ObjectHeight = step * stepScale, Heights = heights };
            }
            return new TileWalk(masks, subs);
        }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    /// <summary>The hull plane a placement code takes: the first whose mask is 0 or has the code, else the last.</summary>
    public int Plane(int code)
    {
        for (int i = 0; i < PlaneMasks.Length; i++)
            if (PlaneMasks[i] == 0 || (PlaneMasks[i] & 1 << (code & 0x1f)) != 0) return i;
        return PlaneMasks.Length - 1;
    }
}

/// <summary>Compact tile-chunked (23 × 23) COW nibble-packed walkability &amp; projectile grid: each cell packs
/// walk (0..5) in the low nibble and projectile (0..5) in the high nibble. Uniform tiles (open 0x55 or blocked 0x00)
/// allocate zero block bytes; non-uniform tiles allocate a 529-byte SOH array (never LOH).</summary>
public sealed class WalkGrid
{
    public int TileWidth { get; }
    public int TileHeight { get; }
    public int Width { get; }
    public int Height { get; }

    readonly byte[] _uniform;
    readonly byte[]?[] _tiles;

    public WalkGrid(int tileWidth, int tileHeight)
    {
        TileWidth = tileWidth;
        TileHeight = tileHeight;
        Width = tileWidth * 23;
        Height = tileHeight * 23;
        int count = tileWidth * tileHeight;
        _uniform = new byte[count];
        Array.Fill(_uniform, (byte)0x55);
        _tiles = new byte[count][];
    }

    /// <summary>Packs existing dense walk and projectile grids into a compact <see cref="WalkGrid"/>.</summary>
    public static WalkGrid FromDense(int width, int height, byte[] walk, byte[] projectile)
    {
        int tw = (width + 22) / 23, th = (height + 22) / 23;
        var grid = new WalkGrid(tw, th);
        for (int ty = 0; ty < th; ty++)
            for (int tx = 0; tx < tw; tx++)
            {
                int bx = tx * 23, by = ty * 23;
                byte first = (byte)(((by < height && bx < width ? projectile[by * width + bx] : 0) << 4)
                    | (by < height && bx < width ? walk[by * width + bx] : 0));
                bool uniform = true;
                for (int y = 0; y < 23 && uniform; y++)
                {
                    int gy = by + y;
                    for (int x = 0; x < 23; x++)
                    {
                        int gx = bx + x;
                        byte v = gx < width && gy < height
                            ? (byte)((projectile[gy * width + gx] << 4) | (walk[gy * width + gx] & 0x0f))
                            : (byte)0;
                        if (v != first) { uniform = false; break; }
                    }
                }
                int ti = ty * tw + tx;
                if (uniform) { grid._uniform[ti] = first; continue; }
                var block = new byte[529];
                for (int y = 0; y < 23; y++)
                {
                    int gy = by + y;
                    for (int x = 0; x < 23; x++)
                    {
                        int gx = bx + x;
                        block[y * 23 + x] = gx < width && gy < height
                            ? (byte)((projectile[gy * width + gx] << 4) | (walk[gy * width + gx] & 0x0f))
                            : (byte)0;
                    }
                }
                grid._tiles[ti] = block;
            }
        return grid;
    }

    /// <summary>Raw packed byte (<c>(projectile &lt;&lt; 4) | walk</c>) at valid cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte RawAt(int x, int y)
    {
        int tx = x / 23, ty = y / 23;
        int ti = ty * TileWidth + tx;
        var tile = _tiles[ti];
        return tile is null ? _uniform[ti] : tile[(y - ty * 23) * 23 + (x - tx * 23)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte WalkAt(int x, int y) => (byte)(RawAt(x, y) & 0x0f);

    /// <summary>Populates bit-packed walkable flags (<c>walk &gt;= 2</c>) and initializes <paramref name="depth"/>
    /// (<c>255</c> for walkable, <c>0</c> for blocked), skipping uniform blocked tiles in O(1).</summary>
    public int FillWalkableMask(ulong[] walkBits, byte[] depth)
    {
        int w = Width, h = Height, tw = TileWidth, th = TileHeight;
        int walkableCount = 0;
        for (int ty = 0; ty < th; ty++)
        {
            int by = ty * 23;
            int rowSpan = Math.Min(23, h - by);
            for (int tx = 0; tx < tw; tx++)
            {
                int ti = ty * tw + tx;
                var block = _tiles[ti];
                int bx = tx * 23;
                int colSpan = Math.Min(23, w - bx);
                if (block is null)
                {
                    if ((_uniform[ti] & 0x0f) < 2) continue;
                    for (int ly = 0; ly < rowSpan; ly++)
                    {
                        int rowStart = (by + ly) * w + bx;
                        Array.Fill(depth, byte.MaxValue, rowStart, colSpan);
                        for (int lx = 0; lx < colSpan; lx++)
                        {
                            int idx = rowStart + lx;
                            walkBits[idx >> 6] |= 1UL << idx;
                        }
                    }
                    walkableCount += rowSpan * colSpan;
                    continue;
                }
                for (int ly = 0; ly < rowSpan; ly++)
                {
                    int rowStart = (by + ly) * w + bx;
                    int bRow = ly * 23;
                    for (int lx = 0; lx < colSpan; lx++)
                    {
                        if ((block[bRow + lx] & 0x0f) < 2) continue;
                        int idx = rowStart + lx;
                        depth[idx] = byte.MaxValue;
                        walkBits[idx >> 6] |= 1UL << idx;
                        walkableCount++;
                    }
                }
            }
        }
        return walkableCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ProjectileAt(int x, int y) => (byte)(RawAt(x, y) >> 4);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int WalkOrZero(int x, int y) =>
        (uint)x < (uint)Width && (uint)y < (uint)Height ? RawAt(x, y) & 0x0f : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ProjectileOrZero(int x, int y) =>
        (uint)x < (uint)Width && (uint)y < (uint)Height ? RawAt(x, y) >> 4 : 0;

    /// <summary>Tile-level fast read for bulk scans (e.g. reachability/depth): returns the 529-byte block or null if uniform.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte[]? TileBlock(int tx, int ty, out byte uniform)
    {
        int ti = ty * TileWidth + tx;
        uniform = _uniform[ti];
        return _tiles[ti];
    }

    /// <summary>Approximate retained memory of this grid in bytes (for diagnostics).</summary>
    public long EstimatedBytes
    {
        get
        {
            long bytes = _uniform.Length + (long)_tiles.Length * IntPtr.Size;
            for (int i = 0; i < _tiles.Length; i++)
                if (_tiles[i] is not null) bytes += 529 + 24;
            return bytes;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal byte[] EnsureTile(int ti)
    {
        var tile = _tiles[ti];
        if (tile is null)
        {
            tile = new byte[529];
            Array.Fill(tile, _uniform[ti]);
            _tiles[ti] = tile;
        }
        return tile;
    }

    internal void SetTileBlocked(int ti, bool walk, bool projectile)
    {
        var tile = _tiles[ti];
        if (tile is null)
        {
            byte u = _uniform[ti];
            if (walk) u &= 0xf0;
            if (projectile) u &= 0x0f;
            _uniform[ti] = u;
            return;
        }
        if (walk && projectile)
        {
            _uniform[ti] = 0;
            _tiles[ti] = null;
            return;
        }
        byte mask = walk ? (byte)0xf0 : (byte)0x0f;
        for (int i = 0; i < 529; i++) tile[i] &= mask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MinWalk(int x, int y, byte val)
    {
        int tx = x / 23, ty = y / 23;
        int ti = ty * TileWidth + tx;
        var tile = _tiles[ti];
        if (tile is null)
        {
            byte u = _uniform[ti];
            if (val >= (u & 0x0f)) return;
            tile = EnsureTile(ti);
        }
        int li = (y - ty * 23) * 23 + (x - tx * 23);
        byte cur = tile[li];
        if (val < (cur & 0x0f)) tile[li] = (byte)((cur & 0xf0) | val);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MinProjectile(int x, int y, byte val)
    {
        int tx = x / 23, ty = y / 23;
        int ti = ty * TileWidth + tx;
        var tile = _tiles[ti];
        if (tile is null)
        {
            byte u = _uniform[ti];
            if (val >= (u >> 4)) return;
            tile = EnsureTile(ti);
        }
        int li = (y - ty * 23) * 23 + (x - tx * 23);
        byte cur = tile[li];
        if (val < (cur >> 4)) tile[li] = (byte)((cur & 0x0f) | (val << 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MinBoth(int x, int y, byte walkVal, byte projVal)
    {
        int tx = x / 23, ty = y / 23;
        int ti = ty * TileWidth + tx;
        var tile = _tiles[ti];
        if (tile is null)
        {
            byte u = _uniform[ti];
            if (walkVal >= (u & 0x0f) && projVal >= (u >> 4)) return;
            tile = EnsureTile(ti);
        }
        int li = (y - ty * 23) * 23 + (x - tx * 23);
        byte cur = tile[li];
        byte nw = walkVal < (cur & 0x0f) ? walkVal : (byte)(cur & 0x0f);
        byte np = projVal < (cur >> 4) ? projVal : (byte)(cur >> 4);
        tile[li] = (byte)((np << 4) | nw);
    }

    /// <summary>Unpacks the low walk nibble into a flat <c>byte[Width * Height]</c> array.</summary>
    public byte[] UnpackWalk()
    {
        int w = Width, h = Height;
        var dst = new byte[w * h];
        for (int ty = 0; ty < TileHeight; ty++)
            for (int tx = 0; tx < TileWidth; tx++)
            {
                int ti = ty * TileWidth + tx;
                int baseX = tx * 23, baseY = ty * 23;
                if (_tiles[ti] is not { } tile)
                {
                    byte v = (byte)(_uniform[ti] & 0x0f);
                    if (v == 0) continue;
                    for (int y = 0; y < 23; y++) dst.AsSpan((baseY + y) * w + baseX, 23).Fill(v);
                }
                else
                {
                    for (int y = 0; y < 23; y++)
                    {
                        int dstRow = (baseY + y) * w + baseX, srcRow = y * 23;
                        for (int x = 0; x < 23; x++) dst[dstRow + x] = (byte)(tile[srcRow + x] & 0x0f);
                    }
                }
            }
        return dst;
    }

    /// <summary>Unpacks the high projectile nibble into a flat <c>byte[Width * Height]</c> array.</summary>
    public byte[] UnpackProjectile()
    {
        int w = Width, h = Height;
        var dst = new byte[w * h];
        for (int ty = 0; ty < TileHeight; ty++)
            for (int tx = 0; tx < TileWidth; tx++)
            {
                int ti = ty * TileWidth + tx;
                int baseX = tx * 23, baseY = ty * 23;
                if (_tiles[ti] is not { } tile)
                {
                    byte v = (byte)(_uniform[ti] >> 4);
                    if (v == 0) continue;
                    for (int y = 0; y < 23; y++) dst.AsSpan((baseY + y) * w + baseX, 23).Fill(v);
                }
                else
                {
                    for (int y = 0; y < 23; y++)
                    {
                        int dstRow = (baseY + y) * w + baseX, srcRow = y * 23;
                        for (int x = 0; x < 23; x++) dst[dstRow + x] = (byte)(tile[srcRow + x] >> 4);
                    }
                }
            }
        return dst;
    }
}

/// <summary>The terrain walkability and projectile grids (<c>0x141d89000</c>, map +0xd0 / +0xe8 as nibbles): one value
/// per cell, 23 cells per tile, 5 far from anything that blocks, falling to 1 next to it, 0 blocked. The client walks
/// on 2 and up. Each tile entry lays its sub-tile's hull plane (turned by the entry's code) over the grid, keeping the
/// lower value; an empty entry, or a tile whose flags or four unwalkable vertices (flag 8) block it, lays a blocked
/// patch that falls off by 1 per cell into neighbours it does not share the block with.</summary>
public sealed partial class Walkability
{
    public int Width => Grid.Width;
    public int Height => Grid.Height;
    public WalkGrid Grid { get; }

    byte[]? _walkCache;
    byte[]? _projCache;

    public byte[] Walk => _walkCache ??= Grid.UnpackWalk();
    public byte[] Projectile => _projCache ??= Grid.UnpackProjectile();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte WalkAt(int x, int y) => Grid.WalkAt(x, y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ProjectileAt(int x, int y) => Grid.ProjectileAt(x, y);

    Walkability(int tw, int th) => Grid = new WalkGrid(tw, th);

    public static Walkability Build(TileGrid grid, Func<TileDef, TileWalk?> walkData)
    {
        int tw = grid.Width, th = grid.Height;
        var map = new Walkability(tw, th);

        // Pre-resolve TileWalk & SubTileWalk once per tile slot (eliminates repeated walkData & O(w*h) Sub scans).
        var subGrid = new SubTileWalk?[tw * th];
        var walkGrid = new TileWalk?[tw * th];
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                if (grid[x, y] is not { } e) continue;
                var data = walkData(e.Tile);
                if (data is null) continue;
                int idx = y * tw + x;
                walkGrid[idx] = data;
                subGrid[idx] = CellHeights.Sub(e, data);
            }

        // 0x141d8ba50: how many of the entry's four vertices are unwalkable (outside the map counts).
        int Unwalkable(int x, int y)
        {
            int n = 0;
            for (int v = 0; v < 2; v++)
                for (int u = 0; u < 2; u++)
                    if (!grid.InsideCorners(x + u, y + v) || (grid.Corner(x + u, y + v).Flags & 8) != 0) n++;
            return n;
        }

        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                if (grid[x, y] is not { } e) { map.Blocked(grid, subGrid, tw, x, y, 0x18); continue; }
                int idx = y * tw + x;
                var sub = subGrid[idx];
                var data = walkGrid[idx];
                if (sub is null || data is null) continue;
                int f = sub.F;
                if ((f & 2) == 0)
                {
                    int plane = data.Plane(e.Orientation);
                    int corners = Unwalkable(x, y);
                    if ((f & 1) == 0 && corners < 4) map.Stamp(sub, sub.DecompressedHull(), plane, e.Orientation, x, y, true, true);
                    else
                    {
                        if ((f & 8) != 0 || corners > 3) map.Blocked(grid, subGrid, tw, x, y, 0x08);
                        map.Stamp(sub, sub.DecompressedHull(), plane, e.Orientation, x, y, false, true);
                    }
                }
                else if ((f & 0x10) != 0) map.Blocked(grid, subGrid, tw, x, y, 0x18);
                else
                {
                    int corners = Unwalkable(x, y);
                    if ((f & 1) == 0 && corners < 4) map.Stamp(sub, sub.DecompressedHull(), data.Plane(e.Orientation), e.Orientation, x, y, true, false);
                    else if ((f & 8) != 0 || corners > 3) map.Blocked(grid, subGrid, tw, x, y, 0x08);
                }
            }
        return map;
    }

    /// <summary><c>0x141d7fed0</c> and the lay-over loops of <c>0x141d89000</c>: the hull plane's cells, turned by the
    /// code around the 23 × 23 slot, at entry (x, y), clamped into the map, each layer kept at the lower value.</summary>
    void Stamp(SubTileWalk sub, byte[] hull, int plane, int code, int x, int y, bool walk, bool projectile)
    {
        int w = sub.HullWidth, h = sub.HullHeight, size = w * h;
        if (plane != 0 && (plane + 1) * size > hull.Length)
            throw new InvalidOperationException("DecompressSubTileHullPlane() had invalid plane index");
        int at = plane * size;
        int x0 = sub.X0, y0 = sub.Y0;
        int c = Math.Min(code, 8) * 3;
        bool swap = Orientation.Table[c] != 0;
        bool mx = Orientation.Table[c + 1] != 0;
        bool my = Orientation.Table[c + 2] != 0;
        int baseX = 23 * x, baseY = 23 * y;
        int maxX = Width - 1, maxY = Height - 1;
        var g = Grid;

        for (int v = 0; v < h; v++)
        {
            int ly = v + y0;
            int rowAt = at + v * w;
            for (int u = 0; u < w; u++)
            {
                byte cell = hull[rowAt + u];
                int lx = u + x0;
                int tx = swap ? (mx ? ly : 22 - ly) : (mx ? lx : 22 - lx);
                int ty = swap ? (my ? lx : 22 - lx) : (my ? ly : 22 - ly);
                int gx = baseX + tx;
                if (gx < 0) gx = 0; else if (gx > maxX) gx = maxX;
                int gy = baseY + ty;
                if (gy < 0) gy = 0; else if (gy > maxY) gy = maxY;
                if (walk && projectile) g.MinBoth(gx, gy, (byte)(cell & 0xf), (byte)(cell >> 4));
                else if (walk) g.MinWalk(gx, gy, (byte)(cell & 0xf));
                else g.MinProjectile(gx, gy, (byte)(cell >> 4));
            }
        }
    }

    /// <summary><c>0x141d89e60</c>: a blocked patch at entry (x, y), mask bit 8 for walking and 0x10 for projectiles.
    /// Toward each neighbour (up, right, down, left: bits 0x20, 0x40, 0x80, 0x100) that is a tile not blocked the same
    /// way it reaches 4 cells further, rising 1 … 4 away from the slot (<c>0x1429fe710</c>); cells outside the map are
    /// left out.</summary>
    void Blocked(TileGrid grid, SubTileWalk?[] subGrid, int tw, int x, int y, int mask)
    {
        for (int d = 0; d < 4; d++)
        {
            var (dx, dy) = Orientation.Directions[d];
            int nx = x + dx, ny = y + dy;
            if (!grid.Inside(nx, ny) || grid[nx, ny] is null) continue;
            int nf = subGrid[ny * tw + nx]?.F ?? 0;
            if (((mask & 8) != 0 && (nf & 8) == 0) || ((mask & 0x10) != 0 && (nf & 0x10) == 0)) mask |= 0x20 << d;
        }
        bool walk = (mask & 8) != 0, projectile = (mask & 0x10) != 0;
        var g = Grid;
        g.SetTileBlocked(y * tw + x, walk, projectile);

        if ((mask & 0x1e0) == 0) return;

        int x0 = (mask & 0x100) != 0 ? -4 : 0, x1 = (mask & 0x40) != 0 ? 27 : 23;
        int baseX = 23 * x, baseY = 23 * y;

        void ApplyBandCell(int gx, int gy, byte val)
        {
            if (walk && projectile) g.MinBoth(gx, gy, val, val);
            else if (walk) g.MinWalk(gx, gy, val);
            else g.MinProjectile(gx, gy, val);
        }

        // Top band: ry in [-4..-1]
        if ((mask & 0x20) != 0 && y > 0)
        {
            for (int ry = -4; ry < 0; ry++)
            {
                int gy = baseY + ry;
                int dyVal = -ry;
                for (int rx = x0; rx < x1; rx++)
                {
                    int gx = baseX + rx;
                    if ((uint)gx >= (uint)Width) continue;
                    int dxVal = rx < 0 ? -rx : rx >= 23 ? rx - 22 : 0;
                    ApplyBandCell(gx, gy, (byte)Math.Max(dyVal, dxVal));
                }
            }
        }
        // Bottom band: ry in [23..26]
        if ((mask & 0x80) != 0 && y + 1 < g.TileHeight)
        {
            for (int ry = 23; ry < 27; ry++)
            {
                int gy = baseY + ry;
                int dyVal = ry - 22;
                for (int rx = x0; rx < x1; rx++)
                {
                    int gx = baseX + rx;
                    if ((uint)gx >= (uint)Width) continue;
                    int dxVal = rx < 0 ? -rx : rx >= 23 ? rx - 22 : 0;
                    ApplyBandCell(gx, gy, (byte)Math.Max(dyVal, dxVal));
                }
            }
        }
        // Left band (interior rows 0..22; top/bottom corners already applied above)
        if ((mask & 0x100) != 0 && x > 0)
        {
            for (int ry = 0; ry < 23; ry++)
            {
                int gy = baseY + ry;
                for (int rx = -4; rx < 0; rx++)
                    ApplyBandCell(baseX + rx, gy, (byte)(-rx));
            }
        }
        // Right band (interior rows 0..22)
        if ((mask & 0x40) != 0 && x + 1 < tw)
        {
            for (int ry = 0; ry < 23; ry++)
            {
                int gy = baseY + ry;
                for (int rx = 23; rx < 27; rx++)
                    ApplyBandCell(baseX + rx, gy, (byte)(rx - 22));
            }
        }
    }
}

/// <summary>An LZ4 block decoder (the client's <c>0x140e44ff0</c>, LZ4_decompress_safe).</summary>
public static class Lz4
{
    /// <summary>Decodes <paramref name="input"/> into <paramref name="output"/>; the decoded length, or −1 when the
    /// block is malformed or does not fit.</summary>
    public static int Decompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int ip = 0, op = 0;
        while (ip < input.Length)
        {
            int token = input[ip++];
            int literals = token >> 4;
            if (literals == 15)
                for (byte b = 255; b == 255 && ip < input.Length;) literals += b = input[ip++];
            if (ip + literals > input.Length || op + literals > output.Length) return -1;
            input.Slice(ip, literals).CopyTo(output[op..]);
            ip += literals;
            op += literals;
            if (ip >= input.Length) break;
            if (ip + 2 > input.Length) return -1;
            int offset = input[ip] | input[ip + 1] << 8;
            ip += 2;
            if (offset == 0 || offset > op) return -1;
            int match = (token & 15) + 4;
            if ((token & 15) == 15)
                for (byte b = 255; b == 255;)
                {
                    if (ip >= input.Length) return -1;
                    match += b = input[ip++];
                }
            if (op + match > output.Length) return -1;
            for (int k = 0; k < match; k++, op++) output[op] = output[op - offset];
        }
        return op;
    }
}
