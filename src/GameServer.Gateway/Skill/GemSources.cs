using System.Collections.Immutable;
using System.Text.Json;
using GameServer.Core;

/// <summary>
/// Which gems can drop from monsters (19-gems.md §5). The data's SkillGems table also holds rows that never drop from
/// the random drop pool in 3.29: Graft skills (the Chayula gems), item-granted and legacy skills (Envy, Death Aura,
/// Quickstep — only a curated Ruthless Hillock starter drop — the single-level utility rows) and placeholders such as
/// "...". The drop pool is therefore the gems the game actually gives a player: the QuestRewardOffers gems of every class, each class's starting gems (Characters StartSkillGem/StartSupportGem), the
/// drop-only exceptional supports (Empower, Enhance, Enlighten), and any runtime overlay gems registered via
/// <see cref="RegisterOverlay"/>.
/// </summary>
public static class GemSources
{
    sealed record RegisteredGem(long Id, string Owner, string BaseTypeId, bool Exceptional);

    static ImmutableArray<RegisteredGem> _overlays = [];
    static long _nextId;
    static long _revision;

    /// <summary>Advances whenever a runtime gem drop-pool overlay is added or removed.</summary>
    public static long Revision => Volatile.Read(ref _revision);

    public static readonly HashSet<string> ExceptionalSupports = new(StringComparer.Ordinal)
    {
        "Empower Support",
        "Enhance Support",
        "Enlighten Support",
    };

    /// <summary>Ultra-rare drop-only active gems (e.g. Portal) rolled in a separate rare tier rather than uniformly.</summary>
    public static readonly HashSet<string> RareDropOnlyGems = new(StringComparer.Ordinal)
    {
        "Portal",
    };

    static readonly string[] DropOnlyGems =
    [
        "Empower Support",
        "Enhance Support",
        "Enlighten Support",
        "Portal",
    ];

    public static bool IsRareDropOnlyGem(ItemCatalog.BaseType type) => RareDropOnlyGems.Contains(type.Name);

    /// <summary>Registers a gem base type (by <c>BaseItemTypes</c> Id or name) into the natural gem drop pool until the
    /// handle is disposed or <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable RegisterOverlay(string owner, string baseTypeId, bool exceptional = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseTypeId);
        long id = Interlocked.Increment(ref _nextId);
        ImmutableInterlocked.Update(ref _overlays, list => list.Add(new(id, owner, baseTypeId, exceptional)));
        Interlocked.Increment(ref _revision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _overlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _revision);
        }));
    }

    public static bool IsExceptionalSupport(ItemCatalog.BaseType type)
    {
        if (ExceptionalSupports.Contains(type.Name)) return true;
        var overlays = _overlays;
        for (int i = 0; i < overlays.Length; i++)
            if (overlays[i].Exceptional
                && (overlays[i].BaseTypeId.Equals(type.Id, StringComparison.OrdinalIgnoreCase)
                    || overlays[i].BaseTypeId.Equals(type.Name, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    /// <summary>The support gems a skill gem can be imbued with, by BaseItemTypes Id: their IndexableSupportGems index
    /// (<see cref="GameServer.Core.Protocol.Instance.Item.SupportGemIndex"/>).</summary>
    public static IReadOnlyDictionary<string, int> ImbuedSupports(ItemCatalog items)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!ClientTables.Has("IndexableSupportGems") || !ClientTables.Has("SkillGems")) return result;
        var gems = ClientTables.Table("SkillGems");
        foreach (var row in ClientTables.Table("IndexableSupportGems"))
            if (row.IntOrNull("SupportGem") is int gem && gem >= 0 && gem < gems.Count && row.IntOrNull("Index") is int index and > 0
                && gems[gem].IntOrNull("BaseItemTypesKey") is int baseRow && items.Row(baseRow) is { Supported: true } type)
                result.TryAdd(type.Id, index);
        return result;
    }

    sealed class PoolCache
    {
        public (long Catalog, long Gems) Version;
        public IReadOnlySet<int>? Rows;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemCatalog, PoolCache> Pools = new();

    public static IReadOnlySet<int> DropPool(ItemCatalog items, string folder = "data")
    {
        if (folder != "data") return BuildPool(items, folder);
        var cache = Pools.GetOrCreateValue(items);
        lock (cache)
        {
            var version = (items.Revision, Revision);
            if (cache.Rows is not null && version == cache.Version) return cache.Rows;
            var rows = BuildPool(items, folder);
            cache.Version = version;
            return cache.Rows = rows;
        }
    }

    static IReadOnlySet<int> BuildPool(ItemCatalog items, string folder)
    {
        var pool = new HashSet<int>();
        foreach (var offer in QuestRewardCatalog.Load(folder).Offers)
            foreach (var choice in offer.Choices)
                if (items.Row(choice.ItemRow) is { } type && items.Gem(type) is not null) pool.Add(type.Row);
        // Include standard non-Royale vendor gems (Lilly Roth / Siosa stock) and indexable supports so standard skills
        // and all Ruthless drop-only support gems (Inspiration, Spell Totem, Trap, CWDT, CoC, Culling Strike, etc.)
        // are obtainable in the natural drop pool.
        if (ClientTables.Has("vendor_gems"))
        {
            foreach (var row in ClientTables.Table("vendor_gems"))
                if (row.Text("Base") is { Length: > 0 } baseId
                    && !baseId.Contains("Royale", StringComparison.OrdinalIgnoreCase)
                    && items.Find(baseId) is { Supported: true } type
                    && items.Gem(type) is not null
                    && !type.Name.StartsWith("Vaal ", StringComparison.Ordinal)
                    && !type.Name.StartsWith("Awakened ", StringComparison.Ordinal))
                    pool.Add(type.Row);
        }
        if (ClientTables.Has("IndexableSupportGems") && ClientTables.Has("SkillGems"))
        {
            var g = ClientTables.Table("SkillGems");
            foreach (var row in ClientTables.Table("IndexableSupportGems"))
                if (row.IntOrNull("SupportGem") is int sgRow && sgRow >= 0 && sgRow < g.Count
                    && g[sgRow].IntOrNull("BaseItemTypesKey") is int baseRow
                    && items.Row(baseRow) is { Supported: true } type
                    && !type.Id.Contains("Royale", StringComparison.OrdinalIgnoreCase)
                    && !type.Name.StartsWith("Awakened ", StringComparison.Ordinal)
                    && items.Gem(type) is not null)
                    pool.Add(type.Row);
        }
        if (ClientTables.Has("Characters") && ClientTables.Has("SkillGems"))
        {
            var c = ClientTables.Table("Characters");
            var g = ClientTables.Table("SkillGems");
            foreach (var character in c)
                foreach (string column in new[] { "StartSkillGem", "StartSupportGem" })
                    if (character.IntOrNull(column) is int row && row >= 0 && row < g.Count
                        && g[row].IntOrNull("BaseItemTypesKey") is int baseRow
                        && items.Row(baseRow) is { } type && items.Gem(type) is not null)
                        pool.Add(type.Row);
        }
        foreach (string name in DropOnlyGems)
            if (items.Find(name) is { } type && items.Gem(type) is not null) pool.Add(type.Row);
        var overlays = _overlays;
        for (int i = 0; i < overlays.Length; i++)
        {
            string id = overlays[i].BaseTypeId;
            var type = items.ById(id)
                ?? items.All.FirstOrDefault(t => t.Supported && string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase));
            if (type is { Supported: true } && items.Gem(type) is not null)
                pool.Add(type.Row);
        }
        return pool;
    }

    sealed class Undo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }
}
