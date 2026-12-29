using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

namespace GameServer.Modules.Incursion;

/// <summary>
/// Alva's incursions in an area instance: normally three spots, the one she stands at, her dialogue, and the time-limited run
/// her portal opens, laid out on the past room's own room file around a floor cell by her.
/// <list type="bullet">
/// <item>The incursions belong to the instance (<see cref="IncursionRun"/> and its <see cref="Live"/> part): a new instance
/// whose stats give Alva's master mission (<see cref="Rolled"/>) plans the spots when its monsters are placed
/// (<see cref="Populated"/>); every player in the instance sees and drives the same ones (the world objects replay to a
/// later player with the area's own object records), and they end with the instance, not with a player leaving.</item>
/// <item>The instance's IncursionRules ruleset is added before 0x21 (S→C 0x1f), only where it has an incursion. The portal
/// appears when a character comes near the spot and Alva when one comes close; a click on her opens her dialogue (she is an
/// NPC of each player in the instance, who is given the <see cref="OwnerFlag"/> session flag her "Enter Incursion" option
/// requires); the option opens the portal, and a click on the portal starts the run for that player.</item>
/// <item>The run: the character lands on the room's telepad, the two architects stand on its architect spawns, the cursed
/// treasures on its treasure spots, the temple slot's closed doors at the measured offsets, and 150..187 monsters of the
/// area's two pack families over its pack spots. The timer (0x163) starts 28 frames after the last create, a kill by
/// anyone adds its bracket's seconds, a cursed treasure costs 8; at 0 everyone inside is put back beside Alva, the run's
/// entities are removed and the next spot can show her. Another player who clicks the open portal joins the run in
/// progress; the run's owner (who started it) is whose temple plan it advances, so it is dropped, with the spot kept, when
/// the owner leaves.</item>
/// <item>Which room a run opens and which architects it meets is the owner's temple plan's (<see cref="IncursionTemple"/>),
/// and the run's outcome is applied to it and saved under the owner's character. The temple panel (0x223 state and 0x7b
/// kind 0x18) opens at a run's start and closes at its end.</item>
/// </list>
/// Players can return early through the telepad. The last departure through it settles the room. <see cref="TempleRun"/> redeems the plan.
/// </summary>
public sealed class IncursionEncounter
{
    /// <summary>Delay after <see cref="FadeTeleportPlayer"/> returns (0.18 s fade-out + 0.25 s fade-in = 0.43 s total,
    /// returning while fade-in is still active) before closing the portal and fountaining incursion rewards.</summary>
    const double ReturnPostFadeDelaySeconds = 0.30;
    /// <summary>Length of the closing portal animation (<c>Alva_Cazar_Altar/rig.amd</c>: <c>fadein_present [1000]</c>).</summary>
    const double PortalFadeInSeconds = 1.0;

    /// <summary>The session quest flag Alva's "Enter Incursion" NPCTalk row requires (QuestFlag1), as Delve's
    /// DelveOwner is one: the client lists the option and the Gateway lets it through only with it.</summary>
    public const string OwnerFlag = "IncursionOwner";
    const string StartedFlag = "IncursionStarted";
    const string FinishedFlag = "IncursionFinished";
    public const string ReadyFlag = "IncursionTempleReady";
    public const string TutorialFoundFlag = "AlvaTutorialIncursionFound";
    public const string FirstCompleteFlag = "AlvaFirstIncursionComplete";
    public const string MissionReceivedFlag = "AlvaMission-Received";
    public const string MissionProgressedFlag = "AlvaMission-Progressed";
    public const string MissionCompleteFlag = "AlvaMission-Complete";
    public const string MissionFailedFlag = "AlvaMission-Failed";
    static readonly string[] SessionMissionFlags =
    [
        MissionReceivedFlag, MissionProgressedFlag, MissionCompleteFlag, MissionFailedFlag,
    ];
    /// <summary>Where the league's temple plan is saved (<c>IPlayerWorld.AccountData</c>, falling back to legacy <c>CharacterData</c>).</summary>
    public const string TempleKey = "Incursion.temple.v1";

    public static string? ReadTemplePlan(Player player)
    {
        var world = WorldOf(player);
        return world.AccountData.Get(TempleKey) ?? ReadBestLegacyTemplePlan(CharacterName(player), player.Character.League);
    }

    public static string? ReadTemplePlanForOwner(string ownerCharacter, string? league)
    {
        string? resolvedLeague = league;
        if (Saves.IsOpen && CharacterSaves.AccountOf(ownerCharacter) is { Length: > 0 } account)
        {
            if (CharacterSaves.LookupCharacter(ownerCharacter)?.League is { Length: > 0 } ownerLeague)
                resolvedLeague = ownerLeague;
            if (resolvedLeague is { Length: > 0 }
                && AccountStash.For(AccountStash.Key(account, resolvedLeague), global::Game.ItemsForLeague(resolvedLeague)).ModuleData(TempleKey) is { } accPlan)
                return accPlan;
        }
        return ReadBestLegacyTemplePlan(ownerCharacter, resolvedLeague);
    }

    /// <summary>Returns the highest-progress legacy per-character temple plan across all characters on the same
    /// account and league (null when saves are closed).</summary>
    internal static string? ReadBestLegacyTemplePlan(string ownerCharacter, string? league)
    {
        if (!Saves.IsOpen) return null;
        string? bestJson = CharacterSaves.ModuleData(ownerCharacter, TempleKey);
        int bestDone = IncursionTemple.FromJson(bestJson)?.Done ?? -1;
        foreach (string chName in global::Game.SameLeagueAccountCharacters(ownerCharacter, league))
        {
            if (CharacterSaves.ModuleData(chName, TempleKey) is not { } json) continue;
            int done = IncursionTemple.FromJson(json)?.Done ?? -1;
            if (done > bestDone) { bestDone = done; bestJson = json; }
        }
        return bestJson;
    }
    const string FleshMerchant = "Metadata/Monsters/VaalWraith/VaalWraithChampionTreasurer";
    const string PassageStone = "Metadata/Items/Incursion/IncursionKey";

    public sealed class Treasure
    {
        public (int X, int Y) Cell;
        public bool Opened;
    }

    const int DoorSize = 4;
    internal sealed record PassageDoor(string Direction, (int X, int Y) Cell);

    /// <summary>The instance's incursions with what they need to run: Alva and her portal, the run's room and who is in it.</summary>
    internal sealed class Live(IncursionRun run)
    {
        public readonly IncursionRun Run = run;
        /// <summary>Held by the flow (a click, a reveal, the end); the tick skips its turn rather than wait on it, since a
        /// create awaits the frame the tick is part of.</summary>
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Alva, Portal, ExitPortal, Effect, Merchant;
        // Spent portals disappear, but their Alvas remain in the area's object replay.
        public readonly Dictionary<uint, (int X, int Y)> FinishedAlvas = [];
        public string? InitialPlan;
        public (int X, int Y) AlvaCell, PortalCell, RoomCentre, Landing, ExitPortalCell;
        public float ExitPortalRotation;
        public AreaLayout? ReachLayout;
        public bool[]? Reach;
        public Player? Owner;
        public readonly HashSet<Player> Inside = [];
        public IncursionTemple? Temple;
        public IncursionTemple.PickedRoom? Pick;
        public IncursionRoom? Room;
        public string RoomId = "";
        public readonly List<uint> RoomObjects = [];
        /// <summary>The monsters a room being built has created so far, so a build that stops half way can take them back.</summary>
        public readonly List<uint> Spawned = [];
        /// <summary>Read by a click before it takes <see cref="Gate"/>, written under it.</summary>
        public readonly ConcurrentDictionary<uint, Treasure> Treasures = [];
        public readonly ConcurrentDictionary<uint, PassageDoor> Doors = [];
        public readonly List<Reward> Rewards = [];
        public readonly HashSet<uint> PassageStones = [];
        public readonly Dictionary<string, int> HeldStones = new(StringComparer.Ordinal);
        public double Clock, EnteredAt, EffectAt;
        /// <summary>The start delay is over and the timer is running.</summary>
        public bool Started;
        /// <summary>The room is being created: the start delay runs from the last create.</summary>
        public bool Building;
        public bool AnySuccess, MissionFailed;
        public Body[]? Bindings;
        public int Dirty;
    }

    internal sealed record Reward(string By, Item Item);
    internal sealed record Body(uint Id, int Variety, int X, int Y);
    sealed record Saved(IncursionRun.Snapshot Run, uint Alva, uint Portal, uint Effect,
        (int X, int Y) AlvaCell, (int X, int Y) PortalCell, (int X, int Y) Centre, (int X, int Y) Landing,
        string? Owner, string[] Inside, string? Temple, IncursionTemple.PickedRoom? Pick, string Room,
        uint[] Objects, uint[] Spawned, Dictionary<uint, Treasure> Treasures,
        double Clock, double EnteredAt, double EffectAt, bool Started, bool Building, Body[] Bodies,
        bool AnySuccess = false, bool MissionFailed = false,
        Dictionary<uint, PassageDoor>? Doors = null, uint[]? PassageStones = null, Dictionary<string, int>? HeldStones = null,
        uint Merchant = 0, string? InitialPlan = null, Reward[]? Rewards = null,
        Dictionary<uint, (int X, int Y)>? FinishedAlvas = null, uint ExitPortal = 0,
        (int X, int Y) ExitPortalCell = default, float ExitPortalRotation = 0f);
    const string SaveKey = "Incursion.encounter.v1";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    static void Persist(Player player, Live live, bool unloading = false)
    {
        int revision = Volatile.Read(ref live.Dirty);
        var bodies = new List<Body>();
        foreach (uint id in live.Run.RoomMonsters)
            if (player.Area.Monsters.TryGetValue(id, out var body) && body.Variety is { } variety && !body.Dead)
            {
                var at = body.Walk.Position(AreaTime(player)); bodies.Add(new(id, variety.Row, at.X, at.Y));
            }
        string[] inside; lock (live.Inside) inside = [.. live.Inside.Select(CharacterName)];
        uint[] spawned; lock (live.Spawned) spawned = [.. live.Spawned];
        uint[] stones;
        Dictionary<string, int> held;
        lock (live.PassageStones) { stones = [.. live.PassageStones]; held = new(live.HeldStones, StringComparer.Ordinal); }
        // Like Blight, keep the potentially large reward list out of the periodic snapshot.
        Reward[]? rewards = null;
        if (unloading) lock (live.Rewards) rewards = [.. live.Rewards];
        player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(new Saved(live.Run.Save(), live.Alva, live.Portal, live.Effect,
            live.AlvaCell, live.PortalCell, live.RoomCentre, live.Landing, live.Owner is null ? null : CharacterName(live.Owner), inside,
            live.Temple?.ToJson(), live.Pick, live.RoomId, [.. live.RoomObjects], spawned, new(live.Treasures),
            live.Clock, live.EnteredAt, live.EffectAt, live.Started, live.Building, [.. bodies],
            live.AnySuccess, live.MissionFailed, new(live.Doors), stones, held, live.Merchant, live.InitialPlan, rewards,
            live.FinishedAlvas, live.ExitPortal, live.ExitPortalCell, live.ExitPortalRotation), Json);
        Interlocked.CompareExchange(ref live.Dirty, 0, revision);
    }

    static Live Restore(Player player, string text)
    {
        var s = JsonSerializer.Deserialize<Saved>(text, Json)!;
        Player? Member(string? name) => name is null ? null : CharacterName(player) == name ? player
            : InGame.Keys.FirstOrDefault(p => ReferenceEquals(p.Instance, player.Instance) && CharacterName(p) == name);
        var live = new Live(IncursionRun.Restore(s.Run))
        {
            Merchant = s.Merchant, InitialPlan = s.InitialPlan,
            Alva = s.Alva, Portal = s.Portal, ExitPortal = s.ExitPortal, Effect = s.Effect, AlvaCell = s.AlvaCell, PortalCell = s.PortalCell,
            RoomCentre = s.Centre, Landing = s.Landing,
            ExitPortalCell = s.ExitPortalCell == default ? s.Landing : s.ExitPortalCell,
            ExitPortalRotation = s.ExitPortalRotation,
            Owner = Member(s.Owner), Temple = IncursionTemple.FromJson(s.Temple),
            Pick = s.Pick, RoomId = s.Room, Clock = s.Clock, EnteredAt = s.EnteredAt, EffectAt = s.EffectAt,
            Started = s.Started, Building = s.Building, AnySuccess = s.AnySuccess, MissionFailed = s.MissionFailed, Bindings = s.Bodies,
        };
        if (IncursionTables.AllRooms.FirstOrDefault(r => r.Id == s.Room) is { } room) live.Room = IncursionRoom.Read(room.PastArm);
        live.RoomObjects.AddRange(s.Objects); live.Spawned.AddRange(s.Spawned);
        foreach (var (id, cell) in s.FinishedAlvas ?? []) live.FinishedAlvas[id] = cell;
        foreach (var (id, treasure) in s.Treasures) live.Treasures[id] = treasure;
        foreach (var (id, door) in s.Doors ?? []) live.Doors[id] = door;
        if (s.Rewards is not null) live.Rewards.AddRange(s.Rewards);
        live.PassageStones.UnionWith(s.PassageStones ?? []);
        foreach (var (name, count) in s.HeldStones ?? []) live.HeldStones[name] = count;
        foreach (string name in s.Inside) if (Member(name) is { } member) live.Inside.Add(member);
        return live;
    }

    readonly ConditionalWeakTable<InstanceState, Live> lives = new();

    /// <summary>Drops the module's tables (module unload); the instance's monsters stay as the area's own.</summary>
    public void Clear()
    {
        foreach (var (_, live) in lives)
            if (live.Owner is { } owner) Persist(owner, live, unloading: true);
        lives.Clear();
    }

    Live? LiveOf(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (lives.TryGetValue(instance, out var live)) return live;
        return instance.ContentState.TryGetValue(SaveKey, out var text) ? lives.GetValue(instance, _ => Restore(player, text)) : null;
    }

    /// <summary>Whether the instance has incursions still to advance.</summary>
    public bool Has(Player player) => LiveOf(player) is { } live && live.Run.Current != IncursionRun.Stage.Over;

    public bool AllCompleted(Player player) =>
        LiveOf(player) is not { } live || live.Run.Current == IncursionRun.Stage.Over;

    public bool IsActivePause(Player player) => LiveOf(player) is { Run.Current: IncursionRun.Stage.Inside };

    /// <summary>Alva's id in the instance, 0 when she is not there.</summary>
    public uint AlvaOf(Player player) => LiveOf(player)?.Alva ?? 0;

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static IEnumerable<Player> Clients(Player player) =>
        InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance) && Current(c));

    static double Distance((int X, int Y) a, (int X, int Y) b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    static bool OnFloor(AreaLayout layout, (int X, int Y) c) =>
        c.X >= 0 && c.Y >= 0 && c.X < layout.GridW && c.Y < layout.GridH && layout.WalkableFor(c.X, c.Y, 0);

    static bool InMap(AreaLayout layout, (int X, int Y) c) => c.X >= 0 && c.Y >= 0 && c.X < layout.GridW && c.Y < layout.GridH;

    // ---- the roll ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether the area has an incursion. CoreLeagues row 12 (Incursion) is a master mission the area's league chances do
    /// not roll (+0xa0 set, so <see cref="LeagueChances.Count"/> gives none): its row names the stats instead
    /// [data: DisableStat map_disable_missions, ForcedSpawnStat map_incursion_league, LeagueChanceStat
    /// map_master_mission_alva_%_chance, BaseLeagueChanceStat map_master_mission_alva_chance_+%], which a map's Atlas
    /// passives and mods give (<see cref="AreaLeagueStats"/>; none outside a map). The chance is increased as the client's
    /// league roll increases one, chance × (100 + increased) / 100 [ESTIMATE for this row: no capture shows a roll]. It is
    /// off where the map disables missions or the Incursion league (MapDisableLeagues bit of the row), has no extra
    /// content, nukes everything or is underlevelled; the row has no base chance, so a map with
    /// MapExtraContentHasNoBaseChanceToSpawn loses nothing else. <c>Game_LEAGUE_CHANCES=Incursion=N</c> is a test's chance
    /// for every populated area. An Incursion area itself never has one.
    /// </summary>
    public static bool Rolled(IReadOnlyDictionary<uint, int> stats, bool isMap, bool incursionArea, Random rng, int? forced = null) =>
        Rolled(stats, isMap, incursionArea, rng, forced, areaId: null, hardMode: false, introGuaranteed: false);

    public static bool Rolled(IReadOnlyDictionary<uint, int> stats, bool isMap, bool incursionArea, Random rng, int? forced,
        string? areaId, bool hardMode = false, bool introGuaranteed = false)
    {
        if (incursionArea) return false;
        int S(uint stat) => stats.GetValueOrDefault(stat);
        // A Mirage (map_is_djinn_recreated_area) does not copy Alva's mission (poewiki Mirage).
        if (S(Stat.MapDisableMissions) > 0 || S(Stat.MapIsDjinnRecreatedArea) > 0 || IncursionTables.LeagueRow is >= 0 and < 31 && (S(Stat.MapDisableLeagues) & (1 << IncursionTables.LeagueRow)) != 0
            || S(Stat.AtlasKeystoneNoExtraContent) > 0 || S(Stat.MapNukeEverything) > 0 || S(Stat.MapAreaUnderlevelled) > 0) return false;
        int chance;
        if (forced is int test) chance = test;
        else if (isMap)
        {
            if (S(Stat.MapIncursionLeague) > 0) return true;
            chance = S(Stat.MapMasterMissionAlvaPctChance) * (100 + S(Stat.MapMasterMissionAlvaChancePlusPct)) / 100;
        }
        else
        {
            if (introGuaranteed) return true;
            if (string.IsNullOrEmpty(areaId) || IncursionTables.LeagueRow < 0) return false;
            chance = LeagueChances.Current.ChanceOf(areaId, IncursionTables.LeagueRow, hardMode).Chance;
        }
        chance = Math.Clamp(chance, 0, 100);
        return chance >= 1 && (chance >= 100 || rng.Next(100) < chance);
    }

    /// <summary>The test chance <c>Game_LEAGUE_CHANCES</c> gives the Incursion row, as <see cref="LeagueChances"/> reads it for
    /// the rows it rolls.</summary>
    public static int? ForcedChance(string? setting) => LeagueChances.Forced(setting, "Incursion");

    /// <summary>The roll for an instance, pure in its area's stats and its population seed
    /// (<see cref="AreaPopulation.PopulationSeed"/>), so the entry can tell before the monsters are placed; the draws go on
    /// to the spots.</summary>
    static bool RolledFor(Player player, int populationSeed, out Random rng)
    {
        rng = new Random(populationSeed ^ 0x496e6375);
        var layout = player.Layout;
        if (!AllowsRandomLeagueEncounters(player)) return false;
        bool isMap = MapDevices.IsMapArea(layout.Hash);
        bool intro = !isMap && layout.Id == "2_7_10" && !player.Character.HasQuestFlag(FirstCompleteFlag);
        return Rolled(AreaLeagueStats(player) ?? new Dictionary<uint, int>(), isMap,
            layout.Id.StartsWith("Incursion_", StringComparison.Ordinal), rng,
            ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")),
            layout.Id, LeagueFor(player).HardMode, intro);
    }

    static int SpotCount(IReadOnlyDictionary<uint, int>? stats, int done) =>
        Math.Min(IncursionTemple.RunsToOpen - done, IncursionTables.SpotsPerArea
            + Math.Clamp(stats?.GetValueOrDefault(Stat.MapExtraIncursionPerArea) ?? 0, 0, IncursionTemple.RoomNodes - IncursionTables.SpotsPerArea));

    /// <summary><see cref="InstanceEvents.TerrainPluginStates"/>: when a new map rolls Alva's master mission, declares
    /// one per remaining spot of the area as <c>IncursionPastPlugin</c> states so both the client and
    /// <see cref="ServerLevels"/> generate each past room sub-area (<c>Incursion_Room*</c> / <c>roomsingle_1.dgr</c>)
    /// beside the map.</summary>
    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        if (IncursionTables.PluginId is not { } plugin || IncursionTables.RulesetRow is null || IncursionTemple.TempleGraph is null) return null;
        if (IncursionTables.AreaId(request.Area) is not { Length: > 0 } areaId || !AllowsRandomLeagueEncounters(request.Area, areaId, request.Map)) return null;
        bool isMap = MapDevices.IsMapArea(request.Area);
        bool intro = !isMap && areaId == "2_7_10"
            && CharacterSaves.Load(request.Character)?.QuestFlags?.Contains(FirstCompleteFlag) != true;
        var rollRng = new Random(AreaPopulation.PopulationSeed(request.Area, request.Seed) ^ 0x496e6375);
        if (!Rolled(request.AreaStats ?? new Dictionary<uint, int>(), isMap,
            areaId.StartsWith("Incursion_", StringComparison.Ordinal), rollRng,
            ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")), areaId, request.HardMode, intro))
            return null;

        int level = request.Map is { Area.Level: > 0 } map ? Math.Clamp(map.Area.Level, 1, 100) : ServerLevels.AreaLevel(areaId);
        string templeOwner = request.Map?.Owner ?? request.Character;
        var saved = ReadTemplePlanForOwner(templeOwner, request.League);
        var temple = saved is null ? IncursionTemple.Create(templeOwner, level) : IncursionTemple.FromJson(saved);
        if (temple is null) return null;

        var pickRng = new Random(unchecked((int)request.Seed) ^ 0x50617374);
        int count = SpotCount(isMap ? request.AreaStats : null, temple.Done);
        if (count == 0) return null;
        var states = new List<(ushort Plugin, byte[] State)>(count);
        var usedSlots = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            if (temple.Pick(level, pickRng, usedSlots) is not { } pick
                || IncursionTables.AllRooms[pick.Room] is not { Hash16: > 0 and <= ushort.MaxValue, PastArm.Length: > 0 } room
                || temple.ClientSlotIndex(pick.Slot) is not (>= 0 and var clientSlot)) break;
            usedSlots.Add(pick.Slot);
            states.Add((plugin, IncursionPastGeneration.EncodeState((ushort)room.Hash16, clientSlot)));
        }
        return states.Count > 0 ? states : null;
    }

    static IReadOnlyList<(ushort RoomHash, int ClientSlot)> DeclaredPastStates(Player player)
    {
        if (IncursionTables.PluginId is not { } plugin
            || ServerLevels.PluginStateListOf(player.Layout.Id, player.Seed) is not { Count: > 0 } states) return [];
        var list = new List<(ushort RoomHash, int ClientSlot)>();
        foreach (var (id, state) in states)
            if (id == plugin && IncursionPastGeneration.IsSupportedState(state))
                list.Add(IncursionPastGeneration.DecodeState(state));
        return list;
    }

    static List<DoodadRecord> PastRecordsOf(AreaLayout layout) =>
        layout.Level?.Records.Where(r => r.FeatureRow == IncursionPastGeneration.FeatureRow).ToList() ?? [];

    static PlacedRoom? FindPastRoom(DoodadRecord record, string? expectedArm)
    {
        if (!string.IsNullOrEmpty(expectedArm))
            foreach (var room in record.Rooms)
                if (string.Equals(room.Room.Path, expectedArm, StringComparison.OrdinalIgnoreCase)) return room;
        return record.Rooms.OrderByDescending(r => r.Room.Width * r.Room.Height).FirstOrDefault();
    }

    static (int X, int Y) RoomCentreOf(PlacedRoom placed) =>
        (placed.X * IncursionRoom.TileCells + placed.Room.Width * IncursionRoom.TileCells / 2,
         placed.Y * IncursionRoom.TileCells + placed.Room.Height * IncursionRoom.TileCells / 2);

    static bool InRecord(DoodadRecord record, (int X, int Y) c) =>
        c.X >= record.X * IncursionRoom.TileCells && c.X < (record.X + record.W) * IncursionRoom.TileCells
        && c.Y >= record.Y * IncursionRoom.TileCells && c.Y < (record.Y + record.H) * IncursionRoom.TileCells;

    static (int X, int Y)? NearInRecord(AreaLayout layout, DoodadRecord record, (int X, int Y) target)
    {
        if (InRecord(record, target) && OnFloor(layout, target)) return target;
        int x0 = Math.Max(0, record.X * IncursionRoom.TileCells);
        int y0 = Math.Max(0, record.Y * IncursionRoom.TileCells);
        int x1 = Math.Min(layout.GridW, (record.X + record.W) * IncursionRoom.TileCells);
        int y1 = Math.Min(layout.GridH, (record.Y + record.H) * IncursionRoom.TileCells);
        (int X, int Y)? best = null;
        long bestDistSq = long.MaxValue;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                if (!layout.WalkableFor(x, y, 0)) continue;
                long dx = x - target.X, dy = y - target.Y;
                long d2 = dx * dx + dy * dy;
                if (d2 < bestDistSq) { bestDistSq = d2; best = (x, y); }
            }
        return best;
    }

    // ---- the area ------------------------------------------------------------------------------------------------

    /// <summary>A new instance's incursion: normally three spots where a league encounter stands
    /// (<see cref="AreaPopulation.EncounterSpot"/>), <see cref="IncursionTables.SpotSeparation"/> apart, each one reachable
    /// from where the character arrives.</summary>
    public Task Populated(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (!AllowsRandomLeagueEncounters(player) || player.Instance is not { } instance || layout.Walkable is null) return Task.CompletedTask;
        Random rng;
        int maxSpots;
        if (layout.Level is not null)
        {
            // A Mirage copy keeps its source's terrain plugin states, so the past rooms stand in its level (same layout),
            // but Alva's mission is not copied.
            if (IsRecreatedArea(player)) return Task.CompletedTask;
            var pastRecords = PastRecordsOf(layout);
            if (pastRecords.Count == 0) return Task.CompletedTask;
            rng = new Random(area.Seed ^ 0x496e6375);
            maxSpots = pastRecords.Count;
        }
        else
        {
            if (!RolledFor(player, area.Seed, out rng)) return Task.CompletedTask;
            var owner = MapOwnerOf(player) ?? CharacterName(player);
            maxSpots = SpotCount(MapDevices.IsMapArea(layout.Hash) ? AreaLeagueStats(player) : null,
                IncursionTemple.FromJson(ReadTemplePlanForOwner(owner, player.Character.League))?.Done ?? 0);
            if (maxSpots == 0) return Task.CompletedTask;
        }
        var taken = area.Taken.ToList();
        var spots = new List<(int X, int Y)>();
        for (int tries = 0; tries < maxSpots * 2 && spots.Count < maxSpots; tries++)
        {
            if (AreaPopulation.EncounterSpot(area, taken, rng)
                is not { } at) break;
            taken.Add(at);
            var portal = (X: at.X + IncursionTables.Portal1Offset.X, Y: at.Y + IncursionTables.Portal1Offset.Y);
            if (!InMap(layout, portal)
                || spots.Any(s => Distance(s, at) < IncursionTables.SpotSeparation)) continue;
            spots.Add(at);
        }
        if (spots.Count == 0) return Task.CompletedTask;
        var live = new Live(new IncursionRun(spots, area.Level, area.Seed));
        lives.AddOrUpdate(instance, live);
        Persist(player, live);
        Console.WriteLine($"[incursion] {layout.Id}: {spots.Count} spot(s), level {area.Level}");
        return Task.CompletedTask;
    }

    /// <summary>The IncursionRules ruleset (S→C 0x1f) for an instance that has an incursion, sent before 0x21 as the official
    /// area header lists it where Alva is placed. The first entry has not placed the monsters yet, so it reads the roll; a
    /// later one reads what was placed.</summary>
    public IEnumerable<(string Log, byte[] Message)> EntryMessages(Player player)
    {
        if (IncursionTables.RulesetRow is not byte rules || player.Layout.Walkable is null) return [];
        bool has = LiveOf(player) is not null
            || DeclaredPastStates(player).Count > 0 && !IsRecreatedArea(player)
            || (player.Layout.Level is null && player.Instance?.World.Populated != true
                && RolledFor(player, AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed), out _));
        return has ? [($"0x001f ruleset IncursionRules (row {rules})", InstanceProtocol.AddRuleset(rules))] : [];
    }

    // ---- the players ---------------------------------------------------------------------------------------------

    /// <summary>A player entered (the first time, again by portal or after death, or as a second party member): Alva is
    /// theirs to talk to when she is out. The objects themselves come with the join, as the area has them. Someone who
    /// left a run by dying is not in it any more.</summary>
    public async Task Entered(Player player)
    {
        // Restore a completed plan's options in towns and hideouts even after disconnect or module reload.
        if (LiveOf(player) is not { } live)
        {
            await ClearMissionFlags(player);
            return;
        }
        await live.Gate.WaitAsync();
        try
        {
            lock (live.Inside) live.Inside.Remove(player);
            if (live.Bindings is { } bindings)
            {
                var used = new HashSet<uint>(); var ids = new Dictionary<uint, uint>();
                foreach (var body in bindings)
                {
                    var found = player.Area.Monsters.FirstOrDefault(p => !used.Contains(p.Key) && !p.Value.Dead && p.Value.Variety?.Row == body.Variety
                        && (p.Key == body.Id || Distance(p.Value.Walk.Position(AreaTime(player)), (body.X, body.Y)) <= 4));
                    if (found.Value is null) continue;
                    used.Add(found.Key); ids[body.Id] = found.Key;
                }
                live.Run.Rebind(ids); live.Bindings = null;
                live.Merchant = ids.GetValueOrDefault(live.Merchant);
            }
            if (live.Building) { await Rollback(player, live); live.Building = false; }
            // An empty instance has no runner to clean up an interrupted room. Do this before
            // exposing the portal again, even if the returning character has the same name.
            if (live.Run.Current == IncursionRun.Stage.Inside && (live.Owner is null || !Current(live.Owner)))
                await Abandon(player, live);
            await SyncPlayer(player, live);
            Persist(player, live);
        }
        finally { live.Gate.Release(); }
    }

    /// <summary>A player leaves. The mission flags clear while a completed plan follows the character.</summary>
    public async Task Leaving(Player player)
    {
        if (LiveOf(player) is { } live)
        {
            await live.Gate.WaitAsync();
            try
            {
                await LeaveRoom(player, live);
                if (ReferenceEquals(live.Owner, player)) live.Owner = null;
                // A closed connection cannot publish object removals. A remaining party member's
                // runner, or the first returning visitor, will abandon the room and remove its stones.
                await DropHeldPassageStones(player, live);
                Persist(player, live);
            }
            finally { live.Gate.Release(); }
        }
        await ClearMissionFlags(player);
    }

    static ushort AlvaWildNpcRow() => MissionTrackers.NpcRow0Based("Metadata/NPC/League/Incursion/TreasureHunterWild");

    static Task ClearAlvaTracker(Player player)
    {
        ushort alvaRow = AlvaWildNpcRow();
        return alvaRow == 0 ? Task.CompletedTask
            : MissionTrackers.ClearTracker(player, alvaRow, InstanceTimers.TrackerKind.MasterNpc,
                "0x015f clear Incursion mission tracker");
    }

    public async Task OnDeath(PlayerDiedContext death)
    {
        var player = death.Player;
        if (LiveOf(player) is not { } live) return;
        await live.Gate.WaitAsync();
        try
        {
            // A checkpoint revive can stay in this area. Keep the owner's plan for the
            // party, but stop updating or returning the player who died.
            await LeaveRoom(player, live);
            await DropHeldPassageStones(player, live);
            Persist(player, live);
        }
        finally { live.Gate.Release(); }
        await ClearAlvaTracker(player);
    }

    static async Task LeaveRoom(Player player, Live live)
    {
        lock (live.Inside) if (!live.Inside.Remove(player)) return;
        await ClearRoomUi(player);
        if (Current(player)) await UpdateTemple([player], live.Temple);
    }

    static async Task DropHeldPassageStones(Player player, Live live)
    {
        var drops = new List<(uint Id, WorldItemObject Item, string Log)>();
        lock (live.PassageStones)
        {
            if (!live.HeldStones.Remove(CharacterName(player), out int count)
                || live.Run.Current != IncursionRun.Stage.Inside || live.Run.Left is not > 0
                || ItemsFor(player).Find(PassageStone) is not { Supported: true } type) return;
            var at = player.Walk.Position(AreaTime(player));
            for (int i = 0; i < count; i++)
            {
                var ground = new WorldItemObject(at.X, at.Y, ItemCatalog.Create(type));
                uint id = player.Instance.Ground.Add(ground, player);
                live.PassageStones.Add(id);
                drops.Add((id, ground, "Stone of Passage dropped on leaving"));
            }
        }
        await PresentRewards(player, drops);
    }

    /// <summary>Alva, as an NPC of this player and the session/tutorial flags her options and mission tracker need.</summary>
    static async Task SyncPlayer(Player player, Live live)
    {
        bool standing = live.Alva != 0 && live.Run.Current is IncursionRun.Stage.Shown or IncursionRun.Stage.Open or IncursionRun.Stage.Inside;
        bool seen = standing || live.Run.Used > 0 || live.Run.Current == IncursionRun.Stage.Over;
        bool inRun = live.Run.Current == IncursionRun.Stage.Inside;
        bool complete = live.Run.Current == IncursionRun.Stage.Over && !live.MissionFailed;
        bool failed = live.MissionFailed;
        if ((live.Alva != 0 || live.FinishedAlvas.Count != 0) && Npcs.Find(IncursionWire.AlvaType) is { } npc)
            lock (player.Npcs)
            {
                foreach (var (id, cell) in live.FinishedAlvas)
                    player.Npcs[id] = new SpawnedNpc(npc, cell.X, cell.Y);
                if (live.Alva != 0)
                    player.Npcs[live.Alva] = new SpawnedNpc(npc, live.AlvaCell.X, live.AlvaCell.Y);
            }
        if (seen && !ClientHasQuestFlag(player, TutorialFoundFlag))
            await SetEncounterFlag(player, TutorialFoundFlag);
        await SyncAlvaFlags(player, live);
        if (ClientHasQuestFlag(player, MissionReceivedFlag) != seen) await SetEncounterFlag(player, MissionReceivedFlag, seen);
        if (ClientHasQuestFlag(player, MissionProgressedFlag) != inRun) await SetEncounterFlag(player, MissionProgressedFlag, inRun);
        if (ClientHasQuestFlag(player, MissionCompleteFlag) != complete) await SetEncounterFlag(player, MissionCompleteFlag, complete);
        if (ClientHasQuestFlag(player, MissionFailedFlag) != failed) await SetEncounterFlag(player, MissionFailedFlag, failed);
        ushort alvaRow = AlvaWildNpcRow();
        if (alvaRow != 0)
        {
            if (complete)
                await MissionTrackers.SendMasterTracker(player, alvaRow, MissionCompleteFlag, "IncursionMissionComplete");
            else if (failed)
                await MissionTrackers.ClearTracker(player, alvaRow, InstanceTimers.TrackerKind.MasterNpc,
                    "0x015f clear failed Incursion tracker");
            else if (inRun)
                await MissionTrackers.SendMasterTracker(player, alvaRow, MissionProgressedFlag, "IncursionMissionProgressed");
            else if (seen)
            {
                int done = live.Run.Used;
                int total = live.Run.Total > 0 ? live.Run.Total : done + (live.Alva != 0 ? 1 : 0);
                bool showProgress = total > 1;
                await MissionTrackers.SendMasterTracker(player, alvaRow, MissionReceivedFlag,
                    showProgress ? "IncursionMissionReceivedN" : "IncursionMissionReceived",
                    done, total, showProgress);
            }
        }
    }

    // NPCTalk 1632 requires IncursionFinished. Row 1633 excludes both a spent
    // site and an already open portal. These flags describe the Alva being addressed.
    static Task SyncAlvaFlags(Player player, Live live)
    {
        var stage = live.Run.Current;
        bool standing = live.Alva != 0 && stage != IncursionRun.Stage.Over;
        bool finished = standing ? live.FinishedAlvas.ContainsKey(player.TalkingTo)
            : live.FinishedAlvas.Count != 0 || live.Alva != 0;
        return SyncTempleFlags(player, standing, finished,
            started: !finished && stage is IncursionRun.Stage.Open or IncursionRun.Stage.Inside);
    }

    public async Task<bool> OnAlvaTalk(Player player, uint id, SpawnedNpc npc)
    {
        if (npc.Npc.Id != IncursionWire.AlvaType || LiveOf(player) is not { } live) return false;
        await live.Gate.WaitAsync();
        try
        {
            if (!Current(player) || player.TalkingTo != id) return true;
            if (id == live.Alva || live.FinishedAlvas.ContainsKey(id)) await SyncAlvaFlags(player, live);
            return false;
        }
        finally { live.Gate.Release(); }
    }

    // ---- the tick ------------------------------------------------------------------------------------------------

    /// <summary>One tick, by the connection that steps the area's monsters: shows the portal and Alva as a character comes
    /// near, runs the timer and tells the players in the run.</summary>
    public async Task Advance(Player player, double seconds)
    {
        if (LiveOf(player) is not { } live || live.Run.Current == IncursionRun.Stage.Over || !IsMonsterRunner(player) || !Current(player)) return;
        if (!await live.Gate.WaitAsync(0)) return;
        var before = ((int)live.Clock, live.Run.Current, live.Effect);
        try
        {
            live.Clock += seconds;
            var run = live.Run;
            double now = AreaTime(player);
            if (live.Effect != 0 && live.Clock - live.EffectAt >= IncursionTables.EffectFrames * IncursionTables.FrameSeconds) await RemoveEffect(player, live);
            switch (run.Current)
            {
                case IncursionRun.Stage.Hidden when run.Spot is { } spot:
                    if (Clients(player).Any(c => Distance(c.Walk.Position(now), spot) <= IncursionTables.PortalDistance)) await RevealPortal(player, live, spot);
                    break;
                case IncursionRun.Stage.PortalShown:
                    if (Clients(player).Any(c => Distance(c.Walk.Position(now), live.AlvaCell) <= IncursionTables.AlvaDistance)) await RevealAlva(player, live);
                    break;
                case IncursionRun.Stage.Inside when !live.Building:
                    await Run(player, live, seconds);
                    break;
            }
        }
        finally
        {
            if (Volatile.Read(ref live.Dirty) != 0 || before != ((int)live.Clock, live.Run.Current, live.Effect)) Persist(player, live);
            live.Gate.Release();
        }
    }

    async Task Run(Player player, Live live, double seconds)
    {
        var run = live.Run;
        // The owner's temple plan is the run's: without the owner it is dropped, and the spot stays.
        if (live.Owner is null || !Clients(player).Contains(live.Owner))
        {
            await Abandon(player, live);
            return;
        }
        if (!live.Started)
        {
            if (live.Clock - live.EnteredAt < IncursionTables.StartDelayFrames * IncursionTables.FrameSeconds) return;
            live.Started = true;
            run.Begin();
        }
        else if (run.Tick(seconds))
        {
            await Finish(player, live);
            return;
        }
        if (live.Merchant != 0 && player.Area.Monsters.TryGetValue(live.Merchant, out var merchant) && !merchant.Dead)
        {
            bool dash = merchant.SwingGeneration == merchant.ActionGeneration && merchant.Attack?.Effect is int effect
                && (effect == Skills.EffectRow("EmptyActionDashWraith") || effect == Skills.EffectRow("EmptyActionDashWraith2"));
            await SetMonsterStateAsync(player, live.Merchant, merchant, "invisible", dash ? 1 : 0);
        }
        await SendProgress(player, live);
    }

    List<Player> InsideClients(Player player, Live live)
    {
        List<Player> inside;
        lock (live.Inside) inside = [.. live.Inside];
        var here = Clients(player).ToHashSet();
        return [.. inside.Where(here.Contains)];
    }

    // ---- the flow ------------------------------------------------------------------------------------------------

    /// <summary>The portal appears asleep on the ground at the spot, then is woken (0x1a9) [capture: it is created when a
    /// character is 217..325 from it, long before Alva].</summary>
    async Task RevealPortal(Player player, Live live, (int X, int Y) spot)
    {
        live.AlvaCell = spot;
        live.PortalCell = (spot.X + IncursionTables.Portal1Offset.X, spot.Y + IncursionTables.Portal1Offset.Y);
        live.Run.Step(IncursionRun.Stage.Hidden, IncursionRun.Stage.PortalShown);
        live.Portal = player.TakeObjectId();
        uint id = live.Portal;
        await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(IncursionWire.Portal1Type),
                IncursionWire.PortalBody(live.PortalCell, flag: 0)), $"IncursionPortal1 0x{id:x} at ({live.PortalCell.X}, {live.PortalCell.Y})",
            wake: true, awaitBirth: false);
    }

    /// <summary>Alva and her arrival effect appear beside the portal [capture: Alva is created when a character is 29..56
    /// from her]. She is registered as an NPC of everyone in the instance, so a click on her opens her dialogue through the
    /// Gateway's own NPC path.</summary>
    async Task RevealAlva(Player player, Live live)
    {
        live.Run.Step(IncursionRun.Stage.PortalShown, IncursionRun.Stage.Shown);
        live.Alva = player.TakeObjectId();
        uint alva = live.Alva;
        await SendWorldCreate(player, alva, () => InstanceEntities.CreateObject(alva, InstanceEntities.ObjectTypeHash(IncursionWire.AlvaType),
                IncursionWire.AlvaBody(live.AlvaCell, [1, 0, 0])), $"Alva 0x{alva:x} at ({live.AlvaCell.X}, {live.AlvaCell.Y})", awaitBirth: false);
        live.Effect = player.TakeObjectId();
        live.EffectAt = live.Clock;
        uint effect = live.Effect;
        await SendWorldCreate(player, effect, () => InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(IncursionWire.EffectType),
                IncursionWire.EffectBody(live.AlvaCell, IncursionWire.TeleportAo)), $"Alva's arrival effect 0x{effect:x}", awaitBirth: false);
        foreach (var client in Clients(player)) await SyncPlayer(client, live);
    }

    /// <summary>The arrival effect is removed a moment after it appears, as the official server does [capture: 46 frames], so
    /// that the area's object records do not replay it to a player who comes later.</summary>
    static async Task RemoveEffect(Player player, Live live)
    {
        uint id = live.Effect;
        live.Effect = 0;
        if (id != 0) await EndRecord(player, id, $"Alva's arrival effect 0x{id:x} ends");
    }

    /// <summary>"View Temple" (NPCTalkCategory <c>ViewIncursionTemple</c>): the character's own temple plan opens in its panel
    /// (0x223 state, then 0x7b kind 0x18) and Alva's options are listed again, as the capture's dialogue goes on after the
    /// panel opens. Only Alva of this instance.</summary>
    public async Task<bool> ViewTemple(Player player)
    {
        int level = LiveOf(player)?.Run.Level ?? ServerLevels.AreaLevel(player.Layout.Id);
        if (IncursionTemple.FromJson(await PlanFor(player, level)) is not { } temple) return false;
        await ShowTemple(player, temple);
        await Send(player, InstanceNpcs.Talk(player.TalkingTo), $"0x0084 npc 0x{player.TalkingTo:x}: options again (the temple panel is open)");
        return true;
    }

    // TreasureHunter and TreasureHunterHideout reset open_temple locally after the opening clip.
    // The field Alva is shared. Retain her other states so opening the Temple cannot reopen a past room.
    internal async Task PlayTempleOpening(Player player, uint id, NpcCatalog.Npc npc)
    {
        if (npc.StateMachine is not { } states || states.IndexOf("open_temple") < 0
            || npc.Components?.ToList().IndexOf("StateMachine") is not (int component and >= 0)) return;
        Task Play() => Component(player, id, InstanceEntities.StateMachineUpdate(id, (byte)component,
            states.Set("open_temple", 1)), "Alva open_temple 1");
        if (npc.Id != IncursionWire.AlvaType) { await Private(player, Play); return; }
        if (LiveOf(player) is not { } live) return;
        await live.Gate.WaitAsync();
        try
        {
            if (id != live.Alva && !live.FinishedAlvas.ContainsKey(id)) return;
            var stage = id == live.Alva ? live.Run.Current : IncursionRun.Stage.Over;
            states = states.Set("lookat", stage == IncursionRun.Stage.Over ? 2 : 1)
                .Set("open_room", stage == IncursionRun.Stage.Shown ? 0 : 1);
            await Play();
        }
        finally { live.Gate.Release(); }
    }

    /// <summary>Alva's "Enter Incursion" (NPCTalkCategory <c>OpenIncursionPortal</c>, script
    /// <c>DispatchRulesetEvent(open_incursion_portal)</c>): her state machine goes to (1, 1, 0), open_room, and the
    /// portal's InteractionAction to 1 and Transitionable to 2, so it can be clicked [capture: the three updates in one
    /// frame].</summary>
    public Task<bool> Talk(Player player) => Talk(player, AlvaOf(player));

    internal async Task<bool> Talk(Player player, uint alva)
    {
        if (alva == 0 || LiveOf(player) is not { } live) return false;
        await live.Gate.WaitAsync();
        try
        {
            if (!Current(player) || live.Alva != alva || !CanStart(player)
                || !live.Run.Step(IncursionRun.Stage.Shown, IncursionRun.Stage.Open)) return false;
            await Component(player, live.Alva, InstanceEntities.StateMachineUpdate(live.Alva, IncursionWire.AlvaStateMachine,
                new StateMachineData([1, 1, 0], 0)), "Alva open_room 1");
            await Component(player, live.Portal, InstanceEntities.ComponentUpdate(live.Portal, IncursionWire.PortalInteraction, [1]), "IncursionPortal1 interaction 1");
            await Component(player, live.Portal, InstanceEntities.TransitionableUpdate(live.Portal, IncursionWire.PortalTransitionable, 2), "IncursionPortal1 transitionable 2");
            foreach (var client in Clients(player)) await SyncAlvaFlags(client, live);
            return true;
        }
        finally { Persist(player, live); live.Gate.Release(); }
    }

    /// <summary>A click on an object of the incursions, as the other walked-up objects take it (MapStrongboxes.Use): the walk
    /// up, the action's start and end, nothing for a dead, closing or leaving player, and the work only if the player is
    /// still in reach once there.</summary>
    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (LiveOf(player) is not { } live) return false;
        if (use.TargetId == live.Portal && live.Portal != 0)
            return await Interact(player, live, use, requestedAt, live.PortalCell, 4, () =>
                use.TargetId == live.Portal ? Enter(player, live) : Task.CompletedTask);
        if (use.TargetId == live.ExitPortal && live.ExitPortal != 0)
            return await Interact(player, live, use, requestedAt, live.ExitPortalCell, 6, () => Exit(player, live, use.TargetId));
        if (live.Treasures.TryGetValue(use.TargetId, out var treasure))
            return await Interact(player, live, use, requestedAt, treasure.Cell, 4, () => OpenTreasure(player, live, use.TargetId));
        if (live.Doors.TryGetValue(use.TargetId, out var door))
            return await Interact(player, live, use, requestedAt, door.Cell, DoorSize, () => OpenPassage(player, live, use.TargetId));
        return false;
    }

    public async Task<bool> UsePassageStone(Player player, uint id, WorldItemObject ground,
        InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (ItemsFor(player).ByHash(ground.Item.TypeHash)?.Id != PassageStone) return false;
        if (LiveOf(player) is not { } live) return true;
        return await Interact(player, live, use, requestedAt, (ground.GridX, ground.GridY), 3, async () =>
        {
            if (!InRunningRoom(player, live)) return;
            lock (live.PassageStones)
            {
                if (!live.PassageStones.Contains(id) || player.Instance.Ground.Take(id, ground) is null) return;
                live.PassageStones.Remove(id);
                string name = CharacterName(player);
                live.HeldStones[name] = live.HeldStones.GetValueOrDefault(name) + 1;
            }
            await SendWorldRemoval(player, id, "Stone of Passage picked up");
            await PlayerOf(player).Tell("Picked up a Stone of Passage.");
        });
    }

    static bool InRunningRoom(Player player, Live live)
    {
        if (live.Run.Current != IncursionRun.Stage.Inside || live.Run.Left is not > 0) return false;
        lock (live.Inside) return live.Inside.Contains(player);
    }

    async Task OpenPassage(Player player, Live live, uint id)
    {
        if (!InRunningRoom(player, live) || live.Temple is not { } temple || live.Pick is not { } pick
            || !live.Doors.TryGetValue(id, out var door)) return;
        string name = CharacterName(player);
        bool used = false;
        lock (live.PassageStones)
        {
            int held = live.HeldStones.GetValueOrDefault(name);
            if (held > 0 && temple.OpenDoor(pick.Slot, door.Direction))
            {
                if (held == 1) live.HeldStones.Remove(name);
                else live.HeldStones[name] = held - 1;
                live.Doors.TryRemove(id, out _);
                live.RoomObjects.Remove(id);
                used = true;
            }
        }
        if (!used)
        {
            await PlayerOf(player).Tell("This passage requires a Stone of Passage.");
            return;
        }
        await SendWorldRemoval(player, id, "Altar of Passage opened");
        foreach (var member in InsideClients(player, live))
            await Send(member, IncursionWire.TempleState(temple, pick), "0x0223 Incursion passage opened");
    }

    static async Task<bool> Interact(Player player, Live live, InstanceTransfer.UseSkillOnObject use, double requestedAt,
        (int X, int Y) at, int reach, Func<Task> act)
    {
        // The portal extends AreaTransition: taking the click here keeps it from being read as a way out of the area.
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)) return true;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await live.Gate.WaitAsync();
        try
        {
            if (PlayerActionCurrent(player, action) && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), at, reach))
                await act();
        }
        finally
        {
            Persist(player, live);
            live.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    // Interact holds the room gate. Recheck after walking since the timer may have expired in transit.
    async Task Exit(Player player, Live live, uint portal)
    {
        if (portal != live.ExitPortal || !live.Started || !InRunningRoom(player, live) || live.Owner is null || !Current(live.Owner)) return;
        if (InsideClients(player, live).Count <= 1)
        {
            await Finish(player, live);
            return;
        }

        await DropHeldPassageStones(player, live);
        await LeaveRoom(player, live);
        await ReturnToAlva(player, live, [player]);
    }

    /// <summary>The open portal is clicked: the run starts for that player, or, when one is going, they join it. The timer
    /// starts 28 frames after the last create (<see cref="Run"/>): the room's creates take this server longer than the
    /// official one's frame.</summary>
    async Task Enter(Player player, Live live)
    {
        var run = live.Run;
        if (run.Current == IncursionRun.Stage.Inside)
        {
            if (live.Building || !live.Started || run.Left is not > 0 || live.Owner is null || !Current(live.Owner)) return;
            // Someone already inside who clicks the portal by Alva is not teleported again.
            lock (live.Inside) if (!live.Inside.Add(player)) return;
            await Place(player, live.Landing);
            run.ResendAll();
            // The panel the run's start opened for the others.
            if (live.Temple is { } running) await ShowTemple(player, running, live.Pick);
            return;
        }
        if (run.Current != IncursionRun.Stage.Open || !CanStart(player)) return;
        live.Owner = player;
        live.Started = false;
        live.Building = true;
        try { await Build(player, live); }
        catch
        {
            // A build that stops before the run starts leaves nothing of itself behind: the portal stays open for the next click.
            if (run.Current == IncursionRun.Stage.Open) await Rollback(player, live);
            throw;
        }
        finally
        {
            live.Building = false;
            live.EnteredAt = live.Clock;
        }
    }

    /// <summary>Takes back what a build created before its run started: its monsters, treasures and doors.</summary>
    static async Task Rollback(Player player, Live live)
    {
        try
        {
            uint[] monsters;
            lock (live.Spawned) { monsters = [.. live.Spawned]; live.Spawned.Clear(); }
            await RemoveRoom(player, live, monsters);
            await SendRemainingMonsters(player);
        }
        catch (Exception e) { Console.WriteLine($"[incursion] the build's rollback failed: {e.Message}"); }
        live.Owner = null;
        live.Pick = null;
        lock (live.Inside) live.Inside.Clear();
    }

    /// <summary>Save the league's first plan once (migrating any legacy CharacterData plan). A malformed save must never be overwritten by viewing it.</summary>
    static async Task<string?> PlanFor(Player player, int level)
    {
        var world = WorldOf(player);
        var saves = world.AccountData;
        if (saves.Get(TempleKey) is { } saved) return saved;
        if (ReadBestLegacyTemplePlan(CharacterName(player), player.Character.League) is { } legacy)
        {
            if (saves.Change(TempleKey, old => old is null ? legacy : null)) return legacy;
            if (saves.Get(TempleKey) is { } racedLegacy) return racedLegacy;
        }
        var plan = IncursionTemple.Create(CharacterName(player), level)?.ToJson();
        if (plan is not null && saves.Change(TempleKey, old => old is null ? plan : null)) return plan;
        if (saves.Get(TempleKey) is { } raced) return raced;
        await PlayerOf(player).Tell("Incursion: the temple plan could not be saved for this league.");
        return null;
    }

    async Task Build(Player player, Live live)
    {
        var layout = player.Layout;
        var run = live.Run;
        live.Pick = null;
        live.RoomObjects.Clear();
        live.Treasures.Clear();
        int level = run.Level;
        var rng = new Random(run.Seed ^ 0x496e6375 ^ (run.Used + 1) * 7919);

        // When IncursionPastPlugin generated the past room sub-area beside the map, place the run inside that sub-area
        // rather than on the original map around Alva.
        var pastRecords = PastRecordsOf(layout);
        var declared = DeclaredPastStates(player);
        int spotIndex = run.Used;
        DoodadRecord? subRecord = spotIndex >= 0 && spotIndex < pastRecords.Count ? pastRecords[spotIndex] : null;
        (ushort RoomHash, int ClientSlot)? decl = spotIndex >= 0 && spotIndex < declared.Count ? declared[spotIndex] : null;
        var declaredRoom = decl is { } d ? IncursionTables.RoomByHash16(d.RoomHash) : null;

        (int X, int Y) centre;
        if (subRecord is not null)
        {
            var placed = FindPastRoom(subRecord, declaredRoom?.PastArm);
            centre = placed is not null ? RoomCentreOf(placed)
                : ((subRecord.X * 2 + subRecord.W) * IncursionRoom.TileCells / 2, (subRecord.Y * 2 + subRecord.H) * IncursionRoom.TileCells / 2);
        }
        else
        {
            var near = layout.Near(live.AlvaCell);
            centre = OnFloor(layout, near) ? near : live.AlvaCell;
        }
        live.RoomCentre = centre;

        // The room: match the generated past sub-area's slot & room when present, else draw from the owner's temple plan.
        live.InitialPlan = await PlanFor(player, level);
        var temple = live.Temple = IncursionTemple.FromJson(live.InitialPlan);
        live.Merchant = 0;
        IncursionTemple.PickedRoom? pick = null;
        if (temple is not null && !temple.IsOpen)
        {
            if (decl is { } d2 && declaredRoom is not null
                && temple.SlotNodeForClientSlot(d2.ClientSlot) is int slotNode
                && temple.Rooms.TryGetValue(slotNode, out int roomRow) && roomRow == declaredRoom.Row)
                pick = temple.PickForSlot(slotNode, level, rng);
            if (decl is null) pick = temple.Pick(level, rng);
        }
        live.Pick = pick;

        // A previously generated area can point into an older plan. Never spend a spot on
        // unbound architects or overwrite the current plan with a pick from another save.
        if (pick is null)
        {
            live.Owner = null;
            await PlayerOf(player).Tell("This incursion no longer matches your temple plan.");
            return;
        }
        var room = declaredRoom ?? IncursionTables.AllRooms[pick.Room];
        // The panel, icons and outcome must refer to the same pair. Never substitute random
        // architects if the plan no longer resolves against the available monster catalogue.
        var architects = IncursionTables.Architects(level);
        var first = architects.FirstOrDefault(a => a.Row == (pick.Resident ?? pick.First));
        var second = architects.FirstOrDefault(a => a.Row == (pick.Resident.HasValue ? pick.First : pick.Second));
        if (first is null || second is null || first.Row == second.Row
            || Monsters.Find(first.Path) is not { Supported: true } firstVariety
            || Monsters.Find(second.Path) is not { Supported: true } secondVariety)
        {
            live.Owner = null;
            live.Pick = null;
            await PlayerOf(player).Tell("This incursion's architects are unavailable.");
            return;
        }
        live.RoomId = room.Id;
        live.Room = IncursionRoom.Read(room.PastArm);
        // The ground the character lands on: a point of the room that is not on floor connected to it is not placed.
        if (subRecord is not null)
        {
            var desired = live.Room?.Telepad is { } tp ? IncursionRoom.At(centre, tp) : centre;
            live.Landing = FitFloor(layout, centre, live.Room?.Telepad)
                ?? NearInRecord(layout, subRecord, desired)
                ?? (OnFloor(layout, centre) ? centre : live.AlvaCell);
        }
        else
            live.Landing = FitFloor(layout, centre, live.Room?.Telepad) ?? (OnFloor(layout, centre) ? centre : live.AlvaCell);
        // These rooms share a layout. Only reuse an undirected flood if this landing belongs
        // to the previous component. A disconnected sub-area must seed its own search.
        var reach = live.Reach;
        if (!ReferenceEquals(live.ReachLayout, layout) || reach is null
            || (uint)live.Landing.X >= layout.GridW || (uint)live.Landing.Y >= layout.GridH
            || !reach[live.Landing.Y * layout.GridW + live.Landing.X])
        {
            live.ReachLayout = layout;
            live.Reach = reach = layout.Walkable is { } walkable
                ? AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, live.Landing) : null;
        }
        bool Reaches((int X, int Y) c) => OnFloor(layout, c) && (reach is null || reach[c.Y * layout.GridW + c.X]);
        (int X, int Y)? Fit((int X, int Y)? offset) =>
            offset is { } o && Reaches(IncursionRoom.At(centre, o)) ? IncursionRoom.At(centre, o) : null;

        var chosen = new List<(MonsterCatalog.Variety Variety, MonsterRarity Rarity, (int X, int Y) Cell, bool Architect, int Row)>();
        chosen.Add((firstVariety, MonsterRarity.Unique, Fit(live.Room?.Spawn1) ?? live.Landing, true, first.Row));
        chosen.Add((secondVariety, MonsterRarity.Unique, Fit(live.Room?.Spawn2) ?? live.Landing, true, second.Row));
        var mods = MapModsOf(player);
        int quantity = mods?.Get(Stat.MapIncursionItemQuantityPlusPct) ?? 0;
        MonsterModSet? rewards = quantity == 0 ? null : new([], [], new MonsterModEffects(
            new Dictionary<uint, int> { [Stat.BaseItemFoundQuantityPlusPct] = quantity }));
        int architectPossessionChance = mods?.Get(Stat.MapIncursionArchitectsArePossessedChancePct) ?? 0;
        bool champions = new Random(run.Seed ^ 0x4348414d ^ run.Used * 7919).Next(100)
            < Math.Clamp(mods?.Get(Stat.MapIncursionAllMonsterPacksMagicAndAllowRareChancePct) ?? 0, 0, 100);
        int total = (int)Math.Clamp((long)rng.Next(IncursionTables.MonstersLo, IncursionTables.MonstersHi + 1)
            * Math.Max(0L, 100L + (mods?.Get(Stat.MapIncursionPackSizePlusPct) ?? 0)) / 100, 0, 5000);
        int cultists = (int)Math.Round(total * IncursionTables.CultistShare);
        var packSpots = live.Room is { PackSpots.Count: > 0 } r ? r.PackSpots.Select(p => IncursionRoom.At(centre, p)).ToList() : [centre];
        packSpots = packSpots.Where(Reaches).ToList();
        if (packSpots.Count == 0) packSpots.Add(live.Landing);
        if (mods?.Get(Stat.MapIncursionsSpawnSpecialMonster) > 0 && Monsters.Find(FleshMerchant) is { Supported: true } merchant)
            chosen.Add((merchant, MonsterRarity.Unique, packSpots[rng.Next(packSpots.Count)], false, 0));
        int next = 0;
        var families = IncursionTables.Families(new Random(run.Seed ^ 0x46414d));
        foreach (var (family, count) in (ReadOnlySpan<(string, int)>)[(families.Cultist, cultists), (families.Other, total - cultists)])
        {
            var entries = IncursionTables.PackEntries(family);
            if (entries.Count == 0) continue;
            for (int k = 0; k < count; k++)
            {
                if (IncursionTables.Draw(entries, rng) is not { } entry) continue;
                var from = packSpots[next++ % packSpots.Count];
                double angle = rng.NextDouble() * Math.Tau, radius = rng.NextDouble() * IncursionTables.PackSpread;
                var cell = layout.Near(((int)Math.Round(from.X + radius * Math.Cos(angle)), (int)Math.Round(from.Y + radius * Math.Sin(angle))));
                if (!Reaches(cell)) cell = from;
                double roll = rng.NextDouble();
                var rarity = roll < IncursionTables.RareChance ? MonsterRarity.Rare
                    : roll < IncursionTables.RareChance + IncursionTables.MagicChance ? MonsterRarity.Magic : MonsterRarity.Normal;
                if (champions && rarity == MonsterRarity.Normal) rarity = MonsterRarity.Magic;
                if (Monsters.Find(entry.Path) is { Supported: true } variety) chosen.Add((variety, rarity, cell, false, 0));
            }
        }

        // The captured order, in the frame of the teleport: the character to the telepad, the cursed treasures, the
        // doors, the architects, the monsters. Treasures and doors are created awake (flag 2), so no 0x1a9 follows; nothing
        // follows them in this frame, so their creates do not wait for a birth.
        bool HasApproach((int X, int Y) target, int size)
        {
            int range = 2 * size + 3;
            for (int y = target.Y - range; y <= target.Y + range; y++)
                for (int x = target.X - range; x <= target.X + range; x++)
                    if (PlayerWalk.InWalkUpRange((x, y), target, size) && Reaches((x, y))) return true;
            return false;
        }
        await Place(player, live.Landing);
        // Place IncursionPortal2 on the room file's own doodad marker (not on the telepad) so its static walk_tri
        // hull never stamps under the arriving player's feet; fall back to landing only if absent or unreachable.
        live.ExitPortalCell = Fit(live.Room?.ExitPortal) is { } fittedExit ? fittedExit
            : live.Room?.ExitPortal is { } exitOffset && IncursionRoom.At(centre, exitOffset) is var exitSpot
                && exitSpot.X >= 0 && exitSpot.Y >= 0 && exitSpot.X < layout.GridW && exitSpot.Y < layout.GridH
                && HasApproach(exitSpot, 6) ? exitSpot
            : live.Landing;
        live.ExitPortalRotation = live.Room?.ExitPortalRotation ?? 0f;
        uint exit = live.ExitPortal = player.TakeObjectId();
        live.RoomObjects.Add(exit);
        await SendWorldCreate(player, exit, () => InstanceEntities.CreateObject(exit, InstanceEntities.ObjectTypeHash(IncursionWire.Portal2Type),
            IncursionWire.PortalBody(live.ExitPortalCell, state: 2, rotation: live.ExitPortalRotation)),
            $"IncursionPortal2 0x{exit:x} at {live.ExitPortalCell}", awaitBirth: false);
        // Treasure Hunt (PassiveSkills 3517) enables the room markers. The markers alone never grant chests.
        var treasureSpots = mods?.Get(Stat.MapAlvaCursedTreasure) > 0 ? live.Room?.Chests : null;
        foreach (var offset in treasureSpots ?? [])
        {
            if (Fit(offset) is not { } cell) continue;
            uint id = player.TakeObjectId();
            await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(IncursionWire.TreasureType),
                IncursionWire.TreasureBody(cell, 0f)), $"AlvaCursedTreasure 0x{id:x} at ({cell.X}, {cell.Y})", awaitBirth: false);
            live.RoomObjects.Add(id);
            live.Treasures[id] = new Treasure { Cell = cell };
        }
        // The native anchor lies six cells behind the last walkable tile of a door_closed_past arm.
        // Use the same walk-up test as the interaction. A doorway omitted by the slot has no such approach.
        // The slot's closed doors, at the room centre plus the measured offsets [capture 107/107].
        if (pick is not null && temple is not null)
            foreach (string direction in temple.DoorsFor(pick.Slot))
            {
                var (offset, rotation) = IncursionTables.DoorSpots[direction];
                var cell = (X: centre.X + offset.X, Y: centre.Y + offset.Y);
                if (!HasApproach(cell, DoorSize)) continue;
                uint id = player.TakeObjectId();
                await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(IncursionWire.DoorType),
                    IncursionWire.DoorBody(cell, rotation)), $"ClosedDoorPast 0x{id:x} at ({cell.X}, {cell.Y})", awaitBirth: false);
                live.RoomObjects.Add(id);
                live.Doors[id] = new PassageDoor(direction, cell);
            }
        // Keep the overlay held and the clock stopped until all ordered batches are admitted.
        var made = new uint[chosen.Count];
        lock (live.Spawned) live.Spawned.Clear();
        using (HoldMonstersRemaining(player))
        {
            async Task<uint> Spawn((MonsterCatalog.Variety Variety, MonsterRarity Rarity, (int X, int Y) Cell, bool Architect, int Row) m)
            {
                MonsterModSet? grip = null;
                if (m.Architect && architectPossessionChance > 0)
                {
                    var possession = new Random(run.Seed ^ 0x506f7373 ^ (run.Used + 1) * 7919 ^ m.Row);
                    grip = MapTorment.RollArchitectPossession(player, (byte)level, architectPossessionChance, possession);
                }
                uint id = grip is not null
                    ? await SpawnPossessedArchitect(player, m.Variety, (byte)level, m.Cell.X, m.Cell.Y, grip, rewards,
                        pick is null ? null : IncursionTables.ArchitectIcon(pick, m.Row))
                    : await SpawnMonster(player, m.Variety, (byte)level, m.Rarity, m.Cell.X, m.Cell.Y,
                    log: false, alone: false, bulk: true, extraMods: rewards,
                    extraStats: m.Architect && pick is not null && IncursionTables.ArchitectIcon(pick, m.Row) is int icon
                        ? [(Stat.MonsterMinimapIcon, icon)] : null);
                if (id != 0) lock (live.Spawned) live.Spawned.Add(id);
                return id;
            }
            if (player.Connection.LockstepClient)
            {
                const int batchSize = 16;
                for (int start = 0; start < chosen.Count && Current(player); start += batchSize)
                {
                    int count = Math.Min(batchSize, chosen.Count - start);
                    var batch = new Task<uint>[count];
                    for (int i = 0; i < count; i++) batch[i] = Spawn(chosen[start + i]);
                    (await Task.WhenAll(batch)).CopyTo(made, start);
                }
            }
            else
                for (int i = 0; i < chosen.Count; i++) made[i] = await Spawn(chosen[i]);
        }
        await SendRemainingMonsters(player);
        // A monster that could not be created means the connection is going: the room is taken back, the portal stays open.
        if (made.Any(id => id == 0))
        {
            await Rollback(player, live);
            return;
        }
        var ids = new List<uint>();
        var architectRows = new Dictionary<uint, int>();
        for (int i = 0; i < chosen.Count; i++)
        {
            ids.Add(made[i]);
            if (chosen[i].Architect) architectRows[made[i]] = chosen[i].Row;
            else if (chosen[i].Variety.Id == FleshMerchant) live.Merchant = made[i];
        }
        lock (live.Inside) { live.Inside.Clear(); live.Inside.Add(player); }
        if (!run.Start(ids, architectRows, IncursionTables.StartSeconds(level)))
        {
            await Rollback(player, live);
            return;
        }
        live.MissionFailed = false;
        lock (live.Spawned) live.Spawned.Clear();
        Console.WriteLine($"[incursion] {CharacterName(player)} in {layout.Id}: {live.RoomId} {live.Room?.ToString() ?? "(no room file)"}, "
            + $"{run.Total} monster(s), {architectRows.Count} architect(s), {live.Treasures.Count} cursed treasure(s), level {level}");
        foreach (var client in Clients(player)) await SyncPlayer(client, live);
        // The temple panel opens at the run's start: the state, then the panel [capture 4/4].
        if (temple is not null) await ShowTemple(player, temple, pick);
    }

    static (int X, int Y)? FitFloor(AreaLayout layout, (int X, int Y) centre, (int X, int Y)? offset) =>
        offset is { } o && OnFloor(layout, IncursionRoom.At(centre, o)) ? IncursionRoom.At(centre, o) : null;

    public void Drops(DropRoll roll)
    {
        TempleRewards.Drops(roll);
        if (LiveOf(roll.Player) is not { } live || !live.Run.InterceptDrop(roll.Monster.ObjectId, out bool expired)) return;
        if (expired)
        {
            roll.Cancel = true;
            roll.AddPlacing(static drops => drops.Clear());
            return;
        }
        // Only a committed placement can claim the drops, after all stacking and map modifiers.
        roll.AddPlacing(drops =>
        {
            lock (live.Rewards)
            {
                if (live.Run.TakeDrop(roll.Monster.ObjectId))
                    foreach (var drop in drops) live.Rewards.Add(new(CharacterName(roll.Player), drop.Item));
                drops.Clear();
            }
        });
        if (roll.Monster.Rarity == MonsterRarity.Unique
            && live.Run.KilledArchitects.Any(row => IncursionTables.ArchitectByRow(row)?.Path == roll.Monster.VarietyId))
            IncursionRares.Architect(roll, live.Run.Level);
        if (roll.Monster.VarietyId == FleshMerchant
            && DropsFor(roll.Player).CurrencyDrop(live.Run.Level, AreaRng(roll.Player)) is { } currency)
            roll.Made.Add(currency.Item);
    }

    // ---- the kills -----------------------------------------------------------------------------------------------

    static void ApplyRoom(Player player, IncursionRun run, IncursionTemple temple, IncursionTemple.PickedRoom pick,
        IReadOnlyList<int> killed, int spot)
    {
        var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
        int Modifier(uint key) => stats.TryGetValue(key, out int value) ? value : MapModsOf(player)?.Get(key) ?? 0;
        bool inheritTier = Modifier(Stat.MapIncursionAddRoomTierToOtherArchitectsRoomWhenKillingArchitect) > 0;
        int chance = Math.Clamp(Modifier(Stat.MapIncursionChanceForAdditionalUpgradeWhenKillingNonResidentArchitectPct), 0, 100);
        bool upgrade = chance > 0 && new Random(run.Seed ^ 0x524f4f4d ^ spot * 7919).Next(100) < chance;
        temple.Apply(pick, killed, run.Level, inheritTier, upgrade);
    }

    /// <summary>A kill (<see cref="GameEvents.Kill"/>, the character's or a minion's): a monster of the run adds its
    /// bracket's seconds and moves the progress bar; an architect's kill adds the unique rarity's (0 in every bracket) and is
    /// counted for the temple, not in the bar's denominator. The messages follow at the next tick.</summary>
    public void Killed(KillContext kill)
    {
        if (LiveOf(kill.Player) is not { } live) return;
        double seconds = IncursionTables.KillSeconds(live.Run.Level, kill.Monster.Rarity);
        if (MapModsOf(kill.Player)?.Get(Stat.MapIncursionKillTimeDoubled) > 0) seconds *= 2;
        if (!live.Run.Kill(kill.Monster.ObjectId, seconds, out var fleeing)) return;
        if (fleeing.Count > 0)
        {
            var area = kill.Player.Area;
            var instance = kill.Player.Instance;
            foreach (uint id in fleeing)
            {
                if (!DetachRoomMonster(kill.Player, id)) continue;
                kill.Later(async () =>
                {
                    if (!kill.Player.Closed && !kill.Player.LeavingArea && ReferenceEquals(kill.Player.Area, area))
                    {
                        await SendWorldRemoval(kill.Player, id, still: () => ReferenceEquals(kill.Player.Area, area));
                        return;
                    }
                    foreach (var peer in instance.PlayersExcept(kill.Player.Id))
                    {
                        if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) continue;
                        await SendWorldRemoval(peer, id, still: () => ReferenceEquals(peer.Area, area));
                        return;
                    }
                    area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, kill.Player);
                });
            }
        }
        Interlocked.Increment(ref live.Dirty);
        if (kill.Monster.Rarity == MonsterRarity.Rare) DropPassageStone(kill, live);
    }

    // Generate Timelines once from the committed plan. A disconnected owner's retry has earned no copy yet.
    static void AddChronicle(Player owner, Live live, IncursionTemple temple)
    {
        var run = live.Run;
        if (run.Used != run.Spots.Count - 1 || run.KilledArchitects.Count == 0
            || MapModsOf(owner)?.Get(Stat.MapFinalIncursionArchitectCopiesTemple) is not > 0
            || ItemsFor(owner).Find(TempleRun.Chronicle) is not { Supported: true } type
            || !owner.Instance.ContentState.TryAdd("Incursion.Timelines.reward", "1")) return;
        var rng = new Random(run.Seed ^ 0x54494d45);
        var item = ItemCatalog.Create(type, random: rng) with
        {
            ItemLevel = run.Level, Identified = true,
            IncursionTemple = temple.ItemData(run.Level, rng, randomizeTiers: true),
        };
        live.Rewards.Add(new(CharacterName(owner), item));
    }

    static void DropPassageStone(KillContext kill, Live live)
    {
        if (live.Doors.IsEmpty || !InRunningRoom(kill.Player, live)
            || ItemsFor(kill.Player).Find(PassageStone) is not { Supported: true } type) return;

        var instance = kill.Player.Instance;
        var ground = new WorldItemObject(kill.At.X, kill.At.Y, ItemCatalog.Create(type));
        uint id;
        lock (live.PassageStones)
        {
            if (live.Run.Current != IncursionRun.Stage.Inside || live.Run.Left is not > 0
                || live.PassageStones.Count + live.HeldStones.Values.Sum() >= live.Doors.Count) return;
            id = instance.Ground.Add(ground, kill.Player);
            live.PassageStones.Add(id);
            Interlocked.Increment(ref live.Dirty);
        }
        kill.Later(() => PresentRewards(kill.Player, [(id, ground, "Incursion Stone of Passage")]));
    }

    /// <summary>A click on a cursed treasure: 8 seconds off the clock and the chest's three component updates [capture].</summary>
    async Task OpenTreasure(Player player, Live live, uint target)
    {
        // Not while the start delay runs, and not once the clock is at 0 (IncursionRun.Cost); under the gate, so a build or the
        // end cannot change the room between the check and the cost.
        if (!InRunningRoom(player, live) || !live.Treasures.TryGetValue(target, out var treasure) || treasure.Opened
            || !live.Run.Cost(IncursionTables.TreasureCostSeconds)) return;
        treasure.Opened = true;
        await Component(player, target, InstanceEntities.TransitionableUpdate(target, IncursionWire.TreasureTransitionable, 2), "cursed treasure transitionable 2");
        await Component(player, target, InstanceEntities.ComponentUpdate(target, IncursionWire.TreasureInteraction, [0]), "cursed treasure interaction 0");
        await Component(player, target, InstanceEntities.ComponentUpdate(target, IncursionWire.TreasureMagicProperties, [0x08, 0x00, 0x00, 0x00]),
            "cursed treasure magic properties");
        var drops = ItemDrops.Stacked(TempleLoot.Roll(player, IncursionWire.TreasureType, "Cursed", live.Run.Level, treasure.Cell));
        lock (live.Rewards)
            foreach (var drop in drops) live.Rewards.Add(new(CharacterName(player), drop.Item));
    }

    // ---- the end -------------------------------------------------------------------------------------------------

    /// <summary>Time expired or the last player took the exit: the timer and the progress go to 0, everyone inside is put at Alva + (−3, −9)
    /// [capture 1/1], the run's entities are removed, the outcome goes to the owner's temple plan, Alva's state machine goes
    /// to (2, 1, 0) and the portal's Transitionable to 3. The finished Alva stays, as in the captures.</summary>
    async Task Finish(Player player, Live live)
    {
        var run = live.Run;
        if (live.Temple is not { } temple || live.Pick is not { } pick || live.Owner is not { } owner
            || live.InitialPlan is null || !Clients(player).Contains(owner))
        {
            await Abandon(player, live);
            return;
        }

        // Commit the exact plan we entered with before teardown can yield to a disconnect.
        var killed = run.KilledArchitects;
        ApplyRoom(owner, run, temple, pick, killed, run.Used);
        string updated = temple.ToJson();
        // Snapshot best legacy CharacterData plan BEFORE entering AccountData.Change (avoids nested SQLite read under stash lock).
        string? ownerLegacy = ReadBestLegacyTemplePlan(CharacterName(owner), owner.Character.League);
        var saves = WorldOf(owner).AccountData;
        if (!saves.Change(TempleKey, old => (old ?? ownerLegacy) == live.InitialPlan ? updated : null))
        {
            live.Temple = IncursionTemple.FromJson(saves.Get(TempleKey) ?? ownerLegacy) ?? temple;
            await Abandon(player, live);
            await PlayerOf(owner).Tell("Incursion: your temple changed during the encounter. Your current plan was kept.");
            return;
        }
        bool spotSuccess = killed.Count > 0 || run.Killed > 0;
        if (spotSuccess) live.AnySuccess = true;
        uint portalId = live.Portal;
        var portalViewer = portalId != 0 ? Clients(player).Prepend(player).FirstOrDefault(c => Current(c) && c.HasClient && c.Frames.Running) : null;
        var portalArea = portalViewer?.Area;
        var inside = await Return(player, live);
        IReadOnlyList<uint> leftovers;
        Reward[] rewards;
        lock (live.Rewards)
        {
            AddChronicle(owner, live, temple);
            leftovers = run.Finish();
            rewards = [.. live.Rewards];
            live.Rewards.Clear();
        }
        byte[] close = portalId != 0 ? InstanceEntities.TransitionableUpdate(portalId, IncursionWire.PortalTransitionable, 3) : [];
        if (portalId != 0 && portalArea is not null)
        {
            // Disable interaction immediately at t = 0 so neither live clients nor late joiners during the 1.30 s
            // teardown window can click the closing portal; AreaObjectRecords retains InteractionAction 0 immediately.
            await EndRecord(player, portalId, "IncursionPortal1 interaction 0",
                InstanceEntities.ComponentUpdate(portalId, IncursionWire.PortalInteraction, [0]));
            byte[] remove = InstanceProtocol.RemoveObject(portalId, InstanceProtocol.WorldOrderEnd, 0);
            // CommitAfter runs after fade-in finishes (or immediately on rules reload) so live clients see the full
            // fadein_present clip before removal. Late joiners between +0.30 s and +1.30 s still receive
            // Transitionable 3 without its opening animation, but InteractionAction is already 0 until removal.
            CommitAfter(portalArea, ReturnPostFadeDelaySeconds, here =>
            {
                if (here.Objects.Has(portalId))
                    here.Delta.Add(portalId, close, "IncursionPortal1 transitionable 3");
            });
            CommitAfter(portalArea, ReturnPostFadeDelaySeconds + PortalFadeInSeconds, here =>
            {
                if (here.Objects.Has(portalId))
                    here.Delta.RemoveSharedObject(portalId, remove, "spent incursion portal");
            });
        }
        await PayRewards(player, live.AlvaCell, rewards,
            delaySeconds: ReturnPostFadeDelaySeconds,
            staggerSeconds: ChestAnimations.ChestFountainIntervalSeconds);
        await RemoveRoom(player, live, leftovers);
        await UpdateTemple(inside, temple);
        if (live.Effect != 0) await RemoveEffect(player, live);
        await EndRecord(player, live.Alva, "Alva lookat 2",
            InstanceEntities.StateMachineUpdate(live.Alva, IncursionWire.AlvaStateMachine, new StateMachineData([2, 1, 0], 0)));
        if (portalId != 0 && portalArea is null)
        {
            await EndRecord(player, portalId, "IncursionPortal1 transitionable 3", close);
            // A late join replays the transition without its opening animation, which leaves a clickable Time Portal.
            await EndRecord(player, portalId, "spent incursion portal");
        }
        uint finishedAlva = live.Alva;
        if (finishedAlva != 0)
        {
            live.FinishedAlvas[finishedAlva] = live.AlvaCell;
            live.Alva = 0;
        }
        live.Portal = live.Effect = 0;
        live.Owner = null;
        if (run.Current == IncursionRun.Stage.Over) live.MissionFailed = !live.AnySuccess;
        foreach (var client in Clients(player))
        {
            bool closeAlva = false;
            lock (client.Npcs)
            {
                if (finishedAlva != 0 && client.TalkingTo == finishedAlva)
                {
                    client.TalkingTo = 0;
                    client.InNpcTalk = false;
                    closeAlva = true;
                }
            }
            if (!Current(client) || closeAlva && !await Delivered(client,
                Send(client, InstanceNpcs.Talk(0), $"0x0084 close finished Alva 0x{finishedAlva:x} dialogue"))) continue;
            if (spotSuccess)
            {
                if (!ClientHasQuestFlag(client, FirstCompleteFlag))
                    await SetEncounterFlag(client, FirstCompleteFlag);
                if (!client.Character.HasLeagueQuestFlag(IncursionModule.LqfFirstIncursionComplete))
                    await SetLeagueQuestFlags(client, [IncursionModule.LqfFirstIncursionComplete]);
            }
            await SyncPlayer(client, live);
        }
        lock (live.Inside) live.Inside.Clear();
    }

    // Commit all items to the instance before publishing any. Allocation runs exactly once, for the
    // original killer when present. A party member leaving during the burst must not take the rest with them.
    static async Task PayRewards(Player player, (int X, int Y) at, Reward[] rewards,
        double delaySeconds = 0, double staggerSeconds = 0)
    {
        if (rewards.Length == 0 || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var instance = player.Instance;
        var party = Clients(player).ToArray();
        if (!Current(player) && party.Length > 0) player = party[0];
        var rng = AreaRng(player);
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>(rewards.Length);
        foreach (var reward in rewards)
        {
            var by = Array.Find(party, p => CharacterName(p) == reward.By) ?? player;
            if (!GameEvents.AllowsLoot(by)) continue;
            var cell = ScatterDropPosition(player, at, rng);
            var ground = new WorldItemObject(cell.X, cell.Y, reward.Item);
            var id = instance.Ground.Add(ground, by);
            placed.Add((id, ground, $"Incursion reward 0x{id:x} at ({cell.X}, {cell.Y})"));
        }
        await PresentRewards(player, placed, delaySeconds, staggerSeconds);
    }

    // A stone or keg can outlive its sender's visit. Stay in the same instance and let
    // PresentDrops skip earlier replay and hand off the whole batch on a failed write.
    internal static Task PresentRewards(Player player, List<(uint Id, WorldItemObject Item, string Log)> placed, double delaySeconds = 0) =>
        PresentRewards(player, placed, delaySeconds, 0);

    internal static Task PresentRewards(Player player, List<(uint Id, WorldItemObject Item, string Log)> placed,
        double delaySeconds, double staggerSeconds)
    {
        var sender = Clients(player).Prepend(player).FirstOrDefault(c => Current(c) && c.HasClient && c.Frames.Running && GameEvents.AllowsLoot(c))
            ?? Clients(player).Prepend(player).FirstOrDefault(c => Current(c) && c.HasClient && c.Frames.Running)
            ?? Clients(player).Prepend(player).FirstOrDefault(c => Current(c) && GameEvents.AllowsLoot(c))
            ?? (Current(player) ? player : player.Instance.PlayersExcept(player.Id).FirstOrDefault() ?? player);
        return Delivered(sender, staggerSeconds > 0
            ? PresentDrops(sender, placed, delaySeconds, staggerSeconds)
            : PresentDrops(sender, placed, delaySeconds));
    }

    /// <summary>The run's owner has gone: its monsters and objects are removed, those still inside are put back, nothing is
    /// counted and the portal stays open for the next time.</summary>
    async Task Abandon(Player player, Live live)
    {
        var inside = await Return(player, live);
        IReadOnlyList<uint> rest;
        lock (live.Rewards)
        {
            rest = live.Run.Abandon();
            live.Rewards.Clear();
        }
        await RemoveRoom(player, live, rest);
        await UpdateTemple(inside, live.Temple);
        live.Owner = null;
        live.MissionFailed = true;
        foreach (var client in Clients(player)) await SyncPlayer(client, live);
        lock (live.Inside) live.Inside.Clear();
    }

    static bool OwnsMap(Player player) => MapOwnerOf(player) is not { } owner || owner == CharacterName(player);
    static bool CanStart(Player player) => OwnsMap(player) && player.PlayerLife > 0
        && (ReadTemplePlan(player) is not { } saved || IncursionTemple.FromJson(saved) is { IsOpen: false });

    // Isolate only the publication. A failed quest save must still propagate to the caller.
    static async Task SetEncounterFlag(Player player, string flag, bool on = true)
    {
        await player.Character.QuestGate.WaitAsync();
        try
        {
            if (CommitQuestFlags(player, [flag], on) is { } change)
                await Delivered(player, PublishQuestFlags(player, change, on));
        }
        finally { player.Character.QuestGate.Release(); }
    }

    internal static async Task SyncTempleFlags(Player player, bool standing, bool finished = false, bool started = false)
    {
        var temple = IncursionTemple.FromJson(ReadTemplePlan(player));
        bool ready = temple is { IsOpen: true };
        bool inOwnHideoutWithPlan = OwnHideout(player) && temple is not null;
        bool owner = ready || ((standing || finished || inOwnHideoutWithPlan) && OwnsMap(player));
        bool viewOnly = finished && owner && !ready;
        bool opened = started && owner && !ready;
        if (ClientHasQuestFlag(player, StartedFlag) != opened) await SetEncounterFlag(player, StartedFlag, opened);
        if (ClientHasQuestFlag(player, FinishedFlag) != viewOnly) await SetEncounterFlag(player, FinishedFlag, viewOnly);
        if (ClientHasQuestFlag(player, OwnerFlag) != owner) await SetEncounterFlag(player, OwnerFlag, owner);
        if (ClientHasQuestFlag(player, ReadyFlag) != ready) await SetEncounterFlag(player, ReadyFlag, ready);
    }

    static async Task ClearMissionFlags(Player player)
    {
        await SyncTempleFlags(player, false);
        foreach (string flag in SessionMissionFlags)
            if (ClientHasQuestFlag(player, flag)) await SetEncounterFlag(player, flag, false);
        await ClearAlvaTracker(player);
    }

    // A transfer sets LeavingArea before the leave hook can take the gate. Clear the
    // old room on the still-connected stream even if the transfer raced the timer.
    static async Task ClearRoomUi(Player player)
    {
        if (!player.HasClient || !player.Connection.PlayerSent || player.Closed) return;
        // Monsters Killed can change after the timer has rounded down to zero.
        await Delivered(player, Private(player, async () =>
        {
            await Send(player, IncursionWire.Timer(0), "0x0163 Incursion timer 0s");
            await Send(player, IncursionWire.Progress(0), "0x0164 clear Incursion progress");
        }));
    }

    static async Task<List<Player>> Return(Player player, Live live)
    {
        List<Player> inside;
        lock (live.Inside) inside = [.. live.Inside];
        foreach (var client in inside) await ClearRoomUi(client);
        inside.RemoveAll(client => !client.HasClient || !Current(client) || client.PlayerLife == 0);
        await ReturnToAlva(player, live, inside);
        return inside;
    }

    static async Task ReturnToAlva(Player player, Live live, List<Player> inside)
    {
        var layout = player.Layout;
        var back = (X: live.AlvaCell.X + IncursionTables.ExitOffset.X, Y: live.AlvaCell.Y + IncursionTables.ExitOffset.Y);
        var to = OnFloor(layout, back) ? back : OnFloor(layout, live.AlvaCell) ? live.AlvaCell : ((int X, int Y)?)null;
        if (to is { } cell && inside.Count > 0)
            await Task.WhenAll(inside.Select(client => Delivered(client, Place(client, cell, "incursion return"))));
    }

    /// <summary>Removes the run's monsters that are still alive from the instance and its objects from the client; a monster
    /// that has died is the corpse's own business.</summary>
    static async Task RemoveRoom(Player player, Live live, IReadOnlyList<uint> monsters)
    {
        foreach (uint id in monsters)
        {
            if (DetachRoomMonster(player, id)) await EndRecord(player, id);
        }
        live.ExitPortal = 0;
        live.ExitPortalCell = default;
        live.ExitPortalRotation = 0f;
        foreach (uint id in live.RoomObjects) await EndRecord(player, id);
        live.RoomObjects.Clear();
        live.Treasures.Clear();
        live.Doors.Clear();
        uint[] stones;
        lock (live.PassageStones)
        {
            stones = [.. live.PassageStones];
            live.PassageStones.Clear();
            live.HeldStones.Clear();
        }
        foreach (uint id in stones)
            if (player.Instance.Ground.Take(id) is not null) await EndRecord(player, id);
    }

    internal static bool DetachRoomMonster(Player player, uint id)
    {
        bool alive = false;
        if (player.Area.Monsters.Remove(id, out var m)) { alive = !m.Dead; m.Dead = true; m.Life = 0; m.ActionGeneration++; }
        else if (player.Area.DormantRoster.Remove(id, out _)) alive = true;
        player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        return alive;
    }

    /// <summary>Fades and teleports the character onto a cell (0x00bb + 0x00cb + 0x01b7).</summary>
    static async Task Place(Player player, (int X, int Y) cell, string through = "incursion portal")
    {
        BumpPlayerAction(player);
        await FadeTeleportPlayer(player, cell, through, () => player.PlayerLife > 0);
    }

    // ---- the wire ------------------------------------------------------------------------------------------------

    static async Task ShowTemple(Player player, IncursionTemple temple, IncursionTemple.PickedRoom? pick = null)
    {
        await Send(player, IncursionWire.TempleState(temple, pick), "0x0223 Incursion temple state");
        await Send(player, InstanceWaypoints.OpenUi(IncursionWire.TempleUiKind, 1), "0x007b open the temple panel");
    }

    // A socket can fail between the plan commit and the return teleport. Only retire the
    // broken stream. Never retry its cipher or let its error interrupt the other players' exit.
    internal static async Task<bool> Delivered(Player client, Task presentation)
    {
        try { await presentation; return true; }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            client.Connection.CloseReason ??= $"Incursion update failed: {e.Message}";
            client.Closed = true;
            client.Connection.Disconnect();
            return false;
        }
    }

    // The area runner may itself have disconnected during a private update. A late joiner
    // still needs the spent portal, room objects and passage stones removed from replay.
    internal static async Task EndRecord(Player player, uint id, string? log = null, byte[]? change = null)
    {
        if (id == 0) return;
        while ((Current(player) ? player : Clients(player).FirstOrDefault()) is { } sender)
        {
            if (await Delivered(sender, change is null ? SendWorldRemoval(sender, id, log)
                : SendWorldRecord(sender, id, change, log))) return;
        }
        player.Area.Objects.RecordDirect(id, change ?? InstanceProtocol.RemoveObject(id),
            change is null ? AreaDelta.Kind.Remove : AreaDelta.Kind.World, player, log);
    }

    // The timer, bar and panel belong only to players inside the room. Restore the previous
    // view before publishing shared drops or world changes, including after a failed write.
    static async Task SendRoomUi(IEnumerable<Player> players, byte[] packet, string log)
    {
        foreach (var player in players)
            if (Current(player)) await Delivered(player, Private(player, () => Send(player, packet, log)));
    }

    // Kind 0x18 opens the panel even with value 0 on 3.29.3d. A state update alone clears the active room.
    static Task UpdateTemple(IEnumerable<Player> players, IncursionTemple? temple) => temple is null
        ? Task.CompletedTask
        : SendRoomUi(players, IncursionWire.TempleState(temple), "0x0223 Incursion temple state after return");

    /// <summary>0x163 to each client in the run, only when the whole second changed.</summary>
    static Task SendTimer(IEnumerable<Player> players, int? seconds) => seconds is { } s
        ? SendRoomUi(players, IncursionWire.Timer(s), $"0x0163 Incursion timer {s}s")
        : Task.CompletedTask;

    /// <summary>0x163 for the second that changed and 0x164 when a kill moved the bar: the room's kills over its monsters,
    /// the architects excluded.</summary>
    async Task SendProgress(Player player, Live live)
    {
        // Most ticks change neither: then nobody is looked up.
        var run = live.Run;
        int? seconds = run.SecondsToSend();
        float? fraction = run.ProgressToSend();
        if (seconds is null && fraction is null) return;
        var list = InsideClients(player, live);
        await SendTimer(list, seconds);
        if (fraction is not { } bar) return;
        await SendRoomUi(list, IncursionWire.Progress(bar), $"0x0164 Incursion progress {run.Killed}/{run.Total}");
    }

    static Task Component(Player player, uint id, byte[] bytes, string what) =>
        id == 0 ? Task.CompletedTask : SendWorldRecord(player, id, bytes, $"0x02bc {what} 0x{id:x}");
}
