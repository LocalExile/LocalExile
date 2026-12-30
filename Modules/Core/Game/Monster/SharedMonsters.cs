using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// The area's monsters are its own (InstanceWorld): every connection in it reads and hits the same objects on the area's
// clock, and every client is written the same records about them (AreaDelta). The area steps them once a frame (AI,
// collisions) through its view: the first connection of its frames still in it (AreaFrames.View). A client that comes
// later is given them where they are, with the life they have (JoinArea); whoever leaves takes nothing with them.
public static partial class Game
{
    // The instance's monster ids start here (InstanceWorld.NewMonsterId); below it are each client's own objects and the
    // players' minions.
    const uint SharedMonsterIds = 0x08000000;

    // Whether this connection's loops step the area's monsters now: outside any instance (a test's) its own; in an instance,
    // the area's view (the first connection of its frames still here). The walks are built for the view that steps them
    // (InstanceWorld.Runner): a new view rebuilds them with its collision. Without frames (before they start, in tests) the
    // view the walks were last built for steps them.
    public static bool IsMonsterRunner(Player player)
    {
        if (player.Instance is not { } instance) return true;
        var world = instance.World;
        if (player.Frames.View is { } view)
        {
            if (!ReferenceEquals(world.Runner, view))
                if (!ReferenceEquals(world.Runner, view)) StepForViewLocked(view, world);
            return ReferenceEquals(view, player);
        }
        return world.Runner is null || ReferenceEquals(world.Runner, player);
    }

    // Until the area's frames name a view, a connection that comes while no live one has the walks takes them.
    static void FirstViewLocked(Player player, InstanceWorld world)
    {
        if (player.Frames.View is null && !(world.Runner is { } r && !r.Closed && !r.LeavingArea && InGame.ContainsKey(r)))
            StepForViewLocked(player, world);
    }

    // At PopulateArea: this connection runs the monsters when nobody live does; true when the area's packs are still to
    // be placed (the first connection in, or one after a restart, from the instance's save).
    public static bool ClaimMonsterHost(Player player)
    {
        var world = player.Instance.World;
        FirstViewLocked(player, world);
        if (world.Populated)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} monsters: the instance's own ({world.MonsterOrigins.Count}), run by {CharacterName(world.Runner!)}");
            return false;
        }
        // Another connection is placing the packs now; one that died, was refused or left while it did left them to
        // whoever comes next (PopulateArea settles the claim, and the instance is not populated until then).
        if (world.Populating is { } other && !other.Closed && !other.LeavingArea && InGame.ContainsKey(other))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} monsters: {CharacterName(other)} is placing the instance's");
            return false;
        }
        world.Populating = player;
        return true;
    }

    // Under the instance's lock: the area's view changed, and this connection's loops step the monsters from now on (their
    // ailments and collisions). Their walks get its collision: the last view of the bodies went with it.
    static void StepForViewLocked(Player player, InstanceWorld world)
    {
        string remote = player.Connection.Remote;
        var old = world.Runner;
        world.Runner = player;
        if (ReferenceEquals(old, player)) return;
        if (old is null && !world.Populated) return;
        double now = AreaTime(player);
        int count = 0;
        foreach (var (id, m) in world.Area.Monsters.Concat(world.Area.DormantRoster).OrderBy(e => e.Key))
        {
            if (!world.MonsterOrigins.ContainsKey(id)) continue;
            bool completingTravel = MonsterSkills.CarryTravel(m);
            var previous = m.Walk;
            var stopped = previous.DisplacementAction is null ? MonsterSkills.TravelForFlinch(m) : null;
            var at = previous.Position(now);
            m.Walk = player.NewMonsterWalk(id, at.X, at.Y, m.Walk.Speed, Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, -1, 127),
                m.Rarity == MonsterRarity.Unique, m.Movement.ThroughBodies);
            // An admitted displacement already belongs to the instance. Keep its steps on the new runner's grid.
            // A landing can still be waiting for contact or the step pass after its scheduled arrival.
            if (previous.OrderBodies is null && (completingTravel
                || (previous.Slides || previous.ChargesThrough) && !previous.SettledSince(now)))
                m.Walk.Restore(previous.Save());
            // A collision can settle before the shooter's output. Carry only the stopped
            // order while that recovery is pending, without replaying its checked steps.
            else if (stopped is not null) m.Walk.RememberStoppedDisplacement(stopped.Action);
            (m.Aggro, m.Leg, m.LastTarget) = (m.TemporarilyAllied, null, null);
            if (MonsterBrains.Find(m) is { } brain) brain.Aggro = m.TemporarilyAllied;
            count++;
        }
        string from = old is not null ? $"{CharacterName(old)} left" : "instance resumed";
        Console.WriteLine($"[gateway] {remote} monsters: the area steps its {count} through {CharacterName(player)} now ({from})");
    }

    // At disconnect: release references from the kept instance's world and monsters to the departing player so the
    // session and its collision grid can be collected while the empty instance awaits reuse or expiry.
    internal static void ReleaseMonsterRunnerLocked(Player left)
    {
        if (left.Instance is not { } instance) return;
        var world = instance.World;
        if (ReferenceEquals(world.PausedBy, left)) world.PausedBy = null;
        if (ReferenceEquals(world.Populating, left)) world.Populating = null;
        var area = left.Frames.Area ?? world.Area;
        if (area is not null)
        {
            foreach (var (_, m) in area.Monsters.Concat(area.DormantRoster))
            {
                if (ReferenceEquals(m.Target, left)) m.Target = null;
                if (MonsterBrains.Find(m) is { } brain && ReferenceEquals(brain.Target, left)) brain.Target = null;
            }
            DepravedTrinity.ReleaseHeldBodies(instance, left, AreaTime(left));
        }
        var next = left.Frames.Players().FirstOrDefault(p => !ReferenceEquals(p, left) && !p.Closed && !p.LeavingArea);
        if (next is not null)
        {
            if (ReferenceEquals(world.Runner, left))
                StepForViewLocked(next, world);
            return;
        }
        world.Runner = null;
        if (area is null) return;
        double now = AreaTime(left);
        foreach (var (_, m) in area.Monsters.Concat(area.DormantRoster))
        {
            var at = GroundedMonsterCell(m, m.Walk.Position(now));
            m.Walk = new(at.X, at.Y, Math.Max(1, m.Walk.Speed), static (_, _) => false, 1, 1);
            (m.Aggro, m.Leg, m.LastTarget, m.Target) = (m.TemporarilyAllied, null, null, null);
            if (MonsterBrains.Find(m) is { } brain) { brain.Aggro = m.TemporarilyAllied; brain.Target = null; }
        }
    }

    // Under the instance's lock, in this connection's AI pass: whether it acts for the monster now. A monster with no
    // live target takes this player when in its reach; another player's takes this one only when nearer by
    // TargetMargin and in its reach, so it does not flip between two standing side by side. A dead, gone or other-area
    // target leaves it to whoever is near.
    public static bool MonsterTargetsLocked(Player player, uint id, SpawnedMonster m, (int X, int Y) at, double d, double now) =>
        MonsterTargetsLocked(player, id, m, at, d, now, m.Aggro ? 1 : PlayerNoticeRangeFactor(player, now));

    static bool MonsterTargetsLocked(Player player, uint id, SpawnedMonster m, (int X, int Y) at, double d,
        double now, double playerNoticeFactor) =>
        m.CanFight(player) && DefaultTargetSelector.Evaluate(new(player, id, m, at, d, now, playerNoticeFactor)) == TargetDecision.Accept;

    internal const double TargetMargin = 15;

    // Whether a monster's target still counts: a live player of this connection's instance, in the area.
    static bool TargetLive(Player? t, Player player) =>
        t is not null && !t.Closed && !t.LeavingArea && t.PlayerLife > 0 && ReferenceEquals(t.Instance, player.Instance);

    // At disconnect: this player's minions leave the instance with them.
    public static void RemoveLeavingMinionsLocked(Player left)
    {
        ClearSpectreOnslaught(left);
        ClearLeavingFallenSpectreVisualsLocked(left);
        foreach (uint id in left.MinionOrigins.Keys)
        {
            if (OwnedFighter(left, id) is { } fighter)
            {
                ClearItemHarbingerLocked(left, fighter);
                ClearEffigyHexesLocked(fighter, AreaTime(left));
                ClearSkitterAuraLocked(left, fighter, AreaTime(left));
                ClearSpectreSpecialAuras(left, fighter);
                ClearSharedMinionAuras(left, id);
            }
            left.Instance.World.Area.Monsters.Remove(id);
        }
    }


    // The area's wake zone and relevance bubble align to the client's 23-cell tile grid (retail 3.30 capture):
    // a 15×15-tile wake square (Chebyshev tile distance <= 7) and a 21×21-tile relevance bubble (<= 10).
    // One threshold both ways: no hysteresis band. Asleep, a live monster's walk stands and the AI gives it no order.
    // Players far apart each keep their own surroundings awake.
    public const int TileSize = 23;
    public const int WakeZoneTileRadius = 7;
    public const int RelevanceTileRadius = 10;
    const int WakeZoneHalfSide = WakeZoneTileRadius * TileSize + (TileSize - 1);
    // The Euclid reach of the 15×15-tile square's farthest corner (ceil(8 * 23 * sqrt(2))): the radius a grid query
    // needs to cover every monster the square wakes.
    const int WakeZoneCorner = 261;

    static int TileOf(int cell) => cell >= 0 ? cell / TileSize : (cell - TileSize + 1) / TileSize;

    /// <summary>Chebyshev distance between two grid cells measured in 23-cell terrain tiles.</summary>
    public static int TileDistance((int X, int Y) a, (int X, int Y) b) =>
        Math.Max(Math.Abs(TileOf(a.X) - TileOf(b.X)), Math.Abs(TileOf(a.Y) - TileOf(b.Y)));

    /// <summary>Whether a monster or corpse at <paramref name="at"/> is in the 15×15-tile wake zone of the player at
    /// <paramref name="player"/>: Chebyshev tile distance &lt;= 7.</summary>
    public static bool InWakeZone((int X, int Y) at, (int X, int Y) player) =>
        TileDistance(at, player) <= WakeZoneTileRadius;

    internal static void StepAreaWake(Player view)
    {
        double now = AreaTime(view);
        var framePlayers = view.Frames.Players();
        if (framePlayers.Length == 0) return;
        Span<(uint Id, int X, int Y)> positions = framePlayers.Length <= 16
            ? stackalloc (uint, int, int)[framePlayers.Length]
            : new (uint Id, int X, int Y)[framePlayers.Length];
        int count = 0;
        for (int i = 0; i < framePlayers.Length; i++)
        {
            var p = framePlayers[i];
            if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent)
            {
                var at = p.Walk.Position(now);
                positions[count++] = (p.Id, at.X, at.Y);
                StepGroundView(p, at);
            }
        }
        if (count == 0) return;
        StepAreaWake(view, positions[..count], now);
    }

    internal static void StepAreaWake(Player view, (int X, int Y)[] players, double now)
    {
        var withIds = new (uint Id, int X, int Y)[players.Length];
        for (int i = 0; i < players.Length; i++) withIds[i] = (view.Id, players[i].X, players[i].Y);
        StepAreaWake(view, withIds.AsSpan(), now);
    }

    static void StepAreaWake(Player view, ReadOnlySpan<(uint Id, int X, int Y)> players, double now)
    {
        if (players.IsEmpty) return;
        var area = view.Area;
        foreach (var (id, m) in area.Monsters) StepMonsterWake(view, area, id, m, players, now);
        if (area.DormantRoster.Count > 0)
            foreach (var (id, m) in area.DormantRoster) StepMonsterWake(view, area, id, m, players, now);
    }

    static void StepMonsterWake(Player view, GameArea area, uint id, SpawnedMonster m, ReadOnlySpan<(uint Id, int X, int Y)> players, double now)
    {
        if (m.OwnerId is not null || m.WorldHidden || m.CorpseConsumed || m.Ailments.Shattered) return;
        // Corpses join the wake zone too: the official wakes and sleeps them like live monsters, but they get
        // only the enter / leave messages -- no walk to stop, no AI to clear, no teleport back (a corpse stands
        // where it died). Consumed or shattered corpses were already removed from the client (0x2bd / shatter)
        // and stay skipped.
        bool corpse = m.Dead || m.Life <= 0;
        var at = m.Walk.Position(now);
        int nearest = int.MaxValue;
        uint orderKey = view.Id;
        for (int i = 0; i < players.Length; i++)
        {
            int dist = TileDistance(at, (players[i].X, players[i].Y));
            if (dist < nearest)
            {
                nearest = dist;
                orderKey = players[i].Id;
            }
        }
        if (!m.Asleep && nearest > WakeZoneTileRadius)
        {
            m.Asleep = true;
            NotifyConduitTargetChanged(m, now);
            area.NoteMonsterMotion();
            area.Zones.NoteMoved(at.X, at.Y, Math.Max(m.StopRange, LivingCollision.Size(m)));
            EquipmentStancesShown(view).Remove(id);
            if (!corpse)
            {
                InterruptMonsterWalk(m, now, stopImmediately: true);
                m.Leg = null;
                m.ClientChase = null;
                m.LastTarget = null;
                m.ActionGeneration++;
                CancelMonsterAction(area, m);
            }
            area.Delta.Add(id, InstanceProtocol.LeaveWakeZone(id, InstanceProtocol.WorldOrderEnd, 0),
                $"0x01aa monster 0x{id:x} leaves the area's wake zone");
        }
        else if (m.Asleep && nearest <= WakeZoneTileRadius)
        {
            m.Asleep = false;
            area.NoteMonsterMotion();
            area.Zones.NoteMoved(at.X, at.Y, Math.Max(m.StopRange, LivingCollision.Size(m)));
            MonsterBrains.Wake(m, now);
            // The waking player owns the enter transition's order key (retail: local player id, checkpoint 0).
            area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id, orderKey),
                $"0x01a9 monster 0x{id:x} enters the area's wake zone");
            if (!corpse)
            {
                if (EquipmentStancesShown(view).Add(id)
                    && view.Instance.World.MonsterOrigins.GetValueOrDefault(id) is { } origin
                    && InstanceEntities.MonsterEquipmentUpdate(id, origin.Object) is { } equipStance)
                    area.Delta.Add(id, equipStance);
                if (Arakaali.StanceUpdateLocked(view, id, now) is { } stance) area.Delta.Add(id, stance);
            }
        }
    }

    /// <summary>Whether a spot is out of every player's wake zone (a monster created there is created asleep).</summary>
    static bool FarFromPlayers(Player player, (int X, int Y) at)
    {
        double now = AreaTime(player);
        foreach (var p in player.Frames.Players())
            if (!p.Closed && !p.LeavingArea && InWakeZone(at, p.Walk.Position(now))) return false;
        return !InWakeZone(at, player.Walk.Position(now));
    }

    /// <summary>Whether the monster is in the area: then every client has it (its create went to all of them).</summary>
    public static bool MonsterShown(Player player, uint id) => player.Area.Monsters.ContainsKey(id) || player.Area.DormantRoster.ContainsKey(id);

    /// <summary>Whether the monster is out of every player's wake zone (StepAreaWake).</summary>
    public static bool MonsterAsleep(Player player, uint id) => player.Area.Monsters.GetValueOrDefault(id)?.Asleep == true;

    /// <summary>Whether a minion may pick this monster as its target: a living hostile one that can be damaged, is awake and
    /// is not held by a script. BusyUntil is not asked, so a monster lurking until it rises (hitting it makes it rise) or
    /// winding up a skill is a target; one a script holds forever (ScriptHeld while BusyUntil is infinite) is not.</summary>
    public static bool MinionMayTarget(SpawnedMonster m) =>
        m is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
        && m.Effects[Stat.BaseCannotBeDamaged] == 0
        && !(m.ScriptHeld && double.IsPositiveInfinity(m.BusyUntil));

    // What the area has shown every client once: bosses' life bars and scene objects (by object id).
    sealed class AreaShown
    {
        public readonly HashSet<uint> BossBars = [], Scenes = [], Stances = [], EquipmentStances = [];
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, AreaShown> Shown = new();
    /// <summary>The bosses whose life bar the area's clients were shown.</summary>
    public static HashSet<uint> BossBars(Player player) => Shown.GetOrCreateValue(player.Area).BossBars;
    /// <summary>The bosses whose second stance the area's clients were shown (Arakaali).</summary>
    public static HashSet<uint> StancesShown(Player player) => Shown.GetOrCreateValue(player.Area).Stances;
    /// <summary>The monsters whose initial weapon stance (0x02bc Inventories) has been sent once awake.</summary>
    static HashSet<uint> EquipmentStancesShown(Player player) => Shown.GetOrCreateValue(player.Area).EquipmentStances;
    /// <summary>The scene objects the area's clients were given.</summary>
    public static HashSet<uint> Scenes(Player player) => Shown.GetOrCreateValue(player.Area).Scenes;

    // The Gateway's join hand-over is the loaded rules': set when they load and taken back when they unload. So is the
    // failed-transfer hand-over (GameEvents.TransferResolved: a refused move leaves the player in the area it left).
    static readonly Action<Player> Join = JoinArea;
    static readonly Func<Player, byte, IReadOnlyList<(ushort Row, byte Level)>> PreloadTypes = InitialMonsterTypes;
    static readonly Func<Player, byte, (IReadOnlyList<uint> ObjectTypes, IReadOnlyList<ushort> Mods)> PreloadArea = BuildAreaPreloads;
    static readonly Func<Player, IReadOnlyList<(ushort Row, byte Slot, float Seconds)>> EnvOverrides = AreaEnvironments.SnapshotOverrides;
    static readonly Func<Player, PendingTransfer, ControlResponse, Task> Returning =
        (player, _, answer) => { if (!answer.Ok) ReturnToArea(player); return Task.CompletedTask; };
    public static IDisposable InstallJoining()
    {
        Volatile.Write(ref Program.Joining, Join);
        Volatile.Write(ref Program.PreloadMonsterTypes, PreloadTypes);
        Volatile.Write(ref Program.AreaPreloads, PreloadArea);
        Volatile.Write(ref Program.AreaEnvironmentOverrides, EnvOverrides);
        Volatile.Write(ref AreaLife.ReservedMana, ReservedManaOf);
        Volatile.Write(ref PetrifiedBlood.CeilingPctOf, RecoveryCeilingPctOf);
        Volatile.Write(ref AreaStats.Written, RelayWalk);
        // The module's own id (Modules/Core/Game/module.json), so the host's release of the module takes this too.
        return new JoiningRelease(GameEvents.TransferResolved.Add("Game", Returning));
    }
    static readonly Func<Player, uint> ReservedManaOf = p => (uint)ReservedMana(p);
    static readonly Func<Player, int> RecoveryCeilingPctOf = p => PetrifiedBlood.RecoveryCeilingPct(CharacterPlayerStats(p));
    static readonly Action<GameArea, uint, IReadOnlyList<(uint Key, int Value)>> RelayWalk = RelayWalkForStats;
    sealed class JoiningRelease(IDisposable returning) : IDisposable
    {
        public void Dispose()
        {
            Interlocked.CompareExchange(ref Program.Joining, null, Join);
            Interlocked.CompareExchange(ref Program.PreloadMonsterTypes, null, PreloadTypes);
            Interlocked.CompareExchange(ref Program.AreaPreloads, null, PreloadArea);
            Interlocked.CompareExchange(ref Program.AreaEnvironmentOverrides, null, EnvOverrides);
            Interlocked.CompareExchange(ref AreaLife.ReservedMana, null, ReservedManaOf);
            Interlocked.CompareExchange(ref PetrifiedBlood.CeilingPctOf, null, RecoveryCeilingPctOf);
            Interlocked.CompareExchange(ref AreaStats.Written, null, RelayWalk);
            returning.Dispose();
        }
    }

    sealed record ArchnemesisCache(object CacheKey, (ushort Hash16, int Level)[] Entries);
    static volatile ArchnemesisCache? _archnemesisCache;

    static (ushort Hash16, int Level)[] GetSpawnableArchnemesisMods()
    {
        if (!ClientTables.Has("ArchnemesisMods") || !ClientTables.Has("Mods")) return [];
        object key = ClientTables.CacheKey;
        if (_archnemesisCache is { } cached && ReferenceEquals(cached.CacheKey, key)) return cached.Entries;
        var mods = ClientTables.Table("Mods");
        var seen = new HashSet<ushort>();
        var list = new List<(ushort Hash16, int Level)>();
        foreach (var row in ClientTables.Table("ArchnemesisMods"))
        {
            int modRow = row.IntOrNull("Mod") ?? -1;
            if (modRow < 0 || modRow >= mods.Count) continue;
            var mod = mods[modRow];
            if (mod.Int("Domain") != 3) continue;
            int genType = mod.Int("GenerationType");
            if (genType is not (1 or 2)) continue;
            if (!mod.Ints("SpawnWeight_Values").Any(w => w > 0)) continue;
            ushort hash16 = (ushort)mod.Int("HASH16");
            if (seen.Add(hash16)) list.Add((hash16, mod.Int("Level")));
        }
        list.Sort((a, b) => a.Hash16.CompareTo(b.Hash16));
        var entries = list.ToArray();
        _archnemesisCache = new(key, entries);
        return entries;
    }

    static (IReadOnlyList<uint> ObjectTypes, IReadOnlyList<ushort> Mods) BuildAreaPreloads(Player player, byte areaLevel)
    {
        var objects = new List<uint>();
        var seen = new HashSet<uint>();
        void AddPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            uint h = InstanceEntities.ObjectTypeHash(path);
            if (h != 0 && seen.Add(h)) objects.Add(h);
        }
        AddPath(SkillsFor(player).ClassFor(GameEvents.RefreshPlayerVisualClassRow(player)).ObjectType);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                if (!peer.Closed && !peer.LeavingArea)
                    AddPath(VisualClassFor(peer).ObjectType);
        foreach (var (_, transition) in player.Layout.AreaTransitions) AddPath(transition.Type);
        foreach (var (_, effect) in player.Layout.Effects) AddPath(effect.Type);
        if (player.Layout.Waypoint is { } waypoint) AddPath(waypoint.Type);
        if (player.Layout.Id == WaypointCatalog.MenagerieHub)
        {
            AddPath("Metadata/Terrain/Leagues/Bestiary/Objects/ArenaGate");
            AddPath("Metadata/Terrain/Leagues/Bestiary/Objects/ArenaSpawnerGate");
        }
        bool town = InTown(player);
        bool hideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        if (!town) AddPath(MapPortalObject.MetadataPath);
        if (!town && !hideout)
        {
            AddPath(WorldItemObject.MetadataPath);
            AddPath(EffectObject.TypePath);
        }
        if (town || hideout) return (objects, []);
        int effectiveLevel = areaLevel > 0 ? areaLevel
            : MapRunOf(player) is { Area.Level: > 0 } run ? run.Area.Level
            : Math.Max(1, InstancePacks(player)?.AreaLevel ?? 1);
        var allMods = GetSpawnableArchnemesisMods();
        var mods = new List<ushort>(allMods.Length);
        for (int i = 0; i < allMods.Length; i++)
            if (allMods[i].Level <= effectiveLevel) mods.Add(allMods[i].Hash16);
        return (objects, mods);
    }

    static IReadOnlyList<(ushort Row, byte Level)> InitialMonsterTypes(Player player, byte areaLevel)
    {
        if (Environment.GetEnvironmentVariable("Game_MONSTERS") == "0" || Monsters.Error is not null) return [];
        var seen = new HashSet<(ushort Row, byte Level)>();
        var list = new List<(ushort Row, byte Level)>();
        void AddRow(int row, byte lvl)
        {
            if (row is < 0 or > ushort.MaxValue) return;
            if (Monsters.Find(row) is not { Supported: true }) return;
            var entry = ((ushort)row, lvl);
            if (seen.Add(entry)) list.Add(entry);
        }
        if (player.Instance?.Monsters is { Count: > 0 } saved)
        {
            foreach (var s in saved) AddRow(s.Variety, s.Level);
            return list;
        }
        if (InstancePacks(player) is not { } packs) return list;
        int resolved = areaLevel > 0 ? areaLevel : packs.AreaLevel;
        if (MapRunOf(player) is { Area.Level: > 0 } run) resolved = run.Area.Level;
        else if (LabyrinthDay.LevelOf(player.Layout.Id, player.Seed) is > 0 and var labLevel) resolved = labLevel;
        byte level = (byte)Math.Clamp(resolved, 1, 100);
        foreach (var (pack, _) in packs.Scattered)
            foreach (var e in pack.Entries) AddRow(e.Variety, level);
        foreach (var (pack, _) in packs.Pool)
            foreach (var e in pack.Entries) AddRow(e.Variety, level);
        foreach (var pack in packs.Named.Values)
            foreach (var e in pack.Entries) AddRow(e.Variety, level);
        foreach (int boss in packs.Bosses) AddRow(boss, level);
        return list;
    }

    // A connection's first frame in the area (Program.Joining): what its client is missing of the area goes in the
    // area's frame for it alone (the area's monster types, its monsters and minions where they are, the other players),
    // and its player for everyone else.
    static void JoinArea(Player player)
    {
        // The first broadcast may drain while entry is still waiting on AreaGenerated. A later
        // joiner needs the same player in the roster by the time that broadcast goes out.
        if (!CurrentGameWork || player.Instance is null || player.Instance.Presence.BeginWorldEntry(player) is not { } peers) return;
        var area = player.Area;
        var world = player.Instance.World;
        double now = AreaTime(player);
        List<(ushort Row, byte Level)>? missing = null;
        lock (area.MonsterTypes)
        {
            foreach (var t in area.MonsterTypes)
                if (player.Connection.SentMonsterTypes.TryAdd(((ushort)t.Row, t.Level), 0))
                    (missing ??= []).Add(((ushort)t.Row, t.Level));
        }
        if (missing is { Count: > 0 })
            area.Delta.Add(0, InstanceEntities.MonsterTypes(missing, preload: 0),
                $"0x0020 the area's {missing.Count} monster type(s)", AreaDelta.Kind.Message, only: player);
        foreach (var (id, m) in area.Monsters.Concat(area.DormantRoster).OrderBy(e => e.Key))
        {
            if (player.Connection.WorldOutput.HasDirect(id) || area.Delta.HasCreateFor(id, player)) continue;
            bool corpse = (m.Dead || m.Life == 0) && m.CreatedAsCorpse && !m.CorpseConsumed;
            bool scriptedZeroLife = !m.Dead && m.Life == 0 && m.Scripted;
            if (!m.WorldHidden && ((!m.Dead && m.Life > 0) || corpse || scriptedZeroLife) && m.OwnerId != player.Id)
                AddMonsterCreate(player, id, m, now, only: player);
        }
        foreach (var peer in peers) ReplayPeer(player, peer, now);
        var selfAt = player.Walk.Position(now);
        ShowPlayer(player, peers, now,
            $"0x02bb create peer player 0x{player.Id:x} ({CharacterName(player)}) at ({selfAt.X}, {selfAt.Y})");
        // The area's objects as the others have them, then what the area's entities have now: their buffs and the stats
        // written since their creates.
        area.Objects.Join(player);
        area.Buffs.Join(player);
        area.Stats.Join(player);
        // A continuing Writ cast needs the actor and ArenaMiddle on the returning client first.
        MavenArena.Of(player)?.ReplayCast(player);
    }

    static void ReplayPeer(Player viewer, Player peer, double now)
    {
        var stay = peer.Registration;
        if (!peer.Connection.PlayerSent || !peer.CanPublishToArea || peer.PeerTemplate is null) return;
        bool local = ReferenceEquals(peer.Area, viewer.Area);
        // Same-world entrants broadcast their own create in their first frame.
        if (local ? viewer.Frames.WaitingFirstFrame(peer)
            : !viewer.Area.Delta.TryIntroducePeer(viewer, peer.Id, stay)) return;
        var at = peer.Walk.Position(now);
        foreach (var (bytes, kind) in PlayerCreate(peer, viewer, now))
            viewer.Area.Delta.Add(peer.Id, bytes,
                kind == AreaDelta.Kind.Create ? $"0x02bb create peer player 0x{peer.Id:x} ({CharacterName(peer)}) at ({at.X}, {at.Y})" : null,
                kind, only: viewer);
        if (local) peer.ProjectileRuntime?.ReplaySuppressedStormOrbsTo(viewer);
    }

    // The instance's players whose area is not this one: an SSF town's solo worlds share the instance's presence (chat,
    // party, friends) while their world state stays apart (InstanceStore.Enter), so their clients are in another area's
    // frames and are written there.
    static Player[] OtherWorlds(Player player) => player.Instance is null ? []
        : [.. player.Instance.PlayersExcept(player.Id).Where(o => !ReferenceEquals(o.Area, player.Area))];

    // A player's object as every other client of the instance is shown it: this area's clients in its frame (all but
    // its own), and an SSF town's other solo worlds in theirs.
    static void ShowPlayer(Player player, Player[] peers, double now, string log)
    {
        if (player.PeerTemplate is null) return;
        var records = PlayerCreate(player, player, now).ToArray();
        foreach (var (bytes, kind) in records)
            player.Area.Delta.Add(player.Id, bytes, kind == AreaDelta.Kind.Create ? log : null, kind, except: player);
        player.Area.Buffs.AfterPlayerCreate(player);
        foreach (var other in peers)
        {
            if (ReferenceEquals(other.Area, player.Area)) continue;
            var source = player.Registration;
            var recipient = other.Registration;
            _ = other.Frames.Run(() =>
            {
                if (player.Registration != source || other.Registration != recipient
                    || !player.CanPublishToArea || !other.CanPublishToArea || !other.Area.Owned
                    || !other.Area.Delta.TryIntroducePeer(other, player.Id, source)) return;
                foreach (var (bytes, kind) in records)
                    other.Area.Delta.Add(player.Id, bytes, kind == AreaDelta.Kind.Create ? log : null, kind, only: other);
            });
        }
    }

    // A monster's create and what goes with it (awake, its stance, its walk; its buffs: AreaBuffs.Join), as the area
    // has it now: for a joining client (only), for every client when a hidden monster shows itself again, or for all
    // but one (a player whose minions came back with it after a failed area change).
    static void AddMonsterCreate(Player player, uint id, SpawnedMonster m, double now, Player? only = null, Player? except = null)
    {
        var area = player.Area;
        // Followers travel with their player, but have no summoned-minion OwnerId. Replay the full create
        // from that player's origins so a late joiner sees the same body, equipment and skills.
        SharedMonsterOrigin? o;
        if (m.IsAlliedCompanion)
        {
            o = null;
            foreach (var member in player.Instance.InGamePlayers())
                if (ReferenceEquals(member.Instance, player.Instance) && member.MinionOrigins.TryGetValue(id, out o))
                {
                    if (ReferenceEquals(member, only)) return;
                    break;
                }
        }
        else
            o = player.Instance.World.MonsterOrigins.GetValueOrDefault(id)
                ?? (m.OwnerId is uint owner && player.Frames.Players().FirstOrDefault(p => p.Id == owner) is { } master
                    ? master.MinionOrigins.GetValueOrDefault(id) : null);
        if (o is null) return;
        bool dormant = area.DormantRoster.ContainsKey(id);
        bool corpse = (m.Dead || m.Life == 0) && m.CreatedAsCorpse && !m.CorpseConsumed;
        bool scriptedZeroLife = !m.Dead && m.Life == 0 && m.Scripted;
        bool zeroLifeReplay = corpse || scriptedZeroLife;
        var at = m.Walk.Position(now);
        var shown = o.Object with
        {
            GridX = at.X,
            GridY = at.Y,
            Life = zeroLifeReplay ? 1u : m.Life,
            EnergyShield = zeroLifeReplay ? 0u : MonsterEnergyShieldOf(m) is { Max: > 0 } es ? es.Current : o.Object.EnergyShield,
            Team = m.TemporarilyAllied ? (ushort)0 : o.Object.Team,
            ObjectFlags = m.Asleep ? (byte)(o.Object.ObjectFlags & ~0x02) : (byte)(o.Object.ObjectFlags | 0x02),
            // Carry the current StateMachine state: a boss re-shown after SetWorldHidden(true) (e.g. the Exarch's
            // Rolling Meteor phase) must be re-created with boss_life_bar/aggro still set, or its health bar never
            // returns.
            StateMachine = m.States ?? o.Object.StateMachine,
        };
        // One that has risen meanwhile is created risen (targetable), not in the wait it was placed in.
        if (!zeroLifeReplay && !dormant && m.Variety is { } v && Emerges.Kind(v, m.Rarity) != EmergeKind.None
            && !MonsterEmerge.Waiting(player, id) && shown.TransitionState != MonsterEmerge.RisenState(v)
            && v.ComponentsOrBase.Contains("Transitionable"))
            shown = shown with { TransitionState = MonsterEmerge.RisenState(v) };
        var create = InstanceEntities.CreateObject(id, o.Type, shown.Blob());
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(create.AsSpan(6), uint.MaxValue);
        area.Delta.Add(id, create, $"0x02bb monster 0x{id:x} where the area has it", AreaDelta.Kind.Create, only: only, except: except);
        if (zeroLifeReplay) area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, 0), null, only: only, except: except);
        else if (m.LifeReservedPct > 0 && !m.Dead)
            area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, m.Life, 0, AreaLife.LifePool,
                u2a: (ushort)(Math.Clamp(m.LifeReservedPct, 0, 100) * 100),
                u2c: InstanceProtocol.LifeReasonClamp, orderKey: uint.MaxValue), null, only: only, except: except);
        if (!m.Asleep && InstanceEntities.MonsterEquipmentUpdate(id, shown) is { } stance) area.Delta.Add(id, stance, null, only: only, except: except);
        if (m.OwnerId is uint ownerId && player.Frames.Players().FirstOrDefault(p => p.Id == ownerId) is { } ownerPlayer
            && MirageWarriorPeerDisplay(ownerPlayer, id, id) is { } warriorDisplay)
            area.Delta.Add(id, warriorDisplay, null, only: only, except: except);
        SettleBleeding(m, now);
        var to = m.Walk.Destination;
        // Even a stationary create may be waiting on a travel recovery during reload.
        if (!dormant && (only is null || !MonsterSkills.ReplayTravel(m, only, at)) && to != at)
            area.Delta.Add(id, InstanceProtocol.ActionStarted(id, at.X, at.Y, to.X, to.Y, 0x2909, 0xffff, 0x0408), null, only: only, except: except);
    }

    /// <summary>Updates <see cref="SpawnedMonster.WorldHidden"/> and notifies the monster's area so cached
    /// blocker/walker frames re-sample without converting the public field into a property.</summary>
    internal static void SetWorldHiddenField(SpawnedMonster m, bool hidden)
    {
        if (m.WorldHidden == hidden) return;
        m.WorldHidden = hidden;
        if (m.ActiveArea is { } area)
        {
            if (hidden) NotifyConduitTargetChanged(m, area.Time);
            area.NoteMonsterMotion();
            area.Zones.Invalidate();
        }
    }

    /// <summary>A monster hidden from the world (SpawnedMonster.WorldHidden) leaves every client, and comes back to all of
    /// them where it is when it shows itself again.</summary>
    public static async Task SetWorldHidden(Player player, uint id, SpawnedMonster m, bool hidden)
    {
        if (m.WorldHidden == hidden) return;
        m.WorldHidden = hidden;
        if (hidden) NotifyConduitTargetChanged(m, AreaTime(player));
        player.Area.NoteMonsterMotion();
        player.Area.Zones.Invalidate();
        if (m.ActiveArea is { } active && !ReferenceEquals(active, player.Area))
        {
            active.NoteMonsterMotion();
            active.Zones.Invalidate();
        }
        if (hidden) await SendWorldRemoval(player, id, $"monster 0x{id:x} hidden from the world");
        else if (player.Area.Owned) AddMonsterCreate(player, id, m, AreaTime(player));
    }

    // Stats.dat use_town_stance (row 21140; a stat key is its row + 1).
    const uint TownStanceStat = 21141;

    // A player's object as another client gets it: created where it stands, awake, in its equipment's stance (the client
    // picks it only when the equipment changes, 0x141e9da30). The beach wake-up is the owner's alone.
    static IEnumerable<(byte[] Bytes, AreaDelta.Kind Kind)> PlayerCreate(Player shown, Player viewer, double now)
    {
        var at = shown.Walk.Position(now);
        var playerObject = shown.PeerTemplate! with { GridX = at.X, GridY = at.Y, Life = shown.PlayerLife,
            Skills = shown.PeerTemplate!.Skills?.Where(s => s.Id != TutorialObjects.WashedUpSkillId).ToList(),
            QuestFlags = [], LeagueQuestFlags = [], WashedUp = false, Rotation = 0, ObjectFlags = 0x02 };
        // In a town another player stands and walks in the town stance (Stats.dat use_town_stance).
        if (InTown(viewer))
            playerObject = playerObject with { Stats = [.. (playerObject.Stats ?? []).Where(s => s.Key != TownStanceStat), (TownStanceStat, 1)] };
        var create = InstanceEntities.CreateObject(shown.Id, shown.PeerType, playerObject.Blob());
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(create.AsSpan(6), uint.MaxValue);
        yield return (create, AreaDelta.Kind.Create);
        yield return (InstanceEntities.PlayerEquipmentUpdate(shown.Id, playerObject.Equipped ?? []), AreaDelta.Kind.World);
    }

    // A player leaves the area: the others' clients take its object and its minions away.
    internal static void LeaveArea(Player player)
    {
        if (player.Instance is null) return;
        foreach (var other in player.Instance.PlayersExcept(player.Id))
            if (ReferenceEquals(other.Area, player.Area))
                other.ProjectileRuntime?.PruneSuppressedStormOrbViewer(player);
        if (!player.Area.Owned) return;
        var remove = InstanceProtocol.RemoveObject(player.Id);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(remove.AsSpan(6), uint.MaxValue);
        // A Remove also drops the entity's buffs, stats and life. A successor may already own them.
        string log = $"0x02bd player 0x{player.Id:x} {CharacterName(player)} leaves the area";
        player.Area.Delta.RemovePlayer(player, remove, log);
        // An SSF town's other solo worlds, in their own frames: they were shown the player when it came, so they take it away.
        var departing = player.Registration.Entity;
        foreach (var other in OtherWorlds(player))
        {
            var recipient = other.Registration;
            _ = other.Frames.Run(() =>
            {
                if (other.Registration != recipient || !other.CanPublishToArea || !other.Area.Owned) return;
                other.Area.Delta.RemovePeer(other, player.Id, departing, log);
            });
        }
        foreach (uint id in player.MinionOrigins.Keys)
        {
            var gone = InstanceProtocol.RemoveObject(id);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(gone.AsSpan(6), uint.MaxValue);
            player.Area.Delta.Add(id, gone, null, AreaDelta.Kind.Remove, except: player);
            // A body waiting to go has been taken away just now (the area's frame, as the minion tick's own removal).
            using (ProjectileMutation(player, advance: false))
                if (player.Minions.Bodies.RemoveAll(b => b.Id == id) > 0)
                {
                    player.Area.Monsters.Remove(id);
                    player.MinionOrigins.TryRemove(id, out _);
                }
        }
    }

    /// <summary>A failed area change: the player is still here, so the others' clients are given its object and its
    /// minions again. LeaveArea took them away when the change began and TryBeginAreaChange took the player out of the
    /// instance's presence; the client cancelled the change (0x02b5) and plays on in this area. Called from the area's
    /// frame, after the player is no longer leaving.</summary>
    public static void ReturnToArea(Player player)
    {
        if (player.Instance is null || !player.Area.Owned || player.Instance.Presence.BeginWorldEntry(player) is not { } peers) return;
        double now = AreaTime(player);
        player.Area.Delta.ReconcilePeers(player, peers);
        foreach (var peer in peers)
            if (!ReferenceEquals(peer.Area, player.Area)) ReplayPeer(player, peer, now);
        ShowPlayer(player, peers, now, $"0x02bb create peer player 0x{player.Id:x} ({CharacterName(player)}) again after a failed area change");
        foreach (uint id in player.MinionOrigins.Keys)
        {
            if (!player.Area.Monsters.TryGetValue(id, out var m) || m.WorldHidden) continue;
            bool corpse = (m.Dead || m.Life == 0) && m.CreatedAsCorpse && !m.CorpseConsumed;
            if ((!m.Dead && m.Life > 0) || corpse) AddMonsterCreate(player, id, m, now, except: player);
        }
        foreach (var other in player.Instance.PlayersExcept(player.Id))
            if (ReferenceEquals(other.Area, player.Area) && !other.Closed && !other.LeavingArea)
                other.ProjectileRuntime?.ReplaySuppressedStormOrbsTo(player);
    }

    /// <summary>A new monster type in the area (S->C 0x20 registers "Id@level"; a create of that type needs it first):
    /// every client of the area is told once, and a client not in the area's frames yet is told now.</summary>
    static async Task RegisterMonsterType(Player player, ushort row, byte level, string? log)
    {
        bool added;
        lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((row, level));
        if (!added) return;
        var bytes = InstanceEntities.MonsterTypes([(row, level)], preload: 0);
        bool direct = !player.Connection.WorldOutput.Started;
        if (player.Area.Owned) player.Area.Delta.Add(0, bytes, log, AreaDelta.Kind.Message, except: direct ? player : null);
        // Direct writes encrypt in place. The area keeps its plaintext for other clients.
        if (direct)
        {
            player.Connection.SentMonsterTypes.TryAdd((row, level), 0);
            await Send(player, bytes.ToArray(), log);
        }
    }
}
