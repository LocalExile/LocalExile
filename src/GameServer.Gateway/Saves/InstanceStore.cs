using GameServer.Core.Protocol.Instance;

/// <summary>
/// What the Gateway keeps per live area instance across connections: its ground items (issue #5) and monsters (#12). An instance is known by
/// Auth's id and creation time (Auth's ids restart at 1 when it restarts). Kept in memory, so it survives client crashes,
/// logouts and disconnects; it is wiped, like Auth's instance, once no connection has been in it for the lifetime
/// (<c>InstanceRegistry.Lifetime</c>). Agents/docs/protocol/13-items.md §5.
/// </summary>
public sealed class InstanceStore(TimeProvider clock, TimeSpan lifetime)
{
    /// <summary>How long an unentered pre-generated layout stays cached on an empty instance before its grid is released.</summary>
    public static readonly TimeSpan PreparedLayoutLifetime = TimeSpan.FromSeconds(30);

    /// <summary>Default cadence for <see cref="StartIdlePruning"/> so abandoned instances fire
    /// <see cref="InstanceEvents.InstanceClosing"/> without waiting for another connection to enter.</summary>
    public static readonly TimeSpan DefaultPruneInterval = TimeSpan.FromSeconds(15);

    readonly Dictionary<(ulong Id, long Created, string? SoloOwner), InstanceState> _instances = [];
    int _holderCount;

    /// <summary>Current UTC timestamp from this store's clock.</summary>
    public DateTimeOffset Now => clock.GetUtcNow();

    public InstanceState[] Snapshot()
    {
        lock (_instances) return [.. _instances.Values];
    }

    /// <summary>Reads a retained instance without admitting another connection.</summary>
    public InstanceState? Find(ulong id, long created, string? soloOwner = null)
    {
        lock (_instances) return _instances.GetValueOrDefault((id, created, soloOwner?.ToUpperInvariant()));
    }

    /// <summary>Gets or creates the instance state before a connection opens (during a transfer's "Entering" wait),
    /// without claiming a connection slot: a newly created state starts with <see cref="InstanceState.EmptySince"/> set
    /// so it still expires after <c>lifetime</c> if the client never connects.</summary>
    public InstanceState Prepare(ulong id, long created, string? soloOwner = null) => Prepare(id, created, soloOwner, null);

    /// <summary><see cref="Prepare(ulong, long, string?)"/>; a state created here holds <paramref name="holds"/>
    /// (<see cref="InstanceState.Holds"/>) when that one is still kept.</summary>
    public InstanceState Prepare(ulong id, long created, string? soloOwner, InstanceState? holds)
    {
        InstanceState state;
        List<InstanceState>? evicted;
        lock (_instances)
        {
            var now = clock.GetUtcNow();
            evicted = PruneLocked(now);
            var instanceKey = (id, created, soloOwner?.ToUpperInvariant());
            if (!_instances.TryGetValue(instanceKey, out state!))
            {
                var presence = _instances.Where(e => e.Key.Id == id && e.Key.Created == created)
                    .Select(e => e.Value.Presence).FirstOrDefault();
                var held = holds is not null && _instances.ContainsValue(holds) ? holds : null;
                _instances[instanceKey] = state = new InstanceState(presence)
                {
                    EmptySince = now,
                    Holds = held,
                };
                if (held is not null) _holderCount++;
            }
            else
            {
                // A concurrent entrant can prepare or enter the destination before the holding transfer finishes;
                // attach the missing hold once under the store lock without introducing cycles.
                if (state.Holds is null && holds is not null && !ReferenceEquals(holds, state)
                    && _instances.ContainsValue(holds) && !HoldsTransitively(holds, state))
                {
                    state.Holds = holds;
                    _holderCount++;
                }
                if (state.Connections == 0)
                {
                    // Refresh expiry so an empty instance near its lifetime is not pruned between Prepare and Enter.
                    state.EmptySince = now;
                }
            }
        }
        NotifyClosing(evicted);
        return state;
    }

    /// <summary>Releases any cached pre-generated layout on an empty instance (e.g. a transfer abandoned before 0x27).</summary>
    public void ClearPreparedLayoutIfEmpty(ulong id, long created, string? soloOwner = null)
    {
        lock (_instances)
            if (_instances.TryGetValue((id, created, soloOwner?.ToUpperInvariant()), out var state) && state.Connections == 0)
                state.ReleasePreparedLayout();
    }

    static bool HoldsTransitively(InstanceState start, InstanceState target)
    {
        for (var current = start; current is not null; current = current.Holds)
            if (ReferenceEquals(current, target)) return true;
        return false;
    }

    internal bool Remove(ulong id, long created, string? soloOwner = null)
    {
        InstanceState? removed;
        lock (_instances)
        {
            if (_instances.Remove((id, created, soloOwner?.ToUpperInvariant()), out removed) && removed.Holds is not null)
                _holderCount--;
        }
        if (removed is null) return false;
        InstanceEvents.RunInstanceClosing(removed);
        removed.ReleaseForClose();
        return true;
    }

    /// <summary>Prunes expired empty instances immediately and returns how many were evicted, invoking
    /// <see cref="InstanceEvents.InstanceClosing"/> outside the store lock.</summary>
    public int Prune()
    {
        List<InstanceState>? evicted;
        lock (_instances) evicted = PruneLocked(clock.GetUtcNow());
        NotifyClosing(evicted);
        return evicted?.Count ?? 0;
    }

    /// <summary>
    /// Starts a periodic idle prune timer on this store's <see cref="TimeProvider"/> that calls <see cref="Prune"/>
    /// every <paramref name="interval"/> (default <see cref="DefaultPruneInterval"/>) until <paramref name="cancellationToken"/>
    /// is cancelled or the returned handle is disposed.
    /// </summary>
    public IDisposable StartIdlePruning(TimeSpan? interval = null, CancellationToken cancellationToken = default)
    {
        var period = interval ?? DefaultPruneInterval;
        if (period <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), period, "Idle prune interval must be positive.");
        if (cancellationToken.IsCancellationRequested)
            return EmptyDisposable.Instance;
        return new IdlePruner(this, clock, period, cancellationToken);
    }

    /// <summary>A connection enters the instance: its state, a fresh one for a new or expired instance.</summary>
    public InstanceState Enter(ulong id, long created, string? soloOwner = null)
    {
        InstanceState state;
        List<InstanceState>? evicted;
        lock (_instances)
        {
            var now = clock.GetUtcNow();
            evicted = PruneLocked(now);
            // SSF towns may share their social instance, but never their dropped items or other mutable world state.
            var instanceKey = (id, created, soloOwner?.ToUpperInvariant());
            if (!_instances.TryGetValue(instanceKey, out state!))
            {
                // Auth assigns distinct instance IDs to private non-town areas. A shared ID/creation pair is the
                // social boundary; only player presence crosses the per-character world-state boundary in towns.
                var presence = _instances.Where(e => e.Key.Id == id && e.Key.Created == created)
                    .Select(e => e.Value.Presence).FirstOrDefault();
                _instances[instanceKey] = state = new InstanceState(presence);
            }
            state.Connections++;
            state.EmptySince = null;
        }
        NotifyClosing(evicted);
        return state;
    }

    List<InstanceState>? PruneLocked(DateTimeOffset now)
    {
        if (_instances.Count == 0) return null;
        HashSet<InstanceState>? gone = null;
        foreach (var state in _instances.Values)
            if (state.EmptySince is { } t && now - t >= lifetime)
                (gone ??= new(ReferenceEqualityComparer.Instance)).Add(state);
        // An instance held by one that stays, stays too (and then keeps what it holds), as on Auth.
        if (_holderCount > 0 && gone is not null)
        {
            for (bool kept = true; kept && gone.Count > 0;)
            {
                kept = false;
                foreach (var holder in _instances.Values)
                    if (holder.Holds is { } held && !gone.Contains(holder) && gone.Remove(held)) kept = true;
            }
        }
        List<(ulong Id, long Created, string? SoloOwner)>? expiredKeys = null;
        List<InstanceState>? evicted = null;
        foreach (var (key, state) in _instances)
        {
            if (gone is not null && gone.Contains(state))
            {
                (expiredKeys ??= []).Add(key);
                (evicted ??= []).Add(state);
            }
            else if (state.Connections == 0)
            {
                state.ExpirePreparedLayout(now, PreparedLayoutLifetime);
            }
        }
        if (expiredKeys is not null)
            for (int i = 0; i < expiredKeys.Count; i++)
            {
                _instances.Remove(expiredKeys[i]);
                if (evicted![i].Holds is not null) _holderCount--;
            }
        return evicted;
    }

    static void NotifyClosing(List<InstanceState>? evicted)
    {
        if (evicted is null) return;
        foreach (var state in evicted)
        {
            InstanceEvents.RunInstanceClosing(state);
            state.ReleaseForClose();
        }
    }

    /// <summary>A connection left the instance; the lifetime starts when the last one leaves.</summary>
    public void Leave(InstanceState state)
    {
        bool empty;
        lock (_instances)
        {
            empty = --state.Connections == 0;
            if (empty)
            {
                state.EmptySince = clock.GetUtcNow();
                // Release the ~11 MB layout pin while empty; ServerLevels.Generated provides the bounded 8-level LRU cache.
                state.ReleasePreparedLayout();
            }
        }
        if (empty)
            state.World.TrimIdle();
    }

    sealed class EmptyDisposable : IDisposable
    {
        public static readonly EmptyDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class IdlePruner : IDisposable
    {
        readonly InstanceStore _store;
        readonly ITimer _timer;
        readonly CancellationTokenRegistration _registration;
        int _running;
        int _disposed;

        public IdlePruner(InstanceStore store, TimeProvider clock, TimeSpan period, CancellationToken cancellationToken)
        {
            _store = store;
            _timer = clock.CreateTimer(static state => ((IdlePruner)state!).Tick(), this, period, period);
            if (cancellationToken.CanBeCanceled)
                _registration = cancellationToken.Register(static state => ((IdlePruner)state!).Dispose(), this);
        }

        void Tick()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (Interlocked.Exchange(ref _running, 1) != 0) return;
            try
            {
                if (Volatile.Read(ref _disposed) == 0)
                    _store.Prune();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[instances] idle prune failed: {ex}");
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _registration.Dispose();
            _timer.Dispose();
        }
    }
}

public sealed partial class InstanceState
{
    /// <summary>Encounter snapshots as text, owned by this instance rather than a reloadable assembly. Not character saves.</summary>
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ContentState = new(StringComparer.Ordinal);

    MapDevice.Run? _map;
    int _partyAllocationMode = -1;

    public byte CapturePartyAllocationMode(byte mode)
    {
        int existing = Interlocked.CompareExchange(ref _partyAllocationMode, mode, -1);
        return existing < 0 ? mode : (byte)existing;
    }

    /// <summary>The map this instance was opened with, or null outside a map: its level, mods and owner for population,
    /// monsters, drops and every later entry.</summary>
    public MapDevice.Run? Map => Volatile.Read(ref _map);

    /// <summary>The first connection that brings a map fixes it (<see cref="Map"/>); later ones keep that one.</summary>
    public MapDevice.Run? OpenedWith(MapDevice.Run? run)
    {
        if (run is not null) Interlocked.CompareExchange(ref _map, run, null);
        return Map;
    }

    // Only the reservation and publication use the instance lock. A subscriber can read another
    // property or instance. Reject circular dependencies instead of blocking both composers forever.
    sealed class Composition
    {
        readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        static readonly Lock graph = new();
        static readonly AsyncLocal<Composition?> current = new();
        // A composer can synchronously join several child tasks. Each inherits the composer,
        // even when its wait (or a nested composition) runs on another thread.
        readonly List<Composition> dependencies = [];

        bool Reaches(Composition target, HashSet<Composition> seen)
        {
            if (this == target) return true;
            if (done.Task.IsCompleted || !seen.Add(this)) return false;
            foreach (var dependency in dependencies)
                if (dependency.Reaches(target, seen)) return true;
            return false;
        }

        public void Wait()
        {
            var parent = current.Value;
            if (parent is not null)
                lock (graph)
                {
                    if (done.Task.IsCompleted) return;
                    if (Reaches(parent, [])) throw new InvalidOperationException("Circular instance composition.");
                    parent.dependencies.Add(this);
                }
            try { done.Task.GetAwaiter().GetResult(); }
            finally { if (parent is not null) lock (graph) parent.dependencies.Remove(this); }
        }

        public T Run<T>(Func<T> compose)
        {
            var parent = current.Value;
            if (parent is not null) lock (graph) parent.dependencies.Add(this);
            current.Value = this;
            try { return compose(); }
            finally
            {
                current.Value = parent;
                if (parent is not null) lock (graph) parent.dependencies.Remove(this);
            }
        }

        public void Complete() => done.SetResult();
    }

    Composition? statsComposition, displayComposition, categoryComposition, terrainComposition;

    T ComposeOnce<T>(ref T value, ref Composition? pending, Func<T> compose)
    {
        Composition mine;
        while (true)
        {
            Composition active;
            lock (_areaStatsGate)
            {
                if (value is not null) return value;
                if (pending is null)
                {
                    mine = pending = new();
                    break;
                }
                active = pending;
            }
            active.Wait();
        }
        try
        {
            T result = mine.Run(compose);
            // DropTerrainPluginStates may have supplied a value during composition.
            lock (_areaStatsGate) return value ??= result;
        }
        finally
        {
            lock (_areaStatsGate) pending = null;
            mine.Complete();
        }
    }

    readonly Lock _areaStatsGate = new();
    IReadOnlyDictionary<uint, int>? _areaStats;
    IReadOnlyDictionary<uint, int>? _areaDisplayStats;

    /// <summary>The area stats the instance is played with (InstanceEvents.AreaStats), composed by its first connection and
    /// kept for its life: a later atlas change or another map does not change a level already generated.</summary>
    public IReadOnlyDictionary<uint, int> AreaStats(Func<IReadOnlyDictionary<uint, int>> compose)
    {
        return ComposeOnce(ref _areaStats, ref statsComposition,
            () => System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(compose()))!;
    }

    /// <summary>The area stats shown in the right-hand map modifier list (S→C 0x1d's second stat list, world +0x140),
    /// composed by its first connection and kept for the instance's life.</summary>
    public IReadOnlyDictionary<uint, int> AreaDisplayStats(Func<IReadOnlyDictionary<uint, int>> compose)
    {
        return ComposeOnce(ref _areaDisplayStats, ref displayComposition,
            () => System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(compose()))!;
    }

    int? _leagueCategory;

    /// <summary>The league category the instance is played in (InstanceEvents.LeagueCategory), composed by its first
    /// connection and kept with <see cref="AreaStats"/>: the seed and the generated level depend on it.</summary>
    public int LeagueCategory(Func<int> compose)
    {
        return ComposeOnce(ref _leagueCategory, ref categoryComposition,
            () => compose())!.Value;
    }

    IReadOnlyList<(ushort Plugin, byte[] State)>? _terrainPluginStates;

    /// <summary>The terrain plugin states the instance is played with (InstanceEvents.TerrainPluginStates), composed by its
    /// first connection and kept with <see cref="AreaStats"/>: a party member gets the same level.</summary>
    public IReadOnlyList<(ushort Plugin, byte[] State)> TerrainPluginStates(Func<IReadOnlyList<(ushort Plugin, byte[] State)>> compose)
    {
        return ComposeOnce(ref _terrainPluginStates, ref terrainComposition,
            compose)!;
    }

    public bool HasTerrainPlugin(ushort id)
    {
        var plugins = Volatile.Read(ref _terrainPluginStates);
        if (plugins is null) return false;
        for (int i = 0; i < plugins.Count; i++)
            if (plugins[i].Plugin == id) return true;
        return false;
    }

    IReadOnlyDictionary<uint, int>? _levelStats;
    bool Composing => statsComposition is not null || displayComposition is not null
        || categoryComposition is not null || terrainComposition is not null;

    /// <summary>Takes <paramref name="source"/>'s composed area stats, display stats, league category and terrain plugin
    /// states before this instance composes its own (<see cref="InstanceCopy"/>). <paramref name="extraStats"/> are
    /// added to (summed with) the area stats but not to <see cref="LevelStats"/>; a copy of a copy starts from the
    /// first source's level stats, so it gets only its own extras. False when the source has not composed them yet or
    /// this instance already has.</summary>
    public bool CopyAreaFrom(InstanceState source, IReadOnlyDictionary<uint, int>? extraStats = null)
    {
        if (ReferenceEquals(source, this)) return false;
        IReadOnlyDictionary<uint, int>? stats, display;
        int? category;
        IReadOnlyList<(ushort Plugin, byte[] State)>? plugins;
        lock (source._areaStatsGate)
        {
            if (source.Composing) return false;
            stats = source._levelStats ?? source._areaStats;
            display = source._areaDisplayStats;
            category = source._leagueCategory;
            plugins = source._terrainPluginStates;
        }
        if (stats is null || KeptAreaStats is not null) return false;
        // Build merged stats before locking or publishing fields so a throwing extraStats enumerator leaves this state untouched.
        IReadOnlyDictionary<uint, int> areaStats = stats;
        if (extraStats is { Count: > 0 })
        {
            var merged = new Dictionary<uint, int>(stats);
            foreach (var (key, value) in extraStats) merged[key] = merged.GetValueOrDefault(key) + value;
            areaStats = System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(merged);
        }
        lock (_areaStatsGate)
        {
            if (_areaStats is not null || Composing) return false;
            _levelStats = stats;
            _areaStats = areaStats;
            _areaDisplayStats = display;
            _leagueCategory = category;
            _terrainPluginStates = plugins;
        }
        return true;
    }

    /// <summary>The area stats the instance's level is generated with: <paramref name="areaStats"/>, or a copied
    /// instance's source stats without its extra stats (<see cref="CopyAreaFrom"/>).</summary>
    public IReadOnlyDictionary<uint, int> LevelStats(IReadOnlyDictionary<uint, int> areaStats)
    {
        lock (_areaStatsGate) return _levelStats ?? areaStats;
    }

    /// <summary>The instance is played without terrain plugin states from now on (0x1d carries other extra data).</summary>
    public void DropTerrainPluginStates()
    {
        lock (_areaStatsGate) _terrainPluginStates = [];
        ClearPreparedLayout();
    }

    readonly Lock _preparedLayoutGate = new();
    // Lightweight resolved seed kept across empty-instance layout releases so re-entry into an AreaHeader-overridden
    // area (Simulacrum/Delve) reuses the same seed without advancing ServerLevels.PlayableSeed.
    (uint AuthSeed, byte AreaLevel, uint Seed)? _preparedSeed;
    (uint AuthSeed, byte AreaLevel, uint Seed, AreaLayout Layout, DateTimeOffset PreparedAt)? _preparedLayout;

    internal bool HasPreparedLayout { get { lock (_preparedLayoutGate) return _preparedLayout is not null; } }

    /// <summary>The playable seed and layout prepared for this instance (during a transfer's "Entering" pause, or on its
    /// first connection), reused on connect and re-entries while the layout has walkability so level generation does not
    /// run during the client's loading screen.</summary>
    public (uint Seed, AreaLayout Layout) PreparedLayout(uint authSeed, byte areaLevel, Func<(uint Seed, AreaLayout Layout)> build) =>
        PreparedLayout(authSeed, areaLevel, build, null, DateTimeOffset.UtcNow);

    /// <inheritdoc cref="PreparedLayout(uint, byte, Func{ValueTuple{uint, AreaLayout}})"/>
    public (uint Seed, AreaLayout Layout) PreparedLayout(uint authSeed, byte areaLevel, Func<(uint Seed, AreaLayout Layout)> build,
        Func<uint, AreaLayout>? rebuild, DateTimeOffset now)
    {
        lock (_preparedLayoutGate)
        {
            if (_preparedLayout is { } kept && kept.AuthSeed == authSeed && kept.AreaLevel == areaLevel
                && kept.Layout.Walkable is not null)
                return (kept.Seed, kept.Layout);
            (uint Seed, AreaLayout Layout) built = rebuild is not null && _preparedSeed is { } known
                && known.AuthSeed == authSeed && known.AreaLevel == areaLevel
                ? (known.Seed, rebuild(known.Seed))
                : build();
            if (built.Layout.Walkable is not null)
            {
                _preparedSeed = (authSeed, areaLevel, built.Seed);
                _preparedLayout = (authSeed, areaLevel, built.Seed, built.Layout, now);
            }
            else
            {
                _preparedLayout = null;
            }
            return built;
        }
    }

    /// <summary>Updates the cached prepared layout after an AreaHeader override (level or extra terrain data),
    /// keyed by the original request <paramref name="areaLevel"/> so party joins and re-entries still hit.</summary>
    public void UpdatePreparedLayout(uint authSeed, byte areaLevel, uint seed, AreaLayout layout) =>
        UpdatePreparedLayout(authSeed, areaLevel, seed, layout, DateTimeOffset.UtcNow);

    /// <inheritdoc cref="UpdatePreparedLayout(uint, byte, uint, AreaLayout)"/>
    public void UpdatePreparedLayout(uint authSeed, byte areaLevel, uint seed, AreaLayout layout, DateTimeOffset now)
    {
        lock (_preparedLayoutGate)
        {
            _preparedSeed = (authSeed, areaLevel, seed);
            _preparedLayout = layout.Walkable is not null ? (authSeed, areaLevel, seed, layout, now) : null;
        }
    }

    /// <summary>Releases the cached layout reference while keeping the resolved seed for re-entry.</summary>
    public void ReleasePreparedLayout()
    {
        lock (_preparedLayoutGate) _preparedLayout = null;
    }

    /// <summary>Drops a cached prepared layout that has sat unentered past <paramref name="maxAge"/>.</summary>
    internal void ExpirePreparedLayout(DateTimeOffset now, TimeSpan maxAge)
    {
        lock (_preparedLayoutGate)
            if (_preparedLayout is { } kept && now - kept.PreparedAt >= maxAge)
                _preparedLayout = null;
    }

    /// <summary>Clears any cached prepared layout and resolved seed so the next lookup rebuilds from scratch.</summary>
    public void ClearPreparedLayout()
    {
        lock (_preparedLayoutGate)
        {
            _preparedLayout = null;
            _preparedSeed = null;
        }
    }

    /// <summary>Releases retained layout, encounter snapshots and world collections after the instance
    /// closes.</summary>
    internal void ReleaseForClose()
    {
        ClearPreparedLayout();
        ContentState.Clear();
        World.ReleaseOnClose();
    }

    /// <summary>The area stats the instance is played with, or null before its first connection composed them.</summary>
    public IReadOnlyDictionary<uint, int>? KeptAreaStats
    {
        get { lock (_areaStatsGate) return _areaStats; }
    }

    public InstanceGround Ground { get; } = new();
    /// <summary>The instance's monsters, clock and object ids, shared by every connection in it.</summary>
    public InstanceWorld World { get; }
    /// <summary>The living monsters as the last connection left them (issue #12), or null before the first connection
    /// placed the area's packs.</summary>
    public volatile List<SavedMonster>? Monsters;
    public int Connections;
    public DateTimeOffset? EmptySince;
    InstanceState? _holds;
    /// <summary>The instance this one holds, as on Auth (<c>AreaInstanceState.Holds</c>): it is not dropped while this
    /// one is kept. Set when the store creates or attaches the hold (<see cref="InstanceStore.Prepare"/>).</summary>
    public InstanceState? Holds
    {
        get => Volatile.Read(ref _holds);
        internal set => Volatile.Write(ref _holds, value);
    }
    readonly Dictionary<string, (uint Id, Item Weapon)> _startWeapons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts a character's start weapon (<see cref="PlayerInventories.StartWeapon"/>) on this instance's ground
    /// once: its ground id, or null when this weapon was put here before (it is still on the ground, or was picked up).
    /// A login loads the save again, so the weapon is a new object then: the one put here before still lies here, and
    /// InstanceGround.Reassign shows it to the new connection. A new character of a deleted one's name has a weapon of its
    /// own, so it gets it here too unless the earlier one, of the same type, still lies here. <paramref name="by"/> is the
    /// connection it is for: an unshared ground item is shown only to the one that owns it.</summary>
    public uint? PlaceStartWeapon(string character, WorldItemObject weapon, object? by = null)
    {
        lock (_startWeapons)
        {
            if (_startWeapons.TryGetValue(character, out var placed)
                && (ReferenceEquals(placed.Weapon, weapon.Item)
                    || Ground.Get(placed.Id) is { } lying && lying.Item.TypeHash == weapon.Item.TypeHash)) return null;
            uint id = Ground.Add(weapon, by, shared: false, justDropped: false);
            _startWeapons[character] = (id, weapon.Item);
            return id;
        }
    }

    /// <summary>Whether ground item <paramref name="id"/> is the start weapon put here for <paramref name="character"/>.</summary>
    public bool IsStartWeapon(string character, uint id)
    {
        lock (_startWeapons) return _startWeapons.TryGetValue(character, out var placed) && placed.Id == id;
    }

    readonly Dictionary<string, (int X, int Y)> _positions = new(StringComparer.Ordinal);

    /// <summary>Remembers a rule's first position in this instance, including across connection and module reloads.</summary>
    public void RememberPosition(string key, (int X, int Y) position)
    {
        lock (_positions) _positions.TryAdd(key, position);
    }

    public (int X, int Y)? RememberedPosition(string key)
    {
        lock (_positions) return _positions.TryGetValue(key, out var position) ? position : null;
    }

    readonly HashSet<string> _states = new(StringComparer.Ordinal);

    /// <summary>The instance's own quest states (Quests.InstanceFlag: the Library's hidden door, opened by its candle for
    /// whoever is in this instance, never saved): true the first time one is set.</summary>
    public bool SetState(string state)
    {
        lock (_states) return _states.Add(state);
    }

    /// <summary>Clears one of the instance's states (the plaza's door, shut again for the next run): true if it was set.</summary>
    public bool ClearState(string state)
    {
        lock (_states) return _states.Remove(state);
    }

    public bool HasState(string state)
    {
        lock (_states) return _states.Contains(state);
    }

    readonly HashSet<(int X, int Y, string? Owner)> _openedChests = [];

    /// <summary>Opens the quest chest standing at this cell (a Rhoa Nest): true the first time in this instance.</summary>
    public bool OpenChest(int x, int y) => OpenChest(x, y, null);

    public bool OpenChest(int x, int y, string? owner)
    {
        lock (_openedChests) return _openedChests.Add((x, y, owner));
    }

    public bool ChestOpened(int x, int y) => ChestOpened(x, y, null);

    public bool ChestOpened(int x, int y, string? owner)
    {
        lock (_openedChests) return _openedChests.Contains((x, y, owner));
    }

    readonly HashSet<(string Type, int X, int Y)> _transitioned = [];

    /// <summary>Transitions the room object of this type standing at this cell (a trial's door, lever or plaque): true the
    /// first time in this instance. It stays so for every later entry.</summary>
    public bool Transition(string type, int x, int y)
    {
        lock (_transitioned) return _transitioned.Add((type, x, y));
    }

    public bool Transitioned(string type, int x, int y)
    {
        lock (_transitioned) return _transitioned.Contains((type, x, y));
    }

    /// <summary>Puts a room object that goes both ways (the Chamber of Sins trial's levers and cages) in this state for
    /// this instance: true when that changed it.</summary>
    public bool SetTransitioned(string type, int x, int y, bool transitioned)
    {
        lock (_transitioned) return transitioned ? _transitioned.Add((type, x, y)) : _transitioned.Remove((type, x, y));
    }

    public uint? PlaceTutorialItem(string key, WorldItemObject item, Player recipient)
    {
        lock (_startWeapons)
        {
            if (_startWeapons.TryGetValue(key, out var placed) && Ground.Get(placed.Id) is not null) return null;
            // The initial recipient gets its create from the tutorial transaction. Shared-ground sync must not
            // create the same awake object again (the native object table reports that replacement at 0x141ec6010).
            uint id = Ground.Add(item, recipient, shared: false); // private: party allocation never holds it for another member
            _startWeapons[key] = (id, item.Item);
            return id;
        }
    }
}

/// <summary>A ground item held for one player for a while (party loot allocation): nobody else can pick it up until
/// <see cref="ExpiresAt"/> (<see cref="Environment.TickCount64"/> milliseconds) or until a module's rule releases it. <see cref="Group"/>
/// is an opaque id the module that allocated it can compare later (0: none). A released item keeps a record with
/// <see cref="ExpiresAt"/> 0, so late joiners are still sent a create that carries no owner.</summary>
public sealed record GroundAllocation(Player Owner, long ExpiresAt, uint Group = 0)
{
    public static GroundAllocation For(Player owner, long durationMs, uint group = 0) =>
        new(owner, Environment.TickCount64 + Math.Max(0, durationMs), group);

    public bool Released => ExpiresAt == 0;

    /// <summary>Milliseconds left at <paramref name="now"/> (0 when over).</summary>
    public long Remaining(long now) => Math.Max(0, ExpiresAt - now);
}

/// <summary>An instance's items on the ground. Their object ids come from their own range, so they stay the same for every
/// connection and never meet the ids a connection gives its monsters and effects (0x3000 up).</summary>
public sealed class InstanceGround
{
    public const uint FirstItemId = 0x100000;
    readonly Dictionary<uint, WorldItemObject> _items = [];
    // Where they lie, by grid cell: a pickup looks at the cells its radius covers, not at every item.
    readonly AreaGrid _cells = new();
    uint _nextId = FirstItemId;
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, Item> preparedItems = new();
    long birthVersion;
    readonly Dictionary<uint, long> births = [];
    sealed record Observer(long Since)
    {
        public uint Next;
        public (int X, int Y)? Centre;
        public int HalfSide;
        public Dictionary<uint, bool>? Deferred;
    }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Observer> observers = new();

    // The baseline belongs to an admitted connection, not to the reloadable Game module.
    public void Observe(object observer)
    {
        lock (_items) observers.GetValue(observer, _ => new(birthVersion));
    }

    public bool IsNewFor(object observer, uint id)
    {
        lock (_items) return births.GetValueOrDefault(id) > observers.GetValue(observer, _ => new(birthVersion)).Since;
    }

    // A delayed publication or a rules unload can prevent a change from reaching the frame.
    public void DeferViewChange(object viewer, uint id, bool show)
    {
        lock (_items)
            if (observers.TryGetValue(viewer, out var view))
                (view.Deferred ??= [])[id] = show;
    }

    // Far past any area, and far from where a rectangle's bounds would overflow.
    const int MaxViewHalfSide = 1 << 24;

    // Ground objects don't move. The first pass sees the entry snapshot, then only fresh ids and the
    // strips that changed when the viewer moved; every item when the radius did (a mod's, also when it
    // unloads). The cursor survives rule reloads.
    public void CollectViewChanges(object viewer, (int X, int Y) centre, int halfSide,
        List<(uint Id, WorldItemObject Item, bool Show)> changes)
    {
        halfSide = Math.Clamp(halfSide, 0, MaxViewHalfSide);
        lock (_items)
        {
            if (!observers.TryGetValue(viewer, out var view))
                observers.Add(viewer, view = new(birthVersion));
            var previous = view.Centre;
            if (previous == centre && view.HalfSide == halfSide && view.Next == _nextId && view.Deferred is not { Count: > 0 }) return;

            bool Within(WorldItemObject item, (int X, int Y) at, int half) =>
                Math.Abs(item.GridX - at.X) <= half && Math.Abs(item.GridY - at.Y) <= half;
            bool Inside(WorldItemObject item, (int X, int Y) at) => Within(item, at, halfSide);
            bool Visible(uint id) => !_private.Contains(id) || ReferenceEquals(_by.GetValueOrDefault(id), viewer);

            // Entry and newly published drops start out shown.
            if (previous is null)
            {
                foreach (var (id, item) in _items)
                    if (Visible(id) && !Inside(item, centre)) changes.Add((id, item, false));
            }
            else
            {
                for (uint id = view.Next; id < _nextId; id++)
                    if (_items.TryGetValue(id, out var item) && Visible(id) && !Inside(item, centre))
                        changes.Add((id, item, false));
                if (view.HalfSide != halfSide)
                {
                    foreach (var (id, item) in _items)
                        if (id < view.Next && view.Deferred?.ContainsKey(id) != true && Visible(id)
                            && Inside(item, centre) is var shown && shown != Within(item, previous.Value, view.HalfSide))
                            changes.Add((id, item, shown));
                }
                else if (previous.Value != centre && _items.Count != 0)
                {
                    Collect(previous.Value, centre, false);
                    Collect(centre, previous.Value, true);
                }
                // A crossing back cancels an undelivered change. A pickup discards it altogether.
                if (view.Deferred is { Count: > 0 } deferred)
                {
                    foreach (var (id, show) in deferred)
                        if (_items.TryGetValue(id, out var item) && Visible(id) && Inside(item, centre) == show)
                            changes.Add((id, item, show));
                    deferred.Clear();
                }
            }
            view.Centre = centre;
            view.HalfSide = halfSide;
            view.Next = _nextId;

            void Collect((int X, int Y) from, (int X, int Y) to, bool show)
            {
                // The part of the first square outside the second: a full-height strip, then
                // a horizontal strip over the remaining width. A teleport can take the whole square.
                _nearScratch.Clear();
                int left = from.X - halfSide, right = from.X + halfSide;
                int top = from.Y - halfSide, bottom = from.Y + halfSide;
                if (from.X < to.X)
                    _cells.InRectangle(left, top, Math.Min(right, to.X - halfSide - 1), bottom, _nearScratch);
                else if (from.X > to.X)
                    _cells.InRectangle(Math.Max(left, to.X + halfSide + 1), top, right, bottom, _nearScratch);
                left = Math.Max(left, to.X - halfSide);
                right = Math.Min(right, to.X + halfSide);
                if (from.Y < to.Y)
                    _cells.InRectangle(left, top, right, Math.Min(bottom, to.Y - halfSide - 1), _nearScratch);
                else if (from.Y > to.Y)
                    _cells.InRectangle(left, Math.Max(top, to.Y + halfSide + 1), right, bottom, _nearScratch);
                foreach (var entity in _nearScratch)
                {
                    uint id = entity.Value;
                    if (id >= view.Next || view.Deferred?.ContainsKey(id) == true
                        || !Visible(id) || !_items.TryGetValue(id, out var item)) continue;
                    changes.Add((id, item, show));
                }
            }
        }
    }

    public void Restore(uint id, WorldItemObject item) => Restore(id, item, null, true);

    public void Restore(uint id, WorldItemObject item, object? by, bool shared, GroundAllocation? allocation = null)
    {
        lock (_items)
        {
            _items[id] = item;
            _cells.Set(new(id), (item.GridX, item.GridY));
            if (by is not null) _by[id] = by;
            if (!shared) _private.Add(id);
            if (allocation is not null) SetAllocation(id, allocation);
            births.Remove(id);
        }
    }

    // Who put each item down (the client already shown it) and the items only that player sees (quest items, the start
    // weapon): every other client in the instance is shown the rest (SharedGround.cs).
    readonly Dictionary<uint, object> _by = [];
    readonly HashSet<uint> _private = [];
    // Items held for one player (GroundAllocation); empty for nearly every area, so the checks below cost nothing there.
    readonly Dictionary<uint, GroundAllocation> _allocations = [];

    /// <summary>The allocation of an item, expired or not (null: free for all).</summary>
    public GroundAllocation? AllocationOf(uint id)
    {
        lock (_items) return _allocations.Count == 0 ? null : _allocations.GetValueOrDefault(id);
    }

    /// <summary>Whether the item is held for another player right now: the pickup is refused, silently.</summary>
    public bool AllocatedToOther(uint id, Player player)
    {
        lock (_items)
            return _allocations.Count != 0 && _allocations.TryGetValue(id, out var held)
                && !ReferenceEquals(held.Owner, player) && held.ExpiresAt > Environment.TickCount64;
    }

    public void Allocate(uint id, GroundAllocation? allocation)
    {
        lock (_items)
        {
            if (allocation is null) ClearAllocation(id);
            else if (_items.ContainsKey(id)) SetAllocation(id, allocation);
        }
    }

    // Under the _items lock: _liveHolds counts the records not yet released, so the per-frame check can return at once.
    int _liveHolds;

    void SetAllocation(uint id, GroundAllocation allocation)
    {
        if (_allocations.TryGetValue(id, out var old) && !old.Released) _liveHolds--;
        _allocations[id] = allocation;
        if (!allocation.Released) _liveHolds++;
    }

    void ClearAllocation(uint id)
    {
        if (_allocations.Remove(id, out var old) && !old.Released) _liveHolds--;
    }

    /// <summary>Frees the items whose allocation is over (time up, or <paramref name="shouldRelease"/> says the module's rule
    /// no longer holds) and returns them; each is returned once.</summary>
    public List<uint>? ReleaseEnded(long now, Func<InstanceGround, GroundAllocation, bool> shouldRelease)
    {
        if (Volatile.Read(ref _liveHolds) == 0) return null; // every frame of every player gets here: no lock for the common case
        lock (_items)
        {
            if (_liveHolds == 0) return null;
            List<uint>? ended = null;
            foreach (var (id, held) in _allocations)
            {
                if (held.Released || (held.ExpiresAt > now && !shouldRelease(this, held))) continue;
                (ended ??= []).Add(id);
            }
            if (ended is not null) foreach (uint id in ended) SetAllocation(id, _allocations[id] with { ExpiresAt = 0 });
            return ended;
        }
    }

    public uint Add(WorldItemObject item, object? by = null, bool shared = true) => Add(item, by, shared, justDropped: true);

    public uint Add(WorldItemObject item, object? by, bool shared, bool justDropped)
    {
        GroundAllocation? allocation = null;
        if (justDropped && !item.PlayerDropped && by is Player player)
        {
            item.Prepare(contents => preparedItems.GetValue(contents, original => GameEvents.PrepareGroundItem(player, original)));
            if (GameEvents.ClaimGroundItem(player, item)) return 0;
            if (shared) allocation = GameEvents.AllocateGroundItem(player, item); // an owner-only drop is never held for another
        }
        lock (_items)
        {
            uint id = _nextId++;
            _items[id] = item;
            _cells.Set(new(id), (item.GridX, item.GridY));
            if (justDropped) births[id] = ++birthVersion;
            if (by is not null) _by[id] = by;
            if (!shared) _private.Add(id);
            if (allocation is not null) SetAllocation(id, allocation);
            return id;
        }
    }

    /// <summary>Puts an item that was just taken off this ground down again with the allocation it had (null: free): no new roll.</summary>
    public uint Redrop(WorldItemObject item, object? by, bool shared, GroundAllocation? allocation)
    {
        lock (_items)
        {
            uint id = _nextId++;
            _items[id] = item;
            _cells.Set(new(id), (item.GridX, item.GridY));
            births[id] = ++birthVersion;
            if (by is not null) _by[id] = by;
            if (!shared) _private.Add(id);
            if (allocation is not null) SetAllocation(id, allocation);
            return id;
        }
    }

    /// <summary>Who put the item down (null when unknown) and whether the other players see it.</summary>
    /// <summary>Makes <paramref name="owner"/> the owner of every item one of its earlier selves put down (<paramref name="earlier"/>):
    /// a player back in the instance on a new connection sees its own unshared items (the start weapon, quest items) again.</summary>
    public void Reassign(Func<object, bool> earlier, object owner)
    {
        lock (_items)
            foreach (var (id, by) in _by.ToList())
            {
                if (ReferenceEquals(by, owner) || !earlier(by)) continue;
                _by[id] = owner;
                // Entry can finish after the first wake pass skipped this old owner's private item.
                if (_private.Contains(id) && observers.TryGetValue(owner, out var view) && id < view.Next)
                    (view.Deferred ??= [])[id] = false;
            }
    }

    /// <summary>Replaces direct references to a departing player in <see cref="_by"/> with their character name so an
    /// empty kept instance does not retain the departed session while still allowing <see cref="Reassign"/> on return.</summary>
    public void ReleaseOwner(Player left)
    {
        string? name = left.Character.Name;
        lock (_items)
            foreach (var (id, by) in _by.ToList())
                if (ReferenceEquals(by, left))
                {
                    if (name is not null) _by[id] = name;
                    else _by.Remove(id);
                }
    }

    public (object? By, bool Shared) Origin(uint id)
    {
        lock (_items) return (_by.GetValueOrDefault(id), !_private.Contains(id));
    }

    public WorldItemObject? Get(uint id)
    {
        lock (_items) return _items.GetValueOrDefault(id);
    }

    /// <summary>An id this ground issued whose item has since gone; permits repairing an older client's stale label.</summary>
    public bool WasTaken(uint id)
    {
        lock (_items) return id >= FirstItemId && id < _nextId && !_items.ContainsKey(id);
    }

    /// <summary>Removes the item: only one caller gets it, so a pickup can never duplicate it.</summary>
    public WorldItemObject? Take(uint id, WorldItemObject? expected = null) => Take(id, expected, null);

    /// <summary>Removes the matching item if the admission check succeeds under the ground lock.</summary>
    public WorldItemObject? Take(uint id, WorldItemObject? expected, Func<bool>? admit)
    {
        lock (_items)
        {
            if (expected is not null && !ReferenceEquals(_items.GetValueOrDefault(id), expected)) return null;
            if (admit is not null && (!_items.ContainsKey(id) || !admit())) return null;
            if (!_items.Remove(id, out var item)) return null;
            _cells.Remove(new(id));
            _by.Remove(id);
            _private.Remove(id);
            ClearAllocation(id);
            births.Remove(id);
            return item;
        }
    }

    public IReadOnlyList<(uint Id, WorldItemObject Item)> All()
    {
        lock (_items) return [.. _items.Select(e => (e.Key, e.Value))];
    }

    readonly List<EntityId> _nearScratch = [];

    /// <summary>The items of <paramref name="which"/> within <paramref name="range"/> cells (centre to centre) of a cell.</summary>
    public IReadOnlyList<(uint Id, WorldItemObject Item)> Within(int x, int y, double range, Func<WorldItemObject, bool> which)
    {
        lock (_items)
        {
            if (_items.Count == 0) return [];
            _nearScratch.Clear();
            _cells.Near((x, y), (int)Math.Ceiling(range), _nearScratch);
            if (_nearScratch.Count == 0) return [];
            List<(uint Id, WorldItemObject Item)>? found = null;
            double r2 = range * range;
            for (int i = 0; i < _nearScratch.Count; i++)
            {
                uint id = _nearScratch[i].Value;
                if (!_items.TryGetValue(id, out var item) || !which(item)) continue;
                double dx = item.GridX - x, dy = item.GridY - y;
                if (dx * dx + dy * dy <= r2) (found ??= []).Add((id, item));
            }
            if (found is null) return [];
            if (found.Count > 1) found.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            return found;
        }
    }
}

/// <summary>A living monster of an instance, as it was when the last connection left: re-created there with this life on
/// the next entry, idle until the player comes in range. Dead monsters are not kept, so they stay dead.</summary>
// shortcut: a /spawn_mob name is not kept (packs have none), add it when named monsters matter.
// Unrisen: a monster that rises from the ground (MonsterEmerge.cs) and had not risen yet: re-created waiting.
public sealed record SavedMonster(int Variety, byte Level, MonsterRarity Rarity, bool Hostile, int X, int Y, uint Life, bool Unrisen = false)
{
    /// <summary>Its mods as rolled (MonsterMods.cs): the same affixes, values and rare name on the next entry.</summary>
    public MonsterModSet Mods { get; init; } = MonsterModSet.None;

    /// <summary>Planned by the area's population and not created yet (InstanceWorld.HeldBackMonsters): its cell is the
    /// planned one, its mods are not rolled and its life is full.</summary>
    public bool Planned { get; init; }

    /// <summary><see cref="Life"/> is what the conversion to Energy Shield left (SpawnedMonster.LifeConvertedToShield):
    /// the next entry converts as this says, whatever monster_es_enabled is then.</summary>
    public bool LifeConvertedToShield { get; init; }

    /// <summary>Instance-local pack identifier from AreaPopulation.Spawn (0 when standalone).</summary>
    public int PackId { get; init; }
    public bool DropsAreaCard { get; init; }
    public bool Scripted { get; init; }
    public bool NoRewards { get; init; }
    public bool ExcludedFromRemaining { get; init; }
    public bool RestoreAtEntry { get; init; }
    public bool TerrainBlocked { get; init; }
    public float Rotation { get; init; }
    [System.Text.Json.Serialization.JsonConverter(typeof(StateMachineSnapshotConverter))]
    public StateMachineData? States { get; init; }
    public ActorAction? CurrentAction { get; init; }
    public IReadOnlyList<VisibleItem>? Equipped { get; init; }
    public ushort ActorBuild { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? OwnedSkillEffects { get; init; }

    /// <summary>The monolith that released it (SpawnedMonster.ReleasedFromMonolith): the next entry gives it that
    /// monolith's skills again and links the two.</summary>
    public int? ReleasedFromMonolith { get; init; }

    public sealed class StateMachineSnapshotConverter : System.Text.Json.Serialization.JsonConverter<StateMachineData>
    {
        // Timer values are not kept: a running timer is a countdown the client started when it was sent.
        sealed record Machine(IReadOnlyList<int> SharedStates, int SharedTimers, IReadOnlyList<string>? Names, int[]? Overridden,
            IReadOnlyList<string>? TimerNames = null);
        public override StateMachineData? Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options)
        {
            var machine = System.Text.Json.JsonSerializer.Deserialize<Machine>(ref reader, options);
            return machine is null ? null : new(machine.SharedStates, machine.SharedTimers, machine.Names)
                { Overridden = machine.Overridden?.ToHashSet() ?? [], TimerNames = machine.TimerNames };
        }
        public override void Write(System.Text.Json.Utf8JsonWriter writer, StateMachineData value, System.Text.Json.JsonSerializerOptions options) =>
            System.Text.Json.JsonSerializer.Serialize(writer, new Machine(value.SharedStates, value.SharedTimers, value.Names,
                value.Overridden?.ToArray(), value.TimerNames), options);
    }

    /// <summary>The living monsters: <paramref name="monsters"/> (the connection's) and the ones waiting to rise
    /// (<paramref name="unrisen"/>: the buried ones and the lurking ones, which are among the connection's too).</summary>
    public static List<SavedMonster> Save(IEnumerable<SpawnedMonster> monsters, double now, IEnumerable<SpawnedMonster>? unrisen = null,
        Func<SpawnedMonster, MonsterObject?>? origin = null)
    {
        var waiting = new HashSet<SpawnedMonster>(unrisen ?? [], ReferenceEqualityComparer.Instance);
        var all = monsters.ToList();
        // A summoned monster goes with the fight that brought it: its summoner summons again.
        return [.. all.Concat(waiting.Where(m => !all.Contains(m))).Where(m => !m.Dead && m.OwnerId is null && m.SummonerId is null && m.Variety is not null).Select(m =>
        {
            var (x, y) = m.Walk.Position(now);
            var shown = origin?.Invoke(m);
            return new SavedMonster(m.Variety!.Row, m.Level, m.Rarity, m.OriginallyHostile, x, y, m.Life, waiting.Contains(m))
            {
                Mods = m.Mods, PackId = m.PackId, DropsAreaCard = m.DropsAreaCard,
                Scripted = m.Scripted, NoRewards = m.NoRewards, States = m.States,
                ExcludedFromRemaining = m.ExcludedFromRemaining, RestoreAtEntry = m.RestoreAtEntry,
                TerrainBlocked = shown?.TerrainBlocked ?? false, Rotation = shown?.Rotation ?? 0,
                CurrentAction = m.Scripted ? shown?.CurrentAction : null, Equipped = shown?.Equipped, ActorBuild = shown?.MercenaryBuild ?? 0,
                OwnedSkillEffects = m.OwnedSkillEffects?.ToArray(), LifeConvertedToShield = m.LifeConvertedToShield,
                ReleasedFromMonolith = m.ReleasedFromMonolith,
            };
        })];
    }
}
