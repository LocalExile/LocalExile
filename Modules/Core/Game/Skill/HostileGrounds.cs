using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// Grounds a monster's skill leaves where the player can stand in them (burning ground from a Fire Trap, Caustic Arrow's
/// caustic ground, Desecrate's, Toxic Rain's), for any monster and skill: a GroundEffectTypes kind (Fire, CausticCloud,
/// Desecration...) drawn as a <see cref="GroundEffectObject"/> with one of the kind's GroundEffects rows, and the kind's
/// buff (GroundEffectTypes BuffDefinition1: ground_fire_burn, caustic_cloud, ground_desecration) held on the player while
/// they stand in it, with the stats the skill gives the ground (its <c>base_{type}_damage_taken_per_minute</c>: the
/// skill's <c>base_{type}_damage_to_deal_per_minute</c>). The degeneration and the look are the player's debuffs'
/// (Game.PlayerDebuffs). Grounds of one kind do not add up: the player has the strongest of those they stand in.
/// Grounds normally outlive their owners. Attached effects follow their living source and end when it leaves.
/// </summary>
public static partial class Game
{
    /// <summary>A ground kind as drawn: the buff it keeps on whoever stands in it, its GroundEffects row and art, and the
    /// radius (world units) the art is drawn for (GroundEffects __col4, as FlaskGrounds reads it).</summary>
    public sealed record GroundKind(string Type, ushort BuffRow, ushort ArtRow, string Art, double ArtRadius,
        bool UseEffectObject = false)
    {
        /// <summary>The radius the art is drawn for, in cells.</summary>
        public double ArtCells => ArtRadius / WorldPerCell;
    }

    static readonly RuleTable<GameArea, ConcurrentDictionary<uint, MonsterPlacedObjects.Ground>> HostileGrounds = new();

    // Chunked 32×32 spatial index for static HostileGrounds + compact dynamic/consecrated/fire subsets, lazily synced
    // only on ground mutation (spawn, expiry, or removal; dynamic/moving grounds are read live) so steady 30 Hz ticks
    // query only nearby chunks in O(1).
    sealed class HostileGroundIndex
    {
        const int Shift = 5;
        public readonly object Gate = new();
        public readonly Dictionary<long, List<MonsterPlacedObjects.Ground>> StaticChunks = [];
        public readonly Dictionary<long, List<MonsterPlacedObjects.Ground>> ConsecratedChunks = [];
        public readonly List<MonsterPlacedObjects.Ground> Dynamic = [];
        public readonly List<MonsterPlacedObjects.Ground> Fire = [];
        readonly Stack<List<MonsterPlacedObjects.Ground>> pool = [];
        public double MaxStaticRadius;
        public double MaxConsecratedRadius;
        public double NextExpiry = double.PositiveInfinity;
        public bool HasDynamic;
        bool hasConsecrated;
        public int MutationCount;
        int syncedMutation = -1;
        int syncedCount = -1;

        public bool NeedsSync(int liveCount) => syncedMutation != Volatile.Read(ref MutationCount) || syncedCount != liveCount;

        public void Clear()
        {
            int startMutation = Volatile.Read(ref MutationCount);
            foreach (var list in StaticChunks.Values) { list.Clear(); pool.Push(list); }
            StaticChunks.Clear();
            foreach (var list in ConsecratedChunks.Values) { list.Clear(); pool.Push(list); }
            ConsecratedChunks.Clear();
            Dynamic.Clear();
            Fire.Clear();
            MaxStaticRadius = 0;
            MaxConsecratedRadius = 0;
            NextExpiry = double.PositiveInfinity;
            HasDynamic = false;
            hasConsecrated = false;
            syncedMutation = startMutation;
            syncedCount = 0;
        }

        public void Sync(ConcurrentDictionary<uint, MonsterPlacedObjects.Ground> grounds, ushort fireRow, ushort consecrationRow)
        {
            int startMutation = Volatile.Read(ref MutationCount);
            foreach (var list in StaticChunks.Values) { list.Clear(); pool.Push(list); }
            StaticChunks.Clear();
            foreach (var list in ConsecratedChunks.Values) { list.Clear(); pool.Push(list); }
            ConsecratedChunks.Clear();
            Dynamic.Clear();
            Fire.Clear();
            MaxStaticRadius = 0;
            MaxConsecratedRadius = 0;
            NextExpiry = double.PositiveInfinity;
            HasDynamic = false;
            hasConsecrated = false;
            int visited = 0;
            foreach (var ground in grounds.Values)
            {
                visited++;
                if (ground.Until < NextExpiry) NextExpiry = ground.Until;
                bool isDynamic = ground.Motion is not null || ground.AttachedTo is not null
                    || ground.BuffRow == DistantMemory.QuicksandBuff;
                if (isDynamic)
                {
                    HasDynamic = true;
                    Dynamic.Add(ground);
                }
                else
                {
                    if (consecrationRow != 0 && ground.BuffRow == consecrationRow
                        && ground.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct) > 0)
                    {
                        hasConsecrated = true;
                        if (ground.Radius > MaxConsecratedRadius) MaxConsecratedRadius = ground.Radius;
                        AddToChunk(ConsecratedChunks, ground);
                    }
                    else
                    {
                        if (ground.Radius > MaxStaticRadius) MaxStaticRadius = ground.Radius;
                        AddToChunk(StaticChunks, ground);
                    }
                }
                if (fireRow != 0 && ground.BuffRow == fireRow) Fire.Add(ground);
            }
            syncedMutation = startMutation;
            syncedCount = visited;
        }

        void AddToChunk(Dictionary<long, List<MonsterPlacedObjects.Ground>> chunks, MonsterPlacedObjects.Ground g)
        {
            long key = ChunkKey(g.At.X >> Shift, g.At.Y >> Shift);
            if (!chunks.TryGetValue(key, out var list))
                chunks[key] = list = pool.Count > 0 ? pool.Pop() : [];
            list.Add(g);
        }

        public void QueryStatic((int X, int Y) at, List<MonsterPlacedObjects.Ground> output)
        {
            if (StaticChunks.Count == 0) return;
            int r = (int)Math.Ceiling(MaxStaticRadius) + 2;
            int cx0 = (at.X - r) >> Shift, cx1 = (at.X + r) >> Shift;
            int cy0 = (at.Y - r) >> Shift, cy1 = (at.Y + r) >> Shift;
            for (int cx = cx0; cx <= cx1; cx++)
            {
                long hi = (long)cx << 32;
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    if (!StaticChunks.TryGetValue(hi | (uint)cy, out var list)) continue;
                    for (int i = 0; i < list.Count; i++) output.Add(list[i]);
                }
            }
        }

        public bool HasActiveConsecratedFor(double now, string? charName)
        {
            lock (Gate)
            {
                if (!hasConsecrated || ConsecratedChunks.Count == 0) return false;
                foreach (var list in ConsecratedChunks.Values)
                    for (int i = 0; i < list.Count; i++)
                    {
                        var cg = list[i];
                        if (now < cg.Until && (charName is null || cg.CombatParticipants?.Contains(charName) != false))
                            return true;
                    }
                return false;
            }
        }

        public int ConsecratedRateAtLocked((int X, int Y) pos, double now, string? charName)
        {
            if (ConsecratedChunks.Count == 0) return 0;
            int r = (int)Math.Ceiling(MaxConsecratedRadius) + 1;
            int cx0 = (pos.X - r) >> Shift, cx1 = (pos.X + r) >> Shift;
            int cy0 = (pos.Y - r) >> Shift, cy1 = (pos.Y + r) >> Shift;
            int best = 0;
            for (int cx = cx0; cx <= cx1; cx++)
            {
                long hi = (long)cx << 32;
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    if (!ConsecratedChunks.TryGetValue(hi | (uint)cy, out var list)) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var cg = list[i];
                        if (now < cg.Until
                            && (charName is null || cg.CombatParticipants?.Contains(charName) != false)
                            && Dist(pos, cg.At) <= cg.Radius)
                        {
                            int rate = cg.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct);
                            if (rate > best) best = rate;
                        }
                    }
                }
            }
            return best;
        }

        static long ChunkKey(int cx, int cy) => (long)cx << 32 | (uint)cy;
    }

    static readonly RuleTable<GameArea, HostileGroundIndex> HostileGroundIndices = new();
    [ThreadStatic] static List<MonsterPlacedObjects.Ground>? t_groundCandidates;

    static void MarkHostileGroundsChanged(GameArea area)
    {
        if (HostileGroundIndices.TryGetValue(area, out var idx))
            Interlocked.Increment(ref idx.MutationCount);
    }

    internal static IEnumerable<MonsterPlacedObjects.Ground> HostileGroundsIn(GameArea area) =>
        HostileGrounds.TryGetValue(area, out var grounds) ? grounds.Values : [];

    internal static void RemoveHostileGroundsOnUnload()
    {
        foreach (var (area, burns) in WickerBurns)
            foreach (uint id in burns.Keys)
                area.Buffs.Clear(id, RighteousFireBuffRow, id);
        foreach (var (area, grounds) in HostileGrounds)
            ArenaHazards.RetireObjects(area, [.. grounds.Values.Where(g => g.Drawn).Select(g => g.Id)]);

        // A held ground has no expiry. Remove only the buff instances this module held,
        // preserving other sources of the same buff on the player.
        foreach (var (player, holders) in GroundHolders)
        {
            if (holders.IsEmpty && !player.OnBurningGround && !player.InCausticCloud
                && !HasGroundContact(player, GroundContactSource.MonsterSkill) && !IsPlayerInHostileSmoke(player)) continue;
            bool wasBurning = player.OnBurningGround;
            player.OnBurningGround = false;
            player.InCausticCloud = false;
            if (wasBurning) SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            if (!DebuffsOf.TryGetValue(player, out var set) || !ReferenceEquals(set.GameArea, player.Area))
            {
                bool hadChill = holders.ContainsKey(ChilledGroundBuff);
                bool hadShock = holders.ContainsKey(ShockedGroundBuff);
                if (hadChill || hadShock)
                    player.ElementalAilments.ClearGroundAilmentsSilent(hadChill, hadShock);
                continue;
            }
            foreach (var (row, holder) in holders)
                if (!IsHostileGroundRow(row))
                    ClearHeldPlayerDebuffOnUnload(player, holder);
        }
    }

    static Dictionary<string, (ushort Buff, List<(ushort Row, int Variation, int Version, string Art, double ArtRadius)> Art)> GroundTypes = default!;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadHostileGroundsData()
    {
        var kinds = new Dictionary<string, (ushort, List<(ushort, int, int, string, double)>)>(StringComparer.Ordinal);
        var ids = ClientTables.TableOrEmpty("GroundEffectTypes").Select(r => (Id: r.Text("Id") ?? "", Buff: r.IntOrNull("BuffDefinition1") ?? 0)).ToList();
        foreach (var (id, buff) in ids) kinds.TryAdd(id, ((ushort)Math.Max(0, buff), []));
        foreach (var r in ClientTables.TableOrEmpty("GroundEffects"))
            if (r.IntOrNull("GroundEffectTypesKey") is int k && k >= 0 && k < ids.Count
                && r.Texts("AOFile").FirstOrDefault() is { Length: > 0 } art)
                kinds[ids[k].Id].Item2.Add(((ushort)r.Index, r.Int("__col1"), r.Int("__col2"), art, r.RealOrNull("__col4") ?? 0));
        GroundTypes = kinds;
    }

    /// <summary>A kind's look for a skin (its <c>ground_*_art_variation</c>; 0 the plain one): the kind's GroundEffects
    /// row of that variation in the current art (version 2) if it has one, else the older; the plain skin's when the
    /// variation has none. Null for a kind the tables do not have.</summary>
    public static GroundKind? GroundKindOf(string type, int variation = 0)
    {
        if (type == "ChaosSandstorm")
            return new(type, BuffRows.Find("sandstorm_chaos"), 0,
                "Metadata/Effects/Spells/monsters_effects/sandstorm/sandstorm_purple.ao", 0, UseEffectObject: true);
        if (type == DistantMemory.QuicksandKind && GroundKindOf("Quicksand", variation) is { } sand)
            return sand with { Type = type, BuffRow = DistantMemory.QuicksandBuff };

        if (!GroundTypes.TryGetValue(type, out var kind) || kind.Buff == 0) return null;
        var art = kind.Art.Where(a => a.Variation == variation).OrderByDescending(a => a.Version).FirstOrDefault();
        if (art.Art is null) art = kind.Art.Where(a => a.Variation == 0).OrderByDescending(a => a.Version).FirstOrDefault();
        if (art.Art is null) return null;
        // The gilded tar skin uses Liquid Gold rather than the generic tar debuff.
        ushort buff = type == "Tar" && art.Variation == 1 ? (ushort)805 : kind.Buff;
        return new(type, buff, art.Row, art.Art, art.ArtRadius);
    }

    /// <summary>Lays a ground of the kind at a cell for a time (seconds), reaching <paramref name="radius"/> cells,
    /// keeping its buff with <paramref name="stats"/> on the player standing in it. A kind without art (Art "") sends no
    /// object: the skill's own action draws that ground.</summary>
    // Preserve the pre-PR public signatures (7 and 8 parameters); the extended overload below keeps the optional tail.
    public static Task PlaceHostileGround(Player player, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double seconds) =>
        PlaceHostileGround(player, owner, kind, stats, at, radius, seconds, trailEnd: null,
            combatParticipants: null, lingerSeconds: 0, moveSpeed: 0, moveLimit: 0, expectedArea: null);

    public static Task PlaceHostileGround(Player player, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double seconds,
        (int X, int Y)? trailEnd = null) =>
        PlaceHostileGround(player, owner, kind, stats, at, radius, seconds, trailEnd,
            combatParticipants: null, lingerSeconds: 0, moveSpeed: 0, moveLimit: 0, expectedArea: null);

    public static Task PlaceHostileGround(Player player, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double seconds,
        (int X, int Y)? trailEnd, IReadOnlySet<string>? combatParticipants, double lingerSeconds,
        double moveSpeed, int moveLimit, GameArea? expectedArea) =>
        PlaceHostileGround(player, owner, kind, stats, at, radius, seconds, trailEnd, combatParticipants,
            lingerSeconds, moveSpeed, moveLimit, expectedArea, attachedTo: null);

    public static async Task PlaceHostileGround(Player player, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double seconds,
        (int X, int Y)? trailEnd = null, IReadOnlySet<string>? combatParticipants = null, double lingerSeconds = 0,
        double moveSpeed = 0, int moveLimit = 0, GameArea? expectedArea = null, SpawnedMonster? attachedTo = null)
    {
        if (radius <= 0 || seconds <= 0) return;
        int count = 0;
        uint first = 0;
        var area = player.Area;
        var grounds = HostileGrounds.GetOrCreateValue(area);
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || !ReferenceEquals(player.Area, area) || expectedArea is not null && !ReferenceEquals(area, expectedArea)) return null;
            double now = AreaTime(player);
            player.Area.Monsters.TryGetValue(owner, out var source);
            if (stats.ContainsKey(Stat.BaseColdDamageToDealPerMinute))
            {
                // Mercenary Vortex trap ground: resolve the caster's stats and effects at detonation time.
                var clean = stats.Where(s => s.Key != Stat.BaseColdDamageToDealPerMinute).ToDictionary();
                if (source is not null && MercenaryVortexTrapGround(player, source) is { } vortex)
                {
                    stats = vortex.Stats;
                    radius = vortex.Radius;
                    seconds = vortex.Seconds;
                    ExtendMercenaryVortexTrapUntil(player, area, owner, at, now + seconds);
                }
                else stats = clean;
            }
            if (attachedTo is not null)
            {
                if (!ReferenceEquals(source, attachedTo) || !MonsterPresent(player, owner, attachedTo)) return null;
                at = attachedTo.Walk.Position(now);
            }
            else if (source is not null && MonsterDamageSuppressed(source, now))
                stats = stats.Where(s => !GroundDamageStat(s.Key)).ToDictionary();
            if (radius <= 0 || seconds <= 0) return null;
            bool drawn = kind.Art.Length > 0;
            float scale = kind.ArtRadius > 0 ? (float)(radius * WorldPerCell / kind.ArtRadius) : 1;
            var bytes = new WorldRecordBuilder(player, admission);
            if (moveLimit > 0)
                foreach (var oldest in grounds.Values.Where(g => g.Owner == owner && g.Motion is not null && g.Until > now)
                    .OrderByDescending(g => g.Id).Skip(Math.Max(0, moveLimit - 1)))
                    if (grounds.TryRemove(oldest.Id, out _) && oldest.Drawn) bytes.Remove(oldest.Id);
            var end = trailEnd ?? at;
            int segments = (int)Math.Ceiling(Dist(at, end) / Math.Max(1, radius));
            (int X, int Y)? previous = null;
            for (int i = 0; i <= segments; i++)
            {
                double fraction = segments > 0 ? (double)i / segments : 0;
                var point = (X: (int)Math.Round(at.X + (end.X - at.X) * fraction),
                    Y: (int)Math.Round(at.Y + (end.Y - at.Y) * fraction));
                if (point == previous) continue;
                previous = point;
                uint ground = player.TakeObjectId();
                if (count == 0) first = ground;
                grounds[ground] = new(ground, owner, kind.BuffRow, stats, point,
                    radius, now + seconds, drawn, kind.UseEffectObject)
                {
                    CombatParticipants = combatParticipants ?? source?.CombatParticipants,
                    LingerSeconds = lingerSeconds,
                    Motion = moveLimit > 0 ? new(ProjectileSession.Vector(point), now, moveSpeed) : null,
                    ActionSlowDecaySeconds = kind.Type == "TemporalAnomaly" ? seconds : 0,
                    AttachedTo = attachedTo,
                };
                count++;
                if (kind.BuffRow == GroundTypes.GetValueOrDefault("Fire").Buff && grounds.TryGetValue(ground, out var fire))
                    GroundStarts.Add(fire, new(now));
                if (!drawn) continue;
                if (kind.UseEffectObject)
                    bytes.Create(ground, InstanceEntities.CreateObject(ground, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        new EffectObject(point.X, point.Y, kind.Art) { Flags0 = EffectObject.FixedRotation, Scale = scale }.Blob()));
                else
                    bytes.Create(ground, InstanceEntities.CreateObject(ground, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                        new GroundEffectObject(point.X, point.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 1 }.Blob()));
                bytes.Presentation(ground, InstanceProtocol.EnterWakeZone(ground));
            }
            if (count != 0) MarkHostileGroundsChanged(area);
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        // A trail lays one of these per segment of each arrow: with combat tracing only.
        if (count != 0 && (trailEnd is null || GameServer.Core.Diagnostics.ServerTrace.Combat))
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{owner:x} leaves {kind.Type} ground 0x{first:x} (GroundEffects row {kind.ArtRow}) at "
                + $"({at.X}, {at.Y}), radius {radius:0.#}, {seconds:0.#} s: " + string.Join(", ", stats.Select(s => $"{s.Key} {s.Value}"))
                + (count > 1 ? $" ({count} patches)" : ""));
    }

    /// <summary>Places a batch of shared area ground patches (such as map ground patches) in one frame/batch,
    /// broadcasting creates to all clients in the area and recording them in <c>area.Objects</c> for late-join
    /// and portal re-entry replay.</summary>
    internal static async Task<List<uint>> PlaceHostileGroundBatch(Player player,
        IReadOnlyList<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats, (int X, int Y) At, double Radius)> patches,
        double seconds)
    {
        if (patches.Count == 0 || seconds <= 0 || player.Closed || player.LeavingArea) return [];
        var area = player.Area;
        var grounds = HostileGrounds.GetOrCreateValue(area);
        double placedAt = AreaTime(player);
        var entries = new List<(uint Id, byte[] CreateBytes)>(patches.Count);
        var ids = new List<uint>(patches.Count);
        for (int i = 0; i < patches.Count; i++)
        {
            var (kind, stats, at, radius) = patches[i];
            if (radius <= 0) continue;
            bool drawn = kind.Art.Length > 0;
            uint id = player.TakeObjectId();
            ids.Add(id);
            grounds[id] = new(id, 0, kind.BuffRow, stats, at, radius, placedAt + seconds, drawn, kind.UseEffectObject);
            if (!drawn) continue;
            float scale = kind.ArtRadius > 0 ? (float)(radius * WorldPerCell / kind.ArtRadius) : 1;
            byte[] create = kind.UseEffectObject
                ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, kind.Art) { Flags0 = EffectObject.FixedRotation }.Blob())
                : InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                    new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 1 }.Blob());
            entries.Add((id, create));
        }
        if (ids.Count > 0) MarkHostileGroundsChanged(area);
        if (entries.Count == 0) return ids;

        static void EmitDelta(GameArea targetArea, List<(uint Id, byte[] CreateBytes)> created)
        {
            foreach (var (id, create) in created)
            {
                targetArea.Delta.Add(id, create, null, AreaDelta.Kind.Create);
                targetArea.Delta.Add(id, InstanceProtocol.EnterWakeZone(id));
            }
        }

        if (area.Owned)
            EmitDelta(area, entries);
        else if (area.Driven)
            area.Defer(a => EmitDelta(a, entries));
        else
        {
            var peers = AreaPlayers(player).Where(p => ReferenceEquals(p.Area, area) && !p.Closed && !p.LeavingArea).ToArray();
            if (peers.Length == 0) peers = [player];
            foreach (var peer in peers)
            {
                await SendWorldBatch(peer, [], admission =>
                {
                    if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) return null;
                    var bytes = new WorldRecordBuilder(peer, admission);
                    foreach (var (id, create) in entries)
                    {
                        bytes.Create(id, create);
                        bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
                    }
                    return bytes.Count > 0 ? bytes.Build() : null;
                });
            }
        }
        return ids;
    }

    // Keep a ClientDrawn trap ground object alive for the duration the caster's effects give the resolved ground.
    static void ExtendMercenaryVortexTrapUntil(Player player, GameArea area, uint owner, (int X, int Y) at, double until)
    {
        static void Adjust(MonsterPlacedObjects placed, uint owner, (int X, int Y) at, double until)
        {
            List<uint>? matching = null;
            foreach (var (id, trap) in placed.Traps)
                if (trap.Owner == owner && trap.Payload.Effect == MercenaryVortexTrapEffect && trap.At == at
                    && trap.Spent && trap.Until != until)
                    (matching ??= []).Add(id);
            if (matching is null) return;
            foreach (uint id in matching)
                placed.Traps[id] = placed.Traps[id] with { Until = until };
        }
        if (SharedMonsterTraps.TryGetValue(area, out var shared)) Adjust(shared, owner, at, until);
        Adjust(player.MonsterPlaced, owner, at, until);
    }

    /// <summary>The owner's grounds in the player's area end now (a fight's lasting ground when the fight is over); the
    /// next tick takes them away.</summary>
    public static void ExpireHostileGrounds(Player player, uint owner)
    {
        if (!HostileGrounds.TryGetValue(player.Area, out var grounds)) return;
        double now = AreaTime(player);
        bool changed = false;
        foreach (var (id, ground) in grounds)
            if (ground.Owner == owner && ground.Until > now) { grounds[id] = ground with { Until = now }; changed = true; }
        if (changed) MarkHostileGroundsChanged(player.Area);
    }

    static void MoveHostileGround(Player player, ConcurrentDictionary<uint, MonsterPlacedObjects.Ground> grounds,
        MonsterPlacedObjects.Ground ground, double now, WorldRecordBuilder bytes, Player[] peers)
    {
        if (ground.AttachedTo is { } source)
        {
            var at = source.Walk.Position(now);
            if (at != ground.At && grounds.TryUpdate(ground.Id, ground with { At = at }, ground) && ground.Drawn)
                bytes.World(ground.Id, InstanceProtocol.Teleport(ground.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ));
            return;
        }
        if (ground.Motion is not { CellsPerSecond: > 0 } motion || now <= motion.LastStep) return;
        double elapsed = Math.Min(now - motion.LastStep, .1);
        uint aimId = 0;
        ProjectileVector aimOffset = default;
        double aimLength = double.PositiveInfinity;
        var participants = ground.CombatParticipants;
        for (int i = 0; i < peers.Length; i++)
        {
            var peer = peers[i];
            if (!ReferenceEquals(peer.Area, player.Area) || peer.Closed || peer.LeavingArea || peer.Paused
                || !peer.Connection.PlayerSent || peer.PlayerLife == 0 || InGracePeriod(peer)
                || participants is not null && !participants.Contains(CharacterName(peer))) continue;
            var offset = ProjectileSession.Vector(peer.Walk.Position(now)) - motion.Centre;
            double length = offset.Length;
            if (length > 45 || aimId != 0 && (length > aimLength || length == aimLength && peer.Id >= aimId)) continue;
            aimId = peer.Id;
            aimOffset = offset;
            aimLength = length;
        }
        var next = motion.Centre;
        if (aimId != 0 && aimLength > 0)
            next += aimOffset.Unit * Math.Min(aimLength, motion.CellsPerSecond * elapsed);
        var cell = ((int)Math.Round(next.X), (int)Math.Round(next.Y));
        if (!player.Layout.WalkableFor(cell.Item1, cell.Item2, 0) || player.Barrier.Contains(cell))
        {
            next = motion.Centre;
            cell = ground.At;
        }
        if (grounds.TryUpdate(ground.Id, ground with { At = cell, Motion = motion with { Centre = next, LastStep = now } }, ground)
            && ground.Drawn && cell != ground.At)
            bytes.World(ground.Id, InstanceProtocol.MoveTo(ground.Id, cell.Item1, cell.Item2, (float)elapsed, InstanceProtocol.FollowTerrain));
    }

    /// <summary>World units per cell (the client's 10.869565 = 250 / 23).</summary>
    const double WorldPerCell = 250.0 / 23;

    // Per connection: the holder of each buff row the grounds keep on the player (one per row, the strongest ground's).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player,
        ConcurrentDictionary<ushort, object>> GroundHolders = new();
    static readonly RuleTable<InstanceState, ConcurrentDictionary<uint, MonsterPlacedObjects.Ground>> EncounterGrounds = new();

    sealed class HostileGroundResidue(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly Dictionary<uint, (MonsterPlacedObjects.Ground Ground, double Until)> Contacts = [];
    }
    static readonly RuleTable<Player, HostileGroundResidue> GroundResidue = new();

    internal static void PlaceEncounterGround(Player player, uint objectId, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double until)
    {
        var ground = new MonsterPlacedObjects.Ground(objectId, owner, kind.BuffRow, stats, at, radius, until, false);
        if (kind.BuffRow == GroundTypes.GetValueOrDefault("Fire").Buff) GroundStarts.Add(ground, new(AreaTime(player)));
        EncounterGrounds.GetOrCreateValue(player.Instance)[objectId] = ground;
    }

    internal static void ClearEncounterGrounds(Player player, uint owner)
    {
        if (!EncounterGrounds.TryGetValue(player.Instance, out var shared)) return;
        foreach (var (id, ground) in shared)
            if (ground.Owner == owner) shared.TryRemove(id, out _);
    }

    sealed class AreaMapGroundState
    {
        public readonly object RegenGate = new();
        public double LastConsecratedTick = double.NaN;
    }

    // Per GameArea so Consecrated Ground monster regeneration advances once per frame across all co-op peers.
    static readonly RuleTable<GameArea, AreaMapGroundState> MapGroundStates = new();

    /// <summary>A map ground patch specification derived from area <see cref="MapMods"/>.</summary>
    public sealed record MapGroundPatchSpec(string Kind, IReadOnlyDictionary<uint, int> Stats);

    /// <summary>Extracts any map-wide ground patch modifiers (Burning, Desecrated, Chilled, Shocked, Consecrated Ground)
    /// from <paramref name="mods"/> using the live player-ground stat IDs.</summary>
    public static IReadOnlyList<MapGroundPatchSpec> MapGroundPatchSpecs(MapMods? mods)
    {
        if (mods is null) return [];
        var specs = new List<MapGroundPatchSpec>();

        long firePerMin = (long)mods.Get(Stat.MapBaseGroundFireDamageToDealPer10Seconds) * 6
            + mods.Get(Stat.MapBaseGroundFireDamageToDealPerMinute);
        if (firePerMin > 0)
            specs.Add(new("Fire", new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageTakenPerMinute] = ActorScale.Saturate(firePerMin),
            }));

        int desecratePerMin = mods.Get(Stat.MapBaseGroundDesecrationDamageToDealPerMinute);
        if (desecratePerMin > 0)
            specs.Add(new("Desecration", new Dictionary<uint, int>
            {
                [Stat.BaseChaosDamageTakenPerMinute] = desecratePerMin,
            }));

        int chillMag = mods.Get(Stat.MapGroundIceBaseMagnitude);
        if (chillMag <= 0 && mods.Get(Stat.MapGroundIce) > 0) chillMag = 10;
        if (chillMag > 0)
            specs.Add(new("Ice", new Dictionary<uint, int>
            {
                [Stat.ActionSpeedMinusPctFromChill] = Math.Min(30, chillMag),
            }));

        int shockMag = mods.Get(Stat.MapGroundLightningBaseMagnitude);
        if (shockMag <= 0 && mods.Get(Stat.MapGroundLightning) > 0) shockMag = 15;
        if (shockMag > 0)
            specs.Add(new("Lightning", new Dictionary<uint, int>
            {
                [Stat.BaseDamageTakenPlusPctFromShock] = shockMag,
            }));

        int consecratedRegen = mods.Get(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct);
        if (consecratedRegen <= 0 && mods.Get(Stat.MapGroundConsecrated) > 0) consecratedRegen = 300;
        if (consecratedRegen > 0)
            specs.Add(new("Consecration", new Dictionary<uint, int>
            {
                [Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct] = consecratedRegen,
            }));

        return specs;
    }

    static void StepConsecratedGroundRegen(GameArea area, IReadOnlyList<MonsterPlacedObjects.Ground>? extraConsecrated,
        HostileGroundIndex? indexed, string? charName, double now, Action<uint, uint> onLifeChanged)
    {
        bool hasExtra = extraConsecrated is { Count: > 0 };
        bool hasIndexed = indexed is not null && indexed.HasActiveConsecratedFor(now, charName);
        if (!hasExtra && !hasIndexed) return;
        double dt = 0;
        var areaState = MapGroundStates.GetOrCreateValue(area);
        lock (areaState.RegenGate)
        {
            if (double.IsNaN(areaState.LastConsecratedTick))
                areaState.LastConsecratedTick = now;
            else if (now > areaState.LastConsecratedTick)
            {
                dt = Math.Min(now - areaState.LastConsecratedTick, 1.0);
                areaState.LastConsecratedTick = now;
            }
        }
        if (dt <= 0) return;
        double from = now - dt;
        var living = area.SyncLivingMonsters();
        bool lockTaken = false;
        try
        {
            if (hasIndexed) Monitor.Enter(indexed!.Gate, ref lockTaken);
            for (int li = 0; li < living.Count; li++)
            {
                var (id, m) = living[li];
                if (!m.Hostile || m.Dead || m.EntranceGrace || m.OnNonLethalZero is not null
                    || m.Life == 0 || m.Life >= m.MaxLife
                    || m.Effects[Stat.CannotRecoverLife] != 0
                    || PanelStats.ZealotsOath(key => m.Effects[key])) continue;
                var pos = m.Walk.Position(now);
                int bestRate = hasIndexed ? indexed!.ConsecratedRateAtLocked(pos, now, charName) : 0;
                if (hasExtra)
                {
                    for (int ci = 0; ci < extraConsecrated!.Count; ci++)
                    {
                        var cg = extraConsecrated[ci];
                        if (Dist(pos, cg.At) <= cg.Radius)
                            bestRate = Math.Max(bestRate, cg.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct));
                    }
                }
                if (bestRate <= 0) continue;
                double regenFactor = Math.Max(0, 1 + m.Effects[Stat.LifeRecoveryRatePlusPct] / 100.0);
                if (regenFactor <= 0) continue;
                double elapsed = ConsecratedGroundEffectiveSeconds(m, from, now);
                if (elapsed <= 0) continue;
                double recovery = (double)m.MaxLife * bestRate / 6000.0 * regenFactor * elapsed;
                double total = m.Regen + recovery;
                uint whole = (uint)Math.Min(uint.MaxValue, Math.Truncate(total));
                m.Regen = total - whole;
                if (whole == 0) continue;
                uint after = (uint)Math.Min(m.MaxLife, (long)m.Life + whole);
                if (after >= m.MaxLife) m.Regen = 0;
                if (after != m.Life)
                {
                    m.Life = after;
                    onLifeChanged(id, after);
                }
            }
        }
        finally
        {
            if (lockTaken) Monitor.Exit(indexed!.Gate);
        }
    }

    // Read-only integration of monster regeneration-suppression windows over [from, now]; MonsterRegeneration owns pruning.
    static double ConsecratedGroundEffectiveSeconds(SpawnedMonster m, double from, double now)
    {
        if (now <= from) return 0;
        FrostBombDebuffs.TryGetValue(m, out var frostBomb);
        if (frostBomb is not null && frostBomb.Until <= from) frostBomb = null;
        double blightReduction = 1 - BlightRegenerationFactor(m, from, now);
        var hinder = HinderRegenerationOf(m);
        EnemyRegenWindows.TryGetValue(m, out var windows);
        double AfterOwnedHits(double first, double last) => EnemyRegenWindowTime(windows, first, last,
            static (a, b) => Math.Max(0, b - a));
        double AfterHinder(double first, double last) => hinder?.ReducedTime(first, last, AfterOwnedHits)
            ?? AfterOwnedHits(first, last);
        double RecoveryBetween(double first, double last)
        {
            if (last <= first) return 0;
            double baseElapsed = AfterHinder(first, last);
            double elapsed = baseElapsed;
            if (frostBomb is not null && elapsed > 0)
                elapsed -= AfterHinder(Math.Max(first, frostBomb.Started), Math.Min(last, frostBomb.Until))
                    * Math.Clamp(-frostBomb.Regeneration / 100d, 0, 1);
            if (blightReduction > 0 && elapsed > 0)
                elapsed -= baseElapsed * blightReduction;
            return Math.Max(0, elapsed);
        }
        double AfterEnervation(double first, double last) =>
            Enervations.TryGetValue(m, out var enervation) && enervation.Started < last && enervation.Until > first
                ? RecoveryBetween(first, enervation.Started) + RecoveryBetween(enervation.Until, last)
                : RecoveryBetween(first, last);
        double AfterPoison(double first, double last) => m.Poisons.LifeRegenerationTime(first, last, AfterEnervation);
        int rate = m.Effects[Stat.LifeRegenerationRatePlusPct];
        return m.ExistingCurses?.LifeRegenerationTime(from, now, rate, AfterPoison)
            ?? AfterPoison(from, now) * Math.Max(0, 1 + rate / 100d);
    }

    sealed record GroundStart(double Time);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MonsterPlacedObjects.Ground, GroundStart> GroundStarts = new();
    sealed record BurningExposure(WeakReference<GameArea> Area, List<MonsterPlacedObjects.Ground> Grounds);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, BurningExposure> BurningGroundsForTotems = new();

    /// <summary>Each AI step: the grounds whose time is up (or of another area) go, and the player standing in grounds
    /// holds each kind's buff with the strongest one's stats.</summary>
    static async Task HostileGroundsTick(Player player)
    {
        await TickHostileVoidSphereHinder(player);
        if (HasMercenaryFlameWallState) await TickMercenaryFlameWalls(player);
        var area = player.Area;
        HostileGrounds.TryGetValue(area, out var grounds);
        var holders = GroundHolders.GetValue(player, _ => []);
        WickerBurns.TryGetValue(area, out var wickerBurns);
        EncounterGrounds.TryGetValue(player.Instance, out var shared);
        if ((grounds is null || grounds.IsEmpty) && shared is not { IsEmpty: false }) BurningGroundsForTotems.Remove(player);
        if ((grounds is null || grounds.IsEmpty) && shared is not { IsEmpty: false } && holders.IsEmpty
            && !player.InCausticCloud && wickerBurns is not { IsEmpty: false }
            && !IsPlayerInHostileSmoke(player) && !HasGroundContact(player, GroundContactSource.MonsterSkill)) return;
        Dictionary<ushort, MonsterPlacedObjects.Ground?> standing = [];
        List<(uint Id, uint Life)>? peerLifeUpdates = null;
        Player[]? moveTargets = null;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            ushort fireRow = GroundTypes.GetValueOrDefault("Fire").Buff;
            ushort consecrationRow = GroundTypes.GetValueOrDefault("Consecration").Buff;
            HostileGroundIndex? groundIndex = null;
            if (grounds is not null && !grounds.IsEmpty)
            {
                groundIndex = HostileGroundIndices.GetOrCreateValue(area);
                bool needFullScan;
                bool scanDynamicOnly = false;
                lock (groundIndex.Gate)
                {
                    if (groundIndex.NeedsSync(grounds.Count)) groundIndex.Sync(grounds, fireRow, consecrationRow);
                    needFullScan = now >= groundIndex.NextExpiry;
                    scanDynamicOnly = !needFullScan && groundIndex.HasDynamic;
                }
                if (needFullScan)
                {
                    bool mutated = false;
                    foreach (var (id, ground) in grounds)
                    {
                        if (now < ground.Until && (ground.AttachedTo is not { } source || !source.WorldHidden && source.Hostile && MonsterPresent(player, ground.Owner, source)) && (ground.BuffRow != DistantMemory.QuicksandBuff
                            || area.Monsters.GetValueOrDefault(ground.Owner) is { Dead: false, Life: > 0 }))
                        {
                            MoveHostileGround(player, grounds, ground, now, bytes,
                                moveTargets ??= [.. AreaPlayers(player)]);
                            continue;
                        }
                        if (!grounds.TryRemove(id, out _)) continue;
                        mutated = true;
                        if (!ground.Drawn) continue;
                        if (area.Owned)
                        {
                            if (!ground.UsesEffectObject) area.Delta.Add(id, InstanceEntities.GroundEffectUpdate(id, 0, 0f));
                            area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
                        }
                        else
                        {
                            if (!ground.UsesEffectObject) bytes.World(id, InstanceEntities.GroundEffectUpdate(id, 0, 0f));
                            bytes.Remove(id);
                        }
                    }
                    if (mutated) MarkHostileGroundsChanged(area);
                }
                else if (scanDynamicOnly)
                {
                    bool mutated = false;
                    var dynamicCopy = t_groundCandidates ??= [];
                    dynamicCopy.Clear();
                    try
                    {
                        lock (groundIndex.Gate)
                        {
                            for (int di = 0; di < groundIndex.Dynamic.Count; di++) dynamicCopy.Add(groundIndex.Dynamic[di]);
                        }
                        for (int di = 0; di < dynamicCopy.Count; di++)
                        {
                            var stale = dynamicCopy[di];
                            if (!grounds.TryGetValue(stale.Id, out var ground)) { mutated = true; continue; }
                            if (now < ground.Until && (ground.AttachedTo is not { } source || !source.WorldHidden && source.Hostile && MonsterPresent(player, ground.Owner, source)) && (ground.BuffRow != DistantMemory.QuicksandBuff
                                || area.Monsters.GetValueOrDefault(ground.Owner) is { Dead: false, Life: > 0 }))
                            {
                                MoveHostileGround(player, grounds, ground, now, bytes,
                                    moveTargets ??= [.. AreaPlayers(player)]);
                                continue;
                            }
                            if (!grounds.TryRemove(ground.Id, out _)) continue;
                            mutated = true;
                            if (!ground.Drawn) continue;
                            if (area.Owned)
                            {
                                if (!ground.UsesEffectObject) area.Delta.Add(ground.Id, InstanceEntities.GroundEffectUpdate(ground.Id, 0, 0f));
                                area.Delta.RemoveSharedObject(ground.Id, InstanceProtocol.RemoveObject(ground.Id));
                            }
                            else
                            {
                                if (!ground.UsesEffectObject) bytes.World(ground.Id, InstanceEntities.GroundEffectUpdate(ground.Id, 0, 0f));
                                bytes.Remove(ground.Id);
                            }
                        }
                    }
                    finally { dynamicCopy.Clear(); }
                    if (mutated) MarkHostileGroundsChanged(area);
                }
            }
            var playerAt = player.Walk.Position(now);
            bool exposed = player.PlayerLife > 0 && !player.Immune && player.PendingTransfer is null && !InGracePeriod(player);
            GroundResidue.TryGetValue(player, out var residue);
            if (residue is not null && (!exposed || !ReferenceEquals(residue.Area, area)))
            {
                GroundResidue.Remove(player);
                residue = null;
            }
            var unaffected = exposed && (grounds is { IsEmpty: false } || shared is { IsEmpty: false }) ? UnaffectedByGround(player) : default;
            ushort causticRow = GroundTypes.GetValueOrDefault("CausticCloud").Buff;
            ushort fireBuff = unaffected.Burning ? fireRow : (ushort)0;
            ushort iceRow = GroundTypes.GetValueOrDefault("Ice").Buff;
            ushort lightningRow = GroundTypes.GetValueOrDefault("Lightning").Buff;
            ushort iceBuff = unaffected.Chilled || player.ElementalAilments.IsImmune(PlayerElementalAilments.Kind.Chill)
                || player.ElementalAilments.IsProtected(PlayerElementalAilments.Kind.Chill, now)
                || PlayerStat(player, Stat.AvoidChillPct) >= 100
                || PlayerStat(player, Stat.AvoidAllElementalStatusPct) >= 100 ? iceRow : (ushort)0;
            ushort lightningBuff = unaffected.Shocked || player.ElementalAilments.IsImmune(PlayerElementalAilments.Kind.Shock)
                || player.ElementalAilments.IsProtected(PlayerElementalAilments.Kind.Shock, now)
                || PlayerStat(player, Stat.AvoidShockPct) >= 100
                || PlayerStat(player, Stat.AvoidAllElementalStatusPct) >= 100 ? lightningRow : (ushort)0;
            ushort desecrationRow = GroundTypes.GetValueOrDefault("Desecration").Buff;
            ushort desecrationBuff = exposed && DynamicScalingStats.UnaffectedByDesecratedGround(player) ? desecrationRow : (ushort)0;
            ushort smokeRow = GroundTypes.GetValueOrDefault("Smoke").Buff;
            var contact = GroundContact.None;
            bool inCaustic = false;
            bool inSmoke = false;
            List<MonsterPlacedObjects.Ground>? extraConsecrated = null;
            // Totems share their owner's encounter eligibility, but test distance and resistance independently.
            BurningGroundsForTotems.TryGetValue(player, out var exposure);
            exposure?.Grounds.Clear();
            foreach (ushort row in holders.Keys) standing[row] = null;
            if (shared is not null)
                foreach (var (id, ground) in shared)
                    if (now >= ground.Until) shared.TryRemove(id, out _);

            long sporeSlow = 0, sporeDamage = 0;
            int sporeCap = 0;
            var candidates = t_groundCandidates ??= [];
            candidates.Clear();
            try
            {
            bool hasTotems = player.Totems.All.Count != 0;
            if (groundIndex is not null && grounds is not null && !grounds.IsEmpty)
            {
                lock (groundIndex.Gate)
                {
                    if (groundIndex.NeedsSync(grounds.Count)) groundIndex.Sync(grounds, fireRow, consecrationRow);
                    if (exposed)
                    {
                        groundIndex.QueryStatic(playerAt, candidates);
                        for (int di = 0; di < groundIndex.Dynamic.Count; di++)
                            if (grounds.TryGetValue(groundIndex.Dynamic[di].Id, out var liveDyn)) candidates.Add(liveDyn);
                    }
                    else if (groundIndex.HasDynamic)
                    {
                        for (int di = 0; di < groundIndex.Dynamic.Count; di++)
                            if (grounds.TryGetValue(groundIndex.Dynamic[di].Id, out var liveDyn)
                                && consecrationRow != 0 && liveDyn.BuffRow == consecrationRow)
                                candidates.Add(liveDyn);
                    }
                    if (hasTotems && groundIndex.Fire.Count > 0)
                    {
                        string charName = CharacterName(player);
                        for (int fi = 0; fi < groundIndex.Fire.Count; fi++)
                        {
                            var fg = groundIndex.Fire[fi];
                            if (!grounds.TryGetValue(fg.Id, out var liveFg)) continue;
                            fg = liveFg;
                            if (now >= fg.Until || fg.AttachedTo is { } src && MonsterDamageSuppressed(src, now)
                                || fg.CombatParticipants?.Contains(charName) == false) continue;
                            if (exposure is null || !exposure.Area.TryGetTarget(out var current) || !ReferenceEquals(current, area))
                                BurningGroundsForTotems.AddOrUpdate(player, exposure = new(new(area), []));
                            exposure.Grounds.Add(fg);
                        }
                    }
                }
            }
            else if (groundIndex is not null)
            {
                lock (groundIndex.Gate)
                {
                    if (groundIndex.NeedsSync(0)) groundIndex.Clear();
                }
            }
            if (shared is { IsEmpty: false })
            {
                string charName = CharacterName(player);
                foreach (var ground in shared.Values)
                {
                    candidates.Add(ground);
                    if (hasTotems && fireRow != 0 && ground.BuffRow == fireRow
                        && now < ground.Until && !(ground.AttachedTo is { } src && MonsterDamageSuppressed(src, now))
                        && ground.CombatParticipants?.Contains(charName) != false)
                    {
                        if (exposure is null || !exposure.Area.TryGetTarget(out var current) || !ReferenceEquals(current, area))
                            BurningGroundsForTotems.AddOrUpdate(player, exposure = new(new(area), []));
                        exposure.Grounds.Add(ground);
                    }
                }
            }

            for (int ci = 0; ci < candidates.Count; ci++)
            {
                var ground = candidates[ci];
                if (now >= ground.Until || ground.AttachedTo is { } source && MonsterDamageSuppressed(source, now) || ground.CombatParticipants?.Contains(CharacterName(player)) == false) continue;
                if (consecrationRow != 0 && ground.BuffRow == consecrationRow
                    && ground.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct) > 0)
                {
                    (extraConsecrated ??= []).Add(ground);
                    continue;
                }
                if (!exposed || Dist(playerAt, ground.At) > ground.Radius) continue;
                if (ground.BuffRow == MercenaryToxicPodBuff)
                {
                    sporeSlow += ground.Stats.GetValueOrDefault(Stat.RainOfSporesVinesMovementSpeedPlusPctFinal);
                    sporeCap = Math.Min(sporeCap, ground.Stats.GetValueOrDefault(Stat.MinimumRainOfSporesMovementSpeedPlusPctFinalCap));
                    sporeDamage += ground.Stats.GetValueOrDefault(Stat.BaseChaosDamageTakenPerMinute);
                }
                if (fireRow != 0 && ground.BuffRow == fireRow) contact |= GroundContact.Burning;
                if (iceRow != 0 && ground.BuffRow == iceRow) contact |= GroundContact.Chilled;
                if (lightningRow != 0 && ground.BuffRow == lightningRow) contact |= GroundContact.Shocked;
                if (causticRow != 0 && ground.BuffRow == causticRow) inCaustic = true;
                // GroundEffectTypes.Smoke maps to invisible generic_buff_aura (1521); route hostile smoke through Blind
                // so the player gets both the 20% accuracy/evasion penalty and the visible Blinded icon (row 179).
                if (smokeRow != 0 && ground.BuffRow == smokeRow) { inSmoke = true; continue; }
                if (fireBuff != 0 && ground.BuffRow == fireBuff
                    || iceBuff != 0 && ground.BuffRow == iceBuff
                    || lightningBuff != 0 && ground.BuffRow == lightningBuff
                    || desecrationBuff != 0 && ground.BuffRow == desecrationBuff) continue;
                if (ground.LingerSeconds > 0)
                {
                    if (residue is null) GroundResidue.Add(player, residue = new(area));
                    residue.Contacts[ground.Id] = (ground, now + ground.LingerSeconds);
                }
                if (ground.ActionSlowDecaySeconds > 0)
                {
                    int initial = ground.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPct);
                    int slow = (int)Math.Ceiling(initial * (ground.Until - now) / ground.ActionSlowDecaySeconds);
                    if (slow <= 0) continue;
                    Consider(ground with { Stats = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = slow } });
                }
                else Consider(ground);
            }
            }
            finally { candidates.Clear(); }
            if (residue is not null)
            {
                List<uint>? expired = null;
                foreach (var (id, (ground, until)) in residue.Contacts)
                    if (now < until && ground.CombatParticipants?.Contains(CharacterName(player)) != false)
                    {
                        if (!HostileGroundBlocked(player, ground.BuffRow, now)) Consider(ground);
                    }
                    else (expired ??= []).Add(id);
                if (expired is not null)
                    foreach (uint id in expired) residue.Contacts.Remove(id);
                if (residue.Contacts.Count == 0) GroundResidue.Remove(player);
            }

            void Consider(MonsterPlacedObjects.Ground ground)
            {
                if (standing.GetValueOrDefault(ground.BuffRow) is { } best)
                {
                    long strength = Strength(ground), strongest = Strength(best);
                    if (strength < strongest || strength == strongest && ground.Id > best.Id) return;
                }
                standing[ground.BuffRow] = ground;
            }
            if (standing.GetValueOrDefault(MercenaryToxicPodBuff) is { } spores)
                standing[MercenaryToxicPodBuff] = spores with
                {
                    Stats = new Dictionary<uint, int>
                    {
                        [Stat.RainOfSporesVinesMovementSpeedPlusPctFinal] = (int)Math.Max(sporeSlow, sporeCap),
                        [Stat.BaseChaosDamageTakenPerMinute] = ActorScale.Saturate(sporeDamage),
                    },
                };
            if (extraConsecrated is { Count: > 0 } || groundIndex is not null)
                StepConsecratedGroundRegen(area, extraConsecrated, groundIndex, CharacterName(player), now, (id, life) =>
                {
                    if (area.Owned)
                        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, life));
                    else
                    {
                        bytes.World(id, InstanceProtocol.LifeUpdate(id, life));
                        (peerLifeUpdates ??= []).Add((id, life));
                    }
                });
            SampleWickerRighteousFire(area, wickerBurns, playerAt, now, exposed, standing);
            bool onBurning = (contact & GroundContact.Burning) != 0;
            bool burningChanged = player.OnBurningGround != onBurning;
            player.OnBurningGround = onBurning;
            if (burningChanged) SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
            SetGroundContact(player, GroundContactSource.MonsterSkill, contact);
            player.InCausticCloud = inCaustic;
            SetPlayerInHostileSmoke(player, inSmoke);
            if (burningChanged && PlayerStat(player, Stat.MovementSpeedPlusPctWhileOnBurningGround) != 0)
            {
                MarkPlayerStats(player, PlayerStatStep.Sources);
                RecomputePoolsAndSpeed(player);
            }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        if (peerLifeUpdates is not null)
        {
            foreach (var peer in AreaPlayers(player))
            {
                if (ReferenceEquals(peer, player) || !ReferenceEquals(peer.Area, area) || peer.Closed || peer.LeavingArea) continue;
                await SendWorldBatch(peer, [], admission =>
                {
                    if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) return null;
                    var peerBytes = new WorldRecordBuilder(peer, admission);
                    foreach (var (id, life) in peerLifeUpdates)
                        peerBytes.World(id, InstanceProtocol.LifeUpdate(id, life));
                    return peerBytes.Count > 0 ? peerBytes.Build() : null;
                });
            }
        }
        foreach (var (row, ground) in standing)
        {
            if (!CurrentGameWork || !ReferenceEquals(player.Area, area) || player.LeavingArea || player.Closed) break;
            var existingHolder = holders.GetValueOrDefault(row);
            var scaled = ground is null || HostileGroundBlocked(player, row, AreaTime(player))
                ? null : ScaleHostileGroundStats(player, row, ground.Stats, existingHolder);
            if (scaled is null)
            {
                if (existingHolder is not null)
                {
                    await ReleasePlayerDebuff(player, existingHolder);
                    holders.TryRemove(KeyValuePair.Create(row, existingHolder));
                }
                continue;
            }
            var holder = existingHolder ?? holders.GetOrAdd(row, static _ => new object());
            // The native vine aura expects a pod actor. These ground patches have no actor to tether to.
            // Keep the holder and both stats server-side, without sending the actor-bound buff.
            await HoldPlayerDebuff(player, holder, row == MercenaryToxicPodBuff ? (ushort)0 : row,
                ground!.Owner, scaled);
        }
    }

    static int ScaleGroundStat(int value, long effect, int cap) =>
        (int)Int128.Clamp((Int128)value * Int128.Max(0, (Int128)100 + effect) / 100, 0, cap);

    internal static IReadOnlyDictionary<uint, int>? ScaleHostileGroundStats(Player player, ushort row,
        IReadOnlyDictionary<uint, int> stats, object? holder = null)
    {
        if (row == BurningGroundBuff)
        {
            int effect = PlayerStat(player, Stat.BurningGroundEffectOnSelfPlusPct);
            if (!stats.TryGetValue(Stat.BaseFireDamageTakenPerMinute, out int burn))
                return effect <= -100 ? null : stats;
            int scaled = ScaleGroundStat(burn, effect, int.MaxValue);
            if (scaled == 0) return null;
            if (scaled == burn) return stats;
            return ReuseOrScaleGroundStats(player, holder, row, stats, Stat.BaseFireDamageTakenPerMinute, scaled);
        }
        if (row == ChilledGroundBuff)
        {
            if (!stats.TryGetValue(Stat.ActionSpeedMinusPctFromChill, out int chill)) return stats;
            long effect = (long)PlayerStat(player, Stat.ChilledGroundEffectOnSelfPlusPct)
                + PlayerElementalAilments.EffectOnSelfPctRaw(
                    PlayerElementalAilments.Kind.Chill, s => PlayerStat(player, s));
            int scaled = ScaleGroundStat(chill, effect, 30);
            if (scaled == 0) return null;
            if (scaled == chill) return stats;
            return ReuseOrScaleGroundStats(player, holder, row, stats, Stat.ActionSpeedMinusPctFromChill, scaled);
        }
        if (row == ShockedGroundBuff)
        {
            if (!stats.TryGetValue(Stat.BaseDamageTakenPlusPctFromShock, out int shock)) return stats;
            long effect = (long)PlayerStat(player, Stat.ShockedGroundEffectOnSelfPlusPct)
                + PlayerElementalAilments.EffectOnSelfPctRaw(
                    PlayerElementalAilments.Kind.Shock, s => PlayerStat(player, s));
            int cap = PlayerShockCap(player);
            int scaled = ScaleGroundStat(shock, effect, cap);
            if (scaled == 0) return null;
            if (scaled == shock) return stats;
            return ReuseOrScaleGroundStats(player, holder, row, stats, Stat.BaseDamageTakenPlusPctFromShock, scaled);
        }
        return stats;
    }

    static IReadOnlyDictionary<uint, int> ReuseOrScaleGroundStats(Player player, object? holder, ushort row,
        IReadOnlyDictionary<uint, int> stats, uint statKey, int scaled)
    {
        if (holder is not null && DebuffsOf.TryGetValue(player, out var set))
        {
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, player.Area))
                {
                    for (int i = 0; i < set.Active.Count; i++)
                    {
                        var held = set.Active[i];
                        if (!ReferenceEquals(held.Holder, holder) || held.Row != row) continue;
                        var existing = held.RawHinderStats ?? held.Stats;
                        if (existing.Count == stats.Count && MatchesWithOverride(existing, stats, statKey, scaled))
                            return existing;
                        break;
                    }
                }
            }
        }
        return new Dictionary<uint, int>(stats) { [statKey] = scaled };
    }

    static bool MatchesWithOverride(IReadOnlyDictionary<uint, int> existing, IReadOnlyDictionary<uint, int> stats,
        uint overrideKey, int overrideValue)
    {
        if (stats.Count == 1)
            return existing.TryGetValue(overrideKey, out int only) && only == overrideValue;
        foreach (var (key, value) in stats)
        {
            int expected = key == overrideKey ? overrideValue : value;
            if (!existing.TryGetValue(key, out int current) || current != expected) return false;
        }
        return true;
    }

    internal static bool HostileGroundBlocked(Player player, ushort row, double now)
    {
        var unaffected = UnaffectedByGround(player);
        return row switch
        {
            BurningGroundBuff => unaffected.Burning,
            ChilledGroundBuff => unaffected.Chilled
                || player.ElementalAilments.IsImmune(PlayerElementalAilments.Kind.Chill)
                || player.ElementalAilments.IsProtected(PlayerElementalAilments.Kind.Chill, now)
                || PlayerStat(player, Stat.AvoidChillPct) >= 100
                || PlayerStat(player, Stat.AvoidAllElementalStatusPct) >= 100,
            ShockedGroundBuff => unaffected.Shocked
                || player.ElementalAilments.IsImmune(PlayerElementalAilments.Kind.Shock)
                || player.ElementalAilments.IsProtected(PlayerElementalAilments.Kind.Shock, now)
                || PlayerStat(player, Stat.AvoidShockPct) >= 100
                || PlayerStat(player, Stat.AvoidAllElementalStatusPct) >= 100,
            _ => false,
        };
    }

    internal static double BurningGroundEffectFactor(Player player) =>
        DamageFactor(PlayerStat(player, Stat.BurningGroundEffectOnSelfPlusPct));

    public static Task SyncHostileGroundBuff(Player player, object holder, ushort row, uint owner,
        IReadOnlyDictionary<uint, int>? stats)
    {
        if (stats is null || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
            || player.Immune || player.PendingTransfer is not null || InGracePeriod(player)
            || HostileGroundBlocked(player, row, AreaTime(player))
            || ScaleHostileGroundStats(player, row, stats, holder) is not { } scaled)
            return ReleasePlayerDebuff(player, holder);
        return HoldPlayerDebuff(player, holder, row, owner, scaled);
    }

    // A ground's strength: its damage a minute of every type, chill magnitude, or shock magnitude.
    static long Strength(MonsterPlacedObjects.Ground ground) =>
        ground.Stats.Where(s => s.Key is Stat.ActionSpeedMinusPctFromChill or Stat.ActionSpeedMinusPct or Stat.BaseDamageTakenPlusPctFromShock
            || GroundDamageStat(s.Key)).Sum(s => (long)s.Value) - Math.Min(0, ground.Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

    static bool GroundDamageStat(uint stat) => Stats.Name(stat).EndsWith("_damage_taken_per_minute", StringComparison.Ordinal);
}
