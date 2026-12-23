using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Incursion;

/// <summary>IncursionChests selects the variant. Its Chests row supplies the implicit Mods.
/// The client names the special contents but doesn't supply a base stack size or loot pool.</summary>
static class TempleLoot
{
    static readonly Dictionary<string, int[]> Implicits = new(StringComparer.Ordinal);

    public static void Load()
    {
        Implicits.Clear();
        foreach (var row in ClientTables.TableOrEmpty("Chests"))
            if (row.TextOrNull("Id") is { } id && id.StartsWith("Metadata/Chests/IncursionChest", StringComparison.Ordinal))
                Implicits[id] = [.. row.Ints("ModsKeys")];
    }

    static Dictionary<uint, int> StatsOf(ItemCatalog catalog, string type, Random rng)
    {
        var stats = new Dictionary<uint, int>();
        foreach (int row in Implicits.GetValueOrDefault(type) ?? [])
        {
            if (catalog.Mods.Row(row) is not { } mod) continue;
            for (int i = 0; i < mod.Stats.Count; i++)
            {
                var (min, max) = mod.RangeAt(i);
                stats[mod.Stats[i].Id] = stats.GetValueOrDefault(mod.Stats[i].Id) + rng.Next(min, max + 1);
            }
        }
        return stats;
    }

    /// <summary>A temple chest's or cursed treasure's drops, after <see cref="GameEvents.ChestDrops"/> (kind "chest", the
    /// chest's type id) has seen them, as other containers' drops are.</summary>
    public static List<ItemDrops.Drop> Roll(Player player, string type, string kind, int level, (int X, int Y) at)
    {
        var drops = RollItems(player, type, kind, level, at).ToList();
        GameEvents.RunChestDrops(player, "chest", type, drops);
        return drops;
    }

    static IEnumerable<ItemDrops.Drop> RollItems(Player player, string type, string kind, int level, (int X, int Y) at)
    {
        var rng = AreaRng(player);
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var rolls = RollsFor(player);
        var stats = StatsOf(catalog, type, rng);
        int S(uint key) => stats.GetValueOrDefault(key);
        var (iiq, iir) = AreaQuantityRarityPct(player, MapModsOf(player), player.Instance);
        var scale = ContainerLoot.Of(player, LootModifiers.Neutral with { AreaIiqPct = iiq, AreaIirPct = iir },
            partyExempt: S(Stat.MapDisableChestDropScaling) != 0, at: at);
        int rarity = scale.IncreasedRarity(S(Stat.ChestItemRarityPlusPct) + S(Stat.ChestHiddenItemRarityPlusPct));
        string variant = Path.GetFileName(type);
        bool Has(string token) => variant.Contains(token, StringComparison.Ordinal);
        ItemDrops.Drop? Base(string id) => catalog.Find(id) is { Supported: true } b ? new(ItemCatalog.Create(b), b) : null;

        if (kind == "Chests")
            kind = variant switch
            {
                "IncursionChestMapRoom" => "Maps",
                "IncursionChestTrinketsRoom" => "Trinkets",
                "IncursionChestGemsRoom" => "Gems",
                "IncursionChestArmourRoom" => "Armour",
                "IncursionChestWeaponRoom" => "Weapon",
                "IncursionChestCurrencyRoom" => "Currency",
                _ => kind
            };

        // [ESTIMATE] One roll for a themed cache, more for higher currency and gem tiers.
        // Cursed treasure's +350% hidden quantity (Mods 8809) scales a single container roll.
        int basis = kind == "Explosives" ? 4 : kind is "Currency" or "Gems" && Has("Tier3") ? 3
            : kind is "Currency" or "Gems" && Has("Tier2") ? 2 : 1;
        double scaled = basis * scale.Quantity(S(Stat.ChestItemQuantityPlusPct) + S(Stat.ChestHiddenItemQuantityPlusPct))
            * league.Rules.ItemDropMultiplier;
        int count = Math.Clamp((int)Math.Floor(scaled + rng.NextDouble()), 1, 2000);
        int extraNormal = S(Stat.ChestDropAdditionalNormalItemsUpTo);
        if (kind == "Gems") count += extraNormal;
        bool generic = kind is "Explosives" or "Cursed" || kind == "Chests"
            && (Has("Major") || Has("Minor") || Has("Generic"));
        if (generic)
        {
            foreach (var item in drops.Container(level, count, rarity, rng)) yield return item;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                ItemDrops.Drop? chosen = kind switch
                {
                    "Maps" => Map(catalog, rolls, drops, level, rarity, variant, rng),
                    "Gems" when Has("Gemcutters") => Base(CurrencyEffects.GemcuttersPrism),
                    "Gems" => drops.GemDrop(level, rng),
                    "Armour" or "Weapon" or "Trinkets" => Equipment(catalog, rolls, drops, level, rarity, kind, i == 0 ? variant : "", rng),
                    "Currency" when Has("Sockets") => Base(rng.Next(3) switch
                    {
                        0 => CurrencyEffects.JewellersOrb, 1 => CurrencyEffects.ChromaticOrb, _ => CurrencyEffects.OrbOfFusing,
                    }),
                    "Currency" when Has("Vaal") => Base(CurrencyEffects.VaalOrb),
                    "Currency" when Has("Maps") => drops.Scarab(rng, level, null, null,
                        DropContext.Container(player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode)),
                    "Currency" => drops.CurrencyDrop(level, rng),
                    "Chests" when Has("AtziriFragments") => Base($"Metadata/Items/MapFragments/CurrencyVaalFragment1_{rng.Next(1, 5)}"),
                    "Chests" when Has("OfferingToTheGoddess") => Base("Metadata/Items/MapFragments/CurrencyOfferingToTheGoddess"),
                    "Chests" when Has("Essences") && MapEssenceCatalog.Pool(level) is { Count: > 0 } pool =>
                        Base(pool[rng.Next(pool.Count)].Item),
                    _ => null
                };
                if (chosen is null) continue;
                var item = chosen.Item;
                if (catalog.Gem(chosen.Type) is { } gem)
                {
                    if (S(Stat.ChestDroppedItemsHaveQualityPct) > 0)
                        item = item with { Quality = (byte)Math.Clamp(S(Stat.ChestDroppedItemsHaveQualityPct), 0, 20) };
                    if (S(Stat.ChestGemsDropWithExperience) != 0 && gem.MaxLevel > 1)
                        item = item with { GemExperience = gem.ExperienceFor(rng.Next(2, Math.Min(20, gem.MaxLevel) + 1)) };
                }
                if (S(Stat.DroppedItemsAreCorrupted) != 0) item = item with { Corrupted = true };
                yield return chosen with { Item = item };
            }
        }
        for (int i = 0; i < S(Stat.ChestDropAdditionalUnqiueItems); i++)
            if (drops.UniqueDrop(level, rng) is { } unique) yield return unique;
        for (int i = 0; i < S(Stat.ChestDropAdditionalRareItemsUpTo); i++)
            if (Equipment(catalog, rolls, drops, level, rarity, kind, "", rng, ItemRarity.Rare) is { } rare) yield return rare;
        for (int i = 0; kind != "Gems" && i < extraNormal; i++)
            if (Equipment(catalog, rolls, drops, level, rarity, kind, "", rng, ItemRarity.Normal) is { } normal) yield return normal;
    }

    static ItemDrops.Drop? Map(ItemCatalog catalog, ItemRolls rolls, ItemDrops drops, int level, int rarity, string variant, Random rng)
    {
        int tier = Math.Clamp(level - 67, 1, 16);
        if (variant.EndsWith("Tier2", StringComparison.Ordinal)) tier = Math.Min(16, tier + 1);
        if (variant.EndsWith("Tier3", StringComparison.Ordinal)) tier = Math.Min(16, tier + 2);
        var map = drops.MapAtTier(tier, level, MonsterRarity.Normal, rng, rarity, false);
        if (map is null) return null;
        if (variant == "IncursionChestMapsCorrupted")
            return map with { Item = map.Item with { Corrupted = true } };
        if (variant == "IncursionChestMapsVaalInhabitants" && catalog.Mods.ById("MapMonsterPacksVaalMapWorlds") is { } inhabitants)
            return map with { Item = rolls.Roll(map.Item, ItemRarity.Rare, rng, guaranteed: inhabitants) };
        return map;
    }

    static ItemDrops.Drop? Equipment(ItemCatalog catalog, ItemRolls rolls, ItemDrops drops, int level, int rarity,
        string kind, string variant, Random rng, ItemRarity? force = null)
    {
        bool Has(string value) => variant.Contains(value, StringComparison.Ordinal);
        if (Has("IncursionRare")) return IncursionRares.Cache(catalog, rolls, kind, level, rng);
        int links = Has("6Linked") ? 6 : Has("5Linked") ? 5 : 0;
        int itemLevel = Has("i86") ? 86 : level;
        bool veiled = Has("Veiled"), fractured = Has("Fractured");
        var influence = Has("Influence") ? (ItemInfluence)(1 << rng.Next(6)) : ItemInfluence.None;
        bool Eligible(ItemCatalog.BaseType t)
        {
            if (t.DropLevel > level || !ItemDrops.Droppable(t)) return false;
            if (Has("JewelsOnly")) return t.Class == "Jewel";
            if (!ItemDrops.EquipmentClasses.Contains(t.Class) || veiled && !t.CanHaveVeiledMods || fractured && !t.CanBeFractured) return false;
            bool matches = kind switch
            {
                "Trinkets" => t.Class is "Ring" or "Belt" or "Amulet",
                "Armour" => t.Class == "Body Armour" || links == 0 && t.Class is "Boots" or "Gloves" or "Helmet" or "Shield",
                "Weapon" => t.Components.Contains("Weapon"),
                _ => true,
            };
            return matches && (links == 0 || t.Components.Contains("Sockets") && SystemSettings.Default.SocketMax(t.Class) >= links && !t.HasOneSocket)
                && (influence == ItemInfluence.None || rolls.TagsWith(t, influence).Count > t.Tags.Count);
        }
        var pool = catalog.All.Where(Eligible).ToArray();
        if (pool.Length == 0) return null;
        var type = ItemDrops.PickLevelWeighted(pool, level, rng);
        if (force is null && links == 0 && !fractured && !veiled && influence == ItemInfluence.None && !Has("Quality") && !Has("i86"))
            return drops.RollBase(type, level, MonsterRarity.Normal, rng, rarity);
        var (sockets, groups) = catalog.DropSockets(type, itemLevel, rng);
        if (links > 0)
        {
            sockets = [.. Enumerable.Range(0, links).Select(_ => new ItemSocket(SocketColours.Roll(catalog.Requirements(type), itemLevel, 0, rng)))];
            groups = [(byte)links];
        }
        var item = ItemCatalog.Create(type, sockets, groups, random: rng) with
        {
            ItemLevel = (byte)itemLevel, Quality = (byte)(Has("20Quality") ? 20 : 0), Influences = influence,
        };
        if (veiled)
        {
            bool both = Has("DoubleVeiled");
            var veil = catalog.Mods.ById(both || rng.Next(2) == 0 ? "VeiledPrefix" : "VeiledSuffix");
            item = rolls.Roll(item, ItemRarity.Rare, rng, shape: both ? (4, 2) : null, guaranteed: veil);
            if (both && catalog.Mods.ById("VeiledSuffix") is { } suffix) item = rolls.AddExplicit(item, suffix, rng);
        }
        else if (force != ItemRarity.Normal) item = rolls.Roll(item, ItemRarity.Rare, rng);
        if (fractured) item = ItemRolls.FractureDropped(item, type, rng) ?? item;
        if (influence != ItemInfluence.None) item = InfluencedItems.WithInfluencedAffix(rolls, type, item, rng);
        return new(item with { Identified = item.Rarity == ItemRarity.Normal }, type);
    }
}
