using System.Buffers.Binary;
using System.Net.Sockets;
using System.Threading.Channels;
using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] s_deadeyeFarShotMultiplierInputs = ["distance", "max_pct"];

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadProjectilesData()
    {
        ProjectileStateMachines = LoadProjectileStateMachines();
        ProjectileStateMachineFirst = LoadProjectileStateMachineFirst();
        ProjectileWithoutAnimated = LoadProjectileWithoutAnimated();
        ProjectileTransitionables = LoadProjectileTransitionables();
    }

    static Dictionary<string, StateMachineData> ProjectileStateMachines = default!;

    static Dictionary<string, bool> ProjectileStateMachineFirst = default!;

    // Whether the type reads StateMachine before Animated (DeceleratingProjectilesKitavaStationary,
    // KalguurArcherStickyBomb, PetRockRock): those types' create must write the StateMachine bytes
    // before the Animated byte, not after it (ProjectileObject.Blob's fixed order).
    static Dictionary<string, bool> LoadProjectileStateMachineFirst()
    {
        var first = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, row) in ObjectTypes.All())
        {
            if (!path.StartsWith("Metadata/Projectiles/", StringComparison.OrdinalIgnoreCase)) continue;
            var components = ObjectTypes.Components(row);
            int stateMachineAt = -1, animatedAt = -1;
            for (int i = 0; i < components.Count; i++)
            {
                if (components[i] == "StateMachine") stateMachineAt = i;
                else if (components[i] == "Animated") animatedAt = i;
            }
            if (stateMachineAt >= 0 && animatedAt >= 0) first[path] = stateMachineAt < animatedAt;
        }
        return first;
    }

    static HashSet<string> ProjectileWithoutAnimated = default!;

    // The projectile types with no Animated component (StormflayLightningSlash): their create must not
    // write the Animated byte at all.
    static HashSet<string> LoadProjectileWithoutAnimated()
    {
        var without = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, row) in ObjectTypes.All())
        {
            if (!path.StartsWith("Metadata/Projectiles/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!ObjectTypes.Components(row).Contains("Animated")) without.Add(path);
        }
        return without;
    }

    static Dictionary<string, (byte State, bool AfterStateMachine)> ProjectileTransitionables = default!;

    static Dictionary<string, StateMachineData> LoadProjectileStateMachines()
    {
        var states = ObjectTypes.SharedStates();
        var machines = new Dictionary<string, StateMachineData>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, row) in ObjectTypes.All())
        {
            if (!path.StartsWith("Metadata/Projectiles/", StringComparison.OrdinalIgnoreCase)) continue;
            // The client reads StateMachine whenever it is inside the type's read prefix (components up to `read`),
            // not only when the prefix ends [..., Projectile, StateMachine]: the old rule left the other such types'
            // creates short of the bytes their read expects.
            var components = ObjectTypes.Components(row);
            int stateMachineAt = -1;
            for (int i = 0; i < components.Count; i++)
                if (components[i] == "StateMachine") { stateMachineAt = i; break; }
            if (stateMachineAt >= 0 && stateMachineAt < (row.IntOrNull("read") ?? components.Count)
                && ObjectTypes.StateMachine(row, states) is { } machine)
                machines[path] = machine;
        }
        return machines;
    }

    // The Transitionable state each object-path projectile type's create starts at, and whether the component
    // follows StateMachine in the type's read order: the monster writer's one-u8 body, the
    // row's own create state — create_transitioned starts at transitionable_num_states, create_untransitioned at 0,
    // a row that says neither at 1. Built beside LoadProjectileStateMachines, from the same object_types rows.
    static Dictionary<string, (byte State, bool AfterStateMachine)> LoadProjectileTransitionables()
    {
        var transitionables = new Dictionary<string, (byte State, bool AfterStateMachine)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, row) in ObjectTypes.All())
        {
            if (!path.StartsWith("Metadata/Projectiles/", StringComparison.OrdinalIgnoreCase)) continue;
            var components = ObjectTypes.Components(row);
            int at = -1, stateMachineAt = -1;
            for (int i = 0; i < components.Count; i++)
            {
                if (components[i] == "Transitionable") at = i;
                else if (components[i] == "StateMachine") stateMachineAt = i;
            }
            if (at < 0 || ObjectTypes.Flag(row, "transitionable_no_serialise") == true) continue;
            int states = row.IntOrNull("transitionable_num_states") ?? 2;
            byte state = ObjectTypes.Flag(row, "client_transitionable_create_transitioned") == true ? (byte)states
                : ObjectTypes.Flag(row, "client_transitionable_create_untransitioned") == true ? (byte)0
                : (byte)1;
            transitionables[path] = (state, stateMachineAt >= 0 && stateMachineAt < at);
        }
        return transitionables;
    }

    // Everything a flight object's or an area effect's create sends. A projectile's blob wakes it during the create, so it
    // gets no 0x1a9; an effect is created asleep and gets its 0x1a9 in the same send (07 section 3).
    public static byte[] CreateProjectileObject(uint id, ProjectileObject obj)
    {
        if (obj.StateMachine is null && ProjectileStateMachines.TryGetValue(obj.TypePath, out var machine))
            obj = obj with { StateMachine = machine };
        if (ProjectileStateMachineFirst.TryGetValue(obj.TypePath, out var stateMachineFirst) && stateMachineFirst)
            obj = obj with { StateMachineBeforeAnimated = true };
        if (ProjectileWithoutAnimated.Contains(obj.TypePath))
            obj = obj with { HasAnimated = false };
        // A stationary type that reads Transitionable (the object-path projectile types whose read prefix holds it): its create starts at
        // the row's own state, in the type's own read order (LoadProjectileTransitionables).
        if (obj.Transitionable is null && ProjectileTransitionables.TryGetValue(obj.TypePath, out var transitionable))
            obj = obj with { Transitionable = transitionable.State, TransitionableAfterStateMachine = transitionable.AfterStateMachine };
        return InstanceEntities.CreateInWakeZone(id, InstanceEntities.ObjectTypeHash(obj.TypePath), obj.Blob(), headerU32: uint.MaxValue);
    }

    public static byte[] CreateEffectObject(uint id, EffectObject effect) =>
        InstanceEntities.CreateInWakeZone(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());

    /// <summary>One gameplay pump and one presentation consumer per connection, regardless of projectile count.</summary>
    public sealed partial class ProjectileSession : IOrderedProjectileWorld, IProjectileRuntime, ITimedEffect
    {
        public readonly Player Player;
        readonly int epoch;
        readonly record struct OutputIntent(Func<Task> Work, bool Aftermath = false);
        readonly Channel<OutputIntent> output = Channel.CreateBounded<OutputIntent>(
            new BoundedChannelOptions(32768) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        int outputPending;

        List<OutputIntent>? inFrameOutputs;

        bool TryWriteOutput(OutputIntent item)
        {
            if (stepping && Volatile.Read(ref outputPending) == 0 && openWorld is null)
            {
                (inFrameOutputs ??= new(32)).Add(item);
                return true;
            }
            Interlocked.Increment(ref outputPending);
            if (output.Writer.TryWrite(item)) return true;
            Interlocked.Decrement(ref outputPending);
            return false;
        }

        void FlushInFrameOutputs()
        {
            var pending = inFrameOutputs;
            if (pending is not { Count: > 0 }) return;
            for (int i = 0; i < pending.Count; i++)
            {
                var item = pending[i];
                if (!Active) break;
                Interlocked.Increment(ref outputPending);
                if (!output.Writer.TryWrite(item))
                {
                    Interlocked.Decrement(ref outputPending);
                    pending.Clear();
                    OutputBacklogExceeded();
                    return;
                }
            }
            pending.Clear();
        }
        // One experience update for as many kills as arrive before the record is written: a pack kill commits one per
        // corpse, and a hundred of them were a hundred packets and a hundred gate turns queued ahead of the same
        // burst's corpse explosions and loot (live 2026-11-17: the tail of a burst landed about two seconds late).
        uint? experiencePending;
        bool experienceQueued;
        public void PlayerExperience(uint total)
        {
            experiencePending = total;
            if (experienceQueued) return;
            experienceQueued = true;
            WorldRecords(Player.Id, () =>
            {
                experienceQueued = false;
                if (experiencePending is not { } value) return null;
                experiencePending = null;
                return [InstanceEntities.PlayerExperienceUpdate(Player.Id, value)];
            });
        }
        sealed class Visual(uint id, ProjectileHeight height)
        {
            public readonly uint Id = id;
            public ProjectileHeight Height = height;
            public bool Created, Ended, SecondFormStarted;
            public ProjectileArc? Arc;
            // Where the object is created (the release point) and whether its first move has been sent from there.
            public ProjectileVector SpawnedAt;
            public bool Glided;
            public float Orientation, PendingOrientation;
            // The move the client has to make to follow the flight as it stands now, and whether one intent is already
            // queued to write it. A redirect replaces the pending move instead of being dropped as superseded.
            public byte[][]? PendingGlide;
            public bool GlideQueued;
            // An ended flight whose stop keeps the object (an impact clip, a stuck arrow) is still created when its
            // creation snapshot runs late: the shot then appears at its impact rather than not at all.
            public bool StaysAfterEnd;
        }
        readonly Dictionary<long, Visual> visuals = [];
        readonly Dictionary<long, ProjectileAimHeight.Ray?> flightRays = [];
        readonly Dictionary<long, (int X, int Y)> breakSegmentOrigin = [];
        readonly Dictionary<SpawnedMonster, int> generations = new(ReferenceEqualityComparer.Instance);
        Func<ProjectileActorKey, long, int>? curseTargetSplit;
        int generation, seed;
        bool invalid;
        readonly IDisposable? lifetime;
        public ProjectileRuntime Runtime { get; }
        public Task OutputCompleted { get; }
        public bool Active => CurrentGameRules && !invalid && Player.ProjectileActive(epoch);

        public ProjectileSession(Player player)
        {
            (Player, epoch) = (player, player.ProjectileEpoch);
            gridWall = Wall;
            gridHeight = Height;
            Runtime = new(this, ProjectileSurfaces.GetOrCreateValue(player.Area))
            {
                WrapScheduled = command => WrapCelestialAttackScheduled(WrapMasterDistillerScheduled(command)),
            };
            OutputCompleted = RunOutput();
            lifetime = CombatLifetime?.Own(new ConnectionProjectileRetirement(player, this));
        }

        bool ITimedEffect.Active => Active;
        bool ITimedEffect.Dead => !Active;
        object? ITimedEffect.Source => CombatLifetime;
        string? ITimedEffect.Label => $"ProjectileSession({Player.Connection.Remote})";

        void ITimedEffect.Update(float dt)
        {
            try
            {
                if (Active) Advance();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile step failed: {ex}");
                Player.Closed = true;
                Invalidate();
            }
        }

        void ITimedEffect.OnRemove() => Invalidate();

        public void Start()
        {
            var area = Player.Area;
            if (area.Driven)
            {
                if (area.Owned) area.Effects.Add(this);
                else area.Defer(w => { if (Active) w.Effects.Add(this); else Invalidate(); });
                return;
            }
            _ = Pump();
        }
        async Task Pump()
        {
            try
            {
                while (Active)
                {
                    if (Player.Area.Driven)
                    {
                        var area = Player.Area;
                        area.Defer(w => { if (Active) w.Effects.Add(this); else Invalidate(); });
                        return;
                    }
                    await Player.Frames.Wait(Player, PlayerUpdateRole.Projectiles, 1000 / 30, CancellationToken.None);
                    if (Active) Advance();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile pump failed: {ex}");
                Player.Closed = true;
            }
            finally { if (!Player.Area.Driven || !Active) Invalidate(); }
        }

        uint pendingGemXp;
        int remainingMonstersQueued;

        public void AddGemExperience(uint gemXp)
        {
            if (gemXp == 0) return;
            long sum = (long)pendingGemXp + gemXp;
            pendingGemXp = (uint)Math.Min(sum, uint.MaxValue);
        }

        void FlushPendingGemExperience()
        {
            if (pendingGemXp == 0) return;
            uint gain = pendingGemXp;
            pendingGemXp = 0;
            var (gemPackets, leveled) = CommitGemExperience(Player, gain);
            foreach (var packet in gemPackets) Packet(packet);
            if (leveled) Enqueue(() => SendSkills(Player));
        }

        public void QueueRemainingMonsters()
        {
            if (Interlocked.Exchange(ref remainingMonstersQueued, 1) != 0) return;
            EnqueueLater(() =>
            {
                Interlocked.Exchange(ref remainingMonstersQueued, 0);
                return SendRemainingMonsters(Player);
            });
        }

        // Coalesce multi-kill flask charge updates during a projectile step and flush them synchronously at the end of
        // Advance/AdvanceTo under Player.FlaskBarGate so 0x00bf revisions stay strictly ordered with ChangeFlaskBar.
        readonly Lock flaskBarGate = new();
        HashSet<uint>? flasksPending;
        bool flaskFlushQueued;
        bool stepping;
        public void FlaskBarChanged(IReadOnlyList<InventoryItem> changed)
        {
            if (changed.Count == 0) return;
            lock (flaskBarGate)
            {
                flasksPending ??= [];
                foreach (var item in changed) flasksPending.Add(item.Id);
            }
            if (!stepping) FlushPendingFlaskBar();
        }

        byte[]? TakePendingFlaskPacketUnderGate(bool clearQueued)
        {
            HashSet<uint>? pending;
            lock (flaskBarGate)
            {
                if (clearQueued) flaskFlushQueued = false;
                pending = flasksPending;
                flasksPending = null;
            }
            if (pending is not { Count: > 0 }) return null;
            var items = ItemsOf(Player);
            var current = new List<InventoryItem>(pending.Count);
            foreach (var it in items.Items(PlayerInventories.Flask))
                if (pending.Contains(it.Id)) current.Add(it);
            return current.Count == 0 ? null : InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(PlayerInventories.Flask),
                items.NextRevision(PlayerInventories.Flask), [.. current.Select(c => c.Id)], current);
        }

        void FlushPendingFlaskBar()
        {
            if (Volatile.Read(ref flasksPending) is null) return;
            lock (flaskBarGate)
                if (flasksPending is not { Count: > 0 } || flaskFlushQueued) return;
            if (!Active) return;
            if (Player.FlaskBarGate.Wait(0))
            {
                try
                {
                    if (TakePendingFlaskPacketUnderGate(clearQueued: false) is { } packet) Packet(packet);
                }
                finally { Player.FlaskBarGate.Release(); }
                return;
            }
            bool queue;
            lock (flaskBarGate)
            {
                queue = !flaskFlushQueued && flasksPending is { Count: > 0 };
                if (queue) flaskFlushQueued = true;
            }
            if (queue)
                Enqueue(async () =>
                {
                    await Player.FlaskBarGate.WaitAsync();
                    try
                    {
                        var packet = TakePendingFlaskPacketUnderGate(clearQueued: true);
                        if (Active && packet is not null) await Send(Player, packet, null);
                    }
                    finally { Player.FlaskBarGate.Release(); }
                });
        }

        public void Advance()
        {
            // Match the existing XP -> connection lock order. Kill reactions may gain XP synchronously.
            lock (LevelUpdatesFor(Player).Gate)
            {
                if (!Active) { Invalidate(); return; }
                if (stepping) return;
                if (!Player.Paused)
                {
                    stepping = true;
                    try
                    {
                        DrainPendingExplosiveDetonations();
                        DrainEarthshatterDetonations();
                        DrainInfernalBlowDeaths();
                        DrainInfernalCryDeaths();
                        TickChannelTriggers(Player, this, AreaTime(Player));
                        Runtime.AdvanceTo(Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player))));
                        TickVaalEarthquake(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                        ReconcileBladestorms();
                        ReconcileTrarthus();
                    }
                    finally
                    {
                        FlushInFrameWorldBatch();
                        stepping = false;
                        FlushInFrameOutputs();
                        FlushPendingGemExperience();
                        FlushPendingFlaskBar();
                    }
                }
            }
        }

        public void AdvanceTo(long at)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            long tDrain = t0, tRun = t0, tTail = t0, tXp = t0;
            long beforeNow = Runtime.Now;
            int beforeCount = Runtime.Projectiles.Count;
            lock (LevelUpdatesFor(Player).Gate)
            {
                if (!Active) { Invalidate(); return; }
                if (stepping) return;
                stepping = true;
                try
                {
                    DrainPendingExplosiveDetonations();
                    DrainEarthshatterDetonations();
                    DrainInfernalBlowDeaths();
                    DrainInfernalCryDeaths();
                    tDrain = System.Diagnostics.Stopwatch.GetTimestamp();
                    advanceHits = 0;
                    Runtime.AdvanceTo(at);
                    tRun = System.Diagnostics.Stopwatch.GetTimestamp();
                    TickVaalEarthquake(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                    ReconcileBladestorms();
                    ReconcileTrarthus();
                    tTail = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                finally
                {
                    FlushInFrameWorldBatch();
                    stepping = false;
                    FlushInFrameOutputs();
                    FlushPendingGemExperience();
                    tXp = System.Diagnostics.Stopwatch.GetTimestamp();
                    FlushPendingFlaskBar();
                }
            }
            long tEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            double totalMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0, tEnd).TotalMilliseconds;
            if (GameServer.Core.Diagnostics.ServerTrace.Budget && totalMs >= 25)
            {
                var ab = Runtime.LastAdvance;
                Console.WriteLine($"[proj-slow] {Player.Connection.Remote} total={totalMs:0} ms (projs={beforeCount}->{Runtime.Projectiles.Count}, dt={(at - beforeNow) * 1000.0 / ProjectileRuntime.QuantaPerSecond:0} ms, hits={advanceHits}): drain={System.Diagnostics.Stopwatch.GetElapsedTime(t0, tDrain).TotalMilliseconds:0}, runtime={System.Diagnostics.Stopwatch.GetElapsedTime(tDrain, tRun).TotalMilliseconds:0} [iters={ab.Iterations} actors={ab.MaxActors} sched={ab.ScheduledRuns}/{ab.ScheduledMs:0}ms collect={ab.CollectMs:0}ms contact={ab.ContactMs:0}ms resolve={ab.ResolveRuns}/{ab.ResolveMs:0}ms], tail={System.Diagnostics.Stopwatch.GetElapsedTime(tRun, tTail).TotalMilliseconds:0}, gemXp={System.Diagnostics.Stopwatch.GetElapsedTime(tTail, tXp).TotalMilliseconds:0}, flaskBar={System.Diagnostics.Stopwatch.GetElapsedTime(tXp, tEnd).TotalMilliseconds:0}");
            }
        }

        public void Schedule(long at, Func<bool> valid, Func<ProjectileUse?> release) => Schedule(at, valid, release, null);

        internal void Schedule(long at, Func<bool> valid, Func<ProjectileUse?> release, Action? released)
        {
            if (Active)
                Runtime.Schedule(Math.Max(Runtime.Now, at), () =>
                {
                    long ts0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    long tsV = ts0, tsR = ts0, tsN = ts0;
                    string? label = null;
                    bool validOk = false;
                    try
                    {
                        if (!Active || !valid()) return;
                        validOk = true;
                        tsV = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (release() is not { } use) { tsR = System.Diagnostics.Stopwatch.GetTimestamp(); return; }
                        tsR = System.Diagnostics.Stopwatch.GetTimestamp();
                        label = (use.Payload as ProjectileOffense)?.Label ?? use.Profile.Id;
                        ReleaseNow(use);
                        tsN = System.Diagnostics.Stopwatch.GetTimestamp();
                        released?.Invoke();
                    }
                    catch (InvalidOperationException ex)
                    {
                        Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile path unavailable: {ex.Message}");
                        return;
                    }
                    finally
                    {
                        double schedMs = System.Diagnostics.Stopwatch.GetElapsedTime(ts0).TotalMilliseconds;
                        if (schedMs >= 10.0)
                        {
                            long end = System.Diagnostics.Stopwatch.GetTimestamp();
                            if (!validOk) tsV = tsR = tsN = end;
                            else if (tsN == ts0) tsN = end;
                            Console.WriteLine($"[proj-sched] {Player.Connection.Remote} {label ?? release.Method.Name} valid={validOk} total={schedMs:0}ms (valid={System.Diagnostics.Stopwatch.GetElapsedTime(ts0, tsV).TotalMilliseconds:0}, capture={System.Diagnostics.Stopwatch.GetElapsedTime(tsV, tsR).TotalMilliseconds:0}, releaseNow={System.Diagnostics.Stopwatch.GetElapsedTime(tsR, tsN).TotalMilliseconds:0})");
                        }
                    }
                });
        }

        internal void ScheduleContact(long at, Func<bool> valid, Action contact)
        {
            if (!Active) return;
            Runtime.Schedule(Math.Max(Runtime.Now, at), () =>
            {
                long tc0 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!Active || !valid()) return;
                long tcV = System.Diagnostics.Stopwatch.GetTimestamp();
                try { contact(); }
                catch (InvalidOperationException ex)
                {
                    Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile path unavailable: {ex.Message}");
                }
                double tcMs = System.Diagnostics.Stopwatch.GetElapsedTime(tc0).TotalMilliseconds;
                if (tcMs >= 10.0)
                {
                    var m = contact.Method;
                    Console.WriteLine($"[proj-contact] {Player.Connection.Remote} {m.DeclaringType?.Name}.{m.Name} total={tcMs:0}ms (valid={System.Diagnostics.Stopwatch.GetElapsedTime(tc0, tcV).TotalMilliseconds:0}, run={System.Diagnostics.Stopwatch.GetElapsedTime(tcV).TotalMilliseconds:0})");
                }
            });
        }

        /// <summary>Releases a resolved use at the runtime's current instant. Call in the area's frame.</summary>
        public long ReleaseNow(ProjectileUse use)
        {
            if (use.Profile is { Count: 0, LaunchArea: null }) return 0;
            if (use.Payload is ProjectileOffense { Fusillade: { } cast } shot)
            {
                QueueFusillade(use, shot, cast);
                SacredWispsOnRelease(use);
                return 0;
            }
            return ReleaseFlight(use, notifyWisps: true);
        }

        long ReleaseFlight(ProjectileUse use, bool notifyWisps)
        {
            var targetSplit = use.TargetSplit;
            if (targetSplit is null && use.Payload is ProjectileOffense)
                targetSplit = curseTargetSplit ??= SplitFromCurse;
            var seeded = use with { Seed = ++seed, TargetSplit = targetSplit };
            long useId = Runtime.Release(seeded);
            if (useId != 0 && seeded.Profile.Count > 0 && seeded.Emitter.Id == Player.Id
                && seeded.Payload is ProjectileOffense { OwnerAttackProjectile: true, ActualCaster: null, Mirage: false, FromTotem: false, FromTrapOrMine: false })
                NotePlayerAttackProjectile(Player);
            if (seeded.Payload is HostileProjectileOffense hostile && StagedShot(hostile.Monster, hostile.Attack)
                && (!seeded.Profile.Lobbed || hostile.Attack.Effect == PitStriderSpear))
                ShareStagedProjectile(this, seeded, hostile);
            if (seeded.Payload is ProjectileOffense { ForbiddenRite: { } rite } shot)
                ReleaseForbiddenRite(seeded, shot, rite);
            if (notifyWisps) SacredWispsOnRelease(seeded);
            if (seeded.Emitter.Id == Player.Id && seeded.Payload is ProjectileOffense { FiresWandProjectiles: true })
                SpellslingerOnWandRelease(Player, this, ((int)Math.Round(seeded.Aim.X), (int)Math.Round(seeded.Aim.Y)),
                    Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
            if (ServerTrace.Projectiles && !Quiet(seeded.Payload))
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile release t={Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond:0.000000} use={useId} "
                    + $"skill={PayloadLabel(seeded.Payload)} metadata={seeded.Profile.Id} count={seeded.Profile.Count} "
                    + $"origin={seeded.Origin} aim={seeded.Aim} speed={seeded.Profile.Speed:0.###}");
            return useId;
        }

        int SplitFromCurse(ProjectileActorKey key, long at)
            => Player.Area.Monsters.GetValueOrDefault(key.Id) is { Hostile: true, HasCurses: true } target
                && Key(key.Id, target) == key
                ? ProjectileCurseStat(target, Stat.ProjectilesHittingSelfSplitIntoX,
                    at / (double)ProjectileRuntime.QuantaPerSecond)
                : 0;

        public double NowTicks => Runtime.Now;
        public long Release(ProjectileUse use) => ReleaseNow(use);

        public void Invalidate()
        {
            // Retirement clears the same flight collection the pump advances. Serialize both under the mutation gate.
            using var mutation = LevelUpdatesFor(Player).Gate.EnterScope();
            if (invalid) return;
            invalid = true;
            lifetime?.Dispose();
            ClearPods();
            ClearDamageGrounds();
            ClearForceWalls();
            ClearFrostWalls();
            ClearFlameWalls();
            RetireVaalReapCapacity(Player);
            ClearCursedGround();
            ClearBrineTorrent();
            ClearJudgementVisuals();
            ClearEarthshatterSpikes();
            ClearVaalEarthquake();
            ClearBonespires();
            ClearVoidstorms();
            ClearBladefall();
            ClearProjectileBladeSources();
            ClearBladeVortices();
            ClearPlacedVolatileOrbs();
            ClearCremationGeysers();
            ClearEnsnares();
            ClearElectrocutionArrows();
            ClearVenomGyre();
            ClearStormRain();
            ClearTotemStormCalls();
            ClearStormOrbs();
            ClearVaalLightningStrikeOrbs();
            ClearThunderstorms();
            ClearStormbindRunes();
            ClearFusillades();
            ClearSuspendedMirages();
            ClearConflagration();
            ClearExplosiveFuses();
            RetireBannerLocked(Player);
            ClearDivineBlastOrbs();
            ClearVoidSpheres();
            ClearHydrosphere();
            ClearTornadoes();
            ClearGalvanicField();
            ClearConvictionWaves();
            ClearBladestorms();
            ClearRageVortices();
            ClearTrarthus();
            ClearKineticAnomalies();
            while (somaticShells is { Count: > 0 }) RemoveSomaticShell(somaticShells[^1]);
            EndAllMirages(retire: true);
            EndSharpshooters(retire: true);
            EndSacredWisps(retire: true);
            if (ShaperMemories.TryGetValue(Player, out var memory)) memory.RemoveActor?.Invoke(true);
            lock (flaskBarGate)
            {
                flasksPending = null;
                flaskFlushQueued = false;
            }
            // Clear publishes teardown events that remove the visuals. Once invalid, their queued
            // removals cannot run, so pass live objects to the replacement generation first.
            foreach (var visual in visuals.Values)
                if (visual.Created) RetireSkillEffectObject(visual.Id);
                else Player.UntrackProjectileObject(visual.Id);
            Runtime.Clear();
            vaalCausticTrailStarts?.Clear();
            visuals.Clear(); flightRays.Clear(); breakSegmentOrigin.Clear(); output.Writer.TryComplete();
        }

        void RetireSkillEffectObject(uint id)
        {
            // A transfer already took these IDs for its own removal. A replacement combat generation drains
            // the remaining owned objects through the normal world-output fence.
            if (Player.UntrackProjectileObject(id) && !Player.LeavingArea && !Player.Closed)
                Player.RetiredCombatObjects.Add(id);
        }

        public void Enqueue(Func<Task> intent) =>
            Write(WrapCelestialAttackIntent(WrapMasterDistillerAsync(intent)), keepsWorldGroup: false);

        // keepsWorldGroup: an intent that a world group may be sent ahead of (an immediate packet, a kill's aftermath);
        // anything else closes the open group, so no record goes out before an intent queued ahead of it.
        void Write(Func<Task> intent, bool keepsWorldGroup)
        {
            if (!Active) return;
            if (!keepsWorldGroup && !stepping && inFrameWorldBatch is { Count: > 0 }) FlushInFrameWorldBatch();
            if (keepsWorldGroup)
            {
                if (TryWriteOutput(new(intent))) return;
            }
            else
            {
                lock (worldGroupGate)
                {
                    openWorld = null;
                    if (TryWriteOutput(new(intent))) return;
                }
            }
            OutputBacklogExceeded();
        }

        void OutputBacklogExceeded()
        {
            if (!Active) return; // Area retirement can complete the writer while an intent is being queued.
            // Never stall gameplay or silently lose ordered lifecycle/inventory packets on a slow socket.
            Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile output backlog exceeded 32768 intents; closing connection");
            Player.Closed = true; Invalidate(); Player.Connection.Disconnect();
        }
        // Death skills and loot follow the hit presentation already in the queue.
        // Keep the callback itself in the bounded channel so it cannot lose its place
        // to a later producer or repeatedly enqueue a marker under sustained combat.
        public void EnqueueLater(Func<Task> work)
        {
            if (Active && !TryWriteOutput(new(work, Aftermath: true))) OutputBacklogExceeded();
        }

        public void PresentCharges() => Packet(() =>
        {
            _ = CharacterPlayerStats(Player);
            var (packet, changed) = CurrentChargePresentationLocked(Player, Player.Connection.Remote);
            if (changed) Player.Minions.StatRevision++;
            return packet;
        });
        bool CanEmitInFrame() => Active && !Player.Paused && InAreaFrame(Player)
            && Volatile.Read(ref outputPending) == 0 && openWorld is null;

        public void Packet(byte[] bytes, string? log = null)
        {
            if (CanEmitInFrame())
            {
                FlushInFrameWorldBatch();
                if (bytes.Length > 0) Program.ToArea(Player, bytes, log, only: Player);
                return;
            }
            Packet(() => bytes, log);
        }
        public void Packet(Func<byte[]?> snapshot, string? log = null)
        {
            if (CanEmitInFrame())
            {
                FlushInFrameWorldBatch();
                if (snapshot() is { Length: > 0 } bytes) Program.ToArea(Player, bytes, log, only: Player);
                return;
            }
            Write(async () =>
            {
                while (Active)
                {
                    bool completed = false;
                    await Send(Player, [], log, atGate: () =>
                    {
                        if (!Active || Player.Paused) return null;
                        completed = true;
                        return snapshot();
                    });
                    if (completed) return;
                    await AreaDelay(Player, Program.FrameMs / 1000d);
                }
            }, keepsWorldGroup: true);
        }

        List<(uint Id, byte[] Bytes, string? Log)>? inFrameWorldBatch;
        Dictionary<uint, WorldObject>? inFrameWorldDeps;

        void FlushInFrameWorldBatch()
        {
            if (inFrameWorldBatch is not { Count: > 0 } batch) return;
            var worldOutput = Player.Connection.WorldOutput;
            int n = batch.Count;
            var records = new OutputRecord[n];
            bool needDeps = QuestKillCommitOutput is null;
            WorldObject[] deps;
            if (needDeps)
            {
                var depMap = inFrameWorldDeps ??= new Dictionary<uint, WorldObject>(32);
                depMap.Clear();
                for (int i = 0; i < n; i++)
                {
                    var (id, bytes, log) = batch[i];
                    if (!depMap.TryGetValue(id, out var target))
                        depMap[id] = target = worldOutput.PublishedObject(id);
                    records[i] = PresentedRecord(target, bytes, log);
                }
                deps = new WorldObject[depMap.Count];
                int di = 0;
                foreach (var obj in depMap.Values) deps[di++] = obj;
                depMap.Clear();
            }
            else
            {
                deps = [];
                for (int i = 0; i < n; i++)
                {
                    var (id, bytes, log) = batch[i];
                    records[i] = PresentedRecord(worldOutput.PublishedObject(id), bytes, log);
                }
            }
            batch.Clear();
            _ = SendWorldBatch(Player, deps, _ => new(records));
        }

        public void World(uint id, byte[] bytes, string? log = null)
        {
            if (CanEmitInFrame())
            {
                if (bytes.Length == 0) return;
                if (RevivingLife(Player.Area.Monsters, id, bytes) is { } stale)
                {
                    Console.WriteLine($"[gateway] {Player.Connection.Remote} 0x01b1 monster 0x{id:x} life {stale} dropped: "
                        + $"the server killed it before this frame's write (order key 0x{BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)):x8})");
                    return;
                }
                if (stepping)
                {
                    (inFrameWorldBatch ??= new(64)).Add((id, bytes, log));
                    return;
                }
                _ = SendWorldRecord(Player, id, bytes, log);
                return;
            }
            var prepared = bytes.ToArray();
            World(id, () => prepared, log);
        }
        public void World(uint id, Func<byte[]?> snapshot, string? log = null) =>
            WorldRecords(id, () => snapshot() is { } bytes ? [bytes] : null, log);
        public void Create(uint id, Func<byte[]?> snapshot, bool wake = false, string? log = null) =>
            WorldRecords(id, () => snapshot() is { } bytes ? [bytes] : null, log, create: true, wake: wake);
        // A lockstep client's plain world records queued together (one projectile step's hits: each target's life, its hit
        // message, its recovery) go out in one admission, so they share a frame: one by one, each waited for the gate
        // and the area's frame behind the AI and the other loops, and one explosion's twelve life updates reached the
        // client over two or three frames, 80-130 ms after it (sync trace 2026-11-18). A record for an object whose
        // removal is under way drops out; a group that cannot be admitted goes record by record as before. An object's
        // create or removal queued meanwhile (a flight's end, an explosion's effect) bars only that object: its later
        // records start a group behind it, the other objects' records still join (a create closing the group split one
        // explosion's life updates over three frames).
        readonly record struct WorldGroupItem(uint Id, Func<byte[][]?> Snapshot, string? Log);

        sealed class WorldGroup(WorldGroupItem first)
        {
            public readonly WorldGroupItem First = first;
            public List<WorldGroupItem>? Items;
            public HashSet<uint>? Barred;
            public void Add(WorldGroupItem item) => (Items ??= [First]).Add(item);
        }
        // The producer may still be appending when the output reader takes this group.
        readonly Lock worldGroupGate = new();
        WorldGroup? openWorld;


        // A projectile's create and the move it already owes the client leave in one admission. The client draws the
        // object where it is created and moves it only on 0x1ba, so a shot whose flight was over before a second record
        // was projected stood at its release point until its removal (live 2026-11-17: most Kinetic Blast bolts).
        // Lockstep writes the move in the frame after the create (AfterBirth, ordered by the same admission); a
        // predictive client gets both records in one write. Neither waits for the birth: a lockstep create is written
        // at the next frame end, and holding the session's queue for every object was what left the presentation of a
        // 130 ms volley about a quarter of a second behind the simulation.
        public void CreateFlight(uint id, Func<byte[]?> create, Func<byte[][]?> glide, string? log = null)
        {
            if (CanEmitInFrame())
            {
                FlushInFrameWorldBatch();
                _ = SendWorldCreate(Player, id, create, log, awaitBirth: false, afterCreation: glide);
                return;
            }
            Enqueue(() => CreateFlightNow(id, create, glide, log));
        }

        async Task CreateFlightNow(uint id, Func<byte[]?> create, Func<byte[][]?> glide, string? log)
        {
            while (Active)
            {
                bool completed = false;
                // The shared create path also retains predictive out-of-frame flights for joining viewers.
                await SendWorldCreate(Player, id, () =>
                {
                    if (!Active || Player.Paused) return null;
                    completed = true;
                    return create();
                }, log, awaitBirth: false, afterCreation: glide);
                if (completed || Player.Connection.WorldOutput.Closed) return;
                await AreaDelay(Player, Program.FrameMs / 1000d);
            }
        }
        public void WorldRecords(uint id, Func<byte[][]?> snapshot, string? log = null, bool create = false,
            bool remove = false, bool wake = false)
        {
            if (CanEmitInFrame())
            {
                byte[][]? ProjectSync()
                {
                    if (!Active || Player.Paused) return null;
                    if (snapshot() is not { } records) return null;
                    if (create || remove) return records;
                    List<byte[]>? kept = null;
                    for (int i = 0; i < records.Length; i++)
                        if (RevivingLife(Player.Area.Monsters, id, records[i]) is { } stale)
                        {
                            Console.WriteLine($"[gateway] {Player.Connection.Remote} 0x01b1 monster 0x{id:x} life {stale} dropped: "
                                + $"the server killed it before this frame's write (order key 0x{BinaryPrimitives.ReadUInt32BigEndian(records[i].AsSpan(6)):x8})");
                            kept ??= [.. records[..i]];
                        }
                        else kept?.Add(records[i]);
                    if (kept is { Count: 0 }) return null;
                    return kept is null ? records : [.. kept];
                }
                if (create)
                {
                    FlushInFrameWorldBatch();
                    _ = SendWorldCreate(Player, id, () => ProjectSync() is { Length: > 0 } records ? records[0] : null,
                        log, wake: wake, awaitBirth: false);
                }
                else if (remove)
                {
                    FlushInFrameWorldBatch();
                    _ = SendWorldRecordsEndingInRemoval(Player, id, ProjectSync, log);
                }
                else if (stepping)
                {
                    if (ProjectSync() is { Length: > 0 } batch)
                    {
                        var list = inFrameWorldBatch ??= new(64);
                        for (int i = 0; i < batch.Length; i++)
                            if (batch[i].Length > 0) list.Add((id, batch[i], log));
                    }
                }
                else
                    _ = SendWorldRecords(Player, id, ProjectSync, log);
                return;
            }
            if (!Player.Connection.LockstepClient)
            {
                Enqueue(() => SendWorldRecordsNow(id, snapshot, log, create, remove, wake));
                return;
            }
            if (!Active) return;
            lock (worldGroupGate)
            {
                if (create || remove)
                {
                    if (openWorld is { } active) (active.Barred ??= []).Add(id);
                    if (TryWriteOutput(new(() => SendWorldRecordsNow(id, snapshot, log, create, remove, wake)))) return;
                }
                else if (openWorld is { } open && open.Barred?.Contains(id) != true)
                {
                    open.Add(new(id, snapshot, log));
                    return;
                }
                else
                {
                    var group = new WorldGroup(new(id, snapshot, log));
                    if (TryWriteOutput(new(() => SendWorldGroup(group))))
                    {
                        openWorld = group;
                        return;
                    }
                }
            }
            OutputBacklogExceeded();
        }

        /// <summary>The life a queued 0x1b1 would give a monster the server has already killed, and so must not be written:
        /// null for every other record. When two totems' arrows hit one monster in the same frame, the frame can carry
        /// the killing hit's life 0 before the earlier hit's life. The client's monster then lives on with the sliver
        /// that older life left it while the server has it dead, and the totems skip it from then on (their target
        /// search takes Life &gt; 0), so nothing hits it again. Only Dead counts: a kill sets it with Life 0, while a
        /// living monster can sit at Life 0 for a moment (a boss between phases) and must keep its records.</summary>
        public static uint? RevivingLife(IReadOnlyDictionary<uint, SpawnedMonster> monsters, uint id, byte[] record)
        {
            if (record.Length < 21 || BinaryPrimitives.ReadUInt16BigEndian(record) != InstanceProtocol.LifeUpdateId
                || record[20] != 0) return null;
            uint life = BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(12));
            return life > 0 && monsters.TryGetValue(id, out var m) && m.Dead ? life : null;
        }

        Task SendWorldGroup(WorldGroup queued)
        {
            lock (worldGroupGate)
                if (ReferenceEquals(openWorld, queued)) openWorld = null;
            if (queued.Items is { } group) return SendGroupedWorldRecords(group);
            var first = queued.First;
            return SendWorldRecordsNow(first.Id, first.Snapshot, first.Log, false, false, false);
        }

        async Task SendGroupedWorldRecords(List<WorldGroupItem> group)
        {
            var world = Player.Connection.WorldOutput;
            var targets = new Dictionary<uint, WorldObject>();
            foreach (var (id, _, _) in group)
                if (!targets.ContainsKey(id) && world.PublishedObject(id) is { } target
                    && target.State != WorldObject.BirthState.Retired && !target.RemovalRequested) targets[id] = target;
            while (Active)
            {
                bool completed = false, paused = false;
                bool admitted = await SendWorldBatch(Player, [.. targets.Values.Distinct()], _ =>
                {
                    if (!Active || Player.Paused) { paused = true; return null; }
                    completed = true;
                    List<OutputRecord> records = [];
                    foreach (var (id, snapshot, log) in group)
                        if (targets.TryGetValue(id, out var target) && snapshot() is { } bytes)
                            foreach (var record in bytes)
                                if (record.Length > 0)
                                {
                                    if (RevivingLife(Player.Area.Monsters, id, record) is { } stale)
                                        Console.WriteLine($"[gateway] {Player.Connection.Remote} 0x01b1 monster 0x{id:x} life {stale} dropped: "
                                            + $"the server killed it before this frame's write (order key 0x{BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(6)):x8})");
                                    else records.Add(PresentedRecord(target, record, log));
                                }
                    return records.Count == 0 ? null : new([.. records]);
                });
                // Admitted, or projected with nothing to send: done. Refused before its projection (a target not ready at
                // the gate) and not for a pause: record by record, as before.
                if (admitted || completed || world.Closed) return;
                if (!paused) break;
                await AreaDelay(Player, Program.FrameMs / 1000d);
            }
            if (Active) foreach (var (id, snapshot, log) in group) await SendWorldRecordsNow(id, snapshot, log, false, false, false);
        }

        async Task SendWorldRecordsNow(uint id, Func<byte[][]?> snapshot, string? log, bool create, bool remove, bool wake)
        {
            while (Active)
            {
                bool completed = false;
                byte[][]? Project()
                {
                    if (!Active || Player.Paused) return null;
                    completed = true;
                    if (snapshot() is not { } records) return null;
                    if (create || remove) return records;
                    List<byte[]>? kept = null;
                    for (int i = 0; i < records.Length; i++)
                        if (RevivingLife(Player.Area.Monsters, id, records[i]) is { } stale)
                        {
                            Console.WriteLine($"[gateway] {Player.Connection.Remote} 0x01b1 monster 0x{id:x} life {stale} dropped: "
                                + $"the server killed it before this frame's write (order key 0x{BinaryPrimitives.ReadUInt32BigEndian(records[i].AsSpan(6)):x8})");
                            kept ??= [.. records[..i]];
                        }
                        else kept?.Add(records[i]);
                    if (kept is { Count: 0 }) return null;
                    return kept is null ? records : [.. kept];
                }
                if (create)
                    await SendWorldCreate(Player, id, () => Project() is { } records ? records.Single() : null,
                        log, wake: wake, awaitBirth: false);
                else if (remove)
                    await SendWorldRecordsEndingInRemoval(Player, id, Project, log);
                else
                    await SendWorldRecords(Player, id, Project, log);
                if (completed || Player.Connection.WorldOutput.Closed) return;
                await AreaDelay(Player, Program.FrameMs / 1000d);
            }
        }

        async Task RunOutput()
        {
            try
            {
                var aftermath = new Queue<Func<Task>>();
                var reader = output.Reader;
                Func<bool> current = () => Active;
                while (await reader.WaitToReadAsync())
                {
                    // Freeze the batch boundary. Newly published work belongs to the next
                    // batch. Preserve FIFO within both the presentation and aftermath pass.
                    int pending = reader.Count;
                    while (pending-- > 0 && reader.TryRead(out var entry))
                    {
                        Interlocked.Decrement(ref outputPending);
                        if (!Active) return;
                        if (entry.Aftermath) aftermath.Enqueue(entry.Work);
                        else await Execute(entry.Work);
                    }
                    while (aftermath.TryDequeue(out var work))
                    {
                        if (!Active) return;
                        await Execute(work);
                    }
                }

                async ValueTask Execute(Func<Task> intent)
                {
                    ProjectileOutputGuard.Value = current;
                    long start = ServerTrace.Budget ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    try { await intent(); }
                    finally { ProjectileOutputGuard.Value = null; }
                    if (!ServerTrace.Budget) return;
                    double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (ms >= 10.0)
                        Console.WriteLine($"[runout-slow] {Player.Connection.Remote} {ms:0}ms {intent.Method.DeclaringType?.Name}.{intent.Method.Name}");
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            { Player.Closed = true; Invalidate(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile output failed: {ex}");
                Player.Closed = true; Invalidate();
            }
        }

        ProjectileActorKey Key(uint id, SpawnedMonster monster)
        {
            if (!generations.TryGetValue(monster, out int value)) generations[monster] = value = ++generation;
            return new(id, value);
        }

        /// <summary>The actor key a monster has in this session's world: a monster's own shot names it as owner, so its
        /// flight never contacts the monster itself.</summary>
        public ProjectileActorKey ActorKey(uint id, SpawnedMonster monster) => Key(id, monster);

        // The runtime asks for the actors at every step of the simulation, thousands of times a second in a crowd, and
        // a new record and position function for each monster each time was a third of what a step cost. A monster keeps
        // its record for as long as what the record says stands: its id, its walk (the function reads that walk), its
        // side and its size. Each nested advance uses a separate list so a hit cannot overwrite the previous one.
        readonly Dictionary<SpawnedMonster, (uint Id, object Walk, bool Hostile, int Size, ProjectileActor Actor)> actorOf =
            new(ReferenceEqualityComparer.Instance);
        readonly List<EntityId> nearActorIds = [];
        ProjectileActor? playerActor;

        // The living list is usually still in the same order after a hit. Check each entry
        // again, but avoid another dictionary probe when all its inputs are unchanged.
        (SpawnedMonster Monster, object Walk, ProjectileActor Actor, long Revision)[] actorSlots = [];
        long actorRevision;

        ProjectileActor CachedMonsterActor(uint id, SpawnedMonster monster, int slot = -1)
        {
            var walk = monster.Walk;
            int size = LivingCollision.Size(monster);
            if ((uint)slot < (uint)actorSlots.Length)
            {
                ref readonly var last = ref actorSlots[slot];
                if (last.Revision == actorRevision && ReferenceEquals(last.Monster, monster)
                    && ReferenceEquals(last.Walk, walk) && last.Actor.Key.Id == id
                    && last.Actor.Size == size && (last.Actor.Team == 2) == monster.Hostile)
                    return last.Actor;
            }
            if (!actorOf.TryGetValue(monster, out var kept) || kept.Id != id || !ReferenceEquals(kept.Walk, walk)
                || kept.Hostile != monster.Hostile || kept.Size != size)
            {
                // An out-of-order lookup can also replace an actor, even in a nested advance.
                actorRevision++;
                actorOf[monster] = kept = (id, walk, monster.Hostile, size, MonsterActor(Key(id, monster), walk, monster.Hostile, size));
            }
            if ((uint)slot < (uint)actorSlots.Length)
                actorSlots[slot] = (monster, walk, kept.Actor, actorRevision);
            return kept.Actor;
        }

        void AddTotemsAndPlayer(List<ProjectileActor> result)
        {
            var totems = Player.Totems.All;
            double clock = AreaTime(Player);
            for (int i = 0; i < totems.Count; i++)
                if (totems[i].Alive(clock)) InOrder(result, TotemActor(totems[i]));
            if (Player.PlayerLife > 0)
                InOrder(result, PlayerActor());
        }

        ProjectileActor PlayerActor() => playerActor ??= new(new(Player.Id, epoch), 1,
            t => Vector(Player.Walk.Position(t / (double)ProjectileRuntime.QuantaPerSecond)), LivingCollision.PlayerSize)
            { Size = LivingCollision.PlayerSize, InsideEndpoints = (from, until) => InsideEndpoints(Player.Walk, from, until) };

        public ProjectileActor? Actor(ProjectileActorKey key, long at)
        {
            if (tornadoes.TryGetValue(key.Id, out var orb) && orb.Actor.Key == key && orb.Absorbs(at))
                return orb.Actor;
            if (waterSphere is { } sphere && sphere.Actor!.Key == key && at < sphere.Until)
                return sphere.Actor;
            if (key.Id == Player.Id && key.Generation == epoch)
                return Player.PlayerLife > 0 ? PlayerActor() : null;
            var totems = Player.Totems.All;
            double clock = AreaTime(Player);
            for (int i = 0; i < totems.Count; i++)
                if (totems[i].Id == key.Id && key.Generation == epoch && totems[i].Alive(clock))
                    return TotemActor(totems[i]);
            if (Player.Area.Monsters.TryGetValue(key.Id, out var monster)
                && !monster.Dead && monster.Life > 0 && !monster.WorldHidden
                && !ArenaHazards.Untargetable(Player, monster)
                && generations.TryGetValue(monster, out int gen) && gen == key.Generation)
                return CachedMonsterActor(key.Id, monster);
            return null;
        }

        public IReadOnlyList<ProjectileActor> Actors(long from, long until)
        {
            var result = new List<ProjectileActor>();
            CollectActors(from, until, result);
            return result;
        }

        public void CollectActors(long from, long until, List<ProjectileActor> result)
        {
            var living = Player.Area.SyncLivingMonsters();
            if (living.Count >= 48 && living.Count > actorSlots.Length)
                actorSlots = new (SpawnedMonster, object, ProjectileActor, long)[Math.Max(living.Count, actorSlots.Length * 2)];
            result.EnsureCapacity(living.Count + Player.Totems.All.Count + 1);
            for (int i = 0; i < living.Count; i++)
            {
                var (id, monster) = living[i];
                if (monster.Dead || monster.Life == 0 || monster.WorldHidden || ArenaHazards.Untargetable(Player, monster)) continue;
                result.Add(CachedMonsterActor(id, monster, i));
            }
            // A monster that died or left keeps its record and generation until here; in a long fight (a horde, a
            // Simulacrum run) both tables would hold every monster the area ever had. Pruned now and then, not per step:
            // records only for the living, generations only for the dead that left the list (a corpse keeps its key).
            if (actorOf.Count > 2 * result.Count + 64) PruneActors();
            // The monsters come in id order; the totems and the player go where that order puts them, so the runtime
            // finds the list already in its contact order (id, then generation) and does not sort it again at every step.
            // A totem's position callback follows its path or relocation without replacing the record.
            AddTotemsAndPlayer(result);
            AddHydrosphereActors(result, from);
            AddTornadoActors(result, from);
        }

        int areaMaxMonsterRadius = 4;
        int areaMaxRadiusCount = -1;
        int areaMaxRadiusVersion = -1;

        // Bound dense grid queries to the largest monster footprint present in this area (keeping the
        // 4-cell default for ordinary maps while expanding for large bosses such as Arakaali or Kitava).
        int AreaMaxMonsterRadius()
        {
            var area = Player.Area;
            int count = area.Monsters.Count;
            int version = area.MonstersVersion;
            if (count != areaMaxRadiusCount || version != areaMaxRadiusVersion)
            {
                int max = 4;
                foreach (var monster in area.Monsters.Values)
                {
                    int size = LivingCollision.Size(monster);
                    if (size > max) max = size;
                }
                areaMaxMonsterRadius = max;
                areaMaxRadiusCount = count;
                areaMaxRadiusVersion = version;
            }
            return areaMaxMonsterRadius;
        }

        public IReadOnlyList<ProjectileActor> ActorsNear(ProjectileVector centre, double radius, long at)
        {
            List<ProjectileActor> result = [];
            CollectActorsNear(centre, radius, at, result);
            return result;
        }

        struct ActorBoxCollectContext(ProjectileSession session, List<ProjectileActor> result)
        {
            public readonly ProjectileSession Session = session;
            public readonly List<ProjectileActor> Result = result;
        }

        public void CollectActorsInBox(long from, long until, double minX, double minY, double maxX, double maxY,
            List<ProjectileActor> result)
        {
            var area = Player.Area;
            if (!area.Driven || area.SpatialGrid.Count == 0 || area.Monsters.Count < 48)
            {
                CollectActors(from, until, result);
                return;
            }
            int pad = global::World.WalkSlack + AreaMaxMonsterRadius();
            int left = (int)Math.Floor(minX) - pad;
            int top = (int)Math.Floor(minY) - pad;
            int right = (int)Math.Ceiling(maxX) + pad;
            int bottom = (int)Math.Ceiling(maxY) + pad;
            var ctx = new ActorBoxCollectContext(this, result);
            area.SpatialGrid.ForEachInBox(left, top, right, bottom, SpatialGrid.RankBlockingActor, ref ctx,
                static (in SpatialGrid.SpatialEntry e, ref ActorBoxCollectContext c) =>
                {
                    SpawnedMonster? monster = e.Entity as SpawnedMonster;
                    if (monster is null)
                    {
                        if (e.Entity is not null || !c.Session.Player.Area.Monsters.TryGetValue(e.Id.Value, out monster))
                            return true;
                    }
                    if (monster.Dead || monster.Life == 0 || monster.WorldHidden
                        || ArenaHazards.Untargetable(c.Session.Player, monster))
                        return true;
                    c.Result.Add(c.Session.CachedMonsterActor(e.Id.Value, monster));
                    return true;
                });
            if (result.Count > 1)
                result.Sort(static (a, b) =>
                {
                    int cmp = a.Key.Id.CompareTo(b.Key.Id);
                    return cmp != 0 ? cmp : a.Key.Generation.CompareTo(b.Key.Generation);
                });
            if (actorOf.Count > 2 * area.Monsters.Count + 64) PruneActors();
            AddTotemsAndPlayer(result);
            AddHydrosphereActors(result, from);
            AddTornadoActors(result, from);
        }

        public void CollectActorsNear(ProjectileVector centre, double radius, long at, List<ProjectileActor> result)
        {
            var area = Player.Area;
            if (!area.Driven || area.SpatialGrid.Count == 0 || area.Monsters.Count < 48)
            {
                CollectActors(at, at, result);
                return;
            }
            var ctx = new ActorBoxCollectContext(this, result);
            area.ForEachMonsterNear((centre.X, centre.Y), radius + AreaMaxMonsterRadius(), ref ctx,
                static (uint id, SpawnedMonster monster, ref ActorBoxCollectContext c) =>
                {
                    if (monster.Dead || monster.Life == 0 || monster.WorldHidden
                        || ArenaHazards.Untargetable(c.Session.Player, monster))
                        return true;
                    c.Result.Add(c.Session.CachedMonsterActor(id, monster));
                    return true;
                });
            if (result.Count > 1)
                result.Sort(static (a, b) =>
                {
                    int cmp = a.Key.Id.CompareTo(b.Key.Id);
                    return cmp != 0 ? cmp : a.Key.Generation.CompareTo(b.Key.Generation);
                });
            AddTotemsAndPlayer(result);
            AddHydrosphereActors(result, at);
            AddTornadoActors(result, at);
        }

        // Its own method: a lambda in the loop above made the loop keep its walk in a new closure at every monster of
        // every call (24 bytes each), also when the kept record was used.
        static ProjectileActor MonsterActor(ProjectileActorKey key, PlayerWalk walk, bool hostile, int size) =>
            new(key, hostile ? 2 : 1, t => Vector(walk.Position(t / (double)ProjectileRuntime.QuantaPerSecond)), Math.Max(0, size))
                { Size = size, InsideEndpoints = (from, until) => InsideEndpoints(walk, from, until) };

        static bool InsideEndpoints(PlayerWalk walk, long from, long until) =>
            walk.InsideEndpoints(from / (double)ProjectileRuntime.QuantaPerSecond, until / (double)ProjectileRuntime.QuantaPerSecond);

        readonly System.Runtime.CompilerServices.ConditionalWeakTable<TotemState.Totem, ProjectileActor> totemActors = [];
        ProjectileActor TotemActor(TotemState.Totem totem)
        {
            if (totemActors.TryGetValue(totem, out var kept)) return kept;
            totemActors.Add(totem, kept = CreateTotemActor(totem));
            return kept;
        }

        // Keep the movement callbacks' closure off the per-sweep cache-hit path.
        ProjectileActor CreateTotemActor(TotemState.Totem totem) =>
            new(new(totem.Id, epoch), 1,
                t => Vector(totem.Movement is { } movement
                    ? movement.Path.Position(t / (double)ProjectileRuntime.QuantaPerSecond) : totem.At), Math.Max(0, totem.BodySize))
                {
                    Size = totem.BodySize,
                    InsideEndpoints = (from, until) => totem.Movement is not { } movement
                        || InsideEndpoints(movement.Path, from, until),
                };

        static readonly Comparer<ProjectileActor> ContactOrder = Comparer<ProjectileActor>.Create((a, b) =>
            a.Key.Id != b.Key.Id ? a.Key.Id.CompareTo(b.Key.Id) : a.Key.Generation.CompareTo(b.Key.Generation));

        static void InOrder(List<ProjectileActor> actors, ProjectileActor actor)
        {
            int at = actors.Count == 0 || ContactOrder.Compare(actors[^1], actor) <= 0 ? actors.Count
                : actors.BinarySearch(actor, ContactOrder);
            actors.Insert(at < 0 ? ~at : at, actor);
        }

        void PruneActors()
        {
            Array.Clear(actorSlots);
            var monsters = Player.Area.Monsters;
            bool Listed(SpawnedMonster m) => m.Entity is { } e
                && monsters.TryGetValue(e.Id, out var body) && ReferenceEquals(m, body);
            // Dictionary.Remove preserves active enumerators on this runtime.
            foreach (var monster in actorOf.Keys)
                if (monster.Dead || monster.Life == 0 || !Listed(monster)) actorOf.Remove(monster);
            // Sleeping living actors retain generation across re-entry.
            foreach (var monster in generations.Keys)
                if ((monster.Dead || monster.Life == 0) && !Listed(monster)) generations.Remove(monster);
        }

        // A trace visits many cells. Share only the delegates, so each cell still checks the current
        // walls, height revision and layout. Sloped shots keep a separate immutable ray for each trace.
        readonly Func<int, int, bool> gridWall;
        readonly Func<int, int, int?> gridHeight;

        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) =>
            ProjectileGeometry.TraceGrid(from, to, gridWall);

        ProjectileGrid.Area? blocking;
        bool blockingResolved;
        readonly string? projectileHeightOverride = Environment.GetEnvironmentVariable("Game_PROJECTILE_HEIGHT");
        readonly int? projectileHeightOverrideSteps = int.TryParse(Environment.GetEnvironmentVariable("Game_PROJECTILE_HEIGHT"), out int up) ? up : null;

        bool Wall(int x, int y) => Wall(x, y, 1);

        bool Wall(int x, int y, int clearance)
        {
            if (x < 0 || y < 0 || Player.Layout.GridW > 0 && x >= Player.Layout.GridW
                || Player.Layout.GridH > 0 && y >= Player.Layout.GridH) return true;
            if (!blockingResolved)
            {
                blocking = ProjectileGrid.Of(Player.Layout.Id, Player.Seed);
                blockingResolved = true;
            }
            return blocking?.Blocks(x, y, clearance) == true
                || Player.ProjectileWalls.Contains((x, y)) || Player.SightBarrier.Contains((x, y));
        }

        int? Height(int x, int y) => Player.SurfaceSteps(x, y);

        // Ground-crawling skills bind projectile vtable +0x548 to return 0 in 3.29.3c: they sample terrain height each
        // frame (0x7fffffff) and never block on explicit 3D terrain height.
        bool IsTerrainFollowingProjectile(ProjectileEntity p) =>
            p.Use.Payload is ProjectileOffense shot
            && SkillsFor(Player).EffectId(shot.Effect) is
                "Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark" or "Twister"
                or "FreezingPulse" or "FreezingPulseAltX" or "FreezingPulseAltY" or "FreezingPulseRoyale"
                or "LightningStrike" or "LightningStrikeAltX" or "LightningStrikeAltY" or "VaalLightningStrike";

        int LaunchStepsFor(ProjectileEntity p, ProjectilePresentation presentation) =>
            presentation.LaunchHeight
            ?? projectileHeightOverrideSteps
            ?? (p.Use.Payload is ProjectileOffense { Spell: true }
                ? ProjectileAimHeight.SpellLaunchSteps
                : ProjectileHeight.DefaultSteps);

        // 1:1 3.29.3c sloped 3D height ray for explicit-height player projectiles (outbound primary + return/redirect
        // legs). Lobbed arcs, ground-crawling skills, continuation children, monster shots and minion shots keep the plain grid.
        ProjectileAimHeight.Ray? FlightRayFor(ProjectileEntity p)
        {
            if (flightRays.TryGetValue(p.Id, out var existing)) return existing;
            if (p.ParentId != 0 || p.Phase > 0 || p.Use.Team != 1 || p.Profile.Lobbed
                || IsTerrainFollowingProjectile(p)
                || p.Use.Payload is ObjectProjectileOffense or MinionProjectileOffense)
                return null;
            var origin = p.Use.Origin;
            ProjectileAimHeight.Ray? primary = p.Profile.TerrainSteps is { } steps
                ? Height((int)Math.Round(origin.X), (int)Math.Round(origin.Y)) is int ground
                    ? new(origin, p.Direction, ground + steps.LaunchHeight, 0) : null
                : ProjectileAimHeight.Primary(origin, p.Use.Aim, LaunchStepsFor(p, PresentationFor(p)), gridHeight);
            if (primary is not { } launch)
            {
                flightRays[p.Id] = null;
                return null;
            }
            var ray = launch.WithLeg(p.Position, p.Direction);
            flightRays[p.Id] = ray;
            return ray;
        }

        public TerrainContact? TraceFlight(ProjectileEntity p, ProjectileVector from, ProjectileVector to)
        {
            var ray = FlightRayFor(p);
            if (p.Phase == 0 && p.Profile.TerrainSteps is { } steps && p.TerrainLeg is { } leg)
                return TraceSteps(leg, from, to, steps.Clearance, ray);
            return ray is { } slope ? TraceSlope(from, to, slope) : TraceTerrain(from, to);
        }

        TerrainContact? TraceSteps((ProjectileVector Start, ProjectileVector Target) leg, ProjectileVector from,
            ProjectileVector to, int clearance, ProjectileAimHeight.Ray? ray) =>
            ProjectileGeometry.TraceTerrainSteps(leg.Start, leg.Target, from, to,
                (x, y) => Wall(x, y, clearance) || ray?.Blocks(x, y, gridHeight) == true);

        TerrainContact? TraceSlope(ProjectileVector from, ProjectileVector to, ProjectileAimHeight.Ray ray) =>
            ProjectileGeometry.TraceGrid(from, to, (x, y) => Wall(x, y) || ray.Blocks(x, y, gridHeight));

        public ProjectileHitResult Hit(ProjectileDamage contact)
        {
            if (!Active) return ProjectileHitResult.Miss;
            // A monster's shot: the player is the target and the monster's damage pipeline commits the hit.
            if (contact.Projectile.Use.Payload is HostileProjectileOffense hostile) return HostileHit(this, contact, hostile);
            // A player minion's shot: a hostile monster is the target and the existing minion outcome pipeline owns it.
            if (contact.Projectile.Use.Payload is MinionProjectileOffense minion) return MinionProjectileHit(this, contact, minion);
            // A server object's shot (a trial's dart trap): its own rule commits the hit.
            if (contact.Projectile.Use.Payload is ObjectProjectileOffense thrown) return thrown.Hit(this, contact);
            if (contact.Projectile.Use.Payload is not ProjectileOffense shot || shot.Valid?.Invoke() == false)
                return ProjectileHitResult.Miss;
            if (tornadoes.TryGetValue(contact.Target.Id, out var orb) && orb.Actor.Key == contact.Target)
                return ContactTornado(orb, contact, shot);
            if (waterSphere is { } sphere && sphere.Actor!.Key == contact.Target)
                return ContactHydrosphere(sphere, contact, shot);
            if (!Player.Area.Monsters.TryGetValue(contact.Target.Id, out var target) || target.Dead || target.Life == 0 || target.WorldHidden || ArenaHazards.Untargetable(Player, target)
                || Key(contact.Target.Id, target) != contact.Target) return ProjectileHitResult.Miss;
            if (contact.Stage == SoulrendPulseStage && shot.Soulrend is { } soulrend)
                return ApplySoulrendDamage(Player, contact.Target.Id, target, soulrend,
                    contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            if (contact.Stage == GatewayProjectileSkillProfiles.EssenceDrainBurstStage)
                return EssenceDrainBurstLocked(Player.Area, contact.Target.Id, target, shot, contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            if (contact.Stage == FleshrendPulseStage && shot.Fleshrend is { } fleshrend)
                return ApplyFleshrendDamage(contact, target, fleshrend);
            if (contact.Phase == 0 && shot.ExcludedTarget == contact.Target) return ProjectileHitResult.Miss;
            var random = contact.Projectile.RandomSource;
            if (MonsterAvoidsProjectile(target, random)) return ProjectileHitResult.Miss;
            if (shot.RampageEpoch is long ownedEpoch)
            {
                if (!RampageEffectCurrent(Player, ownedEpoch) || !target.Hostile || target.OwnerId is not null)
                    return ProjectileHitResult.Miss;
                double contactTime = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
                int ownedHitChance = 100;
                if (!shot.Spell)
                {
                    ownedHitChance = RampageAttackHitChance(Player, contact.Target.Id, target, shot.Accuracy,
                        contactTime);
                    if (!DamageModel.Hits(ownedHitChance, random.Next(100))) return ProjectileHitResult.Miss;
                }
                bool directProjectile = !contact.IsArea;
                var blockAttacker = !shot.Spell && (target.Effects.BlockChance > 0
                    || directProjectile && target.Effects[Stat.TriggerChargeAdditionalBlockChanceAgainstProjectilesPct] > 0)
                    ? StatSourceValues(Player) : null;
                int rampageBlockPct = MonsterBlocks(target, random, shot.Spell, contactTime, shot.SkillStats, blockAttacker,
                    projectile: directProjectile) ? MonsterBlockedDamagePct(target) : -1;
                if (rampageBlockPct == 0) return ProjectileHitResult.Blocked;
                var added = PoachersAddedPhysical(target, contactTime)
                    .Add(MasterOfMetalAddedPhysical(blockAttacker ?? StatSourceValues(Player), target))
                    .Scale(shot.RampageAddedEffectiveness);
                var rampagePacket = shot.Hit.Add(DamageType.Physical, added);
                var wallFire = FlameWallAddedFire(contact.Projectile);
                if (!wallFire.IsZero)
                    rampagePacket = rampagePacket.Add(DamageType.Fire, wallFire.Scale(shot.RampageAddedEffectiveness));
                var raw = rampagePacket.Scale(contact.Multiplier).Roll(random);
                // A Rampage attack that rolls to hit takes the same critical confirmation roll as every other attack
                // (the ordinary path below confirms with EvasionEntropy.ConfirmsCritical after RollCriticalStrike).
                // Only an attack needs that confirmation.
                bool crit = random.Next(10000) < shot.CriticalChance
                    + BrittleCriticalChance(target, contactTime)
                    && (shot.Spell || EvasionEntropy.ConfirmsCritical(ownedHitChance, Player.AttackAccuracyRandom));
                int ownedDamage = RampageOwnedDamage(target, raw, crit, !shot.Spell, contactTime, random);
                if (crit) ownedDamage = DamageModel.CriticalDamage(ownedDamage, CriticalMultiplierOn(target,
                    shot.CriticalMultiplier, shot.TargetCritical, contactTime, shot.NoExtraCriticalDamage));
                if (rampageBlockPct > 0)
                {
                    ApplyMonsterBlockedDamageLocked(Player, target, rampageBlockPct, ownedDamage, 0, contactTime,
                        allyAt: shot.Spell ? null : RoundCell(contact.Projectile.Use.Origin), byMinion: true);
                    return ProjectileHitResult.Blocked;
                }
                var ownerStats = CharacterPlayerStats(Player);
                var origin = RoundCell(contact.Projectile.Use.Origin);
                var ownedHit = ApplyMonsterHitLocked(Player, target, ownedDamage, rampageSource: true, playerStats: ownerStats,
                    allyAt: shot.Spell ? null : origin, cull: shot.Spell ? Cull.Of(ownerStats, shot.SkillStats, crit, spell: true)
                        : MinionCullLocked(Player, null, origin, contactTime));
                if (ownedHit is null) return ProjectileHitResult.Miss;
                ApplyFlameWallBurn(contact, target, Player.Area);
                Player.RecentEvents.RecordCriticalOutcome(
                    contact.At / (double)ProjectileRuntime.QuantaPerSecond, crit);
                if (ownedHit.Value.StageStarts) CommitProjectileBossStage(this, contact.Target.Id, target, contact.At);
                var stun = RampageStatusLocked(Player, contact.Target.Id, target, shot.RampageSkill,
                    contact.At / (double)ProjectileRuntime.QuantaPerSecond);
                Note($"Rampage projectile hit 0x{contact.Target.Id:x} for {ownedDamage}");
                if (ownedHit.Value.Life == 0)
                {
                    CommitProjectileKill(this, contact.Target.Id, target, contact.At,
                        contact.Projectile.RewardRandomSource, playerKill: false, skillStats: null, meleeKill: false,
                        killerId: contact.Projectile.Use.Emitter.Id);
                    if (shot.RampageSkill?.Get(Stat.ExplodeOnKillPctFireDamageToDeal) is int pct and > 0)
                        Enqueue(() => RampageKillExplosion(Player, ownedEpoch,
                            contact.Target.Id, target, pct));
                }
                else if (stun is not null)
                    Enqueue(() => SendRampageStun(Player, stun));
                return ProjectileHitResult.Hit;
            }
            return HitPlayerProjectile(contact, shot, target, random);
        }

        int advanceHits;

        sealed class VolleyHitPlan
        {
            public IReadOnlyDictionary<uint, int>? PlayerStats;
            public IReadOnlyDictionary<uint, int>? ContactStats;
            public long GraphRuleRuns = -1;
            public bool IsArea;
            public AttackAccuracyProfile BaseAccuracy;
            public string? ShotEffectId;
            public bool IsAttackEffect;
            public bool IsElementalSkill;
            public bool ProjectileAttack;
            public bool IsClaw;
            public int DeadeyeFarShot;
            public int ChainedChaosPct;
            public int PierceCritPct;
            public bool Kineticism;
            public int OverwhelmPhys;
            public int ProfaneChance;
            public HitRollModifiers HitRolls;
            public bool Suppressed;
            public HitRollModifiers PreRollNonFinal;
            public HitRollModifiers PreRollFinal;
            public long CriticalDoubleDamage;
            public Penetration.PerType UnblindedPenetration;
            public LeechSources ClawLeech = null!;
            public Cull CullNormal;
            public Cull CullCrit;
            public KillLootSupport KillLoot;
            public AttackAilmentGains AttackAilmentGains;
            public IReadOnlyDictionary<uint, int>? DebuffSkillStats;
            public BlindHitInput WeaponBlind;
            public bool SummonSacredWisps;
            public bool CanTotemLeechBase;
            public bool SupportFullLifeBleed;
            public bool CannotBeReflectedOrLeechTotem;
            public bool HasGloveEnchant;
            public bool HasRageOnHitBase;
            public RageState.Inputs RageInputs;
            public bool HasSoulGainPrevention;
            public bool WeaponAllDamageChills;
            public bool HasConditionalSupportDamage;
            public int WitherElementalPerStack;
        }

        VolleyHitPlan GetVolleyHitPlan(ProjectileOffense shot, IReadOnlyDictionary<uint, int> player,
            IReadOnlyDictionary<uint, int> contactStats, bool isArea)
        {
            long runs = Player.StatsComp.Graph?.RuleRuns ?? -1;
            if (shot.CachedVolleyPlan is VolleyHitPlan existing
                && ReferenceEquals(existing.PlayerStats, player)
                && ReferenceEquals(existing.ContactStats, contactStats)
                && existing.GraphRuleRuns == runs
                && existing.IsArea == isArea)
                return existing;

            var skills = SkillsFor(Player);
            var plan = new VolleyHitPlan
            {
                PlayerStats = player,
                ContactStats = contactStats,
                GraphRuleRuns = runs,
                IsArea = isArea,
                ShotEffectId = skills.EffectId(shot.Effect),
                IsAttackEffect = shot.WeaponAttack || skills.IsAttack(shot.Effect),
                IsElementalSkill = IsElementalSkill(Player, shot.Effect),
                IsClaw = shot.WeaponAttack && WeaponIdentity.CountsAs(shot.WeaponClass, shot.WeaponLocal, "Claw"),
            };
            plan.ProjectileAttack = !shot.Spell && (shot.ProjectileAttack ?? (shot.Effect < 0 || skills.IsProjectile(shot.Effect)));
            if (!shot.Spell)
            {
                plan.BaseAccuracy = shot.AccuracyProfile ?? new(shot.Accuracy, shot.AccuracyMoreUnique, shot.AccuracyMoreClose,
                    shot.AlwaysHits || AttackAccuracyProfile.AlwaysHits(contactStats, shot.SkillStats, shot.WeaponLocal))
                {
                    CannotBeEvadedVsBlinded = TargetStateModifiers.HasHitsCannotBeEvadedVsBlinded(contactStats, shot.SkillStats),
                    MoreVsMarked = TargetStateModifiers.MarkedAccuracyMorePct(contactStats, shot.SkillStats),
                };
            }
            plan.DeadeyeFarShot = player.GetValueOrDefault(Stat.DeadeyeProjectileDamagePlusPctFinalMaxAsDistanceTravelledIncreases);
            plan.ChainedChaosPct = player.GetValueOrDefault(Stat.ProjectileNonChaosDamageToAddAsChaosDamagePctIfChained);
            plan.PierceCritPct = player.GetValueOrDefault(Stat.PiercingProjectilesCriticalStrikeChancePlusPct);
            plan.Kineticism = plan.ProjectileAttack && player.GetValueOrDefault(Stat.KeystoneBarbedTips) != 0;
            var weaponLocal = shot.WeaponAttack ? shot.WeaponLocal : null;
            plan.OverwhelmPhys = TargetStateModifiers.OverwhelmPhysicalPct(player, shot.SkillStats, weaponLocal, attack: !shot.Spell);
            plan.ProfaneChance = FlaskGrounds.ProfaneChance(player.GetValueOrDefault);
            plan.HitRolls = HitRollsFor(Player, player);
            plan.Suppressed = new SkillDamageContext(shot.Spell ? SkillHitKind.Spell : SkillHitKind.Attack, player).Suppressed;
            var baseRoll = plan.HitRolls.WithoutDamageScaling();
            bool exertedAttack = shot.DirectAttackContact && !shot.Mirage;
            int shotExertWarcries = !exertedAttack ? 0 : (shot.IntimidatingCryExerted ? 1 : 0) + shot.OtherWarcryExertions + (shot.RallyingDamage.HasValue ? 1 : 0);
            plan.PreRollNonFinal = WithExertedAttackRollModifiers(
                baseRoll.ForSkill(shot.SkillStats.GetValueOrDefault, shot.Spell, finalRepeat: false,
                    elementalSkill: plan.IsElementalSkill, effectId: plan.ShotEffectId, area: isArea),
                shot.IntimidatingCryExerted, shotExertWarcries, player, shot.SkillStats).ForWeapon(shot.WeaponLocal);
            plan.PreRollFinal = WithExertedAttackRollModifiers(
                baseRoll.ForSkill(shot.SkillStats.GetValueOrDefault, shot.Spell, finalRepeat: true,
                    elementalSkill: plan.IsElementalSkill, effectId: plan.ShotEffectId, area: isArea),
                shot.IntimidatingCryExerted, shotExertWarcries, player, shot.SkillStats).ForWeapon(shot.WeaponLocal);
            plan.CriticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(player, shot.SkillStats);
            plan.UnblindedPenetration = shot.Penetration.ResolveTarget(false);
            plan.ClawLeech = MasteryMechanics.WithClawHandGain(shot.Leech, player, shot.WeaponClass, shot.WeaponLocal, shot.OffHandWeapon);
            bool bowAttack = shot.WeaponAttack && shot.DirectAttackContact && shot.WeaponClass == "Bow";
            AttackHand? hand = shot.WeaponAttack ? (shot.OffHandWeapon ? AttackHand.Off : AttackHand.Main) : null;
            plan.CullNormal = Cull.Of(player, shot.SkillStats, critical: false, shot.Spell, weaponHit: !shot.Spell, bowAttack: bowAttack)
                .WithWeapon(weaponLocal).WithHand(player, hand);
            plan.CullCrit = Cull.Of(player, shot.SkillStats, critical: true, shot.Spell, weaponHit: !shot.Spell, bowAttack: bowAttack)
                .WithWeapon(weaponLocal).WithHand(player, hand);
            plan.KillLoot = KillLootSupport.Read(shot.SkillStats);
            plan.AttackAilmentGains = shot.ActualCaster is null && !shot.Spell ? AttackAilmentGains.Capture(player, attack: true) : default;
            plan.DebuffSkillStats = WithWeaponHandDebuffStats(shot.SkillStats, player, weaponLocal, offHand: shot.OffHandWeapon, weaponClass: shot.WeaponClass);
            plan.WeaponBlind = WithWeaponHandBlind(shot.Blind, player, shot.SkillStats, shot.OffHandWeapon);
            plan.SummonSacredWisps = shot.ActualCaster is null && !shot.Spell && !shot.FromTrapOrMine && !shot.FromTotem
                && shot.SkillStats.GetValueOrDefault(Stat.SummonSacredWispsOnHit) > 0;
            plan.CannotBeReflectedOrLeechTotem = shot.SkillStats.GetValueOrDefault(Stat.DamageCannotBeReflectedOrLeechIfUsedByOtherObject) != 0;
            plan.CanTotemLeechBase = shot.FromTotem && !plan.CannotBeReflectedOrLeechTotem;
            plan.SupportFullLifeBleed = shot.SkillStats.GetValueOrDefault(Stat.SupportDamageWhileOnFullLifePlusPctFinal) != 0;
            plan.HasGloveEnchant = HasWornGloveEnchant(Player, GloveOnHitEffects, UniqueInfernoOnCritEffect);
            plan.WeaponAllDamageChills = MasteryMechanics.WeaponAllDamageCanChill(player, shot.SkillStats, shot.Spell, shot.WeaponClass, weaponLocal);
            bool immolateResolvedPlan = shot.Spider is not null || shot.SpiderArea is not null;
            plan.HasConditionalSupportDamage = HasConditionalSupportDamage(shot.SkillStats, !shot.Spell, immolateResolvedPlan, shot.Ignite.ControlledBlaze);
            plan.WitherElementalPerStack = player.GetValueOrDefault(Stat.EnemiesWitheredByYouTakePlusPctIncreasedElementalDamageFromYourHits);
            if (shot.ActualCaster is null)
            {
                int RageGet(uint name) => (int)Math.Clamp((long)RageStat(player, name)
                    + (shot.SkillStats is null ? 0 : RageStat(shot.SkillStats, name)), int.MinValue, int.MaxValue);
                var rageInputs = RageStats.Inputs(Player, RageGet);
                if (!shot.Spell)
                {
                    string? fam = shot.FromTrapOrMine || shot.FromTotem ? null : WeaponTypeDamage.FamilyOf(shot.WeaponClass);
                    if (fam is "axe" or "sword")
                    {
                        long weaponRage = RageGet(Stat.GainXRageOnHitWithAxesSwords);
                        if (fam == "axe") weaponRage += RageGet(Stat.GainXRageOnHitWithAxes);
                        rageInputs = rageInputs with { GainOnAttackHit = ActorScale.Saturate(rageInputs.GainOnAttackHit + weaponRage) };
                    }
                    if (RageGet(Stat.GloveImplicitGainRageOnAttackHitCooldownMs) > 0)
                        rageInputs = rageInputs with { GainOnAttackHit = ActorScale.Saturate((long)rageInputs.GainOnAttackHit + 1) };
                }
                plan.RageInputs = rageInputs;
                plan.HasSoulGainPrevention = RageGet(Stat.HasSoulGainPrevention) != 0;
                plan.HasRageOnHitBase = !rageInputs.CannotGain && (rageInputs.GainOnHit > 0
                    || (!shot.Spell && (rageInputs.GainOnAttackHit > 0 || rageInputs.GainOnAttackCritical > 0))
                    || rageInputs.MaximumOnHitGainChance > 0);
            }
            shot.CachedVolleyPlan = plan;
            return plan;
        }

        ProjectileHitResult HitPlayerProjectile(ProjectileDamage contact, ProjectileOffense shot,
            SpawnedMonster target, Random random)
        {
            advanceHits++;
            double at = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
            bool ownHit = shot is { ActualCaster: null, FromTrapOrMine: false, FromTotem: false, Mirage: false }
                && contact.Projectile.Use.Emitter.Id == Player.Id;
            int hitChance = 100;
            int targetBlindLess = MonsterBlindValue(Player, contact.Target.Id, target, at).Less;
            bool targetBlinded = targetBlindLess > 0;
            // Resolve at contact so a weapon swap during flight still takes effect.
            var contactStats = shot.ActualCaster ?? StatSourceValues(Player);
            var player = shot.ActualCaster ?? CharacterPlayerStats(Player);
            var vplan = GetVolleyHitPlan(shot, player, contactStats, contact.IsArea);
            if (!shot.Spell)
            {
                var accuracy = AccuracyAgainst(Player, contact.Target.Id, at, vplan.BaseAccuracy);
                hitChance = AttackHitChanceAt(Player, contact.Target.Id, target, at, accuracy, null, ownHit, knownBlindLess: targetBlindLess);
                if (!accuracy.CannotBeEvaded && !target.AttackEvasion.Hits(hitChance, at, Player.AttackAccuracyRandom))
                    return ProjectileHitResult.Miss;
            }
            bool projectileContact = !contact.IsArea;
            bool monsterBlocked = MonsterBlocks(target, random, shot.Spell, at, shot.SkillStats, contactStats,
                projectile: projectileContact, playerId: Player.Id, weaponClass: shot.WeaponClass, weaponLocal: shot.WeaponLocal);
            if (monsterBlocked && ownHit) QueueMonsterTempestShieldLocked(Player, target, AreaTime(Player));
            if (monsterBlocked && MonsterBlockedDamagePct(target) == 0 && (target.Invulnerable || target.CannotBeStunned || target.Effects.CannotBeStunned
                || target.Effects[Stat.CannotBeStunnedByBlockedHits] != 0 || at < target.StunImmuneUntil))
                return ProjectileHitResult.Blocked;
            // Select the profile only for an accepted contact, before this hit can apply Blind or other ailments.
            TargetContact conditional = default;
            var addedPhysical = shot.Spider is not null || shot.ExplosiveBlast is not null
                ? PoachersAddedPhysical(target, at)
                    .Add(MasterOfMetalAddedPhysical(shot.Spider?.Stats ?? contactStats, target))
                : default;
            var immolateFire = shot.Spider is not null
                ? ImmolateAddedFire(Player, shot.Spider.Stats, target, at)
                : shot.SpiderArea is not null
                    ? ImmolateAddedFire(Player, shot.SpiderArea.Stats, target, at) : default;
            if (shot.Spider is { } spider)
            {
                if (spider.HasTargetConditions) conditional = ContactDamage(Player, target, at, spider.Stats, spider.Local);
                long trajectoryIncrease = (long)shot.DamageIncreasePerChain * contact.Projectile.CompletedChains
                    + (long)shot.DamageIncreasePerPierce * contact.Projectile.EnemiesPierced;
                long remainingIncrease = Math.Min(100L, (long)shot.DamageIncreasePerRemainingChain
                    * contact.Projectile.ChainsRemaining);
                long previousHitIncrease = (long)shot.DamageIncreasePerPreviousHit * contact.Projectile.SuccessfulHits;
                conditional = conditional with
                {
                    HitIncrease = conditional.HitIncrease + trajectoryIncrease + remainingIncrease + previousHitIncrease
                        + (contact.IsArea ? 0 : shot.DistanceDamage.IncreasedHit(contact.Projectile.Distance)),
                    AilmentIncrease = conditional.AilmentIncrease + remainingIncrease,
                    AddedPhysical = addedPhysical,
                    AddedFire = FlameWallAddedFire(contact.Projectile)
                        .Add(shot.WeaponAttack && shot.WeaponClass == "Bow" ? XophPierceAddedFireRange(spider.Stats, contact.Projectile.EnemiesPierced) : default),
                };
            }
            int targetWebs = target.SpiderWebs.Count(at);
            bool targetIgnited = target.Ignites.IgnitedAt(at);
            bool targetBleeding = target.Bleeds.IgnitedAt(at);
            bool targetLowLife = EnemyOnLowLife(target);
            bool targetMaimed = EnemyMaimed(target, at);
            bool immolateResolved = shot.Spider is not null || shot.SpiderArea is not null;
            TargetStateEffects targetEffects = default;
            string? shotEffectId = vplan.ShotEffectId;
            if ((shot.Spider ?? shot.SpiderArea) is { HasTargetStateModifiers: true } tsSource)
            {
                var pEntity = contact.Projectile;
                bool piercing = !pEntity.Profile.CannotPierce && !pEntity.Profile.StopOnEnemy
                    && (pEntity.PiercesRemaining != 0 || pEntity.Phase > 0 && pEntity.Profile.PierceAllOnReturn
                        || pEntity.Use.TargetPierce?.Invoke(contact.Target) == true);
                bool chainedFrom = !pEntity.Profile.CannotChain && !pEntity.Profile.StopOnEnemy
                    && pEntity.ChainsRemaining > 0 && !piercing;
                bool nearbyTarget = pEntity.Distance <= TargetStateModifiers.NearbyProjectileCells;
                var tsSnapshot = TargetStateSnapshotLocked(Player, contact.Target.Id, target, at, blinded: targetBlinded, nearby: nearbyTarget);
                var tsContext = new TargetStateContext(
                    Spell: !tsSource.Attack && !tsSource.Secondary,
                    Secondary: tsSource.Secondary,
                    Melee: tsSource.Melee,
                    Projectile: tsSource.Projectile,
                    Bow: tsSource.Bow,
                    HasWeapon: tsSource.Local is not null,
                    PiercingTarget: piercing,
                    ChainedFromTarget: chainedFrom,
                    EffectId: shotEffectId);
                targetEffects = TargetStateModifiers.Evaluate(in tsSnapshot, tsContext, tsSource.Stats, null, tsSource.Local);
            }
            DamagePacket shotHit = shot.Hit;
            DamagePacket? shotAreaHit = shot.AreaHit;
            MonsterIgnites.Settings shotIgnite = shot.Ignite;
            MonsterIgnites.Settings shotBleed = shot.Bleed;
            MonsterPoisons.Settings shotPoison = shot.Poison;
            if (!immolateFire.IsZero && immolateResolved)
            {
                var cone = contact.IsArea ? shot.ConeAilments : null;
                var primarySpider = cone is null ? shot.Spider : shot.SpiderArea;
                if (primarySpider is not null)
                {
                    var immolateSpider = primarySpider with
                    {
                        Raw = primarySpider.Raw.Add(DamageType.Fire, immolateFire.Scale(primarySpider.AddedDamageEffectiveness)),
                    };
                    var profile = SpiderDamageProfile(immolateSpider, targetWebs, targetBlinded, targetIgnited,
                        targetBleeding, targetLowLife, targetMaimed, contact: conditional, evaluatedEffects: targetEffects, random: random);
                    if (cone is not null)
                    {
                        shotAreaHit = profile.Hit.Scale(shot.HitProfileMore);
                        shotIgnite = profile.Ignite.ScaleDamage(shot.AilmentProfileMore);
                        shotBleed = profile.Bleed.ScaleDamage(shot.AilmentProfileMore);
                        shotPoison = profile.Poison.ScaleDamage(shot.AilmentProfileMore);
                    }
                    else
                    {
                        if (contact.IsArea && shot.SpiderArea is { } areaSpider)
                            shotAreaHit = SpiderDamageProfile(areaSpider with
                                {
                                    Raw = areaSpider.Raw.Add(DamageType.Fire, immolateFire.Scale(areaSpider.AddedDamageEffectiveness)),
                                }, targetWebs, targetBlinded, targetIgnited, targetBleeding, targetLowLife, targetMaimed,
                                contact: conditional, hitOnly: true, evaluatedEffects: targetEffects, random: random).Hit.Scale(shot.HitProfileMore);
                        shotHit = profile.Hit.Scale(shot.HitProfileMore);
                        shotIgnite = profile.Ignite.ScaleDamage(shot.AilmentProfileMore);
                        shotBleed = profile.Bleed.ScaleDamage(shot.AilmentProfileMore);
                        shotPoison = profile.Poison.ScaleDamage(shot.AilmentProfileMore);
                    }
                }
            }
            else
            {
                shot.ResolveAgainst(targetBlinded, targetWebs, targetIgnited, targetBleeding, targetLowLife, targetMaimed,
                    conditional, areaContact: contact.IsArea, targetEffects: targetEffects, random: random,
                    out shotHit, out shotAreaHit, out shotIgnite, out shotBleed, out shotPoison);
            }
            if (contact.IsArea && !addedPhysical.IsZero && shot.ExplosiveBlast is { } blast)
                shotAreaHit = blast.ExplosionHit(addedPhysical);
            double localScale = 1;
            var steel = shot.LancingSteelHits;
            if (steel?.Targets.Contains(contact.Target) == true)
                localScale *= steel.RepeatMultiplier;
            int projectileFreezeChance = 0;
            if (shot.FreezingPulseFalloff)
            {
                // Damage falls by up to half; the inherent freeze chance fades over the first quarter.
                double progress = FreezingPulseFlightProgress(contact.Projectile);
                localScale *= (1 - progress * .5);
                projectileFreezeChance = (int)Math.Round(25 * Math.Max(0, 1 - 4 * progress));
            }
            if (shot.DamageMorePerGroundBounce != 0 && contact.Projectile.GroundBounces > 0)
                localScale *= Math.Max(0, 1 + shot.DamageMorePerGroundBounce * (double)contact.Projectile.GroundBounces / 100);
            if (shot.DamageMoreAfterPierce != 0 && contact.Projectile.EnemiesPierced > 0)
                localScale *= Math.Max(0, 1 + shot.DamageMoreAfterPierce / 100d);
            double chainsMore = Math.Max(0, 1 + (double)shot.RemainingChainDamagePercent * contact.Projectile.ChainsRemaining / 100);
            if (shot.CompletedChainDamagePercent != 0)
                chainsMore *= Math.Max(0, 1 + (double)shot.CompletedChainDamagePercent
                    * (contact.Projectile.Profile.Chain - contact.Projectile.ChainsRemaining) / 100);
            // One stat build per contact: every input below reads the same owner state (captured above in vplan).
            bool exertedAttack = shot.DirectAttackContact && !shot.Mirage;
            double returnMore = contact.Phase > 0 ? shot.ReturnMultiplier : 1;
            double elementalMore = shot.DamageMorePerElementalAilment == 0 ? 1
                : ElementalHitDamageMore(shot.DamageMorePerElementalAilment, ElementalHitAilmentsOn(target, at));
            // Deadeye Far Shot: "up to X% more Damage with Hits and Ailments" as the projectile travels farther.
            int deadeyeFarShot = vplan.DeadeyeFarShot;
            double deadeyeFarShotMore = deadeyeFarShot > 0
                ? 1 + (deadeyeFarShot / 100.0) * Math.Clamp((contact.Projectile.Distance - 35.0) / 35.0, 0.0, 1.0) : 1;
            if (Quantities.HasOverrides)
                deadeyeFarShotMore = Quantities.OfDouble("deadeye_far_shot_multiplier", deadeyeFarShotMore,
                    s_deadeyeFarShotMultiplierInputs, [contact.Projectile.Distance, deadeyeFarShot]);
            double ailmentMore = localScale * chainsMore * returnMore * elementalMore * deadeyeFarShotMore * (!exertedAttack ? 1
                : ExertedAttackMore(shot.SkillStats, shot.IntimidatingCryExerted, shot.OtherWarcryExertions, shot.RallyingDamage,
                    player, ambush: shot.CriticalRoll?.AmbushExerted == true));
            if (ailmentMore != 1)
            {
                shotIgnite = RepeatAilment(shotIgnite, ailmentMore);
                shotBleed = RepeatAilment(shotBleed, ailmentMore);
                shotPoison = RepeatAilment(shotPoison, ailmentMore);
            }
            if (exertedAttack && shot.CriticalRoll is { } attackRoll
                && InfernalIgniteMore(MeleeWarcryTriggersFor(attackRoll), player) is var igniteMore && igniteMore != 1)
                shotIgnite = RepeatAilment(shotIgnite, igniteMore);
            double more = localScale * contact.Multiplier * returnMore * elementalMore;
            if (!contact.IsArea && shot.CloseArrowHitMorePct != 0 && TargetAccuracy.InCloseRange(contact.Projectile.Distance))
                more *= DamageFactor(shot.CloseArrowHitMorePct);
            if (ReferenceEquals(shot.BrandedTarget, target))
                more *= Math.Max(0, 1 + GolemStat(shot.SkillStats, Stat.TriggerBrandSupportHitDamagePlusPctFinalVsBrandedEnemy) / 100.0);
            if (!shot.Spell && shot.FarShot) more *= WardBreakEffects.FarShot(contact.Projectile.Distance);
            if (!shot.Spell && shot.PointBlank) more *= WardBreakEffects.PointBlank(contact.Projectile.Distance);
            if (shot.FarArrowHitMorePct != 0 && projectileContact && shot.DirectAttackContact && shot.ProjectileAttack != false)
            {
                var use = contact.Projectile.Use;
                bool close = ownHit ? InCloseRange(Player, target, at) : TargetAccuracy.InCloseRange(
                    ((Actor(use.Emitter, contact.At)?.Position(contact.At) ?? use.Origin) - Vector(target.Walk.Position(at))).Length);
                if (!close) more *= Math.Max(0, 1 + shot.FarArrowHitMorePct / 100d);
            }
            more *= deadeyeFarShotMore;
            if (shot.ShatteringSteelAmmoHitBonus > 0)
                more *= 1 + shot.ShatteringSteelAmmoHitBonus * Math.Clamp((70 - contact.Projectile.Distance) / 60, 0, 1);
            var baseHit = contact.IsArea ? shotAreaHit ?? shotHit : shotHit;
            // The Reliquarian's Gloomfang: "Projectiles that have Chained gain {0}% of Non-Chaos Damage as extra Chaos
            // Damage": that share of the chaos a 100% gain adds, which PlayerHitDamage.Resolve put on the packet at
            // release with chaos modifiers and prohibitions applied (DamagePacket.PendingChaosGain).
            if (contact.Projectile.CompletedChains > 0 && vplan.ChainedChaosPct > 0)
                baseHit = baseHit.WithPendingChaosShare(vplan.ChainedChaosPct);
            var hitRolls = vplan.HitRolls;
            var packet = vplan.Suppressed ? DamagePacket.Empty
                : hitRolls.DamageFactor == 1 ? baseHit.Scale(more * chainsMore) : baseHit.Scale(hitRolls.DamageFactor * more * chainsMore);
            var damageRoll = (contact.Projectile.Use.RepeatsLeft == 0 ? vplan.PreRollFinal : vplan.PreRollNonFinal).Against(target, at);
            damageRoll = WithAilmentDoubleDamage(damageRoll, Player.Id, target, at, player);
            long criticalDoubleDamage = vplan.CriticalDoubleDamage;
            var rolled = GameEvents.WithOutgoingDamage(Player, player, target,
                damageRoll.RollBeforeCritical(packet, random, criticalDoubleDamage, out var lightningLuck));
            if (vplan.HasConditionalSupportDamage)
                rolled = WithConditionalSupportDamageLocked(Player, shot.SkillStats, !shot.Spell, target, rolled, at,
                    immolateResolved: immolateResolved, controlledBlaze: shotIgnite.ControlledBlaze);
            var hallowingFlame = ownHit && !shot.Spell && vplan.IsAttackEffect
                ? AddHallowingFlameDamageLocked(Player, target, ref rolled, at) : null;
            var bleed = shotBleed;
            if (!shot.Spell && (bleed.Max > 0 || bleed.CriticalMax > 0))
            {
                double bleedMore = ConditionalSupportMore(shot.SkillStats, attack: true,
                    chilled: target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at) > 0, lowLife: false,
                    fullLife: vplan.SupportFullLifeBleed && AttackSupportOnFullLife(Player), lifetap: false);
                if (bleedMore != 1) bleed = bleed.ScaleDamage(bleedMore);
            }
            if (exertedAttack)
                rolled = WithExertedAttackDamage(rolled, shot.SkillStats, shot.IntimidatingCryExerted, shot.OtherWarcryExertions,
                    shot.RallyingDamage, player, ambush: shot.CriticalRoll?.AmbushExerted == true);
            bool secondForm = contact.Projectile.Form > 0;
            var formCrit = secondForm ? shot.SecondFormOptions : null;
            int chance;
            if (secondForm && shot.SecondFormCriticalChance is int second)
                chance = CriticalChanceOn(Player, contact.Target.Id, second, formCrit?.VsBlinded, formCrit?.VsGround, applyTargetStateFactors: false);
            else if (shot.DistanceCritical is { } distanceCritical && contact.Projectile.Distance > 35
                && (!contact.IsArea || shot.ProjectileAttack == true))
                chance = distanceCritical.On(Player, contact.Target.Id, contact.Projectile.Distance);
            else
                chance = CriticalChanceOn(Player, contact.Target.Id, shot.CriticalChance, shot.VsBlindedCriticalChance,
                    shot.VsGroundCriticalChance, applyTargetStateFactors: false);
            chance = TargetStateCriticalChance(Player, target, chance, player, shot.SkillStats, shot.Spell, includeFullLifeIncrease: true,
                at: at, targetId: contact.Target.Id, melee: false);
            bool PiercesThisTarget() => !contact.IsArea && !contact.Projectile.Profile.CannotPierce
                && !contact.Projectile.Profile.StopOnEnemy
                && (contact.Projectile.PiercesRemaining != 0
                    || contact.Projectile.Phase > 0 && contact.Projectile.Profile.PierceAllOnReturn
                    || contact.Projectile.Use.TargetPierce?.Invoke(contact.Target) == true
                    || contact.Projectile.Profile.PierceAllNearbyDistance > 0
                        && contact.Projectile.Distance <= contact.Projectile.Profile.PierceAllNearbyDistance);
            if (vplan.PierceCritPct is int pierceCrit and not 0
                && PiercesThisTarget())
                chance = (int)Math.Clamp((long)Math.Round(chance * Math.Max(0, 1 + pierceCrit / 100.0)), 0, 10000);
            // Base chance/multiplier belong to release; conditional owner state is read at this contact.
            var weaponLocal = shot.WeaponAttack ? shot.WeaponLocal : null;
            bool twiceCritical = false;
            bool critical = CanCritTarget(target, player, at)
                && RollCriticalStrikeCore(Player, WeaponCriticalChanceOverride(chance, weaponLocal), out twiceCritical,
                    shot.SkillStats, attack: !shot.Spell, spell: shot.Spell, shot.CriticalRoll, player,
                    forced: false, random: null, shot.FinalSpellRepeat)
                && (shot.Spell || EvasionEntropy.ConfirmsCritical(hitChance, Player.AttackAccuracyRandom));
            rolled = damageRoll.CompleteCriticalMultiplier(rolled, random, critical, criticalDoubleDamage, lightningLuck);
            int criticalMultiplier = formCrit?.MultiplierPlus is int bonus and not 0
                ? ActorScale.Saturate((long)shot.CriticalMultiplier + bonus) : shot.CriticalMultiplier;
            int sourceMultiplier = StunnedTargetCriticalMultiplier(target,
                CriticalMultiplierWithWeapon(criticalMultiplier, target, weaponLocal), player, shot.SkillStats, at);
            int multiplier = CriticalMultiplierOn(target, sourceMultiplier, shot.TargetCritical, at, shot.NoExtraCriticalDamage);
            bool canBenefitResonance = !shot.FromTrapOrMine && (shot.ActualCaster is null || shot.Mirage);
            bool canGainResonance = canBenefitResonance && !shot.Mirage;
            double unholyMultiplier = 1;
            var resolvedPen = targetBlinded ? shot.Penetration.ResolveTarget(true) : vplan.UnblindedPenetration;
            var resonance = canBenefitResonance
                ? WithResonanceHitLocked(Player, shot.SkillStats, rolled, shot.ResistanceMods, resolvedPen, at, out unholyMultiplier)
                : (Packet: rolled, Mods: shot.ResistanceMods, Penetration: resolvedPen,
                    UnholyDamageMultiplier: 1d);
            if (unholyMultiplier != 1 && (bleed.Max > 0 || bleed.CriticalMax > 0))
                bleed = bleed.ScaleDamage(unholyMultiplier);
            rolled = HitRollModifiers.ApplyStrikeDamage(resonance.Packet, critical, player);
            bool projectileAttack = vplan.ProjectileAttack;
            bool kineticism = vplan.Kineticism;
            int additionalTaken = projectileAttack ? EnsnaredProjectileAttackTaken(target, at) : 0;
            if (shot.Spell || projectileAttack)
                additionalTaken = ActorScale.Saturate((long)additionalTaken
                    + ProjectileCurseStat(target, Stat.ProjectileDamageTakenPlusPct, at));
            bool playerAilmentOwned = ownHit || !shot.Mirage && (shot.FromTrapOrMine || shot.FromTotem);
            int witheredElemental = ownHit && vplan.WitherElementalPerStack != 0
                ? WitheredElementalHitTaken(target, Player.Id, at, vplan.WitherElementalPerStack) : 0;
            int overwhelmPhys = vplan.OverwhelmPhys;
            bool cannotSuppress = TargetStateModifiers.CannotBeBlockedOrSuppressed(target, at, Player.Id, player, shot.SkillStats);
            var (damage, _, mitigated, takenRules) = ResolveMonsterHit(out var projection, target, rolled, critical, !shot.Spell, at, resonance.Mods,
                PenetrationAgainst(Player, contact.Target.Id, at, resonance.Penetration),
                damageRoll.InvertsResistance(random, shot.SkillResistanceInversionChance),
                random, trapOrMine: shot.FromTrapOrMine,
                additionalTakenPct: additionalTaken, additionalElementalTakenPct: witheredElemental,
                overwhelmPhysicalReduction: overwhelmPhys, cannotSuppress: cannotSuppress, describe: false);
            if (critical) damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(multiplier, twiceCritical));
            if (monsterBlocked)
            {
                if (damage > 0)
                {
                    var blockedStun = OwnerStun(Player, shot.Effect, target, damage, mitigated, melee: false, shot.Spell, critical,
                        player, shot.SkillStats, lifeBefore: null, localStunReduction: shot.LocalStunThresholdReduction, weaponClass: shot.WeaponClass);
                    if (TryBlockedMonsterFlinchLocked(Player, contact.Target.Id, target, blockedStun, at, contact.Projectile.ReactionRandomSource))
                        Enqueue(() => PublishMinionOutcomes(Player));
                }
                if (MonsterBlockedDamagePct(target) is > 0 and var blockedPct)
                {
                    bool owned = shot.ActualCaster is not null || shot.FromTrapOrMine || shot.FromTotem || shot.Mirage;
                    ApplyMonsterBlockedDamageLocked(Player, target, blockedPct, damage,
                        projection.Bypass(damage), at,
                        allyAt: owned ? RoundCell(contact.Projectile.Use.Origin) : null, bypassesShell: shot.BypassesSomaticShell,
                        cannotKill: (critical ? vplan.CullCrit : vplan.CullNormal).CannotKill,
                        byMinion: owned, byTotem: shot.FromTotem, skillStats: shot.SkillStats);
                }
                return ProjectileHitResult.Blocked;
            }
            int directDamage = damage;
            int chaosDamage = projection.Bypass(damage);
            bool immune = target.Invulnerable;
            DamagePacket? taken = null;
            bool canTotemLeech = vplan.CanTotemLeechBase && !immune && directDamage > 0;
            double totemPhysicalLeech = canTotemLeech
                ? TotemPhysicalAttackLeechRate(target, mitigated, !shot.Spell, at, takenRules, player) : 0;
            if (shot.FromMine)
                LeechPlacedMineHitLocked(Player, target, mitigated, shot.Spell, damage, at, player, critical, contact.Target.Id, takenRules);
            else if (canTotemLeech)
                taken = MonsterTakenComponents(target, mitigated, shot.Spell, at, takenRules, projection);
            else if (!shot.FromTrapOrMine && !shot.FromTotem)
            {
                if (vplan.ClawLeech.HasAnyEffect || (vplan.ClawLeech.Attack && target.HasCurses))
                {
                    taken = MonsterTakenComponents(target, mitigated, shot.Spell, at, takenRules, projection);
                    LeechOnHitTargetLocked(Player, target, taken, damage, vplan.ClawLeech, contact.Target.Id, critical);
                }
            }
            ulong impaleToken = 0;
            bool impaledBeforeBowHit = shot.WeaponAttack && !shot.Spell && shot.WeaponClass == "Bow"
                && target.Impale.LiveStacks(at) > 0;
            if (!immune)
            {
                var rules = shot.ImpaleFor(critical);
                long impaleMultiplier = shot.NoExtraCriticalDamage ? sourceMultiplier
                    : sourceMultiplier + shot.TargetCritical.LifeBonus(target)
                        + (target.MaxLife > 0 && target.Life >= target.MaxLife ? shot.TargetCritical.FullLife : 0);
                if (twiceCritical && impaleMultiplier > 100) impaleMultiplier = 100 + 2 * (impaleMultiplier - 100);
                double physical = rolled[DamageType.Physical].Min * (critical ? Math.Max(0, impaleMultiplier) / 100d : 1);
                var impaleResult = ApplyPlayerImpaleContact(Player, target, damage, physical, at, at, rules, random);
                damage = impaleResult.Damage;
                if (impaleResult.Applied)
                {
                    impaleToken = target.Impale.LastStoredToken;
                    if (ownHit) Player.RecentEvents.Record("impaled", at);
                }
            }
            bool targetFrozen = target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, at) > 0;
            uint lifeBefore = target.Life;
            uint shieldBefore = canGainResonance && !immune ? MonsterEnergyShieldOf(target).Current : 0;
            var hit = ApplyMonsterHitCoreLocked(Player, target, damage, rampageSource: null, playerStats: player,
                allyAt: shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage ? null : ((int)contact.Projectile.Use.Origin.X, (int)contact.Projectile.Use.Origin.Y),
                cull: critical ? vplan.CullCrit : vplan.CullNormal,
                cullPlayer: null, chaosDamage: chaosDamage,
                bypassesShell: shot.BypassesSomaticShell, ownHit: ownHit && !immune, critical: critical,
                onAccepted: hallowingFlame is null ? null : () => ConsumeHallowingFlameLocked(Player, target, hallowingFlame, at),
                breakdown: taken ?? mitigated, impaleBonus: damage - directDamage);
            if (hit is null) return ProjectileHitResult.Miss;
            if (ownHit && !immune && target.Hostile && contact is { IsArea: true, Stage: "volcanic-fissure" })
                shot.CrystalfallContact?.Invoke(target, at);
            ApplyFlameWallBurn(contact, target, Player.Area);
            if (shot.FromTotem && !immune)
            {
                LeechFromTotemHitLocked(Player, target, directDamage, at, player, critical, totemPhysicalLeech,
                    SkillsFor(Player).EffectId(shot.Effect));
                if (!shot.Spell && target.Hostile && !target.EntranceGrace
                    && shot.SkillStats.GetValueOrDefault(Stat.BaseLifeGainPerTarget) is > 0 and var gain
                    && FindTotemById(Player, contact.Projectile.Use.Emitter.Id) is { } source && source.Alive(at))
                    source.Life = (uint)Math.Min(source.MaxLife, (long)source.Life + gain);
                if (canTotemLeech && taken is { } totemTaken)
                    GrantTotemSelfLeechLocked(Player, FindTotemById(Player, contact.Projectile.Use.Emitter.Id),
                        target, totemTaken, directDamage, lifeBefore, critical, shot.Leech, at);
            }
            if (!immune) steel?.Targets.Add(contact.Target);
            if (canGainResonance && !immune && (hit.Value.Life < lifeBefore || MonsterEnergyShieldOf(target).Current < shieldBefore))
                RecordResonanceHitLocked(Player, target, shot.SkillStats, rolled, at);
            if (!immune && hit.Value.Life > 0 && shot.SomaticApplications is not null)
                ApplySomaticShell(contact, target, shot, player);
            Player.RecentEvents.RecordCriticalOutcome(at, critical);
            if (ElementalOverloadCritLocked(Player, shot.SourceSkill, null, player, critical) is { } eoBuff)
                Packet(eoBuff, $"elemental overload on skill 0x{shot.SourceSkill:x4}");
            // Cruelty: a player projectile's hit grants its skill's buff (a totem's or a monster's never does).
            if (shot.ActualCaster is null && target.Hostile)
                CrueltyOnHitLocked(Player, shot.SourceSkill, damage, lifeBefore, target.MaxLife, shot.SkillStats, at);
            if (!shot.Spell) ReleaseCriticalTrigger(Player, this, shot.CriticalTrigger, critical, target.Hostile,
                target.Walk.Position(at), at);
            else if (!shot.FromTrapOrMine)
                ArcaneSurgeOnSpellHitLocked(Player, player, target);
            if (shot.KineticFluxDriver is { } driver && ownHit && !immune && target.Hostile
                && (critical || hit.Value.Life == 0))
                TriggerKineticFluxLocked(Player, this, shot.SourceSkill, driver, critical, hit.Value.Life == 0,
                    target.Walk.Position(at), at);
            vplan.KillLoot.Record(target);
            // Soul Ascension: this player hit on a rare or unique enemy eats a soul (its own cooldown).
            if (ownHit) SoulEaterHit(Player, target);
            if (ownHit && !immune && shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage && target.Hostile)
            {
                if (vplan.HasGloveEnchant)
                    TriggerGloveEnchantsOnHitLocked(Player, target, attack: !shot.Spell, critical, at);
                TriggerItemElementalOnHitLocked(Player, target, attack: !shot.Spell, critical, at, targetFrozen, melee: false, impaledBeforeBowHit);
            }
            if (shot.WeaponAttack && shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage && target.Hostile)
            {
                if (ownHit && !immune && vplan.IsClaw)
                    Player.RecentEvents.Record(ClawHitRecently, at);
                RecordWeaponContactLocked(Player, at, shot.SkeletonWeaponContactSource, ownHit && !immune && critical);
                if (ownHit && !immune && shot.WeaponAttack)
                    ClawStealChargeOnHitLocked(Player, shot.WeaponClass, shot.WeaponLocal, player, target, at);
                if (ownHit && !immune && shot.WeaponHitTriggers is { } weaponTriggers)
                    ReleaseWeaponHitTriggers(Player, weaponTriggers, target, at, critical);
                if (ownHit && !immune && !string.IsNullOrEmpty(shot.WeaponClass))
                    RecordWeaponHitEventsLocked(Player, at, shot.OffHandWeapon ? AttackHand.Off : AttackHand.Main,
                        shot.WeaponClass, shot.WeaponLocal, critical);
                if (critical) ItemMinionsOnWeaponCriticalLocked(Player, shot.SkeletonWeaponContactSource, target, at);
                if (hit.Value.Life == 0)
                {
                    if (ownHit && !immune && shot.BowKillTrigger is { } bow)
                        ReleaseBowKillTrigger(Player, this, bow, target, at);
                    RecordTinctureKill(target, shot.TinctureKill);
                    if (ownHit && !immune) SoulEaterWeaponKill(Player, target, shot.WeaponLocal, at);
                }
            }
            if (shot.ActualCaster is null && !shot.Spell && Player.TinctureEffects.AnyEffective)
                TinctureOnWeaponHitLocked(Player, player, target, lifeBefore, at, contact.Projectile.ReactionRandomSource,
                    meleeWeapon: shot.WeaponAttack && (WeaponIdentity.OneHandMelee(shot.WeaponClass) || IsTwoHandMeleeClass(shot.WeaponClass)));
            if (shot.ActualCaster is null && hit.Value.Life == 0) DevourOnKill(Player, target, shot.SkillStats);
            if (shot.MirageSource is not null && target.Hostile && contact.Projectile.Use.Emitter.Id == Player.Id)
                MirageOnArrowHit(shot);
            if (!immune && target.Hostile && contact.Projectile.Use.Emitter.Id == Player.Id && vplan.SummonSacredWisps)
                SacredWispsOnHit(shot);
            if (!immune && shot.SourceSkill == 0 && shot.WeaponAttack && shot.ActualCaster is null && !shot.FromTrapOrMine)
                CaptureEquippedHitExplosionLocked(target, player);
            if (!immune && hit.Value.Life == 0 && !shot.Spell && shot.ActualCaster is null
                && !shot.FromTrapOrMine && !shot.FromTotem && !shot.Mirage && vplan.IsAttackEffect)
                CaptureAttackKillExplosionLocked(target, player, wand: shot.WeaponClass == "Wand");
            if (ownHit && !immune && target.Hostile)
            {
                bool secondary = (contact.IsArea ? shot.SpiderArea?.Secondary : shot.Spider?.Secondary) ?? shot.Secondary;
                bool isProjectileHit = !contact.IsArea || shot.ProjectileAttack == true;
                ApplyMonsterReflectToPlayerLocked(Player, contact.Target.Id, target, taken ?? mitigated, directDamage, critical, at, player,
                    shot.SkillStats, takenRules: taken is null ? takenRules : null, spell: shot.Spell, secondary: secondary, projectile: isProjectileHit);
                if (!shot.Spell && vplan.IsAttackEffect)
                    ReflectAttackSelfHitLocked(Player, player, at, shot.SkillStats, critical, monster: target, projectile: isProjectileHit);
            }
            bool froze = false;
            int ignitedBleedChance = IgnitedBleedChance(target, at, shot.WeaponLocal);
            bool preCursed = target.HasCurses && target.Curses.HasActive(at);
            var attackAilmentGains = !immune ? vplan.AttackAilmentGains : default;
            string who = shot.FromTotem ? CombatActors.Totem
                : shot.FromMine ? CombatActors.Mine
                : shot.FromTrapOrMine ? CombatActors.Trap
                : CombatActors.Self;
            if (!immune)
            {
                var emitterTotem = shot.FromTotem
                    ? Player.Totems.All.FirstOrDefault(t => t.Id == contact.Projectile.Use.Emitter.Id)
                    : null;
                var poison = shot.FromTrapOrMine ? shotPoison with
                {
                    PlacedChance = ActorScale.Saturate((long)player.GetValueOrDefault(Stat.TrapsAndMinesPctChanceToPoison)
                        + (shot.SkillStats?.GetValueOrDefault(Stat.TrapsAndMinesPctChanceToPoison) ?? 0)),
                } : shotPoison;
                froze = AilmentsOnHitLocked(Player, contact.Target.Id, target, mitigated, shot.Spell, critical, multiplier, player,
                    vplan.DebuffSkillStats,
                    at, contact.Projectile.ReactionRandomSource, poison: poison,
                    sourceSkill: shot.SourceSkill, poisonSkill: shot.PoisonSkill,
                    blind: vplan.WeaponBlind,
                    playerHit: !shot.FromTotem,
                    attackGains: attackAilmentGains,
                    hitOrigin: emitterTotem?.At,
                    attackerSize: emitterTotem?.BodySize ?? LivingCollision.PlayerSize,
                    attackerHasReversedStat: emitterTotem is null, projectileDamage: true, projectileFreezeChance: projectileFreezeChance,
                    areaHit: contact.IsArea, sourceEffect: shot.Effect, ownHit: ownHit, playerAilmentOwned: playerAilmentOwned,
                    targetLowLifeBeforeHit: targetLowLife, kineticismKnockback: kineticism,
                    decay: shot.FromTotem ? new(DecayActor.Totem, contact.Projectile.Use.Emitter.Id)
                        : shot.FromTrapOrMine ? new(shot.FromMine ? DecayActor.Mine : DecayActor.Trap) : default,
                    weaponWitherChance: weaponLocal?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                    closeRangeBowKnockback: !shot.Spell && ownHit && shot.WeaponClass == "Bow"
                        && (player.GetValueOrDefault(Stat.UniqueChinSolCloseRangeKnockback) != 0
                            || weaponLocal?.GetValueOrDefault(Stat.UniqueChinSolCloseRangeKnockback) > 0)
                        && InCloseRange(Player, target, at),
                    weaponAllDamageChills: vplan.WeaponAllDamageChills,
                    who: who);
                if (!shot.FromTotem)
                    MasteryMechanics.OnHitChargeBuffsLocked(Player, player, shot.SkillStats, target, shot.Spell, !shot.Spell, at,
                        contact.Projectile.ReactionRandomSource, personalBuffs: ownHit);
                if (ownHit && !shot.Spell && shot.CriticalRoll?.CorruptingCryExerts is not null)
                    ApplyCorruptingCryExertionLocked(Player, shot.CriticalRoll, contact.Target.Id, target, at);
                if (critical && shot.DirectAttackContact && ownHit)
                    TryDeathmarkedLocked(Player, target, at, player);
            }
            else HitLandedLocked(Player, target, critical, shot.Spell, shot.SkillStats, who, shot.SourceSkill,
                at: at, damage: mitigated, playerStats: player, monsterId: contact.Target.Id,
                enemyWasFullLife: target.MaxLife > 0 && lifeBefore >= target.MaxLife);
            if (!immune && hit.Value.Life > 0 && shot.EssenceDrain is { } drain)
                EssenceDrainOnHitLocked(Player.Area, contact.Target.Id, target, ShotEssenceDrain(shot, drain), at);
            if (!immune && hit.Value.Life > 0)
            {
                if (shot.TrarthusBurn is { } burn)
                    ApplyTrarthusBurn(Player, contact.Target.Id, target, burn, at);
                if (shot.ConflagrationBurn is { } conflagration)
                    ApplyConflagrationBurn(Player, contact.Target.Id, target, conflagration, at);
            }
            bool strongMaim = !immune && hit.Value.Life > 0 && !shot.Spell && shot.MaimMovementSlowPct > 30;
            if (strongMaim && TryMaimOnHitLocked(target, kineticism ? 100 : shot.MaimChance, 0, at,
                contact.Projectile.ReactionRandomSource, player.GetValueOrDefault))
            {
                var maims = StrongMaims.GetOrCreateValue(target);
                maims.ForgetEnded(at);
                maims.Add(at, at + MaimSeconds, shot.MaimMovementSlowPct);
            }
            int maimChance = strongMaim ? 0 : kineticism ? 100 : shot.MaimChance;
            if (!immune && hit.Value.Life > 0 && !shot.Spell && maimChance > 0)
                TryMaimOnHitLocked(target, maimChance, 0, at, contact.Projectile.ReactionRandomSource,
                    player.GetValueOrDefault);
            if (!immune && hit.Value.Life > 0 && shotIgnite.CanIgnite(rolled))
                IgniteOnHitLocked(this, contact.Target.Id, target, shotIgnite, critical, at,
                    playerIgnite: shot.ActualCaster is null,
                    attackGains: attackAilmentGains,
                    ownIgnite: ownHit, playerStats: player, skillStats: shot.SkillStats, cursedBeforeHit: preCursed);
            bool physicalBleedHit = rolled[DamageType.Physical].Max > 0;
            if (!immune && hit.Value.Life > 0 && (physicalBleedHit
                    || !shot.Spell && CanAggravateBleed(bleed, target, at, attackHit: shot.DirectAttackContact)))
                BleedOnHitLocked(this, contact.Target.Id, target,
                    ApplyPiercingArrowBleedChance(bleed, player, shot.WeaponAttack && shot.WeaponClass == "Bow" && PiercesThisTarget()),
                    critical, at,
                    BleedReflected(shot.ActualCaster is null ? player : CharacterPlayerStats(Player)), playerAilmentOwned,
                    playerStats: player, skillStats: shot.SkillStats, cursedBeforeHit: preCursed, physicalHit: physicalBleedHit,
                    attackHit: shot.DirectAttackContact, ownHit: ownHit, impaleToken: impaleToken,
                    ignitedBleedChance: ignitedBleedChance);
            if (shot.ActualCaster is null && Player.Character.Name is not null && !Player.Closed && !Player.LeavingArea
                && !Player.RageRetired && !Player.Paused && Player.PlayerLife > 0)
            {
                int trarthusRage = !shot.Spell && !shot.FromTrapOrMine && !shot.FromTotem
                    ? TrarthusAttachmentRage(Player, target) : 0;
                if (vplan.HasRageOnHitBase || trarthusRage > 0)
                {
                    var rInputs = trarthusRage > 0
                        ? vplan.RageInputs with { GainOnAttackHit = ActorScale.Saturate((long)vplan.RageInputs.GainOnAttackHit + trarthusRage) }
                        : vplan.RageInputs;
                    Player.Rage.Hit(at, rInputs, attack: !shot.Spell, melee: false, critical,
                        contact.Projectile.ReactionRandomSource.Next(100), soulGainPrevention: vplan.HasSoulGainPrevention);
                }
            }
            if (ownHit)
                ChargesOnHit(Player, target, critical, shot.Spell, shot.Effect, shot.Level, shot.Quality, melee: false,
                    primary: shot.FirstHit?.Claim() ?? true, skillStats: shot.SkillStats);
            if (shot.ActualCaster is null && !shot.FromTotem && !shot.FromTrapOrMine
                && shot.Trauma is { Gained: false } trauma && shot.TraumaSource is { } traumaSource)
                TryGainTraumaLocked(Player, this, traumaSource, trauma, at, "Trauma");
            StunHit projStun = default;
            bool hasProjStun = damage > 0 && HitReaction.CanStun(target, at)
                && TryOwnerStun(Player, shot.Effect, target, damage, mitigated, melee: false, shot.Spell, critical, player, shot.SkillStats,
                    ref projStun, lifeBefore,
                    localStunReduction: shot.LocalStunThresholdReduction, weaponClass: shot.WeaponClass,
                    takenOverride: taken,
                    recordOwnStun: ownHit,
                    recordTwoHandedMeleeStun: ownHit && !immune && shot.WeaponAttack && target.Hostile && IsTwoHandMeleeClass(shot.WeaponClass),
                    stunAt: at);
            CommitProjectileHit(this, contact, target, hit.Value, damage, shot, critical, in projStun, hasStun: hasProjStun);
            if (froze && ownHit && target.Hostile && shot.FreezingBowTrigger is { } freezingBow)
                ReleaseFreezingBowTriggerLocked(Player, this, freezingBow, target.Walk.Position(at), at);
            if (ownHit && critical && vplan.ProfaneChance > 0)
                Enqueue(() => MaybeCreateProfaneGround(Player, target.Walk.Position(at)));
            return ProjectileHitResult.Hit;
        }

        int? TerrainHeightAt(ProjectileVector at) =>
            Height((int)Math.Round(at.X), (int)Math.Round(at.Y));

        ProjectileHeight FlightHeightAt(int? ground, ProjectilePresentation presentation) =>
            ProjectileHeight.Flight(ground, projectileHeightOverride, presentation.LaunchHeight);

        public void Publish(ProjectileEvent value)
        {
            var p = value.Projectile;
            bool valid = p.Use.Payload is not ProjectileOffense owned || owned.Valid?.Invoke() != false;
            if (!valid && value.Kind != ProjectileEventKind.End) return;
            if (value.Kind == ProjectileEventKind.End && !valid) breakSegmentOrigin.Remove(p.Id);
            if (p.Use.Payload is ProjectileOffense { CausticTrail: not null } trail)
                VaalCausticTrailEvent(value, trail, valid);
            if (value.Kind == ProjectileEventKind.Spawn && p.ParentId == 0
                && p.Use.Payload is ProjectileOffense { ScourgePods: > 0 } scourge)
                ScheduleScourgePods(p, scourge);
            int x = (int)Math.Round(value.Position.X), y = (int)Math.Round(value.Position.Y);
            if (valid && p.Use.Payload is ProjectileOffense && CampaignChests.HasBreakables(Player))
            {
                if (value.Kind == ProjectileEventKind.Spawn)
                    breakSegmentOrigin[p.Id] = (x, y);
                else if (value.Kind == ProjectileEventKind.Area)
                {
                    int areaRadius = Math.Max(3, (int)Math.Ceiling(value.Radius));
                    Enqueue(() => GameEvents.RunBreakablesHit(Player, (x, y), areaRadius));
                }
                else if (value.Kind == ProjectileEventKind.Redirect)
                {
                    var segFrom = breakSegmentOrigin.TryGetValue(p.Id, out var prev)
                        ? prev : ((int)Math.Round(p.Use.Origin.X), (int)Math.Round(p.Use.Origin.Y));
                    breakSegmentOrigin[p.Id] = (x, y);
                    Enqueue(() => CampaignChests.BreakablesAlongSegment(Player, segFrom, (x, y), 3));
                }
            }
            var presentation = PresentationFor(p);
            // A gem skill's server-drawn projectile plays its rig's impact clip where it stops (Projectiles.dat
            // ImpactAnimationIds: Fireball's fireball_explode), as a monster's does. Without one the object was only
            // removed, so a triggered, totem, trap or mine Fireball showed no explosion, while the client plays it for
            // its own cast (live 2026-11-17).
            if (value.Kind == ProjectileEventKind.End && presentation.ImpactClip is null && !presentation.StayOnImpact
                && p.Use.Payload is ProjectileOffense
                && SkillsFor(Player).Clips(p.Profile.Id)?.Impact is { } rigImpact)
                presentation = presentation with
                {
                    ImpactClip = rigImpact.Index,
                    ImpactLifetime = ProjectileRuntime.Time(Math.Max(0.1, rigImpact.Ms / 1000.0)),
                };
            if (valid) CausticGroundOnImpact(value);
            if (valid && value.Kind == ProjectileEventKind.End)
            {
                CreepingFrostAtEnd(value);
                LeaveKnifeBlade(value);
                ExplosiveArrowAtEnd(value);
                EnsnaringArrowAtEnd(value);
                ElectrocutionAtEnd(value);
                // A player projectile that flies and lands breaks breakables and smashables along its flight segment
                // and around its impact (stepping back from terrain wall stops so adjacent containers pass LOS).
                bool hadSegment = breakSegmentOrigin.Remove(p.Id, out var prevSegment);
                if (p.Use.Payload is ProjectileOffense && CampaignChests.HasBreakables(Player))
                {
                    var segFrom = hadSegment ? prevSegment : ((int)Math.Round(p.Use.Origin.X), (int)Math.Round(p.Use.Origin.Y));
                    int bx = x, by = y;
                    if (value.Reason == ProjectileEndReason.Terrain)
                    {
                        var dir = p.Direction.Unit;
                        int sx = (int)Math.Round(value.Position.X - dir.X * 1.5);
                        int sy = (int)Math.Round(value.Position.Y - dir.Y * 1.5);
                        if (Player.Layout.Sight is not { } sight
                            || (sx >= 0 && sy >= 0 && sx < Player.Layout.GridW && sy < Player.Layout.GridH && sight(sx, sy) >= 1))
                        {
                            bx = sx;
                            by = sy;
                        }
                        else
                        {
                            var near = Player.Layout.Near((sx, sy));
                            bx = near.X;
                            by = near.Y;
                        }
                    }
                    Enqueue(async () =>
                    {
                        await CampaignChests.BreakablesAlongSegment(Player, segFrom, (bx, by), 3);
                        await GameEvents.RunBreakablesHit(Player, (bx, by), 3);
                    });
                }
                if (value.Reason == ProjectileEndReason.Returned && p.Use.Payload is ProjectileOffense { VenomGyre: { } caught })
                    CatchVenomGyre(p.Use, caught);
                if (value.Reason == ProjectileEndReason.Landing && p.Use.Payload is ProjectileOffense { Unearth: { } corpse })
                    LandUnearth(corpse, (x, y));
                if (value.Reason == ProjectileEndReason.Landing && p.ParentId == 0
                    && p.Use.Payload is ProjectileOffense { VoidstormDriver: { } driver } shot)
                    TriggerVoidstorm(shot.SourceSkill, driver, value.Position);
            }
            if (value.Kind == ProjectileEventKind.End && p.ParentId == 0 && ServerTrace.Projectiles && !Quiet(p.Use.Payload))
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile end use={p.UseId} entity={p.Id}"
                    + $" reason={value.Reason} position={value.Position} metadata={p.Profile.Id}"
                    + $" grid={Player.Layout.Id}_seed{Player.Seed} blocked={ProjectileGrid.Blocks(Player.Layout.Id, Player.Seed, x, y)?.ToString() ?? "unknown"}");
            if (value.Kind == ProjectileEventKind.Area && p.Use.Payload is HostileProjectileOffense mortar
                && (p.Profile.Lobbed || mortar.Attack.Effect == ExpeditionOrbBurst)
                && StagedMortar(mortar.Monster, mortar.Attack))
                ShareStagedProjectile(this, p.Use, mortar, value);
            if (value.Kind == ProjectileEventKind.End && p.Use.Payload is HostileProjectileOffense { OnEnd: { } onEnd }
                && value.Reason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Distance
                    or ProjectileEndReason.Lifetime or ProjectileEndReason.Landing)
                Enqueue(() => onEnd((x, y)));
            if (value.Kind == ProjectileEventKind.End && p.Use.Payload is HostileProjectileOffense spine
                && UsesBreachBatSpines(spine.Monster.Variety, spine.Attack.Effect)
                && value.Reason is { } reason
                && reason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Landing)
            {
                var area = Player.Area;
                Enqueue(() => ImpactBreachBatSpine(Player, area, spine, (x, y), reason));
            }
            // Caustic Arrow's caustic ground is placed by CausticGroundOnImpact (GroundEffects.cs) using the
            // native GroundEffectObject; only non-CausticArrow callers use PlaceCausticCloud directly.
            if (valid && value.Kind == ProjectileEventKind.Area && p.Use.Payload is ProjectileOffense { CausticCloud: { } cloud } cloudShot
                && SkillsFor(Player).EffectId(p.Use.Payload is ProjectileOffense o ? o.Effect : -1)?.StartsWith("CausticArrow", StringComparison.Ordinal) != true)
                PlaceCausticCloud(value.Position, cloud, KillLootSupport.Read(cloudShot.SkillStats));
            if (valid && presentation.EventEffect?.Invoke(value) is { } eventEffect)
            {
                bool spawn = value.Kind == ProjectileEventKind.Spawn;
                // The official rain rig stands at the caster's cell; the payload arrow leaves from the bow, so spawning
                // the rig at the release point shifted the whole rig (and its attached arrow) ahead of the player.
                int ex = x, ey = y;
                if (spawn && presentation.SpawnAtCaster)
                {
                    var caster = p.Use.Emitter.Id == Player.Id
                        ? Vector(Player.Walk.Position(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond)) : p.Use.Origin;
                    ex = (int)Math.Round(caster.X);
                    ey = (int)Math.Round(caster.Y);
                }
                Effect(ex, ey, eventEffect, presentation.EffectLifetime,
                    value.Kind == ProjectileEventKind.Area ? value.Radius : null, presentation.AttachEffect,
                    presentation.AttachParent, presentation.EffectAnimatedFlags,
                    spawn ? presentation.SpawnFlags0 : (byte)0, spawn ? presentation.SpawnAnimationWord : 0,
                    spawn ? presentation.SpawnAnimationValue : 0, spawn ? presentation.SpawnAnimatedId : 0,
                    // A hit's art faces along the flight. Its .ao points the other way from an object's atan2(x, -y): Ice
                    // Shot's cone opened towards the archer (live 2026-12-08).
                    rotation: value.Kind == ProjectileEventKind.Hit ? (float)Math.Atan2(-p.Direction.X, p.Direction.Y) : 0);
            }
            // Maintain the 3.29.3c 3D flight height ray for both client-drawn and server-drawn projectiles before any
            // visual-hiding return so simulation terrain-height checks and return slopes match the client 1:1.
            ProjectileAimHeight.Ray? endRay = null;
            if (value.Kind == ProjectileEventKind.Spawn)
                _ = FlightRayFor(p);
            else if (value.Kind == ProjectileEventKind.Redirect && flightRays.TryGetValue(p.Id, out var prevRayNullable) && prevRayNullable is { } prevRay)
            {
                double currentSteps = prevRay.StepsAt(p.Position);
                if (p.Phase > 0 && p.Use.ReturnPosition(this, value.At) is { } destination)
                    flightRays[p.Id] = ProjectileAimHeight.Return(p.Position, destination, currentSteps, gridHeight)
                        ?? prevRay.WithLeg(p.Position, p.Direction);
                else
                    flightRays[p.Id] = new ProjectileAimHeight.Ray(p.Position, p.Direction.Unit, currentSteps, 0);
            }
            else if (value.Kind == ProjectileEventKind.End)
            {
                if (flightRays.Remove(p.Id, out var removedRay))
                    endRay = removedRay;
                OnRound4ProjectileEndLocked(Player, value);
            }
            // The client draws its own primary projectiles of a skill use; the server still simulates them (contacts,
            // areas and continuation children, which do get objects). Client-predicted zig-zag secondaries stay hidden too.
            if (value.Kind == ProjectileEventKind.Spawn && p.Profile.HideVisual) return;
            if (value.Kind == ProjectileEventKind.Spawn && p.Use.Payload is ProjectileOffense primary
                && ((p.ParentId == 0 && (primary.ClientPredicted
                        // A mirage's shot is not the player's own action: the client draws nothing for it (Caustic Arrow
                        // from a Mirage Archer flew invisible).
                        || !primary.FromTotem && !primary.FromTrapOrMine && !primary.Mirage
                            && ActionDrawsPrimaryProjectile(SkillsFor(Player).EffectId(primary.Effect), primary.PlayerAction)))
                    || (primary.ClientPredicted && p.Profile.HidePredictedVisual))) return;
            if (value.Kind == ProjectileEventKind.Spawn)
            {
                string? flightVisual = (p.Use.Payload as ProjectileOffense)?.FlightVisual ?? presentation.FlightVisual;
                uint id = Player.TakeObjectId();
                var height = flightRays.TryGetValue(p.Id, out var spawnRayNullable) && spawnRayNullable is { } spawnRay
                    ? spawnRay.MarkerAt(value.Position)
                    : IsTerrainFollowingProjectile(p)
                        ? ProjectileHeight.Terrain
                        : FlightHeightAt(Height(x, y), presentation);
                var visual = new Visual(id, height) { SpawnedAt = value.Position };
                visuals[p.Id] = visual; Player.TrackProjectileObject(id);
                if (p.Profile.Lobbed) BeginArc(p, visual);
                CreateFlight(id, () =>
                {
                    // A flight that ended before this snapshot is created only when its stop keeps the object (the impact
                    // clip or stuck arrow then shows where it hit); otherwise a create followed by its removal is a flash.
                    if (visual.Ended && !visual.StaysAfterEnd) return null;
                    // Created where it was released, not where the simulation has it when this snapshot is taken: an arrow
                    // covers a cell every 3 ms, so the late snapshot put it one to ten cells past the bow (live 2026-10-29).
                    // The first glide starts here too; the visual trails the simulation by the output delay and catches
                    // up at its stop.
                    var at = visual.SpawnedAt;
                    float angle = (float)Math.Atan2(p.Direction.X, -p.Direction.Y);
                    visual.Orientation = angle;
                    visual.PendingOrientation = angle;
                    var obj = new ProjectileObject(p.Profile.Id, (int)Math.Round(at.X), (int)Math.Round(at.Y),
                        angle,
                        Team: p.Use.Team == 1 ? (ushort)0 : (ushort)1,
                        Height: (visual.Arc is { } arc ? arc.Height(arc.Fraction(p.Distance)) : visual.Height).ObjectHeight)
                        { AnimatedObject = flightVisual };
                    visual.Created = true;
                    if (p.ParentId == 0 && ServerTrace.Projectiles && !Quiet(p.Use.Payload))
                        Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile visual use={p.UseId} entity={p.Id} object={id}"
                            + $" metadata={p.Profile.Id} created={at} simulated={p.Position} direction={p.Direction}"
                            + $" lagMs={(Runtime.Now - p.CreatedAt) / 120d:0.###} height={(obj.Height is int h ? h.ToString() : "terrain")}");
                    return CreateProjectileObject(id, obj);
                }, () =>
                {
                    var anim = presentation.FlightClip is { } clip
                        ? InstanceProtocol.AnimationUpdate(id, 0, clip, presentation.FlightClipSpeed)
                        : null;
                    var moves = Projected(visual);
                    if (anim is null) return moves;
                    return moves is { Length: > 0 } ? [anim, .. moves] : [anim];
                });
                // No 0x1a9: the projectile blob's first-byte flag 0x02 puts it in the client's wake zone already, and a
                // second entry ("ObjectInWakeZone ... already in the wake zone", every projectile since 2026-11-01, thousands of
                // Poison Arrow Trap bolts in The Upper Sceptre of God) broke its object list until it crashed at 0x1401297ca
                // on an object that was gone (live 2026-11-04 and 2026-11-05, with traps firing).
                UpdateForm(p, visual);
                Glide(p, visual);
            }
            else if (value.Kind == ProjectileEventKind.Redirect && visuals.TryGetValue(p.Id, out var redirect))
            {
                if (p.Profile.Lobbed) BeginArc(p, redirect);
                UpdateForm(p, redirect);
                Glide(p, redirect);
            }
            else if (value.Kind == ProjectileEventKind.End && visuals.TryGetValue(p.Id, out var end) && !end.Ended)
            {
                end.Ended = true;
                // A lobbed shot's landing is its impact too (the mortar's "end" clip plays where it comes down).
                end.StaysAfterEnd = (presentation.ImpactClip is not null || presentation.StayOnImpact)
                    && (value.Reason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Landing
                        || value.Reason == ProjectileEndReason.Lifetime && p.Profile.EndArea is not null
                            && p.Profile.EndAreaReasons?.Contains(ProjectileEndReason.Lifetime) == true)
                    || presentation.StayAtEndOfRange && value.Reason is ProjectileEndReason.Distance or ProjectileEndReason.Terrain;
                var height = end.Arc is { } arc ? arc.Height(arc.Fraction(p.Distance))
                    : endRay is { } ray ? ray.MarkerAt(value.Position)
                    : end.Height != ProjectileHeight.Terrain && TerrainHeightAt(value.Position) is int stopGround
                        ? FlightHeightAt(stopGround, presentation)
                        : end.Height;
                if (end.StaysAfterEnd)
                {
                    // The stop ends the glide and the object stays for ImpactLifetime of game time: for the rig's own impact
                    // clip (an ordinary wand bolt, with its particles and sound), or as the arrow left in its target or a
                    // wall. Its removal follows on the same pause- and transfer-aware game clock as an effect's lifetime.
                    WorldRecords(end.Id, () => !end.Created ? null
                        : presentation.ImpactClip is { } impactClip
                            ? [height.StopAt(end.Id, x, y), InstanceProtocol.AnimationUpdate(end.Id, 0, impactClip, 1)]
                            : [height.StopAt(end.Id, x, y)]);
                    Runtime.Schedule(Runtime.Now + presentation.ImpactLifetime, () =>
                    {
                        visuals.Remove(p.Id);
                        WorldRecords(end.Id, () =>
                        {
                            Player.UntrackProjectileObject(end.Id);
                            return end.Created ? [InstanceProtocol.RemoveObject(end.Id)] : null;
                        }, remove: true);
                    });
                }
                else
                {
                    visuals.Remove(p.Id);
                    WorldRecords(end.Id, () =>
                    {
                        Player.UntrackProjectileObject(end.Id);
                        return end.Created ? [height.StopAt(end.Id, x, y), InstanceProtocol.RemoveObject(end.Id)] : null;
                    }, remove: true);
                }
            }
            else if (value.Kind == ProjectileEventKind.Area)
            {
                // Every area event of every projectile skill comes here, under the instance's lock: trace only.
                if (ServerTrace.Projectiles && !Quiet(p.Use.Payload))
                    Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile area {value.Stage} t={value.At / (double)ProjectileRuntime.QuantaPerSecond:0.000}"
                        + $" offset={(value.Position - p.Position).Length:0.0} radius={value.Radius:0.#} use={p.UseId}");
                if (p.Use.Payload is ProjectileOffense { AreaVisual: { } ao })
                    Effect(x, y, ao, presentation.EffectLifetime, value.Radius);
            }
        }

        void Effect(int x, int y, string ao, long? lifetime, double? radius = null, (string Ao, string Bone)? attach = null,
            uint attachParent = 0, byte animatedFlags = 0, byte positionedFlags0 = 0, uint animationWord = 0,
            float animationValue = 0, uint animatedId = 0, int? artRadius = null, (uint Clip, long Length)? endClip = null,
            float rotation = 0, uint? startClip = null, (uint Clip, long After)? thenClip = null, Action<Action>? captureRemoval = null,
            Action<Action<int, int, float>>? captureMovement = null, Action<Action<uint>>? captureAnimation = null, uint parent = 0)
        {
            // startClip: the clip the art is created playing (Animated bit 3), for art without a default animation or
            // with several; thenClip: the clip that follows it (a ground's loop after its fade-in).
            if (startClip is uint first) (animatedFlags, animatedId) = ((byte)(animatedFlags | 9), first);
            uint id = Player.TakeObjectId();
            // Native area art radii are world units; simulation radii are grid cells. artRadius: the art's radius when
            // MiscAnimated has no row for it (a GroundEffects piece).
            float scale = radius is double r && (Art.ArtRadius(ao) ?? artRadius) is int nativeRadius
                ? (float)(r * (250d / 23) / nativeRadius) : 1;
            var effect = new EffectObject(x, y, ao)
            {
                Scale = scale, AnimatedFlags = animatedFlags, Flags0 = positionedFlags0, Rotation = rotation,
                AnimationWord = animationWord, AnimationValue = animationValue, AnimationId = animatedId, Parent = parent
            };
            if (radius is not null && ServerTrace.Projectiles)
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile area object={id} position=({x}, {y})"
                    + $" radius={radius:0.###} art={ao} scale={scale:0.###}");
            var effectArea = Player.Area;
            var visual = new Visual(id, default);
            Player.TrackProjectileObject(id);
            Create(id, () =>
            {
                if (visual.Ended) return null;
                visual.Created = true;
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true);
            if (thenClip is { } next && (lifetime is null || next.After < lifetime))
                Runtime.Schedule(Runtime.Now + next.After, () => WorldRecords(id, () => visual.Created && !visual.Ended
                    ? [InstanceProtocol.AnimationUpdate(id, 0, next.Clip, 1)] : null));
            // endClip: a clip the art plays when its time is up (a ground's fade-out); the object goes after it.
            if (lifetime is { } duration)
            {
                if (endClip is { } ending)
                    Runtime.Schedule(Runtime.Now + duration, () => WorldRecords(id, () => visual.Created && !visual.Ended
                        ? [InstanceProtocol.AnimationUpdate(id, 0, ending.Clip, 1)] : null));
                Runtime.Schedule(Runtime.Now + duration + (endClip?.Length ?? 0), Remove);
            }
            captureRemoval?.Invoke(Remove);
            captureAnimation?.Invoke(clip => World(id, () => visual.Created && !visual.Ended
                ? InstanceProtocol.AnimationUpdate(id, 0, clip, 1) : null));
            captureMovement?.Invoke((toX, toY, seconds) => World(id, () => visual.Created && !visual.Ended
                ? InstanceProtocol.MoveTo(id, toX, toY, seconds, InstanceProtocol.FollowTerrain) : null));
            void Remove()
            {
                if (visual.Ended) return;
                visual.Ended = true;
                if (!Active)
                {
                    RetireSkillEffectObject(id);
                    if ((Player.Closed || Player.LeavingArea) && visual.Created)
                    {
                        var remove = InstanceProtocol.RemoveObject(id);
                        effectArea.Objects.RecordDirect(id, remove, AreaDelta.Kind.Remove, Player);
                        if (effectArea.Driven)
                        {
                            if (effectArea.Owned) effectArea.Delta.RemoveSharedObject(id, remove);
                            else effectArea.Defer(a => a.Delta.RemoveSharedObject(id, remove));
                        }
                    }
                    return;
                }
                WorldRecords(id, () =>
                {
                    Player.UntrackProjectileObject(id);
                    return visual.Created ? [InstanceProtocol.RemoveObject(id)] : null;
                }, remove: true);
            }
            if (attach is not { } child || lifetime is not { } childLifetime) return;
            // The art attached to the effect's bone: the client carries it along with the parent's animation.
            uint childId = Player.TakeObjectId();
            // The official split-arrow art sends kind 0 and mask 3 (the base record of the Animated component), which
            // keeps the parent bone's rotation: the arrow then follows aux_projectile_attach instead of lying flat.
            var childEffect = new EffectObject(x, y, child.Ao)
                { Parent = attachParent != 0 ? attachParent : id, Bone = child.Bone, AttachKind = 0, AttachFlags = 3 };
            var childVisual = new Visual(childId, default);
            Player.TrackProjectileObject(childId);
            Create(childId, () =>
            {
                if (childVisual.Ended) return null;
                childVisual.Created = true;
                return InstanceEntities.CreateObject(childId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), childEffect.Blob());
            });
            World(childId, () => childVisual.Created ? InstanceProtocol.EnterWakeZone(childId) : null);
            Runtime.Schedule(Runtime.Now + childLifetime, () =>
            {
                childVisual.Ended = true;
                WorldRecords(childId, () =>
                {
                    Player.UntrackProjectileObject(childId);
                    return childVisual.Created ? [InstanceProtocol.RemoveObject(childId)] : null;
                }, remove: true);
            });
        }

        void UpdateForm(ProjectileEntity p, Visual visual)
        {
            if (PresentationFor(p).SecondFormClip is not { } clip) return;
            World(visual.Id, () =>
            {
                if (visual.Ended || !visual.Created || p.Form == 0 || visual.SecondFormStarted) return null;
                // Continuation children may already be in their second form at birth.
                visual.SecondFormStarted = true;
                return InstanceProtocol.AnimationUpdate(visual.Id, 0, clip, 1);
            });
        }

        void BeginArc(ProjectileEntity p, Visual visual)
        {
            var end = p.Position + p.Direction * p.Remaining;
            if (TerrainHeightAt(p.Position) is not int startGround || TerrainHeightAt(end) is not int endGround)
            {
                // A guessed absolute parabola can run entirely underground. Let the client sample the ground
                // until both endpoints are known; XY landing/damage and bounce chronology remain authoritative.
                visual.Arc = null;
                visual.Height = ProjectileHeight.Terrain;
                return;
            }
            int start = p.GroundBounces == 0
                ? FlightHeightAt(startGround, PresentationFor(p)).Marker
                : startGround;
            var arc = new ProjectileArc(p.Distance, p.Remaining, start, endGround, p.Profile.ArcHeight);
            visual.Arc = arc;
            for (int segment = 1; segment < ProjectileArc.Segments; segment++)
            {
                double at = Runtime.Now + Math.Ceiling(arc.Distance * segment / ProjectileArc.Segments / p.Speed * ProjectileRuntime.QuantaPerSecond);
                if (at <= Runtime.Now || at >= p.ExpiresAt) continue;
                Runtime.Schedule((long)at, () =>
                {
                    if (!visual.Ended && visual.Arc == arc) Glide(p, visual);
                });
            }
        }

        void Glide(ProjectileEntity p, Visual visual)
        {
            // The move is built now, from the state the event describes, and replaces any move still queued: an
            // ordinary shot is redirected and ends within a couple of the 33 ms steps the output writes at, so a
            // record built when the queue reached it described a flight that was already over, and a record dropped
            // for being superseded was never replaced (live 2026-11-17: every Kinetic Blast projectile stood at its
            // release point until its removal, and a fast one was never created at all).
            visual.PendingGlide = GlideRecords(p, visual);
            // Before the create is projected the create carries this move (CreateFlight); after it, one intent at a
            // time carries the latest move.
            if (!visual.Created || visual.GlideQueued) return;
            visual.GlideQueued = true;
            WorldRecords(visual.Id, () =>
            {
                visual.GlideQueued = false;
                if (visual.Ended || !visual.Created || visual.PendingGlide is not { } glide)
                {
                    Player.Connection.Performance.Count("projectile move dropped");
                    if (ServerTrace.Projectiles && !Quiet(p.Use.Payload))
                        Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile glide dropped object={visual.Id} entity={p.Id}"
                            + $" ended={visual.Ended} created={visual.Created} position={p.Position} remaining={p.Remaining}");
                    return null;
                }
                return Projected(visual);
            });
        }

        // The pending move as it is projected: the next one built stops at the simulated position first.
        static byte[][]? Projected(Visual visual)
        {
            if (visual.PendingGlide is not null)
            {
                visual.Glided = true;
                visual.Orientation = visual.PendingOrientation;
            }
            return visual.PendingGlide;
        }

        byte[][]? GlideRecords(ProjectileEntity p, Visual visual)
        {
            var end = p.Position + p.Direction * p.Remaining;
            var startHeight = visual.Height;
            var endHeight = visual.Height;
            if (visual.Arc is { } arc)
            {
                double fraction = arc.Fraction(p.Distance);
                double next = Math.Min(1, (Math.Floor(fraction * ProjectileArc.Segments + .000001) + 1) / ProjectileArc.Segments);
                end = p.Position + p.Direction * Math.Min(p.Remaining, (next - fraction) * arc.Distance);
                startHeight = arc.Height(fraction);
            }
            if (!(p.Phase > 0 && p.Profile.IgnoreTerrainOnReturn) && TraceFlight(p, p.Position, end) is { } wall)
                end = wall.StopPosition ?? p.Position + (end - p.Position) * wall.Fraction;
            if (visual.Arc is { } path) endHeight = path.Height(path.Fraction(p.Distance + (end - p.Position).Length));
            // The first move starts where the object was created (the release point), without a stop there and with
            // the whole way's duration, so it flies at the projectile's speed. Later moves (arc segments, redirects)
            // first stop at the simulated position. A move replaced before it was projected was never the first.
            bool first = !visual.Glided;
            var start = first ? visual.SpawnedAt : p.Position;
            if (visual.Arc is null)
            {
                if (flightRays.TryGetValue(p.Id, out var glideRayNullable) && glideRayNullable is { } glideRay)
                {
                    startHeight = glideRay.MarkerAt(start);
                    endHeight = glideRay.MarkerAt(end);
                }
                else if (visual.Height != ProjectileHeight.Terrain)
                {
                    var presentation = PresentationFor(p);
                    if (!first && TerrainHeightAt(start) is int startGround)
                    {
                        startHeight = FlightHeightAt(startGround, presentation);
                        endHeight = startHeight;
                    }
                    if (TerrainHeightAt(end) is int endGround)
                        endHeight = FlightHeightAt(endGround, presentation);
                }
            }
            float duration = (float)Math.Max(.001, (end - start).Length / p.Speed);
            byte[] move = endHeight.MoveTo(visual.Id, (int)Math.Round(end.X), (int)Math.Round(end.Y), duration);
            if (ServerTrace.Projectiles && !Quiet(p.Use.Payload))
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile glide object={visual.Id} entity={p.Id}"
                    + $" from={start} to={end} duration={duration:0.###}"
                    + $" speed={p.Speed:0.##} first={first}");
            if (first)
            {
                if (p.Direction.Length > 0) visual.PendingOrientation = (float)Math.Atan2(p.Direction.X, -p.Direction.Y);
                return [move];
            }
            var stop = startHeight.StopAt(visual.Id, (int)Math.Round(p.Position.X), (int)Math.Round(p.Position.Y));
            if (p.Direction.Length <= 0) return [stop, move];
            float angle = (float)Math.Atan2(p.Direction.X, -p.Direction.Y);
            visual.PendingOrientation = angle;
            float delta = MathF.Abs(angle - visual.Orientation);
            if (delta > MathF.PI) delta = MathF.Tau - delta;
            if (delta <= 1e-4f) return [stop, move];
            var orient = InstanceProtocol.Orientation(visual.Id, angle);
            return [stop, orient, move];
        }
        public static ProjectileVector Vector((int X, int Y) p) => new(p.X, p.Y);
        static (int X, int Y) RoundCell(ProjectileVector p) => ((int)Math.Round(p.X), (int)Math.Round(p.Y));
        static string? PayloadLabel(object? payload) => payload switch
        {
            ProjectileOffense offense => offense.Label,
            HostileProjectileOffense hostile => hostile.Label,
            MinionProjectileOffense minion => minion.Label,
            ObjectProjectileOffense thrown => thrown.Label,
            _ => null,
        };
        // A shot that logs itself (a trial's dart traps: 56 every 1.5 s).
        static bool Quiet(object? payload) => payload is ObjectProjectileOffense { Quiet: true };
    }

    public static ProjectileSession ProjectilesFor(Player player)
    {
        if (!CurrentGameWork) throw new OperationCanceledException("The Game generation retired");
        if (player.ProjectileRuntime is { Active: true } current) return current;
        var session = new ProjectileSession(player);
        if (!CurrentGameWork || !session.Active) { session.Invalidate(); throw new OperationCanceledException("The Game generation retired"); }
        player.ProjectileRuntime = session; session.Start();
        // ProjectileWorldTime now reads the runtime's clock, not the connection's: the steps timed on it read again.
        foreach (var step in ProjectileClockSteps) MarkPlayerStats(player, step);
        return session;
    }

    static readonly PlayerStatStep[] ProjectileClockSteps = [PlayerStatStep.PanelDefaults, PlayerStatStep.VaalPrevention, PlayerStatStep.Rage, PlayerStatStep.Rampage, PlayerStatStep.Resonance];

    public static void AdvanceProjectiles(Player player) => player.ProjectileRuntime?.Advance();

    // Advance and replace actor motion/life in one step of the area's frame: the runtime is advanced to now before the
    // change, so the pump cannot read the replacement as past movement. Struct scope avoids 7-10 heap allocations/frame.
    public static ProjectileMutationScope ProjectileMutation(Player player, bool advance = true, string? phase = null) => new(player, advance, phase);
    public static double ProjectileWorldTime(Player player) => player.ProjectileRuntime is { Active: true } session
        ? session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond : AreaTime(player);

    public readonly struct ProjectileMutationScope : IDisposable
    {
        readonly System.Threading.Lock experience;
        public ProjectileMutationScope(Player player, bool advance, string? phase)
        {
            experience = LevelUpdatesFor(player).Gate;
            experience.Enter();
            try
            {
                player.Area.AssertOwner();
                if (advance && !player.Paused && player.ProjectileRuntime is { Active: true } session)
                    session.AdvanceTo(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player))));
                if (ChargeSessions.TryGetValue(player, out var charges)) charges.SettleDegeneration(ResourceEffectsTime(player));
            }
            catch { experience.Exit(); throw; }
        }
        public void Dispose() => experience.Exit();
    }
}
