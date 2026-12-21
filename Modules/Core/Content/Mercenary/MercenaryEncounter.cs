using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Mercenary;

public sealed partial class MercenaryModule
{
    static readonly string[] OwnerQuestFlags = [MercenaryWire.OwnerQuestFlag];
    static readonly string[] MercenaryWagerRefundInputs = ["wager", "bonus_pct"];
    const string FirstMercenarySeenFlag = "FirstMercenarySeen",
        FirstMercenaryMetFlag = "FirstMercenaryMet",
        MercenaryCombatStartedFlag = "MercenaryCombatStarted";

    // ---- Quest flag (IsMapOwner / 0xbd0b7d78) ---------------------------------------------------------------------------------

    IReadOnlyList<string> EncounterQuestFlags(Player player)
    {
        if (Peek(player) is not { Stage: not Stage.None } run) return [];
        return IsEncounterOwner(player, run) ? OwnerQuestFlags : [];
    }

    static bool IsEncounterOwner(Player player, Run run)
    {
        if (string.IsNullOrEmpty(run.OwnerName)) return true;
        return string.Equals(CharacterName(player), run.OwnerName, StringComparison.OrdinalIgnoreCase);
    }

    // ---- The Roll & Campaign / Map Spawning -----------------------------------------------------------------------------------

    /// <summary>The percent chance a map area holds a mercenary. CoreLeagues row 28 is not rolled by <see cref="LeagueChances.Count"/>,
    /// so the area's own WorldAreaLeagueChances column is read (as Delve's sulphite does) and the map's stats are added.</summary>
    public static long ChanceOf(string areaId, bool hardMode, IReadOnlyDictionary<uint, int> stats)
    {
        int S(uint stat) => stats.GetValueOrDefault(stat);
        if ((S(Stat.MapDisableLeagues) & (1 << LeagueChances.Mercenaries)) != 0 || S(Stat.AtlasKeystoneNoExtraContent) != 0
            || S(Stat.MapDisableMercenary) > 0) return 0;
        if (S(Stat.MapMercenaryLeague) > 0) return 100;
        if (S(Stat.MapDisableMercenaryFromChance) > 0) return 0;
        int baseChance = S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 ? 0
            : LeagueChances.Current.ChanceOf(areaId, LeagueChances.Mercenaries, alternate: hardMode).Chance;
        long chance = baseChance * Math.Max(0L, 100L + S(Stat.MapLeagueBaseChancePlusPctFinal)) / 100
            + AdditionalLeagueChance(areaId, LeagueChances.Mercenaries, stats, S(Stat.MapMercenaryAdditionalChancePct));
        return Math.Max(0L, chance) * Math.Max(0L, 100L + S(Stat.MapMercenaryChancePlusPct)) / 100;
    }

    /// <summary>The chance, in hundredths of a percent, that a Mercenary is Infamous. The wiki: "the base chance is
    /// approximately 20%, though this chance varies with each class"; since 3.29.1 Infamous ones are "50% more common in tier
    /// 1 Maps, scaling up to approximately twice as common in tier 16 Maps". map_mercenary_infamous_chance_+% raises it.
    /// [ESTIMATE] 20% for every class (the per-class rates are not published) and a linear scale between tiers 1 and 16.</summary>
    public static int InfamousChanceBasisPoints(int mapTier, int increasedPct)
    {
        double tierScale = mapTier <= 0 ? 1 : 1.5 + 0.5 * (Math.Clamp(mapTier, 1, 16) - 1) / 15.0;
        return (int)Math.Round(2000 * tierScale * Math.Max(0, 100 + increasedPct) / 100.0);
    }

    /// <summary>An instance's encounter as decided: whether it is placed, its class and build, its level, whether it is a
    /// campaign zone's guaranteed one, and the Warrant it answers.</summary>
    sealed record Plan(bool Placed, int ClassRow, int BuildRow, byte Level, bool Guaranteed, WarrantBlueprint? Warrant);

    /// <summary>The encounters <see cref="PlanTerrain"/> decided, by character and area, until <see cref="Place"/> takes them.</summary>
    static readonly ConcurrentDictionary<(string Character, ushort Area), Plan> Plans = new();

    static (string, ushort) PlanKey(string character, ushort area) => (character.ToLowerInvariant(), area);

    /// <summary>Decides whether an instance holds a mercenary encounter, honoring retail 3.29 Act 3+ campaign rules, Warrant
    /// calls, map chances, and <see cref="GameEvents.EncounterSpawn"/> overrides (for Phase 2 mods), and picks its class.</summary>
    static Plan Decide(Player player, string areaId, ushort areaHash, byte areaLevel, int seed, IReadOnlyDictionary<uint, int> stats,
        bool hardMode, WarrantBlueprint? warrant, int mapTier)
    {
        bool isMap = MapDevices.IsMapArea(areaHash);
        bool allowed, guaranteed = false, force = warrant is not null;
        long chance;
        if (isMap)
        {
            allowed = true;
            chance = force ? 100 : ChanceOf(areaId, hardMode, stats);
        }
        else
        {
            // Campaign: the area's own WorldAreaLeagueChances column (Act 3 16%, later acts less, 100 in five zones, 0 in
            // Acts 1-2, labyrinth rooms, side areas and Ruthless), while playerLevel <= areaLevel + 10. The five guaranteed
            // zones ignore the level gate.
            var meta = MercenaryTables.AreaOf(areaId);
            allowed = meta is { IsTown: false, IsHideout: false };
            chance = allowed ? ChanceOf(areaId, hardMode, stats) : 0;
            guaranteed = chance >= 100;
            if (!guaranteed && player.Pools.Level > areaLevel + 10) { allowed = false; chance = 0; }
            force |= guaranteed;
        }

        // Allow Phase 2 mods (e.g. 3.26 Mercenaries mod) to enable encounters from Mud Flats onward and scale level
        var spawnRequest = new EncounterSpawnRequest(player, "mercenary", areaLevel, chance, allowed)
        {
            Force = force,
            AreaId = areaId,
            AreaHash = areaHash,
        };
        GameEvents.ResolveEncounterSpawn(spawnRequest);

        var none = new Plan(false, -1, -1, spawnRequest.Level, guaranteed, null);
        bool placed = !spawnRequest.Vetoed && spawnRequest.Allowed && (spawnRequest.Force || spawnRequest.Chance >= 100
            || spawnRequest.Chance > 0 && new Random(seed ^ RollTag).Next(100) < spawnRequest.Chance);
        if (!placed) return none;

        if (warrant is not null && MercenaryTables.ClassOf(warrant.ClassRow) is { } wKind && MercenaryTables.BuildOf(warrant.BuildRow) is { } wBuild)
            return new Plan(true, wKind.Row, wBuild.Row, warrant.Level, guaranteed, warrant);
        var rng = new Random(seed ^ PlanTag);
        bool infamous = stats.GetValueOrDefault(Stat.MapMercenariesAreInfamous) > 0
            || rng.Next(10000) < InfamousChanceBasisPoints(isMap ? mapTier : 0, stats.GetValueOrDefault(Stat.MapMercenaryInfamousChancePlusPct));
        var excluded = spawnRequest.ExcludedAttributeMasks;
        return (MercenaryTables.Pick(rng, infamous, stats, excluded) ?? MercenaryTables.Pick(rng, false, stats, excluded)) is { } pick
            ? new Plan(true, pick.Kind.Row, pick.Build.Row, spawnRequest.Level, guaranteed, null) : none;
    }

    /// <summary>InstanceEvents.TerrainPluginStates: the encounter of a new instance, decided before its level is generated.
    /// One that is placed is declared with MercenaryPlugin's state, its class's MercenaryClasses row (one byte): the client
    /// then generates the class's camp room (MercenaryClasses.TerrainFeature: Witch1.arm's market stalls, candles, fire and
    /// markers …), and so does the Gateway (LevelGenerator.LeaguePluginFeature). Undecided (null) without the plugin row or
    /// a player of that name in game: <see cref="Place"/> then decides on its own and the Mercenary stands without a room.</summary>
    IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        var key = PlanKey(request.Character, request.Area);
        Plans.TryRemove(key, out _);
        if (MercenaryTables.PluginId is not { } plugin || MercenaryTables.AreaIdOf(request.Area) is not { Length: > 0 } areaId
            || MercenaryTables.IsTownOrHideout(areaId) || !AllowsRandomLeagueEncounters(request.Area, areaId, request.Map)) return null;
        var player = InGame.Keys.FirstOrDefault(p => !p.Closed
            && string.Equals(CharacterName(p), request.Character, StringComparison.OrdinalIgnoreCase));
        if (player is null) return null;
        byte level = request.Map is { Area.Level: > 0 } map ? (byte)Math.Clamp(map.Area.Level, 1, 100)
            : (byte)Math.Clamp(MercenaryTables.AreaOf(areaId)?.AreaLevel ?? 1, 1, 100);
        var warrant = MapWarrant(request.Map);
        var plan = Decide(player, areaId, request.Area, level, unchecked((int)request.Seed), request.AreaStats ?? new Dictionary<uint, int>(),
            request.HardMode, warrant, request.Map?.Area.Tier ?? 0);
        Plans[key] = plan;
        return plan.Placed && plan.ClassRow is >= 0 and <= byte.MaxValue ? [(plugin, [(byte)plan.ClassRow])] : null;
    }

    /// <summary>Where the class's camp room the level holds stands the Mercenary (its MercenarySpawnMarker line), or null
    /// without one.</summary>
    static (int X, int Y)? CampSpot(Player player) =>
        player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == MercenaryTables.SpawnMarker) is { } marker ? (marker.X, marker.Y) : null;

    /// <summary>Places a new combat instance's (map or campaign) mercenary encounter: the one <see cref="PlanTerrain"/>
    /// decided, in its camp room, or one decided now (<see cref="Decide"/>) at an encounter spot.</summary>
    async Task Place(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (layout.Walkable is null || IsTownOrHideout(player) || !AllowsRandomLeagueEncounters(player)) return;

        var run = State(player);
        lock (run)
        {
            if (run.Rolled) return;
            run.Rolled = true;
            run.Level = area.Level;
            run.Seed = area.Seed;
            run.OwnerName = CharacterName(player);
        }

        bool isMap = MapDevices.IsMapArea(layout.Hash);
        // Check if this map was opened with a Mercenary Warrant rematch blueprint
        var warrant = isMap ? MapWarrant(MapRunOf(player)) : null;
        var plan = Plans.TryRemove(PlanKey(CharacterName(player), layout.Hash), out var planned) ? planned
            : Decide(player, layout.Id, layout.Hash, area.Level, area.Seed, MercenaryEquipment.MapStatsOf(player), LeagueFor(player).HardMode, warrant,
                isMap ? MapRunOf(player)?.Area.Tier ?? 0 : 0);
        if (!isMap) lock (run) run.Guaranteed = plan.Guaranteed;

        if (plan.Placed && MercenaryTables.ClassOf(plan.ClassRow) is { } kind && MercenaryTables.BuildOf(plan.BuildRow) is { } build)
        {
            if (plan.Warrant is { } called)
                lock (run)
                {
                    run.IsWarrantCall = true;
                    run.FirstNameHash32 = called.FirstNameHash32;
                    run.SecondNameHash32 = called.SecondNameHash32;
                    run.FlavourHash16 = called.FlavourHash16;
                    run.Skills = called.Skills;
                }
            if ((CampSpot(player) ?? AreaPopulation.EncounterSpot(area, area.Taken, new Random(area.Seed ^ PlanTag))) is { } at)
                await Spawn(player, run, kind, build, at, plan.Level, area.Seed);
        }
        Save(player, run);
    }

    // ---- The Encounter Mercenary ----------------------------------------------------------------------------------------------

    static IReadOnlyList<VisibleItem> GearOf(MercenaryTables.Class kind, MercenaryTables.Build build, byte level, int seed, Run? run = null)
    {
        var looks = MercenaryGear.Of(kind, build, level, new Random(unchecked(seed * 397 ^ build.Row)));
        return run is { Equipment.Count: > 0 } ? MercenaryEquipment.Looks(run.Equipment, looks) : looks;
    }

    static StateMachineData? States(MonsterCatalog.Variety variety, IReadOnlyList<int> values) =>
        variety.StateMachine is { } machine && machine.SharedStates.Count == values.Count
            ? machine with { SharedStates = values, Overridden = Enumerable.Range(0, values.Count).ToHashSet() } : null;

    static void UnregisterNpcForMembers(Player player, uint id)
    {
        lock (player.Npcs) player.Npcs.Remove(id);
        foreach (var other in Members(player))
            lock (other.Npcs) other.Npcs.Remove(id);
    }

    static IEnumerable<Player> Members(Player player) => player.Instance.PlayersExcept(player.Id)
        .Prepend(player).Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, player.Instance)).Distinct();

    static async Task Everyone(Player player, Func<Player, Task> send)
    {
        if (player.Area.Owned && player.Connection.WorldOutput.Started) { await send(player); return; }
        foreach (var member in Members(player)) await send(member);
    }

    static async Task Privately(Player player, Func<Task> send)
    {
        var previous = ViewOf.Value;
        ViewOf.Value = player;
        try { await send(); }
        finally { ViewOf.Value = previous; }
    }

    static bool Alive(Player player) => !player.Closed && !player.LeavingArea && player.PlayerLife > 0;

    async Task<bool> Spawn(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build, (int X, int Y) at,
        byte level, int seed)
    {
        if (Monsters.Find(kind.Path) is not { Supported: true } variety || States(variety, MercenaryWire.MetStates) is not { } met)
            return false;

        var rng = new Random(unchecked(seed * 397 ^ build.Row));
        var stats = MercenaryEquipment.MapStatsOf(player);

        if (run.FirstNameHash32 == 0 || run.SecondNameHash32 == 0 || run.FlavourHash16 == 0 || run.Skills.Count == 0)
        {
            var identity = MercenaryTables.RollIdentity(build, level, rng,
                stats.GetValueOrDefault(Stat.MapMercenaryAdditionalSupportChancePct));
            run.FirstNameHash32 = identity.FirstNameHash32;
            run.SecondNameHash32 = identity.SecondNameHash32;
            run.FlavourHash16 = identity.FlavourHash16;
            run.Skills = identity.Skills;
        }

        if (run.Equipment.Count == 0)
        {
            run.Equipment = MercenaryEquipment.WithInfamousModifier(MercenaryEquipment.Roll(kind, build, level, rng,
                stats.GetValueOrDefault(Stat.MapMercenaryAllUniqueItems) > 0, UniquesFor(player),
                stats.GetValueOrDefault(Stat.MapMercenaryUniqueItemChancePlusPct)), build, level, rng);
        }

        if (run.GearItems.Count == 0)
            run.GearItems = MercenaryEquipment.ToInventoryItems(run.Equipment, startingId: 1);

        // As in 3.29, every Mercenary carries a Rucksack except the guaranteed campaign ones, which carry none.
        if (run.RucksackItems.Count == 0 && !run.Guaranteed && stats.GetValueOrDefault(Stat.MapMercenaryRucksackIsEmpty) <= 0)
            run.RucksackItems = RollRucksack(level, rng, build.Infamous, MapDevices.IsMapArea(player.Layout.Hash), run.Skills,
                full: stats.GetValueOrDefault(Stat.MapMercenaryRucksackIsFull) > 0);

        run.WagerCost = MercenaryTables.WagerGoldCost(level, build.Infamous, stats.GetValueOrDefault(Stat.MapMercenaryWagerGoldAmountPlusPct));

        var gear = GearOf(kind, build, level, seed, run);
        string displayName = MercenaryTables.FormatName(run.FirstNameHash32, run.SecondNameHash32) ?? build.Name;
        // MinimapIcon's u16 is the MinimapIcons row + 1: row 668 itself drew row 667's ship's wheel (live 2026-11-27).
        int iconRow = MercenaryTables.EncounterIconRow;
        // The wild body already carries its duel stats and rolled actor skills from creation; the duel starts in place on
        // the same entity (no destroy/recreate). DuelEffects includes the encounter's shrine slot 0 exactly once.
        var duelMods = MercenaryEquipment.EncounterShrine(player, stats, 0,
            MercenaryEquipment.DuelEffects(build, level, AreaLevelOf(player), run.Equipment, area: stats));
        var kit = MercenaryActorSkills.RemapKit(
            KitOf(player, variety, build, level, seed, run.Equipment, run.Skills, stats) ?? [], run.Skills, encounter: true);
        var actorSkills = MercenaryActorSkills.Build(player, variety, level, run.Skills, encounter: true, kit, duelMods.Effects);
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, at.X, at.Y, animationSeedFromId: true,
            friendly: true, instanceOwned: true, extraMods: duelMods, extraStats: [(Stat.IsEncounterMercenary, 1)],
            scripted: true, ownedLooks: gear, ownedSkills: WithPortalOut(player, variety, level, actorSkills), shape: m => m with
            {
                Name = displayName, Team = MercenaryWire.MercenaryTeam, StateMachine = met, MercenaryBuild = build.Hash16,
                HasDialogue = true, NpcFlags = 1, InteractionFlags = 1,
                MinimapIcon = iconRow >= 0 ? (ushort)(iconRow + 1) : (ushort)0,
            });
        if (id == 0) return false;
        if (player.Area.Monsters.TryGetValue(id, out var body))
        {
            body.States = met;
            BindRallyingWeapon(player, body, kit, run.Equipment, level);
            if (kit.Count > 0)
            {
                body.SetKit(kit, ownedEffects: [.. kit.Select(k => k.Effect)]);
                ClearMonsterKitState(body);
            }
            at = body.Walk.Position(AreaTime(player));
        }
        lock (run)
        {
            run.Stage = Stage.Met; run.Class = kind.Row; run.Build = build.Row; run.X = at.X; run.Y = at.Y;
            run.Level = level; run.Seed = seed; run.Body = id; run.Hired = 0; run.Clock = 0; run.Steps = 0;
        }
        Register(player, run);
        Save(player, run);

        // Flush transient IsMapOwner quest flag to owner & send 0xa1 sub 0 (visuals); inventories + sub 1 follow at first talk
        if (IsEncounterOwner(player, run))
            await SendPlayerQuestFlags(player, "0x02bc player quest flags (Mercenary encounter owner)");
        await SendEncounterVisuals(player, run, kind, build, gear);

        context.Log($"{player.Layout.Id}: mercenary {build.Name} ({kind.House}, {kind.Path.Split('/')[^1]}) at ({at.X}, {at.Y}), level {level}, id {id}, wager {run.WagerCost}g");
        await GameEvents.RunMercenaryEncounterSpawned(player, BuildEncounterInfo(player, run, kind, build));
        return true;
    }

    static MercenaryEncounterInfo BuildEncounterInfo(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build)
    {
        Stage stage;
        byte level;
        uint wager;
        bool warrant;
        string? owner;
        uint firstName, secondName;
        lock (run)
        {
            stage = run.Stage;
            level = run.Level;
            wager = run.WagerCost;
            warrant = run.IsWarrantCall;
            owner = run.OwnerName;
            firstName = run.FirstNameHash32;
            secondName = run.SecondNameHash32;
        }
        string displayName = MercenaryTables.FormatName(firstName, secondName) ?? build.Name;
        return new MercenaryEncounterInfo(
            player.Layout.Id,
            kind.Row,
            build.Row,
            kind.Attribute,
            MercenaryGear.Attributes(kind),
            build.Name,
            displayName,
            level,
            wager,
            warrant,
            build.Infamous,
            (MercenaryEncounterStage)(int)stage,
            owner);
    }

    MercenaryEncounterInfo? InspectEncounter(Player player)
    {
        if (Peek(player) is not { } run) return null;
        int classRow, buildRow;
        Stage stage;
        lock (run)
        {
            stage = run.Stage;
            classRow = run.Class;
            buildRow = run.Build;
        }
        if (stage == Stage.None) return null;
        if (MercenaryTables.ClassOf(classRow) is not { } kind || MercenaryTables.BuildOf(buildRow) is not { } build)
            return null;
        return BuildEncounterInfo(player, run, kind, build);
    }

    // [ESTIMATE] Retail's Rucksack table is server-side. The wiki (Mercenary, 2026-11) gives its shape: four slots that roll
    // independently, each a currency stack or a Trarthan gem; Infamous Mercenaries roll rarer currency, bigger stacks and
    // Trarthan gems a little more often; since 3.29 map Rucksacks roll no Transmutation or Augmentation. The weights, stack
    // sizes and chances here are this server's. Common entries are left out for Infamous ones; Exalted needs level 68.
    static readonly (string Id, int Weight, int Min, int Max, bool Common)[] RucksackCurrency =
    [
        // No Scroll of Wisdom (CurrencyIdentification): left out of the pool by choice.
        ("UpgradeToMagic", 100, 2, 8, true), ("AddModToMagic", 80, 2, 6, true), ("Portal", 60, 2, 5, true), ("ArmourQuality", 60, 2, 6, true), ("WeaponQuality", 50, 2, 5, true),
        ("RerollMagic", 70, 2, 6, true), ("RerollSocketColours", 50, 3, 8, true), ("RerollSocketNumbers", 40, 2, 6, false),
        ("UpgradeRandomly", 30, 1, 4, false), ("UpgradeToRare", 30, 1, 3, false), ("RerollSocketLinks", 25, 1, 4, false),
        ("ConvertToNormal", 20, 1, 3, false), ("PassiveRefund", 15, 1, 2, false), ("RerollImplicit", 12, 1, 3, false),
        ("MapQuality", 15, 1, 3, false), ("FlaskQuality", 15, 1, 3, false), ("Corrupt", 10, 1, 2, false),
        ("GemQuality", 6, 1, 1, false), ("UpgradeMagicToRare", 8, 1, 2, false), ("RerollRare", 15, 1, 3, false),
        ("AddModToRare", 2, 1, 1, false),
    ];

    static readonly HashSet<string> CommonRucksackIds = new(
        ["UpgradeToMagic", "AddModToMagic", "Portal", "ArmourQuality", "WeaponQuality", "RerollMagic", "RerollSocketColours"], StringComparer.Ordinal);

    /// <summary>The Rucksack currency entries for a level: the <c>mercenary_rucksack</c> reward pool (entry_id = the
    /// <c>Currency&lt;Id&gt;</c> suffix; min_level, min_stack and max_stack are its columns), or the code table when the pool is missing.</summary>
    static (string Id, int Weight, int Min, int Max, bool Common)[] RucksackPool(byte level)
    {
        if (LootConstants.RewardPool("mercenary_rucksack") is not { } rows)
            return [.. RucksackCurrency.Where(c => c.Id != "AddModToRare" || level >= 68)];
        var pool = new List<(string Id, int Weight, int Min, int Max, bool Common)>(rows.Count);
        foreach (var r in rows)
            if (r.Enabled && r.Weight > 0 && r.MinLevel <= level)
                pool.Add((r.EntryId, Math.Max(1, (int)Math.Round(r.Weight)), r.MinStack, Math.Max(r.MinStack, r.MaxStack), CommonRucksackIds.Contains(r.EntryId)));
        return [.. pool];
    }

    /// <summary>Fills the 2x2 Rucksack: each of its four cells rolls on its own (all four with <paramref name="full"/>), at
    /// least one is filled, and a cell holds a currency stack or, for a Mercenary using a Trarthan skill, that gem.</summary>
    static List<InventoryItem> RollRucksack(byte level, Random rng, bool infamous, bool map, IReadOnlyList<MercenaryTables.RolledSkill> skills,
        bool full)
    {
        var currency = RucksackPool(level).Where(c => !(infamous && c.Common) && !(map && c.Id is "UpgradeToMagic" or "AddModToMagic")).ToArray();
        var trarthan = skills.Select(s => MercenaryTables.SkillOf(s.SkillRow)?.Name)
            .Select(n => n == "Dark Bargain" ? "Dark Bargain of Trarthus" : n)
            .FirstOrDefault(n => n?.EndsWith(" of Trarthus", StringComparison.Ordinal) == true)
            is { } name
            ? Program.Items.All.Where(t => t.Supported).SelectMany(t => Program.Items.Gem(t)?.Variants.Where(v => v.Name == name)
                .Select(v => (Type: t, Variant: v)) ?? []).FirstOrDefault()
            : default;
        bool[] filled = [.. Enumerable.Range(0, 4).Select(_ => full || rng.Next(100) < LootConstants.Get("mercenary.rucksack.cell_fill_chance_pct", 50))];
        if (!filled.Contains(true)) filled[rng.Next(4)] = true;

        var result = new List<InventoryItem>();
        bool gemTaken = false;
        for (int cell = 0; cell < 4; cell++)
        {
            if (!filled[cell]) continue;
            Item? item = null;
            if (!gemTaken && trarthan.Type is not null && rng.Next(100) < LootConstants.Get(infamous ? "mercenary.rucksack.gem_chance_pct_infamous" : "mercenary.rucksack.gem_chance_pct", infamous ? 8 : 5))
            {
                item = ItemCatalog.Create(trarthan.Type) with { GemVariant = trarthan.Variant.Index };
                gemTaken = true;
            }
            else if (currency.Length > 0)
            {
                int roll = rng.Next(currency.Sum(c => c.Weight));
                var pick = currency.First(c => (roll -= c.Weight) < 0);
                if (Program.Items.Find("Metadata/Items/Currency/Currency" + pick.Id) is not { Supported: true } bt) continue;
                int max = infamous ? (pick.Max * 3 + 1) / 2 : pick.Max;
                ushort stack = (ushort)Math.Clamp(rng.Next(pick.Min, max + 1), 1, Math.Max(1, (int)bt.MaxStack));
                item = ItemCatalog.Create(bt) with { StackSize = stack, Identified = true };
            }
            // Packed from the top-left: the client lets Take Item pick the Rucksack only when its cell (0,0) holds an item
            // (0x140319310 sets the grid's +0x682 from that cell; 0x140319250 fires the pick only with it set).
            int at = result.Count;
            if (item is not null) result.Add(new InventoryItem((uint)(100 + at), (byte)(at % 2), (byte)(at / 2), item));
        }
        return result;
    }

    /// <summary>Sends ruleset <c>0xa1</c> sub 0 (visuals) to <paramref name="player"/> at entry.
    /// Retail sends only sub 0 at entry; the gear/rucksack inventories and sub 1 follow at first talk
    /// (see <see cref="SendEncounterDetails"/>).</summary>
    async Task SendEncounterVisuals(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build,
        IReadOnlyList<VisibleItem> gear)
    {
        if (MercenaryTables.EncounterRulesRow is not { } encounter) return;
        lock (sentEncounterData)
        {
            if (sentEncounterData.TryGetValue(player, out _)) return;
            sentEncounterData.Add(player, new object());
        }
        await EnsureAreaRulesSent(player);

        bool firstForPlayer;
        lock (toldEncounter)
        {
            firstForPlayer = !toldEncounter.TryGetValue(player, out _);
            if (firstForPlayer) toldEncounter.Add(player, new object());
        }
        if (firstForPlayer)
            await Send(player, InstanceProtocol.AddRuleset(encounter), $"0x001f ruleset MercenaryEncounterRules (row {encounter})");

        // Sub 0: visual overrides (7 bytes per entry)
        var visuals = MercenaryGear.Visuals(gear).Select(v => new InstanceMercenaries.MercenaryVisualOverride(v)).ToArray();
        await Send(player, InstanceMercenaries.EncounterVisuals(MercenaryGear.Attributes(kind), visuals),
            $"0x02c9 ruleset 0xa1 sub 0 ({visuals.Length} visuals)");
    }

    /// <summary>Sends the manager-1 encounter gear &amp; rucksack inventories and ruleset <c>0xa1</c> sub 1
    /// (details) when the player first talks to the encounter mercenary, immediately before the talk panel
    /// opens. Retail sends these only at talk, not at entry (two official captures of a summit mercenary);
    /// sub 2 is sent when opt-in changes, and here only for a player already opted in; sub 3 is not sent (its wager is inside sub 1).</summary>
    async Task SendEncounterDetails(Player player, Run run, MercenaryTables.Build build)
    {
        lock (sentEncounterDetails)
        {
            if (sentEncounterDetails.TryGetValue(player, out _)) return;
            sentEncounterDetails.Add(player, new object());
        }

        // 1. Register manager-1 encounter gear inventory (0x640) and optional rucksack (0x641) BEFORE sub 1 references them
        await Send(player, InstanceInventories.AddInventory(
            MercenaryWire.EncounterGearInventoryId,
            InstanceMercenaries.EncounterGearSlot,
            InstanceMercenaries.EncounterInventoryManager,
            run.GearItems),
            $"0x00c0 encounter gear inventory 0x{MercenaryWire.EncounterGearInventoryId:x} ({run.GearItems.Count} items)");

        uint rucksackId = 0;
        if (run.RucksackItems.Count > 0)
        {
            rucksackId = MercenaryWire.EncounterRucksackInventoryId;
            await Send(player, InstanceInventories.AddInventory(
                rucksackId,
                InstanceMercenaries.EncounterRucksackSlot,
                InstanceMercenaries.EncounterInventoryManager,
                run.RucksackItems),
                $"0x00c0 encounter rucksack inventory 0x{rucksackId:x} ({run.RucksackItems.Count} items)");
        }

        // 2. Sub 1: full BaseMercenaryRecord + wager + warrant flag + gear/rucksack inventory IDs
        var baseRec = MercenaryWire.BaseRecord(build.Hash16, run.Level, run.FirstNameHash32, run.SecondNameHash32,
            run.FlavourHash16, run.Skills);
        await Send(player, InstanceMercenaries.EncounterDetails(baseRec, run.WagerCost, run.IsWarrantCall,
            MercenaryWire.EncounterGearInventoryId, rucksackId),
            $"0x02c9 ruleset 0xa1 sub 1 ({build.Name} lvl {run.Level}, wager {run.WagerCost}, warrant={run.IsWarrantCall})");

        // 3. Sub 2 only for a player who already opted in (e.g. after re-entering the area); no capture sends sub 2 = false
        if (run.OptedInPlayers.Contains(CharacterName(player), StringComparer.OrdinalIgnoreCase))
            await Send(player, InstanceMercenaries.EncounterOptIn(true), "0x02c9 ruleset 0xa1 sub 2 (optedIn=True)");
    }

    void Register(Player player, Run run)
    {
        if (run.Body == 0 || run.Stage is not (Stage.Met or Stage.Talk) || MercenaryTables.ClassOf(run.Class) is not { } kind
            || Npcs.Find(kind.Path) is not { } npc || npc.Id != kind.Path || Monsters.Find(kind.Path) is not { } variety) return;
        lock (player.Npcs) player.Npcs.TryAdd(run.Body, new SpawnedNpc(npc, run.X, run.Y)
            { MonsterBodySize = Math.Clamp(variety.ObjectSize - 1, 0, 127) });
    }

    async Task Enter(Player player)
    {
        // Always initialize 0xa2 roster, Town/Hideout NPCs, or active combat companion on every area entry
        await EnterRoster(player);

        if (Peek(player) is { } existing) await RebindWilds(player, existing);
        if (Peek(player) is not { Stage: not Stage.None } run
            || MercenaryTables.ClassOf(run.Class) is not { } kind || MercenaryTables.BuildOf(run.Build) is not { } build) return;

        if (run.Body != 0 && run.Stage is Stage.Met or Stage.Talk or Stage.Countdown)
        {
            var host = player.Instance.World.Runner ?? player;
            if (!host.Area.Monsters.ContainsKey(run.Body) && !host.Area.DormantRoster.ContainsKey(run.Body))
            {
                lock (run)
                {
                    if (run.Busy) return;
                    run.Busy = true;
                }
                try
                {
                    foreach (var (id, monster) in player.Area.Monsters.ToArray())
                        if (monster.Variety?.Id == kind.Path && !monster.Hostile) await Remove(player, id);
                    if (!await Spawn(player, run, kind, build, (run.X, run.Y), run.Level, run.Seed)) return;
                }
                finally { lock (run) run.Busy = false; }
            }
            Register(player, run);
        }
        if (run.Stage is Stage.Met or Stage.Talk or Stage.Countdown or Stage.Duel)
            await SendEncounterVisuals(player, run, kind, build, GearOf(kind, build, run.Level, run.Seed, run));
        if (run.Stage == Stage.Duel)
        {
            List<string>? duelFlags = null;
            if (!ClientHasQuestFlag(player, FirstMercenarySeenFlag)) (duelFlags ??= []).Add(FirstMercenarySeenFlag);
            if (!ClientHasQuestFlag(player, FirstMercenaryMetFlag)) (duelFlags ??= []).Add(FirstMercenaryMetFlag);
            if ((IsDuelInitiator(player, run) || run.OptedInPlayers.Contains(CharacterName(player), StringComparer.OrdinalIgnoreCase))
                && !ClientHasQuestFlag(player, MercenaryCombatStartedFlag)) (duelFlags ??= []).Add(MercenaryCombatStartedFlag);
            if (duelFlags is not null) await SetQuestFlags(player, duelFlags);
        }
    }

    // A dead body may remain as a corpse. End the permanent shrine on this actor only,
    // including when the last player leaves before the removal can be published.
    static void ClearEncounterShrines(Player player, SpawnedMonster body)
    {
        if (body.Mods.ShrineBuffRows is not { } rows) return;
        foreach (ushort row in rows) player.Area.Buffs.Clear(body.ObjectId, row, body.ObjectId);
    }

    async Task Remove(Player player, uint id)
    {
        var world = player.Instance.World;
        int miIdx = -1;
        if ((player.Area.Monsters.TryGetValue(id, out var existing)
                || player.Area.DormantRoster.TryGetValue(id, out existing)
                || world.Area.Monsters.TryGetValue(id, out existing)
                || world.Area.DormantRoster.TryGetValue(id, out existing))
            && existing.Variety is { } ev)
            miIdx = IndexOf(ev.ComponentsOrBase, "MinimapIcon");
        else if (world.MonsterOrigins.TryGetValue(id, out var origin))
            miIdx = IndexOf(origin.Object.Components, "MinimapIcon");

        if (existing is not null) ClearEncounterShrines(player, existing);
        bool removed = world.MonsterOrigins.TryRemove(id, out _);
        removed |= player.Area.Monsters.Remove(id);
        removed |= player.Area.DormantRoster.Remove(id);
        removed |= world.Area.Monsters.Remove(id);
        removed |= world.Area.DormantRoster.Remove(id);
        lock (player.Npcs) removed |= player.Npcs.Remove(id);

        Player? viewer = null;
        foreach (var member in Members(player))
        {
            viewer ??= member;
            removed |= member.Area.Monsters.Remove(id);
            removed |= member.Area.DormantRoster.Remove(id);
            lock (member.Npcs) removed |= member.Npcs.Remove(id);
        }
        if (!removed || viewer is null) return;
        // Hide MinimapIcon before 0x02bd: MercenaryEncounter (row 668) has __col3 == 0, so removing a visible
        // entity detaches and permanently pins its crossed-swords icon on the minimap/tab map.
        if (miIdx >= 0)
            await Everyone(viewer, member => SendWorldRecord(member, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx),
                $"0x02bc hide mercenary 0x{id:x} minimap icon"));
        await Everyone(viewer, member => SendWorldRemoval(member, id, $"0x02bd remove mercenary 0x{id:x}"));
    }

    static int IndexOf(IReadOnlyList<string> items, string value)
    {
        for (int i = 0; i < items.Count; i++)
            if (items[i] == value) return i;
        return -1;
    }

    async Task SetStates(Player player, uint id, int[] values, string what)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var body) || body.Variety is not { } variety
            || States(variety, values) is not { } states) return;
        int component = IndexOf(variety.ComponentsOrBase, "StateMachine");
        if (component < 0) return;
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
        foreach (var member in Members(player))
            if (member.Area.Monsters.TryGetValue(id, out var shown)) shown.States = states;
        await Everyone(player, member => !member.Area.Monsters.TryGetValue(id, out var shown) || shown.Asleep ? Task.CompletedTask
            : SendWorldRecord(member, id, InstanceEntities.StateMachineUpdate(id, (byte)component, states),
                $"0x02bc mercenary 0x{id:x} StateMachine {what}"));
    }

    // ---- Talk (0x61 Encounter or 0x60 Hired Loadout) --------------------------------------------------------------------------

    async Task<bool> Talk(Player player, uint id, SpawnedNpc npc)
    {
        // 1. Town and hideout mercenaries open MercenaryLoadout (0x7b 0x60).
        if (loadoutNpcs.TryGetValue(player, out var map))
        {
            byte key;
            bool found;
            lock (map) found = map.TryGetValue(id, out key);
            if (found)
            {
                await Send(player, InstanceWaypoints.OpenUi(MercenaryWire.LoadoutPanelKind, id, key),
                    $"0x007b mercenary loadout 0x{id:x} key {key}");
                await CallVoice(player, id, MercenaryWire.FriendInspectFunction, "its loadout was opened");
                return true;
            }
        }

        // 2. Otherwise check if clicking the area's encounter mercenary -> open EncounterMercenaryLoadout (0x7b 0x61)
        if (Peek(player) is not { } run || run.Body != id || run.Stage is not (Stage.Met or Stage.Talk)) return false;
        if (!Alive(player)) return true;
        bool first;
        lock (run)
        {
            first = run.Stage == Stage.Met;
            run.Stage = Stage.Talk;
        }
        if (MercenaryTables.BuildOf(run.Build) is { } talkBuild)
            await SendEncounterDetails(player, run, talkBuild);
        await Send(player, InstanceWaypoints.OpenUi(MercenaryWire.TalkPanelKind, id), $"0x007b mercenary 0x{id:x} panel");
        await Privately(player, () => SendWorldRecord(player, id,
            InstanceEntities.CallFunction(id, MercenaryWire.TalkFunction), $"0x0285 mercenary 0x{id:x} talk mark"));
        if (first)
        {
            await SetStates(player, id, MercenaryWire.TalkStates, "(1, 0, 1, 1): its panel is open");
            Save(player, run);
        }
        List<string>? talkFlags = null;
        if (!ClientHasQuestFlag(player, FirstMercenarySeenFlag)) (talkFlags ??= []).Add(FirstMercenarySeenFlag);
        if (!ClientHasQuestFlag(player, FirstMercenaryMetFlag)) (talkFlags ??= []).Add(FirstMercenaryMetFlag);
        if (talkFlags is not null) await SetQuestFlags(player, talkFlags);
        return true;
    }

    // ---- C->S 0x2ca Ruleset 0xa1 (MercenaryEncounterRules) Actions ------------------------------------------------------------

    async Task<bool> Choose(Player player, byte[] payload)
    {
        if (!InstanceMercenaries.TryReadEncounterAction(payload, out var action)) return false;
        if (Peek(player) is not { } run || (run.Stage != Stage.Talk
            && !(action.Kind == InstanceMercenaries.EncounterActionKind.OptIn && run.Stage == Stage.Countdown))) return false;
        if (!Alive(player)) return true;

        // Opt-In is sent by a non-owner party member
        if (action.Kind == InstanceMercenaries.EncounterActionKind.OptIn)
        {
            if (IsEncounterOwner(player, run)) return true;
            string name = CharacterName(player);
            uint? remaining = null;
            lock (run)
            {
                if (run.Stage != Stage.Talk && (run.Stage != Stage.Countdown || run.Steps >= MercenaryWire.CountdownFrames.Length)
                    || run.OptedInPlayers.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
                if (run.WagerCost > 0)
                {
                    remaining = PersonalStashOf(player).TrySpendGold(run.WagerCost);
                    if (remaining is null) return true;
                }
                run.OptedInPlayers.Add(name);
            }
            if (remaining is uint left)
                await Send(player, InstanceEntities.Gold(left), $"0x026e gold {left} after mercenary opt-in wager");
            Save(player, run);
            await Send(player, InstanceMercenaries.EncounterOptIn(true), "0x02c9 ruleset 0xa1 sub 2 opted in");
            return true;
        }

        // Take Item, Rematch, Hire: owner-only in retail 3.29 (IsMapOwner / 0xbd0b7d78)
        DuelOfferKind offerKind = action.Kind switch
        {
            InstanceMercenaries.EncounterActionKind.TakeGearItem => DuelOfferKind.TakeGearItem,
            InstanceMercenaries.EncounterActionKind.TakeRucksack => DuelOfferKind.TakeRucksack,
            InstanceMercenaries.EncounterActionKind.Rematch => DuelOfferKind.Rematch,
            InstanceMercenaries.EncounterActionKind.Hire => DuelOfferKind.Hire,
            _ => DuelOfferKind.None,
        };
        if (offerKind == DuelOfferKind.None) return true;
        await StartEncounterChoiceAsync(player, run, offerKind, action.ItemId, action.ShouldRecruit, action.JoinImmediately);
        return true;
    }

    async Task<MercenaryEncounterActionResult?> HandleEncounterActionRequest(MercenaryEncounterRequest request)
    {
        var player = request.Player;
        if (Peek(player) is not { } run) return MercenaryEncounterActionResult.NoEncounter;
        Stage stage;
        lock (run) stage = run.Stage;
        if (stage == Stage.None) return MercenaryEncounterActionResult.NoEncounter;
        if (stage != Stage.Talk) return MercenaryEncounterActionResult.WrongStage;
        DuelOfferKind offerKind = request.OfferKind switch
        {
            MercenaryEncounterOfferKind.TakeGearItem => DuelOfferKind.TakeGearItem,
            MercenaryEncounterOfferKind.TakeRucksack => DuelOfferKind.TakeRucksack,
            MercenaryEncounterOfferKind.Rematch => DuelOfferKind.Rematch,
            MercenaryEncounterOfferKind.Hire => DuelOfferKind.Hire,
            MercenaryEncounterOfferKind.Custom => DuelOfferKind.Custom,
            _ => DuelOfferKind.None,
        };
        if (offerKind == DuelOfferKind.None) return MercenaryEncounterActionResult.Unavailable;
        return await StartEncounterChoiceAsync(
            player, run, offerKind, request.ChosenItemId, request.ShouldRecruit, request.JoinImmediately,
            request.CustomOfferId, request.CustomWinVoiceEvent);
    }

    async Task<MercenaryEncounterActionResult> StartEncounterChoiceAsync(
        Player player,
        Run run,
        DuelOfferKind offerKind,
        uint itemId,
        bool shouldRecruit,
        bool joinImmediately,
        string? customOfferId = null,
        string? customWinVoiceEvent = null)
    {
        if (!Alive(player)) return MercenaryEncounterActionResult.PlayerDead;
        if (!IsEncounterOwner(player, run)) return MercenaryEncounterActionResult.NotOwner;

        // Rematch "is only available in maps" (wiki), and not for a Mercenary a Warrant called.
        if (offerKind == DuelOfferKind.Rematch && (!MapDevices.IsMapArea(player.Layout.Hash) || run.IsWarrantCall))
            return MercenaryEncounterActionResult.Unavailable;
        if (offerKind == DuelOfferKind.TakeRucksack && run.RucksackItems.Count == 0)
            return MercenaryEncounterActionResult.Unavailable;
        if (offerKind == DuelOfferKind.TakeGearItem
            && run.GearItems.Count > 0 && !run.GearItems.Any(i => i.Id == itemId))
            return MercenaryEncounterActionResult.Unavailable;
        if (offerKind == DuelOfferKind.Hire)
        {
            if (!CanHavePermanentFollower(player)) return MercenaryEncounterActionResult.Unavailable;
            var roster = LoadRoster(player);
            if (FirstFreePermanentKey(roster) is null) return MercenaryEncounterActionResult.RosterFull;
        }
        if (offerKind == DuelOfferKind.Custom && string.IsNullOrWhiteSpace(customOfferId))
            return MercenaryEncounterActionResult.Unavailable;

        // Atomically claim Stage.Talk before deducting wager gold so rapid duplicate requests cannot double-charge
        lock (run)
        {
            if (run.Stage != Stage.Talk) return MercenaryEncounterActionResult.WrongStage;
            if (run.Busy) return MercenaryEncounterActionResult.Busy;
            run.Busy = true;
        }
        uint wagerPaid = 0;
        uint? remainingGold = null;
        try
        {
            if (run.WagerCost > 0)
            {
                remainingGold = PersonalStashOf(player).TrySpendGold(run.WagerCost);
                if (remainingGold is null) return MercenaryEncounterActionResult.InsufficientGold;
                wagerPaid = run.WagerCost;
            }
            lock (run)
            {
                run.Stage = Stage.Countdown;
                run.Clock = 0;
                run.Steps = 0;
                run.DuelInitiator = CharacterName(player);
                run.WagerPaidByInitiator = wagerPaid;
                run.ShouldRecruit = shouldRecruit;
                run.HireJoinImmediately = joinImmediately;
                run.ChosenItemId = itemId;
                run.ChosenOffer = offerKind;
                run.CustomOfferId = offerKind == DuelOfferKind.Custom ? customOfferId : null;
                run.CustomWinVoiceEvent = offerKind == DuelOfferKind.Custom ? customWinVoiceEvent : null;
            }
        }
        finally
        {
            lock (run) run.Busy = false;
        }
        // Persist committed wager + Countdown state before any fallible network presentation awaits.
        Save(player, run);
        try
        {
            if (remainingGold is uint goldLeft)
                await Send(player, InstanceEntities.Gold(goldLeft),
                    $"0x026e gold {goldLeft} after mercenary duel wager ({wagerPaid})");
            await SetStates(player, run.Body, MercenaryWire.CountdownStates, "(7, 0, 1, 1): the duel was chosen");
            // The "3, 2, 1, Fight!" banner: CountdownTimers row 0 (MercenaryCountdown) shown by S→C 0x162 from 3; the client
            // steps it down itself (retail 3.29: 3 at the choice, Fight! about 1.6 s later, as the duel switch lands).
            foreach (var member in Members(player))
                await Send(member, InstanceTimers.CountdownTimer(3),
                    "0x0162 countdown timer: 3 (MercenaryCountdown)");
        }
        catch (Exception ex)
        {
            context.Log($"{player.Layout.Id}: mercenary countdown presentation failed after commitment: {ex.Message}");
        }
        return MercenaryEncounterActionResult.Accepted;
    }

    // ---- Countdown & Duel -----------------------------------------------------------------------------------------------------

    async Task Tick(Player player, double seconds)
    {
        EnsureArmamentWeapons(player);
        if (!player.Paused && Peek(player) is { Stage: Stage.Hired, DuelPayoutsPrepared: true, DuelPayoutsCommitted: false } uncommittedPayout)
            CommitDuelPayouts(player, uncommittedPayout);
        if (!player.Paused && !player.Closed && !player.LeavingArea)
            await DeliverPendingMercenaryGrantsAsync(player);
        if (!player.Paused && !player.Closed && !player.LeavingArea
            && Peek(player) is { Stage: Stage.Hired, ChosenOffer: DuelOfferKind.Hire, HireCommitted: false } pendingHire
            && IsDuelInitiator(player, pendingHire)
            && MercenaryTables.ClassOf(pendingHire.Class) is { } pendingKind
            && MercenaryTables.BuildOf(pendingHire.Build) is { } pendingBuild)
            await CompletePermanentHire(player, pendingHire, pendingKind, pendingBuild,
                (pendingHire.DuelRewardX, pendingHire.DuelRewardY));
        if (!player.Paused && IsMonsterRunner(player) && Peek(player) is { Stage: Stage.Duel } fallen)
        {
            // A lookup miss is not death: the body may be dormant, temporarily absent, or removed without dying.
            // Only the same instance's still-tracked, actually dead body with the pinned id is evidence of a win.
            uint pinnedId = fallen.Body;
            if (EncounterActor(player, pinnedId) is { Dead: true } fallenBody && fallenBody.ObjectId == pinnedId)
                await SettleDeadDuelAsync(player, fallen, pinnedId, fallenBody);
        }
        if (!player.Paused && IsMonsterRunner(player) && Peek(player) is { WildsPlanned: false } pending
            && MapDevices.IsMapArea(player.Layout.Hash))
        {
            await PlaceWilds(player, pending, new AreaPopulated(player, pending.Level, pending.Seed, []),
                MercenaryEquipment.MapStatsOf(player), new Random(pending.Seed ^ PlanTag));
            Save(player, pending);
        }
        await EncounterVoiceTick(player);
        if (!player.Paused && Alive(player) && Peek(player) is { Stage: Stage.Met or Stage.Talk, Body: not 0 } seenRun
            && !ClientHasQuestFlag(player, FirstMercenarySeenFlag)
            && Dist(player.Walk.Position(AreaTime(player)), (seenRun.X, seenRun.Y)) <= Quests.SightRange)
            await SetQuestFlags(player, [FirstMercenarySeenFlag]);
        if (player.Paused || Peek(player) is not { Stage: Stage.Countdown } run || !IsMonsterRunner(player)) return;
        lock (run)
        {
            if (run.Stage != Stage.Countdown || run.Busy) return;
            run.Busy = true;
        }
        try
        {
            run.Clock += seconds;
            while (run.Steps < MercenaryWire.CountdownFrames.Length
                && run.Clock >= MercenaryWire.CountdownFrames[run.Steps] * MercenaryWire.FrameSeconds)
            {
                lock (run) if (run.Stage != Stage.Countdown) break;
                int step = run.Steps++;
                uint id = run.Body;
                if (step == 0)
                    await Everyone(player, member => SendWorldRecord(member, id,
                        InstanceEntities.CallFunction(id, MercenaryWire.CountdownFunction),
                        $"0x0285 mercenary 0x{id:x} countdown mark"));
                else if (step == 1) await SetStates(player, id, MercenaryWire.QuietStates, "(7, 0, 0, 1): the countdown");
                else if (!await StartDuel(player, run))
                {
                    run.Steps = step;
                    break;
                }
            }
        }
        finally { lock (run) run.Busy = false; }
    }

    static void BindRallyingWeapon(Player player, SpawnedMonster body, IReadOnlyList<MonsterKitSkill> kit,
        IReadOnlyList<MercenaryEquipment.Worn> equipment, int level)
    {
        if (kit.Any(skill => skill.Effect == 4827)
            && equipment.FirstOrDefault(worn => worn.Slot == MercenaryGear.MainHand) is { } hand
            && WeaponIn(SkillsFor(player), ItemsFor(player), player.Character.ClassRow,
                (hand.Item, ItemsFor(player).ByHash(hand.Item.TypeHash)), mainHand: true, level: level)
                is { LocalDamage: { IsZero: false } weapon })
            CaptureRallyingWeapon(body, weapon);
    }

    static void BindArmamentWeapon(SpawnedMonster body, IReadOnlyList<MercenaryEquipment.Worn> equipment)
    {
        if (equipment.FirstOrDefault(gear => gear.Slot == MercenaryGear.MainHand) is { } weapon)
            global::Game.SetArmamentWeapon(body, weapon.Item, weapon.Look);
    }

    void EnsureArmamentWeapons(Player player)
    {
        if (Peek(player) is not { } run) return;
        if (run.Body != 0 && player.Area.Monsters.TryGetValue(run.Body, out var body)
            && !body.Dead && body.Life > 0 && !global::Game.ArmamentWeaponBound(body))
            BindArmamentWeapon(body, run.Equipment);
        foreach (var wild in run.Wilds)
            if (!wild.Paid && wild.Body != 0 && player.Area.Monsters.TryGetValue(wild.Body, out var wildBody)
                && !wildBody.Dead && wildBody.Life > 0 && !global::Game.ArmamentWeaponBound(wildBody))
                BindArmamentWeapon(wildBody, wild.Equipment);
    }

    static IReadOnlyList<MonsterKitSkill>? KitOf(Player player, MonsterCatalog.Variety variety, MercenaryTables.Build build,
        byte level, int seed, IReadOnlyList<MercenaryEquipment.Worn>? equipment,
        IReadOnlyList<MercenaryTables.RolledSkill>? rolled = null, IReadOnlyDictionary<uint, int>? area = null,
        MonsterModEffects? modifiers = null)
    {
        equipment ??= [];
        var encounterEffects = rolled is { Count: > 0 } ? MercenaryTables.EncounterEffectsFromRolled(rolled) : [];
        var effects = rolled is { Count: > 0 }
            ? encounterEffects.Select(e => e.Effect).ToArray()
            : MercenaryTables.SkillsOf(build, level, new Random(unchecked(seed * 397 ^ build.Row)));
        const int encounterTempestShield = 1572;
        if (effects.Contains(encounterTempestShield) && !equipment.Any(worn =>
            worn.Slot == MercenaryGear.OffHand && Program.Items.ByHash(worn.Item.TypeHash)?.ClassRow == MercenaryTables.ShieldClassRow))
            effects = effects.Where(effect => effect != encounterTempestShield).ToArray();
        var actionEffects = effects.Where(effect => effect != MonsterSkills.MercenaryFireSlam).ToArray();
        var weapon = MercenaryEquipment.DuelWeapon(SkillsFor(player), equipment, level) is { } hand
            ? new BossKits.AttackWeapon(hand.LocalDamage, hand.AttackMs, hand.BaseCritPermyriad, hand.Range, hand.IsMelee) : null;
        var kit = BossKits.KitFromEffects(player, variety, level, actionEffects, modifiers, keepUnshaped: false, weapon: weapon);
        if (!kit.Any(k => k.Attack.Use is null && k.TriggerThreshold == 0) && MercenaryTables.MeleeFallbackEffect >= 0)
        {
            var fallback = BossKits.KitFromEffects(player, variety, level, [MercenaryTables.MeleeFallbackEffect, .. actionEffects], modifiers, keepUnshaped: false, weapon: weapon);
            if (fallback.Count > 0) kit = fallback;
        }
        if (kit.Count == 0) return null;
        if (effects.Contains(MonsterSkills.MercenaryFireSlam))
        {
            var leap = kit.FirstOrDefault(k => k.Effect == MonsterSkills.MercenaryLeapSlam
                && k.Attack.Use?.Shape == MonsterSkillShape.Travel);
            if (leap is not null)
            {
                const int effect = MonsterSkills.MercenaryFireSlam;
                var stats = global::Game.NativeMonsterSkillStats(SkillsFor(player), effect, level);
                int Get(uint key) => stats?.GetValueOrDefault(key) ?? 0;
                var fire = BossKits.AttackFor(player, variety, level, effect, MercenaryWire.LandingFireSlamSkillId, weapon);
                fire = fire with
                {
                    Effect = effect, AreaHitsAllPlayers = true, Projectile = null,
                    // shortcut: the geometry has no radius stat; use its parent leap's 15 cells pending a retail trace.
                    AreaRadius = SkillArea.Radius(15, Get, spell: false),
                    EnduranceChargeOnHitPct = Get(Stat.AddEnduranceChargeOnSkillHitPct),
                };
                fire = modifiers is null
                    ? BossKits.ApplyNativeConversion(fire, level)
                    : BossKits.ScaleOwnedKit([new MonsterKitSkill(effect, fire, 0)], modifiers, level)[0].Attack;
                var step = new MonsterComboStep("landing", 0, 0, effect, fire, MonsterComboDispatch.TriggeredAction);
                kit = [.. kit.Select(k => k == leap ? k with { Attack = k.Attack with { ComboSteps = [step] } } : k)];
            }
        }
        bool onslaught = area?.GetValueOrDefault(Stat.MapMercenaryHaveOnslaught) > 0;
        int cdr = area?.GetValueOrDefault(Stat.MapMercenaryCooldownSpeedPlusPct) ?? 0;
        if (!onslaught && cdr == 0 && !encounterEffects.Any(e => e.AdditionalProjectiles > 0)) return kit;
        return [.. kit.Select(k =>
        {
            var attack = k.Attack;
            if (onslaught) attack = attack with { Seconds = attack.Seconds / 1.2 };
            int extra = encounterEffects.FirstOrDefault(e => e.Effect == k.Effect).AdditionalProjectiles;
            if (extra > 0)
            {
                if (attack.Projectile is { } projectile)
                {
                    attack = attack with { Projectile = projectile with
                    {
                        Count = Math.Max(1, projectile.Count) + extra,
                        SpreadRadians = projectile.SpreadRadians == 0 ? 0.45 : projectile.SpreadRadians,
                    } };
                }
                else if (SkillsFor(player).EffectId(k.Effect) == "ConflagrationMercenaryEncounter")
                {
                    // Conflagration is a shaped rain skill with no MonsterProjectileInfo; carry its supported extra arrows.
                    attack = attack with { AdditionalProjectiles = attack.AdditionalProjectiles + extra };
                }
            }
            return k with
            {
                Attack = attack,
                CooldownSeconds = cdr != 0 && k.CooldownSeconds > 0
                    ? Math.Max(0.2, k.CooldownSeconds / Math.Max(0.2, 1.0 + cdr / 100.0)) : k.CooldownSeconds,
            };
        })];
    }

    async Task<bool> StartDuel(Player player, Run run)
    {
        if (MercenaryTables.ClassOf(run.Class) is not { } kind || MercenaryTables.BuildOf(run.Build) is not { } build
            || Monsters.Find(kind.Path) is not { Supported: true } variety || States(variety, MercenaryWire.DuelStates) is not { } duel
            || !Alive(player)) return false;
        uint id;
        HashSet<string> participants;
        lock (run)
        {
            if (run.Stage != Stage.Countdown) return false;
            id = run.Body;
            participants = new(run.OptedInPlayers, StringComparer.OrdinalIgnoreCase)
            {
                string.IsNullOrEmpty(run.DuelInitiator) ? CharacterName(player) : run.DuelInitiator,
            };
        }
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var body) || body.Dead || body.Life == 0
            || body.Variety is null || body.Variety.Id != kind.Path) return false;

        // Retail starts the wild duel in place on the same entity id: toggle the existing body to hostile AI (and
        // hostile team 1 via 0x01be), clear the encounter marker, add kitava_heart_damage_taken for 6 s, move it to
        // encounter_state 2 and clear NPC dialogue. Activate before committing Stage.Duel so a failure never wedges.
        IReadOnlyList<MonsterKitSkill>? duelKit = null;
        if (body.Kit.Count == 0)
        {
            var mapStats = MercenaryEquipment.MapStatsOf(player);
            var builtKit = MercenaryActorSkills.RemapKit(
                KitOf(player, variety, build, run.Level, run.Seed, run.Equipment, run.Skills, mapStats) ?? [], run.Skills, encounter: true);
            if (builtKit.Count > 0) duelKit = builtKit;
        }
        body.CombatParticipants = participants;
        if (run.Equipment.FirstOrDefault(gear => gear.Slot == MercenaryGear.MainHand) is { } bodyWeapon)
            global::Game.SetArmamentWeapon(body, bodyWeapon.Item, bodyWeapon.Look);
        int wrath = MercenaryTables.EncounterEffectsFromRolled(run.Skills).Select(skill => skill.Effect)
            .FirstOrDefault(effect => SkillsFor(player).EffectId(effect) == "WrathMercenaryEncounter", -1);
        if (!await ActivateHostileMonster(player, id, body, wrath, kit: duelKit,
            extraStats: [(Stat.IsEncounterMercenary, 0)], clearNpcDialogue: true))
            return false;

        lock (run)
        {
            if (run.Stage != Stage.Countdown) return false;
            run.Stage = Stage.Duel;
            run.Body = id;
        }
        UnregisterNpcForMembers(player, id);

        if (BuffRows.Find(MercenaryWire.DuelBuffId) is ushort buffRow and not 0)
            player.Area.Buffs.Set(id, BuffRows.Spec(buffRow, 0, null, MercenaryWire.DuelBuffSeconds));
        await SetStates(player, id, MercenaryWire.DuelStates, "(2, 0, 0, 1): the duel starts in place");
        if (player.Area.Monsters.TryGetValue(id, out var live)) live.States = duel;
        int npcIndex = IndexOf(variety.ComponentsOrBase, "NPC");
        if (npcIndex >= 0)
            await Everyone(player, member => !member.Area.Monsters.TryGetValue(id, out var shown) || shown.Asleep ? Task.CompletedTask
                : SendWorldRecord(member, id, InstanceEntities.ComponentUpdate(id, (byte)npcIndex, [0, 0]),
                    $"0x02bc mercenary 0x{id:x} NPC (0, 0)"));

        await JoinEscorts(player, run, participants);
        Save(player, run);
        foreach (var member in Members(player))
        {
            List<string>? duelFlags = null;
            if (!ClientHasQuestFlag(member, FirstMercenarySeenFlag)) (duelFlags ??= []).Add(FirstMercenarySeenFlag);
            if (!ClientHasQuestFlag(member, FirstMercenaryMetFlag)) (duelFlags ??= []).Add(FirstMercenaryMetFlag);
            if (participants.Contains(CharacterName(member)) && !ClientHasQuestFlag(member, MercenaryCombatStartedFlag))
                (duelFlags ??= []).Add(MercenaryCombatStartedFlag);
            if (duelFlags is not null) await SetQuestFlags(member, duelFlags);
        }
        context.Log($"{player.Layout.Id}: mercenary 0x{id:x} duels in place (offer={run.ChosenOffer})");
        return true;
    }

    /// <summary>The Trarthan Scarab of Infamy's two escorts join the duel as it starts: each idle body activates in place
    /// on the same entity id (falling back to a fresh hostile spawn only if the idle body is missing).</summary>
    async Task JoinEscorts(Player player, Run run, IReadOnlySet<string> participants)
    {
        Wild[] escorts;
        lock (run)
        {
            if (run.Stage is not (Stage.Duel or Stage.Hired)) return;
            escorts = [.. run.Wilds.Where(w => w.Escort && !w.Joined && !w.Paid)];
        }
        foreach (var wild in escorts)
        {
            lock (run) if (run.Stage is not (Stage.Duel or Stage.Hired) || wild.Paid) return;
            if (MercenaryTables.ClassOf(wild.Class) is not { } kind || MercenaryTables.BuildOf(wild.Build) is not { } build
                || Monsters.Find(kind.Path) is not { Supported: true } variety) continue;
            uint oldBody = wild.Body;
            var mapStats = MercenaryEquipment.MapStatsOf(player);
            var kit = MercenaryActorSkills.RemapKit(
                KitOf(player, variety, build, run.Level, run.Seed, wild.Equipment, wild.Skills.Count > 0 ? wild.Skills : null, mapStats) ?? [],
                wild.Skills, encounter: true);
            if (oldBody != 0 && player.Area.Monsters.TryGetValue(oldBody, out var idle) && !idle.Dead && idle.Life > 0
                && idle.Variety?.Id == kind.Path)
            {
                BindRallyingWeapon(player, idle, kit, wild.Equipment, run.Level);
                idle.CombatParticipants = participants;
                if (wild.Equipment.FirstOrDefault(gear => gear.Slot == MercenaryGear.MainHand) is { } idleWeapon)
                    global::Game.SetArmamentWeapon(idle, idleWeapon.Item, idleWeapon.Look);
                if (!await ActivateHostileMonster(player, oldBody, idle,
                    kit: idle.Kit.Count == 0 && kit.Count > 0 ? kit : null,
                    extraStats: [(Stat.IsEncounterMercenary, 0)], clearNpcDialogue: true))
                    continue;
                if (BuffRows.Find(MercenaryWire.DuelBuffId) is ushort buffRow and not 0)
                    player.Area.Buffs.Set(oldBody, BuffRows.Spec(buffRow, 0, null, MercenaryWire.DuelBuffSeconds));
                await SetStates(player, oldBody, MercenaryWire.DuelStates, "(2, 0, 0, 1): escort joins duel in place");
                if (States(variety, MercenaryWire.DuelStates) is { } duelStates) idle.States = duelStates;
                var atLive = idle.Walk.Position(AreaTime(player));
                lock (run)
                {
                    if (run.Stage is not (Stage.Duel or Stage.Hired) || wild.Paid) return;
                    if (run.Stage == Stage.Hired) idle.CombatParticipants = null;
                    wild.X = atLive.X;
                    wild.Y = atLive.Y;
                    wild.Joined = true;
                }
                continue;
            }

            var at = (wild.X, wild.Y);
            var looks = MercenaryEquipment.Looks(wild.Equipment, MercenaryGear.Of(kind, build, run.Level,
                new Random(unchecked(run.Seed * 397 ^ build.Row))));
            var duelMods = MercenaryEquipment.EncounterShrine(player, mapStats, run.Wilds.IndexOf(wild) + 1,
                MercenaryEquipment.DuelEffects(build, run.Level, AreaLevelOf(player), wild.Equipment, wild.Difficulty, mapStats));
            IReadOnlyList<GrantedSkill>? actorSkills = wild.Skills.Count > 0
                ? WithPortalOut(player, variety, run.Level,
                    MercenaryActorSkills.Build(player, variety, run.Level, wild.Skills, encounter: true, kit, duelMods.Effects))
                : null;
            uint id = await SpawnMonster(player, variety, run.Level, MonsterRarity.Unique, at.X, at.Y, animationSeedFromId: true,
                instanceOwned: true, ownedLooks: looks, extraMods: duelMods,
                owned: (_, escort) =>
                {
                    BindRallyingWeapon(player, escort, kit, wild.Equipment, run.Level);
                    escort.CombatParticipants = participants;
                    if (wild.Equipment.FirstOrDefault(gear => gear.Slot == MercenaryGear.MainHand) is { } escortWeapon)
                        global::Game.SetArmamentWeapon(escort, escortWeapon.Item, escortWeapon.Look);
                    if (kit.Count > 0)
                    {
                        if (escort.Mods.Effects.Ids.Count > 0)
                            escort.SetKit(BossKits.ScaleOwnedKit(kit, escort.Mods.Effects, run.Level));
                        ClearMonsterKitState(escort);
                    }
                },
                ownedSkills: actorSkills, ownedKit: kit.Count > 0 ? kit : null, shape: o => o with
                {
                    Name = wild.Name, MercenaryBuild = build.Hash16, HideMinimapIcon = true, // as when idle (PlaceWilds)
                    StateMachine = States(variety, MercenaryWire.DuelStates), HasDialogue = false, NpcFlags = 0,
                });
            if (id == 0) continue;
            bool aborted;
            lock (run)
            {
                aborted = run.Stage is not (Stage.Duel or Stage.Hired) || wild.Paid;
                if (!aborted)
                {
                    wild.Body = id;
                    wild.X = at.X;
                    wild.Y = at.Y;
                    wild.Joined = true;
                    if (run.Stage == Stage.Hired && EncounterActor(player, id) is { } escort)
                        escort.CombatParticipants = null;
                }
            }
            if (aborted)
            {
                await Remove(player, id);
                return;
            }
            if (oldBody != 0) await Remove(player, oldBody);
        }
    }

    // ---- Duel Resolution (Win & Loss) -----------------------------------------------------------------------------------------

    async Task OnPlayerDied(Player player, uint experienceLost)
    {
        // Purge any ally buffs received from peers' companions immediately on death
        PurgeReceivedAllyBuffs(player);

        // Despawn active companion on player death (stays alive in roster, just leaves area); its PlayerDies line
        // (merc_playerdies_dialogue) comes from no object, since it leaves at once.
        if (companions.TryGetValue(player, out var follower) && !follower.Closed && !follower.Monster.Dead)
            await SayVoice(player, follower.Kind, follower.Build, "PlayerDies", "its owner died");
        await DespawnCompanion(player);

        // If player died during a mercenary duel, wager is forfeited and encounter fails
        if (Peek(player) is { Stage: Stage.Duel or Stage.Countdown } run && IsDuelInitiator(player, run))
            await LoseDuel(player, run, "the initiator died", leaving: false);
    }

    static bool IsDuelInitiator(Player player, Run run) => string.IsNullOrEmpty(run.DuelInitiator)
        || string.Equals(run.DuelInitiator, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    /// <summary>A lost duel (the wiki: "Dying to any of the mercenaries or leaving the area will forfeit the match ... both
    /// the main mercenary and the accompanying wild mercenaries ... leave without dropping any items"). The wager is kept;
    /// the Mercenary takes Mercenary.ot's encounter_state 3 ("Duel failed": its beat-player line, no minimap icon) and then
    /// leaves, and the Trarthan Scarab of Infamy's escorts leave with it, unpaid. A player who left sees none of it.</summary>
    async Task LoseDuel(Player player, Run run, string why, bool leaving)
    {
        uint body;
        Wild[] escorts;
        MercenaryDuelOutcome? outcome;
        lock (run)
        {
            if (run.Stage is not (Stage.Duel or Stage.Countdown)) return;
            run.Stage = Stage.Failed;
            body = run.Body;
            escorts = [.. run.Wilds.Where(w => w.Escort && !w.Paid)];
            foreach (var wild in escorts) wild.Paid = true;
            outcome = CaptureDuelOutcomeLocked(player, run, won: false);
        }
        Save(player, run);
        if (outcome is not null)
            await GameEvents.RunMercenaryDuelResolved(outcome);
        context.Log($"{player.Layout.Id}: mercenary duel lost ({why}); 0x{body:x} and {escorts.Length} escort(s) leave");
        uint[] leavers = [.. new[] { body }.Concat(escorts.Select(w => w.Body)).Where(id => id != 0)];
        await RemoveEncounterInventories(player, run);
        foreach (var member in Members(player))
            if (ClientHasQuestFlag(member, MercenaryCombatStartedFlag))
                await SetQuestFlags(member, [MercenaryCombatStartedFlag], on: false);
        if (!leaving)
        {
            foreach (uint id in leavers) FreezeMonster(player, id);
            if (body != 0)
                await SetStates(player, body, MercenaryWire.FailedStates, "(3, 0, 0, 1): the duel was lost");
            if (leavers.Length > 0)
                _ = AreaFrames.Start(() => FinishFailedDuelAsync(player, body, leavers));
            return;
        }
        foreach (uint id in leavers) await Remove(player, id);
    }

    async Task FinishFailedDuelAsync(Player player, uint body, uint[] leavers)
    {
        try
        {
            if (body != 0)
                await AreaDelay(player, 1.5); // [ESTIMATE] time for its line before it goes
            var viewer = Members(player).FirstOrDefault();
            if (viewer is null)
            {
                foreach (uint id in leavers) await Remove(player, id);
                return;
            }
            bool any = false;
            foreach (uint id in leavers) any |= await StartPortalOut(viewer, id);
            // portal_out_01 fires its "leave" event at 0.64 s; Merc_FadeOut (from 0.39 s) needs a little longer.
            if (any) await AreaDelay(viewer, 1.0);
            var finalViewer = Members(player).FirstOrDefault() ?? viewer;
            foreach (uint id in leavers) await Remove(finalViewer, id);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { context.Log($"{player.Layout.Id}: mercenary duel-loss cleanup failed: {ex.Message}"); }
    }

    async Task RemoveFailedLeavers(Player player, Run run)
    {
        uint[] leavers;
        lock (run)
        {
            if (run.Stage != Stage.Failed) return;
            leavers = [.. new[] { run.Body }.Concat(run.Wilds.Where(w => w.Escort).Select(w => w.Body)).Where(id => id != 0).Distinct()];
        }
        var world = player.Instance.World;
        foreach (uint id in leavers)
            if (player.Area.Monsters.ContainsKey(id)
                || player.Area.DormantRoster.ContainsKey(id)
                || world.Area.Monsters.ContainsKey(id)
                || world.Area.DormantRoster.ContainsKey(id)
                || world.MonsterOrigins.ContainsKey(id))
                await Remove(player, id);
    }

    /// <summary>Whether <paramref name="member"/> was sent the encounter inventories (at its first talk).</summary>
    bool GotEncounterInventories(Player member)
    {
        lock (sentEncounterDetails) return sentEncounterDetails.TryGetValue(member, out _);
    }

    async Task RemoveEncounterInventories(Player player, Run run)
    {
        bool hasRucksack = run.RucksackItems.Count > 0;
        foreach (var member in Members(player).Where(GotEncounterInventories))
        {
            await Send(member, InstanceInventories.RemoveInventory(MercenaryWire.EncounterGearInventoryId, InstanceMercenaries.EncounterInventoryManager),
                "0x00c1 remove encounter gear inventory");
            if (hasRucksack)
                await Send(member, InstanceInventories.RemoveInventory(MercenaryWire.EncounterRucksackInventoryId, InstanceMercenaries.EncounterInventoryManager),
                    "0x00c1 remove encounter rucksack inventory");
        }
    }

    static void FreezeMonster(Player player, uint id)
    {
        double now = AreaTime(player);
        if (player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead) Freeze(m, now);
        if (!ReferenceEquals(player.Instance.World.Area.Monsters, player.Area.Monsters)
            && player.Instance.World.Area.Monsters.TryGetValue(id, out var wm) && !wm.Dead)
            Freeze(wm, now);

        static void Freeze(SpawnedMonster m, double now)
        {
            var at = m.Walk.Position(now);
            m.Walk.Order(at.X, at.Y, now);
            ++m.ActionGeneration;
            m.SwingGeneration = null;
            m.BusyUntil = double.MaxValue;
        }
    }

    /// <summary>The duel body's actor skills with EASMercenaryPortalOut added last, so it can leave as in retail.</summary>
    static IReadOnlyList<GrantedSkill>? WithPortalOut(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<GrantedSkill>? skills)
    {
        if (skills?.Any(s => s.Id == MercenaryWire.PortalOutSkillId) == true)
            return skills is null ? null : [.. skills.OrderBy(s => s.Id)];
        var catalog = SkillsFor(player);
        int effect = variety.GrantedEffects?.FirstOrDefault(e => BossKits.IsLeavePortal(catalog, e), -1) ?? -1;
        if (effect < 0 || catalog.FindByRow(MercenaryWire.PortalOutSkillId, effect, catalog.MaxLevelAt(effect, level)) is not { } portal)
            return skills is null ? null : [.. skills.OrderBy(s => s.Id)];
        return [.. (skills ?? []).Append(portal).OrderBy(s => s.Id)];
    }

    /// <summary>Starts the body's portal_out_01 (from its class .ao: a town portal opens at 0.33 s and Merc_FadeOut plays at
    /// 0.39 s) and stops its AI for good; the caller removes it once the clip has played.</summary>
    async Task<bool> StartPortalOut(Player player, uint id)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var m) || m.Dead) return false;
        FreezeMonster(player, id);
        if (!player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin)
            || origin.Object.Skills?.Any(s => s.Id == MercenaryWire.PortalOutSkillId) != true)
            return false;
        var at = m.Walk.Position(AreaTime(player));
        // Sent directly, not by SendMonsterAction: that sends nothing once the player is dead, which is how most duels are lost.
        await Everyone(player, member => SendWorldRecord(member, id, InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y,
            MercenaryWire.PortalOutSkillId, member.NextActionSequence(), 0), $"mercenary 0x{id:x} portal_out_01"));
        return true;
    }

    static SpawnedMonster? EncounterActor(Player player, uint id)
    {
        var area = player.Instance.World.Area;
        return player.Area.Monsters.GetValueOrDefault(id) ?? player.Area.DormantRoster.GetValueOrDefault(id)
            ?? area.Monsters.GetValueOrDefault(id) ?? area.DormantRoster.GetValueOrDefault(id);
    }

    void OnKill(KillContext kill)
    {
        if (Peek(kill.Player) is not { Stage: Stage.Duel } run || MercenaryTables.ClassOf(run.Class) is not { } kind
            || kill.VarietyId != kind.Path) return;
        uint bodyId;
        lock (run) bodyId = run.Body;
        // Use the entity id rather than the area lookup: DoT cleanup may already have removed the dead mercenary
        // when the kill callback runs. Escorts have different ids, so the encounter can still only be won by its body.
        if (kill.Monster.ObjectId != bodyId) return;
        if (!BeginDuelWin(kill.Player, run, bodyId, kill.Monster, kill.At, out var owner, out var outcome)) return;
        kill.Later(() => CompleteDuelWin(owner, run, kill.At, outcome));
    }

    bool BeginDuelWin(Player player, Run run, uint bodyId, SpawnedMonster deadBody, (int X, int Y) at,
        out Player owner, out MercenaryDuelOutcome? outcome)
    {
        // The reward is the owner's who paid the wager, not the party member who landed the kill.
        owner = Members(player).FirstOrDefault(m => IsDuelInitiator(m, run)) ?? player;
        lock (run)
        {
            if (run.Stage != Stage.Duel || run.Body != bodyId) { outcome = null; return false; }
            run.Stage = Stage.Hired;
            run.DuelRewardX = at.X;
            run.DuelRewardY = at.Y;
            foreach (var wild in run.Wilds)
                if (wild is { Escort: true, Joined: true, Paid: false }
                    && EncounterActor(player, wild.Body) is { Dead: false } escort)
                    escort.CombatParticipants = null;
            outcome = CaptureDuelOutcomeLocked(owner, run, won: true);
            PrepareDuelPayouts(owner, run);
        }
        ClearEncounterShrines(player, deadBody);
        Save(player, run);
        // The win is now persisted. Move each grant into the recipient's own durable inbox and commit a chosen
        // permanent hire before returning to callbacks or network presentation. Either can be retried after a
        // disconnect precisely because the receiver, not this map instance, owns the outstanding work.
        CommitDuelPayouts(player, run);
        if (run.ChosenOffer == DuelOfferKind.Hire
            && MercenaryTables.ClassOf(run.Class) is { } winKind
            && MercenaryTables.BuildOf(run.Build) is { } winBuild)
        {
            try { CommitPermanentHire(player, run, winKind, winBuild); }
            catch (Exception ex) { context.Log($"{player.Layout.Id}: mercenary hire commit deferred: {ex.Message}"); }
        }
        return true;
    }

    async Task SettleDeadDuelAsync(Player player, Run run, uint pinnedId, SpawnedMonster deadBody)
    {
        if (MercenaryTables.ClassOf(run.Class) is not { } kind || MercenaryTables.BuildOf(run.Build) is not { } build
            || deadBody.ObjectId != pinnedId || !deadBody.Dead) return;
        var at = deadBody.Walk.Position(AreaTime(player));
        if (!BeginDuelWin(player, run, pinnedId, deadBody, at, out var owner, out var outcome)) return;
        context.Log($"{player.Layout.Id}: mercenary 0x{pinnedId:x} settled as won from its dead body");
        await CompleteDuelWin(owner, run, at, outcome);
    }

    // Snapshot every victory grant in the persisted run before the first await. Later delivery only reads this list,
    // so a reload or a disconnect cannot change the rolled rewards or lose an unpaid entry.
    void PrepareDuelPayouts(Player owner, Run run)
    {
        if (run.DuelPayoutsPrepared) return;
        if (string.IsNullOrEmpty(run.PayoutLedgerId)) run.PayoutLedgerId = Guid.NewGuid().ToString("N");
        int ordinal = 0;
        void Grant(DuelPayout payout)
        {
            payout.Id = $"{run.PayoutLedgerId}:{ordinal:D3}";
            payout.RewardOrdinal = ordinal++;
            payout.RewardX = run.DuelRewardX;
            payout.RewardY = run.DuelRewardY;
            payout.RewardSeed = run.Seed;
            payout.RewardLevel = run.Level;
            payout.RewardAreaId = owner.Layout.Id;
            payout.RewardInstanceNumber = owner.InstanceNumber;
            run.DuelPayouts.Add(payout);
        }
        var rng = AreaRng(owner);
        int bonusPct = MercenaryEquipment.MapStatsOf(owner).GetValueOrDefault(Stat.MapMercenaryWagerGoldReturnedPlusPct);
        uint Refund(uint paid)
        {
            double amount = Math.Round(paid * (1.0 + bonusPct / 100.0));
            if (Quantities.HasOverrides)
                amount = Quantities.OfDouble("mercenary_wager_refund_gold", amount,
                    MercenaryWagerRefundInputs, [paid, bonusPct], LeagueFor(owner));
            return (uint)Math.Clamp(amount, 0, uint.MaxValue);
        }
        string initiator = string.IsNullOrEmpty(run.DuelInitiator) ? CharacterName(owner) : run.DuelInitiator;
        var names = new List<string> { initiator };
        foreach (string name in run.OptedInPlayers)
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        foreach (string name in names)
        {
            uint paid = string.Equals(name, initiator, StringComparison.OrdinalIgnoreCase) ? run.WagerPaidByInitiator
                : run.OptedInPlayers.Contains(name, StringComparer.OrdinalIgnoreCase) ? run.WagerCost : 0;
            if (paid == 0) continue;
            uint refund = Refund(paid);
            if (refund > 0)
                Grant(new DuelPayout { Recipient = name, IsGold = true, Gold = refund, Log = "refund mercenary wager" });
        }
        string ownerName = initiator;
        void Reward(Item item, string log) =>
            Grant(new DuelPayout { Recipient = ownerName, Item = item, Log = log });
        switch (run.ChosenOffer)
        {
            case DuelOfferKind.TakeGearItem:
                if (run.GearItems.FirstOrDefault(i => i.Id == run.ChosenItemId) is { } chosen)
                {
                    int count = GearRewardCount(run.GearItems.Count, MercenaryEquipment.MapStatsOf(owner), rng);
                    var other = run.GearItems.Where(i => i.Id != chosen.Id).ToList();
                    Reward(chosen.Item with { Identified = true, MercenaryLocked = false }, "Mercenary Take Item reward");
                    for (int i = 1; i < count; i++)
                    {
                        int index = rng.Next(other.Count);
                        var extra = other[index].Item with { Identified = true, MercenaryLocked = false };
                        other.RemoveAt(index);
                        Reward(extra, "Mercenary additional equipment reward");
                    }
                }
                break;
            case DuelOfferKind.TakeRucksack:
                foreach (var entry in run.RucksackItems) Reward(entry.Item, "Mercenary Rucksack reward");
                break;
            case DuelOfferKind.Rematch:
                if (CreateWarrantItem(run, MercenaryTables.BuildOf(run.Build)!) is { } warrantItem)
                    Reward(warrantItem, "Mercenary Warrant rematch reward");
                break;
        }
        run.DuelPayoutsPrepared = true;
    }

    static readonly string EmptyPendingGrantsJson = JsonSerializer.Serialize(new PendingGrants());

    static PendingGrants ReadPendingGrants(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new PendingGrants();
        try { return JsonSerializer.Deserialize<PendingGrants>(json) ?? new PendingGrants(); }
        catch (JsonException) { return new PendingGrants(); }
    }

    static DuelPayout CopyDuelPayout(DuelPayout p) => new()
    {
        Id = p.Id, Recipient = p.Recipient, IsGold = p.IsGold, Gold = p.Gold, Item = p.Item, Log = p.Log,
        RewardX = p.RewardX, RewardY = p.RewardY, RewardOrdinal = p.RewardOrdinal, RewardSeed = p.RewardSeed,
        RewardLevel = p.RewardLevel, RewardAreaId = p.RewardAreaId, RewardInstanceNumber = p.RewardInstanceNumber,
    };

    void AddPendingGrant(string character, DuelPayout source)
    {
        CharacterSaves.ChangeModuleData(character, PendingGrantsKey, existing =>
        {
            PendingGrants box = ReadPendingGrants(existing);
            if (box.Grants.Any(g => g.Id == source.Id)) return null;
            box.Grants.Add(CopyDuelPayout(source));
            return JsonSerializer.Serialize(box);
        });
    }

    /// <summary>
    /// Hands the immutable victory snapshot from the map's ledger to each recipient's character save. Enqueueing is
    /// idempotent by payout id; the run is marked committed only after every recipient owns its entry, so a failed
    /// midway commit is retried without duplicating the recipients already written.
    /// </summary>
    bool CommitDuelPayouts(Player actor, Run run)
    {
        List<DuelPayout> payouts;
        lock (run)
        {
            if (run.DuelPayoutsCommitted) return true;
            if (!run.DuelPayoutsPrepared) return false;
            // Saves from the first revision have the snapshot but not the durable handoff marker. Give those entries
            // stable ids now and never enqueue one the old delivery already marked settled.
            int nextOrdinal = run.DuelPayouts.Count;
            if (string.IsNullOrEmpty(run.PayoutLedgerId)) run.PayoutLedgerId = Guid.NewGuid().ToString("N");
            foreach (DuelPayout old in run.DuelPayouts.Where(p => string.IsNullOrEmpty(p.Id)))
            {
                old.Id = $"{run.PayoutLedgerId}:{nextOrdinal:D3}";
                old.RewardOrdinal = nextOrdinal++;
                old.RewardX = run.DuelRewardX;
                old.RewardY = run.DuelRewardY;
                old.RewardSeed = run.Seed;
                old.RewardLevel = run.Level;
            }
            payouts = run.DuelPayouts.Where(p => !p.Settled).Select(CopyDuelPayout).ToList();
        }
        try
        {
            foreach (DuelPayout payout in payouts)
            {
                if (string.IsNullOrWhiteSpace(payout.Recipient)) continue;
                AddPendingGrant(payout.Recipient, payout);
            }
            lock (run) run.DuelPayoutsCommitted = true;
            Save(actor, run);
            return true;
        }
        catch (Exception ex)
        {
            context.Log($"{actor.Layout.Id}: mercenary payout handoff not committed: {ex.Message}");
            return false;
        }
    }

    static Player? LivePendingGrantRecipient(string name) =>
        InGame.Keys.FirstOrDefault(p => p.Connection.PlayerSent && !p.Closed && !p.LeavingArea
            && string.Equals(CharacterName(p), name, StringComparison.OrdinalIgnoreCase));

    static bool RemovePendingGrant(string character, string id)
    {
        bool removed = false;
        CharacterSaves.ChangeModuleData(character, PendingGrantsKey, existing =>
        {
            PendingGrants box = ReadPendingGrants(existing);
            if (box.Grants.RemoveAll(g => g.Id == id) == 0) return null;
            removed = true;
            return JsonSerializer.Serialize(box);
        });
        return removed;
    }

    void DeferPendingGrant(string character, string id, Exception error)
    {
        PendingGrants logged = new();
        CharacterSaves.ChangeModuleData(character, PendingGrantsKey, existing =>
        {
            PendingGrants box = ReadPendingGrants(existing);
            DuelPayout? grant = box.Grants.FirstOrDefault(g => g.Id == id);
            if (grant is null) return null;
            grant.Attempts = Math.Min(grant.Attempts + 1, 1_000_000);
            int exponent = Math.Min(grant.Attempts - 1, 6);
            double delaySeconds = Math.Min(60, 1 << exponent);
            grant.NextAttemptUtcTicks = DateTime.UtcNow.AddSeconds(delaySeconds).Ticks;
            logged = new PendingGrants { Grants = [CopyDuelPayout(grant)] };
            return JsonSerializer.Serialize(box);
        });
        DuelPayout? failed = logged.Grants.FirstOrDefault();
        if (failed is null) return;
        // Log attempts 1, 2, 4, 8 ... only: a persistent presentation failure stays pending without flooding the log.
        if ((failed.Attempts & (failed.Attempts - 1)) == 0)
            context.Log($"{character}: mercenary grant '{failed.Log}' attempt {failed.Attempts} failed: {error.Message}");
    }

    /// <summary>
    /// Drains this live character's own durable inbox, anywhere in the world and after any number of logins. Gold is
    /// credited and its mailbox entry removed in one save transaction; an item is placed on the recipient's current
    /// instance ground (or the original reward spot when that is still their instance) and only then removed. A
    /// non-reentrant gate reserves the recipient during external work, so a ground/admission callback cannot pay the
    /// same entry twice. Failed attempts back off exponentially and are logged sparsely.
    /// </summary>
    async Task DeliverPendingMercenaryGrantsAsync(Player target)
    {
        if (!target.Connection.PlayerSent || target.Closed || target.LeavingArea) return;
        SemaphoreSlim gate = pendingGrantGates.GetValue(target, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0)) return;
        string character = CharacterName(target);
        try
        {
            for (int processed = 0; processed < 16; processed++)
            {
                if (target.Closed || target.LeavingArea || !target.Connection.PlayerSent) return;
                string? json = CharacterSaves.ModuleData(character, PendingGrantsKey);
                if (string.IsNullOrWhiteSpace(json) || json == EmptyPendingGrantsJson) return;
                PendingGrants box = ReadPendingGrants(json);
                if (box.Grants.Count == 0) return;
                long now = DateTime.UtcNow.Ticks;
                DuelPayout? grant = box.Grants.Where(g => g.NextAttemptUtcTicks == 0 || g.NextAttemptUtcTicks <= now)
                    .OrderBy(g => g.NextAttemptUtcTicks).FirstOrDefault();
                if (grant is null) return;

                if (grant.IsGold)
                {
                    uint total = 0;
                    try
                    {
                        Saves.Atomically(() =>
                        {
                            total = PersonalStashOf(target).AddGold(grant.Gold);
                            bool removed = false;
                            CharacterSaves.ChangeModuleData(character, PendingGrantsKey, existing =>
                            {
                                PendingGrants current = ReadPendingGrants(existing);
                                if (current.Grants.RemoveAll(g => g.Id == grant.Id) == 0) return null;
                                removed = true;
                                return JsonSerializer.Serialize(current);
                            });
                            if (!removed) throw new InvalidOperationException("pending grant disappeared during atomic settlement");
                        });
                    }
                    catch (Exception ex)
                    {
                        DeferPendingGrant(character, grant.Id, ex);
                        continue;
                    }
                    try
                    {
                        await Send(target, InstanceEntities.Gold(total),
                            $"0x026e {grant.Log} {grant.Gold}g (total {total})");
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                    {
                        context.Log($"{character}: mercenary grant '{grant.Log}' settled but its gold notice failed: {ex.Message}");
                    }
                    continue;
                }

                if (grant.Item is not { } item)
                {
                    RemovePendingGrant(character, grant.Id);
                    continue;
                }
                WorldItemObject? ground = null;
                uint id = 0;
                string? failure = null;
                try
                {
                    var origin = (grant.RewardX, grant.RewardY);
                    if (!string.Equals(target.Layout.Id, grant.RewardAreaId, StringComparison.OrdinalIgnoreCase)
                        || target.InstanceNumber != grant.RewardInstanceNumber)
                        origin = target.Walk.Position(AreaTime(target));
                    var rng = new Random(unchecked(grant.RewardSeed * 397
                        ^ (grant.RewardOrdinal + 1) * 7919 ^ grant.RewardLevel));
                    var dropAt = ScatterDropPosition(target, origin, rng);
                    ground = new WorldItemObject(dropAt.X, dropAt.Y, item);
                    id = target.Instance.Ground.Add(ground, target);
                    if (!RemovePendingGrant(character, grant.Id))
                        throw new InvalidOperationException("pending grant disappeared after ground placement");
                }
                catch (Exception ex) { failure = ex.Message; }
                if (failure is not null || ground is null)
                {
                    if (id == 0) DeferPendingGrant(character, grant.Id, new IOException(failure ?? "ground placement refused"));
                    continue;
                }
                // A placement hook may already have consumed the drop (the mailbox entry is settled either way).
                if (target.Instance.Ground.Get(id) is null) continue;
                try { await SendGroundItem(target, id, ground, grant.Log, justDropped: true); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                {
                    context.Log($"{character}: mercenary grant '{grant.Log}' settled but its ground notice failed: {ex.Message}");
                }
            }
        }
        finally { gate.Release(); }
    }

    async Task CompleteDuelWin(Player player, Run run, (int X, int Y) at, MercenaryDuelOutcome? outcome = null)
    {
        // The win already handed its grants to the recipients' durable inboxes. Drain them for recipients who are
        // online now; absent ones keep their entries until their own next tick in any area after login.
        if (MercenaryTables.ClassOf(run.Class) is not { } kind || MercenaryTables.BuildOf(run.Build) is not { } build) return;
        CommitDuelPayouts(player, run);
        foreach (string name in run.DuelPayouts.Select(p => p.Recipient).Distinct(StringComparer.OrdinalIgnoreCase))
            if (LivePendingGrantRecipient(name) is { Paused: false } recipient)
                await DeliverPendingMercenaryGrantsAsync(recipient);
        // Authoritative victory notification runs once when the original kill path is still in memory.
        if (outcome is not null)
        {
            try { await GameEvents.RunMercenaryDuelResolved(outcome); }
            catch (Exception ex) { context.Log($"{player.Layout.Id}: mercenary duel-resolved callback failed after payout settlement: {ex.Message}"); }
        }
        const int mercenariesTutorialCompleteLqf = 1575; // QuestStates#1904 MercenariesTutorial complete
        foreach (var member in Members(player))
        {
            if (ClientHasQuestFlag(member, MercenaryCombatStartedFlag))
            {
                try { await SetQuestFlags(member, [MercenaryCombatStartedFlag], on: false); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            }
            if (!member.Character.HasLeagueQuestFlag(mercenariesTutorialCompleteLqf))
                await SetLeagueQuestFlags(member, [mercenariesTutorialCompleteLqf]);
        }

        // Clean up encounter manager-1 inventories on the clients that were sent them (at their first talk)
        await Everyone(player, async member =>
        {
            if (!GotEncounterInventories(member)) return;
            await Send(member, InstanceInventories.RemoveInventory(MercenaryWire.EncounterGearInventoryId, InstanceMercenaries.EncounterInventoryManager),
                "0x00c1 remove encounter gear inventory");
            if (run.RucksackItems.Count > 0)
                await Send(member, InstanceInventories.RemoveInventory(MercenaryWire.EncounterRucksackInventoryId, InstanceMercenaries.EncounterInventoryManager),
                    "0x00c1 remove encounter rucksack inventory");
        });

        if (!IsDuelInitiator(player, run) || player.Closed || player.LeavingArea) return;
        if (run.ChosenOffer == DuelOfferKind.Hire)
        {
            await CompletePermanentHire(player, run, kind, build, at);
            return;
        }

        // An over-level recruit cannot follow. Leave the current follower and its inventory intact.
        if (run.ShouldRecruit && MercenaryTables.UsableBy(run.Level, player.Pools.Level))
        {
            await CompleteTemporaryRecruit(player, run, kind, build, at);
            return;
        }

        // Otherwise still spawn the allied body at the duel spot (for non-recruit completions / legacy test expectations)
        await SpawnLegacyAlliedBody(player, run, kind, build, at);
        // Mercenary.ot says these at encounter_state 5 (TakeItemRare for an Infamous one) and 6 (Banish) on the beaten body;
        // here that body died, so the line comes from the one standing in its place. A Warrant rematch or Banish parts ways.
        string evt = run.ChosenOffer == DuelOfferKind.Custom
            ? (string.IsNullOrWhiteSpace(run.CustomWinVoiceEvent) ? "Banish" : run.CustomWinVoiceEvent)
            : run.ChosenOffer == DuelOfferKind.Rematch ? "Banish" : build.Infamous ? "TakeItemRare" : "TakeItemGeneric";
        await SayVoice(player, kind, build, evt, $"duel won ({run.ChosenOffer})", run.Hired);
    }

    static MercenaryDuelOutcome? CaptureDuelOutcomeLocked(Player player, Run run, bool won)
    {
        if (run.OutcomeDispatched) return null;
        run.OutcomeDispatched = true;
        if (MercenaryTables.ClassOf(run.Class) is not { } kind || MercenaryTables.BuildOf(run.Build) is not { } build)
            return null;
        string displayName = MercenaryTables.FormatName(run.FirstNameHash32, run.SecondNameHash32) ?? build.Name;
        var mappedOffer = run.ChosenOffer switch
        {
            DuelOfferKind.TakeGearItem => MercenaryEncounterOfferKind.TakeGearItem,
            DuelOfferKind.TakeRucksack => MercenaryEncounterOfferKind.TakeRucksack,
            DuelOfferKind.Rematch => MercenaryEncounterOfferKind.Rematch,
            DuelOfferKind.Hire => MercenaryEncounterOfferKind.Hire,
            DuelOfferKind.Custom => MercenaryEncounterOfferKind.Custom,
            _ => MercenaryEncounterOfferKind.None,
        };
        return new MercenaryDuelOutcome(
            player,
            player.Layout.Id,
            kind.Row,
            build.Row,
            kind.Attribute,
            MercenaryGear.Attributes(kind),
            build.Name,
            displayName,
            run.Level,
            won,
            mappedOffer,
            run.CustomOfferId);
    }

    public sealed record PermanentHireCommit(byte Key, HiredMercenary Record, bool Fresh, bool Joins,
        IReadOnlyList<uint> OldIds, IReadOnlyList<InventoryItem> PlacedItems);

    /// <summary>
    /// Persists the chosen permanent hire in the character's roster and equipment row before any packet or callback
    /// is presented. The encounter ledger id on the roster entry makes a retry find the existing slot instead of
    /// hiring twice. The returned record is presentation state for this process only; after a reload EnterRoster
    /// already sends the saved roster and its companion.
    /// </summary>
    PermanentHireCommit? CommitPermanentHire(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build)
    {
        PermanentHireCommit? existingPresentation = run.PendingHirePresentation;
        var inv = ItemsOf(player);
        byte? assignedKey = null;
        HiredMercenary? hiredRecord = null;
        bool joins = run.HireJoinImmediately && MercenaryTables.UsableBy(run.Level, player.Pools.Level);
        bool already = false;
        IReadOnlyList<InventoryItem> placedItems = [];
        IReadOnlyList<uint> oldIds = [];

        Saves.Atomically(() =>
        {
            MutateRoster(player, roster =>
            {
                var prior = roster.Slots.Values.FirstOrDefault(m =>
                    string.Equals(m.HireLedgerId, run.PayoutLedgerId, StringComparison.Ordinal))
                    ?? roster.Slots.Values.FirstOrDefault(m => m.ClassRow == run.Class && m.BuildRow == run.Build
                        && m.Level == run.Level && m.Seed == run.Seed
                        && m.FirstNameHash32 == run.FirstNameHash32 && m.SecondNameHash32 == run.SecondNameHash32
                        && m.FlavourHash16 == run.FlavourHash16);
                if (prior is not null)
                {
                    prior.HireLedgerId = run.PayoutLedgerId;
                    assignedKey = prior.Key;
                    hiredRecord = prior;
                    already = true;
                    return;
                }
                assignedKey = FirstFreePermanentKey(roster);
                if (assignedKey is not byte key) return;
                hiredRecord = new HiredMercenary
                {
                    Key = key,
                    HireLedgerId = run.PayoutLedgerId,
                    ClassRow = run.Class,
                    BuildRow = run.Build,
                    Level = run.Level,
                    Seed = run.Seed,
                    FirstNameHash32 = run.FirstNameHash32,
                    SecondNameHash32 = run.SecondNameHash32,
                    FlavourHash16 = run.FlavourHash16,
                    Skills = run.Skills,
                    Dead = false,
                    ReviveCost = MercenaryTables.ReviveGoldCost(run.Level, build.Infamous),
                };
                roster.Slots[key] = hiredRecord;
                if (joins)
                {
                    roster.InvitedKey = key;
                    roster.InvitedBeforeTemporary = null;
                }
            });

            if (assignedKey is byte k && !already && PlayerInventories.MercenaryRowForKey(k) is byte row)
            {
                var toPlace = run.GearItems.Count > 0 ? run.GearItems : MercenaryEquipment.ToInventoryItems(run.Equipment);
                // Mark initial rolled equipment locked in place (header bit 0x0040): cannot be removed, only replaced.
                (oldIds, placedItems) = inv.ReplaceRow(row, [.. toPlace.Select(i => (i.X, i.Y, i.Item with { MercenaryLocked = true }))]);
            }
        });

        if (assignedKey is not byte slotKey || hiredRecord is null) return null;
        var commit = new PermanentHireCommit(slotKey, hiredRecord, !already, joins, oldIds, placedItems);
        lock (run)
        {
            run.HireCommitted = true;
            run.HiredKey = slotKey;
            if (!already && existingPresentation is null) run.PendingHirePresentation = commit;
        }
        Save(player, run);
        return existingPresentation ?? commit;
    }

    async Task CompletePermanentHire(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build, (int X, int Y) at)
    {
        PermanentHireCommit? commit;
        lock (run) commit = run.PendingHirePresentation;
        commit ??= CommitPermanentHire(player, run, kind, build);
        if (commit is null) return;
        var inv = ItemsOf(player);

        if (commit.Fresh)
        {
            if (PlayerInventories.MercenaryRowForKey(commit.Key) is byte mercRow)
                await Send(player, InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(mercRow), inv.NextRevision(mercRow), commit.OldIds, commit.PlacedItems),
                    $"0x0041 populate hired mercenary inventory row {mercRow} ({commit.PlacedItems.Count} items)");
            await Send(player, InstanceMercenaries.AreaInsert(commit.Record.ToWireRecord()),
                $"0x02c9 ruleset 0xa2 sub 3 insert permanent mercenary key {commit.Key}");
            if (commit.Joins)
                await Send(player, InstanceMercenaries.AreaSetInvited(commit.Key),
                    $"0x02c9 ruleset 0xa2 sub 6 invited key {commit.Key}");
        }

        if (commit.Joins)
        {
            if (!companions.TryGetValue(player, out var current) || current.Closed || current.Monster.Dead)
                await SpawnActiveCompanionIfEligible(player, LoadRoster(player), at);
            if (companions.TryGetValue(player, out var comp) && !comp.Closed)
            {
                lock (run)
                {
                    run.Hired = comp.EntityId;
                    run.PendingHirePresentation = null;
                }
                Save(player, run);
                if (commit.Fresh) await CallVoice(player, comp.EntityId, MercenaryWire.WinHireFunction, "hired");
                return;
            }
        }
        lock (run) run.PendingHirePresentation = null;
        if (commit.Fresh) await SayVoice(player, kind, build, "JoinParty", "hired to the reserve");
    }

    async Task CompleteTemporaryRecruit(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build, (int X, int Y) at)
    {
        bool isMap = MapDevices.IsMapArea(player.Layout.Hash);
        var inv = ItemsOf(player);
        HiredMercenary tempRecord = null!;
        bool hadOldTemp = false;
        IReadOnlyList<uint> oldIds = [];
        IReadOnlyList<InventoryItem> placedItems = [];

        Saves.Atomically(() =>
        {
            MutateRoster(player, roster =>
            {
                hadOldTemp = roster.Slots.ContainsKey(3);
                tempRecord = new HiredMercenary
                {
                    Key = 3,
                    ClassRow = run.Class,
                    BuildRow = run.Build,
                    Level = run.Level,
                    Seed = run.Seed,
                    FirstNameHash32 = run.FirstNameHash32,
                    SecondNameHash32 = run.SecondNameHash32,
                    FlavourHash16 = run.FlavourHash16,
                    Skills = run.Skills,
                    Dead = false,
                    ReviveCost = MercenaryTables.ReviveGoldCost(run.Level, build.Infamous),
                    // 3.29 (wiki, Mercenary: "the current area (and the next two areas during the campaign)"): the map
                    // only, or this campaign area plus two more; each new combat area spends one, at 0 the next expires it.
                    RemainingAreas = isMap ? 0 : 2,
                    TemporaryMapOnly = isMap,
                    LastAreaId = player.Layout.Id,
                    LastAreaSeed = player.Seed,
                };
                roster.Slots[3] = tempRecord;
                // Replacing one recruit with another keeps the same permanent follower in reserve.
                if (roster.InvitedKey != 3)
                    roster.InvitedBeforeTemporary = roster.InvitedKey;
                roster.InvitedKey = 3;
            });

            var toPlace = run.GearItems.Count > 0 ? run.GearItems : MercenaryEquipment.ToInventoryItems(run.Equipment);
            (oldIds, placedItems) = inv.ReplaceRow(PlayerInventories.MercenaryTemporary,
                [.. toPlace.Select(i => (i.X, i.Y, i.Item with { MercenaryLocked = true }))]);
        });

        await Send(player, InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.MercenaryTemporary),
            inv.NextRevision(PlayerInventories.MercenaryTemporary), oldIds, placedItems),
            $"0x0041 populate MercenaryTemporary ({placedItems.Count} items)");

        if (hadOldTemp)
            foreach (var pkt in InstanceMercenaries.AreaReplacePackets(tempRecord.ToWireRecord()))
                await Send(player, pkt, "0x02c9 ruleset 0xa2 replace temporary mercenary key 3 (sub 1+3)");
        else
            await Send(player, InstanceMercenaries.AreaInsert(tempRecord.ToWireRecord()),
                "0x02c9 ruleset 0xa2 sub 3 insert temporary mercenary key 3");

        var latest = LoadRoster(player);
        if (EffectiveInvitedKey(player, latest) == 3)
        {
            await Send(player, InstanceMercenaries.AreaSetInvited(3), "0x02c9 ruleset 0xa2 sub 6 invited temporary key 3");
            await SpawnActiveCompanionIfEligible(player, latest, at);
            if (companions.TryGetValue(player, out var comp))
            {
                lock (run) run.Hired = comp.EntityId;
                Save(player, run);
                await CallVoice(player, comp.EntityId, MercenaryWire.WinHireFunction, "recruited");
                return;
            }
        }

        await SpawnLegacyAlliedBody(player, run, kind, build, at);
        await CallVoice(player, run.Hired, MercenaryWire.WinHireFunction, "recruited");
    }

    async Task SpawnLegacyAlliedBody(Player player, Run run, MercenaryTables.Class kind, MercenaryTables.Build build, (int X, int Y) at)
    {
        if (Monsters.Find(kind.AlliedPath) is not { Supported: true } allied
            || States(allied, MercenaryWire.HiredStates) is not { } hired) return;
        string displayName = MercenaryTables.FormatName(run.FirstNameHash32, run.SecondNameHash32) ?? build.Name;
        var actorSkills = WithPortalOut(player, allied, run.Level,
            MercenaryActorSkills.Build(player, allied, run.Level, run.Skills, encounter: false));
        var items = run.GearItems.Count > 0 ? run.GearItems : MercenaryEquipment.ToInventoryItems(run.Equipment, startingId: 1);
        var computed = MercenaryEquipment.ComputeStats(player, kind, build, run.Level, AreaLevelOf(player), items,
            isPermanent: false, run.Skills);
        uint id = await SpawnMonster(player, allied, run.Level, MonsterRarity.Unique, at.X, at.Y, friendly: true, instanceOwned: true,
            scripted: true, ownedLooks: GearOf(kind, build, run.Level, run.Seed, run),
            mods: computed.Mods, extraStats: computed.ClientStats,
            ownedSkills: actorSkills, owned: (_, _) => { },
            ownedBaseData: _ => MercenaryWire.AlliedBaseData(player.Id),
            ownedMaximumLife: computed.MaxLife,
            ownedMaximumEnergyShield: computed.MaxEnergyShield, ownedEnergyShield: computed.MaxEnergyShield,
            shape: m => m with
            {
                Name = displayName, Team = MercenaryWire.AlliedTeam, IsMinion = true, StateMachine = hired, MercenaryBuild = build.Hash16,
                NpcFlags = 0, InteractionFlags = 1, HideMinimapIcon = true, Stats = computed.ClientStats,
            });
        if (id == 0) return;
        player.Area.Stats.Created(id, computed.ClientStats);
        if (player.Area.Monsters.TryGetValue(id, out var body)) body.States = hired;
        lock (run) run.Hired = id;
        Save(player, run);
    }

}
