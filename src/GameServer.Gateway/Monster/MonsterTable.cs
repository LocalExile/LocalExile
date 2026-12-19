using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Zero-duplicate-storage projection over <see cref="World.EntityManager"/> for monster entities:
/// O(1) lookup by wire ID, deterministic ascending-ID contiguous iteration, and single-source-of-truth lifecycle
/// inside <see cref="World.EntityManager"/> (no separate <c>SortedDictionary</c> backing map).
/// </summary>
public sealed class MonsterTable(World world) : IDictionary<uint, SpawnedMonster>, IReadOnlyDictionary<uint, SpawnedMonster>
{
    readonly ConcurrentDictionary<SpawnedMonster, byte> marked = new(ReferenceEqualityComparer.Instance);

    public int Count => world.EntityManager.MonsterCount;
    public bool IsReadOnly => false;

    public SpawnedMonster this[uint id]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var e = world.EntityManager.FindById(id);
            if (e is not null && (e.Flags & EntityFlags.Buried) == 0 && e.MonsterComp is { } mc)
                return mc.Body;
            throw new KeyNotFoundException($"Monster 0x{id:x} not found in World.EntityManager.");
        }
        set { world.AssertOwner(); Join(id, value); world.MonstersVersion++; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(uint id) =>
        world.EntityManager.FindById(id) is { MonsterComp: not null } e && (e.Flags & EntityFlags.Buried) == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(uint id, [MaybeNullWhen(false)] out SpawnedMonster monster)
    {
        if (world.EntityManager.FindById(id) is { MonsterComp: { } mc } e && (e.Flags & EntityFlags.Buried) == 0)
        {
            monster = mc.Body;
            return true;
        }
        monster = null;
        return false;
    }

    public void Add(uint id, SpawnedMonster monster)
    {
        world.AssertOwner();
        if (ContainsKey(id)) throw new ArgumentException($"Monster 0x{id:x} already exists.");
        Join(id, monster);
        world.MonstersVersion++;
    }

    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        if (ContainsKey(id)) return false;
        Add(id, monster);
        return true;
    }

    public bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, [MaybeNullWhen(false)] out SpawnedMonster monster)
    {
        world.AssertOwner();
        var entity = world.EntityManager.FindById(id);
        if (entity?.MonsterComp is not { } mc || (entity.Flags & EntityFlags.Buried) != 0)
        {
            monster = null;
            return false;
        }
        monster = mc.Body;
        marked.TryRemove(monster, out _);
        world.EntityManager.RemoveById(id);
        world.SpatialGrid.Remove(new(id));
        if (ReferenceEquals(monster.Entity?.World, world))
            monster.Entity = null;
        world.MonstersVersion++;
        return true;
    }

    public void Clear()
    {
        world.AssertOwner();
        var span = world.EntityManager.MonsterEntities();
        for (int i = 0; i < span.Length; i++)
        {
            var m = span[i].MonsterComp!.Body;
            if (ReferenceEquals(m.Entity?.World, world))
                m.Entity = null;
        }
        world.EntityManager.RemoveAllMonsters();
        marked.Clear();
        world.MonstersVersion++;
    }

    void Join(uint id, SpawnedMonster monster)
    {
        monster.ObjectId = id;
        monster.PositionedComp.SpatialPayload = monster;
        monster.MagicPropsComp.Rarity = monster.Rarity;

        var flags = EntityFlags.IsMonster | (monster.OwnerId.HasValue ? EntityFlags.IsMinion : EntityFlags.None);
        var entity = new Entity(world, id, flags, monster.Variety?.Id) { ExtensionComponents = monster.Components };
        entity.AddComponent(monster.PositionedComp);
        entity.AddComponent(monster.StatsComp);
        entity.AddComponent(monster.LifeComp);
        entity.AddComponent(monster.BuffsComp);
        entity.AddComponent(monster.ActorComp);
        entity.AddComponent(monster.PathfindingComp);
        entity.AddComponent(monster.MovementComp);
        entity.AddComponent(new MonsterComponent(monster));
        entity.AddComponent(monster.MagicPropsComp);
        entity.AddComponent(monster.AiComp);
        entity.AddComponent(new AnimatedComponent(monster.Variety?.AnimatedObject));
        entity.AddComponent(new BaseEventsComponent());

        world.EntityManager.AddEntity(entity, awake: !monster.Asleep);
        if (monster.Dead)
            monster.PositionedComp.RemoveFromWorld();
        monster.Entity = entity;

        monster.StatsMarked = marked;
        monster.LifeChanged = () =>
        {
            if (monster.Life == 0) monster.LastLifeEndedAt = world.Time;
            world.Life.Changed(id);
        };
        monster.LifeReservedChanged = () => world.Life.Changed(id, InstanceProtocol.LifeReasonClamp);
        marked.TryAdd(monster, 0);
    }

    public List<SpawnedMonster> TakeMarked()
    {
        var taken = new List<SpawnedMonster>(marked.Count);
        foreach (var monster in marked.Keys)
            if (marked.TryRemove(monster, out _)) taken.Add(monster);
        return taken;
    }

    // ---- Deterministic ascending-ID enumeration backed directly by EntityManager ----

    public ICollection<uint> Keys
    {
        get
        {
            var span = world.EntityManager.MonsterEntities();
            var keys = new uint[span.Length];
            for (int i = 0; i < span.Length; i++) keys[i] = span[i].Id;
            return keys;
        }
    }

    public ICollection<SpawnedMonster> Values
    {
        get
        {
            var span = world.EntityManager.MonsterEntities();
            var vals = new SpawnedMonster[span.Length];
            for (int i = 0; i < span.Length; i++) vals[i] = span[i].MonsterComp!.Body;
            return vals;
        }
    }

    IEnumerable<uint> IReadOnlyDictionary<uint, SpawnedMonster>.Keys => Keys;
    IEnumerable<SpawnedMonster> IReadOnlyDictionary<uint, SpawnedMonster>.Values => Values;

    public void Add(KeyValuePair<uint, SpawnedMonster> item) => Add(item.Key, item.Value);
    public bool Contains(KeyValuePair<uint, SpawnedMonster> item) => TryGetValue(item.Key, out var m) && ReferenceEquals(m, item.Value);
    public bool Remove(KeyValuePair<uint, SpawnedMonster> item) => Contains(item) && Remove(item.Key);
    public void CopyTo(KeyValuePair<uint, SpawnedMonster>[] array, int arrayIndex)
    {
        var span = world.EntityManager.MonsterEntities();
        for (int i = 0; i < span.Length; i++)
            array[arrayIndex + i] = new(span[i].Id, span[i].MonsterComp!.Body);
    }

    /// <summary>Zero-allocation struct enumerator walking <see cref="EntityManager"/>'s sorted monster entities directly.</summary>
    public Enumerator GetEnumerator()
    {
        world.EntityManager.EnsureMonstersSorted();
        return new Enumerator(world.EntityManager.RawMonstersList);
    }

    IEnumerator<KeyValuePair<uint, SpawnedMonster>> IEnumerable<KeyValuePair<uint, SpawnedMonster>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator(List<Entity> entities) : IEnumerator<KeyValuePair<uint, SpawnedMonster>>
    {
        int index = -1;
        public KeyValuePair<uint, SpawnedMonster> Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var e = entities[index];
                return new KeyValuePair<uint, SpawnedMonster>(e.Id, e.MonsterComp!.Body);
            }
        }
        object IEnumerator.Current => Current;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext() => ++index < entities.Count;
        public void Reset() => index = -1;
        public void Dispose() { }
    }
}

/// <summary>
/// Zero-duplicate-storage projection over <see cref="World.EntityManager"/> for buried/unemerged monsters
/// (<see cref="EntityFlags.Buried"/>): O(1) lookup, ascending-ID iteration, zero CPU/tick while dormant.
/// </summary>
public sealed class DormantMonsterTable(World world) : IDictionary<uint, SpawnedMonster>, IReadOnlyDictionary<uint, SpawnedMonster>
{
    public int Count => world.EntityManager.BuriedMonsterCount;
    public bool IsReadOnly => false;

    public SpawnedMonster this[uint id]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var e = world.EntityManager.FindById(id);
            if (e is not null && (e.Flags & EntityFlags.Buried) != 0 && e.MonsterComp is { } mc)
                return mc.Body;
            throw new KeyNotFoundException($"Dormant monster 0x{id:x} not found in World.EntityManager.");
        }
        set { JoinBuried(id, value); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(uint id) =>
        world.EntityManager.FindById(id) is { MonsterComp: not null } e && (e.Flags & EntityFlags.Buried) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(uint id, [MaybeNullWhen(false)] out SpawnedMonster monster)
    {
        if (world.EntityManager.FindById(id) is { MonsterComp: { } mc } e && (e.Flags & EntityFlags.Buried) != 0)
        {
            monster = mc.Body;
            return true;
        }
        monster = null;
        return false;
    }

    public void Add(uint id, SpawnedMonster monster)
    {
        if (ContainsKey(id)) throw new ArgumentException($"Dormant monster 0x{id:x} already exists.");
        JoinBuried(id, monster);
    }

    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        if (ContainsKey(id)) return false;
        JoinBuried(id, monster);
        return true;
    }

    public bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, [MaybeNullWhen(false)] out SpawnedMonster monster)
    {
        var entity = world.EntityManager.FindById(id);
        if (entity?.MonsterComp is not { } mc || (entity.Flags & EntityFlags.Buried) == 0)
        {
            monster = null;
            return false;
        }
        monster = mc.Body;
        world.EntityManager.RemoveById(id);
        if (ReferenceEquals(monster.Entity?.World, world))
            monster.Entity = null;
        return true;
    }

    public void Clear()
    {
        var span = world.EntityManager.BuriedMonsterEntities();
        for (int i = 0; i < span.Length; i++)
        {
            var m = span[i].MonsterComp!.Body;
            if (ReferenceEquals(m.Entity?.World, world))
                m.Entity = null;
        }
        world.EntityManager.RemoveAllBuriedMonsters();
    }

    void JoinBuried(uint id, SpawnedMonster monster)
    {
        monster.ObjectId = id;
        monster.PositionedComp.SpatialPayload = monster;
        monster.MagicPropsComp.Rarity = monster.Rarity;

        var entity = new Entity(world, id, EntityFlags.IsMonster | EntityFlags.Buried, monster.Variety?.Id)
        {
            ExtensionComponents = monster.Components,
        };
        entity.AddComponent(monster.PositionedComp);
        entity.AddComponent(monster.StatsComp);
        entity.AddComponent(monster.LifeComp);
        entity.AddComponent(monster.BuffsComp);
        entity.AddComponent(monster.ActorComp);
        entity.AddComponent(monster.PathfindingComp);
        entity.AddComponent(monster.MovementComp);
        entity.AddComponent(new MonsterComponent(monster));
        entity.AddComponent(monster.MagicPropsComp);
        entity.AddComponent(monster.AiComp);
        entity.AddComponent(new AnimatedComponent(monster.Variety?.AnimatedObject));
        entity.AddComponent(new BaseEventsComponent());

        // Buried monsters are registered dormant (awake: false, 0 CPU/tick) and unlinked from active spatial collision.
        world.EntityManager.AddEntity(entity, awake: false);
        monster.PositionedComp.RemoveFromWorld();
        monster.Entity = entity;
    }

    public ICollection<uint> Keys
    {
        get
        {
            var span = world.EntityManager.BuriedMonsterEntities();
            var keys = new uint[span.Length];
            for (int i = 0; i < span.Length; i++) keys[i] = span[i].Id;
            return keys;
        }
    }

    public ICollection<SpawnedMonster> Values
    {
        get
        {
            var span = world.EntityManager.BuriedMonsterEntities();
            var vals = new SpawnedMonster[span.Length];
            for (int i = 0; i < span.Length; i++) vals[i] = span[i].MonsterComp!.Body;
            return vals;
        }
    }

    IEnumerable<uint> IReadOnlyDictionary<uint, SpawnedMonster>.Keys => Keys;
    IEnumerable<SpawnedMonster> IReadOnlyDictionary<uint, SpawnedMonster>.Values => Values;

    public void Add(KeyValuePair<uint, SpawnedMonster> item) => Add(item.Key, item.Value);
    public bool Contains(KeyValuePair<uint, SpawnedMonster> item) => TryGetValue(item.Key, out var m) && ReferenceEquals(m, item.Value);
    public bool Remove(KeyValuePair<uint, SpawnedMonster> item) => Contains(item) && Remove(item.Key);
    public void CopyTo(KeyValuePair<uint, SpawnedMonster>[] array, int arrayIndex)
    {
        var span = world.EntityManager.BuriedMonsterEntities();
        for (int i = 0; i < span.Length; i++)
            array[arrayIndex + i] = new(span[i].Id, span[i].MonsterComp!.Body);
    }

    public IEnumerator<KeyValuePair<uint, SpawnedMonster>> GetEnumerator()
    {
        var span = world.EntityManager.BuriedMonsterEntities();
        var items = new KeyValuePair<uint, SpawnedMonster>[span.Length];
        for (int i = 0; i < span.Length; i++)
            items[i] = new(span[i].Id, span[i].MonsterComp!.Body);
        return ((IEnumerable<KeyValuePair<uint, SpawnedMonster>>)items).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
