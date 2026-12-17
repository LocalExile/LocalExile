using System.Collections.Concurrent;
using System.Collections.Frozen;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;
using static Program;

/// <summary>
/// Active 3.29 Atlas Passive Tree Keystone and high-impact non-collision scaling mechanics:
/// <list type="bullet">
/// <item><c>Unwavering Vision</c>: blocks augmenting maps with fragments/scarabs at the Map Device.</item>
/// <item><c>Twist of Fate</c>: replaces corrupted rare maps with another random map, rerolled mods + 1-3 extra mods, and random quality.</item>
/// <item><c>The Paths Not Taken</c>: divination cards in the map drop from two different other Atlas areas.</item>
/// <item><c>Thorough Exploration</c>: empowers map bosses with Azmeri dust when fewer than X monsters remain in the area.</item>
/// <item><c>Destructive Play</c> &amp; <c>The Most Toys</c>: helper data/spawning for Maven witnessing extra bosses and bonus witness rolls.</item>
/// <item>Boss map/scarab drops (<c>Shaping the World</c>, <c>Remnants of the Past</c>, <c>Conquered Conquerors</c>,
/// <c>Vivid Memories</c>, <c>Chittering Champions</c>, <c>Significant Troves</c>, <c>Amplified Artefacts</c>, <c>Remarkable Relics</c>).</item>
/// <item>Delve (<c>Sulphite Infusion</c>, <c>Packed with Energy</c>) &amp; Influence (<c>Conqueror Pack Size</c>, Eldritch item chance).</item>
/// </list>
/// </summary>
public static class AtlasKeystoneMechanics
{
    static readonly string[] ElderBossModIds = ["MapElderContainsBoss1", "MapElderContainsBoss2", "MapElderContainsBoss3", "MapElderContainsBoss4_"];
    static readonly string[] ConquerorBossModIds = ["MapConquerorContainsBoss1_", "MapConquerorContainsBoss2", "MapConquerorContainsBoss3_", "MapConquerorContainsBoss4"];
    static readonly string[] SynthesisUniqueNames = ["Altered Distant Memory", "Augmented Distant Memory", "Twisted Distant Memory", "Rewritten Distant Memory", "Cortex"];
    const string ShaperGuardianMapId = "Metadata/Items/Maps/MapKeyShaperGuardian";
    static readonly LootConstant GuardianMinTier = new("map_boss.guardian_min_tier", 14);
    // 3.29 base chances for a tier 14+ map boss with no Atlas passives (poewiki Shaper Guardian Map, Elder Guardian Map,
    // Conqueror map): 3%, 3% and 2%. Remnants of the Past adds its permyriad; Conquered Conquerors scales the 2%.
    static readonly LootConstant ShaperGuardianMapBasePermyriad = new("map_boss.shaper_guardian_map_base_permyriad", 300);
    static readonly LootConstant ElderGuardianMapBasePermyriad = new("map_boss.elder_guardian_map_base_permyriad", 300);
    static readonly LootConstant ConquerorMapBaseChance = new("map_boss.conqueror_map_base_chance", 0.02);

    static IReadOnlyDictionary<ushort, ushort[]> AdjacentNodes = FrozenDictionary<ushort, ushort[]>.Empty;
    static IReadOnlyDictionary<string, HashSet<string>> AreaBossVarieties = FrozenDictionary<string, HashSet<string>>.Empty;
    static IReadOnlyList<(string AreaId, ushort Hash16, string Name, int Tier)> NormalAtlasAreas = [];

    sealed record ScarabBoostCache(object Snapshot, FrozenDictionary<string, double> Boosts);
    static volatile ScarabBoostCache? _scarabBoostCache;

    sealed class PackedWithEnergyState
    {
        public int VeinsMined;
    }
    sealed class PathsNotTakenPair(string first, string second)
    {
        public readonly string First = first;
        public readonly string Second = second;
    }
    static readonly RuleTable<InstanceState, Dictionary<string, PackedWithEnergyState>> PackedEnergyByInstance = new();
    static readonly RuleTable<InstanceState, PathsNotTakenPair> PathsNotTakenByInstance = new();
    static readonly RuleTable<InstanceState, HashSet<uint>> DustedBossesByInstance = new();

    /// <summary>Loads AtlasNode adjacency, normal map areas, and map boss variety lookup tables from client.db.</summary>
    public static void LoadGameData()
    {
        var areasTable = ClientTables.TableOrEmpty("WorldAreas");
        var varieties = ClientTables.TableOrEmpty("MonsterVarieties");
        var bossMap = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var wa in areasTable)
        {
            if (wa.Text("Id") is not { Length: > 0 } areaId) continue;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (int vRow in wa.Ints("Bosses_MonsterVarietiesKeys"))
                if (vRow >= 0 && vRow < varieties.Count && varieties[vRow].Text("Id") is { Length: > 0 } vid)
                    set.Add(vid);
            if (set.Count > 0) bossMap[areaId] = set;
        }
        AreaBossVarieties = bossMap.ToFrozenDictionary(StringComparer.Ordinal);

        var atlasRows = ClientTables.TableOrEmpty("AtlasNode").ToArray();
        var rowToHash = new Dictionary<int, ushort>();
        var normalList = new List<(string AreaId, ushort Hash16, string Name, int Tier)>();
        for (int i = 0; i < atlasRows.Length; i++)
        {
            var r = atlasRows[i];
            if (r.Bool("NotOnAtlas") || r.IntOrNull("Area1") is not int aIdx || aIdx < 0 || aIdx >= areasTable.Count) continue;
            var wa = areasTable[aIdx];
            if (wa.IntOrNull("HASH16") is not int h || h <= 0) continue;
            ushort hash = (ushort)h;
            rowToHash[i] = hash;
            if (r.Bool("IsNormalMap") && !r.Bool("RequiresSpecificItem") && wa.Text("Id") is { Length: > 0 } aid)
                normalList.Add((aid, hash, wa.Text("Name") ?? aid, r.Int("Tier")));
        }

        var adj = new Dictionary<ushort, ushort[]>();
        for (int i = 0; i < atlasRows.Length; i++)
        {
            if (!rowToHash.TryGetValue(i, out ushort srcHash)) continue;
            var linked = new List<ushort>();
            foreach (int conn in atlasRows[i].Ints("Connections"))
                if (rowToHash.TryGetValue(conn, out ushort dstHash) && dstHash != srcHash)
                    linked.Add(dstHash);
            if (linked.Count > 0) adj[srcHash] = [.. linked.Distinct()];
        }
        AdjacentNodes = adj.ToFrozenDictionary();
        NormalAtlasAreas = normalList;
        _scarabBoostCache = null;
    }

    /// <summary>Applies <c>Unwavering Vision</c> and <c>Twist of Fate</c> during Map Device activation.</summary>
    public static void OnMapOpening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area.UsesAtlas: true } opening) return;
        var atlas = Game.AtlasStats(request.Player);
        if (atlas.Count == 0) return;

        // Unwavering Vision: Your Map Device cannot be modified by Fragments or Scarabs (Divine Vessels remain allowed).
        if (atlas.GetValueOrDefault(Stat.MapDeviceCannotAugmentMapsWithFragments) > 0
            && request.Slots.Any(s => s.IsMap)
            && request.Slots.Any(s => !s.IsMap && !PantheonCatalog.IsDivineVessel(s.BaseId)))
        {
            request.Opening = null;
            request.Reason = "Unwavering Vision prevents augmenting maps with fragments or scarabs.";
            return;
        }

        // Twist of Fate: Corrupted Rare Maps are replaced with another random map, rerolled modifiers (+1-3 extra mods), and random quality.
        if (atlas.GetValueOrDefault(Stat.AtlasKeystoneCorruptionRoulette) > 0
            && opening.Mods.Corrupted && opening.Mods.MapRarity == ItemRarity.Rare)
        {
            ApplyTwistOfFate(request, opening, atlas);
        }
    }

    static void ApplyTwistOfFate(MapOpening request, MapDevice.Opening opening, IReadOnlyDictionary<uint, int> atlas)
    {
        if (opening.Area.IsUniqueMapArea || MapDevices?.IsUniqueMapArea(opening.Area.Hash16) == true) return;
        if (MapDevices?.Atlas?.ByHash16(opening.Area.Hash16) is { RequiresSpecificItem: true }) return;
        if (opening.Mods.Get(Stat.IsBlightedMap) > 0 || opening.Mods.Get(Stat.IsUberBlightedMap) > 0) return;

        var mapSlotIndex = -1;
        for (int i = 0; i < request.Slots.Count; i++)
            if (request.Slots[i].IsMap) { mapSlotIndex = i; break; }
        if (mapSlotIndex < 0) return;

        var mapSlot = request.Slots[mapSlotIndex];
        if (string.Equals(mapSlot.BaseId, "Metadata/Items/Maps/MapKeyReliquary", StringComparison.Ordinal)) return;
        var items = ItemsFor(request.Player);
        if (mapSlot.Mods.Any(m => items.Mods.ByHash(m.Hash) is { } def
            && (def.Id == "InfectedMap"
                || def.Id.StartsWith("UberInfectedMap", StringComparison.Ordinal)
                || def.Stats.Any(st => st.Id is Stat.IsBlightedMap or Stat.IsUberBlightedMap))))
            return;
        var baseType = items.ByHash(mapSlot.TypeHash);
        if (baseType is null || string.Equals(baseType.Id, "Metadata/Items/Maps/MapKeyReliquary", StringComparison.Ordinal)) return;

        var rng = AreaRng(request.Player);
        // A Divine Vessel binds its capture to the boss in the checked area; keep that area and soul unchanged.
        bool keepPantheonArea = opening.PantheonSoul is not null;
        var nextArea = keepPantheonArea ? opening.Area : PickTwistOfFateArea(opening.Area, rng);

        var seedItem = mapSlot.SourceItem is { } source
            ? source with
            {
                ItemLevel = (byte)Math.Clamp(Math.Max(source.ItemLevel, Math.Max(68, nextArea.Level)), 1, 100),
                Corrupted = true,
            }
            : ItemCatalog.Create(baseType) with
            {
                ItemLevel = (byte)Math.Clamp(Math.Max(68, nextArea.Level), 1, 100),
                Mods = mapSlot.Mods,
                Corrupted = true,
            };
        var rolls = RollsFor(request.Player);
        if (rolls.Pool(baseType, seedItem).Count == 0) return;

        int extraMods = atlas.GetValueOrDefault(Stat.CorruptionRouletteHasAdditionalMods) > 0 ? rng.Next(1, 4) : 0;
        int targetMods = rng.Next(4, 7) + extraMods;
        int maxPerSide = Math.Max(3, (targetMods + 1) / 2);
        var rolledItem = rolls.Roll(seedItem, ItemRarity.Rare, rng, shape: (targetMods, maxPerSide), respectMetamods: false)
            with { Corrupted = true, Identified = true, Quality = (byte)rng.Next(0, 21) };

        var rewrittenSlots = request.Slots.ToArray();
        rewrittenSlots[mapSlotIndex] = mapSlot with
        {
            Mods = rolledItem.Mods,
            Quality = rolledItem.Quality,
            Rarity = ItemRarity.Rare,
            Corrupted = true,
            SourceItem = rolledItem,
            NameWords = rolledItem.NameWords,
        };
        // Recompute map item contribution via MapDevices.ModsOf if available, preserving fragments, families, content flags,
        // ExplicitModKinds, and any extra explicit mods added before GameEvents.MapOpening (e.g. Cartography Scarab of Risk).
        var origMods = MapDevices?.ModsOf(request.Slots, items.Mods)
            ?? MapRunCatalog.Load("data").Of(request.Slots, items.Mods);
        var newMods = (MapDevices?.ModsOf(rewrittenSlots, items.Mods)
            ?? MapRunCatalog.Load("data").Of(rewrittenSlots, items.Mods))
            .WithContentFlags(opening.Mods.ContentFlags);
        if (opening.Mods.Fragments.Count > 0)
            newMods = newMods.WithFragmentStats(opening.Mods.Fragments);

        int extraStart = origMods.ExplicitMods.Count;
        bool hasExtraExplicit = opening.Mods.ExplicitMods.Count > extraStart;
        bool hasAtlasFamilies = opening.Mods.AtlasFamilies.Count > 0;
        if (hasExtraExplicit || hasAtlasFamilies)
        {
            var explicitMods = newMods.ExplicitMods.ToList();
            var explicitKinds = newMods.ExplicitModKinds.ToList();
            var stats = newMods.Stats.ToDictionary();
            if (hasExtraExplicit)
            {
                for (int i = extraStart; i < opening.Mods.ExplicitMods.Count; i++)
                {
                    var extra = opening.Mods.ExplicitMods[i];
                    explicitMods.Add(extra);
                    explicitKinds.Add(i < opening.Mods.ExplicitModKinds.Count ? opening.Mods.ExplicitModKinds[i] : 0);
                    foreach (var (st, val) in extra)
                        stats[st] = stats.GetValueOrDefault(st) + val;
                }
            }
            var mergedFamilies = !hasAtlasFamilies
                ? newMods.AtlasFamilies
                : newMods.AtlasFamilies.Count == 0
                    ? opening.Mods.AtlasFamilies
                    : newMods.AtlasFamilies.Union(opening.Mods.AtlasFamilies, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            newMods = new MapMods(stats, newMods.Quality)
            {
                ExplicitMods = explicitMods,
                ExplicitModKinds = explicitKinds,
                Implicit = newMods.Implicit,
                Fragments = newMods.Fragments,
                FragmentCount = newMods.FragmentCount,
                ScarabCount = newMods.ScarabCount,
                ScarabKinds = newMods.ScarabKinds,
                MapRarity = newMods.MapRarity,
                Corrupted = newMods.Corrupted,
                AtlasFamilies = mergedFamilies,
                ContentFlags = newMods.ContentFlags,
            };
        }
        PantheonCatalog.Soul? nextSoul = keepPantheonArea
            ? opening.PantheonSoul
            : request.Slots.Any(s => !s.IsMap && PantheonCatalog.IsDivineVessel(s.BaseId))
                ? PantheonCatalog.Default?.SoulForArea(nextArea.Id)
                : null;
        request.Opening = opening with { Area = nextArea, Mods = newMods, PantheonSoul = nextSoul };
    }

    static MapDevice.MapArea PickTwistOfFateArea(MapDevice.MapArea current, Random rng)
    {
        var layouts = MapDevices?.Atlas?.Layouts
            .Where(l => !l.RequiresSpecificItem && l.Hash16 != current.Hash16)
            .ToArray() ?? [];
        var sameTier = layouts.Where(l => l.Tier == current.Tier).ToArray();
        var pool = sameTier.Length > 0 ? sameTier : layouts;
        if (pool.Length > 0)
        {
            var chosen = pool[rng.Next(pool.Length)];
            int tier = current.Tier > 0 ? current.Tier : chosen.Tier;
            return new MapDevice.MapArea(chosen.Hash16, chosen.Id, chosen.Name, tier)
            {
                Level = tier > 0 ? MapDevice.MapLevel(tier) : current.Level,
                UsesAtlas = true,
                IsMapArea = true,
            };
        }
        var fallback = NormalAtlasAreas.Where(a => a.Hash16 != current.Hash16 && (current.Tier <= 0 || a.Tier == current.Tier)).ToArray();
        if (fallback.Length == 0) fallback = [.. NormalAtlasAreas.Where(a => a.Hash16 != current.Hash16)];
        if (fallback.Length == 0) return current;
        var picked = fallback[rng.Next(fallback.Length)];
        int nextTier = current.Tier > 0 ? current.Tier : picked.Tier;
        return new MapDevice.MapArea(picked.Hash16, picked.AreaId, picked.Name, nextTier)
        {
            Level = nextTier > 0 ? MapDevice.MapLevel(nextTier) : current.Level,
            UsesAtlas = true,
            IsMapArea = true,
        };
    }

    /// <summary>
    /// Resolves the Divination Card drop area for <c>KillRewards</c>, applying <c>The Paths Not Taken</c>
    /// (<c>map_divination_cards_in_area_are_from_two_different_areas</c>) when active.
    /// </summary>
    public static string ResolveDivinationCardArea(Player player, MapDevice.Run? map, MapMods? mapMods, Random rng)
    {
        string defaultArea = map?.Area.DivinationCardArea ?? player.Layout.Id;
        if (map?.Area.SecondaryDivinationCardArea is not null) return defaultArea;
        if ((mapMods?.Get(Stat.MapDivinationCardsInAreaAreFromTwoDifferentAreas) ?? 0) <= 0 || NormalAtlasAreas.Count < 2)
            return defaultArea;

        PathsNotTakenPair? pair = null;
        if (player.Instance is { } instance)
        {
            if (!PathsNotTakenByInstance.TryGetValue(instance, out pair))
            {
                pair = PickPathsNotTakenPair(player, defaultArea);
                if (pair is not null) PathsNotTakenByInstance.AddOrUpdate(instance, pair);
            }
        }
        else
        {
            pair = PickPathsNotTakenPair(player, defaultArea);
        }
        if (pair is null) return defaultArea;
        return rng.Next(2) == 0 ? pair.First : pair.Second;
    }

    static PathsNotTakenPair? PickPathsNotTakenPair(Player player, string defaultArea)
    {
        var candidates = NormalAtlasAreas
            .Where(a => !string.Equals(a.AreaId, player.Layout.Id, StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(a.AreaId, defaultArea, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (candidates.Length < 2) candidates = [.. NormalAtlasAreas];
        if (candidates.Length < 2) return null;

        var seeded = new Random(unchecked((int)(player.Seed ^ 0x50415448u)));
        int i = seeded.Next(candidates.Length);
        int j = seeded.Next(candidates.Length - 1);
        if (j >= i) j++;
        return new(candidates[i].AreaId, candidates[j].AreaId);
    }

    static bool IsDestructivePlayBoss(InstanceState? instance, uint objectId) =>
        objectId != 0 && instance?.HasState($"destructivePlay.boss.{objectId}") == true;

    /// <summary>True when <paramref name="monster"/> is the final map boss of the current area (reusing
    /// <see cref="CompletionBosses"/> and checking no other living/dormant final boss remains) or a
    /// <c>Destructive Play</c> summoned boss.</summary>
    public static bool IsMapBoss(Player player, MonsterInfo monster)
    {
        if (monster.Rarity != MonsterRarity.Unique || MapRunOf(player) is null) return false;
        if (IsDestructivePlayBoss(player.Instance, monster.ObjectId))
            return true;
        var finalRows = CompletionBosses(player.Layout.Id);
        if (finalRows.Length == 0)
            return AreaBossVarieties.TryGetValue(player.Layout.Id, out var areaBosses) && areaBosses.Contains(monster.VarietyId);
        if (Monsters.Find(monster.VarietyId) is not { } variety || Array.IndexOf(finalRows, variety.Row) < 0)
            return false;
        if (player.Area is { } area)
        {
            foreach (var remaining in area.Monsters.Values)
            {
                if (!MonsterLiving(remaining)) continue;
                if (monster.ObjectId != 0 && remaining.ObjectId == monster.ObjectId) continue;
                if (IsDestructivePlayBoss(player.Instance, remaining.ObjectId)) continue;
                if (remaining.Variety is { } rv && Array.IndexOf(finalRows, rv.Row) >= 0)
                    return false;
            }
            foreach (var remaining in area.DormantMonsters.Values)
            {
                if (!MonsterLiving(remaining)) continue;
                if (monster.ObjectId != 0 && remaining.ObjectId == monster.ObjectId) continue;
                if (IsDestructivePlayBoss(player.Instance, remaining.ObjectId)) continue;
                if (remaining.Variety is { } rv && Array.IndexOf(finalRows, rv.Row) >= 0)
                    return false;
            }
        }
        return true;
    }

    /// <summary>True when <paramref name="monster"/> is one of the current map's authored bosses or a <c>Destructive Play</c> summoned boss.</summary>
    public static bool IsMapBoss(Player player, SpawnedMonster monster)
    {
        if (monster.Rarity != MonsterRarity.Unique || MapRunOf(player) is null) return false;
        if (monster.Variety is { } variety && AreaBossVarieties.TryGetValue(player.Layout.Id, out var areaBosses) && areaBosses.Contains(variety.Id))
            return true;
        return monster.ObjectId != 0 && player.Instance?.HasState($"destructivePlay.boss.{monster.ObjectId}") == true;
    }

    /// <summary>Marks a <c>Destructive Play</c> summoned boss on the instance so it shares map-boss drop/scaling hooks.</summary>
    public static void MarkDestructivePlayBoss(InstanceState instance, uint objectId)
    {
        if (objectId != 0) instance.SetState($"destructivePlay.boss.{objectId}");
    }

    static bool IsDustedBoss(InstanceState instance, uint bossId)
    {
        if (bossId == 0 || !DustedBossesByInstance.TryGetValue(instance, out var set)) return false;
        lock (set) return set.Contains(bossId);
    }

    static bool MarkDustedBoss(InstanceState instance, uint bossId)
    {
        if (bossId == 0) return false;
        var set = DustedBossesByInstance.GetOrCreateValue(instance);
        lock (set) return set.Add(bossId);
    }

    const string ThoroughExplorationWispSource = "ThoroughExploration";

    static bool AzmeriBossDustThresholdMet(int remaining, int threshold, LeagueRuntime? league)
    {
        bool code = threshold > 0 && remaining < threshold;
        return !Quantities.HasOverrides ? code
            : Quantities.Of("wave13_azmeri_boss_dust_active", code ? 1 : 0,
                AzmeriBossDustInputs, [remaining, threshold], league) != 0;
    }

    /// <summary>Checks <c>Thorough Exploration</c> and empowers map bosses via <see cref="MapWisps"/> when remaining monsters &lt; threshold.</summary>
    public static bool TryEmpowerBossWithAzmeriDust(Player player, SpawnedMonster boss) =>
        TryEmpowerBossWithAzmeriDust(player, boss, CountRemainingMonsters(player));

    static bool TryEmpowerBossWithAzmeriDust(Player player, SpawnedMonster boss, int remaining)
    {
        if (player.Instance is null || boss.Dead || boss.Life <= 0 || boss.Rarity != MonsterRarity.Unique) return false;
        int threshold = MapModsOf(player)?.Get(Stat.MapBossesHaveAzmeriDustIfFewerThanXMonstersRemain) ?? 0;
        if (threshold <= 0) return false;
        if (IsDustedBoss(player.Instance, boss.ObjectId)) return true;

        if (!IsMapBoss(player, boss)) return false;
        if (!AzmeriBossDustThresholdMet(remaining, threshold, LeagueFor(player))) return false;

        if (MapWisps.Kinds.Count != 3 || boss.Effects[Stat.CannotHaveAzmeriDust] > 0) return false;

        // If a scarab already evaluated this boss and rolled zero wisps (AppliedSources contains WildwoodWisps
        // but NumberOfWispTypesOnMonster == 0), empower it via ThoroughExploration before marking it done.
        if (boss.Effects[Stat.NumberOfWispTypesOnMonster] <= 0)
        {
            var rng = new Random(unchecked((int)player.Seed ^ (int)boss.ObjectId ^ 0x54484F52));
            var amounts = MapWisps.Amounts(MapWisps.RollSize * 3, rng);
            if (amounts[0] <= 0 && amounts[1] <= 0 && amounts[2] <= 0)
                amounts[rng.Next(3)] = MapWisps.RollSize;
            boss.Mods = MapWisps.ApplyAmounts(boss.Mods, amounts, ThoroughExplorationWispSource);
            if (boss.Effects[Stat.NumberOfWispTypesOnMonster] <= 0) return false;
        }
        if (!MarkDustedBoss(player.Instance, boss.ObjectId)) return true;
        player.Instance.SetState($"thoroughExploration.dusted.{boss.ObjectId}");
        MapWisps.Show(player, boss.ObjectId, boss);
        return true;
    }

    public static int CountRemainingMonsters(Player player) =>
        player.Area is null ? int.MaxValue : LivingMonstersLocked(player);

    /// <summary>Called from <see cref="SendRemainingMonsters"/> whenever the area's remaining-monster count updates
    /// (zero per-frame AreaTick scan).</summary>
    public static void OnRemainingMonstersUpdated(Player player, int remaining)
    {
        if (player.Area is null || player.Instance is null || MapRunOf(player) is null) return;
        int threshold = MapModsOf(player)?.Get(Stat.MapBossesHaveAzmeriDustIfFewerThanXMonstersRemain) ?? 0;
        if (threshold <= 0 || !AzmeriBossDustThresholdMet(remaining, threshold, LeagueFor(player))) return;

        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && !m.Dead && m.Life > 0 && IsMapBoss(player, m) && !IsDustedBoss(player.Instance, m.ObjectId))
                TryEmpowerBossWithAzmeriDust(player, m, remaining);
    }

    static bool HasPackedWithEnergy(MapMods? mods) => mods is not null
        && (mods.Get(Stat.MapAdditionalMaximumAllElementalResistancesPctPerSulphiteVeinMined) != 0
            || mods.Get(Stat.MapDamagePlusPctPerSulphiteVeinMined) != 0
            || mods.Get(Stat.MapMovementVelocityPlusPctPerSulphiteVeinMined) != 0);

    /// <summary>Records one mined Sulphite vein for <c>Packed with Energy</c> (up to 3 stacks in the current map)
    /// and immediately refreshes the active character's pools and resistance caps without disturbing combat state.</summary>
    public static void RecordSulphiteVeinMined(Player player)
    {
        if (player.Instance is null || MapRunOf(player) is null || !HasPackedWithEnergy(MapModsOf(player))) return;
        var map = PackedEnergyByInstance.GetOrCreateValue(player.Instance);
        string charName = CharacterName(player);
        bool incremented = false;
        lock (map)
        {
            if (!map.TryGetValue(charName, out var state)) map[charName] = state = new();
            if (state.VeinsMined < 3) { state.VeinsMined++; incremented = true; }
        }
        if (incremented)
        {
            ShowPackedWithEnergy(player);
            player.PlayerSkillsCache = null;
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    static readonly string[] PackedEnergyVeinBonusInputs = ["per_vein", "stacks"];
    static readonly string[] SulphiteInfusionBossGrantInputs = ["tier", "white_val", "yellow_val", "red_val"];
    static readonly string[] AzmeriBossDustInputs = ["remaining_monsters", "threshold"];
    static readonly string[] PermillageChanceInputs = ["permillage"];
    static readonly string[] PermyriadChanceInputs = ["permyriad"];
    static readonly string[] ScarabDropWeightInputs = ["base_weight", "more_likely_pct"];

    /// <summary>Sulphite Intoxication (BuffDefinitions 1725) lasts through death. Reuse the
    /// character's instance count on re-entry without granting another stack.</summary>
    public static void ShowPackedWithEnergy(Player player)
    {
        if (player.Instance is null || !PackedEnergyByInstance.TryGetValue(player.Instance, out var map)) return;
        int count;
        lock (map) count = map.GetValueOrDefault(CharacterName(player))?.VeinsMined ?? 0;
        if (count > 0 && BuffRows.Find("atlas_sulphite_mined_buff") is ushort row and > 0)
            player.Area.Buffs.Set(player.Id, new(row, player.Id, Stacks: (ushort)count, KeepInstance: true));
    }

    /// <summary>Applies <c>Packed with Energy</c> per-vein buffs to the player in the map.</summary>
    public static Dictionary<uint, int> ApplyPackedWithEnergyPlayerStats(Player player, Dictionary<uint, int> sources)
    {
        if (player.Instance is null || MapRunOf(player) is not { } run || MapModsOf(player) is not { } mods) return sources;
        if (!PackedEnergyByInstance.TryGetValue(player.Instance, out var map)) return sources;
        int stacks;
        string charName = CharacterName(player);
        lock (map) stacks = map.TryGetValue(charName, out var st) ? st.VeinsMined : 0;
        if (stacks <= 0) return sources;

        int Bonus(uint stat)
        {
            int perVein = mods.Get(stat);
            int code = perVein * stacks;
            return perVein == 0 || !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("packed_energy_vein_bonus", code,
                    PackedEnergyVeinBonusInputs, [perVein, stacks], LeagueFor(player)), int.MinValue, int.MaxValue);
        }
        int maxRes = Bonus(Stat.MapAdditionalMaximumAllElementalResistancesPctPerSulphiteVeinMined);
        int dmg = Bonus(Stat.MapDamagePlusPctPerSulphiteVeinMined);
        int spd = Bonus(Stat.MapMovementVelocityPlusPctPerSulphiteVeinMined);
        if (maxRes != 0)
        {
            sources[Stat.BaseMaximumFireDamageResistancePct] = sources.GetValueOrDefault(Stat.BaseMaximumFireDamageResistancePct) + maxRes;
            sources[Stat.BaseMaximumColdDamageResistancePct] = sources.GetValueOrDefault(Stat.BaseMaximumColdDamageResistancePct) + maxRes;
            sources[Stat.BaseMaximumLightningDamageResistancePct] = sources.GetValueOrDefault(Stat.BaseMaximumLightningDamageResistancePct) + maxRes;
        }
        if (dmg != 0) sources[Stat.DamagePlusPct] = sources.GetValueOrDefault(Stat.DamagePlusPct) + dmg;
        if (spd != 0) sources[Stat.BaseMovementVelocityPlusPct] = sources.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + spd;
        return sources;
    }

    /// <summary>Computes <c>Sulphite Infusion</c> bonus Sulphite granted on defeating a map boss by tier.</summary>
    public static int SulphiteInfusionYield(int mapTier, IReadOnlyDictionary<uint, int> stats)
    {
        int whiteVal = stats.GetValueOrDefault(Stat.MapSulphitePlusOnDefeatingMapBossWhite);
        int yellowVal = stats.GetValueOrDefault(Stat.MapSulphitePlusOnDefeatingMapBossYellow);
        int redVal = stats.GetValueOrDefault(Stat.MapSulphitePlusOnDefeatingMapBossRed);
        int code = mapTier switch
        {
            >= 1 and <= 5 => Math.Max(0, whiteVal),
            >= 6 and <= 10 => Math.Max(0, yellowVal),
            >= 11 => Math.Max(0, redVal),
            _ => 0,
        };
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("sulphite_infusion_boss_grant", code,
                SulphiteInfusionBossGrantInputs, [mapTier, whiteVal, yellowVal, redVal]), 0, int.MaxValue);
    }

    /// <summary>Applies Atlas Scarab weights/multipliers and Map Boss extra drops (<c>GameEvents.Drops</c>).</summary>
    public static void OnDrops(DropRoll drop) => ApplyDrops(drop, Random.Shared);

    static double PermillageChance(int permillage, LeagueRuntime? league)
    {
        double code = permillage / 1000.0;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("wave13_permillage_chance", code, PermillageChanceInputs, [permillage], league));
    }

    static double PermyriadChance(int permyriad, LeagueRuntime? league)
    {
        double code = permyriad / 10_000.0;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("wave13_permyriad_chance", code, PermyriadChanceInputs, [permyriad], league));
    }

    static double ScaleScarabDropWeight(double baseWeight, double moreLikelyPct, LeagueRuntime? league)
    {
        double code = Math.Max(0, baseWeight) * Math.Max(0, 100.0 + moreLikelyPct) / 100.0;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("wave13_scarab_drop_weight", code, ScarabDropWeightInputs, [baseWeight, moreLikelyPct], league));
    }

    public static void ApplyDrops(DropRoll drop, Random rng)
    {
        var player = drop.Player;
        if (MapRunOf(player) is not { } run || MapModsOf(player) is not { } mods) return;
        var drops = DropsFor(player);
        var items = ItemsFor(player);
        var league = LeagueFor(player);
        int level = Math.Clamp(drop.Monster.Level, 1, 100);
        int tier = Math.Clamp(run.Area.Tier, 1, 16);

        // 1. Scarab drop quantity scaling for Unique and Rare monsters.
        if (drop.Monster.Rarity == MonsterRarity.Unique && mods.Get(Stat.MapUniqueMonsterScarabDropsPlusPct) is int uniqScarab and not 0)
            drop.Weights.Scarabs = ScaleScarabDropWeight(drop.Weights.Scarabs, uniqScarab, league);
        else if (drop.Monster.Rarity == MonsterRarity.Rare && mods.Get(Stat.MapRareMonsterScarabDropsPlusPctPerModifier) is int perMod and not 0)
        {
            int modCount = drop.MonsterAffixCount ?? (drop.Monster.ObjectId != 0
                && player.Area?.Monsters.TryGetValue(drop.Monster.ObjectId, out var spawned) == true ? spawned.Mods.AffixCount : 0);
            drop.Weights.Scarabs = ScaleScarabDropWeight(drop.Weights.Scarabs, (double)perMod * modCount, league);
        }

        // 2. Remarkable Relics: scarabs_more_likely_less_common_types.
        if (mods.Get(Stat.ScarabsMoreLikelyLessCommonTypes) is int lessCommon and > 0)
        {
            foreach (var (id, boost) in GetScarabRarityBoosts())
                drop.Weights.Items[id] = ScaleScarabDropWeight(drop.Weights.Item(id), (double)lessCommon * boost, league);
        }

        // 3. Map Boss drops (Chittering Champions, Shaping the World, Remnants of the Past, Conquered Conquerors, Vivid Memories).
        if (!IsMapBoss(player, drop.Monster)) return;

        bool guardianTier = run.Area.Tier >= GuardianMinTier.Value;
        DropContext? lazyCtx = null;
        DropContext BossContext() => lazyCtx ??= DropContext.MonsterKill(drop.Monster.Rarity, true, drop.Monster.VarietyId,
            areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);

        // Chittering Champions: map_boss_chance_to_drop_additional_scarab_permillage.
        if (mods.Get(Stat.MapBossChanceToDropAdditionalScarabPermillage) is int bossScarab and > 0
            && RollFraction(PermillageChance(bossScarab, league), rng) is int scarabRolls && scarabRolls > 0)
        {
            var ctx = BossContext();
            for (int i = 0; i < scarabRolls; i++)
                if (MapScarab(drops, rng, level, mods, drop.Weights, ctx) is { } s)
                    drop.Made.Add(s.Item with { ItemLevel = (byte)level });
        }

        // Shaping the World: map_boss_additional_chance_to_drop_adjacent_map_permyriad.
        if (mods.Get(Stat.MapBossAdditionalChanceToDropAdjacentMapPermyriad) is int adjPermyriad and > 0
            && RollFraction(PermyriadChance(adjPermyriad, league), rng) is int adjCount && adjCount > 0)
        {
            for (int i = 0; i < adjCount; i++)
                if (RollAdjacentMapItem(player.Layout.Hash, tier, level, items, rolls: RollsFor(player), rng) is { } adjMap)
                    drop.Made.Add(adjMap);
        }

        // Shaper / Elder Guardian maps: the base chance plus Remnants of the Past's additional permyriad.
        int shaperPermyriad = (int)ShaperGuardianMapBasePermyriad.Value
            + Math.Max(0, mods.Get(Stat.MapBossChanceToDropAdditionalShaperGuardianMapPermyriad));
        if (guardianTier && shaperPermyriad > 0
            && RollFraction(PermyriadChance(shaperPermyriad, league), rng) is int shaperCount && shaperCount > 0)
        {
            for (int i = 0; i < shaperCount; i++)
                if (RollShaperGuardianMap(level, items, RollsFor(player), rng) is { } shaperMap)
                    drop.Made.Add(shaperMap);
        }
        int elderPermyriad = (int)ElderGuardianMapBasePermyriad.Value
            + Math.Max(0, mods.Get(Stat.MapBossChanceToDropAdditionalElderGuardianMapPermyriad));
        if (guardianTier && elderPermyriad > 0
            && RollFraction(PermyriadChance(elderPermyriad, league), rng) is int elderCount && elderCount > 0)
        {
            for (int i = 0; i < elderCount; i++)
                if (RollImplicitBossMap(ElderBossModIds, tier, level, items, RollsFor(player), rng) is { } elderMap)
                    drop.Made.Add(elderMap);
        }

        // Conqueror maps: the base chance, scaled by Conquered Conquerors' map_boss_atlas_exile_map_drop_chance_+%.
        if (run.Area.Tier >= GuardianMinTier.Value)
        {
            int conqPct = mods.Get(Stat.MapBossAtlasExileMapDropChancePlusPct);
            double conqChance = ConquerorMapBaseChance.Value * Math.Max(0, 100 + conqPct) / 100.0;
            if (RollFraction(conqChance, rng) is int conqCount && conqCount > 0)
                for (int i = 0; i < conqCount; i++)
                    if (RollImplicitBossMap(ConquerorBossModIds, tier, level, items, RollsFor(player), rng) is { } conqMap)
                        drop.Made.Add(conqMap);
        }

        // Vivid Memories: map_boss_synthesis_map_drop_additional_chance_permyriad.
        if (guardianTier && mods.Get(Stat.MapBossSynthesisMapDropAdditionalChancePermyriad) is int synthPermyriad and > 0
            && RollFraction(PermyriadChance(synthPermyriad, league), rng) is int synthCount && synthCount > 0)
        {
            for (int i = 0; i < synthCount; i++)
                if (RollSynthesisUniqueMap(level, UniquesFor(player), rng) is { } synthMap)
                    drop.Made.Add(synthMap);
        }
    }

    static int RollFraction(double expected, Random rng)
    {
        if (expected <= 0) return 0;
        int whole = (int)Math.Floor(expected);
        double rem = expected - whole;
        return whole + (rem > 0 && rng.NextDouble() < rem ? 1 : 0);
    }

    static FrozenDictionary<string, double> GetScarabRarityBoosts()
    {
        var snapshot = DropDataProvider.Default.Current;
        var cached = _scarabBoostCache;
        if (cached is not null && ReferenceEquals(cached.Snapshot, snapshot))
            return cached.Boosts;
        var weights = snapshot.ItemWeights
            .Where(kv => kv.Key.Category == "scarab" && kv.Value is { Enabled: true, Weight: > 0 })
            .ToDictionary(kv => kv.Key.ItemId, kv => kv.Value.Weight, StringComparer.Ordinal);
        FrozenDictionary<string, double> frozen;
        if (weights.Count == 0)
        {
            frozen = FrozenDictionary<string, double>.Empty;
        }
        else
        {
            var ordered = weights.Values.OrderBy(w => w).ToArray();
            double median = ordered[ordered.Length / 2];
            var boosts = new Dictionary<string, double>(weights.Count, StringComparer.Ordinal);
            foreach (var (id, w) in weights)
            {
                if (w > 0 && w < median)
                    boosts[id] = Math.Clamp(median / w, 1.0, 4.0);
            }
            frozen = boosts.ToFrozenDictionary(StringComparer.Ordinal);
        }
        _scarabBoostCache = new(snapshot, frozen);
        return frozen;
    }

    static Item? RollAdjacentMapItem(ushort areaHash, int currentTier, int level, ItemCatalog items, ItemRolls rolls, Random rng)
    {
        int targetTier = currentTier > 0 ? Math.Clamp(currentTier + 1, 1, 16) : 1;
        if (currentTier <= 0 && AdjacentNodes.TryGetValue(areaHash, out var adj) && adj.Length > 0 && MapDevices?.Atlas is { } atlas)
        {
            var pickedHash = adj[rng.Next(adj.Length)];
            if (atlas.ByHash16(pickedHash) is { Tier: > 0 } layout)
                targetTier = Math.Clamp(layout.Tier, 1, 16);
        }
        uint? keyHash = MapDevices?.Atlas?.KeyOfTier(targetTier);
        var type = keyHash is uint h ? items.ByHash(h) : items.Find($"Metadata/Items/Maps/MapKeyTier{targetTier}");
        if (type is not { Supported: true }) return null;
        var item = ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
        return rolls.Roll(item, rng.NextDouble() < 0.2 ? ItemRarity.Magic : ItemRarity.Normal, rng);
    }

    static Item? RollShaperGuardianMap(int level, ItemCatalog items, ItemRolls rolls, Random rng)
    {
        if (items.Find(ShaperGuardianMapId) is not { Supported: true } type) return null;
        var item = ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(Math.Max(83, level), 1, 100) };
        return rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
    }

    static Item? RollImplicitBossMap(string[] modIds, int currentTier, int level, ItemCatalog items, ItemRolls rolls, Random rng)
    {
        int targetTier = Math.Clamp(Math.Max(14, currentTier), 14, 16);
        var type = items.Find($"Metadata/Items/Maps/MapKeyTier{targetTier}")
            ?? (MapDevices?.Atlas?.KeyOfTier(targetTier) is uint h ? items.ByHash(h) : null);
        if (type is not { Supported: true }) return null;
        string modId = modIds[rng.Next(modIds.Length)];
        if (items.Mods.ById(modId) is not { } mod) return null;
        var item = ItemCatalog.Create(type) with
        {
            ItemLevel = (byte)Math.Clamp(Math.Max(81, level), 1, 100),
            Mods = [mod.Roll(ModSection.Implicit, rng)],
        };
        return rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
    }

    static Item? RollSynthesisUniqueMap(int level, UniqueCatalog uniques, Random rng)
    {
        string name = SynthesisUniqueNames[rng.Next(SynthesisUniqueNames.Length)];
        return (uniques.NamedMap(name) ?? uniques.Create(name, rng)) is { } u
            ? u with { ItemLevel = (byte)Math.Clamp(Math.Max(80, level), 1, 100), Identified = false }
            : null;
    }
}
