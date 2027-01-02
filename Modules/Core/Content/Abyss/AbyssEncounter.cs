using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Abyss;

/// <summary>
/// An instance's Abyss: the pit, the cracks, the arms' monsters, the wave and the reward chest. The plan (the 125-unit
/// lattice, up to three arms of 13-16 pieces turning on the captured chain, a family's monsters, the wave, the chest) is
/// made once when the area is populated and belongs to the instance, not to a player: every client of the instance sees and
/// drives the same encounter, one who enters later is given the area's objects as the others have them, and nothing is torn
/// down when a player leaves. The area's tick (the instance's monster runner) creates each piece as a player comes near and
/// runs it: a kill beside an arm starts it closing from its far end, each closing piece brings its share of the 25 arm
/// monsters, the pit opens once every arm is closed and those monsters are dead, the wave comes out of it, and its death
/// raises the plinth and the chest. Times are the tick's game seconds (the captures count 30 frames to the second).
/// </summary>
public sealed partial class AbyssEncounter
{
    static readonly string[] AbyssSpawnChanceInputs = ["base_chance", "increased", "add_league", "add_abyss"];
    static readonly string[] AbyssPackChanceInputs = ["pack_size", "per_2_pack"];

    static int ComputeAbyssSpawnChance(long baseChance, long increased, long addLeague, long addAbyss)
    {
        decimal scaled = decimal.Truncate((decimal)baseChance * Math.Max(0, 100L + increased) / 100);
        int code = (int)Math.Clamp(scaled + addLeague + addAbyss, 0, 10000);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.Of("wave18_abyss_spawn_chance_live", code, AbyssSpawnChanceInputs,
            [baseChance, increased, addLeague, addAbyss]);
        return (int)Math.Clamp(value, 0, 10000);
    }

    static readonly LootConstant TroveJewelRareChance = new("abyss.trove.jewel_rare_chance_pct", 65);
    static readonly LootConstant EliteQuantity = new("abyss.elite.item_quantity_pct", 50);
    static readonly LootConstant EliteExperience = new("abyss.elite.experience_pct", 50);

    public enum Stage { Arms, Wave, Reward, Over }

    public sealed class Piece
    {
        public uint Id;
        public byte State = AbyssTables.CrackOpen;
    }

    public sealed class Arm
    {
        public required int Dir;
        public required List<(int X, int Y)> Cells;
        public required List<(string Shape, int Rotation, int Mirror)> Shapes;
        public List<Piece> Pieces = [];
        public double? StartedAt;
        public Soul? HostSoul;
        /// <summary>This arm has used its one chance at the per-soul increase
        /// (<see cref="State.SoulIncrease"/>).</summary>
        public bool SoulsScaled;
        /// <summary>When the pit-side piece starts closing: the pit opening + 1 frame [capture 5/5].</summary>
        public double? AdjacentAt;
    }

    /// <summary>One arm monster: the arm and the closing step that brings it, and its type.</summary>
    public sealed class Slot
    {
        public required int Arm;
        public required int Closing;
        public required string Path;
        public bool Spawned;
        public bool ExtraSoulSpawn;
    }

    public sealed record Plan((int X, int Y) PitLattice, string PitShape, int PitRotation, string Family, List<Arm> Arms,
        List<Slot> Slots, List<(string Path, bool Elite)> Wave, string? Chest);

    public sealed class State
    {
        public Stage Stage = Stage.Arms;
        public required Plan Plan;
        public required byte Level;
        [JsonIgnore] public Random Random = new();
        /// <summary>One tick or one click at a time.</summary>
        [JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);
        /// <summary>The area the objects are in: a kept instance generated again has none of them (<see cref="Sync"/>).</summary>
        [JsonIgnore] public GameArea? Area;
        public uint Pit;
        public byte PitState = AbyssTables.PitClosed;
        /// <summary>The pit's walk cell: what its create, the wave, the plinth, the chest and the drop stand on.</summary>
        public (int X, int Y) PitCell;
        /// <summary>The cells the pit's own ground reaches: the arm monsters and the wave stand on them.</summary>
        [JsonIgnore] public bool[]? PitReach;
        [JsonIgnore] public bool PitReachKnown;
        [JsonIgnore] public List<Arm> Arms => Plan.Arms;
        [JsonIgnore] public List<Slot> Slots => Plan.Slots;
        public List<uint> ArmMonsters = [];
        public List<uint> WaveMonsters = [];
        /// <summary>The wave monsters whose spawn was tried (one the server cannot create is skipped).</summary>
        public int WaveSpawned;
        public uint Plinth;
        public uint Chest;
        public double Now;
        public double StageAt;
        public bool PlinthUp;
        public bool ChestReady;
        public bool ChestOpened;
        /// <summary>Kills since the last tick (a kill can come from any client's connection; the tick applies them).
        /// Kept as the old coordinate queue for compiled mods; this encounter consumes <see cref="HostKills"/>.</summary>
        [JsonIgnore] public readonly ConcurrentQueue<(int X, int Y)> Kills = new();
        /// <summary>Host kills with their monster identity and inherited soul (3.29 arm/pit inheritance).</summary>
        [JsonIgnore] internal readonly ConcurrentQueue<HostKill> HostKills = new();
        public bool Final = true;
        public uint Crystal, DepthEntrance;
        public bool CrystalShattered;
        [JsonIgnore] public bool DepthGatePublished;
        public ulong DepthInstance;
        public string DepthArea = "AbyssLeagueBoss";
        public bool Consort, Spire;
        /// <summary>The natural Depths roll (<see cref="OpensDepths"/>): 0 not rolled, 1 no, 2 the Depths open.</summary>
        public byte NaturalDepths;
        public int MonsterIncrease, SoulIncrease, Souls, Seed, ExperienceIncrease;
        public bool PathRolled, MagicPath, MagicPit;
        public List<Body> Bodies = [];
        /// <summary>Experience bonuses by monster id from <see cref="Bodies"/>, read by the experience event on any connection.</summary>
        [JsonIgnore] public readonly ConcurrentDictionary<uint, int> ExperienceBonuses = new();
        [JsonIgnore] public double SavedAt;
        [JsonIgnore] public long SavedVersion;
        [JsonIgnore] public string Snapshot = "";
    }

    public sealed record Soul(MonsterRarity Rarity, ushort[] Affixes);
    public readonly record struct HostKill((int X, int Y) At, uint Id, Soul? Soul);
    public sealed record Body(uint Id, string Path, int X, int Y, bool Wave, bool Elite = false);

    /// <summary>GameEvents.Experience: a slain elite gives <see cref="EliteExperience"/>% more (3.29.2, ESTIMATED amount).</summary>
    public void OnExperience(ExperienceGain gain)
    {
        uint id = gain.Monster.ObjectId;
        var states = AllOf(gain.Player);
        if (states.Count == 0) return;
        // Runs per kill in every area: a plain loop, no capturing lambda.
        lock (states)
            for (int i = 0; i < states.Count; i++)
                if (states[i].ExperienceBonuses.TryGetValue(id, out int bonus))
                {
                    gain.Experience = (uint)Math.Clamp(Math.Round(gain.Experience * (1 + bonus / 100.0)), 0, uint.MaxValue);
                    break;
                }
    }

    static void TrackExperience(State state, uint id, bool elite)
    {
        if (elite || state.ExperienceIncrease != 0)
            state.ExperienceBonuses[id] = state.ExperienceIncrease + (elite ? (int)EliteExperience.Value : 0);
    }
    const string SaveKey = "Abyss.Pits", CrystalKey = "Abyss.Crystals", ReturnKey = "Abyss.Return";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    readonly ConditionalWeakTable<InstanceState, List<State>> _states = new();
    readonly ConditionalWeakTable<InstanceState, StrongBox<bool>> _envOn = new();
    readonly ConditionalWeakTable<InstanceState, StrongBox<bool>> _returnGateReconciled = new();

    /// <summary>The module's unload: the encounters go with it (the objects stay in their areas).</summary>
    public void Clear()
    {
        _states.Clear();
        _envOn.Clear();
        _returnGateReconciled.Clear();
    }

    public IReadOnlyList<State> AllOf(Player player)
    {
        if (player.Instance is not { } instance) return [];
        return _states.GetValue(instance, _ =>
        {
            var saved = instance.ContentState.TryGetValue(SaveKey, out var text) ? JsonSerializer.Deserialize<List<State>>(text, Json) ?? [] : [];
            foreach (var state in saved)
            {
                state.Random = new Random(state.Seed);
                state.Area = player.Area;
                Rebind(player, state);
                // A save from before SoulsScaled: an arm with a host soul or an extra soul slot has had its increase.
                for (int a = 0; a < state.Arms.Count; a++)
                    state.Arms[a].SoulsScaled |= state.Arms[a].HostSoul is not null
                        || state.Slots.Exists(slot => slot.Arm == a && slot.ExtraSoulSpawn);
                state.Snapshot = JsonSerializer.Serialize(state, Json);
            }
            return saved;
        });
    }

    public State? Of(Player player) => AllOf(player).FirstOrDefault();

    public bool AllCompleted(Player player) =>
        AllOf(player) is { Count: > 0 } states
        && states.All(state => state.Stage is Stage.Over or Stage.Reward);

    public bool IsActivePause(Player player)
    {
        if (player.Instance is not { } instance || !_states.TryGetValue(instance, out var states)) return false;
        lock (states)
        {
            for (int i = 0; i < states.Count; i++)
            {
                var s = states[i];
                if (s.Stage == Stage.Wave) return true;
                if (s.Stage == Stage.Arms)
                {
                    for (int j = 0; j < s.Arms.Count; j++)
                        if (s.Arms[j].StartedAt is not null) return true;
                }
            }
        }
        return false;
    }

    void Save(Player player)
    {
        foreach (var state in AllOf(player)) Save(player, state);
    }

    void Save(Player player, State state) => SaveSnapshot(player.Instance, AllOf(player), state);

    static void SaveSnapshot(InstanceState instance, IReadOnlyList<State> states, State state)
    {
        string snapshot = JsonSerializer.Serialize(state, Json);
        lock (states)
        {
            state.Snapshot = snapshot;
            instance.ContentState[SaveKey] = "[" + string.Join(",", states.Select(s => s.Snapshot)) + "]";
            state.SavedAt = state.Now; state.SavedVersion = Version(state);
        }
    }

    static long Version(State s) => HashCode.Combine(s.Stage, s.Pit, s.Chest, s.ChestOpened,
        s.Bodies.Count, s.WaveSpawned, s.Souls, s.Arms.Sum(a => a.Pieces.Sum(p => (long)p.Id + p.State)));

    public Task KeepBodies(Player player)
    {
        double now = AreaTime(player);
        foreach (var state in AllOf(player))
        {
            bool changed = false;
            for (int i = 0; i < state.Bodies.Count; i++)
            {
                var body = state.Bodies[i];
                if (!player.Area.Monsters.TryGetValue(body.Id, out var monster) || monster.Dead) continue;
                var at = monster.Walk.Position(now);
                if (at != (body.X, body.Y)) { state.Bodies[i] = body with { X = at.X, Y = at.Y }; changed = true; }
            }
            if (changed) Save(player, state);
        }
        return Task.CompletedTask;
    }

    static void Rebind(Player player, State state)
    {
        var used = state.Bodies.Where(b => player.Area.Monsters.ContainsKey(b.Id) || player.Area.DormantRoster.ContainsKey(b.Id))
            .Select(b => b.Id).ToHashSet();
        for (int i = 0; i < state.Bodies.Count; i++)
        {
            var body = state.Bodies[i];
            if (player.Area.Monsters.ContainsKey(body.Id) || player.Area.DormantRoster.ContainsKey(body.Id)) continue;
            var restored = player.Area.Monsters.FirstOrDefault(p => !used.Contains(p.Key) && p.Value.Variety?.Id == body.Path && !p.Value.Dead
                && Distance(p.Value.Walk.Position(AreaTime(player)), (body.X, body.Y)) <= 3);
            if (restored.Value is null) continue;
            used.Add(restored.Key);
            var ids = body.Wave ? state.WaveMonsters : state.ArmMonsters;
            int at = ids.IndexOf(body.Id); if (at >= 0) ids[at] = restored.Key;
            state.Bodies[i] = body with { Id = restored.Key };
        }
        // Add before removing: the experience event reads the set on any connection and must never see it empty.
        foreach (var body in state.Bodies) TrackExperience(state, body.Id, body.Elite);
        foreach (var id in state.ExperienceBonuses.Keys)
            if (!state.Bodies.Any(b => b.Id == id)) state.ExperienceBonuses.TryRemove(id, out _);
    }

    public static int PitCount(IReadOnlyDictionary<uint, int> stats, bool natural) => PitCount(stats, natural, null);

    static readonly string[] AbyssEncounterCountInputs = ["natural", "extra"];

    public static int PitCount(IReadOnlyDictionary<uint, int> stats, bool natural, Random? rng)
    {
        if (stats.GetValueOrDefault(Stat.MapDisableBreachAbyss) > 0 || stats.GetValueOrDefault(Stat.AtlasKeystoneNoExtraContent) > 0
            || (stats.GetValueOrDefault(Stat.MapDisableLeagues) & (1 << AbyssTables.LeagueRow)) != 0) return 0;
        int extra = Math.Max(0, stats.GetValueOrDefault(Stat.MapNumExtraAbysses));
        natural |= stats.GetValueOrDefault(Stat.MapContainsAbyssDepths) > 0;
        int count = natural ? 1 + 2 * extra : extra > 0 ? 2 * extra - 1 : 0;
        if (Quantities.HasOverrides)
            count = (int)Math.Clamp(Quantities.Of("abyss_encounter_base_count", count,
                AbyssEncounterCountInputs, [natural ? 1 : 0, extra]), 0, 21);
        if (count == 1 && stats.GetValueOrDefault(Stat.MapAbyssesCanSpawnCrystals) > 0) count = 2;
        if (count > 0 && rng is not null) count += AdditionalPits(stats, rng);
        return Math.Min(21, count);
    }

    /// <summary>
    /// The pits an Abyss gains from its pit stats (poewiki "Abyss", Atlas passives): <c>map_abyss_num_additional_pits</c>
    /// (Eagon's mission map), <c>map_abyss_%_chance_for_1_additional_pit_with_overflow</c> (15% each on atlas_abyss_4183,
    /// 4186, 4188; a Surpassing chance: every full 100% is one pit, the rest a chance of one more), the 2- and 3-pit
    /// chances (Sustained Horde 20%, Eagon 50%) and <c>map_abyss_lucky_pit_count</c> (Trail of Destruction: the count is
    /// rolled twice, the higher kept). Draws nothing without a chance stat, so an area without them keeps its encounter.
    /// </summary>
    public static int AdditionalPits(IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        int S(uint stat) => Math.Max(0, stats.GetValueOrDefault(stat));
        int Roll()
        {
            int pits = S(Stat.MapAbyssNumAdditionalPits);
            if (S(Stat.MapAbyssPctChanceFor1AdditionalPitWithOverflow) is > 0 and var surpassing)
                pits += surpassing / 100 + (surpassing % 100 != 0 && rng.Next(100) < surpassing % 100 ? 1 : 0);
            if (S(Stat.MapAbyssPctChanceFor2AdditionalPits) is > 0 and var two && rng.Next(100) < two) pits += 2;
            if (S(Stat.MapAbyssPctChanceFor3AdditionalPits) is > 0 and var three && rng.Next(100) < three) pits += 3;
            return pits;
        }
        int count = Roll();
        return S(Stat.MapAbyssLuckyPitCount) > 0 ? Math.Max(count, Roll()) : count;
    }

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    /// <summary>The cells of the area's players (the frame's own list, no scan of every instance), or the stepping player's.</summary>
    static List<(int X, int Y)> Here(Player player, double now)
    {
        var players = player.Frames.Players();
        var cells = new List<(int X, int Y)>(players.Length + 1);
        foreach (var c in players)
            if (c.HasClient && Current(c)) cells.Add(c.Walk.Position(now));
        if (cells.Count == 0) cells.Add(player.Walk.Position(now));
        return cells;
    }

    static bool Within(IReadOnlyList<(int X, int Y)> clients, (int X, int Y) cell, double distance)
    {
        double squared = distance * distance;
        foreach (var p in clients)
        {
            double dx = p.X - cell.X, dy = p.Y - cell.Y;
            if (dx * dx + dy * dy <= squared) return true;
        }
        return false;
    }

    static bool Within(IReadOnlyList<(int X, int Y)> clients, List<(int X, int Y)> cells, double distance)
    {
        foreach (var cell in cells)
            if (Within(clients, cell, distance)) return true;
        return false;
    }

    // ---- the roll ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether the area has an Abyss, from CoreLeagues row 9 as the client reads it: the area's WorldAreaLeagueChances chance
    /// (campaign areas have one too, as the two captures' Acts 6 and 9 areas show; the area is not required to be a map),
    /// scaled by the league base chance, then combined with the flat bonuses before applying the encounter multiplier
    /// (CoreLeagues row 9 in ExtraTerrainFeatures.LeagueStruct). Off where the map disables the row (its
    /// DisableStat <c>map_disable_breach_abyss</c>, its bit of <c>map_disable_leagues</c>, <c>map_disable_abyss_from_chance</c>
    /// for the roll) or has no extra content; <c>map_spawn_abysses</c> forces one, <c>map_extra_content_has_no_base_chance_
    /// to_spawn</c> takes the base chance away. The row allows ten per area; one is made [ESTIMATE: no capture has two].
    /// <c>Game_LEAGUE_CHANCES=Abyss=N</c> is a test's base chance for every populated area. A HardMode (Ruthless) league
    /// reads the area's HardMode WorldAreaLeagueChances row, as the client does with world +0xd7.
    /// </summary>
    public static bool Rolled(IReadOnlyDictionary<uint, int> stats, string areaId, Random rng, int? forced = null, bool hardMode = false)
    {
        int S(uint stat) => stats.GetValueOrDefault(stat);
        if (S(Stat.MapDisableBreachAbyss) > 0 || (S(Stat.MapDisableLeagues) & (1 << AbyssTables.LeagueRow)) != 0
            || S(Stat.AtlasKeystoneNoExtraContent) > 0) return false;
        if (S(Stat.MapSpawnAbysses) > 0) return true;
        if (S(Stat.MapDisableAbyssFromChance) > 0) return false;
        long baseChance = S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 ? 0 : forced ?? LeagueChances.Current.ChanceOf(areaId, LeagueChances.Abyss, hardMode).Chance;
        long added = AdditionalLeagueChance(areaId, LeagueChances.Abyss, stats, 0);
        int packSize = S(Stat.MapPackSizePlusPct), per2Pack = S(Stat.MapAbyssChancePctPerPlus2PctPackSize);
        long packBonus = Math.Max(0, packSize) / 2 * (long)per2Pack;
        if (per2Pack != 0 && Quantities.HasOverrides)
            packBonus = (long)Math.Clamp(decimal.Truncate(Quantities.Of("wave13_abyss_chance_from_pack_size", packBonus,
                AbyssPackChanceInputs, [packSize, per2Pack])), int.MinValue, int.MaxValue);
        long chance = ComputeAbyssSpawnChance(baseChance, S(Stat.MapLeagueBaseChancePlusPctFinal), added,
            S(Stat.MapAbyssChancePct) + packBonus);
        chance = chance * Math.Clamp(100L + S(Stat.MapAbyssEncounterChancePlusPct), 0, 10000) / 100;
        return chance >= 1 && (chance >= 100 || rng.Next(100) < chance);
    }

    /// <summary>The test chance <c>Game_LEAGUE_CHANCES</c> gives the Abyss row, as <see cref="LeagueChances"/> reads it.</summary>
    public static int? ForcedChance(string? setting) => LeagueChances.Forced(setting, "Abyss");

    // ---- the area ---------------------------------------------------------------------------------------------------------

    /// <summary>A new instance's monsters are placed: the roll, and with it the plan around an encounter spot the area's
    /// arrival reaches. Null when there is none (and why, for the log).</summary>
    public string? Place(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (!AllowsRandomLeagueEncounters(player) || player.Instance is not { } instance || layout.Walkable is not { } walkable) return null;
        // The encounter's own draws, apart from the packs' (the same instance gets the same encounter).
        var rng = new Random(area.Seed ^ 0x41627973);
        if (AllOf(player).Count > 0) return null;
        var stats = AreaLeagueStats(player);
        int wanted = PitCount(stats, Rolled(stats, layout.Id, rng, ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")),
            LeagueFor(player).HardMode), rng);
        if (wanted == 0) return null;
        // Only lattice points the arrival walks to: an arm behind a wall would never be reached.
        var arrival = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, (layout.SpawnX, layout.SpawnY));
        bool Reaches((int X, int Y) cell) => arrival is null || cell.X >= 0 && cell.Y >= 0 && cell.X < layout.GridW && cell.Y < layout.GridH
            && arrival[cell.Y * layout.GridW + cell.X];
        bool map = MapDevices.IsMapArea(layout.Hash);
        var taken = area.Taken.ToList();
        bool shareMapFamily = map && !LeagueFor(player).HardMode;
        string? mapFamily = null;
        for (int attempt = 0; attempt < wanted * 12 && AllOf(player).Count < wanted; attempt++)
        {
            if (AreaPopulation.EncounterSpot(area, taken, rng) is not { } spot) break;
            // Not in another league's space (3.29.2: none inside a Breach Hive).
            if (MakePlan(layout, spot, rng, Reaches, map ? stats : null, mapFamily) is { } plan
                && !plan.Arms.SelectMany(a => a.Cells).Prepend(LatCell(plan.PitLattice)).Prepend(spot).Any(c => GameEvents.BlocksLeagueContentAt(player, c)))
            {
                if (shareMapFamily) mapFamily ??= plan.Family;
                var state = Begin(player, plan, area.Level, rng);
                // Reachable here is the undirected eight-neighbour flood with no transition
                // edges. A pit in the arrival component has exactly the same reachable cells.
                if (arrival is not null && Reaches(layout.Near(state.PitCell)))
                {
                    state.PitReach = arrival;
                    state.PitReachKnown = true;
                }
                state.Final = false;
                taken.AddRange(plan.Arms.SelectMany(a => a.Cells));
            }
            taken.Add(spot);
        }
        if (AllOf(player).LastOrDefault() is { } final)
        {
            final.Final = true;
            bool hardMode = LeagueFor(player).HardMode;
            // The last pit actually placed keeps its guaranteed outcome.
            if (map)
                foreach (var pit in AllOf(player))
                    PlanPitReward(pit, stats);
            else
                foreach (var pit in AllOf(player))
                    PlanCampaignPitReward(pit, stats, hardMode);
            final.Consort = stats.GetValueOrDefault(Stat.MapFinalAbyssPitSpawnAbyssMiniboss) > 0;
            final.Spire = stats.GetValueOrDefault(Stat.MapAbyssLeadsToStygianSpire) > 0;
            if (final.Plan.Chest is not null && AbyssTables.HasScarabChest
                && stats.GetValueOrDefault(Stat.MapContainsAbyssDepths) <= 0
                && RollSkitterlock(stats, rng))
                final.Plan = final.Plan with { Chest = AbyssTables.ScarabChest };
            else if (final.Plan.Chest != null && stats.GetValueOrDefault(Stat.MapContainsAbyssDepths) <= 0)
                final.Plan = final.Plan with
                {
                    Chest = map
                        ? AbyssTables.RollFinalChest(rng, final.Plan.Family, hardMode)
                        : AbyssTables.RollCampaignFinalChest(rng, final.Plan.Family, hardMode),
                };
        }
        Save(player);
        return AllOf(player).Count == wanted ? null : $"{layout.Id}: placed {AllOf(player).Count}/{wanted} Abyss pits";
    }

    /// <summary>The instance's encounter for a plan: no object is sent until a player comes near.</summary>
    public State Begin(Player player, Plan plan, byte level, Random rng)
    {
        foreach (var arm in plan.Arms)
            for (int i = 0; i < arm.Cells.Count; i++) arm.Pieces.Add(new Piece());
        var stats = AreaLeagueStats(player);
        int increase = stats.GetValueOrDefault(Stat.MapAbyssMonsterSpawnAmountPlusPct);
        int Scale(int count) => Math.Max(0, (int)((long)count * Math.Max(0, 100L + increase) / 100));
        var slots = plan.Slots;
        var scaledSlots = Enumerable.Range(0, Scale(slots.Count)).Select(i => { var source = slots[i % slots.Count]; return new Slot { Arm = source.Arm, Closing = source.Closing, Path = source.Path }; }).ToList();
        var wave = plan.Wave;
        var scaledWave = Enumerable.Range(0, Scale(wave.Count)).Select(i => wave[i % wave.Count]).ToList();
        int extraRare = Math.Clamp(stats.GetValueOrDefault(Stat.MapAbyssNumAdditionalRareMonsters), 0, 32);
        if (extraRare > 0 && AbyssTables.Families.FirstOrDefault(f => f.Name == plan.Family).Elite is { Length: > 0 } elite)
            for (int i = 0; i < extraRare; i++) scaledWave.Add((elite, true));
        plan = plan with { Slots = scaledSlots, Wave = scaledWave };
        var state = new State { Plan = plan, Level = level, Random = rng, Area = player.Area, PitCell = LatCell(plan.PitLattice),
            ExperienceIncrease = stats.GetValueOrDefault(Stat.MapAbyssMonsterExperiencePlusPct),
            Seed = rng.Next(), MonsterIncrease = increase, SoulIncrease = stats.GetValueOrDefault(Stat.MapAbyssChasmMonsterQuantityPlusPct) };
        // Kurgal has no matching Abyssal Depths. [ESTIMATE] Split those runs between the two supported
        // encounters without disturbing the map's RNG. AbyssLeagueBoss3 is Zorath's separate arena.
        state.DepthArea = plan.Family == "Lightless" || plan.Family == "Blackblooded" && (state.Seed & 1) != 0
            ? "AbyssLeagueBoss2" : "AbyssLeagueBoss";
        var all = (List<State>)AllOf(player);
        state.Snapshot = JsonSerializer.Serialize(state, Json);
        lock (all) all.Add(state);
        Save(player, state);
        return state;
    }

    /// <summary>A player entered the instance (the first time, again by portal or after death, or as a second party
    /// member). The area's objects reach them through its object records; a kept instance generated again is the area that
    /// has none, and gets them here.</summary>
    public async Task Entered(Player player)
    {
        if (!Current(player)) return;
        await EnterDepthReturn(player);
        var pits = AllOf(player);
        foreach (var state in pits)
        {
        await state.Gate.WaitAsync();
        try
        {
            await Sync(player, state);
            if (state.DepthEntrance != 0) await ShowDepthEntrance(player, state);
            if (state.Crystal != 0)
            {
                if (!player.Area.Objects.Has(state.Crystal))
                    await AbyssScarabs.ShowCrystal(player, state.Crystal, state.PitCell, state.CrystalShattered);
            }
        }
        finally { state.Gate.Release(); }
        }
        if (IsActivePause(player) && AbyssTables.EnvironmentRow is var envRow && envRow != 0)
        {
            if (player.Instance is { } instance) _envOn.GetOrCreateValue(instance).Value = true;
            AreaEnvironments.EnsureState(player, "abyss", (envRow, 1.5f));
            await AreaEnvironments.Sync(player, "0x00df Abyss environment override");
        }
    }

    /// <summary>The objects the encounter holds, made again in an area that is not the one they were made in, as they
    /// stand now.</summary>
    static async Task Sync(Player player, State state)
    {
        if (ReferenceEquals(state.Area, player.Area)) return;
        bool again = state.Area is not null;
        state.Area = player.Area;
        if (!again) return;
        // The monsters of the old area are gone with it.
        Rebind(player, state);
        if (state.Pit != 0)
        {
            await CreatePit(player, state);
        }
        foreach (var arm in state.Arms)
            for (int k = 0; k < arm.Cells.Count; k++)
                if (arm.Pieces[k].Id != 0) await CreateCrack(player, state, arm, k);
        if (state.Plinth != 0)
        {
            await CreatePlinth(player, state);
            if (state.PlinthUp) await PlinthUp(player, state);
        }
        if (state.Chest != 0)
        {
            await CreateChest(player, state);
            if (state.ChestReady) await ChestReady(player, state);
            if (state.ChestOpened) await ChestOpened(player, state);
        }
    }

    // ---- the tick ---------------------------------------------------------------------------------------------------------

    /// <summary>Area tick entry point: reconciles Depths return ladders once after hot reload and steps any active pits.</summary>
    public Task Tick(Player player, double seconds)
    {
        if (IsDepthsArea(player.Layout.Id) && player.Instance is { } instance
            && (!_returnGateReconciled.TryGetValue(instance, out var done) || !done.Value))
            return TickDepths(player, seconds);
        return Of(player) is null ? Task.CompletedTask : Advance(player, seconds);
    }

    async Task TickDepths(Player player, double seconds)
    {
        await ReconcileDepthReturn(player);
        if (Of(player) is not null) await Advance(player, seconds);
    }

    /// <summary>One tick of <paramref name="seconds"/> game seconds, by the connection that steps the area's monsters.</summary>
    public async Task Advance(Player player, double seconds)
    {
        foreach (var state in AllOf(player)) await Advance(player, state, seconds);
        await SyncEnvironment(player);
    }

    async Task SyncEnvironment(Player player)
    {
        if (player.Instance is not { } instance || !IsMonsterRunner(player) || !Current(player)) return;
        var flag = _envOn.GetOrCreateValue(instance);
        bool active = IsActivePause(player);
        if (active && !flag.Value && AbyssTables.EnvironmentRow is var envRow && envRow != 0)
        {
            flag.Value = true;
            await AreaEnvironments.Set(player, "abyss", envRow, 1.5f, $"0x00df Abyss environment override [{envRow}], 1.5 s");
        }
        else if (!active && flag.Value)
        {
            flag.Value = false;
            await AreaEnvironments.Clear(player, "abyss", log: "0x00df Abyss environment override cleared");
        }
    }

    async Task Advance(Player player, State state, double seconds)
    {
        // A hot reload restores completed pits without firing PlayerEntered for current players.
        if (state.Stage == Stage.Over && (state.DepthEntrance == 0 || state.DepthGatePublished)) return;
        if (!IsMonsterRunner(player) || !Current(player)) return;
        await state.Gate.WaitAsync();
        try
        {
            if (!Current(player)) return;
            if (state.Stage == Stage.Over)
            {
                if (state.DepthEntrance != 0 && !state.DepthGatePublished) await ShowDepthEntrance(player, state);
                return;
            }
            await Sync(player, state);
            state.Now += Math.Max(0, seconds);
            double now = AreaTime(player);
            var here = Here(player, now);
            await Reveal(player, state, here);
            while (state.HostKills.TryDequeue(out var host)) OnKill(state, host);
            // Drain the legacy coordinate queue too so mods reading it see the same per-tick clear as before.
            while (state.Kills.TryDequeue(out _)) { }
            switch (state.Stage)
            {
                case Stage.Arms:
                    StartArms(state, here);
                    if (!state.PathRolled && state.Arms.Any(a => a.StartedAt is not null))
                        RollPath(state, AreaLeagueStats(player), AllOf(player).Count(s => s.Stage == Stage.Over || s.PitState == AbyssTables.PitDoneState));
                    await CloseArms(player, state);
                    if (state.Arms.All(Closed) && state.Slots.All(s => s.Spawned) && !Alive(player, state.ArmMonsters))
                        await PitOpen(player, state);
                    return;
                case Stage.Wave:
                    await CloseArms(player, state);
                    await SpawnWave(player, state);
                    if (state.WaveSpawned == state.Plan.Wave.Count && !Alive(player, state.WaveMonsters))
                    {
                        await Success(player, state);
                        if (state.Stage != Stage.Over) state.Stage = Stage.Reward;
                        state.StageAt = state.Now;
                    }
                    return;
                case Stage.Reward:
                    await CloseArms(player, state);
                    await Reward(player, state);
                    return;
            }
        }
        finally
        {
            if (state.Now - state.SavedAt >= 1 || state.SavedVersion != Version(state)) Save(player, state);
            state.Gate.Release();
        }
    }

    /// <summary>A kill (<see cref="GameEvents.Kill"/>: the character's or a minion's), applied at the next tick.</summary>
    public void Killed(KillContext kill)
    {
        var states = AllOf(kill.Player);
        HostKill? host = null;
        for (int i = 0; i < states.Count; i++)
        {
            var state = states[i];
            // Arm paths are immutable. The next tick still decides which pieces are open and
            // which arm wins, after all earlier kills in the burst have been processed.
            if (state.Stage != Stage.Arms || !NearArm(state, kill.At)) continue;
            if (host is null)
            {
                var monster = kill.Monster;
                Soul? soul = MapRunOf(kill.Player) is { Atlas: true } && !monster.NoRewards
                    ? new(monster.Rarity == MonsterRarity.Unique ? MonsterRarity.Rare : monster.Rarity,
                        monster.Mods.Affixes.Select(mod => mod.Hash).ToArray())
                    : null;
                host = new HostKill(kill.At, monster.ObjectId, soul);
            }
            state.Kills.Enqueue(kill.At);
            state.HostKills.Enqueue(host.Value);
        }
    }

    static bool NearArm(State state, (int X, int Y) at)
    {
        double r = AbyssTables.InfluenceDistance;
        foreach (var arm in state.Arms)
            foreach (var cell in arm.Cells)
            {
                double dx = at.X - cell.X, dy = at.Y - cell.Y;
                if (dx * dx + dy * dy <= r * r) return true;
            }
        return false;
    }

    static void OnKill(State state, HostKill host)
    {
        if (state.Stage != Stage.Arms || state.ArmMonsters.Contains(host.Id)) return;
        int armIndex = -1, firstOpenStep = 0;
        double nearest = AbyssTables.InfluenceDistance;
        for (int a = 0; a < state.Arms.Count; a++)
        {
            var arm = state.Arms[a];
            int last = arm.Pieces.FindLastIndex(piece => piece.State < AbyssTables.CrackClosing1);
            // The pit-side piece can start an arm, but subsequent feeds need an open fissure.
            int first = arm.StartedAt is null ? 0 : 1;
            for (int i = last; i >= first; i--)
            {
                if (arm.Pieces[i].State >= AbyssTables.CrackClosing1) continue;
                double distance = Distance(host.At, arm.Cells[i]);
                if (distance > nearest) continue;
                nearest = distance;
                armIndex = a;
                firstOpenStep = arm.Pieces.Count - 1 - last;
            }
        }
        if (armIndex < 0) return;
        state.Arms[armIndex].StartedAt ??= state.Now;
        state.Arms[armIndex].HostSoul ??= host.Soul;
        state.Souls++;
        // [ESTIMATE] "increased Monsters per fed Soul" (Multitudes) is read as each soul's own yield. An arm brings one
        // batch here however many souls it takes, so the increase is paid on that batch once: paid again by every kill
        // that fed the arm (beside a still-open part of it, not a fissure monster), the monsters had no upper bound.
        if (state.Arms[armIndex].SoulsScaled) return;
        state.Arms[armIndex].SoulsScaled = true;
        int percent = Math.Max(0, state.SoulIncrease);
        if (percent == 0) return;
        int extra = percent / 100;
        if (percent % 100 != 0 && state.Random.Next(100) < percent % 100) extra++;
        var baseSlots = state.Slots.Where(slot => slot.Arm == armIndex && !slot.ExtraSoulSpawn).ToArray();
        for (int n = 0; n < extra; n++)
            foreach (var slot in baseSlots)
                state.Slots.Add(new Slot
                {
                    Arm = armIndex,
                    Closing = Math.Max(slot.Closing, firstOpenStep),
                    Path = slot.Path,
                    ExtraSoulSpawn = true,
                });
    }

    /// <summary>A click on the reward chest: walk up to it, open it only in reach with the action still current, and
    /// always end the action. The open is the captured 0x1bd click (to the opener), the chest's component 5 and
    /// Transitionable 3, then the drop. False when the click was not this encounter's chest.</summary>
    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (await UseDepth(player, use, requestedAt)) return true;
        if (AllOf(player).FirstOrDefault(s => s.Chest != 0 && s.Chest == use.TargetId) is not { } state) return false;
        // A dead, leaving or just-arrived player's click is the encounter's too, and does nothing.
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)) return true;
        if (state.ChestOpened || !state.ChestReady)
        {
            // Only the action this click would have ended: a later one is not cancelled.
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, current));
            return true;
        }
        var at = state.PitCell;
        int size = ChestInfo(state) is { } info ? info.Size : AbyssTables.ChestSizeFallback;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, size, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player opens Abyss chest 0x{state.Chest:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s",
                still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            // The encounter's gate first (the tick and the other openers use it), then the claim, with the player where the
            // walk really left them.
            await state.Gate.WaitAsync();
            try
            {
                if (state.ChestOpened || !state.ChestReady || !PlayerActionCurrent(player, action) || player.PlayerLife == 0
                    || player.Closed || player.LeavingArea
                    || !PlayerWalk.InReach(player.Walk.Position(AreaTime(player)), at, size, player.Layout.Walkable)) return true;
                state.ChestOpened = true;
                // The click is the opener's own message (first in the frame, before the open), not the chest's record: a
                // late joiner is not given it.
                await Send(player, AbyssWire.ChestClick(state.Chest, player.Id), $"0x1bd Abyss chest 0x{state.Chest:x} click");
                await ChestOpened(player, state);
                await DropReward(player, state);
            }
            finally { Save(player, state); state.Gate.Release(); }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    /// <summary><see cref="GameEvents.ChestsOpened"/> (a warcry, the caster mastery): the ready chest opens when the radius
    /// around <paramref name="at"/> reaches it.</summary>
    public async Task OpenNear(Player player, (int X, int Y) at, int radius)
    {
        foreach (var state in AllOf(player).Where(s => s.Chest != 0 && s.ChestReady && Distance(at, s.PitCell) <= radius))
        {
        await state.Gate.WaitAsync();
        try
        {
            if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        if (state.ChestOpened || !state.ChestReady) continue;
            state.ChestOpened = true;
            await ChestOpened(player, state);
            await DropReward(player, state);
        }
        finally { Save(player, state); state.Gate.Release(); }
        }
    }

    static QuestObjectTypes.Info? ChestInfo(State state) =>
        QuestObjectTypes.Find(state.Plan.Chest ?? AbyssTables.RewardChest)
        ?? QuestObjectTypes.Find(AbyssTables.FinalRow(state.Plan.Chest)?.Parent ?? (AbyssTables.IsScarabChest(state.Plan.Chest)
            ? AbyssTables.ScarabChestParentType : AbyssTables.ChestParentType));

    /// <summary>The index of a component in an object type's list (the update messages name it), or the fallback.</summary>
    static byte Component(QuestObjectTypes.Info? info, string name, byte fallback) =>
        info is not null && IndexOf(info.Components, name) is >= 0 and var i ? (byte)i : fallback;

    static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (int i = 0; i < names.Count; i++)
            if (names[i] == name) return i;
        return -1;
    }

    // ---- the plan ---------------------------------------------------------------------------------------------------------

    static int PickFamily(IReadOnlyList<(string Name, string[] Regular, string Elite)> families, Random rng,
        IReadOnlyDictionary<uint, int>? stats)
    {
        int amanamu = stats?.GetValueOrDefault(Stat.MapAbyssChanceToBeAmanamuPlusPct) ?? 0;
        int ulaman = stats?.GetValueOrDefault(Stat.MapAbyssChanceToBeUlamanPlusPct) ?? 0;
        int kurgal = stats?.GetValueOrDefault(Stat.MapAbyssChanceToBeKurgalPlusPct) ?? 0;
        if (amanamu == 0 && ulaman == 0 && kurgal == 0) return rng.Next(families.Count);
        long Weight(string name) => Math.Max(0, 100L + (name switch
        {
            "Lightless" => amanamu, "Blackblooded" => kurgal, _ => ulaman,
        }));
        long total = families.Sum(family => Weight(family.Name));
        if (total == 0) return rng.Next(families.Count);
        long pick = rng.NextInt64(total);
        for (int i = 0; i < families.Count - 1; i++)
        {
            pick -= Weight(families[i].Name);
            if (pick < 0) return i;
        }
        return families.Count - 1;
    }

    /// <summary>The plan around <paramref name="spot"/>: of the lattice points within <see cref="AbyssTables.SiteRadius"/>
    /// steps of it, the one whose arms are the most and the longest (the nearest of equals), its pit shape, the family, the
    /// 25 arm monsters spread over the closing pieces, the wave and the chest. A point must pass <paramref name="reaches"/> (the arrival walks to it). Null when no
    /// point places an arm.</summary>
    public static Plan? MakePlan(AreaLayout layout, (int X, int Y) spot, Random rng, Func<(int X, int Y), bool>? reaches = null) =>
        MakePlan(layout, spot, rng, reaches, null);

    static Plan? MakePlan(AreaLayout layout, (int X, int Y) spot, Random rng, Func<(int X, int Y), bool>? reaches,
        IReadOnlyDictionary<uint, int>? mapStats, string? mapFamily = null)
    {
        var families = mapStats is null ? AbyssTables.CampaignFamilies : AbyssTables.Families;
        if (families.Count == 0) return null;
        var family = mapFamily is null ? families[PickFamily(families, rng, mapStats)] : families.First(f => f.Name == mapFamily);
        int seed = rng.Next();
        (int X, int Y)? bestPit = null;
        List<Arm>? bestArms = null;
        (int Arms, int Pieces) best = (0, 0);
        foreach (var pit in Sites(layout, spot, reaches))
        {
            // Each point's arms are drawn apart from the others', so the choice does not depend on the order tried.
            var ra = new Random(seed ^ (pit.X * 7919 + pit.Y * 104729));
            var dirs = new List<int> { 0, 2, 4, 6 };
            for (int i = dirs.Count - 1; i > 0; i--) { int j = ra.Next(i + 1); (dirs[i], dirs[j]) = (dirs[j], dirs[i]); }
            var taken = new List<(int X, int Y)> { pit };
            var arms = new List<Arm>();
            foreach (int dir in dirs)
            {
                if (arms.Count >= AbyssTables.MaxArms) break;
                int length = ra.Next(AbyssTables.ArmLenMin, AbyssTables.ArmLenMax + 1);
                var points = ArmPoints(layout, pit, dir, length, taken, ra);
                if (points.Count < AbyssTables.ArmMin) continue;
                arms.Add(new Arm { Dir = dir, Cells = [.. points.Select(LatCell)], Shapes = Shapes(pit, points) });
                taken.AddRange(points);
            }
            var score = (arms.Count, arms.Sum(a => a.Cells.Count));
            if (arms.Count == 0 || score.CompareTo(best) <= 0) continue;
            var candidate = PitShape([.. arms.Select(a => a.Dir)]);
            if (CanPassPit(layout, LatCell(pit), candidate.Shape, candidate.Rotation))
                (best, bestPit, bestArms) = (score, pit, arms);
        }
        if (bestPit is not { } site || bestArms is not { } chosen) return null;
        var (shape, rotation) = PitShape([.. chosen.Select(a => a.Dir)]);
        // The arm monsters, one slot each, spread evenly over the closing pieces (every piece but the pit-side one) in
        // closing order: a piece carries none, one or several.
        var pieces = new List<(int Closing, int Arm)>();
        for (int ai = 0; ai < chosen.Count; ai++)
            for (int k = 0; k < chosen[ai].Cells.Count - 1; k++) pieces.Add((k, ai));
        pieces.Sort();
        int wanted = AbyssTables.ArmMonsters;
        var slots = new List<Slot>();
        for (int m = 0; pieces.Count > 0 && m < wanted; m++)
        {
            int pick = wanted >= pieces.Count ? m * pieces.Count / wanted
                : (int)Math.Round(m * (pieces.Count - 1) / (double)Math.Max(1, wanted - 1));
            slots.Add(new Slot { Arm = pieces[pick].Arm, Closing = pieces[pick].Closing, Path = family.Regular[rng.Next(family.Regular.Length)] });
        }
        var wave = new List<(string Path, bool Elite)>();
        int count = rng.Next(AbyssTables.WaveMin, AbyssTables.WaveMax + 1);
        bool elite = rng.NextDouble() < AbyssTables.EliteChance;
        for (int i = 0; i < count; i++)
            wave.Add(i == 0 && elite ? (family.Elite, true) : (family.Regular[rng.Next(family.Regular.Length)], false));
        string? chest = AbyssTables.HasRewardChest
            ? (mapStats is null && AbyssTables.HasLesserChest
                ? AbyssTables.LesserChestFor(family.Name)
                : AbyssTables.RewardChestFor(family.Name))
            : null;
        return new Plan(site, shape, rotation, family.Name, chosen, slots, wave, chest);
    }

    /// <summary>The lattice points around the spot, nearest first, inside the map and with room for a crack.</summary>
    static List<(int X, int Y)> Sites(AreaLayout layout, (int X, int Y) spot, Func<(int X, int Y), bool>? reaches)
    {
        int nx = (int)(layout.GridW * AbyssTables.Cell / AbyssTables.Lattice);
        int ny = (int)(layout.GridH * AbyssTables.Cell / AbyssTables.Lattice);
        var own = Lattice(spot.X, spot.Y);
        var points = new List<(int X, int Y)>();
        for (int dy = -AbyssTables.SiteRadius; dy <= AbyssTables.SiteRadius; dy++)
            for (int dx = -AbyssTables.SiteRadius; dx <= AbyssTables.SiteRadius; dx++)
            {
                var point = (X: own.X + dx, Y: own.Y + dy);
                if (point.X < 1 || point.Y < 1 || point.X >= nx || point.Y >= ny) continue;
                var cell = LatCell(point);
                if (layout.WalkableFor(cell.X, cell.Y, AbyssTables.CrackSize) && (reaches is null || reaches(cell))) points.Add(point);
            }
        return [.. points.OrderBy(p => (p.X - own.X) * (p.X - own.X) + (p.Y - own.Y) * (p.Y - own.Y))];
    }

    // Only the pit carries TriggerableBlockage. Its rotated hull depends on the finished arms.
    // Every walkable neighbour of that footprint must still be reachable around it on foot.
    static bool CanPassPit(AreaLayout layout, (int X, int Y) at, string shape, int rotation)
    {
        if (AbyssTables.PitModel(shape) is not { } model) return false;
        var blocked = ServerLevels.ModelWalkCells(model, at.X, at.Y, Rotation(rotation));
        if (blocked.Count == 0) return false;
        bool Open(int x, int y) => (uint)x < (uint)layout.GridW && (uint)y < (uint)layout.GridH
            && !blocked.Contains((x, y)) && layout.WalkableFor(x, y, 1);

        var rim = new HashSet<(int X, int Y)>();
        int radius = 0;
        foreach (var (x, y) in blocked)
        {
            radius = Math.Max(radius, Math.Max(Math.Abs(x - at.X), Math.Abs(y - at.Y)));
            foreach (var (dx, dy) in Dirs)
                if (Open(x + dx, y + dy)) rim.Add((x + dx, y + dy));
        }
        if (rim.Count == 0) return false;
        // Allow a local detour around protruding walls. ModelWalkCells already includes player clearance.
        int limit = radius + 6;
        var queue = new Queue<(int X, int Y)>();
        var seen = new HashSet<(int X, int Y)>();
        queue.Enqueue(rim.First());
        seen.Add(queue.Peek());
        while (queue.TryDequeue(out var cell))
        {
            if (rim.Remove(cell) && rim.Count == 0) return true;
            for (int i = 0; i < Dirs.Length; i += 2)
            {
                int x = cell.X + Dirs[i].X, y = cell.Y + Dirs[i].Y;
                if (Math.Abs(x - at.X) <= limit && Math.Abs(y - at.Y) <= limit && seen.Add((x, y)) && Open(x, y))
                    queue.Enqueue((x, y));
            }
        }
        return false;
    }

    /// <summary>One arm's lattice points, pit side first: the first piece two steps out, then one step per piece on the
    /// captured turn chain; it stops early when no turn fits.</summary>
    static List<(int X, int Y)> ArmPoints(AreaLayout layout, (int X, int Y) pit, int dir, int length,
        IReadOnlyList<(int X, int Y)> taken, Random rng)
    {
        var first = (X: pit.X + 2 * Dirs[dir].X, Y: pit.Y + 2 * Dirs[dir].Y);
        var points = new List<(int X, int Y)>();
        if (!Fits(layout, first, pit) || !Free(first, taken, [])) return points;
        points.Add(first);
        int current = dir, last = 99;
        while (points.Count < length)
        {
            bool placed = false;
            var turns = Turns(last);
            // The chain's weights are its repeated entries: the first that fits of a shuffled order.
            for (int i = turns.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (turns[i], turns[j]) = (turns[j], turns[i]); }
            foreach (int turn in turns)
            {
                int next = ((current + turn / 45) % 8 + 8) % 8;
                var previous = points[^1];
                var point = (X: previous.X + Dirs[next].X, Y: previous.Y + Dirs[next].Y);
                if (!Fits(layout, point, previous) || !Free(point, taken, [.. points.TakeLast(2)])) continue;
                points.Add(point);
                current = next;
                last = turn;
                placed = true;
                break;
            }
            if (!placed) break;
        }
        return points;
    }

    static bool Fits(AreaLayout layout, (int X, int Y) point, (int X, int Y) previous)
    {
        var cell = LatCell(point);
        // Inside the map with the crack's clearance to spare: a walk test alone may answer true off the grid.
        if (cell.X < AbyssTables.CrackSize || cell.Y < AbyssTables.CrackSize
            || cell.X >= layout.GridW - AbyssTables.CrackSize || cell.Y >= layout.GridH - AbyssTables.CrackSize) return false;
        if (!layout.WalkableFor(cell.X, cell.Y, AbyssTables.CrackSize)) return false;
        var mid = CellMid(LatCell(previous), cell);
        return layout.WalkableFor(mid.X, mid.Y, 0);
    }

    /// <summary>A piece keeps two lattice steps from every other piece but the two before it [capture].</summary>
    static bool Free((int X, int Y) point, IReadOnlyList<(int X, int Y)> taken, IReadOnlyList<(int X, int Y)> near) =>
        !taken.Any(q => q != point && !near.Contains(q) && Math.Max(Math.Abs(q.X - point.X), Math.Abs(q.Y - point.Y)) < 2);

    /// <summary>The captured turn chain, its weights as repeated entries: after a 45° turn mostly the other way, after a
    /// right angle the half turn back, and a first turn of 0 / 45 / 90 at 1 / 3 / 1 [capture].</summary>
    static int[] Turns(int last) => last switch
    {
        45 => [.. Repeat(-45, 36), .. Repeat(45, 11), .. Repeat(-90, 2), .. Repeat(90, 2)],
        -45 => [.. Repeat(45, 36), .. Repeat(-45, 11), .. Repeat(-90, 2), .. Repeat(90, 2)],
        90 => [-45], -90 => [45], 0 => [-45, 45],
        _ => [0, -45, -45, 45, 45, -90, 90],
    };

    static int[] Repeat(int turn, int times) => Enumerable.Repeat(turn, times).ToArray();

    /// <summary>Each piece's shape, its rotation (the direction to the next piece out) and the mirrored bit [capture 72/72].</summary>
    static List<(string Shape, int Rotation, int Mirror)> Shapes((int X, int Y) pit, List<(int X, int Y)> points)
    {
        var shapes = new List<(string, int, int)>();
        for (int k = 0; k < points.Count; k++)
        {
            var previous = k == 0 ? pit : points[k - 1];
            int din = DirIndex(points[k].X - previous.X, points[k].Y - previous.Y);
            if (k == points.Count - 1)
            {
                shapes.Add(((din % 2 == 0 ? AbyssTables.StartOrthogonal : AbyssTables.StartDiagonal), (din + 4) % 8, 0));
                continue;
            }
            int dout = DirIndex(points[k + 1].X - points[k].X, points[k + 1].Y - points[k].Y);
            int turn = Turn(din, dout);
            bool diagonal = dout % 2 != 0;
            if (turn == 0) shapes.Add(((diagonal ? AbyssTables.StraightDiagonal : AbyssTables.StraightOrthogonal), dout, 0));
            else if (Math.Abs(turn) == 90)
                shapes.Add(((diagonal ? AbyssTables.Corner90Diagonal : AbyssTables.Corner90Orthogonal), dout, turn > 0 ? 1 : 0));
            else if (diagonal) shapes.Add((AbyssTables.Corner135Reverse, dout, turn > 0 ? 0 : 1));
            else shapes.Add((AbyssTables.Corner135, dout, turn > 0 ? 1 : 0));
        }
        return shapes;
    }

    /// <summary>The pit's shape and rotation for the directions its arms leave in.</summary>
    static (string Shape, int Rotation) PitShape(int[] armDirs)
    {
        int[] dirs = [.. armDirs.Select(d => ((d % 8) + 8) % 8).Distinct().Order()];
        foreach (var (shape, arms) in AbyssTables.PitShapes)
        {
            if (arms.Length != dirs.Length) continue;
            foreach (int rotation in new[] { 0, 2, 4, 6 })
                if (arms.Select(a => (a + rotation) % 8).Order().SequenceEqual(dirs)) return (shape, rotation);
        }
        return (AbyssTables.PitShapes[^1].Shape, 0);
    }

    // ---- the flow ---------------------------------------------------------------------------------------------------------

    /// <summary>One create, held until it is written: a record for the object follows (a piece's next state, the plinth
    /// up, the chest ready) and a lockstep client takes none for an object that is not born yet. The blob's flag 0x02 wakes it.</summary>
    static Task Create(Player player, uint id, string type, byte[] blob, string log) =>
        SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob), log);

    static Task Transition(Player player, uint id, string type, byte state, string log) =>
        SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, Component(QuestObjectTypes.Find(type), "Transitionable", 3), state), log);

    /// <summary>Creates each piece a player is near, one by one as the captures do (the pit's too).</summary>
    static async Task Reveal(Player player, State state, IReadOnlyList<(int X, int Y)> clients)
    {
        if (state.Pit == 0 && Within(clients, state.PitCell, AbyssTables.RevealDistance)) await Show(player, state);
        foreach (var arm in state.Arms)
            for (int k = 0; k < arm.Cells.Count; k++)
                if (arm.Pieces[k].Id == 0 && Within(clients, arm.Cells[k], AbyssTables.RevealDistance)) await Show(player, state, arm, k);
    }

    static async Task Show(Player player, State state)
    {
        if (state.Pit != 0) return;
        state.Pit = player.TakeObjectId();
        await CreatePit(player, state);
    }

    static async Task Show(Player player, State state, Arm arm, int k)
    {
        var piece = arm.Pieces[k];
        if (piece.Id != 0) return;
        piece.Id = player.TakeObjectId();
        await CreateCrack(player, state, arm, k);
    }

    static Task CreatePit(Player player, State state)
    {
        var plan = state.Plan;
        return Create(player, state.Pit, AbyssTables.PitType,
            AbyssWire.Pit(state.PitCell, LatticeWorld(plan.PitLattice), Rotation(plan.PitRotation), AbyssTables.AnimRow(plan.PitShape), state.PitState, PitIconWire(state)),
            $"0x02bb create Abyss pit 0x{state.Pit:x} at {state.PitCell} ({plan.PitShape}, {state.Arms.Count} arm(s), family {plan.Family})");
    }

    static Task CreateCrack(Player player, State state, Arm arm, int k)
    {
        var piece = arm.Pieces[k];
        var (shape, rotation, mirror) = arm.Shapes[k];
        return Create(player, piece.Id, AbyssTables.CrackType,
            AbyssWire.Crack(arm.Cells[k], LatticeWorld(Lattice(arm.Cells[k].X, arm.Cells[k].Y)), Rotation(rotation),
                AbyssTables.AnimRow(shape), mirror, piece.State, CrackIconWire(piece.State)), $"0x02bb create Abyss crack 0x{piece.Id:x} at {arm.Cells[k]} ({shape})");
    }

    static void StartArms(State state, IReadOnlyList<(int X, int Y)> clients)
    {
        // An arm starts when a player approaches its start node (so an area already cleared from afar never leaves the
        // Abyss inert), or when another arm is closing and a player is within ArmNearDistance of it: `running` turns
        // true with the first start, so the other arms near a player start in the same tick.
        bool running = state.Arms.Any(a => a.StartedAt is not null);
        if (!running)
        {
            foreach (var arm in state.Arms)
            {
                if (arm.Cells.Count > 0 && Within(clients, arm.Cells[^1], AbyssTables.StartNodeDistance))
                {
                    arm.StartedAt = state.Now;
                    running = true;
                }
            }
            if (!running) return;
        }
        foreach (var arm in state.Arms)
        {
            if (arm.StartedAt is not null || !Within(clients, arm.Cells, AbyssTables.ArmNearDistance)) continue;
            arm.StartedAt = state.Now;
        }
    }

    // Pits can be tackled in any order. Freeze the bonuses on activation, including across a re-entry.
    static void RollPath(State state, IReadOnlyDictionary<uint, int> stats, int closed)
    {
        state.PathRolled = true;
        var rng = new Random(state.Seed ^ 0x50617468);
        int pits = closed * stats.GetValueOrDefault(Stat.MapAbyssPctChancePathSpawnsAtLeastMagicMonstersPerChasmClosed);
        // The per-closure description applies to the whole pit. The flat chance names only its cracks.
        state.MagicPit = pits > 0 && rng.Next(100) < pits;
        state.MagicPath = state.MagicPit || rng.Next(100) < stats.GetValueOrDefault(Stat.MapAbyssPctChancePathSpawnsAtLeastMagicMonsters);
        int increase = closed * stats.GetValueOrDefault(Stat.MapAbyssMonsterSpawnAmountPerChasmClosedPlusPct);
        if (increase <= 0) return;
        // The base increase was applied when planning. Scale both groups by the remaining additive increment.
        int Extra(int count)
        {
            double extra = count * (double)increase / Math.Max(1, 100 + state.MonsterIncrease);
            int whole = (int)extra;
            return whole + (rng.NextDouble() < extra - whole ? 1 : 0);
        }
        int slots = state.Slots.Count;
        for (int n = Extra(slots); n > 0; n--)
        {
            var source = state.Slots[rng.Next(slots)];
            state.Slots.Add(new Slot { Arm = source.Arm, Closing = source.Closing, Path = source.Path });
        }
        var regular = state.Plan.Wave.Where(w => !w.Elite).ToArray();
        for (int n = Extra(regular.Length); n > 0; n--)
            state.Plan.Wave.Add(regular[rng.Next(regular.Length)]);
    }

    static async Task CloseArms(Player player, State state)
    {
        foreach (var arm in state.Arms)
        {
            if (arm.StartedAt is null) continue;
            int n = arm.Cells.Count;
            for (int k = 0; k < n; k++)
            {
                int index = n - 1 - k; // from the far end in; the pit-side piece waits for the pit to open
                double from = k == n - 1 ? arm.AdjacentAt ?? double.MaxValue : arm.StartedAt.Value + k * AbyssTables.CloseStepSeconds;
                if (state.Now < from) continue;
                if (arm.Pieces[index].State < AbyssTables.CrackClosing1)
                {
                    await SetPiece(player, state, arm, index, AbyssTables.CrackClosing1);
                    await SpawnArmMonsters(player, state, arm, index, k);
                }
                if (state.Now >= from + AbyssTables.CloseStepSeconds) await SetPiece(player, state, arm, index, AbyssTables.CrackClosing2);
                if (state.Now >= from + 2 * AbyssTables.CloseStepSeconds) await SetPiece(player, state, arm, index, AbyssTables.CrackClosing3);
            }
        }
    }

    static async Task SetPiece(Player player, State state, Arm arm, int index, byte to)
    {
        var piece = arm.Pieces[index];
        if (piece.State >= to) return;
        // A piece nobody has come near yet is made first, open, so the client steps it through the states.
        await Show(player, state, arm, index);
        byte from = piece.State;
        piece.State = to;
        await Transition(player, piece.Id, AbyssTables.CrackType, to, $"0x02bc Abyss crack 0x{piece.Id:x} state {to}");
        if (CrackIconWire(to) != CrackIconWire(from)) await SetIcon(player, piece.Id, AbyssTables.CrackType, CrackIconWire(to), $"0x02bc Abyss crack 0x{piece.Id:x} icon");
    }

    static async Task SpawnArmMonsters(Player player, State state, Arm arm, int index, int closing)
    {
        int ai = state.Arms.IndexOf(arm);
        foreach (var slot in state.Slots)
        {
            if (slot.Spawned || slot.Arm != ai || slot.Closing != closing) continue;
            slot.Spawned = true;
            var at = SpotNear(player, state, arm.Cells[index], AbyssTables.ArmMonsterDistanceMin, AbyssTables.ArmMonsterDistanceMax);
            uint id = await Spawn(player, state, slot.Path, state.MagicPath ? MonsterRarity.Magic : MonsterRarity.Normal, at, arm.HostSoul);
            if (id != 0) state.ArmMonsters.Add(id);
        }
    }

    static async Task PitOpen(Player player, State state)
    {
        state.Stage = Stage.Wave;
        state.StageAt = state.Now;
        await Show(player, state);
        state.PitState = AbyssTables.PitOpening;
        await Transition(player, state.Pit, AbyssTables.PitType, AbyssTables.PitOpening, "0x02bc Abyss pit opens");
        await PitIcon(player, state);
        foreach (var arm in state.Arms) arm.AdjacentAt = state.Now + AbyssTables.Frame;
    }

    async Task SpawnWave(Player player, State state)
    {
        if (state.WaveSpawned == 0)
        {
            bool opensDepths = OpensDepths(player, state);
            if (state.Consort && !state.Plan.Wave.Any(w => w.Path == AbyssScarabs.Consort)) state.Plan = state.Plan with { Wave = [.. state.Plan.Wave, (AbyssScarabs.Consort, true)] };
            if (state.Final && state.Spire && !opensDepths
                && !state.Plan.Wave.Any(w => w.Path == AbyssScarabs.Spire)) state.Plan = state.Plan with { Wave = [.. state.Plan.Wave, (AbyssScarabs.Spire, true)] };
        }
        double dt = state.Now - state.StageAt;
        var wave = state.Plan.Wave;
        var soul = state.Arms.Select(a => a.HostSoul).OfType<Soul>().MaxBy(host => (int)host.Rarity);
        for (int i = state.WaveSpawned; i < wave.Count; i++)
        {
            if (dt < AbyssTables.WaveFirstSeconds + i * AbyssTables.WaveEverySeconds) break;
            var at = SpotNear(player, state, state.PitCell, AbyssTables.WaveDistanceMin, AbyssTables.WaveDistanceMax);
            var (path, elite) = wave[i];
            // One the server cannot create is skipped, so the wave never waits on it.
            state.WaveSpawned = i + 1;
            uint id = await Spawn(player, state, path, elite ? MonsterRarity.Rare : state.MagicPit ? MonsterRarity.Magic : MonsterRarity.Normal, at, soul,
                path == AbyssScarabs.Consort ? AllOf(player).Count(p => p != state && p.PitState >= AbyssTables.PitOpening) : 0);
            if (id != 0) state.WaveMonsters.Add(id);
        }
    }

    static bool RollSkitterlock(IReadOnlyDictionary<uint, int> stats, Random rng) =>
        stats.GetValueOrDefault(Stat.AbyssEnableBonusChests) > 0
        && stats.GetValueOrDefault(Stat.MapDisableScarabDrops) <= 0
        && RandomRolls.Chance(AbyssTables.ScarabChestChancePct, 100, rng);

    static void PlanPitReward(State state, IReadOnlyDictionary<uint, int> stats)
    {
        if (state.Final || state.Plan.Chest is null) return;
        // [ESTIMATE] The -50 stat says both "half as likely to have no Rewards" and "twice as likely
        // to have Rewards". These agree for 2/3 empty pits. Keep this draw separate from placement,
        // the Depths and scarab rolls, and persist the resulting chest in the instance's plan.
        long chance = Math.Clamp(100L - 2L * stats.GetValueOrDefault(Stat.MapAbyssNoRewardChancePlusPct), 0, 300);
        var rng = new Random(state.Seed ^ 0x54726f76);
        string? chest = null;
        if (AbyssTables.HasLesserChest && stats.GetValueOrDefault(Stat.MapAbyssesCanSpawnCrystals) <= 0
            && rng.Next(300) < chance)
        {
            // Skittering Darkness replaces a trove. It cannot create rewards on empty pits.
            chest = AbyssTables.HasLesserScarabChest && RollSkitterlock(stats, rng)
                ? AbyssTables.LesserScarabChest : AbyssTables.LesserChestFor(state.Plan.Family);
        }
        state.Plan = state.Plan with { Chest = chest };
    }

    static void PlanCampaignPitReward(State state, IReadOnlyDictionary<uint, int> stats, bool hardMode)
    {
        if (state.Final || state.Plan.Chest is null) return;
        long chance = Math.Clamp(100L - 2L * stats.GetValueOrDefault(Stat.MapAbyssNoRewardChancePlusPct), 0, 300);
        var rng = new Random(state.Seed ^ 0x54726f76);
        string? chest = AbyssTables.HasLesserChest && rng.Next(300) < chance
            ? AbyssTables.RollCampaignPitChest(rng, state.Plan.Family, hardMode)
            : null;
        state.Plan = state.Plan with { Chest = chest };
    }

    // Older plans have a greater chest on every pit, but only their final pit rewarded one.
    static bool HasTrove(State state) => state.Plan.Chest is not null
        && (state.Final || state.Plan.Chest == AbyssTables.LesserScarabChest
            || state.Plan.Chest == AbyssTables.LesserChestFor(state.Plan.Family)
            || AbyssTables.IsMagicPitChest(state.Plan.Chest));

    async Task ShatterCrystal(Player player, State pit)
    {
        await AbyssScarabs.ShatterCrystal(player, pit.Crystal, pit.PitCell);
        pit.CrystalShattered = true;
        Save(player, pit);
    }

    async Task Success(Player player, State state)
    {
        if (state.Final)
            foreach (var pit in AllOf(player))
                if (pit.Crystal != 0 && !pit.CrystalShattered) await ShatterCrystal(player, pit);
        if (!state.Final && !HasTrove(state))
        {
            state.PitState = AbyssTables.PitDoneState;
            await Transition(player, state.Pit, AbyssTables.PitType, AbyssTables.PitDoneState, "Abyss non-final pit closed");
            await PitIcon(player, state);
            if (AreaLeagueStats(player).GetValueOrDefault(Stat.MapAbyssesCanSpawnCrystals) > 0 && state.Crystal == 0)
            {
                state.Crystal = player.TakeObjectId();
                player.Instance.ContentState.AddOrUpdate(CrystalKey, "1", (_, old) => (int.Parse(old) + 1).ToString());
                await AbyssScarabs.ShowCrystal(player, state.Crystal, state.PitCell);
            }
            state.Stage = Stage.Over;
            await AbyssMirage.AtPit(player, state.PitCell, state.Level);
            return;
        }
        if (OpensDepths(player, state))
        {
            state.DepthEntrance = player.TakeObjectId();
            await ShowDepthEntrance(player, state);
            await PitIcon(player, state);
            state.Stage = Stage.Over;
            return;
        }
        state.Plinth = player.TakeObjectId();
        await CreatePlinth(player, state);
        state.PitState = AbyssTables.PitDoneState;
        await Transition(player, state.Pit, AbyssTables.PitType, AbyssTables.PitDoneState, "0x02bc Abyss pit done");
        await PitIcon(player, state);
        if (state.Plan.Chest is not null)
        {
            state.Chest = player.TakeObjectId();
            await CreateChest(player, state);
        }
        // After the pit's own chest, so a surprise that fails cannot cost it.
        await AbyssMirage.AtPit(player, state.PitCell, state.Level);
    }

    /// <summary>The pit's minimap icon wire id: AbyssPitActive while it is open, AbyssPitInactive once closed, and
    /// AbyssChestActive once the pit's chest is there; 0 before it opens. A pit that opened the Depths stays open
    /// under its entrance but is done: Inactive.</summary>
    static ushort PitIconWire(State state) => state.DepthEntrance != 0 ? AbyssTables.PitInactiveIcon : state.PitState switch
    {
        AbyssTables.PitOpening => AbyssTables.PitActiveIcon,
        AbyssTables.PitDoneState when HasTrove(state) && AbyssTables.ChestIconRow >= 0 => (ushort)(AbyssTables.ChestIconRow + 1),
        AbyssTables.PitDoneState => AbyssTables.PitInactiveIcon,
        _ => (ushort)0,
    };

    /// <summary>A crack's icon wire id: AbyssCrackActive while open, AbyssCrackInactive once its arm is closing.</summary>
    static ushort CrackIconWire(byte state) => state < AbyssTables.CrackClosing1 ? AbyssTables.CrackActiveIcon : AbyssTables.CrackInactiveIcon;

    static Task SetIcon(Player player, uint id, string type, ushort wire, string log) =>
        wire == 0 ? Task.CompletedTask : SendWorldRecord(player, id, InstanceEntities.ComponentUpdate(id,
            Component(QuestObjectTypes.Find(type), "MinimapIcon", type == AbyssTables.CrackType ? (byte)4 : (byte)5), [0x01, (byte)wire, (byte)(wire >> 8)]), log);

    static Task PitIcon(Player player, State state) => SetIcon(player, state.Pit, AbyssTables.PitType, PitIconWire(state), "0x02bc Abyss pit icon");

    static Task CreatePlinth(Player player, State state)
    {
        var at = PlinthCell(state.PitCell, Rotation(state.Plan.PitRotation));
        return Create(player, state.Plinth, AbyssTables.PlinthType,
            AbyssWire.Plinth(at, Rotation(state.Plan.PitRotation), state.Pit, AbyssTables.PlinthAo,
                TerrainHeights.At(player.Layout.Id, player.Seed, at.X, at.Y)),
            $"0x02bb create Abyss plinth 0x{state.Plinth:x} at {at}");
    }

    /// <summary>The plinth stands one cell behind the pit along its rotation: a 3.30 capture's final plinth
    /// (the <c>_01</c> art, rotation 0) is at the pit's cell + (-1, 0) [capture 1/1]. Every other rotation is
    /// [ESTIMATE: the same offset turned with the pit]; the capture's other plinths have other art (-2 cells for
    /// <c>_05</c> at rotation 0, -1 in y at π/2) or none (the pit's own cell at π), so they do not settle it.</summary>
    internal static (int X, int Y) PlinthCell((int X, int Y) pit, float rotation) =>
        (pit.X - (int)Math.Round(Math.Cos(rotation)), pit.Y - (int)Math.Round(Math.Sin(rotation)));

    static Task CreateChest(Player player, State state) =>
        Create(player, state.Chest, state.Plan.Chest!, AbyssWire.Chest(state.PitCell, Rotation(state.Plan.PitRotation), state.Level),
            $"0x02bb create Abyss chest 0x{state.Chest:x} at {state.PitCell}");

    /// <summary>The plinth's StateMachine: one value, up (1) [capture: 01 00 01 00].</summary>
    static Task PlinthUp(Player player, State state) =>
        SendWorldRecord(player, state.Plinth, InstanceEntities.StateMachineUpdate(state.Plinth,
            Component(QuestObjectTypes.Find(AbyssTables.PlinthType), "StateMachine", 3), new StateMachineData([1], 0)), "0x02bc Abyss plinth up");

    static async Task ChestReady(Player player, State state)
    {
        var info = ChestInfo(state);
        await SendWorldRecord(player, state.Chest, InstanceEntities.ComponentUpdate(state.Chest, Component(info, "InteractionAction", 6), [0x01]),
            "0x02bc Abyss chest interaction on");
        await SendWorldRecord(player, state.Chest, InstanceEntities.TransitionableUpdate(state.Chest, Component(info, "Transitionable", 8), AbyssTables.ChestReadyState),
            "0x02bc Abyss chest ready");
    }

    static async Task ChestOpened(Player player, State state)
    {
        var info = ChestInfo(state);
        await SendWorldRecord(player, state.Chest, InstanceEntities.ComponentUpdate(state.Chest, Component(info, "ObjectMagicProperties", 5), [0x08, 0x00, 0x00, 0x00]),
            "0x02bc Abyss chest magic properties");
        await SendWorldRecord(player, state.Chest, InstanceEntities.TransitionableUpdate(state.Chest, Component(info, "Transitionable", 8), AbyssTables.ChestOpenedState),
            "0x02bc Abyss chest opened");
        if (state.Pit != 0)
            await SendWorldRecord(player, state.Pit, InstanceEntities.HideMinimapIcon(state.Pit,
                Component(QuestObjectTypes.Find(AbyssTables.PitType), "MinimapIcon", 5)), "0x02bc Abyss pit hide minimap icon");
    }

    static async Task Reward(Player player, State state)
    {
        double dt = state.Now - state.StageAt;
        if (!state.PlinthUp && dt >= AbyssTables.Frame && state.Plinth != 0)
        {
            state.PlinthUp = true;
            await PlinthUp(player, state);
        }
        if (!state.ChestReady && dt >= AbyssTables.ChestReadySeconds && state.Chest != 0)
        {
            state.ChestReady = true;
            await ChestReady(player, state);
        }
        if (state.ChestOpened || state.Chest == 0 && state.PlinthUp) state.Stage = Stage.Over;
    }

    /// <summary>Place the selected chest's rewards on the floor around the pit at the area's item level.</summary>
    static async Task DropReward(Player player, State state)
    {
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var mods = MapModsOf(player);
        double areaQty = mods?.QuantityFactor ?? 1.0;
        double leagueQty = Math.Max(0, LeagueFor(player).Rules.ItemDropMultiplier);
        bool scarabs = AbyssTables.IsScarabChest(state.Plan.Chest);
        bool currency = AbyssTables.IsCurrencyChest(state.Plan.Chest);
        int quantity = AbyssTables.FinalRow(state.Plan.Chest)?.Quantity ?? state.Plan.Chest switch
        {
            AbyssTables.ScarabChest => AbyssTables.ScarabChestQuantityPct,
            AbyssTables.LesserScarabChest => AbyssTables.LesserScarabChestQuantityPct,
            _ => state.Final ? AbyssTables.ChestQuantityPct : AbyssTables.LesserChestQuantityPct,
        };
        int count = Math.Max(1, (int)Math.Round((100 + quantity) / 100.0 * areaQty * leagueQty));
        var drops = scarabs || currency ? StackableChestDrops(player, state, count, currency) : TroveDrops(player, state, count, mods?.Rarity ?? 0);
        var layout = player.Layout;
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>(drops.Count);
        for (int i = 0; i < drops.Count; i++)
        {
            // Retail drops every item on the chest's own cell and its client throws them out; this client leaves them
            // stacked there, so the server keeps spreading them.
            double angle = i * 2.399963229728653, radius = 7 + Math.Sqrt(i) * 2;
            var aim = ((int)Math.Round(state.PitCell.X + Math.Cos(angle) * radius), (int)Math.Round(state.PitCell.Y + Math.Sin(angle) * radius));
            var at = RewardCell(layout, aim, state.PitCell, player.Walk.Position(AreaTime(player)));
            var ground = new WorldItemObject(at.X, at.Y, drops[i].Item);
            placed.Add((player.Instance.Ground.Add(ground, player), ground,
                $"Abyss chest drops {ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drops[i].Type.Name} " +
                    $"(item level {drops[i].Item.ItemLevel}) at ({at.X}, {at.Y})"));
        }
        // The items are on the ground now. Retail (a 3.30 capture, 4 chests) shows the first 10 frames after the lid's
        // 0x1bd, while the open clip (666 ms) still plays, and then one per frame.
        for (int i = 0; i < placed.Count; i++)
        {
            var (id, ground, log) = placed[i];
            await ChestAnimations.DropAfterOpen(player, (AbyssTables.ChestDropFrames + i) * AbyssTables.Frame,
                viewer => SendGroundItem(viewer, id, ground, log, justDropped: true));
        }
    }

    static List<ItemDrops.Drop> StackableChestDrops(Player player, State state, int count, bool currency)
    {
        var mods = MapModsOf(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var result = new List<ItemDrops.Drop>(count);
        for (int i = 0; i < count; i++)
            if ((currency ? drops.CurrencyDrop(state.Level, state.Random, excludeScrolls: true, context: context)
                : MapScarab(drops, state.Random, state.Level, mods, weights: null, context: context)) is { } reward)
                result.Add(reward);
        return result;
    }

    static readonly HashSet<string> JewelleryClasses = ["Ring", "Amulet", "Belt"];
    static readonly HashSet<string> ArmourClasses = ["Body Armour", "Helmet", "Gloves", "Boots", "Shield"];

    static List<ItemDrops.Drop> TroveDrops(Player player, State state, int want, int areaIir)
    {
        // Soft diminishing returns on the 15,000% and 25,000% raw chest rarity modifiers.
        int chestRarity = AbyssTables.FinalRow(state.Plan.Chest)?.Rarity
            ?? (state.Final ? AbyssTables.ChestRarityPct : AbyssTables.LesserChestRarityPct);
        int effectiveChestIir = (int)Math.Round(chestRarity / (1.0 + chestRarity / 450.0)) + areaIir;
        var drops = new List<ItemDrops.Drop>(want + 1);
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var stats = AreaLeagueStats(player);
        // KeywordPopups AbyssFaction* lists the Eye Jewels for each family. Assembled Eye is a
        // special base (abyss_jewel_special) without ordinary family affixes.
        bool FamilyJewel(ItemCatalog.BaseType type) => state.Plan.Family switch
        {
            "Lightless" => type.Tags.Contains("abyss_jewel_summoner"),
            "Blackblooded" => type.Tags.Contains("abyss_jewel_caster"),
            _ => type.Tags.Contains("abyss_jewel_melee") || type.Tags.Contains("abyss_jewel_ranged"),
        };
        var abyssJewels = catalog.All.Where(t => t.Supported && t.Class == "AbyssJewel"
            && t.DropLevel <= state.Level && FamilyJewel(t)).ToArray();
        bool Filler(ItemCatalog.BaseType type) => state.Plan.Family switch
        {
            "Lightless" => ArmourClasses.Contains(type.Class),
            "Blackblooded" => type.Tags.Contains("weapon"),
            _ => JewelleryClasses.Contains(type.Class),
        };
        if (abyssJewels.Length > 0)
        {
            // Retail Abyssal Troves always drop 1-2 Abyss Eye Jewels (Magic or Rare, unidentified at area level).
            int jewelCount = Math.Min(want, state.Random.Next(1, 3));
            int increase = stats.GetValueOrDefault(Stat.MapAbyssalTroveJewelChancePlusPct);
            if (increase > 0)
            {
                int extra = jewelCount * increase;
                int bonus = extra / 100 + (state.Random.Next(100) < extra % 100 ? 1 : 0);
                jewelCount += bonus;
                want += bonus;
            }
            byte ilvl = (byte)Math.Clamp((int)state.Level, 1, 100);
            for (int j = 0; j < jewelCount; j++)
            {
                var jt = abyssJewels[state.Random.Next(abyssJewels.Length)];
                var jItem = ItemCatalog.Create(jt, random: state.Random) with { ItemLevel = ilvl };
                var rarity = state.Random.Next(100) < TroveJewelRareChance.Value ? ItemRarity.Rare : ItemRarity.Magic;
                jItem = rolls.Roll(jItem, rarity, state.Random) with { Identified = false };
                drops.Add(new ItemDrops.Drop(jItem, jt));
            }
        }
        int remaining = Math.Max(0, want - drops.Count);
        if (remaining > 0)
            drops.AddRange(DropsFor(player).Container(state.Level, remaining, effectiveChestIir, state.Random, Filler));
        int corruptedChance = stats.GetValueOrDefault(Stat.MapAbyssJewelsPctChanceToDropCorruptedWithMoreMods);
        for (int i = 0; i < drops.Count; i++)
        {
            var drop = drops[i];
            if (drop.Type.Class != "AbyssJewel" || drop.Item.Corrupted || drop.Item.Rarity == ItemRarity.Unique
                || !RandomRolls.Chance(corruptedChance, 100, state.Random)) continue;
            var jewel = rolls.Roll(drop.Item, ItemRarity.Rare, state.Random, shape: (state.Random.Next(5, 7), 3));
            if (jewel.Mods.Count(mod => mod.Section == ModSection.Explicit) >= 5)
                drops[i] = new(jewel with { Corrupted = true, Identified = false }, drop.Type);
        }
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.MapAbyssalTroveDropRareWithAbyssSocketChancePct), 100, state.Random)
            && TroveSocketReward(ItemsFor(player), rolls, state.Level, state.Random) is { } socketed)
            drops.Add(socketed);
        return drops;
    }

    static ItemDrops.Drop? TroveSocketReward(ItemCatalog items, ItemRolls rolls, int level, Random random)
    {
        if (items.Mods.ById("DelveAbyssJewelSocket1") is not { } mod || level < mod.Level || level > mod.MaxLevel)
            return null;
        var pool = items.All.Where(type => ItemDrops.Droppable(type) && type.DropLevel <= level
            && type.Components.Contains("Sockets") && mod.WeightFor(type.Tags) > 0).ToArray();
        if (pool.Length == 0) return null;
        var type = ItemDrops.PickLevelWeighted(pool, level, random);
        var item = ItemCatalog.Create(type, random: random) with { ItemLevel = (byte)level };
        var rare = rolls.Roll(item, ItemRarity.Rare, random, guaranteed: mod) with { Identified = false };
        var socketed = AbyssJewels.EquipmentSockets(rare, type, items, ItemModStats.Local(rare, items.Mods), random);
        return socketed.Sockets.Any(socket => socket.Colour == SocketColour.Abyss) ? new(socketed, type) : null;
    }

    /// <summary>A reward item's cell: the layout's nearest walkable cell to <paramref name="aim"/>, else the nearest one to
    /// the pit, else the player's own cell; inside the map.</summary>
    static (int X, int Y) RewardCell(AreaLayout layout, (int X, int Y) aim, (int X, int Y) pit, (int X, int Y) player)
    {
        bool Floor((int X, int Y) c) => c.X >= 0 && c.Y >= 0 && c.X < layout.GridW && c.Y < layout.GridH && layout.WalkableFor(c.X, c.Y, 0);
        var at = layout.Near(aim);
        if (!Floor(at)) at = layout.Near(pit);
        if (!Floor(at)) at = player;
        return (Math.Clamp(at.X, 0, layout.GridW - 1), Math.Clamp(at.Y, 0, layout.GridH - 1));
    }

    static bool Closed(Arm arm) => arm.StartedAt is not null && arm.Pieces.Skip(1).All(p => p.State >= AbyssTables.CrackClosing1);

    /// <summary>Whether any of the monsters still stands (a dormant one too).</summary>
    static bool Alive(Player player, IReadOnlyList<uint> ids) =>
        ids.Any(id => player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0 || player.Area.DormantRoster.ContainsKey(id));

    static async Task<uint> Spawn(Player player, State state, string path, MonsterRarity rarity, (int X, int Y) cell, Soul? soul, int consortPriorPits = 0)
    {
        if (Monsters.Find(path) is not { Supported: true } variety || variety.Id != path) return 0;
        int crystals = player.Instance.ContentState.TryGetValue(CrystalKey, out var text) ? int.Parse(text) : 0;
        // Crystal scaling is server calibration; the client publishes the mechanic but no numeric curve.
        int astrolabe = MapModsOf(player) is { } mods && mods.Get(Stat.MapAstrolabeAbyssMonsterRewardAndDifficulty) > 0
            ? Math.Max(0, mods.Get(Stat.MapAtlasMissionNumCompletedMapsInRegion)) : 0;
        var stats = new Dictionary<uint, int>
        {
            [Stat.MaximumLifePlusPct] = crystals * 50,
            [MonsterModCatalog.EncounterLifeStat] = astrolabe * 30,
            [Stat.DamagePlusPct] = crystals * 50 + astrolabe * 20,
            [Stat.BaseItemFoundQuantityPlusPct] = crystals * 100 + astrolabe * 25,
            [Stat.BaseItemFoundRarityPlusPct] = astrolabe * 25,
        };
        // 3.29.2: slain elite Abyss monsters drop more items and give more experience. The notes give no amount and the
        // client data none either, so both bonuses are ESTIMATED loot constants.
        if (rarity == MonsterRarity.Rare) stats[Stat.BaseItemFoundQuantityPlusPct] += (int)EliteQuantity.Value;
        MonsterModSet? inherited = null;
        if (path == AbyssScarabs.Consort)
        {
            rarity = MonsterRarity.Unique;
            if (consortPriorPits > 0)
            {
                stats[Stat.AbyssPitsPriorToSpawningAbyssMiniboss] = consortPriorPits;
                // The PR body's live measurement: two prior pits give +100% life; the remaining curves stay estimates.
                stats[Stat.MaximumLifePlusPct] += consortPriorPits * 50;
                stats[Stat.DamagePlusPct] += consortPriorPits * 20;
                stats[Stat.BaseItemFoundQuantityPlusPct] += consortPriorPits * 25;
                stats[Stat.BaseItemFoundRarityPlusPct] += consortPriorPits * 25;
                var affixes = MonsterModRolls.Roll(variety, state.Level, MonsterRarity.Rare, state.Random,
                    alone: true, consortPriorPits, forced: null, "abyss_monster").Affixes;
                var unique = MonsterModRolls.Roll(variety, state.Level, rarity, state.Random, alone: true);
                inherited = MonsterModRolls.Create([.. unique.Mods, .. affixes], unique.NameWords, rarity, state.Level);
            }
        }
        else if (path == AbyssScarabs.Spire) rarity = MonsterRarity.Unique;
        else if (soul is not null)
        {
            rarity = (MonsterRarity)Math.Max((int)rarity, (int)soul.Rarity);
            var tags = new HashSet<string>(MonsterModRolls.TagsOf(variety, rarity, alone: true)) { "abyss_monster" };
            var affix = soul.Affixes.Select(MonsterModRolls.Mods.ByHash).FirstOrDefault(mod => mod is not null
                && mod.Domain == MonsterModCatalog.Domain && mod.GenerationType is MonsterModCatalog.Prefix or MonsterModCatalog.Suffix
                && mod.Level <= state.Level && mod.WeightFor(tags) > 0 && MonsterModCatalog.SupportOf(mod) != MonsterModCatalog.Support.None);
            // ESTIMATED: carry one eligible native affix until inheritance rates are measured on the reference server.
            if (affix is not null)
                inherited = MonsterModRolls.Roll(variety, state.Level, rarity, state.Random, alone: true, count: null,
                    [affix], "abyss_monster");
        }
        uint id = await SpawnMonster(player, variety, state.Level, rarity, cell.X, cell.Y,
            mods: inherited, extraMods: new MonsterModSet([], [], new MonsterModEffects(stats)),
            log: rarity != MonsterRarity.Normal, alone: rarity != MonsterRarity.Normal, bulk: true);
        // Retail (a 3.30 capture) has every Abyss monster climb out with its Emerge basic action (AbyssTwoBase.ot;
        // abyss_emerge_* clips) aimed at itself, flags 0x0800, and sends it nothing until the clip has played. Retail
        // puts the action in the create; a 3.29 client froze and crashed right after such creates, so the action
        // follows the create in the same tick, as Yugul's and Oshabi's emerge do.
        // Types outside LeagueAbyssTwo (the Crystal Daemon) have no Emerge action.
        if (id != 0 && Emerges?.SkillId is ushort skill && variety.BaseType.StartsWith("Metadata/Monsters/LeagueAbyssTwo/", StringComparison.Ordinal))
        {
            // Busy for the clip plus a frame (retail's first message comes then): no move, no attack before.
            if (player.Area.Monsters.TryGetValue(id, out var m)) m.BusyUntil = AreaTime(player) + Emerges.Seconds(variety) + AbyssTables.Frame;
            await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, cell.X, cell.Y, cell.X, cell.Y, skill,
                player.NextActionSequence(), 0x0800, id), $"0x01ab Abyss monster 0x{id:x} emerges at ({cell.X}, {cell.Y})");
        }
        if (id != 0) state.Bodies.Add(new(id, path, cell.X, cell.Y, state.Stage == Stage.Wave, rarity == MonsterRarity.Rare));
        if (id != 0) TrackExperience(state, id, rarity == MonsterRarity.Rare);
        return id;
    }

    /// <summary>A walkable cell between <paramref name="low"/> and <paramref name="high"/> cells from the centre that the
    /// pit's own ground reaches, so nothing stands behind a wall; the centre itself when none is found.</summary>
    static (int X, int Y) SpotNear(Player player, State state, (int X, int Y) center, double low, double high)
    {
        var layout = player.Layout;
        if (!state.PitReachKnown)
        {
            state.PitReachKnown = true;
            if (layout.Walkable is { } walkable)
                state.PitReach = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, layout.Near(state.PitCell));
        }
        for (int attempt = 0; attempt < 24; attempt++)
        {
            double angle = state.Random.NextDouble() * Math.Tau, radius = low + state.Random.NextDouble() * (high - low);
            var at = ((int)Math.Round(center.X + radius * Math.Cos(angle)), (int)Math.Round(center.Y + radius * Math.Sin(angle)));
            // Never a cell outside the map (the client crashes on an object there).
            if (at.Item1 < 0 || at.Item2 < 0 || at.Item1 >= layout.GridW || at.Item2 >= layout.GridH) continue;
            if (!layout.WalkableFor(at.Item1, at.Item2, 0)) continue;
            if (state.PitReach is { } reach && !reach[at.Item2 * layout.GridW + at.Item1]) continue;
            return at;
        }
        return center;
    }

    // ---- the lattice ------------------------------------------------------------------------------------------------------

    static readonly (int X, int Y)[] Dirs = [(0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1)];

    /// <summary>The walk cell of a lattice point.</summary>
    public static (int X, int Y) LatCell((int X, int Y) lattice) =>
        ((int)Math.Floor(lattice.X * AbyssTables.Lattice / AbyssTables.Cell), (int)Math.Floor(lattice.Y * AbyssTables.Lattice / AbyssTables.Cell));

    /// <summary>The lattice point nearest a cell.</summary>
    static (int X, int Y) Lattice(int cellX, int cellY) =>
        ((int)Math.Round(cellX * AbyssTables.Cell / AbyssTables.Lattice), (int)Math.Round(cellY * AbyssTables.Cell / AbyssTables.Lattice));

    /// <summary>The world position a crack's or the pit's Positioned carries: the lattice point in world units [capture].</summary>
    static (float X, float Y) LatticeWorld((int X, int Y) lattice) => (lattice.X * (float)AbyssTables.Lattice, lattice.Y * (float)AbyssTables.Lattice);

    static (int X, int Y) CellMid((int X, int Y) a, (int X, int Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    static int DirIndex(int dx, int dy) => Array.IndexOf(Dirs, (Math.Sign(dx), Math.Sign(dy)));

    static int Turn(int from, int to) { int t = ((to - from) % 8 + 8) % 8 * 45; return t > 180 ? t - 360 : t; }

    static float Rotation(int index) => (index % 8) * MathF.PI / 4;

    static double Distance((int X, int Y) a, (int X, int Y) b) => double.Hypot(a.X - b.X, a.Y - b.Y);

}
