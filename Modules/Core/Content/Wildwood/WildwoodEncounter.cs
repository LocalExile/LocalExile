using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

namespace GameServer.Modules.Wildwood;

/// <summary>
/// Per-instance Viridian Wildwood encounter controller (PoE 3.29 core parity):
/// Twisted Burrow spawn in T16+ maps, <c>AzmeriRules</c> (<c>0x91</c>) darkness/fuel/wisp loop,
/// darkness monster immunity and Ebon Affliction ejection, one-way exit lock, portal despawn,
/// and dispersal into <see cref="MapWisps"/>.
/// </summary>
public sealed class WildwoodEncounter(WildwoodPhenomena phenomena, Func<WildwoodSettings> getSettings)
{
    const int BurrowApproachRadius = 48;
    const int BurrowUseReach = 7;
    const int BurrowPortalDistance = 75;
    const int BurrowClearance = 4;
    const int BurrowTakenSpacing = 20;
    const int BurrowTransitionSpacing = 30;
    const int WispPickupRadius = 22;
    const int LightPickupRadius = 20;
    const int LightBombRadius = 165;
    const float LightBombDuration = 2.0f;

    public enum PickupKind { Wisp, FuelResupply, LightBomb }

    public sealed record Pickup(uint Id, PickupKind Kind, int X, int Y, int DustType, int Tier);

    public sealed class Live
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly int AreaLevel;
        public readonly int Seed;
        public readonly DoodadRecord SubRecord;
        public readonly WildwoodDarkness Darkness;
        public readonly (int X, int Y) BurrowCell;
        public readonly (int X, int Y) LandingCell;
        public readonly List<(WildwoodTables.FeatureRoom Room, (int X, int Y) Center)> Clearings;
        public readonly byte[] PlannedRooms;
        public readonly bool HasIntroTunnel;

        public uint BurrowEntranceId;
        public uint BurrowTransitionId;
        public uint ExitTransitionId;
        public bool BurrowCreated;
        public bool BurrowOpen;
        public bool InteriorBuilt;
        public bool Sealed;
        public bool Dispersed;

        // Wire order: [0=Wild/Voodoo, 1=Vivid/Warden, 2=Primal/Primalist]
        public readonly int[] Wisps = new int[AzmeriRuleset.DustTypeCount];
        public readonly HashSet<Player> Inside = [];
        public readonly Dictionary<Player, WildwoodDarkness.Exposure> Exposures = [];
        public readonly Dictionary<Player, (int X, int Y)> TrackerCells = [];
        public double LastBurstAt = double.NaN;
        public readonly ConcurrentDictionary<uint, Pickup> Pickups = [];
        public readonly ConcurrentDictionary<uint, WildwoodPhenomena.Interactable> Interactables = [];
        public readonly HashSet<uint> WildwoodMonsters = [];
        public readonly HashSet<uint> AwakenedMonsters = [];

        public Live(
            int areaLevel,
            int seed,
            DoodadRecord subRecord,
            WildwoodDarkness darkness,
            (int X, int Y) burrowCell,
            (int X, int Y) landingCell,
            List<(WildwoodTables.FeatureRoom Room, (int X, int Y) Center)> clearings,
            byte[] plannedRooms,
            bool hasIntroTunnel)
        {
            AreaLevel = areaLevel;
            Seed = seed;
            SubRecord = subRecord;
            Darkness = darkness;
            BurrowCell = burrowCell;
            LandingCell = landingCell;
            Clearings = clearings;
            PlannedRooms = plannedRooms;
            HasIntroTunnel = hasIntroTunnel;
        }

        public (int X, int Y) NearWalkable(AreaLayout layout, (int X, int Y) target)
        {
            if (Darkness.ContainsCell(target.X, target.Y) && layout.WalkableFor(target.X, target.Y, 0))
                return target;
            int x0 = Math.Max(Darkness.MinCellX, target.X - 48);
            int y0 = Math.Max(Darkness.MinCellY, target.Y - 48);
            int x1 = Math.Min(Darkness.MaxCellX - 1, target.X + 48);
            int y1 = Math.Min(Darkness.MaxCellY - 1, target.Y + 48);
            (int X, int Y) best = LandingCell;
            long bestSq = long.MaxValue;
            for (int y = y0; y <= y1; y += 2)
                for (int x = x0; x <= x1; x += 2)
                {
                    if (!layout.WalkableFor(x, y, 0)) continue;
                    long dx = x - target.X, dy = y - target.Y;
                    long d2 = dx * dx + dy * dy;
                    if (d2 < bestSq) { bestSq = d2; best = (x, y); }
                }
            return best;
        }

        public async Task BroadcastWalletAsync(Player anchor)
        {
            byte[] pkt = AzmeriRuleset.WispWallet(
                (ushort)Math.Clamp(Wisps[AzmeriRuleset.DustWild], 0, ushort.MaxValue),
                (ushort)Math.Clamp(Wisps[AzmeriRuleset.DustVivid], 0, ushort.MaxValue),
                (ushort)Math.Clamp(Wisps[AzmeriRuleset.DustPrimal], 0, ushort.MaxValue),
                WildwoodTables.RulesetRow ?? AzmeriRuleset.RulesetRow);
            foreach (var c in ClientsOf(anchor))
                await Delivered(c, Send(c, pkt, "0x02c9 AzmeriRules mode 2 wallet"));
        }

        public async Task SpawnWispClusterAsync(Player player, (int X, int Y) center, int dustType, int count, int tierBias, Random rng)
        {
            for (int i = 0; i < count; i++)
            {
                double angle = (Math.Tau * i / Math.Max(1, count)) + rng.NextDouble() * 0.4;
                int dist = 10 + rng.Next(26);
                var cell = NearWalkable(player.Layout, (center.X + (int)(Math.Cos(angle) * dist), center.Y + (int)(Math.Sin(angle) * dist)));
                int tier = Math.Clamp(tierBias + (rng.Next(100) < 25 ? 1 : 0) - (rng.Next(100) < 35 ? 1 : 0), 0, 2);
                await SpawnWispPickupAsync(player, cell, dustType, tier);
            }
        }

        public async Task SpawnWispPickupAsync(Player player, (int X, int Y) cell, int dustType, int tier)
        {
            string type = WildwoodWire.WispType(dustType, tier);
            uint id = player.TakeObjectId();
            await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), WildwoodWire.WispPickupBlob(type, cell.X, cell.Y)),
                $"Wildwood wisp 0x{id:x} (color={dustType}, tier={tier}) at ({cell.X}, {cell.Y})", awaitBirth: false);
            Pickups[id] = new Pickup(id, PickupKind.Wisp, cell.X, cell.Y, dustType, tier);
        }

        public async Task SpawnLightPickupAsync(Player player, (int X, int Y) cell, bool fuel)
        {
            string type = fuel ? WildwoodWire.FuelResupplyType : WildwoodWire.LightBombType;
            byte[] blob = fuel ? WildwoodWire.FuelResupplyBlob(cell.X, cell.Y) : WildwoodWire.LightBombBlob(cell.X, cell.Y);
            uint id = player.TakeObjectId();
            await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                $"Wildwood {(fuel ? "FuelResupply" : "LightBomb")} 0x{id:x} at ({cell.X}, {cell.Y})", awaitBirth: false);
            Pickups[id] = new Pickup(id, fuel ? PickupKind.FuelResupply : PickupKind.LightBomb, cell.X, cell.Y, -1, 0);
        }

        public async Task SpawnClearingPackAsync(Player player, (int X, int Y) center, int dustColor, int level, int count, Random rng)
        {
            var pool = WildwoodTables.PoolForColor(dustColor);
            if (pool.Count == 0) return;
            for (int i = 0; i < count; i++)
            {
                var variety = pool[rng.Next(pool.Count)];
                var rarity = i == 0 && rng.Next(100) < 45 ? MonsterRarity.Rare
                    : i <= 2 && rng.Next(100) < 55 ? MonsterRarity.Magic
                    : MonsterRarity.Normal;
                var cell = NearWalkable(player.Layout, (center.X + rng.Next(-28, 29), center.Y + rng.Next(-28, 29)));
                uint id = await SpawnMonster(player, variety, (byte)Math.Clamp(level, 1, 100), rarity, cell.X, cell.Y,
                    log: false, alone: false, bulk: true, extraStats: [(Stat.CannotHaveAzmeriDust, 1)]);
                if (id != 0) RegisterWildwoodMonster(player, id, cell);
            }
        }

        public async Task SpawnClearingBossAsync(Player player, (int X, int Y) center, MonsterCatalog.Variety variety, int level)
        {
            var cell = NearWalkable(player.Layout, center);
            uint id = await SpawnMonster(player, variety, (byte)Math.Clamp(level, 1, 100), MonsterRarity.Unique, cell.X, cell.Y,
                log: false, alone: false, bulk: true, extraStats: [(Stat.CannotHaveAzmeriDust, 1)]);
            if (id != 0)
            {
                RegisterWildwoodMonster(player, id, cell);
                byte[] evt = AzmeriRuleset.RegisterBigThreat(id);
                foreach (var c in ClientsOf(player))
                    await Send(c, evt, $"0x001e azmeri_register_big_threat 0x{id:x}");
            }
        }

        void RegisterWildwoodMonster(Player player, uint id, (int X, int Y) cell)
        {
            WildwoodMonsters.Add(id);
            if (player.Area.Monsters.TryGetValue(id, out var m))
            {
                bool lit = Darkness.IsRevealed(cell.X, cell.Y);
                m.DamageImmune = !lit;
                m.ScriptHeld = !lit;
                if (lit) AwakenedMonsters.Add(id);
            }
        }
    }

    readonly Store<InstanceState, Live> _lives = new();

    public void Clear()
    {
        foreach (var (_, live) in _lives)
        {
            foreach (var (player, exposure) in live.Exposures)
            {
                if (player.Frames.Area is { } area)
                    area.Buffs.Clear(player.Id, WildwoodTables.DarknessDebuffRow, player.Id);
                exposure.Reset();
            }
            live.Exposures.Clear();
            live.TrackerCells.Clear();
        }
        _lives.Clear();
    }

    Live? LiveOf(Player player) =>
        player.Instance is { } inst && _lives.TryGetValue(inst, out var live) ? live : null;

    static bool Current(Player player) =>
        player.HasClient && player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static async Task<bool> Delivered(Player client, Task task)
    {
        try { await task; return true; }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            client.Connection.CloseReason ??= $"Wildwood update failed: {e.Message}";
            client.Closed = true;
            client.Connection.Disconnect();
            return false;
        }
    }

    static async Task EndRecord(Player player, uint id, byte[] change, string log)
    {
        if (id == 0) return;
        while ((Current(player) ? player : ClientsOf(player).FirstOrDefault()) is { } sender)
        {
            if (await Delivered(sender, SendWorldRecord(sender, id, change, log))) return;
        }
        player.Area.Objects.RecordDirect(id, change, AreaDelta.Kind.World, player, log);
    }

    public bool Has(Player player) => LiveOf(player) is not null;

    public bool IsInsideWildwood(Player player) =>
        LiveOf(player) is { } live && IsInsideLocked(live, player);

    public bool IsActiveDeliriumPause(Player player) =>
        LiveOf(player) is { } live && HasAnyoneInside(live);

    static bool IsInsideLocked(Live live, Player player)
    {
        lock (live.Inside) return live.Inside.Contains(player);
    }

    static bool HasAnyoneInside(Live live)
    {
        lock (live.Inside) return live.Inside.Count > 0;
    }

    internal static IEnumerable<Player> ClientsOf(Player player) =>
        InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance)
            && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed);

    // ---- Roll & Terrain Planning ------------------------------------------------------------------------------

    public static int? ForcedChance(string? setting)
    {
        foreach (var entry in (setting ?? "").Split(',', StringSplitOptions.TrimEntries))
            if (entry.Split('=') is [var id, var value]
                && (id.Equals("Azmeri", StringComparison.OrdinalIgnoreCase) || id.Equals("Wildwood", StringComparison.OrdinalIgnoreCase))
                && int.TryParse(value, out int c))
                return c;
        return null;
    }

    public static bool ShouldSpawn(
        IReadOnlyDictionary<uint, int> stats,
        bool isMap,
        int areaLevel,
        bool isAzmeriArea,
        WildwoodSettings settings,
        Random rng,
        int? forcedChance,
        WildwoodEvents.RollContext? overrideCtx = null)
    {
        if (isAzmeriArea) return false;
        int S(uint stat) => stats.GetValueOrDefault(stat);
        if (WildwoodTables.LeagueRow is >= 0 and < 31 && (S(Stat.MapDisableLeagues) & (1 << WildwoodTables.LeagueRow)) != 0)
            return false;
        if (S(Stat.AtlasKeystoneNoExtraContent) > 0 || S(Stat.MapNukeEverything) > 0 || S(Stat.MapAreaUnderlevelled) > 0)
            return false;

        if (overrideCtx?.ForceSpawn is bool forced) return forced;
        if (forcedChance is int test) return Math.Clamp(test, 0, 100) is int tc && tc >= 1 && (tc >= 100 || rng.Next(100) < tc);
        if (S(Stat.MapAzmeriLeague) > 0) return true;

        bool eligible = overrideCtx?.Eligible ?? (isMap && areaLevel >= Math.Clamp(settings.MinAreaLevel, 1, 100));
        if (!eligible) return false;
        // map_extra_content_has_no_base_chance_to_spawn removes only the natural base chance; an explicit mod
        // override or MapAzmeriLeague/forced/test path above still wins.
        if (S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 && overrideCtx?.OverrideChancePct is null) return false;

        int chance = Math.Clamp(overrideCtx?.OverrideChancePct ?? settings.SpawnChancePct, 0, 100);
        return chance >= 1 && (chance >= 100 || rng.Next(100) < chance);
    }

    /// <summary><see cref="InstanceEvents.TerrainPluginStates"/>: rolls Viridian Wildwood for eligible T16+ maps
    /// (or mod overrides) and emits the 5-byte <c>AzmeriPlugin</c> state.</summary>
    public IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        if (WildwoodTables.PluginId is not { } plugin || WildwoodTables.CoreFeatureRooms.Count < AzmeriGeneration.RoomSlots)
            return null;
        if (WildwoodTables.AreaId(request.Area) is not { Length: > 0 } areaId)
            return null;
        if (!AllowsRandomLeagueEncounters(request.Area, areaId, request.Map))
            return null;

        bool isMap = MapDevices.IsMapArea(request.Area);
        bool isAzmeriArea = areaId.StartsWith("Azmeri", StringComparison.OrdinalIgnoreCase);
        int level = request.Map is { Area.Level: > 0 } map ? Math.Clamp(map.Area.Level, 1, 100) : ServerLevels.AreaLevel(areaId);
        var settings = getSettings();
        var stats = request.AreaStats ?? new Dictionary<uint, int>();
        int? forced = ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES"));

        var league = ServerLeagues.Resolve(null, request.League, LeagueCatalog.Startup);
        bool baseEligible = isMap && level >= Math.Clamp(settings.MinAreaLevel, 1, 100);
        var rollCtx = new WildwoodEvents.RollContext(request, level, isMap, settings.SpawnChancePct, baseEligible);
        if (WildwoodEvents.RollOverride.Any)
        {
            foreach (var (owner, run) in WildwoodEvents.RollOverride.Subscribers(league, request))
                GameEventOwners.Guard(owner, nameof(WildwoodEvents.RollOverride), () => run(rollCtx));
        }

        var rollRng = new Random(AreaPopulation.PopulationSeed(request.Area, request.Seed) ^ 0x417a6d72);
        if (!ShouldSpawn(stats, isMap, level, isAzmeriArea, settings, rollRng, forced, rollCtx))
            return null;

        var pickRng = new Random(unchecked((int)request.Seed) ^ 0x57696c64);
        byte[] rooms = PickCoreRooms(pickRng);
        var selCtx = new WildwoodEvents.RoomSelectionContext(request, level, pickRng, rooms, rollCtx.IncludeIntroTunnel);
        if (WildwoodEvents.RoomSelection.Any)
        {
            foreach (var (owner, run) in WildwoodEvents.RoomSelection.Subscribers(league, request))
                GameEventOwners.Guard(owner, nameof(WildwoodEvents.RoomSelection), () => run(selCtx));
        }

        return [(plugin, AzmeriGeneration.EncodeState(selCtx.Rooms, selCtx.HasIntroTunnel))];
    }

    static byte[] PickCoreRooms(Random rng)
    {
        var pool = WildwoodTables.CoreFeatureRooms;
        var picked = new byte[AzmeriGeneration.RoomSlots];
        var used = new HashSet<byte>();
        for (int i = 0; i < picked.Length; i++)
        {
            byte choice = pool[rng.Next(pool.Count)].Row;
            for (int tries = 0; tries < 16 && !used.Add(choice); tries++)
                choice = pool[rng.Next(pool.Count)].Row;
            picked[i] = choice;
        }
        return picked;
    }

    /// <summary><see cref="GameEvents.AreaRuleset"/>: attaches <c>AzmeriRules</c> (<c>0x91</c>) in S→C 0x1d when
    /// this layout includes an <c>AzmeriLeagueArea</c> sub-area.</summary>
    public (byte Row, byte? PreloadGroup)? HeaderRuleset(Player player)
    {
        if (WildwoodTables.RulesetRow is not byte row) return null;
        if (HasWildwoodTerrain(player)) return (row, null);
        return null;
    }

    static bool HasWildwoodTerrain(Player player)
    {
        if (player.Layout.Level?.Records.Any(r => r.FeatureRow == AzmeriGeneration.FeatureRow) == true)
            return true;
        if (WildwoodTables.PluginId is { } plugin
            && ServerLevels.PluginStateListOf(player.Layout.Id, player.Seed) is { Count: > 0 } states
            && states.Any(s => s.Plugin == plugin && AzmeriGeneration.IsSupportedState(s.State)))
            return true;
        return false;
    }

    static (byte[] Rooms, bool HasIntroTunnel)? DeclaredStateOf(Player player)
    {
        if (WildwoodTables.PluginId is not { } plugin
            || ServerLevels.PluginStateListOf(player.Layout.Id, player.Seed) is not { Count: > 0 } states)
            return null;
        foreach (var (id, state) in states)
            if (id == plugin && AzmeriGeneration.IsSupportedState(state))
                return AzmeriGeneration.DecodeState(state);
        return null;
    }

    // ---- Area Population & Entry ------------------------------------------------------------------------------

    public Task Populated(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (player.Instance is not { } instance || layout.Level is null || layout.Walkable is null)
            return Task.CompletedTask;

        var subRecord = layout.Level.Records.FirstOrDefault(r =>
            r.FeatureRow == AzmeriGeneration.FeatureRow && r.FeatureWorldArea == WildwoodTables.WildwoodWorldAreaRow)
            ?? layout.Level.Records.FirstOrDefault(r => r.FeatureRow == AzmeriGeneration.FeatureRow);
        if (subRecord is null) return Task.CompletedTask;

        var rng = new Random(area.Seed ^ 0x417a6d72);
        var taken = area.Taken.ToList();
        if ((BurrowSpotNearArrival(area, taken) ?? AreaPopulation.EncounterSpot(area, taken, rng)) is not { } burrowCell)
            return Task.CompletedTask;

        var (landingCell, markers, clearings) = InspectWildwoodRecord(layout, subRecord);
        var areaStats = AreaLeagueStats(player);
        int minPct = areaStats?.GetValueOrDefault(Stat.MapAzmeriFogMinRadiusPlusPct) ?? 0;
        int maxPct = areaStats?.GetValueOrDefault(Stat.MapAzmeriFogMaxRadiusPlusPct) ?? 0;
        var settings = getSettings();
        uint maxFuel = (uint)Math.Clamp(Math.Round(WildwoodDarkness.DefaultMaxFuel * Math.Max(0.1, settings.FuelMultiplier)), 100, 10000);
        var darkness = new WildwoodDarkness(subRecord.X, subRecord.Y, subRecord.W, subRecord.H, markers, maxFuel, minPct, maxPct);

        var declared = DeclaredStateOf(player);
        var live = new Live(
            area.Level,
            area.Seed,
            subRecord,
            darkness,
            burrowCell,
            landingCell,
            clearings,
            declared?.Rooms ?? [],
            declared?.HasIntroTunnel ?? false);
        _lives.AddOrUpdate(instance, live);
        Console.WriteLine($"[wildwood] {layout.Id}: burrow at ({burrowCell.X},{burrowCell.Y}), woods {subRecord.W}x{subRecord.H} at tile ({subRecord.X},{subRecord.Y}), {clearings.Count} clearing(s), {markers.Count} marker(s), level {area.Level}");
        return Task.CompletedTask;
    }

    /// <summary>Places the Twisted Burrow in the map's starting area, about 75 cells from the arrival portal on
    /// reachable open ground (clearance for the blocking entrance), or farther out when the start is a narrow tunnel.
    /// Falls back to <see cref="AreaPopulation.EncounterSpot"/> when no walkable map or suitable open ground exists.</summary>
    static (int X, int Y)? BurrowSpotNearArrival(AreaPopulated area, IReadOnlyList<(int X, int Y)> taken)
    {
        var layout = area.Player.Layout;
        if (layout.Walkable is null || layout.GridW <= 0 || layout.GridH <= 0) return null;
        (int X, int Y) arrival = (layout.SpawnX, layout.SpawnY);
        var reach = AreaPopulation.Reachable(layout.GridW, layout.GridH, layout.Walkable, arrival);
        if (reach is null) return null;
        var takenBuckets = new Dictionary<(int, int), List<(int X, int Y)>>();
        foreach (var cell in taken)
        {
            var key = (cell.X / BurrowTakenSpacing, cell.Y / BurrowTakenSpacing);
            if (!takenBuckets.TryGetValue(key, out var bucket)) takenBuckets[key] = bucket = [];
            bucket.Add(cell);
        }
        bool NearTaken(int x, int y)
        {
            var (bx, by) = (x / BurrowTakenSpacing, y / BurrowTakenSpacing);
            for (int oy = -1; oy <= 1; oy++)
                for (int ox = -1; ox <= 1; ox++)
                    if (takenBuckets.TryGetValue((bx + ox, by + oy), out var bucket))
                        foreach (var other in bucket)
                            if (Near((x, y), other, BurrowTakenSpacing)) return true;
            return false;
        }
        var transitions = layout.AreaTransitions;
        (int X, int Y)? best = null;
        double bestScore = double.MaxValue;
        int bestDistanceSq = int.MaxValue;
        for (int y = 0; y < layout.GridH; y++)
        {
            int row = y * layout.GridW;
            for (int x = 0; x < layout.GridW; x++)
            {
                if (!reach[row + x]) continue;
                int dx = x - arrival.X, dy = y - arrival.Y;
                int distanceSq = dx * dx + dy * dy;
                double score = Math.Abs(Math.Sqrt(distanceSq) - BurrowPortalDistance);
                if (score > bestScore || score == bestScore && distanceSq >= bestDistanceSq) continue;
                if (!layout.WalkableFor(x, y, BurrowClearance) || layout.InFeatureArea(x, y)) continue;
                bool nearTransition = false;
                for (int i = 0; i < transitions.Length && !nearTransition; i++)
                {
                    var transition = transitions[i].Transition;
                    nearTransition = Near((x, y), (transition.GridX, transition.GridY), BurrowTransitionSpacing);
                }
                if (nearTransition || NearTaken(x, y)) continue;
                best = (x, y);
                bestScore = score;
                bestDistanceSq = distanceSq;
            }
        }
        return best;
    }

    static bool Near((int X, int Y) a, (int X, int Y) b, int distance)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy < (long)distance * distance;
    }

    static ((int X, int Y) Landing, List<WildwoodDarkness.FeatureRoomMarker> Markers, List<(WildwoodTables.FeatureRoom Room, (int X, int Y) Center)> Clearings)
        InspectWildwoodRecord(AreaLayout layout, DoodadRecord subRecord)
    {
        var markers = new List<WildwoodDarkness.FeatureRoomMarker>();
        var clearings = new List<(WildwoodTables.FeatureRoom Room, (int X, int Y) Center)>();
        (int X, int Y)? landing = null;

        foreach (var room in subRecord.Rooms)
        {
            int cx = room.X * WildwoodDarkness.CellsPerTile + room.Width * WildwoodDarkness.CellsPerTile / 2;
            int cy = room.Y * WildwoodDarkness.CellsPerTile + room.Height * WildwoodDarkness.CellsPerTile / 2;
            string path = room.Room.Path ?? "";
            if (path.Contains("entrance_01.arm", StringComparison.OrdinalIgnoreCase)
                || room.Descriptions.Any(d => d.Contains("telepad", StringComparison.OrdinalIgnoreCase)))
            {
                // entrance_01.arm places its telepad at local (42, 38) inside the room; snap to nearest walkable.
                int tx = room.X * WildwoodDarkness.CellsPerTile + Math.Min(42, room.Width * WildwoodDarkness.CellsPerTile - 1);
                int ty = room.Y * WildwoodDarkness.CellsPerTile + Math.Min(38, room.Height * WildwoodDarkness.CellsPerTile - 1);
                landing = SnapWalkableInSubArea(layout, subRecord, (tx, ty));
                continue;
            }

            if (WildwoodTables.FeatureRoomByPath.TryGetValue(path, out var fr))
            {
                // Every AzmeriFeatureRooms clearing .arm defines a single full-room "featureroom" trigger (0 0 roomW*23 roomH*23).
                int halfW = room.Width * WildwoodDarkness.CellsPerTile / 2;
                int halfH = room.Height * WildwoodDarkness.CellsPerTile / 2;
                int radius = (int)Math.Ceiling(double.Hypot(halfW, halfH)) + 15;
                markers.Add(new WildwoodDarkness.FeatureRoomMarker(cx, cy, radius));
                clearings.Add((fr, (cx, cy)));
            }
        }

        if (landing is null)
        {
            int midX = (subRecord.X + subRecord.W / 2) * WildwoodDarkness.CellsPerTile;
            int midY = (subRecord.Y + subRecord.H / 2) * WildwoodDarkness.CellsPerTile;
            landing = SnapWalkableInSubArea(layout, subRecord, (midX, midY));
        }

        return (landing.Value, markers, clearings);
    }

    static (int X, int Y) SnapWalkableInSubArea(AreaLayout layout, DoodadRecord sub, (int X, int Y) target)
    {
        int minX = sub.X * WildwoodDarkness.CellsPerTile;
        int minY = sub.Y * WildwoodDarkness.CellsPerTile;
        int maxX = (sub.X + sub.W) * WildwoodDarkness.CellsPerTile - 1;
        int maxY = (sub.Y + sub.H) * WildwoodDarkness.CellsPerTile - 1;
        if (target.X >= minX && target.X <= maxX && target.Y >= minY && target.Y <= maxY && layout.WalkableFor(target.X, target.Y, 0))
            return target;
        (int X, int Y) best = target;
        long bestSq = long.MaxValue;
        for (int y = minY; y <= maxY; y += 3)
            for (int x = minX; x <= maxX; x += 3)
            {
                if (!layout.WalkableFor(x, y, 0)) continue;
                long dx = x - target.X, dy = y - target.Y;
                long d2 = dx * dx + dy * dy;
                if (d2 < bestSq) { bestSq = d2; best = (x, y); }
            }
        return best;
    }

    public async Task Entered(Player player)
    {
        if (LiveOf(player) is not { } live) return;
        await live.Gate.WaitAsync();
        try
        {
            lock (live.Inside) live.Inside.Remove(player);
            if (!live.BurrowCreated)
            {
                live.BurrowCreated = true;
                live.BurrowEntranceId = player.TakeObjectId();
                live.BurrowTransitionId = player.TakeObjectId();
                ushort destHash = WildwoodTables.WildwoodAreaHash != 0 ? WildwoodTables.WildwoodAreaHash : player.Layout.Hash;
                await SendWorldCreate(player, live.BurrowEntranceId,
                    () => InstanceEntities.CreateObject(live.BurrowEntranceId,
                        InstanceEntities.ObjectTypeHash(WildwoodWire.WoodsEntranceType),
                        WildwoodWire.WoodsEntranceBlob(live.BurrowCell.X, live.BurrowCell.Y, open: false)),
                    $"Wildwood Twisted Burrow 0x{live.BurrowEntranceId:x} at ({live.BurrowCell.X},{live.BurrowCell.Y})", awaitBirth: false);
                await SendWorldCreate(player, live.BurrowTransitionId,
                    () => InstanceEntities.CreateObject(live.BurrowTransitionId,
                        InstanceEntities.ObjectTypeHash(WildwoodWire.WoodsEntranceTransitionType),
                        WildwoodWire.WoodsEntranceTransitionBlob(live.BurrowCell.X, live.BurrowCell.Y, destHash, open: false)),
                    $"Wildwood Twisted Burrow transition 0x{live.BurrowTransitionId:x}", wake: true, awaitBirth: false);
            }
            if (live.Wisps[0] > 0 || live.Wisps[1] > 0 || live.Wisps[2] > 0)
                await Send(player, AzmeriRuleset.WispWallet(
                    (ushort)Math.Clamp(live.Wisps[0], 0, ushort.MaxValue),
                    (ushort)Math.Clamp(live.Wisps[1], 0, ushort.MaxValue),
                    (ushort)Math.Clamp(live.Wisps[2], 0, ushort.MaxValue),
                    WildwoodTables.RulesetRow ?? AzmeriRuleset.RulesetRow), "0x02c9 AzmeriRules replay wallet");
        }
        finally { live.Gate.Release(); }
    }

    // ---- Tick: Burrow Open, Darkness Burn, Wisps, Light Pickups, Monster Visibility & Ebon Affliction --------

    public async Task Advance(Player player, double seconds)
    {
        await phenomena.TickPlayerBuffsAsync(player);
        if (LiveOf(player) is not { } live || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return;

        double now = AreaTime(player);
        var pos = player.Walk.Position(now);

        // 1) Parent map: open Twisted Burrow when player approaches (unless permanently sealed).
        if (!live.Sealed && !live.BurrowOpen && live.BurrowCreated && !live.Darkness.ContainsCell(pos.X, pos.Y))
        {
            if (double.Hypot(pos.X - live.BurrowCell.X, pos.Y - live.BurrowCell.Y) <= BurrowApproachRadius)
            {
                if (await live.Gate.WaitAsync(0))
                {
                    try
                    {
                        if (!live.Sealed && !live.BurrowOpen)
                        {
                            live.BurrowOpen = true;
                            var smOpen = new StateMachineData([1], 0, ["open"]).Set("open", 1);
                            await SendWorldRecord(player, live.BurrowEntranceId,
                                InstanceEntities.StateMachineUpdate(live.BurrowEntranceId, WildwoodWire.EntranceStateMachineIndex, smOpen),
                                "Wildwood Burrow open=1");
                            await SendWorldRecord(player, live.BurrowEntranceId,
                                InstanceEntities.BlockageUpdate(live.BurrowEntranceId, false),
                                "Wildwood Burrow unblock");
                            await SendWorldRecord(player, live.BurrowTransitionId,
                                InstanceEntities.TransitionableUpdate(live.BurrowTransitionId, WildwoodWire.EntranceTransitionableIndex, 2),
                                "Wildwood Burrow transition enabled");
                        }
                    }
                    finally { live.Gate.Release(); }
                }
            }
            return;
        }

        if (!IsInsideLocked(live, player) || !live.Darkness.ContainsCell(pos.X, pos.Y)) return;

        // 2) Inside Viridian Wildwood: advance darkness, pickups, monster illumination, and Ebon Affliction.
        if (!await live.Gate.WaitAsync(0)) return;
        bool shouldEject = false;
        try
        {
            if (!IsInsideLocked(live, player) || live.Sealed) return;

            // Bursts advance with area time, not once per party member's tick.
            if (double.IsNaN(live.LastBurstAt))
            {
                live.Darkness.TickBursts((float)seconds);
                live.LastBurstAt = now;
            }
            else if (now > live.LastBurstAt)
            {
                live.Darkness.TickBursts((float)(now - live.LastBurstAt));
                live.LastBurstAt = now;
            }
            var tracker = live.TrackerCells.TryGetValue(player, out var lastCell) ? lastCell : live.LandingCell;
            var (fuelChanged, _) = live.Darkness.Advance(tracker.X, tracker.Y, pos.X, pos.Y);
            live.TrackerCells[player] = (pos.X, pos.Y);
            byte rulesetRow = WildwoodTables.RulesetRow ?? AzmeriRuleset.RulesetRow;
            if (fuelChanged)
            {
                byte[] fuelPkt = AzmeriRuleset.Fuel(live.Darkness.RemainingFuel, live.Darkness.MaxFuel, rulesetRow);
                foreach (var c in ClientsOf(player))
                    await Send(c, fuelPkt, "0x02c9 AzmeriRules mode 1 fuel");
            }

            // Reveal Wildwood monsters once light reaches them (monsters in darkness cannot deal or take damage).
            if (live.WildwoodMonsters.Count > 0)
            {
                foreach (uint mid in live.WildwoodMonsters)
                {
                    if (live.AwakenedMonsters.Contains(mid)) continue;
                    if (!player.Area.Monsters.TryGetValue(mid, out var m) || m.Dead) continue;
                    var mPos = m.Walk.Position(now);
                    if (live.Darkness.IsRevealed(mPos.X, mPos.Y))
                    {
                        m.DamageImmune = false;
                        m.ScriptHeld = false;
                        live.AwakenedMonsters.Add(mid);
                    }
                }
            }

            // Collect nearby wisps, fuel resupplies, and light bombs.
            bool walletChanged = false;
            bool fuelRefilled = false;
            List<(int X, int Y)>? bursts = null;
            IReadOnlyDictionary<uint, int>? playerStats = null;
            Random? pickupRng = null;
            var settings = getSettings();

            foreach (var pickup in live.Pickups.Values)
            {
                int radius = pickup.Kind == PickupKind.Wisp ? WispPickupRadius : LightPickupRadius;
                long dx = pos.X - pickup.X, dy = pos.Y - pickup.Y;
                if (dx * dx + dy * dy > (long)radius * radius) continue;
                if (!live.Pickups.TryRemove(pickup.Id, out _)) continue;
                await SendWorldRemoval(player, pickup.Id, $"Wildwood collect {pickup.Kind} 0x{pickup.Id:x}");

                switch (pickup.Kind)
                {
                    case PickupKind.Wisp:
                        playerStats ??= CharacterPlayerStats(player);
                        pickupRng ??= AreaRng(player);
                        int gained = CalculateWispYield(pickup.DustType, pickup.Tier, playerStats, settings, pickupRng);
                        live.Wisps[pickup.DustType] = Math.Min(ushort.MaxValue, live.Wisps[pickup.DustType] + gained);
                        walletChanged = true;
                        break;

                    case PickupKind.FuelResupply:
                        uint refill = Math.Max(150u, live.Darkness.MaxFuel / 4);
                        if (live.Darkness.RefillFuel(refill)) fuelRefilled = true;
                        break;

                    case PickupKind.LightBomb:
                        live.Darkness.AddBurst(pickup.X, pickup.Y, LightBombRadius, LightBombDuration);
                        (bursts ??= []).Add((pickup.X, pickup.Y));
                        break;
                }
            }

            if (walletChanged) await live.BroadcastWalletAsync(player);
            if (fuelRefilled)
            {
                byte[] fuelPkt = AzmeriRuleset.Fuel(live.Darkness.RemainingFuel, live.Darkness.MaxFuel, rulesetRow);
                foreach (var c in ClientsOf(player))
                    await Send(c, fuelPkt, "0x02c9 AzmeriRules mode 1 refuel");
            }
            if (bursts is not null)
                foreach (var (bx, by) in bursts)
                {
                    byte[] burstPkt = AzmeriRuleset.AddLightBurst(bx, by, LightBombRadius, LightBombDuration, rulesetRow);
                    foreach (var c in ClientsOf(player))
                        await Send(c, burstPkt, "0x02c9 AzmeriRules mode 5 light bomb");
                }

            // Ebon Affliction (azmeri_darkness_debuff): builds outside revealed light, banishes at 10 stacks.
            bool inDarkness = !live.Darkness.IsRevealed(pos.X, pos.Y);
            if (!live.Exposures.TryGetValue(player, out var exposure))
                live.Exposures[player] = exposure = new WildwoodDarkness.Exposure();
            var (stacksChanged, eject) = exposure.Tick(inDarkness, seconds);
            if (stacksChanged)
            {
                if (exposure.Stacks > 0)
                    player.Area.Buffs.Set(player.Id, new(WildwoodTables.DarknessDebuffRow, player.Id,
                        Visual: WildwoodTables.DarknessDebuffVisual, Stacks: (ushort)exposure.Stacks));
                else
                    player.Area.Buffs.Clear(player.Id, WildwoodTables.DarknessDebuffRow, player.Id);
            }
            shouldEject = eject;
        }
        finally { live.Gate.Release(); }

        if (shouldEject)
            await ExitWildwoodAsync(player, live, dead: false, reason: "banished by Ebon Affliction");
    }

    /// <summary>Computes wisp gain for a single wisp pickup: ignores IIQ, honors <c>azmeri_*_wisps_found_+%</c> stats and settings.</summary>
    public static int CalculateWispYield(
        int dustType,
        int tier,
        IReadOnlyDictionary<uint, int> playerStats,
        WildwoodSettings settings,
        Random rng)
    {
        int baseVal = tier switch
        {
            0 => rng.Next(5, 10),
            1 => rng.Next(14, 24),
            _ => rng.Next(32, 52),
        };
        uint statKey = dustType switch
        {
            AzmeriRuleset.DustWild => Stat.AzmeriVoodooShamanWispsFoundPlusPct,
            AzmeriRuleset.DustVivid => Stat.AzmeriWardenWispsFoundPlusPct,
            _ => Stat.AzmeriPrimalistWispsFoundPlusPct,
        };
        int bonusPct = playerStats.GetValueOrDefault(statKey);
        double scaled = baseVal * Math.Max(0.1, 1.0 + bonusPct / 100.0) * Math.Max(0.1, settings.WispYieldMultiplier);
        return Math.Max(1, (int)Math.Round(scaled));
    }

    // ---- Interactions (Burrow Enter, Exit Portal, Phenomena, Dust Converter 0x02ca) ---------------------------

    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (LiveOf(player) is not { } live) return false;

        if (use.TargetId == live.BurrowTransitionId)
        {
            if (live.Sealed || !live.BurrowOpen) return true;
            if (!TryBeginObjectWalk(player, requestedAt, live.BurrowCell.X, live.BurrowCell.Y, BurrowUseReach, out var walk))
                return true;
            var (action, now, _, stop, arrive) = walk;
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            if (!PlayerWalk.InWalkUpRange(stop, live.BurrowCell, BurrowUseReach))
                return true;
            await EnterWildwoodAsync(player, live);
            return true;
        }

        if (live.ExitTransitionId != 0 && use.TargetId == live.ExitTransitionId)
        {
            if (!IsInsideLocked(live, player)) return true;
            if (!TryBeginObjectWalk(player, requestedAt, live.LandingCell.X, live.LandingCell.Y, BurrowUseReach, out var walk))
                return true;
            var (action, now, _, stop, arrive) = walk;
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            if (!PlayerWalk.InWalkUpRange(stop, live.LandingCell, BurrowUseReach))
                return true;
            await ExitWildwoodAsync(player, live, dead: false, reason: "exit portal");
            return true;
        }

        if (!IsInsideLocked(live, player)) return false;
        return await phenomena.TryUseInteractableAsync(player, live, use, requestedAt);
    }

    public async Task<bool> OnRulesetAction(Player player, ReadOnlyMemory<byte> payload)
    {
        if (LiveOf(player) is not { } live || !IsInsideLocked(live, player)) return false;
        if (!AzmeriRuleset.TryReadConvertDust(payload.Span, out uint entityId, out byte targetDustType))
            return false;
        return await phenomena.HandleConvertDustAsync(player, live, entityId, targetDustType);
    }

    async Task EnterWildwoodAsync(Player player, Live live)
    {
        await live.Gate.WaitAsync();
        try
        {
            if (live.Sealed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;

            if (!live.InteriorBuilt)
            {
                live.InteriorBuilt = true;
                live.Darkness.SeedEntrance(live.LandingCell.X, live.LandingCell.Y);
                await PopulateInteriorAsync(player, live);
            }

            lock (live.Inside) live.Inside.Add(player);
            live.TrackerCells[player] = live.LandingCell;
            byte rulesetRow = WildwoodTables.RulesetRow ?? AzmeriRuleset.RulesetRow;
            await Send(player, live.Darkness.BuildSnapshot(live.LandingCell.X, live.LandingCell.Y, rulesetRow), "0x02c9 AzmeriRules mode 0 snapshot");
            await Send(player, AzmeriRuleset.LightTracker(player.Id, rulesetRow), $"0x02c9 AzmeriRules mode 3 tracker 0x{player.Id:x}");
            await live.BroadcastWalletAsync(player);
        }
        finally { live.Gate.Release(); }

        Interlocked.Increment(ref player.ActionCount);
        await FadeTeleportPlayer(player, live.LandingCell, "Viridian Wildwood entrance", () => player.PlayerLife > 0);
    }

    async Task PopulateInteriorAsync(Player player, Live live)
    {
        var rng = new Random(live.Seed ^ 0x576f6f64);

        // Return exit portal at entrance telepad.
        live.ExitTransitionId = player.TakeObjectId();
        await SendWorldCreate(player, live.ExitTransitionId,
            () => InstanceEntities.CreateObject(live.ExitTransitionId,
                InstanceEntities.ObjectTypeHash(WildwoodWire.WoodsEntranceTransitionType),
                WildwoodWire.WoodsEntranceTransitionBlob(live.LandingCell.X, live.LandingCell.Y, player.Layout.Hash, open: true, kind: 3)),
            $"Wildwood exit portal 0x{live.ExitTransitionId:x} at ({live.LandingCell.X},{live.LandingCell.Y})", wake: true, awaitBirth: false);

        // Wisp trails from the entrance toward each clearing, colored by the clearing's affiliation.
        foreach (var (room, center) in live.Clearings)
        {
            int dustType = room.DustColor switch
            {
                1 => AzmeriRuleset.DustWild,
                2 => AzmeriRuleset.DustVivid,
                3 => AzmeriRuleset.DustPrimal,
                _ => rng.Next(AzmeriRuleset.DustTypeCount),
            };
            await SpawnWispTrailAsync(player, live, live.LandingCell, center, dustType, rng);
        }

        // Extra light pickups (Sacred Wisp fuel resupplies & light bombs) scattered between trails.
        for (int i = 0; i < live.Clearings.Count; i++)
        {
            var (_, center) = live.Clearings[i];
            int midX = (live.LandingCell.X + center.X) / 2 + rng.Next(-30, 31);
            int midY = (live.LandingCell.Y + center.Y) / 2 + rng.Next(-30, 31);
            await live.SpawnLightPickupAsync(player, live.NearWalkable(player.Layout, (midX, midY)), fuel: i % 2 == 0);
        }

        // Populate each of the 4 feature clearings.
        foreach (var (room, center) in live.Clearings)
            await phenomena.PopulateClearingAsync(player, live, room, center, live.AreaLevel, rng);
    }

    static async Task SpawnWispTrailAsync(Player player, Live live, (int X, int Y) start, (int X, int Y) end, int dustType, Random rng)
    {
        const int Steps = 10;
        for (int i = 1; i <= Steps; i++)
        {
            double t = i / (double)(Steps + 1);
            int x = (int)Math.Round(start.X + (end.X - start.X) * t) + rng.Next(-12, 13);
            int y = (int)Math.Round(start.Y + (end.Y - start.Y) * t) + rng.Next(-12, 13);
            var cell = live.NearWalkable(player.Layout, (x, y));
            int tier = i >= Steps - 1 ? 2 : i >= 5 ? 1 : 0;
            await live.SpawnWispPickupAsync(player, cell, dustType, tier);
        }
    }

    // ---- Exit, One-Way Lock, Portal Cleanup & MapWisps Dispersal ----------------------------------------------

    async Task ExitWildwoodAsync(Player player, Live live, bool dead, string reason)
    {
        bool sealNow = false;
        int wild = 0, vivid = 0, primal = 0;
        await live.Gate.WaitAsync();
        try
        {
            bool wasInside;
            lock (live.Inside)
            {
                wasInside = live.Inside.Remove(player);
                sealNow = !live.Sealed && live.Inside.Count == 0;
            }
            if (!wasInside) return;

            live.TrackerCells.Remove(player);
            player.Area.Buffs.Clear(player.Id, WildwoodTables.DarknessDebuffRow, player.Id);
            if (live.Exposures.Remove(player, out var exp)) exp.Reset();

            if (sealNow)
            {
                live.Sealed = true;
                live.BurrowOpen = false;
                live.Dispersed = true;
                wild = live.Wisps[AzmeriRuleset.DustWild];
                vivid = live.Wisps[AzmeriRuleset.DustVivid];
                primal = live.Wisps[AzmeriRuleset.DustPrimal];
                // The wisp wallet was dispersed once; a later shop/spend request cannot draw it again.
                live.Wisps[AzmeriRuleset.DustWild] = 0;
                live.Wisps[AzmeriRuleset.DustVivid] = 0;
                live.Wisps[AzmeriRuleset.DustPrimal] = 0;

                // Permanently seal the Twisted Burrow (one-way lock: open=3 plays close_01/idle_closed_forever_01
                // and hides the minimap icon, with the entrance re-blocked).
                var smClosed = new StateMachineData([0], 0, ["open"]).Set("open", 3);
                await EndRecord(player, live.BurrowEntranceId,
                    InstanceEntities.StateMachineUpdate(live.BurrowEntranceId, WildwoodWire.EntranceStateMachineIndex, smClosed),
                    "Wildwood Burrow sealed (open=3)");
                await EndRecord(player, live.BurrowEntranceId,
                    InstanceEntities.BlockageUpdate(live.BurrowEntranceId, true),
                    "Wildwood Burrow re-block");
                await EndRecord(player, live.BurrowTransitionId,
                    InstanceEntities.TransitionableUpdate(live.BurrowTransitionId, WildwoodWire.EntranceTransitionableIndex, 1),
                    "Wildwood Burrow transition disabled");

                // Close any hideout/town return portals opened inside the Wildwood.
                foreach (var c in ClientsOf(player).ToList())
                    await ClosePortalInsideWildwoodAsync(c, live);
            }
        }
        finally { live.Gate.Release(); }

        if (!dead && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
        {
            var returnCell = player.Layout.Near((live.BurrowCell.X + 8, live.BurrowCell.Y + 8));
            Interlocked.Increment(ref player.ActionCount);
            await FadeTeleportPlayer(player, returnCell, "Viridian Wildwood exit", () => player.PlayerLife > 0);
        }

        if (sealNow)
        {
            byte rulesetRow = WildwoodTables.RulesetRow ?? AzmeriRuleset.RulesetRow;
            if (wild > 0 || vivid > 0 || primal > 0)
            {
                byte[] dispersePkt = AzmeriRuleset.DisperseWisps(
                    live.BurrowCell.X, live.BurrowCell.Y,
                    (ushort)Math.Clamp(wild, 0, ushort.MaxValue),
                    (ushort)Math.Clamp(vivid, 0, ushort.MaxValue),
                    (ushort)Math.Clamp(primal, 0, ushort.MaxValue),
                    rulesetRow);
                foreach (var c in ClientsOf(player).ToList())
                    await Delivered(c, Send(c, dispersePkt, $"0x02c9 AzmeriRules mode 6 disperse (W={wild}, V={vivid}, P={primal})"));

                // Convert wire order [Wild, Vivid, Primal] -> MapWisps.Kinds order [Vivid, Wild, Primal].
                int[] mapBudget = AzmeriRuleset.ToMapWispsOrder(wild, vivid, primal);
                if (player.Instance is { } inst)
                {
                    MapWisps.RegisterInstanceWisps(inst, mapBudget);
                    int empowered = MapWisps.EmpowerLivingMonsters(player, mapBudget, skipCell: (x, y) => live.Darkness.ContainsCell(x, y));
                    Console.WriteLine($"[wildwood] {CharacterName(player)} exited ({reason}): dispersed Wild={wild} Vivid={vivid} Primal={primal} -> empowered {empowered} map monster(s)");
                }
            }

            foreach (var (owner, run) in WildwoodEvents.WispsDispersed.Subscribers(player))
                await GameEventOwners.Guard(owner, nameof(WildwoodEvents.WispsDispersed), () => run(player, wild, vivid, primal));
        }
    }

    static async Task ClosePortalInsideWildwoodAsync(Player player, Live live)
    {
        if (player.ReturnPortal is not { } portal || !live.Darkness.ContainsCell(portal.X, portal.Y))
            return;
        player.ReturnPortal = null;
        player.ReturnPortalTo = 0;
        if (!Current(player)) return;
        if (await Delivered(player, Send(player, InstanceMapDevice.Portals(0, [new(portal.Id, 0)]), "Wildwood close internal portal")))
            RemoveAfterDelay(player, portal.Id, 0.5, $"Wildwood remove internal portal 0x{portal.Id:x}");
    }

    public async Task OnDeath(PlayerDiedContext ctx)
    {
        var player = ctx.Player;
        await phenomena.OnPlayerDeathAsync(player);
        if (LiveOf(player) is { } live && IsInsideLocked(live, player))
            await ExitWildwoodAsync(player, live, dead: true, reason: "player died");
    }

    public async Task Leaving(Player player)
    {
        phenomena.OnPlayerLeaving(player);
        if (LiveOf(player) is { } live && IsInsideLocked(live, player))
            await ExitWildwoodAsync(player, live, dead: true, reason: "left instance");
    }

    // ---- Wisp Wallet Hooks for Phase 2 Shops (BuyAzmeriItems) -------------------------------------------------

    public (int Wild, int Vivid, int Primal) ReadWisps(Player player)
    {
        if (LiveOf(player) is not { } live || live.Sealed) return (0, 0, 0);
        return (live.Wisps[AzmeriRuleset.DustWild], live.Wisps[AzmeriRuleset.DustVivid], live.Wisps[AzmeriRuleset.DustPrimal]);
    }

    public bool TrySpendWisps(Player player, int dustType, int amount)
    {
        if (amount <= 0 || (uint)dustType >= AzmeriRuleset.DustTypeCount || LiveOf(player) is not { } live || live.Sealed)
            return false;
        lock (live.Wisps)
        {
            if (live.Sealed || live.Wisps[dustType] < amount) return false;
            live.Wisps[dustType] -= amount;
        }
        _ = live.BroadcastWalletAsync(player);
        return true;
    }
}
