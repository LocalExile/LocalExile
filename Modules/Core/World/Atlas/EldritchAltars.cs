using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Eldritch Altars (<c>TangleAltar</c> / <c>CleansingFireAltar</c>):
/// choice table loading from <c>AtlasPrimordialAltarChoices</c> (267 rows) &amp; <c>Mods</c>,
/// altar spawning on Eldritch pack kills with Atlas passive modifiers (<c>Eldritch Gaze</c>,
/// <c>Wrath of the Cosmos</c>, <c>The Shadow of Hunger</c>, <c>The Light of Dawn</c>),
/// <c>0x02bb</c> <c>BaseData</c> (<c>elemType = 8</c>, 12 exact <c>u32 LE</c> hashes),
/// <c>C→S 0x028e</c> selection handling, <c>S→C 0x02c9</c> Ruleset 99 HUD updates, and live
/// player / Eldritch minion / map boss combat &amp; loot stat application.
/// </summary>
public static class EldritchAltars
{
    public const int TargetPlayer = 0;
    public const int TargetInfluencedMonsters = 1;
    public const int TargetMapBoss = 2;

    // ESTIMATED: base chance per completed influence pack, including packs from activated altars.
    const int BasePackAltarSpawnChancePct = 10;

    public sealed record AltarModDef(
        int ChoiceRow,
        int ModRow,
        string ModId,
        ushort Hash16,
        uint Hash32,
        PrimordialBoss Boss,
        int TargetType,
        bool IsUpside,
        bool HardMode,
        int Weight,
        IReadOnlyList<(uint StatId, int Min, int Max)> Stats);

    public sealed record RolledMod(
        AltarModDef Def,
        int[] StatValues)
    {
        public InstanceRulesets.PrimordialAltarMod ToHudMod() => new(Def.Hash16, StatValues);
    }

    public sealed record AltarOption(
        int TargetType,
        IReadOnlyList<RolledMod> Downsides,
        IReadOnlyList<RolledMod> Upsides);

    public sealed class SpawnedAltar
    {
        public required uint EntityId { get; init; }
        public required PrimordialBoss Boss { get; init; }
        public required string MetadataPath { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required AltarOption Choice1 { get; init; }
        public required AltarOption Choice2 { get; init; }
        public bool Activated;

        public PrimordialAltarObject ToWireObject() =>
            new(X, Y, BuildBaseDataEntries(Choice1, Choice2), Activated: Activated, Doodads: true, Awake: true);
    }

    static List<AltarModDef> _allChoices = [];
    static Dictionary<int, AltarModDef> _choicesByRow = [];
    static Dictionary<(PrimordialBoss Boss, int TargetType, bool IsUpside, bool HardMode), List<AltarModDef>> _pools = [];

    // Stat wire id -> exact BaseItemTypes Id for currency & Eldritch currency altar drop upsides.
    static Dictionary<uint, string> _currencyDropStatToItem = [];
    // Stat wire id -> pre-cached matching Scarab BaseItemTypes Ids for scarab drop upsides.
    static Dictionary<uint, string[]> _scarabDropStatToItems = [];
    // Same stats -> the Id filter, built once at load so a rewarded minion kill allocates no set or closure.
    static Dictionary<uint, Func<ItemCatalog.BaseType, bool>> _scarabDropStatFilters = [];
    // Stat wire id -> divination card drop upside marker and required DivinationCard tag.
    static HashSet<uint> _divCardMinionDropStats = [];
    static HashSet<uint> _divCardBossDropStats = [];
    static Dictionary<uint, string> _divCardRequiredTags = [];
    static Dictionary<uint, string> _statIdToName = [];

    public static IReadOnlyList<AltarModDef> AllChoices => _allChoices;
    public static IReadOnlyDictionary<uint, string> CurrencyDropStatToItem => _currencyDropStatToItem;
    public static IReadOnlyDictionary<uint, string[]> ScarabDropStatToItems => _scarabDropStatToItems;

    internal static AltarModDef? FindChoice(int choiceRow, int modRow) =>
        _choicesByRow.TryGetValue(choiceRow, out var def) && def.ModRow == modRow ? def : null;

    /// <summary>Loads all 267 <c>AtlasPrimordialAltarChoices</c> rows joined with <c>Mods</c> from <c>client.db</c>.</summary>
    public static void LoadData()
    {
        var choices = new List<AltarModDef>();
        var choicesByRow = new Dictionary<int, AltarModDef>();
        var pools = new Dictionary<(PrimordialBoss, int, bool, bool), List<AltarModDef>>();
        var statIdToName = new Dictionary<uint, string>();

        if (ClientTables.Has("Stats"))
        {
            int idx = 0;
            foreach (var s in ClientTables.Table("Stats"))
                statIdToName[(uint)(++idx)] = s.Text("Id") ?? "";
        }
        _statIdToName = statIdToName;

        int tangleTag = EldritchInfluence.Bosses.TryGetValue(PrimordialBoss.Tangle, out var tb) ? tb.AltarTagRow : 962;
        int cleansingTag = EldritchInfluence.Bosses.TryGetValue(PrimordialBoss.CleansingFire, out var cb) ? cb.AltarTagRow : 961;

        if (ClientTables.Has("AtlasPrimordialAltarChoices") && ClientTables.Has("Mods"))
        {
            var modsTable = ClientTables.Table("Mods");
            int choiceIdx = 0;
            foreach (var row in ClientTables.Table("AtlasPrimordialAltarChoices"))
            {
                int cRow = choiceIdx++;
                if (row.IntOrNull("Mod") is not int modRow || modRow < 0 || modRow >= modsTable.Count) continue;
                int targetType = row.IntOrNull("Type") ?? -1;
                if (targetType is < 0 or > 2) continue;

                var mod = modsTable[modRow];
                string modId = mod.Text("Id") ?? "";
                if (modId.Length == 0) continue;

                ushort hash16 = (ushort)(mod.IntOrNull("HASH16") ?? 0);
                uint hash32 = mod.UIntOrNull("HASH32") ?? 0;
                if (hash32 == 0) continue;

                bool hardMode = modId.StartsWith("HardMode", StringComparison.OrdinalIgnoreCase);
                bool isUpside = modId.Contains("Upside", StringComparison.OrdinalIgnoreCase)
                    || (!modId.Contains("Downside", StringComparison.OrdinalIgnoreCase) && (row.IntOrNull("__col2") ?? 0) != 0);

                // Resolve boss & spawn weight from SpawnWeight_TagsKeys / SpawnWeight_Values (fallback to Id prefix).
                int[] tagKeys = [.. mod.Ints("SpawnWeight_TagsKeys")];
                int[] tagVals = [.. mod.Ints("SpawnWeight_Values")];
                int tangleW = -1, cleansingW = -1;
                for (int i = 0; i < Math.Min(tagKeys.Length, tagVals.Length); i++)
                {
                    if (tagKeys[i] == tangleTag) tangleW = tagVals[i];
                    else if (tagKeys[i] == cleansingTag) cleansingW = tagVals[i];
                }

                PrimordialBoss boss;
                int weight;
                if (modId.Contains("Tangle", StringComparison.OrdinalIgnoreCase))
                {
                    boss = PrimordialBoss.Tangle;
                    weight = tangleW >= 0 ? tangleW : 1000;
                }
                else if (modId.Contains("Cleansing", StringComparison.OrdinalIgnoreCase))
                {
                    boss = PrimordialBoss.CleansingFire;
                    weight = cleansingW >= 0 ? cleansingW : 1000;
                }
                else if (tangleW > 0 && cleansingW <= 0)
                {
                    boss = PrimordialBoss.Tangle;
                    weight = tangleW;
                }
                else if (cleansingW > 0 && tangleW <= 0)
                {
                    boss = PrimordialBoss.CleansingFire;
                    weight = cleansingW;
                }
                else continue;

                // Collect ordered non-null stat definitions (StatsKey1..StatsKey8, wire id = _row + 1).
                var stats = new List<(uint StatId, int Min, int Max)>(4);
                for (int slot = 1; slot <= 8; slot++)
                {
                    string keyCol = $"StatsKey{slot}";
                    if (!mod.Has(keyCol) || mod.IntOrNull(keyCol) is not int statRow || statRow < 0) continue;
                    int min = mod.IntOrNull($"Stat{slot}Min") ?? 0;
                    int max = mod.IntOrNull($"Stat{slot}Max") ?? min;
                    if (max < min) (min, max) = (max, min);
                    stats.Add(((uint)(statRow + 1), min, max));
                }

                var def = new AltarModDef(cRow, modRow, modId, hash16, hash32, boss, targetType, isUpside, hardMode, weight, stats);
                choices.Add(def);
                choicesByRow[cRow] = def;
                if (weight > 0)
                {
                    var poolKey = (boss, targetType, isUpside, hardMode);
                    if (!pools.TryGetValue(poolKey, out var list))
                        pools[poolKey] = list = [];
                    list.Add(def);
                }
            }
        }

        _allChoices = choices;
        _choicesByRow = choicesByRow;
        _pools = pools;
        BuildDropStatMaps(statIdToName);
    }

    static void BuildDropStatMaps(IReadOnlyDictionary<uint, string> statIdToName)
    {
        var currencyMap = new Dictionary<uint, string>();
        var scarabMap = new Dictionary<uint, string>();
        var divMinion = new HashSet<uint>();
        var divBoss = new HashSet<uint>();
        var divTags = new Dictionary<uint, string>();
        static string? DivinationRequiredTag(string category) => category switch
        {
            "divination_cards_currency_basic" => "currency_basic_divination",
            "divination_cards_currency_league" => "currency_league_divination",
            "divination_cards_gives_other_divination_cards" => "gives_other_cards_divination",
            "divination_cards_gems" => "gems_divination",
            "divination_cards_gems_levelled" => "gems_levelled_divination",
            "divination_cards_gems_quality" => "gems_quality_divination",
            "divination_cards_unique_jewellery" => "unique_jewellery_divination",
            _ => null,
        };

        var knownCurrencySuffixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ancient_orb"] = "Metadata/Items/Currency/CurrencyRerollUnique",
            ["glassblowers_bauble"] = "Metadata/Items/Currency/CurrencyFlaskQuality",
            ["gemcutters_prism"] = "Metadata/Items/Currency/CurrencyGemQuality",
            ["chaos_orb"] = "Metadata/Items/Currency/CurrencyRerollRare",
            ["orb_of_regret"] = "Metadata/Items/Currency/CurrencyPassiveRefund",
            ["orb_of_alteration"] = "Metadata/Items/Currency/CurrencyRerollMagic",
            ["orb_of_scouring"] = "Metadata/Items/Currency/CurrencyConvertToNormal",
            ["exalted_orb"] = "Metadata/Items/Currency/CurrencyAddModToRare",
            ["regal_orb"] = "Metadata/Items/Currency/CurrencyUpgradeMagicToRare",
            ["chromatic_orb"] = "Metadata/Items/Currency/CurrencyRerollSocketColours",
            ["fusing_orb"] = "Metadata/Items/Currency/CurrencyRerollSocketLinks",
            ["jewellers_orb"] = "Metadata/Items/Currency/CurrencyRerollSocketNumbers",
            ["divine_orb"] = "Metadata/Items/Currency/CurrencyModValues",
            ["blessed_orb"] = "Metadata/Items/Currency/CurrencyRerollImplicit",
            ["vaal_orb"] = "Metadata/Items/Currency/CurrencyCorrupt",
            ["orb_of_annulment"] = "Metadata/Items/Currency/CurrencyRemoveMod",
            ["orb_of_binding"] = "Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSockets",
            ["orb_of_unmaking"] = "Metadata/Items/Currency/CurrencyAtlasPassiveRefund",
            ["enkindling_orb"] = "Metadata/Items/Currency/CurrencyEnkindlingOrb",
            ["instilling_orb"] = "Metadata/Items/Currency/CurrencyInstillingOrb",
            ["orb_of_alchemy"] = "Metadata/Items/Currency/CurrencyUpgradeToRare",
            ["orb_of_chance"] = "Metadata/Items/Currency/CurrencyUpgradeRandomly",
            ["lesser_eldritch_ember"] = "Metadata/Items/Currency/CurrencyEldritchEmber1",
            ["greater_eldritch_ember"] = "Metadata/Items/Currency/CurrencyEldritchEmber2",
            ["grand_eldritch_ember"] = "Metadata/Items/Currency/CurrencyEldritchEmber3",
            ["exceptional_eldritch_ember"] = "Metadata/Items/Currency/CurrencyEldritchEmber4",
            ["lesser_eldritch_ichor"] = "Metadata/Items/Currency/CurrencyEldritchIchor1",
            ["greater_eldritch_ichor"] = "Metadata/Items/Currency/CurrencyEldritchIchor2",
            ["grand_eldritch_ichor"] = "Metadata/Items/Currency/CurrencyEldritchIchor3",
            ["exceptional_eldritch_ichor"] = "Metadata/Items/Currency/CurrencyEldritchIchor4",
            ["eldritch_chaos_orb"] = "Metadata/Items/Currency/CurrencyEldritchRerollRare",
            ["eldritch_exalted_orb"] = "Metadata/Items/Currency/CurrencyEldritchAddModToRare",
            ["eldritch_orb_of_annulment"] = "Metadata/Items/Currency/CurrencyEldritchRemoveMod",
        };

        // Stat category suffix -> canonical ScarabTypes.Id (covering all 26 AtlasPrimordialAltarChoices categories plus aliases).
        var scarabCategoryToType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["abyss"] = "Abyss",
            ["anarchy"] = "Anarchy",
            ["beasts"] = "Bestiary",
            ["bestiary"] = "Bestiary",
            ["betrayal"] = "Betrayal",
            ["beyond"] = "Beyond",
            ["blight"] = "Blight",
            ["breach"] = "Breach",
            ["delirium"] = "Delirium",
            ["delve"] = "Delve",
            ["sulphite"] = "Delve",
            ["divination"] = "DivinationCards",
            ["divination_cards"] = "DivinationCards",
            ["domination"] = "Domination",
            ["essence"] = "Essence",
            ["expedition"] = "Expedition",
            ["harbinger"] = "Harbinger",
            ["harvest"] = "Harvest",
            ["incursion"] = "Incursion",
            ["influence"] = "Influence",
            ["elder"] = "Influence",
            ["shaper"] = "Influence",
            ["legion"] = "Legion",
            ["maps"] = "Maps",
            ["cartography"] = "Maps",
            ["mercenaries"] = "Mercenaries",
            ["misc"] = "Misc",
            ["ritual"] = "Ritual",
            ["settlers"] = "Settlers",
            ["kalguuran"] = "Settlers",
            ["strongbox"] = "Strongbox",
            ["ambush"] = "Strongbox",
            ["torment"] = "Torment",
            ["uber"] = "Uber",
            ["ultimatum"] = "Ultimatum",
            ["uniques"] = "Uniques",
            ["titanic"] = "Uniques",
        };

        bool TryResolveScarabType(string rawCategory, out string scarabType)
        {
            if (scarabCategoryToType.TryGetValue(rawCategory, out scarabType!))
                return true;
            // Strip legacy tier suffixes (e.g. _rusted, _polished, _gilded, _winged) so legacy stats also resolve cleanly.
            foreach (string tier in new[] { "_rusted", "_polished", "_gilded", "_winged" })
            {
                if (rawCategory.EndsWith(tier, StringComparison.OrdinalIgnoreCase)
                    && scarabCategoryToType.TryGetValue(rawCategory[..^tier.Length], out scarabType!))
                    return true;
            }
            scarabType = "";
            return false;
        }

        foreach (var (statId, name) in statIdToName)
        {
            if (name.StartsWith("chance_%_to_drop_additional_", StringComparison.Ordinal))
            {
                string suffix = name["chance_%_to_drop_additional_".Length..];
                if (suffix.StartsWith("divination_cards", StringComparison.Ordinal))
                {
                    divMinion.Add(statId);
                    if (DivinationRequiredTag(suffix) is { } tag) divTags[statId] = tag;
                }
                else if (knownCurrencySuffixes.TryGetValue(suffix, out string? itemId))
                    currencyMap[statId] = itemId;
                else if (suffix.Equals("scarab", StringComparison.Ordinal))
                    scarabMap[statId] = "*";
                else if (suffix.StartsWith("scarab_", StringComparison.Ordinal)
                    && TryResolveScarabType(suffix["scarab_".Length..], out string scType))
                    scarabMap[statId] = scType;
                else if (suffix.StartsWith("scarabs_", StringComparison.Ordinal)
                    && TryResolveScarabType(suffix["scarabs_".Length..], out string scTypePlural))
                    scarabMap[statId] = scTypePlural;
            }
            else if (name.StartsWith("map_boss_additional_", StringComparison.Ordinal)
                && name.EndsWith("_to_drop", StringComparison.Ordinal))
            {
                string middle = name["map_boss_additional_".Length..^"_to_drop".Length];
                if (middle.StartsWith("divination_cards", StringComparison.Ordinal))
                {
                    divBoss.Add(statId);
                    if (DivinationRequiredTag(middle) is { } tag) divTags[statId] = tag;
                }
                else if (knownCurrencySuffixes.TryGetValue(middle, out string? itemId))
                    currencyMap[statId] = itemId;
            }
            else if (name.StartsWith("monster_drops_X_additional_scarabs_", StringComparison.Ordinal))
            {
                string suffix = name["monster_drops_X_additional_scarabs_".Length..];
                if (TryResolveScarabType(suffix, out string scType))
                    scarabMap[statId] = scType;
            }
            else if (name.StartsWith("monster_drops_X_additional_scarab_", StringComparison.Ordinal))
            {
                string suffix = name["monster_drops_X_additional_scarab_".Length..];
                if (TryResolveScarabType(suffix, out string scType))
                    scarabMap[statId] = scType;
            }
            else if (name.StartsWith("monster_chance_%_to_drop_additional_scarabs_", StringComparison.Ordinal))
            {
                string suffix = name["monster_chance_%_to_drop_additional_scarabs_".Length..];
                if (TryResolveScarabType(suffix, out string scType))
                    scarabMap[statId] = scType;
            }
            else if (name.StartsWith("monster_chance_%_to_drop_additional_scarab_", StringComparison.Ordinal))
            {
                string suffix = name["monster_chance_%_to_drop_additional_scarab_".Length..];
                if (TryResolveScarabType(suffix, out string scType))
                    scarabMap[statId] = scType;
            }
        }

        // Load active 3.29 scarabs grouped by ScarabTypes.Id from Scarabs + ScarabTypes (excludes retired Rusted/Polished/Gilded/Winged bases).
        var scarabsByTypeId = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var allActiveScarabs = new List<string>();
        if (ClientTables.Has("Scarabs") && ClientTables.Has("ScarabTypes") && ClientTables.Has("BaseItemTypes"))
        {
            var baseTypes = ClientTables.Table("BaseItemTypes");
            var typeRows = ClientTables.Table("ScarabTypes").ToArray();
            var seenAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in ClientTables.Table("Scarabs"))
            {
                if (row.IntOrNull("Type") is not int typeIdx || typeIdx < 0 || typeIdx >= typeRows.Length) continue;
                string typeId = typeRows[typeIdx].Text("Id") ?? "";
                if (typeId.Length == 0) continue;
                if (!scarabsByTypeId.TryGetValue(typeId, out var list))
                    scarabsByTypeId[typeId] = list = [];
                foreach (int itemRow in row.Ints("Items"))
                {
                    if (baseTypes.Row(itemRow)?.Text("Id") is not { Length: > 0 } id) continue;
                    list.Add(id);
                    if (seenAll.Add(id)) allActiveScarabs.Add(id);
                }
            }
        }
        else if (ClientTables.Has("BaseItemTypes"))
        {
            // Fallback for synthetic test tables lacking Scarabs/ScarabTypes.
            var fallbackPrefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Bestiary"] = "ScarabBeasts",
                ["Delve"] = "ScarabSulphite",
                ["DivinationCards"] = "ScarabDivination",
            };
            var allBaseScarabs = new List<string>();
            foreach (var r in ClientTables.Table("BaseItemTypes"))
            {
                string id = r.Text("Id") ?? "";
                if (id.StartsWith("Metadata/Items/Scarabs/", StringComparison.OrdinalIgnoreCase))
                    allBaseScarabs.Add(id);
            }
            allActiveScarabs.AddRange(allBaseScarabs);
            foreach (string typeId in scarabCategoryToType.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string prefix = "Metadata/Items/Scarabs/" + fallbackPrefixes.GetValueOrDefault(typeId, "Scarab" + typeId);
                var matching = allBaseScarabs.Where(id => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matching.Count > 0) scarabsByTypeId[typeId] = matching;
            }
        }

        string[] allActiveArray = [.. allActiveScarabs];
        var scarabsByStat = new Dictionary<uint, string[]>();
        foreach (var (statId, typeId) in scarabMap)
        {
            if (typeId == "*")
            {
                if (allActiveArray.Length > 0) scarabsByStat[statId] = allActiveArray;
            }
            else if (scarabsByTypeId.TryGetValue(typeId, out var list) && list.Count > 0)
            {
                scarabsByStat[statId] = [.. list];
            }
        }

        _currencyDropStatToItem = currencyMap;
        _scarabDropStatToItems = scarabsByStat;
        var filters = new Dictionary<uint, Func<ItemCatalog.BaseType, bool>>(scarabsByStat.Count);
        foreach (var (stat, ids) in scarabsByStat)
        {
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            filters[stat] = t => set.Contains(t.Id);
        }
        _scarabDropStatFilters = filters;
        _divCardMinionDropStats = divMinion;
        _divCardBossDropStats = divBoss;
        _divCardRequiredTags = divTags;
    }

    // ---- BaseData Map Serialization (12 Exact Verified Hashes, elemType = 8) ----

    /// <summary>Builds the <c>0x02bb</c> <c>BaseData</c> entries for an Eldritch Altar using the 12 binary-verified
    /// <c>u32 LE</c> key hashes (<c>act11-protocol-spec.md §2.3</c>).</summary>
    public static IReadOnlyList<PrimordialAltarObject.BaseDataEntry> BuildBaseDataEntries(AltarOption choice1, AltarOption choice2)
    {
        var entries = new List<PrimordialAltarObject.BaseDataEntry>(12);
        AddOption(entries, choice1,
            [PrimordialAltarObject.Choice1DownsidePrimary, PrimordialAltarObject.Choice1DownsideExtra1, PrimordialAltarObject.Choice1DownsideExtra2],
            [PrimordialAltarObject.Choice1UpsidePrimary, PrimordialAltarObject.Choice1UpsideExtra1, PrimordialAltarObject.Choice1UpsideExtra2]);
        AddOption(entries, choice2,
            [PrimordialAltarObject.Choice2DownsidePrimary, PrimordialAltarObject.Choice2DownsideExtra1, PrimordialAltarObject.Choice2DownsideExtra2],
            [PrimordialAltarObject.Choice2UpsidePrimary, PrimordialAltarObject.Choice2UpsideExtra1, PrimordialAltarObject.Choice2UpsideExtra2]);
        return entries;
    }

    static void AddOption(List<PrimordialAltarObject.BaseDataEntry> into, AltarOption opt,
        ReadOnlySpan<uint> downsideKeys, ReadOnlySpan<uint> upsideKeys)
    {
        for (int i = 0; i < Math.Min(opt.Downsides.Count, downsideKeys.Length); i++)
            into.Add(new(downsideKeys[i], opt.Downsides[i].Def.Hash32, opt.Downsides[i].StatValues));
        for (int i = 0; i < Math.Min(opt.Upsides.Count, upsideKeys.Length); i++)
            into.Add(new(upsideKeys[i], opt.Upsides[i].Def.Hash32, opt.Upsides[i].StatValues));
    }

    // ---- Altar Choice Rolling (with Atlas Passives) ----

    /// <summary>Rolls two Eldritch Altar options (Choice 1 = Top, Choice 2 = Bottom) honoring Atlas passives:
    /// <c>Eldritch Gaze</c> (extra downside + increased upside effect), <c>Wrath of the Cosmos</c> (increased
    /// Searing Exarch downside effect on options with an extra upside), and extra upside/downside altar stats.</summary>
    public static (AltarOption Choice1, AltarOption Choice2)? RollAltarChoices(
        PrimordialBoss boss, bool hardMode, bool allowBossTarget, IReadOnlyDictionary<uint, int>? areaStats, Random rng) =>
        RollAltarChoices(boss, hardMode, allowBossTarget, areaStats, rng, usedDownsides: null);

    /// <summary>Same as <see cref="RollAltarChoices(PrimordialBoss, bool, bool, IReadOnlyDictionary{uint, int}?, Random)"/>,
    /// also excluding downside rows already offered by earlier altars and recording the rows a successful roll offers.</summary>
    public static (AltarOption Choice1, AltarOption Choice2)? RollAltarChoices(
        PrimordialBoss boss, bool hardMode, bool allowBossTarget, IReadOnlyDictionary<uint, int>? areaStats,
        Random rng, ISet<int>? usedDownsides)
    {
        var offeredDownsides = usedDownsides is null ? new HashSet<int>() : new HashSet<int>(usedDownsides);
        bool hasEldritchGaze = (areaStats?.GetValueOrDefault(Stat.AtlasKeystoneEldritchGaze) ?? 0) > 0;
        bool applyTangleAltarScaling = boss == PrimordialBoss.Tangle || !hasEldritchGaze;
        int upsideEffectPct = applyTangleAltarScaling
            ? areaStats?.GetValueOrDefault(Stat.MapPrimordialAltarUpsideEffectPlusPct) ?? 0
            : 0;
        int extraDownsides = applyTangleAltarScaling
            ? Math.Clamp(areaStats?.GetValueOrDefault(Stat.MapPrimordialAltarExtraDownside) ?? 0, 0, 2)
            : 0;
        int requiredDownsides = 1 + extraDownsides;

        int[] targetCandidates = allowBossTarget
            ? [TargetPlayer, TargetInfluencedMonsters, TargetMapBoss]
            : [TargetPlayer, TargetInfluencedMonsters];
        var availableTargets = targetCandidates.Where(target =>
            GetPool(boss, target, isUpside: false, hardMode).Count(mod => mod.Weight > 0 && !offeredDownsides.Contains(mod.ModRow)) >= requiredDownsides
            && GetPool(boss, target, isUpside: true, hardMode).Any(mod => mod.Weight > 0)).ToArray();
        if (availableTargets.Length < 2) return null;
        int exarchDownsideEffectPct = boss == PrimordialBoss.CleansingFire
            ? areaStats?.GetValueOrDefault(Stat.MapSearingExarchAltarDownsideEffectPlusPct) ?? 0
            : 0;
        int exarchExtraUpsideChance = boss == PrimordialBoss.CleansingFire
            ? areaStats?.GetValueOrDefault(Stat.MapSearingExarchAlterExtraUpside) ?? 0
            : 0;
        int otherInfluenceChance =
            areaStats?.GetValueOrDefault(Stat.MapPrimordialAlterExtraUpsideOfOtherTypeAndDownsideOfSameTypeChance) ?? 0;
        bool extraInfluencePair = otherInfluenceChance > 0 && rng.Next(100) < otherInfluenceChance;
        var otherBoss = boss == PrimordialBoss.Tangle ? PrimordialBoss.CleansingFire : PrimordialBoss.Tangle;

        AltarOption? RollOne(int target)
        {
            var downsidePool = GetPool(boss, target, isUpside: false, hardMode);
            var upsidePool = GetPool(boss, target, isUpside: true, hardMode);
            var downsides = new List<RolledMod>(3);
            var upsides = new List<RolledMod>(3);

            var usedUpsideRows = new HashSet<int>();
            var primaryDown = PickChoice(downsidePool, offeredDownsides, rng);
            var primaryUp = PickChoice(upsidePool, usedUpsideRows, rng);
            if (primaryDown is null || primaryUp is null) return null;

            offeredDownsides.Add(primaryDown.ModRow);
            usedUpsideRows.Add(primaryUp.ModRow);
            // Wrath of the Cosmos doubles downsides only when it adds a distinct upside.
            AltarModDef? wrathUpside = null;
            if (exarchExtraUpsideChance > 0 && rng.Next(100) < exarchExtraUpsideChance)
                wrathUpside = PickChoice(upsidePool, usedUpsideRows, rng);

            downsides.Add(RollValues(primaryDown, rng));
            upsides.Add(RollValues(primaryUp, rng));
            if (wrathUpside is not null)
            {
                usedUpsideRows.Add(wrathUpside.ModRow);
                upsides.Add(RollValues(wrathUpside, rng));
            }

            // Eldritch Gaze / map_primordial_altar_extra_downside: add extra downside(s) of the same target type.
            for (int e = 0; e < extraDownsides; e++)
            {
                if (PickChoice(downsidePool, offeredDownsides, rng) is not { } extraDown) return null;
                offeredDownsides.Add(extraDown.ModRow);
                downsides.Add(RollValues(extraDown, rng));
            }

            if (extraInfluencePair && downsides.Count < 3 && upsides.Count < 3
                && PickChoice(downsidePool, offeredDownsides, rng) is { } bonusDown
                && PickChoice(GetPool(otherBoss, target, isUpside: true, hardMode), usedUpsideRows, rng) is { } bonusUp)
            {
                offeredDownsides.Add(bonusDown.ModRow);
                downsides.Add(RollValues(bonusDown, rng));
                upsides.Add(RollValues(bonusUp, rng));
            }

            // Wrath of the Cosmos scales only options that actually gained a second upside.
            // Roll values in their original order so this condition cannot change later picks.
            if (upsides.Count > 1) ScaleValues(downsides, exarchDownsideEffectPct);
            ScaleValues(upsides, upsideEffectPct);
            return new AltarOption(target, downsides, upsides);
        }

        int first = rng.Next(availableTargets.Length);
        int second = rng.Next(availableTargets.Length - 1);
        if (second >= first) second++;
        var c1 = RollOne(availableTargets[first]);
        var c2 = RollOne(availableTargets[second]);
        if (c1 is null || c2 is null) return null;
        if (usedDownsides is not null)
            foreach (int row in offeredDownsides) usedDownsides.Add(row);
        return (c1, c2);
    }

    static List<AltarModDef> GetPool(PrimordialBoss boss, int targetType, bool isUpside, bool hardMode)
    {
        if (_pools.TryGetValue((boss, targetType, isUpside, hardMode), out var list) && list.Count > 0)
            return list;
        if (hardMode && _pools.TryGetValue((boss, targetType, isUpside, false), out var normal) && normal.Count > 0)
            return normal;
        return [];
    }

    static AltarModDef? PickChoice(IReadOnlyList<AltarModDef> pool, HashSet<int> exclude, Random rng)
    {
        int totalWeight = 0;
        for (int i = 0; i < pool.Count; i++)
            if (!exclude.Contains(pool[i].ModRow)) totalWeight += pool[i].Weight;
        if (totalWeight <= 0) return null;
        int roll = rng.Next(totalWeight);
        for (int i = 0; i < pool.Count; i++)
        {
            if (exclude.Contains(pool[i].ModRow)) continue;
            if ((roll -= pool[i].Weight) < 0) return pool[i];
        }
        return pool.Last(p => !exclude.Contains(p.ModRow));
    }

    static RolledMod RollValues(AltarModDef def, Random rng)
    {
        int[] values = new int[def.Stats.Count];
        for (int i = 0; i < def.Stats.Count; i++)
        {
            var (_, min, max) = def.Stats[i];
            values[i] = min == max ? min : rng.Next(min, max + 1);
        }
        return new RolledMod(def, values);
    }

    static void ScaleValues(List<RolledMod> rolls, int effectPlusPct)
    {
        if (effectPlusPct == 0) return;
        foreach (var roll in rolls)
            for (int i = 0; i < roll.StatValues.Length; i++)
            {
                if (roll.Def.Stats[i] is (_, 1, 1)) continue;
                long changed = roll.StatValues[i] * (100L + effectPlusPct) / 100;
                roll.StatValues[i] = (int)Math.Clamp(changed, int.MinValue, int.MaxValue);
            }
    }

    // ---- Altar Spawning on Eldritch Pack Kills ----

    public static Task OnMonsterKilled(Player player, MonsterInfo monster) =>
        ProcessMonsterKill(player, monster, monster.RecipientsAtDeath ?? InstanceClients(player));

    internal static async Task ProcessMonsterKill(Player player, MonsterInfo monster, IReadOnlyList<Player> peers)
    {
        // Always check Primordial Pinnacle / Mini-boss kills (Infinite Hunger, Black Star, Eater, Exarch).
        await EldritchInfluence.OnPrimordialBossKilled(player, monster.VarietyId, peers);

        var ctx = EldritchInfluence.ContextOf(player);
        if (ctx is null) return;
        if (!EldritchInfluence.IsEldritchMonster(ctx, monster.ObjectId, monster.VarietyId)) return;

        // Advance story non-boss step and repeatable 28-map witness on first influenced pack engagement.
        await EldritchInfluence.OnEldritchMonsterKilled(player, ctx, monster, peers);

        // Decrement remaining count in this monster's Eldritch pack and roll Altar spawn on pack completion
        // (or periodic kill threshold if monster was not tracked by pack index).
        int kills = Interlocked.Increment(ref ctx.EldritchKills);
        bool rollAltar;
        lock (ctx.Gate)
        {
            if (monster.ObjectId != 0 && ctx.EldritchMonsters.TryRemove(monster.ObjectId, out int packIndex))
            {
                int left = ctx.PackRemaining.AddOrUpdate(packIndex, 0, (_, prev) => Math.Max(0, prev - 1));
                rollAltar = left == 0;
            }
            else rollAltar = kills % 12 == 0;
        }
        if (!rollAltar) return;
        EldritchInfluence.Persist(ctx);

        await TrySpawnAltarAt(player, ctx, (monster.X, monster.Y), peers);
    }

    internal static async Task TrySpawnFirstInfluenceAltar(Player player, EldritchInfluence.InstanceContext ctx,
        (int X, int Y) at, Random rng)
    {
        if (ctx.Boss != PrimordialBoss.CleansingFire
            || Interlocked.Exchange(ref ctx.FirstInfluenceAltarRolled, 1) != 0) return;
        EldritchInfluence.Persist(ctx);
        int chance = global::Game.MapModsOf(player)?.Get(Stat.MapCleansingFireInfluenceAltarSpawnOnInfluenceTickChancePct) ?? 0;
        if (chance > 0 && rng.Next(100) < chance)
            await TrySpawnAltarAt(player, ctx, at, guaranteed: true, rng: rng);
    }

    static bool BossTargetAvailable(Player player, EldritchInfluence.InstanceContext ctx) =>
        !ctx.MapBossDead
        && player.Layout.Id != "MapWorldsJungleValley"
        && AtlasProgress.OfArea(player.Layout.Id) is { Bosses.Count: > 0 } node
        && node.Bosses.Any(b => !string.IsNullOrEmpty(b));

    /// <summary>Attempts to roll and spawn an Eldritch Altar at <paramref name="at"/> in the current map instance. Each eligible roll is independent, without a map-wide cap.</summary>
    public static async Task<SpawnedAltar?> TrySpawnAltarAt(Player player, EldritchInfluence.InstanceContext ctx,
        (int X, int Y) at, IReadOnlyList<Player>? peers = null, bool guaranteed = false, Random? rng = null)
    {
        var instance = player.Instance;
        var world = player.Area;
        bool Current(Player peer) => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance)
            && ReferenceEquals(peer.Area, world);
        if (!Current(player) || !ReferenceEquals(EldritchInfluence.ContextOf(player), ctx)) return null;
        rng ??= Random.Shared;
        // Not inside another league encounter's own space (a Hive Fortress's interior).
        if (GameEvents.BlocksLeagueContentAt(player, at)) return null;
        var areaStats = player.Instance.AreaStats(() => global::Game.AreaLeagueStats(player));

        if (!guaranteed)
        {
            int bonusChancePct = ctx.Boss == PrimordialBoss.Tangle
                ? areaStats.GetValueOrDefault(Stat.MapTangleAltarSpawnChancePlusPct)
                : 0;
            long chancePermyriad = Math.Clamp(BasePackAltarSpawnChancePct * (100L + bonusChancePct), 500, 9500);
            if (rng.Next(10_000) >= chancePermyriad) return null;
        }

        var cell = player.Layout.Near(at);
        string path = EldritchInfluence.Bosses.TryGetValue(ctx.Boss, out var cfg)
            ? cfg.AltarMetadataPath
            : ctx.Boss == PrimordialBoss.Tangle ? PrimordialAltarObject.TanglePath : PrimordialAltarObject.CleansingFirePath;

        SpawnedAltar altar;
        while (true)
        {
            HashSet<int> offeredDownsides = [];
            bool allowBossTarget;
            int registered;
            lock (ctx.Gate)
            {
                registered = ctx.Altars.Count;
                foreach (var existing in ctx.Altars.Values)
                {
                    foreach (var mod in existing.Choice1.Downsides) offeredDownsides.Add(mod.Def.ModRow);
                    foreach (var mod in existing.Choice2.Downsides) offeredDownsides.Add(mod.Def.ModRow);
                }
                allowBossTarget = BossTargetAvailable(player, ctx);
            }

            var rolled = RollAltarChoices(ctx.Boss, ctx.HardMode, allowBossTarget, areaStats, rng, offeredDownsides);
            if (rolled is null) return null;
            lock (ctx.Gate)
            {
                if (!Current(player)) return null;
                // Registrations are append-only. Reroll if another offer reserved a downside.
                if (ctx.Altars.Count != registered || allowBossTarget && !BossTargetAvailable(player, ctx)) continue;
                uint entityId = player.TakeObjectId();
                altar = new SpawnedAltar
                {
                    EntityId = entityId,
                    Boss = ctx.Boss,
                    MetadataPath = path,
                    X = cell.X,
                    Y = cell.Y,
                    Choice1 = rolled.Value.Choice1,
                    Choice2 = rolled.Value.Choice2,
                };
                ctx.Altars[entityId] = altar;
                ctx.AltarsSpawned++;
                EldritchInfluence.Persist(ctx);
                break;
            }
        }

        byte[] createPacket = InstanceEntities.CreateObject(
            altar.EntityId,
            InstanceEntities.ObjectTypeHash(altar.MetadataPath),
            altar.ToWireObject().Blob());

        await global::Game.SendToAreaMembers(
            (peers ?? InstanceClients(player)).Where(p => p.Connection.PlayerSent && Current(p)),
            async peer =>
            {
                try
                {
                    await global::Game.SendWorldCreate(peer, altar.EntityId, createPacket,
                        $"0x02bb spawn {ctx.Boss} Eldritch Altar 0x{altar.EntityId:x} at ({altar.X}, {altar.Y})", still: () => Current(peer));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            });
        return altar;
    }

    /// <summary>Replays already-spawned Eldritch Altars to a player re-entering or joining the map instance.</summary>
    public static async Task ReplayAltarsToPlayer(Player player, EldritchInfluence.InstanceContext ctx)
    {
        List<SpawnedAltar> snapshot;
        lock (ctx.Gate) snapshot = [.. ctx.Altars.Values];
        if (snapshot.Count == 0) return;
        foreach (var altar in snapshot)
        {
            byte[] createPacket = InstanceEntities.CreateObject(
                altar.EntityId,
                InstanceEntities.ObjectTypeHash(altar.MetadataPath),
                altar.ToWireObject().Blob());
            await global::Game.SendWorldCreate(player, altar.EntityId, createPacket,
                $"0x02bb replay {ctx.Boss} Eldritch Altar 0x{altar.EntityId:x} (activated={altar.Activated})");
        }
        if (Volatile.Read(ref ctx.AltarsActivated) > 0 && BuildLiveAreaStatsPacket(player, ctx.PlayerDropSnapshot) is { } areaStatsPacket)
            await Send(player, areaStatsPacket, $"0x019d AreaStats replay (altars={ctx.AltarsActivated})");
    }

    // ---- Handling C→S 0x028e (SelectEldritchAltar) ----

    /// <summary>Handles <c>C→S 0x028e</c> (<c>u32 BE altarEntityId, u8 choice 1|2</c>): validates the altar,
    /// transitions <c>StateMachine.activated = 1</c>, applies the chosen upside &amp; downside modifiers to the
    /// live instance, and broadcasts <c>S→C 0x02c9</c> Ruleset 99 sub-id 0.</summary>
    public static async Task<bool> HandleSelectAltar(Player player, InstanceMapDevice.SelectEldritchAltar req)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (req.Choice is not (1 or 2)) return true;

        var ctx = EldritchInfluence.ContextOf(player);
        if (ctx is null) return true;

        AltarOption chosen;
        SpawnedAltar altar;
        bool playerStatsChanged = false;
        bool minionCombatChanged = false;
        bool bossCombatChanged = false;
        Dictionary<uint, int> minionCombatSnapshot = [];
        Dictionary<uint, int> bossCombatSnapshot = [];

        lock (ctx.Gate)
        {
            if (!ctx.Altars.TryGetValue(req.AltarEntityId, out altar!) || altar.Activated)
                return true;
            // The client opens the altar choice UI on click from any distance and sends 0x028e only when
            // an option is picked, so no interaction range check belongs here.
            altar.Activated = true;
            ctx.AltarsActivated++;
            chosen = req.Choice == 1 ? altar.Choice1 : altar.Choice2;

            foreach (var down in chosen.Downsides)
            {
                switch (down.Def.TargetType)
                {
                    case TargetPlayer:
                        ctx.PlayerDownsides.Add(down);
                        AccumulateStats(ctx.ActivePlayerStats, down);
                        playerStatsChanged = true;
                        break;
                    case TargetInfluencedMonsters:
                        ctx.MinionDownsides.Add(down);
                        AccumulateStats(ctx.ActiveMinionCombatStats, down);
                        minionCombatChanged = true;
                        break;
                    case TargetMapBoss:
                        ctx.BossDownsides.Add(down);
                        AccumulateStats(ctx.ActiveBossCombatStats, down);
                        bossCombatChanged = true;
                        break;
                }
            }

            foreach (var up in chosen.Upsides)
            {
                switch (up.Def.TargetType)
                {
                    case TargetPlayer:
                        ctx.PlayerUpsides.Add(up);
                        AccumulateStats(ctx.ActivePlayerDropStats, up);
                        break;
                    case TargetInfluencedMonsters:
                        ctx.MinionUpsides.Add(up);
                        AccumulateStats(ctx.ActiveMinionDropStats, up);
                        break;
                    case TargetMapBoss:
                        ctx.BossUpsides.Add(up);
                        AccumulateStats(ctx.ActiveBossDropStats, up);
                        break;
                }
            }

            if (ctx.ActivePlayerDropStats.Count > 0)
            {
                ctx.PlayerDropSnapshot = new Dictionary<uint, int>(ctx.ActivePlayerDropStats);
                // Publish Altar IIQ/IIR additively onto the instance's Area bucket so it stacks additively with Map
                // IIQ/IIR, respects Meticulous Appraiser, and propagates to Maps, Gold, Strongboxes, and BossDrops.
                if (player.Instance is not null)
                {
                    var instanceLoot = global::Game.LootStateOf(player.Instance);
                    instanceLoot.AltarExperiencePct = ctx.ActivePlayerDropStats.GetValueOrDefault(Stat.MapExperienceGainPlusPct);
                    instanceLoot.AltarIiqPct = ctx.ActivePlayerDropStats.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct);
                    instanceLoot.AltarIirPct = ctx.ActivePlayerDropStats.GetValueOrDefault(Stat.MapItemDropRarityPlusPct);
                }
            }
            if (ctx.ActiveMinionDropStats.Count > 0)
                ctx.MinionDropSnapshot = new Dictionary<uint, int>(ctx.ActiveMinionDropStats);
            if (ctx.ActiveBossDropStats.Count > 0)
                ctx.BossDropSnapshot = new Dictionary<uint, int>(ctx.ActiveBossDropStats);
            if (minionCombatChanged) minionCombatSnapshot = new Dictionary<uint, int>(ctx.ActiveMinionCombatStats);
            if (bossCombatChanged) bossCombatSnapshot = new Dictionary<uint, int>(ctx.ActiveBossCombatStats);
            EldritchInfluence.Persist(ctx);
        }

        // Apply combat downsides immediately to living/dormant Eldritch monsters and Map Bosses in this instance.
        if (minionCombatChanged)
            ApplyCombatStatsToMonsters(player, ctx, minionCombatSnapshot, isBoss: false);
        if (bossCombatChanged)
            ApplyCombatStatsToMonsters(player, ctx, bossCombatSnapshot, isBoss: true);

        var sourceInstance = player.Instance;
        var sourceArea = player.Area;
        var sourceLayout = player.Layout;
        bool Current(Player peer) => peer.HasClient && !peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent
            && ReferenceEquals(peer.Instance, sourceInstance) && ReferenceEquals(peer.Area, sourceArea);
        try
        {
            try
            {
                await EldritchInfluence.SpawnAltarPack(player, ctx, (altar.X, altar.Y),
                    sourceInstance, sourceArea, sourceLayout);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                Console.WriteLine($"[atlas] altar pack spawn failed: {ex.Message}");
            }
        }
        finally
        {
            await ctx.Delivery.WaitAsync();
            try { await PublishActivation(); }
            finally { ctx.Delivery.Release(); }
        }

        async Task PublishActivation()
        {
            var livePeers = InGame.Keys.Where(Current).ToList();
            if (livePeers.Count == 0) return;
            byte[] hudPacket;
            IReadOnlyDictionary<uint, int>? drops;
            lock (ctx.Gate)
            {
                hudPacket = BuildHudPacketLocked(ctx);
                drops = ctx.PlayerDropSnapshot;
            }
            byte[]? areaStatsPacket = BuildLiveAreaStatsPacket(livePeers[0], drops);
            byte[] activatePacket = PrimordialAltarObject.ActivatedUpdate(altar.EntityId, doodads: true);
            await global::Game.SendToAreaMembers(livePeers, async peer =>
            {
                try
                {
                    if (!Current(peer)) return;
                    await global::Game.SendWorldRecord(peer, altar.EntityId, activatePacket,
                        $"0x02bc Eldritch Altar 0x{altar.EntityId:x} activated (choice {req.Choice})", still: () => Current(peer));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            });
            foreach (var peer in livePeers)
            {
                if (!Current(peer)) continue;
                try
                {
                    if (playerStatsChanged) global::Game.RecomputePoolsAndSpeed(peer);
                    if (areaStatsPacket is not null)
                        await Send(peer, areaStatsPacket.ToArray(),
                            $"0x019d AreaStats live update (altar #{ctx.AltarsActivated})");
                    if (!Current(peer)) continue;
                    await Send(peer, hudPacket.ToArray(),
                        $"0x02c9 AtlasPrimordialBossInfluenceRules sub-id 0 (altar #{ctx.AltarsActivated})");
                    if (playerStatsChanged && Current(peer))
                    {
                        await global::Game.SendCharacterStats(peer, PlayerStatChange.Build);
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            }
        }

        Console.WriteLine($"[atlas] {player.Connection.Remote} <= 0x028e Eldritch Altar 0x{altar.EntityId:x} choice {req.Choice} " +
            $"({chosen.Downsides.Count} downside(s), {chosen.Upsides.Count} upside(s), total altars={ctx.AltarsActivated})");
        return true;
    }

    static void AccumulateStats(Dictionary<uint, int> into, RolledMod mod)
    {
        for (int i = 0; i < Math.Min(mod.Def.Stats.Count, mod.StatValues.Length); i++)
        {
            uint statId = mod.Def.Stats[i].StatId;
            int value = mod.StatValues[i];
            if (value != 0)
                into[statId] = (int)Math.Clamp((long)into.GetValueOrDefault(statId) + value, int.MinValue, int.MaxValue);
        }
    }

    static void ApplyCombatStatsToMonsters(Player player, EldritchInfluence.InstanceContext ctx,
        IReadOnlyDictionary<uint, int> stats, bool isBoss)
    {
        if (player.Area is null || stats.Count == 0) return;
        using var mutation = global::Game.ProjectileMutation(player, advance: false);
        var area = player.Area;
        var node = AtlasProgress.OfArea(player.Layout.Id);
        bool knownBossNode = node is { Bosses.Count: > 0 } && node.Bosses.Any(b => !string.IsNullOrEmpty(b));
        bool addsEnergyShield = isBoss && stats.GetValueOrDefault(Stat.MaximumLifePctToAddAsMaximumEnergyShield) != 0;
        foreach (var (id, m) in area.Monsters.Concat(area.DormantRoster))
        {
            if (!m.Hostile || m.Dead || m.Life <= 0) continue;
            bool match = isBoss
                ? (m.Rarity == MonsterRarity.Unique && knownBossNode && node!.Bosses.Contains(m.Variety?.Id ?? ""))
                : EldritchInfluence.IsEldritchMonster(ctx, id, m.Variety?.Id ?? "");
            if (!match) continue;
            ApplyAltarCombatStats(area, id, m, stats, addsEnergyShield);
        }
    }

    static void ApplyAltarCombatStats(GameArea area, uint id, SpawnedMonster m,
        IReadOnlyDictionary<uint, int> stats, bool addsEnergyShield)
    {
        m.SetTemporaryStats("eldritch.altar", stats);
        if (!addsEnergyShield) return;
        m.AfterStatsRebuild((_, effects) =>
        {
            if (m.Dead || m.Life == 0) return;
            long baseLife = m.Variety is { } variety ? global::Game.Monsters.BaseLife(variety, m.Level) ?? (long)m.MaxLife : m.MaxLife;
            uint maximum = global::Game.ComputeMonsterMaxEnergyShield(m.Variety, m.Level, baseLife, m.MaxLife, effects,
                m.LifeConvertedToShield);
            global::Game.SyncMonsterMaxEnergyShieldLocked(area, id, m, maximum);
        });
    }

    /// <summary>Applies the current altar combat downsides to a monster the moment it is created or activated, so
    /// held-back, later-spawned and scripted monsters/bosses receive the same penalties as the ones alive when the
    /// altar was selected.</summary>
    public static void ApplyCombatStatsToMonster(Player player, uint monsterId, SpawnedMonster monster)
    {
        if (player.Area is null || !monster.Hostile || monster.Dead || monster.Life == 0) return;
        if (EldritchInfluence.ContextOf(player) is not { } ctx) return;
        var node = AtlasProgress.OfArea(player.Layout.Id);
        bool isBoss = monster.Rarity == MonsterRarity.Unique
            && node is { Bosses.Count: > 0 }
            && node.Bosses.Any(b => !string.IsNullOrEmpty(b))
            && node.Bosses.Contains(monster.Variety?.Id ?? "");
        bool isMinion = EldritchInfluence.IsEldritchMonster(ctx, monsterId, monster.Variety?.Id ?? "");
        if (!isBoss && !isMinion) return;
        IReadOnlyDictionary<uint, int>? stats = null;
        lock (ctx.Gate)
        {
            if (isBoss && ctx.ActiveBossCombatStats.Count > 0)
                stats = new Dictionary<uint, int>(ctx.ActiveBossCombatStats);
            else if (isMinion && ctx.ActiveMinionCombatStats.Count > 0)
                stats = new Dictionary<uint, int>(ctx.ActiveMinionCombatStats);
        }
        if (stats is null) return;
        bool addsEnergyShield = isBoss && stats.GetValueOrDefault(Stat.MaximumLifePctToAddAsMaximumEnergyShield) != 0;
        ApplyAltarCombatStats(player.Area, monsterId, monster, stats, addsEnergyShield);
    }

    // ---- S→C 0x02c9 Ruleset 99 HUD Helper ----

    /// <summary>Builds the current <c>S→C 0x02c9</c> Ruleset 99 sub-id 0 payload for the player's instance
    /// (empty lists when no altar has been activated yet).</summary>
    public static byte[] CurrentHudMessage(Player player)
    {
        var ctx = EldritchInfluence.ContextOf(player);
        if (ctx is null)
            return InstanceRulesets.PrimordialAltarHud([], [], [], [], [], []);
        lock (ctx.Gate)
            return BuildHudPacketLocked(ctx);
    }

    static byte[]? BuildLiveAreaStatsPacket(Player player, IReadOnlyDictionary<uint, int>? playerDropStats)
    {
        if (player.Instance is null) return null;
        var primary = new Dictionary<uint, int>(player.Instance.AreaStats(() => global::Game.AreaLeagueStats(player)));
        var secondary = new Dictionary<uint, int>(player.Instance.AreaDisplayStats(() => new Dictionary<uint, int>()));
        if (playerDropStats is { Count: > 0 })
        {
            foreach (var (statId, value) in playerDropStats)
            {
                if (value == 0) continue;
                primary[statId] = (int)Math.Clamp((long)primary.GetValueOrDefault(statId) + value, int.MinValue, int.MaxValue);
                secondary[statId] = (int)Math.Clamp((long)secondary.GetValueOrDefault(statId) + value, int.MinValue, int.MaxValue);
            }
        }
        return InstanceProtocol.AreaStats(
            [.. primary.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value))],
            [.. secondary.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value))]);
    }

    static byte[] BuildHudPacketLocked(EldritchInfluence.InstanceContext ctx) =>
        InstanceRulesets.PrimordialAltarHud(
            [.. ctx.PlayerUpsides.Select(m => m.ToHudMod())],
            [.. ctx.PlayerDownsides.Select(m => m.ToHudMod())],
            [.. ctx.MinionUpsides.Select(m => m.ToHudMod())],
            [.. ctx.MinionDownsides.Select(m => m.ToHudMod())],
            [.. ctx.BossUpsides.Select(m => m.ToHudMod())],
            [.. ctx.BossDownsides.Select(m => m.ToHudMod())]);

    // ---- Live Gameplay Hooks (Player Stats, Incoming Damage, Drops) ----

    static readonly ConditionalWeakTable<Player, double[]> HitGroundCooldowns = new();

    internal static void DropGroundOnPlayerHit(Player player, uint attackerId, SpawnedMonster attacker, double now)
    {
        if (!attacker.Hostile || EldritchInfluence.ContextOf(player) is not { } context || context.AltarsActivated == 0) return;
        int chilled, shocked, burning;
        lock (context.Gate)
        {
            chilled = context.ActivePlayerStats.GetValueOrDefault(Stat.EnemiesHittingYouDropChilledGroundPct);
            shocked = context.ActivePlayerStats.GetValueOrDefault(Stat.EnemiesHittingYouDropShockedGroundPct);
            burning = context.ActivePlayerStats.GetValueOrDefault(Stat.EnemiesHittingYouDropBurningGroundPct);
        }
        if (chilled <= 0 && shocked <= 0 && burning <= 0) return;

        var cooldowns = HitGroundCooldowns.GetValue(player, static _ => new double[3]);
        TryDrop(0, chilled, "Ice", Stat.ActionSpeedMinusPctFromChill, 10);
        TryDrop(1, shocked, "Lightning", Stat.BaseDamageTakenPlusPctFromShock, 15);
        if (burning > 0)
        {
            // The chance stat does not specify fire damage. Use the attacker's base damage for the ground's DPS.
            double hardest = attacker.Attack is { } swing ?
                global::Game.WithFightDamage(attacker, swing.Damage).MaxTotal : 1;
            int damagePerMinute = (int)(60 * Math.Clamp(hardest, 1, int.MaxValue / 60));
            TryDrop(2, burning, "Fire", Stat.BaseFireDamageTakenPerMinute, damagePerMinute);
        }

        void TryDrop(int index, int chance, string type, uint stat, int value)
        {
            if (chance <= 0 || now < cooldowns[index]
                || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)
                || global::Game.GroundKindOf(type) is not { ArtCells: > 0 } ground) return;
            cooldowns[index] = now + 2.0;
            var at = attacker.Walk.Position(now);
            // The hit identifies the dropping enemy and its position before the shared ground object is admitted.
            // Use the three-second lifetime of the corresponding altar death-ground effects.
            player.Area.Defer(area =>
            {
                if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
                    _ = global::Game.PlaceHostileGround(player, attackerId, ground,
                        new Dictionary<uint, int> { [stat] = value }, at, ground.ArtCells, 3.0);
            });
        }
    }

    /// <summary>Applies active Player Eldritch Altar downside stats to the character's stat sheet in that map.</summary>
    public static void ApplyPlayerStats(StatSheet sheet)
    {
        var ctx = EldritchInfluence.ContextOf(sheet.Player);
        if (ctx is null) return;
        lock (ctx.Gate)
        {
            if (ctx.ActivePlayerStats.Count == 0) return;
            foreach (var (statId, value) in ctx.ActivePlayerStats)
                if (value != 0) sheet.Add(statId, value);
        }
    }

    /// <summary>Applies per-altar increased damage taken (<c>map_cleansing_fire_influenced_map_player_damage_taken_+%_per_altar_used</c>).</summary>
    public static int AdjustIncomingDamage(Player player, int damage)
    {
        if (damage <= 0) return damage;
        var ctx = EldritchInfluence.ContextOf(player);
        if (ctx is null || ctx.AltarsActivated == 0) return damage;
        int perAltar = global::Game.MapModsOf(player)?.Get(Stat.MapCleansingFireInfluencedMapPlayerDamageTakenPlusPctPerAltarUsed) ?? 0;
        if (perAltar <= 0) return damage;
        long scaled = (long)damage * (100L + (long)perAltar * ctx.AltarsActivated) / 100L;
        return (int)Math.Clamp(scaled, 1, int.MaxValue);
    }


    /// <summary>Applies Player, Eldritch Minion, and Map Boss Eldritch Altar drop upsides and duplication chances.</summary>
    public static void ApplyDrops(DropRoll roll)
    {
        var ctx = EldritchInfluence.ContextOf(roll.Player);
        if (ctx is null) return;
        TryAddEldritchInfluencedItemDrop(roll, ctx);
        if (EldritchInfluence.IsEldritchMonster(ctx, roll.Monster.ObjectId, roll.Monster.VarietyId))
        {
            string source = ctx.Boss == PrimordialBoss.Tangle ? "EaterOfWorlds" : "SearingExarch";
            var pool = DropsFor(roll.Player).AtlasCurrencyPool(source);
            if (pool.Count > 0)
            {
                // Weights are permyriad shares of a kill. Unallocated probability drops nothing.
                double draw = global::Game.AreaRng(roll.Player).NextDouble() * 10_000;
                foreach (var entry in pool)
                {
                    if (roll.Monster.Level < entry.DropLevel) continue;
                    draw -= entry.Weight;
                    if (draw >= 0) continue;
                    roll.Made.Add(ItemCatalog.Create(entry.Type) with { ItemLevel = (byte)Math.Clamp((int)roll.Monster.Level, 1, 100) });
                    break;
                }
            }
        }
        var mapMods = global::Game.MapModsOf(roll.Player);
        // Rampant Growth: Tangle maps duplicate dropped Eldritch Ichor from any source, not only altar rewards.
        int globalDupIchor = ctx.Boss == PrimordialBoss.Tangle
            ? mapMods?.Get(Stat.MapTangleInfluencedMapDuplicatePrimordialCurrencyChancePct) ?? 0
            : 0;
        if (globalDupIchor > 0)
        {
            roll.Changes.Add((drop, rng) =>
                drop.Type.Class == "StackableCurrency"
                && drop.Type.Id.StartsWith("Metadata/Items/Currency/CurrencyEldritchIchor", StringComparison.Ordinal)
                && rng.Next(100) < globalDupIchor
                    ? [drop, drop]
                    : [drop]);
        }
        int altarsUsed = Volatile.Read(ref ctx.AltarsActivated);
        if (altarsUsed == 0) return;

        var playerDropStats = ctx.PlayerDropSnapshot;
        var minionDropStats = ctx.MinionDropSnapshot;
        var bossDropStats = ctx.BossDropSnapshot;
        if (playerDropStats is null && minionDropStats is null && bossDropStats is null) return;

        // 1. Player upsides: Altar IIQ/IIR is already applied additively into Game.InstanceLootState's AltarIiqPct/AltarIirPct
        // (respecting Meticulous Appraiser and scaling Maps/Gold/Strongboxes); apply category duplication chances here.
        if (playerDropStats is { Count: > 0 })
        {
            int dupCurrency = playerDropStats.GetValueOrDefault(Stat.PctChanceToDuplicateDroppedCurrency);
            int dupGems = playerDropStats.GetValueOrDefault(Stat.PctChanceToDuplicateDroppedGems);
            int dupUniques = playerDropStats.GetValueOrDefault(Stat.PctChanceToDuplicateDroppedUniques);
            int dupScarabs = playerDropStats.GetValueOrDefault(Stat.PctChanceToDuplicateDroppedScarabs);
            int dupMaps = playerDropStats.GetValueOrDefault(Stat.PctChanceToDuplicateDroppedMaps);
            int dupCards = playerDropStats.GetValueOrDefault(Stat.PctChanceToDuplicateDroppedDivinationCards);

            if (dupCurrency > 0 || dupGems > 0 || dupUniques > 0 || dupScarabs > 0 || dupMaps > 0 || dupCards > 0)
            {
                roll.Changes.Add((drop, rng) =>
                {
                    int chance = drop.Type.Class switch
                    {
                        "StackableCurrency" when drop.Type.Id.StartsWith("Metadata/Items/Currency/", StringComparison.Ordinal) => dupCurrency,
                        "Active Skill Gem" or "Support Skill Gem" => dupGems,
                        "MapFragment" when drop.Type.Id.StartsWith("Metadata/Items/Scarabs/", StringComparison.Ordinal) => dupScarabs,
                        "Map" or "MapKey" => dupMaps,
                        "DivinationCard" => dupCards,
                        _ when drop.Item.Rarity == ItemRarity.Unique => dupUniques,
                        _ => 0,
                    };
                    if (chance > 0 && rng.Next(100) < chance)
                        return [drop, drop];
                    return [drop];
                });
            }
        }

        if (minionDropStats is null && bossDropStats is null) return;

        // Rampant Growth's Tangle Ichor duplication is registered above as one global change for every drop, including
        // the altar reward stacks added below; only the Exarch altar-reward Ember path still rolls here.
        int dupEldritchCurrency = ctx.Boss == PrimordialBoss.Tangle
            ? 0
            : (mapMods?.Get(Stat.MapCleansingFireInfluencedMapDuplicatePrimordialCurrencyChancePct) ?? 0)
              + (mapMods?.Get(Stat.MapCleansingFireInfluencedMapDuplicatePrimordialCurrencyChancePctPerAltarUsed) ?? 0) * altarsUsed;

        string duplicateCurrencyPrefix = ctx.Boss == PrimordialBoss.Tangle
            ? "Metadata/Items/Currency/CurrencyEldritchIchor"
            : "Metadata/Items/Currency/CurrencyEldritchEmber";

        var rng = Random.Shared;
        var catalog = ItemsFor(roll.Player);
        var drops = DropsFor(roll.Player);
        var league = LeagueFor(roll.Player);

        // 2. Eldritch Minion upsides: tenths-of-a-percent chance per Eldritch minion kill (divide_by_ten in stat_descriptions).
        if (minionDropStats is { Count: > 0 } && EldritchInfluence.IsEldritchMonster(ctx, roll.Monster.ObjectId, roll.Monster.VarietyId))
        {
            foreach (var (statId, tenths) in minionDropStats)
            {
                if (tenths <= 0) continue;
                int count = tenths / 1000 + (rng.Next(1000) < tenths % 1000 ? 1 : 0);
                if (count <= 0) continue;
                AddAltarDropReward(roll, statId, count, dupEldritchCurrency, duplicateCurrencyPrefix, catalog, drops, league, rng);
            }
        }

        // Final Map Boss upsides resolve on the kill that completes the map's boss encounter.
        bool completesBossEncounter = bossDropStats is { Count: > 0 }
            && roll.Monster.Rarity == MonsterRarity.Unique
            && AtlasProgress.OfArea(roll.Player.Layout.Id) is { } node
            && AtlasProgress.CompletesMap(node, roll.Monster, roll.Player.Area);
        if (completesBossEncounter)
        {
            // A sweep can remove every sibling before the first queued death pays out.
            lock (ctx.Gate)
            {
                if (ctx.CompletingBossId.HasValue) return;
                ctx.CompletingBossId = roll.Monster.ObjectId;
                EldritchInfluence.Persist(ctx);
            }
            foreach (var (statId, count) in bossDropStats!)
            {
                if (count <= 0) continue;
                AddAltarDropReward(roll, statId, count, dupEldritchCurrency, duplicateCurrencyPrefix, catalog, drops, league, rng);
            }
        }
    }

    static void TryAddEldritchInfluencedItemDrop(DropRoll roll, EldritchInfluence.InstanceContext ctx)
    {
        var mapMods = global::Game.MapModsOf(roll.Player);
        int infPermyriad = ctx.Boss == PrimordialBoss.Tangle
            ? mapMods?.Get(Stat.MapTangleInfluenceMonsterAdditionalInfluenceItemChancePermyriad) ?? 0
            : mapMods?.Get(Stat.MapCleansingFireInfluenceMonsterAdditionalInfluenceItemChancePermyriad) ?? 0;
        if (infPermyriad <= 0) return;
        if (!EldritchInfluence.IsEldritchMonster(ctx, roll.Monster.ObjectId, roll.Monster.VarietyId)) return;
        var rng = Random.Shared;
        if (rng.Next(10_000) >= infPermyriad) return;

        int level = Math.Clamp(roll.Monster.Level, 1, 100);
        var dropCtx = DropContext.MonsterKill(roll.Monster.Rarity, false, roll.Monster.VarietyId,
            areaId: roll.Player.Layout.Id, leagueId: LeagueFor(roll.Player).Id, hardMode: LeagueFor(roll.Player).HardMode);
        if (DropsFor(roll.Player).RollRareArmour(level, roll.Monster.Rarity, rng, inMap: true, dropCtx) is not { } baseDrop)
            return;
        var rolls = RollsFor(roll.Player);
        var influenced = ctx.Boss == PrimordialBoss.Tangle
            ? rolls.EldritchIchor(baseDrop.Item, baseDrop.Type, 1, rng)
            : rolls.EldritchEmber(baseDrop.Item, baseDrop.Type, 1, rng);
        if (influenced is not null)
            roll.Made.Add(influenced);
    }

    static void AddAltarDropReward(DropRoll roll, uint statId, int count, int dupEldritchCurrency, string duplicateCurrencyPrefix,
        ItemCatalog catalog, ItemDrops drops, LeagueRuntime league, Random rng)
    {
        if (_currencyDropStatToItem.TryGetValue(statId, out string? itemId))
        {
            int total = count;
            if (dupEldritchCurrency > 0 && itemId.StartsWith(duplicateCurrencyPrefix, StringComparison.Ordinal))
                for (int i = 0; i < count; i++)
                    if (rng.Next(100) < dupEldritchCurrency) total++;
            if (catalog.ById(itemId) is { Supported: true })
                roll.Stacks.Add((itemId, total));
            return;
        }

        if (_scarabDropStatToItems.TryGetValue(statId, out string[]? matching) && matching.Length > 0
            && _scarabDropStatFilters.TryGetValue(statId, out var filter))
        {
            var mapMods = global::Game.MapModsOf(roll.Player);
            if (global::Game.ScarabsDisabled(mapMods)) return;
            for (int i = 0; i < count; i++)
            {
                if (drops.ScarabByFilter(rng, roll.Monster.Level, filter, mapMods) is { } scarab)
                    roll.Made.Add(scarab.Item);
            }
            return;
        }

        if (_divCardMinionDropStats.Contains(statId) || _divCardBossDropStats.Contains(statId))
        {
            var dropCtx = DropContext.MapCurrency(roll.Monster.Rarity, areaId: roll.Player.Layout.Id,
                leagueId: league.Id, hardMode: league.HardMode);
            string? requiredTag = _divCardRequiredTags.GetValueOrDefault(statId);
            for (int i = 0; i < count; i++)
                if (drops.Card(rng, roll.Monster.Level, null, dropCtx, requiredTag) is { } card)
                    roll.Made.Add(card.Item with { StackSize = 1 });
        }
    }

    internal static List<Player> InstanceClients(Player player)
    {
        var peers = InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance)
            && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed).ToList();
        return peers.Contains(player) ? peers : [player, .. peers];
    }
}
