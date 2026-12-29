using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

namespace GameServer.Modules.Expedition;

/// <summary>
/// The Expedition encounter of a map or campaign area: plan → reveal → placing → chain → fight → over.
/// <para>
/// The encounter belongs to the instance (<see cref="InstanceState"/>), as the Simulacrum does: it is set up once, replayed to
/// every player who enters (the monster types, the ruleset's messages, and the area's own object records for the objects), and
/// goes with the instance or the module's unload, never with a player leaving, except for the faction leader's bodies, which go when the last player leaves. Its objects are the area's: every create,
/// update and removal goes through SendWorldCreate / SendWorldRecord / SendWorldRemoval, so lockstep frames and late joiners
/// stay in order; an object of a new area of the same instance is created again from its piece.
/// </para>
/// <para>
/// The encounter stands where the area's own terrain puts it. An instance that rolls one is played with the
/// ExpeditionPlugin terrain plugin state (<see cref="PluginStates"/>); the client's generation then places the league's
/// encounter room, and so does the Gateway's (LevelGenerator.LeaguePluginFeature). The room's one server object line is
/// the detonator: the cell the official server creates it at (official MapWorldsForbiddenWoods seed 1304805886: the room
/// at tile (35, 26) rotation 0, the line's cell (839, 631) and the detonator create's cell the same), and the only thing
/// that names the detonator's type to the client (<see cref="DetonatorType"/>). So the encounter is placed only where the
/// layout holds that room (<see cref="RoomDetonator"/>).
/// </para>
/// <para>
/// Times are seconds (a capture's 30-frame steps divided by 30); distances are cells.
/// </para>
/// </summary>
public sealed class ExpeditionEncounter : IDisposable
{
    static readonly string[] ExpeditionFuseScaleInputs = ["fuse_inc_pct"];

    static double ComputeExpeditionFuseScale(int fuseIncPct)
    {
        double code = Math.Clamp(Math.Max(0.1d, (100d + fuseIncPct) / 100d), 0.1d, 4d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_expedition_fuse_scale", code, ExpeditionFuseScaleInputs,
            [fuseIncPct]);
        return Math.Clamp(value, 0.1, 4);
    }

    static readonly string[] ExpeditionPlaceRangeInputs = ["base_range", "extreme", "inc_pct"];

    static double ComputeExpeditionPlaceRange(double baseRange, int extreme, int incPct)
    {
        double code = baseRange * Math.Max(0.1d, 1d + ((extreme != 0 ? 100d : 0) + incPct) / 100d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_expedition_place_range_live", code, ExpeditionPlaceRangeInputs,
            [baseRange, extreme, incPct]);
        return Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] ExpeditionBlastRadiusInputs = ["base_radius", "extreme", "inc_pct"];

    static int ComputeExpeditionBlastRadius(double baseRadius, int extreme, int incPct)
    {
        int code = (int)Math.Clamp(Math.Floor(baseRadius * Math.Max(0d, 1d + ((extreme != 0 ? 200d : 0) + incPct) / 100d)), 1, 255);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_expedition_blast_radius_live", code, ExpeditionBlastRadiusInputs,
            [baseRadius, extreme, incPct]);
        return (int)Math.Clamp(value, 1, 255);
    }

    public enum Stage { Hidden, Placing, Chain, Fight, Over }
    public sealed record Reward(bool Runic, int Remnants);

    public sealed record Marker((int X, int Y) Cell, ExpeditionTables.MarkerKind Kind, ExpeditionTables.ChestTier Tier,
        string ChestType, uint Id, double Rotation = 0, string Ao = "");
    /// <summary>A remnant and the modifiers it carries (<see cref="ExpeditionTables.RollRelicMods"/>): they go out in its
    /// create's ObjectMagicProperties, their stats are summed in the <c>0x74 03</c> summary of the remnants a placement
    /// covers, and once a blast destroys the remnant they apply to everything that blast and the later ones dig up
    /// (ClientStrings <c>ExpeditionRemnantModifiersFunctionText</c>).</summary>
    public sealed record Remnant((int X, int Y) Cell, IReadOnlyList<ExpeditionTables.RelicMod> Mods, uint Id,
        double Rotation = 0, string Ao = "");
    public sealed record Plan((int X, int Y) Detonator, float Rotation, string FactionId, int Explosives,
        List<Marker> Markers, List<Remnant> Remnants, (int MinX, int MinY, int MaxX, int MaxY) Box,
        List<(int X, int Y, byte Size)> Dirt)
    {
        public byte Radius { get; init; } = (byte)ExpeditionTables.BlastRadius;
        public double PlaceRange { get; init; } = ExpeditionTables.PlaceRange;
        public double FuseBurnScale { get; init; } = 1.0;
        public bool IsLogbook { get; init; }
        public List<ExpeditionTables.WorldBox> ObstructedBoxes { get; init; } = [];
    }

    /// <summary>Payload raised when an explosive blast first overlaps an <c>expedition_obstructed</c> room box
    /// (e.g. Logbook subterranean entrances or Medved/Vorana surface boss chambers).</summary>
    public sealed record ObstructedBlastContext(Player Player, string FactionId, int AreaLevel,
        ExpeditionTables.WorldBox Box, (int X, int Y) BlastCell, byte BlastRadius,
        IReadOnlyList<(uint Stat, int Value)> ActiveRemnantStats,
        IReadOnlyList<ExpeditionTables.RelicMod> BrokenRemnantMods);

    /// <summary>Invoked whenever an explosive blast first overlaps an <c>expedition_obstructed</c> room box.</summary>
    public event Func<ObstructedBlastContext, Task>? ObstructedAreaBlasted;

    /// <summary>Invoked for every exploded Expedition charge (<c>player, x, y, radius</c>) after broken remnants update.</summary>
    public event Func<Player, int, int, int, Task>? ExplosiveDetonated;

    /// <summary>Invoked when an Expedition encounter transitions to <see cref="Stage.Over"/> (<c>Player, FactionId, IsLogbook</c>).</summary>
    public event Func<Player, string, bool, Task>? EncounterCompleted;

    sealed class Chest
    {
        public required ExpeditionTables.ChestTier Tier;
        public required (int X, int Y) Cell;
        public required string Type;
        /// <summary>The summed stats of the remnants destroyed by the time this chest was dug.</summary>
        public IReadOnlyList<(uint Stat, int Value)> Mods = [];
        public bool Ready;
        public bool Opened;
        public uint VisualId;
    }

    /// <summary>An object of the encounter and how its create is written, so a new area of the instance gets it again.</summary>
    sealed class Piece(uint id, string type, string note, Func<byte[]?> blob)
    {
        public uint Id => id;
        public string Type => type;
        public string Note => note;
        public Func<byte[]?> Blob => blob;
    }

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        // What the layout says (decided once).
        public bool Checked, Placed;
        public string Owner = "";
        public bool Made, Failed;
        public Plan? Plan;
        public GameArea? Area;
        public Stage Stage = Stage.Hidden;
        public bool Revealed;
        public uint DetonatorId;
        public readonly Dictionary<uint, Piece> Pieces = [];
        public readonly List<(int X, int Y)> Explosives = [];
        public readonly List<uint> ExplosiveIds = [];
        /// <summary>The fuses and poles that lead to each explosive, removed with its blast.</summary>
        public readonly List<List<uint>> Chains = [];
        public int Left;
        public double Clock;
        public readonly List<(double At, string Action, int Index)> Queue = [];
        public readonly HashSet<int> Dug = [];
        public readonly HashSet<int> Broken = [];
        public readonly HashSet<int> UnearthedBoxes = [];
        public readonly Dictionary<uint, Chest> Chests = [];
        public int Blasts;
        public bool MonstersAppearingSent;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, SpawnedMonster> Monsters = [];
        /// <summary>The faction leader spawned as a monster in this area: 0 when not spawned.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, Reward> Rewards = [];
        public SavedBody[]? PendingBodies;
        public uint LeaderId;
        /// <summary>Where the leader stands, and the talk entry its monster body is registered under.</summary>
        public (int X, int Y) LeaderCell;
        public NpcCatalog.Npc? LeaderNpc;
        public int LeaderBodySize;
    }

    const string SaveKey = "Expedition.encounter.v1";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    sealed record SavedPiece(uint Id, string Type, string Note, byte[] Blob);
    sealed record SavedBody(uint Id, int Variety, int X, int Y, Reward Reward);
    sealed record Saved(string Owner, Plan? Plan, Stage Stage, bool Revealed, uint Detonator,
        SavedPiece[] Pieces, (int X, int Y)[] Explosives, uint[] ExplosiveIds, List<uint>[] Chains,
        int Left, double Clock, (double At, string Action, int Index)[] Queue, int[] Dug, int[] Broken,
        Dictionary<uint, Chest> Chests, int Blasts, SavedBody[] Bodies, int[]? UnearthedBoxes = null);

    static void Persist(Player player, State state)
    {
        if (state.Plan is null) return;
        SavedBody[] bodies;
        lock (state)
        {
            var live = new List<SavedBody>();
            foreach (var (id, reward) in state.Rewards)
                if (player.Area.Monsters.TryGetValue(id, out var body) && !body.Dead && body.Life > 0 && body.Variety is { } variety)
                {
                    var at = body.Walk.Position(AreaTime(player));
                    live.Add(new(id, variety.Row, at.X, at.Y, reward));
                }
            if (state.PendingBodies is { } pending) live.AddRange(pending);
            bodies = [.. live];
        }
        player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(new Saved(state.Owner, state.Plan, state.Stage,
            state.Revealed, state.DetonatorId,
            [.. state.Pieces.Values.Select(p => (Piece: p, Blob: p.Blob())).Where(p => p.Blob is not null)
                .Select(p => new SavedPiece(p.Piece.Id, p.Piece.Type, p.Piece.Note, p.Blob!))],
            [.. state.Explosives], [.. state.ExplosiveIds], [.. state.Chains], state.Left, state.Clock, [.. state.Queue],
            [.. state.Dug], [.. state.Broken], state.Chests, state.Blasts, bodies, [.. state.UnearthedBoxes]), Json);
    }

    static void BindBodies(Player player, State state)
    {
        if (state.PendingBodies is null) return;
        lock (state)
        {
            if (state.PendingBodies is not { } pending) return;
            var used = new HashSet<uint>(state.Rewards.Keys);
            var held = HeldBackLocked(player);
            var remaining = new List<SavedBody>();
            foreach (var body in pending)
            {
                var match = player.Area.Monsters.FirstOrDefault(p => !used.Contains(p.Key) && !p.Value.Dead
                    && p.Value.Variety?.Row == body.Variety && (p.Key == body.Id
                        || Distance(p.Value.Walk.Position(AreaTime(player)), (body.X, body.Y)) <= 4));
                if (match.Value is not null)
                {
                    used.Add(match.Key); state.Monsters[match.Key] = match.Value; state.Rewards[match.Key] = body.Reward;
                }
                else if (held.Any(h => h.Variety == body.Variety && Distance((h.X, h.Y), (body.X, body.Y)) <= 4))
                {
                    remaining.Add(body);
                }
            }
            state.PendingBodies = remaining.Count > 0 ? [.. remaining] : null;
        }
    }

    static State Restore(Player player, string text)
    {
        var saved = JsonSerializer.Deserialize<Saved>(text, Json)!;
        byte areaLevel = AreaLevel(player);
        var restoredPlan = saved.Plan is { Explosives: > byte.MaxValue } planWithOverflow
            ? planWithOverflow with { Explosives = byte.MaxValue }
            : saved.Plan;
        var state = new State
        {
            Checked = true, Placed = true, Made = true, Owner = saved.Owner, Plan = restoredPlan,
            Stage = saved.Stage, Revealed = saved.Revealed, DetonatorId = saved.Detonator,
            Left = saved.Left, Clock = saved.Clock, Blasts = saved.Blasts,
            PendingBodies = saved.Bodies.Length > 0 ? saved.Bodies : null,
        };
        state.Explosives.AddRange(saved.Explosives); state.ExplosiveIds.AddRange(saved.ExplosiveIds);
        state.Chains.AddRange(saved.Chains); state.Queue.AddRange(saved.Queue);
        state.Dug.UnionWith(saved.Dug); state.Broken.UnionWith(saved.Broken);
        if (saved.UnearthedBoxes is { } unearthed) state.UnearthedBoxes.UnionWith(unearthed);
        foreach (var (id, chest) in saved.Chests) state.Chests[id] = chest;
        foreach (var piece in saved.Pieces)
        {
            Func<byte[]?> blob = () => piece.Blob;
            if (piece.Type == DetonatorType && state.Plan is { } plan)
                blob = () => ExpeditionWire.Object(DetonatorType, plan.Detonator, plan.Rotation, animated: 0x40,
                    interaction: (byte)(state.Stage < Stage.Chain ? 1 : 0), stateValues: DetonatorStates(state),
                    hideMinimapIcon: state.Stage >= Stage.Chain);
            else if ((state.Chests.TryGetValue(piece.Id, out var chestById) ? chestById : state.Chests.Values.FirstOrDefault(c => c.VisualId == piece.Id)) is { } chest)
                blob = () => ExpeditionWire.Object(chest.Type, chest.Cell, 0, areaLevel,
                    interaction: (byte)(chest.Ready && !chest.Opened ? 1 : 0), stateValues: [chest.Opened ? 3 : chest.Ready ? 2 : 1],
                    hideMinimapIcon: chest.Opened, opened: chest.Opened);
            else if (piece.Type == RelicType && state.Plan?.Remnants.FirstOrDefault(r => r.Id == piece.Id) is { } remnant)
            {
                int remnantIndex = state.Plan.Remnants.IndexOf(remnant);
                string relicAo = string.IsNullOrEmpty(remnant.Ao) ? ExpeditionTables.RelicAo : remnant.Ao;
                blob = () => ExpeditionWire.Object(RelicType, remnant.Cell, remnant.Rotation, ao: relicAo,
                    mods: [.. remnant.Mods.Select(m => new ItemMod(ModSection.Explicit, m.Hash, m.Values))],
                    stateValues: state.Broken.Contains(remnantIndex) ? BrokenRemnant : null,
                    hideMinimapIcon: state.Broken.Contains(remnantIndex));
            }
            state.Pieces[piece.Id] = new(piece.Id, piece.Type, piece.Note, blob);
        }
        return state;
    }

    /// <summary>The detonator's type. It is not in the client's static object register: the one file that names it is the
    /// encounter room <c>Metadata/Terrain/Leagues/Expedition/encounter.arm</c>, so it is created where that room is in the
    /// layout and nowhere else.</summary>
    public const string DetonatorType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionDetonator";
    const string ExplosiveType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionExplosive";
    const string PoleType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionConnectorPole";
    const string FuseType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionExplosiveFuse";
    const string MarkerType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionMarker";
    const string RelicType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionRelic";
    const string EffectType = ExpeditionTables.EffectType;
    const string MapOwnerFlag = "IsMapOwner";
    const string SeenNpcFlag = "SeenExpeditionNPC";
    const string PrimedFlag = "ExpeditionTutorialPrimed";
    const string RemnantPlacedFlag = "ExpeditionTutorialRemnantExplosivePlaced";
    const string DetonatedFlag = "ExpeditionTutorialDetonated";
    const string RemnantExplodedFlag = "ExpeditionTutorialRemnantExploded";
    const string CompletedInAreaFlag = "ExpeditionTutorialCompletedInThisArea";
    const string CompleteFlag = "ExpeditionEncounterComplete";
    const string Complete2Flag = "ExpeditionEncounterComplete2";
    // The encounter's own draws, apart from the packs' ("EXPD").
    const int Salt = 0x45585044;

    readonly ConditionalWeakTable<InstanceState, State> _states = new();
    readonly Func<Player, double, Task> _advance;

    public ExpeditionEncounter() => _advance = Advance;

    /// <summary>The module's unload: the encounters go with it.</summary>
    public void Dispose() => _states.Clear();

    /// <summary>The instance's encounter state, made at the first ask of an area that declares ExpeditionPlugin; null for an
    /// area that does not (a town, a hideout, any other area), which never gets one, so the checks that run for every area
    /// allocate nothing there.</summary>
    State? StateOf(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (_states.TryGetValue(instance, out var state)) return state;
        if (DeclaredFaction(player) < 0) return null;
        return _states.GetValue(instance, _ => instance.ContentState.TryGetValue(SaveKey, out var text)
            ? Restore(player, text) : new State());
    }

    public bool MeetsMapRewardRequirement(Player player) =>
        StateOf(player) is { Stage: Stage.Over, Broken.Count: >= 3 };

    public bool IsActivePause(Player player) =>
        player.Instance is { } instance && _states.TryGetValue(instance, out var state) && state.Stage is Stage.Chain or Stage.Fight;

    /// <summary>Whether <paramref name="player"/>'s current instance is a Logbook Expedition area.</summary>
    public bool IsLogbookInstance(Player player) =>
        StateOf(player) is { Plan.IsLogbook: true } || IsLogbook(player);

    /// <summary>Returns the currently summed stats of all Remnants destroyed so far in this instance.</summary>
    public IReadOnlyList<(uint Stat, int Value)> ActiveRemnantStats(Player player)
    {
        if (StateOf(player) is not { Plan: { } plan } state) return [];
        lock (state)
            return ExpeditionTables.SumStats(state.Broken
                .Where(i => i >= 0 && i < plan.Remnants.Count)
                .SelectMany(i => plan.Remnants[i].Mods));
    }

    /// <summary>
    /// The terrain plugin state a new instance of <paramref name="areaId"/> is played with: ExpeditionPlugin's, for one of
    /// the four factions, when the area's chance (its WorldAreaLeagueChances column for CoreLeagues row 21: 8 in a map, 12
    /// to 15 in Acts 6 to 10, 0 in Acts 1 to 5 and a town) gives it an encounter. Null otherwise. CoreLeagues marks the row
    /// "not rolled" (+0xa0), so the client's own roll (<see cref="LeagueChances.Count"/>) never gives one: the encounter is
    /// what the server declares with the plugin. [estimate] the faction is drawn uniformly. The roll also honours what a map
    /// switches off (MapDisableLeagues, AtlasKeystoneNoExtraContent, MapExtraContentHasNoBaseChanceToSpawn): the request names the
    /// area's stats.
    /// </summary>
    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PluginStates(string areaId, Random rng, IReadOnlyDictionary<uint, int>? areaStats = null, bool hardMode = false) =>
        PluginStates(areaId, rng, areaStats, hardMode, guaranteedFaction: null);

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PluginStates(string areaId, Random rng, IReadOnlyDictionary<uint, int>? areaStats, bool hardMode, int? guaranteedFaction)
    {
        if (ExpeditionTables.PluginId is not { } plugin || ExpeditionTables.RulesetRow is null) return null;
        int S(uint stat) => areaStats?.GetValueOrDefault(stat) ?? 0;
        // What a map switches off, as the client's own roll reads it (0x141ea8b40): the league's bit of the disabled-leagues
        // mask, nothing-more maps, the keystone, a Blighted map (seven Blight encounters and nothing else), and the league's
        // own disable stat, which still permits explicitly forced encounters.
        if ((S(Stat.MapDisableLeagues) & (1 << LeagueChances.Expedition)) != 0 || S(Stat.MapNukeEverything) != 0
            || S(Stat.AtlasKeystoneNoExtraContent) != 0 || S(Stat.IsBlightedMap) != 0) return null;
        if (guaranteedFaction is int forcedFaction && forcedFaction >= 0 && forcedFaction < ExpeditionTables.FactionIds.Length)
            return [(plugin, ExpeditionTables.PluginState(forcedFaction))];
        bool guaranteed = S(Stat.MapExpeditionLeague) > 0 || S(Stat.RunicAstrolabeEnabledMap) > 0;
        if (!guaranteed && S(Stat.MapDisableExpeditionFromChance) != 0) return null;
        // The area's own chance (WorldAreaLeagueChances, the Ruthless column in a hard-mode league). A test's forced chance
        // replaces it only where the area has one: a town, a hideout and a boss arena have a row of zeros and never roll.
        int natural = LeagueChances.Current.ChanceOf(areaId, LeagueChances.Expedition, hardMode).Chance;
        int baseChance = S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 || natural <= 0 ? 0 : ForcedChance() ?? natural;
        if (!guaranteed)
        {
            long chance = baseChance * Math.Max(0L, 100L + S(Stat.MapLeagueBaseChancePlusPctFinal)) / 100
                + AdditionalLeagueChance(areaId, LeagueChances.Expedition, areaStats, S(Stat.MapExpeditionEncounterAdditionalChancePct));
            long multiplier = Math.Max(0L, 100L + S(Stat.MapExpeditionEncounterChancePlusPct));
            // A product of 10000 already guarantees a roll, including for stacked map modifiers.
            long percent = Math.Clamp(chance, 0L, 10000L) * Math.Min(multiplier, 10000L) / 100;
            if (percent == 0 || (percent < 100 && rng.Next(100) >= percent)) return null;
        }
        return [(plugin, ExpeditionTables.PluginState(PickFaction(rng, S)))];
    }

    static int PickFaction(Random rng, Func<uint, int> stat)
    {
        if (stat(Stat.MapExpeditionLeadByDannig) > 0) return 3;
        if (stat(Stat.MapExpeditionFaction) is int forced && forced >= 1 && forced <= ExpeditionTables.FactionIds.Length)
            return forced - 1;
        Span<int> weights =
        [
            Math.Max(0, 100 + stat(Stat.MapExpeditionGwennenEncounterChancePlusPct)),
            Math.Max(0, 100 + stat(Stat.MapExpeditionTujenEncounterChancePlusPct)),
            Math.Max(0, 100 + stat(Stat.MapExpeditionRogEncounterChancePlusPct)),
            Math.Max(0, 100 + stat(Stat.MapExpeditionDanningEncounterChancePlusPct)),
        ];
        int total = weights[0] + weights[1] + weights[2] + weights[3];
        if (total <= 0) return rng.Next(ExpeditionTables.FactionIds.Length);
        int roll = rng.Next(total);
        for (int i = 0; i < weights.Length; i++)
            if ((roll -= weights[i]) < 0) return i;
        return weights.Length - 1;
    }

    /// <summary>Game_LEAGUE_CHANCES=Expedition=100: a test's chance, as LeagueChances.Count reads it for the rolled rows.</summary>
    static int? ForcedChance() => LeagueChances.Forced("Expedition");

    /// <summary>The faction the instance's ExpeditionPlugin state names, or −1 when the area is played without one.</summary>
    static int DeclaredFaction(Player player) =>
        ExpeditionTables.PluginId is { } plugin && ServerLevels.PluginStatesOf(player.Layout.Id, player.Seed) is { } states
            && states.TryGetValue(plugin, out var state) ? ExpeditionTables.FactionOf(state) : -1;

    /// <summary>Whether the current area is a Logbook encounter (one of <c>ExpeditionAreas</c> WA 1810..1824,
    /// Dannig / <c>RandomContentLogbook</c> run, or <c>ExpeditionPlugin</c> state bit 1 set).</summary>
    static bool IsLogbook(Player player) =>
        ExpeditionLogbookRun.IsLogbookInstance(player)
        || ExpeditionTables.IsLogbookArea(player.Layout.Id)
        || (ExpeditionTables.PluginId is { } plugin && ServerLevels.PluginStatesOf(player.Layout.Id, player.Seed) is { } states
            && states.TryGetValue(plugin, out var state) && ExpeditionTables.IsLogbookState(state));

    /// <summary>Runic Astrolabe empowerment tier on the current map (<c>runic_astrolabe_enabled_map</c> /
    /// <c>map_astrolabe_expedition_monster_reward_and_difficulty</c>).</summary>
    public static int RunicAstrolabeTier(MapMods? mapMods)
    {
        if (mapMods is null) return 0;
        int difficulty = mapMods.Get(Stat.MapAstrolabeExpeditionMonsterRewardAndDifficulty);
        int enabled = mapMods.Get(Stat.RunicAstrolabeEnabledMap) > 0 ? 1 : 0;
        return Math.Max(0, Math.Max(difficulty, enabled));
    }

    /// <summary>The detonator the area's own layout holds: the <see cref="DetonatorType"/> line of the encounter room the
    /// generation placed, with a negative angle taken as the same turn above zero (the official create's f32 is 3π/2 for
    /// the line's −π/2). Null when the layout has no such room.</summary>
    public static ((int X, int Y) Cell, float Rotation)? RoomDetonator(AreaLayout layout)
    {
        foreach (var o in layout.Level?.RoomObjects ?? [])
            if (o.Type == DetonatorType)
                return ((o.X, o.Y), o.Rotation < 0 ? o.Rotation + MathF.Tau : o.Rotation);
        return null;
    }

    /// <summary>Whether this instance's area gets the encounter: it declares ExpeditionPlugin and the layout holds its room.
    /// Decided once per instance. The first to ask also names the owner: the map's, or the player whose entry came first.</summary>
    static bool Placed(Player player, State state)
    {
        if (state.Checked) return state.Placed;
        lock (state)
        {
            if (state.Checked) return state.Placed;
            state.Placed = DeclaredFaction(player) >= 0 && RoomDetonator(player.Layout) is not null;
            state.Owner = MapRunOf(player)?.Owner is { Length: > 0 } owner ? owner : CharacterName(player);
            state.Checked = true;
            return state.Placed;
        }
    }

    /// <summary>The client's own IsMapOwner (QuestFlags row 2020) for the owner of an encounter's instance: the client sends
    /// no placement without it. It is the area's grant (GameEvents.AreaQuestFlags), not the character's saved flag, so the
    /// Deepwater clean-up of that flag at every other entry does not touch it. The two official map and campaign captures
    /// show the flag in the owner's flag set in every area.</summary>
    public IReadOnlyList<string> QuestFlags(Player player) =>
        StateOf(player) is { } state && Placed(player, state) && IsOwner(player, state) ? OwnerFlags : NoFlags;

    // Kept arrays: the answer is read for every quest flag the combat code asks for (GameEvents.HasAreaQuestFlag).
    static readonly string[] OwnerFlags = [MapOwnerFlag], NoFlags = [];

    static bool IsOwner(Player player, State state) =>
        string.Equals(state.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    /// <summary>ExpeditionRules for the area header (0x1d) where a regular map/campaign encounter is placed; Logbook
    /// runs attach Ruleset 116 once via <see cref="ExpeditionLogbookRun.HeaderRuleset"/> or <c>AtlasAnomalies</c>.
    /// The ruleset needs the plugin: without ExpeditionPlugin the client stops with "ExpeditionPlugin not found!".</summary>
    public (byte Row, byte? PreloadGroup)? HeaderRuleset(Player player) =>
        !IsLogbook(player) && StateOf(player) is { } state && Placed(player, state) && ExpeditionTables.RulesetRow is { } row
            ? (row, null) : null;

    /// <summary>Makes the encounter's plan synchronously when the entry messages need it before 0x21. Only the plan and the
    /// explosives left are set: the detonator's object id is taken by <see cref="Ensure"/>, which fills it in when the plan
    /// was made here. Makes the plan once per instance; it is deterministic for the layout and seed, so the same call later
    /// makes the same plan.</summary>
    static bool EnsurePlan(Player player, State state)
    {
        lock (state)
        {
            if (state.Made || state.Failed) return state.Made;
            var plan = MakePlan(player, AreaLevel(player));
            if (plan is null)
            {
                Console.WriteLine($"[gateway] Expedition: no site in {player.Layout.Id}");
                state.Failed = true;
                return false;
            }
            state.Plan = plan;
            state.Left = plan.Explosives;
            state.Made = true;
            return true;
        }
    }

    /// <summary>The entry records of the encounter as it stands, sent before 0x21 with the area entry list (<see cref="OnPlayerEntered"/>
    /// no longer sends them). The official's entry sends the first four row-116 records (00 state, 04 dirt, 03 summary,
    /// 08 box) before the 0x21 that carries the area; the plan is made synchronously here, so the same call later makes the
    /// same plan. No 0x001f: the ruleset is in the 0x1d header (<see cref="HeaderRuleset"/>).</summary>
    public IEnumerable<(string Log, byte[] Message)> EntryRecords(Player player)
    {
        if (StateOf(player) is not { } state || !Placed(player, state)) yield break;
        if (!EnsurePlan(player, state) || state.Plan is not { } plan) yield break;
        foreach (var (what, message) in Replay(state, plan))
            yield return (what, message);
    }

    static byte AreaLevel(Player player) =>
        (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

    static Random Rng(Player player, int purpose) =>
        new(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ Salt ^ purpose);

    static byte[] Rules(byte[] payload) => InstanceRulesets.Data(ExpeditionTables.RulesetRow!.Value, payload);

    static double Distance((int X, int Y) a, (int X, int Y) b) =>
        Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static IEnumerable<Player> Clients(Player player) =>
        InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance) && Current(c));

    /// <summary>One message of the ruleset to every client of the instance.</summary>
    static async Task Broadcast(Player player, byte[] payload, string log)
    {
        var framed = Rules(payload);
        foreach (var peer in Clients(player))
        {
            try { await Send(peer, framed, log); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static bool HasOtherPresentClient(Player player) =>
        InGame.Keys.Any(c => !ReferenceEquals(c, player) && c.HasClient && ReferenceEquals(c.Instance, player.Instance) && !c.Closed && !c.LeavingArea);

    // ---- Setup and replay ----------------------------------------------------------------------------------------------

    /// <summary>The area was generated (its first player's entry): the encounter is made once for the instance, and set in
    /// this area when it is a new one.</summary>
    public async Task OnAreaGenerated(Action<string> log, Player player)
    {
        if (StateOf(player) is not { } state || !Placed(player, state)) return;
        await state.Gate.WaitAsync();
        try { await Ensure(log, player, state); }
        finally { Persist(player, state); state.Gate.Release(); }
    }

    /// <summary>A player entered: the monster types the markers can raise. The ruleset's records went out before 0x21, with the
    /// area entry list, and again here once the encounter is under way: a broadcast skips a player who is still being sent their
    /// entry. The objects reach the player through the area's object records.</summary>
    public async Task OnPlayerEntered(Action<string> log, Player player)
    {
        if (StateOf(player) is not { } state || !Placed(player, state))
        {
            // Scrub stale Expedition tutorial session flags left behind by a crash or ungraceful disconnect.
            await SyncTutorialFlags(player, null);
            return;
        }
        await state.Gate.WaitAsync();
        try
        {
            // A module loaded into a running area has had no AreaGenerated.
            await Ensure(log, player, state);
            if (state.Plan is not { } plan) return;
            var types = new List<(ushort Row, byte Level)>();
            byte level = AreaLevel(player);
            bool hasFaridun = plan.Markers.Any(m => m.Kind is ExpeditionTables.MarkerKind.FaridunRegular or ExpeditionTables.MarkerKind.FaridunElite);
            foreach (int row in ExpeditionTables.VarietiesOf(plan.FactionId, includeFaridun: hasFaridun))
                if (Monsters.Find(row.ToString()) is { Supported: true } variety) types.Add(((ushort)variety.Row, level));
            if (types.Count > 0) await Send(player, InstanceEntities.MonsterTypes(types, preload: 0), "0x0020 Expedition monsters");
            await SpawnLeader(log, player, state, plan, level);
            RegisterLeader(player, state);
            await SyncTutorialFlags(player, state);
            if (state.Stage != Stage.Hidden)
                foreach (var (what, message) in Replay(state, plan)) await Send(player, message, what);
            if (player.HasClient && !player.Closed && !player.LeavingArea && player.Connection.CanReceiveArea)
            {
                foreach (var (chestId, chest) in state.Chests)
                {
                    if (!chest.Opened || !ExpeditionTables.ObjectType(chest.Type).Components.Contains("Chest")) continue;
                    if (player.Closed || player.LeavingArea || !player.Connection.CanReceiveArea) break;
                    uint visualId = chest.VisualId != 0 ? chest.VisualId : chestId;
                    try
                    {
                        await Private(player, () => SendWorldRecord(player, visualId,
                            () => InstanceProtocol.ChestUpdate(visualId, opened: true, locked: false, stage: 0, openerId: 0),
                            $"0x01bd Expedition chest 0x{visualId:x} already opened (late viewer)"));
                    }
                    catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        finally { Persist(player, state); state.Gate.Release(); }
    }

    /// <summary>A player is about to leave the area or the game: the leader stops being theirs to talk to at once,
    /// and when nobody stays in the instance its bodies go too, so a later entry spawns one leader only. A party
    /// member who stays keeps the leader standing.</summary>
    public async Task OnPlayerLeaving(Action<string> log, Player player, string why)
    {
        if (StateOf(player) is not { } state || !Placed(player, state)) return;
        await state.Gate.WaitAsync();
        try
        {
            await SyncTutorialFlags(player, null);
            BindLeader(player, state);
            if (state.LeaderId == 0) return;
            uint leader = state.LeaderId;
            // This player's talk entry goes whatever the others do: the client leaving has no use for it.
            lock (player.Npcs)
            {
                player.Npcs.Remove(leader);
                EndNpcTalk(player, leader);
            }
            // Anyone still in the instance keeps the leader: only the last one out removes its bodies.
            if (HasOtherPresentClient(player)) return;
            int leaderMi = -1;
            if (player.Area.Monsters.TryGetValue(leader, out var leaderBody) && leaderBody.Variety is { } lv)
                leaderMi = lv.ComponentsOrBase.ToList().IndexOf("MinimapIcon");
            if (player.Area.Monsters.Remove(leader, out var body)) { body.Dead = true; body.Life = 0; body.ActionGeneration++; }
            player.Instance.World.MonsterOrigins.TryRemove(leader, out _);
            if (!player.Closed && !player.Connection.WorldOutput.Closed)
            {
                if (leaderMi >= 0)
                    await SendWorldRecord(player, leader, InstanceEntities.HideMinimapIcon(leader, (byte)leaderMi),
                        $"0x02bc hide Expedition leader 0x{leader:x} minimap icon");
                await SendWorldRemoval(player, leader, $"Expedition leader 0x{leader:x} removed: {why}");
            }
            state.LeaderId = 0;
            state.LeaderNpc = null;
            log($"{player.Layout.Id}: expedition leader 0x{leader:x} goes: {why}");
        }
        finally
        {
            Persist(player, state);
            if (!HasOtherPresentClient(player)) _states.Remove(player.Instance);
            state.Gate.Release();
        }
    }

    async Task Ensure(Action<string> log, Player player, State state)
    {
        if (!EnsurePlan(player, state)) return;
        if (state.DetonatorId == 0) state.DetonatorId = player.TakeObjectId();
        // A new area of the instance (every one of its clients left and it was generated again) has none of the objects.
        if (state.Made && !ReferenceEquals(state.Area, player.Area))
        {
            state.Area = player.Area;
            state.LeaderId = 0;
            state.LeaderNpc = null;
            foreach (var piece in state.Pieces.Values.ToList())
                if (!player.Area.Objects.Has(piece.Id)) await Show(player, piece);
        }
        BindBodies(player, state);
    }

    // ---- The faction leader ----------------------------------------------------------------------------------------------

    /// <summary>The leader's cell from the detonator's, and the way it faces: the same in every measured encounter.</summary>
    const int LeaderCellDx = 17, LeaderCellDy = 3;
    const float LeaderFacing = 5.2360f;

    /// <summary>The leader's monster variety for each of the four Expedition factions.</summary>
    static string? LeaderType(string factionId) => factionId switch
    {
        "Faction1" => "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionGwennen_",
        "Faction2" => "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionTujen",
        "Faction3" => "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionRog",
        "Faction4" => "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionDannig",
        _ => null,
    };

    /// <summary>The talk entry for a leader spawned as a monster: the talk-owning NPC row of the faction
    /// (Gambler for Faction1, Haggler for Faction2, Dealer for Faction3, Saga for Faction4), so TalkSource resolves its dialogue options. Only when the
    /// catalog has no such row does the entry fall back to the synthetic one, whose Row -1 resolves nothing;
    /// the interaction size comes from the monster body, not the entry.</summary>
    static NpcCatalog.Npc LeaderNpc(string factionId, MonsterCatalog.Variety variety)
    {
        if (LeaderTalkId(factionId) is { } talkId && Npcs.Find(talkId) is { } npc && npc.Id == talkId) return npc;
        return new(-1, variety.Id, variety.Name, null, null, 1);
    }

    /// <summary>The talk-owning NPC row for each Expedition faction.</summary>
    static string? LeaderTalkId(string factionId) => factionId switch
    {
        "Faction1" => "Metadata/NPC/League/Expedition/Gambler",
        "Faction2" => "Metadata/NPC/League/Expedition/Haggler",
        "Faction3" => "Metadata/NPC/League/Expedition/Dealer",
        "Faction4" => "Metadata/NPC/League/Expedition/Saga",
        _ => null,
    };

    /// <summary>Spawns the faction's leader once per area, at the detonator's cell + (17, 3) and facing
    /// 5.2360 rad. The leader is a friendly, scripted monster with the talk flag, so it stands where it is put and can be
    /// talked to; its id is registered for every player who enters (see <see cref="RegisterLeader"/>). An unmeasured faction,
    /// or a leader type the catalog does not know, spawns nothing.</summary>
    static bool BindLeader(Player player, State state)
    {
        if (state.Plan is not { } plan || LeaderType(plan.FactionId) is not { } type) return false;
        var found = player.Area.Monsters.FirstOrDefault(p => !p.Value.Dead && p.Value.Life > 0
            && !p.Value.Hostile && p.Value.Variety?.Id == type);
        if (found.Value?.Variety is not { } variety) return false;
        state.LeaderId = found.Key;
        state.LeaderCell = found.Value.Walk.Position(AreaTime(player));
        state.LeaderNpc = LeaderNpc(plan.FactionId, variety);
        state.LeaderBodySize = Math.Clamp(variety.ObjectSize - 1, 0, 127);
        return true;
    }

    async Task SpawnLeader(Action<string> log, Player player, State state, Plan plan, byte level)
    {
        if (BindLeader(player, state) || state.LeaderId != 0 || LeaderType(plan.FactionId) is not { } type) return;
        if (Monsters.Find(type) is not { Supported: true } variety)
        {
            log($"{player.Layout.Id}: expedition leader {type}: unknown or unsupported variety");
            return;
        }
        var roomSpot = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type.Equals(type, StringComparison.OrdinalIgnoreCase));
        var at = roomSpot is not null
            ? Floor(player.Layout, (roomSpot.X, roomSpot.Y))
            : Floor(player.Layout, (plan.Detonator.X + LeaderCellDx, plan.Detonator.Y + LeaderCellDy));
        float facing = roomSpot is not null
            ? (roomSpot.Rotation < 0 ? roomSpot.Rotation + MathF.Tau : roomSpot.Rotation)
            : LeaderFacing;
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, unrisen: false, rotation: facing, scripted: true, instanceOwned: true,
            shape: m => m with { HasDialogue = true });
        if (id == 0) return;
        if (player.Area.Monsters.TryGetValue(id, out var body)) at = body.Walk.Position(AreaTime(player));
        state.LeaderId = id;
        state.LeaderCell = at;
        state.LeaderNpc = LeaderNpc(plan.FactionId, variety);
        state.LeaderBodySize = Math.Clamp(variety.ObjectSize - 1, 0, 127);
    }

    /// <summary>Registers the leader's monster body in this player's talk dictionary, so a click on it opens the dialogue.
    /// One entry per player: the body is the instance's, the dictionary is the player's.</summary>
    static void RegisterLeader(Player player, State state)
    {
        if (state.LeaderId == 0 || state.LeaderNpc is null) return;
        lock (player.Npcs)
        {
            if (player.Npcs.ContainsKey(state.LeaderId)) return;
            player.Npcs[state.LeaderId] = new SpawnedNpc(state.LeaderNpc, state.LeaderCell.X, state.LeaderCell.Y)
            {
                MonsterBodySize = state.LeaderBodySize,
            };
        }
    }

    /// <summary>Syncs Expedition tutorial session flags for one player (clearing on leave) and grants persistent
    /// completion flags when the encounter finishes.</summary>
    static async Task SyncTutorialFlags(Player player, State? state)
    {
        if (player.Closed) return;
        bool seen = state is { Stage: >= Stage.Placing };
        bool primed = state is { Plan: { } p } && state.Explosives.Count >= p.Explosives;
        bool remnantPlaced = state is { Plan: { } plan, Explosives.Count: > 0 } && Covered(plan, state.Explosives).Count > 0;
        bool detonated = state is { Stage: >= Stage.Chain };
        bool remnantExploded = state is { Broken.Count: > 0 };
        bool completedInArea = state is { Stage: Stage.Over };
        if (ClientHasQuestFlag(player, SeenNpcFlag) != seen) await SetQuestFlags(player, [SeenNpcFlag], seen);
        if (ClientHasQuestFlag(player, PrimedFlag) != primed) await SetQuestFlags(player, [PrimedFlag], primed);
        if (ClientHasQuestFlag(player, RemnantPlacedFlag) != remnantPlaced) await SetQuestFlags(player, [RemnantPlacedFlag], remnantPlaced);
        if (ClientHasQuestFlag(player, DetonatedFlag) != detonated) await SetQuestFlags(player, [DetonatedFlag], detonated);
        if (ClientHasQuestFlag(player, RemnantExplodedFlag) != remnantExploded) await SetQuestFlags(player, [RemnantExplodedFlag], remnantExploded);
        if (ClientHasQuestFlag(player, CompletedInAreaFlag) != completedInArea) await SetQuestFlags(player, [CompletedInAreaFlag], completedInArea);
        // Reaching the leader at the detonator is meeting them: their Met- flag and their faction's league flag, which
        // the hideout NPC (HideoutNPCs) and its "Invite to Hideout" go by, are kept for good.
        if (seen && !player.LeavingArea && state!.Plan is { } meetingPlan
            && ExpeditionTables.Meetings.TryGetValue(meetingPlan.FactionId, out var meeting))
        {
            if (meeting.MetFlag is { } met && !ClientHasQuestFlag(player, met))
                await SetQuestFlags(player, [met]);
            if (meeting.LeagueFlag is int flag && !player.Character.LeagueQuestFlags.Contains(flag))
                await SetLeagueQuestFlags(player, [flag]);
        }
        if (state is { Stage: Stage.Over } && !player.LeavingArea)
        {
            if (!ClientHasQuestFlag(player, CompleteFlag))
                await SetQuestFlags(player, [CompleteFlag]);
            if (state.Broken.Count > 0 && !ClientHasQuestFlag(player, Complete2Flag))
                await SetQuestFlags(player, [Complete2Flag]);
        }
        await SyncTracker(player, state);
    }

    static Task SyncTracker(Player player, State? state)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        ushort npcRow = ExpeditionTables.GwennenTutorial?.NpcRow ?? 0;
        if (npcRow == 0) return Task.CompletedTask;
        if (state is null || state.Stage != Stage.Placing || state.Plan is not { } plan || plan.FactionId != "Faction1"
            || player.Character.HasLeagueQuestFlag(ExpeditionModule.ExpeditionTutorialCompleteLqf))
            return MissionTrackers.ClearTracker(player, npcRow, InstanceTimers.TrackerKind.MasterNpc,
                "0x015f clear Expedition tutorial tracker");
        int tagged = Covered(plan, state.Explosives).Count;
        return MissionTrackers.SendMasterTracker(player, npcRow, SeenNpcFlag,
            "ExpeditionRemnantModifiersAffectedRemnantCount", tagged, plan.Remnants.Count, showProgress: plan.Remnants.Count > 0,
            $"0x015f Expedition tutorial charges/remnants ({state.Explosives.Count}/{plan.Explosives}, remnants {tagged}/{plan.Remnants.Count})");
    }

    static async Task SendNpcBarkAsync(Player player, State state, ushort npcRow, ushort[] rows, string label,
        Func<Player, bool>? filter = null)
    {
        if (npcRow == 0 || rows.Length == 0) return;
        ushort row = rows[Random.Shared.Next(rows.Length)];
        foreach (var peer in Clients(player))
        {
            if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
            if (filter is not null && !filter(peer)) continue;
            try
            {
                await Send(peer, InstanceNpcs.TextAudio(state.LeaderId, npcRow, row),
                    $"0x01c7 {label} (row {row})");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static Task SayGwennenTutorial(Player player, State state, Func<ExpeditionTables.GwennenTutorialVoices, ushort[]> select, string what) =>
        state.Plan is { FactionId: "Faction1" } && ExpeditionTables.GwennenTutorial is { } voice
            ? SendNpcBarkAsync(player, state, voice.NpcRow, select(voice), $"Gwennen tutorial {what}",
                peer => !peer.Character.HasLeagueQuestFlag(ExpeditionModule.ExpeditionTutorialCompleteLqf))
            : Task.CompletedTask;

    static async Task SendGwennenOrLeaderBarkAsync(Player player, State state,
        Func<ExpeditionTables.GwennenTutorialVoices, ushort[]> selectTutorial, string tutorialWhat,
        Func<ExpeditionTables.FactionVoice, ushort[]> selectLeader, string leaderWhat)
    {
        if (state.Plan is not { } plan) return;
        var tutorial = plan.FactionId == "Faction1" ? ExpeditionTables.GwennenTutorial : null;
        ExpeditionTables.FactionVoices.TryGetValue(plan.FactionId, out var leader);
        ushort[]? tutorialRows = tutorial is not null ? selectTutorial(tutorial) : null;
        ushort[]? leaderRows = leader is not null ? selectLeader(leader) : null;
        ushort tutorialRow = tutorialRows is { Length: > 0 } ? tutorialRows[Random.Shared.Next(tutorialRows.Length)] : (ushort)0;
        ushort leaderRow = leaderRows is { Length: > 0 } ? leaderRows[Random.Shared.Next(leaderRows.Length)] : (ushort)0;
        foreach (var peer in Clients(player))
        {
            if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
            try
            {
                if (tutorial is not null && tutorial.NpcRow != 0 && tutorialRow != 0
                    && !peer.Character.HasLeagueQuestFlag(ExpeditionModule.ExpeditionTutorialCompleteLqf))
                {
                    await Send(peer, InstanceNpcs.TextAudio(state.LeaderId, tutorial.NpcRow, tutorialRow),
                        $"0x01c7 Gwennen tutorial {tutorialWhat} (row {tutorialRow})");
                }
                else if (leader is not null && leader.NpcRow != 0 && leaderRow != 0)
                {
                    await Send(peer, InstanceNpcs.TextAudio(state.LeaderId, leader.NpcRow, leaderRow),
                        $"0x01c7 Expedition {plan.FactionId} {leaderWhat} (row {leaderRow})");
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static async Task SyncTutorialFlagsForAll(Player player, State state)
    {
        foreach (var peer in Clients(player)) await SyncTutorialFlags(peer, state);
    }

    /// <summary>The ruleset's messages for the encounter as it stands, in the captures' entry order: 00 state, 04, 03, 08, and
    /// what the explosives placed add.</summary>
    static IEnumerable<(string Log, byte[] Message)> Replay(State state, Plan plan)
    {
        var end = state.Explosives.Count == 0 ? plan.Detonator : state.Explosives[^1];
        yield return ("0x2c9 Expedition 00 state", Rules(state.Stage switch
        {
            Stage.Hidden => ExpeditionWire.Detonator(0, plan.Detonator),
            Stage.Placing => ExpeditionWire.Active(plan.Detonator, end, (byte)plan.Explosives),
            _ => ExpeditionWire.Detonator(2, plan.Detonator),
        }));
        yield return ($"0x2c9 Expedition 04 dirt {plan.Dirt.Count}", Rules(ExpeditionWire.Dirt(plan.Dirt)));
        var covered = Covered(plan, state.Explosives);
        yield return ("0x2c9 Expedition 03", Rules(ExpeditionWire.Summary(
            ExpeditionTables.SumStats(covered.SelectMany(r => r.Mods)), covered.Count, plan.Remnants.Count)));
        yield return ("0x2c9 Expedition 08 box", Rules(ExpeditionWire.MarkersBox(plan.Box)));
        if (state.Explosives.Count > 0)
            yield return ("0x2c9 Expedition 01", Rules(ExpeditionWire.Placed(end, state.Explosives)));
        if (state.Stage >= Stage.Chain && state.Explosives.Count > 0)
        {
            var xs = state.Explosives.Select(e => e.X).ToList();
            var ys = state.Explosives.Select(e => e.Y).ToList();
            yield return ("0x2c9 Expedition 06", Rules(ExpeditionWire.ExplosivesBox((xs.Min(), ys.Min(), xs.Max() + 1, ys.Max() + 1))));
        }
    }

    static List<Remnant> Covered(Plan plan, IReadOnlyList<(int X, int Y)> explosives) =>
        [.. plan.Remnants.Where(r => explosives.Any(e => Distance(r.Cell, e) < plan.Radius))];

    // ---- The area's objects ----------------------------------------------------------------------------------------------

    /// <summary>Creates a piece in the area: the create is written with the object's create in the frame, so every client of
    /// the area has it and a later one is given it as the area's record.</summary>
    static async Task<bool> Show(Player player, Piece piece)
    {
        if (piece.Blob() is null)
        {
            Console.WriteLine($"[gateway] Expedition: no create for {piece.Type} ({piece.Note}): the type has no object_types row, "
                + "or it reads a component with no measured body");
            return false;
        }
        return await SendWorldCreate(player, piece.Id,
            () => piece.Blob() is { } blob ? InstanceEntities.CreateObject(piece.Id, InstanceEntities.ObjectTypeHash(piece.Type), blob) : null,
            $"Expedition {piece.Note}", awaitBirth: false);
    }

    /// <summary>A piece the encounter keeps (created again for a new area of the instance).</summary>
    static async Task<Piece?> Keep(Player player, State state, uint id, string type, string note, Func<byte[]?> blob)
    {
        var piece = new Piece(id, type, note, blob);
        if (!await Show(player, piece)) return null;
        state.Pieces[id] = piece;
        return piece;
    }

    /// <summary>A transient effect. It is the area's object while it lasts, so the encounter removes it as the official server
    /// does (<see cref="PlaceFrames"/> and the others, from the Advance clock); one that is not removed would be replayed to
    /// everyone who enters later. It is neither kept nor created again for a new area.</summary>
    static async Task Effect(Player player, State state, string ao, (int X, int Y) cell, string note, bool baseData, int frames)
    {
        uint id = player.TakeObjectId();
        if (await Show(player, new Piece(id, EffectType, note, () => ExpeditionWire.Object(EffectType, cell, 0, ao: ao,
                baseData: baseData ? ExpeditionTables.EffectBaseData : null))))
            Schedule(state, state.Clock + frames / ExpeditionTables.FramesPerSecond, "gone", (int)id);
    }

    /// <summary>The frames the official server keeps each effect before it removes it [capture: 5 placed explosives 30, 8
    /// blasts 46, 3 shockwaves 61].</summary>
    const int PlaceFrames = 30, BlastFrames = 46, ShockwaveFrames = 61;

    static void Schedule(State state, double at, string action, int index)
    {
        // Equal deadlines retain insertion order, including when an effect is added during detonation.
        int slot = state.Queue.Count;
        while (slot > 0 && state.Queue[slot - 1].At > at) slot--;
        state.Queue.Insert(slot, (at, action, index));
    }

    static async Task Drop(Player player, State state, uint id)
    {
        state.Pieces.Remove(id);
        await SendWorldRemoval(player, id, $"Expedition object 0x{id:x} removed");
    }

    static Task Update(Player player, uint id, byte[]? bytes, string log) =>
        bytes is null ? Task.CompletedTask : SendWorldRecord(player, id, bytes, log);

    /// <summary>Reveals the detonator, the markers and the remnants.</summary>
    async Task Reveal(Player player, State state)
    {
        if (state.Plan is not { } plan || state.Revealed) return;
        state.Revealed = true;
        // The detonator's official creates: Animated 0x40, and InteractionAction 0x01 while it can be used.
        await Keep(player, state, state.DetonatorId, DetonatorType, "detonator", () => ExpeditionWire.Object(DetonatorType, plan.Detonator,
            plan.Rotation, animated: 0x40, interaction: (byte)(state.Stage < Stage.Chain ? 0x01 : 0x00), stateValues: DetonatorStates(state),
            hideMinimapIcon: state.Stage >= Stage.Chain));
        for (int i = 0; i < plan.Markers.Count; i++)
        {
            var marker = plan.Markers[i] with { Id = player.TakeObjectId() };
            plan.Markers[i] = marker;
            bool eliteScale = marker.Kind is ExpeditionTables.MarkerKind.Elite or ExpeditionTables.MarkerKind.FaridunElite;
            await Keep(player, state, marker.Id, MarkerType, "marker", () => ExpeditionWire.Object(MarkerType, marker.Cell, marker.Rotation,
                ao: marker.Ao, scale: eliteScale ? ExpeditionTables.EliteMarkerScale : 0));
        }
        for (int i = 0; i < plan.Remnants.Count; i++)
        {
            var remnant = plan.Remnants[i] with { Id = player.TakeObjectId() };
            plan.Remnants[i] = remnant;
            int index = i;
            string relicAo = string.IsNullOrEmpty(remnant.Ao) ? ExpeditionTables.RelicAo : remnant.Ao;
            // Its modifiers as explicit mods with one value per stat [capture: all 13 remnant creates]; a destroyed one is
            // created as it stands (its StateMachine at 0, 1, 1), for an area made again.
            await Keep(player, state, remnant.Id, RelicType, "remnant", () => ExpeditionWire.Object(RelicType, remnant.Cell, remnant.Rotation,
                ao: relicAo, mods: [.. remnant.Mods.Select(m => new ItemMod(ModSection.Explicit, m.Hash, m.Values))],
                stateValues: state.Broken.Contains(index) ? BrokenRemnant : null,
                hideMinimapIcon: state.Broken.Contains(index)));
        }
    }

    static readonly int[] BrokenRemnant = [0, 1, 1];

    /// <summary>The detonator's StateMachine values for the stage [capture: 0, 1, 0 while explosives are placed, 0, 2, 1 once
    /// it is set off and 1, 2, 1 when the chain is done]; null for the type's own.</summary>
    static IReadOnlyList<int>? DetonatorStates(State state) => state.Stage switch
    {
        Stage.Placing => [0, 1, 0],
        Stage.Chain or Stage.Fight => state.Blasts >= state.Explosives.Count && state.Explosives.Count > 0 ? [1, 2, 1] : [0, 2, 1],
        Stage.Over => [1, 2, 1],
        _ => null,
    };

    static Task UpdateDetonator(Player player, State state) => Update(player, state.DetonatorId,
        DetonatorStates(state) is { } values ? ExpeditionWire.StateUpdate(state.DetonatorId, DetonatorType, values, false) : null,
        "Expedition detonator state");

    // ---- The encounter's clock -------------------------------------------------------------------------------------------

    /// <summary>Whether this player runs the instance's encounter: the live client with the lowest id, as the other league
    /// encounters do, so a party has one clock.</summary>
    static bool Drives(Player player) =>
        Current(player) && !player.Paused && player.PlayerLife > 0
        && ReferenceEquals(Clients(player).Where(c => c.PlayerLife > 0).MinBy(c => c.Id), player);

    /// <summary>The AreaTick work of an area that holds the encounter; null elsewhere.</summary>
    public Func<Player, double, Task>? TickFor(Player player) =>
        StateOf(player) is { } state && Placed(player, state) ? _advance : null;

    async Task Advance(Player player, double seconds)
    {
        if (!_states.TryGetValue(player.Instance, out var state) || state.Plan is not { } plan || state.DetonatorId == 0 || state.Stage == Stage.Over) return;
        if (!Drives(player)) return;
        await state.Gate.WaitAsync();
        var before = (state.Stage, state.Queue.Count, state.Blasts);
        try
        {
            if (state.Stage == Stage.Over) return;
            BindBodies(player, state);
            state.Clock += seconds;
            if (!state.Revealed || state.Stage == Stage.Hidden)
            {
                bool inReveal = false, inStart = false;
                foreach (var c in Clients(player))
                {
                    double d = Distance(PlayerOf(c).Position, plan.Detonator);
                    if (d <= ExpeditionTables.RevealDist) inReveal = true;
                    if (d <= ExpeditionTables.StartDist) { inStart = true; break; }
                }
                if (!state.Revealed && inReveal) await Reveal(player, state);
                if (state.Revealed && state.Stage == Stage.Hidden && inStart)
                {
                    state.Stage = Stage.Placing;
                    await Broadcast(player, ExpeditionWire.Active(plan.Detonator, plan.Detonator, (byte)plan.Explosives), "0x2c9 Expedition 00 state 1");
                    await UpdateDetonator(player, state);
                    await SyncTutorialFlagsForAll(player, state);
                    await SendGwennenOrLeaderBarkAsync(player, state, v => v.Shout, "shout", v => v.Approach, "approach");
                }
            }
            while (state.Queue.Count > 0 && state.Queue[0].At <= state.Clock)
            {
                var (_, action, index) = state.Queue[0];
                state.Queue.RemoveAt(0);
                if (action == "burn") await BurnLink(player, state, (uint)index);
                else if (action == "light") await LightExplosive(player, state, index);
                else if (action == "blast") await Blast(player, state, index);
                else if (action == "chest") await ReadyChest(player, state, (uint)index);
                else if (action == "gone") await SendWorldRemoval(player, (uint)index, $"Expedition effect 0x{index:x} removed");
            }
            // The dictionary is walked as it is (removing while walking is safe for it): no copy per frame, and nothing at all
            // while no dug monster is alive.
            if (!state.Monsters.IsEmpty)
                foreach (var (id, body) in state.Monsters)
                    if (body.Dead || body.Life == 0) state.Monsters.TryRemove(id, out _);
            // Every blast went off, none of the dug monsters lives and nothing is still queued (a chest that is not ready yet,
            // an effect not removed yet): Over stops the clock.
            if (state.Stage == Stage.Fight && state.Blasts >= state.Explosives.Count && state.Monsters.IsEmpty && state.PendingBodies is null && state.Queue.Count == 0)
            {
                state.Stage = Stage.Over;
                await UpdateDetonator(player, state);
                await SyncTutorialFlagsForAll(player, state);
                await SendGwennenOrLeaderBarkAsync(player, state, v => v.AllMonstersDead, "all-monsters-dead", v => v.Complete, "complete");
                await NotifyEncounterCompletedAsync(player, plan);
            }
        }
        finally
        {
            if (before != (state.Stage, state.Queue.Count, state.Blasts)) Persist(player, state);
            state.Gate.Release();
        }
    }

    static double ExpeditionAreaQuantity(MapMods? mapMods, InstanceState? instance) =>
        (LootModifiers.Neutral with { AreaIiqPct = AreaQuantityRarityPct(mapMods, instance).Iiq }).AreaQuantityFactor;

    public static double MonsterArtifactIiqScale(MapMods? mapMods, Func<uint, int> monsterStat) =>
        MonsterArtifactIiqScale(ExpeditionAreaQuantity(mapMods, null), monsterStat);

    // The client data exposes the Infusion switch, not its scaling curve. These values are server calibration.
    static double MonsterArtifactIiqScale(double areaQuantity, Func<uint, int> monsterStat)
    {
        double monsterIiq = Math.Max(0.25, 1.0
            + (monsterStat(Stat.BaseItemFoundQuantityPlusPct) + monsterStat(Stat.FromLeagueItemQuantityPlusPctPermyriad) / 100.0) / 100.0);
        return areaQuantity * monsterIiq;
    }

    public static IReadOnlyList<(uint Stat, int Value)> Enhancement(int remnants) =>
        remnants <= 0 ? [] : [(Stat.MaximumLifePlusPct, remnants * 20), (Stat.DamagePlusPct, remnants * 10),
            (Stat.BaseItemFoundQuantityPlusPct, remnants * 20), (Stat.BaseItemFoundRarityPlusPct, remnants * 20)];

    public void Drops(DropRoll roll)
    {
        if (StateOf(roll.Player) is not { } state) return;
        BindBodies(roll.Player, state);
        if (!state.Rewards.TryGetValue(roll.Monster.ObjectId, out var reward)) return;
        var rng = AreaRng(roll.Player);
        var catalog = ItemsFor(roll.Player);
        var drops = DropsFor(roll.Player);
        var rolls = RollsFor(roll.Player);
        var league = LeagueFor(roll.Player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var mapMods = MapModsOf(roll.Player);
        int mapStat(uint s) => mapMods?.Get(s) ?? 0;
        var monsterEffects = roll.Player.Area.Monsters.GetValueOrDefault(roll.Monster.ObjectId)?.Effects;
        int mStat(uint s) => monsterEffects?[s] ?? 0;
        bool isLogbook = state.Plan?.IsLogbook ?? IsLogbook(roll.Player);
        int factionIdx = state.Plan is { FactionId: { Length: > 0 } fid }
            ? Math.Max(0, Array.IndexOf(ExpeditionTables.FactionIds, fid)) : 0;
        int level = Math.Clamp(roll.Monster.Level, 1, 100);
        double leagueDropMult = Math.Max(0.0, league.Rules.ItemDropMultiplier);
        int astrolabe = RunicAstrolabeTier(mapMods);
        // Raise() already adds astrolabe * 25% IIQ/IIR to the monster (applied by KillRewards and MonsterArtifactIiqScale),
        // so only apply astrolabeRewardMult to flat Logbook and Ward drop rolls below.
        double astrolabeRewardMult = 1.0 + 0.25 * astrolabe;
        double levelScale = ExpeditionTables.ArtifactLevelScale(level, isLogbook);
        double areaQuantity = ExpeditionAreaQuantity(mapMods, roll.Player.Instance);
        double iiqScale = MonsterArtifactIiqScale(areaQuantity, mStat);
        double currencyScale = Math.Max(0.0, 100.0 + mStat(Stat.ExpeditionMonstersCurrencyDropQuantityPlusPct)) / 100.0;
        double monsterArtInc = Math.Max(0.0, 100.0 + mStat(Stat.ExpeditionMonstersCurrencyDropQuantityPlusPct)
            + mapStat(Stat.MapExpeditionArtifactQuantityPlusPct)) / 100.0;
        double artifactScale = monsterArtInc * iiqScale * levelScale * leagueDropMult;
        double rerollScale = currencyScale * Math.Max(0.0, 100.0 + mapStat(Stat.MapExpeditionVendorRerollCurrencyQuantityPlusPct)) / 100.0
            * iiqScale * leagueDropMult;

        // 1. Runic logbook drop roll (honours remnant monster logbook chance and Atlas Buried Knowledge).
        if (reward.Runic)
        {
            int quantity = mStat(Stat.ExpeditionMonstersLogbookChancePlusPct)
                + mapStat(Stat.ExpeditionMonstersLogbookChancePlusPct);
            double chance = 0.015 * Math.Max(0, 1 + quantity / 100d)
                * leagueDropMult * astrolabeRewardMult * areaQuantity;
            if (rng.NextDouble() < chance && ExpeditionLogbooks.Create(level, rng, false) is { } book)
                roll.Made.Add(book);
        }

        // 2. Monster artifact drops (retail PoE: Runic monsters always drop faction artifacts, scaling with area level,
        //    map/remnant IIQ, remnant monster artifact quantity, Atlas MapExpeditionArtifactQuantityPlusPct, Ruthless, and Astrolabe).
        Dictionary<uint, int>? artifacts = null;
        void AddArtifact(ItemCatalog.BaseType type, int tierIdx, int baseCount)
        {
            int count = ScaledCount(baseCount, artifactScale * ArtifactTierScale(tierIdx), rng);
            if (count > 0)
            {
                artifacts ??= [];
                artifacts[type.Hash] = checked(artifacts.GetValueOrDefault(type.Hash) + count);
            }
        }

        if ((reward.Runic || rng.NextDouble() < 0.12) && PickArtifactType(pools, factionIdx, level,
            reward.Runic ? ExpeditionTables.ChestTier.High : ExpeditionTables.ChestTier.Low, forChest: false, rng) is { } artPick)
            AddArtifact(artPick.Type, artPick.Tier, reward.Runic ? rng.Next(3, 7) : rng.Next(1, 3));

        if (reward.Runic)
        {
            ReadOnlySpan<uint> eliteStats =
            [
                Stat.ExpeditionElitePctToDropVendorcurrencyfaction1,
                Stat.ExpeditionElitePctToDropVendorcurrencyfaction2,
                Stat.ExpeditionElitePctToDropVendorcurrencyfaction3,
                Stat.ExpeditionElitePctToDropVendorcurrencyfaction4,
            ];
            for (int f = 0; f < eliteStats.Length; f++)
            {
                for (int rem = mStat(eliteStats[f]); rem > 0; rem -= 100)
                    if ((rem >= 100 || rng.Next(100) < rem)
                        && PickArtifactType(pools, f, level, ExpeditionTables.ChestTier.Mid, forChest: false, rng) is { } extraArt)
                        AddArtifact(extraArt.Type, extraArt.Tier, rng.Next(4, 9));
            }

            // All active 3.29 Runic monster specialized drop remnants (excluding retired Incubators/Legion/Abyss/Breach/Catalysts/Talismans).
            var extraDrops = new List<ItemDrops.Drop>();
            var dropContext = DropContext.MonsterKill(roll.Monster.Rarity, isBoss: false, varietyId: roll.Monster.VarietyId,
                areaId: roll.Player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
            RollSpecializedRemnantDrops(roll.Player, catalog, drops, rolls, pools, mapMods, dropContext,
                mStat, RunicSpecializedStats, level, currencyScale, leagueDropMult, rng, extraDrops);

            // Dedicated Ward armour base drop chance from Runic monsters (exclusive Expedition bases).
            if (pools.WardBases.Length > 0 && rng.NextDouble() < 0.04 * leagueDropMult * astrolabeRewardMult)
                RollWardEquipment(catalog, rolls, pools, level, rng, extraDrops);

            if (extraDrops.Count > 0)
                foreach (var d in ItemDrops.Stacked(extraDrops))
                    roll.Made.Add(d.Item);
        }

        if (artifacts is not null)
            AwardOnSettlement(roll, artifacts);

        static void AwardOnSettlement(DropRoll roll, Dictionary<uint, int> amounts) =>
            roll.OnAward(() => _ = AwardArtifactsSafeAsync(roll.Player, amounts, (roll.Monster.X, roll.Monster.Y)));

        static async Task AwardArtifactsSafeAsync(Player player, IReadOnlyDictionary<uint, int> amounts, (int X, int Y) cell)
        {
            try { await AwardArtifactsToPartyAsync(player, amounts, cell); }
            catch (Exception e) { Console.Error.WriteLine($"[expedition] artifact award failed: {e.Message}"); }
        }

        // 3. Monster vendor refresh currency drops and monster-only Logbook conversion (Patch 3.15.0f: Runic monsters
        //    drop reroll stacks of 1-2 in white maps, 1-3 in yellow maps, 1-4 in red maps).
        double rerollChance = (reward.Runic ? 0.06 : 0.005) * rerollScale;
        int rerollDrops = (int)Math.Floor(rerollChance) + (rng.NextDouble() < rerollChance - Math.Floor(rerollChance) ? 1 : 0);
        if (rerollDrops > 0)
        {
            int convertPct = Math.Max(0, mapStat(Stat.MapExpeditionVendorCurrencyDropAsLogbook))
                + Math.Max(0, mStat(Stat.ExpeditionMonsterVendorCurrencyDropAsLogbook));
            int maxRerollStack = !reward.Runic ? 1 : level >= 78 ? 4 : level >= 73 ? 3 : level >= 68 ? 2 : 1;
            for (int r = 0; r < rerollDrops; r++)
            {
                if (convertPct > 0 && (convertPct >= 100 || rng.Next(100) < convertPct))
                {
                    if (ExpeditionLogbooks.Create(level, rng, false) is { } convertedBook)
                        roll.Made.Add(convertedBook);
                }
                else if (pools.Rerolls[factionIdx] is { } rerollType)
                {
                    int stack = maxRerollStack > 1 ? rng.Next(1, maxRerollStack + 1) : 1;
                    roll.Made.Add(ItemCatalog.Create(rerollType) with { StackSize = (ushort)Math.Clamp(stack, 1, rerollType.MaxStack), ItemLevel = (byte)level });
                }
            }
        }
    }

    /// <summary>Credits auto-collected Expedition artifacts across all distinct present party accounts in the instance
    /// (grouping by <see cref="PersonalStashOf"/> so same-account characters never double-credit, and scaling by PoE's
    /// +50%-per-extra-member party currency bonus split fairly across present members).</summary>
    internal static async Task AwardArtifactsToPartyAsync(Player actor, IReadOnlyDictionary<uint, int> amounts, (int X, int Y) popupCell)
    {
        if (amounts.Count == 0) return;
        const double shareRadius = 220.0;
        var recipients = new List<Player>();
        if (actor.PartyId != 0)
        {
            foreach (var p in Clients(actor))
                if (p.PartyId == actor.PartyId && Distance(PlayerOf(p).Position, popupCell) <= shareRadius)
                    recipients.Add(p);
        }
        if (!recipients.Contains(actor) && !actor.Closed && !actor.LeavingArea) recipients.Add(actor);
        if (recipients.Count == 0) recipients.Add(actor);
        var accountGroups = recipients.GroupBy(PersonalStashOf).ToList();
        if (accountGroups.Count <= 1)
        {
            var group = accountGroups[0];
            await ExpeditionLocker.AwardArtifactsAsync(group.First(), amounts, popupCell);
            foreach (var sibling in group.Skip(1))
                await ExpeditionLocker.SendBalancesAsync(sibling, "0x028a Expedition artifact party sync");
            return;
        }
        double shareFactor = (1.0 + 0.5 * (accountGroups.Count - 1)) / accountGroups.Count;
        var rng = Random.Shared;
        foreach (var group in accountGroups)
        {
            var share = new Dictionary<uint, int>(amounts.Count);
            foreach (var (hash, qty) in amounts)
            {
                int scaled = ScaledCount(qty, shareFactor, rng);
                if (scaled > 0) share[hash] = scaled;
            }
            if (share.Count == 0) continue;
            await ExpeditionLocker.AwardArtifactsAsync(group.First(), share, popupCell);
            foreach (var sibling in group.Skip(1))
                await ExpeditionLocker.SendBalancesAsync(sibling, "0x028a Expedition artifact party sync");
        }
    }

    async Task NotifyEncounterCompletedAsync(Player player, Plan plan)
    {
        var handler = EncounterCompleted;
        if (handler is null) return;
        foreach (var fn in handler.GetInvocationList().Cast<Func<Player, string, bool, Task>>())
        {
            try { await fn(player, plan.FactionId, plan.IsLogbook); }
            catch (Exception ex) { Console.WriteLine($"[gateway] Expedition: EncounterCompleted subscriber error: {ex.Message}"); }
        }
    }

    async Task NotifyObstructedBlastedAsync(ObstructedBlastContext context)
    {
        var handler = ObstructedAreaBlasted;
        if (handler is null) return;
        foreach (var fn in handler.GetInvocationList().Cast<Func<ObstructedBlastContext, Task>>())
        {
            try { await fn(context); }
            catch (Exception ex) { Console.WriteLine($"[gateway] Expedition: ObstructedAreaBlasted subscriber error: {ex.Message}"); }
        }
    }

    async Task NotifyExplosiveDetonatedAsync(Player player, int x, int y, int radius)
    {
        var handler = ExplosiveDetonated;
        if (handler is null) return;
        foreach (var fn in handler.GetInvocationList().Cast<Func<Player, int, int, int, Task>>())
        {
            try { await fn(player, x, y, radius); }
            catch (Exception ex) { Console.WriteLine($"[gateway] Expedition: ExplosiveDetonated subscriber error: {ex.Message}"); }
        }
    }

    // An additional fractured item (excavated chests, runic monsters): a rare equipment base the area level drops, with
    // one random explicit fractured (ItemRolls.FractureDropped), unidentified.
    static ItemDrops.Drop? FracturedEquipment(ItemCatalog catalog, ItemRolls rolls, ExpeditionTables.RewardPools pools, int level,
        Random rng)
    {
        var eligible = pools.Equipment.Where(t => t.CanBeFractured && !t.Unmodifiable && t.DropLevel <= level).ToArray();
        if (eligible.Length == 0)
            eligible = pools.Equipment.Where(t => t.CanBeFractured && !t.Unmodifiable).ToArray();
        if (eligible.Length == 0) return null;
        var type = eligible[rng.Next(eligible.Length)];
        var (sockets, links) = catalog.DropSockets(type, level, rng);
        var item = rolls.Roll(ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level }, ItemRarity.Rare, rng);
        return ItemRolls.FractureDropped(item, type, rng) is { } fractured ? new(fractured with { Identified = false }, type) : null;
    }

    /// <summary>GameEvents.Kill: a dug monster that died, by anyone's hand (a minion's too), is out of the count at once.</summary>
    public void OnKill(KillContext kill)
    {
        if (kill.Player.Instance is null || !_states.TryGetValue(kill.Player.Instance, out var state)) return;
        BindBodies(kill.Player, state);
        foreach (var (id, body) in state.Monsters)
            if (ReferenceEquals(body, kill.Monster)) state.Monsters.TryRemove(id, out _);
    }

    // ---- The owner's actions ---------------------------------------------------------------------------------------------

    /// <summary>C→S 0x2ca for ExpeditionRules: type 00 places an explosive, type 02 undoes the last explosive
    /// (<c>ClientExpedition::UndoPlacement</c>). Only the map owner places or undoes explosives (the client sends them
    /// only with the IsMapOwner quest flag, which <see cref="QuestFlags"/> gives it). Invalid actions resync 0x02c9.</summary>
    public async Task<bool> RulesetAction(Player player, byte[] message)
    {
        if (ExpeditionTables.RulesetRow is not { } rules) return false;
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }
        if (row != rules) return false;
        if (player.Instance is null || !_states.TryGetValue(player.Instance, out var state) || state.Plan is null) return true;
        if (!Current(player)) return true;
        await state.Gate.WaitAsync();
        try
        {
            if (player.PlayerLife == 0 || !ClientHasQuestFlag(player, MapOwnerFlag) || !IsOwner(player, state))
            {
                await ResyncRuleset(player, state);
                return true;
            }
            if (ExpeditionWire.ReadPlacement(payload) is { } placement && placement.Remaining == state.Left)
            {
                await Place(player, state, placement.Cell);
            }
            else if (ExpeditionWire.ReadUndo(payload) == state.Left)
            {
                await Undo(player, state);
            }
            else
            {
                await ResyncRuleset(player, state);
            }
        }
        finally { Persist(player, state); state.Gate.Release(); }
        return true;
    }

    static async Task ResyncRuleset(Player player, State state)
    {
        if (!Current(player) || state.Plan is not { } plan) return;
        foreach (var (what, msg) in Replay(state, plan))
            await Send(player, msg, $"{what} (resync)");
    }

    static bool InMap(AreaLayout layout, (int X, int Y) cell) => cell.X >= 0 && cell.Y >= 0 && cell.X < layout.GridW && cell.Y < layout.GridH;

    static bool InFeatureArea(AreaLayout layout, (int X, int Y) cell)
    {
        if (layout.Level?.FeatureAreas is not { Count: > 0 } areas) return false;
        foreach (var (x0, y0, x1, y1) in areas)
            if (cell.X >= x0 && cell.X < x1 && cell.Y >= y0 && cell.Y < y1)
                return true;
        return false;
    }

    /// <summary>A cell inside the map and on floor: the cell itself, else the nearest floor.</summary>
    static (int X, int Y) Floor(AreaLayout layout, (int X, int Y) cell)
    {
        cell = (Math.Clamp(cell.X, 0, layout.GridW - 1), Math.Clamp(cell.Y, 0, layout.GridH - 1));
        return layout.WalkableFor(cell.X, cell.Y, 0) ? cell : layout.Near(cell);
    }

    /// <summary>An explosive: clamped to PlaceRange cells from the chain's end, a pole every 17.5 cells of the chain as
    /// placed and a fuse per gap, then 0x74 01 and 03 [capture: 15 placements]. The client's cell is checked first: inside
    /// the map, on surface floor (outside subterranean FeatureAreas), or the placement is refused and 0x02c9 resynced.</summary>
    async Task Place(Player player, State state, (int X, int Y) want)
    {
        if (state.Plan is not { } plan || state.Stage != Stage.Placing || state.Left <= 0)
        {
            await ResyncRuleset(player, state);
            return;
        }
        var layout = player.Layout;
        if (!InMap(layout, want) || !layout.WalkableFor(want.X, want.Y, 0) || InFeatureArea(layout, want))
        {
            await ResyncRuleset(player, state);
            return;
        }
        var end = state.Explosives.Count == 0 ? plan.Detonator : state.Explosives[^1];
        double d = Distance(end, want);
        double maxRange = plan.PlaceRange > 0 ? plan.PlaceRange : ExpeditionTables.PlaceRange;
        (int X, int Y) cell = d <= maxRange ? want
            : Floor(layout, ((int)Math.Round(end.X + (want.X - end.X) * maxRange / d),
                             (int)Math.Round(end.Y + (want.Y - end.Y) * maxRange / d)));
        if (InFeatureArea(layout, cell))
        {
            await ResyncRuleset(player, state);
            return;
        }
        state.Explosives.Add(cell);
        state.Left--;
        await Broadcast(player, ExpeditionWire.Placed(cell, state.Explosives), "0x2c9 Expedition 01");
        var covered = Covered(plan, state.Explosives);
        await Broadcast(player, ExpeditionWire.Summary(ExpeditionTables.SumStats(covered.SelectMany(r => r.Mods)), covered.Count, plan.Remnants.Count),
            "0x2c9 Expedition 03");
        await Effect(player, state, ExpeditionTables.PlaceAo, cell, "place effect", baseData: false, PlaceFrames);
        uint eid = player.TakeObjectId();
        state.ExplosiveIds.Add(eid);
        await Keep(player, state, eid, ExplosiveType, "explosive", () => ExpeditionWire.Object(ExplosiveType, cell, 0));
        // The chain from the previous end to this explosive: ceil(length / 17.5) gaps [capture: chains of 38.3 / 72.0 /
        // 46.6 / 43.1 / 89.8 cells carry 2 / 4 / 2 / 2 / 5 poles], one fuse per gap.
        int gaps = Math.Max(1, (int)Math.Ceiling(Distance(end, cell) / ExpeditionTables.PoleGap - 1e-9));
        var poles = new List<uint>(Math.Max(0, gaps - 1));
        var fuses = new List<uint>(gaps);
        var chain = new List<(ExpeditionWire.BeamEnd End, uint Kind)>
        {
            (new ExpeditionWire.BeamEnd(state.Explosives.Count == 1 ? state.DetonatorId : state.ExplosiveIds[^2], end),
             state.Explosives.Count == 1 ? ExpeditionWire.BeamDetonator : ExpeditionWire.BeamExplosive),
        };
        for (int k = 1; k < gaps; k++)
        {
            var pole = Floor(layout, ((int)Math.Round(end.X + (cell.X - end.X) * (double)k / gaps),
                                      (int)Math.Round(end.Y + (cell.Y - end.Y) * (double)k / gaps)));
            uint pid = player.TakeObjectId();
            poles.Add(pid);
            await Keep(player, state, pid, PoleType, "pole", () => ExpeditionWire.Object(PoleType, pole, 0));
            chain.Add((new ExpeditionWire.BeamEnd(pid, pole), ExpeditionWire.BeamPole));
        }
        chain.Add((new ExpeditionWire.BeamEnd(eid, cell), ExpeditionWire.BeamExplosive));
        for (int k = 0; k + 1 < chain.Count; k++)
        {
            uint fid = player.TakeObjectId();
            fuses.Add(fid);
            var (from, fromKind) = chain[k];
            var (to, toKind) = chain[k + 1];
            await Keep(player, state, fid, FuseType, "fuse", () => ExpeditionWire.Object(FuseType, from.Cell, 0,
                beam: new ExpeditionWire.Beam(from, fromKind, to, toKind)));
        }
        // Store each segment's links in physical burn order (fuse -> pole -> fuse -> ... -> fuse) leading to this explosive.
        var links = new List<uint>(poles.Count + fuses.Count);
        for (int k = 0; k < fuses.Count; k++)
        {
            links.Add(fuses[k]);
            if (k < poles.Count) links.Add(poles[k]);
        }
        state.Chains.Add(links);
        await SyncTutorialFlagsForAll(player, state);
        if (state.Plan is { FactionId: "Faction1" })
        {
            if (state.Explosives.Count == 1) await SayGwennenTutorial(player, state, v => v.FirstExplosive, "first-explosive");
            else if (state.Explosives.Count == 2) await SayGwennenTutorial(player, state, v => v.SecondExplosive, "second-explosive");
            else if (state.Explosives.Count >= 3) await SayGwennenTutorial(player, state, v => v.ThirdExplosive, "third-explosive");
        }
    }

    /// <summary>Undoes the most recently placed explosive (C→S 0x02ca action 0x02): removes the explosive, its poles,
    /// and its fuses, restores one charge, broadcasts updated 0x02c9 case 1 (<see cref="ExpeditionWire.Placed"/>) and
    /// case 3 (<see cref="ExpeditionWire.Summary"/>), and refreshes tutorial quest flags.</summary>
    async Task Undo(Player player, State state)
    {
        if (state.Plan is not { } plan || state.Stage != Stage.Placing || state.Explosives.Count == 0)
        {
            await ResyncRuleset(player, state);
            return;
        }
        int last = state.Explosives.Count - 1;
        state.Explosives.RemoveAt(last);
        uint removedExplosiveId = 0;
        if (last < state.ExplosiveIds.Count)
        {
            removedExplosiveId = state.ExplosiveIds[last];
            state.ExplosiveIds.RemoveAt(last);
        }
        List<uint>? removedChain = null;
        if (last < state.Chains.Count)
        {
            removedChain = state.Chains[last];
            state.Chains.RemoveAt(last);
        }
        state.Left++;

        var newEnd = state.Explosives.Count == 0 ? plan.Detonator : state.Explosives[^1];
        await Broadcast(player, ExpeditionWire.Placed(newEnd, state.Explosives), "0x2c9 Expedition 01 (undo)");
        var covered = Covered(plan, state.Explosives);
        await Broadcast(player, ExpeditionWire.Summary(ExpeditionTables.SumStats(covered.SelectMany(r => r.Mods)), covered.Count, plan.Remnants.Count),
            "0x2c9 Expedition 03 (undo)");

        var removals = new List<Task>();
        if (removedExplosiveId != 0) removals.Add(Drop(player, state, removedExplosiveId));
        if (removedChain is not null)
            foreach (uint linkId in removedChain)
                removals.Add(Drop(player, state, linkId));
        if (removals.Count > 0) await Task.WhenAll(removals);

        await SyncTutorialFlagsForAll(player, state);
    }

    /// <summary>A click on the detonator with an explosive placed: 0x74 00 state 2 and 06, then the chain is scheduled
    /// (the first fuse 13 frames on, 6-frame steps, the first blast 4 frames after its explosive lights, the others 91).</summary>
    async Task Detonate(Player player, State state)
    {
        if (state.Plan is not { } plan || state.Stage != Stage.Placing || state.Explosives.Count < 1 || !IsOwner(player, state)) return;
        state.Stage = Stage.Chain;
        await Broadcast(player, ExpeditionWire.Detonator(2, plan.Detonator), "0x2c9 Expedition 00 state 2");
        var xs = state.Explosives.Select(e => e.X).ToList();
        var ys = state.Explosives.Select(e => e.Y).ToList();
        await Broadcast(player, ExpeditionWire.ExplosivesBox((xs.Min(), ys.Min(), xs.Max() + 1, ys.Max() + 1)), "0x2c9 Expedition 06");
        // The detonator is spent: its state, and no more clicks [capture: InteractionAction 00].
        await UpdateDetonator(player, state);
        await Update(player, state.DetonatorId, ExpeditionWire.ComponentUpdate(state.DetonatorId, DetonatorType, "InteractionAction", 0x00),
            "Expedition detonator interaction off");
        await Update(player, state.DetonatorId, ExpeditionWire.ComponentUpdate(state.DetonatorId, DetonatorType, "MinimapIcon", 0x06),
            "Expedition detonator hide minimap icon");
        // Switch all placed poles and explosives to light_colour = 2 (red warning light) as detonation begins.
        for (int k = 0; k < state.ExplosiveIds.Count; k++)
        {
            if (k < state.Chains.Count)
                foreach (uint linkId in state.Chains[k])
                    if (state.Pieces.TryGetValue(linkId, out var piece) && piece.Type == PoleType)
                        await Update(player, linkId, ExpeditionWire.StateUpdate(linkId, PoleType, [0, 2, 0], false), "Expedition pole red light");
            await Update(player, state.ExplosiveIds[k], ExpeditionWire.StateUpdate(state.ExplosiveIds[k], ExplosiveType, [0, 2], false),
                "Expedition explosive red light");
        }
        double burnScale = plan.FuseBurnScale > 0 ? plan.FuseBurnScale : 1.0;
        double stepSec = ExpeditionTables.StepFrames * burnScale / ExpeditionTables.FramesPerSecond;
        double t = state.Clock + ExpeditionTables.FirstFuseFrames * burnScale / ExpeditionTables.FramesPerSecond;
        for (int k = 0; k < state.Explosives.Count; k++)
        {
            if (k < state.Chains.Count && state.Chains[k].Count > 0)
            {
                // Links alternate fuse, pole, fuse. Reaching a pole lights its outgoing fuse on the same frame.
                var links = state.Chains[k];
                for (int i = 0; i < links.Count; i++)
                {
                    Schedule(state, t, "burn", (int)links[i]);
                    if (i % 2 == 0) t += stepSec;
                }
            }
            else
            {
                t += stepSec;
            }
            Schedule(state, t, "light", k);
            t += (k == 0 ? ExpeditionTables.FirstBlastFrames : ExpeditionTables.BlastFrames) * burnScale / ExpeditionTables.FramesPerSecond;
            Schedule(state, t, "blast", k);
        }
        state.Stage = Stage.Fight;
        state.MonstersAppearingSent = false;
        await SyncTutorialFlagsForAll(player, state);
        await SendGwennenOrLeaderBarkAsync(player, state, v => v.Detonating, "detonating", v => v.Detonate, "detonate");
    }

    /// <summary>Activates one fuse (<c>activated = 1</c>) or connector pole (<c>activated = 1, light_colour = 2</c>) as the
    /// burn spark travels down the chain.</summary>
    static async Task BurnLink(Player player, State state, uint linkId)
    {
        if (!state.Pieces.TryGetValue(linkId, out var piece)) return;
        if (piece.Type == FuseType)
            await Update(player, linkId, ExpeditionWire.StateUpdate(linkId, FuseType, [1], false), "Expedition fuse burn");
        else if (piece.Type == PoleType)
            await Update(player, linkId, ExpeditionWire.StateUpdate(linkId, PoleType, [1, 2, 0], false), "Expedition pole activated");
    }

    /// <summary>Lights an explosive (<c>activated = 1, light_colour = 2</c>) when the burning fuse reaches it.</summary>
    static async Task LightExplosive(Player player, State state, int index)
    {
        if (index < 0 || index >= state.ExplosiveIds.Count) return;
        uint id = state.ExplosiveIds[index];
        await Update(player, id, ExpeditionWire.StateUpdate(id, ExplosiveType, [1, 2], false), "Expedition explosive lit");
    }

    static int StatOf(IEnumerable<(uint Stat, int Value)> stats, uint stat) => stats.FirstOrDefault(s => s.Stat == stat).Value;

    /// <summary>A blast: 0x74 07 and its effect, a shockwave per remnant in range, and every marker in range dug: a chest
    /// marker becomes its chest, a monster marker raises the pack its faction's tables give 2 to 10 cells around it. The
    /// explosive and its chain go with the blast.</summary>
    async Task Blast(Player player, State state, int index)
    {
        if (state.Plan is not { } plan || index >= state.Explosives.Count) return;
        var cell = state.Explosives[index];
        state.Blasts++;
        await Broadcast(player, ExpeditionWire.Blast(cell, plan.Radius), "0x2c9 Expedition 07 blast");
        await Effect(player, state, ExpeditionTables.BlastAo, cell, "blast", baseData: true, BlastFrames);
        var rng = Rng(player, 0x100 + index);
        // The remnants this blast destroys join the ones whose modifiers apply from here on, to what this blast digs up
        // too ("the explosive that destroys the Remnant and all subsequent Explosives").
        bool brokeRemnant = false;
        for (int i = 0; i < plan.Remnants.Count; i++)
            if (Distance(plan.Remnants[i].Cell, cell) < plan.Radius && state.Broken.Add(i))
            {
                brokeRemnant = true;
                var remnant = plan.Remnants[i];
                await Effect(player, state, ExpeditionTables.ShockwaveAo, remnant.Cell, "shockwave", baseData: true, ShockwaveFrames);
                // [capture] a destroyed remnant's StateMachine goes to 0, 1, 1.
                await Update(player, remnant.Id, ExpeditionWire.StateUpdate(remnant.Id, RelicType, BrokenRemnant, false), "Expedition remnant destroyed");
                await Update(player, remnant.Id, ExpeditionWire.ComponentUpdate(remnant.Id, RelicType, "MinimapIcon", 0x06),
                    "Expedition remnant hide minimap icon");
            }
        if (brokeRemnant) await SyncTutorialFlagsForAll(player, state);
        var broken = state.Broken.Select(i => plan.Remnants[i].Mods).SelectMany(m => m).ToList();
        var active = ExpeditionTables.SumStats(broken);
        byte level = AreaLevel(player);
        // Notify Logbook/subterranean/surface-boss hooks whenever a blast first uncovers an expedition_obstructed box,
        // and unconditionally report every exploded charge so buried entrances and surface bosses reliably unearth.
        for (int i = 0; i < plan.ObstructedBoxes.Count; i++)
        {
            var box = plan.ObstructedBoxes[i];
            if (box.OverlapsCircle(cell, plan.Radius) && state.UnearthedBoxes.Add(i))
                await NotifyObstructedBlastedAsync(new ObstructedBlastContext(player, plan.FactionId, level, box, cell, plan.Radius, active, broken));
        }
        await NotifyExplosiveDetonatedAsync(player, cell.X, cell.Y, plan.Radius);
        // The removals go out together: each one waits for its frame, and one after the other held the encounter's gate (and
        // its clock) for a frame per object.
        var gone = new List<Task>();
        for (int i = 0; i < plan.Markers.Count; i++)
        {
            var marker = plan.Markers[i];
            if (state.Dug.Contains(i) || Distance(marker.Cell, cell) >= plan.Radius) continue;
            state.Dug.Add(i);
            if (marker.Id != 0) gone.Add(Drop(player, state, marker.Id));
            if (marker.Kind == ExpeditionTables.MarkerKind.Chest)
            {
                if (marker.ChestType.Length == 0) continue;
                uint chestId = player.TakeObjectId();
                var chest = new Chest { Tier = marker.Tier, Cell = marker.Cell, Type = marker.ChestType, Mods = active };
                // The official dug chest: the area level in its Chest component, its one shared state (encounter) at 1; it
                // goes on as the chest becomes ready (2) and is opened (3).
                if (await Keep(player, state, chestId, marker.ChestType, "chest", () => ExpeditionWire.Object(chest.Type, chest.Cell, 0, level,
                    interaction: (byte)(chest.Ready && !chest.Opened ? 0x01 : 0x00), stateValues: [chest.Opened ? 3 : chest.Ready ? 2 : 1],
                    hideMinimapIcon: chest.Opened, opened: chest.Opened)) is null) continue;
                state.Chests[chestId] = chest;
                Schedule(state, state.Clock + ExpeditionTables.ChestReadyFrames / ExpeditionTables.FramesPerSecond, "chest", (int)chestId);
                continue;
            }
            await Raise(player, state, marker, broken, rng, level);
            if (!state.MonstersAppearingSent && state.Plan is { FactionId: "Faction1" })
            {
                state.MonstersAppearingSent = true;
                await SayGwennenTutorial(player, state, v => v.MonstersAppearing, "monsters-appearing");
            }
        }
        // The explosive, its poles and its fuses are spent: poles transition to exploded = 1 (scorched visual) before removal,
        // and the explosive stays visible through its detonation blast animation before delayed removal.
        uint explosiveId = state.ExplosiveIds[index];
        await Update(player, explosiveId, ExpeditionWire.StateUpdate(explosiveId, ExplosiveType, [1, 2], false),
            "Expedition explosive state");
        foreach (uint id in state.Chains[index])
        {
            if (state.Pieces.TryGetValue(id, out var piece) && piece.Type == PoleType)
            {
                await Update(player, id, ExpeditionWire.StateUpdate(id, PoleType, [1, 2, 1], false), "Expedition pole exploded");
                state.Pieces.Remove(id);
                Schedule(state, state.Clock + BlastFrames / ExpeditionTables.FramesPerSecond, "gone", (int)id);
            }
            else
            {
                gone.Add(Drop(player, state, id));
            }
        }
        state.Pieces.Remove(explosiveId);
        RemoveAfterDelay(player, explosiveId, BlastFrames / ExpeditionTables.FramesPerSecond,
            $"Expedition explosive 0x{explosiveId:x} removed after blast");
        await Task.WhenAll(gone);
        if (state.Blasts >= state.Explosives.Count) await UpdateDetonator(player, state);
    }

    /// <summary>A dug monster marker's monsters: the pack's members by their weights, the destroyed remnants' modifiers
    /// in the spawn (<c>extraMods</c>, so the server's life, damage and defences read them), twinned elites twice,
    /// <c>ExpeditionStandaloneLifeScalingPerLevel</c> life scaling, and Runic Astrolabe empowerment.</summary>
    static async Task Raise(Player player, State state, Marker marker, IReadOnlyList<ExpeditionTables.RelicMod> broken, Random rng, byte level)
    {
        bool faridun = marker.Kind is ExpeditionTables.MarkerKind.FaridunRegular or ExpeditionTables.MarkerKind.FaridunElite;
        bool elite = marker.Kind is ExpeditionTables.MarkerKind.Elite or ExpeditionTables.MarkerKind.FaridunElite;
        var packs = faridun && ExpeditionTables.FaridunPacks.Count > 0
            ? ExpeditionTables.FaridunPacks
            : elite ? ExpeditionTables.ElitePacks(state.Plan!.FactionId) : ExpeditionTables.RegularPacks;
        if (packs.Count == 0) return;
        var pack = packs[rng.Next(packs.Count)];
        var sums = ExpeditionTables.SumStats(broken);
        int count = faridun && elite ? 1 : rng.Next(pack.MinCount, pack.MaxCount + 1);
        if (!elite) count = Math.Max(1, (int)Math.Round(count * (100.0 + StatOf(sums, Stat.MapPackSizePlusPct)) / 100.0));
        else if (StatOf(sums, Stat.ExpeditionTwinnedElites) > 0) count *= 2;
        // The remnants' stats on the monsters (category 0), and on the elites (category 1) as well.
        var effects = ExpeditionTables.SumStats(broken.Where(m => m.Category == 0 || elite && m.Category == 1))
            .ToDictionary(s => s.Stat, s => s.Value);
        var mapMods = MapModsOf(player);
        int enhanced = mapMods?.Get(Stat.MapExpeditionRemenantsEnhanceMonsters) > 0 ? state.Broken.Count : 0;
        foreach (var (stat, value) in Enhancement(enhanced)) effects[stat] = effects.GetValueOrDefault(stat) + value;
        // Logbooks set TierStats = false so MonsterMapDifficulty is not already folded into mapMods; apply normal
        // map-tier life/damage scaling when absent rather than stacking ExpeditionStandaloneLifeScalingPerLevel (+763%).
        if (state.Plan!.IsLogbook && (mapMods?.Get(MonsterModCatalog.MapHiddenLifeStat) ?? 0) == 0)
        {
            var (tierLife, tierDamage) = ExpeditionTables.MapDifficulty(level);
            if (tierLife > 0)
                effects[MonsterModCatalog.MapHiddenLifeStat] = effects.GetValueOrDefault(MonsterModCatalog.MapHiddenLifeStat) + tierLife;
            if (tierDamage > 0)
                effects[MonsterModCatalog.MapHiddenDamageStat] = effects.GetValueOrDefault(MonsterModCatalog.MapHiddenDamageStat) + tierDamage;
        }
        int astrolabe = RunicAstrolabeTier(mapMods);
        if (astrolabe > 0)
        {
            effects[MonsterModCatalog.EncounterLifeStat] = effects.GetValueOrDefault(MonsterModCatalog.EncounterLifeStat) + astrolabe * 30;
            effects[Stat.DamagePlusPct] = effects.GetValueOrDefault(Stat.DamagePlusPct) + astrolabe * 20;
            effects[Stat.BaseItemFoundQuantityPlusPct] = effects.GetValueOrDefault(Stat.BaseItemFoundQuantityPlusPct) + astrolabe * 25;
            effects[Stat.BaseItemFoundRarityPlusPct] = effects.GetValueOrDefault(Stat.BaseItemFoundRarityPlusPct) + astrolabe * 25;
        }
        if (elite && mapMods is not null)
        {
            int life = mapMods.Get(Stat.MapRunicMonsterLifePlusPctFinal);
            int damage = mapMods.Get(Stat.MapRunicMonsterDamagePlusPctFinal);
            if (life != 0) effects[Stat.MapRunicMonsterLifePlusPctFinal] = life;
            if (damage != 0) effects[Stat.MapRunicMonsterDamagePlusPctFinal] = damage;
        }
        var extraMods = effects.Count == 0 ? null : new MonsterModSet([], [], new MonsterModEffects(effects));
        double magic = ExpeditionTables.MagicChance * (100.0 + StatOf(sums, Stat.MapNumberOfMagicPacksPlusPct)) / 100.0;
        double rare = ExpeditionTables.RareChance * (100.0 + StatOf(sums, Stat.MapNumberOfRarePacksPlusPct)) / 100.0;
        int missingLifePct = Math.Max(0, mapMods?.Get(Stat.MapExpeditionMonsterSpawnAdditionalMissingLifePct) ?? 0)
            + ((mapMods?.Get(Stat.AtlasKeystoneExtremeArchaeology) ?? 0) > 0 ? 10 : 0);
        int? spawnLifePct = missingLifePct > 0 ? Math.Clamp(100 - missingLifePct, 1, 99) : null;
        int total = pack.Members.Sum(m => m.Weight);
        for (int m = 0; m < count; m++)
        {
            int roll = rng.Next(total), pick = pack.Members[0].Variety;
            foreach (var (variety, weight) in pack.Members)
                if ((roll -= weight) < 0) { pick = variety; break; }
            if (Monsters.Find(pick.ToString()) is not { Supported: true } found) continue;
            var at = SpotNear(player.Layout, marker.Cell, 2, 10, rng);
            double r = rng.NextDouble();
            var rarity = elite ? MonsterRarity.Rare : r < rare ? MonsterRarity.Rare : r < rare + magic ? MonsterRarity.Magic : MonsterRarity.Normal;
            uint id = await SpawnMonster(player, found, level, rarity, at.X, at.Y, unrisen: false, alone: false, extraMods: extraMods,
                lifePercent: spawnLifePct, bulk: true,
                owned: (spawned, body) =>
                {
                    body.Aggro = true;
                    body.PerTypeHitAvoidancePct = effects.GetValueOrDefault(Stat.AvoidDamagePct);
                    state.Monsters[spawned] = body;
                    state.Rewards[spawned] = new(elite, enhanced);
                });
            if (id == 0) continue;
        }
    }

    async Task ReadyChest(Player player, State state, uint chestId)
    {
        if (!state.Chests.TryGetValue(chestId, out var chest) || chest.Opened) return;
        chest.Ready = true;
        // Recreate under a fresh object id with InteractionAction = 0x01 and StateMachine = [2] so the client
        // always treats the unearthed chest as clickable (matching Detonator and CampaignChests).
        byte level = AreaLevel(player);
        uint readyId = player.TakeObjectId();
        state.Chests.Remove(chestId);
        state.Chests[readyId] = chest;
        chest.VisualId = readyId;
        await Drop(player, state, chestId);
        await Keep(player, state, readyId, chest.Type, "chest ready", () => ExpeditionWire.Object(chest.Type, chest.Cell, 0, level,
            interaction: (byte)(chest.Opened ? 0x00 : 0x01), stateValues: [chest.Opened ? 3 : 2],
            hideMinimapIcon: chest.Opened, opened: chest.Opened));
    }

    /// <summary>A click (or warcry/mastery open) on an unearthed chest: opens it in place via 0x01bd (matching retail
    /// 3.30) and updates its StateMachine, MinimapIcon, and InteractionAction components, then fountains its rewards.</summary>
    async Task OpenChest(Player player, State state, uint chestId, bool allowBeforeReady = false)
    {
        if (!state.Chests.TryGetValue(chestId, out var chest) || chest.Opened) return;
        if (!chest.Ready && !allowBeforeReady) return;
        chest.Ready = true;
        chest.Opened = true;
        byte level = AreaLevel(player);
        uint oldVisualId = chest.VisualId != 0 ? chest.VisualId : chestId;
        chest.VisualId = oldVisualId;
        var components = ExpeditionTables.ObjectType(chest.Type).Components;
        if (components.Contains("Chest"))
        {
            if (components.Contains("StateMachine"))
                // StateUpdate returns null (safe no-op) if SharedStates.Count != 1, matching ReadyChest/Restore.
                await Update(player, oldVisualId, ExpeditionWire.StateUpdate(oldVisualId, chest.Type, [3], false),
                    "Expedition chest opened state");
            int miIdx = -1;
            for (int i = 0; i < components.Count; i++)
                if (components[i] == "MinimapIcon") { miIdx = i; break; }
            if (miIdx >= 0)
                await SendWorldRecord(player, oldVisualId, InstanceEntities.HideMinimapIcon(oldVisualId, (byte)miIdx),
                    "Expedition chest hide minimap icon");
            if (components.Contains("InteractionAction"))
                await Update(player, oldVisualId, ExpeditionWire.ComponentUpdate(oldVisualId, chest.Type, "InteractionAction", 0x00),
                    "Expedition chest interaction off");
            await ChestAnimations.Open(player, oldVisualId, locked: false);
        }
        else
        {
            // Fallback for any chest type without a Chest component.
            uint openedId = player.TakeObjectId();
            chest.VisualId = openedId;
            await Drop(player, state, oldVisualId);
            await Keep(player, state, openedId, chest.Type, "chest opened", () => ExpeditionWire.Object(chest.Type, chest.Cell, 0, level,
                interaction: 0x00, stateValues: [3], hideMinimapIcon: true, opened: true));
        }
        await DropReward(player, state, chest, chestId);
    }

    /// <summary>GameEvents.ChestsOpened: chest-opening warcries open ready unearthed Expedition chests in radius.</summary>
    public async Task OpenNear(Player player, (int X, int Y) at, int radius)
    {
        if (player.Instance is null || !_states.TryGetValue(player.Instance, out var state)) return;
        await state.Gate.WaitAsync();
        try
        {
            long r2 = (long)radius * radius;
            foreach (var (id, chest) in state.Chests.ToArray())
                if (chest.Ready && !chest.Opened
                    && (long)(chest.Cell.X - at.X) * (chest.Cell.X - at.X) + (long)(chest.Cell.Y - at.Y) * (chest.Cell.Y - at.Y) <= r2)
                    await OpenChest(player, state, id);
        }
        finally { Persist(player, state); state.Gate.Release(); }
    }

    /// <summary>The chest's items: container drops scaled by tier, faction artifacts and reroll currencies, logbooks, and all
    /// remnant chest reward modifiers destroyed before it was dug.</summary>
    static async Task DropReward(Player player, State state, Chest chest, uint chestId)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        var rng = Rng(player, (int)chestId);
        int level = AreaLevel(player);
        string factionId = state.Plan?.FactionId ?? FactionIdFromChest(chest.Type);
        var items = RollChestRewards(player, factionId, chest.Tier, chest.Mods, level, rng, out var artifacts, chest.Type);
        await AwardArtifactsToPartyAsync(player, artifacts, chest.Cell);
        Console.WriteLine($"[gateway] {player.Connection.Remote} Expedition chest 0x{chestId:x} ({factionId} {chest.Tier}): dropped {items.Count} item(s), credited {artifacts.Values.Sum()} artifact(s)");
        var layout = player.Layout;
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            double angle = i * 2.399963229728653, radius = 3 + Math.Sqrt(i) * 1.5;
            var at = Floor(layout, ((int)Math.Round(chest.Cell.X + Math.Cos(angle) * radius), (int)Math.Round(chest.Cell.Y + Math.Sin(angle) * radius)));
            var ground = new WorldItemObject(at.X, at.Y, items[i]);
            uint id = player.Instance.Ground.Add(ground, player);
            if (id == 0) continue;
            placed.Add((id, ground, "Expedition reward on the floor"));
        }
        await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds, ChestAnimations.ChestFountainIntervalSeconds);
    }

    static string FactionIdFromChest(string chestType)
    {
        for (int i = 0; i < ExpeditionTables.FactionIds.Length; i++)
            if (chestType.Contains(ExpeditionTables.FactionIds[i], StringComparison.Ordinal)
                || chestType.Contains($"LeagueFaction{i + 1}", StringComparison.Ordinal))
                return ExpeditionTables.FactionIds[i];
        return ExpeditionTables.FactionIds[0];
    }

    static readonly ItemInfluence[] ConquerorAndAtlasInfluences =
    [
        ItemInfluence.Shaper, ItemInfluence.Elder,
        ItemInfluence.Crusader, ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord,
    ];

    // Retail PoE stack-size weighting by artifact tier (Lesser drops in largest stacks, Exceptional in smallest).
    static double ArtifactTierScale(int tierIdx) => tierIdx switch
    {
        0 => 1.00,
        1 => 0.75,
        2 => 0.55,
        _ => 0.35,
    };

    static (ItemCatalog.BaseType Type, int Tier)? PickArtifactType(ExpeditionTables.RewardPools pools, int faction, int level,
        ExpeditionTables.ChestTier artTier, bool forChest, Random rng)
    {
        var tiers = pools.Artifacts[Math.Clamp(faction, 0, pools.Artifacts.Length - 1)];
        int r = rng.Next(100);
        int tierIdx = (artTier, forChest) switch
        {
            (ExpeditionTables.ChestTier.High, true) => r switch { < 20 => 3, < 60 => 2, < 90 => 1, _ => 0 },
            (ExpeditionTables.ChestTier.High, false) => r switch { < 15 => 3, < 45 => 2, < 80 => 1, _ => 0 },
            (ExpeditionTables.ChestTier.Mid, _) => r switch { < 8 => 3, < 35 => 2, < 75 => 1, _ => 0 },
            (_, true) => r switch { < 10 => 2, < 45 => 1, _ => 0 },
            _ => r switch { < 5 => 2, < 30 => 1, _ => 0 },
        };
        for (int j = tierIdx; j >= 0; j--)
            if (tiers[j] is { } t && t.DropLevel <= level) return (t, j);
        for (int j = 0; j < tiers.Length; j++)
            if (tiers[j] is { } t && t.DropLevel <= level) return (t, j);
        return null;
    }

    static int ScaledCount(int baseCount, double scale, Random rng)
    {
        double scaled = Math.Clamp(baseCount * scale, 0, int.MaxValue);
        int whole = (int)scaled;
        return rng.NextDouble() < scaled - whole ? whole + 1 : whole;
    }

    readonly record struct SpecializedStatSet(
        uint Currency, uint Scarabs, uint StackedDecks, uint Maps, uint Divination,
        uint Essences, uint BlightOils, uint DeliriumSplinters,
        uint RitualSplinters, uint AtziriFragments, uint HeistContracts,
        uint Uniques, uint Gems, uint Gems2, uint RareArmour, uint RareJewellery,
        uint RareWeapon, uint InfluencedItem, uint FracturedItem);

    static readonly SpecializedStatSet ChestSpecializedStats = new(
        Currency: Stat.ExpeditionChestPctToDropCurrency,
        Scarabs: Stat.ExpeditionChestPctToDropScarabs,
        StackedDecks: Stat.ExpeditionChestPctToDropStackeddecks,
        Maps: Stat.ExpeditionChestPctToDropMaps,
        Divination: Stat.ExpeditionChestPctToDropDivination,
        Essences: Stat.ExpeditionChestPctToDropEssences,
        BlightOils: Stat.ExpeditionChestPctToDropBlightoils,
        DeliriumSplinters: Stat.ExpeditionChestPctToDropDeliriumsplinters,
        RitualSplinters: Stat.ExpeditionChestPctToDropRitualsplinters,
        AtziriFragments: Stat.ExpeditionChestPctToDropAtzirifragments,
        HeistContracts: Stat.ExpeditionChestPctToDropHeistcontracts,
        Uniques: Stat.ExpeditionChestPctToDropUniques,
        Gems: Stat.ExpeditionChestPctToDropGems,
        Gems2: Stat.ExpeditionChestPctToDropGems2,
        RareArmour: Stat.ExpeditionChestPctToDropRareArmour,
        RareJewellery: Stat.ExpeditionChestPctToDropRareJewellery,
        RareWeapon: Stat.ExpeditionChestPctToDropRareWeapon,
        InfluencedItem: Stat.ExpeditionChestPctToDropInfluencedItem,
        FracturedItem: Stat.ExpeditionChestPctToDropFracturedItem);

    static readonly SpecializedStatSet RunicSpecializedStats = new(
        Currency: Stat.ExpeditionElitePctToDropCurrency,
        Scarabs: Stat.ExpeditionElitePctToDropScarabs,
        StackedDecks: Stat.ExpeditionElitePctToDropStackeddecks,
        Maps: Stat.ExpeditionElitePctToDropMaps,
        Divination: Stat.ExpeditionElitePctToDropDivination,
        Essences: Stat.ExpeditionElitePctToDropEssences,
        BlightOils: Stat.ExpeditionElitePctToDropBlightoils,
        DeliriumSplinters: Stat.ExpeditionElitePctToDropDeliriumsplinters,
        RitualSplinters: Stat.ExpeditionElitePctToDropRitualsplinters,
        AtziriFragments: Stat.ExpeditionElitePctToDropAtzirifragments,
        HeistContracts: Stat.ExpeditionElitePctToDropHeistcontracts,
        Uniques: Stat.ExpeditionElitePctToDropUniques,
        Gems: Stat.ExpeditionElitePctToDropGems,
        Gems2: Stat.ExpeditionElitePctToDropGems2,
        RareArmour: Stat.ExpeditionElitePctToDropRareArmour,
        RareJewellery: Stat.ExpeditionElitePctToDropRareJewellery,
        RareWeapon: Stat.ExpeditionElitePctToDropRareWeapon,
        InfluencedItem: Stat.ExpeditionElitePctToDropInfluencedItem,
        FracturedItem: Stat.ExpeditionElitePctToDropFracturedItem);

    static void RollWardEquipment(ItemCatalog catalog, ItemRolls rolls, ExpeditionTables.RewardPools pools, int level,
        Random rng, List<ItemDrops.Drop> dest)
    {
        if (pools.WardBases.Length == 0) return;
        var eligible = pools.WardBases.Where(t => t.DropLevel <= level).ToArray();
        if (eligible.Length == 0) return;
        var type = eligible[rng.Next(eligible.Length)];
        var (sockets, links) = catalog.DropSockets(type, level, rng);
        var rarity = rng.Next(100) < 65 ? ItemRarity.Rare : ItemRarity.Magic;
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level };
        item = rolls.Roll(item, rarity, rng) with { Identified = false };
        dest.Add(new(item, type));
    }

    static void RollSpecializedRemnantDrops(Player player, ItemCatalog catalog, ItemDrops drops, ItemRolls rolls,
        ExpeditionTables.RewardPools pools, MapMods? mapMods, DropContext context, Func<uint, int> readStat,
        in SpecializedStatSet stats, int level, double currencyScale, double leagueDropMult, Random rng,
        List<ItemDrops.Drop> dest)
    {
        double dropScale = Math.Max(0.0, leagueDropMult);
        void ForChance(uint stat, Action onHit)
        {
            int raw = readStat(stat);
            if (raw <= 0 || dropScale <= 0) return;
            double scaledPct = dropScale < 1.0 ? raw * dropScale : raw;
            for (double rem = scaledPct; rem > 0; rem -= 100.0)
                if (rem >= 100.0 || rng.NextDouble() * 100.0 < rem) onHit();
        }

        void AddStackable(ItemCatalog.BaseType? type, int count)
        {
            if (type is null || count <= 0) return;
            dest.Add(new(ItemCatalog.Create(type) with { StackSize = (ushort)Math.Clamp(count, 1, type.MaxStack), ItemLevel = (byte)level }, type));
        }

        void PickFrom(ItemCatalog.BaseType[] pool, Action<ItemCatalog.BaseType> emit, bool respectDropLevel = true)
        {
            if (pool.Length == 0) return;
            var eligible = respectDropLevel ? pool.Where(t => t.DropLevel <= level).ToArray() : pool;
            if (eligible.Length == 0) eligible = pool;
            emit(eligible[rng.Next(eligible.Length)]);
        }

        void RollEquipment(ItemCatalog.BaseType[] pool, ItemRarity equipRarity)
        {
            PickFrom(pool, type =>
            {
                var (sockets, links) = catalog.DropSockets(type, level, rng);
                var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level };
                item = rolls.Roll(item, equipRarity, rng) with { Identified = false };
                dest.Add(new(item, type));
            });
        }

        ForChance(stats.Currency, () =>
        {
            int count = Math.Max(1, ScaledCount(1, currencyScale, rng));
            for (int c = 0; c < count; c++)
                if (drops.CurrencyDrop(level, rng, weights: null, context: context) is { } d) dest.Add(d);
        });
        ForChance(stats.Scarabs, () =>
        {
            if (drops.Scarab(rng, level, mapMods, factors: null, context: context) is { } d) dest.Add(d);
        });
        ForChance(stats.StackedDecks, () =>
            AddStackable(pools.StackedDeck, Math.Max(1, ScaledCount(rng.Next(1, 3), currencyScale, rng))));
        ForChance(stats.Maps, () =>
        {
            int mapTier = MapRunOf(player)?.Area.Tier is int open and > 0 ? open : Math.Clamp(level - 67, 1, 16);
            if (MapDevices.Atlas?.KeyOfTier(mapTier) is uint hash && catalog.ByHash(hash) is { Supported: true } mapType)
                dest.Add(new(ItemCatalog.Create(mapType) with { ItemLevel = (byte)level }, mapType));
        });
        ForChance(stats.Divination, () =>
        {
            if (drops.Card(rng, level, factors: null, context: context) is { } d) dest.Add(d);
        });
        ForChance(stats.Essences, () =>
            PickFrom(pools.Essences, t => AddStackable(t, Math.Max(1, ScaledCount(1, currencyScale, rng)))));
        ForChance(stats.BlightOils, () =>
            PickFrom(pools.BlightOils, t => AddStackable(t, Math.Max(1, ScaledCount(1, currencyScale, rng)))));
        ForChance(stats.DeliriumSplinters, () =>
            AddStackable(pools.DeliriumSplinter, Math.Max(1, ScaledCount(rng.Next(2, 6), currencyScale, rng))));
        ForChance(stats.RitualSplinters, () =>
            AddStackable(pools.RitualSplinter, Math.Max(1, ScaledCount(rng.Next(2, 6), currencyScale, rng))));
        ForChance(stats.AtziriFragments, () =>
            PickFrom(pools.AtziriFragments, t => AddStackable(t, 1), respectDropLevel: false));
        HeistContractDrops? contracts = null;
        ForChance(stats.HeistContracts, () =>
        {
            contracts ??= new(player, level);
            if (contracts.Roll(rng) is { } contract) dest.Add(contract);
        });
        ForChance(stats.Uniques, () =>
        {
            var uniqueCatalog = UniquesFor(player);
            var eligible = uniqueCatalog.All.Where(u => drops.IsDropEligibleUnique(u, level, context)
                && catalog.Find(u.BaseTypeId) is { } bt && (ItemDrops.Droppable(bt) || bt.Tags.Contains("ward_armour"))).ToArray();
            if (eligible.Length > 0 && drops.PickUnique(eligible, rng, level, context) is { } chosen
                && uniqueCatalog.Create(chosen, rng) is { } item && catalog.ByHash(item.TypeHash) is { } bt)
                dest.Add(new(item with { ItemLevel = (byte)level, Identified = false }, bt));
        });
        // Gems = Vaal skill gems (ExpeditionRelicModifierVaalGems*), Gems2 = general skill/support gems.
        ForChance(stats.Gems, () =>
        {
            if (pools.VaalGems.Length > 0 && !context.HardMode)
                PickFrom(pools.VaalGems, t => dest.Add(new(ItemCatalog.Create(t) with
                {
                    ItemLevel = (byte)level, Corrupted = true, Quality = (byte)(rng.Next(4) == 0 ? rng.Next(5, 16) : 0),
                }, t)));
            else if (drops.GemDrop(level, rng, supportsOnly: false, context) is { } d) dest.Add(d);
        });
        ForChance(stats.Gems2, () =>
        {
            if (drops.GemDrop(level, rng, supportsOnly: false, context) is { } d) dest.Add(d);
        });
        ForChance(stats.RareArmour, () => RollEquipment(pools.Armour, ItemRarity.Rare));
        ForChance(stats.RareJewellery, () => RollEquipment(pools.Jewellery, ItemRarity.Rare));
        ForChance(stats.RareWeapon, () => RollEquipment(pools.Weapons, ItemRarity.Rare));
        ForChance(stats.InfluencedItem, () =>
        {
            var influence = ConquerorAndAtlasInfluences[rng.Next(ConquerorAndAtlasInfluences.Length)];
            var eligible = pools.Equipment.Where(t => t.DropLevel <= level && rolls.TagsWith(t, influence).Count > t.Tags.Count).ToArray();
            if (eligible.Length == 0)
                eligible = pools.Equipment.Where(t => rolls.TagsWith(t, influence).Count > t.Tags.Count).ToArray();
            if (eligible.Length == 0) return;
            var type = eligible[rng.Next(eligible.Length)];
            var (sockets, links) = catalog.DropSockets(type, level, rng);
            var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level, Influences = influence };
            item = InfluencedItems.WithInfluencedAffix(rolls, type, rolls.Roll(item, ItemRarity.Rare, rng), rng) with { Identified = false };
            dest.Add(new(item, type));
        });
        ForChance(stats.FracturedItem, () =>
        {
            if (FracturedEquipment(catalog, rolls, pools, level, rng) is { } fractured) dest.Add(fractured);
        });
    }

    /// <summary>The physical drops of an unearthed chest.</summary>
    public static List<Item> RollChestRewards(Player player, string factionId, ExpeditionTables.ChestTier tier,
        IReadOnlyList<(uint Stat, int Value)> mods, int level, Random rng) =>
        RollChestRewards(player, factionId, tier, mods, level, rng, out _);

    /// <summary>Rolls an unearthed chest's physical drops and automatically collected artifact amounts.</summary>
    public static List<Item> RollChestRewards(Player player, string factionId, ExpeditionTables.ChestTier tier,
        IReadOnlyList<(uint Stat, int Value)> mods, int level, Random rng, out Dictionary<uint, int> artifacts) =>
        RollChestRewards(player, factionId, tier, mods, level, rng, out artifacts, chestType: null);

    public static List<Item> RollChestRewards(Player player, string factionId, ExpeditionTables.ChestTier tier,
        IReadOnlyList<(uint Stat, int Value)> mods, int level, Random rng, out Dictionary<uint, int> artifacts, string? chestType)
    {
        artifacts = [];
        level = Math.Clamp(level, 1, 100);
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        var league = LeagueFor(player);
        var mapMods = MapModsOf(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var pools = ExpeditionTables.RewardsFor(catalog);
        bool isLogbook = IsLogbook(player);
        int factionIdx = Math.Max(0, Array.IndexOf(ExpeditionTables.FactionIds, factionId));
        double leagueDropMult = Math.Max(0.0, league.Rules.ItemDropMultiplier);

        var (min, max) = ExpeditionTables.ChestItems(tier);
        int want = rng.Next(min, max + 1);
        int quantity = StatOf(mods, Stat.ChestItemQuantityPlusPct), rarity = StatOf(mods, Stat.ChestItemRarityPlusPctFinalFromMod);
        double scaledWant = want * Math.Max(LootConstants.Get("expedition.chest.quantity_floor", 0.1), (100.0 + quantity) / 100.0) * Math.Max(LootConstants.Get("expedition.chest.drop_multiplier_floor", 0.2), league.Rules.ItemDropMultiplier);
        want = Math.Max(1, (int)Math.Round(scaledWant));
        var rolled = new List<ItemDrops.Drop>();
        for (int attempt = 0; attempt < want * 4 && rolled.Count < want; attempt++)
            rolled.AddRange(drops.Container(level, want - rolled.Count, rarity, rng, accepts: null, context: context,
                rarityMultiplier: league.Rules.EquipmentRarityMultiplier));

        int mapStat(uint s) => mapMods?.Get(s) ?? 0;
        double currencyScale = Math.Max(0.0, 100.0 + StatOf(mods, Stat.ExpeditionChestCurrencyDropQuantityPlusPct)) / 100.0;
        double chestArtInc = Math.Max(0.0, 100.0 + StatOf(mods, Stat.ExpeditionChestCurrencyDropQuantityPlusPct)
            + mapStat(Stat.MapExpeditionArtifactQuantityPlusPct)) / 100.0;
        double areaQuantity = isLogbook ? 1.0 : ExpeditionAreaQuantity(mapMods, player.Instance);
        double rerollScale = currencyScale * Math.Max(0.0, 100.0 + mapStat(Stat.MapExpeditionVendorRerollCurrencyQuantityPlusPct)) / 100.0
            * leagueDropMult * areaQuantity;

        void AddStackable(ItemCatalog.BaseType? type, int count)
        {
            if (type is null || count <= 0) return;
            rolled.Add(new(ItemCatalog.Create(type) with { StackSize = (ushort)Math.Clamp(count, 1, type.MaxStack), ItemLevel = (byte)level }, type));
        }

        void PickFrom(ItemCatalog.BaseType[] pool, Action<ItemCatalog.BaseType> emit, bool respectDropLevel = true)
        {
            if (pool.Length == 0) return;
            var eligible = respectDropLevel ? pool.Where(t => t.DropLevel <= level).ToArray() : pool;
            if (eligible.Length == 0) eligible = pool;
            emit(eligible[rng.Next(eligible.Length)]);
        }

        void RollEquipment(ItemCatalog.BaseType[] pool, ItemRarity equipRarity)
        {
            PickFrom(pool, type =>
            {
                var (sockets, links) = catalog.DropSockets(type, level, rng);
                var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level };
                item = rolls.Roll(item, equipRarity, rng) with { Identified = false };
                rolled.Add(new(item, type));
            });
        }

        // Excavated chests scale with area level (ExpeditionBalancePerLevel), remnant chest artifact quantity,
        // the dedicated Atlas/Logbook artifact stat and the league multiplier. Map excavations also use area quantity.
        double chestArtScale = chestArtInc * ExpeditionTables.ArtifactLevelScale(level, isLogbook) * leagueDropMult * areaQuantity;
        void AddChestArtifact(Dictionary<uint, int> dest, int faction, ExpeditionTables.ChestTier pickTier, int baseCount)
        {
            if (chestArtScale <= 0 || PickArtifactType(pools, faction, level, pickTier, forChest: true, rng) is not { } pick) return;
            int count = ScaledCount(baseCount, chestArtScale * ArtifactTierScale(pick.Tier), rng);
            if (count > 0)
                dest[pick.Type.Hash] = checked(dest.GetValueOrDefault(pick.Type.Hash) + count);
        }

        string chestKind = chestType is { Length: > 0 } ? chestType[(chestType.LastIndexOf('/') + 1)..] : "";
        bool isSagaChest = chestKind.EndsWith("Saga", StringComparison.Ordinal);

        switch (tier)
        {
            case ExpeditionTables.ChestTier.High:
                AddChestArtifact(artifacts, factionIdx, ExpeditionTables.ChestTier.High, rng.Next(7, 14));
                AddChestArtifact(artifacts, factionIdx, ExpeditionTables.ChestTier.Mid, rng.Next(4, 9));
                break;
            case ExpeditionTables.ChestTier.Mid:
                AddChestArtifact(artifacts, factionIdx, ExpeditionTables.ChestTier.Mid, rng.Next(4, 9));
                AddChestArtifact(artifacts, factionIdx, ExpeditionTables.ChestTier.Low, rng.Next(3, 7));
                break;
            default:
                AddChestArtifact(artifacts, factionIdx, ExpeditionTables.ChestTier.Low, rng.Next(3, 8));
                break;
        }
        if (isSagaChest)
            AddChestArtifact(artifacts, factionIdx, ExpeditionTables.ChestTier.High, rng.Next(6, 13));

        ReadOnlySpan<(int Faction, uint Stat)> factionStats =
        [
            (0, Stat.ExpeditionChestPctToDropVendorcurrencyfaction1),
            (1, Stat.ExpeditionChestPctToDropVendorcurrencyfaction2),
            (2, Stat.ExpeditionChestPctToDropVendorcurrencyfaction3),
            (3, Stat.ExpeditionChestPctToDropVendorcurrencyfaction4),
        ];
        foreach (var (f, stat) in factionStats)
        {
            for (int rem = StatOf(mods, stat); rem > 0; rem -= 100)
                if (rem >= 100 || rng.Next(100) < rem)
                    AddChestArtifact(artifacts, f, tier, rng.Next(5, 11));
        }

        // Chest vendor refresh currency drops directly (MapExpeditionVendorCurrencyDropAsLogbook applies to monsters only).
        double baseRerollChance = (tier switch
        {
            ExpeditionTables.ChestTier.High => 0.20,
            ExpeditionTables.ChestTier.Mid => 0.10,
            _ => 0.04,
        } + (isSagaChest ? 0.15 : 0.0)) * rerollScale;
        int rerollCount = (int)Math.Floor(baseRerollChance) + (rng.NextDouble() < baseRerollChance - Math.Floor(baseRerollChance) ? 1 : 0);
        if (rerollCount > 0 && pools.Rerolls[factionIdx] is { } rerollType)
            AddStackable(rerollType, rerollCount);

        // Logbooks: ExpeditionRelicModifierExpeditionLogbookQuantityChest (50%) is an increased-quantity multiplier
        // on the low base chest chance (not a flat +50% per chest).
        double baseLogbookChance = (tier switch
        {
            ExpeditionTables.ChestTier.High => 0.012,
            ExpeditionTables.ChestTier.Mid => 0.005,
            _ => 0.002,
        }) + (isSagaChest ? 0.03 : 0.0);
        double logbookChance = baseLogbookChance
            * (1.0 + Math.Max(0, StatOf(mods, Stat.ExpeditionChestLogbookChancePct)) / 100.0)
            * leagueDropMult * areaQuantity;
        for (double rem = logbookChance; rem > 0; rem -= 1.0)
            if ((rem >= 1.0 || rng.NextDouble() < rem)
                && ExpeditionLogbooks.Create(level, rng, false) is { } book && catalog.ByHash(book.TypeHash) is { } bookType)
                rolled.Add(new(book, bookType));

        // Remnant specialized chest drops (3.29 parity: excludes retired Incubators, Legion and Breach Splinters, Abyss Jewels, Catalysts, Talismans).
        RollSpecializedRemnantDrops(player, catalog, drops, rolls, pools, mapMods, context,
            s => StatOf(mods, s), ChestSpecializedStats, level, currencyScale, leagueDropMult, rng, rolled);

        // Typed Logbook chest thematic drops (Currency, Armour, DivinationCards, Essence, Blight, etc.).
        if (chestKind.Length > 0 && leagueDropMult > 0)
        {
            int themedCount = Math.Max(1, ScaledCount(tier == ExpeditionTables.ChestTier.High ? 3 : 2, currencyScale * Math.Max(0.2, leagueDropMult), rng));
            switch (chestKind)
            {
                case "Currency" or "HardModeCurrency":
                    for (int c = 0; c < themedCount + 1; c++)
                        if (drops.CurrencyDrop(level, rng, weights: null, context: context) is { } d) rolled.Add(d);
                    break;
                case "Armour" or "HardModeArmour":
                    for (int c = 0; c < themedCount; c++) RollEquipment(pools.Armour, ItemRarity.Rare);
                    if (rng.NextDouble() < 0.35 * leagueDropMult) RollWardEquipment(catalog, rolls, pools, level, rng, rolled);
                    break;
                case "Weapons" or "HardModeWeapons":
                    for (int c = 0; c < themedCount; c++) RollEquipment(pools.Weapons, ItemRarity.Rare);
                    break;
                case "Trinkets" or "HardModeTrinkets":
                    for (int c = 0; c < themedCount; c++) RollEquipment(pools.Jewellery, ItemRarity.Rare);
                    break;
                case "DivinationCards":
                    AddStackable(pools.StackedDeck, Math.Max(1, ScaledCount(rng.Next(2, 5), currencyScale * leagueDropMult, rng)));
                    for (int c = 0; c < themedCount; c++)
                        if (drops.Card(rng, level, factors: null, context: context) is { } cd) rolled.Add(cd);
                    break;
                case "Maps" or "HardModeMaps":
                {
                    int mapTier = MapRunOf(player)?.Area.Tier is int open and > 0 ? open : Math.Clamp(level - 67, 1, 16);
                    if (MapDevices.Atlas?.KeyOfTier(mapTier) is uint hash && catalog.ByHash(hash) is { Supported: true } mapType)
                        for (int c = 0; c < Math.Max(1, themedCount - 1); c++)
                            rolled.Add(new(ItemCatalog.Create(mapType) with { ItemLevel = (byte)level }, mapType));
                    break;
                }
                case "Fragments":
                    if (drops.Scarab(rng, level, mapMods, factors: null, context: context) is { } sc) rolled.Add(sc);
                    PickFrom(pools.AtziriFragments, t => AddStackable(t, 1), respectDropLevel: false);
                    break;
                case "Essence":
                    for (int c = 0; c < themedCount; c++) PickFrom(pools.Essences, t => AddStackable(t, 1));
                    break;
                case "Blight":
                    for (int c = 0; c < themedCount; c++) PickFrom(pools.BlightOils, t => AddStackable(t, 1));
                    break;
                case "Delirium":
                    AddStackable(pools.DeliriumSplinter, Math.Max(1, ScaledCount(rng.Next(4, 10), currencyScale * leagueDropMult, rng)));
                    break;
                case "Ritual":
                    AddStackable(pools.RitualSplinter, Math.Max(1, ScaledCount(rng.Next(4, 10), currencyScale * leagueDropMult, rng)));
                    break;
                case "Heist":
                    var contracts = new HeistContractDrops(player, level);
                    for (int c = 0; c < Math.Max(1, themedCount - 1); c++)
                        if (contracts.Roll(rng) is { } contract) rolled.Add(contract);
                    break;
                case "Gems" or "HardModeGems":
                    for (int c = 0; c < themedCount; c++)
                        if (drops.GemDrop(level, rng, supportsOnly: false, context) is { } gd) rolled.Add(gd);
                    break;
                case "Uniques":
                {
                    var uniqueCatalog = UniquesFor(player);
                    var eligible = uniqueCatalog.All.Where(u => drops.IsDropEligibleUnique(u, level, context)
                        && catalog.Find(u.BaseTypeId) is { } bt && (ItemDrops.Droppable(bt) || bt.Tags.Contains("ward_armour"))).ToArray();
                    if (eligible.Length > 0 && drops.PickUnique(eligible, rng, level, context) is { } chosen
                        && uniqueCatalog.Create(chosen, rng) is { } item && catalog.ByHash(item.TypeHash) is { } bt)
                        rolled.Add(new(item with { ItemLevel = (byte)level, Identified = false }, bt));
                    break;
                }
            }
        }

        // Dedicated Ward armour base drop chance from excavated chests. Specialized currency, Stacked Deck, Scarab,
        // Essence and Divination Card drops come from remnants (RollSpecializedRemnantDrops) and typed Logbook chests.
        double wardChestChance = (tier == ExpeditionTables.ChestTier.High ? 0.10 : tier == ExpeditionTables.ChestTier.Mid ? 0.05 : 0.02) * leagueDropMult;
        if (pools.WardBases.Length > 0 && rng.NextDouble() < wardChestChance)
            RollWardEquipment(catalog, rolls, pools, level, rng, rolled);

        if (mapStat(Stat.MapExpeditionChestDoubleDropsChancePct) is int doubleChance && doubleChance > 0 && rng.Next(100) < doubleChance)
        {
            rolled.AddRange(rolled.ToArray());
            foreach (uint hash in artifacts.Keys)
                artifacts[hash] = checked(artifacts[hash] * 2);
        }

        // An excavated chest's loot goes through GameEvents.ChestDrops (kind "chest", the chest's type id), as other
        // containers' does.
        if (chestType is { Length: > 0 }) GameEvents.RunChestDrops(player, "chest", chestType, rolled);
        return [.. ItemDrops.Stacked(rolled).Select(d => d.Item)];
    }

    /// <summary>ObjectUse: the detonator starts the chain (owner only), a ready chest opens.</summary>
    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is null || !_states.TryGetValue(player.Instance, out var state) || state.Plan is null) return false;
        if (use.TargetId == state.DetonatorId && state.Revealed)
        {
            if (!IsOwner(player, state))
            {
                if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea)
                {
                    int current = player.ActionCount;
                    await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                        still: () => PlayerActionCurrent(player, current));
                }
                return true;
            }
            return await Interact(player, state, use, requestedAt, state.Plan.Detonator, 4, () => Detonate(player, state));
        }
        if (!state.Chests.TryGetValue(use.TargetId, out var chest)) return false;
        if (chest.Opened)
        {
            if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea)
            {
                int current = player.ActionCount;
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                    still: () => PlayerActionCurrent(player, current));
            }
            return true;
        }
        return await Interact(player, state, use, requestedAt, chest.Cell, 10, () => OpenChest(player, state, use.TargetId, allowBeforeReady: true));
    }

    /// <summary>A click on an object as the other walked-up objects take it (MapStrongboxes.Use): the walk up, the action's start
    /// and end, nothing for a dead, closing or leaving player, and the work only if the player is still in reach once there.</summary>
    static async Task<bool> Interact(Player player, State state, InstanceTransfer.UseSkillOnObject use, double requestedAt,
        (int X, int Y) at, int reach, Func<Task> act)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await state.Gate.WaitAsync();
        try
        {
            if (PlayerActionCurrent(player, action) && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                && PlayerWalk.InReach(player.Walk.Position(AreaTime(player)), at, reach, player.Layout.Walkable))
                await act();
        }
        finally
        {
            Persist(player, state);
            state.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    // ---- The plan ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The whole encounter, decided once from the instance's own draws: the faction is the one the instance's plugin state
    /// names, the site the encounter room's detonator line, the counts the level's ExpeditionBalancePerLevel row
    /// (<c>__col1 == 0</c> for maps/campaign, <c>__col1 == 1</c> for Logbooks). Null when the layout holds no such room
    /// or nothing fits around it.
    /// </summary>
    public static Plan? MakePlan(Player player, int level)
    {
        var layout = player.Layout;
        int faction = DeclaredFaction(player);
        if (faction < 0 || RoomDetonator(layout) is not { } room) return null;
        bool isLogbook = IsLogbook(player);
        var balance = ExpeditionTables.BalanceFor(level, isLogbook);
        int chests = balance.Chests, explosives = balance.Explosives, remnantCount = balance.Remnants;
        var rng = Rng(player, 0);
        var mods = MapModsOf(player);
        var hardMode = LeagueFor(player).HardMode;
        int S(uint stat) => mods?.Get(stat) ?? 0;
        bool extreme = S(Stat.AtlasKeystoneExtremeArchaeology) > 0;
        explosives = extreme || S(Stat.MapExpeditionOnlyOneExplosive) > 0
            ? 1 : Math.Min(byte.MaxValue, ScaleCount(explosives, S(Stat.MapExpeditionExplosivesPlusPct)));
        // MapAreaStats already folds Extreme Archaeology's +200% radius / +100% range into these area stats so the
        // client preview matches. Unfold them here to keep fx_quantities' (base, extreme, inc_pct) input contract.
        int radius = ComputeExpeditionBlastRadius(ExpeditionTables.BlastRadius, extreme ? 1 : 0,
            S(Stat.MapExpeditionExplosionRadiusPlusPct) - (extreme ? 200 : 0));
        double placeRange = ComputeExpeditionPlaceRange(ExpeditionTables.PlaceRange, extreme ? 1 : 0,
            S(Stat.MapExpeditionMaximumPlacementDistancePlusPct) - (extreme ? 100 : 0));
        double fuseBurnScale = ComputeExpeditionFuseScale(S(Stat.MapExpeditionFuseBurnTimePlusPct));
        var site = room.Cell;
        string factionId = ExpeditionTables.FactionIds[faction];
        var (obstructedBoxes, noSpawningBoxes, _) = ExpeditionTables.CollectLayoutRegions(layout);
        var logbookPool = isLogbook ? CollectLogbookSurfaceCells(layout, site, obstructedBoxes, noSpawningBoxes, rng) : null;
        int logbookCursor = 0;

        var markers = new List<Marker>();
        var remnants = new List<Remnant>();
        int baseChests = chests + Math.Max(0, S(Stat.MapExpeditionChestMarkerCountPlus));
        int bonusLow = Math.Max(0, S(Stat.MapExpeditionCommonChestMarkerCountPlus));
        int bonusMid = Math.Max(0, S(Stat.MapExpeditionUncommonChestMarkerCountPlus));
        int bonusHigh = Math.Max(0, S(Stat.MapExpeditionEpicChestMarkerCountPlus));
        int totalChests = baseChests + bonusLow + bonusMid + bonusHigh;
        int baseElites = isLogbook
            ? rng.Next(ExpeditionTables.LogbookElitesMin, ExpeditionTables.LogbookElitesMax + 1)
            : rng.Next(ExpeditionTables.ElitesMin, ExpeditionTables.ElitesMax + 1);
        int elites = ScaleCount(baseElites, S(Stat.MapExpeditionEliteMarkerCountPlusPct));
        int faridunElites = Math.Max(0, S(Stat.MapExpeditionFaridunEliteMarkerCountPlus));
        int baseTotalMarkers = isLogbook ? balance.Markers : ExpeditionTables.Markers;
        int regular = ScaleCount(Math.Max(1, baseTotalMarkers - chests - baseElites), S(Stat.MapExpeditionNumberOfMonsterMarkersPlusPct));
        int faridunRegular = Math.Max(0, S(Stat.MapExpeditionFaridunMonsterMarkerCountPlus));
        int totalMarkers = totalChests + elites + faridunElites + regular + faridunRegular;

        (int X, int Y)? PickCell(ExpeditionTables.MarkerKind kind, IReadOnlyList<(int X, int Y)> placed, double sep)
        {
            if (logbookPool is { Count: > 0 })
                return NextSpacedCell(logbookPool, ref logbookCursor, placed, sep);
            return Scatter(layout, rng, site, kind == ExpeditionTables.MarkerKind.Chest
                ? (ExpeditionTables.ChestDistMin, ExpeditionTables.ChestDistMax)
                : (ExpeditionTables.MarkerDistMin, ExpeditionTables.MarkerDistMax),
                placed, sep);
        }

        var markerCells = new List<(int X, int Y)>(totalMarkers);
        for (int i = 0; i < totalMarkers; i++)
        {
            ExpeditionTables.MarkerKind kind;
            if (i < totalChests) kind = ExpeditionTables.MarkerKind.Chest;
            else if (i < totalChests + elites) kind = ExpeditionTables.MarkerKind.Elite;
            else if (i < totalChests + elites + faridunElites) kind = ExpeditionTables.MarkerKind.FaridunElite;
            else if (i < totalChests + elites + faridunElites + faridunRegular) kind = ExpeditionTables.MarkerKind.FaridunRegular;
            else kind = ExpeditionTables.MarkerKind.Regular;

            var cell = PickCell(kind, markerCells, ExpeditionTables.MarkerSepMin);
            if (cell is null) continue;
            markerCells.Add(cell.Value);

            var tier = ExpeditionTables.ChestTier.Low;
            string chestType = "";
            string markerAo;
            if (kind == ExpeditionTables.MarkerKind.Chest)
            {
                if (i < bonusHigh) tier = ExpeditionTables.ChestTier.High;
                else if (i < bonusHigh + bonusMid) tier = ExpeditionTables.ChestTier.Mid;
                else if (i < bonusHigh + bonusMid + bonusLow) tier = ExpeditionTables.ChestTier.Low;
                else
                {
                    double r = rng.NextDouble();
                    tier = r < ExpeditionTables.ChestHighChance ? ExpeditionTables.ChestTier.High
                        : r < ExpeditionTables.ChestHighChance + ExpeditionTables.ChestMidChance ? ExpeditionTables.ChestTier.Mid
                        : ExpeditionTables.ChestTier.Low;
                }
                if (isLogbook)
                    (markerAo, chestType) = ExpeditionTables.PickLogbookChest(factionId, tier, hardMode, rng);
                else
                {
                    chestType = ExpeditionTables.ChestPath(factionId, tier);
                    markerAo = ExpeditionTables.MarkerAo(kind, rng);
                }
            }
            else
            {
                markerAo = ExpeditionTables.MarkerAo(kind, rng);
            }
            markers.Add(new Marker(cell.Value, kind, tier, chestType, 0, rng.NextDouble() * Math.Tau, markerAo));
        }

        // Sample one weighted tag per remnant from ExpeditionAreas.__col4 so the cultural tag never masks all 32 generic suffixes.
        var relicTagChoices = ExpeditionTables.WeightedRelicTags(layout.Id);
        remnantCount = ScaleCount(remnantCount + Math.Max(0, S(Stat.MapExpeditionRelicsPlus)), S(Stat.MapExpeditionRelicsPlusPct));
        var remnantCells = new List<(int X, int Y)>(remnantCount);
        int remnantScanOffset = logbookCursor;
        int remnantScanned = 0;
        (int X, int Y)? PickLogbookRemnantCell()
        {
            if (logbookPool is not { Count: > 0 }) return null;
            double remSep2 = ExpeditionTables.RemnantSepMin * ExpeditionTables.RemnantSepMin;
            double markSep2 = ExpeditionTables.MarkerSepMin * ExpeditionTables.MarkerSepMin;
            while (remnantScanned < logbookPool.Count)
            {
                var c = logbookPool[(remnantScanOffset + remnantScanned++) % logbookPool.Count];
                if (IsFarEnough(c, remnantCells, remSep2) && IsFarEnough(c, markerCells, markSep2))
                    return c;
            }
            return null;
        }
        static bool IsFarEnough((int X, int Y) c, IReadOnlyList<(int X, int Y)> placed, double sep2)
        {
            for (int j = 0; j < placed.Count; j++)
            {
                double dx = c.X - placed[j].X, dy = c.Y - placed[j].Y;
                if (dx * dx + dy * dy < sep2) return false;
            }
            return true;
        }
        for (int i = 0; i < remnantCount; i++)
        {
            var cell = logbookPool is { Count: > 0 }
                ? PickLogbookRemnantCell()
                : Scatter(layout, rng, site, (ExpeditionTables.RemnantDistMin, ExpeditionTables.RemnantDistMax),
                    remnantCells, ExpeditionTables.RemnantSepMin);
            if (cell is null) continue;
            remnantCells.Add(cell.Value);
            var relicTags = ExpeditionTables.PickRelicTags(relicTagChoices, rng);
            int extraSuffixes = S(Stat.MapExpeditionXExtraRelicSuffixes)
                + (S(Stat.MapExpeditionExtraRelicSuffixChancePct) is int sc && sc > 0 && rng.Next(100) < sc ? 1 : 0);
            string relicAo = ExpeditionTables.RelicAoFor(layout.Id, level, rng, relicTags);
            remnants.Add(new Remnant(cell.Value, ExpeditionTables.RollRelicMods(rng,
                S(Stat.MapExpeditionXExtraRelicPrefixes), extraSuffixes, level, hardMode, relicTags),
                0, rng.NextDouble() * Math.Tau, relicAo));
        }

        var all = markers.Select(m => m.Cell).Concat(remnants.Select(r => r.Cell)).ToList();
        if (all.Count == 0) return null;
        var box = (all.Min(c => c.X), all.Min(c => c.Y), all.Max(c => c.X) + 1, all.Max(c => c.Y) + 1);
        var dirt = new List<(int X, int Y, byte Size)>();
        int dirtCount = Math.Min(512, (int)Math.Round(ExpeditionTables.DirtPerMarker * all.Count));
        for (int i = 0; i < dirtCount; i++)
        {
            var near = all[rng.Next(all.Count)];
            double angle = rng.NextDouble() * 2 * Math.PI, r = rng.NextDouble() * 20;
            // The lattice is a byte per axis (a cell / 10): a marker near the map's edge stays at 0.
            var lattice = (Math.Clamp((int)((near.X + r * Math.Cos(angle)) / 10), 0, 255), Math.Clamp((int)((near.Y + r * Math.Sin(angle)) / 10), 0, 255));
            double roll = rng.NextDouble();
            byte size = roll < ExpeditionTables.DirtLargeChance ? (byte)3
                : roll < ExpeditionTables.DirtLargeChance + ExpeditionTables.DirtMediumChance ? (byte)2 : (byte)1;
            if (!dirt.Any(d => d.X == lattice.Item1 && d.Y == lattice.Item2)) dirt.Add((lattice.Item1, lattice.Item2, size));
        }
        dirt.Sort((a, b) => b.Size.CompareTo(a.Size));
        return new Plan(site, room.Rotation, factionId, explosives, markers, remnants, box, dirt)
        {
            Radius = (byte)radius,
            PlaceRange = placeRange,
            FuseBurnScale = fuseBurnScale,
            IsLogbook = isLogbook,
            ObstructedBoxes = obstructedBoxes,
        };
    }

    /// <summary>Walks the reachable surface floor of a Logbook layout via coarse step-4 BFS from the detonator,
    /// staying strictly outside subterranean <c>FeatureAreas</c>, <c>expedition_no_spawning</c>, and
    /// <c>expedition_obstructed</c> boxes, then shuffles deterministically with <paramref name="rng"/>.</summary>
    static List<(int X, int Y)> CollectLogbookSurfaceCells(AreaLayout layout, (int X, int Y) site,
        IReadOnlyList<ExpeditionTables.WorldBox> obstructed, IReadOnlyList<ExpeditionTables.WorldBox> noSpawning, Random rng)
    {
        const int step = 4;
        var start = Floor(layout, site);
        int w = layout.GridW, h = layout.GridH;
        if (w <= 0 || h <= 0) return [];
        int cw = (w + step - 1) / step, ch = (h + step - 1) / step;
        var visited = new bool[cw * ch];
        var queue = new Queue<(int X, int Y)>();
        var strict = new List<(int X, int Y)>();
        var relaxed = new List<(int X, int Y)>();

        bool TryVisit(int x, int y)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return false;
            int idx = (y / step) * cw + (x / step);
            if ((uint)idx >= (uint)visited.Length || visited[idx]) return false;
            if (!layout.WalkableFor(x, y, 0) || InFeatureArea(layout, (x, y))) return false;
            visited[idx] = true;
            queue.Enqueue((x, y));
            return true;
        }

        var featureRects = layout.Level?.Records is { Count: > 0 } records
            ? AreaExits.FeatureRooms(records)
                .Where(fr => fr.Feature.StartsWith("Expedition", StringComparison.Ordinal))
                .Select(fr => fr.CellRect)
                .ToArray()
            : [];

        TryVisit(start.X, start.Y);
        ReadOnlySpan<(int Dx, int Dy)> dirs = [(step, 0), (-step, 0), (0, step), (0, -step)];
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            if (Distance((cx, cy), site) >= 25)
            {
                relaxed.Add((cx, cy));
                bool blocked = false;
                for (int i = 0; i < noSpawning.Count && !blocked; i++)
                    if (noSpawning[i].Contains(cx, cy)) blocked = true;
                for (int i = 0; i < obstructed.Count && !blocked; i++)
                    if (obstructed[i].Contains(cx, cy)) blocked = true;
                for (int i = 0; i < featureRects.Length && !blocked; i++)
                {
                    var r = featureRects[i];
                    if (cx >= r.X0 && cx < r.X1 && cy >= r.Y0 && cy < r.Y1) blocked = true;
                }
                if (!blocked) strict.Add((cx, cy));
            }
            foreach (var (dx, dy) in dirs)
            {
                int nx = cx + dx, ny = cy + dy;
                int mx = cx + dx / 2, my = cy + dy / 2;
                if (mx >= 0 && my >= 0 && mx < w && my < h && layout.WalkableFor(mx, my, 0))
                    TryVisit(nx, ny);
            }
        }

        var chosen = strict.Count >= 64 ? strict : relaxed;
        for (int i = chosen.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (chosen[i], chosen[j]) = (chosen[j], chosen[i]);
        }
        return chosen;
    }

    static (int X, int Y)? NextSpacedCell(IReadOnlyList<(int X, int Y)> pool, ref int cursor,
        IReadOnlyList<(int X, int Y)> placed, double sep)
    {
        double sep2 = sep * sep;
        while (cursor < pool.Count)
        {
            var candidate = pool[cursor++];
            bool ok = true;
            for (int i = 0; i < placed.Count; i++)
            {
                double dx = candidate.X - placed[i].X, dy = candidate.Y - placed[i].Y;
                if (dx * dx + dy * dy < sep2) { ok = false; break; }
            }
            if (ok) return candidate;
        }
        return null;
    }

    /// <summary>A cell at a distance in <paramref name="range"/> from the detonator, inside the map, on floor and at least
    /// <paramref name="sep"/> from every cell already placed; null after 8 tries (a create outside the map closes the
    /// client).</summary>
    public static int ScaleCount(int count, int percent) => (int)Math.Clamp((long)count * Math.Max(0L, 100L + percent) / 100, 0, ushort.MaxValue);

    static (int X, int Y)? Scatter(AreaLayout layout, Random rng, (int X, int Y) site, (double Min, double Max) range,
        IEnumerable<(int X, int Y)> placed, double sep)
    {
        var taken = placed.ToList();
        for (int attempt = 0; attempt < 8; attempt++)
        {
            double angle = rng.NextDouble() * 2 * Math.PI;
            double dist = range.Min + rng.NextDouble() * (range.Max - range.Min);
            (int X, int Y) cell = ((int)Math.Round(site.X + dist * Math.Cos(angle)), (int)Math.Round(site.Y + dist * Math.Sin(angle)));
            if (!InMap(layout, cell)) continue;
            if (!layout.WalkableFor(cell.X, cell.Y, 0)) continue;
            if (taken.All(c => Distance(c, cell) >= sep)) return cell;
        }
        return null;
    }

    static (int X, int Y) SpotNear(AreaLayout layout, (int X, int Y) center, double low, double high, Random rng)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            double angle = rng.NextDouble() * Math.Tau, radius = low + rng.NextDouble() * (high - low);
            (int X, int Y) at = ((int)Math.Round(center.X + radius * Math.Cos(angle)), (int)Math.Round(center.Y + radius * Math.Sin(angle)));
            if (InMap(layout, at) && layout.WalkableFor(at.X, at.Y, 0)) return at;
        }
        return center;
    }
}
