using System.Runtime.CompilerServices;

/// <summary>
/// 1:1 port of Path of Exile's native <c>EntityManager</c> (<c>World + 0xa18</c>, <c>0x141ec5880</c>, <c>0x141ec6010</c>,
/// <c>0x141ec6690</c>, <c>0x141ec6a70</c>, <c>0x141ec7350</c>).
/// Maintains:
/// <list type="bullet">
/// <item>O(1) <see cref="FindById(uint)"/> across both awake and dormant entities</item>
/// <item>Deterministic ascending-ID sorted awake entity list for <see cref="World.Update"/></item>
/// <item>Dormant/sleeping entity storage for out-of-wake-zone entities (0 CPU/tick)</item>
/// <item>Deferred <c>PendingDestroy</c> queue flushed cleanly at frame boundaries</item>
/// </list>
/// </summary>
public sealed class EntityManager
{
    readonly Dictionary<uint, Entity> byId = [];
    readonly List<Entity> awakeSorted = [];
    readonly List<Entity> monstersSorted = [];
    readonly List<Entity> buriedMonstersSorted = [];
    readonly Dictionary<uint, Entity> dormant = [];
    readonly List<Entity> pendingDestroy = [];
    readonly List<Entity> destroyScratch = [];
    bool awakeDirty;
    bool monstersDirty;
    bool buriedDirty;

    public event Action<Entity>? EntityAdded;
    public event Action<Entity>? EntityRemoved;

    public int TotalCount => byId.Count;
    public int AwakeCount => awakeSorted.Count;
    public int DormantCount => dormant.Count;
    public int MonsterCount => monstersSorted.Count;
    public int BuriedMonsterCount => buriedMonstersSorted.Count;

    /// <summary>Enumerates every registered entity (both awake and dormant).</summary>
    public IEnumerable<Entity> AllEntities => byId.Values;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Exists(uint id) => byId.ContainsKey(id);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Exists(EntityId id) => byId.ContainsKey(id.Value);

    /// <summary>Native <c>EntityManager::FindById</c> (<c>0x141ec5880</c>): O(1) lookup across awake and dormant entities.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity? FindById(uint id) => byId.TryGetValue(id, out var e) ? e : null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity? FindById(EntityId id) => FindById(id.Value);

    /// <summary>
    /// Registers an <see cref="Entity"/> into this manager, runs <see cref="Entity.PostCreate"/>, and places it
    /// into either the awake list or dormant map (<c>EntityManager::AddEntity</c>, <c>0x141ec6010</c>).
    /// </summary>
    public Entity AddEntity(Entity entity, bool awake = true)
    {
        if (byId.TryGetValue(entity.Id, out var existing))
        {
            if (ReferenceEquals(existing, entity)) return entity;
            RemoveEntityNow(existing);
        }

        byId[entity.Id] = entity;
        if (entity.MonsterComp is not null)
        {
            if ((entity.Flags & EntityFlags.Buried) != 0)
            {
                buriedMonstersSorted.Add(entity);
                buriedDirty = true;
            }
            else
            {
                monstersSorted.Add(entity);
                monstersDirty = true;
            }
        }
        if (awake)
        {
            entity.Flags |= EntityFlags.InWakeZone;
            awakeSorted.Add(entity);
            awakeDirty = true;
        }
        else
        {
            entity.Flags &= ~EntityFlags.InWakeZone;
            dormant[entity.Id] = entity;
        }

        entity.PostCreate();
        EntityAdded?.Invoke(entity);
        return entity;
    }

    /// <summary>Moves a dormant entity into the active awake set (<c>ObjectInWakeZone</c>, <c>0x141ec7350</c>).</summary>
    public void WakeEntity(Entity entity)
    {
        if (entity.IsDestructing || entity.IsPendingDestroy) return;
        if ((entity.Flags & EntityFlags.InWakeZone) != 0) return;
        dormant.Remove(entity.Id);
        entity.Flags |= EntityFlags.InWakeZone;
        awakeSorted.Add(entity);
        awakeDirty = true;
    }

    /// <summary>Moves an awake entity out of the wake zone into the dormant set (0 CPU/tick).</summary>
    public void SleepEntity(Entity entity)
    {
        if ((entity.Flags & EntityFlags.InWakeZone) == 0) return;
        entity.Flags &= ~EntityFlags.InWakeZone;
        awakeSorted.Remove(entity);
        if (entity.IsAliveInWorld && byId.ContainsKey(entity.Id))
            dormant[entity.Id] = entity;
    }

    internal void QueueDestroy(Entity entity) => pendingDestroy.Add(entity);

    /// <summary>
    /// Native <c>EntityManager::FlushPendingDestroy</c> (<c>0x141ec6690</c>): tears down every queued entity safely
    /// outside active entity iteration.
    /// </summary>
    public void FlushPendingDestroy()
    {
        if (pendingDestroy.Count == 0) return;
        destroyScratch.Clear();
        destroyScratch.AddRange(pendingDestroy);
        pendingDestroy.Clear();

        for (int i = 0; i < destroyScratch.Count; i++)
            RemoveEntityNow(destroyScratch[i]);
        destroyScratch.Clear();
    }

    /// <summary>Immediate removal by ID (used when tearing down a departing player or cleaning up explicitly).</summary>
    public bool RemoveById(uint id)
    {
        if (!byId.TryGetValue(id, out var entity)) return false;
        RemoveEntityNow(entity);
        return true;
    }

    void RemoveEntityNow(Entity entity)
    {
        if (entity.IsDestructing) return;
        entity.Teardown();
        byId.Remove(entity.Id);
        if (entity.MonsterComp is not null)
        {
            if ((entity.Flags & EntityFlags.Buried) != 0)
                buriedMonstersSorted.Remove(entity);
            else
                monstersSorted.Remove(entity);
        }
        if ((entity.Flags & EntityFlags.InWakeZone) != 0)
        {
            entity.Flags &= ~EntityFlags.InWakeZone;
            awakeSorted.Remove(entity);
        }
        else
        {
            dormant.Remove(entity.Id);
        }
        EntityRemoved?.Invoke(entity);
    }

    /// <summary>
    /// Returns awake entities in deterministic ascending <see cref="Entity.Id"/> order (mirrors <c>std::map</c>
    /// traversal in <c>World::Update</c>, <c>0x14218a650</c>).
    /// </summary>
    public ReadOnlySpan<Entity> AwakeEntities()
    {
        if (awakeDirty)
        {
            awakeSorted.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            awakeDirty = false;
        }
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(awakeSorted);
    }

    internal List<Entity> RawMonstersList => monstersSorted;
    internal void EnsureMonstersSorted()
    {
        if (monstersDirty)
        {
            monstersSorted.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            monstersDirty = false;
        }
    }

    /// <summary>Returns all registered monster entities (both awake and asleep) in deterministic ascending ID order.</summary>
    public ReadOnlySpan<Entity> MonsterEntities()
    {
        EnsureMonstersSorted();
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(monstersSorted);
    }

    /// <summary>Returns all buried/unemerged dormant monster entities in deterministic ascending ID order.</summary>
    public ReadOnlySpan<Entity> BuriedMonsterEntities()
    {
        if (buriedDirty)
        {
            buriedMonstersSorted.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            buriedDirty = false;
        }
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(buriedMonstersSorted);
    }

    /// <summary>Removes all buried/unemerged monster entities cleanly.</summary>
    public void RemoveAllBuriedMonsters()
    {
        if (buriedMonstersSorted.Count == 0) return;
        destroyScratch.Clear();
        destroyScratch.AddRange(buriedMonstersSorted);
        for (int i = 0; i < destroyScratch.Count; i++)
            RemoveEntityNow(destroyScratch[i]);
        destroyScratch.Clear();
    }

    /// <summary>Removes all monster entities cleanly (used by <see cref="MonsterTable.Clear"/>).</summary>
    public void RemoveAllMonsters()
    {
        if (monstersSorted.Count == 0) return;
        destroyScratch.Clear();
        destroyScratch.AddRange(monstersSorted);
        for (int i = 0; i < destroyScratch.Count; i++)
            RemoveEntityNow(destroyScratch[i]);
        destroyScratch.Clear();
    }

    /// <summary>Returns all entity IDs matching <paramref name="flagFilter"/> in deterministic ascending order.</summary>
    public EntityId[] Ids(EntityFlags flagFilter = EntityFlags.None)
    {
        var result = new List<EntityId>(byId.Count);
        foreach (var (id, entity) in byId)
        {
            if (flagFilter == EntityFlags.None || (entity.Flags & flagFilter) != 0)
                result.Add(new EntityId(id));
        }
        result.Sort();
        return [.. result];
    }
}
