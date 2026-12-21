using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Data.Terrain.Generation;

/// <summary>Surface heights in steps of 7.8125 world units (positive up). A sparse resolved surface capture
/// can fill gaps in the model. Legacy terrain-only captures are a fallback for areas without generated tiles.</summary>
public static class TerrainHeights
{
    const string Folder = "data/walkability";
    const short Unknown = short.MinValue;

    internal sealed record Grid(int W, int H, short[] Cells)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int? At(int x, int y)
        {
            if (W <= 0 || H <= 0 || (uint)x >= (uint)W || (uint)y >= (uint)H) return null;
            long idx = (long)y * W + x;
            if ((ulong)idx >= (ulong)Cells.Length) return null;
            short v = Cells[idx];
            return v == Unknown ? null : v;
        }
    }

    sealed class ResolvedArea(string areaId, uint seed, long generation, Area? area)
    {
        public readonly string AreaId = areaId;
        public readonly uint Seed = seed;
        public readonly long Generation = generation;
        public readonly Area? Area = area;
    }

    const int MaxAreaCache = 32;
    static readonly ConcurrentDictionary<(string AreaId, uint Seed, bool Surface), Grid?> Loaded = new();
    static readonly ConcurrentDictionary<(string AreaId, uint Seed), ResolvedArea> AreaCache = new();
    static readonly Lock CacheGenGate = new();
    static volatile ResolvedArea? _last;
    static long _cacheGeneration;
    static int _cacheVer, _cacheFg;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long PackGen(int ver, int fg) => ((long)fg << 32) | (uint)ver;

    /// <summary>The height at a cell in the area, before objects specific to a player's view.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int? At(string areaId, uint seed, int x, int y) => AreaOf(areaId, seed)?.At(x, y);

    /// <summary>Looked up once per player. Reacquire after <see cref="Forgotten"/> changes.</summary>
    public sealed class Area
    {
        readonly Grid? surface, ground;
        readonly HeightMap? heightMap;

        internal Area(Grid? surface, Grid? ground, HeightMap? heightMap = null) =>
            (this.surface, this.ground, this.heightMap) = (surface, ground, heightMap);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int? At(int x, int y)
        {
            if (surface?.At(x, y) is int s) return s;
            if (heightMap is not null)
                return heightMap.TryAt(x, y) is int h && h != Unknown ? h : null;
            return ground?.At(x, y);
        }

        internal (int W, int H) Size => heightMap is not null
            ? (heightMap.Width, heightMap.Height)
            : ((ground ?? surface!).W, (ground ?? surface!).H);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Area? AreaOf(string areaId, uint seed)
    {
        long gen = PackGen(ServerLevels.CacheVersion, Volatile.Read(ref forgotten));
        var last = _last;
        if (last is not null && last.Seed == seed && last.Generation == gen
            && (ReferenceEquals(last.AreaId, areaId) || string.Equals(last.AreaId, areaId, StringComparison.Ordinal)))
            return last.Area;
        return AreaOfSlow(areaId, seed, gen);
    }

    static Area? AreaOfSlow(string areaId, uint seed, long gen)
    {
        if (Volatile.Read(ref _cacheGeneration) != gen)
        {
            lock (CacheGenGate)
            {
                int curVer = ServerLevels.CacheVersion;
                int curFg = Volatile.Read(ref forgotten);
                long curGen = PackGen(curVer, curFg);
                if (_cacheGeneration != curGen && (curFg > _cacheFg || curVer > _cacheVer))
                {
                    AreaCache.Clear();
                    _cacheVer = curVer;
                    _cacheFg = curFg;
                    Volatile.Write(ref _cacheGeneration, curGen);
                }
            }
        }
        var key = (areaId, seed);
        if (AreaCache.TryGetValue(key, out var hit) && hit.Generation == gen)
        {
            _last = hit;
            return hit.Area;
        }
        var level = ServerLevels.For(areaId, seed);
        Area? area = level is null
            ? Resolve(areaId, seed, null, null)
            : level.DirectHeights is { } directHeights
                ? Resolve(areaId, seed, new Grid(level.Width, level.Height, directHeights), null)
                : level.HeightMap is { } hm
                    ? Resolve(areaId, seed, null, hm)
                    : Resolve(areaId, seed, new Grid(level.Width, level.Height, level.Heights), null);
        // Only cache when no concurrent invalidation or eviction changed the generation while resolving.
        if (LabyrinthDay.DifficultyOf(areaId) is null
            && PackGen(ServerLevels.CacheVersion, Volatile.Read(ref forgotten)) == gen
            && Volatile.Read(ref _cacheGeneration) == gen)
        {
            if (AreaCache.Count >= MaxAreaCache)
            {
                lock (CacheGenGate)
                {
                    if (AreaCache.Count >= MaxAreaCache) AreaCache.Clear();
                }
            }
            var entry = new ResolvedArea(areaId, seed, gen, area);
            AreaCache[key] = entry;
            _last = entry;
        }
        return area;
    }

    internal static Area? AreaOf(AreaLayout layout, uint seed)
    {
        if (layout.CellHeightsOverridden)
        {
            return layout.DirectCellHeights is { } cells
                ? Resolve(layout.Id, seed, new Grid(layout.GridW, layout.GridH, cells), null)
                : Resolve(layout.Id, seed, null, null);
        }
        if (layout.Level is { } level && level.Width == layout.GridW && level.Height == layout.GridH)
        {
            if (level.DirectHeights is { } levelCells)
                return Resolve(layout.Id, seed, new Grid(layout.GridW, layout.GridH, levelCells), null);
            if (level.HeightMap is { } hm)
                return Resolve(layout.Id, seed, null, hm);
        }
        if (layout.CellHeights is { } fallbackCells)
            return Resolve(layout.Id, seed, new Grid(layout.GridW, layout.GridH, fallbackCells), null);
        return Resolve(layout.Id, seed, null, null);
    }

    static Area? Resolve(string areaId, uint seed, Grid? generated, HeightMap? heightMap)
    {
        var ground = generated is null && heightMap is null
            ? Loaded.GetOrAdd((areaId, seed, false), Load)
            : generated;
        var surface = Loaded.GetOrAdd((areaId, seed, true), Load);
        if (surface is null && ground is null && heightMap is null) return null;
        if (surface is not null)
        {
            int gw = heightMap?.Width ?? ground?.W ?? surface.W;
            int gh = heightMap?.Height ?? ground?.H ?? surface.H;
            if (surface.W != gw || surface.H != gh) surface = null;
        }
        return new Area(surface, ground, heightMap);
    }

    public static int Forgotten => Volatile.Read(ref forgotten);
    static int forgotten;

    public static (int W, int H)? Size(string areaId, uint seed) => AreaOf(areaId, seed)?.Size;

    static Grid? Load((string AreaId, uint Seed, bool Surface) key)
    {
        string stem = $"{key.AreaId}_seed{key.Seed}{(key.Surface ? ".surface" : ".heights")}";
        string bin = Path.Combine(Folder, stem + ".bin"), meta = Path.Combine(Folder, stem + ".json");
        if (!File.Exists(bin) || !File.Exists(meta)) return null;
        using var d = JsonDocument.Parse(File.ReadAllBytes(meta));
        int w = d.RootElement.GetProperty("w").GetInt32(), h = d.RootElement.GetProperty("h").GetInt32();
        byte[] raw = File.ReadAllBytes(bin);
        if (w <= 0 || h <= 0 || raw.Length != (long)w * h * 2) return null;
        var cells = new short[w * h];
        Buffer.BlockCopy(raw, 0, cells, 0, raw.Length);
        return new Grid(w, h, cells);
    }

    /// <summary>Read new captures on the next lookup.</summary>
    public static void Forget(string areaId, uint seed)
    {
        Loaded.TryRemove((areaId, seed, false), out _);
        Loaded.TryRemove((areaId, seed, true), out _);
        Interlocked.Increment(ref forgotten);
        AreaCache.TryRemove((areaId, seed), out _);
        _last = null;
    }
}
