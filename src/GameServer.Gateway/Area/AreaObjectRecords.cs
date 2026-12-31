using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// What the area wrote of its objects (stash, benches, doodads, chests, shrines, portals, effects…): each one's create,
/// its latest record of each kind, and its active life/direct-buff/direct-stat snapshots until removal. A client that
/// joins the area is written the same (Join), as monsters and players join from their own state. Records for one player
/// alone (a player's quest view) are that player's, and Buffs/Stats managed by <see cref="AreaBuffs"/> and
/// <see cref="AreaStats"/> join themselves without duplication.
/// </summary>
public sealed class AreaObjectRecords(GameArea area)
{
    // Bootstrap can write the create and its initial presentations separately.
    // During that batch, newer writes supersede just their own snapshot keys.
    sealed class Replay : List<AreaDelta.Record>
    {
        internal long Initializer;
        internal bool Refreshed;
        internal HashSet<(ushort Message, uint Key)>? Updated;

        internal bool Accept(ushort message, uint key, bool initial)
        {
            if (Initializer == 0) return !initial;
            if (!initial)
            {
                (Updated ??= []).Add((message, key));
                return true;
            }
            return !(Refreshed && message == InstanceEntities.ComponentUpdateId)
                && Updated?.Contains((message, key)) != true;
        }
    }

    internal void FinishInitialization(IReadOnlyList<WorldObject> births)
    {
        lock (objects)
            foreach (var birth in births)
                if (objects.TryGetValue(birth.Id, out var replay) && replay.Initializer == birth.Sequence)
                {
                    replay.Initializer = 0;
                    replay.Updated = null;
                }
    }

    readonly Dictionary<uint, Replay> objects = [];
    // Shared ownership is released with its lifetime. Duplicate direct recipients
    // share it, so keep additional owners without allocating for the common single owner.
    readonly Dictionary<uint, Player> ownedBy = [];
    Dictionary<uint, List<Player>>? coOwners;
    // Summoned bodies use ordinary object IDs, but join from the live roster.
    // Retain just their sequence until the removal, which can follow roster eviction.
    readonly Dictionary<uint, long> rosterCreates = [];
    readonly Dictionary<uint, HashSet<Player>> directRecipients = [];
    // A replay purge can precede the actual destroy. Keep entering connections
    // independent of that cache until their first frame or departure.
    readonly HashSet<Player> entering = [];
    // A direct entrant misses frames taken before it becomes due. Compare state, never replay a
    // second create or a one-shot presentation. The first successful frame or prune drops this history.
    sealed class EntrySnapshot
    {
        internal Dictionary<byte, byte[]>? Components, Life;
        internal Dictionary<ushort, byte[]>? Buffs;
        internal Dictionary<uint, int>? Stats;

        internal void Remember(byte[] bytes)
        {
            switch (BinaryPrimitives.ReadUInt16BigEndian(bytes))
            {
                case InstanceEntities.ComponentUpdateId when bytes.Length > 14:
                    (Components ??= [])[bytes[14]] = bytes;
                    break;
                case InstanceProtocol.LifeUpdateId when bytes.Length > 20:
                    (Life ??= [])[bytes[20]] = bytes;
                    break;
                case InstanceEntities.AddBuffId when bytes.Length >= 14:
                    (Buffs ??= [])[BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(12))] = bytes;
                    break;
                case InstanceEntities.RemoveBuffId when bytes.Length >= 14:
                    Buffs?.Remove(BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(12)));
                    break;
                case InstanceEntities.StatsUpdateId:
                    if (TryReadStatsUpdate(bytes.AsSpan(12), out var pairs))
                        foreach (var (key, value) in pairs) (Stats ??= [])[key] = value;
                    break;
            }
        }
    }

    readonly Dictionary<Player, Dictionary<long, EntrySnapshot>> entrySnapshots = [];

    void RememberLocked(Player player, long sequence, byte[] bytes)
    {
        if (!entering.Contains(player) || !player.Connection.CanReceiveArea || bytes.Length < 12) return;
        if (BinaryPrimitives.ReadUInt16BigEndian(bytes) is not (InstanceEntities.ComponentUpdateId
            or InstanceProtocol.LifeUpdateId or InstanceEntities.AddBuffId or InstanceEntities.RemoveBuffId
            or InstanceEntities.StatsUpdateId)) return;
        if (!entrySnapshots.TryGetValue(player, out var sent)) entrySnapshots[player] = sent = [];
        if (!sent.TryGetValue(sequence, out var snapshot)) sent[sequence] = snapshot = new();
        snapshot.Remember(bytes);
    }

    readonly Dictionary<uint, Dictionary<byte, AreaDelta.Record>> lifeSnapshots = [];
    readonly Dictionary<uint, Dictionary<ushort, AreaDelta.Record>> directBuffs = [];
    readonly Dictionary<uint, Dictionary<uint, int>> directStats = [];

    static bool IsPlayer(uint id) => (id & 0xF0000000) == 0x20000000;
    static bool IsSharedMonster(uint id) => (id & 0xF8000000) == 0x08000000;

    void ClearSnapshotsLocked(uint id)
    {
        lifeSnapshots.Remove(id);
        directBuffs.Remove(id);
        directStats.Remove(id);
    }

    // A different producer can replace the retained create before the old owner
    // retires it. Detach the old rows now, before the replacement publishes its own.
    void InstallLocked(AreaDelta.Record create, Player? recipient = null)
    {
        uint id = create.Entity;
        bool replace = rosterCreates.Remove(id) || objects.ContainsKey(id);
        area.Delta.InstallShared(id, replace);
        NotePublicationLocked(id, create.CreateSequence, create.Bytes);
        objects[id] = [create];
        if (recipient is null || !recipient.Connection.CanReceiveArea) directRecipients.Remove(id);
        else directRecipients[id] = [recipient];
        ClearSnapshotsLocked(id);
    }

    void StoreLocked(Replay records, AreaDelta.Record record, bool fromAreaDelta, bool initial = false)
    {
        uint id = record.Entity;
        var kind = Kind(record);
        switch (kind.Message)
        {
            case InstanceProtocol.LifeUpdateId:
                if (record.Bytes.Length > 20)
                {
                    byte pool = record.Bytes[20];
                    if (!records.Accept(kind.Message, pool, initial)) return;
                    if (!lifeSnapshots.TryGetValue(id, out var pools)) lifeSnapshots[id] = pools = [];
                    pools[pool] = record;
                }
                return;
            case InstanceEntities.AddBuffId:
            case InstanceEntities.RemoveBuffId:
                if (record.Bytes.Length < 14) return;
                ushort instance = BinaryPrimitives.ReadUInt16BigEndian(record.Bytes.AsSpan(12));
                if (!records.Accept(InstanceEntities.AddBuffId, instance, initial)
                    || fromAreaDelta && area.Buffs.IsPublishing) return;
                if (kind.Message == InstanceEntities.AddBuffId)
                {
                    if (!directBuffs.TryGetValue(id, out var buffs)) directBuffs[id] = buffs = [];
                    buffs[instance] = record;
                }
                else if (directBuffs.TryGetValue(id, out var active) && active.Remove(instance) && active.Count == 0)
                    directBuffs.Remove(id);
                return;
            case InstanceEntities.StatsUpdateId:
                bool managed = fromAreaDelta && area.Stats.IsPublishing;
                if (managed && records.Initializer == 0) return;
                if (record.Bytes.Length <= 12 || !TryReadStatsUpdate(record.Bytes.AsSpan(12), out var pairs)) return;
                foreach (var (stat, value) in pairs)
                {
                    if (!records.Accept(kind.Message, stat, initial) || managed) continue;
                    if (!directStats.TryGetValue(id, out var stats)) directStats[id] = stats = [];
                    stats[stat] = value;
                }
                return;
        }

        if (!records.Accept(kind.Message, kind.Component, initial)) return;
        for (int i = 1; i < records.Count; i++)
            if (Kind(records[i]) == kind)
            {
                records[i] = record;
                return;
            }
        records.Add(record);
    }

    // Add and remove are opposite transitions of the same buff instance; one
    // direct-version namespace lets either supersede the other's queued join snapshot.
    const ushort BuffDirectKey = InstanceEntities.AddBuffId;

    static void BumpDirectKeys(Player recipient, uint entity, byte[] bytes)
    {
        if (bytes.Length < 14) return;
        ushort message = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        switch (message)
        {
            case InstanceProtocol.LifeUpdateId when bytes.Length > 20:
                recipient.Connection.NoteDirectKey(entity, message, bytes[20]);
                break;
            case InstanceEntities.ComponentUpdateId when bytes.Length > 14:
                recipient.Connection.NoteDirectKey(entity, message, bytes[14]);
                break;
            case InstanceEntities.AddBuffId:
            case InstanceEntities.RemoveBuffId:
                recipient.Connection.NoteDirectKey(entity, BuffDirectKey,
                    BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(12)));
                break;
            case InstanceEntities.StatsUpdateId when bytes.Length > 12
                && TryReadStatsUpdate(bytes.AsSpan(12), out var pairs):
                foreach (var (stat, _) in pairs) recipient.Connection.NoteDirectKey(entity, message, stat);
                break;
        }
    }

    internal static bool TryReadStatsUpdate(ReadOnlySpan<byte> payload, out List<(uint Stat, int Value)> pairs)
    {
        pairs = [];
        int pos = 0;
        if (!TryReadCompactUInt(payload, ref pos, out uint count) || count > 4096) return false;
        if (count == 0) return true;
        pairs.Capacity = (int)count;
        for (uint i = 0; i < count; i++)
        {
            if (!TryReadCompactUInt(payload, ref pos, out uint stat)
                || !TryReadCompactInt(payload, ref pos, out int value))
                return false;
            pairs.Add((stat, value));
        }
        return pos == payload.Length;
    }

    static bool TryReadCompactUInt(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        value = 0;
        if (pos >= data.Length) return false;
        byte b0 = data[pos];
        int len = b0 < 0x80 ? 1 : b0 < 0xc0 ? 2 : b0 < 0xe0 ? 3 : b0 < 0xf0 ? 4 : 5;
        if (pos + len > data.Length) return false;
        value = len switch
        {
            1 => b0,
            2 => ((uint)(b0 & 0x3f) << 8) | data[pos + 1],
            3 => ((uint)(b0 & 0x1f) << 16) | ((uint)data[pos + 1] << 8) | data[pos + 2],
            4 => ((uint)(b0 & 0x0f) << 24) | ((uint)data[pos + 1] << 16) | ((uint)data[pos + 2] << 8) | data[pos + 3],
            _ => BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 1, 4)),
        };
        pos += len;
        return true;
    }

    static bool TryReadCompactInt(ReadOnlySpan<byte> data, ref int pos, out int value)
    {
        value = 0;
        if (pos >= data.Length) return false;
        byte b0 = data[pos];
        int len = b0 < 0x80 ? 1 : b0 < 0xc0 ? 2 : b0 < 0xe0 ? 3 : b0 < 0xf0 ? 4 : 5;
        if (pos + len > data.Length) return false;
        uint u = len switch
        {
            1 => (b0 & 0x40) != 0 ? (uint)b0 | 0xffffff80u : b0,
            2 => (((uint)(b0 & 0x3f) << 8) | data[pos + 1]) | ((b0 & 0x20) != 0 ? 0xffffc000u : 0u),
            3 => (((uint)(b0 & 0x1f) << 16) | ((uint)data[pos + 1] << 8) | data[pos + 2]) | ((b0 & 0x10) != 0 ? 0xffe00000u : 0u),
            4 => (((uint)(b0 & 0x0f) << 24) | ((uint)data[pos + 1] << 16) | ((uint)data[pos + 2] << 8) | data[pos + 3]) | ((b0 & 0x08) != 0 ? 0xf0000000u : 0u),
            _ => BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 1, 4)),
        };
        value = (int)u;
        pos += len;
        return true;
    }

    internal void Written(AreaDelta.Record record)
    {
        if (record.Kind is AreaDelta.Kind.Message or AreaDelta.Kind.Remove || record.Bytes.Length < 12) return;
        bool scoped = record.Only is not null || record.Except is not null;
        if (scoped && record.Kind != AreaDelta.Kind.Create) return;
        uint id = record.Entity;
        if (IsPlayer(id) || IsSharedMonster(id)) return;
        lock (objects)
        {
            if (area.Monsters.ContainsKey(id) || area.DormantRoster.ContainsKey(id))
            {
                if (record.Kind == AreaDelta.Kind.Create) InstallRosterLocked(id, record.CreateSequence);
                return;
            }
            if (scoped) return;
            objects.TryGetValue(id, out var records);
            if (record.Kind == AreaDelta.Kind.Create)
            {
                if (records is null || records[0].CreateSequence < record.CreateSequence) InstallLocked(record);
                return;
            }
            if (records is null || record.CreateSequence != 0 && record.CreateSequence != records[0].CreateSequence) return;
            StoreLocked(records, record, fromAreaDelta: true);
        }
    }

    /// <summary>
    /// Records an entity message written directly to <paramref name="recipient"/> before their area frames started
    /// (for example during initial area generation), so later joiners receive it without duplicating it for
    /// <paramref name="recipient"/> when their frames join.
    /// </summary>
    public void RecordDirect(uint entity, byte[] bytes, AreaDelta.Kind kind, Player recipient, string? log = null) =>
        RecordDirect(entity, bytes, kind, recipient, log, kind == AreaDelta.Kind.Create
            ? recipient.ProjectileRegistrationFor(entity) : null);

    public void RecordDirect(uint entity, byte[] bytes, AreaDelta.Kind kind, Player recipient, string? log,
        Player.ProjectileRegistration? registration) =>
        RecordDirect(entity, bytes, kind, recipient, log, registration, null);

    internal void RecordDirect(uint entity, byte[] bytes, AreaDelta.Kind kind, Player recipient, string? log,
        Player.ProjectileRegistration? registration, WorldObject? target, long? started = null,
            byte[][]? birthRecords = null,
        bool initial = false)
    {
        if (kind == AreaDelta.Kind.Message || bytes.Length < 12) return;
        if (IsPlayer(entity) || IsSharedMonster(entity)) return;
        lock (objects)
        {
            if (kind != AreaDelta.Kind.Create && (target?.AreaSequence ?? recipient.Connection.AreaCreateOf(entity)) is { } seen
                && objects.TryGetValue(entity, out var current) && current[0].CreateSequence != seen) return;
            if (kind == AreaDelta.Kind.Remove)
            {
                // A replay purge can precede a framed destroy or run in its finally. Only the
                // connection writing that removal can forget what its viewer has seen.
                long? owned = objects.TryGetValue(entity, out var removed) ? removed[0].CreateSequence : null;
                if (objects.Remove(entity))
                {
                    if (owned is { } sequence) ReleaseOwnerLocked(entity, sequence);
                    area.Delta.RetireShared(entity, scheduleDeferred: true);
                }
                directRecipients.Remove(entity);
                ClearSnapshotsLocked(entity);
                return;
            }
            // A later publication may already have left replay. An older writer can join
            // its first overlapping publication only while that exact lifetime is live.
            var attempt = started.HasValue ? writing.GetValueOrDefault((recipient, entity)) : null;
            if (attempt is not null && (attempt.Registration.Retiring
                || attempt.Successor is { } successor && CreationOf(entity) != successor))
            {
                RetireLate(attempt);
                return;
            }
            if (area.Monsters.ContainsKey(entity) || area.DormantRoster.ContainsKey(entity))
            {
                if (kind == AreaDelta.Kind.Create)
                {
                    long sequence = rosterCreates.TryGetValue(entity, out long shared) ? shared : started ?? WorldObject.NextSequence();
                    InstallRosterLocked(entity, sequence);
                    Published(sequence);
                }
                return;
            }
            var copy = bytes.ToArray();
            if (kind == AreaDelta.Kind.Create && copy.Length >= 12)
            {
                BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(6), uint.MaxValue);
                BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(10), 0);
            }
            var order = kind == AreaDelta.Kind.Create ? WorldOrder.Last
                : new WorldOrder(BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(6)), BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(10)));
            var record = new AreaDelta.Record(entity, copy, log, order, kind);
            if (kind == AreaDelta.Kind.Create)
            {
                objects.TryGetValue(entity, out var existing);
                // A duplicate already in progress when its original retires belongs to
                // that old lifetime, even if the ID has since been reused with the same bytes.
                long? matching = attempt?.MatchingPublication(copy);
                if (attempt is not null && matching.HasValue && matching != existing?[0].CreateSequence)
                {
                    RetireLate(attempt);
                    return;
                }
                // Initial area setup can send the same create directly to several peers. Each already
                // has it, and a repeated send must not erase the component updates for future joiners.
                // ReplaceCreate may already have folded newer state into the same lifetime.
                if (existing is not null && (matching.HasValue || existing[0].Bytes.AsSpan().SequenceEqual(copy)))
                {
                    AddRecipientLocked(entity, recipient);
                    Published(existing[0].CreateSequence);
                    if (birthRecords is not null)
                    {
                        for (int i = 1; i < birthRecords.Length; i++)
                        {
                            RememberLocked(recipient, existing[0].CreateSequence, birthRecords[i]);
                            BumpDirectKeys(recipient, entity, birthRecords[i]);
                        }
                        if (birthRecords.Length > 1)
                            recipient.Connection.NoteInitialPresented(entity, existing[0].CreateSequence);
                    }
                    return;
                }
                if (attempt?.Successor is not null)
                {
                    RetireLate(attempt);
                    return;
                }
                long sequence = started ?? WorldObject.NextSequence();
                InstallLocked(record with { CreateSequence = sequence }, recipient);
                objects[entity].Initializer = target?.Sequence ?? 0;
                Published(sequence);
                // Only the first publication initializes replay. Keep the predictive
                // packet together so a later update cannot slip between its records.
                if (birthRecords is not null)
                {
                    for (int i = 1; i < birthRecords.Length; i++)
                        RecordDirect(entity, birthRecords[i], AreaDelta.Kind.World, recipient);
                    if (birthRecords.Length > 1)
                        recipient.Connection.NoteInitialPresented(entity, sequence);
                }
                return;
            }
            if (!objects.TryGetValue(entity, out var records)) return;
            // An update reaching a client that has not had this lifetime's create (one written to a player who entered
            // before the area's replay brought them the object) still goes into the replay, but does not count that
            // player as having the object: Join would then leave its create out. A framed create counts through its
            // WorldObject before the frame publishes it, as in the check above.
            if ((target?.AreaSequence ?? recipient.Connection.AreaCreateOf(entity)) != records[0].CreateSequence
                && directRecipients.GetValueOrDefault(entity)?.Contains(recipient) != true)
            {
                if (!initial || records.Initializer == target?.Sequence)
                    StoreLocked(records, record, fromAreaDelta: false, initial);
                return;
            }
            RememberLocked(recipient, records[0].CreateSequence, copy);
            BumpDirectKeys(recipient, entity, copy);
            if (initial) recipient.Connection.NoteInitialPresented(entity, records[0].CreateSequence);
            if (initial && records.Initializer != target?.Sequence) return;
            StoreLocked(records, record, fromAreaDelta: false, initial);
            AddRecipientLocked(entity, recipient);
        }

        void RetireLate(DirectCreate late)
        {
            late.Registration.TryRetire(area, area.DriverGeneration, log);
            Published(late.Started, obsolete: true);
        }

        void Published(long sequence, bool obsolete = false)
        {
            bool receive = recipient.Connection.CanReceiveArea;
            if (receive && Volatile.Read(ref recipient.Connection.ServerFrame) == 0)
            {
                entering.Add(recipient);
                entrySnapshots.GetValueOrDefault(recipient)?.Remove(sequence);
            }
            if (target is not null) target.AreaSequence = sequence;
            if (!obsolete && receive)
            {
                recipient.Connection.OwnAreaCreate(entity, sequence);
                AddOwnerLocked(entity, recipient);
            }
            if (target?.CreationFrame is null)
                recipient.Connection.NoteDirectCreate(entity, sequence, started ?? target?.Sequence ?? sequence);
            (target?.Registration ?? registration)?.Published(sequence, obsolete ? recipient : null);
        }
    }

    internal void RecordOwner(uint id, Player owner, long sequence)
    {
        lock (objects)
        {
            if (!owner.Connection.CanReceiveArea) return;
            owner.Connection.OwnAreaCreate(id, sequence);
            AddOwnerLocked(id, owner);
        }
    }

    void AddOwnerLocked(uint id, Player owner)
    {
        if (!owner.Connection.CanReceiveArea) return;
        if (!ownedBy.TryGetValue(id, out var primary))
        {
            ownedBy[id] = owner;
            return;
        }
        if (ReferenceEquals(primary, owner)) return;
        if (coOwners is null) coOwners = [];
        if (!coOwners.TryGetValue(id, out var others)) coOwners[id] = others = [];
        if (!others.Contains(owner)) others.Add(owner);
    }

    void ReleaseOwnerLocked(uint id, long sequence)
    {
        if (ownedBy.TryGetValue(id, out var primary) && ReleaseIfOwnedLocked(id, primary, sequence))
            ownedBy.Remove(id);
        if (coOwners is null || !coOwners.TryGetValue(id, out var others)) return;
        for (int i = others.Count - 1; i >= 0; i--)
            if (ReleaseIfOwnedLocked(id, others[i], sequence)) others.RemoveAt(i);
        if (others.Count == 0)
        {
            coOwners.Remove(id);
            return;
        }
        // A released primary leaves its successor's owner reachable for its own retirement.
        if (!ownedBy.ContainsKey(id))
        {
            ownedBy[id] = others[0];
            others.RemoveAt(0);
            if (others.Count == 0) coOwners.Remove(id);
        }
    }

    static bool ReleaseIfOwnedLocked(uint id, Player owner, long sequence)
    {
        if (owner.Connection.OwnedAreaCreate(id) is not { } owned) return true;
        if (owned > sequence) return false;
        owner.Connection.ReleaseOwnedAreaCreate(id, owned);
        return true;
    }

    /// <summary>Records a shared create for later joiners without sending it to anyone now. Used for props created
    /// while no viewer is in the area (for example a part break dispatched after the last viewer left); a client that
    /// joins later receives the create from <see cref="Join"/>. Returns false when the id is reserved or invalid.</summary>
    public bool RecordSharedCreate(uint entity, byte[] bytes, string? log = null)
    {
        if (bytes.Length < 18 || BinaryPrimitives.ReadUInt16BigEndian(bytes) != InstanceEntities.CreateObjectId
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != entity) return false;
        var copy = bytes.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(6), uint.MaxValue);
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(10), 0);
        var record = new AreaDelta.Record(entity, copy, log, WorldOrder.Last, AreaDelta.Kind.Create);
        lock (objects)
        {
            if (IsPlayer(entity) || IsSharedMonster(entity) || area.Monsters.ContainsKey(entity) || area.DormantRoster.ContainsKey(entity))
                return false;
            InstallLocked(record with { CreateSequence = WorldObject.NextSequence() });
            return true;
        }
    }

    // EnterWakeZone (0x01a9) and LeaveWakeZone (0x01aa) are opposite transitions of the same wake state;
    // keep one replay slot so they mutually replace each other.
    static (ushort Message, byte Component) Kind(AreaDelta.Record record)
    {
        ushort message = BinaryPrimitives.ReadUInt16BigEndian(record.Bytes);
        if (message == InstanceProtocol.LeaveWakeZoneId)
            return (InstanceProtocol.EnterWakeZoneId, 0);
        return (message, message == InstanceEntities.ComponentUpdateId && record.Bytes.Length > 14
            ? record.Bytes[14] : (byte)0);
    }

    // Static scenery with Positioned first and no Sector prefix. Read the retained create only for
    // these known layouts, and only when no per-object script variables precede the components.
    public (int X, int Y)? StaticPosition(uint id, IReadOnlySet<uint> positionedTypes)
    {
        lock (objects)
        {
            if (!objects.TryGetValue(id, out var records)) return null;
            var bytes = records[0].Bytes.AsSpan();
            if (bytes.Length < 28 || BinaryPrimitives.ReadUInt16BigEndian(bytes) != InstanceEntities.CreateObjectId
                || !positionedTypes.Contains(BinaryPrimitives.ReadUInt32BigEndian(bytes[12..]))
                || BinaryPrimitives.ReadUInt16BigEndian(bytes[16..]) < 10 || bytes[19] != 0) return null;
            return (BinaryPrimitives.ReadInt32LittleEndian(bytes[20..]), BinaryPrimitives.ReadInt32LittleEndian(bytes[24..]));
        }
    }

    internal byte[]? EffectCreate(uint id)
    {
        lock (objects)
        {
            if (!objects.TryGetValue(id, out var records)) return null;
            var bytes = records[0].Bytes;
            return bytes.Length >= 16 && BinaryPrimitives.ReadUInt16BigEndian(bytes) == InstanceEntities.CreateObjectId
                && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)) == InstanceEntities.ObjectTypeHash(EffectObject.TypePath)
                ? bytes : null;
        }
    }

    void InstallRosterLocked(uint id, long sequence)
    {
        if (CreationOf(id) is { } prior)
        {
            if (prior >= sequence) return;
            objects.Remove(id);
            ReleaseOwnerLocked(id, prior);
            area.Delta.RetireShared(id, scheduleDeferred: true);
            directRecipients.Remove(id);
            ClearSnapshotsLocked(id);
        }
        NotePublicationLocked(id, sequence);
        rosterCreates[id] = sequence;
    }

    internal long? CreationOf(uint entity)
    {
        lock (objects) return rosterCreates.TryGetValue(entity, out var roster)
            ? roster : objects.GetValueOrDefault(entity)?[0].CreateSequence;
    }

    // A writer can still be projecting its bytes when another viewer finishes.
    // Retain overlapping bodies only for this write, up to the first successor.
    // The common case of one matching publication needs no separate collection.
    sealed class DirectCreate(long started, Player.ProjectileRegistration registration, AreaDelta.Record? previous)
    {
        internal readonly long Started = started;
        internal readonly Player.ProjectileRegistration Registration = registration;
        (long Sequence, byte[] Bytes)? first = previous is { } create ? (create.CreateSequence, create.Bytes) : null;
        List<(long Sequence, byte[] Bytes)>? others;
        internal long? Successor;

        internal void Observe(long sequence, byte[]? bytes)
        {
            if (sequence == Started || Successor.HasValue && sequence != Successor) return;
            if (sequence > Started) Successor = sequence;
            if (bytes is null) return;
            if (first is null) first = (sequence, bytes);
            else (others ??= []).Add((sequence, bytes));
        }

        internal long? MatchingPublication(byte[] bytes)
        {
            if (first is { } original && original.Bytes.AsSpan().SequenceEqual(bytes)) return original.Sequence;
            if (others is not null)
                foreach (var prior in others)
                    if (prior.Bytes.AsSpan().SequenceEqual(bytes)) return prior.Sequence;
            return null;
        }
    }

    readonly Dictionary<(Player Owner, uint Id), DirectCreate> writing = [];

    void NotePublicationLocked(uint id, long sequence, byte[]? bytes = null)
    {
        foreach (var attempt in writing.Values)
            if (attempt.Registration.Id == id) attempt.Observe(sequence, bytes);
    }

    internal long BeginCreate(Player owner, Player.ProjectileRegistration registration)
    {
        lock (objects)
        {
            long started = WorldObject.NextSequence();
            writing[(owner, registration.Id)] = new(started, registration, objects.GetValueOrDefault(registration.Id)?[0]);
            return started;
        }
    }

    internal void EndCreate(Player owner, uint id, long started)
    {
        lock (objects)
            if (writing.GetValueOrDefault((owner, id))?.Started == started) writing.Remove((owner, id));
    }

    internal void ReleasePlayer(Player owner)
    {
        lock (objects)
        {
            if (writing.Count != 0)
            {
                List<(Player Owner, uint Id)>? stale = null;
                foreach (var key in writing.Keys)
                    if (ReferenceEquals(key.Owner, owner)) (stale ??= []).Add(key);
                if (stale is not null)
                    for (int i = 0; i < stale.Count; i++) writing.Remove(stale[i]);
            }
            entering.Remove(owner);
            entrySnapshots.Remove(owner);
            if (ownedBy.Count != 0)
            {
                List<uint>? ownedIds = null;
                foreach (var (id, primary) in ownedBy)
                    if (ReferenceEquals(primary, owner)) (ownedIds ??= []).Add(id);
                if (ownedIds is not null)
                {
                    for (int i = 0; i < ownedIds.Count; i++)
                    {
                        uint id = ownedIds[i];
                        if (coOwners is not null && coOwners.TryGetValue(id, out var others))
                        {
                            for (int j = others.Count - 1; j >= 0; j--)
                                if (ReferenceEquals(others[j], owner)) others.RemoveAt(j);
                            if (others.Count > 0)
                            {
                                int last = others.Count - 1;
                                ownedBy[id] = others[last];
                                others.RemoveAt(last);
                                if (others.Count == 0) coOwners.Remove(id);
                                continue;
                            }
                            coOwners.Remove(id);
                        }
                        ownedBy.Remove(id);
                    }
                }
            }
            if (coOwners is not null)
            {
                List<uint>? emptyCo = null;
                foreach (var (id, others) in coOwners)
                {
                    for (int i = others.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(others[i], owner)) others.RemoveAt(i);
                    if (others.Count == 0) (emptyCo ??= []).Add(id);
                }
                if (emptyCo is not null)
                    for (int i = 0; i < emptyCo.Count; i++) coOwners.Remove(emptyCo[i]);
                if (coOwners.Count == 0) coOwners = null;
            }
            if (directRecipients.Count != 0)
            {
                List<uint>? emptyDirect = null;
                foreach (var (id, set) in directRecipients)
                    if (set.Remove(owner) && set.Count == 0) (emptyDirect ??= []).Add(id);
                if (emptyDirect is not null)
                    for (int i = 0; i < emptyDirect.Count; i++) directRecipients.Remove(emptyDirect[i]);
            }
        }
    }

    internal void TrimIdle()
    {
        lock (objects)
        {
            if (writing.Count != 0) writing.Clear();
            if (entering.Count != 0) entering.Clear();
            if (entrySnapshots.Count != 0) entrySnapshots.Clear();
            if (ownedBy.Count != 0) { ownedBy.Clear(); ownedBy.TrimExcess(); }
            if (coOwners is not null) { coOwners.Clear(); coOwners = null; }
            if (directRecipients.Count != 0) { directRecipients.Clear(); directRecipients.TrimExcess(); }
        }
    }

    // Instance monsters are reconstructed from the roster, outside object replay.
    // Only the producer that evicted the body may request this removal. Keep the
    // original cutoff even if another create reaches a viewer before the frame.
    void RetireEvictedMonster(uint id, string? log)
    {
        long generation = area.DriverGeneration;
        long through = WorldObject.LatestSequence;
        void Remove(GameArea current)
        {
            if (current.Monsters.ContainsKey(id) || current.DormantRoster.ContainsKey(id)) return;
            var bytes = InstanceProtocol.RemoveObject(id, uint.MaxValue, 0);
            current.Delta.Add(new(id, bytes, log, WorldOrder.Last, AreaDelta.Kind.Remove) { RemovalThrough = through });
        }
        if (area.Owned) Remove(area);
        else area.TryDeferIfDriven(Remove, generation);
    }

    /// <summary>Retire the departing owner's copy, including a shared create still waiting for its first frame.</summary>
    public void RetireOwned(uint entity, Player owner, string? log = null)
    {
        if (IsSharedMonster(entity))
        {
            RetireEvictedMonster(entity, log);
            return;
        }
        long? original;
        Player.ProjectileRegistration? pending;
        lock (objects)
        {
            original = owner.Connection.OwnedAreaCreate(entity);
            pending = writing.GetValueOrDefault((owner, entity))?.Registration ?? owner.Connection.WorldOutput.PendingRegistration(entity);
        }
        // An older removal can still be waiting for its frame while this owner
        // writes a replacement. Both lifetimes must finish their own retirement.
        if (original.HasValue) RetireShared(entity, null, area.DriverGeneration, log, original);
        if (ReferenceEquals(owner.Area, area) && (original is null || pending?.PublishedThrough != original))
            pending?.Retire(area, area.DriverGeneration, log);
    }

    /// <summary>Retire replay immediately, then notify viewers of that exact create.</summary>
    public bool RetireShared(uint entity, Player? except, long generation, string? log = null, long? through = null) =>
        RetireShared(entity, except, generation, log, through, null);

    /// <summary>A final order-zero presentation travels with the removal through each viewer's birth fence.</summary>
    public bool RetireShared(uint entity, Player? except, long generation, string? log, long? through, byte[]? finalUpdate)
        => RetireWithUpdates(entity, except, generation, log, through,
            finalUpdate is null ? null : [new(finalUpdate, null, WorldOrder.First, SharedView: true)]);

    internal bool RetireWithUpdates(uint entity, Player? except, long generation, string? log, long? through,
        WorldOutput.Packet[]? updates)
    {
        long limit = through ?? WorldObject.LatestSequence;
        var bytes = InstanceProtocol.RemoveObject(entity, uint.MaxValue, 0);
        var record = new AreaDelta.Record(entity, bytes, log, WorldOrder.Last, AreaDelta.Kind.Remove, Except: except)
            { DirectRemoval = through, RemovalThrough = limit, FinalUpdates = updates };
        Retire(record, through.HasValue ? null : generation, out bool retired);
        return retired;
    }

    // This body reached just one viewer. The actual shared lifetime may have
    // been replaced or retired before the connection finished its write.
    internal void RemoveCopy(uint id, Player viewer, long sequence, string? log, byte[]? finalUpdate = null)
    {
        var record = new AreaDelta.Record(id, InstanceProtocol.RemoveObject(id, uint.MaxValue, 0), log,
            WorldOrder.Last, AreaDelta.Kind.Remove, Only: viewer)
        {
            DirectRemoval = sequence, RemovalThrough = sequence,
            ViewerSequence = viewer.Connection.AreaCopyOf(id)?.Viewer ?? 0,
            FinalUpdates = finalUpdate is null ? null : [new(finalUpdate, null, WorldOrder.First, SharedView: true)],
        };
        viewer.Connection.RetainEntryRemoval(record);
        area.RouteRemoval(record, null);
    }

    // The result tells the frame whether this removal was routed, even if a different
    // lifetime now owns replay. Untracked objects keep the ordinary delta path.
    internal bool RetireForFrame(AreaDelta.Record record) => Retire(record, null, out _);

    bool Retire(AreaDelta.Record record, long? generation, out bool retired)
    {
        uint entity = record.Entity;
        retired = false;
        lock (objects)
        {
            var current = CreationOf(entity);
            // The owner retains its own handle while leaving. If the move fails,
            // its broadcast restores that sequence without retaining departed bodies.
            if (record.Except is not null && record.DirectRemoval is null && rosterCreates.Remove(entity))
                return false;
            bool pending = false;
            if (record.DirectRemoval is null)
            {
                // An unstamped shared removal covers creates already projecting at
                // admission. A stamped removal belongs only to its original lifetime.
                foreach (var attempt in writing.Values)
                    if (attempt.Registration is { PublishedThrough: null } registration
                        && registration.Id == entity && attempt.Started <= record.RemovalThrough)
                    {
                        registration.TryRetire(area, area.DriverGeneration, record.Log, except: record.Except);
                        pending = true;
                    }
            }
            if ((record.DirectRemoval ?? current) is not { } original) return pending;
            if (original > record.RemovalThrough) return true;
            record = record with { RemovalThrough = original, DirectRemoval = original };
            foreach (var viewer in entering) viewer.Connection.RetainEntryRemoval(record);
            retired = current == original;
            if (retired)
            {
                rosterCreates.Remove(entity);
                objects.Remove(entity);
                directRecipients.Remove(entity);
                ClearSnapshotsLocked(entity);
                ReleaseOwnerLocked(entity, original);
                // Mark the old input before another writer can observe the vacant ID.
                area.Delta.RetireShared(entity, scheduleDeferred: !area.Owned);
            }
            // A retained create can be replayed by a later driver. Only an explicit lifetime
            // can follow it there, including when a newer object already left replay too.
            area.RouteRemoval(record, generation);
        }
        if (retired && area.Owned) area.Delta.DrainRetiredComponents();
        return true;
    }

    internal void RecordUpdate(uint entity, long sequence, byte[] bytes, Player recipient, string? log)
    {
        lock (objects)
            if (objects.TryGetValue(entity, out var records) && records[0].CreateSequence == sequence)
                RecordDirect(entity, bytes, AreaDelta.Kind.World, recipient, log);
    }

    public bool Has(uint id) { lock (objects) return objects.ContainsKey(id); }

    /// <summary>Whether <paramref name="id"/> currently has a live shared or roster-backed create sequence.</summary>
    public bool IsTracked(uint id) => CreationOf(id).HasValue;

    // A scoped reconstruction can have viewer-specific bytes. It does not
    // replace replay or acquire ownership of the body it reconstructs.
    internal void RecordReconstruction(uint id, Player viewer, long sequence)
    {
        lock (objects)
        {
            if (!viewer.Connection.CanReceiveArea) return;
            if (Volatile.Read(ref viewer.Connection.ServerFrame) == 0) entering.Add(viewer);
            if (objects.TryGetValue(id, out var records) && records[0].CreateSequence == sequence)
                AddRecipientLocked(id, viewer);
            else if (rosterCreates.GetValueOrDefault(id) != sequence)
                RemoveCopy(id, viewer, sequence, null);
        }
    }

    void AddRecipientLocked(uint id, Player viewer)
    {
        if (!viewer.Connection.CanReceiveArea) return;
        if (!directRecipients.TryGetValue(id, out var sent)) directRecipients[id] = sent = [];
        sent.Add(viewer);
    }

    /// <summary>Whether <paramref name="player"/> has already been sent <paramref name="id"/> via <see cref="RecordDirect"/>.</summary>
    public bool HasDirectRecipient(uint id, Player player)
    {
        lock (objects) return directRecipients.TryGetValue(id, out var sent) && sent.Contains(player);
    }

    /// <summary>Replaces the retained create packet for <paramref name="entity"/> and strips component updates now folded
    /// into that create (keeping non-component records such as <c>EnterWakeZone</c>), so later joiners and returning
    /// players instantiate the entity directly in its current state without replaying one-shot transitions.</summary>
    public void ReplaceCreate(uint entity, byte[] createBytes, string? log = null)
    {
        if (createBytes.Length < 18
            || BinaryPrimitives.ReadUInt16BigEndian(createBytes) != InstanceEntities.CreateObjectId
            || BinaryPrimitives.ReadUInt32BigEndian(createBytes.AsSpan(2)) != entity) return;
        lock (objects)
        {
            if (!objects.TryGetValue(entity, out var records) || records.Count == 0) return;
            var prev = records[0].Bytes;
            var copy = createBytes.ToArray();
            if (prev.Length >= 19 && copy.Length >= 19
                && BinaryPrimitives.ReadUInt16BigEndian(prev) == InstanceEntities.CreateObjectId
                && BinaryPrimitives.ReadUInt16BigEndian(prev.AsSpan(16)) > 0
                && BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(16)) > 0)
                copy[18] |= (byte)(prev[18] & 0x02);
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(6), uint.MaxValue);
            BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(10), 0);
            records[0] = records[0] with { Bytes = copy, Log = log ?? records[0].Log };
            records.Refreshed = true;
            NotePublicationLocked(entity, records[0].CreateSequence, copy);
            for (int i = records.Count - 1; i >= 1; i--)
                if (BinaryPrimitives.ReadUInt16BigEndian(records[i].Bytes) == InstanceEntities.ComponentUpdateId)
                    records.RemoveAt(i);
        }
    }

    internal static AreaDelta.CatchupRecord? CatchupFor(Player player, uint entity, byte[] bytes)
    {
        if (bytes.Length < 14) return null;
        ushort message = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        switch (message)
        {
            case InstanceProtocol.LifeUpdateId when bytes.Length > 20:
                return OneCatchup(player, entity, message, bytes[20]);
            case InstanceEntities.ComponentUpdateId when bytes.Length > 14:
                return OneCatchup(player, entity, message, bytes[14]);
            case InstanceEntities.AddBuffId:
            case InstanceEntities.RemoveBuffId:
                return OneCatchup(player, entity, BuffDirectKey,
                    BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(12)));
            case InstanceEntities.StatsUpdateId when bytes.Length > 12
                && TryReadStatsUpdate(bytes.AsSpan(12), out var pairs):
                if (pairs.Count == 0) return null;
                var keys = new (uint Key, long Version)[pairs.Count];
                for (int i = 0; i < pairs.Count; i++)
                    keys[i] = (pairs[i].Stat, player.Connection.DirectKeyVersion(entity, message, pairs[i].Stat));
                return new(message, keys);
            default:
                return null;
        }
    }

    static AreaDelta.CatchupRecord OneCatchup(Player player, uint entity, ushort message, uint key) =>
        new(message, [(key, player.Connection.DirectKeyVersion(entity, message, key))]);

    static AreaDelta.CatchupRecord StatsCatchup(Player player, uint entity, List<(uint Stat, int Value)> changes)
    {
        var keys = new (uint Key, long Version)[changes.Count];
        for (int i = 0; i < changes.Count; i++)
            keys[i] = (changes[i].Stat,
                player.Connection.DirectKeyVersion(entity, InstanceEntities.StatsUpdateId, changes[i].Stat));
        return new(InstanceEntities.StatsUpdateId, keys);
    }

    internal void FinishEntry(Player player)
    {
        lock (objects)
        {
            entering.Remove(player);
            entrySnapshots.Remove(player);
        }
        player.Connection.ClearEntryRemovals();
    }

    /// <summary>Forgets a departing player so long-lived areas (towns, hideouts) do not retain closed sessions.</summary>
    public void RemoveRecipient(Player player)
    {
        lock (objects)
        {
            player.Connection.AreaDetached = true;
            FinishEntry(player);
            List<uint>? empty = null;
            foreach (var (id, set) in directRecipients)
            {
                if (set.Remove(player) && set.Count == 0)
                    (empty ??= []).Add(id);
            }
            if (empty is not null)
                foreach (uint id in empty) directRecipients.Remove(id);
            List<uint>? owned = null;
            foreach (var (id, owner) in ownedBy)
                if (ReferenceEquals(owner, player)
                    || coOwners is not null && coOwners.TryGetValue(id, out var others) && others.Contains(player))
                    (owned ??= []).Add(id);
            if (owned is not null)
                foreach (uint id in owned)
                {
                    if (ownedBy.TryGetValue(id, out var primary) && ReferenceEquals(primary, player))
                        ownedBy.Remove(id);
                    if (coOwners is null || !coOwners.TryGetValue(id, out var others)) continue;
                    others.Remove(player);
                    if (others.Count == 0)
                    {
                        coOwners.Remove(id);
                        continue;
                    }
                    // A departing primary leaves its successor's owner reachable for its own retirement.
                    if (!ownedBy.ContainsKey(id))
                    {
                        ownedBy[id] = others[0];
                        others.RemoveAt(0);
                        if (others.Count == 0) coOwners.Remove(id);
                    }
                }
        }
    }

    /// <summary>Snapshots all retained 0x02bb creates (<c>id</c>, <c>typeHash</c>, raw create blob) so modules can rebuild
    /// area-bound state after a hot-reload without duplicating entities.</summary>
    public List<(uint Id, uint TypeHash, byte[] Blob)> SnapshotCreates()
    {
        var result = new List<(uint, uint, byte[])>();
        lock (objects)
        {
            foreach (var (id, records) in objects)
            {
                if (records.Count == 0) continue;
                var bytes = records[0].Bytes.AsSpan();
                if (bytes.Length < 18 || BinaryPrimitives.ReadUInt16BigEndian(bytes) != InstanceEntities.CreateObjectId)
                    continue;
                uint typeHash = BinaryPrimitives.ReadUInt32BigEndian(bytes[12..]);
                int blobLen = BinaryPrimitives.ReadUInt16BigEndian(bytes[16..]);
                if (bytes.Length < 18 + blobLen) continue;
                result.Add((id, typeHash, bytes.Slice(18, blobLen).ToArray()));
            }
        }
        return result;
    }

    /// <summary>A joining client is written the area's objects as the others have them.</summary>
    public void Join(Player player)
    {
        area.AssertOwner();
        area.Delta.DrainRetiredComponents();
        List<(uint Id, long Sequence, List<(uint Stat, int Value)> Stats,
            AreaDelta.CatchupRecord? Catchup)>? replayStats = null;
        List<(uint Id, ushort Instance, AreaDelta.Record Record)>? replayBuffs = null;
        List<AreaDelta.Record>? replayLife = null;
        lock (objects)
        {
            // The first due delta may already carry the latest state. Account for that delivery once.
            bool entrant = entering.Contains(player);
            var output = player.Connection.WorldOutput;
            if (entrant)
                foreach (var pending in area.Delta.PendingSharedWorld(player))
                    if (output.HasEntryCopy(pending.Entity, pending.CreateSequence))
                        RememberLocked(player, pending.CreateSequence, pending.Bytes);
            foreach (var (id, records) in objects)
            {
                if (IsPlayer(id) || IsSharedMonster(id) || area.Monsters.ContainsKey(id) || area.DormantRoster.ContainsKey(id)) continue;
                bool direct = directRecipients.TryGetValue(id, out var sent) && sent.Contains(player);
                if (direct && (!entrant || !output.HasEntryCopy(id, records[0].CreateSequence))) continue;
                if (area.Delta.HasCreateFor(id, player)) continue;
                // An allocated ground item: its recorded create has the allocation time as it was at the drop, so it is rebuilt.
                bool held = id >= InstanceGround.FirstItemId && player.Instance?.Ground.AllocationOf(id) is not null;
                // Filtering against the component stores happens outside this lock.
                // Keep every snapshot on this create even if its ID is reused meanwhile.
                long sequence = records[0].CreateSequence;
                var seen = direct ? entrySnapshots.GetValueOrDefault(player)?.GetValueOrDefault(sequence) : null;
                foreach (var record in records)
                {
                    if (direct)
                    {
                        var kind = Kind(record);
                        if (kind.Message != InstanceEntities.ComponentUpdateId
                            || record.Bytes.AsSpan().SequenceEqual(seen?.Components?.GetValueOrDefault(kind.Component)))
                            continue;
                    }
                    var replay = record with { CreateSequence = sequence };
                    if (held && record.Kind == AreaDelta.Kind.Create) replay = replay with { Bytes = GameEvents.ReplayAllocatedGroundItem(player, id, record.Bytes) };
                    var catchup = CatchupFor(player, id, replay.Bytes);
                    area.Delta.Add(replay with { Only = player, Except = null, Extra = catchup });
                }
                if (directStats.TryGetValue(id, out var stats) && stats.Count > 0)
                {
                    List<(uint, int)>? changes = null;
                    foreach (var (key, value) in stats)
                        if (seen?.Stats?.TryGetValue(key, out int prior) != true || prior != value)
                            (changes ??= []).Add((key, value));
                    if (changes is not null)
                        (replayStats ??= []).Add((id, sequence, changes, StatsCatchup(player, id, changes)));
                }
                if (directBuffs.TryGetValue(id, out var buffs) && buffs.Count > 0)
                    foreach (var (instance, buffRecord) in buffs)
                        if (!buffRecord.Bytes.AsSpan().SequenceEqual(seen?.Buffs?.GetValueOrDefault(instance)))
                        {
                            var replayBuff = buffRecord with { CreateSequence = sequence };
                            (replayBuffs ??= []).Add((id, instance,
                                replayBuff with { Extra = CatchupFor(player, id, replayBuff.Bytes) }));
                        }
                if (seen?.Buffs is { } previous)
                    foreach (ushort instance in previous.Keys)
                        if (buffs?.ContainsKey(instance) != true)
                        {
                            var removeBuff = new AreaDelta.Record(id,
                                InstanceEntities.RemoveBuff(id, instance), null, WorldOrder.First, AreaDelta.Kind.World)
                                { CreateSequence = sequence };
                            (replayBuffs ??= []).Add((id, instance,
                                removeBuff with { Extra = CatchupFor(player, id, removeBuff.Bytes) }));
                        }
                if (lifeSnapshots.TryGetValue(id, out var pools) && pools.Count > 0)
                    foreach (var (pool, lifeRecord) in pools)
                        if (!lifeRecord.Bytes.AsSpan().SequenceEqual(seen?.Life?.GetValueOrDefault(pool)))
                        {
                            var replayLifeRecord = lifeRecord with { CreateSequence = sequence };
                            (replayLife ??= []).Add(replayLifeRecord with
                            {
                                Extra = CatchupFor(player, id, replayLifeRecord.Bytes)
                            });
                        }
            }
        }
        if (replayStats is not null)
        {
            foreach (var (id, sequence, stats, catchup) in replayStats)
            {
                List<(uint Stat, int Value)>? filtered = null;
                foreach (var pair in stats)
                    if (!area.Stats.HasWrittenKey(id, pair.Stat))
                        (filtered ??= []).Add(pair);
                if (filtered is not null)
                    area.Delta.Add(new(id, InstanceEntities.StatsUpdate(id, filtered), null, WorldOrder.First,
                        AreaDelta.Kind.World, Only: player) { CreateSequence = sequence, Extra = catchup });
            }
        }
        if (replayBuffs is not null)
        {
            foreach (var (id, instance, buffRecord) in replayBuffs)
                if (area.Buffs.Find(id, instance) is null)
                    area.Delta.Add(buffRecord with { Only = player, Except = null });
        }
        if (replayLife is not null)
        {
            foreach (var lifeRecord in replayLife)
                area.Delta.Add(lifeRecord with { Only = player, Except = null });
        }
    }
}
