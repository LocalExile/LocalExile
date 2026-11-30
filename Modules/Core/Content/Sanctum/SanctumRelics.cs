using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Sanctum Relic generation (3.29 Relic drop pool with rolled Domain 7 modifiers),
/// Unique Relic &amp; Lycia unique creation (including <c>The Original Scripture</c> and <c>Original Sin</c>),
/// and parsing equipped Relics into <see cref="SanctumRun.RelicBonuses"/>.
/// </summary>
public static class SanctumRelics
{
    public const byte RelicAltarInventoryId = 76;   // Relics1 (Inventories.dat row 76)
    public const byte RelicLockerInventoryId = 77;  // RelicStorage1 (Inventories.dat row 77)
    public const byte SpecialRelicInventoryId = 78; // SanctumSpecialRelic1 (Inventories.dat row 78)
    public const byte CurrentRunInventoryId = 82;   // CurrentSanctumRun1 (Inventories.dat row 82)

    /// <summary>Rolls a Magic Sanctum Relic from the 3.29 Relic base pool with 1–2 rolled Domain 7 modifiers.</summary>
    public static Item? RollRelic(int areaLevel, Random rng)
    {
        int ilvl = Math.Clamp(areaLevel, 68, 86);
        var eligibleBases = SanctumTables.RelicBaseIds
            .Select(id => Items.Find(id))
            .Where(bt => bt is { Supported: true } && bt.DropLevel <= ilvl)
            .ToArray();
        if (eligibleBases.Length == 0) return null;

        var baseType = eligibleBases[rng.Next(eligibleBases.Length)]!;
        var item = ItemCatalog.Create(baseType) with
        {
            ItemLevel = (byte)ilvl,
            Rarity = ItemRarity.Magic,
            Identified = true,
        };

        // Roll 1 prefix and/or 1 suffix from ModDomain 7 (Sanctum Relics).
        var domainMods = Items.Mods.All
            .Where(m => m.Domain == baseType.ModDomain && m.Level <= ilvl
                && m.GenerationType is 1 or 2)
            .ToArray();

        var prefixes = domainMods.Where(m => m.GenerationType == 1).ToArray();
        var suffixes = domainMods.Where(m => m.GenerationType == 2).ToArray();

        var rolled = new List<ItemMod>(2);
        bool rollPrefix = prefixes.Length > 0 && (suffixes.Length == 0 || rng.Next(100) < 85);
        bool rollSuffix = suffixes.Length > 0 && (!rollPrefix || rng.Next(100) < 75);

        if (rollPrefix)
        {
            var p = prefixes[rng.Next(prefixes.Length)];
            rolled.Add(RollModValues(p, rng));
        }
        if (rollSuffix)
        {
            var s = suffixes[rng.Next(suffixes.Length)];
            rolled.Add(RollModValues(s, rng));
        }

        if (rolled.Count > 0)
            item = item with { Mods = [.. item.Mods, .. rolled] };

        return item;
    }

    static ItemMod RollModValues(ModCatalog.Mod mod, Random rng)
    {
        var values = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            var (min, max) = (mod.Stats[i].Min, mod.Stats[i].Max);
            values[i] = min >= max ? min : rng.Next(min, max + 1);
        }
        return new ItemMod(ModSection.Explicit, mod.Hash, values);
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

    /// <summary>Rolls a Lycia boss unique equipment item (Eternal Damnation, Sandstorm Visage, or The Balance of Terror).</summary>
    public static Item? RollLyciaUniqueEquipment(Random rng)
    {
        int total = SanctumTables.LyciaUniqueEquipmentPool.Sum(e => e.Weight);
        int pick = rng.Next(total);
        foreach (var entry in SanctumTables.LyciaUniqueEquipmentPool)
        {
            if ((pick -= entry.Weight) < 0)
                return CreateNamedUnique(entry.Name, rng);
        }
        return null;
    }

    /// <summary>Creates a Forbidden Tome (area level 68..83) for starting a Sanctum run.</summary>
    public static Item? CreateForbiddenTome(int areaLevel)
    {
        var bt = Items.Find(SanctumTables.ForbiddenTomeBaseId);
        if (bt is not { Supported: true }) return null;
        return ItemCatalog.Create(bt) with { ItemLevel = (byte)Math.Clamp(areaLevel, 68, 83) };
    }

    /// <summary>
    /// Scans the player's Relic Altar (inventory 52) and main inventory for Sanctum Relics and Unique Relics,
    /// aggregating their rolled modifiers into <see cref="SanctumRun.RelicBonuses"/> and detecting any active Unique Relic.
    /// </summary>
    public static (SanctumRun.RelicBonuses Bonuses, string? UniqueRelicName, InventoryItem? UniqueRelicItem) CollectRelics(Player player)
    {
        var bonuses = new SanctumRun.RelicBonuses();
        string? uniqueName = null;
        InventoryItem? uniqueEntry = null;

        // Check Relic Altar (52) first; if empty, also inspect main inventory for carried relics so players can use them seamlessly.
        var inv = ItemsOf(player);
        var relicEntries = new List<InventoryItem>();
        foreach (byte invId in new[] { RelicAltarInventoryId, SpecialRelicInventoryId, PlayerInventories.MainInventory })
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

            if (id.Contains("MaximumResolve", StringComparison.OrdinalIgnoreCase))
                b.MaxResolve += Math.Max(0, v0);
            else if (id.Contains("StartingInspiration", StringComparison.OrdinalIgnoreCase) || id.Contains("GainInspirationAtStart", StringComparison.OrdinalIgnoreCase))
                b.StartingInspiration += Math.Max(0, v0);
            else if (id.Contains("StartingGold", StringComparison.OrdinalIgnoreCase) || id.Contains("AureusAtStart", StringComparison.OrdinalIgnoreCase))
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
