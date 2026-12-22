using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Data.Terrain.Generation;


/// <summary>
/// What stops projectiles in an area: the second grid of the client's walkability provider (scripts/walkmaps,
/// data/walkability/&lt;area&gt;_seed&lt;seed&gt;.projectile.bin, one byte per cell, sized like the walk map's .json). 0 blocks
/// (walls, doodads); 1..5 let projectiles through, including water and other cells the walk map blocks
/// (Agents/docs/protocol/11-skills.md §10).
/// </summary>
public static class ProjectileGrid
{
    const string Folder = "data/walkability";

    sealed record Grid(int W, int H, byte[] Cells);

    sealed class ResolvedArea(string areaId, uint seed, int version, Area? area)
    {
        public readonly string AreaId = areaId;
        public readonly uint Seed = seed;
        public readonly int Version = version;
        public readonly Area? Area = area;
    }

    const int MaxAreaCache = 32;
    static readonly ConcurrentDictionary<(string AreaId, uint Seed), Grid?> Loaded = new();
    static readonly ConcurrentDictionary<(string AreaId, uint Seed), ResolvedArea> AreaCache = new();
    static readonly Lock CacheVersionGate = new();
    static volatile ResolvedArea? _last;
    static int _cacheVersion;

    /// <summary>Whether a cell stops projectiles (cells off the grid do), or null without a capture or a level the
    /// Gateway generates itself (ServerLevels).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool? Blocks(string areaId, uint seed, int x, int y) =>
        Of(areaId, seed) is { } area ? area.Blocks(x, y) : null;

    /// <summary>An area's cells, looked up once. <see cref="Blocks(string, uint, int, int)"/> finds the area by its name
    /// for every cell asked, and a flight asks for each cell it crosses at every step of the simulation.</summary>
    public sealed class Area
    {
        readonly int w, h;
        readonly byte[]? cells;
        readonly WalkGrid? walkGrid;

        internal Area(int w, int h, byte[] cells) => (this.w, this.h, this.cells) = (Math.Max(0, w), Math.Max(0, h), cells);
        internal Area(WalkGrid walkGrid) => (this.w, this.h, this.walkGrid) = (walkGrid.Width, walkGrid.Height, walkGrid);

        /// <summary>Whether the cell stops projectiles (cells off the grid do).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Blocks(int x, int y) => Blocks(x, y, 1);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Blocks(int x, int y, int clearance) =>
            w <= 0 || h <= 0 || (uint)x >= (uint)w || (uint)y >= (uint)h
            || (walkGrid is not null ? walkGrid.ProjectileAt(x, y) : cells![y * w + x]) < clearance;
    }

    /// <summary>The area's cells as <see cref="Blocks(string, uint, int, int)"/> reads them (the capture, else the level
    /// the Gateway generated), or null when it has neither.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Area? Of(string areaId, uint seed)
    {
        int ver = ServerLevels.CacheVersion;
        var last = _last;
        if (last is not null && last.Seed == seed && last.Version == ver
            && (ReferenceEquals(last.AreaId, areaId) || string.Equals(last.AreaId, areaId, StringComparison.Ordinal)))
            return last.Area;
        return OfSlow(areaId, seed, ver);
    }

    static Area? OfSlow(string areaId, uint seed, int ver)
    {
        if (Volatile.Read(ref _cacheVersion) < ver)
        {
            lock (CacheVersionGate)
            {
                int curVer = ServerLevels.CacheVersion;
                if (_cacheVersion < curVer)
                {
                    AreaCache.Clear();
                    Volatile.Write(ref _cacheVersion, curVer);
                }
            }
        }
        var key = (areaId, seed);
        if (AreaCache.TryGetValue(key, out var hit) && hit.Version == ver)
        {
            _last = hit;
            return hit.Area;
        }
        Area? area;
        if (Loaded.GetOrAdd(key, Load) is { } g) area = new(g.W, g.H, g.Cells);
        else if (ServerLevels.For(areaId, seed) is { } level)
            area = level.WalkGrid is { } wg ? new(wg) : new(level.Width, level.Height, level.Projectile);
        else area = null;

        // Only cache when no concurrent invalidation or eviction changed the version while resolving.
        if (LabyrinthDay.DifficultyOf(areaId) is null
            && ServerLevels.CacheVersion == ver
            && Volatile.Read(ref _cacheVersion) == ver)
        {
            if (AreaCache.Count >= MaxAreaCache)
            {
                lock (CacheVersionGate)
                {
                    if (AreaCache.Count >= MaxAreaCache) AreaCache.Clear();
                }
            }
            var entry = new ResolvedArea(areaId, seed, ver, area);
            AreaCache[key] = entry;
            _last = entry;
        }
        return area;
    }

    static Grid? Load((string AreaId, uint Seed) key)
    {
        string stem = $"{key.AreaId}_seed{key.Seed}";
        string bin = Path.Combine(Folder, stem + ".projectile.bin"), meta = Path.Combine(Folder, stem + ".json");
        if (!File.Exists(bin) || !File.Exists(meta)) return null;
        using var d = JsonDocument.Parse(File.ReadAllBytes(meta));
        int w = d.RootElement.GetProperty("w").GetInt32(), h = d.RootElement.GetProperty("h").GetInt32();
        byte[] cells = File.ReadAllBytes(bin);
        if (w <= 0 || h <= 0 || cells.LongLength != (long)w * h) return null;
        Console.WriteLine($"[gateway] projectile grid {stem}: {w}x{h}, {cells.Count(c => c == 0)} blocking cells");
        return new Grid(w, h, cells);
    }
}
