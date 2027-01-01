using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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

    static DamagePacket ProjectileChainChaos(DamagePacket hit, IReadOnlyDictionary<uint, int> stats, int chains)
    {
        if (chains <= 0) return hit;
        long share = stats.GetValueOrDefault(Stat.ProjectileNonChaosDamageToAddAsChaosDamagePctIfChained)
            + (long)chains * stats.GetValueOrDefault(Stat.ProjectileNonChaosDamageToAddAsChaosDamagePctPerChain);
        return hit.WithPendingChaosShare(ActorScale.Saturate(share));
    }

    static int ArrowContactCriticalMultiplier(ProjectileDamage contact, bool arrow,
        IReadOnlyDictionary<uint, int> stats, int multiplier) =>
        arrow && !contact.IsArea && contact.PiercesTarget
            ? ActorScale.Saturate((long)multiplier + stats.GetValueOrDefault(Stat.CriticalStrikeMultiplierForArrowsThatPiercePlus))
            : multiplier;

    /// <summary>One gameplay pump and one presentation consumer per connection, regardless of projectile count.</summary>
    public sealed partial class ProjectileSession : IProjectileSweepWorld, IProjectileRuntime
    {
        public readonly Player Player;
        readonly int epoch;
        readonly Channel<Func<Task>> output = Channel.CreateBounded<Func<Task>>(
            new BoundedChannelOptions(8192) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        // One step's hit burst goes out as one ordered output item, so a dense frame cannot fill the channel with thousands
        // of per-hit entries; the total pending intents stay bounded instead (the real memory guard).
        const int MaxQueuedOutputIntents = 65536;
        readonly Lock stepOutputGate = new();
        List<Func<Task>>? stepOutput;
        int stepOutputDepth;
        long queuedOutputIntents;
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
        sealed class Visual(uint id, ProjectileHeight height, GameArea? area = null)
        {
            public readonly uint Id = id;
            // The area can outlive its original driver and replay this create to new viewers.
            public readonly GameArea Area = area!;
            /// <summary>When non-null, this projectile visual belongs to one private viewer (e.g. a private dart trap)
            /// and stays scoped under <see cref="Program.ViewOf"/> instead of broadcasting.</summary>
            public Player? Viewer;
            public bool GroundEffect;
            public Player.ProjectileRegistration? Registration;
            // Either the output queue or teardown owns the removal. The registration
            // coordinates that owner with a create still being written.
            public bool RemovalClaimed;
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
            // The latest move's duration, whether it is still to be written, and the game time it ends at once written.
            public float GlideSeconds;
            public bool GlideUnsent;
            public long GlideEnds;
            // A flight that has ended but whose object flies on: its pending move is still written.
            public bool FliesOn;
            // The simulation builds a flight's moves while the output task writes them: the two meet under this for a move's
            // creation, sending and removal. Some reads, on the simulation side and in the output side's record
            // snapshots, are unlocked. Never held across an await.
            public readonly Lock MoveGate = new();
            // An ended flight whose stop keeps the object (an impact clip, a stuck arrow) is still created when its
            // creation snapshot runs late: the shot then appears at its impact rather than not at all.
            public bool StaysAfterEnd;
            // A create on the output side and a teardown that asks whether there is an object to remove meet under
            // MoveGate: the create sees the teardown and builds nothing, or the teardown sees the create and removes it.
            // A flight commits with CreateCommitted, because its Created waits for the move its create carries.
            public bool CreateCommitted;
            public bool TryCreate()
            {
                lock (MoveGate)
                {
                    if (Ended) return false;
                    return Created = true;
                }
            }
            public bool ClaimRemoval()
            {
                lock (MoveGate)
                {
                    if (RemovalClaimed) return false;
                    return RemovalClaimed = true;
                }
            }
            public bool End()
            {
                lock (MoveGate)
                {
                    Ended = true;
                    return Created || CreateCommitted;
                }
            }
        }
        readonly Dictionary<long, Visual> visuals = [];
        // Objects whose removal has not gone out, by object id: flights, effects and their children, Bladestorms, Rage
        // Vortex storms, Brine Torrent and Judgement visuals. Invalidate retires them from here, whatever list of their
        // own they have left.
        readonly System.Collections.Concurrent.ConcurrentDictionary<uint, Visual> unremoved = new();
        readonly Dictionary<long, ProjectileAimHeight.Ray> flightRays = [];
        readonly Dictionary<long, (int X, int Y)> breakSegmentOrigin = [];
        // Sleeping bodies can return with the same key. Detached bodies with no other owner can be collected.
        sealed record ActorGeneration(int Value);
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, ActorGeneration> generations = new();
        Func<ProjectileActorKey, long, int>? curseTargetSplit;
        int generation, seed;
        volatile bool invalid;
        readonly Lock yieldCtsGate = new();
        CancellationTokenSource? outputYieldCts = new();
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

        public void Start() => _ = Pump();
        async Task Pump()
        {
            try
            {
                // The area's frame steps the flights (AreaFrames, after the other loops), not a timer of their own.
                while (Active)
                {
                    await Player.Frames.Wait(Player, PlayerUpdateRole.Projectiles, 1000 / 30, CancellationToken.None);
                    if (Active) Advance();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile pump failed: {ex}");
                Player.Closed = true;
            }
            finally { Invalidate(); }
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

        // Coalesce multi-kill charge presentations & stat rebuilds across one projectile step while keeping
        // ChargeSession.Step synchronous on every hit so chronological charge counts remain exact.
        bool chargePresentationPending;
        string? chargeStatsPendingWhy;
        public void QueueChargePresentation()
        {
            if (stepping) { chargePresentationPending = true; return; }
            PresentCharges();
        }
        public void QueueChargeStats(string why)
        {
            if (stepping) { chargeStatsPendingWhy ??= why; return; }
            Enqueue(() => SendChargeStats(Player, why));
        }
        void FlushPendingCharges()
        {
            if (chargePresentationPending)
            {
                chargePresentationPending = false;
                PresentCharges();
            }
            if (chargeStatsPendingWhy is { } why)
            {
                chargeStatsPendingWhy = null;
                Enqueue(() => SendChargeStats(Player, why));
            }
        }

        bool IsAdvanceIdle() =>
            pendingDeathDetonations.IsEmpty
            && earthshatterDetonations.IsEmpty
            && (!InfernalBlowDeaths.TryGetValue(this, out var ib) || ib.IsEmpty)
            && (!InfernalCryDeaths.TryGetValue(this, out var ic) || ic.IsEmpty)
            && !ChannelTriggers.TryGetValue(Player, out _)
            && vaalEarthquake is null
            && bladestorms is null
            && trarthusLinks is not { Count: > 0 }
            && !chargePresentationPending
            && chargeStatsPendingWhy is null
            && pendingGemXp == 0
            && Volatile.Read(ref flasksPending) is null;

        public void Advance()
        {
            // Match the existing XP -> connection lock order. Kill reactions may gain XP synchronously.
            lock (LevelUpdatesFor(Player).Gate)
            {
                if (!Active) { Invalidate(); return; }
                if (!Player.Paused)
                {
                    long at = Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player)));
                    if (IsAdvanceIdle() && Runtime.TryAdvanceIdleTo(at)) return;
                    using var statScope = new PlayerStatScope(Player);
                    BeginOutputBatch();
                    stepping = true;
                    try
                    {
                        DrainPendingExplosiveDetonations();
                        DrainEarthshatterDetonations();
                        DrainInfernalBlowDeaths();
                        DrainInfernalCryDeaths();
                        TickChannelTriggers(Player, this, AreaTime(Player));
                        AdvanceFlights(at);
                        TickVaalEarthquake(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                        ReconcileBladestorms();
                        ReconcileTrarthus();
                    }
                    finally
                    {
                        stepping = false;
                        FlushPendingCharges();
                        FlushPendingGemExperience();
                        FlushPendingFlaskBar();
                        EndOutputBatch();
                    }
                }
            }
        }

        void AdvanceFlights(long at)
        {
            // Even an empty flight list can have a scheduled impact. Keep drains, ground effects and
            // publication in the enclosing step regardless of whether the runtime can just move its clock.
            if (!Runtime.TryAdvanceIdleTo(at)) Runtime.AdvanceTo(at);
        }

        public void AdvanceTo(long at)
        {
            lock (LevelUpdatesFor(Player).Gate)
            {
                if (!Active) { Invalidate(); return; }
                using var statScope = new PlayerStatScope(Player);
                BeginOutputBatch();
                stepping = true;
                try
                {
                    DrainPendingExplosiveDetonations();
                    DrainEarthshatterDetonations();
                    DrainInfernalBlowDeaths();
                    DrainInfernalCryDeaths();
                    AdvanceFlights(at);
                    TickVaalEarthquake(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                    ReconcileBladestorms();
                    ReconcileTrarthus();
                }
                finally
                {
                    stepping = false;
                    FlushPendingCharges();
                    FlushPendingGemExperience();
                    FlushPendingFlaskBar();
                    EndOutputBatch();
                }
            }
        }

        public void Schedule(long at, Func<bool> valid, Func<ProjectileUse?> release) => Schedule(at, valid, release, null);

        internal void Schedule(long at, Func<bool> valid, Func<ProjectileUse?> release, Action? released)
        {
            if (Active)
                Runtime.Schedule(Math.Max(Runtime.Now, at), () =>
                {
                    if (!Active || !valid()) return;
                    try
                    {
                        if (release() is not { } use) return;
                        ReleaseNow(use);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile path unavailable: {ex.Message}");
                        return;
                    }
                    released?.Invoke();
                });
        }

        public void ScheduleContact(long at, Func<bool> valid, Action contact)
        {
            if (!Active) return;
            Runtime.Schedule(Math.Max(Runtime.Now, at), () =>
            {
                if (!Active || !valid()) return;
                try { contact(); }
                catch (InvalidOperationException ex)
                {
                    Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile path unavailable: {ex.Message}");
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
            lock (unremoved) invalid = true;
            lock (yieldCtsGate) outputYieldCts?.Cancel();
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
            CancelLandings();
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
            // Once invalid, queued removals cannot run. Retire their registrations here,
            // including any create still waiting for its write to complete.
            lock (pendingEffects)
            {
                foreach (var registration in pendingEffects) RetireSkillEffectObject(registration.Id, registration);
                pendingEffects.Clear();
            }
            foreach (var visual in unremoved.Values) RemoveInactive(visual, visual.End());
            unremoved.Clear();
            Runtime.Clear();
            foreach (var cached in actorOf.Values) cached.Motion.Detach();
            actorOf.Clear();
            sweepMonsters.Clear();
            allMonsters.Clear();
            Array.Clear(actorSlots);
            vaalCausticTrailStarts?.Clear();
            visuals.Clear(); flightRays.Clear(); breakSegmentOrigin.Clear();
            lock (later)
            {
                later.Clear();
                laterScheduled = false;
            }
            output.Writer.TryComplete();
        }

        void RetireSkillEffectObject(uint id, Player.ProjectileRegistration? expected = null)
        {
            var registration = expected ?? Player.ProjectileRegistrationFor(id);
            if (registration is null || !Player.UntrackProjectileObject(id, registration)) return;
            var area = Player.Area;
            if (registration.TryRetire(area, area.DriverGeneration) && !area.Driven && !Player.LeavingArea && !Player.Closed)
                Player.RetiredCombatObjects.Add(id);
        }

        // The skill can discard its own node at expiry, but keep the registration until output
        // projects the removal. Travel or rules retirement may take it before that happens.
        readonly HashSet<Player.ProjectileRegistration> pendingEffects = [];

        internal void RemoveTrackedObject(uint id, Player.ProjectileRegistration? expected = null, string? log = null,
            long delay = 0)
        {
            var registration = expected ?? Player.ProjectileRegistrationFor(id);
            if (registration is null) return;
            lock (pendingEffects)
            {
                if (!Active) { RetireSkillEffectObject(id, registration); return; }
                if (!pendingEffects.Add(registration)) return;
            }
            if (delay > 0) Runtime.Schedule(Runtime.Now + delay, () => Enqueue(Remove));
            else Enqueue(Remove);

            async Task Remove()
            {
                try
                {
                    // This queue runs after the create intent. A suppressed create owes no packet
                    // and must not invent a placeholder for an object that never existed.
                    if (registration.PublishedThrough is null) return;
                    await SendWorldRecordsNow(id, () => Player.UntrackProjectileObject(id, registration)
                        ? [InstanceProtocol.RemoveObject(id)] : null, log, false, true, false, null, registration);
                }
                finally
                {
                    // A guard may refuse the send before projection. Only an unclaimed
                    // registration is ours here, never one taken by travel or a replacement.
                    RetireSkillEffectObject(id, registration);
                    lock (pendingEffects) pendingEffects.Remove(registration);
                }
            }
        }

        void RemoveInactive(Visual visual, bool made, string? log = null)
        {
            // Travel takes the registration first. Otherwise retire replay immediately, even
            // on reload: a departing player may never run the replacement combat worker.
            if (visual.Registration is null || !Player.UntrackProjectileObject(visual.Id, visual.Registration)
                || !made || !visual.ClaimRemoval()) return;
            if (RemoveFromArea(visual, log) && !visual.Area.Driven)
            {
                var target = visual.Viewer ?? Player;
                if (!target.Closed && !target.LeavingArea)
                    target.RetiredCombatObjects.Add(visual.Id);
            }
        }

        static bool RemoveFromArea(Visual visual, string? log = null)
        {
            if (visual.Viewer is { } viewer)
            {
                if (visual.Registration is not { } reg) return false;
                var area = visual.Area;
                void RetirePrivate(GameArea a)
                {
                    if (viewer.Closed || viewer.LeavingArea || !ReferenceEquals(viewer.Area, a)
                        || !reg.MatchesOutput(viewer) || a.Delta.ViewerOf(visual.Id, viewer) is null)
                        return;
                    a.Delta.Add(new AreaDelta.Record(
                        visual.Id, InstanceProtocol.RemoveObject(visual.Id, uint.MaxValue, 0),
                        log, WorldOrder.Last, AreaDelta.Kind.Remove, Only: viewer));
                }
                if (area.Driven && !area.Owned)
                {
                    area.Defer(RetirePrivate);
                    return false;
                }
                if (area.Owned)
                {
                    RetirePrivate(area);
                    return false;
                }
                return true;
            }
            return visual.Registration?.TryRetire(visual.Area, visual.Area.DriverGeneration, log) == true;
        }

        async Task SendOwnCreate(uint id, Player.ProjectileRegistration? registration, Func<byte[]?> create,
            string? log, bool wake, Func<IReadOnlyList<byte[]>?>? afterCreation = null)
        {
            if (unremoved.TryGetValue(id, out var visual) && !ReferenceEquals(visual.Registration, registration)) return;
            await SendWorldCreate(Player, id, () =>
                Active && ReferenceEquals(registration, Player.ProjectileRegistrationFor(id)) ? create() : null,
                log, wake: wake, awaitBirth: false, afterCreation: afterCreation);
        }

        public void Enqueue(Func<Task> intent) =>
            Write(WrapCelestialAttackIntent(WrapMasterDistillerAsync(intent)), keepsWorldGroup: false);

        void BeginOutputBatch()
        {
            lock (stepOutputGate)
            {
                stepOutputDepth++;
                if (stepOutputDepth == 1) stepOutput = [];
            }
        }

        void EndOutputBatch()
        {
            bool failed = false;
            lock (stepOutputGate)
            {
                if (--stepOutputDepth != 0) return;
                var batch = stepOutput;
                stepOutput = null;
                if (batch is not { Count: > 0 }) return;
                if (!Active)
                {
                    Interlocked.Add(ref queuedOutputIntents, -batch.Count);
                    return;
                }
                if (!output.Writer.TryWrite(() => RunOutputBatch(batch)))
                {
                    Interlocked.Add(ref queuedOutputIntents, -batch.Count);
                    failed = true;
                }
            }
            if (failed) OutputBacklogExceeded();
        }

        bool TryQueueOutput(Func<Task> intent)
        {
            lock (stepOutputGate)
            {
                if (!Active) return true;
                if (Interlocked.Increment(ref queuedOutputIntents) > MaxQueuedOutputIntents)
                {
                    Interlocked.Decrement(ref queuedOutputIntents);
                    return false;
                }
                if (stepOutput is { } batch)
                {
                    batch.Add(intent);
                    return true;
                }
                if (output.Writer.TryWrite(intent)) return true;
                Interlocked.Decrement(ref queuedOutputIntents);
                return false;
            }
        }

        async Task RunOutputBatch(List<Func<Task>> batch)
        {
            for (int i = 0; i < batch.Count && Active; i++)
            {
                if (i > 0) Interlocked.Decrement(ref queuedOutputIntents);
                await batch[i]();
            }
        }

        // keepsWorldGroup: an intent that a world group may be sent ahead of (an immediate packet, a later item's marker);
        // anything else closes the open group, so no record goes out before an intent queued ahead of it.
        void Write(Func<Task> intent, bool keepsWorldGroup)
        {
            if (!Active) return;
            if (keepsWorldGroup)
            {
                if (TryQueueOutput(intent)) return;
            }
            else
            {
                lock (worldGroupGate)
                {
                    openWorld = null;
                    if (TryQueueOutput(intent)) return;
                }
            }
            OutputBacklogExceeded();
        }

        void OutputBacklogExceeded()
        {
            if (!Active) return; // Area retirement can complete the writer while an intent is being queued.
            // Never stall gameplay or silently lose ordered lifecycle/inventory packets on a slow socket.
            Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile output backlog exceeded {MaxQueuedOutputIntents} intents; closing connection");
            Player.Closed = true; Invalidate(); Player.Connection.Disconnect();
        }
        // A kill's aftermath (its loot roll, its explosion, the remaining-monsters count) waits behind the presentation
        // queued with it: one output queue ran them in order, so the next monster's life update of the same Fireball
        // explosion waited for the loot roll of the one before (live 2026-11-17: 60-160 ms between the life updates of one
        // explosion's kills). Such work goes back behind whatever was queued when its turn came, each item on its own turn,
        // for at most LaterYield, and the later work keeps its own order. A shorter bound (250 ms) let one pile's twelve
        // loot rolls run back to back and held the next Fireball's hits 300 ms.
        // One readiness marker represents the FIFO. Only the head can run, and it yields
        // to the entire current output group until its own deadline.
        readonly Queue<(Func<Task> Work, long Since)> later = new();
        bool laterScheduled;
        static readonly TimeSpan LaterYield = TimeSpan.FromSeconds(2);
        const double LaterSliceMs = 8.0;
        const double OutputSliceMs = 12.0;
        public void EnqueueLater(Func<Task> work)
        {
            bool overflow;
            lock (later)
            {
                if (!Active) return;
                overflow = later.Count + Volatile.Read(ref queuedOutputIntents) - (laterScheduled ? 1 : 0) >= MaxQueuedOutputIntents;
                if (!overflow)
                {
                    later.Enqueue((work, System.Diagnostics.Stopwatch.GetTimestamp()));
                    if (laterScheduled) return;
                    laterScheduled = true;
                }
            }
            if (overflow) OutputBacklogExceeded();
            else Write(RunLater, keepsWorldGroup: true);
        }

        async Task RunLater()
        {
            bool handedOff = false;
            bool cleared = false;
            try
            {
                long sliceStart = System.Diagnostics.Stopwatch.GetTimestamp();
                int ran = 0;
                while (Active)
                {
                    Func<Task> work;
                    lock (later)
                    {
                        if (!later.TryPeek(out var next))
                        {
                            laterScheduled = false;
                            cleared = true;
                            return;
                        }
                        if (Volatile.Read(ref queuedOutputIntents) > 0
                            && System.Diagnostics.Stopwatch.GetElapsedTime(next.Since) < LaterYield)
                            break;
                        if (ran > 0 && Player.Frames.Running
                            && System.Diagnostics.Stopwatch.GetElapsedTime(sliceStart)
                                .TotalMilliseconds >= LaterSliceMs)
                            break;
                        work = later.Dequeue().Work;
                    }
                    await work();
                    ran++;
                }
                if (!Active || Player.Closed || Player.LeavingArea)
                {
                    if ((Player.Closed || Player.LeavingArea) && !invalid)
                        Invalidate();
                    else
                        lock (later) { later.Clear(); laterScheduled = false; }
                    cleared = true;
                    return;
                }
                lock (later)
                {
                    if (later.Count == 0 || !Active)
                    {
                        laterScheduled = false;
                        cleared = true;
                        return;
                    }
                }
                Write(RunLater, keepsWorldGroup: true);
                handedOff = true;
            }
            finally
            {
                if (!handedOff && !cleared)
                    lock (later) laterScheduled = false;
            }
        }

        readonly Lock chargePresentationGate = new();
        bool chargePresentationQueued;
        // One pending presentation snapshot per drain: a dense projectile burst refreshes charges on many hits in one
        // frame, and each refresh used to fill an output slot (and a frame send gate) of its own.
        public void PresentCharges()
        {
            if (!Active) return;
            lock (chargePresentationGate)
            {
                if (chargePresentationQueued) return;
                chargePresentationQueued = true;
            }
            Write(PresentChargesNow, keepsWorldGroup: true);
        }

        async Task PresentChargesNow()
        {
            try
            {
                while (Active)
                {
                    bool completed = false;
                    await Send(Player, [], null, atGate: () =>
                    {
                        if (!Active || Player.Paused) return null;
                        lock (chargePresentationGate) chargePresentationQueued = false;
                        _ = CharacterPlayerStats(Player);
                        var (packet, changed) = CurrentChargePresentationLocked(Player, Player.Connection.Remote);
                        if (changed) Player.Minions.StatRevision++;
                        completed = true;
                        return packet;
                    });
                    if (completed) return;
                    await AreaDelay(Player, 0.016);
                }
            }
            finally
            {
                lock (chargePresentationGate) chargePresentationQueued = false;
            }
        }
        public void Packet(byte[] bytes, string? log = null) => Packet(() => bytes, log);
        public void Packet(Func<byte[]?> snapshot, string? log = null) => Write(async () =>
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
                await AreaDelay(Player, 0.016);
            }
        }, keepsWorldGroup: true);

        public void World(uint id, byte[] bytes, string? log = null)
        {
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
        public void CreateFlight(uint id, Func<byte[]?> create, Func<byte[][]?> glide, string? log = null) =>
            CreateFlight(id, create, glide, log, viewer: null);

        void CreateFlight(uint id, Func<byte[]?> create, Func<byte[][]?> glide, string? log, Player? viewer)
        {
            var registration = Player.ProjectileRegistrationFor(id);
            Enqueue(() => CreateFlightNow(id, create, glide, log, registration, viewer));
        }

        async Task CreateFlightNow(uint id, Func<byte[]?> create, Func<byte[][]?> glide, string? log,
            Player.ProjectileRegistration? registration, Player? viewer)
        {
            while (Active && ReferenceEquals(registration, Player.ProjectileRegistrationFor(id)))
            {
                bool completed = false;
                var prevView = Program.ViewOf.Value;
                if (viewer is not null) Program.ViewOf.Value = viewer;
                try
                {
                    // The shared create path also retains predictive out-of-frame flights for joining viewers;
                    // private emitter flights stay scoped to their sole viewer.
                    await SendOwnCreate(id, registration, () =>
                    {
                        if (!Active || Player.Paused) return null;
                        completed = true;
                        return create();
                    }, log, wake: false, afterCreation: glide);
                }
                finally
                {
                    if (viewer is not null) Program.ViewOf.Value = prevView;
                }
                if (completed || Player.Connection.WorldOutput.Closed) return;
                await AreaDelay(Player, 0.016);
            }
        }
        public void WorldRecords(uint id, Func<byte[][]?> snapshot, string? log = null, bool create = false,
            bool remove = false, bool wake = false)
        {
            Visual? origin = null;
            if (remove || create) unremoved.TryGetValue(id, out origin);
            QueueWorldRecords(id, snapshot, log, create, remove, wake, origin);
        }

        void RemoveVisual(Visual origin, Func<byte[][]?> snapshot) =>
            QueueWorldRecords(origin.Id, snapshot, null, false, true, false, origin);

        void QueueWorldRecords(uint id, Func<byte[][]?> snapshot, string? log, bool create, bool remove, bool wake,
            Visual? origin)
        {
            var registration = create || remove ? origin?.Registration ?? Player.ProjectileRegistrationFor(id) : null;
            if (!Player.Connection.LockstepClient)
            {
                Enqueue(() => SendWorldRecordsNow(id, snapshot, log, create, remove, wake, origin, registration));
                return;
            }
            if (!Active) return;
            lock (worldGroupGate)
            {
                if (create || remove)
                {
                    if (openWorld is { } active) (active.Barred ??= []).Add(id);
                    if (TryQueueOutput(() => SendWorldRecordsNow(id, snapshot, log, create, remove, wake, origin, registration))) return;
                }
                else if (openWorld is { } open && open.Barred?.Contains(id) != true)
                {
                    open.Add(new(id, snapshot, log));
                    return;
                }
                else
                {
                    var group = new WorldGroup(new(id, snapshot, log));
                    if (TryQueueOutput(() => SendWorldGroup(group)))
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
            return SendWorldRecordsNow(first.Id, first.Snapshot, first.Log, false, false, false, null, null);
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
                await AreaDelay(Player, 0.016);
            }
            if (Active) foreach (var (id, snapshot, log) in group) await SendWorldRecordsNow(id, snapshot, log, false, false, false, null, null);
        }

        async Task SendWorldRecordsNow(uint id, Func<byte[][]?> snapshot, string? log, bool create, bool remove, bool wake,
            Visual? origin, Player.ProjectileRegistration? registration)
        {
            while (Active)
            {
                if ((create || remove) && !ReferenceEquals(Player.ProjectileRegistrationFor(id), registration)) return;
                bool completed = false, claimed = false, paused = false;
                Visual? removed = remove ? origin : null;
                if (origin is not null && !ReferenceEquals(unremoved.GetValueOrDefault(id), origin)) return;
                byte[][]? Project()
                {
                    if (!Active || (paused = Player.Paused)) return null;
                    if (origin is not null && !ReferenceEquals(unremoved.GetValueOrDefault(id), origin)) return null;
                    if ((create || remove) && !ReferenceEquals(Player.ProjectileRegistrationFor(id), registration)) return null;
                    completed = true;
                    if (snapshot() is not { Length: > 0 } records) return null;
                    if (removed is not null)
                    {
                        if (!removed.ClaimRemoval()) return null;
                        claimed = true;
                    }
                    // Expiry still releases this skill's state, but its wire target may now
                    // be a different producer's object. Retire only our old sequence below.
                    if (remove && registration?.MatchesOutput(Player) == false) return null;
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
                Player? viewer = origin?.Viewer ?? (unremoved.TryGetValue(id, out var vis) ? vis.Viewer : null);
                var prevView = Program.ViewOf.Value;
                if (viewer is not null) Program.ViewOf.Value = viewer;
                try
                {
                    if (create)
                        await SendOwnCreate(id, registration,
                            () => Project() is { } records ? records.Single() : null, log, wake);
                    else if (remove)
                    {
                        bool sent = false;
                        var area = Player.Area;
                        long generation = area.DriverGeneration;
                        try { sent = await SendWorldRecordsEndingInRemoval(Player, id, Project, log); }
                        finally
                        {
                            if (!sent && !completed && !paused && registration?.MatchesOutput(Player) == false)
                            {
                                // A replacement can also invalidate the handle while this send waits
                                // at the gate, in which case the projection never ran.
                                if (Player.UntrackProjectileObject(id, registration) && viewer is null)
                                    registration.Retire(area, generation, log);
                                if (removed is not null) unremoved.TryRemove(new(id, removed));
                            }
                            else if (!sent && claimed) RemoveFromArea(removed!);
                            else if (!sent && completed && origin is null && viewer is null
                                && registration?.PublishedThrough is { } sequence
                                && Player.ProjectileRegistrationFor(id) is null)
                                area.Objects.RetireShared(id, null, generation, log, sequence);
                        }
                    }
                    else
                        await SendWorldRecords(Player, id, Project, log);
                }
                finally
                {
                    if (viewer is not null) Program.ViewOf.Value = prevView;
                }
                if (completed && removed is not null) unremoved.TryRemove(new(id, removed));
                // Only a pause is a retryable refusal for a terminal intent. Rejected lifetimes
                // and permanently disconnected sessions must not stall the serial output reader.
                if (completed || remove && !paused || Player.Connection.WorldOutput.Closed) return;
                await AreaDelay(Player, 0.016);
            }
        }

        Task<bool> YieldOutputFrameAsync()
        {
            if (!Active || Player.Closed || Player.LeavingArea) return Task.FromResult(false);
            if (!Player.Frames.Running) return Task.FromResult(true);
            CancellationToken token;
            lock (yieldCtsGate)
            {
                if (outputYieldCts is not { } cts) return Task.FromResult(false);
                token = cts.Token;
            }
            return Player.Frames.WaitNextFrameAsync(token);
        }

        async Task RunOutput()
        {
            try
            {
                while (await output.Reader.WaitToReadAsync())
                {
                    long sliceStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    while (output.Reader.TryRead(out var intent))
                    {
                        Interlocked.Decrement(ref queuedOutputIntents);
                        if (!Active) continue;
                        long frameBefore = Player.Frames.Frame;
                        ProjectileOutputGuard.Value = () => Active;
                        try { await intent(); }
                        finally { ProjectileOutputGuard.Value = null; }
                        if (!Active || Player.Closed || Player.LeavingArea) continue;
                        if (Player.Frames.Frame != frameBefore)
                        {
                            sliceStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        }
                        else if (Player.Frames.Running && output.Reader.Count > 0
                            && System.Diagnostics.Stopwatch.GetElapsedTime(sliceStart)
                                .TotalMilliseconds >= OutputSliceMs)
                        {
                            if (!await YieldOutputFrameAsync())
                            {
                                if (!Active || Player.Closed || Player.LeavingArea) { Invalidate(); return; }
                                sliceStart = System.Diagnostics.Stopwatch.GetTimestamp();
                                break;
                            }
                            sliceStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!Active || !CurrentGameWork)
            { Invalidate(); }
            catch (OperationCanceledException ex)
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile output canceled: {ex.Message}");
                Invalidate();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            { Player.Closed = true; Invalidate(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile output failed: {ex}");
                Player.Closed = true; Invalidate();
            }
            finally
            {
                CancellationTokenSource? yieldCts;
                lock (yieldCtsGate)
                {
                    yieldCts = outputYieldCts;
                    outputYieldCts = null;
                }
                yieldCts?.Cancel();
                yieldCts?.Dispose();
            }
        }

        ProjectileActorKey Key(uint id, SpawnedMonster monster)
        {
            if (!generations.TryGetValue(monster, out var value)) generations.Add(monster, value = new(++generation));
            return new(id, value.Value);
        }

        /// <summary>The actor key a monster has in this session's world: a monster's own shot names it as owner, so its
        /// flight never contacts the monster itself.</summary>
        public ProjectileActorKey ActorKey(uint id, SpawnedMonster monster) => Key(id, monster);

        // The runtime asks for the actors at every step of the simulation, thousands of times a second in a crowd, and
        // a new record and position function for each monster each time was a third of what a step cost. A monster keeps
        // its record for as long as what the record says stands: its id, its walk (the function reads that walk), its
        // side and its size. Each nested advance uses a separate list so a hit cannot overwrite the previous one.
        readonly Dictionary<SpawnedMonster, (uint Id, MonsterMotion Motion, bool Hostile, int Size, ProjectileActor Actor)> actorOf =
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
            if (!actorOf.TryGetValue(monster, out var kept) || kept.Id != id || !ReferenceEquals(kept.Motion.Walk, walk)
                || kept.Hostile != monster.Hostile || kept.Size != size)
            {
                // An out-of-order lookup can also replace an actor, even in a nested advance.
                actorRevision++;
                kept.Motion?.Detach();
                var motion = new MonsterMotion(walk, Player.Area);
                actorOf[monster] = kept = (id, motion, monster.Hostile, size, MonsterActor(Key(id, monster), motion, monster.Hostile, size));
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
                && !monster.Dead && monster.Life > 0 && !monster.WorldHidden && !monster.NonTargetable && !monster.ProjectileUntargetable
                && !ArenaHazards.Untargetable(Player, monster)
                && generations.TryGetValue(monster, out var gen) && gen.Value == key.Generation)
                return CachedMonsterActor(key.Id, monster);
            return null;
        }

        public IReadOnlyList<ProjectileActor> Actors(long from, long until)
        {
            var result = new List<ProjectileActor>();
            CollectActors(from, until, result);
            return result;
        }

        // Keep the ordered candidate identities, not the result of the live eligibility tests. A hit can
        // kill, hide or convert another actor without touching the monster table's structural version.
        readonly List<(uint Id, SpawnedMonster Monster)> sweepMonsters = [];
        readonly List<(uint Id, SpawnedMonster Monster)> allMonsters = [];
        readonly List<EntityId> sweepIds = [];
        int sweepVersion = -1, allVersion = -1;

        bool IProjectileSweepWorld.CollectSweepActors(long from, long until, ProjectileVector centre,
            double radius, double sizeFactor, List<ProjectileActor> result)
        {
            var area = Player.Area;
            // The area grid covers the current frame only, never use it to replay older walks.
            long now = ProjectileRuntime.Time(area.Time);
            if (!area.Driven || area.Monsters.Count < 48
                || !double.IsFinite(centre.X) || !double.IsFinite(centre.Y)
                || Math.Abs(centre.X) > 1_000_000 || Math.Abs(centre.Y) > 1_000_000
                || !double.IsFinite(radius) || radius > 256 || radius < 0
                || !double.IsFinite(sizeFactor) || sizeFactor < 0
                || from < now - ProjectileRuntime.TickQuanta || until > now + 1
                || from / (double)ProjectileRuntime.QuantaPerSecond < area.Grid.HistoryStart) return false;
            // Near adds the body's StopRange. Allow for rounding the centre and the corners of
            // square contacts, and keep the grid's walker margin for movement since the last pass.
            int reach = GameArea.WalkSlack + 1 + (int)Math.Ceiling(radius + (sizeFactor - 1) * area.Grid.MaxBody);
            nearActorIds.Clear();
            area.Grid.NearWalkers(((int)Math.Round(centre.X), (int)Math.Round(centre.Y)), reach, nearActorIds);
            if (sweepVersion != area.MonstersVersion
                || !CollectionsMarshal.AsSpan(nearActorIds).SequenceEqual(CollectionsMarshal.AsSpan(sweepIds)))
            {
                sweepVersion = area.MonstersVersion;
                sweepIds.Clear();
                sweepIds.AddRange(nearActorIds);
                nearActorIds.Sort();
                sweepMonsters.Clear();
                foreach (var id in nearActorIds)
                    if (area.Monsters.TryGetValue(id.Value, out var monster)) sweepMonsters.Add((id.Value, monster));
            }
            CollectMonsters(sweepMonsters, from, result);
            return true;
        }

        public void CollectActors(long from, long until, List<ProjectileActor> result)
        {
            // Chaining, splitting and repeat rules can need the entire roster. Retain the identities in
            // table order, including corpses that could revive between contacts without a table edit.
            var area = Player.Area;
            if (allVersion != area.MonstersVersion || allMonsters.Count != area.Monsters.Count)
            {
                allVersion = area.MonstersVersion;
                allMonsters.Clear();
                foreach (var (id, monster) in area.Monsters) allMonsters.Add((id, monster));
            }
            CollectMonsters(allMonsters, from, result);
        }

        void CollectMonsters(List<(uint Id, SpawnedMonster Monster)> living, long from, List<ProjectileActor> result)
        {
            if (living.Count >= 48 && living.Count > actorSlots.Length)
                actorSlots = new (SpawnedMonster, object, ProjectileActor, long)[Math.Max(living.Count, actorSlots.Length * 2)];
            result.EnsureCapacity(living.Count + Player.Totems.All.Count + 1);
            for (int i = 0; i < living.Count; i++)
            {
                var (id, monster) = living[i];
                if (monster.Dead || monster.Life == 0 || monster.WorldHidden || monster.NonTargetable
                    || monster.ProjectileUntargetable || ArenaHazards.Untargetable(Player, monster)) continue;
                result.Add(CachedMonsterActor(id, monster, i));
            }
            // Bound cached actor records in long fights without scanning the whole area on each step.
            if (actorOf.Count > 2 * Player.Area.Monsters.Count + 64) PruneActors();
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

        public (int Y, int X, long Arrival) ContactScanOrder(ProjectileActor actor, long at)
        {
            var point = actor.Position(at);
            var (y, x, arrival, _) = Player.Area.Grid.ClientTileScanOrder(new(actor.Key.Id),
                ((int)Math.Round(point.X), (int)Math.Round(point.Y)));
            return (y, x, arrival);
        }

        public bool IsOpenAreaEndpoint(ProjectileVector at) =>
            Player.Layout.WalkableFor((int)Math.Round(at.X), (int)Math.Round(at.Y), 0);

        public IReadOnlyList<ProjectileActor> ActorsNear(ProjectileVector centre, double radius, long at)
        {
            List<ProjectileActor> result = [];
            CollectActorsNear(centre, radius, at, result);
            return result;
        }

        public void CollectActorsNear(ProjectileVector centre, double radius, long at, List<ProjectileActor> result)
        {
            long now = ProjectileRuntime.Time(Player.Area.Time);
            if (!Player.Area.Driven || Player.Area.Monsters.Count < 48
                || !double.IsFinite(centre.X) || !double.IsFinite(centre.Y)
                || Math.Abs(centre.X) > 1_000_000 || Math.Abs(centre.Y) > 1_000_000
                || !double.IsFinite(radius) || radius > 256 || radius < 0
                || at < now - ProjectileRuntime.TickQuanta || at > now + 1
                || at / (double)ProjectileRuntime.QuantaPerSecond < Player.Area.Grid.HistoryStart)
            {
                CollectActors(at, at, result);
                return;
            }
            nearActorIds.Clear();
            Player.Area.Grid.NearWalkers(((int)Math.Round(centre.X), (int)Math.Round(centre.Y)),
                (int)Math.Ceiling(radius) + GameArea.WalkSlack + AreaMaxMonsterRadius(), nearActorIds);
            nearActorIds.Sort();
            result.EnsureCapacity(nearActorIds.Count + Player.Totems.All.Count + 1);
            var monsters = Player.Area.Monsters;
            for (int i = 0; i < nearActorIds.Count; i++)
            {
                uint id = nearActorIds[i].Value;
                if (!monsters.TryGetValue(id, out var monster) || monster.Dead || monster.Life == 0
                    || monster.WorldHidden || monster.NonTargetable || monster.ProjectileUntargetable
                    || ArenaHazards.Untargetable(Player, monster)) continue;
                result.Add(CachedMonsterActor(id, monster));
            }
            // Near-only lookups also fill the cache. Use the area count, not the selected neighbourhood.
            if (actorOf.Count > 2 * monsters.Count + 64) PruneActors();
            AddTotemsAndPlayer(result);
            AddHydrosphereActors(result, at);
            AddTornadoActors(result, at);
        }

        // A sweep repeatedly asks for the same horizon and often the same starting quantum. Keep the
        // two most recent positions per walk. PlayerWalk.Changed covers in-place stops, paths, speed and
        // teleports. Replacing the walk replaces this cache, and the frame bounds the lockstep time mapping.
        sealed class MonsterMotion
        {
            public readonly PlayerWalk Walk;
            GameArea? area;
            long frame = -1, first = -1, second = -1;
            ProjectileVector a, b;

            public MonsterMotion(PlayerWalk walk, GameArea area)
            {
                (Walk, this.area) = (walk, area);
                walk.Changed += Invalidate;
            }

            void Invalidate() => first = second = -1;
            public void Detach()
            {
                Walk.Changed -= Invalidate;
                area = null;
            }

            public ProjectileVector Position(long at)
            {
                // An outer advance can still hold an older actor after a nested step replaced its walk.
                if (area is null) return Vector(Walk.Position(at / (double)ProjectileRuntime.QuantaPerSecond));
                if (area.Frame != frame) { Invalidate(); frame = area.Frame; }
                if (at == first) return a;
                if (at == second) return b;
                var value = Vector(Walk.Position(at / (double)ProjectileRuntime.QuantaPerSecond));
                (second, b, first, a) = (first, a, at, value);
                return value;
            }
        }

        static ProjectileActor MonsterActor(ProjectileActorKey key, MonsterMotion motion, bool hostile, int size) =>
            new(key, hostile ? 2 : 1, motion.Position, Math.Max(0, size))
                { Size = size, InsideEndpoints = (from, until) => InsideEndpoints(motion.Walk, from, until) };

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
            var listed = new HashSet<SpawnedMonster>(Player.Area.Monsters.Values, ReferenceEqualityComparer.Instance);
            foreach (var monster in actorOf.Keys.Where(m => m.Dead || m.Life == 0 || !listed.Contains(m)).ToArray())
                if (actorOf.Remove(monster, out var cached)) cached.Motion.Detach();
        }

        // A trace visits many cells. Share only the delegates, so each cell still checks the current
        // walls, height revision and layout. Sloped shots keep a separate immutable ray for each trace.
        readonly Func<int, int, bool> gridWall;
        readonly Func<int, int, int?> gridHeight;

        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) =>
            ProjectileGeometry.TraceGrid(from, to, gridWall);

        ProjectileGrid.Area? blocking;
        readonly string? projectileHeightOverride = Environment.GetEnvironmentVariable("Game_PROJECTILE_HEIGHT");
        readonly int? projectileHeightOverrideSteps = int.TryParse(Environment.GetEnvironmentVariable("Game_PROJECTILE_HEIGHT"), out int up) ? up : null;

        bool Wall(int x, int y) => Wall(x, y, 1);

        bool Wall(int x, int y, int clearance) => x < 0 || y < 0 || Player.Layout.GridW > 0 && x >= Player.Layout.GridW
            || Player.Layout.GridH > 0 && y >= Player.Layout.GridH
            || (blocking ??= ProjectileGrid.Of(Player.Layout.Id, Player.Seed))?.Blocks(x, y, clearance) == true
            || Player.ProjectileWalls.Contains((x, y)) || Player.SightBarrier.Contains((x, y));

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
            if (p.Profile.Id == "Metadata/Projectiles/TornadoShotSecondaryArrow"
                && flightRays.TryGetValue(p.ParentId, out var motherRay))
            {
                double motherHeight = motherRay.StepsAt(p.Position);
                bool keepDestinationHeight = p.EmittedAfterReturn || p.CompletedChains > 0 || p.ContinuesFlight;
                var secondary = ProjectileAimHeight.TornadoSecondary(p.Position, p.Use.Aim, p.Direction,
                    motherHeight, keepDestinationHeight, gridHeight);
                flightRays[p.Id] = secondary;
                return secondary;
            }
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
                return null;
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
            if (contact.Projectile.Use.Payload is HostileProjectileOffense hostile)
            {
                var primary = hostile.LightningArrowTargets > 0 && contact.Stage == "direct"
                    ? Actor(contact.Target, contact.At)?.Position(contact.At) : null;
                if (hostile.Window?.Closed(contact.Target.Id, contact.At) == true) return ProjectileHitResult.Miss;
                var hostileResult = HostileHit(this, contact, hostile, out bool rolled);
                // A dodged or avoided contact uses the window too: the next weapon over the target rolls no sooner.
                if (rolled) hostile.Window?.Take(contact.Target.Id, contact.At);
                if (hostileResult == ProjectileHitResult.Hit && primary is { } primaryPosition)
                    QueueMercenaryLightningArrow(this, contact, hostile, primaryPosition);
                return hostileResult;
            }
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
            if (!Player.Area.Monsters.TryGetValue(contact.Target.Id, out var target) || target.Dead || target.Life == 0 || target.WorldHidden || target.ProjectileUntargetable || ArenaHazards.Untargetable(Player, target)
                || Key(contact.Target.Id, target) != contact.Target) return ProjectileHitResult.Miss;
            if (contact.Stage == SoulrendPulseStage && shot.Soulrend is { } soulrend)
                return ApplySoulrendDamage(Player, contact.Target.Id, target, soulrend,
                    contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            if (contact.Stage == GatewayProjectileSkillProfiles.EssenceDrainBurstStage)
                return EssenceDrainBurstLocked(contact.Target.Id, target, shot, contact.At / (double)ProjectileRuntime.QuantaPerSecond);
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
                var blockAttacker = !shot.Spell && CanBlockContact(target, false, directProjectile, contactTime)
                    ? StatSourceValues(Player) : null;
                int rampageBlockPct = MonsterBlocks(target, random, shot.Spell, contactTime, shot.SkillStats, blockAttacker,
                    projectile: directProjectile, playerId: Player.Id, weaponClass: shot.WeaponClass,
                    weaponLocal: shot.WeaponLocal) ? MonsterBlockedDamagePct(target) : -1;
                if (rampageBlockPct == 0) return ProjectileHitResult.Blocked;
                var added = PoachersAddedPhysical(target, contactTime)
                    .Add(target.Impale.Stacks > 0 ? MasterOfMetalAddedPhysical(blockAttacker ?? StatSourceValues(Player), target) : default)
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
                    shot.CriticalMultiplier, shot.TargetCritical, contactTime, shot.NoExtraCriticalDamage, Player));
                if (rampageBlockPct > 0)
                {
                    ApplyMonsterBlockedDamageLocked(Player, target, rampageBlockPct, ownedDamage, 0, contactTime,
                        allyAt: shot.Spell ? null : RoundCell(contact.Projectile.Use.Origin),
                        cannotKill: shot.Spell && Cull.Of(CharacterPlayerStats(Player), shot.SkillStats, crit, spell: true).PreventsKill(target, contactTime),
                        byMinion: true);
                    return ProjectileHitResult.Blocked;
                }
                var ownerStats = CharacterPlayerStats(Player);
                var origin = RoundCell(contact.Projectile.Use.Origin);
                var cull = shot.Spell ? Cull.Of(ownerStats, shot.SkillStats, crit, spell: true)
                    : MinionCullLocked(Player, null, origin, contactTime);
                // As in RampageOwnedHit: the tier's stun takes no roll, and StunCullsLocked gates the lift.
                if (shot.Spell && RampageAlwaysStuns(shot.RampageSkill, target, contactTime))
                {
                    var won = new StunHit(ownedDamage) { PreRolledWon = true };
                    cull = StunCullsLocked(ref won, cull, target, ownerStats, shot.RampageSkill!.Stats, contactTime, random);
                }
                var ownedHit = ApplyMonsterHitCoreLocked(Player, target, ownedDamage, rampageSource: true, playerStats: ownerStats,
                    allyAt: shot.Spell ? null : origin, cull: cull, cullPlayer: null, chaosDamage: 0, partOrigin: origin);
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
                            contact.Projectile.Use.Emitter.Id, contact.Target.Id, target, pct));
                }
                else if (stun is not null)
                    Enqueue(() => SendRampageStun(Player, stun));
                return ProjectileHitResult.Hit;
            }
            return HitPlayerProjectile(contact, shot, target, random);
        }

        // Match MonsterBlocks' base chance gate before resolving the attacker's live sources.
        static bool CanBlockContact(SpawnedMonster target, bool spell, bool projectile, double now)
        {
            var effects = target.Effects;
            return (spell ? effects.SpellBlockChance : effects.BlockChance) > 0
                || projectile && effects[Stat.TriggerChargeAdditionalBlockChanceAgainstProjectilesPct] > 0
                    && ChargeProjectileBlocks.TryGetValue(target, out var charge) && now < charge.Until;
        }

        ProjectileHitResult HitPlayerProjectile(ProjectileDamage contact, ProjectileOffense shot,
            SpawnedMonster target, Random random)
        {
            using var _source = shot.Source is { } hitSource ? DamageSourceScope.Enter(hitSource) : null;
            double at = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
            bool ownHit = shot is { ActualCaster: null, FromTrapOrMine: false, FromTotem: false, Mirage: false }
                && contact.Projectile.Use.Emitter.Id == Player.Id;
            int hitChance = 100;
            bool targetBlinded = Blinded(Player, contact.Target.Id, at);
            IReadOnlyDictionary<uint, int>? attacker = shot.ActualCaster;
            if (!shot.Spell)
            {
                if (shot.AccuracyProfile is not { } accuracy)
                {
                    attacker ??= StatSourceValues(Player);
                    accuracy = new(shot.Accuracy, shot.AccuracyMoreUnique, shot.AccuracyMoreClose,
                        shot.AlwaysHits || AttackAccuracyProfile.AlwaysHits(attacker, shot.SkillStats, shot.WeaponLocal))
                    {
                        CannotBeEvadedVsBlinded = TargetStateModifiers.HasHitsCannotBeEvadedVsBlinded(attacker, shot.SkillStats),
                        MoreVsMarked = TargetStateModifiers.MarkedAccuracyMorePct(attacker, shot.SkillStats),
                    };
                }
                accuracy = AccuracyAgainst(Player, contact.Target.Id, at, accuracy);
                hitChance = AttackHitChanceAt(Player, contact.Target.Id, target, at, accuracy, null, ownHit);
                if (!accuracy.CannotBeEvaded && !target.AttackEvasion.Hits(hitChance, at, Player.AttackAccuracyRandom))
                    return ProjectileHitResult.Miss;
            }
            bool projectileContact = !contact.IsArea;
            bool monsterBlocked = CanBlockContact(target, shot.Spell, projectileContact, at)
                && MonsterBlocks(target, random, shot.Spell, at, shot.SkillStats, attacker ??= StatSourceValues(Player),
                    projectile: projectileContact, playerId: Player.Id, weaponClass: shot.WeaponClass, weaponLocal: shot.WeaponLocal);
            if (monsterBlocked && ownHit) QueueMonsterTempestShieldLocked(Player, target, AreaTime(Player));
            if (monsterBlocked && MonsterBlockedDamagePct(target) == 0 && (target.Invulnerable || target.CannotBeStunned || target.Effects.CannotBeStunned
                || target.Effects[Stat.CannotBeStunnedByBlockedHits] != 0 || at < target.StunImmuneUntil))
                return ProjectileHitResult.Blocked;
            // Select the profile only for an accepted contact, before this hit can apply Blind or other ailments.
            TargetContact conditional = default;
            var addedPhysical = shot.Spider is not null || shot.ExplosiveBlast is not null
                ? PoachersAddedPhysical(target, at)
                    .Add(target.Impale.Stacks > 0
                        ? MasterOfMetalAddedPhysical(shot.Spider?.Stats ?? attacker ?? StatSourceValues(Player), target) : default)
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
            string? shotEffectId = SkillsFor(Player).EffectId(shot.Effect);
            if (shot.Spider is not null || shot.SpiderArea is not null)
            {
                var tsSource = contact.IsArea && shot.SpiderArea is not null ? shot.SpiderArea : shot.Spider ?? shot.SpiderArea!;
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
                    EffectId: shotEffectId)
                {
                    UsesShield = SkillsFor(Player).RequiresShield(shot.Effect),
                };
                targetEffects = TargetStateModifiers.Evaluate(in tsSnapshot, tsContext, tsSource.Stats, null, tsSource.Local);
            }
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
                        shot = shot with
                        {
                            AreaHit = profile.Hit.Scale(shot.HitProfileMore),
                            Ignite = profile.Ignite.ScaleDamage(shot.AilmentProfileMore),
                            Bleed = profile.Bleed.ScaleDamage(shot.AilmentProfileMore),
                            Poison = profile.Poison.ScaleDamage(shot.AilmentProfileMore),
                        };
                    else
                    {
                        var areaHit = contact.IsArea && shot.SpiderArea is { } areaSpider
                            ? SpiderDamageProfile(areaSpider with
                                {
                                    Raw = areaSpider.Raw.Add(DamageType.Fire, immolateFire.Scale(areaSpider.AddedDamageEffectiveness)),
                                }, targetWebs, targetBlinded, targetIgnited, targetBleeding, targetLowLife, targetMaimed,
                                contact: conditional, hitOnly: true, evaluatedEffects: targetEffects, random: random).Hit.Scale(shot.HitProfileMore)
                            : shot.AreaHit;
                        shot = shot with
                        {
                            Hit = profile.Hit.Scale(shot.HitProfileMore),
                            AreaHit = areaHit,
                            Ignite = profile.Ignite.ScaleDamage(shot.AilmentProfileMore),
                            Bleed = profile.Bleed.ScaleDamage(shot.AilmentProfileMore),
                            Poison = profile.Poison.ScaleDamage(shot.AilmentProfileMore),
                        };
                    }
                }
            }
            else
            {
                shot = shot.Against(targetBlinded, targetWebs, targetIgnited, targetBleeding, targetLowLife, targetMaimed,
                    conditional, areaContact: contact.IsArea, targetEffects: targetEffects, random: random);
            }
            if (contact.IsArea && shot.ExplosiveBlast is { } blast)
            {
                shot = shot with { AreaHit = blast.ExplosionHit(addedPhysical, BurningTarget(Player, target, at)) };
                immolateResolved = true;
            }
            var steel = shot.LancingSteelHits;
            if (steel?.Targets.Contains(contact.Target) == true)
                shot = shot.ScaleDamage(steel.RepeatMultiplier);
            int projectileFreezeChance = 0;
            if (shot.FreezingPulseFalloff)
            {
                // Damage falls by up to half; the inherent freeze chance fades over the first quarter.
                double progress = FreezingPulseFlightProgress(contact.Projectile);
                shot = shot.ScaleDamage(1 - progress * .5);
                projectileFreezeChance = (int)Math.Round(25 * Math.Max(0, 1 - 4 * progress));
            }
            double chainsMore = Math.Max(0, 1 + (double)shot.RemainingChainDamagePercent * contact.Projectile.ChainsRemaining / 100);
            if (shot.CompletedChainDamagePercent != 0)
                chainsMore *= Math.Max(0, 1 + (double)shot.CompletedChainDamagePercent
                    * contact.Projectile.CompletedChains / 100);
            // One stat build per contact: every input below reads the same owner state (about 120 µs per build).
            var player = shot.ActualCaster ?? CharacterPlayerStats(Player);
            bool exertedAttack = shot.DirectAttackContact && !shot.Mirage;
            int shotExertWarcries = !exertedAttack ? 0 : (shot.IntimidatingCryExerted ? 1 : 0) + shot.OtherWarcryExertions + (shot.RallyingDamage.HasValue ? 1 : 0);
            double returnMore = contact.Phase > 0 ? shot.ReturnMultiplier : 1;
            double elementalMore = shot.DamageMorePerElementalAilment == 0 ? 1
                : ElementalHitDamageMore(shot.DamageMorePerElementalAilment, ElementalHitAilmentsOn(target, at));
            // Deadeye Far Shot: "up to X% more Damage with Hits and Ailments" as the projectile travels farther.
            int deadeyeFarShot = player.GetValueOrDefault(Stat.DeadeyeProjectileDamagePlusPctFinalMaxAsDistanceTravelledIncreases);
            double deadeyeFarShotMore = deadeyeFarShot > 0
                ? 1 + (deadeyeFarShot / 100.0) * Math.Clamp((contact.Projectile.Distance - 35.0) / 35.0, 0.0, 1.0) : 1;
            if (Quantities.HasOverrides)
                deadeyeFarShotMore = Quantities.OfDouble("deadeye_far_shot_multiplier", deadeyeFarShotMore,
                    s_deadeyeFarShotMultiplierInputs, [contact.Projectile.Distance, deadeyeFarShot]);
            double ailmentMore = chainsMore * returnMore * elementalMore * deadeyeFarShotMore * (!exertedAttack ? 1
                : shot.CriticalRoll?.MirageWarcryExerted == true ? 1
                : ExertedAttackMore(shot.SkillStats, shot.IntimidatingCryExerted, shot.OtherWarcryExertions, shot.RallyingDamage,
                    player, ambush: shot.CriticalRoll?.AmbushExerted == true));
            if (ailmentMore != 1)
                shot = shot with
                {
                    Ignite = RepeatAilment(shot.Ignite, ailmentMore),
                    Bleed = RepeatAilment(shot.Bleed, ailmentMore),
                    Poison = RepeatAilment(shot.Poison, ailmentMore),
                };
            if (exertedAttack && shot.CriticalRoll is { } attackRoll
                && InfernalIgniteMore(MeleeWarcryTriggersFor(attackRoll), player) is var igniteMore && igniteMore != 1)
                shot = shot with { Ignite = RepeatAilment(shot.Ignite, igniteMore) };
            if (shot.DamageMorePerGroundBounce != 0 && contact.Projectile.GroundBounces > 0)
                shot = shot.ScaleDamage(Math.Max(0, 1 + shot.DamageMorePerGroundBounce * (double)contact.Projectile.GroundBounces / 100));
            if (shot.DamageMoreAfterPierce != 0 && contact.Projectile.EnemiesPierced > 0)
                shot = shot.ScaleDamage(Math.Max(0, 1 + shot.DamageMoreAfterPierce / 100d));
            double more = contact.Multiplier * returnMore * elementalMore;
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
            var baseHit = contact.IsArea ? shot.AreaHit ?? shot.Hit : shot.Hit;
            // The Reliquarian's Gloomfang: "Projectiles that have Chained gain {0}% of Non-Chaos Damage as extra Chaos
            // Damage": that share of the chaos a 100% gain adds, which PlayerHitDamage.Resolve put on the packet at
            // release with chaos modifiers and prohibitions applied (DamagePacket.PendingChaosGain).
            baseHit = ProjectileChainChaos(baseHit, player, contact.Projectile.CompletedChains);
            var packet = new SkillDamageContext(shot.Spell ? SkillHitKind.Spell : SkillHitKind.Attack, player).Hit(baseHit).Scale(more * chainsMore);
            bool immutableCaster = shot.ActualCaster is not null;
            long statsVersion = immutableCaster ? -1L : PlayerStatVersion(Player, player);
            var contactCache = shot.GetContactCache(player, statsVersion, immutableCaster);
            bool isFinalRepeat = contact.Projectile.Use.RepeatsLeft == 0;
            int rollSlot = (isFinalRepeat ? 2 : 0) | (contact.IsArea ? 1 : 0);
            byte rollBit = (byte)(1 << rollSlot);
            HitRollModifiers cachedBaseRoll;
            if ((contactCache.RollsMask & rollBit) != 0)
            {
                cachedBaseRoll = rollSlot switch
                {
                    0 => contactCache.BaseRolls,
                    1 => contactCache.AreaRolls,
                    2 => contactCache.FinalRepeatBaseRolls,
                    _ => contactCache.FinalRepeatAreaRolls,
                };
            }
            else
            {
                var hitRolls = HitRollsFor(player);
                cachedBaseRoll = WithExertedAttackRollModifiers((hitRolls.WithoutDamageScaling())
                    .ForSkill(name => name is var k ? shot.SkillStats.GetValueOrDefault(k) : 0, shot.Spell,
                        finalRepeat: isFinalRepeat,
                        elementalSkill: IsElementalSkill(Player, shot.Effect),
                        effectId: shotEffectId, area: contact.IsArea), shot.IntimidatingCryExerted,
                    shot.CriticalRoll?.MirageWarcryExerted == true ? Math.Max(1, shotExertWarcries) : shotExertWarcries,
                    player, shot.SkillStats).ForWeapon(shot.WeaponLocal);
                switch (rollSlot)
                {
                    case 0: contactCache.BaseRolls = cachedBaseRoll; break;
                    case 1: contactCache.AreaRolls = cachedBaseRoll; break;
                    case 2: contactCache.FinalRepeatBaseRolls = cachedBaseRoll; break;
                    default: contactCache.FinalRepeatAreaRolls = cachedBaseRoll; break;
                }
                if (contactCache.RollsMask == 0)
                {
                    contactCache.CriticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(player, shot.SkillStats);
                    contactCache.OverwhelmPhys = TargetStateModifiers.OverwhelmPhysicalPct(player, shot.SkillStats,
                        shot.WeaponAttack ? shot.WeaponLocal : null, attack: !shot.Spell);
                }
                contactCache.RollsMask |= rollBit;
            }
            var damageRoll = cachedBaseRoll.Against(target, at);
            damageRoll = WithAilmentDoubleDamage(damageRoll, Player.Id, target, at, player);
            bool cannotSuppress = TargetStateModifiers.CannotSuppressSpell(target, at, Player.Id, player, shot.SkillStats);
            bool? suppressed = CaptureMonsterSuppressionRoll(target, shot.Spell, cannotSuppress, random, ref damageRoll);
            long criticalDoubleDamage = contactCache.CriticalDoubleDamage;
            var rolled = WithConditionalSupportDamageLocked(Player, shot.SkillStats, !shot.Spell, target,
                GameEvents.WithOutgoingDamageCached(ref contactCache.OutgoingDamage, Player, player, target,
                    damageRoll.RollBeforeCritical(packet, random, criticalDoubleDamage, out var lightningLuck)), at,
                immolateResolved: immolateResolved, controlledBlaze: shot.Ignite.ControlledBlaze);
            var hallowingFlame = (ownHit || shot.MirageAttacker.HasValue) && !shot.Spell && (shot.WeaponAttack || SkillsFor(Player).IsAttack(shot.Effect))
                ? AddHallowingFlameDamageLocked(Player, target, ref rolled, at, actor: shot.MirageAttacker) : null;
            var bleed = shot.Bleed;
            if (!shot.Spell && (bleed.Max > 0 || bleed.CriticalMax > 0))
            {
                double bleedMore = ConditionalSupportMore(shot.SkillStats, attack: true,
                    chilled: target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at) > 0, lowLife: false,
                    fullLife: shot.SkillStats.GetValueOrDefault(Stat.SupportDamageWhileOnFullLifePlusPctFinal) != 0
                        && AttackSupportOnFullLife(Player), lifetap: false);
                if (bleedMore != 1) bleed = bleed.ScaleDamage(bleedMore);
            }
            if (exertedAttack && shot.CriticalRoll?.MirageWarcryExerted != true)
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
            bool arrowContact = shot.WeaponAttack && shot.WeaponClass == "Bow" && !contact.IsArea;
            long forkingArrowCrit = arrowContact && contact.ForksAtTarget
                ? player.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctForForkingArrows) : 0;
            chance = TargetStateCriticalChance(Player, target, chance, player, shot.SkillStats, shot.Spell, includeFullLifeIncrease: true,
                at: at, targetId: contact.Target.Id, melee: false, extraIncreased: forkingArrowCrit);
            bool PiercesThisTarget() => !contact.IsArea && contact.PiercesTarget;
            if (player.GetValueOrDefault(Stat.PiercingProjectilesCriticalStrikeChancePlusPct) is int pierceCrit and not 0
                && PiercesThisTarget())
                chance = (int)Math.Clamp((long)Math.Round(chance * Math.Max(0, 1 + pierceCrit / 100.0)), 0, 10000);
            int criticalMultiplier = formCrit?.MultiplierPlus is int bonus and not 0
                ? ActorScale.Saturate((long)shot.CriticalMultiplier + bonus) : shot.CriticalMultiplier;
            criticalMultiplier = ArrowContactCriticalMultiplier(contact, arrowContact, player, criticalMultiplier);
            // Base chance/multiplier belong to release; conditional owner state is read at this contact.
            var weaponLocal = shot.WeaponAttack ? shot.WeaponLocal : null;
            bool twiceCritical = false;
            bool critical = CanCritTarget(target, player, at)
                && RollCriticalStrikeCore(Player, WeaponCriticalChanceOverride(chance, weaponLocal), out twiceCritical,
                    shot.SkillStats, attack: !shot.Spell, spell: shot.Spell, shot.CriticalRoll, player,
                    forced: false, random: null, shot.FinalSpellRepeat)
                && (shot.Spell || EvasionEntropy.ConfirmsCritical(hitChance, Player.AttackAccuracyRandom));
            rolled = damageRoll.CompleteCriticalMultiplier(rolled, random, critical, criticalDoubleDamage, lightningLuck);
            int sourceMultiplier = CriticalMultiplierWithWeapon(criticalMultiplier, target, weaponLocal);
            int multiplier = CriticalMultiplierOn(target, sourceMultiplier, shot.TargetCritical, at, shot.NoExtraCriticalDamage, Player);
            bool canBenefitResonance = !shot.FromTrapOrMine && (shot.ActualCaster is null || shot.Mirage);
            bool canGainResonance = canBenefitResonance && !shot.Mirage;
            double unholyMultiplier = 1, elementalMultiplier = 1;
            var resonance = canBenefitResonance
                ? WithResonanceHitLocked(Player, shot.SkillStats, rolled, shot.ResistanceMods, shot.Penetration.ResolveTarget(targetBlinded), at, out unholyMultiplier, out elementalMultiplier)
                : (Packet: rolled, Mods: shot.ResistanceMods, Penetration: shot.Penetration.ResolveTarget(targetBlinded),
                    UnholyDamageMultiplier: 1d, ElementalDamageMultiplier: 1d);
            var ignite = shot.Ignite;
            double igniteResonance = elementalMultiplier * unholyMultiplier;
            if (igniteResonance != 1 && (ignite.Max > 0 || ignite.CriticalMax > 0))
                ignite = ignite.ScaleDamage(igniteResonance);
            if (unholyMultiplier != 1 && (bleed.Max > 0 || bleed.CriticalMax > 0))
                bleed = bleed.ScaleDamage(unholyMultiplier);
            rolled = HitRollModifiers.ApplyStrikeDamage(resonance.Packet, critical, player);
            bool projectileAttack = !shot.Spell
                && (shot.ProjectileAttack ?? (shot.Effect < 0 || SkillsFor(Player).IsProjectile(shot.Effect)));
            bool kineticism = projectileAttack && player.GetValueOrDefault(Stat.KeystoneBarbedTips) != 0;
            int additionalTaken = projectileAttack ? EnsnaredProjectileAttackTaken(target, at) : 0;
            if (shot.Spell || projectileAttack)
                additionalTaken = ActorScale.Saturate((long)additionalTaken
                    + ProjectileCurseStat(target, Stat.ProjectileDamageTakenPlusPct, at));
            bool playerAilmentOwned = ownHit || !shot.Mirage && (shot.FromTrapOrMine || shot.FromTotem);
            int witheredElemental = ownHit ? WitheredElementalHitTaken(target, Player.Id, at, player)
                : shot.MirageAttacker is uint warrior ? WitheredElementalHitTaken(target, warrior, at, player) : 0;
            int overwhelmPhys = contactCache.OverwhelmPhys;
            var (damage, _, mitigated, takenRules) = ResolveMonsterHitWithTaken(target, rolled, critical, !shot.Spell, at, resonance.Mods,
                PenetrationAgainst(Player, contact.Target.Id, at, resonance.Penetration),
                damageRoll.InvertsResistance(random, shot.SkillResistanceInversionChance),
                random, trapOrMine: shot.FromTrapOrMine, additionalTakenPct: additionalTaken,
                additionalElementalTakenPct: witheredElemental, spell: null,
                overwhelmPhysicalReduction: overwhelmPhys, cannotSuppress: cannotSuppress,
                weaponResistance: null, out var takenResolved, suppressed: suppressed);
            if (critical) damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(multiplier, twiceCritical));
            if (!contactCache.HasCull)
            {
                bool bowAttack = shot.WeaponAttack && shot.DirectAttackContact && shot.WeaponClass == "Bow";
                AttackHand? cullHand = shot.WeaponAttack ? (shot.OffHandWeapon ? AttackHand.Off : AttackHand.Main) : null;
                contactCache.CullNormal = Cull.Of(player, shot.SkillStats, false, shot.Spell, weaponHit: !shot.Spell, bowAttack: bowAttack)
                    .WithWeapon(weaponLocal).WithHand(player, cullHand);
                contactCache.CullCrit = Cull.Of(player, shot.SkillStats, true, shot.Spell, weaponHit: !shot.Spell, bowAttack: bowAttack)
                    .WithWeapon(weaponLocal).WithHand(player, cullHand);
                contactCache.HasCull = true;
            }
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
                        MonsterHitChaosDamage(target, mitigated, shot.Spell, at, damage, takenRules), at,
                        allyAt: owned ? RoundCell(contact.Projectile.Use.Origin) : null, bypassesShell: shot.BypassesSomaticShell,
                        cannotKill: (critical ? contactCache.CullCrit : contactCache.CullNormal).PreventsKill(target, at),
                        byMinion: owned, byTotem: shot.FromTotem, skillStats: shot.SkillStats,
                        onAccepted: hallowingFlame is null ? null
                            : () => ConsumeHallowingFlameLocked(Player, target, hallowingFlame, at));
                }
                return ProjectileHitResult.Blocked;
            }
            int directDamage = damage;
            double arctic = MonsterArcticArmourFactor(target, ProjectileWorldTime(Player));
            int chaosDamage = MonsterHitChaosDamage(target, mitigated, shot.Spell, at, damage, takenRules);
            bool immune = target.Invulnerable;
            DamagePacket? taken = null;
            bool canTotemLeech = shot.FromTotem && !immune && directDamage > 0
                && shot.SkillStats.GetValueOrDefault(Stat.DamageCannotBeReflectedOrLeechIfUsedByOtherObject) == 0;
            double totemPhysicalLeech = canTotemLeech
                ? TotemPhysicalAttackLeechRate(target, mitigated, !shot.Spell, at, takenRules, player) : 0;
            if (shot.FromMine)
                LeechPlacedMineHitLocked(Player, target, mitigated, shot.Spell, MonsterArcticInt(damage, arctic), at, player, critical,
                    contact.Target.Id, takenRules);
            else if (canTotemLeech)
                taken = takenResolved;
            else if (!shot.FromTrapOrMine && !shot.FromTotem)
            {
                taken = takenResolved;
                if (!contactCache.HasClawLeech)
                {
                    contactCache.ClawLeech = MasteryMechanics.WithClawHandGain(shot.Leech, player, shot.WeaponClass, shot.WeaponLocal, shot.OffHandWeapon);
                    contactCache.HasClawLeech = true;
                }
                LeechOnHitTargetLocked(Player, target, MonsterArcticPacket(taken, arctic), MonsterArcticInt(damage, arctic),
                    contactCache.ClawLeech, contact.Target.Id, critical);
            }
            ulong impaleToken = 0;
            bool impaledBeforeBowHit = shot.WeaponAttack && !shot.Spell && shot.WeaponClass == "Bow"
                && target.Impale.LiveStacks(at) > 0;
            if (!immune)
            {
                var rules = shot.ImpaleFor(critical);
                long impaleMultiplier = shot.NoExtraCriticalDamage ? sourceMultiplier
                    : sourceMultiplier + shot.TargetCritical.Against(target, at, Player);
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
            // Before the hit is applied: its stun can give it Culling Strike, and it aggravates only the bleeding that was there.
            var projStun = OwnerStun(Player, shot.Effect, target, MonsterArcticInt(damage, arctic), mitigated, melee: false, shot.Spell, critical, player, shot.SkillStats,
                localStunReduction: shot.LocalStunThresholdReduction, weaponClass: shot.WeaponClass);
            // Not the player's stun: none of their on-stun gains, bleed aggravation or chill.
            if (shot.ActualCaster is not null || shot.FromTrapOrMine || shot.FromTotem || shot.Mirage)
                projStun = projStun.NotThePlayers();
            var cull = critical ? contactCache.CullCrit : contactCache.CullNormal;
            if ((ownHit || shot.FromTotem || shot.FromTrapOrMine || shot.MirageAttacker.HasValue) && !immune)
                cull = StunCullsLocked(ref projStun, cull, target, player, shot.SkillStats, at, contact.Projectile.ReactionRandomSource);
            var hit = ApplyMonsterHitCoreLocked(Player, target, damage, rampageSource: null, playerStats: player,
                allyAt: shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage ? null : ((int)contact.Projectile.Use.Origin.X, (int)contact.Projectile.Use.Origin.Y),
                cull: cull, cullPlayer: null, chaosDamage: chaosDamage,
                bypassesShell: shot.BypassesSomaticShell, ownHit: ownHit && !immune, critical: critical,
                onAccepted: hallowingFlame is null ? null : () => ConsumeHallowingFlameLocked(Player, target, hallowingFlame, at),
                breakdown: taken ?? mitigated, impaleBonus: damage - directDamage,
                partOrigin: RoundCell(contact.Projectile.Use.Origin), byTotem: shot.FromTotem);
            if (hit is null) return ProjectileHitResult.Miss;
            if (ownHit && !immune && target.Hostile && contact is { IsArea: true, Stage: "volcanic-fissure" })
                shot.CrystalfallContact?.Invoke(target, at);
            ApplyFlameWallBurn(contact, target, Player.Area);
            if (shot.FromTotem && !immune)
            {
                LeechFromTotemHitLocked(Player, target, MonsterArcticInt(directDamage, arctic), at, player, critical, totemPhysicalLeech,
                    SkillsFor(Player).EffectId(shot.Effect));
                if (!shot.Spell && target.Hostile && !target.EntranceGrace
                    && shot.SkillStats.GetValueOrDefault(Stat.BaseLifeGainPerTarget) is > 0 and var gain
                    && FindTotemById(Player, contact.Projectile.Use.Emitter.Id) is { } source && source.Alive(at))
                    source.Life = (uint)Math.Min(source.MaxLife, (long)source.Life + gain);
                if (canTotemLeech && taken is { } totemTaken)
                    GrantTotemSelfLeechLocked(Player, FindTotemById(Player, contact.Projectile.Use.Emitter.Id),
                        target, MonsterArcticPacket(totemTaken, arctic), MonsterArcticInt(directDamage, arctic),
                        lifeBefore, critical, shot.Leech, at);
            }
            if (!immune) steel?.Targets.Add(contact.Target);
            if (canGainResonance && !immune && (hit.Value.Life < lifeBefore || MonsterEnergyShieldOf(target).Current < shieldBefore))
                RecordResonanceHitLocked(Player, target, shot.SkillStats, rolled, at);
            if (!immune && shot.SomaticApplications is not null)
                ApplySomaticShell(contact, target, shot, player, targetSurvived: hit.Value.Life > 0);
            if (ownHit) Player.RecentEvents.RecordCriticalOutcome(at, critical);
            if (ElementalOverloadCritLocked(Player, shot.SourceSkill, null, player, critical) is { } eoBuff)
                Packet(eoBuff, $"elemental overload on skill 0x{shot.SourceSkill:x4}");
            // Cruelty: a player projectile's hit grants its skill's buff (a totem's or a monster's never does).
            if (ownHit && target.Hostile)
                CrueltyOnHitLocked(Player, shot.SourceSkill, MonsterArcticInt(damage, arctic), lifeBefore, target.MaxLife, shot.SkillStats, at);
            if (!shot.Spell) ReleaseCriticalTrigger(Player, this, shot.CriticalTrigger, critical, target.Hostile,
                target.Walk.Position(at), at);
            else if (!shot.FromTrapOrMine)
                ArcaneSurgeOnSpellHitLocked(Player, player, target);
            if (shot.KineticFluxDriver is { } driver && ownHit && !immune && target.Hostile
                && (critical || hit.Value.Life == 0))
                TriggerKineticFluxLocked(Player, this, shot.SourceSkill, driver, critical, hit.Value.Life == 0,
                    target.Walk.Position(at), at);
            KillLootSupport.Read(shot.SkillStats).Record(target);
            // Soul Ascension: this player hit on a rare or unique enemy eats a soul (its own cooldown).
            if (ownHit) SoulEaterHit(Player, target);
            if (ownHit && !immune && shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage && target.Hostile)
            {
                TriggerGloveEnchantsOnHitLocked(Player, target, attack: !shot.Spell, critical, at);
                TriggerItemElementalOnHitLocked(Player, target, attack: !shot.Spell, critical, at, targetFrozen, melee: false, impaledBeforeBowHit);
            }
            if (shot.WeaponAttack && shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage && target.Hostile)
            {
                if (ownHit && !immune && WeaponIdentity.CountsAs(shot.WeaponClass, shot.WeaponLocal, "Claw"))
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
            if (!immune && target.Hostile && contact.Projectile.Use.Emitter.Id == Player.Id
                && shot.ActualCaster is null && !shot.Spell && !shot.FromTrapOrMine && !shot.FromTotem
                && shot.SkillStats.GetValueOrDefault(Stat.SummonSacredWispsOnHit) > 0)
                SacredWispsOnHit(shot);
            if (!immune && shot.SourceSkill == 0 && shot.WeaponAttack && shot.ActualCaster is null && !shot.FromTrapOrMine)
                CaptureEquippedHitExplosionLocked(target, player);
            if (!immune && hit.Value.Life == 0 && !shot.Spell && shot.ActualCaster is null
                && !shot.FromTrapOrMine && !shot.FromTotem && !shot.Mirage
                && (shot.WeaponAttack || SkillsFor(Player).IsAttack(shot.Effect)))
                CaptureAttackKillEffectsLocked(target, player, wand: shot.WeaponClass == "Wand");
            if (ownHit && !immune && target.Hostile)
            {
                bool secondary = (contact.IsArea ? shot.SpiderArea?.Secondary : shot.Spider?.Secondary) ?? shot.Secondary;
                bool isProjectileHit = !contact.IsArea || shot.ProjectileAttack == true;
                ApplyMonsterReflectToPlayerLocked(Player, contact.Target.Id, target, MonsterArcticPacket(taken!, arctic),
                    MonsterArcticInt(directDamage, arctic), critical, at, player,
                    shot.SkillStats, spell: shot.Spell, secondary: secondary, projectile: isProjectileHit);
                if (!shot.Spell && (shot.WeaponAttack || SkillsFor(Player).IsAttack(shot.Effect)))
                    ReflectAttackSelfHitLocked(Player, player, at, shot.SkillStats, critical, monster: target, projectile: isProjectileHit);
            }
            bool froze = false;
            int ignitedBleedChance = IgnitedBleedChance(target, at, shot.WeaponLocal);
            bool preCursed = target.HasCurses && target.Curses.HasActive(at);
            string who = shot.FromTotem ? CombatActors.Totem
                : shot.FromMine ? CombatActors.Mine
                : shot.FromTrapOrMine ? CombatActors.Trap
                : CombatActors.Self;
            if (!immune)
            {
                var emitterTotem = shot.FromTotem
                    ? Player.Totems.All.FirstOrDefault(t => t.Id == contact.Projectile.Use.Emitter.Id)
                    : null;
                var poison = shot.FromTrapOrMine ? shot.Poison with
                {
                    PlacedChance = ActorScale.Saturate((long)player.GetValueOrDefault(Stat.TrapsAndMinesPctChanceToPoison)
                        + (shot.SkillStats?.GetValueOrDefault(Stat.TrapsAndMinesPctChanceToPoison) ?? 0)),
                } : shot.Poison;
                if (unholyMultiplier != 1 && (poison.Max > 0 || poison.CriticalMax > 0))
                    poison = poison.ScaleDamage(unholyMultiplier);
                if (!contactCache.HasWeaponFlags)
                {
                    contactCache.CloseRangeBowKnockbackStat = !shot.Spell && shot.WeaponClass == "Bow"
                        && (player.GetValueOrDefault(Stat.UniqueChinSolCloseRangeKnockback) != 0
                            || weaponLocal?.GetValueOrDefault(Stat.UniqueChinSolCloseRangeKnockback) > 0);
                    contactCache.WeaponAllDamageChills = MasteryMechanics.WeaponAllDamageCanChill(player, shot.SkillStats, shot.Spell, shot.WeaponClass, weaponLocal);
                    contactCache.WeaponWitherChance = weaponLocal?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0;
                    contactCache.AilmentSkillStats = WithWeaponHandDebuffStats(shot.SkillStats, player, weaponLocal, offHand: shot.OffHandWeapon, weaponClass: shot.WeaponClass);
                    contactCache.WeaponHandBlind = WithWeaponHandBlind(shot.Blind, player, shot.SkillStats, shot.OffHandWeapon);
                    contactCache.AttackGains = AttackAilmentGains.Capture(player, shot.ActualCaster is null && !shot.Spell);
                    contactCache.HasWeaponFlags = true;
                }
                HitAilmentContext? cachedAilmentCtx = null;
                if (playerAilmentOwned && !shot.FromTotem && !shot.FromTrapOrMine && shot.ActualCaster is null && projectileFreezeChance == 0)
                {
                    var ailSkill = contactCache.AilmentSkillStats;
                    double ailmentArea = AilmentArea(key => player.GetValueOrDefault(key),
                        key => ailSkill?.GetValueOrDefault(key) ?? 0, shot.Spell);
                    var galvanic = Player.ProjectileRuntime?.GalvanicShockBonus() ?? default;
                    int fxRev = EffectRules.Revision;
                    int fxConfigureVer = EffectRules.PlayerConfigureVersion(Player);
                    long combatRev = GameEvents.Combat.Revision;
                    int monstersVer = Player.Area.MonstersVersion;
                    var inv = ItemsOf(Player);
                    bool corruptingFeverActive = CorruptingFevers.TryGetValue(Player, out var cf) && cf.Active;
                    if (contactCache.AilmentContext is null
                        || contactCache.AilmentContextArea != ailmentArea
                        || contactCache.AilmentGalvanicChance != galvanic.Chance
                        || contactCache.AilmentGalvanicDuration != galvanic.Duration
                        || contactCache.AilmentEffectRulesRev != fxRev
                        || contactCache.AilmentEffectConfigureVer != fxConfigureVer
                        || contactCache.AilmentCombatEventsRev != combatRev
                        || contactCache.AilmentMonstersVersion != monstersVer
                        || contactCache.AilmentGemContent != inv.GemContent
                        || contactCache.AilmentItemChanges != inv.Changes
                        || contactCache.AilmentCorruptingFever != corruptingFeverActive)
                    {
                        contactCache.AilmentContext = BuildHitAilmentContext(Player, player, shot.SkillStats, ailSkill,
                            contactCache.WeaponHandBlind, contactCache.WeaponWitherChance, shot.Spell, shot.SourceSkill,
                            ailmentArea, contactCache.WeaponAllDamageChills, extraShockChance: 0, effectId: shotEffectId);
                        contactCache.AilmentContextArea = ailmentArea;
                        contactCache.AilmentGalvanicChance = galvanic.Chance;
                        contactCache.AilmentGalvanicDuration = galvanic.Duration;
                        contactCache.AilmentEffectRulesRev = fxRev;
                        contactCache.AilmentEffectConfigureVer = fxConfigureVer;
                        contactCache.AilmentCombatEventsRev = combatRev;
                        contactCache.AilmentMonstersVersion = monstersVer;
                        contactCache.AilmentGemContent = inv.GemContent;
                        contactCache.AilmentItemChanges = inv.Changes;
                        contactCache.AilmentCorruptingFever = corruptingFeverActive;
                    }
                    cachedAilmentCtx = (HitAilmentContext?)contactCache.AilmentContext;
                }
                froze = AilmentsOnHitLocked(Player, contact.Target.Id, target, mitigated, shot.Spell, critical, multiplier, player,
                    contactCache.AilmentSkillStats,
                    at, contact.Projectile.ReactionRandomSource, poison: poison,
                    sourceSkill: shot.SourceSkill, poisonSkill: shot.PoisonSkill,
                    blind: contactCache.WeaponHandBlind,
                    playerHit: !shot.FromTotem,
                    attackGains: contactCache.AttackGains,
                    hitOrigin: emitterTotem?.At, sourceTotem: emitterTotem,
                    attackerSize: emitterTotem?.BodySize ?? LivingCollision.PlayerSize,
                    attackerHasReversedStat: emitterTotem is null, projectileDamage: true, projectileFreezeChance: projectileFreezeChance,
                    areaHit: contact.IsArea, sourceEffect: shot.Effect, ownHit: ownHit, playerAilmentOwned: playerAilmentOwned,
                    targetLowLifeBeforeHit: targetLowLife, kineticismKnockback: kineticism,
                    decay: shot.FromTotem ? new(DecayActor.Totem, contact.Projectile.Use.Emitter.Id)
                        : shot.FromTrapOrMine ? new(shot.FromMine ? DecayActor.Mine : DecayActor.Trap) : default,
                    witherAttacker: shot.MirageAttacker,
                    weaponWitherChance: (contact.IsArea ? shot.SpiderArea?.Secondary : shot.Spider?.Secondary)
                        ?? shot.Secondary ? 0 : contactCache.WeaponWitherChance,
                    closeRangeBowKnockback: ownHit && contactCache.CloseRangeBowKnockbackStat && InCloseRange(Player, target, at),
                    weaponAllDamageChills: contactCache.WeaponAllDamageChills,
                    who: who,
                    context: cachedAilmentCtx);
                if (!shot.FromTotem)
                    MasteryMechanics.OnHitChargeBuffsLocked(Player, player, shot.SkillStats, target, shot.Spell, !shot.Spell, at,
                        contact.Projectile.ReactionRandomSource, personalBuffs: ownHit);
                if (ownHit && !shot.Spell && shot.ActualCaster is null && !shot.FromTrapOrMine && !shot.Mirage
                    && shot.SkillStats?.GetValueOrDefault(Stat.FortifyOnHitCloseRange) is not (null or 0)
                    && InCloseRange(Player, target, at)
                    && FortificationOnHitLocked(Player, target, damage, melee: false, player, shot.SkillStats,
                        contact.Projectile.ReactionRandomSource, movement: false, extraFortifyMs: 0, forceFortify: true))
                    AfterFortificationGainLocked(Player, player);
                if ((ownHit || shot.Mirage) && !shot.Spell && shot.CriticalRoll?.CorruptingCryExerts is not null)
                    ApplyCorruptingCryExertionLocked(Player, shot.CriticalRoll, contact.Target.Id, target, at);
                if (critical && shot.DirectAttackContact && ownHit)
                    TryDeathmarkedLocked(Player, target, at, player);
            }
            else HitLandedLocked(Player, target, critical, shot.Spell, shot.SkillStats, who, shot.SourceSkill,
                at: at, damage: mitigated, playerStats: player, monsterId: contact.Target.Id,
                enemyWasFullLife: MonsterLifeIsFull(target, lifeBefore));
            if (!immune && hit.Value.Life > 0 && shot.EssenceDrain is { } drain)
                EssenceDrainOnHitLocked(contact.Target.Id, target, ShotEssenceDrain(shot, drain), at);
            if (!immune && hit.Value.Life > 0)
            {
                if (shot.TrarthusBurn is { } burn)
                    ApplyTrarthusBurn(Player, contact.Target.Id, target, burn, at);
                if (shot.ConflagrationBurn is { } conflagration)
                    ApplyConflagrationBurn(Player, contact.Target.Id, target, conflagration, at);
            }
            int MaimStat(uint key) => ActorScale.Saturate((long)player.GetValueOrDefault(key) + (shot.SkillStats?.GetValueOrDefault(key) ?? 0));
            bool strongMaim = !immune && hit.Value.Life > 0 && !shot.Spell && shot.MaimMovementSlowPct > 30;
            if (strongMaim && TryMaimOnHitLocked(target, kineticism ? 100 : shot.MaimChance, 0, at,
                contact.Projectile.ReactionRandomSource, MaimStat))
            {
                // VaalRainOfArrows already scaled MaimMovementSlowPct by MaimEffectPlusPct.
                var maims = StrongMaims.GetOrCreateValue(target);
                maims.ForgetEnded(at);
                maims.Add(at, at + MaimSeconds / target.RecipientDebuffRate, shot.MaimMovementSlowPct);
            }
            int maimChance = strongMaim ? 0 : kineticism ? 100 : shot.MaimChance;
            if (!immune && hit.Value.Life > 0 && !shot.Spell && maimChance > 0)
                TryMaimOnHitLocked(target, maimChance, 0, at, contact.Projectile.ReactionRandomSource, MaimStat);
            if (!immune && ignite.CanIgnite(rolled))
                IgniteOnHitLocked(this, contact.Target.Id, target, ignite, critical, at,
                    playerIgnite: shot.ActualCaster is null,
                    attackGains: AttackAilmentGains.Capture(player, shot.ActualCaster is null && !shot.Spell),
                    ownIgnite: ownHit, playerStats: player, skillStats: shot.SkillStats, cursedBeforeHit: preCursed,
                    ailmentOwned: playerAilmentOwned);
            bool physicalBleedHit = rolled[DamageType.Physical].Max > 0;
            if (!immune && !target.Ailments.Shattered && (physicalBleedHit
                    || !shot.Spell && (CanAggravateBleed(bleed, target, at, attackHit: shot.DirectAttackContact)
                        || shotExertWarcries > 0 && MasteryMechanics.ExertedAggravateChance(player, shot.SkillStats) > 0)))
                BleedOnHitLocked(this, contact.Target.Id, target,
                    ApplyPiercingArrowBleedChance(bleed, player, shot.WeaponAttack && shot.WeaponClass == "Bow" && PiercesThisTarget()),
                    critical, at,
                    BleedReflected(shot.ActualCaster is null ? player : CharacterPlayerStats(Player)), playerAilmentOwned,
                    playerStats: player, skillStats: shot.SkillStats, cursedBeforeHit: preCursed, physicalHit: physicalBleedHit,
                    attackHit: shot.DirectAttackContact, exerted: shotExertWarcries > 0, ownHit: ownHit, impaleToken: impaleToken,
                    ignitedBleedChance: ignitedBleedChance, spreadOwner: Player);
            if (shot.ActualCaster is null)
                RageOnHitWithWeaponLocked(Player, attack: !shot.Spell, melee: false, critical,
                    shot.FromTrapOrMine || shot.FromTotem ? null : shot.WeaponClass, shot.SkillStats,
                    contact.Projectile.ReactionRandomSource, player,
                    target: !shot.FromTrapOrMine && !shot.FromTotem ? target : null);
            if (ownHit)
                ChargesOnHit(Player, target, critical, shot.Spell, shot.Effect, shot.Level, shot.Quality, melee: false,
                    primary: shot.FirstHit?.Claim() ?? true, skillStats: shot.SkillStats);
            else if (shot.FromTotem && critical && !immune && target.Hostile)
                ChargesOf(Player).Enqueue(new ChargeEvent.TotemCritical());
            if (shot.ActualCaster is null && !shot.FromTotem && !shot.FromTrapOrMine
                && shot.Trauma is { Gained: false } trauma && shot.TraumaSource is { } traumaSource)
                TryGainTraumaLocked(Player, this, traumaSource, trauma, at, "Trauma");
            if (ownHit)
            {
                var priorStun = projStun.OnStunDuration;
                bool twoHandedMeleeStun = !immune && shot.WeaponAttack && target.Hostile && IsTwoHandMeleeClass(shot.WeaponClass);
                projStun = projStun with
                {
                    OnStunDuration = seconds =>
                    {
                        priorStun?.Invoke(seconds);
                        Player.RecentEvents.Record("stunned_an_enemy", at);
                        if (twoHandedMeleeStun) Player.RecentEvents.Record(StatConditions.StunnedWithTwoHandedMeleeWeapon, at);
                    }
                };
            }
            CommitProjectileHit(this, contact, target, hit.Value, damage, shot, critical, projStun,
                shot.ActualCaster is null ? player : null);
            if (hit.Value.Life == 0 && target.Hostile && (shot.FromTrapOrMine || shot.FromTotem) && shot.SkillStats is not null)
                ReleasePlacedAnnihilationLocked(Player, contact.Target.Id, target, shot.Effect, shot.SkillStats, player, at);
            if (froze && ownHit && target.Hostile && shot.FreezingBowTrigger is { } freezingBow)
                ReleaseFreezingBowTriggerLocked(Player, this, freezingBow, target.Walk.Position(at), at);
            if (ownHit && critical && player.GetValueOrDefault(FlaskGrounds.ProfaneChanceStat) > 0
                && FlaskGrounds.ProfaneChance(key => player.GetValueOrDefault(key)) > 0)
            {
                var impact = target.Walk.Position(at);
                Enqueue(() => MaybeCreateProfaneGround(Player, impact));
            }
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
            if (valid && value.Kind == ProjectileEventKind.Spawn && p.Use.Payload is ObjectProjectileOffense { OnSpawn: { } spawned })
                spawned(p);
            if (value.Kind == ProjectileEventKind.End && !valid) breakSegmentOrigin.Remove(p.Id);
            if (p.Use.Payload is ProjectileOffense { CausticTrail: not null } or HostileProjectileOffense { CausticTrail: not null })
                VaalCausticTrailEvent(value, valid);
            if (value.Kind == ProjectileEventKind.Spawn && p.Profile.DirectDamage && !p.ContinuesFlight
                && p.Use.Payload is ProjectileOffense { ScourgePods: > 0 } scourge)
                ScheduleScourgePods(p, scourge);
            if (value.Kind == ProjectileEventKind.Spawn && p.ParentId == 0 && p.Profile.Id == ScourgeMenaceProjectile
                && p.Use.Payload is HostileProjectileOffense { Attack.Effect: MercenaryScourgeMenace } hostileScourge)
                ScheduleMercenaryScourgePods(p, hostileScourge);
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
                if (p.Use.Payload is ObjectProjectileOffense { OnEnd: { } objectEnd }) objectEnd(value);
                LeaveKnifeBlade(value);
                ExplosiveArrowAtEnd(value);
                MercenaryExplosiveArrowAtEnd(value);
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
                if (value.Reason is ProjectileEndReason.Distance or ProjectileEndReason.Terrain
                    && p.Use.Payload is ProjectileOffense { VoidShotArrival: { } arrive })
                    arrive((x, y), value.At / (double)ProjectileRuntime.QuantaPerSecond);
                if (value.Reason == ProjectileEndReason.Returned)
                {
                    if (p.Use.Payload is ProjectileOffense { VenomGyre: { } caught }) CatchVenomGyre(p.Use, caught);
                    if (p.Use.Payload is ObjectProjectileOffense { OnReturn: { } objectReturn }) objectReturn(p);
                }
                if (value.Reason == ProjectileEndReason.Landing && p.Use.Payload is ObjectProjectileOffense { OnLanding: { } onLanding })
                    onLanding((x, y));
                if (value.Reason == ProjectileEndReason.Returned && p.Use.Payload is HostileProjectileOffense { HostileVenomGyre: not null } hostileBlade)
                    CatchHostileVenomGyre(p.Use, hostileBlade);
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
            if (value.Kind == ProjectileEventKind.End && value.Reason == ProjectileEndReason.Enemy
                && p.Use.Payload is HostileProjectileOffense { Attack.Effect: MercenaryCobraLash } cobra)
                ContinueMercenaryCobra(this, value, cobra, (x, y));
            if (value.Kind == ProjectileEventKind.Area && p.Use.Payload is HostileProjectileOffense mortar
                && (mortar.Attack.Effect == MercenarySplittingSteel
                    || (p.Profile.Lobbed || mortar.Attack.Effect is ExpeditionOrbBurst or MercenaryFireballImpact)
                        && StagedMortar(mortar.Monster, mortar.Attack)))
                ShareStagedProjectile(this, p.Use, mortar, value);
            if (value.Kind == ProjectileEventKind.End && p.Use.Payload is HostileProjectileOffense endShot
                && value.Reason is ProjectileEndReason endReason
                && endReason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Distance
                    or ProjectileEndReason.Lifetime or ProjectileEndReason.Landing)
            {
                if (endShot.OnEndReason is { } onEndReason) Enqueue(() => onEndReason((x, y), endReason));
                else if (endShot.OnEnd is { } onEnd) Enqueue(() => onEnd((x, y)));
                if (endShot.OnStop is { } onStop) Enqueue(() => onStop(value.Position));
            }
            if (value.Kind == ProjectileEventKind.End && p.Use.Payload is HostileProjectileOffense spine
                && UsesBreachBatSpines(spine.Monster.Variety, spine.Attack.Effect)
                && value.Reason is { } reason
                && reason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Landing)
            {
                var area = Player.Area;
                var from = LobbedBurstFrom(Player, value.Position, p.Direction, OwnFlight(p, value.Position));
                Enqueue(() => ImpactBreachBatSpine(Player, area, spine, (x, y), from, reason));
            }
            // Caustic Arrow's caustic ground is placed by CausticGroundOnImpact (CausticGround.cs) using the
            // real multi-piece GroundArt and rig clips; only non-CausticArrow callers use CausticClouds directly.
            if (valid && value.Kind == ProjectileEventKind.Area && value.Stage == MercenaryKineticBlastStage
                && p.Profile.ContactArea is { } cluster && p.Use.Payload is HostileProjectileOffense kineticBlast)
            {
                var area = Player.Area;
                double multiplier = p.DamageMultiplier * cluster.Multiplier;
                RainArt(value.Position, "Metadata/Effects/Spells/cluster_burst/mini.ao", 1, value.Radius);
                Enqueue(() => ShareMercenaryExplosion(Player, area, kineticBlast, value.Projectile, (x, y), value.Radius, multiplier));
            }
            if (valid && value.Kind == ProjectileEventKind.Area && p.Use.Payload is HostileProjectileOffense explosion
                && (explosion.Attack.Effect, value.Stage) is (MercenaryVaalBurningArrow, HostileVaalBurningArrowBlast)
                    or (MercenaryCausticArrow, "caustic-arrow-explosion") or (MercenaryFireball, "fireball-explosion"))
            {
                var area = Player.Area;
                var recipe = explosion.Attack.Effect == MercenaryFireball ? p.Profile.EndArea : p.Profile.ContactArea;
                double multiplier = value.Projectile.DamageMultiplier * (recipe?.Multiplier ?? 1);
                Enqueue(() => ShareMercenaryExplosion(Player, area, explosion, value.Projectile,
                    (x, y), value.Radius, multiplier));
            }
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
            else if (value.Kind == ProjectileEventKind.Redirect && flightRays.TryGetValue(p.Id, out var prevRay))
            {
                double currentSteps = prevRay.StepsAt(p.Position);
                if (p.Phase > 0 && p.ReturnAim is { } destination)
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
                var height = flightRays.TryGetValue(p.Id, out var spawnRay)
                    ? spawnRay.MarkerAt(value.Position)
                    : IsTerrainFollowingProjectile(p)
                        ? ProjectileHeight.Terrain
                        : FlightHeightAt(Height(x, y), presentation);
                Player? viewer = p.Use.Payload is ObjectProjectileOffense
                    ? Player.Area.Delta.ViewerOf(p.Use.Emitter.Id, Player)
                    : null;
                var visual = new Visual(id, height, Player.Area) { SpawnedAt = value.Position, Viewer = viewer };
                visual.Registration = Player.RegisterProjectileObject(id);
                visuals[p.Id] = unremoved[id] = visual;
                if (p.Profile.Lobbed) BeginArc(p, visual);
                CreateFlight(id, () =>
                {
                    // A flight that ended before this snapshot is created only when its stop keeps the object (the impact
                    // clip or stuck arrow then shows where it hit); otherwise a create followed by its removal is a flash.
                    // Nothing below refuses the create, so this is where it commits (see Visual.CreateCommitted).
                    lock (visual.MoveGate)
                    {
                        if (!Active || visual.Ended && !visual.StaysAfterEnd) return null;
                        visual.CreateCommitted = true;
                    }
                    // Created where it was released, not where the simulation has it when this snapshot is taken: an arrow
                    // covers a cell every 3 ms, so the late snapshot put it one to ten cells past the bow (live 2026-10-29).
                    // The first glide starts here too; the visual trails the simulation by the output delay and catches
                    // up at its stop.
                    var at = visual.SpawnedAt;
                    float angle = (float)Math.Atan2(p.Direction.X, -p.Direction.Y);
                    ProjectileArc? arc;
                    ProjectileHeight level;
                    lock (visual.MoveGate)
                    {
                        visual.Orientation = visual.PendingOrientation = angle;
                        (arc, level) = (visual.Arc, visual.Height);
                    }
                    var obj = new ProjectileObject(p.Profile.Id, (int)Math.Round(at.X), (int)Math.Round(at.Y),
                        angle,
                        Team: p.Use.Team == 1 ? (ushort)0 : (ushort)1,
                        Height: (arc is { } curve ? curve.Height(curve.Fraction(p.Distance)) : level).ObjectHeight)
                        { AnimatedObject = flightVisual };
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
                    // Created only now, with the move this create carries: a move built before this rides along, a later
                    // one is queued, and neither is sent twice.
                    byte[][]? moves;
                    lock (visual.MoveGate)
                    {
                        visual.Created = true;
                        moves = Projected(visual);
                    }
                    if (anim is null) return moves;
                    return moves is { Length: > 0 } ? [anim, .. moves] : [anim];
                }, log: null, viewer: viewer);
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
                // The client draws nothing itself for a device's Vaal Power Siphon, and a near contact is simulated before
                // the object is even written: stopped there, only the farthest beam shows. Like the client's own beams of
                // a direct use, it flies on past its target and goes when its move is done. A contact that forks or
                // splits the projectile ends it too, under that reason.
                if (value.Reason is ProjectileEndReason.Enemy or ProjectileEndReason.Fork or ProjectileEndReason.Split
                    && p.Use.Payload is ProjectileOffense device
                    && (device.FromTotem || device.FromTrapOrMine)
                    && SkillsFor(Player).EffectId(device.Effect) == VaalPowerSiphonEffect)
                {
                    // Together: a queued move that saw the flight ended but not flying on would be dropped.
                    lock (end.MoveGate) end.Ended = end.StaysAfterEnd = end.FliesOn = true;
                    // A move still unsent after its own length plus 10 s is given up: too early only cuts one beam short.
                    RemoveAfterGlide(p.Id, end, Runtime.Now + ProjectileRuntime.Time(end.GlideSeconds + 10));
                    return;
                }
                // A lobbed shot's landing is its impact too (the mortar's "end" clip plays where it comes down).
                bool arrowTerrainAttached = false, arrowTerrainBlocked = false;
                if (value.Reason == ProjectileEndReason.Terrain
                    && presentation.TerrainArrowAttachmentChancePercent is int arrowAttachmentChance)
                {
                    arrowTerrainAttached = ArrowTerrainAttachmentRoll(arrowAttachmentChance, p);
                    arrowTerrainBlocked = !arrowTerrainAttached;
                }
                bool stayOnImpact = presentation.StayOnImpact && !arrowTerrainBlocked || arrowTerrainAttached;
                bool stays = (presentation.ImpactClip is not null || stayOnImpact)
                        && (value.Reason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Landing
                            || value.Reason == ProjectileEndReason.Lifetime && p.Profile.EndArea is not null
                                && p.Profile.EndAreaReasons?.Contains(ProjectileEndReason.Lifetime) == true)
                    || presentation.StayAtEndOfRange
                        && value.Reason is ProjectileEndReason.Distance or ProjectileEndReason.Terrain;
                lock (end.MoveGate) (end.StaysAfterEnd, end.Ended) = (stays, true);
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
                        RemoveVisual(end, () =>
                        {
                            if (!Player.UntrackProjectileObject(end.Id, end.Registration)) return null;
                            return end.Created ? [InstanceProtocol.RemoveObject(end.Id)] : null;
                        });
                    });
                }
                else
                {
                    visuals.Remove(p.Id);
                    RemoveVisual(end, () =>
                    {
                        if (!Player.UntrackProjectileObject(end.Id, end.Registration)) return null;
                        return end.Created ? [height.StopAt(end.Id, x, y), InstanceProtocol.RemoveObject(end.Id)] : null;
                    });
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

        // Removes an ended flight's object once its last move is over, counted from when that move was written.
        void RemoveAfterGlide(long projectile, Visual visual, long deadline)
        {
            // A short move still unsent is looked at again after 33 ms at the soonest.
            long at;
            lock (visual.MoveGate)
                at = visual.GlideUnsent ? Runtime.Now + ProjectileRuntime.Time(Math.Max(.033, visual.GlideSeconds))
                    : Math.Max(Runtime.Now, visual.GlideEnds);
            Runtime.Schedule(at, () =>
            {
                bool waits;
                lock (visual.MoveGate)
                    waits = Active && (visual.GlideUnsent ? Runtime.Now < deadline : visual.GlideEnds > Runtime.Now);
                if (waits)
                {
                    RemoveAfterGlide(projectile, visual, deadline);
                    return;
                }
                lock (visual.MoveGate) visual.FliesOn = false;
                visuals.Remove(projectile);
                RemoveVisual(visual, () =>
                {
                    if (!Player.UntrackProjectileObject(visual.Id, visual.Registration)) return null;
                    return visual.Created ? [InstanceProtocol.RemoveObject(visual.Id)] : null;
                });
            });
        }

        internal void Effect(int x, int y, string ao, long? lifetime, double? radius = null, (string Ao, string Bone)? attach = null,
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
            var visual = unremoved[id] = new Visual(id, default, Player.Area);
            bool removed = false;
            visual.Registration = Player.RegisterProjectileObject(id);
            Create(id, () =>
            {
                if (!visual.TryCreate()) return null;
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
                // Not visual.Ended: Invalidate ends the object, and on a closed session this call, made after it by the
                // connection's closing, still has to take the object from the area and its other players.
                if (removed) return;
                removed = true;
                bool made = visual.End();
                if (!Active)
                {
                    RemoveInactive(visual, made);
                    return;
                }
                RemoveVisual(visual, () =>
                {
                    if (!Player.UntrackProjectileObject(id, visual.Registration)) return null;
                    return visual.Created ? [InstanceProtocol.RemoveObject(id)] : null;
                });
            }
            if (attach is not { } child || lifetime is not { } childLifetime) return;
            // The art attached to the effect's bone: the client carries it along with the parent's animation.
            uint childId = Player.TakeObjectId();
            // The official split-arrow art sends kind 0 and mask 3 (the base record of the Animated component), which
            // keeps the parent bone's rotation: the arrow then follows aux_projectile_attach instead of lying flat.
            var childEffect = new EffectObject(x, y, child.Ao)
                { Parent = attachParent != 0 ? attachParent : id, Bone = child.Bone, AttachKind = 0, AttachFlags = 3 };
            var childVisual = unremoved[childId] = new Visual(childId, default, Player.Area);
            childVisual.Registration = Player.RegisterProjectileObject(childId);
            Create(childId, () =>
            {
                if (!childVisual.TryCreate()) return null;
                return InstanceEntities.CreateObject(childId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), childEffect.Blob());
            });
            World(childId, () => childVisual.Created ? InstanceProtocol.EnterWakeZone(childId) : null);
            Runtime.Schedule(Runtime.Now + childLifetime, () =>
            {
                childVisual.End();
                RemoveVisual(childVisual, () =>
                {
                    if (!Player.UntrackProjectileObject(childId, childVisual.Registration)) return null;
                    return childVisual.Created ? [InstanceProtocol.RemoveObject(childId)] : null;
                });
            });
        }

        void UpdateForm(ProjectileEntity p, Visual visual)
        {
            if (PresentationFor(p).SecondFormClip is not { } clip) return;
            World(visual.Id, () =>
            {
                lock (visual.MoveGate)
                    if (visual.Ended || !visual.Created) return null;
                if (p.Form == 0 || visual.SecondFormStarted) return null;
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
                lock (visual.MoveGate) (visual.Arc, visual.Height) = (null, ProjectileHeight.Terrain);
                return;
            }
            int start = p.GroundBounces == 0
                ? FlightHeightAt(startGround, PresentationFor(p)).Marker
                : startGround;
            var arc = new ProjectileArc(p.Distance, p.Remaining, start, endGround, p.Profile.ArcHeight);
            lock (visual.MoveGate) visual.Arc = arc;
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
            lock (visual.MoveGate)
            {
                visual.PendingGlide = GlideRecords(p, visual);
                // Before the create is projected the create carries this move (CreateFlight); after it, one intent at
                // a time carries the latest move.
                if (!visual.Created || visual.GlideQueued) return;
                visual.GlideQueued = true;
            }
            WorldRecords(visual.Id, () =>
            {
                bool dropped, ended, created;
                byte[][]? moves;
                lock (visual.MoveGate)
                {
                    visual.GlideQueued = false;
                    (ended, created) = (visual.Ended, visual.Created);
                    dropped = visual.Ended && !visual.FliesOn || !visual.Created || visual.PendingGlide is null;
                    moves = dropped ? null : Projected(visual);
                }
                if (dropped)
                {
                    Player.Connection.Performance.Count("projectile move dropped");
                    if (ServerTrace.Projectiles && !Quiet(p.Use.Payload))
                        Console.WriteLine($"[gateway] {Player.Connection.Remote} projectile glide dropped object={visual.Id} entity={p.Id}"
                            + $" ended={ended} created={created} position={p.Position} remaining={p.Remaining}");
                }
                return moves;
            });
        }

        // The pending move as it is projected: the next one built stops at the simulated position first.
        byte[][]? Projected(Visual visual)
        {
            lock (visual.MoveGate)
            {
                if (visual.PendingGlide is not null)
                {
                    if (visual.GlideUnsent)
                    {
                        visual.GlideEnds = Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player)))
                            + ProjectileRuntime.Time(visual.GlideSeconds);
                        visual.GlideUnsent = false;
                    }
                    visual.Glided = true;
                    visual.Orientation = visual.PendingOrientation;
                }
                return visual.PendingGlide;
            }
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
                if (flightRays.TryGetValue(p.Id, out var glideRay))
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
            visual.GlideSeconds = duration;
            visual.GlideUnsent = true;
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

    // A newly created session starts at zero, even when the encounter is already in progress.
    internal static ProjectileSession EncounterProjectiles(Player player)
    {
        if (player.ProjectileRuntime is { Active: true } current) return current;
        var session = ProjectilesFor(player);
        session.AdvanceTo(ProjectileRuntime.Time(AreaTime(player)));
        return session;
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
    // change, so the pump cannot read the replacement as past movement.
    public static IDisposable ProjectileMutation(Player player, bool advance = true, string? phase = null) => new ProjectileMutationScope(player, advance, phase);
    // Allocation-free form for the hot per-victim loop; the public entry keeps returning IDisposable for mods.
    internal static ProjectileMutationFastScope ProjectileMutationFast(Player player, bool advance = true) => new(player, advance);
    internal ref struct ProjectileMutationFastScope
    {
        readonly System.Threading.Lock gate;
        public ProjectileMutationFastScope(Player player, bool advance)
        {
            gate = LevelUpdatesFor(player).Gate;
            gate.Enter();
            try
            {
                player.Area.AssertOwner();
                if (advance && !player.Paused && player.ProjectileRuntime is { Active: true } session)
                    session.AdvanceTo(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player))));
                if (ChargeSessions.TryGetValue(player, out var charges)) charges.SettleDegeneration(ResourceEffectsTime(player));
            }
            catch { gate.Exit(); throw; }
        }
        public void Dispose() => gate.Exit();
    }
    public static double ProjectileWorldTime(Player player) => player.ProjectileRuntime is { Active: true } session
        ? session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond : AreaTime(player);

    public sealed class ProjectileMutationScope : IDisposable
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
            catch { Dispose(); throw; }
        }
        public void Dispose() => experience.Exit();
    }
}
