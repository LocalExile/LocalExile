/// <summary>
/// What changed in the area's world in one frame, made once: records about its entities, in the order they were made.
/// At the frame's end every connection in the area is written the same bytes (Program.EndWorldFrame): an entity has one
/// id for every client, a player's own client too (S→C 0x22). Owned by the area's frame.
/// </summary>
public sealed class AreaDelta(GameArea area)
{
    public enum Kind : byte
    {
        /// <summary>Not about one object (S→C 0x20 monster types): first in the frame.</summary>
        Message,
        World,
        Create,
        Remove,
        /// <summary>A private NPC Talk which a newer direct Talk may supersede before its frame is written.</summary>
        NpcTalk,
        /// <summary>Withdraw a viewer's copy until the next create, leaving the area object intact.</summary>
        Hide,
    }

    /// <param name="Entity">The object the record is about (0 for a message).</param>
    /// <param name="Order">Where the client applies it in the frame (the record's own header).</param>
    /// <param name="Except">A player whose connection does not get it (it has the object already: its own player).</param>
    /// <param name="Only">The one player whose connection gets it (what a joining client is missing).</param>
    public readonly record struct Record(uint Entity, byte[] Bytes, string? Log, WorldOrder Order, Kind Kind,
        Player? Except = null, Player? Only = null)
    {
        internal QueuedActionHit? Hit { get; init; }
        internal long? RemovalThrough { get; init; }
        // Keep the presence bit alongside the other flags. A padded nullable here would
        // grow every delta slot by eight bytes after adding the viewer incarnation.
        readonly long directRemoval;
        readonly bool hasDirectRemoval;
        internal long? DirectRemoval
        {
            get => hasDirectRemoval ? directRemoval : null;
            init => (hasDirectRemoval, directRemoval) = (value.HasValue, value.GetValueOrDefault());
        }
        internal bool PublishedOnly { get; init; }
        internal WorldOutput.Packet[]? FinalUpdates { get; init; }
        internal long CreateSequence { get; init; }
        internal long ViewerSequence { get; init; }
        // World records use this slot for a queued create, a join catch-up stamp or an initial presentation marker.
        internal object? Extra { get; init; }
        internal bool InitialPresentation => ReferenceEquals(Extra, InitialPresentationMark);
        internal CatchupRecord? Catchup => Extra as CatchupRecord;
        internal QueuedCreate? Delivery
        {
            get => Extra as QueuedCreate;
            init => Extra = value;
        }
        internal ViewerRemoval? LocalRemoval { get; init; }
        public bool For(Player player) => !ReferenceEquals(Except, player) && (Only is null || ReferenceEquals(Only, player))
            && LocalRemoval?.Consumed != true;
    }

    // A direct reconstruction can consume this viewer's removal and reuse the
    // shared sequence before the queued copy reaches the same send gate.
    internal sealed class ViewerRemoval(Player viewer, long through)
    {
        internal readonly Player Viewer = viewer;
        // Two private incarnations can both borrow one shared create sequence.
        internal readonly long Through = through;
        internal volatile bool Consumed;
    }

    // A join snapshot queued for one connection; direct deliveries after the snapshot supersede just their own keys.
    internal sealed class CatchupRecord(ushort message, (uint Key, long Version)[] keys)
    {
        internal readonly ushort Message = message;
        internal readonly (uint Key, long Version)[] Keys = keys;
    }

    internal static readonly object InitialPresentationMark = new();

    List<Record> records = [], held = [];
    readonly HashSet<uint> created = [];
    // A held removal owns the next frame's last phase before a replacement can
    // use that ID. Keep its successor and all of the successor's records together.
    Dictionary<uint, List<Record>>? replacements;
    readonly Dictionary<uint, List<Player>> createdFor = [];
    readonly Dictionary<uint, List<(List<Record> Queue, int Slot)>> actions = [];
    int cancelled, cancelledHeld;

    // A direct send can overtake a queued broadcast as well as an individual join.
    // Store exceptions on the queued copy, never on the connection indefinitely.
    internal sealed class QueuedCreate(Record record)
    {
        internal readonly uint Id = record.Entity;
        internal readonly long Sequence = record.CreateSequence;
        internal readonly long ViewerSequence = record.ViewerSequence;
        internal readonly Player? Only = record.Only, Except = record.Except;
        internal HashSet<Player>? Skipped;
    }

    readonly Dictionary<uint, List<QueuedCreate>> deliveries = [];
    readonly List<QueuedCreate> takenCreates = [];

    Record QueueCreate(Record record)
    {
        var copy = new QueuedCreate(record);
        lock (deliveries)
        {
            if (!deliveries.TryGetValue(copy.Id, out var queue)) deliveries[copy.Id] = queue = [];
            queue.Add(copy);
        }
        if (record.Only is { } viewer && viewer.Connection.AreaCreateOf(copy.Id) > copy.Sequence)
            SkipQueued(viewer, copy.Id, copy.Sequence, copy.Sequence, long.MaxValue);
        return record with { Extra = copy };
    }

    internal void SkipQueued(Player viewer, uint id, long from, long through, long viewerThrough)
    {
        lock (deliveries)
        {
            if (!viewer.Connection.CanReceiveArea || !deliveries.TryGetValue(id, out var queue)) return;
            foreach (var copy in queue)
                if (copy.Sequence >= from && copy.Sequence <= through
                    && (copy.Sequence < through || copy.ViewerSequence <= viewerThrough)
                    && copy.Except != viewer && (copy.Only is null || copy.Only == viewer))
                    (copy.Skipped ??= []).Add(viewer);
        }
    }

    internal bool Skipped(QueuedCreate copy, Player viewer)
    {
        lock (deliveries) return copy.Skipped?.Contains(viewer) == true;
    }

    void Release(QueuedCreate copy)
    {
        if (deliveries.TryGetValue(copy.Id, out var queue) && queue.Remove(copy) && queue.Count == 0)
            deliveries.Remove(copy.Id);
    }

    void CreatedFor(uint id, Player player)
    {
        if (!createdFor.TryGetValue(id, out var list)) createdFor[id] = list = [];
        if (!list.Contains(player)) list.Add(player);
    }

    void Enqueue(List<Record> queue, Record record)
    {
        IndexAction(queue, queue.Count, record);
        queue.Add(record);
    }

    void IndexAction(List<Record> queue, int slot, Record r)
    {
        if (r.Kind != Kind.World || r.Bytes.Length < 2
            || (r.Bytes[0] << 8 | r.Bytes[1]) != GameServer.Core.Protocol.Instance.InstanceProtocol.ActionStartedId) return;
        if (!actions.TryGetValue(r.Entity, out var slots)) actions[r.Entity] = slots = [];
        slots.Add((queue, slot));
    }

    void Reindex()
    {
        actions.Clear();
        for (int i = 0; i < records.Count; i++) IndexAction(records, i, records[i]);
        for (int i = 0; i < held.Count; i++) IndexAction(held, i, held[i]);
    }

    void Compact()
    {
        if (cancelled > 0) records.RemoveAll(static r => r.Bytes is null);
        if (cancelledHeld > 0) held.RemoveAll(static r => r.Bytes is null);
        cancelled = cancelledHeld = 0;
    }
    // Entities created for players alone (each one's quest view, a private ground item; a quest object with a fixed id may
    // be in several players' views): every record about them is their viewers' only.
    internal readonly record struct PrivateView(long Sequence, long Viewer);
    readonly Dictionary<uint, Dictionary<Player, PrivateView>> viewers = [];
    readonly HashSet<uint> sharedLifetimes = [];
    int viewerCount;

    /// <summary>The player a record about a private entity goes to when <paramref name="sender"/> made it: the sender when
    /// it is one of its viewers (null otherwise: the record goes to each viewer).</summary>
    public Player? ViewerOf(uint entity, Player sender) => PrivateCreationOf(entity, sender).HasValue ? sender : null;

    internal long? PrivateCreationOf(uint id, Player viewer)
    {
        if (Volatile.Read(ref viewerCount) == 0) return null;
        lock (viewers)
            return viewers.TryGetValue(id, out var those) && those.TryGetValue(viewer, out var copy)
                ? copy.Sequence : null;
    }

    internal void RegisterPrivate(uint id, Player viewer, long sequence) =>
        RegisterPrivate(id, viewer, sequence, sequence);

    internal void RegisterPrivate(uint id, Player viewer, long sequence, long viewerSequence)
    {
        // A viewer-specific reconstruction of a shared body never makes its updates private.
        if (!Program.ReplayableEntity(id) || area.Objects.CreationOf(id).HasValue
            || area.Monsters.ContainsKey(id) || area.DormantRoster.ContainsKey(id)) return;
        lock (viewers)
        {
            if (!viewer.Connection.CanReceiveArea) return;
            if (!viewers.TryGetValue(id, out var those))
            {
                viewers[id] = those = [];
                Volatile.Write(ref viewerCount, viewers.Count);
            }
            var previous = those.GetValueOrDefault(viewer);
            if (previous.Sequence >= sequence) return;
            // Private quest views share component stores until their last copy is gone.
            // A direct overwrite can replace that last copy without a separate removal.
            if (previous.Sequence != 0 && those.Count == 1) RetirePrivateComponentsLocked(id);
            those[viewer] = new(sequence, viewerSequence);
        }
    }

    internal void RetirePrivate(uint id, Player viewer, long sequence)
    {
        lock (viewers)
        {
            if (!viewers.TryGetValue(id, out var those) || those.GetValueOrDefault(viewer).Sequence != sequence) return;
            those.Remove(viewer);
            if (those.Count != 0) return;
            viewers.Remove(id);
            Volatile.Write(ref viewerCount, viewers.Count);
            RetirePrivateComponentsLocked(id);
        }
    }

    internal void ReleasePlayer(Player player)
    {
        if (Volatile.Read(ref viewerCount) == 0) return;
        lock (viewers)
        {
            if (viewers.Count == 0) return;
            List<uint>? empty = null;
            foreach (var (id, those) in viewers)
            {
                if (those.Remove(player) && those.Count == 0)
                    (empty ??= []).Add(id);
            }
            if (empty is null) return;
            for (int i = 0; i < empty.Count; i++)
            {
                uint id = empty[i];
                viewers.Remove(id);
                RetirePrivateComponentsLocked(id);
            }
            Volatile.Write(ref viewerCount, viewers.Count);
        }
    }

    internal void TrimIdle()
    {
        if (Volatile.Read(ref viewerCount) != 0)
        {
            lock (viewers)
            {
                if (viewers.Count != 0)
                {
                    foreach (uint id in viewers.Keys) RetirePrivateComponentsLocked(id);
                    viewers.Clear();
                    Volatile.Write(ref viewerCount, 0);
                }
            }
        }
    }

    internal bool CanReplay(uint entity, Player player, out long sequence)
    {
        // A replacement marks its old components retired under the replay lock.
        // Read the lifetime first so a racing replacement either vetoes this
        // snapshot or leaves it addressed to the original body.
        sequence = Program.ReplayableEntity(entity) ? area.Objects.CreationOf(entity) ?? 0 : 0;
        lock (viewers)
        {
            if (viewers.TryGetValue(entity, out var those))
            {
                if (!those.TryGetValue(player, out var copy)) return false;
                sequence = copy.Sequence;
            }
            return !retiredComponents.Contains(entity);
        }
    }

    // Each publisher drains retirement before taking its input. Only the owner
    // drains it, so a retirement during this batch vetoes detached values too.
    // Resolve the lifetime before that check, then never resolve the ID again.
    internal bool AddComponent(uint entity, byte[] bytes)
    {
        var record = Ordered(entity, bytes, null, Kind.World);
        if (!Program.ReplayableEntity(entity))
        {
            Add(record);
            return true;
        }

        var sequence = area.Objects.CreationOf(entity);
        lock (viewers)
        {
            if (retiredComponents.Contains(entity)) return false;
            if (viewers.TryGetValue(entity, out var those))
            {
                foreach (var (viewer, original) in those)
                    QueueForFrame(record with { Only = viewer, CreateSequence = original.Sequence });
                return true;
            }
        }
        if (sequence.HasValue)
        {
            record = record with { CreateSequence = sequence.Value };
            area.Objects.Written(record);
        }
        QueueForFrame(record);
        return true;
    }

    public int Count => records.Count - cancelled;

    internal IEnumerable<Record> PendingSharedWorld()
    {
        foreach (var record in records)
            if (record.Kind == Kind.World && record.Only is null && record.Except is null
                && record.CreateSequence != 0) yield return record;
    }

    internal IEnumerable<Record> PendingSharedWorld(Player player)
    {
        foreach (var record in records)
            if (record.Kind == Kind.World && record.CreateSequence != 0 && record.For(player)) yield return record;
        foreach (var record in held)
            if (record.Kind == Kind.World && record.CreateSequence != 0 && record.For(player)) yield return record;
        if (replacements is not null)
            foreach (var queue in replacements.Values)
                foreach (var record in queue)
                    if (record.Kind == Kind.World && record.CreateSequence != 0 && record.For(player))
                        yield return record;
    }

    /// <summary>Whether this frame's undrained records already contain a create for <paramref name="entity"/>
    /// that will be written to <paramref name="player"/> when this frame ends.</summary>
    public bool HasCreateFor(uint entity, Player player) =>
        createdFor.GetValueOrDefault(entity)?.Contains(player) == true
        || (created.Contains(entity) && records.Any(r => r.Kind == Kind.Create && r.Entity == entity && r.For(player)))
        || replacements?.GetValueOrDefault(entity)?.Any(r => r.Kind == Kind.Create && r.For(player)) == true;

    /// <summary>Remove a shared object even when its replay was sent only to individual joining players.</summary>
    public void RemoveSharedObject(uint entity, byte[] bytes, string? log = null) =>
        RemoveSharedObject(entity, bytes, log, publishedOnly: false);

    public void RemoveSharedObject(uint entity, byte[] bytes, string? log, bool publishedOnly)
    {
        area.AssertOwner();
        if (Volatile.Read(ref viewerCount) != 0)
            lock (viewers) { if (viewers.Remove(entity)) Volatile.Write(ref viewerCount, viewers.Count); }
        Add(Ordered(entity, bytes, log, Kind.Remove) with { PublishedOnly = publishedOnly });
    }

    // Detach queued input at retirement. Only the frame can erase published stats and
    // life, so finish that part before it publishes any replacement's queued values.
    readonly HashSet<uint> retiredComponents = [];
    volatile bool retirementPending;
    bool retirementScheduled;
    internal bool RetirementPending => retirementPending;

    // Values staged after a racing replacement belong to the next publication.
    // Leave them in the producer queue until the old baseline has been cleared.
    internal bool TryTakeComponent<T>(System.Collections.Concurrent.ConcurrentDictionary<uint, T> pending,
        uint entity, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
    {
        if (!Program.ReplayableEntity(entity)) return pending.TryRemove(entity, out value);
        lock (viewers)
        {
            if (!retiredComponents.Contains(entity)) return pending.TryRemove(entity, out value);
            value = default;
            return false;
        }
    }

    internal void DeferComponentRemoval(uint entity) => DeferComponentRemoval(entity, true);

    internal void DeferComponentRemoval(uint entity, bool scheduleDeferred)
    {
        lock (viewers)
        {
            if (!viewers.ContainsKey(entity)) RetireComponentsLocked(entity, scheduleDeferred);
        }
    }

    internal void InstallShared(uint entity, bool replace)
    {
        lock (viewers)
        {
            if (viewers.ContainsKey(entity) || replace) RetireComponentsLocked(entity);
            sharedLifetimes.Add(entity);
        }
    }

    internal void RetireShared(uint entity, bool scheduleDeferred)
    {
        lock (viewers)
        {
            sharedLifetimes.Remove(entity);
            if (!viewers.ContainsKey(entity)) RetireComponentsLocked(entity, scheduleDeferred);
        }
    }

    void RetirePrivateComponentsLocked(uint entity, bool scheduleDeferred = true)
    {
        if (sharedLifetimes.Contains(entity)) return;
        RetireComponentsLocked(entity, scheduleDeferred);
    }

    void RetireComponentsLocked(uint entity, bool scheduleDeferred = true)
    {
        area.Stats.RemovePending(entity);
        area.Life.RemovePending(entity);
        area.Buffs.Retire(entity);
        retiredComponents.Add(entity);
        retirementPending = true;
        if (!scheduleDeferred || retirementScheduled) return;
        retirementScheduled = true;
        area.Defer(static a => a.Delta.DrainScheduledRetiredComponents());
    }

    void DrainScheduledRetiredComponents()
    {
        lock (viewers) retirementScheduled = false;
        DrainRetiredComponents();
    }

    void RemoveRetiredComponents(uint id)
    {
        area.Stats.RemoveWritten(id);
        area.Life.RemoveWritten(id);
        area.Buffs.RemoveRetired(id);
    }

    internal void DrainRetiredComponents()
    {
        if (!retirementPending) return;
        uint single = 0;
        uint[]? ids = null;
        int count = 0;
        bool one = false;
        lock (viewers)
        {
            if (retiredComponents.Count == 0)
            {
                retirementPending = false;
                return;
            }
            if (retiredComponents.Count == 1)
            {
                foreach (uint id in retiredComponents)
                {
                    single = id;
                    break;
                }
                retiredComponents.Clear();
                one = true;
            }
            else
            {
                count = retiredComponents.Count;
                ids = System.Buffers.ArrayPool<uint>.Shared.Rent(count);
                int i = 0;
                foreach (uint id in retiredComponents) ids[i++] = id;
                retiredComponents.Clear();
            }
            retirementPending = false;
        }
        if (one)
        {
            RemoveRetiredComponents(single);
            return;
        }
        if (ids is null) return;
        try
        {
            for (int i = 0; i < count; i++) RemoveRetiredComponents(ids[i]);
        }
        finally
        {
            System.Buffers.ArrayPool<uint>.Shared.Return(ids);
        }
    }

    // The replay entry was already retired by the direct sender. Only viewers of that lifetime
    // should receive the delta. A new private view must never be promoted to a broadcast here.
    internal void RemoveDirect(Record record)
    {
        area.AssertOwner();
        QueueForFrame(record);
    }

    /// <summary>Retire just one client's copy, preserving the object's replay, components and private viewers.</summary>
    public void HideFor(uint entity, Player viewer, string? log = null)
    {
        area.AssertOwner();
        var bytes = GameServer.Core.Protocol.Instance.InstanceProtocol.RemoveObject(entity, uint.MaxValue, 0);
        var record = new Record(entity, bytes, log, WorldOrder.Last, Kind.Hide, Only: viewer)
            { CreateSequence = viewer.Connection.AreaCreateOf(entity) ?? area.Objects.CreationOf(entity) ?? 0 };
        QueueForFrame(record);
    }

    /// <summary>Forgets a departed player from every private-entity viewer list and purges any pending <see cref="Record.Only"/>
    /// records queued solely for them so long-lived areas (such as hideouts) neither retain closed sessions nor hold
    /// subsequent updates behind an undeliverable create.</summary>
    public void RemoveViewer(Player player)
    {
        player.Connection.AreaDetached = true;
        List<uint>? empty = null;
        // A first registration may already be under this lock, before publishing viewerCount.
        lock (viewers)
        {
            foreach (var (entity, list) in viewers)
            {
                if (list.Remove(player) && list.Count == 0)
                    (empty ??= []).Add(entity);
            }
            if (empty is not null)
            {
                foreach (uint entity in empty)
                {
                    viewers.Remove(entity);
                    RetirePrivateComponentsLocked(entity, scheduleDeferred: false);
                }
                Volatile.Write(ref viewerCount, viewers.Count);
            }
        }
        // A disconnect has no Remove record. Retire components when the last private view vanishes.
        if (empty is not null) DrainRetiredComponents();
        Compact();
        bool Departed(Record record)
        {
            if (!ReferenceEquals(record.Only, player)) return false;
            if (record.Delivery is { } copy) lock (deliveries) Release(copy);
            if (record.DirectRemoval.HasValue) area.TookDelta([record]);
            return true;
        }
        records.RemoveAll(Departed);
        held.RemoveAll(Departed);
        if (replacements is not null)
            foreach (var queue in replacements.Values) queue.RemoveAll(Departed);
        foreach (var (id, list) in createdFor)
            if (list.Remove(player) && list.Count == 0) createdFor.Remove(id);
        lock (deliveries)
        {
            for (int i = takenCreates.Count - 1; i >= 0; i--)
                if (takenCreates[i].Only == player)
                {
                    Release(takenCreates[i]);
                    takenCreates.RemoveAt(i);
                }
            foreach (var queue in deliveries.Values)
                foreach (var copy in queue) copy.Skipped?.Remove(player);
        }
        Reindex();
    }

    /// <summary>Discards undelivered frame delta records once no client remains in the area (for example when a player
    /// leaves their hideout). Durable state is already committed to Area.Objects / Buffs / Stats / Life and will be
    /// replayed cleanly via Join on re-entry instead of delivering stale departure records to the next entrant.</summary>
    public void DiscardPending()
    {
        // A new entrant can already be attached while no framed viewer remains.
        // Complete the discarded copies even if this driver keeps running.
        lock (deliveries)
        {
            deliveries.Clear();
            takenCreates.Clear();
        }
        area.TookDelta(records, discarded: true);
        area.TookDelta(held, discarded: true);
        if (replacements is not null)
            foreach (var queue in replacements.Values) area.TookDelta(queue, discarded: true);
        actions.Clear();
        cancelled = cancelledHeld = 0;
        records.Clear();
        held.Clear();
        replacements = null;
        created.Clear();
        createdFor.Clear();
    }

    // Failed transfers change stays, but the client keeps its view until a removal is staged.
    public bool TryIntroducePeer(Player viewer, uint id, Player.AreaRegistration peer)
    {
        area.AssertOwner();
        var known = viewer.Registration.Entity.VisiblePeers ??= [];
        if (known.TryGetValue(id, out var previous))
        {
            if (previous == peer.PeerIdentity) return false;
            RemovePeer(viewer, id, previous, null);
        }
        known[id] = peer.PeerIdentity;
        return true;
    }

    public void ReconcilePeers(Player viewer, Player[] present)
    {
        area.AssertOwner();
        if (viewer.Registration.Entity.VisiblePeers is not { } known) return;
        foreach (var (id, previous) in known)
            if (!present.Any(p => p.Id == id && p.Registration.PeerIdentity == previous))
                RemovePeer(viewer, id, previous, null);
    }

    public void RemovePeer(Player viewer, uint id, Player.AreaRegistration peer, string? log) =>
        RemovePeer(viewer, id, peer.PeerIdentity, log);

    void RemovePeer(Player viewer, uint id, WeakReference<Player> peer, string? log)
    {
        area.AssertOwner();
        if (viewer.Registration.Entity.VisiblePeers is not { } known || known.GetValueOrDefault(id) != peer) return;
        known.Remove(id);
        if (createdFor.TryGetValue(id, out var recipients) && recipients.Remove(viewer))
        {
            // This private introduction has not left the frame. Withdraw the create
            // and its held equipment together so a later create cannot precede a held remove.
            if (recipients.Count == 0) createdFor.Remove(id);
            Compact();
            records.RemoveAll(r => r.Entity == id && r.Only == viewer && r.Kind == Kind.Create);
            held.RemoveAll(r => r.Entity == id && r.Only == viewer);
            Reindex();
            return;
        }
        var bytes = GameServer.Core.Protocol.Instance.InstanceProtocol.RemoveObject(id, uint.MaxValue, 0);
        Enqueue(records, new(id, bytes, log, WorldOrder.Last, Kind.Remove, Only: viewer));
    }

    /// <summary>Commit the local player's removal and retire its components together, after any waiting
    /// ownership change.</summary>
    public void RemovePlayer(Player player, byte[] bytes, string? log)
    {
        lock (area.Buffs.PlayerRemovalGate)
            if (area.Buffs.CanRetire(player))
            {
                if (player.LeavingArea && !player.Closed) area.Buffs.WithdrawForTransfer(player);
                Add(player.Id, bytes, log, Kind.Remove, except: player);
            }
    }

    void RemoveComponents(uint entity)
    {
        area.Buffs.Removed(entity);
        area.Stats.Removed(entity);
        area.Life.Removed(entity);
    }

    /// <summary>Whether a record about <paramref name="entity"/>, made for every client and ordered before the creates,
    /// reaches <paramref name="viewer"/> only in the frame after next: the next one has the entity's create for that
    /// client (see <see cref="Add(Record)"/>).</summary>
    public bool Holds(uint entity, Player viewer)
    {
        area.AssertOwner();
        // A single joiner splits a broadcast. Two or more hold the whole broadcast (HoldForCreate).
        return created.Contains(entity) || createdFor.TryGetValue(entity, out var recipients)
            && (recipients.Count > 1 || recipients.Contains(viewer));
    }

    // A join snapshot reconstructs a body from the roster. A returning owner
    // also keeps its own copy while the other viewers receive the body again.
    long CreateSequence(Record record)
    {
        uint id = record.Entity;
        if (record.Only is not null || record.Except is not null)
        {
            if (area.Objects.CreationOf(id) is { } shared) return shared;
            if (record.Except?.Connection.OwnedAreaCreate(id) is { } owner
                && (area.Monsters.ContainsKey(id) || area.DormantRoster.ContainsKey(id))) return owner;
        }
        return WorldObject.NextSequence();
    }

    /// <summary>A framed update for the exact object the sender observed or admitted.</summary>
    public void AddWorld(WorldObject target, byte[] bytes, string? log, WorldOrder order, Player? only) =>
        Add(new(target.Id, bytes, log, order, Kind.World, Only: only)
            {
                CreateSequence = Program.ReplayableEntity(target.Id) ? target.AreaSequence ?? 0 : 0,
                ViewerSequence = only is null ? 0 : target.ViewerSequence,
            });

    public void Add(Record record)
    {
        area.AssertOwner();
        if (record.Kind == Kind.Create && record.CreateSequence == 0)
            record = record with { CreateSequence = CreateSequence(record) };
        if (record.Kind == Kind.Remove && record.RemovalThrough is null)
            record = record with { RemovalThrough = WorldObject.LatestSequence };
        // Shared entities replayed to a joining player (peer players 0x20000000, shared monsters 0x08000000,
        // dormant monsters, area objects) must never register that joiner as the entity's sole private viewer.
        if (record.Kind == Kind.Create && record.Only is { } owner && record.Except is null)
        {
            RegisterPrivate(record.Entity, owner, record.CreateSequence, record.ViewerSequence);
        }
        else if (record.Only is null && record.Entity != 0 && Volatile.Read(ref viewerCount) != 0)
        {
            Player[]? snapshot;
            lock (viewers) snapshot = viewers.TryGetValue(record.Entity, out var all) ? all.Keys.ToArray() : null;
            if (snapshot is not null)
            {
                foreach (var viewer in snapshot)
                    if (record.For(viewer)) Add(record with { Only = viewer, Except = null });
                return;
            }
        }
        if (record.Kind == Kind.World && record.CreateSequence == 0 && record.Only is { } recipient
            && PrivateCreationOf(record.Entity, recipient) is { } original)
            record = record with { CreateSequence = original };
        bool retiredPrivate = false;
        if (record.Kind == Kind.Remove && record.Only is { } gone && Volatile.Read(ref viewerCount) != 0)
        {
            lock (viewers)
                if (viewers.TryGetValue(record.Entity, out var left))
                {
                    if (left.TryGetValue(gone, out var copy))
                    {
                        if (record.DirectRemoval is { } requested && requested != copy.Sequence) return;
                        record = record with { DirectRemoval = copy.Sequence, ViewerSequence = copy.Viewer };
                        left.Remove(gone);
                    }
                    if (left.Count == 0)
                    {
                        viewers.Remove(record.Entity);
                        Volatile.Write(ref viewerCount, viewers.Count);
                        RetirePrivateComponentsLocked(record.Entity, scheduleDeferred: false);
                        retiredPrivate = true;
                    }
                }
        }
        // An off-frame replacement can reach a viewer before even a regular frame removal.
        if (record.Kind == Kind.Remove && record.Only is null && area.Objects.RetireForFrame(record)) return;
        // Area components can be held behind another viewer's local birth even
        // when this object's create was in an earlier frame. Bind them at admission.
        if (record.Kind == Kind.World && record.CreateSequence == 0 && Program.ReplayableEntity(record.Entity)
            && area.Objects.CreationOf(record.Entity) is { } sequence)
            record = record with { CreateSequence = sequence };
        var replay = record;
        if (record.Kind == Kind.Create && Program.ReplayableEntity(record.Entity)) record = QueueCreate(record);
        area.Objects.Written(replay);
        if (record.Kind == Kind.Remove && record.Only is null) RemoveComponents(record.Entity);
        if (retiredPrivate) DrainRetiredComponents();
        // A viewer can replace its private object directly before this frame
        // writes. Keep the whole terminal pair available to that viewer only.
        if (record.Kind == Kind.Remove && record.Only is not null && record.DirectRemoval is { } privateSequence)
            area.RouteRemoval(record with { RemovalThrough = privateSequence }, null);
        else QueueForFrame(record);
    }

    void QueueForFrame(Record record)
    {
        if (replacements is not null && replacements.TryGetValue(record.Entity, out var pending))
        {
            pending.Add(record);
            return;
        }
        if (record.Kind == Kind.Create)
        {
            if ((created.Contains(record.Entity) || createdFor.ContainsKey(record.Entity))
                && HasHeldRemoval(record.Entity, record.Only))
            {
                (replacements ??= [])[record.Entity] = [record];
                return;
            }
            if (record.Only is { } only) CreatedFor(record.Entity, only);
            else created.Add(record.Entity);
        }
        else if (record.Kind is Kind.Remove or Kind.Hide)
        {
            // A removal in the same frame as the object's create waits for the next frame so it never precedes
            // or drops below any AfterBirth/World records held for that frame (matching WorldOutput).
            if (HoldForCreate(record)) return;
        }
        // The client applies a frame's creates in its last phase (WorldOrder.Last, 0x142183ce0): a record about an object
        // created in this frame that would be applied before that goes in the next frame.
        else if (record.Kind != Kind.Message && record.Order.CompareTo(WorldOrder.Last) < 0 && HoldForCreate(record))
            return;
        Enqueue(records, record);
    }

    bool HasHeldRemoval(uint entity, Player? only)
    {
        foreach (var record in held)
            if (record.Entity == entity && record.Kind is Kind.Remove or Kind.Hide
                && (only is null || record.For(only))) return true;
        // A retirement on another thread can precede its deferred delta.
        foreach (var record in records)
            if (record.Entity == entity && record.Kind == Kind.Create
                && (only is null || record.For(only))
                && area.PendingRemoval(record.CreateSequence, only ?? record.Only) is not null) return true;
        return false;
    }

    void BeginNextFrame(List<Record> taken)
    {
        // A taken broadcast is still awaiting the send gates of the current frame.
        // The driver finishes those writes before taking the next delta.
        lock (deliveries)
        {
            foreach (var copy in takenCreates) Release(copy);
            takenCreates.Clear();
            foreach (var record in taken)
                if (record.Delivery is { } copy) takenCreates.Add(copy);
        }
        Reindex();
        if (replacements is not { } waiting) return;
        replacements = null;
        // Replay and component changes were committed at admission. Apply only the
        // scheduling rules again, including the new create's own birth fence.
        foreach (var queue in waiting.Values)
            foreach (var record in queue) QueueForFrame(record);
    }

    bool HoldForCreate(Record record)
    {
        if (created.Contains(record.Entity))
        {
            Enqueue(held, record);
            return true;
        }
        if (!createdFor.TryGetValue(record.Entity, out var recipients)) return false;
        if (record.Only is { } only)
        {
            if (!recipients.Contains(only)) return false;
            Enqueue(held, record);
            return true;
        }
        Player? match = null;
        int matches = 0;
        foreach (var player in recipients)
        {
            if (ReferenceEquals(record.Except, player)) continue;
            match = player;
            if (++matches > 1) break;
        }
        if (matches == 0) return false;
        if (matches == 1 && record.Except is null)
        {
            Enqueue(held, record with { Only = match });
            Enqueue(records, record with { Except = match });
            return true;
        }
        Enqueue(held, record);
        return true;
    }

    /// <summary>A world record (u16 id, u32 object, u32 order key, u16 checkpoint) as it is: its order from its header.
    /// Active lockstep creates and removals always carry key 0xffffffff (WorldOrder.Last) so they sort in the client's
    /// create/remove phase regardless of caller defaults.</summary>
    public void Add(uint entity, byte[] bytes, string? log = null, Kind kind = Kind.World, Player? except = null, Player? only = null) =>
        Add(Ordered(entity, bytes, log, kind, except, only));

    static Record Ordered(uint entity, byte[] bytes, string? log, Kind kind, Player? except = null, Player? only = null)
    {
        if (kind == Kind.Create && bytes.Length >= 12
            && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)) != uint.MaxValue
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)) != 0))
        {
            bytes = bytes.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), 0);
        }
        else if (kind == Kind.Remove && bytes.Length >= 10
            && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)) != uint.MaxValue)
        {
            bytes = bytes.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
        }
        return new(entity, bytes, log, kind == Kind.Message || bytes.Length < 12 ? WorldOrder.First
            : new(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10))), kind, except, only);
    }

    /// <summary>Withdraws one viewer's exact MoveTo packet if it has not gone out yet.
    /// Keep slots stable while the frame's records are being inspected.</summary>
    public bool DiscardMove(byte[] packet)
    {
        area.AssertOwner();
        if (packet.Length < 2
            || (packet[0] << 8 | packet[1]) != GameServer.Core.Protocol.Instance.InstanceProtocol.MoveToId)
            return false;
        return Discard(records, ref cancelled) || Discard(held, ref cancelledHeld) || DiscardReplacement();

        bool Discard(List<Record> queue, ref int count)
        {
            for (int i = queue.Count - 1; i >= 0; i--)
                if (queue[i].Only is not null && ReferenceEquals(queue[i].Bytes, packet))
                {
                    queue[i] = default;
                    count++;
                    return true;
                }
            return false;
        }

        bool DiscardReplacement()
        {
            var waiting = replacements;
            if (waiting is null) return false;
            foreach (var (entity, queue) in waiting)
                for (int i = queue.Count - 1; i >= 0; i--)
                    if (queue[i].Only is not null && ReferenceEquals(queue[i].Bytes, packet))
                    {
                        queue.RemoveAt(i);
                        if (queue.Count == 0) waiting.Remove(entity);
                        return true;
                    }
            return false;
        }
    }

    /// <summary>Drops any queued <c>ActionStarted</c> (<c>0x01ab</c>) records for <paramref name="entity"/> that have not
    /// been flushed yet in this frame (for example a monster that queued a charge earlier in the frame and died before
    /// the frame ended).</summary>
    public void DiscardActions(uint entity)
    {
        area.AssertOwner();
        replacements?.GetValueOrDefault(entity)?.RemoveAll(static r => r.Kind == Kind.World && r.Bytes.Length >= 2
            && (r.Bytes[0] << 8 | r.Bytes[1]) == GameServer.Core.Protocol.Instance.InstanceProtocol.ActionStartedId);
        if (!actions.Remove(entity, out var slots)) return;
        // Only this generation's existing slots. New actions under the same id start a new list.
        foreach (var (queue, slot) in slots)
        {
            queue[slot] = default;
            if (ReferenceEquals(queue, records)) cancelled++;
            else cancelledHeld++;
        }
    }

    /// <summary>The frame's records, taken for its end; what waited for a create of this frame starts the next.</summary>
    public IReadOnlyList<Record> Take()
    {
        Compact();
        var taken = records;
        records = held;
        held = [];
        created.Clear();
        createdFor.Clear();
        area.TookDelta(taken);
        BeginNextFrame(taken);
        return taken;
    }

    /// <summary>Let rules append records to this frame while create and viewer routing still apply.
    /// Each recipient sees only its own records via <see cref="Record.For"/>.</summary>
    internal IReadOnlyList<Record> TakeForFrame(IReadOnlyList<Player> dueMembers, IGameLogic? rules)
    {
        if (Count > 0 && rules is not null)
        {
            if (cancelled > 0)
            {
                Compact();
                Reindex();
            }
            for (int i = 0; i < dueMembers.Count; i++)
                rules.WritingWorldDelta(dueMembers[i], records);
        }
        return Take(dueMembers);
    }

    /// <summary>The frame's records for <paramref name="dueMembers"/>; any <see cref="Record.Only"/> record whose target
    /// is not due this frame stays queued for its next frame instead of being dropped.</summary>
    public IReadOnlyList<Record> Take(IReadOnlyList<Player> dueMembers)
    {
        Compact();
        bool anyDeferred = false;
        for (int i = 0; i < records.Count; i++)
        {
            if (records[i].Only is { } target && !Contains(dueMembers, target))
            {
                anyDeferred = true;
                break;
            }
        }
        if (!anyDeferred) return Take();

        var taken = new List<Record>(records.Count);
        var nextRecords = new List<Record>();
        var nextHeld = new List<Record>();
        created.Clear();
        createdFor.Clear();
        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (record.Only is { } target && !Contains(dueMembers, target))
            {
                nextRecords.Add(record);
                if (record.Kind == Kind.Create) CreatedFor(record.Entity, target);
            }
            else
            {
                taken.Add(record);
            }
        }
        for (int i = 0; i < held.Count; i++)
        {
            var record = held[i];
            if (StillWaitingForDeferredCreate(record)) nextHeld.Add(record);
            else nextRecords.Add(record);
        }
        records = nextRecords;
        held = nextHeld;
        area.TookDelta(taken);
        BeginNextFrame(taken);
        return taken;
    }

    bool StillWaitingForDeferredCreate(Record record)
    {
        if (!createdFor.TryGetValue(record.Entity, out var recipients)) return false;
        if (record.Only is { } only) return recipients.Contains(only);
        foreach (var player in recipients)
            if (!ReferenceEquals(record.Except, player)) return true;
        return false;
    }

    static bool Contains(IReadOnlyList<Player> players, Player target)
    {
        for (int i = 0; i < players.Count; i++)
            if (ReferenceEquals(players[i], target)) return true;
        return false;
    }
}
