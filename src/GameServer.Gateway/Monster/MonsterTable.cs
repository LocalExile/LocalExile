using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// An area's awake monsters, by id, in ascending id order: the area's frame owns them (Debug builds check that only it
/// adds or removes one). A monster put here has its stat changes listed for the world's Stats phase
/// (<see cref="TakeMarked"/>), so the phase steps only the monsters a change marked, never all of them.
/// </summary>
public sealed class MonsterTable(GameArea area) : IDictionary<uint, SpawnedMonster>, IReadOnlyDictionary<uint, SpawnedMonster>
{
    readonly ConcurrentDictionary<SpawnedMonster, byte> marked = new(ReferenceEqualityComparer.Instance);
    readonly SortedDictionary<uint, SpawnedMonster> ordered = new();
    readonly Dictionary<uint, SpawnedMonster> byId = new();

    public SpawnedMonster this[uint id]
    {
        get => byId[id];
        set
        {
            area.AssertOwner();
            if (byId.TryGetValue(id, out var previous) && ReferenceEquals(previous, value)) previous = null;
            if (previous is not null) Detach(id, previous);
            ordered[id] = value;
            byId[id] = value;
            Join(id, value);
            area.MonstersVersion++;
            previous?.OnLeftArea(area, id);
        }
    }

    public int Count => byId.Count;
    public bool IsReadOnly => false;
    public ICollection<uint> Keys => ordered.Keys;
    public ICollection<SpawnedMonster> Values => ordered.Values;

    IEnumerable<uint> IReadOnlyDictionary<uint, SpawnedMonster>.Keys => ordered.Keys;
    IEnumerable<SpawnedMonster> IReadOnlyDictionary<uint, SpawnedMonster>.Values => ordered.Values;

    public bool TryGetValue(uint id, [MaybeNullWhen(false)] out SpawnedMonster value) =>
        byId.TryGetValue(id, out value!);

    public bool ContainsKey(uint id) => byId.ContainsKey(id);

    public SpawnedMonster? GetValueOrDefault(uint id) => byId.GetValueOrDefault(id);

    // Adding, replacing or removing a body changes which monsters are alive, so the living-monster cache
    // (GameArea.SyncLivingMonsters) must rebuild even when the table's count comes back to the same value.
    public void Add(uint id, SpawnedMonster monster)
    {
        area.AssertOwner();
        ordered.Add(id, monster);
        byId.Add(id, monster);
        Join(id, monster);
        area.MonstersVersion++;
    }

    public void Add(KeyValuePair<uint, SpawnedMonster> item) => Add(item.Key, item.Value);

    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        if (ContainsKey(id)) return false;
        Add(id, monster);
        return true;
    }

    public bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, out SpawnedMonster monster)
    {
        area.AssertOwner();
        if (!byId.TryGetValue(id, out monster!) || !ordered.Remove(id)) return false;
        byId.Remove(id);
        Detach(id, monster);
        area.Grid.Remove(new(id));
        area.MonstersVersion++;
        monster.OnLeftArea(area, id);
        return true;
    }

    public bool Remove(KeyValuePair<uint, SpawnedMonster> item) =>
        TryGetValue(item.Key, out var value)
        && EqualityComparer<SpawnedMonster>.Default.Equals(value, item.Value)
        && Remove(item.Key);

    public void Clear()
    {
        area.AssertOwner();
        var departing = this.ToArray();
        foreach (var (id, monster) in departing)
        {
            Detach(id, monster);
            area.Grid.Remove(new(id));
        }
        ordered.Clear();
        byId.Clear();
        marked.Clear();
        area.MonstersVersion++;
        foreach (var (id, monster) in departing) monster.OnLeftArea(area, id);
    }

    public bool Contains(KeyValuePair<uint, SpawnedMonster> item) =>
        TryGetValue(item.Key, out var value)
        && EqualityComparer<SpawnedMonster>.Default.Equals(value, item.Value);

    public void CopyTo(KeyValuePair<uint, SpawnedMonster>[] array, int arrayIndex) =>
        ((ICollection<KeyValuePair<uint, SpawnedMonster>>)ordered).CopyTo(array, arrayIndex);

    public SortedDictionary<uint, SpawnedMonster>.Enumerator GetEnumerator() => ordered.GetEnumerator();

    IEnumerator<KeyValuePair<uint, SpawnedMonster>> IEnumerable<KeyValuePair<uint, SpawnedMonster>>.GetEnumerator() =>
        ordered.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)ordered).GetEnumerator();

    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.IsReadOnly => false;
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.Add(KeyValuePair<uint, SpawnedMonster> item) => Add(item.Key, item.Value);
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.Remove(KeyValuePair<uint, SpawnedMonster> item) => Remove(item);
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.CopyTo(KeyValuePair<uint, SpawnedMonster>[] array, int arrayIndex) =>
        CopyTo(array, arrayIndex);
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.Contains(KeyValuePair<uint, SpawnedMonster> item) => Contains(item);

    void IDictionary<uint, SpawnedMonster>.Add(uint key, SpawnedMonster value) => Add(key, value);
    bool IDictionary<uint, SpawnedMonster>.Remove(uint key) => Remove(key);
    bool IDictionary<uint, SpawnedMonster>.ContainsKey(uint key) => ContainsKey(key);
    bool IDictionary<uint, SpawnedMonster>.TryGetValue(uint key, out SpawnedMonster value) => TryGetValue(key, out value!);

    void Detach(uint id, SpawnedMonster monster)
    {
        if (monster.Binding is { } current && ReferenceEquals(current.Area, area) && current.Id != id) return;
        marked.TryRemove(monster, out _);
        // A transfer can attach the body to the next area before the old table lets go.
        if (!ReferenceEquals(monster.StatsMarked, marked)) return;
        monster.StatsMarked = null;
        monster.binding = null;
        monster.LifeChanged = null;
        monster.LifeReservedChanged = null;
    }

    // Its marks come here from now on, a monster new to the table is stepped once (its first build), and it is in the
    // area's grid at once, not only from the next movement phase.
    void Join(uint id, SpawnedMonster monster)
    {
        if (!monster.Dead) area.Grid.Set(new(id), monster.Walk.Position(area.Time), monster.StopRange);
        else area.Grid.Remove(new(id));
        if (monster.Binding is not { } current || !ReferenceEquals(current.Area, area) || current.Id != id)
            monster.binding = new(area, id);
        monster.StatsMarked = marked;
        monster.LifeChanged = () =>
        {
            if (monster.Life == 0) monster.LastLifeEndedAt = area.Time;
            area.Life.Changed(id, monster);
        };
        monster.LifeReservedChanged = () => area.Life.Changed(id, monster, InstanceProtocol.LifeReasonClamp);
        marked.TryAdd(monster, 0);
    }

    /// <summary>The monsters whose stats a change marked since the last call, taken off the list.</summary>
    public List<SpawnedMonster> TakeMarked()
    {
        var taken = new List<SpawnedMonster>(marked.Count);
        foreach (var monster in marked.Keys)
            if (marked.TryRemove(monster, out _)) taken.Add(monster);
        return taken;
    }
}
