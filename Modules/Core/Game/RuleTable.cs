using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

/// <summary>
/// Per-entity / per-world extension component table for game rules.
/// When <typeparamref name="TKey"/> implements <see cref="IHasComponents"/> (<see cref="Entity"/>, <see cref="World"/>,
/// <see cref="Player"/>, <see cref="SpawnedMonster"/>), lookups JIT-specialize into a lock-free O(1) array load on
/// <see cref="IHasComponents.Components"/> (zero hashing, zero <see cref="ConditionalWeakTable{TKey, TValue}"/>
/// ephemeron overhead). Non-entity keys (such as <c>InstanceState</c> or <c>ProjectileUse</c>) fall back cleanly to
/// <see cref="ConditionalWeakTable{TKey, TValue}"/>. Emptied automatically on module unload (<see cref="RuleTables.Empty"/>).
/// </summary>
public sealed class RuleTable<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>, RuleTables.IEmptied
    where TKey : class where TValue : class?
{
    static readonly bool IsComponentHost = typeof(IHasComponents).IsAssignableFrom(typeof(TKey));

    readonly int slot;
    readonly List<WeakReference<TKey>>? holders;
    readonly ConditionalWeakTable<TKey, TValue>? fallback;
    volatile bool emptied;
    volatile bool any;

    public RuleTable()
    {
        if (IsComponentHost)
        {
            slot = Components.NewSlot();
            holders = [];
        }
        else
        {
            fallback = new();
        }
        RuleTables.Register(this);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (!any || emptied) { value = default; return false; }
        if (IsComponentHost)
        {
            if (((IHasComponents)key).Components.Get(slot) is TValue found) { value = found; return true; }
            value = default;
            return false;
        }
        return fallback!.TryGetValue(key, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TValue GetValue(TKey key, ConditionalWeakTable<TKey, TValue>.CreateValueCallback create)
    {
        if (emptied) return create(key);
        if (IsComponentHost)
        {
            var comps = ((IHasComponents)key).Components;
            if (comps.Get(slot) is TValue found) return found;
            bool made = false;
            var value = comps.GetOrAdd(slot, () => { made = true; return create(key); });
            if (made) { any = true; TrackHolder(key, comps); }
            return value;
        }
        any = true;
        return KeptFallback(key, fallback!.GetValue(key, create));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TValue GetOrCreateValue(TKey key)
    {
        if (emptied) return Activator.CreateInstance<TValue>();
        if (IsComponentHost)
        {
            var comps = ((IHasComponents)key).Components;
            if (comps.Get(slot) is TValue found) return found;
            bool made = false;
            var value = comps.GetOrAdd(slot, () => { made = true; return Activator.CreateInstance<TValue>(); });
            if (made) { any = true; TrackHolder(key, comps); }
            return value;
        }
        any = true;
        return KeptFallback(key, fallback!.GetOrCreateValue(key));
    }

    public void Add(TKey key, TValue value)
    {
        if (emptied) return;
        if (IsComponentHost)
        {
            var comps = ((IHasComponents)key).Components;
            if (comps.Get(slot) is not null) throw new ArgumentException("The key already has a value.");
            comps.Set(slot, value);
            any = true;
            TrackHolder(key, comps);
            return;
        }
        any = true;
        fallback!.Add(key, value);
        KeptFallback(key, value);
    }

    public void AddOrUpdate(TKey key, TValue value)
    {
        if (emptied) return;
        if (IsComponentHost)
        {
            var comps = ((IHasComponents)key).Components;
            bool had = comps.Get(slot) is not null;
            comps.Set(slot, value);
            any = true;
            if (!had) TrackHolder(key, comps);
            return;
        }
        any = true;
        fallback!.AddOrUpdate(key, value);
        KeptFallback(key, value);
    }

    public bool Remove(TKey key)
    {
        if (IsComponentHost)
        {
            var comps = ((IHasComponents)key).Components;
            if (comps.Get(slot) is null) return false;
            comps.Set(slot, null);
            return true;
        }
        return fallback!.Remove(key);
    }

    public void Clear()
    {
        any = false;
        if (IsComponentHost)
        {
            lock (holders!)
            {
                for (int i = 0; i < holders.Count; i++)
                    if (holders[i].TryGetTarget(out var key)) ((IHasComponents)key).Components.Set(slot, null);
                holders.Clear();
            }
            return;
        }
        fallback!.Clear();
    }

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
    {
        if (emptied) return Enumerable.Empty<KeyValuePair<TKey, TValue>>().GetEnumerator();
        if (IsComponentHost)
        {
            var all = new List<KeyValuePair<TKey, TValue>>();
            lock (holders!)
                for (int i = 0; i < holders.Count; i++)
                    if (holders[i].TryGetTarget(out var key) && ((IHasComponents)key).Components.Get(slot) is TValue value)
                        all.Add(new(key, value));
            return all.GetEnumerator();
        }
        return ((IEnumerable<KeyValuePair<TKey, TValue>>)fallback!).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    void TrackHolder(TKey key, Components comps)
    {
        lock (holders!)
        {
            if (holders.Count > 64 && (holders.Count & 63) == 0)
                holders.RemoveAll(static w => !w.TryGetTarget(out _));
            holders.Add(new WeakReference<TKey>(key));
        }
        if (emptied) comps.Set(slot, null);
    }

    TValue KeptFallback(TKey key, TValue value)
    {
        if (emptied) fallback!.Remove(key);
        return value;
    }

    void RuleTables.IEmptied.Empty()
    {
        emptied = true;
        Clear();
    }
}

/// <summary>The rule tables of this load of the module.</summary>
public static class RuleTables
{
    public interface IEmptied
    {
        void Empty();
    }

    static readonly List<WeakReference<IEmptied>> tables = [];
    static bool emptied;

    internal static void Register(IEmptied table)
    {
        lock (tables)
        {
            if (!emptied)
            {
                tables.RemoveAll(t => !t.TryGetTarget(out _));
                tables.Add(new(table));
                return;
            }
        }
        table.Empty();
    }

    public static void Empty()
    {
        List<IEmptied> all = [];
        lock (tables)
        {
            emptied = true;
            foreach (var weak in tables)
                if (weak.TryGetTarget(out var table)) all.Add(table);
            tables.Clear();
        }
        foreach (var table in all) table.Empty();
    }
}

/// <summary>Typed entity-component slot store (<see cref="IHasComponents"/>): O(1) lock-free array lookup, emptied on module unload.</summary>
public sealed class Store<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>, RuleTables.IEmptied
    where TKey : class, IHasComponents where TValue : class?
{
    readonly int slot = Components.NewSlot();
    readonly List<WeakReference<TKey>> holders = [];
    volatile bool emptied;

    public Store() => RuleTables.Register(this);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (!emptied && key.Components.Get(slot) is TValue found) { value = found; return true; }
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TValue GetValue(TKey key, Func<TKey, TValue> create)
    {
        if (emptied) return create(key);
        var comps = key.Components;
        if (comps.Get(slot) is TValue found) return found;
        bool made = false;
        var value = comps.GetOrAdd(slot, () => { made = true; return create(key); });
        if (made) Held(key);
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TValue GetOrCreateValue(TKey key) => GetValue(key, static _ => Activator.CreateInstance<TValue>());

    public void Add(TKey key, TValue value)
    {
        if (key.Components.Get(slot) is not null) throw new ArgumentException("The key already has a value.");
        AddOrUpdate(key, value);
    }

    public void AddOrUpdate(TKey key, TValue value)
    {
        if (emptied) return;
        bool had = key.Components.Get(slot) is not null;
        key.Components.Set(slot, value);
        if (!had) Held(key);
    }

    public bool Remove(TKey key)
    {
        if (key.Components.Get(slot) is null) return false;
        key.Components.Set(slot, null);
        return true;
    }

    public void Clear()
    {
        lock (holders)
        {
            for (int i = 0; i < holders.Count; i++)
                if (holders[i].TryGetTarget(out var key)) key.Components.Set(slot, null);
            holders.Clear();
        }
    }

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
    {
        List<KeyValuePair<TKey, TValue>> all = [];
        lock (holders)
            for (int i = 0; i < holders.Count; i++)
                if (holders[i].TryGetTarget(out var key) && key.Components.Get(slot) is TValue value) all.Add(new(key, value));
        return all.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    void Held(TKey key)
    {
        lock (holders)
        {
            if (holders.Count > 64 && (holders.Count & 63) == 0) holders.RemoveAll(static w => !w.TryGetTarget(out _));
            holders.Add(new(key));
        }
        if (emptied) key.Components.Set(slot, null);
    }

    void RuleTables.IEmptied.Empty()
    {
        emptied = true;
        Clear();
    }
}
