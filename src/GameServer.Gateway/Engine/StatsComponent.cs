using System.Runtime.CompilerServices;

/// <summary>
/// A key-filtered subscription on <see cref="StatsComponent"/>: fires only when at least one stat in
/// <see cref="WatchedKeys"/> (ascending sorted) changed, eliminating flat O(all-callbacks) fan-out on every tick.
/// </summary>
public sealed class StatKeySubscription
{
    public readonly uint[] WatchedKeys;
    public readonly Action<Entity, ReadOnlySpan<uint>> Callback;
    public readonly object? Source;
    public readonly bool WatchAll;

    public StatKeySubscription(uint[] watchedKeys, Action<Entity, ReadOnlySpan<uint>> callback, object? source = null, bool watchAll = false)
    {
        WatchedKeys = watchedKeys;
        if (watchedKeys.Length > 1) Array.Sort(watchedKeys);
        Callback = callback;
        Source = source;
        WatchAll = watchAll;
    }
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Stats</c> / <c>ClientInternalStats</c> component
/// (<c>ComponentId.Stats = 19</c>, <c>0x141e44010</c>, <c>0x141e441c0</c>, <c>0x1421c9440</c>, <c>0x1421c98b0</c>).
/// Owns:
/// <list type="bullet">
/// <item>The entity's authoritative <see cref="StatsMap"/> (<c>Stats + 0x20</c>)</item>
/// <item>Owned area stat-buff layers (replacing the legacy <c>Store&lt;Dictionary&lt;object, ...&gt;&gt;</c> side table)</item>
/// <item>Native sync-readiness countdown timer (<c>+0x2c</c> = 3.0s, <c>+0x30</c> ready flag, <c>0x141e441c0</c>)</item>
/// <item>Key-filtered <see cref="StatKeySubscription"/> listeners notified on exact changed stat IDs</item>
/// </list>
/// </summary>
public sealed class StatsComponent : Component, IStatsListener
{
    public override ComponentId TypeId => ComponentId.Stats;
    public override bool TicksPerFrame => true;

    /// <summary>The entity's live sorted stat container (<c>Stats + 0x20</c>).</summary>
    public StatsMap Map { get; }

    /// <summary>The entity's incremental dependency graph (single source of truth replacing <c>SpawnedMonster.statGraph</c>).</summary>
    public StatGraph? Graph { get; set; }

    /// <summary>Last sorted changed stat keys emitted by <see cref="UpdateFromSorted"/>.</summary>
    public ReadOnlySpan<uint> LastChangedKeys => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(scratchChanged);

    /// <summary>Native sync readiness countdown (<c>Stats + 0x2c</c>, default 3.0f in <c>0x141e44010</c>).</summary>
    public float SyncCooldown { get; set; } = 3.0f;

    /// <summary>Native sync-ready flag (<c>Stats + 0x30</c>).</summary>
    public bool SyncReady { get; set; } = true;

    /// <summary>True when this entity's stat graph/layers need recomputation in the frame's Stats pass.</summary>
    public bool Dirty { get; set; }

    // Area stat buffs attached directly to this entity (replaces legacy AreaStatBuffs Store<...>).
    Dictionary<object, Dictionary<uint, int>>? areaBuffLayers;
    List<StatKeySubscription>? subscriptions;
    readonly List<uint> scratchChanged = [];

    public StatsComponent(StatsMap? initial = null)
    {
        Map = initial ?? new StatsMap(32);
        if (!Map.IsFrozen)
            Map.AddListener(this);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetStat(uint statId) => Map.GetStat(statId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetStat(uint statId, out int value) => Map.TryGetValue(statId, out value);

    public bool SetStat(uint statId, int value) => Map.SetStat(statId, value);

    public void UpdateFromSorted(ReadOnlySpan<StatsMap.Entry> sorted)
    {
        Map.ReplaceOwnSorted(sorted, scratchChanged, notify: true);
        Dirty = false;
    }

    public override void Update(float dt)
    {
        if (!SyncReady)
        {
            SyncCooldown -= dt;
            if (SyncCooldown <= 0f)
            {
                SyncCooldown = 0f;
                SyncReady = true;
            }
        }
    }

    // Component-owned wire replication baseline (zero AreaStats side-dictionaries for entity-backed objects).
    internal Dictionary<uint, int>? WireWritten;
    internal HashSet<uint>? WireListed;

    internal void ResetWireBaseline()
    {
        WireWritten?.Clear();
        WireListed?.Clear();
    }

    public override void OnDestroy()
    {
        Map.DetachParentListener();
        subscriptions?.Clear();
        areaBuffLayers?.Clear();
        ResetWireBaseline();
    }

    // ---- Key-filtered stat subscriptions ----

    public StatKeySubscription Subscribe(uint[] watchedKeys, Action<Entity, ReadOnlySpan<uint>> callback, object? source = null)
    {
        var sub = new StatKeySubscription(watchedKeys, callback, source, watchAll: false);
        (subscriptions ??= []).Add(sub);
        return sub;
    }

    public StatKeySubscription SubscribeAll(Action<Entity, ReadOnlySpan<uint>> callback, object? source = null)
    {
        var sub = new StatKeySubscription([], callback, source, watchAll: true);
        (subscriptions ??= []).Add(sub);
        return sub;
    }

    public void Unsubscribe(StatKeySubscription sub) => subscriptions?.Remove(sub);

    public void DropSubscriptions(object source)
    {
        if (subscriptions is null) return;
        for (int i = subscriptions.Count - 1; i >= 0; i--)
            if (ReferenceEquals(subscriptions[i].Source, source))
                subscriptions.RemoveAt(i);
    }

    void IStatsListener.OnStatChanged(StatsMap source, uint statId)
    {
        Span<uint> single = [statId];
        DispatchChanged(single);
    }

    void IStatsListener.OnStatsBatchChanged(StatsMap source, ReadOnlySpan<uint> changedKeys) =>
        DispatchChanged(changedKeys);

    void DispatchChanged(ReadOnlySpan<uint> changedKeys)
    {
        if (changedKeys.Length == 0 || Owner is null) return;

        // Notify sibling components directly (native Entity component notification).
        var comps = Owner.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            if (!ReferenceEquals(comps[i], this))
                comps[i].OnStatsChanged(changedKeys);
        }

        // Notify key-filtered subscribers only when their watched keys intersect changedKeys.
        if (subscriptions is null || subscriptions.Count == 0) return;
        for (int i = 0; i < subscriptions.Count; i++)
        {
            var sub = subscriptions[i];
            if (sub.WatchAll || StatsMap.IntersectsSorted(sub.WatchedKeys, changedKeys))
                sub.Callback(Owner, changedKeys);
        }
    }

    // ---- Direct entity-owned area stat buff layers (zero Store<T> side table) ----

    public bool HasAreaStatBuffs => areaBuffLayers is { Count: > 0 };

    public bool ChangeAreaStatBuff(object owner, Action<Dictionary<uint, int>> change)
    {
        areaBuffLayers ??= new(ReferenceEqualityComparer.Instance);
        if (!areaBuffLayers.TryGetValue(owner, out var current))
        {
            var probe = new Dictionary<uint, int>();
            change(probe);
            if (probe.Count == 0) return false;
            areaBuffLayers[owner] = probe;
            Dirty = true;
            return true;
        }
        var next = new Dictionary<uint, int>(current);
        change(next);
        if (next.Count == 0)
        {
            if (!areaBuffLayers.Remove(owner)) return false;
        }
        else
        {
            areaBuffLayers[owner] = next;
        }
        Dirty = true;
        return true;
    }

    public bool RemoveAreaStatBuff(object owner)
    {
        if (areaBuffLayers is null || !areaBuffLayers.Remove(owner)) return false;
        Dirty = true;
        return true;
    }

    public IReadOnlyDictionary<uint, int>? GetAreaStatBuff(object owner) =>
        areaBuffLayers is not null && areaBuffLayers.TryGetValue(owner, out var stats) ? stats : null;

    public int GetAreaStatBuffValue(uint statId)
    {
        if (areaBuffLayers is null || areaBuffLayers.Count == 0) return 0;
        int sum = 0;
        foreach (var layer in areaBuffLayers.Values)
            sum = (int)Math.Clamp((long)sum + layer.GetValueOrDefault(statId), int.MinValue, int.MaxValue);
        return sum;
    }

    public IReadOnlyDictionary<uint, int>? CombinedAreaStatBuffs()
    {
        if (areaBuffLayers is null || areaBuffLayers.Count == 0) return null;
        if (areaBuffLayers.Count == 1)
        {
            foreach (var only in areaBuffLayers.Values) return only;
        }
        var combined = new Dictionary<uint, int>();
        AddAreaStatBuffsInto(combined);
        return combined;
    }

    public void AddAreaStatBuffsInto(IDictionary<uint, int> into)
    {
        if (areaBuffLayers is null || areaBuffLayers.Count == 0) return;
        foreach (var layer in areaBuffLayers.Values)
            foreach (var (id, val) in layer)
                into[id] = (int)Math.Clamp((into.TryGetValue(id, out int had) ? had : 0L) + val, int.MinValue, int.MaxValue);
    }
}
