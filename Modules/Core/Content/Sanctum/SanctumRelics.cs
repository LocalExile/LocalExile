using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Sanctum Relic generation (3.29 Relic bases, rolled by the game's item rolls),
/// Unique Relic &amp; Lycia unique creation (including <c>The Original Scripture</c> and <c>Original Sin</c>),
/// and parsing equipped Relics into <see cref="SanctumRun.RelicBonuses"/>.
/// </summary>
public static class SanctumRelics
{
    public const byte RelicAltarInventoryId = 76;   // Relics1 (Inventories.dat row 76)
    public const byte RelicLockerInventoryId = 77;  // RelicStorage1 (Inventories.dat row 77)
    public const byte SpecialRelicInventoryId = 78; // SanctumSpecialRelic1 (Inventories.dat row 78)
    public const byte CurrentRunInventoryId = 82;   // CurrentSanctumRun1 (Inventories.dat row 82)

    /// <summary>Rolls a Magic Sanctum Relic: a Relic base the area level can drop, made magic by the game's own item rolls
    /// (1-2 affixes from the base's mod domain by spawn weight, tags and families).</summary>
    public static Item? RollRelic(Player player, int areaLevel, Random rng)
    {
        int ilvl = Math.Clamp(areaLevel, 68, 86);
        var items = ItemsFor(player);
        var eligibleBases = SanctumTables.RelicBaseIds
            .Select(items.Find)
            .Where(bt => bt is { Supported: true } && bt.DropLevel <= ilvl)
            .ToArray();
        if (eligibleBases.Length == 0) return null;
        var normal = ItemCatalog.Create(eligibleBases[rng.Next(eligibleBases.Length)]!) with { ItemLevel = (byte)ilvl };
        // All seven relic bases are Unmodifiable. Roll the drop before the player receives it.
        return RollsFor(player).Roll(normal, ItemRarity.Magic, rng) with { Identified = true };
    }

    /// <summary>Creates a named Unique item from <c>world.db</c> (<see cref="UniqueCatalog"/>), e.g. <c>The Original Scripture</c> or <c>Original Sin</c>.</summary>
    public static Item? CreateNamedUnique(string uniqueName, Random rng)
    {
        var def = Uniques.All.FirstOrDefault(u => u.Name.Equals(uniqueName, StringComparison.OrdinalIgnoreCase));
        if (def is null) return null;
        return Uniques.Create(def, rng);
    }

    /// <summary>Rolls a Unique Relic from Lycia, Herald of the Scourge's pool (eligible for <paramref name="areaLevel"/>).</summary>
    public static Item? RollLyciaUniqueRelic(int areaLevel, Random rng)
    {
        var pool = SanctumTables.LyciaUniqueRelicPool
            .Where(e => areaLevel >= e.MinAreaLevel)
            .ToArray();
        if (pool.Length == 0) return null;

        int total = pool.Sum(e => e.Weight);
        int pick = rng.Next(total);
        foreach (var entry in pool)
        {
            if ((pick -= entry.Weight) < 0)
                return CreateNamedUnique(entry.Name, rng);
        }
        return CreateNamedUnique(pool[0].Name, rng);
    }

    sealed record UniqueRelicStatCache(UniqueCatalog Uniques, long UniquesRevision, ModCatalog Mods, long ModsRevision,
        Dictionary<string, Dictionary<uint, int>> ByRelic);
    static UniqueRelicStatCache? _uniqueRelicStatCache;

    /// <summary>The mod Ids of the run's Unique Relic (its catalog definition), empty without one.</summary>
    public static string[] ActiveRelicMods(SanctumRun run) =>
        run.ActiveUniqueRelic is { } name && Uniques is not null
            && Uniques.All.FirstOrDefault(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } def
            ? def.Mods : [];

    /// <summary>Sums a stat value across the catalog mods of the named Sanctum Unique Relic (0 when absent).</summary>
    public static int UniqueRelicStat(string? uniqueRelicName, uint stat)
    {
        if (string.IsNullOrWhiteSpace(uniqueRelicName)) return 0;
        var uniques = Uniques;
        var mods = Items?.Mods;
        if (uniques is null || mods is null) return 0;
        long uniquesRev = uniques.Revision;
        long modsRev = mods.Revision;
        var cache = Volatile.Read(ref _uniqueRelicStatCache);
        if (cache is null || !ReferenceEquals(cache.Uniques, uniques) || cache.UniquesRevision != uniquesRev
            || !ReferenceEquals(cache.Mods, mods) || cache.ModsRevision != modsRev)
        {
            var built = new Dictionary<string, Dictionary<uint, int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var def in uniques.All)
            {
                if (def.Mods.Length == 0) continue;
                var stats = new Dictionary<uint, int>();
                foreach (string modId in def.Mods)
                {
                    if (mods.ById(modId) is not { } mod) continue;
                    foreach (var s in mod.Stats)
                        stats[s.Id] = stats.GetValueOrDefault(s.Id) + s.Min;
                }
                if (stats.Count > 0) built.TryAdd(def.Name, stats);
            }
            cache = new UniqueRelicStatCache(uniques, uniquesRev, mods, modsRev, built);
            Volatile.Write(ref _uniqueRelicStatCache, cache);
        }
        return cache.ByRelic.TryGetValue(uniqueRelicName, out var byStat) ? byStat.GetValueOrDefault(stat) : 0;
    }

    /// <summary>
    /// Scans the player's Relic Altar (its relic and special relic slots; never the backpack) for Sanctum Relics and Unique Relics,
    /// aggregating their rolled modifiers into <see cref="SanctumRun.RelicBonuses"/> and detecting any active Unique Relic.
    /// </summary>
    public static (SanctumRun.RelicBonuses Bonuses, string? UniqueRelicName, InventoryItem? UniqueRelicItem) CollectRelics(Player player)
    {
        var bonuses = new SanctumRun.RelicBonuses();
        string? uniqueName = null;
        InventoryItem? uniqueEntry = null;

        // Only relics placed in the altar count (retail): a carried relic is neither used nor consumed.
        var inv = ItemsOf(player);
        var relicEntries = new List<InventoryItem>();
        foreach (byte invId in new[] { RelicAltarInventoryId, SpecialRelicInventoryId })
        {
            foreach (var entry in inv.Items(invId))
            {
                var bt = Items.ByHash(entry.Item.TypeHash);
                if (bt is null || !bt.Id.StartsWith("Metadata/Items/Relics/SanctumRelic", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (entry.Item.Rarity == ItemRarity.Unique)
                {
                    if (uniqueName is null)
                    {
                        uniqueName = ResolveUniqueName(entry.Item);
                        uniqueEntry = entry;
                    }
                    continue;
                }

                // Cap active regular relics at 10 (standard 5x4 altar capacity).
                if (relicEntries.Count < 10)
                    relicEntries.Add(entry);
            }
        }

        bonuses.EquippedRelicCount = relicEntries.Count;
        foreach (var entry in relicEntries)
            ApplyRelicMods(entry.Item, bonuses);

        return (bonuses, uniqueName, uniqueEntry);
    }

    static string? ResolveUniqueName(Item item)
    {
        if (!string.IsNullOrWhiteSpace(item.CustomName)) return item.CustomName;
        var modIds = item.Mods
            .Select(m => Items.Mods.ByHash(m.Hash)?.Id)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (modIds.Contains("SanctumUniqueRelicOriginalSin")) return SanctumTables.OriginalScriptureName;
        var def = Uniques.All.FirstOrDefault(d => Items.Find(d.BaseTypeId) is { } bt && bt.Hash == item.TypeHash
            && d.Mods.Length > 0 && d.Mods.Any(modIds.Contains));
        return def?.Name;
    }

    static void ApplyRelicMods(Item relic, SanctumRun.RelicBonuses b)
    {
        foreach (var mod in relic.Mods)
        {
            if (Items.Mods.ByHash(mod.Hash) is not { } def) continue;
            string id = def.Id;
            int v0 = mod.Values.Count > 0 ? mod.Values[0] : 0;

            if (def.Stats.Count == 0) continue;
            switch (def.Stats[0].Id)
            {
                case Stat.SanctumStartingMaxResolvePlus: b.MaxResolve += v0; continue;
                case Stat.SanctumStartingMaxResolvePlusPct: b.StartingMaxResolvePct += v0; continue;
                case Stat.SanctumStartingShield: b.StartingInspiration += v0; continue;
                case Stat.SanctumGainMaxResolveOnBossKill: b.MaxResolveOnBossKill += v0; continue;
                case Stat.SanctumGainMaxResolveOnFountainUse: b.MaxResolveOnFountainUse += v0; continue;
                case Stat.MapSanctumAvoidResolveDamageFromProjectileHitsPlusPct: b.ProjectileResolveAvoidancePct += v0; continue;
            }

            if (id.Contains("StartingGold", StringComparison.OrdinalIgnoreCase) || id.Contains("AureusAtStart", StringComparison.OrdinalIgnoreCase))
                b.StartingAureus += Math.Max(0, v0);
            else if (id.Contains("ResolveOnBoss", StringComparison.OrdinalIgnoreCase) || id.Contains("BossKillResolve", StringComparison.OrdinalIgnoreCase))
                b.ResolveOnBossKill += Math.Max(0, v0);
            else if (id.Contains("InspirationOnAffliction", StringComparison.OrdinalIgnoreCase) || id.Contains("InspirationWhenGainingAffliction", StringComparison.OrdinalIgnoreCase))
                b.InspirationOnAffliction += Math.Max(0, v0);
            else if (id.Contains("Reveal", StringComparison.OrdinalIgnoreCase))
                b.AdditionalRoomsRevealed += Math.Max(1, v0);
            else if (id.Contains("MerchantChoice", StringComparison.OrdinalIgnoreCase) || id.Contains("AdditionalMerchant", StringComparison.OrdinalIgnoreCase))
                b.AdditionalMerchantChoices += Math.Max(1, v0);
            else if (id.Contains("MerchantPrice", StringComparison.OrdinalIgnoreCase) || id.Contains("ReducedMerchant", StringComparison.OrdinalIgnoreCase))
                b.ReducedMerchantPricesPct += Math.Abs(v0);
            else if (id.Contains("Gold", StringComparison.OrdinalIgnoreCase) || id.Contains("Aureus", StringComparison.OrdinalIgnoreCase))
                b.IncreasedAureusPct += Math.Max(0, v0);
            else if (id.Contains("Duplicate", StringComparison.OrdinalIgnoreCase))
                b.DuplicateDeferredRewardChancePct += Math.Max(0, v0);
            else if (id.Contains("RelicQuantity", StringComparison.OrdinalIgnoreCase) || id.Contains("RelicsDropped", StringComparison.OrdinalIgnoreCase))
                b.IncreasedRelicQuantityPct += Math.Max(0, v0);
            else if (id.Contains("ResolveMitigation", StringComparison.OrdinalIgnoreCase) || id.Contains("ResolveDamage", StringComparison.OrdinalIgnoreCase))
                b.ResolveMitigationBonusPct += Math.Abs(v0);
        }
    }
}
