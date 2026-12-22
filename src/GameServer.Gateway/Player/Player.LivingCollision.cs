using GameServer.Core.World;

public sealed partial class Player
{
    /// <summary>A killed monster on a lockstep client, from the kill until its body is out of the client's paths. The
    /// client's monster lives until the death reaches it: it walks on, and in the frame the death is written in
    /// (<see cref="Died"/>) its action is cancelled, so the walker takes that frame's steps and stands (the stop a hit's
    /// recovery makes). Its body then stays in the paths for <see cref="Ticks"/> ticks of the death clip, that frame's
    /// included, and leaves in its own turn of the last one; 0 = with the death itself.</summary>
    sealed class Corpse(SpawnedMonster monster, int ticks)
    {
        public readonly SpawnedMonster Monster = monster;
        public readonly int Ticks = ticks;
        public readonly TaskCompletionSource<double> Death = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>The start of the frame the death was written in, and of the frame whose tick clears the body.</summary>
        public double? Died, Clears;
        /// <summary>Whether the body is in the paths at the start of the frame from <paramref name="start"/>.</summary>
        public bool Blocks(double start) => Died is null || Ticks > 0 && start < Clears + 1e-6;
    }

    readonly Dictionary<uint, Corpse> corpses = [];
    int corpsesAwaitingDeath;
    // The monsters whose death message this lockstep client has been written, by id (DeathWritten).
    readonly Dictionary<uint, SpawnedMonster> deathsWritten = [];

    /// <summary>Whether a kill is committed whose death message is not written yet (read without the lock).</summary>
    public bool CorpseAwaitsDeath => Volatile.Read(ref corpsesAwaitingDeath) > 0;

    /// <summary>Whether this lockstep client currently tracks any dead monsters whose death clip still blocks.</summary>
    public bool HasCorpses => corpses.Count > 0;

    /// <summary>Ids of kept death-clip corpses for this player (typically empty or a handful of recent kills).</summary>
    public IReadOnlyCollection<uint> KeptCorpseIds => corpses.Keys;

    // A dead actor remains in the native pathfinder until its death clip clears its body there. It keeps its walker
    // meanwhile (CorpseWalks): the body is where the client's monster stands. Whether a corpse is kept for the monster
    // after the call: one kept already stays as it is, and none is made for a monster without a body or for one whose
    // death was written before (its body has come and gone). In the area's frame.
    public bool RetainCorpseBody(uint id, SpawnedMonster monster, int ticks)
    {
        if (monster.CorpseConsumed || !Connection.LockstepClient || LivingCollision.Size(monster) < 0
            || monster.NonBlocking || monster.Variety?.PositionedBlocking == false) return false;
        if (CorpseWalks(id, monster)) return true;
        if (DeathWritten(id, monster)) return false;
        ReleaseCorpseBody(id);
        corpses[id] = new(monster, ticks);
        corpsesAwaitingDeath++;
        return true;
    }

    /// <summary>Whether a death message of this monster has been written to this client. The client's monster dies with
    /// the first one, whichever producer writes it (the hit, or the periodic view of the monsters, which can come a
    /// frame before or after it); a later one changes nothing there. In the area's frame.</summary>
    public bool DeathWritten(uint id, SpawnedMonster monster) =>
        deathsWritten.TryGetValue(id, out var written) && ReferenceEquals(written, monster);

    /// <summary>A life message of the monster is being written: its death (0), or life again after one. In the area's frame.</summary>
    public void NoteLifeWritten(uint id, SpawnedMonster monster, uint life)
    {
        if (life == 0) deathsWritten[id] = monster;
        else deathsWritten.Remove(id);
    }

    public void ReleaseCorpseBody(uint id, SpawnedMonster monster)
    {
        if (corpses.TryGetValue(id, out var corpse) && ReferenceEquals(corpse.Monster, monster)) ReleaseCorpseBody(id);
    }

    void ReleaseCorpseBody(uint id)
    {
        if (!corpses.Remove(id, out var corpse)) return;
        if (corpse.Died is null) corpsesAwaitingDeath--;
        corpse.Death.TrySetCanceled();
    }

    /// <summary>Whether this id's kill still waits for its death message. In the area's frame.</summary>
    public bool CorpseAwaitsDeathOf(uint id) => corpses.TryGetValue(id, out var corpse) && corpse.Died is null;

    /// <summary>The corpse's death message is written in <paramref name="frame"/>: its walk ends with that frame's steps
    /// and its death clip starts. The walkers must be stepped up to the frame first. In the area's frame.</summary>
    public void CorpseDied(uint id, (double Start, double End) frame)
    {
        if (!corpses.TryGetValue(id, out var corpse) || corpse.Died is not null) return;
        corpse.Died = frame.Start;
        corpse.Clears = frame.Start + (corpse.Ticks - 1) * (frame.End - frame.Start);
        corpsesAwaitingDeath--;
        corpse.Monster.Walk.Cancel(frame.Start);
        corpse.Death.TrySetResult(frame.Start);
    }

    /// <summary>Completes with the start of the frame the corpse's death message was written in; cancelled when the
    /// corpse is released first. A corpse that is not kept has none.</summary>
    public Task<double>? CorpseDeath(uint id, SpawnedMonster monster) =>
        corpses.TryGetValue(id, out var corpse) && ReferenceEquals(corpse.Monster, monster) ? corpse.Death.Task : null;

    /// <summary>A kept corpse steps with the living walkers (the steps its client still takes). In the area's frame.</summary>
    public bool CorpseWalks(uint id, SpawnedMonster monster) =>
        corpses.TryGetValue(id, out var corpse) && ReferenceEquals(corpse.Monster, monster);

    /// <summary>Whether the corpse's body leaves the paths in its turn of the frame from <paramref name="start"/>.</summary>
    public bool CorpseClears(uint id, double start) =>
        corpses.TryGetValue(id, out var corpse) && corpse.Died is not null && (corpse.Ticks == 0 || start > corpse.Clears - 1e-6);

    public ClientPathfinder.Blocker? MonsterBody(uint id, SpawnedMonster monster, double at)
    {
        if (!LivingCollision.Blocks(monster))
        {
            if (!corpses.TryGetValue(id, out var corpse) || !ReferenceEquals(corpse.Monster, monster)) return null;
            // A caller on the wall clock asks about the frame being sent, as PlayerWalk.Position does.
            if (!corpse.Blocks(Connection.LockstepFrame is { } frame ? Math.Min(at, frame.Start) : at)) return null;
        }
        var p = monster.Walk.Position(at);
        return new(p.X, p.Y, LivingCollision.Size(monster));
    }

    BlockerSet? correctionBlockers;

    public IReadOnlyList<ClientPathfinder.Blocker> CorrectionBlockers()
    {
        var result = new List<ClientPathfinder.Blocker>(PlayerStationaryBlockers);
        // A lockstep client moves nobody out of another player's body, so neither does its estimate.
        if (IsPhasing || Connection.LockstepClient) return result;
        // Deterministic arrival arbitration: the later actor moves, instead of both choosing the same exit.
        foreach (var peer in Instance?.PlayersExcept(Id) ?? [])
            if (peer.Id < Id && peer.PlayerLife > 0 && peer.Walk.Position(peer.Frames.Now(peer)) is var at)
                result.Add(new(at.X, at.Y, LivingCollision.PlayerSize));
        if (result.Count == 0) return result;
        var set = correctionBlockers ??= new();
        set.Reset(result);
        return set;
    }

    /// <summary>What stands in a monster's way now. Inside a pass its frame answers. Outside one (an order placed at
    /// its send gate, a skill's walk) the bodies are read each time, and the frame made from them is kept for as long as
    /// they read the same: a crowd's orders of one client frame would otherwise each index every body again.</summary>
    public IReadOnlyList<ClientPathfinder.Blocker> MonsterBlockers(uint self)
    {
        if (Instance?.World.AreaBodies is { } area) return area(self);
        if (monsterFrame is { } frame) return frame.For(self);
        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        double now = Clock.Elapsed.TotalSeconds;
        var read = spareBodies ?? new BodyList();
        spareBodies = null;
        read.Read(this, now, placement: false);
        if (keptFrame is { } kept && kept.Read.Same(read))
        {
            spareBodies = read;
            Connection.Performance.Elapsed(LatencyPhase.BlockerBuild, startedAt);
            return kept.For(self);
        }
        // The frame given up is used by nobody (its views are read only inside the search they were asked for).
        spareBodies = keptFrame?.Read;
        keptFrame = new MonsterBlockerFrame(this, null, read, startedAt);
        return keptFrame.For(self);
    }

    // The caller supplies a new token whenever the ordered membership or any resting
    // blocker changes. Only the changing bodies have to be positioned on a stable pass.
    object? planningRevision;
    MonsterBlockerFrame? lastPlan;
    int planningDormantVersion = -1;
    int planningDormantCount = -1;
    readonly List<(uint Id, int Slot)> planningSlots = [];
    readonly List<(uint Id, SpawnedMonster Monster, int Slot, bool BlocksPlayer)> planningCorpses = [];
    readonly List<(uint Id, SpawnedMonster Monster, int Slot, bool BlocksPlayer)> planningDormant = [];

    static bool HasMovingTotem(IReadOnlyList<TotemState.Totem> totems)
    {
        for (int i = 0; i < totems.Count; i++)
            if (totems[i].Movement is not null) return true;
        return false;
    }

    static bool SameBlockerList(List<ClientPathfinder.Blocker> cached, IReadOnlyList<ClientPathfinder.Blocker> current)
    {
        int count = cached.Count;
        if (count != current.Count) return false;
        for (int i = 0; i < count; i++)
            if (cached[i] != current[i]) return false;
        return true;
    }

    public MonsterBlockerFrame BeginPlanningBlockers(double now, object? revision = null,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)>? changing = null)
    {
        Area.AssertOwner();
        if (monsterFrame is not null || revision is null || changing is null
            || HasMovingTotem(Totems.All) || (Instance?.PlayersExcept(Id).Length ?? 0) != 0)
        {
            planningRevision = null;
            return BeginMonsterBlockerFrame(now);
        }
        if (planningRevision == revision && pooledFrame is { } cached && ReferenceEquals(lastPlan, cached)
            && RefreshPlan(cached, changing, now))
        {
            pooledFrame = null;
            return monsterFrame = cached;
        }
        var frame = BeginMonsterBlockerFrame(now);
        planningSlots.Clear();
        int slot = frame.LivingBodyStart;
        int end = frame.LivingBodyEnd;
        for (int i = 0; i < changing.Count; i++)
        {
            uint id = changing[i].Id;
            while (slot < end && frame.Bodies[slot].Id < id) slot++;
            planningSlots.Add((id, slot < end && frame.Bodies[slot].Id == id ? slot : -1));
        }
        planningCorpses.Clear();
        if (corpses.Count > 0)
        {
            foreach (var (cid, c) in corpses)
                planningCorpses.Add((cid, c.Monster, frame.BodySlotOf(cid), !LivingCollision.PlayerPassesThrough(c.Monster)));
        }
        planningDormant.Clear();
        if (Area.DormantMonsters.Count > 0)
        {
            foreach (var (did, dm) in Area.DormantMonsters)
                planningDormant.Add((did, dm, frame.BodySlotOf(did), !LivingCollision.PlayerPassesThrough(dm)));
        }
        planningDormantVersion = Area.DormantMonsters.Version;
        planningDormantCount = Area.DormantMonsters.Count;
        lastPlan = frame;
        planningRevision = revision;
        return frame;
    }

    bool RefreshPlan(MonsterBlockerFrame frame, IReadOnlyList<(uint Id, SpawnedMonster Monster)> changing, double now)
    {
        if (planningDormantVersion != Area.DormantMonsters.Version || planningDormantCount != Area.DormantMonsters.Count
            || corpses.Count != planningCorpses.Count)
            return false;
        var old = frame.Read;
        var stationary = StationaryBlockers;
        var playerFixed = PlayerStationaryBlockers;
        if (planningSlots.Count != changing.Count || old.Phasing != IsPhasing
            || (old.Phasing && !ReferenceEquals(frame.ForPlayer, PhasingBlockers))
            || old.Player.HasValue != (Connection.PlayerSent && PlayerLife > 0 && !IsPhasing)
            || old.HasSeparatePlayerFixed != !ReferenceEquals(stationary, playerFixed)
            || !SameBlockerList(old.Fixed, stationary)
            || old.HasSeparatePlayerFixed && !SameBlockerList(old.PlayerFixed, playerFixed))
            return false;
        int copyCount = old.Copies.Count;
        for (int i = 0; i < changing.Count; i++)
        {
            var (id, m) = changing[i];
            var slot = planningSlots[i];
            if (slot.Id != id || LivingCollision.Blocks(m) != (slot.Slot >= 0)) return false;
            if (slot.Slot < 0) continue;
            int monsterIndex = slot.Slot - copyCount;
            if (slot.Slot >= frame.Bodies.Count || (uint)monsterIndex >= (uint)old.Monsters.Count) return false;
            var before = frame.Bodies[slot.Slot];
            if (id != before.Id || LivingCollision.Size(m) != before.Size
                || LivingCollision.PlayerPassesThrough(m) == old.Monsters[monsterIndex].BlocksPlayer) return false;
            var at = m.Walk.Position(now);
            if (at.X != before.X || at.Y != before.Y) frame.Move(id, at.X, at.Y);
        }
        for (int i = 0; i < planningCorpses.Count; i++)
        {
            var (cid, cm, cslot, cBlocksPlayer) = planningCorpses[i];
            if (!corpses.TryGetValue(cid, out var c) || !ReferenceEquals(c.Monster, cm)) return false;
            if (!Area.Monsters.TryGetValue(cid, out var live) || !ReferenceEquals(live, cm) || !(cm.Dead || cm.Life == 0))
                return false;
            if (LivingCollision.PlayerPassesThrough(cm) == cBlocksPlayer) return false;
            var body = MonsterBody(cid, cm, now);
            if (body is not { } b)
            {
                if (cslot >= 0) return false;
                continue;
            }
            if (cslot < 0 || cslot >= frame.Bodies.Count) return false;
            var before = frame.Bodies[cslot];
            if (cid != before.Id || b.Size != before.Size) return false;
            if (b.X != before.X || b.Y != before.Y) frame.Move(cid, b.X, b.Y);
        }
        for (int i = 0; i < planningDormant.Count; i++)
        {
            var (did, dm, dslot, dBlocksPlayer) = planningDormant[i];
            if (!Area.DormantMonsters.TryGetValue(did, out var live) || !ReferenceEquals(live, dm)) return false;
            if (LivingCollision.PlayerPassesThrough(dm) == dBlocksPlayer) return false;
            var body = MonsterBody(did, dm, now);
            if (body is not { } b)
            {
                if (dslot >= 0) return false;
                continue;
            }
            if (dslot < 0 || dslot >= frame.Bodies.Count) return false;
            var before = frame.Bodies[dslot];
            if (did != before.Id || b.Size != before.Size) return false;
            if (b.X != before.X || b.Y != before.Y) frame.Move(did, b.X, b.Y);
        }
        if (old.Player.HasValue)
        {
            var at = Walk.Position(now);
            frame.MovePlayer(at.X, at.Y);
        }
        return true;
    }

    // The table resets LifeChanged on every join (including assignment of the same body).
    // Keep the area index in the gateway so a module reload can replace the destination
    // without retaining module code or adding another listener.
    sealed class LifeObserver(uint id, SpawnedMonster monster, HashSet<uint> changed)
    {
        public uint Id = id;
        public HashSet<uint> Changed = changed;
        bool alive = monster.Life > 0;

        public void Mark()
        {
            if (alive == (monster.Life > 0)) return;
            alive = monster.Life > 0;
            Changed.Add(Id);
        }
    }

    public static void TrackMonsterLife(uint id, SpawnedMonster monster, HashSet<uint> changed)
    {
        if (monster.LifeChanged?.Target is LifeObserver existing)
        {
            existing.Id = id;
            existing.Changed = changed;
        }
        else monster.LifeChanged += new LifeObserver(id, monster, changed).Mark;
    }

    // Proposed spawns use StepsWithBodies (even for a phasing or nonblocking actor), never dormant
    // actors or retained corpses. A view is borrowed for the synchronous placement search only.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, PlacementGrid> PlacementGrids = new();

    public IReadOnlyList<ClientPathfinder.Blocker> MonsterPlacementBlockers(uint self) =>
        PlacementGrids.GetOrCreateValue(Area).Read(this, self, Clock.Elapsed.TotalSeconds);

    /// <summary>Extend the current placement view after an admission. Unknown roster mutations, including
    /// replacements and a wake from dormancy, invalidate the roster even if its count stays the same.</summary>
    public void MonsterAdmitted(uint id, SpawnedMonster monster)
    {
        if (PlacementGrids.TryGetValue(Area, out var grid)) grid.Admit(Area, id, monster);
    }

    sealed class PlacementGrid
    {
        readonly BlockerSet bodies = new(), fixedSet = new();
        readonly List<(uint Id, SpawnedMonster Monster)> roster = [];
        IReadOnlyList<ClientPathfinder.Blocker>? stationary;
        int version = -1, next;

        public void Admit(GameArea area, uint id, SpawnedMonster monster)
        {
            if (version + 1 != area.MonstersVersion || roster.Count + 1 != area.Monsters.Count
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)) return;
            roster.Add((id, monster));
            version++;
        }

        void Put(ClientPathfinder.Blocker body)
        {
            if (next == bodies.Count) bodies.Add(body);
            else if (bodies[next] != body) bodies.Replace(next, body);
            next++;
        }

        public IReadOnlyList<ClientPathfinder.Blocker> Read(Player owner, uint self, double now)
        {
            var area = owner.Area;
            if (version != area.MonstersVersion || roster.Count != area.Monsters.Count)
            {
                roster.Clear();
                foreach (var (id, m) in area.Monsters) roster.Add((id, m));
                version = area.MonstersVersion;
            }
            var fixedBodies = owner.StationaryBlockers;
            if (!ReferenceEquals(stationary, fixedBodies))
            {
                stationary = fixedBodies;
                bodies.Reset(fixedBodies);
            }
            next = fixedBodies.Count;
            int exclude = -1;
            bool phasing = area.Monsters.TryGetValue(self, out var mover) && LivingCollision.Phases(mover);
            if (phasing) fixedSet.Reset(fixedBodies);
            var others = owner.Instance?.PlayersExcept(owner.Id);
            if (others is not null)
                foreach (var peer in others)
                    if (peer.PlayerLife > 0)
                    {
                        var at = peer.Walk.Position(now);
                        ClientPathfinder.Blocker body = new(at.X, at.Y, LivingCollision.PlayerSize);
                        if (phasing) fixedSet.Add(body);
                        else Put(body);
                    }
            if (phasing) return fixedSet;
            if (owner.Connection.PlayerSent && owner.PlayerLife > 0 && !owner.IsPhasing)
            {
                var at = owner.Walk.Position(now);
                Put(new(at.X, at.Y, LivingCollision.PlayerSize));
            }
            AddTotems(owner);
            if (others is not null)
                foreach (var peer in others)
                    if (peer.PlayerLife > 0) AddTotems(peer);
            // A send gate may have yielded between proposals. Sample current positions and visibility,
            // but leave unchanged slots and buckets alone. Admissions append in constant time.
            for (int i = 0; i < roster.Count; i++)
            {
                var (id, m) = roster[i];
                if (!LivingCollision.StepsWithBodies(m)) continue;
                if (id == self) exclude = next;
                var at = m.Walk.Position(now);
                Put(new(at.X, at.Y, LivingCollision.Size(m)));
            }
            for (int i = next; i < bodies.Count; i++) bodies.Remove(i);
            return exclude < 0 ? bodies : bodies.Without(exclude);

            void AddTotems(Player player)
            {
                foreach (var totem in player.Totems.All)
                {
                    if (totem.Movement is not { } movement || !totem.Alive(now)) continue;
                    if (totem.Id == self) exclude = next;
                    var at = movement.Path.Position(now);
                    Put(new(at.X, at.Y, totem.BodySize));
                }
            }
        }
    }

    /// <param name="throughBodies">Its walk goes through living bodies (<see cref="MonsterMovement.ThroughBodies"/>).</param>
    public PlayerWalk NewMonsterWalk(uint id, int x, int y, double speed, int size, bool unique, bool throughBodies = false) =>
        NewMonsterWalk(id, x, y, speed, size, unique, throughBodies, airborne: false);

    public PlayerWalk NewFlyingMonsterWalk(uint id, int x, int y, double speed, int size) =>
        NewMonsterWalk(id, x, y, speed, size, unique: false, throughBodies: true, airborne: true);

    PlayerWalk NewMonsterWalk(uint id, int x, int y, double speed, int size, bool unique, bool throughBodies, bool airborne)
    {
        int clampedSize = Math.Max(0, size);
        int w = Layout.GridW > 0 ? Layout.GridW : 4096;
        int h = Layout.GridH > 0 ? Layout.GridH : 4096;
        var walk = new PlayerWalk(x, y, Math.Max(1, speed), (cx, cy) => (airborne && Layout.Sight is { } sight
                ? sight(cx, cy) != 0 : Layout.WalkableFor(cx, cy, clampedSize))
            && (Barrier is not { Count: > 0 } b || !b.Contains((cx, cy))),
            w, h,
            () => size < 0 || throughBodies ? StationaryBlockers : MonsterBlockers(id), clampedSize,
            // The client's budget for this mover (0x141e50f90): 1000 expansions for a unique, 100 for any other monster.
            limit: unique ? ClientPathfinder.SearchLimit.Expansions1000 : ClientPathfinder.SearchLimit.Expansions100, sight: Layout.Sight)
        { FrameOf = LockstepFrameOf, SkipFrameAtRest = true };
        if (Layout.Level is { } level && level.Width == w && level.Height == h)
        {
            byte[] gridCells = airborne ? level.Projectile : level.Walk;
            if (gridCells.Length == w * h)
                walk.SetFastWalkGrid(gridCells, airborne ? (byte)1 : (byte)Math.Min(255, clampedSize + 1), () => Barrier);
        }
        return walk;
    }
}
