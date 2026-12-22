using GameServer.Core.Protocol.Instance;
using GameServer.Core;
using GameServer.Storage;

/// <summary>
/// What a dying monster drops, rolled in stages matching retail 3.29 (Agents/docs/protocol/15-progression.md §3) and
/// retunable through <c>system_settings</c>:
/// 1. How many items: normal monsters 1 at <c>drop_normal_chance_pct</c> (8% default, the poewiki estimate), magic ~0.56
///    (7×), rare ~1.20 (15×), unique ~2.36 (29.5×), times item quantity (league, mod, area, diminished player IIQ, excess monster IIQ).
/// 2. For each, what kind: currency (40% default, subject to over-levelled <see cref="DropPenaltyMultiplier"/>), gem
///    (4%, with Empower/Enhance/Enlighten in a separate 0.15% sub-roll at L38+), flask (8%, balanced 55% Recovery /
///    35% Utility / 10% native Tincture) or equipment/jewels (48%).
/// 3. Equipment &amp; recovery flasks: slot (<see cref="Slots"/>, including basic Crimson/Viridian/Cobalt Jewels at L20+),
///    then a level-weighted base whose DropLevel the monster's level meets. Atlas bases drop only in maps.
/// 4. Natural quality (1–20% at <c>drop_natural_quality_chance_pct</c>) and rarity (<see cref="RarityChances"/>,
///    scaled by item rarity and <c>drop_unique_chance_multiplier</c>): unique (respecting T0 drop-level floors and
///    <see cref="UniqueWeight"/>, else rare), rare, magic (minimum rarity for jewels and tinctures), or normal; magic,
///    rare and unique items drop unidentified at monster level plus <see cref="ItemLevelBonus"/>.
/// 5. Maps roll base card and scarab chances; campaign areas with <c>drop_card_areas</c> (<c>min_map_tier = 0</c>) roll
///    <c>drop_campaign_card_chance_pct</c> subject to <see cref="DropPenaltyMultiplier"/>.
/// </summary>
public sealed class ItemDrops
{
    readonly ItemCatalog catalog;
    readonly ItemRolls? rolls;
    readonly string folder;
    readonly bool hardMode;
    readonly AtlasCatalog? maps;
    readonly UniqueCatalog? uniques;
    readonly UniqueWeightProvider? uniqueWeights;
    readonly LeagueRules? league;
    readonly DropDataProvider _dropDataProvider;
    readonly DropPoolOverlays _dropOverlays;
    readonly string? _leagueId;
    readonly Lock _rebuildLock = new();

    public ItemDrops(ItemCatalog catalog, ItemRolls? rolls = null, string folder = "data", bool hardMode = false, AtlasCatalog? maps = null,
        UniqueCatalog? uniques = null, UniqueWeightProvider? uniqueWeights = null, LeagueRules? league = null,
        DropDataProvider? dropData = null, string? leagueId = null)
    {
        this.catalog = catalog;
        this.rolls = rolls;
        this.folder = folder;
        this.hardMode = hardMode;
        this.maps = maps;
        this.uniques = uniques;
        this.uniqueWeights = uniqueWeights;
        this.league = league;
        _dropDataProvider = dropData ?? DropDataProvider.Default;
        _dropOverlays = _dropDataProvider.Overlays;
        _leagueId = leagueId;
        _uniqueWeightProvider = uniqueWeights ?? UniqueWeightProvider.Default;
        _scarabTypeStats = LoadScarabTypeStats();
        _uniqueWeightsFile = LoadUniqueWeights(folder, hardMode);
        _mapWorldAreaNames = LoadMapWorldAreaNames();
        _worldAreaTags = LoadWorldAreaTags();
        _state = BuildState(
            _dropDataProvider.Current,
            _dropOverlays.Revision,
            catalog.Revision,
            uniques?.Revision ?? UniqueCatalog.OverlayRevision,
            _uniqueWeightProvider.Revision,
            GemSources.Revision,
            SystemSettings.Default.UniqueWeightRevision);
    }

    readonly UniqueWeightProvider _uniqueWeightProvider;
    readonly Dictionary<string, string> _mapWorldAreaNames;
    readonly Dictionary<string, HashSet<string>> _worldAreaTags;
    PoolState _state;

    /// <summary>Rebuilds pools lazily whenever drop overlays, drop tables, catalogs, unique weights, or gem sources change.</summary>
    public long PoolRevision => CurrentState().RevisionStamp;

    /// <summary>A dropped piece of equipment's chances by the monster's rarity, each of what the earlier ones left: first
    /// unique, then rare, then magic.</summary>
    public readonly record struct Chances(double Unique, double Rare, double Magic)
    {
        /// <summary>The item rarity they were scaled by (1: none), which <see cref="TierPicksHook"/> gets.</summary>
        public double RarityFactor { get; init; } = 1;
    }

    /// <summary>The picks whose outcomes are ranked from common to rare by their drop weight.</summary>
    public enum TieredPick { Currency, Card, Unique }

    /// <summary>Lets item rarity decide which currency, divination card or unique a kill or a container drops, not only the
    /// rarity of equipment: gets the pick and the drop's item rarity (1: none, 2: 100% increased) and returns how many
    /// picks to make and keep the rarest of. 1 is the server's own single pick; fractions work, and below 1 favours the
    /// common end. Not asked where one currency, card or unique is picked by itself, with no item rarity: what a map's own
    /// stats add ("chance to drop an additional currency item"), a strongbox of one kind of item, league rewards, a
    /// party's extra container currency. Null: no effect.</summary>
    public static Func<TieredPick, double, double>? TierPicksHook { get; set; }

    const double MaxTierPicks = 1_000_000;

    /// <summary>The most items one <see cref="Container(int, int, int, Random)"/> call may be asked for.</summary>
    public const int MaxContainerItems = 2_000;

    /// <summary>The most rolls one currency result of a kill makes, its own, "more currency"'s and the party's together, so
    /// a huge <see cref="DropWeights.CurrencyMore"/> cannot schedule an unbounded number of extra ones.</summary>
    const int MaxCurrencyScale = 1_000;

    /// <summary>The most of those extra rolls one kill makes for all its currency results.</summary>
    const int MaxExtraCurrencyRolls = 5_000;

    static double TierPicks(TieredPick pick, double rarityFactor)
    {
        if (TierPicksHook is not { } hook) return 1;
        double picks;
        try { picks = hook(pick, rarityFactor); }
        catch (Exception ex)
        {
            GameServer.Core.Diagnostics.HookFailures.Report("ItemDrops.TierPicksHook", pick.ToString(), ex.Message);
            return 1;
        }
        if (double.IsFinite(picks) && picks > 0) return Math.Min(picks, MaxTierPicks);
        GameServer.Core.Diagnostics.HookFailures.Report("ItemDrops.TierPicksHook", pick.ToString(), $"returned {picks}");
        return 1;
    }

    /// <summary>The weights that make one pick as likely to give each entry as the rarest of <paramref name="picks"/>
    /// picks with the given weights. The lower an entry's base weight, the rarer it is; equal ones stay in proportion. A
    /// rare entry's chance grows almost <paramref name="picks"/> times, and the commonest ones' fall toward none. An entry
    /// whose weight or base weight is not a finite positive number gets none; picks that are not a finite positive
    /// number count as 1.</summary>
    public static double[] RarestOfPicks(IReadOnlyList<(double BaseWeight, double Weight)> entries, double picks)
    {
        var result = new double[entries.Count];
        if (!double.IsFinite(picks) || picks <= 0) picks = 1;
        static bool Usable((double BaseWeight, double Weight) e) =>
            double.IsFinite(e.Weight) && e.Weight > 0 && double.IsFinite(e.BaseWeight) && e.BaseWeight > 0;
        int[] order = [.. Enumerable.Range(0, entries.Count).Where(i => Usable(entries[i])).OrderBy(i => entries[i].BaseWeight)];
        double total = 0, scale = 1;
        foreach (int i in order) total += entries[i].Weight;
        if (!double.IsFinite(total))
        {
            // Finite weights whose sum is not: only their proportions count.
            scale = order.Max(i => entries[i].Weight);
            total = order.Sum(i => entries[i].Weight / scale);
        }
        if (!(total > 0)) return result;
        double rarer = 0, before = 0;
        for (int start = 0; start < order.Length;)
        {
            // Each tier takes at least its first entry, so the scan always moves on.
            int end = start + 1;
            double tier = entries[order[start]].Weight / scale;
            for (; end < order.Length && entries[order[end]].BaseWeight == entries[order[start]].BaseWeight; end++)
                tier += entries[order[end]].Weight / scale;
            rarer += tier;
            // The chance that one of the picks is this rare or rarer.
            double upTo = end == order.Length ? 1 : 1 - Math.Pow(Math.Max(0, 1 - rarer / total), picks);
            for (int i = start; i < end; i++)
                result[order[i]] = Math.Max(0, upTo - before) * (tier > 0 ? entries[order[i]].Weight / scale / tier : 0);
            before = upTo;
            start = end;
        }
        return result;
    }

    static T? PickRarest<T>(List<(T Value, double BaseWeight, double Weight)> entries, double picks, Random rng) where T : struct
    {
        var weights = RarestOfPicks([.. entries.Select(e => (e.BaseWeight, e.Weight))], picks);
        return PickStruct(entries.Select((e, i) => (e.Value, weights[i])).ToList(), rng);
    }

    /// <summary>What a monster's rarity adds to the item level of its drops: magic 1, rare and unique 2.
    /// The level that decides which bases and currency can drop stays the monster's.</summary>
    public static int ItemLevelBonus(MonsterRarity monster) => monster switch
    {
        MonsterRarity.Magic => 1,
        MonsterRarity.Rare or MonsterRarity.Unique => 2,
        _ => 0,
    };

    public static Chances RarityChances(MonsterRarity monster) => monster switch
    {
        MonsterRarity.Magic => new(0.0020, 0.06, 0.32),
        MonsterRarity.Rare => new(0.0080, 0.22, 0.42),
        MonsterRarity.Unique => new(0.0250, 0.45, 0.35),
        _ => new(0.0006, 0.02, 0.18),
    };

    static readonly string[] IiqInputs = ["raw_pct"];
    static readonly string[] PenaltyInputs = ["enabled", "char_level", "area_level", "level_cap", "level_offset", "per_level_pct"];
    static readonly string[] RarityFactorInputs = ["increased", "multiplier"];
    static readonly string[] RarityChanceScaledInputs = ["base_chance", "factor"];
    static readonly string[] UniqueTaperInputs = ["u", "knee", "slope", "half"];

    /// <summary>Diminishing returns for the player's increased item quantity, as a fractional bonus: items = base × (1 +
    /// 4.5q)^0.25 for q = the raw bonus (+50% → 0.34, +100% → 0.53, +200% → 0.78). The fit of a measured study (2,500
    /// Hillock kills, forum thread 1210745; poewiki Drop rate quotes +50% → 1.35x, +200% → 1.77x). Reductions are linear.</summary>
    public static double EffectivePlayerIiq(int rawIncreasedPct)
    {
        double code = rawIncreasedPct <= 0 ? Math.Max(-100, rawIncreasedPct) / 100.0 : Math.Pow(1.0 + 4.5 * rawIncreasedPct / 100.0, 0.25) - 1.0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("drop_effective_player_iiq", code, IiqInputs, [rawIncreasedPct]);
    }

    /// <summary>Diminishing returns for the player's increased item rarity, as an effective percentage: (1 + 3r)^(1/3)
    /// for r = the raw bonus (+100% → 59, +200% → 91, +400% → 135). The fit of the same study's rare-item share (×1.40,
    /// 1.89, 2.12, 2.34 at +100% to +400%, forum thread 1210745). Reductions are linear.</summary>
    public static double EffectivePlayerIir(int rawIncreasedPct)
    {
        double code = rawIncreasedPct <= 0 ? Math.Max(-100, rawIncreasedPct) : (Math.Cbrt(1.0 + 3.0 * rawIncreasedPct / 100.0) - 1.0) * 100.0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("drop_effective_player_iir", code, IiqInputs, [rawIncreasedPct]);
    }

    /// <summary>Retail PoE currency and divination card drop-rate penalty for over-levelled characters farming low areas.
    /// Character level is capped at <c>drop_penalty_character_level_cap</c> (68); levels up to <c>areaLevel + offset</c>
    /// incur no penalty; each level beyond that reduces currency and card drops by <c>drop_penalty_per_level_pct</c>%.</summary>
    public static double DropPenaltyMultiplier(int characterLevel, int areaLevel)
    {
        var settings = SystemSettings.Default;
        int enabled = settings.DropPenaltyEnabled ? 1 : 0;
        int cap = settings.DropPenaltyCharacterLevelCap;
        int offset = settings.DropPenaltyLevelOffset;
        double perLevelPct = settings.DropPenaltyPerLevelPct;
        double code = enabled == 0 || characterLevel <= 0 || areaLevel <= 0 ? 1.0
            : Math.Min(characterLevel, cap) - (areaLevel + offset) is int excess and > 0
                ? Math.Max(0.0, 1.0 - excess * (perLevelPct / 100.0)) : 1.0;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("drop_penalty_multiplier", code, PenaltyInputs, [enabled, characterLevel, areaLevel, cap, offset, perLevelPct]);
    }

    /// <summary>The chances with item rarity: each × (1 + increased / 100) × the multiplier (a league's, a mod's), at most
    /// 1. High combined IIR smoothly tapers Unique probability above 15% (asymptote 50%) so extreme boss + Meticulous
    /// Appraiser + MF stacking drops abundant rares and elevated uniques rather than turning 100% of drops into uniques,
    /// while low and normal IIR stays strictly linear.</summary>
    public static Chances WithIncreasedRarity(Chances chances, int increased, double multiplier = 1) =>
        WithRarity(chances, increased, multiplier, uniqueMultiplier: 1.0);

    // Every unique multiplier is applied before the taper, so the taper runs once.
    static Chances WithRarity(Chances chances, int increased, double multiplier, double uniqueMultiplier)
    {
        double m = double.IsFinite(multiplier) ? Math.Max(0, multiplier) : 1;
        double factor = Math.Max(0, 100 + increased) / 100.0 * m;
        if (Quantities.HasOverrides) factor = Quantities.OfDouble("drop_rarity_factor", factor, RarityFactorInputs, [increased, m]);
        double u = TaperUnique(chances.Unique * factor * (double.IsFinite(uniqueMultiplier) ? Math.Max(0, uniqueMultiplier) : 1));
        double rare = Math.Min(1, chances.Rare * factor), magic = Math.Min(1, chances.Magic * factor);
        if (Quantities.HasOverrides)
        {
            rare = Math.Min(1, Quantities.OfDouble("drop_rarity_chance_scaled", rare, RarityChanceScaledInputs, [chances.Rare, factor]));
            magic = Math.Min(1, Quantities.OfDouble("drop_rarity_chance_scaled", magic, RarityChanceScaledInputs, [chances.Magic, factor]));
        }
        return new(Math.Min(1, u), rare, magic) { RarityFactor = factor };
    }

    static readonly LootConstant TaperKnee = new("drop_engine.unique_taper.knee", 0.15);
    static readonly LootConstant TaperSlope = new("drop_engine.unique_taper.slope", 0.35);
    static readonly LootConstant TaperHalf = new("drop_engine.unique_taper.half", 0.20);

    static double TaperUnique(double u)
    {
        double knee = TaperKnee.Value, slope = TaperSlope.Value, half = TaperHalf.Value;
        double code = u > knee ? knee + slope * (u - knee) / (u + half) : u;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("drop_unique_taper", code, UniqueTaperInputs, [u, knee, slope, half]);
    }

    // (BaseItemTypes Id, weight), each only from its own DropLevel: Scrolls of Wisdom most, then the basic orbs, down to the
    // Exalted and Divine Orbs and the Mirror of Kalandra.
    public static readonly (string Id, double Weight)[] Currency =
    [
        ("Metadata/Items/Currency/CurrencyIdentification", 1150), ("Metadata/Items/Currency/CurrencyPortal", 360),
        ("Metadata/Items/Currency/CurrencyUpgradeToMagic", 500), ("Metadata/Items/Currency/CurrencyArmourQuality", 220),
        ("Metadata/Items/Currency/CurrencyWeaponQuality", 180), ("Metadata/Items/Currency/CurrencyAddModToMagic", 400),
        ("Metadata/Items/Currency/CurrencyRerollMagic", 250), ("Metadata/Items/Currency/CurrencyRerollSocketColours", 110),
        ("Metadata/Items/Currency/CurrencyRerollSocketNumbers", 150), ("Metadata/Items/Currency/CurrencyUpgradeRandomly", 120),
        ("Metadata/Items/Currency/CurrencyUpgradeToRare", 90), ("Metadata/Items/Currency/CurrencyFlaskQuality", 60),
        ("Metadata/Items/Currency/CurrencyRerollSocketLinks", 50), ("Metadata/Items/Currency/CurrencyRerollRare", 40),
        ("Metadata/Items/Currency/CurrencyConvertToNormal", 30), ("Metadata/Items/Currency/CurrencyPassiveRefund", 16),
        ("Metadata/Items/Currency/CurrencyCorrupt", 25), ("Metadata/Items/Currency/CurrencyUpgradeMagicToRare", 20),
        ("Metadata/Items/Currency/CurrencyGemQuality", 20), ("Metadata/Items/Currency/CurrencyRerollImplicit", 15),
        ("Metadata/Items/Currency/CurrencyAddModToRare", 2.2), ("Metadata/Items/Currency/CurrencyRemoveMod", 1.5),
        ("Metadata/Items/Currency/CurrencyModValues", 2.2), ("Metadata/Items/Currency/CurrencyDuplicate", 0.0014),
    ];

    // Equipment slots (ItemClasses Id) and how often each is picked: armour pieces most, then weapons, jewellery seldom.
    static readonly (string Class, double Weight)[] Slots =
    [
        ("Body Armour", 10), ("Helmet", 10), ("Gloves", 10), ("Boots", 10), ("Shield", 6),
        ("One Hand Sword", 2), ("Thrusting One Hand Sword", 1.5), ("One Hand Axe", 2), ("One Hand Mace", 2), ("Sceptre", 2),
        ("Dagger", 2), ("Rune Dagger", 1), ("Claw", 2), ("Wand", 2),
        ("Two Hand Sword", 2), ("Two Hand Axe", 2), ("Two Hand Mace", 2), ("Staff", 2), ("Warstaff", 1), ("Bow", 3), ("Quiver", 2.5),
        ("Ring", 3), ("Amulet", 1.5), ("Belt", 2.5), ("Jewel", 1.5),
    ];
    public static readonly HashSet<string> EquipmentClasses = [.. Slots.Select(s => s.Class)];

    // Basic Crimson/Viridian/Cobalt Jewels and endgame Divine/Eternal/Hallowed recovery flasks carry the not_for_sale
    // vendor tag in BaseItemTypes yet belong in the core drop table.
    static readonly HashSet<string> DroppableNotForSaleBases = new(StringComparer.Ordinal)
    {
        "Metadata/Items/Jewels/JewelStr",
        "Metadata/Items/Jewels/JewelDex",
        "Metadata/Items/Jewels/JewelInt",
        "Metadata/Items/Flasks/FlaskLife11",
        "Metadata/Items/Flasks/FlaskLife12",
        "Metadata/Items/Flasks/FlaskMana11",
        "Metadata/Items/Flasks/FlaskMana12",
        "Metadata/Items/Flasks/FlaskHybrid6",
    };

    // Bases that exist in the tables but never drop (event, league and test items) and carry no not_for_sale tag.
    static readonly string[] NotDropped = ["Royale", "Demigod", "Talisman", "Breach", "Synthesis", "Fishing", "Test", "Unarmed", "Atlas",
        "Expedition", "Heist", "Relic", "Basilisk", "Crusader", "Eyrie", "Elder", "Shaper", "Necropolis", "Sanctum", "Ultimatum", "Legion"];

    // Items the client still holds without any marker, but that no 3.29 source gives (poewiki version histories).
    static readonly HashSet<string> Retired = new(StringComparer.Ordinal)
    {
        // Carved, Engraved and Imbued Wand (3.27).
        "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand3",
        "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand8",
        "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand13",
        // The quivers replaced by QuiverNew1..13.
        "Metadata/Items/Quivers/Quiver1", "Metadata/Items/Quivers/Quiver2", "Metadata/Items/Quivers/Quiver3",
        "Metadata/Items/Quivers/Quiver4", "Metadata/Items/Quivers/Quiver5", "Metadata/Items/Quivers/Quiver6",
        "Metadata/Items/Quivers/Quiver7", "Metadata/Items/Quivers/Quiver8", "Metadata/Items/Quivers/Quiver9",
        "Metadata/Items/Quivers/Quiver10", "Metadata/Items/Quivers/Quiver11", "Metadata/Items/Quivers/Quiver12",
        "Metadata/Items/Quivers/Quiver13",
        // The first tier of Heist's experimented weapons and shields (3.23) and the Mechalarm Belt (3.24).
        "Metadata/Items/Weapons/OneHandWeapons/OneHandAxes/OneHandAxeE1", "Metadata/Items/Weapons/OneHandWeapons/Claws/ClawE1",
        "Metadata/Items/Weapons/OneHandWeapons/Daggers/DaggerE1", "Metadata/Items/Weapons/OneHandWeapons/Daggers/RuneDaggerE1",
        "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMaceE1", "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSwordE1",
        "Metadata/Items/Weapons/OneHandWeapons/Wands/WandE1", "Metadata/Items/Weapons/TwoHandWeapons/Bows/BowE1",
        "Metadata/Items/Weapons/TwoHandWeapons/Staves/StaffE1", "Metadata/Items/Weapons/TwoHandWeapons/Staves/WarstaffE1",
        "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxeE1", "Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMaceE1",
        "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSwordE1",
        "Metadata/Items/Armours/Shields/ShieldDexE1", "Metadata/Items/Armours/Shields/ShieldIntE1",
        "Metadata/Items/Armours/Shields/ShieldStrE1", "Metadata/Items/Belts/BeltE2",
        // Eber's, Yriel's, Inya's and Volkuur's Key (Pale Council, 3.17).
        "Metadata/Items/MapFragments/CurrencyProphecyFragment1", "Metadata/Items/MapFragments/CurrencyProphecyFragment2",
        "Metadata/Items/MapFragments/CurrencyProphecyFragment3", "Metadata/Items/MapFragments/CurrencyProphecyFragment4",
        // Vaal Breach (3.28).
        "Metadata/Items/Gems/SkillGemVaalPortal",
        // Omens of Resurgence, Bequeathal, Revenge and Acceleration (Ancestor only).
        "Metadata/Items/Currency/AncestralOmenOnCriticalLifeRecoupLife",
        "Metadata/Items/Currency/AncestralOmenOnDeathGemsGainExperience",
        "Metadata/Items/Currency/AncestralOmenOnDeathNearbyEnemiesMoreDamage",
        "Metadata/Items/Currency/AncestralOmenOnLevelingUpSpawnAccelerationShrine",
        // Runegraft of the Gauche (never released).
        "Metadata/Items/Currency/RunegraftOffhandInvert",
        // Essence of Desolation (Mirage only, off since 3.28.0l).
        "Metadata/Items/Currency/CurrencyEssenceFaridun1",
    };

    // The numbered bases (Talisman1_1 .. Talisman4) are the ones the 3.29 Talisman revamp replaced.
    const string TalismanPrefix = "Metadata/Items/Amulets/Talismans/Talisman";

    /// <summary>Whether an item left the game before 3.29 while its client row stayed. For pools a module picks from the
    /// catalog by id; pools in <c>world.db</c> are governed by their own rows.</summary>
    public static bool IsRetired(string id) => Retired.Contains(id)
        || id.StartsWith(TalismanPrefix, StringComparison.Ordinal) && id.Length > TalismanPrefix.Length && char.IsDigit(id[TalismanPrefix.Length]);

    /// <summary>Whether a base can be in the general drop table: not retired, not tagged not_for_sale (except Atlas bases,
    /// 3.25+ top-tier endgame armours, Maraketh weapons, basic jewels, and endgame recovery flasks whose not_for_sale tag only
    /// suppresses NPC vendor stock), not a Heist experimental base, not an event/league base, and with name &amp; DropLevel.</summary>
    public static bool Droppable(ItemCatalog.BaseType type) =>
        type.Supported && type.DropLevel >= 1 && !string.IsNullOrEmpty(type.Name) && !IsRetired(type.Id)
        && !type.Tags.Contains("experimental_base")
        && (!type.Tags.Contains("not_for_sale")
            || type.Tags.Contains("atlas_base_type")
            || type.Tags.Contains("top_tier_base_item_type")
            || type.Tags.Contains("maraketh")
            || DroppableNotForSaleBases.Contains(type.Id))
        && !NotDropped.Any(n => type.Id.Contains(n) && !(n == "Atlas" && type.Tags.Contains("atlas_base_type")));

    sealed record Pools(List<(ItemCatalog.BaseType Type, double Weight, int DropLevel)> Currency,
        Dictionary<string, List<(ItemCatalog.BaseType Type, bool Atlas)>> Equipment,
        List<ItemCatalog.BaseType> RecoveryFlasks,
        List<ItemCatalog.BaseType> UtilityFlasks,
        List<ItemCatalog.BaseType> Tinctures,
        List<ItemCatalog.BaseType> RegularGems,
        List<ItemCatalog.BaseType> ExceptionalGems,
        List<ItemCatalog.BaseType> RareDropOnlyGems,
        List<(ItemCatalog.BaseType Type, double Chance, int DropLevel)> GlobalRareDrops,
        Dictionary<string, List<(ItemCatalog.BaseType Type, double Weight, int DropLevel)>> AtlasCurrencyDrops);

    sealed record ResolvedOverlayEntry(DropPoolEntry Entry, ItemCatalog.BaseType? BaseType, UniqueCatalog.Definition? Unique);

    // The uniques by base type Id and category pools, rebuilt whenever drop tables, catalogs, overlays, or weights change.
    sealed record UniqueEntry(UniqueCatalog.Definition Definition, ItemCatalog.BaseType BaseType, int DropLevel,
        bool IsAtlas, double Weight, bool HasOverlay);
    sealed record UniqueMapEntry(NessaMapStock.Entry Stock, double Weight);
    sealed record CachedSlotBases(ItemCatalog.BaseType[] Bases, double[] CumWeights, double Total);
    sealed record CachedEquipmentLevel(double[] SlotCumWeights, double SlotTotal, CachedSlotBases[] PerSlot);
    sealed record CachedWeightedBases(ItemCatalog.BaseType[] Items, double[]? CumWeights, double Total, bool IsUniform);
    sealed record CachedWeightedCurrency(ItemCatalog.BaseType[] Types, double[] Weights, double[] CumWeights, double Total);
    sealed record CachedWeightedUniques(UniqueEntry[] Entries, double[] CumWeights, double Total);

    sealed class PoolCaches
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(int Level, bool InMap), CachedEquipmentLevel> Equipment = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int, CachedWeightedBases> GenericCards = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int, CachedWeightedBases> Scarabs = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(int Level, bool ExcludeScrolls), CachedWeightedCurrency> Currency = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(int PoolId, int Level, bool InMap), CachedWeightedUniques> UniquePools = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(int Level, bool SupportsOnly), ItemCatalog.BaseType[]> RegularGems = new();
    }

    sealed record UniqueIndex(
        Dictionary<string, List<UniqueEntry>> ByBase,
        UniqueEntry[] EquipmentPool,
        UniqueEntry[] RecoveryFlaskPool,
        UniqueEntry[] UtilityFlaskPool,
        UniqueEntry[] TincturePool,
        UniqueEntry[] JewelPool,
        UniqueEntry[] MapPool,
        UniqueEntry[] AllDroppable,
        UniqueMapEntry[] CoreUniqueMaps,
        bool HasAnyOverlay);

    sealed record PoolState(
        long RevisionStamp,
        DropDataProvider.Snapshot DropData,
        long DropOverlayRevision,
        long ItemCatalogRevision,
        long UniqueCatalogRevision,
        long UniqueWeightRevision,
        long GemPoolRevision,
        long WeightSettingsRevision,
        Pools Pools,
        List<ItemCatalog.BaseType> Cards,
        List<ItemCatalog.BaseType> GenericCards,
        Dictionary<string, double> CardWeights,
        HashSet<string> DisabledCardIds,
        List<ItemCatalog.BaseType> Scarabs,
        Dictionary<string, double> ScarabWeights,
        UniqueIndex? Uniques,
        IReadOnlyList<ResolvedOverlayEntry> CurrencyOverlays,
        IReadOnlyList<ResolvedOverlayEntry> EquipmentOverlays,
        IReadOnlyList<ResolvedOverlayEntry> FlaskOverlays,
        IReadOnlyList<ResolvedOverlayEntry> TinctureOverlays,
        IReadOnlyList<ResolvedOverlayEntry> GemOverlays,
        IReadOnlyList<ResolvedOverlayEntry> CardOverlays,
        IReadOnlyList<ResolvedOverlayEntry> ScarabOverlays,
        IReadOnlyList<ResolvedOverlayEntry> UniqueOverlays,
        IReadOnlyList<ResolvedOverlayEntry> BossOverlays,
        IReadOnlyList<ResolvedOverlayEntry> GeneralOverlays,
        Dictionary<string, List<ResolvedOverlayEntry>> UniqueOverlaysByName,
        HashSet<string> OverlayBaseIds,
        DropDataDiagnostics Diag,
        PoolCaches Caches);

    long _stateBuildCount;

    PoolState CurrentState()
    {
        var dropData = _dropDataProvider.Current;
        long dropOverlayRev = _dropOverlays.Revision;
        long itemRev = catalog.Revision;
        long uniqueRev = uniques?.Revision ?? UniqueCatalog.OverlayRevision;
        long uniqueWeightRev = _uniqueWeightProvider.Revision;
        long gemRev = GemSources.Revision;
        long settingsRev = SystemSettings.Default.UniqueWeightRevision;
        var current = Volatile.Read(ref _state);
        if (ReferenceEquals(current.DropData, dropData)
            && current.DropOverlayRevision == dropOverlayRev
            && current.ItemCatalogRevision == itemRev
            && current.UniqueCatalogRevision == uniqueRev
            && current.UniqueWeightRevision == uniqueWeightRev
            && current.GemPoolRevision == gemRev
            && current.WeightSettingsRevision == settingsRev)
            return current;
        lock (_rebuildLock)
        {
            dropData = _dropDataProvider.Current;
            dropOverlayRev = _dropOverlays.Revision;
            itemRev = catalog.Revision;
            uniqueRev = uniques?.Revision ?? UniqueCatalog.OverlayRevision;
            uniqueWeightRev = _uniqueWeightProvider.Revision;
            gemRev = GemSources.Revision;
            settingsRev = SystemSettings.Default.UniqueWeightRevision;
            current = _state;
            if (ReferenceEquals(current.DropData, dropData)
                && current.DropOverlayRevision == dropOverlayRev
                && current.ItemCatalogRevision == itemRev
                && current.UniqueCatalogRevision == uniqueRev
                && current.UniqueWeightRevision == uniqueWeightRev
                && current.GemPoolRevision == gemRev
                && current.WeightSettingsRevision == settingsRev)
                return current;
            var rebuilt = BuildState(dropData, dropOverlayRev, itemRev, uniqueRev, uniqueWeightRev, gemRev, settingsRev);
            Volatile.Write(ref _state, rebuilt);
            return rebuilt;
        }
    }

    PoolState BuildState(
        DropDataProvider.Snapshot dropData,
        long dropOverlayRev,
        long itemRev,
        long uniqueRev,
        long uniqueWeightRev,
        long gemRev,
        long settingsRev)
    {
        var pools = Build(catalog, folder, hardMode, league, dropData);
        var disabledCards = DisabledCardRows();
        var disabledCardIds = DisabledCategoryIds(dropData, "card");
        var cards = LoadCards(catalog, disabledCards, disabledCardIds);
        var cardAreaIndex = GetCardAreaIndex(dropData);
        List<ItemCatalog.BaseType> genericCards = [.. cards.Where(t => !t.Tags.Contains("boss_drop_card")
            && !cardAreaIndex.BossExclusiveCards.Contains(t.Id) && !cardAreaIndex.BossExclusiveCards.Contains(t.Name)
            && !cardAreaIndex.SourceExclusiveCards.Contains(t.Id) && !cardAreaIndex.SourceExclusiveCards.Contains(t.Name))];
        var cardWeights = PublishedWeights(dropData, "card");
        var scarabWeights = PublishedWeights(dropData, "scarab");
        var hardModeDisabled = hardMode ? DisabledHardModeScarabRows() : null;
        // Apply the same exclusions to the client list and overlays. A new mod base can have no published
        // weight, but a retired or zero-weight scarab must also stay out of the uniform fallback.
        bool ScarabAllowed(ItemCatalog.BaseType type) => hardModeDisabled?.Contains(type.Row) != true
            && (!dropData.ItemWeights.TryGetValue(("scarab", type.Id), out var row) || row is { Enabled: true, Weight: > 0 });
        var scarabs = LoadScarabs(catalog, ScarabAllowed);

        var currencyOverlays = new List<ResolvedOverlayEntry>();
        var equipmentOverlays = new List<ResolvedOverlayEntry>();
        var flaskOverlays = new List<ResolvedOverlayEntry>();
        var tinctureOverlays = new List<ResolvedOverlayEntry>();
        var gemOverlays = new List<ResolvedOverlayEntry>();
        var cardOverlays = new List<ResolvedOverlayEntry>();
        var scarabOverlays = new List<ResolvedOverlayEntry>();
        var uniqueOverlays = new List<ResolvedOverlayEntry>();
        var bossOverlays = new List<ResolvedOverlayEntry>();
        var generalOverlays = new List<ResolvedOverlayEntry>();
        var uniqueOverlaysByName = new Dictionary<string, List<ResolvedOverlayEntry>>(StringComparer.OrdinalIgnoreCase);
        var overlayBaseIds = new HashSet<string>(StringComparer.Ordinal);

        var overlaySnapshot = _dropOverlays.Snapshot;
        for (int i = 0; i < overlaySnapshot.Length; i++)
        {
            var entry = overlaySnapshot[i].Entry;
            switch (entry.Category)
            {
                case DropPoolCategory.Currency:
                    if (ResolveBase(entry.ItemId) is { } cur) currencyOverlays.Add(new(entry, cur, null));
                    break;
                case DropPoolCategory.Equipment:
                    if (ResolveBase(entry.ItemId) is { } eq) { equipmentOverlays.Add(new(entry, eq, null)); overlayBaseIds.Add(eq.Id); }
                    break;
                case DropPoolCategory.Flask:
                    if (ResolveBase(entry.ItemId) is { } fl) { flaskOverlays.Add(new(entry, fl, null)); overlayBaseIds.Add(fl.Id); }
                    break;
                case DropPoolCategory.Tincture:
                    if (ResolveBase(entry.ItemId) is { } ti) { tinctureOverlays.Add(new(entry, ti, null)); overlayBaseIds.Add(ti.Id); }
                    break;
                case DropPoolCategory.Gem:
                    if (ResolveBase(entry.ItemId) is { } gm) gemOverlays.Add(new(entry, gm, null));
                    break;
                case DropPoolCategory.DivinationCard:
                    if (ResolveBase(entry.ItemId) is { } cd && !disabledCards.Contains(cd.Row) && !disabledCardIds.Contains(cd.Id))
                        cardOverlays.Add(new(entry, cd, null));
                    break;
                case DropPoolCategory.Scarab:
                    if (ResolveBase(entry.ItemId) is { } sc && ScarabAllowed(sc)) scarabOverlays.Add(new(entry, sc, null));
                    break;
                case DropPoolCategory.Unique:
                    if (ResolveExactUnique(entry.ItemId) is { } uq)
                    {
                        var resolved = new ResolvedOverlayEntry(entry, ResolveBase(uq.BaseTypeId), uq);
                        uniqueOverlays.Add(resolved);
                        string key = UniqueCatalog.NameKey(uq.Name);
                        if (!uniqueOverlaysByName.TryGetValue(key, out var list))
                            uniqueOverlaysByName[key] = list = [];
                        list.Add(resolved);
                    }
                    break;
                case DropPoolCategory.Boss:
                    if (catalog.ById(entry.ItemId) is { Supported: true } bossExactBase)
                        bossOverlays.Add(new(entry, bossExactBase, null));
                    else if (ResolveExactUnique(entry.ItemId) is { } bossUq)
                        bossOverlays.Add(new(entry, ResolveBase(bossUq.BaseTypeId), bossUq));
                    else if (ResolveBase(entry.ItemId) is { } bossBase)
                        bossOverlays.Add(new(entry, bossBase, null));
                    break;
                case DropPoolCategory.General:
                    if (catalog.ById(entry.ItemId) is { Supported: true } genExactBase)
                        generalOverlays.Add(new(entry, genExactBase, null));
                    else if (ResolveExactUnique(entry.ItemId) is { } genUq)
                        generalOverlays.Add(new(entry, ResolveBase(genUq.BaseTypeId), genUq));
                    else if (ResolveBase(entry.ItemId) is { } genBase)
                        generalOverlays.Add(new(entry, genBase, null));
                    break;
            }
        }

        var diag = new DropDataDiagnostics();
        UniqueIndex? uniqueIndex = BuildUniqueIndex(dropData, uniqueOverlaysByName, diag);
        long stamp = Interlocked.Increment(ref _stateBuildCount);
        AuditDropData(dropData);
        return new PoolState(
            stamp, dropData, dropOverlayRev, itemRev, uniqueRev, uniqueWeightRev, gemRev, settingsRev,
            pools, cards, genericCards, cardWeights, disabledCardIds, scarabs, scarabWeights, uniqueIndex,
            currencyOverlays, equipmentOverlays, flaskOverlays, tinctureOverlays, gemOverlays,
            cardOverlays, scarabOverlays, uniqueOverlays, bossOverlays, generalOverlays, uniqueOverlaysByName,
            overlayBaseIds, diag, new PoolCaches());

        ItemCatalog.BaseType? ResolveBase(string idOrName)
        {
            if (catalog.ById(idOrName) is { Supported: true } exact) return exact;
            var all = catalog.All;
            for (int j = 0; j < all.Count; j++)
                if (all[j].Supported && string.Equals(all[j].Name, idOrName, StringComparison.OrdinalIgnoreCase))
                    return all[j];
            return null;
        }

        UniqueCatalog.Definition? ResolveExactUnique(string name)
        {
            if (uniques is null || string.IsNullOrWhiteSpace(name)) return null;
            return uniques.FindExactByNameKey(UniqueCatalog.NameKey(name));
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DropDataProvider.Snapshot, object> AuditedSnapshots = new();

    /// <summary>Once per published drop snapshot (per data revision), logs for each table how many rows name an item or
    /// unique the catalogues do not know or do not support, so a typo in world.db is not a silent missing drop.</summary>
    void AuditDropData(DropDataProvider.Snapshot data)
    {
        if (ReferenceEquals(data, DropDataProvider.Snapshot.Empty) || !AuditedSnapshots.TryAdd(data, data)) return;
        bool Known(string id) => catalog.Find(id) is { Supported: true };
        HashSet<string>? uniqueKeys = null;
        bool KnownUnique(string name)
        {
            if (uniques is null) return true;
            uniqueKeys ??= [.. uniques.All.SelectMany(uniques.Selectable).Select(s => UniqueCatalog.NameKey(s.Name))];
            return uniqueKeys.Contains(UniqueCatalog.NameKey(name));
        }
        void Report(string table, IEnumerable<string> ids)
        {
            var skips = new DropDataDiagnostics.Skips(table);
            foreach (string id in ids) skips.Add(id);
            skips.Log();
        }
        Report("drop_currency_weights", data.CurrencyWeights.Values.Where(r => r.Enabled && !Known(r.CurrencyId)).Select(r => r.CurrencyId));
        Report("drop_currency_sources", data.CurrencySources.Values.Where(r => r.Enabled && !Known(r.CurrencyId)).Select(r => r.CurrencyId));
        Report("drop_item_weights", data.ItemWeights.Values.Where(r => r.Enabled && !Known(r.ItemId)).Select(r => r.ItemId));
        Report("drop_card_areas", data.CardAreas.Values.Where(r => !Known(r.CardId)).Select(r => r.CardId));
        Report("drop_card_sources", data.CardSources.Values.Where(r => !Known(r.CardId)).Select(r => r.CardId));
        Report("drop_boss_items", data.BossItems.Values
            .Where(r => r.ItemKind == "unique" ? !KnownUnique(r.ItemId) : !Known(r.ItemId)).Select(r => r.BossId + "/" + r.ItemId));
        Report("drop_boss_pools", data.BossPoolsOrEmpty.Values.SelectMany(rows => rows)
            .Where(r => r.Enabled && (r.ItemKind == "unique" ? !KnownUnique(r.ItemId) : !Known(r.ItemId))).Select(r => r.BossId + "/" + r.ItemId));
        Report("drop_reward_pools", data.RewardPoolsOrEmpty.Values.SelectMany(rows => rows)
            .Where(r => r.Enabled && r.EntryKind switch
            {
                "opaque" => false,
                "unique" => !KnownUnique(r.EntryId),
                _ => !Known(r.EntryId),
            }).Select(r => r.PoolId + "/" + r.EntryId));
        Report("unique_drop_levels", data.UniqueDropLevelsOrEmpty.Values.Where(r => !KnownUnique(r.Name)).Select(r => r.Name));
        if (_uniqueWeightProvider.HasTable)
            Report("unique_weights", _uniqueWeightProvider.Names.Where(n => !KnownUnique(n)));
    }

    DropContext NormalizeContext(DropContext? context, DropSourceMask defaultSource, MonsterRarity? rarity = null,
        bool isBoss = false, string? areaId = null)
    {
        if (context is { } c)
        {
            return c with
            {
                AreaId = string.IsNullOrEmpty(c.AreaId) ? areaId : c.AreaId,
                LeagueId = string.IsNullOrEmpty(c.LeagueId) ? _leagueId : c.LeagueId,
                HardMode = c.HardMode || hardMode,
            };
        }
        return new DropContext(defaultSource, rarity, isBoss, null, areaId, null, _leagueId, hardMode);
    }

    IReadOnlySet<string>? AreaTagsOf(in DropContext context) =>
        context.AreaTags ?? (string.IsNullOrEmpty(context.AreaId) ? null : _worldAreaTags.GetValueOrDefault(context.AreaId));

    // Indexed drop_card_areas and drop_card_sources snapshot (rebuilt only when DropDataProvider replaces its snapshot).
    // Campaign rows (min_map_tier == 0) are keyed strictly by WorldAreas.Id so Part 1/Part 2 shared area names
    // never collide; Atlas map rows (min_map_tier >= 1) resolve by area_id, area_name, or WorldAreas.Id -> Name.
    // Boss-only and source-exclusive cards are excluded from unscoped generic card rolls; non-global source cards
    // (boss/area/etc.) stay scoped to their own sources rather than leaking into generic map pools.
    sealed record CardAreaIndex(object From,
        Dictionary<string, HashSet<string>> CampaignByAreaId,
        Dictionary<string, List<(string CardId, int MinMapTier)>> MapByAreaKey,
        HashSet<string> MapExclusiveCards,
        HashSet<string> BossExclusiveCards,
        HashSet<string> SourceExclusiveCards,
        Dictionary<string, int> BeyondCards);
    volatile CardAreaIndex? _cardAreaIndex;
    int _minCampaignMapDropLevel = -1;

    public sealed record Drop(Item Item, ItemCatalog.BaseType Type)
    {
        public bool StrandsRolled { get; init; }
    }

    static HashSet<int> DisabledCardRows() => !ClientTables.Has("CurrencyItems") ? []
        : [.. ClientTables.Table("CurrencyItems")
            .Where(row => string.Equals(row.Text("Description"), "Disabled", StringComparison.OrdinalIgnoreCase))
            .Select(row => row.IntOrNull("BaseItemTypesKey")).OfType<int>()];

    static HashSet<string> DisabledCategoryIds(DropDataProvider.Snapshot snapshot, string category)
    {
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ((cat, itemId), row) in snapshot.ItemWeights)
            if (cat == category && !row.Enabled) disabled.Add(itemId);
        return disabled;
    }

    static List<ItemCatalog.BaseType> LoadCards(ItemCatalog catalog, HashSet<int> disabledCards, HashSet<string> disabledCardIds)
    {
        var list = new List<ItemCatalog.BaseType>();
        foreach (var t in catalog.All)
            if (t.Class == "DivinationCard" && t.Supported && !string.IsNullOrEmpty(t.Name)
                && !disabledCards.Contains(t.Row) && !disabledCardIds.Contains(t.Id))
                list.Add(t);
        return list;
    }

    static Dictionary<string, HashSet<string>> LoadWorldAreaTags()
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (!ClientTables.Has("WorldAreas") || !ClientTables.Has("Tags")) return result;
        var tagNames = ClientTables.Table("Tags").ToDictionary(r => r.Index, r => r.Text("Id") ?? "");
        foreach (var area in ClientTables.Table("WorldAreas"))
        {
            if (area.TextOrNull("Id") is not { Length: > 0 } areaId) continue;
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int k in area.Ints("AreaTypeTags"))
                if (tagNames.TryGetValue(k, out var t) && t.Length > 0) tags.Add(t);
            foreach (int k in area.Ints("Tags"))
                if (tagNames.TryGetValue(k, out var t) && t.Length > 0) tags.Add(t);
            if (area.Bool("IsMapArea")) tags.Add("map");
            if (area.Bool("IsUniqueMapArea")) tags.Add("unique_map");
            if (tags.Count > 0) result[areaId] = tags;
        }
        return result;
    }

    static Dictionary<string, string> LoadMapWorldAreaNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!ClientTables.Has("WorldAreas")) return map;
        foreach (var row in ClientTables.Table("WorldAreas"))
            if ((row.Bool("IsMapArea") || row.Bool("IsUniqueMapArea"))
                && row.TextOrNull("Id") is { Length: > 0 } id
                && row.TextOrNull("Name") is { Length: > 0 } name)
                map.TryAdd(id, name);
        return map;
    }

    CardAreaIndex GetCardAreaIndex(DropDataProvider.Snapshot snapshot)
    {
        var current = _cardAreaIndex;
        if (current is not null && ReferenceEquals(current.From, snapshot)) return current;
        var campaign = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var mapAreas = new Dictionary<string, List<(string CardId, int MinMapTier)>>(StringComparer.OrdinalIgnoreCase);
        var mapExclusive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bossExclusive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceExclusive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var beyond = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void AddMap(string key, string cardId, int minTier)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!mapAreas.TryGetValue(key, out var list)) mapAreas[key] = list = [];
            list.Add((cardId, minTier));
        }
        foreach (var row in snapshot.CardAreas.Values)
        {
            if (row.MinMapTier == 0)
            {
                if (string.IsNullOrEmpty(row.AreaId)) continue;
                if (!campaign.TryGetValue(row.AreaId, out var set)) campaign[row.AreaId] = set = new(StringComparer.OrdinalIgnoreCase);
                set.Add(row.CardId);
            }
            else
            {
                mapExclusive.Add(row.CardId);
                AddMap(row.AreaId, row.CardId, row.MinMapTier);
                if (!row.AreaName.Equals(row.AreaId, StringComparison.OrdinalIgnoreCase))
                    AddMap(row.AreaName, row.CardId, row.MinMapTier);
            }
        }
        foreach (var row in snapshot.CardSources.Values)
        {
            if (string.IsNullOrEmpty(row.CardId)) continue;
            if (row.SourceKind.Equals("boss", StringComparison.OrdinalIgnoreCase))
                bossExclusive.Add(row.CardId);
            if (row.SourceKind.Equals("area", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(row.SourceId))
            {
                mapExclusive.Add(row.CardId);
                AddMap(row.SourceId, row.CardId, 1);
            }
            if (row.SourceKind.Equals("league", StringComparison.OrdinalIgnoreCase)
                && row.SourceId.Equals("Beyond", StringComparison.OrdinalIgnoreCase))
                beyond[row.CardId] = row.DropLevel;
            if (!(row.SourceKind.Equals("league", StringComparison.OrdinalIgnoreCase)
                && row.SourceId.Equals("GlobalMaps", StringComparison.OrdinalIgnoreCase)))
                sourceExclusive.Add(row.CardId);
        }
        _cardAreaIndex = current = new(snapshot, campaign, mapAreas, mapExclusive, bossExclusive, sourceExclusive, beyond);
        return current;
    }

    bool HasCampaignCards(PoolState state, string areaId, int level, in DropContext context)
    {
        if (GetCardAreaIndex(state.DropData).CampaignByAreaId.ContainsKey(areaId)) return true;
        if (state.CardOverlays.Count == 0) return false;
        var tags = AreaTagsOf(context);
        for (int i = 0; i < state.CardOverlays.Count; i++)
        {
            var ov = state.CardOverlays[i];
            if (ov.BaseType is { } bt && Allowed(bt, level) && ov.Entry.Matches(level, context, tags))
                return true;
        }
        return false;
    }

    /// <summary>A random divination card excluding disabled and boss-only cards. When the published card weights cover
    /// cards at this level, the pick follows them; otherwise it is uniform among eligible cards.</summary>
    public Drop? Card(Random rng, int level = 0) => Card(rng, level, areaId: null, mapTier: 0);

    /// <summary>A divination card filtered by area and map tier through <c>drop_card_areas</c> when <paramref name="areaId"/>
    /// is supplied. Campaign areas (<paramref name="mapTier"/> == 0) match strictly by <c>WorldAreas.Id</c> against
    /// <c>min_map_tier = 0</c> rows; maps combine tier-eligible area cards (<c>area_id</c>, <c>area_name</c>,
    /// <c>WorldAreas.Id</c> → <c>Name</c>, or without trailing " Map") with global non-boss cards so area-specific
    /// MLE weights are not renormalized to 100%. Disabled and boss-only cards are always excluded.</summary>
    public Drop? Card(Random rng, int level, string? areaId, int mapTier, DropWeights? factors = null, DropContext? context = null)
        => Card(rng, level, areaId, mapTier, factors, context, secondaryArea: null);

    public Drop? Card(Random rng, int level, string? areaId, int mapTier, DropWeights? factors, DropContext? context,
        string? secondaryArea, bool regionalOnly = false) =>
        AreaCard(rng, level, areaId, mapTier, factors, context, secondaryArea, regionalOnly, picks: 1);

    Drop? AreaCard(Random rng, int level, string? areaId, int mapTier, DropWeights? factors, DropContext? context,
        string? secondaryArea, bool regionalOnly, double picks)
    {
        if (regionalOnly && (mapTier <= 0 || string.IsNullOrEmpty(areaId))) return null;
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill, areaId: areaId);
        if (!string.IsNullOrEmpty(areaId))
        {
            var index = GetCardAreaIndex(state.DropData);
            if (mapTier <= 0)
            {
                index.CampaignByAreaId.TryGetValue(areaId, out var allowedIds);
                var overlayCards = MatchingOverlays(state.CardOverlays, level, ctx);
                if ((allowedIds is null || allowedIds.Count == 0) && overlayCards.Count == 0)
                    return null;
                var matched = allowedIds is { Count: > 0 }
                    ? state.Cards.Where(t => Allowed(t, level) && (allowedIds.Contains(t.Name) || allowedIds.Contains(t.Id))).ToList()
                    : [];
                return PickCategory(state, matched, "card", level, rng, factors, overlayCards, picks) is { } picked
                    ? new Drop(ItemCatalog.Create(picked.Type) with { StackSize = ClampStack(picked.Type, picked.StackSize) }, picked.Type)
                    : null;
            }
            if (index.MapByAreaKey.Count > 0 || index.BossExclusiveCards.Count > 0 || index.SourceExclusiveCards.Count > 0)
            {
                HashSet<string>? areaAllowed = null;
                void Include(string source)
                {
                    if (ResolveMapCardRows(index, source) is not { Count: > 0 } areaRows) return;
                    areaAllowed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (cardId, minTier) in areaRows)
                        if (mapTier >= minTier) areaAllowed.Add(cardId);
                }
                Include(areaId);
                if (!string.IsNullOrEmpty(secondaryArea)) Include(secondaryArea);
                static bool InSet(HashSet<string> set, ItemCatalog.BaseType t) => set.Contains(t.Name) || set.Contains(t.Id);
                bool beyondKill = IsBeyondCardKill(ctx);
                var pool = state.Cards.Where(t => Allowed(t, level) && !InSet(index.BossExclusiveCards, t) && (
                    areaAllowed is not null && InSet(areaAllowed, t)
                    || !regionalOnly && beyondKill && MatchesBeyondCard(index, t, level)
                    || !regionalOnly && !t.Tags.Contains("boss_drop_card") && !InSet(index.MapExclusiveCards, t)
                        && !InSet(index.SourceExclusiveCards, t))).ToList();
                var overlayCards = regionalOnly ? [] : MatchingOverlays(state.CardOverlays, level, ctx);
                if (pool.Count > 0 || overlayCards.Count > 0 || regionalOnly || !string.IsNullOrEmpty(secondaryArea))
                    return PickCategory(state, pool, "card", level, rng, factors, overlayCards, picks) is { } picked
                        ? new Drop(ItemCatalog.Create(picked.Type) with { StackSize = ClampStack(picked.Type, picked.StackSize) }, picked.Type)
                        : null;
            }
        }
        return regionalOnly ? null : GenericCard(rng, level, factors, context, requiredTag: null, picks);
    }

    /// <param name="factors">A mod's factor per card (<see cref="DropWeights.Item"/>) on its published or uniform weight.</param>
    public Drop? Card(Random rng, int level, DropWeights? factors) => Card(rng, level, factors, context: null);

    public Drop? Card(Random rng, int level, DropWeights? factors, DropContext? context) =>
        Card(rng, level, factors, context, requiredTag: null);

    public Drop? Card(Random rng, int level, DropWeights? factors, DropContext? context, string? requiredTag) =>
        GenericCard(rng, level, factors, context, requiredTag, picks: 1);

    Drop? GenericCard(Random rng, int level, DropWeights? factors, DropContext? context, string? requiredTag, double picks)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        var overlayCards = MatchingOverlays(state.CardOverlays, level, ctx);
        var pool = state.GenericCards;
        if (IsBeyondCardKill(ctx))
        {
            var index = GetCardAreaIndex(state.DropData);
            pool = [.. pool, .. state.Cards.Where(t => MatchesBeyondCard(index, t, level))];
        }
        if (requiredTag is not null)
        {
            pool = pool.Where(card => card.Tags.Contains(requiredTag)).ToList();
            overlayCards = overlayCards.Where(entry => entry.BaseType?.Tags.Contains(requiredTag) == true).ToList();
        }
        return PickCategory(state, pool, "card", level, rng, factors, overlayCards, picks) is { } picked
            ? new Drop(ItemCatalog.Create(picked.Type) with { StackSize = ClampStack(picked.Type, picked.StackSize) }, picked.Type)
            : null;
    }

    static bool IsBeyondCardKill(in DropContext context) => context.Source == DropSourceMask.MonsterKill
        && context.MonsterVarietyId?.StartsWith("Metadata/Monsters/LeagueHellscape/", StringComparison.Ordinal) == true;

    static bool MatchesBeyondCard(CardAreaIndex index, ItemCatalog.BaseType card, int level) =>
        (index.BeyondCards.TryGetValue(card.Id, out int required) || index.BeyondCards.TryGetValue(card.Name, out required))
        && (level <= 0 || level >= required);

    List<(string CardId, int MinMapTier)>? ResolveMapCardRows(CardAreaIndex index, string areaId)
    {
        if (index.MapByAreaKey.TryGetValue(areaId, out var rows)) return rows;
        const string mapSuffix = " Map";
        if (areaId.EndsWith(mapSuffix, StringComparison.OrdinalIgnoreCase)
            && index.MapByAreaKey.TryGetValue(areaId[..^mapSuffix.Length], out rows))
            return rows;
        if (_mapWorldAreaNames.TryGetValue(areaId, out string? worldName))
        {
            if (index.MapByAreaKey.TryGetValue(worldName, out rows)) return rows;
            if (worldName.EndsWith(mapSuffix, StringComparison.OrdinalIgnoreCase)
                && index.MapByAreaKey.TryGetValue(worldName[..^mapSuffix.Length], out rows))
                return rows;
        }
        return null;
    }

    /// <summary>Published weight for any <c>drop_item_weights</c> category and item Id (0 if absent or disabled).</summary>
    public double PublishedCategoryWeight(string category, string itemId)
    {
        var state = CurrentState();
        if (category == "card") return state.CardWeights.GetValueOrDefault(itemId);
        if (category == "scarab") return state.ScarabWeights.GetValueOrDefault(itemId);
        return state.DropData.ItemWeights.TryGetValue((category, itemId), out var row) && row.Enabled && row.Weight > 0
            ? row.Weight
            : 0;
    }

    /// <summary>Rolls a weighted item from any <c>drop_reward_pools</c> pool (e.g. <c>blight_oils</c>,
    /// <c>delve_resonators</c>, <c>ritual_omens</c>, <c>beyond_tainted_currency</c>) honoring <c>min_level</c> and
    /// <c>min_stack..max_stack</c>.</summary>
    public Drop? RewardPoolDrop(string poolId, int level, Random rng, Func<ItemCatalog.BaseType, bool>? accepts = null)
    {
        var data = _dropDataProvider.Current;
        if (!data.RewardPoolsOrEmpty.TryGetValue(poolId, out var rows) || rows.Count == 0) return null;
        int clamped = Math.Clamp(level, 1, 100);
        double total = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (!r.Enabled || r.Weight <= 0 || r.MinLevel > clamped) continue;
            if (catalog.Find(r.EntryId) is not { Supported: true } bt || !Allowed(bt, clamped)) continue;
            if (accepts is not null && !accepts(bt)) continue;
            total += r.Weight;
        }
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        (GameDataStore.RewardPoolRow Row, ItemCatalog.BaseType Type)? chosen = null;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (!r.Enabled || r.Weight <= 0 || r.MinLevel > clamped) continue;
            if (catalog.Find(r.EntryId) is not { Supported: true } bt || !Allowed(bt, clamped)) continue;
            if (accepts is not null && !accepts(bt)) continue;
            chosen = (r, bt);
            if (pick < r.Weight) break;
            pick -= r.Weight;
        }
        if (chosen is not { } hit) return null;
        int count = hit.Row.MaxStack > hit.Row.MinStack ? rng.Next(hit.Row.MinStack, hit.Row.MaxStack + 1) : hit.Row.MinStack;
        ushort stack = ClampStack(hit.Type, (ushort)Math.Clamp(count, 1, ushort.MaxValue));
        return new Drop(ItemCatalog.Create(hit.Type) with { StackSize = stack, ItemLevel = (byte)clamped }, hit.Type);
    }

    /// <summary>All active droppable scarab base types (from Scarabs.dat, excluding retired legacy scarabs).</summary>
    public IReadOnlyList<ItemCatalog.BaseType> ActiveScarabs => CurrentState().Scarabs;

    /// <summary>The published weights for a category, by BaseItemTypes Id. Empty when the database has not been seeded.</summary>
    static Dictionary<string, double> PublishedWeights(DropDataProvider.Snapshot snapshot, string category) =>
        snapshot.ItemWeights
            .Where(row => row.Key.Category == category && row.Value is { Enabled: true, Weight: > 0 })
            .ToDictionary(row => row.Key.ItemId, row => row.Value.Weight, StringComparer.Ordinal);

    IReadOnlyList<ResolvedOverlayEntry> MatchingOverlays(IReadOnlyList<ResolvedOverlayEntry> overlays, int level, in DropContext context)
    {
        if (overlays.Count == 0) return [];
        var tags = AreaTagsOf(context);
        List<ResolvedOverlayEntry>? hits = null;
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            if (ov.BaseType is { } bt && !Allowed(bt, level)) continue;
            if (!ov.Entry.Matches(level, context, tags)) continue;
            (hits ??= []).Add(ov);
        }
        return (IReadOnlyList<ResolvedOverlayEntry>?)hits ?? [];
    }

    static ushort ClampStack(ItemCatalog.BaseType type, ushort stackSize) =>
        (ushort)Math.Clamp(stackSize == 0 ? 1 : stackSize, 1, Math.Max(1, (int)type.MaxStack));

    static int BinarySearchCum(double[] cum, double pick)
    {
        int lo = 0, hi = cum.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (pick < cum[mid]) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    static CachedWeightedBases BuildWeightedBases(List<ItemCatalog.BaseType> types, Dictionary<string, double> weights, int level,
        string category, DropDataDiagnostics diag)
    {
        if (weights.Count > 0)
        {
            var items = new List<ItemCatalog.BaseType>();
            var cum = new List<double>();
            double sum = 0, maxW = 0;
            bool anyPublished = false;
            for (int i = 0; i < types.Count; i++)
            {
                var t = types[i];
                if (!Allowed(t, level) || !weights.TryGetValue(t.Id, out double w)) continue;
                anyPublished = true;
                if (!(w > 0) || !double.IsFinite(w)) continue;
                if (w > maxW) maxW = w;
                sum += w;
                items.Add(t);
                cum.Add(sum);
            }
            if (anyPublished)
            {
                if (!double.IsFinite(sum) && maxW > 0)
                {
                    sum = 0;
                    for (int i = 0; i < items.Count; i++)
                    {
                        sum += weights[items[i].Id] / maxW;
                        cum[i] = sum;
                    }
                    if (!double.IsFinite(sum)) return new([.. items], null, 0, IsUniform: false);
                }
                return new([.. items], [.. cum], sum, IsUniform: false);
            }
            diag.Fallback(category, level, "no published weight covers an eligible type");
        }
        var pool = Droppable(types, level);
        return new([.. pool], null, pool.Count, IsUniform: true);
    }

    static (ItemCatalog.BaseType Type, ushort StackSize)? PickFromCachedWeighted(CachedWeightedBases table, Random rng)
    {
        if (table.Items.Length == 0) return null;
        if (table.IsUniform) return (table.Items[rng.Next(table.Items.Length)], (ushort)1);
        if (table.Total <= 0 || !double.IsFinite(table.Total)) return null;
        return (table.Items[BinarySearchCum(table.CumWeights!, rng.NextDouble() * table.Total)], (ushort)1);
    }

    /// <summary>One of the types, by the published weights when they cover one whose DropLevel the level meets, else
    /// uniformly; either weight times the type's factor in <paramref name="factors"/>. Null when none can drop.</summary>
    static (ItemCatalog.BaseType Type, ushort StackSize)? PickCategory(
        PoolState state, List<ItemCatalog.BaseType> types, string category, int level, Random rng, DropWeights? factors,
        IReadOnlyList<ResolvedOverlayEntry> overlays, double picks = 1)
    {
        var weights = category == "card" ? state.CardWeights : state.ScarabWeights;
        if (picks != 1)
        {
            bool published = weights.Count > 0 && types.Any(t => weights.ContainsKey(t.Id) && Allowed(t, level));
            var ranked = new List<((ItemCatalog.BaseType Type, ushort StackSize) Value, double BaseWeight, double Weight)>();
            foreach (var t in types)
                if (Allowed(t, level) && (published ? weights.GetValueOrDefault(t.Id) : 1) is > 0 and var w)
                    ranked.Add(((t, (ushort)1), w, w * (factors?.Item(t.Id) ?? 1)));
            foreach (var ov in overlays)
                if (ov is { BaseType: { } bt, Entry.Weight: > 0 })
                    ranked.Add(((bt, ov.Entry.StackSize), ov.Entry.Weight, ov.Entry.Weight * (factors?.Item(bt.Id) ?? 1)));
            return PickRarest(ranked, picks, rng);
        }
        if (overlays.Count == 0 && (factors is not { Items.Count: > 0 }))
        {
            if (ReferenceEquals(types, state.GenericCards))
            {
                var cached = state.Caches.GenericCards.GetOrAdd(level, static (lvl, s) =>
                    BuildWeightedBases(s.GenericCards, s.CardWeights, lvl, "card", s.Diag), state);
                return PickFromCachedWeighted(cached, rng);
            }
            if (ReferenceEquals(types, state.Scarabs))
            {
                var cached = state.Caches.Scarabs.GetOrAdd(level, static (lvl, s) =>
                    BuildWeightedBases(s.Scarabs, s.ScarabWeights, lvl, "scarab", s.Diag), state);
                return PickFromCachedWeighted(cached, rng);
            }
        }
        if (overlays.Count == 0)
        {
            if (weights.Count > 0)
            {
                double total = 0;
                int eligible = 0;
                for (int i = 0; i < types.Count; i++)
                {
                    var t = types[i];
                    if (!Allowed(t, level) || !weights.TryGetValue(t.Id, out double w)) continue;
                    eligible++;
                    double scaled = w * (factors?.Item(t.Id) ?? 1);
                    if (scaled > 0 && double.IsFinite(scaled)) total += scaled;
                }
                if (eligible > 0)
                {
                    if (total <= 0) return null;
                    double pick = rng.NextDouble() * total;
                    ItemCatalog.BaseType? last = null;
                    for (int i = 0; i < types.Count; i++)
                    {
                        var t = types[i];
                        if (!Allowed(t, level) || !weights.TryGetValue(t.Id, out double w)) continue;
                        double scaled = w * (factors?.Item(t.Id) ?? 1);
                        if (!(scaled > 0) || !double.IsFinite(scaled)) continue;
                        last = t;
                        if (pick < scaled) return (t, (ushort)1);
                        pick -= scaled;
                    }
                    return last is null ? null : (last, (ushort)1);
                }
                state.Diag.Fallback(category, level, "no published weight covers an eligible type");
            }
            var pool = Droppable(types, level);
            if (pool.Count == 0) return null;
            var chosen = factors is { Items.Count: > 0 }
                ? Pick(pool.Select(t => (Value: t, Weight: factors.Item(t.Id))).ToList(), rng)
                : pool[rng.Next(pool.Count)];
            return chosen is null ? null : (chosen, (ushort)1);
        }

        var combined = new List<((ItemCatalog.BaseType Type, ushort StackSize) Value, double Weight)>();
        bool usePublished = weights.Count > 0 && types.Any(t => weights.ContainsKey(t.Id) && Allowed(t, level));
        if (usePublished)
        {
            foreach (var t in types)
                if (weights.TryGetValue(t.Id, out double w) && Allowed(t, level))
                {
                    double scaled = w * (factors?.Item(t.Id) ?? 1);
                    if (scaled > 0) combined.Add(((t, (ushort)1), scaled));
                }
        }
        else
        {
            if (weights.Count > 0) state.Diag.Fallback(category, level, "no published weight covers an eligible type");
            foreach (var t in Droppable(types, level))
            {
                double scaled = factors?.Item(t.Id) ?? 1;
                if (scaled > 0) combined.Add(((t, (ushort)1), scaled));
            }
        }
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            if (ov.BaseType is not { } bt || ov.Entry.Weight <= 0) continue;
            double scaled = ov.Entry.Weight * (factors?.Item(bt.Id) ?? 1);
            if (scaled > 0) combined.Add(((bt, ov.Entry.StackSize), scaled));
        }
        return PickStruct(combined, rng);
    }

    static bool Allowed(ItemCatalog.BaseType type, int level) => level <= 0 || type.DropLevel <= level;

    static List<ItemCatalog.BaseType> Droppable(List<ItemCatalog.BaseType> types, int level) =>
        level <= 0 ? types : types.Where(t => Allowed(t, level)).ToList();

    // Each scarab's BaseItemTypes row → its type's MoreLikely and DisableDrops stat keys (Scarabs.Items, ScarabTypes).
    readonly Dictionary<int, (uint MoreLikely, uint Disable)> _scarabTypeStats;

    static Dictionary<int, (uint MoreLikely, uint Disable)> LoadScarabTypeStats()
    {
        var result = new Dictionary<int, (uint, uint)>();
        if (!ClientTables.Has("Scarabs") || !ClientTables.Has("ScarabTypes") || !ClientTables.Has("Stats")) return result;
        var types = ClientTables.Table("ScarabTypes").ToArray();
        var stats = ClientTables.Table("Stats");
        uint Key(int? row) => row is int r && stats.Row(r) is { } s && s.Text("Id") is { Length: > 0 } id ? Stat.Of(id) : 0;
        foreach (var row in ClientTables.Table("Scarabs"))
            if (row.IntOrNull("Type") is int t && t >= 0 && t < types.Length)
                foreach (int item in row.Ints("Items"))
                    result.TryAdd(item, (Key(types[t].IntOrNull("MoreLikely")), Key(types[t].IntOrNull("DisableDrops"))));
        return result;
    }

    /// <summary>The weight factor of each scarab the area's stats change (absent: 1).</summary>
    Dictionary<int, double> ScarabFactors(MapMods mods)
    {
        var factors = new Dictionary<int, double>();
        foreach (var (row, (more, disable)) in _scarabTypeStats)
        {
            if (disable != 0 && mods.Get(disable) != 0) factors[row] = 0;
            else if (more != 0 && mods.Get(more) is int x and not 0) factors[row] = Math.Max(0, 100 + x) / 100.0;
        }
        return factors;
    }

    static HashSet<int> DisabledHardModeScarabRows() => !ClientTables.Has("CurrencyItems") ? []
        : [.. ClientTables.Table("CurrencyItems")
            .Where(row => (row.Text("DescriptionHardmode") ?? "").Contains("DISABLED", StringComparison.OrdinalIgnoreCase))
            .Select(row => row.IntOrNull("BaseItemTypesKey")).OfType<int>()];

    static List<ItemCatalog.BaseType> LoadScarabs(ItemCatalog catalog, Func<ItemCatalog.BaseType, bool> allowed)
    {
        var list = new List<ItemCatalog.BaseType>();
        var seen = new HashSet<int>();
        if (ClientTables.Has("Scarabs"))
        {
            foreach (var row in ClientTables.Table("Scarabs"))
                foreach (int n in row.Ints("Items"))
                {
                    if (!seen.Add(n)) continue;
                    if (catalog.Row(n) is { Supported: true } type && allowed(type)) list.Add(type);
                }
        }
        if (seen.Count == 0)
        {
            foreach (var t in catalog.All)
                if (t.Class == "MapFragment" && t.Id.Contains("/Scarabs/", StringComparison.Ordinal) && t.Supported
                    && seen.Add(t.Row) && allowed(t))
                    list.Add(t);
        }
        return list;
    }

    /// <summary>A random scarab. When the published scarab weights cover scarabs at this level, the pick follows them;
    /// otherwise it is uniform among the client's scarabs. <paramref name="level"/> 0 skips the DropLevel gate.</summary>
    public Drop? Scarab(Random rng, int level = 0) => Scarab(rng, level, null);

    /// <summary>A random scarab, with the area's scarab-type stats (ScarabTypes): its <c>MoreLikely</c> stat (the Atlas
    /// "Carapaces" notables, <c>map_&lt;type&gt;_scarab_more_likely_%</c>: "Scarabs found in your Maps are X% more likely to be
    /// &lt;type&gt; Scarabs") multiplies the type's weight by (100 + X)%, and its <c>DisableDrops</c> stat drops none of it.</summary>
    public Drop? Scarab(Random rng, int level, MapMods? mods) => Scarab(rng, level, mods, null);

    /// <param name="factors">A mod's factor per scarab (<see cref="DropWeights.Item"/>), on top of the area's.</param>
    public Drop? Scarab(Random rng, int level, MapMods? mods, DropWeights? factors) => Scarab(rng, level, mods, factors, context: null);

    public Drop? Scarab(Random rng, int level, MapMods? mods, DropWeights? factors, DropContext? context,
        double rarityExponent = 1.0)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        var overlayScarabs = MatchingOverlays(state.ScarabOverlays, level, ctx);
        bool useRarityExp = double.IsFinite(rarityExponent) && rarityExponent > 0 && Math.Abs(rarityExponent - 1.0) > 1e-6;
        var areaFactors = mods is not null ? ScarabFactors(mods) : null;
        if ((areaFactors is { Count: > 0 }) || useRarityExp)
        {
            var weights = state.ScarabWeights;
            var pool = Droppable(state.Scarabs, level);
            bool published = weights.Count > 0 && pool.Any(t => weights.ContainsKey(t.Id));
            var favoured = new List<((ItemCatalog.BaseType Type, ushort StackSize) Value, double Weight)>();
            foreach (var t in pool)
            {
                if (published && !weights.ContainsKey(t.Id)) continue;
                double baseW = published ? weights[t.Id] : 1.0;
                if (useRarityExp && baseW > 0) baseW = Math.Pow(baseW, rarityExponent);
                double w = baseW * (areaFactors?.GetValueOrDefault(t.Row, 1.0) ?? 1.0) * (factors?.Item(t.Id) ?? 1.0);
                if (w > 0) favoured.Add(((t, (ushort)1), w));
            }
            for (int i = 0; i < overlayScarabs.Count; i++)
            {
                var ov = overlayScarabs[i];
                if (ov.BaseType is not { } bt || ov.Entry.Weight <= 0) continue;
                double w = ov.Entry.Weight * (areaFactors?.GetValueOrDefault(bt.Row, 1.0) ?? 1.0) * (factors?.Item(bt.Id) ?? 1.0);
                if (w > 0) favoured.Add(((bt, ov.Entry.StackSize), w));
            }
            return PickStruct(favoured, rng) is { } picked
                ? new Drop(ItemCatalog.Create(picked.Type) with { StackSize = ClampStack(picked.Type, picked.StackSize) }, picked.Type)
                : null;
        }
        return PickCategory(state, state.Scarabs, "scarab", level, rng, factors, overlayScarabs) is { } chosen
            ? new Drop(ItemCatalog.Create(chosen.Type) with { StackSize = ClampStack(chosen.Type, chosen.StackSize) }, chosen.Type)
            : null;
    }

    /// <summary>A weighted scarab matching <paramref name="filter"/> (e.g. a scarab family for Strongboxes or Atlas boss
    /// master drops), using published MLE weights rather than uniform picks.</summary>
    public Drop? ScarabByFilter(Random rng, int level, Func<ItemCatalog.BaseType, bool> filter, MapMods? mods = null,
        DropContext? context = null)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        var weights = state.ScarabWeights;
        var scarabs = state.Scarabs;
        var areaFactors = mods is not null ? ScarabFactors(mods) : null;
        var overlayScarabs = MatchingOverlays(state.ScarabOverlays, level, ctx);
        var matching = new List<((ItemCatalog.BaseType Type, ushort StackSize) Value, double Weight)>();
        bool hasPublished = false;
        for (int i = 0; i < scarabs.Count; i++)
        {
            var t = scarabs[i];
            if (!Allowed(t, level) || !filter(t)) continue;
            if (weights.ContainsKey(t.Id)) hasPublished = true;
        }
        for (int i = 0; i < scarabs.Count; i++)
        {
            var t = scarabs[i];
            if (!Allowed(t, level) || !filter(t)) continue;
            if (hasPublished && !weights.ContainsKey(t.Id)) continue;
            double w = (hasPublished ? weights[t.Id] : 1.0) * (areaFactors?.GetValueOrDefault(t.Row, 1.0) ?? 1.0);
            if (w > 0) matching.Add(((t, (ushort)1), w));
        }
        for (int i = 0; i < overlayScarabs.Count; i++)
        {
            var ov = overlayScarabs[i];
            if (ov.BaseType is not { } bt || ov.Entry.Weight <= 0 || !filter(bt)) continue;
            double w = ov.Entry.Weight * (areaFactors?.GetValueOrDefault(bt.Row, 1.0) ?? 1.0);
            if (w > 0) matching.Add(((bt, ov.Entry.StackSize), w));
        }
        return PickStruct(matching, rng) is { } picked
            ? new Drop(ItemCatalog.Create(picked.Type) with { StackSize = ClampStack(picked.Type, picked.StackSize), ItemLevel = (byte)Math.Clamp(level, 1, 100) }, picked.Type)
            : null;
    }

    /// <summary>Extra drops from any MapFragmentMods / map-quality stats: card packs, card/scarab/currency drop chances.
    /// New scarabs that use those stat name patterns are included without an Id list.</summary>
    public IEnumerable<Drop> FromMapMods(MapMods mods, int monsterLevel, MonsterRarity rarity, Random rng, DropContext? context = null)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MapCurrency, rarity);
        if (rarity == MonsterRarity.Magic && mods.PacksDropCards > 0)
        {
            double packShare = mods.PacksDropCards / (PackCardBase.Value + mods.PacksDropCards);
            double plentyChance = Math.Min(1.0, Math.Clamp(SystemSettings.Default.Get("drop_card_chance_pct"), 0, 100) / 100.0 * PackCardScale.Value * packShare);
            if (plentyChance > 0 && rng.NextDouble() < plentyChance && Card(rng, monsterLevel, factors: null, context: ctx) is { } packCard)
                yield return packCard;
        }
        if (mods.CardDropChance > 0 && rng.Next(100) < Math.Clamp(mods.CardDropChance, 0, 80) && Card(rng, monsterLevel, factors: null, context: ctx) is { } card)
            yield return card;
        if (mods.ScarabDropChance > 0 && rng.Next(100) < Math.Clamp(mods.ScarabDropChance, 0, 80) && Scarab(rng, monsterLevel, mods, factors: null, context: ctx) is { } scarab)
            yield return scarab;
        if (mods.CurrencyDropChance > 0 && rng.Next(100) < Math.Clamp(mods.CurrencyDropChance, 0, 80)
            && PickCurrency(state, monsterLevel, rng, factors: null, in ctx) is { } currency)
            yield return new Drop(ItemCatalog.Create(currency.Type) with { StackSize = ClampStack(currency.Type, currency.StackSize) }, currency.Type);
    }

    /// <summary>A reward container's explicit number of rolls, without a monster's quantity or personal/mod multipliers.</summary>
    public IReadOnlyList<Drop> Container(int level, int count, int increasedRarity, Random rng) =>
        Container(level, count, increasedRarity, rng, null, null);

    public IReadOnlyList<Drop> Container(int level, int count, int increasedRarity, Random rng,
        Func<ItemCatalog.BaseType, bool>? accepts) =>
        Container(level, count, increasedRarity, rng, accepts, null);

    public IReadOnlyList<Drop> Container(int level, int count, int increasedRarity, Random rng,
        Func<ItemCatalog.BaseType, bool>? accepts, DropContext? context, double rarityMultiplier = 1.0,
        double uniqueMultiplier = 1.0) =>
        Container(level, count, increasedRarity, rng, accepts, context, out _, rarityMultiplier, uniqueMultiplier);

    /// <summary>As above; <paramref name="regular"/> is how many regular drops came first, before the chance overlays
    /// (fewer than <paramref name="count"/> if the attempts ran out).</summary>
    public IReadOnlyList<Drop> Container(int level, int count, int increasedRarity, Random rng,
        Func<ItemCatalog.BaseType, bool>? accepts, DropContext? context, out int regular, double rarityMultiplier = 1.0,
        double uniqueMultiplier = 1.0) =>
        Container(level, count, increasedRarity, rng, accepts, context, out regular, rarityMultiplier, uniqueMultiplier,
            RarityChances(MonsterRarity.Rare));

    /// <summary>Use the supplied base chances for regular contents only.</summary>
    public IReadOnlyList<Drop> Container(int level, int count, int increasedRarity, Random rng,
        Func<ItemCatalog.BaseType, bool>? accepts, DropContext? context, out int regular, double rarityMultiplier,
        double uniqueMultiplier, Chances baseChances)
    {
        if (count < 0 || count > MaxContainerItems) throw new ArgumentOutOfRangeException(nameof(count));
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.Container);
        int clampedLevel = Math.Clamp(level, 1, 100);
        var chances = KillChances(baseChances, increasedRarity, rarityMultiplier, uniqueMultiplier);
        var result = new List<Drop>();
        for (int attempt = 0; result.Count < count && attempt < count * (accepts is null ? 8 : 256); attempt++)
            if (RollOne(state, clampedLevel, clampedLevel, chances, rng, in ctx, inMap: clampedLevel >= 68, acceptsUniqueBase: accepts) is { } drop
                && (accepts is null || accepts(drop.Type))) result.Add(drop);
        regular = result.Count;
        if (state.GeneralOverlays.Count == 0 && state.UniqueOverlays.Count == 0 && state.BossOverlays.Count == 0) return result;
        // Independent bonus drops retain the default container table, just like RollSourceExtras.
        if (baseChances != RarityChances(MonsterRarity.Rare))
            chances = KillChances(MonsterRarity.Rare, increasedRarity, rarityMultiplier, uniqueMultiplier);
        AppendChanceOverlays(state, result, clampedLevel, clampedLevel, chances, rng, ctx, quantity: 1.0, accepts);
        return result;
    }

    /// <summary>Evaluates independent-chance (<see cref="DropPoolEntry.Chance"/>) overlays matching <paramref name="context"/>
    /// for callers that roll specialized container or strongbox tables directly.</summary>
    public IReadOnlyList<Drop> RollSourceExtras(int level, Random rng, DropContext context, int increasedRarity = 0,
        double rarityMultiplier = 1, Func<ItemCatalog.BaseType, bool>? accepts = null)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, context.Source);
        int clampedLevel = Math.Clamp(level, 1, 100);
        var chances = KillChances(MonsterRarity.Rare, increasedRarity, rarityMultiplier);
        var result = new List<Drop>();
        AppendChanceOverlays(state, result, clampedLevel, clampedLevel, chances, rng, ctx, quantity: 1.0, accepts);
        return result;
    }

    /// <summary>The items a monster of this level and rarity drops (possibly none). The quantity multiplier scales how
    /// many: each of the monster's rolls happens floor(multiplier) times, and once more with the fraction's chance (below
    /// 1, that chance alone: HardMode's 0.2). The rarity multiplier scales every rarity chance, as increased rarity does.
    /// In a map (<paramref name="mapTier"/> &gt; 0) the kill also rolls the base card and scarab chances from
    /// <c>drop_card_chance_pct</c>/<c>drop_scarab_chance_pct</c>, scaled by the quantity multiplier. In campaign areas
    /// with <c>drop_card_areas</c> entries, rolls <c>drop_campaign_card_chance_pct</c>.</summary>
    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity = 0,
        double quantityMultiplier = 1, double rarityMultiplier = 1, int mapTier = 0) =>
        Roll(monsterLevel, rarity, rng, increasedRarity, quantityMultiplier, rarityMultiplier, mapTier, null);

    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double quantityMultiplier, double rarityMultiplier, int mapTier, MapMods? mods, double scarabQuantity = 1) =>
        Roll(monsterLevel, rarity, rng, increasedRarity, quantityMultiplier, rarityMultiplier, mapTier, mods, scarabQuantity, weights: null);

    /// <param name="mods">The map's stats, for its scarab-type weights (<see cref="Scarab(Random, int, MapMods?)"/>).</param>
    /// <param name="weights">The mods' factors on the kinds, the map's base card and scarab chances and single types
    /// (<see cref="DropRoll.Weights"/>); null for none.</param>
    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double quantityMultiplier, double rarityMultiplier, int mapTier, MapMods? mods, double scarabQuantity,
        DropWeights? weights) =>
        Roll(monsterLevel, rarity, rng, increasedRarity, quantityMultiplier, rarityMultiplier, mapTier, mods, areaId: null, scarabQuantity: scarabQuantity, weights: weights);

    /// <param name="mods">The map's stats, for its scarab-type weights (<see cref="Scarab(Random, int, MapMods?)"/>).</param>
    /// <param name="areaId">Current world area id or map name for <c>drop_card_areas</c> filtering.</param>
    /// <param name="characterLevel">Killing character's level for currency/card drop penalty (optional).</param>
    /// <param name="areaLevel">Current area level for currency/card drop penalty (defaults to <paramref name="monsterLevel"/>).</param>
    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double quantityMultiplier, double rarityMultiplier, int mapTier, MapMods? mods, string? areaId,
        double scarabQuantity = 1, int? characterLevel = null, int? areaLevel = null, DropWeights? weights = null,
        DropContext? context = null) =>
        Roll(monsterLevel, rarity, rng, increasedRarity, quantityMultiplier, rarityMultiplier, mapTier, mods, areaId,
            scarabQuantity, characterLevel, areaLevel, weights, context, equipmentLevelBonus: 0);

    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double quantityMultiplier, double rarityMultiplier, int mapTier, MapMods? mods, string? areaId,
        double scarabQuantity, int? characterLevel, int? areaLevel, DropWeights? weights, DropContext? context,
        int equipmentLevelBonus, DropCategoryMultipliers? categoryMultipliers = null) =>
        Roll(monsterLevel, rarity, rng, increasedRarity, quantityMultiplier, rarityMultiplier, mapTier, mods, areaId,
            scarabQuantity, characterLevel, areaLevel, weights, context, equipmentLevelBonus, null, categoryMultipliers);

    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double quantityMultiplier, double rarityMultiplier, int mapTier, MapMods? mods, string? areaId,
        double scarabQuantity, int? characterLevel, int? areaLevel, DropWeights? weights, DropContext? context,
        int equipmentLevelBonus, string? secondaryCardArea, DropCategoryMultipliers? categoryMultipliers, bool areaCardPack = false) =>
        Roll(monsterLevel, rarity, rng, increasedRarity, quantityMultiplier, rarityMultiplier, mapTier, mods, areaId,
            scarabQuantity, characterLevel, areaLevel, weights, context, equipmentLevelBonus, secondaryCardArea,
            categoryMultipliers, areaCardPack, rollStrands: null);

    public IReadOnlyList<Drop> Roll(int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double quantityMultiplier, double rarityMultiplier, int mapTier, MapMods? mods, string? areaId,
        double scarabQuantity, int? characterLevel, int? areaLevel, DropWeights? weights, DropContext? context,
        int equipmentLevelBonus, string? secondaryCardArea, DropCategoryMultipliers? categoryMultipliers, bool areaCardPack,
        Func<Random, byte>? rollStrands)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill, rarity, isBoss: false, areaId: areaId);
        var cat = categoryMultipliers ?? DropCategoryMultipliers.Neutral;
        double quantity = double.IsFinite(quantityMultiplier) ? Math.Max(0, quantityMultiplier) : 1;
        int whole = (int)Math.Min(Math.Floor(quantity), int.MaxValue);
        double part = quantity < 1 ? quantity : quantity - Math.Floor(quantity);
        double normalChance = SystemSettings.Default.DropNormalChancePct / 100.0;
        int count = rarity == MonsterRarity.Normal
            ? (rng.NextDouble() < normalChance ? 1 : 0)
            : RollExpectedCount(normalChance * InnateQuantity(rarity), rng);
        double noRarityShare = NoRarityDropShare(rarity);
        double partyUnique = double.IsFinite(cat.PartyUniqueMultiplier) && cat.PartyUniqueMultiplier > 0 ? cat.PartyUniqueMultiplier : 1.0;
        var chances = KillChances(rarity, increasedRarity, rarityMultiplier, partyUnique);
        double dropPenalty = characterLevel is int cl ? DropPenaltyMultiplier(cl, areaLevel ?? monsterLevel) : 1.0;
        int itemLevel = monsterLevel + ItemLevelBonus(rarity);
        double currencyMore = Math.Min(MaxCurrencyScale,
            (double.IsFinite(cat.CurrencyMore) ? Math.Max(0, cat.CurrencyMore) : 1.0) * (weights?.CurrencyMore ?? 1));
        double partyCurrencyRatio = double.IsFinite(cat.PartyCurrencyRatio) && cat.PartyCurrencyRatio > 0 ? cat.PartyCurrencyRatio : 1.0;
        double totalCurrencyScale = Math.Min(MaxCurrencyScale, currencyMore * partyCurrencyRatio);
        // The party's quantity bonus is in `quantity`; the items it does not cover drop at the solo rate again.
        double partyQuantity = double.IsFinite(cat.PartyQuantityFactor) && cat.PartyQuantityFactor > 1.0 ? cat.PartyQuantityFactor : 1.0;
        double partyExcludedKeep = 1.0 / partyQuantity;
        int extraRollsLeft = MaxExtraCurrencyRolls;
        var drops = new List<Drop>();
        for (int i = 0; i < count; i++)
        {
            // No draw for a whole multiplier, so the ordinary 1 rolls exactly as before.
            int times = whole + ((quantity < 1 || part > 0) && rng.NextDouble() < part ? 1 : 0);
            for (int r = 0; r < times; r++)
            {
                if (RollOne(state, monsterLevel, itemLevel, chances, rng, in ctx, inMap: mapTier > 0, dropPenalty: dropPenalty,
                    noRarityShare: noRarityShare,
                    weights: weights, equipmentLevelBonus: equipmentLevelBonus, mods: mods, quantityScale: quantity,
                    rollStrands: rollStrands) is { } d)
                {
                    if (d.Type.Class == "StackableCurrency" && totalCurrencyScale != 1.0)
                    {
                        if (totalCurrencyScale < 1.0)
                        {
                            if (rng.NextDouble() < totalCurrencyScale) drops.Add(d);
                        }
                        else
                        {
                            drops.Add(d);
                            // "More currency" extras are thinned for IgnoreQuantBonus types by the quantity alone; the
                            // party's extras never yield such a type (Cartographer's Chisel, Orb of Horizons).
                            double moreExtra = Math.Max(0.0, currencyMore - 1.0);
                            double partyExtra = Math.Max(0.0, totalCurrencyScale - 1.0 - moreExtra);
                            int moreRolls = (int)Math.Floor(moreExtra) + (rng.NextDouble() < moreExtra - Math.Floor(moreExtra) ? 1 : 0);
                            // Each part rounds up on its own: together they keep to the limit.
                            moreRolls = Math.Min(moreRolls, Math.Min(MaxCurrencyScale - 1, extraRollsLeft));
                            extraRollsLeft -= moreRolls;
                            for (int ex = 0; ex < moreRolls; ex++)
                                if (RollCurrencyDrop(state, monsterLevel, itemLevel, rng, weights, in ctx, mods, quantity, rarityFactor: chances.RarityFactor) is { } extraCur)
                                    drops.Add(extraCur);
                            int partyRolls = partyExtra > 0 ? (int)Math.Floor(partyExtra) + (rng.NextDouble() < partyExtra - Math.Floor(partyExtra) ? 1 : 0) : 0;
                            partyRolls = Math.Min(partyRolls, Math.Min(MaxCurrencyScale - 1 - moreRolls, extraRollsLeft));
                            extraRollsLeft -= partyRolls;
                            for (int ex = 0; ex < partyRolls; ex++)
                                if (RollCurrencyDrop(state, monsterLevel, itemLevel, rng, weights, in ctx, mods, quantity, skipIgnoreQuantBonus: true, rarityFactor: chances.RarityFactor) is { } extraCur)
                                    drops.Add(extraCur);
                        }
                    }
                    else if (partyExcludedKeep >= 1.0 || cat.PartyScaled is not { } scaled || scaled(d) || rng.NextDouble() < partyExcludedKeep)
                    {
                        drops.Add(d);
                    }
                }
            }
        }
        // Scarabs, cards and the global rare drops are items without rarity rolled on their own: the monster's own
        // quantity times the share of such items it still drops (normal 1, magic 3.5, rare 3, unique 5.9).
        double noRarityScale = InnateQuantity(rarity) * noRarityShare;
        double? cardPicksAsked = null;
        double CardPicks() => cardPicksAsked ??= TierPicks(TieredPick.Card, chances.RarityFactor);
        if (mapTier > 0)
        {
            double scarabMore = double.IsFinite(cat.ScarabMore) ? Math.Max(0, cat.ScarabMore) : 1.0;
            double scarabBase = Math.Clamp(SystemSettings.Default.Get("drop_scarab_chance_pct"), 0, 100) / 100.0;
            double scarabQuantityRatio = double.IsFinite(cat.ScarabQuantityRatio) && cat.ScarabQuantityRatio > 0 ? cat.ScarabQuantityRatio : 1.0;
            double scarabExpected = scarabBase * noRarityScale * quantity * scarabQuantityRatio * Math.Max(0, scarabQuantity) * scarabMore * (weights?.Scarabs ?? 1);
            int scarabCount = RollExactCount(scarabExpected, rng);
            for (int s = 0; s < scarabCount; s++)
                if (Scarab(rng, monsterLevel, mods, weights, ctx, cat.ScarabRarityExponent) is { } scarab)
                    drops.Add(scarab with { Item = scarab.Item with { ItemLevel = (byte)Math.Clamp(monsterLevel, 1, 100) } });

            double cardMore = double.IsFinite(cat.CardMore) ? Math.Max(0, cat.CardMore) : 1.0;
            double cardInc = double.IsFinite(cat.CardIncreased) ? Math.Max(0, cat.CardIncreased) : 1.0;
            double cardBase = Math.Clamp(SystemSettings.Default.Get("drop_card_chance_pct"), 0, 100) / 100.0;
            double cardChance = cardBase * noRarityScale * quantity * partyExcludedKeep * dropPenalty * cardMore * (weights?.Cards ?? 1);
            int cardCount = RollExactCount(cardChance * cardInc, rng);
            for (int c = 0; c < cardCount; c++)
                if (AreaCard(rng, monsterLevel, areaId, mapTier, weights, ctx, secondaryCardArea, regionalOnly: false, CardPicks()) is { } card)
                    drops.Add(card);

            if (areaCardPack)
            {
                int extraCards = RollExactCount(cardChance * PackCardScale.Value, rng);
                for (int c = 0; c < extraCards; c++)
                    if (AreaCard(rng, monsterLevel, areaId, mapTier, weights, ctx, secondaryCardArea, regionalOnly: true, CardPicks()) is { } card)
                        drops.Add(card);
            }
        }
        else if (!string.IsNullOrEmpty(areaId) && HasCampaignCards(state, areaId, monsterLevel, in ctx))
        {
            double campaignChance = SystemSettings.Default.DropCampaignCardChancePct / 100.0 * noRarityScale * quantity * partyExcludedKeep * dropPenalty * (weights?.Cards ?? 1);
            int cardCount = RollExactCount(campaignChance, rng);
            for (int c = 0; c < cardCount; c++)
                if (AreaCard(rng, monsterLevel, areaId, mapTier: 0, weights, ctx, secondaryArea: null, regionalOnly: false, CardPicks()) is { } card)
                    drops.Add(card);
        }
        if ((monsterLevel >= DivineVesselDropLevel || mapTier >= 1) && (weights is null || weights.Equipment > 0 || weights.Scarabs > 0)
            && DivineVessel(monsterLevel, rarity, quantity * partyExcludedKeep, rng) is { } vessel)
            drops.Add(vessel);
        // Data-driven global rare drops from world.db drop_currency_sources (source_kind='core', source_id='GlobalRare'):
        // Valdo's Puzzle Box (dl 83), Voidborn Reliquary Key (dl 35), Reflecting Mist (dl 68), Forbidden Tome (dl 68).
        if (weights is null || weights.Equipment > 0)
        {
            var globalRares = state.Pools.GlobalRareDrops;
            for (int i = 0; i < globalRares.Count; i++)
            {
                var gr = globalRares[i];
                if (monsterLevel < gr.DropLevel || gr.Chance <= 0) continue;
                double effChance = Math.Min(1.0, gr.Chance * noRarityScale * quantity * partyExcludedKeep);
                if (effChance > 0 && rng.NextDouble() < effChance)
                    drops.Add(new Drop(ItemCatalog.Create(gr.Type) with { ItemLevel = (byte)Math.Clamp(monsterLevel, 1, 100) }, gr.Type));
            }
        }
        AppendChanceOverlays(state, drops, monsterLevel, itemLevel, chances, rng, ctx, quantity, rollStrands: rollStrands);
        return drops;
    }

    /// <summary>A monster's own item quantity by rarity as a multiplier: the rarity mods' +600% (magic), +1400% (rare)
    /// and +2850% (unique) item quantity (Mods MonsterMagic/MonsterRare/MonsterUnique, 3.29.3 client).</summary>
    public static double InnateQuantity(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 7.0,
        MonsterRarity.Rare => 15.0,
        MonsterRarity.Unique => 29.5,
        _ => 1.0,
    };

    /// <summary>The share of the items that cannot have rarity (currency, skill gems, and by the same rule cards and
    /// scarabs) a monster still drops: before 3.30.0 magic monsters had 50% less chance to drop them and rare and unique
    /// monsters 80% less, so a high-rarity kill did not drop mostly items its rarity cannot touch (3.30.0 patch notes,
    /// Item Generation Changes). Such an item is not dropped; the other items are unchanged.</summary>
    public static double NoRarityDropShare(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 0.5,
        MonsterRarity.Rare or MonsterRarity.Unique => 0.2,
        _ => 1.0,
    };

    static int RollExactCount(double expected, Random rng)
    {
        if (!double.IsFinite(expected) || expected <= 0) return 0;
        int whole = (int)Math.Min(Math.Floor(expected), 100);
        double rem = expected - whole;
        return whole + (rem > 0 && rng.NextDouble() < rem ? 1 : 0);
    }

    public const string DivineVesselId = PantheonCatalog.CurrencyDivineVesselId;
    public const int DivineVesselDropLevel = 68;

    static readonly LootConstant VesselScaleNormal = new("drop_engine.divine_vessel.rarity_scale.normal", 0.025);
    static readonly LootConstant VesselScaleMagic = new("drop_engine.divine_vessel.rarity_scale.magic", 0.08);
    static readonly LootConstant VesselScaleRare = new("drop_engine.divine_vessel.rarity_scale.rare", 0.25);
    static readonly LootConstant VesselScaleUnique = new("drop_engine.divine_vessel.rarity_scale.unique", 1.0);
    static readonly LootConstant RuthlessUncarvedShare = new("drop_engine.ruthless_uncarved_gemstone_share", 0.35);
    public static readonly LootConstant PackCardBase = new("drop_engine.pack_cards.share_base", 12.0);
    public static readonly LootConstant PackCardScale = new("drop_engine.pack_cards.chance_scale", 10.0);
    static readonly LootConstant TierSpreadCurrent = new("drop_engine.map_tier_spread.current_pct", 55);
    static readonly LootConstant TierSpreadMinus1 = new("drop_engine.map_tier_spread.minus1_pct", 25);
    static readonly LootConstant TierSpreadMinus2 = new("drop_engine.map_tier_spread.minus2_pct", 11);
    static readonly LootConstant TierSpreadMinus3 = new("drop_engine.map_tier_spread.minus3_pct", 5);

    /// <summary>Retail Divine Vessel drop roll at monster level 68+ (or inside Atlas maps), scaled by monster rarity
    /// and item quantity via <c>drop_divine_vessel_chance_pct</c> (normalized so Unique = 1.0x base, Rare = 0.25x,
    /// Magic = 0.08x, Normal = 0.025x -> ~0.06 vessels per unjuiced T16 map).</summary>
    public Drop? DivineVessel(int monsterLevel, MonsterRarity rarity, double quantityMultiplier, Random rng)
    {
        double baseChance = SystemSettings.Default.DropDivineVesselChancePct / 100.0;
        if (baseChance <= 0) return null;
        double rarityScale = rarity switch
        {
            MonsterRarity.Magic => VesselScaleMagic.Value,
            MonsterRarity.Rare => VesselScaleRare.Value,
            MonsterRarity.Unique => VesselScaleUnique.Value,
            _ => VesselScaleNormal.Value,
        };
        double quantity = double.IsFinite(quantityMultiplier) ? Math.Max(0, quantityMultiplier) : 1.0;
        double chance = Math.Min(1.0, baseChance * rarityScale * quantity);
        if (chance <= 0 || rng.NextDouble() >= chance) return null;
        return catalog.Find(DivineVesselId) is { Supported: true } vesselType
            ? new Drop(ItemCatalog.Create(vesselType) with { ItemLevel = (byte)Math.Clamp(monsterLevel, 1, 100) }, vesselType)
            : null;
    }

    static int RollExpectedCount(double expected, Random rng)
    {
        if (expected <= 0) return 0;
        double jittered = expected * (0.85 + 0.30 * rng.NextDouble());
        int floor = (int)Math.Floor(jittered);
        return floor + (rng.NextDouble() < jittered - floor ? 1 : 0);
    }

    // A kill's chances: item rarity, then the server's unique multipliers and the party's (extraUniqueMultiplier).
    static Chances KillChances(MonsterRarity rarity, int increasedRarity, double rarityMultiplier, double extraUniqueMultiplier = 1.0) =>
        KillChances(RarityChances(rarity), increasedRarity, rarityMultiplier, extraUniqueMultiplier);

    static Chances KillChances(Chances baseChances, int increasedRarity, double rarityMultiplier, double extraUniqueMultiplier = 1.0)
    {
        double mult = SystemSettings.Default.DropUniqueChanceMultiplier
            * SystemSettings.Default.DropMultiplier("unique_rarity")
            * (double.IsFinite(extraUniqueMultiplier) && extraUniqueMultiplier > 0 ? extraUniqueMultiplier : 1.0);
        return WithRarity(baseChances, increasedRarity, rarityMultiplier, mult);
    }

    LootConstant FirstKillActRares => _firstKillActRares ??= new("boss_first_kill.act.rares", 3, _dropDataProvider);
    LootConstant FirstKillActCurrency => _firstKillActCurrency ??= new("boss_first_kill.act.currency", 2, _dropDataProvider);
    LootConstant FirstKillQuestRares => _firstKillQuestRares ??= new("boss_first_kill.quest.rares", 2, _dropDataProvider);
    LootConstant FirstKillQuestCurrency => _firstKillQuestCurrency ??= new("boss_first_kill.quest.currency", 1, _dropDataProvider);
    LootConstant? _firstKillActRares, _firstKillActCurrency, _firstKillQuestRares, _firstKillQuestCurrency;

    /// <summary>First-kill bonus loot for campaign quest bosses (2 guaranteed rares + 1 currency) and act bosses
    /// (3 guaranteed rares + 2 currency; counts from <c>loot_constants</c>), gated by <c>drop_first_kill_boss_bonus</c>. A server rule (no known retail
    /// source); it rolls with the boss kill's own rarity.</summary>
    public IReadOnlyList<Drop> RollBossFirstKillBonus(int monsterLevel, Random rng, bool actBoss = true,
        int increasedRarity = 0, double rarityMultiplier = 1, DropContext? context = null)
    {
        if (!SystemSettings.Default.DropFirstKillBossBonus) return [];
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.BossBonus, MonsterRarity.Unique, isBoss: true);
        int level = Math.Clamp(monsterLevel, 1, 100);
        int itemLevel = Math.Clamp(level + ItemLevelBonus(MonsterRarity.Unique), 1, 100);
        var chances = KillChances(MonsterRarity.Unique, increasedRarity, rarityMultiplier);
        int rareCount = Math.Max(0, (int)(actBoss ? FirstKillActRares.Value : FirstKillQuestRares.Value));
        int currencyCount = Math.Max(0, (int)(actBoss ? FirstKillActCurrency.Value : FirstKillQuestCurrency.Value));
        var drops = new List<Drop>(rareCount + currencyCount);
        for (int i = 0; i < rareCount; i++)
        {
            if (PickEquipmentBase(state, level, inMap: false, rng, in ctx, out _) is not { } eqType) continue;
            var (sockets, links) = catalog.DropSockets(eqType, itemLevel, rng);
            byte quality = RollNaturalQuality(eqType, rng);
            var item = ItemCatalog.Create(eqType, sockets, links, random: rng) with
            {
                ItemLevel = (byte)itemLevel,
                Quality = quality,
            };
            if (rolls is not null)
            {
                if (rng.NextDouble() < chances.Unique
                    && UniqueFromCategory(state, eqType, level, itemLevel, inMap: false, rng, in ctx, chances.RarityFactor, acceptsBase: t => EquipmentClasses.Contains(t.Class)) is { } uniqueDrop)
                {
                    item = uniqueDrop.Item with { Identified = false, Quality = UniqueQuality(uniqueDrop, quality) };
                    eqType = uniqueDrop.Type;
                }
                else
                {
                    item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
                }
            }
            drops.Add(new Drop(item, eqType));
        }
        for (int i = 0; i < currencyCount; i++)
            if (CurrencyDropWithWeight(level, rng, null, ctx, null, TierPicks(TieredPick.Currency, chances.RarityFactor)) is { } cur)
                drops.Add(cur.Drop);
        // Weighted boss overlays (without explicit Chance) compete proportionally against stock weight 100.
        if (state.BossOverlays.Count > 0)
        {
            var weightedBoss = MatchingWeightedOverlays(state.BossOverlays, level, in ctx);
            if (weightedBoss.Count > 0)
            {
                double bossWeight = 0;
                for (int i = 0; i < weightedBoss.Count; i++) bossWeight += weightedBoss[i].Entry.Weight;
                if (bossWeight > 0 && rng.NextDouble() < bossWeight / (100.0 + bossWeight)
                    && PickWeightedOverlay(weightedBoss, rng) is { } chosen
                    && CreateOverlayDrop(chosen, level, itemLevel, chances, rng, in ctx) is { } bossDrop)
                    drops.Add(bossDrop);
            }
        }
        AppendChanceOverlays(state, drops, level, itemLevel, chances, rng, ctx, quantity: 1.0);
        return drops;
    }

    /// <summary>Curated Act 1 Twilight Strand Hillock starter drop: life/mana flasks, Scrolls of Wisdom, a linked
    /// magic class-appropriate weapon, and a linked armour piece.</summary>
    public IReadOnlyList<Drop> RollHillockStarterDrop(int classRow, Random rng)
    {
        var pools = CurrentState().Pools;
        var drops = new List<Drop>(5);
        void AddPlain(string id, ushort stack = 1)
        {
            if (catalog.Find(id) is { Supported: true } t)
                drops.Add(new Drop(ItemCatalog.Create(t, random: rng) with { StackSize = stack, ItemLevel = 2 }, t));
        }
        AddPlain("Metadata/Items/Flasks/FlaskLife1", stack: (ushort)LootConstants.Get("hillock.life_flask_stack", 1));
        AddPlain("Metadata/Items/Flasks/FlaskMana1", stack: (ushort)LootConstants.Get("hillock.mana_flask_stack", 1));
        AddPlain("Metadata/Items/Currency/CurrencyIdentification", stack: (ushort)LootConstants.Get("hillock.wisdom_stack", 2));

        // Characters.dat rows: 0 Marauder, 1 Witch, 2 Scion, 3 Ranger, 4 Duelist, 5 Shadow, 6 Templar.
        string[] weaponClasses = classRow switch
        {
            0 => ["One Hand Mace", "Two Hand Mace", "One Hand Axe"],
            1 => ["Wand"],
            2 => ["One Hand Sword", "Thrusting One Hand Sword"],
            3 => ["Bow"],
            4 => ["One Hand Sword", "One Hand Axe"],
            5 => ["Dagger", "Claw"],
            6 => ["Sceptre", "Staff"],
            _ => ["One Hand Sword"],
        };
        var weaponPool = weaponClasses
            .SelectMany(c => pools.Equipment.GetValueOrDefault(c) ?? [])
            .Where(t => t.Type.DropLevel <= 2 && !t.Atlas)
            .Select(t => t.Type).ToList();
        if (weaponPool.Count > 0)
        {
            var weaponType = weaponPool[rng.Next(weaponPool.Count)];
            var (sockets, links) = catalog.DefaultSockets(weaponType, itemLevel: 2, random: rng);
            var weapon = ItemCatalog.Create(weaponType, sockets, links, random: rng) with { ItemLevel = 2 };
            if (rolls is not null) weapon = rolls.Roll(weapon, ItemRarity.Magic, rng) with { Identified = false };
            drops.Add(new Drop(weapon, weaponType));
        }

        string[] armourClasses = ["Body Armour", "Helmet", "Gloves", "Boots"];
        var armourPool = armourClasses
            .SelectMany(c => pools.Equipment.GetValueOrDefault(c) ?? [])
            .Where(t => t.Type.DropLevel <= 2 && !t.Atlas)
            .Select(t => t.Type).ToList();
        if (armourPool.Count > 0)
        {
            var armourType = armourPool[rng.Next(armourPool.Count)];
            var (sockets, links) = catalog.DefaultSockets(armourType, itemLevel: 2, random: rng);
            var armour = ItemCatalog.Create(armourType, sockets, links, random: rng) with { ItemLevel = 2 };
            if (rolls is not null)
                armour = rolls.Roll(armour, rng.NextDouble() < LootConstants.Get("hillock.armour_rare_chance", 0.25) ? ItemRarity.Rare : ItemRarity.Magic, rng) with { Identified = false };
            drops.Add(new Drop(armour, armourType));
        }
        return drops;
    }

    /// <summary>Whether this base belongs to the resolved enabled core currency drop pool. Specialist GlobalRare
    /// drops, disabled rows, Deepwater/Sulphur currency and Stacked Decks are not basic currency.</summary>
    public bool IsBasicCurrency(ItemCatalog.BaseType type)
    {
        if (type.Class != "StackableCurrency"
            || type.Id == "Metadata/Items/DivinationCards/DivinationCardDeck"
            || type.Id.Contains("Deepwater", StringComparison.OrdinalIgnoreCase)
            || type.Id.Contains("Sulphur", StringComparison.OrdinalIgnoreCase)) return false;
        var state = CurrentState();
        var pool = state.Pools.Currency;
        for (int i = 0; i < pool.Count; i++)
            if (pool[i].Type.Id == type.Id) return true;
        return false;
    }

    public IReadOnlyList<(ItemCatalog.BaseType Type, double Weight, int DropLevel)> AtlasCurrencyPool(string source) =>
        CurrentState().Pools.AtlasCurrencyDrops.GetValueOrDefault(source) ?? [];

    /// <summary>A weighted currency drop using this instance's resolved, DropDataProvider-backed currency pool
    /// (respecting <c>drop_currency_weights.drop_level</c> and runtime currency overlays).</summary>
    public Drop? CurrencyDrop(int level, Random rng) => CurrencyDrop(level, rng, null);

    /// <param name="weights">A mod's factor per currency type (<see cref="DropWeights.Item"/>); null for none.</param>
    public Drop? CurrencyDrop(int level, Random rng, DropWeights? weights) => CurrencyDrop(level, rng, weights, context: null, accepts: null);

    public Drop? CurrencyDrop(int level, Random rng, DropWeights? weights, DropContext? context, Func<ItemCatalog.BaseType, bool>? accepts = null)
    {
        return CurrencyDropWithWeight(level, rng, weights, context, accepts)?.Drop;
    }

    public (Drop Drop, double Weight)? CurrencyDropWithWeight(int level, Random rng, DropWeights? weights = null,
        DropContext? context = null, Func<ItemCatalog.BaseType, bool>? accepts = null) =>
        CurrencyDropWithWeight(level, rng, weights, context, accepts, picks: 1);

    (Drop Drop, double Weight)? CurrencyDropWithWeight(int level, Random rng, DropWeights? weights,
        DropContext? context, Func<ItemCatalog.BaseType, bool>? accepts, double picks)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        if (PickCurrency(state, level, rng, weights, in ctx, accepts, picks: picks) is not { } picked) return null;
        var item = ItemCatalog.Create(picked.Type) with
        {
            StackSize = ClampStack(picked.Type, picked.StackSize),
            ItemLevel = (byte)Math.Clamp(level, 1, 100),
        };
        return (new Drop(item, picked.Type), picked.Weight);
    }

    /// <summary>A DropDataProvider-backed currency roll with optional scroll exclusion (for currency reward chests/league
    /// encounters) and optional full-stack drop.</summary>
    public Drop? CurrencyDrop(int level, Random rng, bool excludeScrolls, DropWeights? weights = null, bool fullStack = false,
        DropContext? context = null, Func<ItemCatalog.BaseType, bool>? accepts = null)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        if (PickCurrency(state, level, rng, weights, in ctx, accepts, excludeScrolls) is not { } picked) return null;
        ushort stack = fullStack && picked.Type.MaxStack > 1
            ? (ushort)Math.Min(picked.Type.MaxStack, ushort.MaxValue)
            : ClampStack(picked.Type, picked.StackSize);
        return new Drop(ItemCatalog.Create(picked.Type) with { StackSize = stack, ItemLevel = (byte)Math.Clamp(level, 1, 100) }, picked.Type);
    }

    /// <summary>A drop event's stackable items combined into stacks of their type's maximum, as the game drops currency:
    /// a monster's two Orb of Alteration rolls become one stack of two, and a total past the type's maximum becomes
    /// several stacks (a divine orb's maximum is ten, so twenty-one become 10, 10 and 1). Everything else keeps one
    /// world item each.</summary>
    public static IReadOnlyList<Drop> Stacked(IEnumerable<Drop> drops)
    {
        var result = new List<Drop>();
        var groups = new Dictionary<StackKey, (Drop Drop, int Total)>();
        var order = new List<StackKey>();
        foreach (var drop in drops)
        {
            if (drop.Type.MaxStack <= 1 || drop.Item.ContentData is { Count: > 0 }) { result.Add(drop); continue; }
            // The type and the item without its count: two rolls of one currency are the same item whatever their stack.
            var key = StackKey.For(drop.Item);
            if (groups.TryGetValue(key, out var group)) groups[key] = (group.Drop, group.Total + drop.Item.StackSize);
            else { groups[key] = (drop, drop.Item.StackSize); order.Add(key); }
        }
        foreach (var key in order)
        {
            var (first, total) = groups[key];
            for (int left = total; left > 0; left -= first.Type.MaxStack)
                result.Add(new Drop(first.Item with { StackSize = (ushort)Math.Min(left, first.Type.MaxStack) }, first.Type));
        }
        return result;
    }

    readonly struct StackKey : IEquatable<StackKey>
    {
        readonly uint _typeHash;
        readonly ushort _headerFlags, _visualIdentity;
        readonly byte _flags, _quality;
        readonly byte[]? _payload;
        readonly int _hash;

        StackKey(uint typeHash, ushort headerFlags, ushort visualIdentity, byte flags, byte quality, byte[]? payload, int hash)
        {
            _typeHash = typeHash;
            _headerFlags = headerFlags;
            _visualIdentity = visualIdentity;
            _flags = flags;
            _quality = quality;
            _payload = payload;
            _hash = hash;
        }

        public static StackKey For(Item item)
        {
            if (IsPlainStackable(item, out bool hasQuality))
            {
                ushort header = (ushort)(item.HeaderFlags & 0x01ff);
                byte flags = (byte)((item.Corrupted ? 0x80 : 0) | (hasQuality ? 0x40 : 0) | ((byte)item.Influences & 0x3f));
                byte quality = hasQuality && item.AlternateQualityType is null ? item.Quality : (byte)0;
                int hash = HashCode.Combine(item.TypeHash, header, item.VisualIdentity, flags, quality);
                return new StackKey(item.TypeHash, header, item.VisualIdentity, flags, quality, null, hash);
            }
            byte[] payload = (item with { StackSize = 1 }).Payload();
            uint fnv = 2166136261u;
            for (int i = 0; i < payload.Length; i++) fnv = (fnv ^ payload[i]) * 16777619u;
            return new StackKey(item.TypeHash, 0, 0, 0, 0, payload, (int)fnv);
        }

        static bool IsPlainStackable(Item item, out bool hasQuality)
        {
            hasQuality = false;
            bool hasBase = false;
            if (item.Price.Count > 0 || item.SkinTransferSource is not null) return false;
            var components = item.Components;
            for (int i = 0; i < components.Count; i++)
            {
                string c = components[i];
                if (c == "Base") { hasBase = true; continue; }
                if (c == "Stack" || Item.NoData.Contains(c)) continue;
                if (c == "Quality") { hasQuality = true; continue; }
                return false;
            }
            return hasBase;
        }

        public bool Equals(StackKey other)
        {
            if (_payload is null && other._payload is null)
                return _typeHash == other._typeHash && _headerFlags == other._headerFlags
                    && _visualIdentity == other._visualIdentity && _flags == other._flags
                    && _quality == other._quality;
            if (_payload is not null && other._payload is not null)
                return _payload.AsSpan().SequenceEqual(other._payload);
            return false;
        }

        public override bool Equals(object? obj) => obj is StackKey other && Equals(other);
        public override int GetHashCode() => _hash;
    }

    /// <summary>The gold item (ItemClasses "Gold"): on the ground a pile of <see cref="Item.StackSize"/> gold, which a pickup
    /// adds to the stash's gold instead of the inventory.</summary>
    public const string GoldId = "Metadata/Items/Currency/GoldCoin", GoldClass = "Gold";

    static readonly double[] GoldBaseTable = BuildGoldBaseTable();

    static double[] BuildGoldBaseTable()
    {
        var table = new double[100];
        const double base68 = 2.1 + 0.103 * 68;
        double base84 = base68 * Math.Pow(1.041, 16);
        for (int level = 1; level <= 100; level++)
            table[level - 1] = level <= 68 ? 2.1 + 0.103 * level
                : level <= 84 ? base68 * Math.Pow(1.041, level - 68)
                : base84 + 0.5 * (level - 84);
        return table;
    }

    static readonly string[] GoldLevelInputs = ["level"];

    /// <summary>Retail-aligned base gold per normal-monster pile across monster levels 1–100:
    /// ~2.2 at L1, ~4.2 at L20, ~6.8 at L45, ~9.1 at L68 (T1), ~10.7 at L72 (T5), ~16.7 at L83 (T16),
    /// ~17.3 at L84 (T17), and ~25.3 at L100 (gentle linear tail above T17, avoiding exponential blowup).</summary>
    public static double GoldBaseForLevel(int monsterLevel)
    {
        double code = GoldBaseTable[Math.Clamp(monsterLevel, 1, 100) - 1];
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("drop_gold_base_for_level", code, GoldLevelInputs, [monsterLevel]);
    }

    /// <summary>Concave IIR multiplier for gold drops mirroring PoE's equipment-rarity conversion:
    /// +50% → 1.25×, +100% → 1.43×, +200% → 1.67×, +300% → 1.82×, +500% → 2.00× (asymptote 2.50×).</summary>
    public static double GoldRarityScale(int increasedRarity)
    {
        double code = increasedRarity <= 0
            ? Math.Max(0.0, 1.0 + increasedRarity / 100.0)
            : 1.0 + 1.5 * increasedRarity / (increasedRarity + 250.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("drop_gold_rarity_scale", code, IiqInputs, [increasedRarity]);
    }

    /// <summary>The gold a dying monster drops, 0 for none: normal monsters 25% of the time, magic 60%, rare and unique
    /// always; <see cref="GoldBaseForLevel"/> × 1 / 2.5 / 6 / 15 by rarity, ±25%.</summary>
    public static int GoldAmount(int monsterLevel, MonsterRarity rarity, Random rng) =>
        GoldRoll(monsterLevel, rarity, rng, 1.0, int.MaxValue);

    static int GoldRoll(int monsterLevel, MonsterRarity rarity, Random rng, double totalMult, int maxAmount)
    {
        if (!double.IsFinite(totalMult) || totalMult <= 0) return 0;
        double chance = rarity switch { MonsterRarity.Normal => 0.25, MonsterRarity.Magic => 0.60, _ => 1 };
        chance = Math.Min(1, chance * SystemSettings.Default.GoldChanceMultiplier);
        if (chance <= 0 || rng.NextDouble() >= chance) return 0;
        double times = rarity switch { MonsterRarity.Magic => 2.5, MonsterRarity.Rare => 6, MonsterRarity.Unique => 15, _ => 1 };
        double scaled = GoldBaseForLevel(monsterLevel) * times * (0.75 + 0.5 * rng.NextDouble()) * totalMult;
        if (scaled >= maxAmount) return maxAmount;
        return (int)Math.Round(scaled);
    }

    public Drop? Gold(int monsterLevel, MonsterRarity rarity, Random rng, double multiplier = 1) =>
        Gold(monsterLevel, rarity, rng, multiplier, increasedRarity: 0, quantityFactor: 1);

    /// <summary>A pile of gold for a dying monster (<see cref="GoldAmount"/>), scaled by <paramref name="multiplier"/>,
    /// effective IIR (<paramref name="increasedRarity"/>, mapped through <see cref="GoldRarityScale"/>) and area/player
    /// IIQ (<paramref name="quantityFactor"/>), or null for none.</summary>
    public Drop? Gold(int monsterLevel, MonsterRarity rarity, Random rng, double multiplier,
        int increasedRarity, double quantityFactor = 1.0)
    {
        if (catalog.Find(GoldId) is not { Supported: true } type) return null;
        double mult = double.IsFinite(multiplier) ? Math.Max(0, multiplier) : 0;
        double iirScale = GoldRarityScale(increasedRarity);
        double iiqScale = double.IsFinite(quantityFactor) ? Math.Max(0, quantityFactor) : 1.0;
        double totalMult = mult * iirScale * iiqScale;
        int maxStack = type.MaxStack > 0 ? Math.Min(type.MaxStack, ushort.MaxValue) : ushort.MaxValue;
        return GoldRoll(monsterLevel, rarity, rng, totalMult, maxStack) is int amount and > 0
            ? new Drop(ItemCatalog.Create(type) with { StackSize = (ushort)amount }, type) : null;
    }

    /// <summary>The King in the Mists' four guaranteed uniques, by the wiki's crowdsourced 3.26 shares (n=576). They are
    /// absolute weights in one pick, so the sum is the distribution and the boss always drops exactly one of them.</summary>
    public static readonly IReadOnlyList<(string Name, double Weight)> KingInMistsUniques =
    [
        ("The Untouched Soul", 40), ("Pragmatism", 35), ("The Light of Meaning", 20), ("The Burden of Shadows", 5),
    ];

    /// <summary>The boss-only gem drops (wiki 3.28: Hextoad 6%, Hexpass 10%) and the drop-restricted card.</summary>
    public static readonly IReadOnlyList<(string Id, double Chance)> KingInMistsExtras =
    [
        ("Metadata/Items/Gems/SupportGemHextoad", 0.06),
        ("Metadata/Items/Gems/SupportGemHexpass", 0.10),
        ("Metadata/Items/DivinationCards/DivinationCardTheEndlessDarkness", 0.15),
    ];

    // loot_constants handles, index-parallel to KingInMistsUniques / KingInMistsExtras (the literals are the fallback).
    static readonly LootConstant[] KingUniqueWeights =
    [
        new("king_in_mists.unique_weight.the_untouched_soul", KingInMistsUniques[0].Weight),
        new("king_in_mists.unique_weight.pragmatism", KingInMistsUniques[1].Weight),
        new("king_in_mists.unique_weight.the_light_of_meaning", KingInMistsUniques[2].Weight),
        new("king_in_mists.unique_weight.the_burden_of_shadows", KingInMistsUniques[3].Weight),
    ];
    static readonly LootConstant[] KingExtraChances =
    [
        new("king_in_mists.extra_chance.hextoad", KingInMistsExtras[0].Chance),
        new("king_in_mists.extra_chance.hexpass", KingInMistsExtras[1].Chance),
        new("king_in_mists.extra_chance.endless_darkness", KingInMistsExtras[2].Chance),
    ];

    sealed record BossDropIndex(object From, Dictionary<string, List<GameServer.Storage.GameDataStore.BossItemRow>> ByBoss);
    volatile BossDropIndex? _bossDropIndex;

    BossDropIndex GetBossDropIndex(DropDataProvider.Snapshot snapshot)
    {
        var current = _bossDropIndex;
        if (current is not null && ReferenceEquals(current.From, snapshot)) return current;
        var byBoss = new Dictionary<string, List<GameServer.Storage.GameDataStore.BossItemRow>>(StringComparer.Ordinal);
        foreach (var row in snapshot.BossItems.Values)
        {
            if (!byBoss.TryGetValue(row.BossId, out var list)) byBoss[row.BossId] = list = [];
            list.Add(row);
        }
        _bossDropIndex = current = new(snapshot, byBoss);
        LogBossPolicies(snapshot);
        return current;
    }

    /// <summary>Once per data revision (the index is rebuilt per snapshot): how many bosses fall back to the global pool
    /// and under which policy, so the fallback is a visible decision and not silent.</summary>
    static void LogBossPolicies(DropDataProvider.Snapshot snapshot)
    {
        int global = 0, campaign = 0, uniqueMap = 0, perBoss = 0, pinnacle = 0;
        foreach (var boss in snapshot.Bosses.Values)
        {
            if (!boss.Enabled) continue;
            switch (boss.PoolPolicy)
            {
                case "global": global++; break;
                case "campaign": campaign++; break;
                case "unique_map": uniqueMap++; break;
                case "pinnacle": pinnacle++; break;
                default: perBoss++; break;
            }
        }
        if (global + campaign + uniqueMap + perBoss + pinnacle == 0) return;
        Console.WriteLine($"[drops] drop_bosses pool_policy: {perBoss} per_boss and {pinnacle} pinnacle bosses roll their own rows; "
            + $"{global} global, {campaign} campaign and {uniqueMap} unique_map bosses have no pool and roll the global pool");
    }

    /// <summary>Data-driven boss drops from world.db <c>drop_boss_pools</c> (normal/uber guaranteed unique + independent
    /// drops) combined with non-overlapping <c>drop_boss_items</c> rows (fragments, crests, echoes, cards, and fallback
    /// unique pools for bosses not yet in <c>drop_boss_pools</c>).</summary>
    public IReadOnlyList<Drop> BossDrops(string bossId, int monsterLevel, Random random, DropDataProvider.Snapshot? data = null) =>
        BossDrops(bossId, monsterLevel, random, isUber: false, snapshot: data);

    /// <summary>Data-driven boss drops supporting normal vs Uber pinnacle variants via <c>drop_boss_pools</c>, while
    /// preserving mutually-exclusive fragment pools (with Area IIQ scaling for T17 Nightmare bosses) and non-overlapping
    /// entries from <c>drop_boss_items</c>.</summary>
    public IReadOnlyList<Drop> BossDrops(string bossId, int monsterLevel, Random random, bool isUber,
        DropDataProvider.Snapshot? snapshot = null, double fragmentQuantityFactor = 1.0) =>
        BossDrops(bossId, monsterLevel, random, isUber, snapshot, fragmentQuantityFactor, 1.0);

    public IReadOnlyList<Drop> BossDrops(string bossId, int monsterLevel, Random random, bool isUber,
        DropDataProvider.Snapshot? snapshot, double fragmentQuantityFactor, double areaQuantityFactor)
    {
        var data = snapshot ?? _dropDataProvider.Current;
        if (data.Bosses.TryGetValue(bossId, out var boss) && !boss.Enabled) return [];
        var result = new List<Drop>();
        int clampedLevel = Math.Clamp(monsterLevel, 1, 100);
        byte dropLevel = (byte)clampedLevel;
        byte uniqueItemLevel = (byte)Math.Clamp(clampedLevel + ItemLevelBonus(MonsterRarity.Unique), 1, 100);
        bool hasPoolUniques = false;
        HashSet<string>? handledPoolItems = null;

        if (data.BossPoolsOrEmpty.TryGetValue(bossId, out var poolRows) && poolRows.Count > 0)
        {
            handledPoolItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < poolRows.Count; i++)
                if (poolRows[i].Enabled) handledPoolItems.Add(poolRows[i].ItemId);

            string uniqueGroup = isUber && poolRows.Any(r => r.Enabled && r.PoolGroup == "uber_unique" && r.WeightOrChance > 0)
                ? "uber_unique"
                : "guaranteed_unique";
            // A primary pool can substitute currency for a unique. Exclude unavailable
            // currency before drawing so an underlevel roll cannot consume the prize.
            bool Eligible(GameDataStore.BossPoolRow row) => row.Enabled && row.PoolGroup == uniqueGroup
                && row.WeightOrChance > 0 && (row.ItemKind != "currency"
                    || catalog.Find(row.ItemId) is { Supported: true } type && type.DropLevel <= clampedLevel);
            double totalWeight = 0;
            for (int i = 0; i < poolRows.Count; i++)
                if (Eligible(poolRows[i]))
                    totalWeight += poolRows[i].WeightOrChance;
            if (totalWeight > 0)
            {
                hasPoolUniques = true;
                double pick = random.NextDouble() * totalWeight;
                GameDataStore.BossPoolRow? chosenPool = null;
                for (int i = 0; i < poolRows.Count; i++)
                {
                    var row = poolRows[i];
                    if (!Eligible(row)) continue;
                    chosenPool = row;
                    if (pick < row.WeightOrChance) break;
                    pick -= row.WeightOrChance;
                }
                if (chosenPool is not null && MaterializeBossRow(chosenPool, uniqueItemLevel, random, isUber) is { } uDrop)
                    result.Add(uDrop);
            }

            // Mutually-exclusive weighted fragment/currency pool inside drop_boss_pools (e.g. Atziri Mortal fragments,
            // T17 Uber Boss fragments, Shaper/Elder fragments).
            string fragGroup = isUber && poolRows.Any(r => r.Enabled && r.PoolGroup == "uber_fragment" && r.WeightOrChance > 0)
                ? "uber_fragment" : "guaranteed_fragment";
            double fragWeight = 0;
            for (int i = 0; i < poolRows.Count; i++)
                if (poolRows[i].Enabled && poolRows[i].PoolGroup == fragGroup && poolRows[i].WeightOrChance > 0)
                    fragWeight += poolRows[i].WeightOrChance;
            if (fragWeight > 0)
            {
                int fragDrops = 1 + RollExactCount(Math.Max(0, (double.IsFinite(fragmentQuantityFactor) ? fragmentQuantityFactor : 1.0) - 1.0), random);
                for (int f = 0; f < fragDrops; f++)
                {
                    double pick = random.NextDouble() * fragWeight;
                    GameDataStore.BossPoolRow? chosenFrag = null;
                    for (int i = 0; i < poolRows.Count; i++)
                    {
                        var row = poolRows[i];
                        if (!row.Enabled || row.PoolGroup != fragGroup || row.WeightOrChance <= 0) continue;
                        chosenFrag = row;
                        if (pick < row.WeightOrChance) break;
                        pick -= row.WeightOrChance;
                    }
                    if (chosenFrag is not null && MaterializeBossRow(chosenFrag, dropLevel, random, isUber) is { } fDrop)
                        result.Add(fDrop);
                }
            }

            double? fragmentRoll = null;
            for (int i = 0; i < poolRows.Count; i++)
            {
                var row = poolRows[i];
                if (!row.Enabled || row.WeightOrChance <= 0) continue;
                if (row.UberOnly && !isUber) continue;
                if (isUber && row.PoolGroup == "independent" && ForbiddenJewels.Is(row.ItemId)) continue;
                if (row.PoolGroup == "optional_fragment")
                {
                    fragmentRoll ??= random.NextDouble();
                    fragmentRoll -= row.WeightOrChance;
                    if (fragmentRoll < 0)
                    {
                        if (MaterializeBossRow(row, dropLevel, random, isUber) is { } fragment) result.Add(fragment);
                        fragmentRoll = double.PositiveInfinity;
                    }
                    continue;
                }
                if (row.PoolGroup == "area_quantity")
                {
                    int count = RollExactCount(row.WeightOrChance * areaQuantityFactor, random);
                    for (int copy = 0; copy < count; copy++)
                        if (MaterializeBossRow(row, uniqueItemLevel, random, isUber) is { } scaled) result.Add(scaled);
                    continue;
                }
                if (row.PoolGroup is not ("independent" or "guaranteed_currency" or "uber_independent")) continue;
                if (row.WeightOrChance < 1.0 && random.NextDouble() >= row.WeightOrChance) continue;
                if (MaterializeBossRow(row, uniqueItemLevel, random, isUber) is { } extra)
                    result.Add(extra);
            }
        }

        if (!GetBossDropIndex(data).ByBoss.TryGetValue(bossId, out var rows) || rows.Count == 0)
            return result;

        List<(UniqueCatalog.Definition Def, double Weight)>? uniquePool = null;
        List<(GameServer.Storage.GameDataStore.BossItemRow Row, double Chance)>? fractionalOthers = null;
        double fractionalOtherSum = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (handledPoolItems is not null && handledPoolItems.Contains(row.ItemId)) continue;
            if (row.ItemKind == "unique")
            {
                if (uniques is null || uniques.Find(row.ItemId) is not { } def || def.Name != row.ItemId) continue;
                // Explicit chance or override rows are handled by EncounterJewels or dedicated module handlers (the
                // Incarnations' AtlasBosses.Drops picks their guaranteed unique from the shares).
                if (row.OverrideChance is not null || row.Chance is not null) continue;
                if (hasPoolUniques) continue;
                double weight = Math.Max(0.05, StockUniqueWeight(def.Name));
                (uniquePool ??= []).Add((def, weight));
                continue;
            }
            if ((row.OverrideChance ?? row.Chance) is not (> 0 and <= 1 and var chance)) continue;
            if (row.ItemKind == "other" && chance < 1.0)
            {
                (fractionalOthers ??= []).Add((row, chance));
                fractionalOtherSum += chance;
                continue;
            }
            if (chance < 1.0 && random.NextDouble() >= chance) continue;
            if (catalog.Find(row.ItemId) is { Supported: true } type && !type.Components.Contains("UltimatumTrial"))
                result.Add(new(ItemCatalog.Create(type) with { ItemLevel = dropLevel }, type));
        }
        if (fractionalOthers is { Count: > 0 })
        {
            // A mutually exclusive pool picks one reward; only fragment pools gain bonus rolls from Area IIQ.
            if (fractionalOthers.Count >= 2 && fractionalOtherSum is >= 0.95 and <= 1.05)
            {
                int drops = 1;
                if (double.IsFinite(fragmentQuantityFactor) && fragmentQuantityFactor > 1
                    && fractionalOthers.All(entry => catalog.Find(entry.Row.ItemId)?.Class == "MapFragment"))
                    drops += RollExactCount(fragmentQuantityFactor - 1.0, random);
                for (int f = 0; f < drops; f++)
                    if (Pick(fractionalOthers, random) is { } chosenOther
                        && catalog.Find(chosenOther.ItemId) is { Supported: true } type)
                        result.Add(new(ItemCatalog.Create(type) with { ItemLevel = dropLevel }, type));
            }
            else
            {
                for (int i = 0; i < fractionalOthers.Count; i++)
                {
                    var (row, chance) = fractionalOthers[i];
                    if (random.NextDouble() < chance && catalog.Find(row.ItemId) is { Supported: true } type)
                        result.Add(new(ItemCatalog.Create(type) with { ItemLevel = dropLevel }, type));
                }
            }
        }
        if (uniquePool is { Count: > 0 } && uniques is not null && Pick(uniquePool, random) is { } chosen)
        {
            if (isUber && ForbiddenJewels.Is(chosen.Name))
                chosen = chosen with { CreationVariant = "Uber" };
            int bonus = chosen.EncounterItemLevelBonus ?? ItemLevelBonus(MonsterRarity.Unique);
            byte uqLevel = (byte)Math.Clamp(monsterLevel + (long)bonus, 1, 100);
            if (uniques.Create(chosen with { ItemLevel = uqLevel }, random) is { } item
                && catalog.ByHash(item.TypeHash) is { } type)
                result.Add(new(item with { Identified = false }, type));
        }
        return result;
    }

    Drop? MaterializeBossRow(GameDataStore.BossPoolRow row, byte itemLevel, Random rng, bool isUber)
    {
        if (row.ItemKind == "unique")
        {
            // Rolled at the drop's item level (its level-dependent mods and implicits) with natural drop sockets, as
            // the unique pools roll theirs.
            if (uniques?.Find(row.ItemId) is not { } definition) return null;
            if ((isUber || row.UberOnly) && ForbiddenJewels.Is(definition.Name))
                definition = definition with { CreationVariant = "Uber" };
            if (uniques.Create(definition with { ItemLevel = itemLevel }, rng) is not { } item
                || catalog.ByHash(item.TypeHash) is not { } type) return null;
            item = UniqueCatalog.WithUniqueSockets(item, type, catalog, rng, naturalDropSockets: true);
            if (definition.Name == "The Eternal Struggle" && rolls?.EternalStruggleImplicits(item, type,
                row.BossId == "Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_", rng) is { } eldritch)
                item = eldritch;
            return new Drop(item with { Identified = false }, type);
        }
        if (catalog.Find(row.ItemId) is not { Supported: true } baseType) return null;
        // Inscribed Ultimatums require module-constructed native UltimatumTrial payload data; skip raw drops here.
        if (baseType.Components.Contains("UltimatumTrial")) return null;
        int count = row.MaxCount > row.MinCount ? rng.Next(row.MinCount, row.MaxCount + 1) : row.MinCount;
        ushort stack = (ushort)Math.Clamp(count, 1, Math.Max(1, (int)baseType.MaxStack));
        return new Drop(ItemCatalog.Create(baseType) with { ItemLevel = itemLevel, StackSize = stack }, baseType);
    }

    public IReadOnlyList<Drop> EncounterJewels(string bossId, int monsterLevel, Random random, DropDataProvider.Snapshot data) =>
        EncounterJewels(bossId, monsterLevel, random, data, uberForbidden: false);

    public IReadOnlyList<Drop> EncounterJewels(string bossId, int monsterLevel, Random random, DropDataProvider.Snapshot data,
        bool uberForbidden)
    {
        if (uniques is null || data.Bosses.TryGetValue(bossId, out var boss) && !boss.Enabled) return [];
        var result = new List<Drop>();
        foreach (var row in data.BossItems.Values)
        {
            if (row.BossId != bossId || row.ItemKind != "unique" || (row.OverrideChance ?? row.Chance) is not (> 0 and <= 1 and var chance))
                continue;
            if (uniques.Find(row.ItemId) is not { EncounterOnly: true } definition || definition.Name != row.ItemId
                || random.NextDouble() >= chance) continue;
            int bonus = definition.EncounterItemLevelBonus ?? ItemLevelBonus(MonsterRarity.Unique);
            byte itemLevel = (byte)Math.Clamp(monsterLevel + (long)bonus, 1, 100);
            if (uberForbidden && ForbiddenJewels.Is(definition.Name))
                definition = definition with { CreationVariant = "Uber" };
            if (uniques.Create(definition with { ItemLevel = itemLevel }, random) is not { } jewel
                || catalog.ByHash(jewel.TypeHash) is not { } type) continue;
            result.Add(new(jewel with { Identified = false }, type));
        }
        return result;
    }

    /// <summary>The King in the Mists' guaranteed unique, support gems and card.</summary>
    public IReadOnlyList<Drop> KingInMists(int level, Random rng)
    {
        var drops = new List<Drop>();
        if (uniques is not null && KingUniqueWeights.Sum(u => u.Value) is > 0 and var total)
        {
            double pick = rng.NextDouble() * total;
            var chosen = KingInMistsUniques[^1].Name;
            for (int u = 0; u < KingInMistsUniques.Count; u++)
            {
                double weight = KingUniqueWeights[u].Value;
                if (pick < weight) { chosen = KingInMistsUniques[u].Name; break; }
                pick -= weight;
            }
            if (uniques.Create(chosen, rng) is { } item && catalog.ByHash(item.TypeHash) is { } type)
                drops.Add(new(item with { ItemLevel = (byte)Math.Clamp(level, 1, 100), Identified = false }, type));
        }
        for (int e = 0; e < KingInMistsExtras.Count; e++)
            if (rng.NextDouble() < KingExtraChances[e].Value && catalog.Find(KingInMistsExtras[e].Id) is { Supported: true } type)
                drops.Add(new(ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) }, type));
        return drops;
    }

    int MinCampaignMapDropLevel()
    {
        if (_minCampaignMapDropLevel >= 0) return _minCampaignMapDropLevel;
        return _minCampaignMapDropLevel = maps?.KeyOfTier(1) is uint t1 && catalog.ByHash(t1) is { DropLevel: > 0 } t1Type
            ? t1Type.DropLevel : 58;
    }

    const string NightmareMapId = "Metadata/Items/Maps/MapKeyNightmareBoss";

    /// <summary>An approximate generic-map drop: a map of the current map tier (or tier 1 in the late campaign once
    /// monsters meet the tier-1 map's DropLevel). <paramref name="chanceFactor"/> scales the chance (area IIQ and
    /// map-drop-chance stats — never player or party IIQ), and <paramref name="tierUpgradePermillage"/> rolls tier
    /// upgrades (clamped to 16) only after the map drop roll succeeds. Each socketed Voidstone (0..4) adds +25%
    /// (+250 permillage) chance for maps to drop 1 tier higher, converts maps below tier 16 to gold proportionally to
    /// the elevated Atlas quadrants (25%/50%/75%/100%), and adds 0.4% per Voidstone for tier-16 drops to become Nightmare
    /// (Tier 17) maps. Optional <paramref name="uniqueMapPermillage"/> converts the drop to a unique map (consumes no RNG
    /// draw when 0).</summary>
    public Drop? Map(int monsterLevel, MonsterRarity monster, int mapTier, Random rng, int voidstones = 0,
        double chanceFactor = 1, int tierUpgradePermillage = 0, int increasedRarity = 0, int nightmareChancePermyriad = 0) =>
        Map(monsterLevel, monster, mapTier, rng, voidstones, chanceFactor, tierUpgradePermillage, increasedRarity,
            corruptEightMods: false, nightmareChancePermyriad: nightmareChancePermyriad, elevatedRegion: null, uniqueMapPermillage: 0);

    public Drop? Map(int monsterLevel, MonsterRarity monster, int mapTier, Random rng, int voidstones,
        double chanceFactor, int tierUpgradePermillage, int increasedRarity, bool corruptEightMods,
        int nightmareChancePermyriad = 0) =>
        Map(monsterLevel, monster, mapTier, rng, voidstones, chanceFactor, tierUpgradePermillage, increasedRarity,
            corruptEightMods, nightmareChancePermyriad, elevatedRegion: null, uniqueMapPermillage: 0);

    public Drop? Map(int monsterLevel, MonsterRarity monster, int mapTier, Random rng, int voidstones,
        double chanceFactor, int tierUpgradePermillage, int increasedRarity, bool corruptEightMods,
        int nightmareChancePermyriad, bool? elevatedRegion, int uniqueMapPermillage = 0,
        int nightmareDroppedInArea = 0, double goldQuantityFactor = 1.0, int goldIncreasedRarity = 0,
        bool useTierDistribution = false, MapDropEquity? equity = null, double goldMultiplier = 1.0) =>
        Map(null, null, monsterLevel, monster, mapTier, rng, voidstones, chanceFactor, tierUpgradePermillage,
            increasedRarity, corruptEightMods, nightmareChancePermyriad, elevatedRegion, uniqueMapPermillage,
            nightmareDroppedInArea, goldQuantityFactor, goldIncreasedRarity, useTierDistribution, equity, goldMultiplier);

    /// <summary>Prepare a non-unique map base before its tags determine the affix pool.</summary>
    public delegate Item MapBaseRoll(ItemCatalog catalog, ItemCatalog.BaseType type, Item item, MapMods area, Random rng);

    // Kept for compiled mods: the entry point before forcedRarity existed.
    public Drop? Map(MapMods? area, MapBaseRoll? prepare, int monsterLevel, MonsterRarity monster, int mapTier, Random rng,
        int voidstones, double chanceFactor, int tierUpgradePermillage, int increasedRarity,
        bool corruptEightMods, int nightmareChancePermyriad, bool? elevatedRegion, int uniqueMapPermillage,
        int nightmareDroppedInArea, double goldQuantityFactor, int goldIncreasedRarity,
        bool useTierDistribution, MapDropEquity? equity, double goldMultiplier) =>
        Map(area, prepare, monsterLevel, monster, mapTier, rng, voidstones, chanceFactor, tierUpgradePermillage,
            increasedRarity, corruptEightMods, nightmareChancePermyriad, elevatedRegion, uniqueMapPermillage,
            nightmareDroppedInArea, goldQuantityFactor, goldIncreasedRarity, useTierDistribution, equity, goldMultiplier,
            forcedRarity: null);

    public Drop? Map(MapMods? area, MapBaseRoll? prepare, int monsterLevel, MonsterRarity monster, int mapTier, Random rng,
        int voidstones = 0, double chanceFactor = 1, int tierUpgradePermillage = 0, int increasedRarity = 0,
        bool corruptEightMods = false, int nightmareChancePermyriad = 0, bool? elevatedRegion = null, int uniqueMapPermillage = 0,
        int nightmareDroppedInArea = 0, double goldQuantityFactor = 1.0, int goldIncreasedRarity = 0,
        bool useTierDistribution = false, MapDropEquity? equity = null, double goldMultiplier = 1.0, ItemRarity? forcedRarity = null)
    {
        if (maps is null || (mapTier <= 0 && monsterLevel < MinCampaignMapDropLevel())) return null;
        double chance = monster switch { MonsterRarity.Normal => 0.004, MonsterRarity.Magic => 0.012, MonsterRarity.Rare => 0.05, _ => 0.20 };
        if (mapTier <= 0) chance *= SystemSettings.Default.DropCampaignMapChanceMultiplier;
        chance = Math.Min(1, chance * SystemSettings.Default.DropMultiplier("maps") * Math.Max(0, chanceFactor));
        if (chance <= 0 || rng.NextDouble() >= chance) return null;
        int stones = Math.Clamp(voidstones, 0, 4);
        int baseTier = Math.Clamp(mapTier > 0 ? mapTier : 1, 1, 16);
        int maxRarityGain = monster switch
        {
            MonsterRarity.Unique => 2,
            MonsterRarity.Magic or MonsterRarity.Rare => 1,
            _ => 0,
        };
        int maxTier = Math.Min(16, baseTier + maxRarityGain);
        int tier = baseTier;
        if (useTierDistribution && mapTier >= 2)
        {
            // Geometric PoE tier spread: ~55% current tier, ~25% tier-1, ~11% tier-2, ~5% tier-3, ~4% lower.
            // High rolls (>= 0.45) retain baseTier so deterministic high-roll tests stay unchanged.
            double tRoll = rng.NextDouble();
            // The cutoffs are the tail of the spread (default 0.45 / 0.20 / 0.09 / 0.04); the rest (4%) falls 4 tiers or more.
            double s1 = TierSpreadMinus1.Value / 100.0, s2 = TierSpreadMinus2.Value / 100.0, s3 = TierSpreadMinus3.Value / 100.0;
            double tail = 1.0 - TierSpreadCurrent.Value / 100.0;
            if (tRoll < tail)
            {
                double edge3 = tail - s1 - s2 - s3, edge2 = tail - s1 - s2, edge1 = tail - s1;
                int dropDown = tRoll >= edge1 ? 1 : tRoll >= edge2 ? 2 : tRoll >= edge3 ? 3 : 4 + (int)(tRoll * 100);
                tier = Math.Max(1, baseTier - dropDown);
            }
        }
        int stoneUpgrade = elevatedRegion is bool elevated ? (elevated ? 1000 : 0) : stones * 250;
        int totalUpgrade = Math.Max(0, tierUpgradePermillage) + stoneUpgrade;
        if (totalUpgrade > 0 && mapTier > 0 && tier < maxTier)
        {
            if (totalUpgrade < 1000)
            {
                if (rng.NextDouble() < totalUpgrade / 1000d)
                    tier = Math.Min(maxTier, tier + 1);
            }
            else
            {
                int guaranteed = totalUpgrade / 1000;
                int remainder = totalUpgrade % 1000;
                tier = Math.Min(maxTier, tier + guaranteed);
                if (remainder > 0 && tier < maxTier && rng.NextDouble() < remainder / 1000d)
                    tier = Math.Min(maxTier, tier + 1);
            }
        }
        // Official 3.29 Voidstone quadrant rule: sub-T16 maps in elevated quadrants bank Map Drop Equity toward a
        // guaranteed T16 and otherwise convert to Gold scaled by Area IIQ/IIR.
        bool isElevated = elevatedRegion ?? (stones > 0 && (stones >= 4 || rng.NextDouble() < stones / 4.0));
        if (tier < 16 && isElevated)
        {
            if (equity is not null && equity.TryDepositAndPromote(tier, 16))
                tier = 16;
            else
                return Gold(monsterLevel, monster, rng, goldMultiplier, goldIncreasedRarity, goldQuantityFactor);
        }
        // Tier 16 map drops with socketed Voidstones can become Nightmare (Tier 17) maps (0.4% per Voidstone = 40 permyriad
        // each, with retail 3.29 diminishing returns for subsequent Nightmare drops in the same area).
        if (tier == 16 && stones > 0 && mapTier > 0)
        {
            double dr = 1.0 + Math.Max(0, nightmareDroppedInArea);
            double nightmareChance = Math.Clamp((stones * 40 / dr + Math.Max(0, nightmareChancePermyriad)) / 10_000d, 0, 1);
            if (nightmareChance > 0 && rng.NextDouble() < nightmareChance
                && catalog.ById(NightmareMapId) is { Supported: true } nightmareType)
            {
                var nightmare = ItemCatalog.Create(nightmareType) with { ItemLevel = (byte)Math.Clamp(Math.Max(84, monsterLevel + ItemLevelBonus(monster)), 1, 100) };
                if (prepare is not null && area is not null) nightmare = prepare(catalog, nightmareType, nightmare, area, rng);
                if (rolls is not null)
                    nightmare = rolls.Roll(nightmare, ItemRarity.Rare, rng) with { Identified = false };
                return new(nightmare, nightmareType);
            }
        }
        // Atlas "unique map conversion" (map_dropped_map_as_random_unique_map_permilliage).
        if (forcedRarity is null && uniqueMapPermillage > 0 && rng.Next(1000) < uniqueMapPermillage
            && UniqueMapDrop(monsterLevel, rng, itemLevel: monsterLevel + ItemLevelBonus(monster)) is { } uMap)
            return uMap.Type.Class == "MapKey" && maps?.KeyOfTier(tier) is uint keyHash
                && catalog.ByHash(keyHash) is { Supported: true } keyType
                ? uMap with { Item = uMap.Item with { TypeHash = keyType.Hash }, Type = keyType }
                : uMap;
        return MapAtTier(area, prepare, tier, monsterLevel, monster, rng, increasedRarity, corruptEightMods, fromCampaign: mapTier <= 0, forcedRarity: forcedRarity);
    }

    public Drop? MapAtTier(int tier, int monsterLevel, MonsterRarity monster, Random rng, int increasedRarity,
        bool corruptEightMods, bool fromCampaign = false) =>
        MapAtTier(null, null, tier, monsterLevel, monster, rng, increasedRarity, corruptEightMods, fromCampaign);

    public Drop? OriginatorMapAtTier(int tier, int areaLevel, Random random)
    {
        if (maps?.KeyOfTier(tier) is not uint hash || catalog.ByHash(hash) is not { Supported: true } type
            || catalog.Mods.ById("MapZanaInfluenced") is not { } influence) return null;
        var map = ItemCatalog.Create(type);
        return new(map with
        {
            ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100),
            Mods = [.. map.Mods, influence.Roll(ModSection.Implicit, random)],
        }, type);
    }

    // Kept for compiled mods: the entry point before forcedRarity existed.
    public Drop? MapAtTier(MapMods? area, MapBaseRoll? prepare, int tier, int monsterLevel, MonsterRarity monster,
        Random rng, int increasedRarity, bool corruptEightMods, bool fromCampaign) =>
        MapAtTier(area, prepare, tier, monsterLevel, monster, rng, increasedRarity, corruptEightMods, fromCampaign,
            forcedRarity: null);

    public Drop? MapAtTier(MapMods? area, MapBaseRoll? prepare, int tier, int monsterLevel, MonsterRarity monster,
        Random rng, int increasedRarity, bool corruptEightMods, bool fromCampaign = false, ItemRarity? forcedRarity = null)
    {
        if (maps?.KeyOfTier(tier) is not uint hash || catalog.ByHash(hash) is not { Supported: true } type
            || (fromCampaign && monsterLevel < type.DropLevel)) return null;
        var item = ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(monsterLevel + ItemLevelBonus(monster), 1, 100) };
        if (forcedRarity is null && !corruptEightMods && !fromCampaign && rng.NextDouble() < Math.Min(0.05, UniqueMapChance * Math.Max(0, 100 + increasedRarity) / 100.0)
            && UniqueMapDrop(monsterLevel, rng, item.ItemLevel) is { } uniqueMap)
            // On the tier the map drop rolled: unique maps drop at varied tiers and play at their key's.
            return uniqueMap.Type.Class == "MapKey"
                ? uniqueMap with { Item = uniqueMap.Item with { TypeHash = type.Hash }, Type = type }
                : uniqueMap;
        if (!fromCampaign && prepare is not null && area is not null) item = prepare(catalog, type, item, area, rng);
        if (corruptEightMods)
        {
            item = rolls is not null && rolls.Pool(type, item).Count > 0
                ? rolls.Roll(item, ItemRarity.Rare, rng, shape: (8, 4), respectMetamods: false) with
                {
                    Corrupted = true,
                    Identified = true,
                }
                : item with { Corrupted = true };
        }
        else if (forcedRarity is { } rarity)
        {
            if (rolls is not null && rarity != ItemRarity.Normal)
                item = rolls.Roll(item, rarity, rng) with { Identified = false };
        }
        else if (rolls is not null)
        {
            double iirFactor = Math.Max(0, 100 + increasedRarity) / 100.0;
            double rareChance = Math.Min(0.50, 0.04 * iirFactor);
            double magicChance = Math.Min(1.0 - rareChance, 0.12 * iirFactor);
            double rarityRoll = rng.NextDouble();
            if (rarityRoll < rareChance)
                item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
            else if (rarityRoll < rareChance + magicChance)
                item = rolls.Roll(item, ItemRarity.Magic, rng) with { Identified = false };
        }
        return new(item, type);
    }

    /// <summary>Chance that an Atlas map drop is a unique map instead (before increased rarity): our own rate, about one
    /// in 150 map drops, until the game's is known.</summary>
    const double UniqueMapChance = 0.0067;

    // Exceptional support gems (Empower, Enhance, Enlighten) drop in a separate rare sub-roll (0.15% of gem drops at L38+);
    // ultra-rare drop-only active gems (Portal) roll in their own 0.05% tier rather than uniformly.
    const double ExceptionalGemChance = 0.0015;
    const double RareDropOnlyGemChance = 0.0005;
    const string UncarvedGemstoneId = "Metadata/Items/Currency/CurrencySkillGemToken";

    Drop? RollCurrencyDrop(PoolState state, int level, int itemLevel, Random rng, DropWeights? weights,
        in DropContext context, MapMods? mods, double quantityScale, bool skipIgnoreQuantBonus = false, double rarityFactor = 1)
    {
        if (PickCurrency(state, level, rng, weights, in context, picks: TierPicks(TieredPick.Currency, rarityFactor)) is not { } picked) return null;
        if (skipIgnoreQuantBonus && picked.Type.IgnoreQuantBonus) return null;
        // BaseItemTypes.IgnoreQuantBonus (Cartographer's Chisel, Orb of Horizons, Atlas Idols): ignore positive IIQ scaling.
        if (picked.Type.IgnoreQuantBonus && quantityScale > 1.0 && rng.NextDouble() >= 1.0 / quantityScale)
            return null;
        ushort stack = ClampStack(picked.Type, picked.StackSize);
        if (mods is not null && picked.Type.MaxStack > 1)
        {
            int fullPermillage = mods.Get(Stat.MapCurrencyDropsFullStackPermillageChance);
            if (fullPermillage > 0 && rng.Next(1000) < fullPermillage)
                stack = (ushort)Math.Min(picked.Type.MaxStack, ushort.MaxValue);
        }
        return new Drop(ItemCatalog.Create(picked.Type) with
        {
            StackSize = stack,
            ItemLevel = (byte)Math.Clamp(itemLevel, 1, 100),
        }, picked.Type);
    }

    // One item: its kind, for equipment its slot and level-weighted base, then its rarity (stages 2 to 4).
    Drop? RollOne(PoolState state, int level, int itemLevel, Chances chances, Random rng, in DropContext context,
        bool inMap = false, double dropPenalty = 1.0, DropWeights? weights = null, int equipmentLevelBonus = 0,
        MapMods? mods = null, Func<ItemCatalog.BaseType, bool>? acceptsUniqueBase = null, double quantityScale = 1.0,
        double noRarityShare = 1.0, Func<Random, byte>? rollStrands = null)
    {
        var settings = SystemSettings.Default;
        double currencyWeight = settings.DropWeightCurrency * settings.DropMultiplier("currency") * (weights?.Currency ?? 1);
        double gemWeight = settings.DropWeightGems * settings.DropMultiplier("gems") * (weights?.Gems ?? 1);
        double flaskWeight = settings.DropWeightFlasks * settings.DropMultiplier("flasks") * (weights?.Flasks ?? 1);
        double equipmentWeight = settings.DropWeightEquipment * settings.DropMultiplier("equipment") * (weights?.Equipment ?? 1);
        IReadOnlyList<ResolvedOverlayEntry>? generalWeighted = null;
        IReadOnlyList<ResolvedOverlayEntry>? bossWeighted = null;
        double generalWeight = 0;
        double bossWeight = 0;
        if (state.GeneralOverlays.Count > 0)
        {
            generalWeighted = MatchingWeightedOverlays(state.GeneralOverlays, level, in context);
            for (int i = 0; i < generalWeighted.Count; i++) generalWeight += generalWeighted[i].Entry.Weight;
        }
        if (state.BossOverlays.Count > 0 && (context.IsBoss || context.Source == DropSourceMask.BossBonus))
        {
            bossWeighted = MatchingWeightedOverlays(state.BossOverlays, level, in context);
            for (int i = 0; i < bossWeighted.Count; i++) bossWeight += bossWeighted[i].Entry.Weight;
        }
        double totalWeight = currencyWeight + gemWeight + flaskWeight + equipmentWeight + generalWeight + bossWeight;
        if (totalWeight <= 0) return null;
        double kind = rng.NextDouble() * totalWeight;
        ItemCatalog.BaseType? type = null;
        IReadOnlyList<ItemCatalog.BaseType>? equipmentBases = null;
        if (kind < currencyWeight)
        {
            double keep = dropPenalty * noRarityShare;
            if (keep < 1.0 && rng.NextDouble() >= keep) return null;
            return RollCurrencyDrop(state, level, itemLevel, rng, weights, in context, mods, quantityScale, rarityFactor: chances.RarityFactor);
        }
        else if (kind < currencyWeight + gemWeight)
        {
            if (noRarityShare < 1.0 && rng.NextDouble() >= noRarityShare) return null;
            type = PickGem(state, level, rng, in context);
        }
        else if (kind < currencyWeight + gemWeight + flaskWeight)
        {
            type = PickFlask(state, level, rng, in context);
        }
        else if (kind < currencyWeight + gemWeight + flaskWeight + equipmentWeight)
        {
            type = PickEquipmentBase(state, level, inMap, rng, in context, out equipmentBases);
            if (equipmentLevelBonus != 0) itemLevel = (int)Math.Clamp((long)itemLevel + equipmentLevelBonus, 1, 100);
        }
        else if (kind < currencyWeight + gemWeight + flaskWeight + equipmentWeight + generalWeight && generalWeighted is { Count: > 0 })
        {
            return PickWeightedOverlay(generalWeighted, rng) is { } chosen
                ? CreateOverlayDrop(chosen, level, itemLevel, chances, rng, in context, rollStrands)
                : null;
        }
        else if (bossWeighted is { Count: > 0 })
        {
            return PickWeightedOverlay(bossWeighted, rng) is { } chosen
                ? CreateOverlayDrop(chosen, level, itemLevel, chances, rng, in context, rollStrands)
                : null;
        }
        return type is null ? null : Rolled(state, type, level, itemLevel, chances, rng, in context, inMap: inMap,
            useCategoryUniquePool: true, acceptsUniqueBase: acceptsUniqueBase, mods: mods, equipmentBases: equipmentBases,
            rollStrands: rollStrands);
    }

    IReadOnlyList<ResolvedOverlayEntry> MatchingWeightedOverlays(IReadOnlyList<ResolvedOverlayEntry> overlays, int level, in DropContext context)
    {
        if (overlays.Count == 0) return [];
        var tags = AreaTagsOf(context);
        List<ResolvedOverlayEntry>? hits = null;
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            if (ov.Entry.Chance is > 0 || ov.Entry.Weight <= 0) continue;
            if (ov.BaseType is { } bt && !Allowed(bt, level)) continue;
            if (!ov.Entry.Matches(level, context, tags)) continue;
            (hits ??= []).Add(ov);
        }
        return (IReadOnlyList<ResolvedOverlayEntry>?)hits ?? [];
    }

    static ResolvedOverlayEntry? PickWeightedOverlay(IReadOnlyList<ResolvedOverlayEntry> list, Random rng)
    {
        double total = 0;
        for (int i = 0; i < list.Count; i++) total += Math.Max(0, list[i].Entry.Weight);
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        for (int i = 0; i < list.Count; i++)
        {
            double w = Math.Max(0, list[i].Entry.Weight);
            if (pick < w) return list[i];
            pick -= w;
        }
        return list[^1];
    }

    Drop? CreateOverlayDrop(ResolvedOverlayEntry overlay, int level, int itemLevel, Chances chances, Random rng, in DropContext context,
        Func<Random, byte>? rollStrands = null)
    {
        if (overlay.Unique is { } uq && uniques is not null)
        {
            if (uniques.Create(uq with { ItemLevel = (byte)Math.Clamp(itemLevel, 1, 100) }, rng) is { } item
                && catalog.ByHash(item.TypeHash) is { } uqType)
                return new Drop(item with { Identified = false }, uqType);
            return null;
        }
        if (overlay.BaseType is not { Supported: true } type) return null;
        if (type.Stackable)
            return new Drop(ItemCatalog.Create(type) with
            {
                StackSize = ClampStack(type, overlay.Entry.StackSize),
                ItemLevel = (byte)Math.Clamp(itemLevel, 1, 100),
            }, type);
        return Rolled(CurrentState(), type, level, itemLevel, chances, rng, in context, rollStrands: rollStrands);
    }

    void AppendChanceOverlays(PoolState state, List<Drop> target, int level, int itemLevel, Chances chances, Random rng,
        DropContext context, double quantity, Func<ItemCatalog.BaseType, bool>? accepts = null,
        Func<Random, byte>? rollStrands = null)
    {
        void Eval(IReadOnlyList<ResolvedOverlayEntry> list)
        {
            if (list.Count == 0) return;
            var tags = AreaTagsOf(context);
            for (int i = 0; i < list.Count; i++)
            {
                var ov = list[i];
                if (ov.Entry.Chance is not (> 0 and double baseChance)) continue;
                // First-kill campaign bosses invoke both RollBossFirstKillBonus and Roll; only run overlays that
                // explicitly opted into BossBonus (not default DropSourceMask.All) during BossBonus to avoid double-drops.
                if (context.Source == DropSourceMask.BossBonus && ov.Entry.Sources == DropSourceMask.All) continue;
                if (ov.BaseType is { } bt && !Allowed(bt, level)) continue;
                if (!ov.Entry.Matches(level, context, tags)) continue;
                double effective = context.Source == DropSourceMask.MonsterKill
                    ? Math.Min(1.0, baseChance * quantity)
                    : Math.Min(1.0, baseChance);
                if (effective <= 0 || rng.NextDouble() >= effective) continue;
                if (CreateOverlayDrop(ov, level, itemLevel, chances, rng, in context, rollStrands) is { } drop
                    && (accepts is null || accepts(drop.Type)))
                    target.Add(drop);
            }
        }
        Eval(state.GeneralOverlays);
        if (context.IsBoss || context.Source == DropSourceMask.BossBonus) Eval(state.BossOverlays);
        Eval(state.UniqueOverlays);
    }

    /// <summary>A weighted gem drop from the natural gem pool plus any matching <see cref="DropPoolCategory.Gem"/> overlays
    /// (with natural quality roll). In Ruthless, active skill gems convert to <c>Uncarved Gemstone</c> tokens.</summary>
    public Drop? GemDrop(int level, Random rng, bool supportsOnly = false, DropContext? context = null)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        if (PickGem(state, level, rng, in ctx, supportsOnly) is not { } type) return null;
        byte quality = RollNaturalQuality(type, rng);
        return new Drop(ItemCatalog.Create(type) with
        {
            ItemLevel = catalog.Gem(type) is not null ? (byte)1 : (byte)Math.Clamp(level, 1, 100),
            Quality = quality,
        }, type);
    }

    ItemCatalog.BaseType? PickGem(PoolState state, int level, Random rng, in DropContext context, bool supportsOnly = false)
    {
        var pools = state.Pools;
        var overlays = MatchingOverlays(state.GemOverlays, level, in context);
        List<ResolvedOverlayEntry>? exceptionalOverlays = null;
        List<ResolvedOverlayEntry>? regularOverlays = null;
        for (int i = 0; i < overlays.Count; i++)
        {
            if (overlays[i].Entry.Weight <= 0 || overlays[i].BaseType is not { } bt) continue;
            if (supportsOnly && bt.Class != "Support Skill Gem") continue;
            if (overlays[i].Entry.ExceptionalGem) (exceptionalOverlays ??= []).Add(overlays[i]);
            else (regularOverlays ??= []).Add(overlays[i]);
        }

        if ((pools.ExceptionalGems.Count > 0 || exceptionalOverlays is { Count: > 0 }) && rng.NextDouble() < ExceptionalGemChance)
        {
            var exceptional = pools.ExceptionalGems.Where(g => g.DropLevel <= level && (!supportsOnly || g.Class == "Support Skill Gem")).ToList();
            if (exceptionalOverlays is not { Count: > 0 })
            {
                if (exceptional.Count > 0) return exceptional[rng.Next(exceptional.Count)];
            }
            else
            {
                var weighted = new List<(ItemCatalog.BaseType Value, double Weight)>(exceptional.Count + exceptionalOverlays.Count);
                for (int i = 0; i < exceptional.Count; i++) weighted.Add((exceptional[i], 1.0));
                for (int i = 0; i < exceptionalOverlays.Count; i++) weighted.Add((exceptionalOverlays[i].BaseType!, exceptionalOverlays[i].Entry.Weight));
                if (Pick(weighted, rng) is { } pickedEx) return pickedEx;
            }
        }
        if (!supportsOnly && !hardMode && pools.RareDropOnlyGems.Count > 0 && rng.NextDouble() < RareDropOnlyGemChance)
        {
            var rareGems = pools.RareDropOnlyGems.Where(g => g.DropLevel <= level).ToList();
            if (rareGems.Count > 0) return rareGems[rng.Next(rareGems.Count)];
        }
        // Official PoE Ruthless: monsters drop Support Gems directly (rarely) and Uncarved Gemstones instead of active skill gems.
        if (hardMode && !supportsOnly && regularOverlays is not { Count: > 0 })
        {
            if (rng.NextDouble() < RuthlessUncarvedShare.Value && catalog.Find(UncarvedGemstoneId) is { Supported: true } token)
                return token;
            supportsOnly = true;
        }
        var regular = state.Caches.RegularGems.GetOrAdd((level, supportsOnly), static (key, src) =>
        {
            var list = new List<ItemCatalog.BaseType>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                var g = src[i];
                if (g.DropLevel <= key.Level && (!key.SupportsOnly || g.Class == "Support Skill Gem"))
                    list.Add(g);
            }
            return [.. list];
        }, pools.RegularGems);
        if (regularOverlays is not { Count: > 0 })
            return regular.Length > 0 ? regular[rng.Next(regular.Length)] : null;
        var allRegular = new List<(ItemCatalog.BaseType Value, double Weight)>(regular.Length + regularOverlays.Count);
        for (int i = 0; i < regular.Length; i++) allRegular.Add((regular[i], 1.0));
        for (int i = 0; i < regularOverlays.Count; i++) allRegular.Add((regularOverlays[i].BaseType!, regularOverlays[i].Entry.Weight));
        return Pick(allRegular, rng);
    }

    // Balance flask sub-pools so Tinctures do not take 31% of flask drops (~55% Recovery / 35% Utility / 10% Tincture).
    // Recovery flasks use level-weighted tiering; Utility flasks & Tinctures stay accessible at all levels once unlocked.
    // Flask overlays honor DropPoolEntry.IsUtilityFlask (true -> utility, false -> recovery, null -> infer from BaseType.Class).
    static bool IsUtilityFlaskClass(string itemClass) => itemClass is "UtilityFlask" or "UtilityFlaskCritical";

    static int CountEligible(List<ItemCatalog.BaseType> pool, int level)
    {
        int count = 0;
        for (int i = 0; i < pool.Count; i++)
            if (pool[i].DropLevel <= level) count++;
        return count;
    }

    static ItemCatalog.BaseType? PickEligibleAt(List<ItemCatalog.BaseType> pool, int level, int index)
    {
        for (int i = 0; i < pool.Count; i++)
        {
            if (pool[i].DropLevel > level) continue;
            if (index-- == 0) return pool[i];
        }
        return null;
    }

    static ItemCatalog.BaseType? PickRecoveryFlask(List<ItemCatalog.BaseType> stock, int stockCount,
        IReadOnlyList<ResolvedOverlayEntry> flaskOverlays, double ovWeight, int level, Random rng)
    {
        int maxDropLevel = 0;
        if (stockCount > 0)
        {
            for (int i = 0; i < stock.Count; i++)
                if (stock[i].DropLevel <= level && stock[i].DropLevel > maxDropLevel)
                    maxDropLevel = stock[i].DropLevel;
        }
        double stockTotal = 0;
        if (stockCount > 0)
        {
            for (int i = 0; i < stock.Count; i++)
                if (stock[i].DropLevel <= level)
                    stockTotal += BaseLevelWeight(stock[i].DropLevel, level, maxDropLevel);
        }
        double total = stockTotal + ovWeight;
        if (total <= 0) return null;
        double roll = rng.NextDouble() * total;
        if (roll < stockTotal)
        {
            ItemCatalog.BaseType? lastStock = null;
            for (int i = 0; i < stock.Count; i++)
            {
                if (stock[i].DropLevel > level) continue;
                lastStock = stock[i];
                double w = BaseLevelWeight(stock[i].DropLevel, level, maxDropLevel);
                if (roll < w) return stock[i];
                roll -= w;
            }
            return lastStock;
        }
        double ovPick = roll - stockTotal;
        ItemCatalog.BaseType? lastOv = null;
        for (int i = 0; i < flaskOverlays.Count; i++)
        {
            var ov = flaskOverlays[i];
            double w = ov.Entry.Weight;
            if (w <= 0 || ov.BaseType is not { } bt) continue;
            if (ov.Entry.IsUtilityFlask ?? IsUtilityFlaskClass(bt.Class)) continue;
            lastOv = bt;
            if (ovPick < w) return bt;
            ovPick -= w;
        }
        return lastOv;
    }

    static ItemCatalog.BaseType? PickUniformWithOverlays(List<ItemCatalog.BaseType> stock, int stockCount,
        IReadOnlyList<ResolvedOverlayEntry> overlays, double ovWeight, int level, Random rng, bool? wantUtility)
    {
        if (ovWeight <= 0)
            return stockCount > 0 ? PickEligibleAt(stock, level, rng.Next(stockCount)) : null;
        double stockTotal = stockCount;
        double total = stockTotal + ovWeight;
        if (total <= 0) return null;
        double roll = rng.NextDouble() * total;
        if (roll < stockTotal)
            return PickEligibleAt(stock, level, Math.Min(stockCount - 1, (int)roll));
        double ovPick = roll - stockTotal;
        ItemCatalog.BaseType? lastOv = null;
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            double w = ov.Entry.Weight;
            if (w <= 0 || ov.BaseType is not { } bt) continue;
            if (wantUtility is bool want && (ov.Entry.IsUtilityFlask ?? IsUtilityFlaskClass(bt.Class)) != want)
                continue;
            lastOv = bt;
            if (ovPick < w) return bt;
            ovPick -= w;
        }
        return lastOv;
    }

    ItemCatalog.BaseType? PickFlask(PoolState state, int level, Random rng, in DropContext context)
    {
        var pools = state.Pools;
        int recoveryCount = CountEligible(pools.RecoveryFlasks, level);
        int utilityCount = CountEligible(pools.UtilityFlasks, level);
        int tinctureCount = CountEligible(pools.Tinctures, level);
        var flaskOverlays = MatchingOverlays(state.FlaskOverlays, level, in context);
        var tinctureOverlays = MatchingOverlays(state.TinctureOverlays, level, in context);

        double recoveryOvWeight = 0, utilityOvWeight = 0, tinctureOvWeight = 0;
        for (int i = 0; i < flaskOverlays.Count; i++)
        {
            var ov = flaskOverlays[i];
            if (ov.Entry.Weight <= 0 || ov.BaseType is not { } bt) continue;
            if (ov.Entry.IsUtilityFlask ?? IsUtilityFlaskClass(bt.Class))
                utilityOvWeight += ov.Entry.Weight;
            else
                recoveryOvWeight += ov.Entry.Weight;
        }
        for (int i = 0; i < tinctureOverlays.Count; i++)
        {
            var ov = tinctureOverlays[i];
            if (ov.Entry.Weight > 0 && ov.BaseType is not null)
                tinctureOvWeight += ov.Entry.Weight;
        }

        double wRec = (recoveryCount > 0 || recoveryOvWeight > 0) ? 55.0 : 0;
        double wUtil = (utilityCount > 0 || utilityOvWeight > 0) ? 35.0 : 0;
        double wTinc = (tinctureCount > 0 || tinctureOvWeight > 0) ? 10.0 : 0;
        double total = wRec + wUtil + wTinc;
        if (total <= 0) return null;

        double pick = rng.NextDouble() * total;
        if (pick < wRec)
            return PickRecoveryFlask(pools.RecoveryFlasks, recoveryCount, flaskOverlays, recoveryOvWeight, level, rng);
        if (pick < wRec + wUtil)
            return PickUniformWithOverlays(pools.UtilityFlasks, utilityCount, flaskOverlays, utilityOvWeight, level, rng, wantUtility: true);
        return PickUniformWithOverlays(pools.Tinctures, tinctureCount, tinctureOverlays, tinctureOvWeight, level, rng, wantUtility: null);
    }

    static CachedEquipmentLevel BuildEquipmentLevel(PoolState state, int level, bool inMap)
    {
        var eq = state.Pools.Equipment;
        var slotCum = new List<double>(Slots.Length);
        var perSlot = new List<CachedSlotBases>(Slots.Length);
        double slotSum = 0;
        for (int s = 0; s < Slots.Length; s++)
        {
            var (cls, weight) = Slots[s];
            if (!eq.TryGetValue(cls, out var list)) continue;
            int maxDropLevel = 0;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var (bt, atlas) = list[i];
                if (bt.DropLevel <= level && (inMap || !atlas))
                {
                    count++;
                    if (bt.DropLevel > maxDropLevel) maxDropLevel = bt.DropLevel;
                }
            }
            if (count == 0) continue;
            var bases = new ItemCatalog.BaseType[count];
            var baseCum = new double[count];
            double baseSum = 0;
            int pos = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var (bt, atlas) = list[i];
                if (bt.DropLevel <= level && (inMap || !atlas))
                {
                    bases[pos] = bt;
                    baseSum += BaseLevelWeight(bt.DropLevel, level, maxDropLevel);
                    baseCum[pos] = baseSum;
                    pos++;
                }
            }
            slotSum += Math.Max(0, weight);
            slotCum.Add(slotSum);
            perSlot.Add(new(bases, baseCum, baseSum));
        }
        return new([.. slotCum], slotSum, [.. perSlot]);
    }

    ItemCatalog.BaseType? PickEquipmentBase(PoolState state, int level, bool inMap, Random rng, in DropContext context,
        out IReadOnlyList<ItemCatalog.BaseType>? equipmentBases)
    {
        equipmentBases = null;
        var table = state.Caches.Equipment.GetOrAdd((level, inMap), static (key, s) =>
            BuildEquipmentLevel(s, key.Level, key.InMap), state);
        if (state.EquipmentOverlays.Count > 0)
        {
            var overlays = MatchingOverlays(state.EquipmentOverlays, level, in context);
            if (overlays.Count > 0)
            {
                double stockTotal = table.SlotTotal;
                double ovTotal = 0;
                for (int i = 0; i < overlays.Count; i++)
                    if (overlays[i].BaseType is not null && overlays[i].Entry.Weight > 0 && (inMap || !overlays[i].Entry.AtlasOnly))
                        ovTotal += overlays[i].Entry.Weight;
                if (ovTotal > 0)
                {
                    double total = stockTotal + ovTotal;
                    double roll = rng.NextDouble() * total;
                    if (roll >= stockTotal)
                    {
                        double ovPick = roll - stockTotal;
                        ItemCatalog.BaseType? last = null;
                        for (int i = 0; i < overlays.Count; i++)
                        {
                            var ov = overlays[i];
                            if (ov.BaseType is not { } bt || ov.Entry.Weight <= 0 || (!inMap && ov.Entry.AtlasOnly)) continue;
                            last = bt;
                            if (ovPick < ov.Entry.Weight) return bt;
                            ovPick -= ov.Entry.Weight;
                        }
                        return last;
                    }
                }
            }
        }
        if (table.PerSlot.Length == 0 || table.SlotTotal <= 0) return null;
        int slotIdx = BinarySearchCum(table.SlotCumWeights, rng.NextDouble() * table.SlotTotal);
        var slotBases = table.PerSlot[slotIdx];
        equipmentBases = slotBases.Bases;
        if (slotBases.Bases.Length == 0) return null;
        if (slotBases.Bases.Length == 1) return slotBases.Bases[0];
        if (slotBases.Total <= 0) return slotBases.Bases[rng.Next(slotBases.Bases.Length)];
        return slotBases.Bases[BinarySearchCum(slotBases.CumWeights, rng.NextDouble() * slotBases.Total)];
    }

    // Level-weighted base tiering: strongly favours bases within ~16 levels of the highest available tier and
    // progressively retires obsolete low-level bases (while still letting low-tier bases appear rarely).
    static double BaseLevelWeight(int baseDropLevel, int monsterLevel, int maxDropLevel)
    {
        int effectiveCap = Math.Min(monsterLevel, maxDropLevel);
        int gap = Math.Max(0, effectiveCap - baseDropLevel);
        if (gap <= 8) return 1.0;
        if (gap <= 16) return 0.55;
        if (gap <= 24) return 0.20;
        if (gap <= 35) return 0.05;
        return 0.01;
    }

    public static ItemCatalog.BaseType PickLevelWeighted(IReadOnlyList<ItemCatalog.BaseType> bases, int monsterLevel, Random rng)
    {
        if (bases.Count == 1) return bases[0];
        int maxDropLevel = 0;
        for (int i = 0; i < bases.Count; i++)
            if (bases[i].DropLevel > maxDropLevel) maxDropLevel = bases[i].DropLevel;
        double total = 0;
        for (int i = 0; i < bases.Count; i++)
            total += BaseLevelWeight(bases[i].DropLevel, monsterLevel, maxDropLevel);
        if (total <= 0) return bases[rng.Next(bases.Count)];
        double pick = rng.NextDouble() * total;
        for (int i = 0; i < bases.Count; i++)
        {
            double w = BaseLevelWeight(bases[i].DropLevel, monsterLevel, maxDropLevel);
            if (pick < w) return bases[i];
            pick -= w;
        }
        return bases[^1];
    }

    static readonly string[] EldritchArmourClasses = ["Body Armour", "Helmet", "Gloves", "Boots"];

    /// <summary>Rolls a rare armour piece (Helmet/Body Armour/Gloves/Boots) using normal equipment drop-pool eligibility,
    /// level-weighted base selection, natural quality, and normal drop sockets and links.</summary>
    public Drop? RollRareArmour(int monsterLevel, MonsterRarity rarity, Random rng, bool inMap = true, DropContext? context = null)
    {
        var state = CurrentState();
        int level = Math.Clamp(monsterLevel, 1, 100);
        int itemLevel = Math.Clamp(level + ItemLevelBonus(rarity), 1, 100);
        var pools = state.Pools.Equipment;
        var eligibleSlots = new List<string>(EldritchArmourClasses.Length);
        for (int i = 0; i < EldritchArmourClasses.Length; i++)
        {
            string cls = EldritchArmourClasses[i];
            if (pools.TryGetValue(cls, out var list)
                && list.Any(t => t.Type.Supported && t.Type.CanBeMirrored && t.Type.DropLevel <= level && (inMap || !t.Atlas)))
                eligibleSlots.Add(cls);
        }
        if (eligibleSlots.Count == 0) return null;
        string chosenClass = eligibleSlots[rng.Next(eligibleSlots.Count)];
        var bases = pools[chosenClass]
            .Where(t => t.Type.Supported && t.Type.CanBeMirrored && t.Type.DropLevel <= level && (inMap || !t.Atlas))
            .Select(t => t.Type)
            .ToList();
        if (bases.Count == 0) return null;
        var type = PickLevelWeighted(bases, level, rng);
        var (sockets, links) = catalog.DropSockets(type, itemLevel, rng);
        byte quality = RollNaturalQuality(type, rng);
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with
        {
            ItemLevel = (byte)itemLevel,
            Quality = quality,
        };
        if (rolls is not null)
            item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
        return new Drop(item, type);
    }

    /// <summary>A base type as a monster of this level and rarity drops it: its sockets, and for equipment, jewels and
    /// flasks a rarity by the kill's chances (as <see cref="Roll"/>: unique, rare, magic, else normal). Null when it is
    /// none the server can create.</summary>
    public Drop? RollBase(ItemCatalog.BaseType type, int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity = 0,
        double rarityMultiplier = 1, DropContext? context = null) =>
        RollBase(type, monsterLevel, rarity, rng, increasedRarity, rarityMultiplier, context, rollStrands: null);

    public Drop? RollBase(ItemCatalog.BaseType type, int monsterLevel, MonsterRarity rarity, Random rng, int increasedRarity,
        double rarityMultiplier, DropContext? context, Func<Random, byte>? rollStrands)
    {
        if (!type.Supported) return null;
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill, rarity);
        var chances = KillChances(rarity, increasedRarity, rarityMultiplier);
        return Rolled(state, type, monsterLevel, monsterLevel + ItemLevelBonus(rarity), chances, rng, in ctx,
            rollStrands: rollStrands);
    }

    /// <summary>One bonus equipment slot using eligible level-weighted bases and the kill's rarity chances.</summary>
    public Drop? RollEquipmentSlot(string itemClass, int monsterLevel, MonsterRarity rarity, Random rng, bool inMap,
        int increasedRarity, double rarityMultiplier, DropContext? context)
    {
        var state = CurrentState();
        if (!state.Pools.Equipment.TryGetValue(itemClass, out var pool)) return null;
        var bases = pool.Where(entry => entry.Type.DropLevel <= monsterLevel && (inMap || !entry.Atlas))
            .Select(entry => entry.Type).ToList();
        if (bases.Count == 0) return null;
        var type = PickLevelWeighted(bases, monsterLevel, rng);
        var chances = KillChances(rarity, increasedRarity, rarityMultiplier) with { Magic = 1 };
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill, rarity);
        return Rolled(state, type, monsterLevel, monsterLevel + ItemLevelBonus(rarity), chances, rng, in ctx,
            inMap: inMap, useCategoryUniquePool: true, acceptsUniqueBase: candidate => candidate.Class == itemClass, equipmentBases: bases);
    }

    static bool RollsRarity(ItemCatalog.BaseType type) => EquipmentClasses.Contains(type.Class) || type.Class is "Jewel" or "AbyssJewel";

    static bool IsFlask(ItemCatalog.BaseType type) =>
        type.Class is "LifeFlask" or "ManaFlask" or "HybridFlask" or "UtilityFlask" or "UtilityFlaskCritical";

    // Quality rolled for the rolled base only carries over to a unique whose own base can have quality (a unique ring, belt or quiver never gets it).
    static byte UniqueQuality(Drop uniqueDrop, byte rolledQuality) =>
        uniqueDrop.Type.Components.Contains("Quality") ? Math.Max(uniqueDrop.Item.Quality, rolledQuality) : uniqueDrop.Item.Quality;

    // Natural 1-20% quality roll weighted toward lower values (mean ~8-9%) on equipment, flasks and gems.
    static byte RollNaturalQuality(ItemCatalog.BaseType type, Random rng)
    {
        if (!type.Components.Contains("Quality")) return 0;
        double chance = SystemSettings.Default.DropNaturalQualityChancePct / 100.0;
        if (chance <= 0 || rng.NextDouble() >= chance) return 0;
        return (byte)Math.Clamp(1 + (int)(Math.Pow(rng.NextDouble(), 1.5) * 20), 1, 20);
    }

    Drop? Rolled(PoolState state, ItemCatalog.BaseType type, int level, int itemLevel, Chances chances, Random rng,
        in DropContext context, bool inMap = false, bool useCategoryUniquePool = false,
        Func<ItemCatalog.BaseType, bool>? acceptsUniqueBase = null, MapMods? mods = null,
        IReadOnlyList<ItemCatalog.BaseType>? equipmentBases = null, Func<Random, byte>? rollStrands = null)
    {
        bool strandsAttempted = false;
        if (context.AdjustItemLevel is { } adjust && catalog.Gem(type) is null && !type.Stackable)
            itemLevel = Math.Clamp(adjust(itemLevel, rng), 1, 100);
        Item CreateBase(ItemCatalog.BaseType type)
        {
            var (sockets, links) = catalog.DropSockets(type, itemLevel, rng);
            byte quality = RollNaturalQuality(type, rng);
            if (mods is not null && quality < 20)
            {
                if (IsFlask(type) && mods.Get(Stat.MapFlasksDropWithMaxQualityChancePct) is int fPct and > 0 && rng.Next(100) < fPct)
                    quality = 20;
                else if (type.Components.Contains("Weapon") && mods.Get(Stat.MapWeaponsDrop20PctQualityPctChance) is int wPct and > 0 && rng.Next(100) < wPct)
                    quality = 20;
            }
            return ItemCatalog.Create(type, sockets, links, random: rng) with
            {
                // A dropped gem is unlevelled, like a vendor's: its level comes from its experience (ItemCatalog.GemLevel).
                ItemLevel = catalog.Gem(type) is not null ? (byte)1 : (byte)Math.Clamp(itemLevel, 1, 100),
                Quality = quality,
            };
        }

        var item = CreateBase(type);
        byte quality = item.Quality;
        if (rolls is not null && RollsRarity(type))
        {
            // Magic, rare and unique items drop unidentified (a Scroll of Wisdom identifies them, C→S 0x71).
            bool rolledUnique = rng.NextDouble() < chances.Unique;
            if (rolledUnique && RollUniqueOutcome(state, type, level, itemLevel, inMap, useCategoryUniquePool, acceptsUniqueBase, rng, in context, chances.RarityFactor) is { } uniqueDrop)
            {
                item = uniqueDrop.Item with { Identified = false, Quality = UniqueQuality(uniqueDrop, quality) };
                type = uniqueDrop.Type;
            }
            else
            {
                var rarity = rolledUnique || rng.NextDouble() < chances.Rare ? ItemRarity.Rare
                    : type.Class is "Jewel" or "AbyssJewel" || rng.NextDouble() < chances.Magic
                        ? ItemRarity.Magic : ItemRarity.Normal;
                if (!item.Corrupted && CurrencyEffects.MemoryStrandEquipment(type) && rollStrands is not null)
                {
                    strandsAttempted = true;
                    if (rollStrands(rng) is > 0 and byte strands)
                    {
                        // shortcut: 3.28 specifies a higher base bias, but gives no weights; keep the higher of two eligible rolls.
                        if (equipmentBases is { Count: > 1 } && PickLevelWeighted(equipmentBases, level, rng) is { } next
                            && next.DropLevel > type.DropLevel)
                        {
                            type = next;
                            item = CreateBase(type);
                        }
                        item = item with { MemoryStrands = strands };
                    }
                }
                if (rarity != ItemRarity.Normal)
                    item = rolls.RollStrandedDrop(item, rarity, rng) with { Identified = false };
            }
        }
        else if (rolls is not null && IsFlask(type))
        {
            // Life, Mana, Hybrid and Utility flasks can roll Unique (if eligible) or Magic (~18%+ scaled by IIR).
            bool rolledUnique = rng.NextDouble() < chances.Unique;
            if (rolledUnique && RollUniqueOutcome(state, type, level, itemLevel, inMap, useCategoryUniquePool, acceptsUniqueBase, rng, in context, chances.RarityFactor) is { } uniqueDrop)
            {
                item = uniqueDrop.Item with { Identified = false, Quality = UniqueQuality(uniqueDrop, quality) };
                type = uniqueDrop.Type;
            }
            else if (rolledUnique || rng.NextDouble() < chances.Magic)
                item = rolls.Roll(item, ItemRarity.Magic, rng) with { Identified = false };
        }
        else if (rolls is not null && type.Class == "Tincture")
        {
            // Tinctures are magic-only (plus unique): never roll rare on drop.
            bool rolledUnique = rng.NextDouble() < chances.Unique;
            if (rolledUnique && RollUniqueOutcome(state, type, level, itemLevel, inMap, useCategoryUniquePool, acceptsUniqueBase, rng, in context, chances.RarityFactor) is { } uniqueDrop)
            {
                item = uniqueDrop.Item with { Identified = false, Quality = UniqueQuality(uniqueDrop, quality) };
                type = uniqueDrop.Type;
            }
            else
                item = rolls.Roll(item, ItemRarity.Magic, rng) with { Identified = false };
        }
        return new Drop(item, type) { StrandsRolled = strandsAttempted };
    }

    Drop? RollUniqueOutcome(PoolState state, ItemCatalog.BaseType type, int level, int itemLevel, bool inMap,
        bool useCategoryUniquePool, Func<ItemCatalog.BaseType, bool>? acceptsUniqueBase, Random rng, in DropContext context,
        double rarityFactor)
    {
        // Keep runtime-overlaid custom bases on their exact base rather than swapping them into an unrelated stock unique.
        if (useCategoryUniquePool && (state.OverlayBaseIds.Count == 0 || !state.OverlayBaseIds.Contains(type.Id)))
            return UniqueFromCategory(state, type, level, itemLevel, inMap, rng, in context, rarityFactor, acceptsUniqueBase);
        if (Unique(state, type, level, itemLevel, rng, in context) is { } u)
            return new Drop(u, catalog.ByHash(u.TypeHash) ?? type);
        return null;
    }

    static readonly LootConstant RecoveryFlaskDensity = new("drop_engine.unique_density.recovery_flask", 0.12);
    static readonly LootConstant UtilityFlaskDensity = new("drop_engine.unique_density.utility_flask", 0.28);
    static readonly LootConstant TinctureDensity = new("drop_engine.unique_density.tincture", 0.12);

    /// <summary>Rolls a drop-eligible unique from the matching category pool (Equipment, Recovery Flask, Utility Flask,
    /// Tincture, or Jewel) weighted purely by calibrated unique tier weights — eliminating normal/rare base-level decay
    /// distortion against low-level chase bases (e.g. Heavy Belt, Leather Belt, Simple Robe). Sub-pools with tiny unique
    /// counts (Recovery/Utility Flasks, Tinctures) apply density normalization so flasks and tinctures match retail
    /// share (~2–3% of total uniques instead of ~14%).</summary>

    Drop? UniqueFromCategory(PoolState state, ItemCatalog.BaseType rolledType, int monsterLevel, int itemLevel, bool inMap,
        Random rng, in DropContext context, double rarityFactor, Func<ItemCatalog.BaseType, bool>? acceptsBase = null)
    {
        if (state.Uniques is not { } index) return null;
        (UniqueEntry[] pool, int poolId, double densityScale) = rolledType.Class is "LifeFlask" or "ManaFlask" or "HybridFlask"
            ? (index.RecoveryFlaskPool, 1, RecoveryFlaskDensity.Value)
            : rolledType.Class is "UtilityFlask" or "UtilityFlaskCritical"
                ? (index.UtilityFlaskPool, 2, UtilityFlaskDensity.Value)
                : rolledType.Class == "Tincture"
                    ? (index.TincturePool, 3, TinctureDensity.Value)
                    : rolledType.Class is "Jewel" or "AbyssJewel"
                        ? (index.JewelPool, 4, 1.0)
                        : (index.EquipmentPool, 0, 1.0);
        if (densityScale < 1.0 && rng.NextDouble() >= densityScale) return null;
        return PickFromUniquePool(state, pool, poolId, monsterLevel, itemLevel, inMap, rng, context, acceptsBase, out _,
            TierPicks(TieredPick.Unique, rarityFactor));
    }

    /// <summary>Picks a drop-eligible unique from the global droppable pool (optionally filtered by
    /// <paramref name="acceptsBase"/>), weighted purely by calibrated unique tier weights. Respects
    /// <c>encounter_only</c>, <c>unique_drop_levels</c>, mod level requirements, runtime overlays, and Atlas-base map gating.</summary>
    public Drop? UniqueDrop(int monsterLevel, Random rng, Func<ItemCatalog.BaseType, bool>? acceptsBase = null,
        int? itemLevel = null, bool inMap = true, DropContext? context = null) =>
        UniqueDrop(monsterLevel, rng, out _, acceptsBase, itemLevel, inMap, context);

    /// <summary>Picks a drop-eligible unique from the global droppable pool and outputs its resolved unique name.</summary>
    public Drop? UniqueDrop(int monsterLevel, Random rng, out string uniqueName,
        Func<ItemCatalog.BaseType, bool>? acceptsBase = null, int? itemLevel = null, bool inMap = true,
        DropContext? context = null)
    {
        uniqueName = "";
        var state = CurrentState();
        if (state.Uniques is not { } index) return null;
        int clamped = Math.Clamp(monsterLevel, 1, 100);
        int ilvl = Math.Clamp(itemLevel ?? clamped, 1, 100);
        var ctx = context is { } rawCtx ? NormalizeContext(rawCtx, rawCtx.Source) : (DropContext?)null;
        return PickFromUniquePool(state, index.AllDroppable, 6, clamped, ilvl, inMap, rng, ctx, acceptsBase, out uniqueName);
    }

    // Unique maps excluded from core random unique-map drops (Synthesis boss drops, Delve Ahuatotli exclusive,
    // 4-Agnerod vendor recipe, Grand Heist Replicas, and T16 Vaal-corruption-only Vaal Temple).
    static readonly HashSet<string> ExcludedCoreUniqueMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cortex",
        "Altered Distant Memory",
        "Augmented Distant Memory",
        "Twisted Distant Memory",
        "Rewritten Distant Memory",
        "Doryani's Machinarium",
        "The Vinktar Square",
        "Replica Cortex",
        "Replica Pillars of Arun",
        "Replica Poorjoy's Asylum",
        "Vaal Temple",
        "Untainted Paradise",
        "The Perandus Manor",
        "The Beachhead",
        "Infused Beachhead",
        "The Tower of Ordeals",
    };

    /// <summary>Picks a drop-eligible core unique map from <c>UniqueMaps</c> / <see cref="ItemCatalog.MapStock"/>
    /// (excluding drop-disabled, Synthesis, Delve, vendor-recipe, and Replica unique maps).</summary>
    public Drop? UniqueMapDrop(int monsterLevel, Random rng, int? itemLevel = null, DropContext? context = null)
    {
        var state = CurrentState();
        if (state.Uniques is not { } index) return null;
        int clamped = Math.Clamp(monsterLevel, 1, 100);
        int ilvl = Math.Clamp(itemLevel ?? clamped, 1, 100);
        if (index.CoreUniqueMaps.Length > 0)
        {
            double total = 0;
            for (int i = 0; i < index.CoreUniqueMaps.Length; i++)
                if (index.CoreUniqueMaps[i].Weight > 0) total += index.CoreUniqueMaps[i].Weight;
            if (total > 0)
            {
                double pick = rng.NextDouble() * total;
                UniqueMapEntry? chosen = null;
                for (int i = 0; i < index.CoreUniqueMaps.Length; i++)
                {
                    var e = index.CoreUniqueMaps[i];
                    if (e.Weight <= 0) continue;
                    chosen = e;
                    if (pick < e.Weight) break;
                    pick -= e.Weight;
                }
                if (chosen is not null)
                {
                    // The catalogue's unique map carries its fixed mods (world.db unique_items); the stock entry is the
                    // bare identity, for a map the catalogue does not list.
                    var made = uniques?.NamedMap(chosen.Stock.Name, rng) ?? chosen.Stock.Item;
                    var madeType = catalog.ByHash(made.TypeHash) ?? chosen.Stock.Type;
                    return new Drop(made with { ItemLevel = (byte)ilvl, Identified = false }, madeType);
                }
            }
        }
        if (index.MapPool.Length == 0) return null;
        var ctx = context is { } rawCtx ? NormalizeContext(rawCtx, rawCtx.Source) : (DropContext?)null;
        return PickFromUniquePool(state, index.MapPool, 5, clamped, ilvl, inMap: true, rng, ctx, acceptsBase: null, out _);
    }

    /// <summary>Returns the tier label (<c>T0</c>..<c>T5</c>, <c>TF</c>, <c>boss</c>) of <paramref name="name"/> from
    /// <c>unique_drop_levels</c>, or derives it from the unscaled stock weight when the table is absent.</summary>
    public string UniqueTierOf(string name)
    {
        if (_dropDataProvider.Current.UniqueDropLevelsOrEmpty.TryGetValue(name, out var row))
            return row.Tier;
        double w = StockUniqueWeight(name);
        if (w <= 0.002) return "T0";
        if (w <= 0.006) return "T1";
        if (w <= 0.025) return "T2";
        if (w <= 0.12) return "T3";
        if (w <= 0.36) return "T4";
        return "T5";
    }

    // Cached cumulative weighted selection for unfiltered stock unique pools; falls back to allocation-free two-pass scan
    // when acceptsBase or context-gated overlays apply.
    Drop? PickFromUniquePool(PoolState state, UniqueEntry[] pool, int poolId, int monsterLevel, int itemLevel, bool inMap,
        Random rng, DropContext? context, Func<ItemCatalog.BaseType, bool>? acceptsBase, out string chosenName, double picks = 1)
    {
        chosenName = "";
        if (uniques is null || pool.Length == 0) return null;
        UniqueEntry? chosen = null;
        if (picks != 1)
        {
            UniqueEntry[] able = [.. pool.Where(e => e.DropLevel <= monsterLevel && (inMap || !e.IsAtlas) && acceptsBase?.Invoke(e.BaseType) != false)];
            var weights = RarestOfPicks([.. able.Select(e => e.HasOverlay ? UniqueWeight(state, e.Definition.Name, monsterLevel, context) : e.Weight)
                .Select(w => (w, w))], picks);
            if (!weights.Any(w => w > 0)) return null;
            double pick = rng.NextDouble();
            for (int i = 0; i < able.Length; i++)
            {
                if (weights[i] <= 0) continue;
                chosen = able[i];
                if (pick < weights[i]) break;
                pick -= weights[i];
            }
        }
        else if (acceptsBase is null && state.Uniques is { HasAnyOverlay: false })
        {
            var cached = state.Caches.UniquePools.GetOrAdd((poolId, monsterLevel, inMap), static (key, src) =>
            {
                var entries = new List<UniqueEntry>(src.Length);
                var cum = new List<double>(src.Length);
                double sum = 0, maxW = 0;
                for (int i = 0; i < src.Length; i++)
                {
                    var e = src[i];
                    if (e.DropLevel > key.Level || (!key.InMap && e.IsAtlas) || !(e.Weight > 0) || !double.IsFinite(e.Weight)) continue;
                    if (e.Weight > maxW) maxW = e.Weight;
                    sum += e.Weight;
                    entries.Add(e);
                    cum.Add(sum);
                }
                if (!double.IsFinite(sum) && maxW > 0)
                {
                    sum = 0;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        sum += entries[i].Weight / maxW;
                        cum[i] = sum;
                    }
                    if (!double.IsFinite(sum)) sum = 0;
                }
                return new([.. entries], [.. cum], sum);
            }, pool);
            if (cached.Total <= 0 || !double.IsFinite(cached.Total) || cached.Entries.Length == 0) return null;
            chosen = cached.Entries[BinarySearchCum(cached.CumWeights, rng.NextDouble() * cached.Total)];
        }
        else
        {
            double total = 0, maxW = 0;
            for (int i = 0; i < pool.Length; i++)
            {
                var e = pool[i];
                if (e.DropLevel > monsterLevel) continue;
                if (!inMap && e.IsAtlas) continue;
                if (acceptsBase is not null && !acceptsBase(e.BaseType)) continue;
                double w = e.HasOverlay ? UniqueWeight(state, e.Definition.Name, monsterLevel, context) : e.Weight;
                if (w > 0 && double.IsFinite(w))
                {
                    if (w > maxW) maxW = w;
                    total += w;
                }
            }
            if (total <= 0) return null;
            double scale = 1;
            if (!double.IsFinite(total))
            {
                scale = maxW;
                total = 0;
                for (int i = 0; i < pool.Length; i++)
                {
                    var e = pool[i];
                    if (e.DropLevel > monsterLevel) continue;
                    if (!inMap && e.IsAtlas) continue;
                    if (acceptsBase is not null && !acceptsBase(e.BaseType)) continue;
                    double w = e.HasOverlay ? UniqueWeight(state, e.Definition.Name, monsterLevel, context) : e.Weight;
                    if (w > 0 && double.IsFinite(w)) total += w / scale;
                }
                if (total <= 0 || !double.IsFinite(total)) return null;
            }
            double pick = rng.NextDouble() * total;
            for (int i = 0; i < pool.Length; i++)
            {
                var e = pool[i];
                if (e.DropLevel > monsterLevel) continue;
                if (!inMap && e.IsAtlas) continue;
                if (acceptsBase is not null && !acceptsBase(e.BaseType)) continue;
                double w = e.HasOverlay ? UniqueWeight(state, e.Definition.Name, monsterLevel, context) : e.Weight;
                if (!(w > 0) || !double.IsFinite(w)) continue;
                if (scale != 1) w /= scale;
                chosen = e;
                if (pick < w) break;
                pick -= w;
            }
        }
        if (chosen is null) return null;
        if (uniques.Create(chosen.Definition with { ItemLevel = (byte)Math.Clamp(itemLevel, 1, 100) }, rng) is not { } item)
            return null;
        var outType = catalog.ByHash(item.TypeHash) ?? chosen.BaseType;
        item = UniqueCatalog.WithUniqueSockets(item, outType, catalog, rng, naturalDropSockets: true);
        chosenName = chosen.Definition.Name;
        return new Drop(item with { Identified = false }, outType);
    }

    /// <summary>Try rolling a drop-eligible unique of <paramref name="type"/> at <paramref name="monsterLevel"/>, respecting
    /// encounter-only exclusions, T0 drop-level floors, unique weights, and runtime unique overlays.</summary>
    public Item? TryUnique(ItemCatalog.BaseType type, int monsterLevel, int itemLevel, Random rng, DropContext? context = null)
    {
        var state = CurrentState();
        var ctx = NormalizeContext(context, DropSourceMask.MonsterKill);
        return Unique(state, type, monsterLevel, itemLevel, rng, in ctx);
    }

    /// <summary>Whether <paramref name="definition"/> is eligible for general drops at <paramref name="monsterLevel"/>
    /// (not encounter-only, and meeting both its mod-derived drop level and T0 drop-level floor).</summary>
    public bool IsDropEligibleUnique(UniqueCatalog.Definition definition, int monsterLevel, DropContext? context = null)
    {
        if (definition.EncounterOnly || definition.Corrupted) return false;
        var state = CurrentState();
        if (context is { } rawCtx && state.UniqueOverlaysByName.TryGetValue(UniqueCatalog.NameKey(definition.Name), out var ovList))
        {
            var ctx = NormalizeContext(rawCtx, rawCtx.Source);
            var tags = AreaTagsOf(ctx);
            bool anyMatched = false;
            for (int i = 0; i < ovList.Count; i++)
                if (ovList[i].Entry.Matches(monsterLevel, ctx, tags)) { anyMatched = true; break; }
            if (!anyMatched && uniques?.OverlayWeight(definition.Name, hardMode) is null
                && (uniques is null || !uniques.HasStockDefinition(definition.Name)))
                return false;
        }
        if (state.Uniques is { } index
            && index.ByBase.TryGetValue(definition.BaseTypeId, out var entries))
        {
            foreach (var entry in entries)
                if (ReferenceEquals(entry.Definition, definition)
                    || entry.Definition.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase))
                    return entry.DropLevel <= monsterLevel;
        }
        return EffectiveUniqueDropLevel(state.DropData, definition, _uniqueWeightProvider.HasTable || _uniqueWeightsFile.Count > 0, state.UniqueOverlaysByName) <= monsterLevel;
    }

    // Endgame T0 uniques whose low-level base types (e.g. Leather/Heavy Belt, Paua Amulet) would otherwise allow them
    // to leak into Acts 4-5 campaign areas; enforce a minimum drop level of 75.
    static readonly HashSet<string> TierZeroUniques = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mageblood", "Headhunter", "The Squire", "Kalandra's Touch", "Defiance of Destiny",
        "Reefbane", "The Wellhook", "Rakiata's Dance", "Soul Taker", "Voltaxic Rift",
        "Bino's Kitchen Knife", "Marohi Erqi", "Bloodseeker", "Lioneye's Glare", "Divinarius",
        "Essentia Sanguis", "Kingmaker", "Varunastra", "Original Sin", "Stasis Prison",
        "Angler's Plait", "Echoforge", "Starforge", "Voidforge", "Atziri's Disfavour",
        "The Saviour", "Hateforge", "Uul-Netol's Vow", "Nimis",
    };

    const int TierZeroMinDropLevel = 75;

    int EffectiveUniqueDropLevel(DropDataProvider.Snapshot dropData, UniqueCatalog.Definition definition, bool hasWeights,
        Dictionary<string, List<ResolvedOverlayEntry>> uniqueOverlaysByName)
    {
        int dropLevel = UniqueDropLevel(definition, catalog.Find(definition.BaseTypeId)?.DropLevel ?? 1, catalog.Mods);
        if (dropData.UniqueDropLevelsOrEmpty.TryGetValue(definition.Name, out var row))
            dropLevel = Math.Max(dropLevel, row.MinDropLevel);
        if (definition.MinDropLevel is int minFloor && minFloor > 0)
            dropLevel = Math.Max(dropLevel, minFloor);
        bool isOverlay = uniqueOverlaysByName.ContainsKey(UniqueCatalog.NameKey(definition.Name))
            || uniques?.OverlayWeight(definition.Name, hardMode) is not null;
        if (TierZeroUniques.Contains(definition.Name)
            || (!isOverlay && hasWeights && StockUniqueWeight(definition.Name) is > 0 and <= 0.002))
            dropLevel = Math.Max(dropLevel, TierZeroMinDropLevel);
        return dropLevel;
    }

    /// <summary>Default unique pool weight cap (~2900/3000 of T5 = 0.42, matching poewiki's gold-gambling and
    /// Orb of Chance pool-weight model): a single T5 unique (0.42) reaches the cap.</summary>
    public const double DefaultUniquePoolWeightCap = 0.406;

    static readonly LootConstant CoreUniqueMapDefaultWeight = new("drop_engine.core_unique_map.default_weight", 0.20);

    /// <summary>Active unique pool weight cap from <c>loot_constants</c> (<c>drop_engine.unique_pool_weight_cap</c>),
    /// for Orb of Chance, Crafting Bench Action 7 and gold gambling. World and encounter rolls keep their 1.0 cap.</summary>
    public double EffectiveUniquePoolWeightCap() => EffectiveUniquePoolWeightCap(CurrentState().DropData);

    static double EffectiveUniquePoolWeightCap(DropDataProvider.Snapshot dropData) =>
        dropData.LootConstantsOrEmpty.TryGetValue("drop_engine.unique_pool_weight_cap", out var row)
        && double.IsFinite(row.Value) && row.Value > 0
            ? row.Value
            : DefaultUniquePoolWeightCap;

    bool IsTierZero(DropDataProvider.Snapshot dropData, string name)
    {
        if (dropData.UniqueDropLevelsOrEmpty.TryGetValue(name, out var row))
            return row.Tier.Equals("T0", StringComparison.OrdinalIgnoreCase);
        return TierZeroUniques.Contains(name)
            || ((_uniqueWeightProvider.HasTable || _uniqueWeightsFile.Count > 0)
                && StockUniqueWeight(name) is > 0 and <= 0.002);
    }

    double ScaledStockUniqueWeight(DropDataProvider.Snapshot dropData, string name)
    {
        double w = StockUniqueWeight(name);
        if (w <= 0) return 0;
        if (!IsTierZero(dropData, name)) return w;
        double mult = SystemSettings.Default.UniqueT0WeightMultiplier;
        return double.IsFinite(mult) && mult >= 0 ? w * mult : w;
    }

    UniqueIndex? BuildUniqueIndex(DropDataProvider.Snapshot dropData,
        Dictionary<string, List<ResolvedOverlayEntry>> uniqueOverlaysByName, DropDataDiagnostics diag)
    {
        if (uniques is null) return null;
        var all = uniques.All;
        var byBase = new Dictionary<string, List<UniqueEntry>>(StringComparer.Ordinal);
        var equipment = new List<UniqueEntry>();
        var recoveryFlasks = new List<UniqueEntry>();
        var utilityFlasks = new List<UniqueEntry>();
        var tinctures = new List<UniqueEntry>();
        var jewels = new List<UniqueEntry>();
        var mapUniques = new List<UniqueEntry>();
        var allDroppable = new List<UniqueEntry>();
        bool hasWeights = _uniqueWeightProvider.HasTable || _uniqueWeightsFile.Count > 0;
        foreach (var definition in all)
        {
            if (definition.EncounterOnly || definition.Corrupted) continue;
            if (catalog.Find(definition.BaseTypeId) is not { Supported: true } baseType) continue;
            int dropLevel = EffectiveUniqueDropLevel(dropData, definition, hasWeights, uniqueOverlaysByName);
            bool hasOverlay = uniqueOverlaysByName.ContainsKey(UniqueCatalog.NameKey(definition.Name));
            double weight = hasOverlay
                ? 0
                : uniques.OverlayWeight(definition.Name, hardMode) is double ow
                    ? Math.Max(0, ow)
                    : ScaledStockUniqueWeight(dropData, definition.Name);
            bool isAtlas = baseType.Tags.Contains("atlas_base_type");
            var entry = new UniqueEntry(definition, baseType, dropLevel, isAtlas, weight, hasOverlay);
            if (!byBase.TryGetValue(definition.BaseTypeId, out var list)) byBase[definition.BaseTypeId] = list = [];
            list.Add(entry);
            // General droppable pools require positive weight (or a context-gated overlay) and a droppable (or Map /
            // global unique-only base such as Mirrored Ring, Hallowed Hybrid Flask, Ornate Quiver, Steelwood Bow) base.
            if (weight <= 0 && !hasOverlay) continue;
            bool baseOk = Droppable(baseType)
                || baseType.Id.EndsWith("/MirrorRing", StringComparison.Ordinal)
                || baseType.Id.EndsWith("/FlaskHybrid6", StringComparison.Ordinal)
                || baseType.Id.EndsWith("/Quiver14", StringComparison.Ordinal)
                || baseType.Id.EndsWith("/BowM2", StringComparison.Ordinal)
                || baseType.Class == "Map";
            if (!baseOk) continue;
            if (baseType.Class == "Map") { mapUniques.Add(entry); continue; }
            allDroppable.Add(entry);
            if (baseType.Class is "LifeFlask" or "ManaFlask" or "HybridFlask") recoveryFlasks.Add(entry);
            else if (baseType.Class is "UtilityFlask" or "UtilityFlaskCritical") utilityFlasks.Add(entry);
            else if (baseType.Class == "Tincture") tinctures.Add(entry);
            else if (baseType.Class is "Jewel" or "AbyssJewel") jewels.Add(entry);
            else if (EquipmentClasses.Contains(baseType.Class)) equipment.Add(entry);
        }
        // Populate droppable core unique maps from ItemCatalog.MapStock (UniqueMaps.dat), excluding client-disabled
        // maps (IsDropDisabled = 1) and Synthesis/Delve/Vendor/Replica/Vaal Temple exclusives.
        var disabledUniqueMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("UniqueMaps"))
            foreach (var row in ClientTables.Table("UniqueMaps"))
                if (row.Bool("IsDropDisabled") && row.TextOrNull("Name") is { Length: > 0 } disabledName)
                    disabledUniqueMaps.Add(disabledName);
        var coreUniqueMaps = new List<UniqueMapEntry>();
        foreach (var stock in catalog.MapStock)
        {
            if (stock.Item.Rarity != ItemRarity.Unique) continue;
            if (disabledUniqueMaps.Contains(stock.Name) || ExcludedCoreUniqueMaps.Contains(stock.Name)) continue;
            double w = StockUniqueWeight(stock.Name);
            if (w <= 0) { w = CoreUniqueMapDefaultWeight.Value; diag.CoreUniqueMapDefaultWeight(stock.Name, w); }
            coreUniqueMaps.Add(new UniqueMapEntry(stock, w));
        }
        return new UniqueIndex(byBase, [.. equipment], [.. recoveryFlasks], [.. utilityFlasks], [.. tinctures], [.. jewels], [.. mapUniques], [.. allDroppable], [.. coreUniqueMaps], uniqueOverlaysByName.Count > 0);
    }

    // A unique of this base legal at the monster's level, or null when the base has none the server can create (then
    // the item rolls on as rare or magic, as the game makes it rare).
    Item? Unique(PoolState state, ItemCatalog.BaseType type, int monsterLevel, int itemLevel, Random rng, in DropContext context)
    {
        if (state.Uniques is not { } index || !index.ByBase.TryGetValue(type.Id, out var candidates)) return null;
        var allowed = candidates.Where(c => c.DropLevel <= monsterLevel).Select(c => c.Definition).ToList();
        if (allowed.Count == 0 || PickUnique(state, allowed, rng, monsterLevel, context) is not { } chosen) return null;
        if (uniques!.Create(chosen with { ItemLevel = (byte)Math.Clamp(itemLevel, 1, 100) }, rng) is not { } item) return null;
        var outType = catalog.ByHash(item.TypeHash) ?? type;
        return UniqueCatalog.WithUniqueSockets(item, outType, catalog, rng, naturalDropSockets: true);
    }

    // Minimum monster level for a unique drop: at least its base DropLevel and its mod-derived required level (matching
    // ItemModStats.LevelRequirement's Mods.dat Level * 4 / 5 rule), so high-level uniques on low-level bases cannot
    // drop from low-level campaign monsters.
    static int UniqueDropLevel(UniqueCatalog.Definition definition, int baseDropLevel, ModCatalog mods)
    {
        int required = Math.Max(1, baseDropLevel);
        int plus = 0;
        int? over = null;
        void Inspect(string[]? ids)
        {
            if (ids is null) return;
            foreach (string id in ids)
            {
                if (mods.ById(id) is not { } mod) continue;
                required = Math.Max(required, mod.Level * 4 / 5);
                for (int i = 0; i < mod.Stats.Count; i++)
                {
                    if (!mod.Stats[i].Local) continue;
                    uint stat = mod.Stats[i].Id;
                    if (stat == Stat.LocalLevelRequirementOverride)
                    {
                        int v = mod.RangeAt(i).Min;
                        if (v != 0) over = v;
                    }
                    else if (stat == Stat.LocalLevelRequirementPlus)
                        plus += mod.RangeAt(i).Min;
                }
            }
        }
        Inspect(definition.Implicits);
        Inspect(definition.Mods);
        if (definition.RollGroups is { } groups)
            foreach (var group in groups)
                Inspect(group.Options);
        if (definition.Variants is { } variants)
            foreach (var variant in variants)
                Inspect(variant.Mods);
        int level = over is int o ? Math.Max(0, o) : Math.Max(0, required + plus);
        return Math.Max(baseDropLevel, level);
    }

    /// <summary>One of a base's uniques by weight, or null. The weights are absolute: while a base's add up to less than 1
    /// the rest is no unique, so a base whose only unique is a Mageblood still gives one seldom.</summary>
    public UniqueCatalog.Definition? PickUnique(IReadOnlyList<UniqueCatalog.Definition> candidates, Random rng) =>
        PickUnique(CurrentState(), candidates, rng, level: 0, context: null);

    public UniqueCatalog.Definition? PickUnique(IReadOnlyList<UniqueCatalog.Definition> candidates, Random rng, int level, DropContext? context) =>
        PickUnique(CurrentState(), candidates, rng, level, context);

    UniqueCatalog.Definition? PickUnique(PoolState state, IReadOnlyList<UniqueCatalog.Definition> candidates, Random rng,
        int level, DropContext? context)
    {
        double total = 0;
        for (int i = 0; i < candidates.Count; i++)
            total += Math.Max(0, UniqueWeight(state, candidates[i].Name, level, context));
        double pick = rng.NextDouble() * Math.Max(1, total);
        for (int i = 0; i < candidates.Count; i++)
        {
            double weight = Math.Max(0, UniqueWeight(state, candidates[i].Name, level, context));
            if (pick < weight) return candidates[i];
            pick -= weight;
        }
        return null;
    }

    double StockUniqueWeight(string name) =>
        _uniqueWeightProvider.HasTable
            ? _uniqueWeightProvider.Weight(name, hardMode)
            : _uniqueWeightsFile is { Count: > 0 } weights ? weights.GetValueOrDefault(UniqueCatalog.NameKey(name)) : 1;

    /// <summary>How likely a unique is once its base rolled one: the inverse of its disenchant value
    /// (VillageUniqueDisenchantValues, HardMode has its own column), the client's own measure of how rare a unique is:
    /// Wanderlust 1.06, Kaom's Heart 43, Mageblood 891. Runtime unique overlays and <see cref="DropPoolOverlays"/>
    /// unique entries layer cleanly on top of the stock table.</summary>
    public double UniqueWeight(string name) => UniqueWeight(CurrentState(), name, level: 0, context: null);

    double UniqueWeight(PoolState state, string name, int level, DropContext? context)
    {
        string key = UniqueCatalog.NameKey(name);
        bool anyWeightedOverlay = false;
        if (state.UniqueOverlaysByName.TryGetValue(key, out var overlays))
        {
            double weight = 0;
            bool anyMatched = false;
            var ctx = context ?? NormalizeContext(null, DropSourceMask.MonsterKill);
            var tags = AreaTagsOf(ctx);
            for (int i = 0; i < overlays.Count; i++)
            {
                var ov = overlays[i];
                if (ov.Entry.Chance is > 0 || ov.Entry.Weight <= 0) continue;
                anyWeightedOverlay = true;
                bool matched;
                if (context is null)
                {
                    matched = (ov.Entry.HardModeOnly is not bool hm || hm == hardMode)
                        && (ov.Entry.Leagues is not { Count: > 0 }
                            || (!string.IsNullOrEmpty(_leagueId)
                                && ov.Entry.Leagues.Any(l => string.Equals(l, _leagueId, StringComparison.OrdinalIgnoreCase))));
                }
                else
                {
                    matched = ov.Entry.Matches(level, ctx, tags);
                }
                if (matched)
                {
                    anyMatched = true;
                    weight += ov.Entry.Weight;
                }
            }
            if (anyMatched) return weight;
        }
        if (uniques?.OverlayWeight(name, hardMode) is double overlayWeight)
            return Math.Max(0, overlayWeight);
        if (anyWeightedOverlay && uniques is not null && !uniques.HasStockDefinition(name))
            return 0;
        return ScaledStockUniqueWeight(state.DropData, name);
    }

    private readonly Dictionary<string, double> _uniqueWeightsFile;

    static Dictionary<string, double> LoadUniqueWeights(string folder, bool hardMode)
    {
        var weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!ClientTables.Has("VillageUniqueDisenchantValues") || !ClientTables.Has("Words")) return weights;
        var wordsDoc = ClientTables.Table("Words");
        foreach (var row in ClientTables.Table("VillageUniqueDisenchantValues"))
        {
            double value = row.Real(hardMode ? "RuthlessValue" : "Value");
            if (value > 0 && wordsDoc[row.Int("UniqueName")].Text("Text") is { Length: > 0 } text)
                weights[UniqueCatalog.NameKey(text)] = Math.Min(1, 1 / value);
        }
        return weights;
    }

    const string WisdomScrollId = "Metadata/Items/Currency/CurrencyIdentification";
    const string PortalScrollId = "Metadata/Items/Currency/CurrencyPortal";

    // Allocation-free fast path: a kill's currency rolls run here. A mod's factors (DropWeights.Item) multiply each type's weight.
    (ItemCatalog.BaseType Type, ushort StackSize, double Weight)? PickCurrency(PoolState state, int level, Random rng,
        DropWeights? factors, in DropContext context, Func<ItemCatalog.BaseType, bool>? accepts = null,
        bool excludeScrolls = false, double picks = 1)
    {
        var pool = state.Pools.Currency;
        var overlays = state.CurrencyOverlays;
        if (factors is not { Items.Count: > 0 }) factors = null;
        if (picks == 1 && factors is null && accepts is null && overlays.Count == 0)
        {
            var cached = state.Caches.Currency.GetOrAdd((level, excludeScrolls), static (key, src) =>
            {
                var types = new List<ItemCatalog.BaseType>(src.Count);
                var ws = new List<double>(src.Count);
                var cum = new List<double>(src.Count);
                double sum = 0, maxW = 0;
                for (int i = 0; i < src.Count; i++)
                {
                    var entry = src[i];
                    if (entry.DropLevel > key.Level || !(entry.Weight > 0) || !double.IsFinite(entry.Weight)) continue;
                    if (key.ExcludeScrolls && (entry.Type.Id == WisdomScrollId || entry.Type.Id == PortalScrollId)) continue;
                    if (entry.Weight > maxW) maxW = entry.Weight;
                    sum += entry.Weight;
                    types.Add(entry.Type);
                    ws.Add(entry.Weight);
                    cum.Add(sum);
                }
                if (!double.IsFinite(sum) && maxW > 0)
                {
                    sum = 0;
                    for (int i = 0; i < ws.Count; i++)
                    {
                        sum += ws[i] / maxW;
                        cum[i] = sum;
                    }
                    if (!double.IsFinite(sum)) sum = 0;
                }
                return new([.. types], [.. ws], [.. cum], sum);
            }, pool);
            if (cached.Total <= 0 || !double.IsFinite(cached.Total) || cached.Types.Length == 0) return null;
            int idx = BinarySearchCum(cached.CumWeights, rng.NextDouble() * cached.Total);
            return (cached.Types[idx], (ushort)1, cached.Weights[idx]);
        }
        var areaTags = overlays.Count > 0 ? AreaTagsOf(context) : null;
        if (picks != 1)
        {
            bool Wanted(ItemCatalog.BaseType type) =>
                !(excludeScrolls && type.Id is WisdomScrollId or PortalScrollId) && accepts?.Invoke(type) != false;
            var ranked = new List<((ItemCatalog.BaseType Type, ushort StackSize, double Weight) Value, double BaseWeight, double Weight)>();
            foreach (var entry in pool)
                if (entry.DropLevel <= level && Wanted(entry.Type) && Weight(entry) is var w)
                    ranked.Add(((entry.Type, (ushort)1, w), entry.Weight, w));
            foreach (var ov in overlays)
                if (ov is { BaseType: { } bt, Entry.Weight: > 0 } && bt.DropLevel <= level && Wanted(bt)
                    && ov.Entry.Matches(level, context, areaTags) && ov.Entry.Weight * (factors?.Item(bt.Id) ?? 1) is var w)
                    ranked.Add(((bt, ov.Entry.StackSize, w), ov.Entry.Weight, w));
            return PickRarest(ranked, picks, rng);
        }
        double total = 0, fallbackMaxW = 0;
        for (int i = 0; i < pool.Count; i++)
        {
            var entry = pool[i];
            if (entry.DropLevel > level) continue;
            if (excludeScrolls && (entry.Type.Id == WisdomScrollId || entry.Type.Id == PortalScrollId)) continue;
            if (accepts is not null && !accepts(entry.Type)) continue;
            if (Weight(entry) is var w && w > 0 && double.IsFinite(w))
            {
                if (w > fallbackMaxW) fallbackMaxW = w;
                total += w;
            }
        }
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            if (ov.BaseType is not { } bt || bt.DropLevel > level || ov.Entry.Weight <= 0) continue;
            if (excludeScrolls && (bt.Id == WisdomScrollId || bt.Id == PortalScrollId)) continue;
            if (accepts is not null && !accepts(bt)) continue;
            if (!ov.Entry.Matches(level, context, areaTags)) continue;
            double w = factors is null ? ov.Entry.Weight : ov.Entry.Weight * factors.Item(bt.Id);
            if (w > 0 && double.IsFinite(w))
            {
                if (w > fallbackMaxW) fallbackMaxW = w;
                total += w;
            }
        }
        if (total <= 0) return null;
        double fallbackScale = 1;
        if (!double.IsFinite(total))
        {
            fallbackScale = fallbackMaxW;
            total = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                var entry = pool[i];
                if (entry.DropLevel > level) continue;
                if (excludeScrolls && (entry.Type.Id == WisdomScrollId || entry.Type.Id == PortalScrollId)) continue;
                if (accepts is not null && !accepts(entry.Type)) continue;
                if (Weight(entry) is var w && w > 0 && double.IsFinite(w)) total += w / fallbackScale;
            }
            for (int i = 0; i < overlays.Count; i++)
            {
                var ov = overlays[i];
                if (ov.BaseType is not { } bt || bt.DropLevel > level || ov.Entry.Weight <= 0) continue;
                if (excludeScrolls && (bt.Id == WisdomScrollId || bt.Id == PortalScrollId)) continue;
                if (accepts is not null && !accepts(bt)) continue;
                if (!ov.Entry.Matches(level, context, areaTags)) continue;
                double w = factors is null ? ov.Entry.Weight : ov.Entry.Weight * factors.Item(bt.Id);
                if (w > 0 && double.IsFinite(w)) total += w / fallbackScale;
            }
            if (total <= 0 || !double.IsFinite(total)) return null;
        }
        double pick = rng.NextDouble() * total;
        (ItemCatalog.BaseType Type, ushort StackSize, double Weight)? last = null;
        for (int i = 0; i < pool.Count; i++)
        {
            var entry = pool[i];
            if (entry.DropLevel > level) continue;
            if (excludeScrolls && (entry.Type.Id == WisdomScrollId || entry.Type.Id == PortalScrollId)) continue;
            if (accepts is not null && !accepts(entry.Type)) continue;
            double weight = Weight(entry);
            if (!(weight > 0) || !double.IsFinite(weight)) continue;
            double scaled = fallbackScale == 1 ? weight : weight / fallbackScale;
            last = (entry.Type, (ushort)1, weight);
            if (pick < scaled) return last;
            pick -= scaled;
        }
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            if (ov.BaseType is not { } bt || bt.DropLevel > level || ov.Entry.Weight <= 0) continue;
            if (excludeScrolls && (bt.Id == WisdomScrollId || bt.Id == PortalScrollId)) continue;
            if (accepts is not null && !accepts(bt)) continue;
            if (!ov.Entry.Matches(level, context, areaTags)) continue;
            double weight = factors is null ? ov.Entry.Weight : ov.Entry.Weight * factors.Item(bt.Id);
            if (!(weight > 0) || !double.IsFinite(weight)) continue;
            double scaled = fallbackScale == 1 ? weight : weight / fallbackScale;
            last = (bt, ov.Entry.StackSize, weight);
            if (pick < scaled) return last;
            pick -= scaled;
        }
        return last;

        double Weight((ItemCatalog.BaseType Type, double Weight, int DropLevel) entry) =>
            factors is null ? entry.Weight : entry.Weight * factors.Item(entry.Type.Id);
    }

    static T? Pick<T>(List<(T Value, double Weight)> weighted, Random rng) where T : class
    {
        double total = weighted.Sum(w => Math.Max(0, w.Weight));
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        foreach (var (value, weight) in weighted)
        {
            if (pick < weight) return value;
            pick -= Math.Max(0, weight);
        }
        return weighted[^1].Value;
    }

    static T? PickStruct<T>(List<(T Value, double Weight)> weighted, Random rng) where T : struct
    {
        double total = 0;
        for (int i = 0; i < weighted.Count; i++) total += Math.Max(0, weighted[i].Weight);
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        for (int i = 0; i < weighted.Count; i++)
        {
            double w = Math.Max(0, weighted[i].Weight);
            if (pick < w) return weighted[i].Value;
            pick -= w;
        }
        return weighted[^1].Value;
    }

    private static Pools Build(ItemCatalog catalog, string folder, bool hardMode, LeagueRules? league, DropDataProvider.Snapshot dropData)
    {
        var currency = new List<(ItemCatalog.BaseType Type, double Weight, int DropLevel)>();
        Dictionary<string, double>? ruthlessCurrencyScale = null;
        if (hardMode && dropData.RewardPoolsOrEmpty.TryGetValue("ruthless_currency_weights", out var rcRows) && rcRows.Count > 0)
        {
            ruthlessCurrencyScale = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rcRows)
                if (r.Enabled && r.Weight >= 0) ruthlessCurrencyScale[r.EntryId] = r.Weight;
        }
        // The seeded/overridden database table wins; the compiled table is the fallback while it is empty or the
        // database fails. Either way the higher of the client's DropLevel and the table's drop_level gates the roll.
        var seeded = dropData.CurrencyWeights;
        foreach (var row in seeded.Values)
            if (row is { Enabled: true, Weight: > 0 }
                && catalog.Find(row.CurrencyId) is { Supported: true } t && t.Id == row.CurrencyId)
            {
                double w = row.Weight * (ruthlessCurrencyScale?.GetValueOrDefault(row.CurrencyId, 1.0) ?? 1.0);
                if (w > 0) currency.Add((t, w, Math.Max(t.DropLevel, row.DropLevel)));
            }
        if (currency.Count == 0)
        {
            if (seeded.Count > 0)
                Console.WriteLine($"[drops] drop_currency_weights: none of {seeded.Count} row(s) is usable (enabled, weight > 0, known id), rolling the compiled currency table instead");
            foreach (var (id, weight) in Currency)
                if (catalog.Find(id) is { Supported: true } t && t.Id == id)
                {
                    double w = weight * (ruthlessCurrencyScale?.GetValueOrDefault(id, 1.0) ?? 1.0);
                    if (w > 0) currency.Add((t, w, t.DropLevel));
                }
        }
        var globalRareDrops = new List<(ItemCatalog.BaseType Type, double Chance, int DropLevel)>();
        Dictionary<string, List<(ItemCatalog.BaseType Type, double Weight, int DropLevel)>> atlasCurrencyDrops =
            new(StringComparer.OrdinalIgnoreCase);
        foreach (var src in dropData.CurrencySources.Values)
        {
            if (src is not { Enabled: true, Weight: > 0 } || catalog.Find(src.CurrencyId) is not { Supported: true } type)
                continue;
            int dropLevel = Math.Max(type.DropLevel, src.DropLevel);
            if (src.SourceKind.Equals("core", StringComparison.OrdinalIgnoreCase)
                && src.SourceId.Equals("GlobalRare", StringComparison.OrdinalIgnoreCase))
                globalRareDrops.Add((type, Math.Clamp(src.Weight, 0, 1), dropLevel));
            if (!src.SourceKind.Equals("atlas", StringComparison.OrdinalIgnoreCase)) continue;
            if (!atlasCurrencyDrops.TryGetValue(src.SourceId, out var atlasPool))
                atlasCurrencyDrops[src.SourceId] = atlasPool = [];
            atlasPool.Add((type, src.Weight, dropLevel));
        }
        var equipment = new Dictionary<string, List<(ItemCatalog.BaseType Type, bool Atlas)>>(StringComparer.Ordinal);
        var recoveryFlasks = new List<ItemCatalog.BaseType>();
        var utilityFlasks = new List<ItemCatalog.BaseType>();
        var tinctures = new List<ItemCatalog.BaseType>();
        foreach (var t in catalog.All)
        {
            if (!Droppable(t)) continue;
            if (EquipmentClasses.Contains(t.Class))
            {
                if (!equipment.TryGetValue(t.Class, out var list)) equipment[t.Class] = list = [];
                list.Add((t, t.Tags.Contains("atlas_base_type")));
            }
            else if (t.Class is "LifeFlask" or "ManaFlask" or "HybridFlask") recoveryFlasks.Add(t);
            else if (t.Class is "UtilityFlask" or "UtilityFlaskCritical") utilityFlasks.Add(t);
            else if (t.Class == "Tincture" && catalog.IsNativeTincture(t)) tinctures.Add(t);
        }
        // Obtainable gems only (GemSources): the data's Graft, legacy and placeholder rows are not normal drops.
        var pool = GemSources.DropPool(catalog, folder);
        var regularGems = new List<ItemCatalog.BaseType>();
        var exceptionalGems = new List<ItemCatalog.BaseType>();
        var rareDropOnlyGems = new List<ItemCatalog.BaseType>();
        foreach (int row in pool)
            if (catalog.Row(row) is { DropLevel: >= 1 } type
                && !(hardMode && type.Id == "Metadata/Items/Gems/SkillGemPortal")
                && (league?.AllowsGemBase(type.Id) != false))
            {
                if (GemSources.IsExceptionalSupport(type)) exceptionalGems.Add(type);
                else if (GemSources.IsRareDropOnlyGem(type)) rareDropOnlyGems.Add(type);
                else regularGems.Add(type);
            }
        return new(currency, equipment, recoveryFlasks, utilityFlasks, tinctures, regularGems, exceptionalGems, rareDropOnlyGems,
            globalRareDrops, atlasCurrencyDrops);
    }
}
