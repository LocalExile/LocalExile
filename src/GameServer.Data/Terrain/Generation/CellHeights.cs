using System.Runtime.CompilerServices;

namespace GameServer.Data.Terrain.Generation;

/// <summary>Compact per-tile entry for on-demand ground height evaluation: the sub-tile walk/height palette, the
/// tile's height offset and its inverse orientation code (<c>0x142fc2028</c>).</summary>
public readonly record struct HeightTile(SubTileWalk? Sub, short HeightOffset, byte BackCode);

/// <summary>On-demand cell height lookup matching <see cref="CellHeights.Build"/> + <see cref="CellHeights.Apply"/>
/// bit-for-bit without allocating a <c>short[W * H]</c> LOH buffer (~60 KB per map instead of ~6.8 MB).</summary>
public sealed class HeightMap
{
    readonly HeightTile[] _tiles;
    readonly HeightRectangle[] _rectangles;
    readonly int[]? _tileRectOffsets;
    readonly int[]? _tileRectIndices;

    public int TileWidth { get; }
    public int TileHeight { get; }
    public int Width => TileWidth * 23;
    public int Height => TileHeight * 23;

    internal HeightMap(int tileWidth, int tileHeight, HeightTile[] tiles, HeightRectangle[] rectangles)
    {
        TileWidth = tileWidth;
        TileHeight = tileHeight;
        _tiles = tiles;
        _rectangles = rectangles;
        if (rectangles.Length == 0 || tileWidth <= 0 || tileHeight <= 0) return;

        int tileCount = tileWidth * tileHeight;
        int w = tileWidth * 23, h = tileHeight * 23;
        var counts = new int[tileCount];
        int totalRefs = 0;
        for (int ri = 0; ri < rectangles.Length; ri++)
        {
            var r = rectangles[ri];
            int x0 = Math.Max(0, r.X), y0 = Math.Max(0, r.Y);
            int x1 = Math.Min(w, r.X + r.Width), y1 = Math.Min(h, r.Y + r.Height);
            if (x0 >= x1 || y0 >= y1) continue;
            int tx0 = x0 / 23, tx1 = (x1 - 1) / 23;
            int ty0 = y0 / 23, ty1 = (y1 - 1) / 23;
            for (int ty = ty0; ty <= ty1; ty++)
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    counts[ty * tileWidth + tx]++;
                    totalRefs++;
                }
        }
        if (totalRefs == 0) return;

        var offsets = new int[tileCount + 1];
        for (int i = 0; i < tileCount; i++) offsets[i + 1] = offsets[i] + counts[i];
        var indices = new int[totalRefs];
        Array.Clear(counts);
        for (int ri = 0; ri < rectangles.Length; ri++)
        {
            var r = rectangles[ri];
            int x0 = Math.Max(0, r.X), y0 = Math.Max(0, r.Y);
            int x1 = Math.Min(w, r.X + r.Width), y1 = Math.Min(h, r.Y + r.Height);
            if (x0 >= x1 || y0 >= y1) continue;
            int tx0 = x0 / 23, tx1 = (x1 - 1) / 23;
            int ty0 = y0 / 23, ty1 = (y1 - 1) / 23;
            for (int ty = ty0; ty <= ty1; ty++)
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    int ti = ty * tileWidth + tx;
                    indices[offsets[ti] + counts[ti]++] = ri;
                }
        }
        _tileRectOffsets = offsets;
        _tileRectIndices = indices;
    }

    /// <summary>Natural ground height at cell (<paramref name="x"/>, <paramref name="y"/>) before any height rectangles.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static short TileHeightAt(HeightTile[] tiles, int tileWidth, int x, int y)
    {
        int tx = x / 23, ty = y / 23;
        ref readonly var tile = ref tiles[ty * tileWidth + tx];
        if (tile.Sub is not { } sub) return 0;
        int lx = x - tx * 23, ly = y - ty * 23;
        int u, v;
        // 0x142faa4d8: per back-turned orientation code, which of (22 − x, x, 22 − y, y) give tile-frame (u, v).
        switch (tile.BackCode)
        {
            case 0: u = lx; v = ly; break;
            case 1: u = 22 - ly; v = lx; break;
            case 2: u = 22 - lx; v = 22 - ly; break;
            case 3: u = ly; v = 22 - lx; break;
            case 4: u = 22 - lx; v = ly; break;
            case 5: u = 22 - ly; v = 22 - lx; break;
            case 6: u = lx; v = 22 - ly; break;
            case 7: u = ly; v = lx; break;
            default: u = lx; v = ly; break;
        }
        return (short)(sub.HeightAt(v * 23 + u) + tile.HeightOffset);
    }

    /// <summary>Height in steps at (<paramref name="x"/>, <paramref name="y"/>), or null outside the map.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int? TryAt(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return null;
        return AtUnchecked(x, y);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    short AtUnchecked(int x, int y)
    {
        int tx = x / 23, ty = y / 23;
        int ti = ty * TileWidth + tx;
        if (_tileRectOffsets is { } offsets)
        {
            int start = offsets[ti], end = offsets[ti + 1];
            if (start != end)
            {
                bool found = false;
                int best = int.MinValue;
                var indices = _tileRectIndices!;
                for (int k = start; k < end; k++)
                {
                    if (_rectangles[indices[k]].At(x, y) is int steps && (!found || steps > best))
                    {
                        best = steps;
                        found = true;
                    }
                }
                if (found) return checked((short)best);
            }
        }
        ref readonly var tile = ref _tiles[ti];
        if (tile.Sub is not { } sub) return 0;
        int lx = x - tx * 23, ly = y - ty * 23;
        int u, v;
        // 0x142faa4d8: per back-turned orientation code, which of (22 − x, x, 22 − y, y) give tile-frame (u, v).
        switch (tile.BackCode)
        {
            case 0: u = lx; v = ly; break;
            case 1: u = 22 - ly; v = lx; break;
            case 2: u = 22 - lx; v = 22 - ly; break;
            case 3: u = ly; v = 22 - lx; break;
            case 4: u = 22 - lx; v = ly; break;
            case 5: u = 22 - ly; v = 22 - lx; break;
            case 6: u = lx; v = 22 - ly; break;
            case 7: u = ly; v = lx; break;
            default: u = lx; v = ly; break;
        }
        return (short)(sub.HeightAt(v * 23 + u) + tile.HeightOffset);
    }

    /// <summary>Materializes the full dense <c>short[Width * Height]</c> height grid (for legacy callers/diagnostics).</summary>
    public short[] Materialize()
    {
        int w = Width, h = Height;
        var heights = new short[w * h];
        for (int ty = 0; ty < TileHeight; ty++)
            for (int tx = 0; tx < TileWidth; tx++)
            {
                ref readonly var tile = ref _tiles[ty * TileWidth + tx];
                if (tile.Sub is not { } sub) continue;
                int baseX = tx * 23, baseY = ty * 23;
                short offset = tile.HeightOffset;
                switch (tile.BackCode)
                {
                    case 0:
                    default:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX, src = y * 23;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt(src + x) + offset);
                        }
                        break;
                    case 1:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX, u = 22 - y;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt(x * 23 + u) + offset);
                        }
                        break;
                    case 2:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX, src = (22 - y) * 23;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt(src + (22 - x)) + offset);
                        }
                        break;
                    case 3:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt((22 - x) * 23 + y) + offset);
                        }
                        break;
                    case 4:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX, src = y * 23;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt(src + (22 - x)) + offset);
                        }
                        break;
                    case 5:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX, u = 22 - y;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt((22 - x) * 23 + u) + offset);
                        }
                        break;
                    case 6:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX, src = (22 - y) * 23;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt(src + x) + offset);
                        }
                        break;
                    case 7:
                        for (int y = 0; y < 23; y++)
                        {
                            int dst = (baseY + y) * w + baseX;
                            for (int x = 0; x < 23; x++) heights[dst + x] = (short)(sub.HeightAt(x * 23 + y) + offset);
                        }
                        break;
                }
            }
        if (_rectangles.Length > 0 && w > 0 && h > 0) CellHeights.Apply(heights, w, _rectangles);
        return heights;
    }
}

/// <summary>The ground height of every cell of a generated map (23 cells per tile), in the client's height units
/// (× 7.8125 for world units; <c>0x141d88270</c> interpolates between the four cells around a point).
/// <c>0x141d880a0</c>: the highest of the map's height rectangles (+0x130) that holds the cell, else
/// <c>0x141d88190</c>: the entry's sub-tile height (<see cref="SubTileWalk.HeightAt"/>) at the cell turned back into the
/// tile's frame (<c>0x141d80790</c>) plus map +0x104 × the entry's height (+0x30). The port's offsets already carry
/// StoreyHeight (+0x104 = 1). The doodad stage adds the rectangles after building the natural grid. An empty
/// entry, or one without walkability data, is 0.</summary>
public static class CellHeights
{
    // 0x142fc2028: the code that turns an entry of each orientation back (1 and 3 swap); 0x142faa4d8: per code, which
    // of (22 − x, x, 22 − y, y) give the tile-frame column and row (unrolled in HeightMap).
    static readonly byte[] Back = [0, 3, 2, 1, 4, 5, 6, 7, 8];

    /// <summary>Collects the compact per-tile height references for <paramref name="grid"/> (zero per-cell allocation).</summary>
    internal static HeightTile[] BuildTiles(TileGrid grid, Func<TileDef, TileWalk?> walkData)
    {
        int tw = grid.Width, th = grid.Height;
        var tiles = new HeightTile[tw * th];
        for (int ty = 0; ty < th; ty++)
            for (int tx = 0; tx < tw; tx++)
            {
                if (grid[tx, ty] is not { } e || Sub(e, walkData) is not { } sub) continue;
                tiles[ty * tw + tx] = new HeightTile(sub, e.HeightOffset, Back[Math.Min(e.Orientation, (byte)8)]);
            }
        return tiles;
    }

    public static short[] Build(TileGrid grid, Func<TileDef, TileWalk?> walkData) =>
        new HeightMap(grid.Width, grid.Height, BuildTiles(grid, walkData), []).Materialize();

    /// <summary>Resolve all +0x130 rectangles before replacing the natural grid. A rectangle can also lower terrain.</summary>
    public static void Apply(short[] heights, int width, IEnumerable<HeightRectangle> rectangles)
    {
        if (width <= 0 || heights.Length == 0) return;
        int height = heights.Length / width;
        var covered = new HashSet<int>();
        foreach (var r in rectangles)
            for (int y = Math.Max(0, r.Y); y < Math.Min(height, r.Y + r.Height); y++)
                for (int x = Math.Max(0, r.X); x < Math.Min(width, r.X + r.Width); x++)
                {
                    if (r.At(x, y) is not int steps) continue;
                    int i = y * width + x;
                    if (covered.Add(i) || steps > heights[i]) heights[i] = checked((short)steps);
                }
    }

    // The entry's sub-tile, as for the walkability grids: O(1) inverse orientation map into the tile's own frame.
    internal static SubTileWalk? Sub(TileEntry e, Func<TileDef, TileWalk?> walkData)
    {
        if (walkData(e.Tile) is not { } data) return null;
        return Sub(e, data);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SubTileWalk? Sub(TileEntry e, TileWalk data)
    {
        int tw = e.Tile.Width, th = e.Tile.Height;
        if (tw == 1 && th == 1) return e.OffsetX == 0 && e.OffsetY == 0 && data.SubTiles.Length > 0 ? data.SubTiles[0] : null;
        int o = Math.Min(e.Orientation, (byte)8);
        var (rw, rh) = Orientation.Size(o, tw, th);
        var (u, v) = Orientation.Map(Back[o], e.OffsetX, e.OffsetY, rw, rh);
        if ((uint)u < (uint)tw && (uint)v < (uint)th)
        {
            int idx = v * tw + u;
            return idx < data.SubTiles.Length ? data.SubTiles[idx] : null;
        }
        return null;
    }
}
