using System.Diagnostics;
using GameServer.Core.Diagnostics;

/// <summary>
/// An area instance's world as one object the area owns: its entities and their data (stores), its timers, events,
/// systems, input and output, and its randomness. Players are entities in it; connections are only the pipes their
/// sessions use. The frame (<see cref="Step"/>) runs on the area's driver (AreaFrames), one area per worker at a time, so
/// frame-owned state needs no locks; cross-thread entry points such as <see cref="Defer"/>,
/// <see cref="PreloadedObjectTypes"/>, and <see cref="Store{T}"/> synchronize. Parallel work inside a frame goes through
/// AreaJobs. Modules add their stores, systems, events, timers and commands with themselves as the source, and Drop removes
/// them all when the module unloads.
/// </summary>
public sealed class GameArea(ulong seed) : IHasComponents
{
    public Components Components { get; } = new();
    /// <summary>The area's seed: the first player's (an area made before anyone came takes theirs then).</summary>
    public ulong Seed { get; internal set; } = seed;
    /// <summary>The league this area instance belongs to (set when the area is created for its first player).</summary>
    public LeagueRuntime? League { get; internal set; }
    public readonly Entities Entities = new();
    public readonly AreaEvents Events = new();
    public readonly AreaSystems Systems = new();
    public readonly AreaCommands Commands = new();
    public readonly AreaOutput Output = new();
    /// <summary>The frame's changes to the shared world, written once to every player at its end (AreaDelta).</summary>
    public AreaDelta Delta => field ??= new(this);
    /// <summary>The monsters' Life component: what changed, written at the frame's end (AreaLife).</summary>
    public AreaLife Life => field ??= new(this);
    /// <summary>The entities' Stats component: what changed, written at the frame's start (AreaStats).</summary>
    public AreaStats Stats => field ??= new(this);
    /// <summary>The entities' Buffs component: what changed, written at the frame's start (AreaBuffs).</summary>
    public AreaBuffs Buffs => field ??= new(this);
    /// <summary>What the area wrote of its objects, for a client that joins (AreaObjectRecords).</summary>
    public AreaObjectRecords Objects => field ??= new(this);
    /// <summary>The area was generated (its monsters and objects placed): once, by its first player (GameEvents.AreaGenerated).</summary>
    public bool Generated { get; set; }
    /// <summary>The connection generating the area right now, until it has run GameEvents.AreaGenerated. One that dies or
    /// throws before that leaves the latch set with nothing placed: it is cleared when that connection leaves, so the
    /// next player generates the area instead of entering an empty one.</summary>
    public Player? GeneratedBy { get; set; }
    public readonly AreaZones Zones = new(new AreaGrid());
    /// <summary>The area's awake monsters (and the players' minions in it) by object id.</summary>
    public MonsterTable Monsters => field ??= new(this);
    /// <summary>Created, untargetable monsters waiting to emerge: their bodies exist before they rise into Monsters.
    /// The field type is part of the published mod ABI; keep it <see cref="SortedDictionary{TKey, TValue}"/> even
    /// though the instance is a <see cref="DormantMonsterTable"/>. Legacy writes through this base-typed field bypass
    /// the subclass methods, so the table detects them when <see cref="DormantMonsterTable.Version"/> is read.</summary>
    public readonly SortedDictionary<uint, SpawnedMonster> DormantMonsters = new DormantMonsterTable();
    /// <summary>Revisioned view of <see cref="DormantMonsters"/> for code in this build: writes through it advance
    /// <see cref="DormantMonsterTable.Version"/> immediately, and the version also observes direct legacy writes, so
    /// remaining-monster and boss indexes refresh for both.</summary>
    public DormantMonsterTable DormantRoster => (DormantMonsterTable)DormantMonsters;
    /// <summary>The area's other monsters waiting to emerge, and its emerge watch.</summary>
    public readonly EmergeGround EmergeGround = new();
    /// <summary>The monster types the area's clients were told (S→C 0x20 "Id@level"; a create of the type needs it).</summary>
    public readonly HashSet<(int Row, byte Level)> MonsterTypes = [];
    /// <summary>Static object type hashes preloaded for this instance (S→C 0x001d v1 and S→C 0x0023), preserved across
    /// re-entry and party join so new entrants preload accumulated non-monster types during area load. Concurrent because
    /// <see cref="Program.EndWorldFrame"/> writes co-op connections in parallel.</summary>
    public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, byte> PreloadedObjectTypes = [];
    /// <summary>Active subsets of <see cref="Monsters"/> with running DoTs, recent ignites, or attacker slows so per-tick
    /// and per-hit checks run in O(active) instead of scanning every monster in the area.</summary>
    public readonly HashSet<uint> RecentlyIgnitedMonsters = [];
    public readonly HashSet<uint> ActiveIgniteMonsters = [];
    public readonly HashSet<uint> ActiveBleedMonsters = [];
    public readonly HashSet<uint> ActivePoisonMonsters = [];
    public readonly HashSet<uint> ActiveLeechReflectionMonsters = [];
    public readonly HashSet<uint> ActiveDecayMonsters = [];
    public readonly HashSet<uint> ActiveHeraldBurnMonsters = [];
    public readonly HashSet<uint> ActiveAilmentMonsters = [];
    public readonly HashSet<uint> SlowedAttackers = [];
    public bool HasProliferatedAilments;
    public bool HasProliferatedIgnites;
    public bool HasSpiderWebs;
    public bool HasRampageBlinds;

    public bool HasActiveDots =>
        ActiveIgniteMonsters.Count > 0 || ActiveBleedMonsters.Count > 0 || ActivePoisonMonsters.Count > 0
        || ActiveLeechReflectionMonsters.Count > 0 || ActiveDecayMonsters.Count > 0
        || MonsterContagion.AnyApplied || MonsterEssenceDrain.AnyApplied;

    // Order-preserving living-monster cache so 30 Hz movement, collision, blocker, and regen loops do not scan
    // thousands of dead corpses remaining in Monsters for corpse skills. Also maintains the active living-summon
    // subset and a lazy dead-monster (corpse) list with zero per-tick allocations.
    readonly List<(uint Id, SpawnedMonster Monster)> livingMonsters = [];
    readonly List<(uint Id, SpawnedMonster Monster)> livingSummons = [];
    readonly List<(uint Id, SpawnedMonster Monster)> deadMonsters = [];
    // Monsters whose public Dead field and Life == 0 disagree (!Dead && Life == 0, or Dead && Life > 0).
    // Normally empty; tracked so direct writes to the public Dead field invalidate caches without breaking binary compat.
    readonly List<SpawnedMonster> transitionalMonsters = [];
    int livingSyncedCount = -1;
    int livingSyncedVersion = -1;
    int deadSyncedCount = -1;
    int deadSyncedVersion = -1;
    int deadSyncedLivingCount = -1;
    public int MonstersVersion;
    public long MonsterMotionRevision { get; internal set; }

    /// <summary>Observe steps through a cutoff before settlement or replacement of the current path.</summary>
    public event Action<SpawnedMonster, double>? MonsterWalking;
    public void SampleMonsterPath(SpawnedMonster monster, double at) => MonsterWalking?.Invoke(monster, at);

    /// <summary>Raised synchronously after a placement replaces a monster's path, before another system can sample it.</summary>
    public event Action<SpawnedMonster, double>? MonsterPlaced;
    internal void NotifyMonsterPlaced(SpawnedMonster monster, double at) => MonsterPlaced?.Invoke(monster, at);

    /// <summary>Raised after a team transition changes whether the monster is hostile.</summary>
    public event Action<SpawnedMonster, double>? MonsterHostilityChanged;
    internal void NotifyMonsterHostilityChanged(SpawnedMonster monster, double at) =>
        MonsterHostilityChanged?.Invoke(monster, at);

    /// <summary>Notifies area motion caches (e.g. blocker frame samples) that a monster's sleep/motion state changed.</summary>
    public void NoteMonsterMotion() => MonsterMotionRevision++;

    // Life reaching zero and the death flag can be committed on different steps. Neither changes table size.
    internal void MonsterLifeStateChanged(bool restored)
    {
        MonsterMotionRevision++;
        deadSyncedCount = -1;
        if (restored) livingSyncedCount = -1; // compaction alone cannot put a recovered body back
    }

    /// <summary>Living summoned monsters (those with <see cref="SpawnedMonster.SummonerId"/> set), refreshed by
    /// <see cref="SyncLivingMonsters"/> with zero allocations.</summary>
    public IReadOnlyList<(uint Id, SpawnedMonster Monster)> LivingSummons => livingSummons;

    /// <summary>True when at least one dead monster (corpse) is currently held in <see cref="Monsters"/>, after
    /// <see cref="SyncLivingMonsters"/> has run.</summary>
    public bool HasDeadMonsters => Monsters.Count > livingMonsters.Count;

    /// <summary>Living monsters in ascending object id order. Rebuilt only when Monsters' count or version changes;
    /// dead entries are compacted in place in O(living) with zero allocations. Also refreshes <see cref="LivingSummons"/>.</summary>
    public List<(uint Id, SpawnedMonster Monster)> SyncLivingMonsters()
    {
        int count = Monsters.Count;
        int version = MonstersVersion;
        bool rebuild = count != livingSyncedCount || version != livingSyncedVersion;
        if (!rebuild && transitionalMonsters.Count > 0)
        {
            for (int i = 0; i < transitionalMonsters.Count; i++)
            {
                var t = transitionalMonsters[i];
                if (!t.Dead && t.Life > 0) { rebuild = true; deadSyncedCount = -1; break; }
            }
        }
        if (rebuild)
        {
            livingMonsters.Clear();
            livingSummons.Clear();
            transitionalMonsters.Clear();
            foreach (var (id, m) in Monsters)
                if (!m.Dead && m.Life > 0)
                {
                    livingMonsters.Add((id, m));
                    if (m.SummonerId is not null) livingSummons.Add((id, m));
                }
                else if (m.Dead != (m.Life == 0))
                {
                    transitionalMonsters.Add(m);
                }
            livingSyncedCount = count;
            livingSyncedVersion = version;
            return livingMonsters;
        }
        livingSummons.Clear();
        int write = 0;
        int n = livingMonsters.Count;
        for (int i = 0; i < n; i++)
        {
            var entry = livingMonsters[i];
            var m = entry.Monster;
            if (!m.Dead && m.Life > 0)
            {
                if (write != i) livingMonsters[write] = entry;
                write++;
                if (m.SummonerId is not null) livingSummons.Add(entry);
            }
            else if (m.Dead != (m.Life == 0))
            {
                transitionalMonsters.Add(m);
            }
        }
        if (write < n) livingMonsters.RemoveRange(write, n - write);
        return livingMonsters;
    }

    /// <summary>Bumped whenever <see cref="SyncDeadMonsters"/> observes a dead-membership change.</summary>
    public int DeadMonstersRevision;

    /// <summary>Dead monsters (corpses) in ascending object id order. Returns empty in O(1) when
    /// <see cref="HasDeadMonsters"/> is false; otherwise rebuilt lazily when monster count, version, or living count changes.</summary>
    public List<(uint Id, SpawnedMonster Monster)> SyncDeadMonsters(bool livingAlreadySynced = false)
    {
        if (!livingAlreadySynced) SyncLivingMonsters();
        int count = Monsters.Count;
        int livingCount = livingMonsters.Count;
        if (count <= livingCount)
        {
            if (deadMonsters.Count > 0)
            {
                deadMonsters.Clear();
                DeadMonstersRevision++;
            }
            deadSyncedCount = count;
            deadSyncedVersion = MonstersVersion;
            deadSyncedLivingCount = livingCount;
            return deadMonsters;
        }
        int version = MonstersVersion;
        bool rebuild = count != deadSyncedCount || version != deadSyncedVersion || livingCount != deadSyncedLivingCount;
        if (!rebuild && transitionalMonsters.Count > 0)
        {
            for (int i = 0; i < transitionalMonsters.Count; i++)
            {
                var t = transitionalMonsters[i];
                if (t.Dead && t.Life == 0) { rebuild = true; break; }
            }
        }
        if (rebuild)
        {
            deadMonsters.Clear();
            transitionalMonsters.Clear();
            foreach (var (id, m) in Monsters)
                if (m.Dead && m.Life == 0) deadMonsters.Add((id, m));
                else if (m.Dead != (m.Life == 0)) transitionalMonsters.Add(m);
            deadSyncedCount = count;
            deadSyncedVersion = version;
            deadSyncedLivingCount = livingCount;
            DeadMonstersRevision++;
            return deadMonsters;
        }
        // Compact out any corpse whose public Dead field was cleared directly (or whose life was restored).
        int write = 0;
        int n = deadMonsters.Count;
        for (int i = 0; i < n; i++)
        {
            var entry = deadMonsters[i];
            var m = entry.Monster;
            if (m.Dead && m.Life == 0)
            {
                if (write != i) deadMonsters[write] = entry;
                write++;
            }
            else if (m.Dead != (m.Life == 0))
            {
                transitionalMonsters.Add(m);
            }
        }
        if (write < n)
        {
            deadMonsters.RemoveRange(write, n - write);
            DeadMonstersRevision++;
        }
        return deadMonsters;
    }
    /// <summary>Where the walkers stand, by grid cell (AreaGrid): set by the movement phase each frame, and a monster as it
    /// joins the area.</summary>
    public AreaGrid Grid => Zones.Grid;

    /// <summary>Extra margin for near queries. NearWalkers also includes paths that can exceed it.</summary>
    public const int WalkSlack = 8;

    // Historical effects can replay an instant older than the grid's last retained walk.
    public void CollectNearbyMonsters((int X, int Y) at, double radius, double when, List<EntityId> into)
    {
        if (when >= Grid.HistoryStart) Grid.NearWalkers(at, (int)Math.Ceiling(radius) + WalkSlack, into);
        else foreach (uint id in Monsters.Keys) into.Add(new(id));
    }

    /// <summary>The living monsters whose body may reach within <paramref name="radius"/> of <paramref name="at"/>, in id
    /// order (as the table's): the few grid cells the radius covers (AreaGrid), never a pass over every monster. A query
    /// for hits, aggro, collision and anything else near a point; the caller keeps its exact distance test. Monsters marked
    /// <see cref="SpawnedMonster.NonTargetable"/> are left out unless <paramref name="includeNonTargetable"/> asks for the
    /// physical bodies too (collision and resync checks).</summary>
    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((int X, int Y) at, double radius) =>
        MonstersNear(at, radius, Time, includeNonTargetable: false);

    /// <summary>As <see cref="MonstersNear((int X, int Y), double)"/>, optionally including monsters that are only bodies
    /// for collision/resync (<see cref="SpawnedMonster.NonTargetable"/>).</summary>
    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((int X, int Y) at, double radius, bool includeNonTargetable) =>
        MonstersNear(at, radius, Time, includeNonTargetable);

    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((int X, int Y) at, double radius, double when) =>
        MonstersNear(at, radius, when, includeNonTargetable: false);

    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((int X, int Y) at, double radius, double when, bool includeNonTargetable)
    {
        var near = new List<EntityId>();
        CollectNearbyMonsters(at, radius, when, near);
        near.Sort();
        foreach (var id in near)
            if (Monsters.TryGetValue(id.Value, out var m) && (includeNonTargetable || !m.NonTargetable))
                yield return new(id.Value, m);
    }

    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((double X, double Y) at, double radius) =>
        MonstersNear(((int)Math.Round(at.X), (int)Math.Round(at.Y)), radius + 1);
    public AreaTimers Timers => timers ?? StartTimers();
    volatile AreaTimers? timers;

    AreaTimers StartTimers()
    {
        lock (PlayerEntityGate) return timers ??= new(Entities, PlayerEntityGate, EffectEnded);
    }

    /// <summary>Install deferred work only while its original player still owns the entity.
    /// A transfer can leave a live entity temporarily absent from the roster.</summary>
    public AreaTimer AddPlayerTimer(Player.AreaRegistration registration, AreaTimer timer)
    {
        lock (PlayerEntityGate)
        {
            if (timer.Owner is { } id && (playerEntities.TryGetValue(id, out var owner)
                ? owner == registration.Entity : registration.CurrentEntity(this)))
            {
                if (registration.EntityOwner is { HasClient: false }) timer.UnframedOwner = registration.Entity;
                if (owner is null && !timer.Done) TrackEntrant(id, registration.Entity);
                return Timers.Add(timer, Frame);
            }
        }
        timer.Cancel();
        return timer;
    }

    // A queued effect belongs to the entity just as an installed timer or component does.
    // Keep its marker through a roster gap until the frame accepts or rejects the work.
    public void DeferPlayerEffect(EntityId id, Player.AreaRegistration entity, Action<GameArea> work)
    {
        lock (PlayerEntityGate) entity.PendingEffects++;
        Defer(a =>
        {
            try { work(a); }
            finally
            {
                lock (PlayerEntityGate)
                    if (--entity.PendingEffects == 0) EffectEnded(id);
            }
        });
    }

    // The same player can leave the roster and resume a failed transfer without losing
    // its gameplay state. A different player reusing the id starts with empty stores,
    // even if the old connection is still framed or has already left the roster.
    internal readonly Lock PlayerEntityGate = new();
    // Buff and stat writers can read the current identity without taking the timer lock.
    readonly System.Collections.Concurrent.ConcurrentDictionary<EntityId, Player.AreaRegistration> playerEntities = new();
    volatile HashSet<EntityId>? absentOwners;

    internal Player.AreaRegistration? PlayerEntity(EntityId id) =>
        playerEntities.TryGetValue(id, out var owner) ? owner : null;

    // Several players may have joined the instance before its world was seeded.
    internal void SeedPlayerEntities(Player first)
    {
        lock (PlayerEntityGate)
        {
            foreach (var player in first.Instance?.PlayersSnapshot ?? [])
                if (ReferenceEquals(player.Frames.Area, this) && player.CanPublishToArea)
                    playerEntities.TryAdd(new(player.Id), player.Registration.Entity);
            if (first.CanPublishToArea) playerEntities.TryAdd(new(first.Id), first.Registration.Entity);
        }
    }

    internal Action? AdmitEntity(Player player)
    {
        lock (PlayerEntityGate)
        {
            var id = new EntityId(player.Id);
            ForgetAbsence(id);
            var previous = playerEntities.GetValueOrDefault(id);
            var entity = player.Registration.Entity;
            playerEntities[id] = entity;
            if (entity.EntryStats is { } grants)
            {
                entity.EntryStats = null;
                foreach (var (key, stats) in grants) this.SetStatBuffForPlayer(player, key, stats);
            }
            if (previous is null || previous == entity) return null;
            previous.RetireEntity();
            Entities.ClearComponents(id);
            var cancelled = timers?.DetachOwner(id);
            // The frame owns zones. A successor can add or retarget its own before the
            // frame drains this cleanup, so retire only registrations predating admission.
            long limit = Zones.RegistrationLimit;
            if (limit == 0 && cancelled is null) return null;
            // Cancellation callbacks can own zones too. Detach the timers immediately,
            // then release all frame state together, outside the roster and timer locks.
            return () =>
            {
                if (Driven && !Owned) Defer(Release);
                else Release(this);
            };

            void Release(GameArea area)
            {
                if (limit != 0) AreaCleanup.Run(area.Zones.DropOwner(id, limit));
                AreaCleanup.Run(cancelled);
            }
        }
    }

    // Unframed players may never reach Prune. Only remember an absent occupant
    // while it has effects for a subsequent admission to retire.
    internal void ReleaseEntity(Player player, bool transferEnded = false)
    {
        if (!transferEnded && player.LeavingArea && !player.Closed) return;
        Delta.ReleasePlayer(player);
        Objects.ReleasePlayer(player);
        lock (PlayerEntityGate)
        {
            var id = new EntityId(player.Id);
            if (PlayerEntity(id) is not { } entity || !entity.BelongsTo(player)) return;
            if (entity.PendingEffects == 0 && Zones.Count == 0
                && !Entities.HasComponents(id) && timers?.HasOwner(id) != true)
            {
                playerEntities.TryRemove(id, out _);
                return;
            }
            TrackAbsence(id);
            EffectEnded(id);
        }
    }

    void TrackAbsence(EntityId id)
    {
        if (absentOwners is null)
        {
            absentOwners = [];
            Zones.Released = EffectEnded;
        }
        absentOwners.Add(id);
    }

    // A creation effect can be committed before the first admission. Until then
    // it needs the same displacement and final-effect cleanup as a retained one.
    internal void TrackEntrant(EntityId id, Player.AreaRegistration entity)
    {
        if (playerEntities.TryAdd(id, entity)) TrackAbsence(id);
    }

    // Timer retirement and admission share the gate. A component can end on another
    // thread, so recheck absence after taking the gate even when notified late.
    void EffectEnded(EntityId id)
    {
        if (absentOwners is null) return;
        lock (PlayerEntityGate)
        {
            if (absentOwners?.Contains(id) != true || PlayerEntity(id)?.PendingEffects > 0
                || Entities.HasComponents(id) || timers?.HasOwner(id) == true) return;
            if (Zones.Count != 0)
            {
                if (Driven && !Owned) { Defer(a => a.EffectEnded(id)); return; }
                if (Zones.HasOwner(id)) return;
            }
            playerEntities.TryRemove(id, out _);
            ForgetAbsence(id);
        }
    }

    void ForgetAbsence(EntityId id)
    {
        if (absentOwners?.Remove(id) != true || absentOwners.Count != 0) return;
        absentOwners = null;
        Zones.Released = null;
    }

    internal Action? RetireEntity(Player player)
    {
        lock (Buffs.PlayerRemovalGate)
        lock (PlayerEntityGate)
        {
            var id = new EntityId(player.Id);
            if (!Buffs.CanRetire(player)
                || playerEntities.GetValueOrDefault(id)?.BelongsTo(player) == false) return null;
            ForgetAbsence(id);
            if (playerEntities.TryRemove(id, out var previous)) previous.RetireEntity();
            var released = Zones.DropOwner(id);
            Entities.ClearComponents(id, removePlayer: true);
            var callbacks = released + timers?.DetachOwner(id);
            return callbacks is null ? null : () => AreaCleanup.Run(callbacks);
        }
    }

    readonly record struct AreaStoreEntry(Type Type, object Key, object Store, object? Source);
    AreaStoreEntry[] stores = [];
    readonly object storesLock = new();
    readonly Queue<(Action<GameArea> Work, bool DriverOnly)> deferred = new();
    long generation;
    volatile bool driven;

    /// <summary>Runs <paramref name="work"/> at the start of the area's next frame, on its frame (any thread may ask): a
    /// module's setup or removal, what another area or a service sends this one.</summary>
    public void Defer(Action<GameArea> work)
    {
        lock (deferred) deferred.Enqueue((work, false));
    }

    /// <summary>The current driver's lifetime, or zero when no driver runs this area.</summary>
    public long DriverGeneration { get { lock (deferred) return driven ? generation : 0; } }

    /// <summary>Queues transient output only for this driver. Durable setup uses Defer instead.</summary>
    public bool TryDeferIfDriven(Action<GameArea> work, long? expectedGeneration = null)
    {
        lock (deferred)
        {
            if (!driven || expectedGeneration is { } expected && generation != expected) return false;
            deferred.Enqueue((work, true));
            return true;
        }
    }

    // A replacement can reach its send gate before the driver drains deferred work,
    // or after that drain but before the frame write. Keep the original removal visible
    // to those writers until the step after its delta was taken.
    // A private reconstruction shares its sequence with the broadcast object.
    // Retiring one viewer must leave both the broadcast and other viewers independent.
    readonly Dictionary<(long Sequence, Player? Viewer, long Copy),
        (AreaDelta.Record Record, Player? HeldFor)> pendingRemovals = [];
    readonly List<(long Sequence, Player? Viewer, long Copy)> takenRemovals = [];

    internal void RouteRemoval(AreaDelta.Record record, long? expectedGeneration)
    {
        lock (deferred)
        {
            if (expectedGeneration.HasValue && expectedGeneration != (driven ? generation : 0)) return;
            if (record.Only is { } recipient && !recipient.Connection.CanReceiveArea) return;
            if (record.Only is { } viewer && record.LocalRemoval is null)
                record = record with { LocalRemoval = new(viewer, WorldObject.LatestSequence) };
            var key = (record.DirectRemoval!.Value, record.Only, record.ViewerSequence);
            if (driven && !pendingRemovals.TryAdd(key, (record, null)))
            {
                if (pendingRemovals[key].Record.LocalRemoval?.Consumed != true) return;
                takenRemovals.Remove(key);
                pendingRemovals[key] = (record, null);
            }
            if (!Owned)
            {
                if (driven) deferred.Enqueue((a =>
                {
                    // Prune can run between this off-frame retirement and the next step.
                    if (record.Only is { } target && !target.Connection.CanReceiveArea)
                        a.TookDelta([record], discarded: true);
                    else a.Delta.RemoveDirect(record);
                }, true));
                return;
            }
        }
        Delta.RemoveDirect(record);
    }

    internal AreaDelta.Record? PendingRemoval(long sequence, Player? viewer = null)
    {
        lock (deferred)
        {
            // A new birth must wait for any previous private terminal for this viewer.
            if (viewer is not null)
                foreach (var (key, pending) in pendingRemovals)
                    if (key.Sequence == sequence && key.Viewer == viewer && pending.Record.For(viewer))
                        return pending.Record;
            return PendingRemoval(sequence, null, 0);
        }
    }

    internal AreaDelta.Record? PendingRemoval(long sequence, Player? viewer, long copy)
    {
        lock (deferred)
        {
            if (viewer is not null && pendingRemovals.TryGetValue((sequence, viewer, copy), out var local)
                && local.Record.For(viewer)) return local.Record;
            return pendingRemovals.TryGetValue((sequence, null, 0), out var shared) ? shared.Record : null;
        }
    }

    // Entry cleanup fills a missed broadcast. A removal still queued for
    // a future frame must keep its place behind the original presentations.
    internal bool RemovalQueued(AreaDelta.Record record, Player recipient)
    {
        var key = (record.DirectRemoval!.Value, record.Only, record.ViewerSequence);
        lock (deferred)
            return pendingRemovals.TryGetValue(key, out var pending)
                && (pending.HeldFor is null || pending.HeldFor == recipient) && !takenRemovals.Contains(key);
    }

    internal void TookDelta(List<AreaDelta.Record> records, bool discarded = false)
    {
        lock (deferred)
        {
            if (pendingRemovals.Count == 0) return;
            // A joining viewer can split a broadcast into an immediate Except and a
            // held Only. Keep the retirement available until the held copy leaves too.
            foreach (var record in records)
            {
                if (record.DirectRemoval is not { } sequence) continue;
                var key = (sequence, record.LocalRemoval?.Viewer, record.ViewerSequence);
                if (!pendingRemovals.TryGetValue(key, out var original)
                    || !ReferenceEquals(record.LocalRemoval, original.Record.LocalRemoval)) continue;
                if (record.Only is null && record.Except != original.Record.Except)
                {
                    // The immediate part is taken. Only the viewer behind the birth fence is still covered.
                    pendingRemovals[key] = (original.Record, record.Except);
                    continue;
                }
                if (discarded) pendingRemovals.Remove(key);
                else takenRemovals.Add(key);
            }
        }
    }

    void DrainDeferred()
    {
        lock (deferred)
        {
            foreach (var key in takenRemovals) pendingRemovals.Remove(key);
            takenRemovals.Clear();
        }
        while (true)
        {
            (Action<GameArea> Work, bool DriverOnly) next;
            lock (deferred)
                if (!deferred.TryDequeue(out next)) return;
            next.Work(this);
        }
    }

    [ThreadStatic] static GameArea? stepping;

    /// <summary>The frame being stepped (the area's frame count).</summary>
    public long Frame { get; private set; }
    /// <summary>The frame's time on the area's Clock, in seconds.</summary>
    public double Time { get; private set; }
    /// <summary>The last step's length.</summary>
    public double LastStepMs { get; private set; }
    /// <summary>Where the last step's time went, in ms (the slow-frame log).</summary>
    public string LastStepParts { get; private set; } = "";
    static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    /// <summary>The area's store of <typeparamref name="T"/> under <paramref name="key"/> (made the first time).
    /// Store lookup, creation, and entity entries are thread-safe across off-frame connection loops and the frame
    /// driver; callers remain responsible for synchronizing mutable values kept inside a store.</summary>
    public Store<T> Store<T>(object key, object? source = null)
    {
        var type = typeof(T);
        foreach (var entry in Volatile.Read(ref stores))
            if (entry.Type == type && Equals(entry.Key, key))
                return (Store<T>)entry.Store;
        lock (storesLock)
        {
            foreach (var entry in stores)
                if (entry.Type == type && Equals(entry.Key, key))
                    return (Store<T>)entry.Store;
            var store = new Store<T> { Removed = EffectEnded };
            Entities.Track(store);
            var next = new AreaStoreEntry[stores.Length + 1];
            stores.CopyTo(next, 0);
            next[^1] = new(type, key, store, source);
            Volatile.Write(ref stores, next);
            return store;
        }
    }

    /// <summary>Randomness for <paramref name="id"/> in this frame (AreaRandom).</summary>
    public AreaRandom Random(EntityId id, int stream = 0) => AreaRandom.For(Seed, id, Frame, stream);

    /// <summary>One frame: input, timers, then the systems by phase, each one's events delivered after it.</summary>
    public void Step(long frame, double time)
    {
        var previous = stepping;
        stepping = this;
        long start = Stopwatch.GetTimestamp();
        try
        {
            (Frame, Time) = (frame, time);
            DrainDeferred();
            long t1 = Stopwatch.GetTimestamp();
            Commands.Apply(this);
            long t2 = Stopwatch.GetTimestamp();
            Systems.Run(this, AreaPhase.Input, AreaPhase.Input);
            long t3 = Stopwatch.GetTimestamp();
            Timers.Update(frame);
            Events.Drain();
            long t4 = Stopwatch.GetTimestamp();
            Systems.Run(this, AreaPhase.Timers);
            LastStepParts = $"deferred {Ms(start, t1):0}, commands {Ms(t1, t2):0}, input systems {Ms(t2, t3):0}, timers {Ms(t3, t4):0}, systems {Ms(t4, Stopwatch.GetTimestamp()):0}";
        }
        finally
        {
            stepping = previous;
            LastStepMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    /// <summary>The area whose frame this thread is currently running, or null outside an area frame.</summary>
    public static GameArea? Current => stepping;

    /// <summary>Whether this thread runs this area's frame now.</summary>
    public bool Owned => ReferenceEquals(stepping, this);

    /// <summary>Whether a driver runs the area's frames (AreaFrames): its state is then the frame's alone.</summary>
    public bool Driven
    {
        get => driven;
        set
        {
            lock (deferred)
            {
                if (driven == value) return;
                driven = value;
                if (value) generation++;
                else
                {
                    pendingRemovals.Clear();
                    takenRemovals.Clear();
                    for (int i = deferred.Count; i > 0; i--)
                    {
                        var item = deferred.Dequeue();
                        if (!item.DriverOnly) deferred.Enqueue(item);
                    }
                }
            }
        }
    }

    /// <summary>This thread runs <paramref name="area"/>'s frame from now (null: none); returns the one it ran before.</summary>
    public static GameArea? Own(GameArea? area)
    {
        var previous = stepping;
        stepping = area;
        return previous;
    }

    /// <summary>Debug builds check that the area's state changes only in its frame, while a driver runs it.</summary>
    [Conditional("DEBUG")]
    public void AssertOwner()
    {
        if (Driven && !Owned) throw new InvalidOperationException("Area state was changed outside the area's frame.");
    }

    /// <summary>Releases purely transient caches while the area has no active connections, without losing
    /// gameplay state needed for re-entry (monsters, dormant roster, object replay, zones, components).</summary>
    internal void TrimIdle()
    {
        livingMonsters.Clear();
        livingMonsters.TrimExcess();
        livingSummons.Clear();
        livingSummons.TrimExcess();
        deadMonsters.Clear();
        deadMonsters.TrimExcess();
        transitionalMonsters.Clear();
        transitionalMonsters.TrimExcess();
        livingSyncedCount = -1;
        livingSyncedVersion = -1;
        deadSyncedCount = -1;
        deadSyncedVersion = -1;
        deadSyncedLivingCount = -1;
        Output.Clear();
        Delta.TrimIdle();
        Objects.TrimIdle();
        lock (deferred)
        {
            pendingRemovals.Clear();
            takenRemovals.Clear();
        }
    }

    /// <summary>Releases heavy area collections once the owning instance has been evicted and closed.</summary>
    internal void ReleaseOnClose()
    {
        TrimIdle();
        GeneratedBy = null;
        Monsters.Clear();
        DormantMonsters.Clear();
        EmergeGround.Lurking.Clear();
        MonsterTypes.Clear();
        PreloadedObjectTypes.Clear();
        RecentlyIgnitedMonsters.Clear();
        ActiveIgniteMonsters.Clear();
        ActiveBleedMonsters.Clear();
        ActivePoisonMonsters.Clear();
        ActiveLeechReflectionMonsters.Clear();
        ActiveDecayMonsters.Clear();
        ActiveHeraldBurnMonsters.Clear();
        ActiveAilmentMonsters.Clear();
        SlowedAttackers.Clear();
    }

    /// <summary>Removes everything <paramref name="source"/> added: a module unloading, at a frame boundary.</summary>
    public void Drop(object source)
    {
        Systems.Drop(source);
        Events.Drop(source);
        Commands.Drop(source);
        Timers.Drop(source);
        Zones.Drop(source);
        lock (storesLock)
        {
            var current = stores;
            if (current.Length == 0) return;
            List<AreaStoreEntry>? kept = null;
            for (int i = 0; i < current.Length; i++)
            {
                if (ReferenceEquals(current[i].Source, source))
                {
                    if (kept is null)
                    {
                        kept = new List<AreaStoreEntry>(current.Length - 1);
                        for (int j = 0; j < i; j++) kept.Add(current[j]);
                    }
                    Entities.Untrack((IEntityStore)current[i].Store);
                }
                else kept?.Add(current[i]);
            }
            if (kept is not null) Volatile.Write(ref stores, [.. kept]);
        }
        lock (PlayerEntityGate)
        {
            if (absentOwners is not null)
                foreach (var id in absentOwners.ToArray()) EffectEnded(id);
        }
    }
}

// Detachment is final. A failing subscriber cannot prevent the other owners from releasing
// their effects, including other subscribers to the same zone or cancellation.
internal static class AreaCleanup
{
    public static void Run(Action? callbacks)
    {
        foreach (var callback in Delegate.EnumerateInvocationList(callbacks))
        {
            try { callback(); }
            catch (Exception ex) { Report(ex); }
        }
    }

    public static void Notify(Action<EntityId> callbacks, EntityId member)
    {
        foreach (var callback in Delegate.EnumerateInvocationList(callbacks))
        {
            try { callback(member); }
            catch (Exception ex) { Report(ex); }
        }
    }

    static void Report(Exception error)
    {
        try { ServerLog.EnqueueDiagnostic($"[area] cleanup failed: {ServerLog.Describe(error)}"); }
        catch { /* A custom exception can itself throw while formatting. */ }
    }
}
