using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The area stats a map instance is played with (InstanceEvents.AreaStats; S→C 0x1d's first stat list, which the client
/// copies to the world stats and its level generator reads): composed from the league, the map item and the device's
/// fragments, the character's active atlas preset and per-tier constants, as the server's map loads carry them:
/// area = atlas (global::AtlasStats.Compose) + fragments (unscaled) + explicit map mods × (100 + e) / 100 truncated each
/// + implicits (unscaled) + derived counts + the tier block + league blocks, e = global::AtlasStats.ModEffect. The rarity-gated
/// pack counts and Meticulous Appraiser's quantity are resolved in the list, so its readers need no rules.
/// Not composed: the account's constants (atlas completion bonus, voidstone, Maven, astrolabe, uber map unlocks), the
/// activated atlas node and the server's own rolls (Beyond and the influence type).
/// </summary>
public static partial class Game
{
    // The per-tier block of a map load, the same on every map of the tier: map_hidden_monster_life_+%_final by tier
    // 1..17 (MonsterMapDifficulty levels 68..84), map_hidden_monster_damage_+%_final = tier − 1 (none on tier 1),
    // map_atlas_information = 6912 + min(tier, 16).
    static readonly int[] MapHiddenLife = [0, 5, 9, 13, 19, 24, 30, 36, 43, 49, 55, 61, 68, 77, 87, 98, 109, 117];

    // The league blocks a map load carries when the atlas tree holds any node of a family (the node id's atlas_<family>_).
    static readonly Dictionary<string, (uint Stat, int Value)[]> MapLeagueBlocks = new()
    {
        ["blight"] = [(Stat.BlightPathPieceLengthModifierPct, 20)],
        ["alva"] = [(Stat.MapIncursionLeague, 1)],
        ["harvest"] = [(Stat.MapHarvestSeedsAreTier1, 1), (Stat.MapHarvestSeedsOfOtherColoursHaveChanceToUpgradeOnCompletingPlot, 1)],
    };

    /// <summary>The families with a league block.</summary>
    public static IReadOnlyCollection<string> MapLeagueBlockFamilies => MapLeagueBlocks.Keys;
    static Dictionary<byte, int> BossOptionMinTiers = new() { [1] = 1, [2] = 9, [3] = 9 };
    static Dictionary<byte, int> BossOptionUnlockFlags = new() { [1] = 225, [2] = 351, [3] = 352 };
    static readonly uint[] SupportedAreaRules = [Stat.MapNoExiles, Stat.MapNoExperienceGain, Stat.MapPlayerLoseNoExperienceOnDeath];
    static IReadOnlyDictionary<ushort, IReadOnlyDictionary<uint, int>> NativeAreaRules =
        new Dictionary<ushort, IReadOnlyDictionary<uint, int>>();
    static HashSet<ushort> AreasWithoutVaalDestination = [];

    public static int NativeAreaRule(ushort area, uint stat) =>
        NativeAreaRules.TryGetValue(area, out var rules) ? rules.GetValueOrDefault(stat) : 0;

    internal static void LoadMapAreaStats()
    {
        var areaRules = new Dictionary<ushort, IReadOnlyDictionary<uint, int>>();
        var noDestination = new HashSet<ushort>();
        foreach (var area in ClientTables.TableOrEmpty("WorldAreas"))
        {
            if (!area.Bool("IsVaalArea") && !area.Ints("VaalArea").Any()
                && area.Text("Id") is { } id && LeagueChances.Current.ChanceOf(id, LeagueChances.VaalSideArea).Chance > 0)
                noDestination.Add((ushort)area.Int("HASH16"));
            var rules = new Dictionary<uint, int>();
            foreach (int row in area.Ints("ModsKeys"))
                if (Items.Mods.Row(row) is { } mod)
                    foreach (var stat in mod.Stats)
                        if (stat.Min != 0 && SupportedAreaRules.Contains(stat.Id))
                            rules[stat.Id] = rules.GetValueOrDefault(stat.Id) + stat.Min;
            if (rules.Count > 0) areaRules[(ushort)area.Int("HASH16")] = rules;
        }
        NativeAreaRules = areaRules;
        AreasWithoutVaalDestination = noDestination;

        var minTiers = new Dictionary<byte, int> { [1] = 1 };
        foreach (var row in ClientTables.TableOrEmpty("AtlasPrimordialBossInfluence"))
        {
            if (row.IntOrNull("Boss") is not int boss || row.IntOrNull("MinMapTier") is not int minTier || minTier <= 0) continue;
            byte option = boss switch { 0 => 2, 1 => 3, _ => 0 };
            if (option == 0) continue;
            minTiers[option] = minTiers.TryGetValue(option, out int prev) ? Math.Min(prev, minTier) : minTier;
        }
        minTiers.TryAdd(2, 9);
        minTiers.TryAdd(3, 9);
        BossOptionMinTiers = minTiers;

        var unlockFlags = new Dictionary<byte, int>();
        foreach (var row in ClientTables.TableOrEmpty("AtlasPrimordialBossOptions"))
            if (row.IntOrNull("__col0") is >= 1 and <= 3 and int opt && row.IntOrNull("__col1") is > 0 and int flag)
                unlockFlags[(byte)opt] = flag;
        unlockFlags.TryAdd(1, 225);
        unlockFlags.TryAdd(2, 351);
        unlockFlags.TryAdd(3, 352);
        BossOptionUnlockFlags = unlockFlags;
    }

    /// <summary>Minimum map tier for an AtlasPrimordialBossOptions selection (1 Maven = T1, 2 Eater / 3 Exarch from AtlasPrimordialBossInfluence.MinMapTier).</summary>
    public static int BossOptionMinTier(byte bossOption) =>
        BossOptionMinTiers.TryGetValue(bossOption, out int min) ? min : int.MaxValue;

    /// <summary>Whether <paramref name="bossOption"/> (1 Maven, 2 Eater, 3 Exarch) is allowed on a map of this tier and rarity.</summary>
    public static bool IsBossOptionEligible(byte bossOption, int tier, ItemRarity rarity) =>
        bossOption is >= 1 and <= 3 && rarity != ItemRarity.Unique && tier >= BossOptionMinTier(bossOption) && tier <= 16;

    /// <summary>Optional hook registered by the Atlas module for special off-Atlas areas (Maven Void1..6 witness bosses)
    /// that Maven can witness when bossOption == 1 even when the area is not a regular Atlas map.</summary>
    public static Func<ushort, bool>? IsMavenWitnessableSpecialArea;

    /// <summary>Validates a map device boss option against Atlas eligibility, map rarity/tier, special layouts, and the player's unlock flag.</summary>
    public static byte EligibleBossOption(Player player, MapDevice.Opening opening, byte bossOption)
    {
        if (bossOption == 1 && BossOptionUnlockFlags.TryGetValue(1, out int mavenFlag)
            && player.Character.LeagueQuestFlags.Contains(mavenFlag)
            && IsMavenWitnessableSpecialArea?.Invoke(opening.Area.Hash16) == true)
            return 1;
        if (!opening.Area.UsesAtlas || !IsBossOptionEligible(bossOption, opening.Area.Tier, opening.Mods.MapRarity))
            return 0;
        if (MapDevices.Atlas?.ByHash16(opening.Area.Hash16) is { RequiresSpecificItem: true })
            return 0;
        if (BossOptionUnlockFlags.TryGetValue(bossOption, out int flag) && !player.Character.LeagueQuestFlags.Contains(flag))
            return 0;
        return bossOption;
    }

    /// <summary>Determines <c>Stat.MapSpawnEnvoy</c> (wire key 15661) for Eldritch Envoy terrain generation:
    /// <c>2</c> = <c>TangleQuest</c> (T5+ before LQF 351 / Flesh Compass), <c>3</c> = <c>CleansingFireQuest</c>
    /// (T6+ before LQF 352 / Luminous Astrolabe), or <c>0</c> when none applies.</summary>
    public static int ResolveEnvoySpawnStat(int tier, ItemRarity rarity, IReadOnlySet<int> leagueFlags,
        bool hasTangleAlteration = false, bool hasCleansingAlteration = false)
    {
        const int mavenBeaconUnlocked = 225, exploreAtlas = 1038, tangleIntro = 204,
            tangleBeaconUnlocked = 351, cleansingBeaconUnlocked = 352;
        if (rarity == ItemRarity.Unique || tier < 5) return 0;
        if (!leagueFlags.Contains(mavenBeaconUnlocked) && !leagueFlags.Contains(exploreAtlas)) return 0;
        bool needTangle = !leagueFlags.Contains(tangleBeaconUnlocked) && !hasTangleAlteration;
        bool needCleansing = tier >= 6 && !leagueFlags.Contains(cleansingBeaconUnlocked) && !hasCleansingAlteration;
        if (needTangle && needCleansing)
            return leagueFlags.Contains(tangleIntro) ? 3 : 2;
        if (needTangle) return 2;
        if (needCleansing) return 3;
        return 0;
    }

    static int ResolveMapEnvoyStat(string? league, MapDevice.Run map)
    {
        if (map.Mods.MapRarity == ItemRarity.Unique || map.Area.Tier < 5) return 0;
        var online = Program.InGame.Keys.FirstOrDefault(p =>
            !p.Closed && string.Equals(Program.CharacterName(p), map.Owner, StringComparison.OrdinalIgnoreCase));
        if (online is not null)
        {
            return ResolveEnvoySpawnStat(map.Area.Tier, map.Mods.MapRarity, online.Character.LeagueQuestFlags,
                ClientHasQuestFlag(online, "HaveTangleMapDeviceAlteration"),
                ClientHasQuestFlag(online, "HaveCleansingFireMapDeviceAlteration"));
        }
        var save = CharacterSaves.Load(map.Owner);
        var stash = AccountStash.For(AccountStash.Key(CharacterSaves.AccountOf(map.Owner) ?? map.Owner, league), Program.Items);
        var lqfs = new HashSet<int>(stash.LeagueQuestFlags);
        var qfs = save?.QuestFlags ?? [];
        return ResolveEnvoySpawnStat(map.Area.Tier, map.Mods.MapRarity, lqfs,
            qfs.Contains("HaveTangleMapDeviceAlteration"),
            qfs.Contains("HaveCleansingFireMapDeviceAlteration"));
    }

    /// <summary>InstanceEvents.AreaStats: the stats of the instance <paramref name="request"/> opens.</summary>
    public static IReadOnlyDictionary<uint, int>? MapAreaStats(AreaStatsRequest request)
    {
        bool deepwater = request.League?.Contains("Deepwater", StringComparison.OrdinalIgnoreCase) == true;
        Dictionary<uint, int> stats;
        if (request.Map is { Atlas: true } map)
        {
            var (atlas, families, preset, nodes) = LoadMapAtlas(request.League, map.Owner, map.Mods, request.Seed);
            GameHooks.RunMapAtlas(request.League, map, nodes, atlas);
            int spawnEnvoy = ResolveMapEnvoyStat(request.League, map);
            stats = ComposeMapAreaStats(map.Mods, map.Area.Tier, atlas, families, preset, deepwater, map.BossOption, spawnEnvoy,
                map.MapDeviceType);
        }
        else
            stats = ComposeMapAreaStats(request.Map?.Mods, request.Map?.Area is { TierStats: true } tiered ? tiered.Tier : 0,
                new Dictionary<uint, int>(), new HashSet<string>(), -1, deepwater, bossOption: 0, spawnEnvoy: 0,
                mapDeviceType: request.Map?.MapDeviceType ?? 1);
        // Any map's Synthesis extra mods, as MapAreaDisplayStats shows them, Atlas run or not.
        if (request.Map is { } anyMap) AddSynthesisExtraMods(stats, anyMap.Area.Level, request.Seed);
        if (NativeAreaRules.TryGetValue(request.Area, out var rules))
            foreach (var (key, value) in rules)
                stats[key] = Math.Max(value, stats.GetValueOrDefault(key));
        // A shared league chance can roll an entrance in campaign areas and maps even when WorldAreas has no
        // VaalArea destination; MapWorldsColonnade and MapWorldsLaboratory rolled one this way.
        // Cancel that roll in the stats both generators receive so the client sees the same layout.
        if (!request.HardMode && AreasWithoutVaalDestination.Contains(request.Area))
        {
            stats[Stat.MapSideAreaChancePlusPct] = -100;
            stats.Remove(Stat.MapForceSideArea);
        }
        GameHooks.RunAreaStatsComposed(request, stats);
        return stats;
    }

    /// <summary>InstanceEvents.AreaDisplayStats: only the map's own modifiers (explicit mods scaled by Atlas modifier
    /// effect, implicits, and fragments/scarabs), excluding raw Atlas passive tree stats and internal tier flags.</summary>
    public static IReadOnlyDictionary<uint, int>? MapAreaDisplayStats(AreaStatsRequest request)
    {
        if (request.Map is not { } map) return new Dictionary<uint, int>();
        Dictionary<uint, int> atlas;
        if (map.Atlas)
        {
            var loaded = LoadMapAtlas(request.League, map.Owner, map.Mods, request.Seed);
            GameHooks.RunMapAtlas(request.League, map, loaded.Nodes, loaded.Atlas);
            atlas = loaded.Atlas;
        }
        else atlas = new Dictionary<uint, int>();
        var shown = ComposeMapDisplayStats(map.Mods, atlas);
        // The Synthesis maps' extra mods show as the instance has them (MapAreaStats adds them the same way).
        if (map.Mods.Get(Stat.MapIsUnidentified) == 0)
        {
            AddSynthesisExtraMods(shown, map.Area.Level, request.Seed);
            return shown;
        }
        // An unidentified map hides its explicit modifiers' lines but keeps the totals (quantity, rarity, pack size).
        var m = map.Mods;
        // The fragments always include map_is_unidentified here, so the flat Stats fallback is never used.
        var hidden = ComposeMapDisplayStats(new MapMods(m.Stats, m.Quality)
        {
            Implicit = m.Implicit, Fragments = m.Fragments, FragmentCount = m.FragmentCount, ScarabCount = m.ScarabCount,
            ScarabKinds = m.ScarabKinds, MapRarity = m.MapRarity, Corrupted = m.Corrupted, AtlasFamilies = m.AtlasFamilies,
            ContentFlags = m.ContentFlags,
        }, atlas);
        hidden.Remove(Stat.MapIsUnidentified);
        foreach (uint key in EffectiveDisplayStats)
            if (shown.TryGetValue(key, out int total)) hidden[key] = total; else hidden.Remove(key);
        AddSynthesisExtraMods(hidden, map.Area.Level, request.Seed);
        return hidden;
    }

    static (Dictionary<uint, int> Atlas, HashSet<string> Families, int Preset, IReadOnlyList<AtlasPassives.Node> Nodes) LoadMapAtlas(string? league, string owner,
        MapMods mods, uint instanceSeed)
    {
        // The atlas: the active preset's nodes (HardMode vectors in a HardMode league), composed by the tree's rules.
        IReadOnlyList<IReadOnlyList<ushort>> presets;
        int preset;
        var online = Program.InGame.Keys.FirstOrDefault(p =>
            !p.Closed && string.Equals(Program.CharacterName(p), owner, StringComparison.OrdinalIgnoreCase));
        if (online is not null)
        {
            presets = online.Character.AtlasPassives;
            preset = AtlasActivePreset(online);
        }
        else
        {
            var stash = AccountStash.For(AccountStash.Key(CharacterSaves.AccountOf(owner) ?? owner, league), Program.Items);
            if (LoadAccountAtlasPassives(stash) is { Presets.Count: > 0 } accountPassives)
            {
                presets = accountPassives.Presets;
                preset = AtlasActivePreset(stash, presets);
            }
            else
            {
                presets = CharacterSaves.Load(owner)?.AtlasPassivePresets ?? [];
                preset = AtlasActivePreset(owner, presets);
            }
        }
        var resolvedLeague = ServerLeagues.Resolve(null, league, LeagueCatalog.Startup);
        var catalog = resolvedLeague.HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        var nodes = preset >= 0 && preset < presets.Count
            ? AtlasClusterPassives.Resolve(catalog, owner, presets[preset], resolvedLeague)
            : [];
        var atlas = global::AtlasStats.Compose(nodes);
        const uint randomNotables = Stat.MapXAdditionalRandomUnallocatedNotables;
        long count = (long)atlas.GetValueOrDefault(randomNotables) + ComposeMapDisplayStats(mods, atlas).GetValueOrDefault(randomNotables);
        if (count > 0)
        {
            int allocatedNotableCount = nodes.Count(node => node.IsNotable);
            var allocated = nodes.Select(node => node.GraphId).ToHashSet();
            var candidates = catalog.Nodes.Where(node => node.IsNotable && !node.IsKeystone && !node.IsJustIcon && !node.IsWormhole
                && !allocated.Contains(node.GraphId) && catalog.Links.ContainsKey(node.GraphId)).OrderBy(node => node.GraphId).ToArray();
            var random = new Random(unchecked((int)(instanceSeed ^ 0x41544c53)));
            for (int i = 0, take = (int)Math.Min(count, candidates.Length); i < take; i++)
            {
                int selected = random.Next(i, candidates.Length);
                (candidates[i], candidates[selected]) = (candidates[selected], candidates[i]);
                nodes.Add(candidates[i]);
            }
            atlas = global::AtlasStats.Compose(nodes, allocatedNotableCount);
        }
        var families = nodes.Select(global::AtlasStats.Family).Where(f => f.Length > 0).ToHashSet(StringComparer.Ordinal);
        return (atlas, families, preset, nodes);
    }

    // Stats flagged IsScalable = 0 in client.db Stats (e.g. map_spawn_two_bosses, map_unscaled_*) must never be scaled
    // by Atlas explicit map modifier effect.
    static readonly HashSet<uint> UnscalableMapStats = LoadUnscalableMapStats();

    static HashSet<uint> LoadUnscalableMapStats()
    {
        var set = new HashSet<uint>();
        if (!ClientTables.Has("Stats")) return set;
        foreach (var row in ClientTables.Table("Stats"))
            if (!row.Bool("IsScalable") && row.TextOrNull("Id") is { Length: > 0 } id && Stats.Key(id) is uint key)
                set.Add(key);
        return set;
    }

    static readonly Dictionary<int, int> UberMonsterLifeByLevel = LoadUberMonsterLife();

    static Dictionary<int, int> LoadUberMonsterLife()
    {
        var map = new Dictionary<int, int>();
        if (!ClientTables.Has("AtlasUberMonsterLifeScalingPerLevel")) return map;
        foreach (var row in ClientTables.Table("AtlasUberMonsterLifeScalingPerLevel"))
            if (row.IntOrNull("Level") is int lvl && row.IntOrNull("MoreLife") is int life)
                map[lvl] = life;
        return map;
    }

    static void AddMapModStats(MapMods mods, int effect, Action<uint, int> add)
    {
        bool noPrefixes = mods.Fragments.GetValueOrDefault(Stat.MapPrefixesDoNotApply) > 0;
        bool noSuffixes = mods.Fragments.GetValueOrDefault(Stat.MapSuffixesDoNotApply) > 0;
        int prefixBonus = mods.Fragments.GetValueOrDefault(Stat.MapPrefixModifierEffectPlusPct);
        int suffixBonus = mods.Fragments.GetValueOrDefault(Stat.MapSuffixModifierEffectPlusPct);
        for (int i = 0; i < mods.ExplicitMods.Count; i++)
        {
            int kind = i < mods.ExplicitModKinds.Count ? mods.ExplicitModKinds[i] : 0;
            if (kind == 1 && noPrefixes) continue;
            if (kind == 2 && noSuffixes) continue;
            int modEffect = effect + (kind == 1 ? prefixBonus : kind == 2 ? suffixBonus : 0);
            foreach (var (id, value) in mods.ExplicitMods[i])
            {
                if (value == 0) continue;
                int scaled = modEffect != 0 && !UnscalableMapStats.Contains(id)
                    ? (int)Math.Clamp((long)value * (100L + modEffect) / 100, int.MinValue, int.MaxValue)
                    : value;
                add(id, scaled);
            }
        }
        foreach (var (id, value) in mods.Implicit) if (value != 0) add(id, value);
        foreach (var (id, value) in mods.Fragments) if (value != 0) add(id, value);
        // Older modules construct a flat MapMods. Preserve their stats when there is no breakdown to compose.
        if (mods.ExplicitMods.Count == 0 && mods.Implicit.Count == 0 && mods.Fragments.Count == 0)
            foreach (var (id, value) in mods.Stats) if (value != 0) add(id, value);
    }

    static readonly (uint Source, uint Target)[] FoldedMapDropStats =
    [
        (Stat.MapImplicitItemDropQuantityPlusPct, Stat.MapItemDropQuantityPlusPct),
        (Stat.MapImplicitItemDropRarityPlusPct, Stat.MapItemDropRarityPlusPct),
        (Stat.MapImplicitPackSizePlusPct, Stat.MapPackSizePlusPct),
        (Stat.MapUnscaledItemDropQuantityPlusPct, Stat.MapItemDropQuantityPlusPct),
        (Stat.MapUnscaledItemDropRarityPlusPct, Stat.MapItemDropRarityPlusPct),
        (Stat.MapUnscaledPackSizePlusPct, Stat.MapPackSizePlusPct),
    ];

    static readonly uint[] EffectiveDisplayStats =
    [
        Stat.MapItemDropQuantityPlusPct,
        Stat.MapItemDropRarityPlusPct,
        Stat.MapPackSizePlusPct,
    ];

    static void FoldEffectiveMapStats(Dictionary<uint, int> stats, MapMods mods, IReadOnlyDictionary<uint, int>? atlas = null)
    {
        void Add(uint key, int value) => stats[key] = stats.GetValueOrDefault(key) + value;

        foreach (var (source, target) in FoldedMapDropStats)
            if (stats.Remove(source, out int value) && value != 0) Add(target, value);

        bool qualityToRarity = stats.Remove(Stat.MapItemDropQualityAlsoAppliesToMapItemDropRarity, out int qr) && qr > 0
            || atlas is not null && atlas.GetValueOrDefault(Stat.MapItemDropQualityAlsoAppliesToMapItemDropRarity) > 0;
        if (qualityToRarity && mods.Quality > 0)
            Add(Stat.MapItemDropRarityPlusPct, mods.Quality);

        bool quantAlsoRarity = stats.GetValueOrDefault(Stat.ModifiersToMapItemDropQuantityAlsoApplyToMapItemDropRarity) != 0
            || atlas is not null && atlas.GetValueOrDefault(Stat.ModifiersToMapItemDropQuantityAlsoApplyToMapItemDropRarity) != 0;
        if (quantAlsoRarity && stats.TryGetValue(Stat.MapItemDropQuantityPlusPct, out int alsoQty) && alsoQty != 0)
            Add(Stat.MapItemDropRarityPlusPct, alsoQty);

        // Meticulous Appraiser: the quantity modifiers apply to rarity instead, at 300%.
        bool appraiser = stats.GetValueOrDefault(Stat.MapItemDropQuantityInsteadAppliesToMapItemDropRarityAt3TimesValue) != 0
            || atlas is not null && atlas.GetValueOrDefault(Stat.MapItemDropQuantityInsteadAppliesToMapItemDropRarityAt3TimesValue) != 0;
        if (appraiser && stats.Remove(Stat.MapItemDropQuantityPlusPct, out int quantity) && quantity != 0)
            Add(Stat.MapItemDropRarityPlusPct, 3 * quantity);
    }

    public static Dictionary<uint, int> ComposeMapDisplayStats(MapMods? mods, IReadOnlyDictionary<uint, int> atlas)
    {
        var stats = new Dictionary<uint, int>();
        if (mods is null) return stats;
        void Add(uint key, int value) => stats[key] = stats.GetValueOrDefault(key) + value;
        int effect = global::AtlasStats.ModEffect(atlas, mods.MapRarity == ItemRarity.Unique, mods.ExplicitMods.Count, mods.FragmentCount);
        AddMapModStats(mods, effect, Add);
        // Include Atlas passive IIQ/IIR/PackSize (plus implicit/unscaled contributions) so world + 0x140 always
        // reflects effective area IIQ/IIR/PackSize on White/Normal/Unique maps without leaking raw Atlas-only stats.
        foreach (uint key in EffectiveDisplayStats)
            if (atlas.TryGetValue(key, out int value) && value != 0) Add(key, value);
        foreach (var (source, _) in FoldedMapDropStats)
            if (atlas.TryGetValue(source, out int value) && value != 0) Add(source, value);
        FoldEffectiveMapStats(stats, mods, atlas);
        foreach (uint key in EffectiveDisplayStats)
            if (stats.TryGetValue(key, out int value) && value == 0) stats.Remove(key);
        return stats;
    }

    // Kept with its earlier signature for compiled mods.
    public static Dictionary<uint, int> ComposeMapAreaStats(MapMods? mods, int tier, IReadOnlyDictionary<uint, int> atlas,
        IReadOnlySet<string> families, int preset, bool deepwater = false, byte bossOption = 0, int spawnEnvoy = 0) =>
        ComposeMapAreaStats(mods, tier, atlas, families, preset, deepwater, bossOption, spawnEnvoy, mapDeviceType: 1);

    public static Dictionary<uint, int> ComposeMapAreaStats(MapMods? mods, int tier, IReadOnlyDictionary<uint, int> atlas,
        IReadOnlySet<string> families, int preset, bool deepwater, byte bossOption, int spawnEnvoy,
        int mapDeviceType)
    {
        var stats = new Dictionary<uint, int>();
        void Add(uint name, int value)
        {
            if (name is var key) stats[key] = stats.GetValueOrDefault(key) + value;
        }
        void Set(uint name, int value)
        {
            if (name is var key) stats[key] = value;
        }
        // Every load of a character in a Deepwater league carries the league's flag.
        if (deepwater) Add(Stat.MapDeepwaterLeague, 1);
        if (mods is null) return stats;
        foreach (var (key, value) in atlas) stats[key] = stats.GetValueOrDefault(key) + value;
        // The Expedition placement preview reads the effective explosive radius and placement range off the area
        // stats (client stats 0x38cb / 0x39d1); Extreme Archaeology's +200% / +100% is folded in here so the client
        // and ExpeditionEncounter.MakePlan (which reads these same composed stats through MapModsOf) agree.
        if (stats.GetValueOrDefault(Stat.AtlasKeystoneExtremeArchaeology) > 0)
        {
            Add(Stat.MapExpeditionExplosionRadiusPlusPct, 200);
            Add(Stat.MapExpeditionMaximumPlacementDistancePlusPct, 100);
        }
        if (preset >= 0) Add(Stat.MapActiveAtlasPassiveTreeIndex, preset + 1);
        int effect = global::AtlasStats.ModEffect(atlas, mods.MapRarity == ItemRarity.Unique, mods.ExplicitMods.Count, mods.FragmentCount);
        // Each explicit mod's values scaled by the mod effect and truncated on their own; implicits and fragments unscaled.
        AddMapModStats(mods, effect, Add);
        // The scarab's legacy stat is not a CoreLeagues forced-count input. Publish its count in the input both
        // generators read, before the instance freezes its area stats; room placement and shrine ownership stay shared.
        if (Stat.MapLeaguestoneAdditionalShrines is var shrineKey
            && stats.GetValueOrDefault(shrineKey) > 0 && Stat.MapNumExtraShrines is var countKey)
            stats[countKey] = (int)Math.Min(int.MaxValue,
                (long)stats.GetValueOrDefault(countKey) + stats[shrineKey]);
        // "Your Rare Maps contain …" (no area text): only on a map of that rarity, as the plain count.
        foreach (var (rarity, kind) in new[] { (ItemRarity.Rare, "rare"), (ItemRarity.Magic, "magic"), (ItemRarity.Normal, "normal") })
            if (Stats.Key($"map_contains_x_additional_{kind}_packs_if_{kind}") is uint key && stats.Remove(key, out int value)
                && mods.MapRarity == rarity && value != 0)
                Add(Stat.Of($"map_contains_x_additional_{kind}_packs"), value);
        FoldEffectiveMapStats(stats, mods);
        // The derived counts.
        Set(Stat.MapRarity, (int)mods.MapRarity);
        Set(Stat.MapNumberOfExplicitMods, mods.ExplicitMods.Count);
        Set(Stat.TotalNumberOfMapMods, mods.ExplicitMods.Count + mods.FragmentCount);
        if (mods.Corrupted) Set(Stat.MapIsCorrupted, 1);
        if (mods.FragmentCount > 0) Set(Stat.MapNumFragments, mods.FragmentCount);
        if (mods.ScarabCount > 0)
        {
            Set(Stat.MapTotalScarabTiers, mods.ScarabCount);
            Set(Stat.MapNumScarabs, mods.ScarabCount);
            foreach (var (kind, count) in mods.ScarabKinds) Set(Stat.Of($"map_{kind}_scarab_count"), count);
        }
        // The tier block and the device (supports T1-16 + Valdo T17, plus AtlasUberMonsterLifeScalingPerLevel on T17 Nightmare).
        if (tier is >= 1 and <= 17)
        {
            int clampedTier = Math.Min(tier, 16);
            Set(Stat.MapTier, tier);
            Set(Stat.MapAtlasInformation, 6912 + clampedTier);
            int hiddenLife = stats.GetValueOrDefault(Stat.MapIsUberMap) > 0 && UberMonsterLifeByLevel.TryGetValue(67 + tier, out int uberLife)
                ? uberLife : MapHiddenLife[tier];
            Set(Stat.MapHiddenMonsterLifePlusPctFinal, hiddenLife);
            if (tier > 1) Set(Stat.MapHiddenMonsterDamagePlusPctFinal, tier - 1);
        }
        Set(Stat.MapDeviceType, mapDeviceType);
        // Stat 0x2a03 (10755, map_atlas_primordial_boss_influence) selects Eldritch Altar UI art (0x140c78279):
        // 1 = Tangle (Eater of Worlds, bossOption 2), 2 = Cleansing Fire (Searing Exarch, bossOption 3).
        if (bossOption is 2 or 3 && IsBossOptionEligible(bossOption, tier, mods.MapRarity))
            Set(Stat.MapAtlasPrimordialBossInfluence, bossOption == 2 ? 1 : 2);
        // map_spawn_envoy (wire 15661): 2 = TangleQuest, 3 = CleansingFireQuest terrain feature room.
        if (spawnEnvoy is 2 or 3) Set(Stat.MapSpawnEnvoy, spawnEnvoy);
        // The league blocks of the tree's families and of the families the map names itself (MapMods.AtlasFamilies);
        // a family both hold is carried once.
        foreach (string family in mods.AtlasFamilies.Count == 0 ? families : families.Union(mods.AtlasFamilies, StringComparer.Ordinal))
            if (MapLeagueBlocks.TryGetValue(family, out var block))
                foreach (var (stat, value) in block) Add(stat, value);
        if (atlas.GetValueOrDefault(Stat.AtlasKeystoneCassiasPride) > 0)
        {
            Add(Stat.MapBlightMonstersDamageTakenFromPlayerSourcesPlusPctFinal, -75);
            Add(Stat.MapBlightTowerDamagePlusPctFinalFromAtlasPassive, 300);
        }
        if (Stat.MapIncursionLeague is var incursion && stats.GetValueOrDefault(incursion) > 1) stats[incursion] = 1;
        // The three a map load always carries, 0 when nothing adds to them.
        foreach (uint always in new[] { Stat.MapItemDropQuantityPlusPct, Stat.MapItemDropRarityPlusPct, Stat.MapPackSizePlusPct })
            stats.TryAdd(always, 0);
        return stats;
    }

    /// <summary>poewiki "Map" (Unidentified Maps): a non-unique unidentified map gives +30% item quantity.</summary>
    const int UnidentifiedMapQuantity = 30;

    /// <summary>Marks a non-unique unidentified map key as unidentified and adds its quantity once, when the map opens
    /// (the per-kill reads then see it in <see cref="MapMods.Quantity"/>). Not applied to unique maps.</summary>
    internal static MapDevice.Opening ApplyUnidentifiedMap(MapDevice.Opening opening, IReadOnlyList<MapDevice.Slot> slots)
    {
        if (!slots.Any(s => s.IsMap && !s.Identified && s.Rarity != ItemRarity.Unique)
            || opening.Mods.Get(Stat.MapIsUnidentified) != 0) return opening;
        var mods = opening.Mods.WithFragmentStats(new Dictionary<uint, int>
        {
            [Stat.MapIsUnidentified] = 1,
            [Stat.MapUnscaledItemDropQuantityPlusPct] =
                opening.Mods.Fragments.GetValueOrDefault(Stat.MapUnscaledItemDropQuantityPlusPct) + UnidentifiedMapQuantity,
        });
        return opening with { Mods = mods };
    }
}
