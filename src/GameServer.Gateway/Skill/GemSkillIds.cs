

/// <summary>
/// The skill ids of one character's socketed gems. The client binds skill bar keys by skill id, so each gem keeps its id
/// while it stays socketed, and other gems coming or going never change it: a gem that stays in its socket keeps its id,
/// a gem moved to another socket keeps it too (matched by its skill), even through the cursor, where it is out of the
/// equipment for an update or more, and a new gem takes the lowest id no gem had. A Vaal gem has two skills in its
/// socket (its Vaal skill and its regular skill), each with its own id.
/// </summary>
public sealed class GemSkillIds
{
    public enum SourceKind { SocketedGem, PassiveGrant, WornGrant, ModGrant }

    // Neutral identity state must outlive a Game module replacement: a live actor holds these skill ids.
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, GemSkillIds> ByCharacter = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One source that may grant a skill: its source kind, host, source-local socket and GrantedEffects row. Socketed
    /// gems and passive nodes may inherit an id by skill identity when they move; an item grant stays tied to its
    /// exact host/mod row and cannot take an id from a distinct host.
    /// </summary>
    public readonly record struct Gem(uint Host, int Socket, int Effect, SourceKind Source = SourceKind.SocketedGem)
    {
        public string? GrantKey { get; init; }
        public long GrantRegistration { get; init; }
        // A registration is a lease, not part of a skill's persistent wire identity.
        public bool Equals(Gem other) => Source == other.Source && Effect == other.Effect
            && (Source == SourceKind.ModGrant ? GrantKey == other.GrantKey : Host == other.Host && Socket == other.Socket);
        public override int GetHashCode() => Source == SourceKind.ModGrant
            ? HashCode.Combine(Source, Effect, GrantKey) : HashCode.Combine(Source, Effect, Host, Socket);
        internal bool Revoked => Source == SourceKind.ModGrant && !GameEvents.LiveGrant(GrantRegistration);
    }
    readonly record struct Left(ushort Id, Gem Key);

    Dictionary<Gem, (ushort Id, int Effect)> _byPlace = [];
    // The gems that left the equipment, oldest first: their ids wait for a gem of their skill to come back (a gem moved
    // through the cursor), and go to a new gem only when no id is left that no gem had.
    List<Left> _left = [];
    // An unload can be observed between registrations. Remember the last occupant only while its id is free.
    // These hints never reserve pool space and are bounded by the number of wire ids.
    readonly Dictionary<ushort, string> _unloaded = [];
    readonly Lock _lock = new();

    /// <summary>The ids of <paramref name="gems"/>, in their order, from <paramref name="pool"/> (the ids gem skills may
    /// use, in the order to hand them out); null for a gem when the pool has no free id left. An id that a gem gives up
    /// never goes to another skill's gem in the same call: the skill must first go out as removed, so its aura or
    /// Righteous Fire ends and the skill bar key bound to it does not cast the new gem (a gem swapped into a socket).</summary>
    public IReadOnlyList<ushort?> Assign(IReadOnlyList<Gem> gems, IReadOnlyList<ushort> pool) =>
        Assign(gems, pool, null);

    public IReadOnlyList<ushort?> Assign(IReadOnlyList<Gem> gems, IReadOnlyList<ushort> pool,
        IReadOnlyDictionary<Gem, ushort>? overrides)
    {
        lock (_lock)
        {
            var ids = new ushort?[gems.Count];
            var used = new HashSet<ushort>();
            var rejected = new bool[gems.Count];
            // A conditional grant may have disappeared before its provider unloaded.
            _left.RemoveAll(old =>
            {
                if (!old.Key.Revoked) return false;
                if (old.Key.GrantKey is string key) _unloaded[old.Id] = key;
                return true;
            });
            var reserved = _byPlace.Values.Select(p => p.Id).Concat(_left.Select(l => l.Id)).ToHashSet();
            // Reserve even departing placements until the client has seen their removal.
            if (overrides is not null)
                for (int i = 0; i < gems.Count; i++)
                {
                    var gem = gems[i];
                    if (!overrides.TryGetValue(gem, out ushort id)) continue;
                    if (id is < 0x103 or > 0x3fff || !pool.Contains(id)
                        || reserved.Contains(id) && !(_byPlace.TryGetValue(gem, out var prior) && prior.Id == id)
                            && !_left.Any(l => l.Id == id && l.Key == gem)
                        || !used.Add(id))
                        rejected[i] = true;
                    else ids[i] = id;
                }
            // A gem in the same socket with the same skill keeps its id.
            for (int i = 0; i < gems.Count; i++)
                if (!rejected[i] && ids[i] is null && _byPlace.TryGetValue(gems[i], out var had)
                    && had.Effect == gems[i].Effect && used.Add(had.Id))
                    ids[i] = had.Id;
            // A socketed gem moved to another socket keeps the id of the same skill's gem that left its place: in this
            // call, or earlier (it went through the cursor). Passive and worn sources only return to the same host
            // identity; a same-effect source on another item is a different skill instance.
            var leaving = _byPlace.Where(p => !used.Contains(p.Value.Id))
                .Select(p => new Left(p.Value.Id, p.Key)).ToList();
            var candidates = leaving.Concat(_left).ToList();
            for (int i = 0; i < gems.Count; i++)
                if (!rejected[i] && ids[i] is null && candidates.FindIndex(l => !used.Contains(l.Id) && CanInherit(l.Key, gems[i])) is var at and >= 0)
                {
                    ids[i] = candidates[at].Id;
                    used.Add(candidates[at].Id);
                    candidates.RemoveAt(at);
                }
            // A new gem takes the lowest id no gem had, else the id of the gem that left longest ago. Never an id given up
            // in this call.
            foreach (var old in leaving)
                if (old.Key.Revoked && old.Key.GrantKey is string key) _unloaded[old.Id] = key;
            for (int i = 0; i < gems.Count && _unloaded.Count != 0; i++)
                if (!rejected[i] && ids[i] is null && gems[i].GrantKey is string key
                    && _unloaded.FirstOrDefault(p => p.Value == key).Key is > 0 and var hint
                    && pool.Contains(hint) && used.Add(hint)) ids[i] = hint;
            var spare = new Queue<ushort>(_left.Where(l => !used.Contains(l.Id) && pool.Contains(l.Id)).Select(l => l.Id));
            int next = 0;
            for (int i = 0; i < gems.Count; i++)
            {
                if (rejected[i] || ids[i] is not null) continue;
                while (next < pool.Count && (reserved.Contains(pool[next]) || used.Contains(pool[next]))) next++;
                if (next < pool.Count) ids[i] = pool[next++];
                else if (spare.TryDequeue(out ushort old)) ids[i] = old;
                if (ids[i] is ushort id) used.Add(id);
            }
            foreach (ushort usedId in used) _unloaded.Remove(usedId);
            _left = [.. _left.Concat(leaving).Where(l => !used.Contains(l.Id) && !l.Key.Revoked).DistinctBy(l => l.Id)];
            _byPlace = [];
            for (int i = 0; i < gems.Count; i++)
                if (ids[i] is ushort id) _byPlace[gems[i]] = (id, gems[i].Effect);
            return ids;
        }
    }

    static bool CanInherit(Gem previous, Gem current) =>
        previous.Effect == current.Effect && previous.Source == current.Source && current.Source switch
        {
            SourceKind.SocketedGem => true,
            SourceKind.PassiveGrant => previous.Host == current.Host && previous.Socket == current.Socket,
            SourceKind.ModGrant => previous == current,
            SourceKind.WornGrant => previous.Host == current.Host && previous.Socket == current.Socket,
            _ => false,
        };
}
