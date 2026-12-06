using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Legion;

/// <summary>
/// What a fighter of the army drops (GameEvents.Drops) and what a broken-out War Chest drops on open: its reward
/// types' items, and Timeless Splinters. Only the monsters that woke at the release (the per-area fighters table in
/// LegionStasis) are looked at: a frozen member cannot die, and a general that flees drops nothing.
/// </summary>
static class LegionRewards
{
    // Legion drop numbers live in world.db loot_constants (keys legion.*); the literals are the logged fallbacks.
    static readonly LootConstant _DomainJewelMaxRolls = new("legion.domain.jewel.max_rolls", 4);
    static int DomainJewelMaxRolls => (int)_DomainJewelMaxRolls.Value;
    static readonly LootConstant _DomainKillsPerJewelRoll = new("legion.domain.jewel.kills_per_roll", 2);
    static int DomainKillsPerJewelRoll => (int)_DomainKillsPerJewelRoll.Value;
    static readonly LootConstant _DomainJewelBasePct = new("legion.domain.jewel.base_chance_pct", 25);
    static int DomainJewelBasePct => (int)_DomainJewelBasePct.Value;
    static readonly LootConstant _DomainJewelPerKillPct = new("legion.domain.jewel.per_kill_pct", 5);
    static int DomainJewelPerKillPct => (int)_DomainJewelPerKillPct.Value;
    static readonly LootConstant _DomainJewelKillCapPct = new("legion.domain.jewel.kill_cap_pct", 25);
    static int DomainJewelKillCapPct => (int)_DomainJewelKillCapPct.Value;
    static readonly LootConstant _DomainJewelMaxPct = new("legion.domain.jewel.max_chance_pct", 85);
    static int DomainJewelMaxPct => (int)_DomainJewelMaxPct.Value;
    static readonly LootConstant _DomainCrystalBasePct = new("legion.domain.crystal_chance_pct", 20);
    static int DomainCrystalBasePct => (int)_DomainCrystalBasePct.Value;
    static readonly LootConstant _DomainRewardRowsBase = new("legion.domain.reward_rows_max", 36);
    static int DomainRewardRowsBase => (int)_DomainRewardRowsBase.Value;
    static readonly LootConstant _DomainGenericBase = new("legion.domain.generic_per_sqrt_kill", 1.2);
    static double DomainGenericBase => _DomainGenericBase.Value;
    static readonly LootConstant _DomainGenericMax = new("legion.domain.generic_max", 40);
    static int DomainGenericMax => (int)_DomainGenericMax.Value;
    static readonly LootConstant _DomainRarityBase = new("legion.domain.generic_rarity_pct", 150);
    static int DomainRarityBase => (int)_DomainRarityBase.Value;
    static readonly LootConstant _DomainMaxDrops = new("legion.domain.max_drops", 140);
    static int DomainMaxDrops => (int)_DomainMaxDrops.Value;
    static readonly LootConstant _ItemsPerReward = new("legion.sergeant.items_per_reward", 2);
    static int ItemsPerReward => (int)_ItemsPerReward.Value;
    static readonly LootConstant _SergeantSplinterChance = new("legion.sergeant.splinter_chance_pct", 50);
    static int SergeantSplinterChance => (int)_SergeantSplinterChance.Value;
    static readonly LootConstant _SergeantSplinterMin = new("legion.sergeant.splinter_min", 3);
    static int SergeantSplinterMin => (int)_SergeantSplinterMin.Value;
    static readonly LootConstant _SergeantSplinterMax = new("legion.sergeant.splinter_max", 8);
    static int SergeantSplinterMax => (int)_SergeantSplinterMax.Value;
    static readonly LootConstant _GeneralSplinterMin = new("legion.general.splinter_min", 15);
    static int GeneralSplinterMin => (int)_GeneralSplinterMin.Value;
    static readonly LootConstant _GeneralSplinterMax = new("legion.general.splinter_max", 30);
    static int GeneralSplinterMax => (int)_GeneralSplinterMax.Value;
    static readonly LootConstant _GeneralCrystalChance = new("legion.general.crystal_chance_pct", 15);
    static int GeneralCrystalChance => (int)_GeneralCrystalChance.Value;
    static readonly LootConstant _GeneralJewelPermille = new("legion.general.jewel_chance_permille", 0);
    static int GeneralJewelPermille => (int)_GeneralJewelPermille.Value;
    static readonly LootConstant _CrystalMinLevel = new("legion.general.crystal_min_level", 68);
    static int CrystalMinLevel => (int)_CrystalMinLevel.Value;
    static readonly LootConstant _StackMin = new("legion.reward.stack_min", 1);
    static int StackMin => (int)_StackMin.Value;
    static readonly LootConstant _StackMax = new("legion.reward.stack_max", 3);
    static int StackMax => (int)_StackMax.Value;
    static readonly LootConstant _MapChanceFactor = new("legion.reward.map_chance_factor", 1000);
    static int MapChanceFactor => (int)_MapChanceFactor.Value;
    static readonly LootConstant _EquipmentRewardRarity = new("legion.reward.equipment_rarity_pct", 400);
    static int EquipmentRewardRarity => (int)_EquipmentRewardRarity.Value;
    static readonly LootConstant _ChestItemsPerReward = new("legion.chest.items_per_reward", 3);
    static int ChestItemsPerReward => (int)_ChestItemsPerReward.Value;
    static readonly LootConstant _HoardItemsPerReward = new("legion.hoard.items_per_reward", 4);
    static int HoardItemsPerReward => (int)_HoardItemsPerReward.Value;
    static readonly LootConstant _ChestSplinterChance = new("legion.chest.splinter_chance_pct", 60);
    static int ChestSplinterChance => (int)_ChestSplinterChance.Value;
    static readonly LootConstant _ChestSplinterMin = new("legion.chest.splinter_min", 4);
    static int ChestSplinterMin => (int)_ChestSplinterMin.Value;
    static readonly LootConstant _ChestSplinterMax = new("legion.chest.splinter_max", 10);
    static int ChestSplinterMax => (int)_ChestSplinterMax.Value;
    static readonly LootConstant _HoardSplinterChance = new("legion.hoard.splinter_chance_pct", 100);
    static int HoardSplinterChance => (int)_HoardSplinterChance.Value;
    static readonly LootConstant _HoardSplinterMin = new("legion.hoard.splinter_min", 10);
    static int HoardSplinterMin => (int)_HoardSplinterMin.Value;
    static readonly LootConstant _HoardSplinterMax = new("legion.hoard.splinter_max", 20);
    static int HoardSplinterMax => (int)_HoardSplinterMax.Value;

    /// <summary>The faction's splinter, Timeless Emblem, Enshrouding Crystal (BaseItemTypes ids) and Timeless Jewel (unique name), by LegionFactions Id. Afarud uses Maraketh's.</summary>
    static readonly Dictionary<string, (string Splinter, string Emblem, string Crystal, string Jewel)> Factions = new()
    {
        ["Karui"] = ("Metadata/Items/Currency/CurrencyLegionKaruiShard", "Metadata/Items/MapFragments/CurrencyLegionFragmentKarui", "Metadata/Items/Currency/LegionCocoonGloves", "Lethal Pride"),
        ["Maraketh"] = ("Metadata/Items/Currency/CurrencyLegionMarakethShard", "Metadata/Items/MapFragments/CurrencyLegionFragmentMaraketh", "Metadata/Items/Currency/LegionCocoonBodyArmour", "Brutal Restraint"),
        ["EternalEmpire"] = ("Metadata/Items/Currency/CurrencyLegionEternalEmpireShard", "Metadata/Items/MapFragments/CurrencyLegionFragmentEternal", "Metadata/Items/Currency/LegionCocoonBoots", "Elegant Hubris"),
        ["Templar"] = ("Metadata/Items/Currency/CurrencyLegionTemplarShard", "Metadata/Items/MapFragments/CurrencyLegionFragmentTemplar", "Metadata/Items/Currency/LegionCocoonShield", "Militant Faith"),
        ["Vaal"] = ("Metadata/Items/Currency/CurrencyLegionVaalShard", "Metadata/Items/MapFragments/CurrencyLegionFragmentVaal", "Metadata/Items/Currency/LegionCocoonHelmet", "Glorious Vanity"),
    };

    const string StackedDeck = "Metadata/Items/DivinationCards/DivinationCardDeck";
    const string GemcuttersPrism = "Metadata/Items/Currency/CurrencyGemQuality";
    const string MirrorShard = "/CurrencyDuplicateShard";

    /// <summary>THE MAPPING TABLE: LegionRewardTypeVisuals row -> what it drops. Rows 11 and 17 are never rolled (LegionArmy).</summary>
    static readonly Dictionary<int, string> Kinds = new()
    {
        [0] = "currency", [1] = "unique", [2] = "gems", [3] = "maps", [4] = "jewellery", [5] = "armour", [6] = "weapons", [7] = "abyss",
        [8] = "harbinger", [9] = "breach", [10] = "essences", [12] = "fragments", [13] = "scarabs", [14] = "fossils", [15] = "divination", [16] = "generic",
    };

    /// <summary>Real Harbinger reward items (shards common, full orbs rarer, Mirror Shard rarest). Beachhead boss-only
    /// unique upgrade scrolls (<c>CurrencyHarbingerBlessing*</c>) are excluded.</summary>
    static readonly (string Id, LootConstant Weight, bool Stackable)[] HarbingerItems =
    [
        ("/CurrencyRerollRareShard", new LootConstant("legion.harbinger.weight.rerollrareshard", 40), true),
        ("/CurrencyUpgradeMagicToRareShard", new LootConstant("legion.harbinger.weight.upgrademagictorareshard", 35), true),
        ("/CurrencyUpgradeToRareAndSetSocketsShard", new LootConstant("legion.harbinger.weight.upgradetorareandsetsocketsshard", 35), true),
        ("/CurrencyUpgradeMapTierShard", new LootConstant("legion.harbinger.weight.upgrademaptiershard", 18), true),
        ("/CurrencyRemoveModShard", new LootConstant("legion.harbinger.weight.removemodshard", 12), true),
        ("/CurrencyRerollUniqueShard", new LootConstant("legion.harbinger.weight.rerolluniqueshard", 10), true),
        ("/CurrencyAddModToRareShard", new LootConstant("legion.harbinger.weight.addmodtorareshard", 8), true),
        ("/CurrencyFractureRareShard", new LootConstant("legion.harbinger.weight.fracturerareshard", 3), true),
        ("/CurrencyDuplicateShard", new LootConstant("legion.harbinger.weight.duplicateshard", 1), false),
        ("/CurrencyUpgradeToRareAndSetSockets", new LootConstant("legion.harbinger.weight.upgradetorareandsetsockets", 10), false),
        ("/CurrencyUpgradeMapTier", new LootConstant("legion.harbinger.weight.upgrademaptier", 4), false),
        ("/CurrencyRemoveMod", new LootConstant("legion.harbinger.weight.removemod", 3), false),
        ("/CurrencyRerollUnique", new LootConstant("legion.harbinger.weight.rerollunique", 3), false),
    ];

    /// <summary>Explicit allowlist of Legion Fragment reward drops (suffix of BaseItemTypes Id, weight, min area level).
    /// Excludes [DNT - UNUSED] items, Quest items, *Complete sets, removed Prophecy/Crucible items, Unrelenting emblems,
    /// Uber boss keys, and non-fragment league entries that share ItemClass MapFragment.</summary>
    static readonly (string Id, LootConstant Weight, int MinLevel, bool Stackable)[] FragmentItems =
    [
        ("/CurrencyVaalFragment1_2", new LootConstant("legion.fragment.weight.vaalfragment1_2", 40), 36, false),          // Sacrifice at Dawn
        ("/CurrencyVaalFragment1_3", new LootConstant("legion.fragment.weight.vaalfragment1_3", 40), 36, false),          // Sacrifice at Noon
        ("/CurrencyVaalFragment1_4", new LootConstant("legion.fragment.weight.vaalfragment1_4", 40), 36, false),          // Sacrifice at Dusk
        ("/CurrencyOfferingToTheGoddess", new LootConstant("legion.fragment.weight.offeringtothegoddess", 25), 36, false),     // Offering to the Goddess
        ("/CurrencyVaalFragment1_1", new LootConstant("legion.fragment.weight.vaalfragment1_1", 18), 60, false),          // Sacrifice at Midnight
        ("/CurrencyFragmentPantheonFlask", new LootConstant("legion.fragment.weight.fragmentpantheonflask", 15), 68, false),    // Divine Vessel
        ("/CurrencyVaalFragment2_1", new LootConstant("legion.fragment.weight.vaalfragment2_1", 10), 68, false),          // Mortal Rage
        ("/CurrencyVaalFragment2_2", new LootConstant("legion.fragment.weight.vaalfragment2_2", 10), 68, false),          // Mortal Hope
        ("/CurrencyVaalFragment2_3", new LootConstant("legion.fragment.weight.vaalfragment2_3", 10), 68, false),          // Mortal Ignorance
        ("/CurrencyVaalFragment2_4", new LootConstant("legion.fragment.weight.vaalfragment2_4", 10), 68, false),          // Mortal Grief
        ("/CurrencyLegionFragmentKarui", new LootConstant("legion.fragment.weight.legionfragmentkarui", 6), 75, false),       // Timeless Karui Emblem
        ("/CurrencyLegionFragmentEternal", new LootConstant("legion.fragment.weight.legionfragmenteternal", 6), 75, false),     // Timeless Eternal Emblem
        ("/CurrencyLegionFragmentVaal", new LootConstant("legion.fragment.weight.legionfragmentvaal", 5), 75, false),        // Timeless Vaal Emblem
        ("/CurrencyLegionFragmentTemplar", new LootConstant("legion.fragment.weight.legionfragmenttemplar", 4), 75, false),     // Timeless Templar Emblem
        ("/CurrencyLegionFragmentMaraketh", new LootConstant("legion.fragment.weight.legionfragmentmaraketh", 3), 75, false),    // Timeless Maraketh Emblem
        ("/CurrencyElderFragment1", new LootConstant("legion.fragment.weight.elderfragment1", 5), 80, false),            // Fragment of Enslavement
        ("/CurrencyElderFragment2", new LootConstant("legion.fragment.weight.elderfragment2", 5), 80, false),            // Fragment of Eradication
        ("/CurrencyElderFragment3", new LootConstant("legion.fragment.weight.elderfragment3", 5), 80, false),            // Fragment of Constriction
        ("/CurrencyElderFragment4", new LootConstant("legion.fragment.weight.elderfragment4", 5), 80, false),            // Fragment of Purification
        ("/CurrencyMavenKeyFragment", new LootConstant("legion.fragment.weight.mavenkeyfragment", 6), 83, true),           // Crescent Splinter
        ("/CurrencyShaperFragment1", new LootConstant("legion.fragment.weight.shaperfragment1", 4), 84, false),           // Fragment of the Phoenix
        ("/CurrencyShaperFragment2", new LootConstant("legion.fragment.weight.shaperfragment2", 4), 84, false),           // Fragment of the Minotaur
        ("/CurrencyShaperFragment3", new LootConstant("legion.fragment.weight.shaperfragment3", 4), 84, false),           // Fragment of the Chimera
        ("/CurrencyShaperFragment4", new LootConstant("legion.fragment.weight.shaperfragment4", 4), 84, false),           // Fragment of the Hydra
    ];

    /// <summary>Real Abyss bases: the four Eye Jewels (excluding special Assembled Eye Jewel) and Stygian Vise.</summary>
    static readonly (string Id, LootConstant Weight)[] AbyssItems =
    [
        ("/JewelAbyssMelee", new LootConstant("legion.abyss_pool.weight.jewelabyssmelee", 4)),
        ("/JewelAbyssRanged", new LootConstant("legion.abyss_pool.weight.jewelabyssranged", 4)),
        ("/JewelAbyssCaster", new LootConstant("legion.abyss_pool.weight.jewelabysscaster", 4)),
        ("/JewelAbyssSummoner", new LootConstant("legion.abyss_pool.weight.jewelabysssummoner", 4)),
        ("/BeltAbyss", new LootConstant("legion.abyss_pool.weight.beltabyss", 4)),
    ];

    static readonly LootConstant _BreachSplinterWeight = new("legion.breach_pool.weight.splinter", 40);
    static int BreachSplinterWeight => (int)_BreachSplinterWeight.Value;
    static readonly LootConstant _BreachBlessingWeight = new("legion.breach_pool.weight.blessing", 5);
    static int BreachBlessingWeight => (int)_BreachBlessingWeight.Value;
    static readonly LootConstant _BreachFleshWeight = new("legion.breach_pool.weight.flesh_of_xesht", 2);
    static int BreachFleshWeight => (int)_BreachFleshWeight.Value;

    /// <summary>GUESS weights of the fossils: the plain ones common, the specialised ones less, the sought-after ones rare (by the end of the id).</summary>
    static readonly string[] RareFossils = ["LuckyModRolls", "Mirror", "GemLevel", "CorruptEssence", "Random"];
    static readonly string[] UncommonFossils = ["Vaal", "Abyss", "SellPrice", "Sockets", "Enchant", "MinionsAuras", "Quality", "Speed", "Mana", "CasterMods", "AttackMods"];
    static readonly LootConstant _CommonFossilWeight = new("legion.fossil.weight.common", 30);
    static int CommonFossilWeight => (int)_CommonFossilWeight.Value;
    static readonly LootConstant _UncommonFossilWeight = new("legion.fossil.weight.uncommon", 10);
    static int UncommonFossilWeight => (int)_UncommonFossilWeight.Value;
    static readonly LootConstant _RareFossilWeight = new("legion.fossil.weight.rare", 3);
    static int RareFossilWeight => (int)_RareFossilWeight.Value;

    /// <summary>The four corruption-only essences (Hysteria, Insanity, Horror, Delirium).</summary>
    static readonly string[] CorruptionEssences = ["Hysteria1", "Insanity1", "Horror1", "Delirium1"];

    /// <summary>Non-scroll currency entries from <see cref="ItemDrops.Currency"/> (Scroll of Wisdom &amp; Portal Scroll excluded from Currency rewards).</summary>
    static readonly (string Id, double Weight)[] RewardCurrency =
        [.. ItemDrops.Currency.Where(c => !c.Id.EndsWith("/CurrencyIdentification", StringComparison.Ordinal) && !c.Id.EndsWith("/CurrencyPortal", StringComparison.Ordinal))];

    static readonly LootConstant _essenceShrieking = new("legion.essence.weight.shrieking", 32);
    static readonly LootConstant _essenceScreaming = new("legion.essence.weight.screaming", 68);
    static readonly LootConstant _essenceWailing = new("legion.essence.weight.wailing", 55);
    static readonly LootConstant _essenceWeeping = new("legion.essence.weight.weeping", 45);
    static readonly LootConstant _essenceMuttering = new("legion.essence.weight.muttering", 40);
    static readonly LootConstant _essenceOther = new("legion.essence.weight.other", 35);

    static readonly LootConstant _DivinationDeckPct = new("legion.divination.stacked_deck_chance_pct", 35);
    static int DivinationDeckPct => (int)_DivinationDeckPct.Value;
    static readonly LootConstant _GemcutterChance = new("legion.gem.gemcutters_chance_pct", 15);
    static int GemcutterChance => (int)_GemcutterChance.Value;
    static readonly LootConstant _GemVaalChance = new("legion.gem.vaal_chance_pct", 20);
    static int GemVaalChance => (int)_GemVaalChance.Value;
    static readonly LootConstant _AbyssViseRarePct = new("legion.abyss.vise_magic_chance_pct_ruthless", 50);
    static int AbyssViseRarePct => (int)_AbyssViseRarePct.Value;
    static readonly LootConstant _AbyssJewelMagicPctRuthless = new("legion.abyss.jewel_magic_chance_pct_ruthless", 75);
    static int AbyssJewelMagicPctRuthless => (int)_AbyssJewelMagicPctRuthless.Value;
    static readonly LootConstant _AbyssJewelMagicPct = new("legion.abyss.jewel_magic_chance_pct", 35);
    static int AbyssJewelMagicPct => (int)_AbyssJewelMagicPct.Value;

    static bool Weighted(string kind) => kind is "harbinger" or "breach" or "fossils" or "essences" or "fragments" or "abyss";

    static int Weight(string kind, ItemCatalog.BaseType t)
    {
        switch (kind)
        {
            case "harbinger":
                foreach (var (id, weight, _) in HarbingerItems) if (t.Id.EndsWith(id, StringComparison.Ordinal)) return (int)weight.Value;
                return 1;
            case "fragments":
                foreach (var (id, weight, _, _) in FragmentItems) if (t.Id.EndsWith(id, StringComparison.Ordinal)) return (int)weight.Value;
                return 1;
            case "abyss":
                foreach (var (id, weight) in AbyssItems) if (t.Id.EndsWith(id, StringComparison.Ordinal)) return (int)weight.Value;
                return 1;
            case "breach":
                return t.Id.EndsWith("UpgradeUniqueGeneral", StringComparison.Ordinal) ? BreachFleshWeight
                    : t.Id.Contains("UpgradeUnique", StringComparison.Ordinal) ? BreachBlessingWeight : BreachSplinterWeight;
            case "fossils":
                return RareFossils.Any(f => t.Id.EndsWith("CurrencyDelveCrafting" + f, StringComparison.Ordinal)) ? RareFossilWeight
                    : UncommonFossils.Any(f => t.Id.EndsWith("CurrencyDelveCrafting" + f, StringComparison.Ordinal)) ? UncommonFossilWeight : CommonFossilWeight;
            case "essences":
                if (t.Name.StartsWith("Shrieking ", StringComparison.Ordinal)) return (int)_essenceShrieking.Value;
                if (t.Name.StartsWith("Screaming ", StringComparison.Ordinal)) return (int)_essenceScreaming.Value;
                if (t.Name.StartsWith("Wailing ", StringComparison.Ordinal)) return (int)_essenceWailing.Value;
                if (t.Name.StartsWith("Weeping ", StringComparison.Ordinal)) return (int)_essenceWeeping.Value;
                if (t.Name.StartsWith("Muttering ", StringComparison.Ordinal)) return (int)_essenceMuttering.Value;
                return (int)_essenceOther.Value;
            default: return 1;
        }
    }

    static int MinLevelFor(string kind, ItemCatalog.BaseType t)
    {
        int level = Math.Max(0, t.DropLevel);
        if (kind == "fragments")
        {
            foreach (var (id, _, minLevel, _) in FragmentItems)
                if (t.Id.EndsWith(id, StringComparison.Ordinal)) return Math.Max(level, minLevel);
        }
        else if (kind == "essences")
        {
            if (t.Name.StartsWith("Shrieking ", StringComparison.Ordinal)) return Math.Max(level, 68);
            if (t.Name.StartsWith("Screaming ", StringComparison.Ordinal)) return Math.Max(level, 48);
            if (t.Name.StartsWith("Wailing ", StringComparison.Ordinal)) return Math.Max(level, 30);
            if (t.Name.StartsWith("Weeping ", StringComparison.Ordinal)) return Math.Max(level, 18);
            if (t.Name.StartsWith("Muttering ", StringComparison.Ordinal)) return Math.Max(level, 8);
        }
        return level;
    }

    // Retail Essence tier retirement: obsolete low tiers stop dropping once area level outgrows them (maps L68+ drop
    // only Screaming and Shrieking Essences, never Whispering/Muttering/Weeping/Wailing).
    static int MaxLevelFor(string kind, ItemCatalog.BaseType t)
    {
        if (kind != "essences") return int.MaxValue;
        if (t.Name.StartsWith("Whispering ", StringComparison.Ordinal)) return 19;
        if (t.Name.StartsWith("Muttering ", StringComparison.Ordinal)) return 39;
        if (t.Name.StartsWith("Weeping ", StringComparison.Ordinal)) return 55;
        if (t.Name.StartsWith("Wailing ", StringComparison.Ordinal)) return 67;
        return int.MaxValue;
    }

    static bool AllowsStack(string kind, ItemCatalog.BaseType t) => kind switch
    {
        "harbinger" => HarbingerItems.Any(h => h.Stackable && t.Id.EndsWith(h.Id, StringComparison.Ordinal)),
        "fragments" => FragmentItems.Any(f => f.Stackable && t.Id.EndsWith(f.Id, StringComparison.Ordinal)),
        "breach" => t.Id.EndsWith("Shard", StringComparison.Ordinal),
        "fossils" => Weight("fossils", t) >= CommonFossilWeight,
        "essences" => !t.Name.StartsWith("Shrieking ", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>The catalog's items of each kind picked from the catalog (not a container roll), built once per catalog, sorted by effective min drop level.</summary>
    sealed class Pools
    {
        readonly Dictionary<string, (ItemCatalog.BaseType Type, int MinLevel, int MaxLevel)[]> byKind = [];
        IReadOnlySet<int>? gems;

        public (ItemCatalog.BaseType Type, int MinLevel, int MaxLevel)[] Of(ItemCatalog catalog, string kind)
        {
            lock (byKind)
            {
                if (byKind.TryGetValue(kind, out var pool)) return pool;
                var gemRows = kind == "gems" ? gems ??= GemSources.DropPool(catalog) : null;
                return byKind[kind] = [.. catalog.All
                    .Where(t => t.Supported && t.DropLevel >= 0 && !t.Components.Contains("Quest") && Eligible(kind, t, gemRows))
                    .Select(t => (Type: t, MinLevel: MinLevelFor(kind, t), MaxLevel: MaxLevelFor(kind, t)))
                    .OrderBy(x => x.MinLevel)];
            }
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemCatalog, Pools> PoolsOf = new();

    static bool Eligible(string kind, ItemCatalog.BaseType t, IReadOnlySet<int>? gems) => kind switch
    {
        "gems" => t.Id != "Metadata/Items/Gems/SkillGemVaalPortal"
            && (gems!.Contains(t.Row) || t.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal)),
        "abyss" => AbyssItems.Any(a => t.Id.EndsWith(a.Id, StringComparison.Ordinal)),
        "harbinger" => HarbingerItems.Any(h => t.Id.EndsWith(h.Id, StringComparison.Ordinal)),
        "breach" => t.Id.Contains("/Currency/CurrencyBreach", StringComparison.Ordinal) && (t.Id.EndsWith("Shard", StringComparison.Ordinal) || t.Id.Contains("UpgradeUnique", StringComparison.Ordinal)),
        "essences" => t.Id.Contains("/Currency/CurrencyEssence", StringComparison.Ordinal)
            && !t.Name.StartsWith("Deafening ", StringComparison.Ordinal)
            && !CorruptionEssences.Any(e => t.Id.EndsWith(e, StringComparison.Ordinal)),
        "fragments" => FragmentItems.Any(f => t.Id.EndsWith(f.Id, StringComparison.Ordinal)),
        "fossils" => t.Id.Contains("/CurrencyDelveCrafting", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Scales a drop or splinter count by a positive multiplier with fractional rounding (supports both Ruthless &lt; 1 and Eternal Conflict &gt; 1).</summary>
    static int ScaleCount(int baseCount, double multiplier, Random rng, int minimum = 0)
    {
        if (baseCount <= 0) return 0;
        if (!double.IsFinite(multiplier) || Math.Abs(multiplier - 1.0) < 1e-9) return baseCount;
        if (multiplier <= 0) return minimum;
        double scaled = baseCount * multiplier;
        int whole = (int)Math.Floor(scaled);
        if (rng.NextDouble() < scaled - whole) whole++;
        return Math.Max(minimum, whole);
    }

    /// <summary>The items of an opened chest by its reward types, plus its faction's splinters (factionId null: none);
    /// honors league drop scaling, splinter duplication, additional splinter chance, and Emblematic emblem upgrades.</summary>
    public static List<Item> Chest(Player player, int[] rewards, string? factionId, bool hoard, int level, Random rng)
    {
        var rules = Program.LeagueFor(player).Rules;
        var stats = LegionMonolith.AreaStats(player);
        var made = new List<Item>();
        var stacks = new List<(string Item, int Count)>();
        foreach (int row in rewards)
        {
            int count = ScaleCount(hoard ? HoardItemsPerReward : ChestItemsPerReward, rules.ItemDropMultiplier, rng, minimum: hoard ? 1 : 0);
            if (count > 0) RollReward(player, made, stacks, row, level, count, rng);
        }
        if (factionId is not null && rng.Next(100) < (hoard ? HoardSplinterChance : ChestSplinterChance))
        {
            int splinters = ScaleCount(rng.Next(hoard ? HoardSplinterMin : ChestSplinterMin, (hoard ? HoardSplinterMax : ChestSplinterMax) + 1),
                rules.ItemDropMultiplier, rng, minimum: hoard ? 1 : 0);
            if (splinters > 0) AddSplinters(stacks, factionId, splinters, stats, isChest: true, isGeneral: false, rng);
        }
        var catalog = global::Game.ItemsFor(player);
        ExpandStacks(catalog, stacks, level, made);
        return made;
    }

    static void ExpandStacks(ItemCatalog catalog, List<(string Item, int Count)> stacks, int level, List<Item> made)
    {
        foreach (var (id, count) in stacks)
            if (catalog.Find(id) is { Supported: true } type)
                for (int left = count; left > 0; left -= Math.Max(1, (int)type.MaxStack))
                    made.Add(ItemCatalog.Create(type) with { ItemLevel = (byte)level, StackSize = (ushort)Math.Min(left, Math.Max(1, (int)type.MaxStack)) });
    }

    /// <summary>The kinds picked from the catalog's own pool, not rolled by a container (the tests read them).</summary>
    static readonly HashSet<string> PoolKinds = ["gems", "abyss", "harbinger", "breach", "essences", "fragments", "fossils"];

    /// <summary>The items a reward row can give at a level when it is picked from a catalog pool; null for the kinds that are rolled otherwise.</summary>
    internal static IReadOnlyList<ItemCatalog.BaseType>? Pool(ItemCatalog catalog, int row, int level)
    {
        string kind = Kinds.GetValueOrDefault(row, "generic");
        return PoolKinds.Contains(kind) ? [.. PoolsOf.GetValue(catalog, _ => new Pools()).Of(catalog, kind).Where(x => x.MinLevel <= level && level <= x.MaxLevel).Select(x => x.Type)] : null;
    }

    /// <summary>The Harbinger pool's weight of an item (the Mirror Shard's is the smallest).</summary>
    internal static int HarbingerWeight(ItemCatalog.BaseType t) => Weight("harbinger", t);

    internal static int WeightOf(string kind, ItemCatalog.BaseType t) => Weight(kind, t);

    internal static IEnumerable<int> RewardRows => Kinds.Keys;

    static bool warned;

    /// <summary>GameEvents.MonsterKilled: a fighter's reward symbols end at its death (the area's Buffs end them only at removal). Only reads the entry:
    /// Drops may have run first and taken it, and then cleared them and scheduled the General's Defeat line itself.</summary>
    public static async Task Killed(MonsterKill kill)
    {
        if (!LegionStasis.AnyFighter || LegionGenerals.IsMount(kill.Player, kill.Monster.ObjectId)
            || LegionStasis.FighterOf(kill.Player, kill.Monster.ObjectId, remove: false) is not { } fighter) return;
        if (fighter.Rewards.Length > 0) kill.Player.Area.Buffs.ClearRow(kill.Monster.ObjectId, LegionStasis.RewardBuff);
        if (fighter.Tier == 3 && LegionStasis.TryClaimDefeat(kill.Player, kill.Monster.ObjectId))
            await LegionSpeech.Say(kill.Player, kill.Monster.VarietyId, "Defeat");
    }

    /// <summary>GameEvents.Drops: the common path is a volatile flag, then one lookup in the area's table.</summary>
    public static void Drops(DropRoll drop)
    {
        // A mount's death is not the general's: its fighter entry passes to the form on foot (LegionGenerals).
        if (!LegionStasis.AnyFighter || LegionGenerals.IsMount(drop.Player, drop.Monster.ObjectId)
            || LegionStasis.FighterOf(drop.Player, drop.Monster.ObjectId, remove: true) is not { } fighter) return;
        var player = drop.Player;
        if (fighter.Rewards.Length > 0) player.Area.Buffs.ClearRow(drop.Monster.ObjectId, LegionStasis.RewardBuff);
        // Projectile kills run Drops before MonsterKilled (taking the fighter entry first): play the General's Defeat line here when unclaimed.
        if (fighter.Tier == 3 && LegionStasis.TryClaimDefeat(player, drop.Monster.ObjectId))
        {
            var inst = player.Instance;
            string? varietyId = drop.Monster.VarietyId;
            global::Game.SendAfter(player, 0, () =>
                LegionMonolith.LiveRunner(player, inst) is { } runner ? LegionSpeech.Say(runner, varietyId, "Defeat") : Task.CompletedTask);
        }
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var rules = Program.LeagueFor(player).Rules;
        var stats = LegionMonolith.AreaStats(player);
        var rng = global::Game.AreaRng(player);
        int level = Math.Clamp(drop.Monster.Level, 1, 100);
        int bonusRarity = fighter.Tier == 2 ? Math.Max(0, fighter.SergeantRarityPct) : 0;
        if (bonusRarity > 0) drop.Rarity *= 1.0 + bonusRarity / 100.0;
        // Eternal Conflict (ScarabLegionNew5): repeated break-outs scale both drop quantity and Legion reward/splinter rolls.
        double rewardFactor = Math.Max(1.0, fighter.RewardFactor);
        drop.Quantity *= rewardFactor;
        foreach (int row in fighter.Rewards)
        {
            int count = ScaleCount(ItemsPerReward, rules.ItemDropMultiplier * rewardFactor, rng);
            if (count > 0) RollReward(player, drop.Made, drop.Stacks, row, level, count, rng, bonusRarity);
        }
        // Splinters: sergeants and the general only (the chests: LegionRewards.Chest).
        if (fighter.Tier == 2 && rng.Next(100) < SergeantSplinterChance)
        {
            int splinters = ScaleCount(rng.Next(SergeantSplinterMin, SergeantSplinterMax + 1), rules.ItemDropMultiplier * rewardFactor, rng);
            if (splinters > 0) AddSplinters(drop.Stacks, fighter.FactionId, splinters, stats, isChest: false, isGeneral: false, rng);
        }
        else if (fighter.Tier == 3)
        {
            int splinters = rng.Next(GeneralSplinterMin, GeneralSplinterMax + 1);
            AddSplinters(drop.Stacks, fighter.FactionId, splinters, stats, isChest: false, isGeneral: true, rng,
                generalDropMultiplier: rules.ItemDropMultiplier * rewardFactor);
            if (Factions.TryGetValue(fighter.FactionId == "Faridun" ? "Maraketh" : fighter.FactionId, out var f))
            {
                if (level >= CrystalMinLevel && MapDevices.IsMapArea(player.Layout.Hash) && rng.Next(100) < GeneralCrystalChance) drop.Stacks.Add((f.Crystal, 1));
                if (rng.Next(1000) < GeneralJewelPermille && CreateTimelessJewel(global::Game.ItemsFor(player), fighter.FactionId, level, rng) is { } jewel)
                    drop.Made.Add(jewel);
            }
        }
    }

    /// <summary>Adds faction splinters with all Phase 4 Atlas/Scarab/Idol modifiers: General splinter scaling,
    /// additional splinter chance, monster/chest duplication, and Emblematic splinter-to-emblem conversion.</summary>
    internal static void AddSplinters(List<(string Item, int Count)> stacks, string factionId, int count,
        IReadOnlyDictionary<uint, int> stats, bool isChest, bool isGeneral, Random rng, double generalDropMultiplier = 1)
    {
        if (count <= 0 || !Factions.TryGetValue(factionId == "Faridun" ? "Maraketh" : factionId, out var f)) return;
        if (isGeneral)
        {
            int genPct = stats.GetValueOrDefault(Stat.MapLegionGeneralsSplinterDropAmountPlusPct);
            if (genPct != 0)
                count = (int)Math.Clamp(Math.Round(count * Math.Max(0L, 100L + genPct) / 100.0), 1, int.MaxValue);
            count = ScaleCount(count, generalDropMultiplier, rng, minimum: 1);
        }
        int extraChance = stats.GetValueOrDefault(Stat.MapLegionMonstersChestsAdditionalSplinterChancePct);
        if (extraChance > 0)
        {
            count += extraChance / 100;
            if (rng.Next(100) < extraChance % 100) count++;
        }
        bool alwaysDupe = !isChest && stats.GetValueOrDefault(Stat.MapLegionMonsterSplinterEmblemDropsDuplicated) > 0;
        int dupePct = stats.GetValueOrDefault(Stat.MapLegionMonsterChestSplinterDropsDuplicatedChancePct)
            + stats.GetValueOrDefault(isChest ? Stat.MapLegionChestOnlySplinterDropsDuplicatedChancePct : Stat.MapLegionMonsterOnlySplinterDropsDuplicatedChancePct);
        if (alwaysDupe || (dupePct > 0 && rng.Next(100) < Math.Clamp(dupePct, 0, 100)))
            count *= 2;
        int emblemPermyriad = stats.GetValueOrDefault(Stat.MapReplaceLegionSplinterWithLegionFragmentChancePermyriad);
        if (emblemPermyriad > 0)
        {
            int emblems = 0;
            for (int i = 0; i < count; i++)
                if (rng.Next(10000) < emblemPermyriad) emblems++;
            int remaining = count - emblems;
            if (emblems > 0) stacks.Add((f.Emblem, emblems));
            if (remaining > 0) stacks.Add((f.Splinter, remaining));
            return;
        }
        stacks.Add((f.Splinter, count));
    }

    /// <summary>Creates a faction-matched unidentified Timeless Jewel with random conqueror and seed via <see cref="TimelessJewelCatalog"/>.</summary>
    public static Item? CreateTimelessJewel(ItemCatalog items, string factionId, int level, Random rng)
    {
        if (!Factions.TryGetValue(factionId == "Faridun" ? "Maraketh" : factionId, out var f)) return null;
        if (TimelessJewelCatalog.Find(f.Jewel) is not { Conquerors.Length: > 0 } entry) return null;
        var conqueror = entry.Conquerors[rng.Next(entry.Conquerors.Length)];
        if (TimelessJewelCatalog.Create(items, entry.Name, conquerorIndex: conqueror.Index, random: rng) is not { } item) return null;
        return item with { ItemLevel = (byte)Math.Clamp(level, 1, 100), Identified = false };
    }

    /// <summary>Generates the complete end-of-encounter loot burst for the Domain of Timeless Conflict: faction-matched
    /// Timeless Jewels, Enshrouding Crystals, accumulated Sergeant/General reward
    /// symbol pools, and diminishing-returns kill loot (unaffected by player IIR/IIQ, scaled by league drop rules).</summary>
    public static List<Item> RollDomainRewards(Player player, IReadOnlyList<int> rewardRows,
        IReadOnlyDictionary<string, int> generalKills, int totalKills, int factionCount, int level, Random rng)
    {
        var rules = Program.LeagueFor(player).Rules;
        var catalog = global::Game.ItemsFor(player);
        var drops = global::Game.DropsFor(player);
        var made = new List<Item>();
        var stacks = new List<(string Item, int Count)>();
        int clampedLevel = Math.Clamp(level, 1, 100);

        // 1. Timeless Jewels & Enshrouding Crystals from defeated faction Generals.
        int jewelsDropped = 0;
        var killedFactions = generalKills.Where(kv => kv.Value > 0).ToList();
        foreach (var (factionId, kills) in killedFactions)
        {
            int rolls = Math.Min(DomainJewelMaxRolls, Math.Max(1, (kills + 1) / DomainKillsPerJewelRoll));
            int jewelPct = Math.Clamp(DomainJewelBasePct + Math.Min(DomainJewelKillCapPct, kills * DomainJewelPerKillPct), 0, DomainJewelMaxPct);
            for (int r = 0; r < rolls; r++)
            {
                if (rng.Next(100) < jewelPct && CreateTimelessJewel(catalog, factionId, clampedLevel, rng) is { } jewel)
                {
                    made.Add(jewel);
                    jewelsDropped++;
                }
            }
            if (Factions.TryGetValue(factionId == "Faridun" ? "Maraketh" : factionId, out var f))
            {
                if (rng.Next(100) < DomainCrystalBasePct) stacks.Add((f.Crystal, 1));
            }
        }
        // Guarantee at least one Timeless Jewel on 4-way/5-way runs when at least one General was slain.
        if (jewelsDropped == 0 && killedFactions.Count > 0 && factionCount >= 4)
        {
            var top = killedFactions.OrderByDescending(kv => kv.Value).First();
            if (CreateTimelessJewel(catalog, top.Key, clampedLevel, rng) is { } guaranteed) made.Add(guaranteed);
        }

        // 2. Accumulated Sergeant & General reward rows (capped to keep final burst crisp and responsive).
        int maxRewardRows = Math.Min(rewardRows.Count, DomainRewardRowsBase);
        for (int i = 0; i < maxRewardRows; i++)
        {
            int count = ScaleCount(1, rules.ItemDropMultiplier, rng, minimum: rules.ItemDropMultiplier >= 1.0 ? 1 : 0);
            if (count > 0) RollReward(player, made, stacks, rewardRows[i], clampedLevel, count, rng);
        }

        // 3. Diminishing-returns generic loot from total army kills.
        int genericCount = ScaleCount((int)Math.Clamp(Math.Round(Math.Sqrt(Math.Max(0, totalKills)) * DomainGenericBase), 0, DomainGenericMax),
            rules.ItemDropMultiplier, rng);
        if (genericCount > 0)
            made.AddRange(drops.Container(clampedLevel, genericCount, DomainRarityBase, rng).Select(d => d.Item));

        ExpandStacks(catalog, stacks, clampedLevel, made);
        if (made.Count > DomainMaxDrops) made.RemoveRange(DomainMaxDrops, made.Count - DomainMaxDrops);
        return made;
    }

    static void AddSplinter(List<(string Item, int Count)> stacks, string factionId, int count)
    {
        if (count > 0 && Factions.TryGetValue(factionId == "Faridun" ? "Maraketh" : factionId, out var f)) stacks.Add((f.Splinter, count));
    }

    /// <summary>A stack of the faction's Timeless Splinters, min..max. Also for the chests.</summary>
    public static void Splinter(List<(string Item, int Count)> stacks, string factionId, int min, int max, Random rng) =>
        AddSplinter(stacks, factionId, rng.Next(min, max + 1));

    static void RollReward(Player player, List<Item> made, List<(string Item, int Count)> stacks, int row, int level, int count, Random rng, int bonusRarity = 0)
    {
        var catalog = global::Game.ItemsFor(player);
        var drops = global::Game.DropsFor(player);
        var rolls = global::Game.RollsFor(player);
        var league = Program.LeagueFor(player);
        var rules = league.Rules;
        string kind = Kinds.GetValueOrDefault(row, "generic");
        IEnumerable<Item> Items(IEnumerable<ItemDrops.Drop> d) => d.Select(x => x.Item);
        switch (kind)
        {
            case "currency":
            {
                // World.db DropDataProvider-backed non-scroll currency pool (all 34 core orbs, respecting drop_level).
                var curWeights = DropDataProvider.Default.Current.CurrencyWeights;
                for (int i = 0; i < count; i++)
                {
                    if (drops.CurrencyDrop(level, rng, excludeScrolls: true) is not { } cur) continue;
                    double w = curWeights.TryGetValue(cur.Type.Id, out var cw) ? cw.Weight : 1.0;
                    int stack = w >= 50.0 ? rng.Next(1, 3) : 1;
                    made.Add(cur.Item with { StackSize = (ushort)Math.Min(cur.Type.MaxStack, stack) });
                }
                return;
            }
            case "unique":
            {
                for (int i = 0; i < count; i++)
                    if (drops.UniqueDrop(level, rng, itemLevel: level, inMap: level >= 68) is { } u)
                        made.Add(u.Item);
                return;
            }
            case "maps":
            {
                // Fixed Legion reward chests/Domain rewards do NOT leak Area IIQ or Atlas map-drop chance via RollMapDropForKill.
                int before = made.Count;
                int mapTier = level >= 68 ? Math.Clamp(level - 67, 1, 16) : 0;
                int voidstones = mapTier > 0 ? System.Numerics.BitOperations.PopCount((uint)global::Game.SocketedVoidstoneMask(player)) : 0;
                if (mapTier > 0)
                {
                    for (int i = 0; i < count; i++)
                        if (drops.Map(level, MonsterRarity.Rare, mapTier, rng, voidstones: voidstones, chanceFactor: MapChanceFactor, tierUpgradePermillage: 0, increasedRarity: 0, corruptEightMods: false, nightmareChancePermyriad: 0,
                            elevatedRegion: global::Game.MapModsOf(player)?.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant) == true, equity: player.Instance is { } eqInst ? global::Game.LootStateOf(eqInst).Equity : null) is { } map)
                            made.Add(map.Item);
                }
                if (made.Count == before) made.AddRange(Items(drops.Container(level, count, 0, rng, null, null, LeagueFor(player).Rules.EquipmentRarityMultiplier)));
                return;
            }
            case "scarabs":
            {
                int before = made.Count;
                for (int i = 0; i < count; i++)
                    if (drops.Scarab(rng, level) is { } scarab) made.Add(scarab.Item with { ItemLevel = (byte)level });
                if (made.Count == before) made.AddRange(Items(drops.Container(level, count, 0, rng, null, null, LeagueFor(player).Rules.EquipmentRarityMultiplier)));
                return;
            }
            case "divination":
            {
                // Mix of weighted Divination Cards and Stacked Decks, honoring count (Sergeant 2 / Chest 3 / Hoard 4).
                bool hasDeck = catalog.Find(StackedDeck) is { Supported: true };
                for (int i = 0; i < count; i++)
                {
                    if (hasDeck && rng.Next(100) < DivinationDeckPct) stacks.Add((StackedDeck, 1));
                    else if (drops.Card(rng, level) is { } card) made.Add(card.Item);
                    else if (hasDeck) stacks.Add((StackedDeck, 1));
                }
                return;
            }
            case "jewellery":
            case "armour":
            case "weapons":
            {
                Func<ItemCatalog.BaseType, bool> accepts = kind switch
                {
                    "jewellery" => t => t.Class is "Ring" or "Amulet" or "Belt",
                    "armour" => t => t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield",
                    _ => t => ItemDrops.EquipmentClasses.Contains(t.Class) && (t.Components.Contains("Weapon") || t.Class == "Quiver"),
                };
                int rarity = (int)Math.Round((EquipmentRewardRarity + bonusRarity) * Math.Max(0, rules.EquipmentRarityMultiplier));
                foreach (var d in drops.Container(level, count, rarity, rng, accepts))
                {
                    var item = d.Item;
                    // Outside Ruthless, Legion equipment rewards roll at least Magic/Rare rather than white trash.
                    if (!league.HardMode && item.Rarity == ItemRarity.Normal && d.Type.Components.Contains("Mods"))
                        item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
                    made.Add(item);
                }
                return;
            }
            case "generic":
                made.AddRange(Items(drops.Container(level, count, 100 + bonusRarity, rng)));
                return;
        }
        // The classes picked from the catalog's own list (cached per catalog, sorted by effective drop level).
        var rawPool = PoolsOf.GetValue(catalog, _ => new Pools()).Of(catalog, kind);
        var active = new List<(ItemCatalog.BaseType Type, int MinLevel, int MaxLevel)>(rawPool.Length);
        for (int i = 0; i < rawPool.Length && rawPool[i].MinLevel <= level; i++)
            if (level <= rawPool[i].MaxLevel) active.Add(rawPool[i]);
        if (active.Count == 0)
        {
            if (!warned) { warned = true; Console.Error.WriteLine($"legion reward '{kind}' has no items in the catalog: generic drops instead"); }
            made.AddRange(Items(drops.Container(level, count, 0, rng)));
            return;
        }
        for (int i = 0; i < count; i++)
        {
            if (kind == "gems")
            {
                RollGem(catalog, made, stacks, active, level, rng);
                continue;
            }
            var type = PickFromPool(kind, active, rng);
            if (kind == "abyss")
            {
                made.Add(RollAbyssItem(catalog, rolls, type, level, league.HardMode, rng));
                continue;
            }
            int stack = AllowsStack(kind, type) && !type.Id.EndsWith(MirrorShard, StringComparison.Ordinal)
                ? rng.Next(StackMin, StackMax + 1) : 1;
            made.Add(ItemCatalog.Create(type) with { ItemLevel = (byte)level, StackSize = (ushort)Math.Min(type.MaxStack, stack) });
        }
    }

    static ItemCatalog.BaseType PickFromPool(string kind, List<(ItemCatalog.BaseType Type, int MinLevel, int MaxLevel)> pool, Random rng)
    {
        if (!Weighted(kind)) return pool[rng.Next(pool.Count)].Type;
        int total = 0;
        for (int k = 0; k < pool.Count; k++) total += Weight(kind, pool[k].Type);
        int pick = rng.Next(Math.Max(1, total));
        var chosen = pool[0].Type;
        for (int k = 0; k < pool.Count; k++)
        {
            chosen = pool[k].Type;
            if ((pick -= Weight(kind, chosen)) < 0) break;
        }
        return chosen;
    }

    /// <summary>Legion Gem reward: Superior quality gems (5-20%), occasional Vaal skill gems (corrupted), and occasional Gemcutter's Prism.</summary>
    static void RollGem(ItemCatalog catalog, List<Item> made, List<(string Item, int Count)> stacks,
        List<(ItemCatalog.BaseType Type, int MinLevel, int MaxLevel)> pool, int level, Random rng)
    {
        if (level >= 35 && rng.Next(100) < GemcutterChance && catalog.Find(GemcuttersPrism) is { Supported: true })
        {
            stacks.Add((GemcuttersPrism, 1));
            return;
        }
        bool wantVaal = rng.Next(100) < GemVaalChance;
        ItemCatalog.BaseType? picked = null;
        if (wantVaal)
        {
            var vaals = new List<ItemCatalog.BaseType>();
            for (int k = 0; k < pool.Count; k++)
                if (pool[k].Type.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal)) vaals.Add(pool[k].Type);
            if (vaals.Count > 0) picked = vaals[rng.Next(vaals.Count)];
        }
        picked ??= pool[rng.Next(pool.Count)].Type;
        bool isVaal = picked.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal);
        byte quality = (byte)rng.Next(5, 21);
        made.Add(ItemCatalog.Create(picked) with { ItemLevel = (byte)level, Quality = quality, Corrupted = isVaal });
    }

    /// <summary>Abyss reward: Magic/Rare Abyss Eye Jewels and Rare Stygian Vise with its Abyssal Socket (never white 0-mod jewels).</summary>
    static Item RollAbyssItem(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, int level, bool hardMode, Random rng)
    {
        var item = ItemCatalog.Create(type, random: rng) with { ItemLevel = (byte)level };
        if (type.Id == AbyssJewels.StygianVise)
            item = AbyssJewels.StygianSockets(item, ItemModStats.Local(item, catalog.Mods));
        var rarity = type.Id == AbyssJewels.StygianVise
            ? (hardMode && rng.Next(100) < AbyssViseRarePct ? ItemRarity.Magic : ItemRarity.Rare)
            : (rng.Next(100) < (hardMode ? AbyssJewelMagicPctRuthless : AbyssJewelMagicPct) ? ItemRarity.Magic : ItemRarity.Rare);
        return rolls.Roll(item, rarity, rng) with { Identified = false };
    }
}
