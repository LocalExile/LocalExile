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
        public bool For(Player player) => !ReferenceEquals(Except, player) && (Only is null || ReferenceEquals(Only, player));
    }

    List<Record> records = [], held = [];
    readonly HashSet<uint> created = [];
    readonly Dictionary<uint, List<Player>> createdFor = [];
    readonly Dictionary<uint, List<(List<Record> Queue, int Slot)>> actions = [];
    int cancelled, cancelledHeld;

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
    readonly Dictionary<uint, List<Player>> viewers = [];
    int viewerCount;

    /// <summary>The player a record about a private entity goes to when <paramref name="sender"/> made it: the sender when
    /// it is one of its viewers (null otherwise: the record goes to each viewer).</summary>
    public Player? ViewerOf(uint entity, Player sender)
    {
        if (Volatile.Read(ref viewerCount) == 0) return null;
        lock (viewers) return viewers.TryGetValue(entity, out var those) && those.Contains(sender) ? sender : null;
    }

    internal bool CanReplay(uint entity, Player player)
    {
        if (Volatile.Read(ref viewerCount) == 0) return true;
        lock (viewers) return !viewers.TryGetValue(entity, out var those) || those.Contains(player);
    }

    public int Count => records.Count - cancelled;

    /// <summary>Whether this frame's undrained records already contain a create for <paramref name="entity"/>
    /// that will be written to <paramref name="player"/> when this frame ends.</summary>
    public bool HasCreateFor(uint entity, Player player) =>
        createdFor.GetValueOrDefault(entity)?.Contains(player) == true
        || (created.Contains(entity) && records.Any(r => r.Kind == Kind.Create && r.Entity == entity && r.For(player)));

    /// <summary>Remove a shared object even when its replay was sent only to individual joining players.</summary>
    public void RemoveSharedObject(uint entity, byte[] bytes, string? log = null)
    {
        area.AssertOwner();
        if (Volatile.Read(ref viewerCount) != 0)
            lock (viewers) { if (viewers.Remove(entity)) Volatile.Write(ref viewerCount, viewers.Count); }
        Add(entity, bytes, log, Kind.Remove);
    }

    /// <summary>Retire just one client's copy, preserving the object's replay, components and private viewers.</summary>
    public void HideFor(uint entity, Player viewer, string? log = null)
    {
        area.AssertOwner();
        var bytes = GameServer.Core.Protocol.Instance.InstanceProtocol.RemoveObject(entity, uint.MaxValue, 0);
        var record = new Record(entity, bytes, log, WorldOrder.Last, Kind.Hide, Only: viewer);
        if (!HoldForCreate(record)) Enqueue(records, record);
    }

    /// <summary>Forgets a departed player from every private-entity viewer list and purges any pending <see cref="Record.Only"/>
    /// records queued solely for them so long-lived areas (such as hideouts) neither retain closed sessions nor hold
    /// subsequent updates behind an undeliverable create.</summary>
    public void RemoveViewer(Player player)
    {
        List<uint>? empty = null;
        if (Volatile.Read(ref viewerCount) != 0)
        {
            lock (viewers)
            {
                foreach (var (entity, list) in viewers)
                {
                    if (list.Remove(player) && list.Count == 0)
                        (empty ??= []).Add(entity);
                }
                if (empty is not null)
                {
                    foreach (uint entity in empty) viewers.Remove(entity);
                    Volatile.Write(ref viewerCount, viewers.Count);
                }
            }
        }
        // A disconnect has no Remove record. Retire components when the last private view vanishes.
        if (empty is not null)
            foreach (uint entity in empty) RemoveComponents(entity);
        Compact();
        records.RemoveAll(r => ReferenceEquals(r.Only, player));
        held.RemoveAll(r => ReferenceEquals(r.Only, player));
        foreach (var (id, list) in createdFor)
            if (list.Remove(player) && list.Count == 0) createdFor.Remove(id);
        Reindex();
    }

    /// <summary>Discards undelivered frame delta records once no client remains in the area (for example when a player
    /// leaves their hideout). Durable state is already committed to Area.Objects / Buffs / Stats / Life and will be
    /// replayed cleanly via Join on re-entry instead of delivering stale departure records to the next entrant.</summary>
    public void DiscardPending()
    {
        actions.Clear();
        cancelled = cancelledHeld = 0;
        records.Clear();
        held.Clear();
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
        return created.Contains(entity) || createdFor.GetValueOrDefault(entity)?.Contains(viewer) == true;
    }

    public void Add(Record record)
    {
        area.AssertOwner();
        // Shared entities replayed to a joining player (peer players 0x20000000, shared monsters 0x08000000,
        // dormant monsters, area objects) must never register that joiner as the entity's sole private viewer.
        if (record.Kind == Kind.Create && record.Only is { } owner && record.Except is null
            && (record.Entity & 0xF0000000) != 0x20000000 && (record.Entity & 0xF8000000) != 0x08000000
            && !area.Monsters.ContainsKey(record.Entity) && !area.DormantRoster.ContainsKey(record.Entity)
            && !area.Objects.Has(record.Entity))
        {
            lock (viewers)
            {
                if (!viewers.TryGetValue(record.Entity, out var those))
                {
                    viewers[record.Entity] = those = [];
                    Volatile.Write(ref viewerCount, viewers.Count);
                }
                if (!those.Contains(owner)) those.Add(owner);
            }
        }
        else if (record.Only is null && record.Entity != 0 && Volatile.Read(ref viewerCount) != 0)
        {
            Player[]? snapshot;
            lock (viewers) snapshot = viewers.TryGetValue(record.Entity, out var all) ? all.ToArray() : null;
            if (snapshot is not null)
            {
                foreach (var viewer in snapshot)
                    if (record.For(viewer)) Add(record with { Only = viewer, Except = null });
                return;
            }
        }
        bool stillViewed = false;
        if (record.Kind == Kind.Remove && record.Only is { } gone && Volatile.Read(ref viewerCount) != 0)
        {
            lock (viewers)
                if (viewers.TryGetValue(record.Entity, out var left))
                {
                    left.Remove(gone);
                    if (left.Count == 0) { viewers.Remove(record.Entity); Volatile.Write(ref viewerCount, viewers.Count); }
                    else stillViewed = true;
                }
        }
        area.Objects.Written(record);
        if (record.Kind == Kind.Create)
        {
            if (record.Only is { } only) CreatedFor(record.Entity, only);
            else created.Add(record.Entity);
        }
        // An object removed takes its components with it (its id may come back as another object).
        else if (record.Kind == Kind.Remove)
        {
            // Private quest views can share a fixed id. Only the last removal retires its components.
            if (!stillViewed) RemoveComponents(record.Entity);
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
    public void Add(uint entity, byte[] bytes, string? log = null, Kind kind = Kind.World, Player? except = null, Player? only = null)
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
        Add(new(entity, bytes, log, kind == Kind.Message || bytes.Length < 12 ? WorldOrder.First
            : new(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10))), kind, except, only));
    }

    /// <summary>Drops any queued <c>ActionStarted</c> (<c>0x01ab</c>) records for <paramref name="entity"/> that have not
    /// been flushed yet in this frame (for example a monster that queued a charge earlier in the frame and died before
    /// the frame ended).</summary>
    public void DiscardActions(uint entity)
    {
        area.AssertOwner();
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
        Reindex();
        return taken;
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
        Reindex();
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
