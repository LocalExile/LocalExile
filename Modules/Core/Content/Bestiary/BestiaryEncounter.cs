using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// Einhar's Bestiary mission in an area instance: the red beast placed away from the packs with its minions walking in once a
/// character is close, the yellow beasts, Einhar arriving when a beast is first brought low, his net on each beast that falls
/// to 1 life (it cannot die) and its capture 1.8 s later, and Einhar leaving after the last. The mission belongs to the instance (<see cref="BestiaryRun"/> and its
/// <see cref="Live"/> part): it is placed once when the area is populated, every player in the instance sees and drives the
/// same one, and it ends with the instance, not with a player leaving. The monsters and Einhar are the instance's own.
/// </summary>
public sealed partial class BestiaryEncounter
{
    /// <summary>Einhar's monster type.</summary>
    public const string EinharType = global::Game.EinharMonsterType;

    /// <summary>The mission's quest flags (QuestFlags Ids): Seen and Received when Einhar arrives, Complete at the last
    /// capture, Failed if a mission beast is lost uncaptured. All four are session flags (SessionQuestFlags), so each
    /// player's follow the instance's mission, not their save.</summary>
    public const string SeenFlag = "EinharMissionSeen";
    public const string ReceivedFlag = "EinharMission-Received";
    public const string CompleteFlag = "EinharMission-Complete";
    public const string FailedFlag = "EinharMission-Failed";

    /// <summary>Einhar's StateMachine state that detaches his exclamation mark (his type's on_state_mission_1).</summary>
    public const string MissionState = "mission";

    /// <summary>The wave starts when a character is this close to the living red beast.</summary>
    public const int WaveNear = 50;
    /// <summary>Distance at which an engaged wild beast activates its Bestiary-mod companion daemon(s).</summary>
    const int DaemonActivateRadius = 110;
    /// <summary>How many minions walk in [capture: 20 and 24], one every <see cref="WaveGapFrames"/> frames, within
    /// <see cref="WaveRadius"/> cells of the red beast; each is magic at <see cref="WaveMagicChance"/>.</summary>
    public const int WaveMin = 20, WaveMax = 24, WaveGapFrames = 7, WaveRadius = 85;
    public const double WaveMagicChance = 0.16;
    /// <summary>Einhar arrives this far from the character towards the beast.</summary>
    public const int EinharDistance = 50;
    /// <summary>Einhar teleports once every character is farther than this from him, to within <see cref="FollowNear"/> of the
    /// nearest; nearer, idle and farther than <see cref="FollowWalk"/>, he walks there. Official capture 2026-12-10 15:37:
    /// he keeps a median 35 cells (p10 20, p90 53) from the player and teleports when 120-193 cells away [ESTIMATE: the
    /// walk's start and end, from that spread].</summary>
    public const int FollowDistance = 120, FollowNear = 30, FollowWalk = 50;
    /// <summary>Frames after the last capture before Einhar leaves.</summary>
    public const int LeaveFrames = 120;
    /// <summary>Einhar arrives when a mission beast first falls to this much of its life.</summary>
    public const int ArrivalLifePercent = 50;
    /// <summary>One frame at 30 fps.</summary>
    public const double FrameSeconds = 1.0 / 30;
    /// <summary>A mission beast cannot die (poewiki Bestiary: "Beasts cannot be killed directly in areas outside of the
    /// Menagerie"): its life stops at 1 and Einhar nets it. Official capture 2026-12-09 20:42: the harpoon, the capture and
    /// the beast's loot come 1.8 s after the net starts (323.629 → 325.446, 326.046 → 327.864) and the beast is removed
    /// 6.8 s after it (330.429, 332.846).</summary>
    public const double NetSeconds = 1.8, NetRemoveSeconds = 6.8;
    /// <summary>A beast's minimap icon (monster_minimap_icon = MinimapIcons row + 1; beast types have no MinimapIcon component):
    /// a red beast BestiaryLegendaryBeast (row 35), a yellow one BestiaryRareMonster (row 34). Stays until the netted beast
    /// is removed at <see cref="NetRemoveSeconds"/> (client 0x142191200 always shows icons 35/36 regardless of
    /// monster_hide_minimap_icon).</summary>
    // ESTIMATE: the official capture of 2026-12-10 15:37 has no monster_minimap_icon in the beast creates; how retail marks
    // them needs its video.
    public const int RedBeastIcon = 36, YellowBeastIcon = 35;
    /// <summary>The net's buffs on the beast (BuffDefinitions; official capture 2026-12-10 15:37): capture_monster_trapped when
    /// netted, capture_monster_captured and capture_monster_disappearing at the capture (+1.64-1.85 s) [ESTIMATE: source = the
    /// beast].</summary>
    public const ushort TrappedBuff = 1080, CapturedBuff = 1082, DisappearingBuff = 1083;
    /// <summary>Einhar's aura: BuffDefinitions row 1214 einhar_life_aura; the radius is not in the client data [ESTIMATE].</summary>
    public const ushort EinharAuraBuff = 1214;
    public const int EinharAuraRadius = 60;

    /// <summary>The instance's mission with what it needs to run: Einhar, the wave and the effects up.</summary>
    internal sealed class Live(BestiaryRun run, Random rng)
    {
        public readonly BestiaryRun Run = run;
        public readonly Random Rng = rng;
        public readonly object Gate = new();
        public readonly List<RedWave> Waves = [];
        public uint Einhar;
        public int EinharNpc = -1;
        public int LastTrackerCaptured = -1;
        public TaskCompletionSource? EinharArrival;
        public bool EinharArriving, EinharDialogueSent, Leaving, Left, Done, Stopped;
        public double Clock;
        public double KeptAt;
        /// <summary>Area time of Einhar's next follow walk (at most one a second). Frame-only (the follow runs in the
        /// area's frame).</summary>
        public double NextFollow;
        public double? CompletedAt;
        public bool StayAfterMission;
        public readonly List<(uint Id, double RemoveAt)> Effects = [];
        /// <summary>Netted beasts by id: when the net started (<see cref="Clock"/>), who brought it to 1 life, whether the
        /// capture was committed. Not saved: after a module reload a beast held at 1 life is netted again (ArmNet), and a
        /// captured beast still standing gets a committed net back (AdvanceNets).</summary>
        public readonly Dictionary<uint, Net> Nets = [];
        /// <summary>Companion Bestiary-mod daemon ids per wild beast, retired on capture, death, or unload.</summary>
        public readonly Dictionary<uint, List<uint>> BeastDaemons = [];
        public readonly HashSet<uint> DaemonsActivated = [];
        public double LastDaemonSweepAt;
        public WeakReference<GameArea>? Area;
    }

    internal sealed class Net(double start, uint killerId)
    {
        public readonly double Start = start;
        public readonly uint KillerId = killerId;
        public bool Committed;
    }

    internal sealed class RedWave(BestiaryTables.RedKind kind, uint beastId, (int X, int Y) cell, int seed)
    {
        public readonly BestiaryTables.RedKind Kind = kind;
        public readonly uint BeastId = beastId;
        public readonly (int X, int Y) Cell = cell;
        public readonly int Seed = seed;
        public int Attempts;
        public bool[]? Reach;
        public bool Started;
        public int Total, Done;
        public double Clock;
    }

    readonly ConditionalWeakTable<InstanceState, Live> lives = new();
    readonly ConditionalWeakTable<SpawnedMonster, Live> armed = new();
    IDisposable? monsterSpawnedHook;
    volatile bool stopped;

    void EnsureMonsterSpawnedHook()
    {
        if (stopped || Volatile.Read(ref monsterSpawnedHook) is not null) return;
        var sub = GameHooks.MonsterSpawned.Add("Bestiary", OnMonsterSpawned);
        if (Interlocked.CompareExchange(ref monsterSpawnedHook, sub, null) is not null || stopped)
            sub.Dispose();
    }

    static bool IsDaemonMonster(SpawnedMonster monster) =>
        monster.Variety?.Id is { } vid && vid.Contains("Daemon", StringComparison.OrdinalIgnoreCase);

    static void MarkDaemonUntargetable(SpawnedMonster monster)
    {
        monster.NonTargetable = true;
        monster.ProjectileUntargetable = true;
        monster.DamageImmune = true;
        monster.NonBlocking = true;
        monster.NoRewards = true;
        monster.ExcludedFromRemaining = true;
    }

    void OnMonsterSpawned(Player player, uint id, SpawnedMonster monster)
    {
        _ = id;
        if (stopped || (monster.SummonerId is null && monster.SpawnedBy is null) || !IsDaemonMonster(monster))
            return;
        if (player.Instance is not { } instance || !lives.TryGetValue(instance, out var live))
            return;
        List<uint>? roots = null;
        lock (live.Gate)
        {
            if (live.Stopped || live.BeastDaemons.Count == 0) return;
            roots = [];
            foreach (var list in live.BeastDaemons.Values) roots.AddRange(list);
        }
        if (roots.Count == 0) return;
        var subtree = CollectDaemonSubtree(player.Area, roots);
        if ((monster.SummonerId is uint s && subtree.Contains(s))
            || (monster.SpawnedBy is uint b && subtree.Contains(b)))
            MarkDaemonUntargetable(monster);
    }

    /// <summary>Drops the module's tables (module unload); the instance's monsters stay as the area's own.</summary>
    public void Clear()
    {
        stopped = true;
        Interlocked.Exchange(ref monsterSpawnedHook, null)?.Dispose();
        // An unloaded module's net must not catch a later lethal hit.
        foreach (var (body, _) in armed)
            body.OnFirstLethal = null;
        armed.Clear();
        foreach (var entry in lives)
        {
            List<uint>? orphanDaemons = null;
            GameArea? area = null;
            lock (entry.Value.Gate)
            {
                entry.Value.Stopped = true;
                if (entry.Value.BeastDaemons.Count > 0)
                {
                    orphanDaemons = [];
                    foreach (var ids in entry.Value.BeastDaemons.Values) orphanDaemons.AddRange(ids);
                    entry.Value.BeastDaemons.Clear();
                    entry.Value.DaemonsActivated.Clear();
                    entry.Value.Area?.TryGetTarget(out area);
                }
                Keep(entry.Key, entry.Value, stopping: true);
            }
            if (orphanDaemons is { Count: > 0 } && area is not null)
            {
                var inst = entry.Key;
                var roots = orphanDaemons;
                void Retire(GameArea a) => RetireDaemonSubtreeOnArea(inst, a, roots, "retired on unload");
                if (area.Driven && !area.Owned) area.Defer(Retire);
                else Retire(area);
            }
        }
        lives.Clear();
    }

    static HashSet<uint> CollectDaemonSubtree(GameArea area, IEnumerable<uint> rootIds)
    {
        var ids = new HashSet<uint>(rootIds);
        bool added = true;
        while (added)
        {
            added = false;
            foreach (var (id, m) in area.Monsters)
                if (!ids.Contains(id) && ((m.SummonerId is uint s && ids.Contains(s))
                    || (m.SpawnedBy is uint b && ids.Contains(b))))
                {
                    ids.Add(id);
                    added = true;
                }
            foreach (var (id, m) in area.DormantRoster)
                if (!ids.Contains(id) && ((m.SummonerId is uint s && ids.Contains(s))
                    || (m.SpawnedBy is uint b && ids.Contains(b))))
                {
                    ids.Add(id);
                    added = true;
                }
        }
        return ids;
    }

    static void RetireDaemonSubtreeOnArea(InstanceState instance, GameArea area, IEnumerable<uint> rootIds, string why)
    {
        foreach (uint daemonId in CollectDaemonSubtree(area, rootIds))
        {
            bool shown = area.Monsters.Remove(daemonId, out var m);
            if (shown) { m!.Dead = true; m.Life = 0; m.ActionGeneration++; }
            bool dormant = area.DormantRoster.Remove(daemonId, out var dm);
            if (dormant) { dm!.Dead = true; dm.Life = 0; dm.ActionGeneration++; }
            instance.World.MonsterOrigins.TryRemove(daemonId, out _);
            if (shown || dormant)
                area.Delta.RemoveSharedObject(daemonId, InstanceProtocol.RemoveObject(daemonId),
                    $"0x02bd Bestiary mod daemon 0x{daemonId:x} {why}");
        }
    }

    static void EnsureDaemonDescendantsUntargetable(GameArea area, Live live)
    {
        List<uint>? roots = null;
        lock (live.Gate)
        {
            if (live.BeastDaemons.Count == 0) return;
            roots = [];
            foreach (var list in live.BeastDaemons.Values) roots.AddRange(list);
        }
        if (roots.Count == 0) return;
        foreach (uint id in CollectDaemonSubtree(area, roots))
        {
            if (area.Monsters.TryGetValue(id, out var m) && IsDaemonMonster(m))
                MarkDaemonUntargetable(m);
            if (area.DormantRoster.TryGetValue(id, out var dm) && IsDaemonMonster(dm))
                MarkDaemonUntargetable(dm);
        }
    }

    Live? LiveOf(Player player)
    {
        if (stopped || player.Instance is not { } instance) return null;
        if (lives.TryGetValue(instance, out var live)) return live;
        if (Restore(player) is not { } restored) return null;
        return lives.GetValue(instance, _ => restored);
    }

    /// <summary>Whether the instance has a mission still to advance.</summary>
    public bool Has(Player player) => LiveOf(player) is { Done: false };

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static bool IsOutputFailure(Player p, Exception error) =>
        error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || (p.Closed || p.LeavingArea || p.Connection.WorldOutput.Closed || p.Connection.Ended.Task.IsCompleted)
            && error is OperationCanceledException or InvalidOperationException;

    static IEnumerable<Player> Clients(Player player) =>
        InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance) && Current(c));

    // ---- the roll ------------------------------------------------------------------------------------------------

    // Kept for compiled mods: the six-parameter entry point before nativeEncounter existed.
    public static bool Rolled(string areaId, IReadOnlyDictionary<uint, int> stats, bool isMap, Random rng, bool hardMode, int? forced) =>
        Rolled(areaId, stats, isMap, rng, hardMode, forced, nativeEncounter: false);

    /// <summary>
    /// Whether the area has Einhar's mission, matching Niko's master-mission roll (<see cref="MapSulphite"/>). CoreLeagues
    /// row 11 (Bestiary) is not rolled by <see cref="LeagueChances.Count"/> (+0xa0 set), but the area's
    /// <c>WorldAreaLeagueChances</c> row still carries its base chance (2% on normal maps, 0% on Ruthless and on boss/unique
    /// maps). Areas with no normal Bestiary chance (boss arenas, unique maps, towns/hideouts) are never eligible. On eligible
    /// maps, <c>MapBestiaryLeague</c> forces a spawn; otherwise the area's base chance (0 when
    /// <c>MapExtraContentHasNoBaseChanceToSpawn</c> is set or in Ruthless) is scaled by <c>MapLeagueBaseChancePlusPctFinal</c>,
    /// added to <c>MapLeagueContentAdditionalChancePct</c> and <c>MapMasterMissionEinharPctChance</c>, and scaled by
    /// <c>MapMasterMissionEinharChancePlusPct</c>. <c>Game_LEAGUE_CHANCES=Bestiary=N</c> sets the test chance on eligible areas.
    /// </summary>
    public static bool Rolled(string areaId, IReadOnlyDictionary<uint, int> stats, bool isMap, Random rng, bool hardMode = false, int? forced = null, bool nativeEncounter = false)
    {
        int S(uint stat) => stats.GetValueOrDefault(stat);
        if (BestiaryTables.LeagueRow < 0
            || S(Stat.MapDisableMissions) != 0
            // A Mirage does not copy Einhar's mission (poewiki Mirage).
            || S(Stat.MapIsDjinnRecreatedArea) != 0
            || (S(Stat.MapDisableLeagues) & (1 << BestiaryTables.LeagueRow)) != 0
            || S(Stat.AtlasKeystoneNoExtraContent) != 0
            || S(Stat.MapNukeEverything) != 0
            || S(Stat.MapAreaUnderlevelled) != 0)
            return false;
        if (nativeEncounter && BestiaryTables.ForcesEncounter(stats)) return true;
        int normalChance = LeagueChances.Current.ChanceOf(areaId, BestiaryTables.LeagueRow, alternate: false).Chance;
        if (normalChance <= 0) return false;
        long chance;
        if (forced is int test) chance = test;
        else
        {
            if (!isMap) return false;
            if (BestiaryTables.ForcesEncounter(stats)) return true;
            int baseChance = S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0
                ? 0
                : (hardMode ? LeagueChances.Current.ChanceOf(areaId, BestiaryTables.LeagueRow, alternate: true).Chance : normalChance);
            chance = baseChance * Math.Max(0L, 100L + S(Stat.MapLeagueBaseChancePlusPctFinal)) / 100
                + S(Stat.MapLeagueContentAdditionalChancePct)
                + S(Stat.MapMasterMissionEinharPctChance);
            chance = Math.Max(0L, chance) * Math.Max(0L, 100L + S(Stat.MapMasterMissionEinharChancePlusPct)) / 100;
        }
        chance = Math.Clamp(chance, 0L, 100L);
        return chance >= 1 && (chance >= 100 || rng.Next(100) < chance);
    }

    /// <summary>The test chance <c>Game_LEAGUE_CHANCES</c> gives the Bestiary row, as <see cref="LeagueChances"/> reads it for the
    /// rows it rolls.</summary>
    public static int? ForcedChance(string? setting) => LeagueChances.Forced(setting, "Bestiary");

    // ---- the area ------------------------------------------------------------------------------------------------

    /// <summary>A new instance's monsters are placed: the roll says whether it has a mission, and the level's mission row decides
    /// the red beast and the yellow beasts, each at a spot of its own, reachable from where the character arrives.</summary>
    public async Task Place(AreaPopulated area)
    {
        var player = area.Player;
        if (stopped) return;
        var layout = player.Layout;
        var stats = AreaLeagueStats(player);
        bool nativeEncounter = layout.Id == "MapWorldsTropicalIslandUnique"
            && MapRunOf(player)?.ContentData?.ContainsKey("atlas.anomalyLqf") == true
            && BestiaryTables.ForcesEncounter(stats);
        if (!nativeEncounter && !AllowsRandomLeagueEncounters(player)) return;
        if (player.Instance is not { } instance || layout.Walkable is null) return;
        if (LiveOf(player) is not null) return;
        EnsureMonsterSpawnedHook();
        var rng = new Random(area.Seed ^ 0x42657374);
        bool isMap = nativeEncounter || MapDevices.IsMapArea(layout.Hash);
        bool hardMode = LeagueFor(player).HardMode;
        int? forced = ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES"));
        // Retail Act 2 Einhar intro is in The Riverways (1_2_7; QuestStates 1074/1076/1079); also cover The Old Fields
        // (1_2_2) so players taking either exit from The Forest Encampment trigger the intro until EinharMissionComplete.
        bool guaranteedIntro = !isMap && layout.Id is "1_2_7" or "1_2_2"
            && !player.Character.LeagueQuestFlags.Contains(Quests.League.EinharMissionComplete);
        bool campaignRoll = !isMap && !IsNonCombatHub(player) && BestiaryTables.LeagueRow >= 0
            && LeagueChances.Current.ChanceOf(layout.Id, BestiaryTables.LeagueRow, alternate: hardMode).Chance is > 0 and var campChance
            && (campChance >= 100 || rng.Next(100) < campChance);
        if (!guaranteedIntro && !campaignRoll && !Rolled(layout.Id, stats, isMap, rng, hardMode, forced, nativeEncounter)) return;
        if (guaranteedIntro && !player.Character.LeagueQuestFlags.Contains(Quests.League.EinharMissionReceived))
            await SetLeagueQuestFlags(player, [Quests.League.EinharMissionReceived]);
        if (BestiaryTables.PlanFor(layout.Id, area.Level, rng, stats) is not { } plan) return;
        var taken = area.Taken.ToList();
        (int X, int Y)? Spot()
        {
            if (AreaPopulation.EncounterSpot(area, taken, rng) is not { } at) return null;
            taken.Add(at);
            return at;
        }
        var run = new BestiaryRun { MissionId = plan.Mission.Id, Level = area.Level };
        var live = new Live(run, rng)
        {
            StayAfterMission = stats.GetValueOrDefault(Stat.MapEinharIgnoresMissionCompletion) > 0,
            Area = new WeakReference<GameArea>(player.Area),
        };
        // A real map's saved area stats already include the opener's Atlas bonuses.
        var mapSources = MapRunOf(player) is not null && instance.KeptAreaStats is { Count: > 0 } mapStats
            ? mapStats : stats;
        int additional = mapSources.GetValueOrDefault(Stat.MapBestiaryBeastsXAdditionalModifiers);
        int preserve = mapSources.GetValueOrDefault(Stat.MapBeastPctChanceToNotBeConsumed);
        int rageStacks = Math.Clamp(mapSources.GetValueOrDefault(Stat.MapBestiaryBeastHasXBestialRage), 0, 100);
        var rageMods = DeadlyPrey.BeastMods(rageStacks);
        MonsterModSet? BeastMods(MonsterCatalog.Variety variety, MonsterRarity rarity, string family, bool red)
        {
            int bestiaryCount = rarity == MonsterRarity.Unique
                ? (red ? Math.Max(0, additional) : 0)
                : (red ? 2 + Math.Max(0, additional) : 1);
            if (bestiaryCount <= 0 && (!red || preserve <= 0)) return null;
            var catalog = ItemsFor(player).Mods;
            var extra = new List<ModCatalog.Mod>();
            // Each family tag has six equally weighted Bestiary modifiers. Roll without replacement.
            if (bestiaryCount > 0)
            {
                var pool = BestiaryTables.FamilyMods(family).Select(catalog.Row).OfType<ModCatalog.Mod>()
                    .Where(m => m.Level <= area.Level).ToArray();
                rng.Shuffle(pool);
                extra.AddRange(pool.Take(bestiaryCount));
            }
            // The Atlas stat grants the modifier. Its own value determines the altar roll.
            // The client lists four fixed tiers but no tier weights [ESTIMATE].
            if (red && preserve > 0 && rng.Next(100) < preserve
                && catalog.ById($"BeastChanceToNotBeConsumed{rng.Next(1, 5)}") is { } mod) extra.Add(mod);
            if (extra.Count == 0) return null;
            var rolled = MonsterModsFor(player, variety, area.Level, rarity, null, alone: true);
            return MonsterModRolls.Create([.. rolled.Mods, .. extra.Select(m => m.Roll(ModSection.Explicit, rng))],
                rolled.NameWords, rarity, area.Level);
        }
        async Task Spawn(ushort row, MonsterRarity rarity, (int X, int Y) at, bool red)
        {
            if (Monsters.All[row] is not { Supported: true } variety) return;
            var mods = BestiaryTables.CaptureOf(row) is { } capture
                ? BeastMods(variety, rarity, capture.Family, red) : null;
            uint id = await SpawnMonster(player, variety, area.Level, rarity, at.X, at.Y, bulk: true, mods: mods, extraMods: rageMods,
                extraStats: [(Stat.MonsterMinimapIcon, red ? RedBeastIcon : YellowBeastIcon)]);
            if (id != 0 && (player.Area.Monsters.TryGetValue(id, out var body)
                || player.Area.DormantRoster.TryGetValue(id, out body)))
            {
                run.Add(id, body, red);
                ArmNet(player.Area, live, id, body);
                if (rageStacks > 0) player.Area.Buffs.Set(id, new(2426, id, Stacks: (ushort)rageStacks));
            }
        }
        foreach (var red in plan.Reds)
            if (Spot() is { } at)
            {
                int before = run.Total;
                await Spawn(red.Row, red.Unique ? MonsterRarity.Unique : MonsterRarity.Rare, at, red: true);
                if (run.Total > before && run.Beasts[^1].Body is SpawnedMonster body && red.Minions.Count > 0)
                    live.Waves.Add(new(red, run.Beasts[^1].Id, at, rng.Next()));
            }
        for (int i = 0; i < plan.Yellow; i++)
            if (Spot() is { } at)
                await Spawn(BestiaryTables.Draw(plan.YellowPool, rng), MonsterRarity.Rare, at, red: false);
        if (run.Total == 0) return;
        if (guaranteedIntro) run.TryArrive();
        if (stopped) return;
        lives.AddOrUpdate(instance, live);
        Keep(instance, live);
        int placedRed = run.Beasts.Count(b => b.Red), placedYellow = run.Beasts.Count(b => !b.Red);
        Console.WriteLine($"[bestiary] {layout.Id}: mission {plan.Mission.Id}, {run.Total} beast(s) ({placedRed} red, {placedYellow} yellow), level {area.Level}: "
            + string.Join(", ", run.Beasts.Select(b => $"0x{b.Id:x}{(b.Red ? " red" : "")}")));
    }

    // ---- the players ---------------------------------------------------------------------------------------------

    /// <summary>A player entered (the first time, again by portal or after death, or as a second party member): their mission
    /// flags and <c>S→C 0x015f</c> HUD tracker follow the instance's mission. The monsters, Einhar among them, are the
    /// instance's own and come with the join.</summary>
    public async Task Entered(Player player)
    {
        var run = LiveOf(player)?.Run;
        if (run is not null)
        {
            EnsureMonsterSpawnedHook();
            DeadlyPrey.Enter(player);
            await SyncTracker(player, run);
            if (Current(player))
                try { await BestiaryAltar.SendProgressSynced(player); }
                catch (Exception ex) when (IsOutputFailure(player, ex)) { }
        }
        await SyncFlags(player, run);
    }

    /// <summary>A player leaves: the session flags and tracker clear with them, the mission stays with the instance.</summary>
    public async Task Leaving(Player player)
    {
        var live = LiveOf(player);
        if (player.Instance is { } instance && live is not null) Keep(instance, live);
        if (live is not null)
        {
            DeadlyPrey.Leave(player);
            await SyncTracker(player, null);
        }
        await SyncFlags(player, null);
    }

    /// <summary>Sends the full <c>S→C 0x015f</c> Einhar tracker registration (matching retail's 5-entry master-NPC batch
    /// gated by <c>EinharMission-Received/Complete/Failed</c>), or clears it with an empty batch on exit.</summary>
    static async Task SyncTracker(Player player, BestiaryRun? run)
    {
        if (player.Closed || !player.Connection.PlayerSent || BestiaryTables.EinharNpcRow == 0) return;
        if (run is null)
        {
            await Send(player, InstanceTimers.NonQuestTrackerRecord(BestiaryTables.EinharNpcRow,
                InstanceTimers.TrackerKind.MasterNpc, []), "0x015f clear Bestiary mission tracker");
            return;
        }
        if (BestiaryTables.EinharReceivedFlagRow1Based == 0 || BestiaryTables.KillBeastsStringRow1Based == 0) return;
        int captured = run.Captured, total = run.Total;
        var entries = new List<InstanceTimers.TrackerEntry>(5);
        if (BestiaryTables.EinharFailedFlagRow1Based != 0 && BestiaryTables.MissionFailedStringRow1Based != 0)
        {
            entries.Add(InstanceTimers.TrackerEntry.ForFlag(0, BestiaryTables.EinharFailedFlagRow1Based, BestiaryTables.MissionFailedStringRow1Based));
            entries.Add(InstanceTimers.TrackerEntry.ForFlag(1, BestiaryTables.EinharFailedFlagRow1Based, 0));
        }
        if (BestiaryTables.EinharCompleteFlagRow1Based != 0 && BestiaryTables.MissionCompleteStringRow1Based != 0)
        {
            entries.Add(InstanceTimers.TrackerEntry.ForFlag(0, BestiaryTables.EinharCompleteFlagRow1Based, BestiaryTables.MissionCompleteStringRow1Based));
            entries.Add(InstanceTimers.TrackerEntry.ForFlag(1, BestiaryTables.EinharCompleteFlagRow1Based, 0));
        }
        // Each numeric argument uses format 0. Format 1 displays an unwanted plus sign before the total.
        bool scored = (captured > 0 || run.Received) && BestiaryTables.KillBeastsScoreStringRow1Based != 0;
        entries.Add(InstanceTimers.TrackerEntry.ForFlag(0, BestiaryTables.EinharReceivedFlagRow1Based,
            scored ? BestiaryTables.KillBeastsScoreStringRow1Based : BestiaryTables.KillBeastsStringRow1Based,
            scored ? [(0, captured), (0, total)] : null));
        await Send(player, InstanceTimers.NonQuestTrackerRecord(BestiaryTables.EinharNpcRow,
            InstanceTimers.TrackerKind.MasterNpc, entries),
            $"0x015f Bestiary mission tracker ({captured}/{total})");
    }

    /// <summary>Pushes an incremental single-entry <c>S→C 0x015f</c> beast-capture counter update to every player in the
    /// instance (matching retail's 18-byte score update on capture).</summary>
    static async Task UpdateTrackerProgress(Player player, Live live)
    {
        if (BestiaryTables.EinharNpcRow == 0 || BestiaryTables.EinharReceivedFlagRow1Based == 0
            || BestiaryTables.KillBeastsScoreStringRow1Based == 0) return;
        int captured, total;
        lock (live.Gate)
        {
            if (live.Stopped) return;
            captured = live.Run.Captured;
            total = live.Run.Total;
            if (captured <= live.LastTrackerCaptured) return;
            live.LastTrackerCaptured = captured;
        }
        foreach (var peer in Clients(player))
            try
            {
                await Send(peer, InstanceTimers.NonQuestTrackerRecord(BestiaryTables.EinharNpcRow,
                    InstanceTimers.TrackerKind.MasterNpc,
                    [InstanceTimers.TrackerEntry.ForFlag(0, BestiaryTables.EinharReceivedFlagRow1Based,
                        BestiaryTables.KillBeastsScoreStringRow1Based, [(0, captured), (0, total)])]),
                    $"0x015f Bestiary tracker progress ({captured}/{total})");
            }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
    }

    static async Task SyncFlags(Player player, BestiaryRun? run)
    {
        bool seen = run?.Received == true, received = run?.Received == true, complete = run?.Complete == true, failed = run?.Failed == true;
        foreach (var (flag, on) in new[] { (SeenFlag, seen), (ReceivedFlag, received), (CompleteFlag, complete), (FailedFlag, failed) })
            if (ClientHasQuestFlag(player, flag) != on) await SetQuestFlags(player, [flag], on);
    }

    static async Task SetFlagsForAll(Player player, BestiaryRun run)
    {
        foreach (var peer in Clients(player)) await SyncFlags(peer, run);
    }

    // ---- the tick ------------------------------------------------------------------------------------------------

    /// <summary>One tick of the mission, by the connection that steps the area's monsters: takes down spent effects, brings
    /// Einhar when a beast is low, makes him follow, walks the red beast's minions in, and sends Einhar away after the last
    /// capture.</summary>
    public async Task Advance(Player player, double seconds)
    {
        if (LiveOf(player) is not { Done: false } live || !IsMonsterRunner(player) || !Current(player)) return;
        EnsureMonsterSpawnedHook();
        lock (live.Gate)
        {
            if (live.Stopped) return;
            live.Clock += seconds;
            live.Area = new WeakReference<GameArea>(player.Area);
        }
        if (live.Clock - live.KeptAt >= 1) Keep(player.Instance, live);
        var run = live.Run;
        await ExpireEffects(player, live);
        // Nets keep their clock after Einhar leaves: the last beast is removed 6.8 s after its net, Einhar leaves 4 s after its capture.
        await AdvanceNets(player, live);
        if (live.Left)
        {
            await RetireAllBeastDaemonsAsync(player, live, "mission ended");
            lock (live.Gate)
                if (!live.EinharArriving && live.Effects.Count == 0
                    && live.Nets.Count == 0 && live.BeastDaemons.Count == 0)
                    live.Done = true;
            return;
        }
        if (live.Clock - live.LastDaemonSweepAt >= 1.0)
        {
            live.LastDaemonSweepAt = live.Clock;
            EnsureDaemonDescendantsUntargetable(player.Area, live);
        }
        double now = AreaTime(player);
        if (run.Received && live.Einhar == 0 && !live.EinharArriving)
        {
            var playerPos = player.Walk.Position(now);
            var toward = run.Beasts
                .Where(b => !b.Captured && player.Area.Monsters.TryGetValue(b.Id, out var bm) && !bm.Dead && bm.Life > 0)
                .Select(b => player.Area.Monsters[b.Id].Walk.Position(now))
                .DefaultIfEmpty(playerPos)
                .MinBy(p => Distance(playerPos, p));
            await ArriveEinhar(player, live, toward);
        }
        // A real death whose kill output has not run yet can still be captured; despawns never award beasts.
        bool lostBeast = false;
        foreach (var beast in run.Beasts)
            if (beast.Captured)
            {
                await RetireBeastDaemonsAsync(player, live, beast.Id, "beast captured");
            }
            else
            {
                if (player.Area.Monsters.GetValueOrDefault(beast.Id) is { } body)
                {
                    if (!ReferenceEquals(beast.Body, body)) run.Bind(beast.Id, body);
                    ArmNet(player.Area, live, beast.Id, body);
                    if ((body.Dead || body.Life == 0) && !body.NoRewards)
                    {
                        await RetireBeastDaemonsAsync(player, live, beast.Id, "beast died");
                        BestiaryRun.Capture? capture;
                        lock (live.Gate)
                        {
                            if (live.Stopped) return;
                            capture = run.Kill(body);
                            if (capture is { } accepted)
                            {
                                if (accepted.Last) live.CompletedAt ??= live.Clock;
                                Keep(player.Instance, live);
                            }
                        }
                        if (capture is { } acceptedCapture)
                            CreditCapture(player, live, acceptedCapture, body.Walk.Position(now));
                        await Taken(player, live, capture, body.Walk.Position(now));
                    }
                    else if ((body.Dead || body.Life == 0) && body.NoRewards)
                    {
                        await RetireBeastDaemonsAsync(player, live, beast.Id, "beast despawned");
                        lostBeast = true;
                    }
                    else
                    {
                        bool netted;
                        lock (live.Gate) netted = live.Nets.ContainsKey(beast.Id);
                        if (netted)
                        {
                            await RetireBeastDaemonsAsync(player, live, beast.Id, "beast netted");
                        }
                        else
                        {
                            var beastPos = body.Walk.Position(now);
                            if (ShouldActivateBeastDaemons(player, live, beast.Id, body, beastPos, now))
                                await SpawnBeastDaemonsAsync(player, live, beast.Id, body, beastPos);
                            if (body.MaxLife > 0
                                && (ulong)body.Life * 100 <= (ulong)body.MaxLife * ArrivalLifePercent
                                && run.TryArrive())
                                await ArriveEinhar(player, live, beastPos);
                        }
                    }
                }
                else if (!player.Area.DormantRoster.ContainsKey(beast.Id))
                {
                    await RetireBeastDaemonsAsync(player, live, beast.Id, "beast lost");
                    if (run.Received) lostBeast = true;
                }
            }
        if (lostBeast && run.MarkFailed())
        {
            lock (live.Gate)
            {
                live.CompletedAt ??= live.Clock;
                Keep(player.Instance, live);
            }
            await SetFlagsForAll(player, run);
        }
        double? completedAt;
        lock (live.Gate) completedAt = live.CompletedAt;
        if (completedAt is { } completed && (!live.StayAfterMission || run.Failed) && live.Clock - completed >= LeaveFrames * FrameSeconds)
        {
            await Leave(player, live);
            return;
        }
        await FollowEinhar(player, live, now);
        SyncEinharAura(player, live, now);
        if (completedAt is not null) return;
        foreach (var wave in live.Waves)
        {
            MonsterRarity rarity;
            (int X, int Y) cell;
            ushort row;
            lock (live.Gate)
            {
                if (live.Stopped) return;
                if (player.Area.Monsters.GetValueOrDefault(wave.BeastId) is not { Dead: false, Life: > 0 }) continue;
                if (!wave.Started)
                {
                    if (!Clients(player).Any(c => Distance(c.Walk.Position(now), wave.Cell) <= WaveNear)) continue;
                    wave.Total = new Random(wave.Seed).Next(WaveMin, WaveMax + 1);
                    wave.Started = true;
                    wave.Clock = live.Clock;
                    continue;
                }
                if (wave.Done >= wave.Total || live.Clock - wave.Clock < WaveGapFrames * FrameSeconds) continue;
                wave.Reach ??= AreaPopulation.Reachable(player.Layout.GridW, player.Layout.GridH, player.Layout.Walkable!, wave.Cell);
                wave.Clock = live.Clock;
                var random = new Random(unchecked(wave.Seed + wave.Attempts++ * 1566083941));
                double angle = random.NextDouble() * 2 * Math.PI, dist = random.NextDouble() * WaveRadius;
                rarity = random.NextDouble() < WaveMagicChance ? MonsterRarity.Magic : MonsterRarity.Normal;
                var layout = player.Layout;
                cell = layout.Near(((int)Math.Round(wave.Cell.X + dist * Math.Cos(angle)), (int)Math.Round(wave.Cell.Y + dist * Math.Sin(angle))));
                if (!layout.WalkableFor(cell.X, cell.Y, 0) || wave.Reach is { } reach && !reach[cell.Y * layout.GridW + cell.X]) continue;
                row = BestiaryTables.Draw(wave.Kind.Minions, random);
                // Reserve before asynchronous presentation, so unloading cannot replay a dispatched wave member.
                wave.Done++;
                Keep(player.Instance, live);
            }
            if (Monsters.All[row] is { Supported: true } minion)
                await SpawnMonster(player, minion, run.Level, rarity, cell.X, cell.Y, alone: false, bulk: true);
        }
    }

    static double Distance((int X, int Y) a, (int X, int Y) b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    /// <summary>Boon of the First Ones (BuffDefinitions einhar_life_aura, poewiki "Einhar, Beastmaster"): regenerate 5% of
    /// life per second, 3% of damage leeched as life, recover 5% of life on kill, for allies near Einhar.</summary>
    public static readonly PlayerMinions.Aura EinharAura = new("EinharLifeAura", EinharAuraBuff, EinharAuraRadius,
        [(Stat.LifeRegenerationRatePerMinutePct, 300), (Stat.LifeLeechFromAnyDamagePermyriad, 300), (Stat.RecoverPctMaximumLifeOnKill, 5)]);

    /// <summary>Einhar's kit (poewiki "Einhar, Beastmaster": ranged projectiles, and on a cooldown a volley of crossbow bolts
    /// and bombs), from his GrantedEffects: his shot (MeleeEinhar) first, his snipe, the bomb (EinharGrenadeMortar, lobbed,
    /// with the damage of its SpellNovaEinharGrenade burst, which the allied mortar's landing area deals), and the volley
    /// (EinharMultishot, an empty action: it releases its EinharCurveProjectile bolts, one per curve row). Without a minimum
    /// range: an ally's kit is chosen against the player's distance, not the target's. Empty when a piece is missing, and
    /// he keeps his single shot.</summary>
    public static IReadOnlyList<MonsterKitSkill> EinharKit(Player player, MonsterCatalog.Variety einhar, byte level)
    {
        var catalog = SkillsFor(player);
        var all = BossKits.KitFromEffects(player, einhar, level, einhar.GrantedEffects ?? []);
        MonsterKitSkill? Of(string id) => all.FirstOrDefault(k => catalog.EffectId(k.Effect) == id);
        int curves = all.Count(k => catalog.EffectId(k.Effect)?.StartsWith("EinharCurveProjectile", StringComparison.Ordinal) == true);
        if (Of("MeleeEinhar") is not { } shot || Of("EinharSnipe") is not { } snipe
            || Of("EinharGrenadeMortar") is not { Attack.Projectile: { } bomb } mortar || Of("SpellNovaEinharGrenade") is not { } burst
            || Of("EinharMultishot") is not { } volley || Of("EinharCurveProjectile1") is not { Attack.Projectile: { } bolt } curve)
            return [];
        MonsterKitSkill[] kit =
        [
            shot,
            snipe,
            mortar with { MinRange = 0, Attack = mortar.Attack with { Damage = burst.Attack.Damage, Projectile = bomb with { MinimumRange = 0 } } },
            volley with { Attack = volley.Attack with { Ranged = true, Range = curve.Attack.Range, Projectile = bolt with { Count = Math.Max(1, curves) } } },
        ];
        int recovery = AreaLeagueStats(player).GetValueOrDefault(Stat.MapEinharCooldownRecoveryRatePlusPct);
        return [.. kit.Select((k, i) => k with
        {
            CooldownSeconds = k.CooldownSeconds / Math.Max(0.01, 1 + recovery / 100.0),
            Attack = k.Attack with { SkillId = (ushort)(0x4000 + i) },
        })];
    }

    /// <summary>Keeps Einhar's aura zone on him while he stands in the area; <see cref="Leave"/> clears it.</summary>
    static void SyncEinharAura(Player player, Live live, double now)
    {
        uint id;
        lock (live.Gate) id = live.Einhar;
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var einhar) || einhar.Dead) return;
        SyncAllyNpcAura(player, id, einhar, EinharAura, now);
    }

    /// <summary>Einhar follows: idle with no enemy his AI would fight near the runner (MinionTargetLocked, the AI's own pick;
    /// a netted beast is none) and the nearest living character farther than <see cref="FollowWalk"/>, he walks to within
    /// <see cref="FollowNear"/> of them (the capture's walk and the client's 0x01ab Move 0x2909, as the shrine allies);
    /// once every living character is farther than <see cref="FollowDistance"/> he teleports there, a disappear effect at
    /// each end first. His cell is where his walk puts him now. In the area's frame (<see cref="Live.NextFollow"/> too).</summary>
    async Task FollowEinhar(Player player, Live live, double now)
    {
        uint id;
        lock (live.Gate) id = live.Einhar;
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var einhar) || einhar.Dead) return;
        var from = einhar.Walk.Position(now);
        var clients = Clients(player).Where(c => c.PlayerLife > 0).ToList();
        if (clients.Count == 0) return;
        var target = clients.MinBy(c => Distance(c.Walk.Position(now), from))!;
        var (x, y) = target.Walk.Position(now);
        double apart = Distance((x, y), from);
        double towards = Math.Atan2(from.Y - y, from.X - x);
        var layout = player.Layout;
        var near = layout.Near(((int)Math.Round(x + FollowNear * Math.Cos(towards)), (int)Math.Round(y + FollowNear * Math.Sin(towards))));
        if (!layout.WalkableFor(near.X, near.Y, 0)) return;
        if (apart <= FollowDistance)
        {
            // Within reach he walks after them, once he stands idle with no fight near him (the AI has his fights).
            if (apart <= FollowWalk || now < live.NextFollow || einhar.Busy(now) || einhar.Walk.Moving(now)
                || player.Minions.Attacks.ContainsKey(id)
                || global::Game.MinionTargetLocked(player, id, einhar, from, player.Walk.Position(now), now) is { Monster.DamageImmune: false }) return;
            live.NextFollow = now + 1;
            einhar.Walk.Order(near.X, near.Y, now);
            einhar.LastTarget = null;
            await global::Game.SendWorldRecord(player, id,
                InstanceProtocol.ActionStarted(id, from.X, from.Y, near.X, near.Y, 0x2909, 0xffff, player.MonsterOrderFlags),
                $"0x01ab Einhar 0x{id:x} follows from ({from.X}, {from.Y}) to ({near.X}, {near.Y})",
                still: () => !player.Closed && !player.LeavingArea && player.Area.Monsters.GetValueOrDefault(id) == einhar && !einhar.Dead);
            return;
        }
        await SendEffect(player, live, BestiaryEffects.TeleportBody(near, live.Rng.NextDouble() * 2 * Math.PI, id),
            BestiaryEffects.EffectLifeFrames, "teleport to");
        await SendEffect(player, live, BestiaryEffects.TeleportBody(from, live.Rng.NextDouble() * 2 * Math.PI, id),
            BestiaryEffects.EffectLifeFrames, "teleport from");
        if (live.Left) return;
        einhar.Walk.Teleport(near.X, near.Y, now);
        await SendWorldRecord(player, id, InstanceProtocol.Teleport(id, near.X, near.Y, worldZ: InstanceProtocol.FollowTerrainZ),
            $"0x01b7 Einhar teleports to ({near.X}, {near.Y})");
    }

    // ---- the net ------------------------------------------------------------------------------------------------

    /// <summary>Arms a mission beast once (it replaces a Final Gasp arming: a beast never dies before its capture): the first
    /// damage that would kill it, of any kind, leaves it at 1 life and starts Einhar's net (<see cref="Netted"/>). A beast
    /// found held at 1 life with no net (a module reload mid-net) is netted again.</summary>
    void ArmNet(GameArea area, Live live, uint id, SpawnedMonster body)
    {
        if (body.Dead || body.Life == 0 || armed.TryGetValue(body, out var armedFor) && ReferenceEquals(armedFor, live)) return;
        armed.AddOrUpdate(body, live);
        lock (live.Gate)
            if (live.Nets.ContainsKey(id)) return;
        if (body.DamageImmune && body.Life <= 1) Netted(area, live, id, body);
        else body.OnFirstLethal = m => Netted(area, live, id, m);
    }

    // In the area's frame, under the hit's lock (TakeDamageLocked's OnFirstLethal): the beast is at 1 life already. It is
    // held where it stands, damage-immune, until the capture.
    static void Netted(GameArea area, Live live, uint id, SpawnedMonster m)
    {
        double now = area.Time;
        uint killer = m.LastHitBy is { Closed: false, LeavingArea: false } by && ReferenceEquals(by.Area, area) ? by.Id : 0;
        m.DamageImmune = true;
        global::Game.NotifyConduitTargetChanged(m, now);
        m.ScriptHeld = true;
        m.EntranceGrace = true;
        var at = m.Walk.Position(now);
        m.Walk.Order(at.X, at.Y, now);
        m.LastTarget = null;
        m.BusyUntil = double.PositiveInfinity;
        m.ActionGeneration++;
        area.Buffs.Set(id, new(TrappedBuff, id));
        lock (live.Gate)
        {
            live.Nets.TryAdd(id, new Net(live.Clock, killer));
            if (live.BeastDaemons.TryGetValue(id, out var daemons))
                foreach (uint did in daemons)
                    if (area.Monsters.TryGetValue(did, out var dm))
                    {
                        dm.ScriptHeld = true;
                        dm.BusyUntil = double.PositiveInfinity;
                        dm.ActionGeneration++;
                    }
        }
        Console.WriteLine($"[bestiary] {m.Label} 0x{id:x} netted at 1 life");
    }

    static bool AnyInstancePlayerNear(Player runner, (int X, int Y) pos, double now, int radius)
    {
        if (Current(runner) && Distance(runner.Walk.Position(now), pos) <= radius) return true;
        if (runner.Instance is not { } instance) return false;
        var peers = instance.PlayersExcept(runner.Id);
        for (int i = 0; i < peers.Length; i++)
        {
            var peer = peers[i];
            if (Current(peer) && Distance(peer.Walk.Position(now), pos) <= radius) return true;
        }
        return false;
    }

    static bool ShouldActivateBeastDaemons(
        Player player, Live live, uint beastId, SpawnedMonster body, (int X, int Y) pos, double now)
    {
        lock (live.Gate)
            if (live.Stopped || live.DaemonsActivated.Contains(beastId) || live.Nets.ContainsKey(beastId))
                return false;
        if (!body.Aggro && body.Life >= body.MaxLife
            && !AnyInstancePlayerNear(player, pos, now, DaemonActivateRadius))
            return false;
        lock (live.Gate)
        {
            if (live.Stopped || live.Nets.ContainsKey(beastId)) return false;
            return live.DaemonsActivated.Add(beastId);
        }
    }

    static GameArea ResolveLiveArea(Player player, Live live) =>
        live.Area is { } areaRef && areaRef.TryGetTarget(out var liveArea) ? liveArea : player.Area;

    static Player? LivePlayerInArea(Player preferred, InstanceState instance, GameArea area)
    {
        if (!preferred.Closed && !preferred.LeavingArea && ReferenceEquals(preferred.Area, area)
            && !Program.OutputEnded(preferred))
            return preferred;
        foreach (var peer in instance.InGamePlayers())
            if (!peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area)
                && !Program.OutputEnded(peer))
                return peer;
        return null;
    }

    async Task SpawnBeastDaemonsAsync(
        Player player, Live live, uint beastId, SpawnedMonster body, (int X, int Y) pos)
    {
        var daemons = BestiaryTables.DaemonsForBeast(body);
        if (daemons.Count == 0 || player.Instance is not { } startInstance) return;
        var startArea = ResolveLiveArea(player, live);
        foreach (string path in daemons)
        {
            var recipient = LivePlayerInArea(player, startInstance, startArea);
            if (recipient is null) return;
            if (Monsters.Find(path) is not { Supported: true } variety) continue;
            var kit = BossKits.KitFromEffects(recipient, variety, live.Run.Level, variety.GrantedEffects ?? []);
            bool SpawnCurrent()
            {
                if (stopped || body.Dead || body.Life == 0 || !ReferenceEquals(recipient.Area, startArea))
                    return false;
                lock (live.Gate)
                    return !live.Stopped && !live.Left && !live.Nets.ContainsKey(beastId)
                        && live.Run.Beasts.FirstOrDefault(b => b.Id == beastId)?.Captured == false;
            }
            uint daemonId = await SpawnMonster(recipient, variety, live.Run.Level, MonsterRarity.Normal, pos.X, pos.Y,
                bulk: true, nonBlocking: true,
                owned: (_, d) =>
                {
                    d.NoRewards = true;
                    d.ExcludedFromRemaining = true;
                    d.DamageImmune = true;
                    d.NonBlocking = true;
                    d.NonTargetable = true;
                    d.ProjectileUntargetable = true;
                    d.SummonerId = beastId;
                    d.SpawnedBy = beastId;
                    d.Aggro = true;
                },
                ownedCurrent: SpawnCurrent,
                ownedKit: kit.Count > 0 ? kit : null);
            if (daemonId == 0) continue;
            bool retireNow;
            lock (live.Gate)
            {
                retireNow = stopped || live.Stopped || live.Left || body.Dead || body.Life == 0
                    || live.Nets.ContainsKey(beastId)
                    || live.Run.Beasts.FirstOrDefault(b => b.Id == beastId)?.Captured != false;
                if (!retireNow)
                {
                    if (!live.BeastDaemons.TryGetValue(beastId, out var list))
                        live.BeastDaemons[beastId] = list = [];
                    list.Add(daemonId);
                }
            }
            if (retireNow)
                await RetireDaemonAsync(
                    startInstance, startArea, recipient, daemonId, "beast already captured/stopped");
        }
    }

    static async Task RetireBeastDaemonsAsync(Player player, Live live, uint beastId, string why)
    {
        if (player.Instance is not { } startInstance) return;
        var startArea = ResolveLiveArea(player, live);
        List<uint>? ids = null;
        lock (live.Gate)
        {
            if (live.BeastDaemons.Remove(beastId, out var list) && list.Count > 0)
                ids = list;
        }
        if (ids is null) return;
        if (startArea.Driven && !startArea.Owned)
        {
            startArea.Defer(a => RetireDaemonSubtreeOnArea(startInstance, a, ids, why));
            return;
        }
        foreach (uint daemonId in CollectDaemonSubtree(startArea, ids))
            await RetireDaemonAsync(startInstance, startArea, player, daemonId, why);
    }

    static async Task RetireAllBeastDaemonsAsync(Player player, Live live, string why)
    {
        if (player.Instance is not { } startInstance) return;
        var startArea = ResolveLiveArea(player, live);
        List<uint>? ids = null;
        lock (live.Gate)
        {
            if (live.BeastDaemons.Count == 0) return;
            ids = [];
            foreach (var list in live.BeastDaemons.Values) ids.AddRange(list);
            live.BeastDaemons.Clear();
        }
        if (ids.Count == 0) return;
        if (startArea.Driven && !startArea.Owned)
        {
            startArea.Defer(a => RetireDaemonSubtreeOnArea(startInstance, a, ids, why));
            return;
        }
        foreach (uint daemonId in CollectDaemonSubtree(startArea, ids))
            await RetireDaemonAsync(startInstance, startArea, player, daemonId, why);
    }

    static async Task RetireDaemonAsync(
        InstanceState instance, GameArea area, Player preferred, uint daemonId, string why)
    {
        if (area.Driven && !area.Owned)
        {
            area.Defer(a => RetireDaemonSubtreeOnArea(instance, a, [daemonId], why));
            return;
        }
        bool shown = area.Monsters.Remove(daemonId, out var m);
        bool dormant = area.DormantRoster.Remove(daemonId, out var dm);
        if (shown) { m!.Dead = true; m.Life = 0; m.ActionGeneration++; }
        if (dormant) { dm!.Dead = true; dm.Life = 0; dm.ActionGeneration++; }
        instance.World.MonsterOrigins.TryRemove(daemonId, out _);
        if (!shown && !dormant) return;

        var recipient = LivePlayerInArea(preferred, instance, area);
        if (recipient is not null)
        {
            try
            {
                if (await TrySendWorldRemoval(recipient, daemonId,
                    $"0x02bd Bestiary mod daemon 0x{daemonId:x} retired ({why})"))
                    return;
            }
            catch (Exception ex) when (IsOutputFailure(recipient, ex)) { }
        }
        if (area.Driven && !area.Owned)
            area.Defer(a => a.Delta.RemoveSharedObject(daemonId, InstanceProtocol.RemoveObject(daemonId),
                $"0x02bd Bestiary mod daemon 0x{daemonId:x} retired ({why})"));
        else
            area.Delta.RemoveSharedObject(daemonId, InstanceProtocol.RemoveObject(daemonId),
                $"0x02bd Bestiary mod daemon 0x{daemonId:x} retired ({why})");
    }

    /// <summary>The nets' clock: at <see cref="NetSeconds"/> the beast's kill commit (loot, experience, the capture and its
    /// harpoon through <see cref="Killed"/>) without a death on the clients, at <see cref="NetRemoveSeconds"/> its removal.</summary>
    async Task AdvanceNets(Player player, Live live)
    {
        List<(uint Id, Net Net, bool Remove)> due = [];
        lock (live.Gate)
        {
            // A reload between a capture and its removal lost the net: the body, dead without a death shown, still stands.
            foreach (var beast in live.Run.Beasts)
                if (beast.Captured && player.Area.Monsters.GetValueOrDefault(beast.Id) is { Dead: true, DamageImmune: true })
                    live.Nets.TryAdd(beast.Id, new Net(live.Clock - NetSeconds, 0) { Committed = true });
            foreach (var (id, net) in live.Nets)
                if (!net.Committed && live.Clock - net.Start >= NetSeconds) { net.Committed = true; due.Add((id, net, false)); }
                else if (net.Committed && live.Clock - net.Start >= NetRemoveSeconds) due.Add((id, net, true));
            foreach (var (id, _, remove) in due)
                if (remove) live.Nets.Remove(id);
        }
        foreach (var (id, net, remove) in due)
            if (remove) await RemoveNetted(player, id);
            else await CommitNet(player, id, net.KillerId);
    }

    // The same commit a lethal hit reaches (lethal state captured, life 0, MonsterKilled), as Final Gasp's end, except the
    // clients get no life 0: the official beast never plays a death, it stays netted until it is removed.
    // shortcut: the capture is always the netting player's own kill (their on-kill effects), even when a minion, totem, trap
    // or DoT netted it; Final Gasp's owned-kill marks would fix that if retail shows otherwise.
    static async Task CommitNet(Player runner, uint id, uint killerId)
    {
        var area = runner.Area;
        if (area.Monsters.GetValueOrDefault(id) is not { Dead: false } m) return;
        var killer = killerId == 0 ? runner : Clients(runner).FirstOrDefault(c => c.Id == killerId && ReferenceEquals(c.Area, area)) ?? runner;
        using (global::Game.ProjectileMutation(killer))
        {
            if (!global::Game.CurrentGameWork || m.Dead || area.Monsters.GetValueOrDefault(id) != m) return;
            global::Game.CaptureLethalStateLocked(killer, m);
            m.Life = 0;
            m.Aggro = false;
            m.Dead = true;
            // Captured alive in the net: never usable as a corpse and not deleted early before RemoveNetted at 6.8 s.
            m.CorpseConsumed = true;
            // Nor does it die: no death skills or grounds.
            m.DeathSkillsTriggered = true;
            m.ActionGeneration++;
            global::Game.CleanupDeadMonsterLocked(area, id, m);
            global::Game.CollectVaalSoulAtDeathLocked(killer, m);
        }
        global::Game.SetStats(killer, id, [(Stat.HideMiniLifeBar, 1)]);
        area.Buffs.Set(id, new(CapturedBuff, id));
        area.Buffs.Set(id, new(DisappearingBuff, id));
        Console.WriteLine($"[bestiary] {m.Label} 0x{id:x} captured by the net");
        await global::Game.MonsterKilled(killer, id, m, byHit: false);
    }

    static async Task RemoveNetted(Player player, uint id)
    {
        var area = player.Area;
        if (area.Monsters.GetValueOrDefault(id) is not { Dead: true } m) return;
        area.Monsters.Remove(id);
        player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
        player.ReleaseCorpseBody(id, m);
        foreach (var peer in player.Frames.Players()) peer.ReleaseCorpseBody(id, m);
        await SendWorldRemoval(player, id, $"0x02bd monster 0x{id:x} ({m.Label}) taken by Einhar's net");
    }

    // ---- the kills -----------------------------------------------------------------------------------------------

    internal static void Drops(DropRoll roll)
    {
        if (roll.Monster.VarietyId != "Metadata/Monsters/LeagueBestiary/GemFrogBestiary"
            || roll.Monster.Rarity != MonsterRarity.Rare
            || ItemsFor(roll.Player).Find("Metadata/Items/Amulets/Talismans/TalismanGemFrog") is not { Supported: true } type
            || roll.Monster.Level < type.DropLevel) return;
        var rng = AreaRng(roll.Player);
        // shortcut: the source is known; tune the rate when a retail capture sample is published.
        if (rng.NextDouble() >= 0.05) return;
        var item = ItemCatalog.Create(type) with
        {
            ItemLevel = (byte)Math.Clamp(roll.Monster.Level + ItemDrops.ItemLevelBonus(MonsterRarity.Rare), 1, 100),
        };
        roll.Made.Add(RollsFor(roll.Player).Roll(item, ItemRarity.Rare, rng) with { Identified = false });
    }

    /// <summary>A kill (<see cref="GameEvents.Kill"/>, the character's or a minion's): a mission beast taken is captured, with
    /// the loot, experience and flask charges the kill already gave. The messages go after the kill's commit.</summary>
    public void Killed(KillContext kill)
    {
        if (kill.Monster.NoRewards || LiveOf(kill.Player) is not { Done: false } live) return;
        BestiaryRun.Capture capture;
        lock (live.Gate)
        {
            if (live.Stopped) return;
            live.Run.Bind(kill.Monster.ObjectId, kill.Monster);
            if (live.Run.Kill(kill.Monster) is not { } accepted) return;
            capture = accepted;
            if (capture.Last) live.CompletedAt ??= live.Clock;
            DeadlyPrey.Grant(kill.Player);
            Keep(kill.Player.Instance, live);
        }
        CreditCapture(kill.Player, live, capture, kill.At);
        kill.Later(() => Taken(kill.Player, live, capture, kill.At));
    }

    /// <summary>One capture, however the beast was taken: Einhar's arrival on the first, the harpoon, and on the last the
    /// Complete flag for everyone in the instance and Einhar's mission-complete dialogue.</summary>
    async Task Taken(Player player, Live live, BestiaryRun.Capture? taken, (int X, int Y) cell)
    {
        if (taken is not { } capture || live.Stopped) return;
        await RetireBeastDaemonsAsync(player, live, capture.Beast.Id, "beast captured");
        if (capture.First) await ArriveEinhar(player, live, cell);
        await SendEffect(player, live, BestiaryEffects.HarpoonBody(cell, live.Rng.NextDouble() * 2 * Math.PI), BestiaryEffects.HarpoonLifeFrames, "harpoon");
        // Unlock the Menagerie on first capture, and mark Einhar's mission complete (for Hideout Einhar) on the last capture.
        bool firstMissionComplete = false;
        foreach (var peer in Clients(player))
        {
            var missing = new List<int>();
            bool menagerieDisabled = capture.Last && GameEvents.IsMenagerieDisabled(peer);
            lock (peer.Character.LeagueQuestFlags)
            {
                // MenagerieUnlocked (409) is normally granted by Einhar's NPCTalk rows 1560/1572/1593, except below
                // when menagerieDisabled is true on the final capture.
                if (capture.Beast.Red
                    && !peer.Character.LeagueQuestFlags.Contains(Quests.League.EinharCapturedRedBeast))
                    missing.Add(Quests.League.EinharCapturedRedBeast);
                if (capture.Last && !peer.Character.LeagueQuestFlags.Contains(Quests.League.EinharMissionComplete))
                {
                    missing.Add(Quests.League.EinharMissionComplete);
                    firstMissionComplete = true;
                }
                if (menagerieDisabled)
                {
                    if (!peer.Character.LeagueQuestFlags.Contains(Quests.League.MenagerieUnlocked))
                        missing.Add(Quests.League.MenagerieUnlocked);
                    if (!peer.Character.LeagueQuestFlags.Contains(Quests.League.VisitedMenagerie))
                        missing.Add(Quests.League.VisitedMenagerie);
                    if (!peer.Character.LeagueQuestFlags.Contains(Quests.League.EinharUsedBloodAltar))
                        missing.Add(Quests.League.EinharUsedBloodAltar);
                }
            }
            if (missing.Count > 0)
                await SetLeagueQuestFlags(peer, missing);
        }
        uint einharId;
        Task? pendingArrival;
        lock (live.Gate)
        {
            if (live.Stopped) return;
            einharId = live.Einhar;
            pendingArrival = einharId == 0 ? live.EinharArrival?.Task : null;
        }
        if (pendingArrival is not null)
        {
            await pendingArrival;
            lock (live.Gate)
            {
                if (live.Stopped) return;
                einharId = live.Einhar;
            }
        }
        if (capture.Last)
        {
            await SetFlagsForAll(player, live.Run);
            lock (live.Gate) { if (live.Stopped) return; }
            if (firstMissionComplete && BestiaryTables.EinharFirstMissionCompleteVoice is ushort firstRow)
                await SayEinhar(player, einharId, [firstRow], "first mission complete", delayMs: 300);
            else
                await SayEinhar(player, einharId, BestiaryTables.EinharMissionEndVoices,
                    "mission complete", delayMs: 300);
            lock (live.Gate) { if (live.Stopped) return; }
            await SendCompleteDialogue(player, live);
            lock (live.Gate) { if (!live.Stopped) live.CompletedAt ??= live.Clock; }
            return;
        }
        await SayEinhar(player, einharId,
            capture.Beast.Red ? BestiaryTables.EinharRedCaptureVoices : BestiaryTables.EinharCaptureVoices,
            capture.Beast.Red ? "red capture" : "capture", delayMs: 300);
        lock (live.Gate) { if (live.Stopped) return; }
        await UpdateTrackerProgress(player, live);
    }

    /// <summary>Sends a random Einhar <c>NPCTextAudio</c> line (<c>0x01c7</c>) with a fresh packet buffer per party member.</summary>
    static async Task SayEinhar(Player player, uint entityId, IReadOnlyList<ushort> rows, string what, uint delayMs = 0)
    {
        if (rows.Count == 0 || BestiaryTables.EinharNpcRow == 0) return;
        ushort row = rows[Random.Shared.Next(rows.Count)];
        foreach (var peer in Clients(player))
            try
            {
                await Send(peer, InstanceNpcs.TextAudio(entityId, BestiaryTables.EinharNpcRow, row, delayMs),
                    $"0x01c7 Einhar {what} (row {row})");
            }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
    }

    static void CreditCapture(Player player, Live live, BestiaryRun.Capture capture, (int X, int Y) cell)
    {
        if (capture.Beast.Body is not SpawnedMonster { Variety: { } variety, NoRewards: false } monster
            || BestiaryTables.CaptureOf((ushort)variety.Row) is not { } definition) return;
        string owner = MapRunOf(player)?.Owner ?? CharacterName(player);
        string key = live.Run.Key + "/" + capture.Beast.Id;
        int duplication = MapModsOf(player)?.Get(Stat.MapDuplicateCapturedBeastsChancePct) ?? 0;
        var random = AreaRng(player);
        var clients = Clients(player).ToArray();
        var host = clients.FirstOrDefault(peer => Saves.SaveNames.Equals(CharacterName(peer), owner));
        // A stale/missing map owner (left, disconnected, or a reused run) must not orphan the capture: the capturer is
        // the fallback host and is credited outright, while their nearby party members still roll the party share chance.
        var creditedHost = host ?? player;
        var party = creditedHost;
        int shareChance = (int)Math.Round((PartyFactorsOf(party, cell).Quantity - 1.0) * 100);
        var recipients = clients.Where(peer => ReferenceEquals(peer, creditedHost)
            || party.PartyId != 0 && peer.PartyId == party.PartyId && Distance(peer.Walk.Position(AreaTime(peer)), cell) <= 250).ToArray();
        var eligible = new List<(Player Peer, int Copies)>();
        foreach (var peer in recipients)
        {
            bool own = ReferenceEquals(peer, creditedHost);
            if (!own && random.Next(100) >= shareChance) continue;
            int copies = random.Next(100) < duplication ? 2 : 1;
            if (GameEvents.BestiaryCapture.Any)
            {
                var ctx = new BestiaryCaptureContext(peer, monster, variety.Id, (ushort)variety.Row,
                    definition.Row, monster.Level, capture.Beast.Red, monster.Rarity, cell, key, copies, own);
                GameEvents.RunBestiaryCapture(ctx);
                if (ctx.SuppressMenagerie) continue;
            }
            eligible.Add((peer, copies));
        }
        if (eligible.Count == 0) return;
        var updates = new List<(Player Peer, IReadOnlyList<BestiaryCaptures.Beast> Added, IReadOnlyList<BestiaryCaptures.Beast> Evicted, bool NewSpecies)>();
        Saves.Atomically(() =>
        {
            foreach (var (peer, copies) in eligible)
            {
                var account = WorldOf(PlayerOf(peer)).AccountData;
                var credited = BestiaryCaptures.Credit(account, key, definition, monster, capture.Beast.Red, copies, out var evicted);
                if (credited.Count > 0)
                {
                    bool newSpecies = BestiaryCaptures.RememberSpecies(peer, credited.Concat(evicted));
                    updates.Add((peer, credited, evicted, newSpecies));
                    Console.WriteLine($"[bestiary] captured {variety.Id} for {CharacterName(peer)}: {credited.Count} copy/copies, source={key}");
                }
            }
            return true;
        });
        if (updates.Count > 0) _ = PushCapturedAsync(updates);
    }

    static async Task PushCapturedAsync(List<(Player Peer, IReadOnlyList<BestiaryCaptures.Beast> Added, IReadOnlyList<BestiaryCaptures.Beast> Evicted, bool NewSpecies)> updates)
    {
        foreach (var (peer, added, evicted, newSpecies) in updates)
        {
            try { await BestiaryAltar.Captured(peer, added, evicted, newSpecies); }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
        }
    }

    static async Task SendCompleteDialogue(Player player, Live live)
    {
        uint id;
        int npc;
        lock (live.Gate)
        {
            if (live.Stopped || live.Left || live.Leaving || live.Einhar == 0
                || live.EinharNpc < 0 || live.EinharDialogueSent)
                return;
            live.EinharDialogueSent = true;
            id = live.Einhar;
            npc = live.EinharNpc;
        }
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { HasDialogue = true } };
        await SendWorldRecord(player, id, InstanceNpcs.DialogueAvailability(id, (byte)npc, true),
            "0x02bc Einhar NPC dialogue available (mission complete)");
    }

    // ---- Einhar --------------------------------------------------------------------------------------------------

    /// <summary>Sends a ServerEffect create at an instance object id and remembers it for its removal after its life. A
    /// presentation object nothing later depends on: its producer does not wait for the birth.</summary>
    async Task SendEffect(Player player, Live live, byte[] body, int lifeFrames, string what)
    {
        uint id = player.Instance.World.NewMonsterId();
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BestiaryEffects.EffectType), body);
        double removeAt;
        lock (live.Gate)
        {
            if (live.Stopped) return;
            removeAt = live.Clock + lifeFrames * FrameSeconds;
            live.Effects.Add((id, removeAt));
        }
        if (!await SendWorldCreate(player, id, () => create, $"0x02bb create {what} (ServerEffect)", awaitBirth: false))
            lock (live.Gate) live.Effects.RemoveAll(e => e.Id == id);
    }

    static async Task ExpireEffects(Player player, Live live)
    {
        List<(uint Id, double RemoveAt)> due;
        lock (live.Gate)
        {
            due = [.. live.Effects.Where(e => live.Clock >= e.RemoveAt)];
            live.Effects.RemoveAll(e => live.Clock >= e.RemoveAt);
        }
        foreach (var (id, _) in due) await SendWorldRemoval(player, id, $"0x02bd effect 0x{id:x} removed");
    }

    /// <summary>Einhar arrives <see cref="EinharDistance"/> cells from the nearest character towards the beast, a disappear
    /// effect at his cell first. Everyone in the instance has the mission received now (the flag goes through the game's own
    /// setter, which keeps the character's other flags). He is the instance's own allied fighter: he fights beside the
    /// characters, and his state says the mission is on, which takes the exclamation mark off him.</summary>
    async Task ArriveEinhar(Player player, Live live, (int X, int Y) towards)
    {
        TaskCompletionSource? arrival;
        Task? existingArrival = null;
        lock (live.Gate)
        {
            if (live.Left || live.Stopped || live.Einhar != 0) return;
            if (live.EinharArriving)
            {
                existingArrival = live.EinharArrival?.Task;
                arrival = null;
            }
            else
            {
                live.EinharArriving = true;
                arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);
                live.EinharArrival = arrival;
            }
        }
        if (existingArrival is not null)
        {
            await existingArrival;
            return;
        }
        if (arrival is null) return;
        try
        {
            await SetFlagsForAll(player, live.Run);
            lock (live.Gate) { if (live.Stopped) return; }
            if (live.Run.Captured == 0 && !live.Run.Complete)
            {
                await UpdateTrackerProgress(player, live);
                lock (live.Gate) { if (live.Stopped) return; }
            }
            if (Monsters.Find(EinharType) is not { Supported: true } einhar)
            {
                Console.WriteLine($"[bestiary] {EinharType} cannot be written; Einhar does not come");
                return;
            }
            var layout = player.Layout;
            double now = AreaTime(player);
            var (px, py) = Clients(player).Select(c => c.Walk.Position(now)).DefaultIfEmpty(player.Walk.Position(now))
                .MinBy(p => Distance(p, towards));
            double angle = Math.Atan2(towards.Y - py, towards.X - px);
            var cell = layout.Near(((int)Math.Round(px + EinharDistance * Math.Cos(angle)), (int)Math.Round(py + EinharDistance * Math.Sin(angle))));
            if (!layout.WalkableFor(cell.X, cell.Y, 0)) cell = (px, py);
            // Start Einhar with mission = 1 in 0x02bb itself so Einhar.ot's create_state_mission_0 never runs
            // AddAttachedOffset('Metadata/Effects/Quest/orangeexclamationmark.ao', root, ...) against his rig (invalid bone "root").
            uint id = await SpawnMonster(player, einhar, live.Run.Level, MonsterRarity.Normal, cell.X, cell.Y, friendly: true, instanceOwned: true,
                owned: (_, m) => { m.AlliedFighter = true; m.Aggro = true; },
                shape: obj => obj.StateMachine is { } states ? obj with { StateMachine = states.Set(MissionState, 1) } : obj,
                ownedKit: EinharKit(player, einhar, live.Run.Level));
            if (id == 0) return;
            int npc = einhar.ComponentsOrBase.ToList().IndexOf("NPC");
            int npcComponent = npc >= 0 ? npc : BestiaryEffects.NpcComponent;
            bool left;
            lock (live.Gate)
            {
                left = live.Left || live.Stopped;
                if (!left)
                {
                    live.Einhar = id;
                    live.EinharNpc = npcComponent;
                }
            }
            if (left)
            {
                if (player.Area.Monsters.Remove(id, out var orphaned)) { orphaned.Dead = true; orphaned.Life = 0; orphaned.ActionGeneration++; }
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
                await SendWorldRemoval(player, id, $"Einhar 0x{id:x} removed");
                return;
            }
            if (live.Left || live.Stopped) return;
            await SendEffect(player, live, BestiaryEffects.ArriveBody(cell, live.Rng.NextDouble() * 2 * Math.PI), BestiaryEffects.EffectLifeFrames, "einhar arrives");
            await SayEinhar(player, id, BestiaryTables.EinharArriveVoices, "arrives");
            if (live.Run.Complete)
            {
                lock (live.Gate) { if (!live.Stopped) live.CompletedAt ??= live.Clock; }
                await SendCompleteDialogue(player, live);
            }
        }
        finally
        {
            lock (live.Gate)
            {
                live.EinharArriving = false;
                if (ReferenceEquals(live.EinharArrival, arrival))
                    live.EinharArrival = null;
            }
            arrival.TrySetResult();
        }
    }

    /// <summary>Einhar leaves when the mission ends: a disappear effect at his cell and his removal on the same tick.
    /// The spawned monsters stay, as part of the area.</summary>
    async Task Leave(Player player, Live live)
    {
        uint id;
        lock (live.Gate)
        {
            if (live.Stopped || live.Left || live.Leaving) return;
            live.Leaving = true;
            id = live.Einhar;
        }
        try
        {
            await RetireAllBeastDaemonsAsync(player, live, "Einhar left");
            if (id == 0)
            {
                lock (live.Gate) { if (!live.Stopped) live.Left = true; }
                return;
            }
            ClearCompanionSharedAuras(player, id);
            foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player).Distinct())
            {
                if (member.Closed || member.LeavingArea || !EndNpcTalk(member, id)) continue;
                try
                {
                    await Send(member, InstanceNpcs.Talk(0),
                        $"0x0084 close dialogue for departing Einhar 0x{id:x}");
                }
                catch (Exception ex) when (IsOutputFailure(member, ex)) { }
                lock (live.Gate) { if (live.Stopped) return; }
            }
            var recipient = LiveAreaPlayer(player, player.Instance) ?? player;
            var at = player.Area.Monsters.TryGetValue(id, out var body)
                ? body.Walk.Position(AreaTime(recipient))
                : recipient.Walk.Position(AreaTime(recipient));
            try
            {
                await SendEffect(recipient, live, BestiaryEffects.LeaveBody(at, id),
                    BestiaryEffects.EffectLifeFrames, "einhar leaves");
            }
            catch (Exception ex) when (IsOutputFailure(recipient, ex)) { }
            lock (live.Gate)
            {
                if (live.Stopped) return;
                live.Left = true;
                live.Einhar = 0;
            }
            int miIdx = -1;
            if (player.Area.Monsters.TryGetValue(id, out var existing) && existing.Variety is { } ev)
                miIdx = ev.ComponentsOrBase.ToList().IndexOf("MinimapIcon");
            if (player.Area.Monsters.Remove(id, out var einhar))
            {
                einhar.Dead = true;
                einhar.Life = 0;
                einhar.ActionGeneration++;
            }
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            recipient = LiveAreaPlayer(recipient, player.Instance) ?? recipient;
            if (miIdx >= 0)
            {
                try
                {
                    await SendWorldRecord(recipient, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx),
                        $"0x02bc hide Einhar 0x{id:x} minimap icon");
                }
                catch (Exception ex) when (IsOutputFailure(recipient, ex)) { }
            }
            recipient = LiveAreaPlayer(recipient, player.Instance) ?? recipient;
            try
            {
                await SendWorldRemoval(recipient, id, $"0x02bd Einhar 0x{id:x} removed on departure");
            }
            catch (Exception ex) when (IsOutputFailure(recipient, ex)) { }
        }
        finally
        {
            lock (live.Gate) live.Leaving = false;
        }
    }
}
