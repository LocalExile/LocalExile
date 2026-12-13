using System.Collections.Concurrent;
using System.Text.Json;

/// <summary>Surface heights in steps of 7.8125 world units (positive up). A sparse resolved surface capture
/// can fill gaps in the model. Legacy terrain-only captures are a fallback for areas without generated tiles.</summary>
public static class TerrainHeights
{
    const string Folder = "data/walkability";
    const short Unknown = short.MinValue;

    internal sealed record Grid(int W, int H, short[] Cells)
    {
        public int? At(int x, int y)
        {
            if ((uint)x >= (uint)W || (uint)y >= (uint)H) return null;
            short v = Cells[y * W + x];
            return v == Unknown ? null : v;
        }
    }

    static readonly ConcurrentDictionary<string, Grid?> Loaded = new();

    /// <summary>The height at a cell in the area, before objects specific to a player's view.</summary>
    public static int? At(string areaId, uint seed, int x, int y) => AreaOf(areaId, seed)?.At(x, y);

    /// <summary>Looked up once per player. Reacquire after <see cref="Forgotten"/> changes.</summary>
    public sealed class Area
    {
        readonly Grid? surface, ground;
        internal Area(Grid? surface, Grid? ground) => (this.surface, this.ground) = (surface, ground);
        public int? At(int x, int y) => surface?.At(x, y) ?? ground?.At(x, y);
        internal (int W, int H) Size => ((ground ?? surface!).W, (ground ?? surface!).H);
    }

    public static Area? AreaOf(string areaId, uint seed) =>
        Resolve(areaId, seed, ServerLevels.For(areaId, seed) is { } level ? new Grid(level.Width, level.Height, level.Heights) : null);

    internal static Area? AreaOf(AreaLayout layout, uint seed) =>
        Resolve(layout.Id, seed, layout.CellHeights is { } cells ? new Grid(layout.GridW, layout.GridH, cells) : null);

    static Area? Resolve(string areaId, uint seed, Grid? generated)
    {
        string stem = $"{areaId}_seed{seed}";
        var ground = generated ?? Loaded.GetOrAdd(stem + ".heights", Load);
        var surface = Loaded.GetOrAdd(stem + ".surface", Load);
        if (surface is null && ground is null) return null;
        if (ground is not null && surface is not null && (surface.W != ground.W || surface.H != ground.H)) surface = null;
        return new Area(surface, ground);
    }

    public static int Forgotten => Volatile.Read(ref forgotten);
    static int forgotten;

    public static (int W, int H)? Size(string areaId, uint seed) => AreaOf(areaId, seed)?.Size;

    static Grid? Load(string stem)
    {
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
        Loaded.TryRemove($"{areaId}_seed{seed}.heights", out _);
        Loaded.TryRemove($"{areaId}_seed{seed}.surface", out _);
        Interlocked.Increment(ref forgotten);
    }
}
