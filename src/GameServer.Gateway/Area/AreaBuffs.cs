using System.Collections.Immutable;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// A buff as the client keeps it (S→C 0x1c1, InstanceEntities.AddBuff): its BuffDefinitions row, its source object and
/// the fields the message carries. U68 is the client's f32 duration in seconds (raw bits), F6c its countdown rate. Tag is
/// the server's alone (a game enum's value): two buffs of one row from one source (the client keeps them as two instances).
/// KeepInstance (the server's too): a new duration updates the instance in place, its clock running on (Winter Orb's stages).
/// ReplaceOnRefresh: a KeepInstance buff whose duration is refreshed (Static Strike) rebuilds the same instance in place.
/// </summary>
public sealed record Buff(ushort Row, uint Source = 0, ushort SourceSkill = 0, IReadOnlyList<uint>? Values = null,
    uint? U68 = null, float? F6c = null, ushort? Visual = null, (ushort Id, ushort Action)? ActiveSkill = null,
    bool AuraSource = false, byte? DisplayState = null, ushort? Stacks = null, ushort? U82 = null, IReadOnlyList<uint>? List = null,
    ushort Tag = 0, bool KeepInstance = false)
{
    /// <summary>A KeepInstance buff whose duration is refreshed (Static Strike) rebuilds the same instance in place.</summary>
    public bool ReplaceOnRefresh { get; init; }
    /// <summary>The server's alone: how fast the entity's own debuff expiry rate (Temporal Chains) makes the client count
    /// U68 down, so the buff lasts here as long as it shows there.</summary>
    public double ExpiryRate { get; init; } = 1;
    /// <summary>Aura source radius in grid cells (wire byte, clamped to >= 1 when <see cref="AuraSource"/> is set).</summary>
    public byte AuraRadius { get; init; } = 1;
    /// <summary>Aura source target filter mask (e.g. <c>0x203</c> ally/self, <c>0x4004</c> enemy, <c>0x20202</c> banner).</summary>
    public uint AuraFilter { get; init; }
    /// <summary>Additional auraSource byte written when <see cref="AuraSource"/> is set.</summary>
    public byte AuraExtra8 { get; init; }
    /// <summary>Additional auraSource u16 written when <see cref="AuraSource"/> is set.</summary>
    public ushort AuraExtra16 { get; init; }
    /// <summary>The server's alone: an untimed buff that also goes in its entity's creates
    /// (<see cref="AreaBuffs.TakeForCreate"/>, <see cref="AreaBuffs.ForCreate"/>), for a client buff class that acts
    /// only at the entity's activation, as the Maven's stasis look does (a timed or aura buff is left out of creates).</summary>
    public bool InCreate { get; init; }

    public bool Same(Buff other) => U68 == other.U68 && SameBesidesDuration(other);

    /// <summary>The same buff, its countdown aside (a re-statement that computed its remaining time again).</summary>
    public bool SameBesidesDuration(Buff other) => Row == other.Row && Source == other.Source && SourceSkill == other.SourceSkill
        && F6c == other.F6c && ExpiryRate == other.ExpiryRate && Visual == other.Visual && ActiveSkill == other.ActiveSkill
        && AuraSource == other.AuraSource && DisplayState == other.DisplayState && Stacks == other.Stacks && U82 == other.U82
        && Tag == other.Tag && AuraRadius == other.AuraRadius && AuraFilter == other.AuraFilter
        && AuraExtra8 == other.AuraExtra8 && AuraExtra16 == other.AuraExtra16
        && KeepInstance == other.KeepInstance && ReplaceOnRefresh == other.ReplaceOnRefresh && InCreate == other.InCreate
        && (Values ?? []).SequenceEqual(other.Values ?? []) && (List ?? []).SequenceEqual(other.List ?? []);

    /// <summary>The client's u68: a countdown of this many seconds from the instance's creation.</summary>
    public static uint Seconds(double seconds) => BitConverter.SingleToUInt32Bits((float)Math.Max(0, seconds));

    /// <summary>The bytes of this buff for <paramref name="entity"/> on <paramref name="instance"/>. Shapes every
    /// definition-driven tail field to the exact layout the <c>0x01c1</c> reader expects: <c>IsRecovery</c> rows always
    /// carry exactly <c>GrantedStats.Count</c> u32 values (<see cref="BuffRows.WireValues"/>), <c>__col44</c> rows
    /// always carry u82 (<see cref="BuffRows.WireU82"/>), and rows whose native client behaviour dereferences
    /// <c>Buff+0x80</c> unchecked always receive at least their minimum list words (<see cref="BuffRows.WireList"/>).
    /// Callers can supply or omit any of these safely, as <see cref="BuffRows.Spec"/> does.</summary>
    public byte[] Add(uint entity, ushort instance) => Add(entity, instance, replace: false);

    public byte[] Add(uint entity, ushort instance, bool replace)
    {
        var info = BuffRows.Of(Row);
        byte radius = AuraSource ? Math.Max((byte)1, AuraRadius) : AuraRadius;
        return InstanceEntities.AddBuff(entity, instance, Row, Source, SourceSkill,
            BuffRows.WireValues(info, Values), U68, F6c, Visual, ActiveSkill, AuraSource, DisplayState, Stacks,
            BuffRows.WireU82(info, U82), BuffRows.WireList(info, List),
            replace: replace, auraRadius: radius, auraFilter: AuraFilter, auraExtra8: AuraExtra8, auraExtra16: AuraExtra16);
    }

    /// <summary>This untimed, non-aura buff as one record of an entity's create (InstanceEntities.CreateBuff): every
    /// field it sets, else what 0x1c1 leaves it when not sent: display state 2, the row's own visual, no countdown, rate 1, 1 stack.</summary>
    internal void CreateRecord(BlobWriter w, ushort instance)
    {
        var info = BuffRows.Of(Row);
        ushort visual = Visual ?? (info?.BuffVisualsKey is int key and >= 0 and < ushort.MaxValue ? (ushort)key : ushort.MaxValue);
        InstanceEntities.CreateBuff(w, instance, DisplayState ?? 2, Row, visual, 0x7f800000u, F6c ?? 1f, Stacks ?? 1,
            Source, SourceSkill, ActiveSkill, 0, 0, BuffRows.WireU82(info, U82), BuffRows.WireValues(info, Values),
            BuffRows.WireList(info, List));
    }
}

/// <summary>
/// The Buffs component of the area's entities. A system says which buffs an entity has, each by the client's own key
/// (its BuffDefinitions row and its source object): <see cref="Set"/> and <see cref="Clear"/>. The component owns the
/// instance ids, and the frame's end writes what changed since the frame before, in the frame's first phase: a new buff
/// as 0x1c1, a changed one as 0x1c1 on its instance (a new duration on a new one), a cleared one as 0x1c2.
/// </summary>
public sealed class AreaBuffs(GameArea area)
{
    // The client's own key of a buff on an object: its row, its source object, and whether it is the aura's source
    // (flags bit0) or the buff it gives.
    readonly record struct Key(uint Entity, ushort Row, uint Source, bool AuraSource, ushort Tag);

    readonly record struct Entry(Buff Snapshot, Buff Owner, Player.AreaRegistration? PlayerOwner = null,
        bool Retained = false, double? Deadline = null, bool SurvivesTransfer = false);

    // What the area wrote, with the server clock's expiry. The client can still show the icon at zero.
    readonly Dictionary<Key, (ushort Instance, Entry Entry, double Ends)> written = [];
    readonly Dictionary<uint, HashSet<Key>> writtenByEntity = [];
    readonly PriorityQueue<(Key Key, ushort Instance), double> expiries = new();
    int timedCount;
    readonly Dictionary<Key, Entry?> pending = [];
    readonly Dictionary<uint, HashSet<Key>> pendingByEntity = [];
    readonly Lock gate = new();
    volatile bool publishing;
    // Only readers keep a subscription alive. Some server-driven entities disappear without a Remove record.
    Dictionary<uint, WeakReference<RowChanges>>? rowObservers;
    int observerCollection;

    /// <summary>Changes to an observed entity's active buff rows, including countdown expiry.</summary>
    public sealed class RowChanges
    {
        internal WeakReference<object>? Owner;
        internal long Revision;
        internal long ClearRevision;
        public long Version => Volatile.Read(ref Revision);
        /// <summary>Monotonically increases whenever <see cref="ClearAll"/> or <see cref="Removed"/> runs for this
        /// entity.</summary>
        public long ClearVersion => Volatile.Read(ref ClearRevision);
    }

    public RowChanges ObserveRows(uint entity) => ObserveRows(entity, out _);

    public RowChanges ObserveRows(uint entity, out long clearVersion) => ObserveRows(entity, null, out clearVersion);

    /// <summary>The same subscription for all readers of one entity. A new owner of the same id invalidates
    /// the old readers without removing any buffs belonging to the replacement.</summary>
    public RowChanges ObserveRows(uint entity, object? owner, out long clearVersion) =>
        ObserveRows(entity, owner, out clearVersion, null)!;

    /// <summary>Check roster ownership under the same lock as detach and same-id replacement.</summary>
    public RowChanges? ObserveRows(uint entity, object? owner, out long clearVersion, InstancePresence? roster)
    {
        lock (gate)
        {
            clearVersion = 0;
            if (roster is not null && !roster.CanPublish(entity, owner)) return null;
            rowObservers ??= [];
            PruneObservers();
            var changes = Observer(entity);
            if (changes?.Owner is { } weak && owner is not null
                && (!weak.TryGetTarget(out var previous) || !ReferenceEquals(previous, owner)))
            {
                Invalidate(changes);
                changes = null;
            }
            if (changes is null) rowObservers[entity] = new(changes = new());
            if (owner is not null) changes.Owner ??= new(owner);
            clearVersion = changes.ClearVersion;
            return changes;
        }
    }

    /// <summary>Ends a departing owner's subscription even if another reader still holds its handle.</summary>
    public void StopObservingRows(uint entity, object owner)
    {
        lock (gate)
            if (Observer(entity) is { Owner: { } weak } changes
                && weak.TryGetTarget(out var current) && ReferenceEquals(current, owner))
            {
                rowObservers!.Remove(entity);
                Invalidate(changes);
            }
    }

    internal void AdmitPlayer(Player player)
    {
        lock (gate)
        {
            // An earlier, unregistered entrant may have left both a reader and received buffs.
            // The caster and recipient ids alone cannot distinguish them from the new player's.
            if (Observer(player.Id) is { Owner: { } weak } changes
                && (!weak.TryGetTarget(out var owner) || owner is Player && !ReferenceEquals(owner, player)))
            {
                rowObservers!.Remove(player.Id);
                Invalidate(changes);
            }
            var registration = player.Registration;
            // Numeric rows can predate the first registration. Unlike components, rows can
            // outlive the area's entity marker, so keep the first recipient on the row.
            if (writtenByEntity.TryGetValue(player.Id, out var existing))
                foreach (var key in existing)
                {
                    var row = written[key];
                    if (row.Entry.PlayerOwner is null)
                        written[key] = (row.Instance, Claim(row.Entry), row.Ends);
                }
            if (pendingByEntity.TryGetValue(player.Id, out var staged))
                foreach (var key in staged)
                    if (pending[key] is { PlayerOwner: null } row) pending[key] = Claim(row);
            Entry Claim(Entry row) => row with { PlayerOwner = registration.Entity, Retained = true };

            ClearEntityWhere(player.Id, key => Current(key) is { PlayerOwner: { } tag } entry
                && tag != (entry.Retained ? registration.Entity : registration));
        }
    }

    internal void ReleasePlayer(Player player)
    {
        lock (gate)
        {
            StopObservingRows(player.Id, player);
            // A buff from a third party can have the same key on both players. Clear only writes
            // still belonging to the departing recipient, even if the successor already published.
            ClearEntityWhere(player.Id, key => Current(key) is { Retained: false, PlayerOwner: { } tag }
                && tag.BelongsTo(player));
            player.EndRegistration();
        }
    }

    RowChanges? Observer(uint entity) =>
        rowObservers is not null && rowObservers.TryGetValue(entity, out var weak)
            && weak.TryGetTarget(out var changes) ? changes : null;

    static void Invalidate(RowChanges changes)
    {
        Interlocked.Increment(ref changes.Revision);
        Interlocked.Increment(ref changes.ClearRevision);
    }

    // Under gate, once after a collection even if no further buff changes arrive.
    void PruneObservers()
    {
        if (rowObservers is not { Count: > 0 }) return;
        int collection = GC.CollectionCount(0);
        if (observerCollection == collection) return;
        observerCollection = collection;
        foreach (var (entity, weak) in rowObservers)
            if (!weak.TryGetTarget(out _)) rowObservers.Remove(entity);
    }

    const int Capacity = MonsterElementalAilments.FirstInstance - 1;

    static bool Valid(Buff buff) => (buff.Row == 0 || BuffRows.Of(buff.Row) is not null)
        && (buff.F6c is not float rate || float.IsFinite(rate))
        && (buff.U68 is not uint bits || BitConverter.UInt32BitsToSingle(bits) is > 0 and < float.PositiveInfinity);

    static Entry? Prepare(Buff buff)
    {
        if (!Valid(buff)) return null;
        if (buff.Values is null && buff.List is null) return new(buff, buff);
        try
        {
            return new(buff with { Values = Copy(buff.Values), List = Copy(buff.List) }, buff);
        }
        catch (Exception)
        {
            // Mod collections can throw even when reading Count or disposing an enumerator.
            return null;
        }

        static IReadOnlyList<uint>? Copy(IReadOnlyList<uint>? words)
        {
            if (words is null) return null;
            int count = words.Count;
            var copy = ImmutableArray.CreateBuilder<uint>();
            foreach (uint word in words)
            {
                if (copy.Count >= count) throw new InvalidDataException();
                copy.Add(word);
            }
            if (copy.Count != count) throw new InvalidDataException();
            return copy.DrainToImmutable();
        }
    }

    IEnumerable<KeyValuePair<Key, Buff>> LiveLocked(uint entity)
    {
        double now = area.Time;
        if (writtenByEntity.TryGetValue(entity, out var existing))
            foreach (var key in existing)
                if (!pending.ContainsKey(key) && written[key].Ends > now)
                    yield return new(key, written[key].Entry.Snapshot);
        if (pendingByEntity.TryGetValue(entity, out var staged))
            foreach (var key in staged)
                if (Pending(key) is { } buff) yield return new(key, buff.Snapshot);
    }

    bool Stage(Key key, Entry? buff)
    {
        if (buff is not null)
        {
            if (!Valid(buff.Value.Snapshot)) return false;
            int upperBound = (writtenByEntity.GetValueOrDefault(key.Entity)?.Count ?? 0)
                + (pendingByEntity.GetValueOrDefault(key.Entity)?.Count ?? 0);
            if (upperBound >= Capacity && Current(key) is null && LiveLocked(key.Entity).Count() >= Capacity) return false;
        }
        StageValidated(key, buff);
        return true;
    }

    void StageValidated(Key key, Entry? buff)
    {
        if (Observer(key.Entity) is { } changes
            && (Current(key) is null) != (buff is null))
            Interlocked.Increment(ref changes.Revision);
        pending[key] = buff;
        if (!pendingByEntity.TryGetValue(key.Entity, out var keys)) pendingByEntity[key.Entity] = keys = [];
        keys.Add(key);
    }

    ushort next = 1;

    /// <summary>True while <see cref="Publish"/> is emitting area-managed buff records into <see cref="GameArea.Delta"/>.</summary>
    internal bool IsPublishing => publishing;

    void SetWrittenLocked(Key key, (ushort Instance, Entry Entry, double Ends) entry)
    {
        written[key] = entry;
        if (!writtenByEntity.TryGetValue(key.Entity, out var keys)) writtenByEntity[key.Entity] = keys = [];
        keys.Add(key);
    }

    void RemoveWrittenLocked(Key key)
    {
        if (!written.Remove(key, out var entry)) return;
        if (double.IsFinite(entry.Ends)) timedCount--;
        if (writtenByEntity.TryGetValue(key.Entity, out var keys) && keys.Remove(key) && keys.Count == 0)
            writtenByEntity.Remove(key.Entity);
    }

    /// <summary>The next buff instance of the area, for every entity in it. It wraps back to 1 below the range
    /// kept free since MonsterElementalAilments.FirstInstance and never hands out 0.</summary>
    public ushort Next
    {
        get { lock (gate) return next; }
        set { lock (gate) next = value is 0 or >= MonsterElementalAilments.FirstInstance ? (ushort)1 : value; }
    }

    /// <summary>Atomically returns and advances the area's next buff instance, wrapping back to 1 below
    /// MonsterElementalAilments.FirstInstance and never returning 0.</summary>
    public ushort NextInstance()
    {
        lock (gate)
        {
            ushort taken = next;
            next = (ushort)(next + 1) >= MonsterElementalAilments.FirstInstance ? (ushort)1 : (ushort)(next + 1);
            return taken;
        }
    }

    ushort Take(uint entity)
    {
        // The counter is shared by the whole area. A long-lived buff can survive a full turn.
        writtenByEntity.TryGetValue(entity, out var keys);
        ushort first = next;
        do
        {
            ushort taken = next;
            next = (ushort)(next + 1) >= MonsterElementalAilments.FirstInstance ? (ushort)1 : (ushort)(next + 1);
            if (keys is null) return taken;
            bool used = false;
            foreach (var key in keys)
                if (written[key].Instance == taken) { used = true; break; }
            if (!used) return taken;
        } while (next != first);
        throw new InvalidOperationException("No free buff instance for this entity.");
    }

    // The buff the entity has under that key: as set this frame, or as written while its countdown runs. Under the gate.
    Entry? Pending(Key key) => Live(pending[key]);
    Entry? Live(Entry? entry) => entry?.Deadline <= area.Time ? null : entry;

    Entry? Current(Key key) => pending.TryGetValue(key, out var set) ? Live(set)
        : written.TryGetValue(key, out var was) && was.Ends > area.Time ? was.Entry : null;

    public void Set(uint entity, Buff buff) => TrySet(entity, buff);

    /// <summary>A deferred player update can outlive its registration. Prepare outside the lock, then
    /// check the owner under the same lock as the write and observer replacement.</summary>
    public void SetForPlayer(Player player, Buff buff, bool keep = false) =>
        TrySetForPlayer(player, buff, keep);

    public bool TrySetForPlayer(Player player, Buff buff, bool keep = false) =>
        StageBuff(player.Id, buff, keep, player);

    bool CanPublishHere(Player player) => ReferenceEquals(player.Frames.Area, area) && player.CanPublishToArea;

    /// <summary>Gameplay state which persists while the same entity survives a roster change.</summary>
    public void SetForEntity(Player player, Buff buff, bool keep = false) =>
        StageBuff(player.Id, buff, keep, player, retain: true);

    public void SetForEntity(Player player, Buff buff, Player.AreaRegistration entity) =>
        TrySetForEntity(player, buff, entity);

    public bool TrySetForEntity(Player player, Buff buff, Player.AreaRegistration entity) =>
        StageBuff(player.Id, buff, false, player, retain: true, expected: entity);

    /// <summary>A timed grant whose gameplay owner survives a refused transfer.</summary>
    public bool TrySetTimedGrant(Player player, Buff buff, Player.AreaRegistration entity) =>
        StageBuff(player.Id, buff, false, player, retain: true, expected: entity, survivesTransfer: true);

    bool StageBuff(uint entity, Buff buff, bool keep, Player? owner, bool retain = false,
        Player.AreaRegistration? expected = null, bool survivesTransfer = false)
    {
        var registration = owner?.Registration;
        if (expected is not null && registration?.Entity != expected) return false;
        if (Prepare(buff) is not { } entry) return false;
        var key = KeyOf(entity, buff);
        lock (gate)
        {
            if (registration is not null && !registration.Current(area)) return false;
            RemoveRetired(entity);
            // Ordinary Set/Keep belongs to the current entity, including across a roster gap.
            var tag = registration is null ? area.PlayerEntity(new(entity)) : retain ? registration.Entity : registration;
            bool retained = retain || registration is null && tag is not null;
            if (keep && Current(key) is { } current && current.PlayerOwner == tag && current.Retained == retained
                && current.Snapshot.SameBesidesDuration(entry.Snapshot)) return true;
            return Stage(key, entry with
            {
                PlayerOwner = tag, Retained = retained,
                SurvivesTransfer = survivesTransfer && buff.U68.HasValue,
                Deadline = survivesTransfer ? Deadline(buff, area.Time) : null,
            });
        }
    }

    public void ClearForPlayer(Player player, ushort row, uint source = 0, bool auraSource = false, ushort tag = 0)
    {
        lock (gate)
            if (CanPublishHere(player)) Stage(new(player.Id, row, source, auraSource, tag), null);
    }

    /// <summary>Clears a buff row only if it is currently owned by <paramref name="player"/>, even when
    /// <paramref name="player"/> is temporarily non-publishing (e.g. during an area transfer rollback).</summary>
    public bool ClearOwned(Player player, ushort row, uint source = 0, bool auraSource = false, ushort tag = 0)
    {
        var key = new Key(player.Id, row, source, auraSource, tag);
        lock (gate)
        {
            if (Current(key) is not { Retained: false, PlayerOwner: { } owner } || !owner.BelongsTo(player))
                return false;
            return Stage(key, null);
        }
    }

    /// <summary>Returns a bitmask for each row in <paramref name="rows"/> (at most 32) currently active and owned by
    /// <paramref name="player"/> (not retained) under the given <paramref name="source"/>, acquiring the gate lock
    /// once.</summary>
    public uint PresentOwnedMask(Player player, ReadOnlySpan<ushort> rows, uint source = 0,
        bool auraSource = false, ushort tag = 0)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows.Length, 32);
        uint mask = 0;
        lock (gate)
            for (int i = 0; i < rows.Length; i++)
                if (Current(new(player.Id, rows[i], source, auraSource, tag))
                    is { Retained: false, PlayerOwner: { } owner } && owner.BelongsTo(player))
                    mask |= 1u << i;
        return mask;
    }

    /// <summary>Stages a buff only if an instance is available for it on this entity.</summary>
    public bool TrySet(uint entity, Buff buff) => StageBuff(entity, buff, keep: false, null);

    static Key KeyOf(uint entity, Buff buff) => new(entity, buff.Row, buff.Source, buff.AuraSource, buff.Tag);

    /// <summary>The entity has this buff: unless it has it already, its countdown aside (a system that states its buffs
    /// every pass, with the remaining time it computes then). An end that moved is a <see cref="Set"/>.</summary>
    public void Keep(uint entity, Buff buff) => StageBuff(entity, buff, keep: true, null);

    public void Clear(uint entity, ushort row, uint source = 0, bool auraSource = false, ushort tag = 0)
    {
        lock (gate) Stage(new(entity, row, source, auraSource, tag), null);
    }

    /// <summary>Retire only this instance, even if its key was reused before cleanup ran.</summary>
    public void ClearIfCurrent(uint entity, Buff buff)
    {
        var key = KeyOf(entity, buff);
        lock (gate)
            if (ReferenceEquals(Current(key)?.Owner, buff)) Stage(key, null);
    }

    /// <summary>Replace only if <paramref name="expected"/> still owns the key, keeping the same slot.</summary>
    public bool TryReplaceIfCurrent(uint entity, Buff expected, Buff replacement)
    {
        var key = KeyOf(entity, expected);
        if (key != KeyOf(entity, replacement)) return false;
        if (Prepare(replacement) is not { } entry) return false;
        lock (gate)
        {
            RemoveRetired(entity);
            return Current(key) is { } current && ReferenceEquals(current.Owner, expected)
                && Stage(key, entry with
                {
                    PlayerOwner = current.PlayerOwner, Retained = current.Retained,
                    SurvivesTransfer = current.SurvivesTransfer && replacement.U68.HasValue,
                    Deadline = current.SurvivesTransfer ? Deadline(replacement, area.Time) : null,
                });
        }
    }

    /// <summary>Whether the entity has that buff now (as set this frame, or written and not run out).</summary>
    public bool Has(uint entity, ushort row, uint source = 0, bool auraSource = false, ushort tag = 0) =>
        Get(entity, row, source, auraSource, tag) is not null;

    /// <summary>The active buff under the same key used by <see cref="Set"/> and <see cref="Clear"/>.</summary>
    public Buff? Get(uint entity, ushort row, uint source = 0, bool auraSource = false, ushort tag = 0)
    {
        lock (gate) return Current(new(entity, row, source, auraSource, tag))?.Snapshot;
    }

    /// <summary>Whether the entity has a buff of that row now, from any source.</summary>
    public bool HasRow(uint entity, ushort row)
    {
        lock (gate)
        {
            if (pendingByEntity.TryGetValue(entity, out var pKeys))
                foreach (var key in pKeys)
                    if (key.Row == row && Pending(key) is not null) return true;
            if (writtenByEntity.TryGetValue(entity, out var wKeys))
            {
                double now = area.Time;
                foreach (var key in wKeys)
                    if (key.Row == row && written[key].Ends > now && !pending.ContainsKey(key)) return true;
            }
            return false;
        }
    }

    // Player stat rules may run before admission, while another occupant's retained
    // rows and this entrant's pending rows share a numeric id.
    static bool Matches(Entry? entry, Player.AreaRegistration? owner) =>
        entry is { } value && (owner is null || value.PlayerOwner is null || value.PlayerOwner.Entity == owner);

    bool Active(Key key, double now, Player.AreaRegistration? owner)
    {
        var current = written[key];
        return current.Ends > now && !pending.ContainsKey(key) && Matches(current.Entry, owner);
    }

    /// <summary>Sets one bit per active buff definition on the entity. Bit N corresponds to buff row N.</summary>
    public void CopyActiveRowBits(uint entity, Span<ulong> rows) =>
        CopyActiveRowBits(entity, rows, null);

    public void CopyActiveRowBits(Player player, Span<ulong> rows) =>
        CopyActiveRowBits(player.Id, rows, player.Registration.Entity);

    void CopyActiveRowBits(uint entity, Span<ulong> rows, Player.AreaRegistration? owner)
    {
        lock (gate)
        {
            if (pendingByEntity.TryGetValue(entity, out var pKeys))
                foreach (var key in pKeys)
                    if (Matches(Pending(key), owner) && (key.Row >> 6) < rows.Length)
                        rows[key.Row >> 6] |= 1UL << (key.Row & 63);
            if (writtenByEntity.TryGetValue(entity, out var wKeys))
            {
                double now = area.Time;
                foreach (var key in wKeys)
                    if (Active(key, now, owner) && (key.Row >> 6) < rows.Length)
                        rows[key.Row >> 6] |= 1UL << (key.Row & 63);
            }
        }
    }

    /// <summary>Copies all active BuffDefinitions row indices on <paramref name="entity"/> into <paramref name="destination"/>.</summary>
    public void CopyActiveRows(uint entity, HashSet<ushort> destination) =>
        CopyActiveRows(entity, destination, null);

    public void CopyActiveRows(Player player, HashSet<ushort> destination) =>
        CopyActiveRows(player.Id, destination, player.Registration.Entity);

    void CopyActiveRows(uint entity, HashSet<ushort> destination, Player.AreaRegistration? owner)
    {
        destination.Clear();
        lock (gate)
        {
            if (writtenByEntity.TryGetValue(entity, out var wKeys))
            {
                double now = area.Time;
                foreach (var key in wKeys)
                    if (Active(key, now, owner))
                        destination.Add(key.Row);
            }
            if (pendingByEntity.TryGetValue(entity, out var pKeys))
                foreach (var key in pKeys)
                    if (Matches(Pending(key), owner))
                        destination.Add(key.Row);
        }
    }

    /// <summary>Whether any active buff on <paramref name="entity"/> has BuffDefinitions row <paramref name="row"/>.</summary>
    public bool HasActiveRow(uint entity, ushort row) =>
        HasActiveRow(entity, row, null);

    public bool HasActiveRow(Player player, ushort row) =>
        HasActiveRow(player.Id, row, player.Registration.Entity);

    bool HasActiveRow(uint entity, ushort row, Player.AreaRegistration? owner)
    {
        lock (gate)
        {
            if (writtenByEntity.TryGetValue(entity, out var wKeys))
            {
                double now = area.Time;
                foreach (var key in wKeys)
                    if (key.Row == row && Active(key, now, owner))
                        return true;
            }
            if (pendingByEntity.TryGetValue(entity, out var pKeys))
                foreach (var key in pKeys)
                    if (key.Row == row && Matches(Pending(key), owner))
                        return true;
            return false;
        }
    }

    /// <summary>The live buff on <paramref name="entity"/> published under wire <paramref name="instance"/>, or null
    /// when no active buff matches (expired or already cleared).</summary>
    public Buff? Find(uint entity, ushort instance)
    {
        if (instance == 0) return null;
        lock (gate)
        {
            if (!writtenByEntity.TryGetValue(entity, out var wKeys)) return null;
            double now = area.Time;
            foreach (var key in wKeys)
            {
                var entry = written[key];
                if (entry.Instance == instance && entry.Ends > now)
                    return pending.TryGetValue(key, out var next) ? Live(next)?.Snapshot : entry.Entry.Snapshot;
            }
        }
        return null;
    }

    static bool Hidden(Entry entry) => entry.PlayerOwner?.Entity.AwaitingBuffCreate == true;

    /// <summary>Count down buffs during bootstrap without sending them ahead of the shared create.</summary>
    public void BeforePlayerCreate(Player player)
    {
        lock (gate)
            if (CanPublishHere(player)) player.Registration.Entity.AwaitingBuffCreate = true;
    }

    /// <summary>The player's create has been queued. Publish surviving rows to everyone after it.</summary>
    public void AfterPlayerCreate(Player player)
    {
        lock (gate)
        {
            var owner = player.Registration.Entity;
            if (!owner.AwaitingBuffCreate || !CanPublishHere(player)) return;
            owner.AwaitingBuffCreate = false;
            if (!writtenByEntity.TryGetValue(player.Id, out var keys)) return;
            foreach (var key in keys.ToArray())
            {
                var row = written[key];
                if (row.Entry.PlayerOwner?.Entity != owner) continue;
                if (row.Ends <= area.Time)
                {
                    // Removing it here also invalidates the expiry queue entry.
                    if (Observer(player.Id) is { } changes) Interlocked.Increment(ref changes.Revision);
                }
                else if (!pending.ContainsKey(key)) StageValidated(key, row.Entry with { Deadline = row.Ends });
                RemoveWrittenLocked(key);
            }
            CompactExpiriesLocked();
        }
    }

    /// <summary>The <see cref="Buff.InCreate"/> buffs set on <paramref name="entity"/> before its create went out (an owned
    /// spawn's callback) go in the create's Buffs component (<see cref="MonsterObject.CreateBuffs"/>) instead of a 0x1c1
    /// after it: written here, on their instances, as if published. Untimed, non-aura, non-player buffs only; null when
    /// there are none.</summary>
    public byte[]? TakeForCreate(uint entity)
    {
        lock (gate)
        {
            if (!pendingByEntity.TryGetValue(entity, out var keys)) return null;
            List<(ushort Instance, Buff Buff)> taken = [];
            foreach (var key in keys.ToArray())
            {
                if (Pending(key) is not { } entry || entry.Deadline is not null || entry.PlayerOwner is not null
                    || written.ContainsKey(key)) continue;
                var buff = entry.Snapshot;
                if (!InCreate(buff)) continue;
                ushort instance = Take(entity);
                SetWrittenLocked(key, (instance, entry, double.PositiveInfinity));
                pending.Remove(key);
                keys.Remove(key);
                taken.Add((instance, buff));
            }
            if (keys.Count == 0) pendingByEntity.Remove(entity);
            return CreateRecords(taken);
        }
    }

    /// <summary>The <see cref="Buff.InCreate"/> buffs <paramref name="entity"/> has, for a create of it sent again (a client
    /// joining, the entity shown again): on their instances, so the 0x1c1s <see cref="Join"/> sends after it update them
    /// in place. A buff whose clear waits for the frame's end is left out; null when there are none.</summary>
    public byte[]? ForCreate(uint entity)
    {
        lock (gate)
        {
            if (!writtenByEntity.TryGetValue(entity, out var keys)) return null;
            double now = area.Time;
            List<(ushort Instance, Buff Buff)> records = [];
            foreach (var key in keys)
            {
                if (!written.TryGetValue(key, out var row) || row.Ends <= now || row.Entry.PlayerOwner is not null
                    || pending.TryGetValue(key, out var staged) && Live(staged) is null) continue;
                if (InCreate(row.Entry.Snapshot)) records.Add((row.Instance, row.Entry.Snapshot));
            }
            return CreateRecords(records);
        }
    }

    static bool InCreate(Buff buff) => buff.InCreate && buff.U68 is null && !buff.AuraSource && BuffRows.Of(buff.Row) is not null;

    static byte[]? CreateRecords(List<(ushort Instance, Buff Buff)> records)
    {
        if (records.Count == 0) return null;
        var w = new BlobWriter().U16((ushort)records.Count);
        foreach (var (instance, buff) in records) buff.CreateRecord(w, instance);
        return w.ToArray();
    }

    /// <summary>A client that joins the area is written every buff the area's entities have, with their instances.</summary>
    public void Join(Player player)
    {
        area.AssertOwner();
        lock (gate)
        {
            double now = area.Time;
            foreach (var (key, (instance, entry, ends)) in written)
            {
                if (ends <= now || Hidden(entry) || entry.PlayerOwner is { } owner && !owner.CurrentEntity(area)
                    || !area.Delta.CanReplay(key.Entity, player, out long sequence)) continue;
                var buff = entry.Snapshot;
                var current = double.IsFinite(ends) ? buff with { U68 = Buff.Seconds((ends - now) * CountdownRate(buff)) } : buff;
                var bytes = current.Add(key.Entity, instance);
                area.Delta.Add(new(key.Entity, bytes, null, WorldOrder.First,
                    AreaDelta.Kind.World, Only: player)
                {
                    CreateSequence = sequence,
                    Extra = AreaObjectRecords.CatchupFor(player, key.Entity, bytes),
                });
            }
        }
    }

    /// <summary>The entity's buffs of one kind (<paramref name="group"/>: a player's own auras, say) are these now, kept as
    /// <see cref="Keep"/> keeps one; the others of that kind end.</summary>
    public void Replace(uint entity, Func<Buff, bool> group, IEnumerable<Buff> buffs) =>
        Replace(entity, group, buffs, null);

    /// <summary>For roster-owned updates, recheck the owner after enumerating the buffs outside the lock.</summary>
    public void Replace(uint entity, Func<Buff, bool> group, IEnumerable<Buff> buffs, Player? requiredOwner)
    {
        var owner = requiredOwner?.Registration;
        Dictionary<Key, Entry> now = [];
        foreach (var buff in buffs)
        {
            if (Prepare(buff) is not { } entry) return;
            now.Add(KeyOf(entity, buff), entry);
        }
        Dictionary<Key, Buff> snapshot;
        lock (gate)
        {
            RemoveRetired(entity);
            snapshot = LiveLocked(entity).ToDictionary();
        }

        var removals = snapshot.Where(pair => group(pair.Value) && !now.ContainsKey(pair.Key)).Select(pair => pair.Key).ToList();
        if (snapshot.Count - removals.Count + now.Keys.Count(key => !snapshot.ContainsKey(key)) > Capacity) return;

        lock (gate)
        {
            if (requiredOwner is not null && (requiredOwner.Id != entity || owner?.Current(area) != true)) return;
            // The predicate may have changed this entity, including replacing a buff under the same key.
            int count = 0;
            foreach (var (key, buff) in LiveLocked(entity))
            {
                if (!ReferenceEquals(snapshot.GetValueOrDefault(key), buff)) return;
                count++;
            }
            if (count != snapshot.Count || now.Values.Any(entry => !Valid(entry.Snapshot))) return;
            foreach (var key in removals) StageValidated(key, null);
            // An identical aura can change recipients before the old owner detaches.
            var tag = owner ?? area.PlayerEntity(new(entity));
            bool retained = owner is null && tag is not null;
            foreach (var (key, buff) in now)
                if (Current(key) is not { } old || tag != old.PlayerOwner || retained != old.Retained
                    || !old.Snapshot.SameBesidesDuration(buff.Snapshot))
                    StageValidated(key, buff with { PlayerOwner = tag, Retained = retained });
        }
    }

    /// <summary>The entity's buffs of a row end, whatever their source (a buff the client keeps one of per object: an
    /// elemental ailment).</summary>
    public void ClearRow(uint entity, ushort row) => ClearEntityWhere(entity, k => k.Row == row);

    /// <summary>The entity's buffs from a source end (the source left: a minion's aura on its owner).</summary>
    public void ClearSource(uint entity, uint source) => ClearEntityWhere(entity, k => k.Source == source);

    /// <summary>The entity's buffs with a tag end (the buff's own group).</summary>
    public void ClearTag(uint entity, ushort tag) => ClearEntityWhere(entity, k => k.Tag == tag);

    /// <summary>Every buff the entity has ends (a player's combat retired: its death, a reload); the systems state theirs
    /// again.</summary>
    public void ClearAll(uint entity) => ClearEntityWhere(entity, static _ => true, bumpClearRevision: true);

    /// <summary>Removes every active or pending buff on <paramref name="entity"/> matching <paramref name="match"/>.
    /// Uses the per-entity index and stages removals for a single <see cref="Publish"/> batch. Returns the staged
    /// count.</summary>
    public int ClearWhere(uint entity, Predicate<Buff> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        List<(Key Key, Buff Snapshot)>? candidates = null;
        lock (gate)
        {
            double now = area.Time;
            if (writtenByEntity.TryGetValue(entity, out var wKeys))
                foreach (var key in wKeys)
                    if (!pending.ContainsKey(key) && written[key].Ends > now)
                        (candidates ??= []).Add((key, written[key].Entry.Snapshot));
            if (pendingByEntity.TryGetValue(entity, out var pKeys))
                foreach (var key in pKeys)
                    if (Pending(key) is { } entry)
                        (candidates ??= []).Add((key, entry.Snapshot));
        }
        if (candidates is null) return 0;

        List<(Key Key, Buff Snapshot)>? toRemove = null;
        foreach (var candidate in candidates)
            if (match(candidate.Snapshot))
                (toRemove ??= []).Add(candidate);
        if (toRemove is null) return 0;

        int removed = 0;
        lock (gate)
        {
            foreach (var (key, snapshot) in toRemove)
                if (Current(key) is { } current && ReferenceEquals(current.Snapshot, snapshot))
                {
                    StageValidated(key, null);
                    removed++;
                }
        }
        return removed;
    }

    // A new player may already own a creation snapshot while its first frame is still pending.
    // Under the buff lock, use only lock-free roster reads. Registration takes this lock to detach.
    internal Lock PlayerRemovalGate => gate;

    internal bool CanRetire(Player player)
    {
        if (player.Instance?.Presence.IsReplaced(player, area) == true) return false;
        if (Observer(player.Id)?.Owner is { } weak && weak.TryGetTarget(out var owner)
            && owner is Player && !ReferenceEquals(owner, player)) return false;
        // A pre-registration presenter (e.g. an initial stats snapshot) need not read buff
        // rows itself. Its tagged writes also identify a successor before any reader attaches.
        bool Successor(Key key) => Current(key)?.PlayerOwner is { } tag
            && tag != player.Registration && tag.Current(area);
        return !(pendingByEntity.TryGetValue(player.Id, out var p) && p.Any(Successor)
            || writtenByEntity.TryGetValue(player.Id, out var w) && w.Any(Successor));
    }

    internal void ClearForRetirement(Player player)
    {
        lock (gate)
        {
            if (!CanRetire(player)) return;
            var transfer = player.LeavingArea && !player.Closed && !player.RageRetired
                ? player.Registration.Entity : null;
            ClearEntityWhere(player.Id, key => transfer is null
                || Current(key) is not { SurvivesTransfer: true } row || row.PlayerOwner != transfer,
                bumpClearRevision: true);
        }
    }

    void ClearEntityWhere(uint entity, Func<Key, bool> which, bool bumpClearRevision = false)
    {
        lock (gate)
        {
            if (writtenByEntity.TryGetValue(entity, out var wKeys))
                foreach (var key in wKeys)
                    if (which(key)) Stage(key, null);
            if (pendingByEntity.TryGetValue(entity, out var pKeys))
                foreach (var key in pKeys)
                    if (which(key)) Stage(key, null);
            if (bumpClearRevision && Observer(entity) is { } changes)
                Interlocked.Increment(ref changes.ClearRevision);
        }
    }

    // Publish takes the buff gate before recording replay. An off-frame retirement
    // holds the replay lock, so mark it here without taking the gate in reverse order.
    readonly System.Collections.Concurrent.ConcurrentDictionary<uint, byte> retired = new(1, 1);

    internal void Retire(uint entity) => retired[entity] = 0;

    internal void RemoveRetired(uint entity)
    {
        if (!retired.ContainsKey(entity)) return;
        lock (gate)
            if (retired.TryRemove(entity, out _)) Removed(entity);
    }

    // The departing connection keeps its own object, and the area-wide player Remove excludes it.
    // Withdraw every instance the client has before a refused move can introduce surviving grants on fresh instances.
    internal void WithdrawForTransfer(Player player)
    {
        lock (gate)
        {
            var owner = player.Registration.Entity;
            if (owner.AwaitingBuffCreate) return;
            owner.AwaitingBuffCreate = true;
            if (!writtenByEntity.TryGetValue(player.Id, out var keys)) return;
            foreach (var key in keys)
            {
                var row = written[key];
                area.Delta.Add(player.Id, InstanceEntities.RemoveBuff(player.Id, row.Instance), null, only: player);
            }
        }
    }

    /// <summary>An entity left the area: its buffs went with its object.</summary>
    public void Removed(uint entity) => Remove(entity, null);

    /// <summary>Reset the object's wire instances, retaining live grants made to this entrant.</summary>
    public bool TryResetForCreation(Player player) => Remove(player.Id, player);

    bool Remove(uint entity, Player? creating)
    {
        lock (gate)
        {
            if (creating is not null)
            {
                if (!CanPublishHere(creating)) return false;
                creating.Registration.Entity.AwaitingBuffCreate = true;
            }
            if (rowObservers?.Remove(entity, out var weak) == true && weak.TryGetTarget(out var changes))
                Invalidate(changes);
            // A transfer removes the shared object too. Keep only explicitly surviving
            // grants, hidden until the same entity is actually reintroduced.
            var transfer = creating is null && area.PlayerEntity(new(entity)) is
                { AwaitingBuffCreate: true, EntityOwner: { LeavingArea: true, Closed: false } moving } ? moving : null;
            var live = (creating ?? transfer) is { } player ? CreationGrants(player, transfer is not null) : null;
            if (writtenByEntity.Remove(entity, out var wKeys))
            {
                foreach (var key in wKeys) RemoveWrittenLocked(key);
                CompactExpiriesLocked();
            }
            if (pendingByEntity.Remove(entity, out var pKeys))
                foreach (var key in pKeys) pending.Remove(key);
            if (live is not null)
                foreach (var (key, entry) in live) StageValidated(key, entry);
            return true;
        }
    }

    List<(Key, Entry)>? CreationGrants(Player player, bool transfer)
    {
        List<(Key, Entry)>? live = null;
        var owner = player.Registration.Entity;
        // LiveLocked excludes expired rows and written rows superseded by a pending change.
        foreach (var (key, buff) in LiveLocked(player.Id))
        {
            if (Current(key) is not { Retained: true } entry || entry.PlayerOwner != owner) continue;
            if (transfer && !entry.SurvivesTransfer) continue;
            double ends = pending.ContainsKey(key) ? entry.Deadline ?? Deadline(buff, area.Time) : written[key].Ends;
            (live ??= []).Add((key, entry with { Deadline = ends }));
        }
        return live;
    }

    void CompactExpiriesLocked()
    {
        if (expiries.Count <= Math.Max(64, timedCount * 2)) return;
        expiries.Clear();
        foreach (var (key, entry) in written)
            if (double.IsFinite(entry.Ends)) expiries.Enqueue((key, entry.Instance), entry.Ends);
    }

    static double CountdownRate(Buff buff) => (buff.F6c is > 0 and var rate ? rate : 1)
        * (buff.ExpiryRate is > 0 and < double.PositiveInfinity and var expiry ? expiry : 1);

    static double Deadline(Buff buff, double now) => buff.U68 is uint bits
        ? now + BitConverter.UInt32BitsToSingle(bits) / CountdownRate(buff) : double.PositiveInfinity;

    public void Publish()
    {
        area.AssertOwner();
        lock (gate)
        {
            area.Delta.DrainRetiredComponents();
            PruneObservers();
            if (pending.Count == 0 && expiries.Count == 0) return;
            publishing = true;
            try
            {
                double now = area.Time;
                // A refresh or explicit removal may have superseded a queued deadline.
                while (expiries.TryPeek(out var expired, out double deadline) && deadline <= now)
                {
                    expiries.Dequeue();
                    if (!written.TryGetValue(expired.Key, out var current)
                        || current.Instance != expired.Instance || current.Ends != deadline) continue;
                    RemoveWrittenLocked(expired.Key);
                    if (Observer(expired.Key.Entity) is { } changes)
                        Interlocked.Increment(ref changes.Revision);
                    if (!Hidden(current.Entry))
                        area.Delta.AddComponent(expired.Key.Entity,
                            InstanceEntities.RemoveBuff(expired.Key.Entity, expired.Instance));
                }
                // A staged addition can spend a slot released later in pending order.
                foreach (var (key, staged) in pending)
                {
                    if (staged?.Deadline <= now
                        || staged?.Snapshot is { } buff && buff.Row != 0 && BuffRows.Of(buff.Row) is null)
                    {
                        if (Observer(key.Entity) is { } changes)
                            Interlocked.Increment(ref changes.Revision);
                        pending[key] = null;
                    }
                    if (!written.TryGetValue(key, out var old) || (pending[key] is not null && old.Ends > now)) continue;
                    RemoveWrittenLocked(key);
                    if (!Hidden(old.Entry))
                        area.Delta.AddComponent(key.Entity, InstanceEntities.RemoveBuff(key.Entity, old.Instance));
                }
                foreach (var (key, staged) in pending)
                {
                    if (staged is not { } entry) continue;
                    var buff = entry.Snapshot;
                    uint entity = key.Entity;
                    bool had = written.TryGetValue(key, out var was);
                    bool timed = buff.U68 is not null;
                    if (had && !timed && was.Entry.PlayerOwner?.Entity == entry.PlayerOwner?.Entity
                        && was.Entry.Snapshot.Same(buff))
                    {
                        // ClearIfCurrent follows the latest owner even when the wire value is unchanged.
                        written[key] = (was.Instance, entry, was.Ends);
                        continue;
                    }
                    // Client 0x141e14d80: bit 6 (replace=true) rebuilds the existing buff instance in place (0x141e09e20),
                    // restarting its countdown and updating Values without RemoveBuff+AddBuff churn or icon flicker.
                    // KeepInstance leaves bit 6 clear so Winter Orb / Cyclone / Rampage keep their running countdown clock.
                    bool valuesChanged = had && !(was.Entry.Snapshot.Values ?? []).SequenceEqual(buff.Values ?? []);
                    // KeepInstance normally leaves bit 6 clear so the client keeps its running countdown clock (Winter Orb,
                    // Cyclone, Rampage). A refresh that updates SourceSkill (Static Strike's new sequence) or explicitly
                    // refreshes a KeepInstance buff (Static Strike's repeat) rebuilds the existing instance in place with
                    // replace=true, as retail does, instead of duplicating or clearing.
                    bool sourceSkillChanged = had && was.Entry.Snapshot.SourceSkill != buff.SourceSkill;
                    bool replace = had && (timed || was.Entry.Snapshot.U68 is not null || valuesChanged)
                        && (!buff.KeepInstance || sourceSkillChanged || buff.ReplaceOnRefresh);
                    ushort instance = had ? was.Instance : Take(entity);
                    double ends = entry.Deadline ?? Deadline(buff, now);
                    if (entry.Deadline is not null && double.IsFinite(ends))
                    {
                        buff = buff with { U68 = Buff.Seconds((ends - now) * CountdownRate(buff)) };
                        entry = entry with { Snapshot = buff };
                    }
                    SetWrittenLocked(key, (instance, entry, ends));
                    if (had && double.IsFinite(was.Ends)) timedCount--;
                    if (double.IsFinite(ends))
                    {
                        timedCount++;
                        expiries.Enqueue((key, instance), ends);
                    }
                    if (!Hidden(entry)) area.Delta.AddComponent(entity, buff.Add(entity, instance, replace: replace));
                }
                pending.Clear();
                pendingByEntity.Clear();
                CompactExpiriesLocked();
            }
            finally
            {
                publishing = false;
                area.Delta.DrainRetiredComponents();
            }
        }
    }
}
