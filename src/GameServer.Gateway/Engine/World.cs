using System.Diagnostics;
using System.Collections.Concurrent;

/// <summary>
/// Execution stages of Path of Exile's native <c>World::Update</c> (<c>0x14218a650</c>):
/// <list type="bullet">
/// <item><see cref="Input"/>: before entity updates</item>
/// <item><see cref="PostEntities"/>: immediately after awake entities, callbacks, and world effects step</item>
/// <item><see cref="Stats"/>: end-of-frame stat resolution (also stepped independently while paused)</item>
/// </list>
/// </summary>
public enum WorldTickStage : byte { Input = 0, PostEntities = 1, Stats = 2 }

/// <summary>One registered synchronous tick callback inside <see cref="World"/>.</summary>
public sealed class WorldTick(string name, WorldTickStage stage, int order, long seq, Action<World> run, int every, object? source)
{
    public string Name { get; } = name;
    public WorldTickStage Stage { get; } = stage;
    public int Order { get; } = order;
    public long Seq { get; } = seq;
    public Action<World> Run { get; } = run;
    public int Every { get; } = Math.Max(1, every);
    public object? Source { get; } = source;
    public double LastMs { get; internal set; }
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>World</c> (<c>0x14218a650</c>, <c>0x14218af20</c>, <c>0x141ec6690</c>,
/// <c>0x141ecbc30</c>, <c>0x141ee61a0</c>).
/// Owns the area's <see cref="EntityManager"/>, 23×23 <see cref="SpatialGrid"/>, <see cref="ProximityTracker"/>,
/// <see cref="EffectManager"/>, <see cref="DelayedCallbackQueue"/>, native tick stages, commands, events, and wire deltas.
/// </summary>
public sealed class World : IHasComponents
{
    public const float FixedDeltaSeconds = 1f / 30f;

    /// <summary>O(1) world-level extension component table.</summary>
    public Components Components { get; } = new();

    /// <summary>The area's seed: the first player's (an area made before anyone came takes theirs then).</summary>
    public ulong Seed { get; internal set; }

    /// <summary>The league this area instance belongs to (set when the area is created for its first player).</summary>
    public LeagueRuntime? League { get; internal set; }

    /// <summary>True while the world simulation is paused (Escape menu / Ultimatum pause, <c>World::IsPaused</c> <c>+0x158</c>).</summary>
    public bool IsPaused { get; set; }

    /// <summary>True while time is frozen (Delirium/Maven pause, <c>World::IsTimeFrozen</c> <c>+0x168</c>).</summary>
    public bool IsTimeFrozen { get; set; }

    /// <summary>Native <c>EntityManager</c> (<c>World + 0xa18</c>): awake &amp; dormant entities + deferred destroy queue.</summary>
    public readonly EntityManager EntityManager = new();

    /// <summary>Native 23×23 tile <see cref="SpatialGrid"/> (<c>World + 0x180</c>).</summary>
    public readonly SpatialGrid SpatialGrid = new();

    /// <summary>Spatial proximity zone tracker backed directly by <see cref="SpatialGrid"/>.</summary>
    public readonly ProximityTracker Proximity;

    /// <summary>Native world-level timed effects (<c>World + 0x90</c>, <c>0x141ee61a0</c>).</summary>
    public readonly EffectManager Effects = new();

    /// <summary>Native world-level delayed callback queue (<c>World + 0xf8</c>, <c>0x141ecbc30</c>).</summary>
    public readonly DelayedCallbackQueue Callbacks;

    /// <summary>Direct hot-path module runtime slots owned by this world (zero ConditionalWeakTable/RuleTable hashing).</summary>
    public object? AiRuntimeSlot;
    public object? AiExecutorSlot;
    public object? OwnedZonesSlot;
    public object? MapGroundStateSlot;
    public object? ContactQueueSlot;
    public object? EncounterRuntimeSlot;
    public object? DamageAurasSlot;
    public object? MarkTargetsSlot;

    /// <summary>Set by <see cref="PositionedComponent.Update(float)"/> during <see cref="Step"/> whenever any awake entity changed grid cell.</summary>
    public bool AnyPositionedMoved;

    /// <summary>Per-monster recovery callback invoked natively inside <see cref="LifeComponent.Update(float)"/> every 0.5 s.</summary>
    public Action<Entity, double, double>? MonsterRecoveryStep;
    public object? MonsterRecoverySource;

    /// <summary>Live <see cref="GroundEffectComponent"/> instances in this world (maintained automatically on init/destroy).</summary>
    public readonly List<GroundEffectComponent> ActiveGroundEffects = [];

    public readonly AreaEvents Events = new();
    public readonly AreaCommands Commands = new();
    public readonly AreaOutput Output = new();

    readonly List<WorldTick> ticks = [];
    WorldTick[]? cachedTicks;
    long tickSeq;

    public int TickCount => ticks.Count;

    public WorldTick AddTick(string name, WorldTickStage stage, Action<World> run, int order = 0, int every = 1, object? source = null)
    {
        var tick = new WorldTick(name, stage, order, tickSeq++, run, every, source);
        ticks.Add(tick);
        ticks.Sort(static (a, b) => a.Stage != b.Stage ? a.Stage.CompareTo(b.Stage)
            : a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Seq.CompareTo(b.Seq));
        cachedTicks = null;
        return tick;
    }

    public bool HasTicksFrom(object source)
    {
        for (int i = 0; i < ticks.Count; i++)
            if (ReferenceEquals(ticks[i].Source, source)) return true;
        return false;
    }

    public int CountTicksFrom(object source)
    {
        int n = 0;
        for (int i = 0; i < ticks.Count; i++)
            if (ReferenceEquals(ticks[i].Source, source)) n++;
        return n;
    }

    public IEnumerable<WorldTick> SlowestTicks(int count) =>
        ticks.OrderByDescending(static t => t.LastMs).Take(count);

    /// <summary>Runs the <see cref="WorldTickStage.Stats"/> stage (also called directly by <see cref="AreaFrames"/> while paused).</summary>
    public void StepStats() => RunStage(WorldTickStage.Stats, WorldTickStage.Stats);

    void RunStage(WorldTickStage from, WorldTickStage to)
    {
        var snap = cachedTicks ??= [.. ticks];
        for (int i = 0; i < snap.Length; i++)
        {
            var tick = snap[i];
            if (tick.Stage < from) continue;
            if (tick.Stage > to) break;
            if (Frame % tick.Every != 0) continue;
            long start = Stopwatch.GetTimestamp();
            tick.Run(this);
            Events.Drain();
            tick.LastMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    /// <summary>The frame's changes to the shared world, written once to every player at its end (<see cref="AreaDelta"/>).</summary>
    public AreaDelta Delta => field ??= new(this);

    /// <summary>The monsters' Life component wire replication (<see cref="AreaLife"/>).</summary>
    public AreaLife Life => field ??= new(this);

    /// <summary>The entities' Stats component wire replication (<see cref="AreaStats"/>).</summary>
    public AreaStats Stats => field ??= new(this);

    /// <summary>The entities' Buffs component wire replication (<see cref="AreaBuffs"/>).</summary>
    public AreaBuffs Buffs => field ??= new(this);

    /// <summary>What the area wrote of its objects, for a client that joins (<see cref="AreaObjectRecords"/>).</summary>
    public AreaObjectRecords Objects => field ??= new(this);

    /// <summary>The area was generated (its monsters and objects placed): once, by its first player.</summary>
    public bool Generated { get; set; }

    /// <summary>The connection generating the area right now, until it has run <c>GameEvents.AreaGenerated</c>.</summary>
    public Player? GeneratedBy { get; set; }

    /// <summary>The area's awake monsters (and players' minions) by object ID; synchronized with <see cref="EntityManager"/>.</summary>
    public MonsterTable Monsters => field ??= new(this);

    /// <summary>Created, untargetable buried monsters waiting to emerge (stored directly in <see cref="EntityManager"/> with <see cref="EntityFlags.Buried"/>).</summary>
    public DormantMonsterTable DormantMonsters => field ??= new(this);

    /// <summary>The area's other monsters waiting to emerge, and its emerge watch.</summary>
    public readonly EmergeGround EmergeGround = new();

    /// <summary>Hideout decorations placed in this world (direct field replacing legacy <c>Store&lt;T&gt;</c>).</summary>
    public readonly Dictionary<uint, HideoutCatalog.Doodad> HideoutDoodads = [];

    /// <summary>The monster types the area's clients were told (S→C 0x20 "Id@level").</summary>
    public readonly HashSet<(int Row, byte Level)> MonsterTypes = [];

    /// <summary>Static object type hashes preloaded for this instance.</summary>
    public readonly ConcurrentDictionary<uint, byte> PreloadedObjectTypes = [];

    /// <summary>Active subsets of <see cref="Monsters"/> with running DoTs, recent ignites, or attacker slows.</summary>
    public readonly HashSet<uint> RecentlyIgnitedMonsters = [];
    public readonly HashSet<uint> ActiveIgniteMonsters = [];
    public readonly HashSet<uint> ActiveBleedMonsters = [];
    public readonly HashSet<uint> ActivePoisonMonsters = [];
    public readonly HashSet<uint> ActiveLeechReflectionMonsters = [];
    public readonly Dictionary<uint, SpawnedMonster> ActiveChaosDebuffs = [];
    public readonly Dictionary<uint, SpawnedMonster> ActiveEssenceDrains = [];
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
        || ActiveChaosDebuffs.Count > 0 || ActiveEssenceDrains.Count > 0;

    readonly List<(uint Id, SpawnedMonster Monster)> livingMonsters = [];
    readonly List<(uint Id, SpawnedMonster Monster)> livingSummons = [];
    readonly List<(uint Id, SpawnedMonster Monster)> deadMonsters = [];
    int livingSyncedCount = -1;
    int livingSyncedVersion = -1;
    int deadSyncedCount = -1;
    int deadSyncedVersion = -1;
    int deadSyncedLivingCount = -1;
    public int MonstersVersion;

    readonly ConcurrentQueue<Action<World>> deferred = new();
    [ThreadStatic] static World? stepping;

    long stepT0, stepT1, stepT2, stepT3, stepT4, stepT4b, stepT5, stepT6;
    double previousStepTime;

    public World(ulong seed)
    {
        Seed = seed;
        Proximity = new ProximityTracker(SpatialGrid);
        Callbacks = new DelayedCallbackQueue(EntityManager);
    }

    public IReadOnlyList<(uint Id, SpawnedMonster Monster)> LivingSummons => livingSummons;
    public bool HasDeadMonsters => Monsters.Count > livingMonsters.Count;

    public List<(uint Id, SpawnedMonster Monster)> SyncLivingMonsters()
    {
        int count = EntityManager.MonsterCount;
        int version = MonstersVersion;
        if (count != livingSyncedCount || version != livingSyncedVersion)
        {
            livingMonsters.Clear();
            livingSummons.Clear();
            var span = EntityManager.MonsterEntities();
            for (int i = 0; i < span.Length; i++)
            {
                var e = span[i];
                var m = e.MonsterComp!.Body;
                if (!m.Dead && m.Life > 0)
                {
                    livingMonsters.Add((e.Id, m));
                    if (m.SummonerId is not null) livingSummons.Add((e.Id, m));
                }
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
        }
        if (write < n) livingMonsters.RemoveRange(write, n - write);
        return livingMonsters;
    }

    public List<(uint Id, SpawnedMonster Monster)> SyncDeadMonsters(bool livingAlreadySynced = false)
    {
        if (!livingAlreadySynced) SyncLivingMonsters();
        int count = EntityManager.MonsterCount;
        int livingCount = livingMonsters.Count;
        if (count <= livingCount)
        {
            deadMonsters.Clear();
            deadSyncedCount = count;
            deadSyncedVersion = MonstersVersion;
            deadSyncedLivingCount = livingCount;
            return deadMonsters;
        }
        int version = MonstersVersion;
        if (count != deadSyncedCount || version != deadSyncedVersion || livingCount != deadSyncedLivingCount)
        {
            deadMonsters.Clear();
            var span = EntityManager.MonsterEntities();
            for (int i = 0; i < span.Length; i++)
            {
                var e = span[i];
                var m = e.MonsterComp!.Body;
                if (m.Dead && m.Life == 0) deadMonsters.Add((e.Id, m));
            }
            deadSyncedCount = count;
            deadSyncedVersion = version;
            deadSyncedLivingCount = livingCount;
        }
        return deadMonsters;
    }

    /// <summary>How far a walker may have gone since the movement pass placed it in its cell.</summary>
    public const int WalkSlack = 8;

    public delegate bool MonsterVisitor<TState>(uint id, SpawnedMonster monster, ref TState state);

    /// <summary>Zero-allocation spatial visitor over living monsters whose body may reach within <paramref name="radius"/> of <paramref name="at"/>.</summary>
    public void ForEachMonsterNear<TState>((int X, int Y) at, double radius, ref TState state,
        MonsterVisitor<TState> visit)
    {
        var ctx = new MonsterNearContext<TState>(Monsters, state, visit);
        SpatialGrid.ForEachNear(at, (int)Math.Ceiling(radius) + WalkSlack, SpatialGrid.RankBlockingActor, ref ctx,
            static (in SpatialGrid.SpatialEntry e, ref MonsterNearContext<TState> c) =>
            {
                SpawnedMonster? m = e.Entity as SpawnedMonster;
                if (m is null)
                {
                    if (e.Entity is Entity ent) m = ent.MonsterComp?.Body;
                    else if (e.Entity is not null) return true;
                    if (m is null && !c.Monsters.TryGetValue(e.Id.Value, out m)) return true;
                }
                return c.Visit(e.Id.Value, m, ref c.State);
            });
        state = ctx.State;
    }

    public void ForEachMonsterNear<TState>((double X, double Y) at, double radius, ref TState state,
        MonsterVisitor<TState> visit) =>
        ForEachMonsterNear(((int)Math.Round(at.X), (int)Math.Round(at.Y)), radius + 1, ref state, visit);

    struct MonsterNearContext<TState>(MonsterTable monsters, TState state, MonsterVisitor<TState> visit)
    {
        public readonly MonsterTable Monsters = monsters;
        public TState State = state;
        public readonly MonsterVisitor<TState> Visit = visit;
    }

    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((int X, int Y) at, double radius)
    {
        var result = new List<KeyValuePair<uint, SpawnedMonster>>();
        ForEachMonsterNear(at, radius, ref result, static (uint id, SpawnedMonster m, ref List<KeyValuePair<uint, SpawnedMonster>> dst) =>
        {
            dst.Add(new(id, m));
            return true;
        });
        if (result.Count > 1)
            result.Sort(static (a, b) => a.Key.CompareTo(b.Key));
        return result;
    }

    public IEnumerable<KeyValuePair<uint, SpawnedMonster>> MonstersNear((double X, double Y) at, double radius) =>
        MonstersNear(((int)Math.Round(at.X), (int)Math.Round(at.Y)), radius + 1);

    /// <summary>Zero-allocation spatial lookup of rank-2 ground/area effects occupying <paramref name="cell"/>'s 23×23 tile.</summary>
    public void ForEachGroundAt<TState>((int X, int Y) cell, ref TState state, SpatialGrid.SpatialVisitor<TState> visit) =>
        SpatialGrid.ForEachInTile(SpatialGrid.TileCoord(cell.X), SpatialGrid.TileCoord(cell.Y),
            SpatialGrid.RankNonBlocking, SpatialGrid.RankNonBlocking, ref state, visit);

    /// <summary>Registers a static world-object <see cref="Entity"/> (chest, shrine, portal, door, world item,
    /// area transition, hideout doodad) into <see cref="EntityManager"/> and <see cref="SpatialGrid"/>.</summary>
    public void RegisterWorldObject(uint id, int x, int y, byte rank, string? metadataPath, params Component[] extraComponents)
    {
        void Attach(World w)
        {
            if (w.EntityManager.Exists(id)) return;
            var entity = new Entity(w, id, EntityFlags.IsStaticObject, metadataPath);
            entity.AddComponent(new PositionedComponent(x, y, size: 1, rank));
            entity.AddComponent(new BaseEventsComponent());
            for (int i = 0; i < extraComponents.Length; i++)
                entity.AddComponent(extraComponents[i]);
            w.EntityManager.AddEntity(entity, awake: false);
        }
        if (Owned || !Driven) Attach(this);
        else Defer(Attach);
    }

    /// <summary>Removes a static world-object <see cref="Entity"/> from <see cref="EntityManager"/> and <see cref="SpatialGrid"/>.</summary>
    public void RemoveWorldObject(uint id)
    {
        if (Owned || !Driven) EntityManager.RemoveById(id);
        else Defer(w => w.EntityManager.RemoveById(id));
    }

    /// <summary>Runs <paramref name="work"/> at the start of the world's next frame on its owner thread.</summary>
    public void Defer(Action<World> work) => deferred.Enqueue(work);

    /// <summary>The frame being stepped (the world's frame count).</summary>
    public long Frame { get; private set; }

    /// <summary>The frame's time on the area's Clock, in seconds.</summary>
    public double Time { get; private set; }

    /// <summary>The last step's duration in ms.</summary>
    public double LastStepMs { get; private set; }

    /// <summary>Per-phase timing breakdown for slow-frame diagnostics.</summary>
    public string LastStepParts =>
        $"deferred {Ms(stepT0, stepT1):0}, commands {Ms(stepT1, stepT2):0}, input {Ms(stepT2, stepT3):0}, entities {Ms(stepT3, stepT4):0}, callbacks {Ms(stepT4, stepT4b):0}, effects {Ms(stepT4b, stepT5):0}, systems {Ms(stepT5, stepT6):0}";

    static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    public AreaRandom Random(EntityId id, int stream = 0) => AreaRandom.For(Seed, id, Frame, stream);

    /// <summary>
    /// 1:1 port of Path of Exile's <c>World::Update</c> (<c>0x14218a650</c> → <c>0x14218af20</c>):
    /// deferred work → commands → input → flush pending entity destroys → step awake entities in deterministic ID order
    /// (component ticks + entity effects) → flush pending destroys → delayed callbacks &amp; world effects → systems.
    /// </summary>
    public void Step(long frame, double time)
    {
        var previous = stepping;
        stepping = this;
        long start = Stopwatch.GetTimestamp();
        try
        {
            float dt = frame > 0 && time > previousStepTime ? (float)(time - previousStepTime) : FixedDeltaSeconds;
            previousStepTime = time;
            (Frame, Time) = (frame, time);

            while (deferred.TryDequeue(out var work)) work(this);
            long t1 = Stopwatch.GetTimestamp();

            Commands.Apply(this);
            long t2 = Stopwatch.GetTimestamp();

            RunStage(WorldTickStage.Input, WorldTickStage.Input);
            long t3 = Stopwatch.GetTimestamp();

            // 1. Native EntityManager::FlushPendingDestroy (0x141ec6690)
            EntityManager.FlushPendingDestroy();

            // 2. Native World::UpdateEntity across awake entities in ascending EntityId order (0x14218a650 / 0x14218af20)
            SpatialGrid.BeginPass();
            AnyPositionedMoved = false;
            var awake = EntityManager.AwakeEntities();
            bool paused = IsPaused;
            bool frozen = IsTimeFrozen;
            for (int i = 0; i < awake.Length; i++)
            {
                var entity = awake[i];
                if (entity.IsPendingDestroy) continue;
                float effectiveDt = (!paused || (entity.Flags & EntityFlags.TickWhenPaused) != 0)
                    && (!frozen || (entity.Flags & EntityFlags.TickWhenFrozen) != 0)
                    ? dt
                    : 0f;
                entity.Update(effectiveDt);
            }

            // Flush entities destroyed during component updates (e.g. DiesAfterTime / GroundEffect expiry).
            EntityManager.FlushPendingDestroy();
            long t4 = Stopwatch.GetTimestamp();

            // 3. Native World delayed callbacks (0x141ecbc30) + world timed effects (0x141ee61a0)
            Callbacks.Update(frame);
            long t4b = Stopwatch.GetTimestamp();
            if (!paused && !frozen)
                Effects.Update(dt);
            Events.Drain();
            long t5 = Stopwatch.GetTimestamp();

            // 4. Native post-entity world passes & stats stage
            RunStage(WorldTickStage.PostEntities, WorldTickStage.Stats);
            long t6 = Stopwatch.GetTimestamp();

            (stepT0, stepT1, stepT2, stepT3, stepT4, stepT4b, stepT5, stepT6) = (start, t1, t2, t3, t4, t4b, t5, t6);
        }
        finally
        {
            stepping = previous;
            LastStepMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    public static World? Current => stepping;
    public bool Owned => ReferenceEquals(stepping, this);
    public bool Driven { get; set; }

    public static World? Own(World? world)
    {
        var previous = stepping;
        stepping = world;
        return previous;
    }

    [Conditional("DEBUG")]
    public void AssertOwner()
    {
        if (Driven && !Owned) throw new InvalidOperationException("World state was changed outside its frame.");
    }

    /// <summary>Removes everything <paramref name="source"/> added (module unload at frame boundary).</summary>
    public void Drop(object source)
    {
        if (ticks.RemoveAll(t => ReferenceEquals(t.Source, source)) > 0) cachedTicks = null;
        Events.Drop(source);
        Commands.Drop(source);
        Callbacks.Drop(source);
        Effects.Drop(source);
        Proximity.Drop(source);
        if (ReferenceEquals(MonsterRecoverySource, source))
        {
            MonsterRecoveryStep = null;
            MonsterRecoverySource = null;
        }

        var awake = EntityManager.AwakeEntities();
        for (int i = 0; i < awake.Length; i++)
        {
            var e = awake[i];
            e.Effects.Drop(source);
            e.Buffs?.Drop(source);
            e.Stats?.DropSubscriptions(source);
            if (e.GroundEffect is { } ge && ReferenceEquals(ge.Source, source))
                e.Destroy();
        }
        EntityManager.FlushPendingDestroy();
    }
}
