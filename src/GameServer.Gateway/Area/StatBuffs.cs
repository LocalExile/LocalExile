/// <summary>
/// Buffs on an area's entity that add stats while it is in that area, for as long as their owner keeps them (no
/// duration); a new area starts without them. Each owner (any object: a module's, a mod's) holds one set of stats per
/// entity. A change is made in the area's next frame (GameArea.Defer), from any thread, and raises
/// <see cref="StatBuffsChanged"/> for the entity, whose stats are built again in that frame's Stats phase. No client buff
/// is shown: the stats themselves are.
/// </summary>
public static class AreaStatBuffs
{
    static readonly object Key = new();

    // Keep the owner on the component itself. An entrant can build its creation snapshot
    // while the same numeric id still has its previous occupant's effects.
    sealed class Grants(Player.AreaRegistration? recipient)
        : Dictionary<object, IReadOnlyDictionary<uint, int>>(ReferenceEqualityComparer.Instance)
    {
        public Player.AreaRegistration? Recipient { get; } = recipient;
    }

    static Store<Grants> Buffs(GameArea area) => area.Store<Grants>(Key);

    static Grants? PlayerGrants(GameArea area, Player player)
    {
        var id = new EntityId(player.Id);
        if (!Buffs(area).TryGet(id, out var grants)) return null;
        // A numeric grant can create the component before the first admission.
        // PlayerEntity stays bound across a gap while this component exists.
        var recipient = grants.Recipient ?? area.PlayerEntity(id);
        return recipient is null || recipient == player.Registration.Entity ? grants : null;
    }

    /// <summary>Changes the owner's stats on the entity (by stat id) in the area's next frame; left empty, they are removed.</summary>
    public static void ChangeStatBuff(this GameArea area, EntityId entity, object owner, Action<Dictionary<uint, int>> change) =>
        ChangeStatBuff(area, entity, owner, change, area.PlayerEntity(entity));

    static void ChangeStatBuff(GameArea area, EntityId entity, object owner, Action<Dictionary<uint, int>> change,
        Player.AreaRegistration? recipient)
    {
        bool Current(bool commit = false)
        {
            if (area.PlayerEntity(entity) is { } admitted) return admitted == recipient;
            if (recipient is null) return true;
            if (!recipient.CurrentEntity(area)) return false;
            if (commit) area.TrackEntrant(entity, recipient);
            return true;
        }
        if (recipient is null) area.Defer(Apply);
        else area.DeferPlayerEffect(entity, recipient, Apply);

        void Apply(GameArea a)
        {
            if (!Current()) return;
            var store = Buffs(a);
            var buffs = store.Get(entity);
            var stats = buffs is not null && buffs.TryGetValue(owner, out var had) ? new Dictionary<uint, int>(had) : [];
            // A mod callback may itself replace the recipient. Run it outside the lock,
            // then commit only to the same occupant that requested the change.
            change(stats);
            lock (a.PlayerEntityGate)
            {
                if (!Current(commit: stats.Count != 0)) return;
                if (stats.Count == 0)
                {
                    if (buffs is null || !buffs.Remove(owner)) return;
                    if (buffs.Count == 0) store.Remove(entity);
                }
                else if (buffs is null)
                    store.Set(entity, new(recipient) { [owner] = stats });
                else buffs[owner] = stats;
            }
            a.Events.Raise(new StatBuffsChanged(entity));
        }
    }

    /// <summary>The owner's stats on the entity, replacing what it had (in the area's next frame); empty removes them.</summary>
    public static void SetStatBuff(this GameArea area, EntityId entity, object owner, IReadOnlyDictionary<uint, int> stats) =>
        SetStatBuff(area, entity, area.PlayerEntity(entity), owner, new(stats));

    /// <summary>Preserve the intended player even if admission follows the request.</summary>
    public static void SetStatBuffForPlayer(this GameArea area, Player player, object owner, IReadOnlyDictionary<uint, int> stats) =>
        area.SetStatBuffForEntity(new(player.Id), player.Registration.Entity, owner, stats);

    public static void SetStatBuffForEntity(this GameArea area, EntityId id, Player.AreaRegistration recipient,
        object owner, IReadOnlyDictionary<uint, int> stats)
    {
        // Enumeration can reenter registration. Only route the private copy under the gate.
        var copy = new Dictionary<uint, int>(stats);
        lock (area.PlayerEntityGate)
        {
            // A predecessor can still own effects. Hold this entrant's grants separately
            // until admission resolves ownership, allowing expiry to withdraw them meanwhile.
            if ((recipient.EntryStats is not null || area.PlayerEntity(id) is { } previous && previous != recipient)
                && recipient.CurrentEntity(area))
            {
                (recipient.EntryStats ??= new(ReferenceEqualityComparer.Instance))[owner] = copy;
                return;
            }
            SetStatBuff(area, id, recipient, owner, copy);
        }
    }

    static void SetStatBuff(GameArea area, EntityId entity, Player.AreaRegistration? recipient,
        object owner, Dictionary<uint, int> copy) =>
        ChangeStatBuff(area, entity, owner, s =>
        {
            s.Clear();
            foreach (var (id, value) in copy) s[id] = value;
        }, recipient);

    /// <summary>Takes the owner's stats off the entity (in the area's next frame).</summary>
    public static void RemoveStatBuff(this GameArea area, EntityId entity, object owner) =>
        area.RemoveStatBuff(entity, owner, area.PlayerEntity(entity));

    public static void RemoveStatBuff(this GameArea area, EntityId entity, object owner,
        Player.AreaRegistration? recipient)
    {
        if (recipient is not null)
            lock (area.PlayerEntityGate)
                if (recipient.EntryStats?.Remove(owner) == true) return;
        area.Defer(a =>
        {
            var store = Buffs(a);
            lock (a.PlayerEntityGate)
            {
                if (a.PlayerEntity(entity) != recipient || !store.TryGet(entity, out var buffs) || !buffs.Remove(owner)) return;
                if (buffs.Count == 0) store.Remove(entity);
            }
            a.Events.Raise(new StatBuffsChanged(entity));
        });
    }

    /// <summary>True when the entity currently holds at least one stat buff in this area (zero allocation).</summary>
    public static bool HasStatBuffs(this GameArea area, EntityId entity) =>
        Buffs(area).TryGet(entity, out var buffs) && buffs.Count > 0;

    /// <summary>The owner's stats on the entity as of the last frame, null when none.</summary>
    public static IReadOnlyDictionary<uint, int>? StatBuff(this GameArea area, EntityId entity, object owner) =>
        Buffs(area).TryGet(entity, out var buffs) ? buffs.GetValueOrDefault(owner) : null;

    /// <summary>Combined value of one area-buff stat without building the full combined dictionary.</summary>
    public static int StatBuffValue(this GameArea area, EntityId entity, uint stat)
    {
        if (!Buffs(area).TryGet(entity, out var buffs)) return 0;
        return Value(buffs, stat);
    }

    /// <summary>A conditional player stat must use the same grants as the full creation snapshot.</summary>
    public static int PlayerStatBuffValue(this GameArea area, Player player, uint stat) =>
        PlayerGrants(area, player) is { } buffs ? Value(buffs, stat) : 0;

    static int Value(Grants buffs, uint stat)
    {
        int value = 0;
        foreach (var stats in buffs.Values)
            value = (int)Math.Clamp((long)value + stats.GetValueOrDefault(stat), int.MinValue, int.MaxValue);
        return value;
    }

    /// <summary>Returns the entity's combined stat buffs, or null when none are active (zero allocation when 0 or 1 buff is active).</summary>
    public static IReadOnlyDictionary<uint, int>? CombinedStatBuffs(this GameArea area, EntityId entity)
    {
        if (!Buffs(area).TryGet(entity, out var buffs) || buffs.Count == 0) return null;
        if (buffs.Count == 1)
        {
            foreach (var only in buffs.Values) return only;
        }
        var combined = new Dictionary<uint, int>();
        AddStatBuffs(area, entity, combined);
        return combined;
    }

    /// <summary>Adds every stat buff on the entity into <paramref name="into"/>.</summary>
    public static void AddStatBuffs(this GameArea area, EntityId entity, IDictionary<uint, int> into) =>
        Add(Buffs(area).Get(entity), into);

    public static void AddPlayerStatBuffs(this GameArea area, Player player, IDictionary<uint, int> into) =>
        Add(PlayerGrants(area, player), into);

    static void Add(Grants? buffs, IDictionary<uint, int> into)
    {
        if (buffs is null) return;
        foreach (var stats in buffs.Values)
            foreach (var (id, value) in stats)
                into[id] = (int)Math.Clamp((into.TryGetValue(id, out int had) ? had : 0L) + value, int.MinValue, int.MaxValue);
    }
}

/// <summary>An entity's stat buffs changed (AreaStatBuffs).</summary>
public readonly record struct StatBuffsChanged(EntityId Entity);
