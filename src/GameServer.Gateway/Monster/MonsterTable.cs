using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// An area's awake monsters, by id: the area's frame owns them (Debug builds check that only it adds or removes one). A
/// monster put here has its stat changes listed for the world's Stats phase (<see cref="TakeMarked"/>), so the phase steps
/// only the monsters a change marked, never all of them.
/// </summary>
public sealed class MonsterTable(GameArea area) : SortedDictionary<uint, SpawnedMonster>
{
    readonly ConcurrentDictionary<SpawnedMonster, byte> marked = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<uint, SpawnedMonster> byId = new();

    public new SpawnedMonster this[uint id]
    {
        get => byId[id];
        set
        {
            area.AssertOwner();
            if (byId.TryGetValue(id, out var previous) && ReferenceEquals(previous, value)) previous = null;
            if (previous is not null) Detach(id, previous);
            base[id] = value;
            byId[id] = value;
            Join(id, value);
            area.MonstersVersion++;
            previous?.OnLeftArea(area, id);
        }
    }

    public new bool TryGetValue(uint id, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out SpawnedMonster value) =>
        byId.TryGetValue(id, out value!);

    public new bool ContainsKey(uint id) => byId.ContainsKey(id);

    public SpawnedMonster? GetValueOrDefault(uint id) => byId.GetValueOrDefault(id);

    // Adding, replacing or removing a body changes which monsters are alive, so the living-monster cache
    // (GameArea.SyncLivingMonsters) must rebuild even when the table's count comes back to the same value.
    public new void Add(uint id, SpawnedMonster monster) { area.AssertOwner(); base.Add(id, monster); byId.Add(id, monster); Join(id, monster); area.MonstersVersion++; }

    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        if (ContainsKey(id)) return false;
        Add(id, monster);
        return true;
    }

    public new bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, out SpawnedMonster monster)
    {
        area.AssertOwner();
        if (!byId.TryGetValue(id, out monster!) || !base.Remove(id)) return false;
        byId.Remove(id);
        Detach(id, monster);
        area.Grid.Remove(new(id));
        area.MonstersVersion++;
        monster.OnLeftArea(area, id);
        return true;
    }

    public new void Clear()
    {
        area.AssertOwner();
        var departing = this.ToArray();
        foreach (var (id, monster) in departing)
        {
            Detach(id, monster);
            area.Grid.Remove(new(id));
        }
        base.Clear();
        byId.Clear();
        marked.Clear();
        area.MonstersVersion++;
        foreach (var (id, monster) in departing) monster.OnLeftArea(area, id);
    }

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
