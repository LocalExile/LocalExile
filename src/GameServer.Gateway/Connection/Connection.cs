using GameServer.Core.Protocol.Instance;
using System.Diagnostics;
using System.Net.Sockets;

/// <summary>
/// A client's connection: the socket session (stream, ciphers, keys), the client's mode and frames, what the server
/// writes to it, and what that client has (the objects it has created or awake, the players it sees): the replication
/// state. It controls one player (Player).
/// </summary>
public sealed partial class Connection(Player player)
{
    /// <summary>The player this connection controls.</summary>
    public Player Player => player;
    /// <summary>The client's connection; the framework's alone (the rules send with Program.Send).</summary>
    internal Session Session
    {
        get => session;
        set { session = value; if (value.Ciphers is { } ciphers) Program.PlayersByCiphers.AddOrUpdate(ciphers, player); }
    }
    Session session = Session.None;
    /// <summary>The client's address, for logs.</summary>
    public string Remote => Session.Remote;
    /// <summary>Whether the rules run for it: a client is connected, or the server drives it (a test's or a tool's player has
    /// neither).</summary>
    public bool Connected => Session.Connected;
    /// <summary>Set for a player the server drives, which has no client (Program.DriveByServer): what it takes part in.</summary>
    public ServerDriven? Driven { get; internal set; }
    /// <summary>Drops the client's connection; its reading ends and the connection closes.</summary>
    public void Disconnect()
    {
        try { Session.Stream?.Close(); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
    }
    /// <summary>The key a ticket of this connection's keyring gives (the next instance's connect, S→C 0x14).</summary>
    public byte[] TicketKey(uint ticket) => Session.Keyring.Key(ticket);
    /// <summary>The ticket-bound 8-byte Data8 nonce for S→C 0x27, verified against C→S 0x0E SipHash-2-4.</summary>
    public byte[] TicketData8(uint ticket) => Session.Keyring.Data8(ticket);
    public readonly ConnectionPerformance Performance = new();
    // Why the server closed the connection (the DISCONNECT line).
    public volatile string? CloseReason;
    /// <summary>Records <paramref name="reason"/> as <see cref="CloseReason"/> only when unset (first-writer-wins).</summary>
    public void SetCloseReasonIfUnset(string reason)
    {
#pragma warning disable CS0420 // Interlocked.CompareExchange provides full memory-fence semantics.
        Interlocked.CompareExchange(ref CloseReason, reason, null);
#pragma warning restore CS0420
    }
    /// <summary>Completes once the connection has ended and everything it saves is written (Program.EndAsync waits for it,
    /// so a connection that takes over the character loads what this one saved, never an older copy).</summary>
    public readonly TaskCompletionSource Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _endingNotified;
    int _characterSelectExitStarted;
    internal bool TryBeginEndingNotification() => Interlocked.Exchange(ref _endingNotified, 1) == 0;
    /// <summary>Claims the one-shot <c>FinishCharacterSelectExit</c> transition so timer and <c>0x02cd</c> paths cannot race.</summary>
    public bool TryBeginCharacterSelectExit() => Interlocked.Exchange(ref _characterSelectExitStarted, 1) == 0;
    public bool PlayerSent;
    // A connection belongs to one area. Pruning it ends recipient registration even if a write is in flight.
    internal volatile bool AreaDetached;
    public bool CanReceiveArea => !AreaDetached && !player.Closed;
    // Server frames ended so far (0x2b7).
    public long ServerFrame;
    public bool PlayerObjectCreated;
    public readonly HashSet<int> StashTabsSent = [];
    public readonly HashSet<int> GuildStashTabsSent = [];
    public readonly HashSet<int> TradeStashTabsSent = [];
    // Personal stash tabs preloaded on area entry (0x00c0 sent without 0x00c8): need 0x00c8 before 0x00bf deposits
    // so the client binds an InventoryView listener and plays PlayItemDropSound.
    public readonly HashSet<int> StashTabsPreloadedOnly = [];
    // Static object type hashes already preloaded on this connection (via S→C 0x001d v1 or S→C 0x0023).
    public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, byte> PreloadedObjectTypes = [];
    // Monster (MonsterVarieties row, level) pairs already sent to this connection via S→C 0x0020.
    public readonly System.Collections.Concurrent.ConcurrentDictionary<(ushort Row, byte Level), byte> SentMonsterTypes = [];
    // The area transitions created on this instance's client (ids), and those a script showed before their quest flag
    // (Game.TransitionShown).
    public HashSet<uint> ShownTransitions = [];
    public HashSet<uint> ScriptShownTransitions = [];
    public readonly WorldOutput WorldOutput = new(player);
    internal ClientInbox? Inbox;

    // Apply visibility in delivery order under the connection's send gate. A hidden object can still
    // change for other viewers. Its real removal forgets the id without a second remove on this wire.
    HashSet<uint>? hiddenObjects;
    readonly Lock areaPublishedGate = new();
    // Private reconstructions have their own wire incarnation even when they borrow the same area lifetime.
    internal readonly record struct Copy(long Sequence, long Viewer);
    Dictionary<uint, Copy>? areaPublishedObjects;
    // A producer can disconnect before its first frame, or later see another producer's
    // replacement. Departure needs its own admission even after WorldOutput.Close.
    Dictionary<uint, long>? ownedCreates;
    // Direct deliveries supersede a join snapshot queued for the same entity and key.
    Dictionary<uint, Dictionary<(ushort Message, uint Key), long>>? directVersions;
    long directVersionSeed;
    // Initial presentations a viewer already received with its direct create.
    Dictionary<uint, long>? initialPresented;

    // A direct copy can be visible before this connection is due. Its peers can
    // finish the broadcast (or the driver can stop) before the first frame.
    Dictionary<long, AreaDelta.Record>? entryRemovals;

    internal void RetainEntryRemoval(AreaDelta.Record record)
    {
        if (Volatile.Read(ref ServerFrame) != 0 || !record.For(player)
            || record.DirectRemoval is not { } sequence) return;
        // A lockstep reconstruction may already be in the first local frame.
        bool queued = WorldOutput.CreationOf(record.Entity) == sequence;
        lock (areaPublishedGate)
            if (CanReceiveArea && ServerFrame == 0
                && (queued || areaPublishedObjects?.GetValueOrDefault(record.Entity).Sequence == sequence))
                (entryRemovals ??= [])[sequence] = record;
    }

    internal AreaDelta.Record? EntryRemoval(long sequence)
    {
        lock (areaPublishedGate)
            return entryRemovals?.TryGetValue(sequence, out var record) == true ? record : null;
    }

    internal IReadOnlyList<AreaDelta.Record>? IncludeEntryRemovals(IReadOnlyList<AreaDelta.Record>? delta)
    {
        lock (areaPublishedGate)
        {
            if (entryRemovals is null) return delta;
            List<AreaDelta.Record>? result = null;
            foreach (var record in entryRemovals.Values)
                if (!player.Area.RemovalQueued(record, player))
                    (result ??= [.. delta ?? []]).Add(record with { Only = player, Except = null });
            return result ?? delta;
        }
    }

    internal void ClearEntryRemovals()
    {
        lock (areaPublishedGate) entryRemovals = null;
    }

    internal void OwnAreaCreate(uint id, long sequence)
    {
        lock (areaPublishedGate) (ownedCreates ??= [])[id] = sequence;
    }

    internal long? OwnedAreaCreate(uint id)
    {
        lock (areaPublishedGate) return ownedCreates?.TryGetValue(id, out long sequence) == true ? sequence : null;
    }

    internal void ReleaseOwnedAreaCreate(uint id, long sequence)
    {
        lock (areaPublishedGate)
            if (ownedCreates?.TryGetValue(id, out long owned) == true && owned == sequence) ownedCreates.Remove(id);
    }

    internal long DirectKeyVersion(uint entity, ushort message, uint key)
    {
        lock (areaPublishedGate)
            return directVersions?.TryGetValue(entity, out var keys) == true
                && keys.TryGetValue((message, key), out long version) ? version : 0;
    }

    internal void NoteDirectKey(uint entity, ushort message, uint key)
    {
        lock (areaPublishedGate)
        {
            directVersions ??= [];
            if (!directVersions.TryGetValue(entity, out var keys)) directVersions[entity] = keys = [];
            keys[(message, key)] = ++directVersionSeed;
        }
    }

    internal void NoteInitialPresented(uint id, long sequence)
    {
        if (sequence == 0) return;
        lock (areaPublishedGate)
        {
            initialPresented ??= [];
            initialPresented[id] = sequence;
        }
    }

    internal bool InitialPresented(uint id, long sequence)
    {
        lock (areaPublishedGate)
            return sequence != 0 && initialPresented?.GetValueOrDefault(id) == sequence;
    }

    // Revalidate a queued join snapshot against direct deliveries that completed while the frame waited at this gate.
    internal bool CatchupCurrent(uint entity, ref AreaDelta.Record record)
    {
        if (record.Catchup is not { } catchup) return true;
        if (catchup.Message == InstanceEntities.StatsUpdateId)
        {
            if (record.Bytes.Length <= 12
                || !AreaObjectRecords.TryReadStatsUpdate(record.Bytes.AsSpan(12), out var pairs)) return false;
            List<(uint Key, int Value)>? kept = null;
            for (int i = 0; i < pairs.Count; i++)
            {
                long expected = 0;
                bool matched = false;
                foreach (var key in catchup.Keys)
                    if (key.Key == pairs[i].Stat)
                    {
                        expected = key.Version;
                        matched = true;
                        break;
                    }
                if (!matched || DirectKeyVersion(entity, catchup.Message, pairs[i].Stat) != expected)
                {
                    kept ??= [.. pairs.Take(i)];
                    continue;
                }
                kept?.Add(pairs[i]);
            }
            if (kept is null) return true;
            if (kept.Count == 0) return false;
            record = record with
            {
                Bytes = InstanceEntities.StatsUpdate(entity, kept),
                Extra = new AreaDelta.CatchupRecord(catchup.Message,
                    [.. kept.Select(pair => (pair.Key, DirectKeyVersion(entity, catchup.Message, pair.Key)))])
            };
            return true;
        }
        foreach (var key in catchup.Keys)
            if (DirectKeyVersion(entity, catchup.Message, key.Key) != key.Version) return false;
        return true;
    }

    /// <summary>Whether this connection has delivered a shared-area create for <paramref name="id"/> that has not
    /// been hidden for this viewer or removed.</summary>
    public bool IsAreaObjectPublished(uint id)
    {
        lock (areaPublishedGate)
            return areaPublishedObjects?.ContainsKey(id) == true && hiddenObjects?.Contains(id) != true;
    }

    // Only the viewer's emitted lifetime. A pending local create lives on its WorldObject.
    internal Copy? AreaCopyOf(uint id)
    {
        lock (areaPublishedGate) return areaPublishedObjects?.TryGetValue(id, out var copy) == true ? copy : null;
    }

    internal long? AreaCreateOf(uint id) => AreaCopyOf(id)?.Sequence;

    internal void NoteAreaCreate(uint id, long sequence, long viewerSequence, bool direct = true) =>
        PublishCopy(id, new(sequence, viewerSequence), direct, viewerSequence);

    internal void NoteDirectCreate(uint id, long sequence, long started) =>
        PublishCopy(id, new(sequence, 0), true, started);

    void PublishCopy(uint id, Copy copy, bool direct, long viewerThrough)
    {
        long sequence = copy.Sequence;
        lock (areaPublishedGate)
        {
            hiddenObjects?.Remove(id);
            (areaPublishedObjects ??= [])[id] = copy;
            // A direct write also supersedes a queued join of this very lifetime.
            // A frame publishing its own copy only supersedes older deliveries.
            SkipQueuedCreates(id, 0, direct ? sequence : sequence - 1, viewerThrough);
            if (ownedCreates?.TryGetValue(id, out long owned) == true && owned < sequence) ownedCreates.Remove(id);
            if (cancelledCreates?.GetValueOrDefault(id) < sequence) cancelledCreates.Remove(id);
            if (initialPresented?.TryGetValue(id, out long presented) == true && presented < sequence)
                initialPresented.Remove(id);
        }
    }

    internal void ForgetAreaCreate(uint id, long through = long.MaxValue, bool exact = false) =>
        ForgetAreaCreate(id, through, exact, 0);

    internal void ForgetAreaCreate(uint id, long through, bool exact, long viewerThrough) =>
        ForgetAreaCreate(id, through, exact, viewerThrough, null);

    // A direct removal may only forget the copy its emitted viewer incarnation owns.
    // Departure and frame cleanup pass no viewer and remain free to forget by lifetime.
    internal void ForgetAreaCreate(uint id, long through, bool exact, long viewerThrough, long? viewer)
    {
        lock (areaPublishedGate)
        {
            if (areaPublishedObjects?.TryGetValue(id, out var seen) == true
                && (exact ? seen.Sequence == through : seen.Sequence <= through)
                && (viewer is null || seen.Viewer == viewer))
            {
                areaPublishedObjects.Remove(id);
                entryRemovals?.Remove(seen.Sequence);
                hiddenObjects?.Remove(id);
                directVersions?.Remove(id);
                if (initialPresented?.GetValueOrDefault(id) == seen.Sequence) initialPresented.Remove(id);
                SkipQueuedCreates(id, seen.Sequence, seen.Sequence, Math.Max(seen.Viewer, viewerThrough));
            }
        }
    }

    // A shared create can still be in the area's delta when an immediate departure write wins
    // the send gate. Suppress its tail if the transfer is cancelled and this connection stays.
    Dictionary<uint, long>? cancelledCreates;
    internal void CancelAreaCreate(uint id, long through)
    {
        lock (areaPublishedGate) (cancelledCreates ??= [])[id] = through;
    }

    // The sender can withdraw B while A is still visible. Suppress only that queued
    // create, without forgetting A or blocking its terminal presentation.
    internal void WithdrawAreaCreate(uint id, long sequence) =>
        WithdrawAreaCreate(id, sequence, long.MaxValue);

    internal void WithdrawAreaCreate(uint id, long sequence, long viewerThrough)
    {
        lock (areaPublishedGate) SkipQueuedCreates(id, sequence, sequence, viewerThrough);
    }

    void SkipQueuedCreates(uint id, long from, long through, long viewerThrough = long.MaxValue)
    {
        if (!Program.ReplayableEntity(id)) return;
        player.Area.Delta.SkipQueued(player, id, from, through, viewerThrough);
        // Copies deferred behind a local birth now belong to this send gate alone.
        if (DeferredAreaRecords is not { } delayed) return;
        for (int i = delayed.Count - 1; i >= 0; i--)
        {
            var record = delayed[i];
            if (record.Kind == AreaDelta.Kind.Create && record.Entity == id
                && record.CreateSequence >= from && record.CreateSequence <= through
                && (record.CreateSequence < through || record.ViewerSequence <= viewerThrough))
                delayed.RemoveAt(i);
        }
    }

    // Only the send gate reads these changes until the frame write succeeds. Later
    // records in the same frame need the new view, other producers still see the old one.
    readonly record struct FrameView(long? Sequence, bool Hidden, long? Retired = null, long Viewer = 0);
    Dictionary<uint, FrameView>? frameViews;
    internal List<AreaDelta.Record>? DeferredAreaRecords;
    internal List<(byte[], string?, WorldOutput.Packet?)>? FramePacketsScratch;
    internal List<WorldOutput.Packet>? FrameSharedScratch;

    internal long? FrameCreateOf(uint id) =>
        frameViews?.TryGetValue(id, out var view) == true ? view.Sequence : AreaCreateOf(id);

    internal long FrameViewerOf(uint id) =>
        frameViews?.TryGetValue(id, out var view) == true ? view.Viewer : AreaCopyOf(id)?.Viewer ?? 0;

    bool FrameHidden(uint id) => frameViews?.TryGetValue(id, out var view) == true
        ? view.Hidden : hiddenObjects?.Contains(id) == true;

    internal bool SkipAreaCreate(AreaDelta.Record record)
    {
        long? seen = FrameCreateOf(record.Entity);
        return seen > record.CreateSequence
            || seen == record.CreateSequence && record.ViewerSequence != 0
                && FrameViewerOf(record.Entity) > record.ViewerSequence
            || record.Delivery is { } copy && player.Area.Delta.Skipped(copy, player);
    }

    internal void PublishFrameViews()
    {
        if (frameViews is not { Count: > 0 }) return;
        lock (areaPublishedGate)
        {
            foreach (var (id, view) in frameViews)
            {
                if (view.Retired is { } through) ForgetAreaCreate(id, through);
                if (view.Sequence is { } sequence) NoteAreaCreate(id, sequence, view.Viewer, direct: false);
                if (view.Hidden) (hiddenObjects ??= []).Add(id);
            }
            frameViews.Clear();
        }
    }

    internal bool TakeAreaRecord(AreaDelta.Record record, bool afterLocalCreate = false)
    {
        if (!record.For(player)) return false;
        uint id = record.Entity;
        if (record.Kind is AreaDelta.Kind.World or AreaDelta.Kind.Hide && record.CreateSequence != 0
            && !afterLocalCreate && (FrameCreateOf(id) != record.CreateSequence
                || record.ViewerSequence != 0 && FrameViewerOf(id) != record.ViewerSequence)) return false;
        if (cancelledCreates is not null)
            lock (areaPublishedGate)
                if (cancelledCreates.TryGetValue(id, out long through)
                    && (record.Kind == AreaDelta.Kind.Create || afterLocalCreate ? record.CreateSequence : FrameCreateOf(id) ?? 0) <= through)
                    return false;
        if (record.Kind == AreaDelta.Kind.NpcTalk) return TakeTalk(record.Bytes);
        if (record.Kind == AreaDelta.Kind.Create)
        {
            (frameViews ??= [])[id] = new(record.CreateSequence, false, Viewer: record.ViewerSequence);
            return true;
        }
        bool hidden = !afterLocalCreate && FrameHidden(id);
        if (record.Kind == AreaDelta.Kind.Hide)
            (frameViews ??= [])[id] = new(FrameCreateOf(id), true, Viewer: FrameViewerOf(id));
        else if (record.Kind == AreaDelta.Kind.Remove)
            (frameViews ??= [])[id] = new(null, false, record.RemovalThrough ?? long.MaxValue);
        return !hidden;
    }

    // A direct Talk (closing a panel, for example) supersedes older Talks still waiting for a world frame.
    List<(byte[] Bytes, Func<bool>? Still)>? pendingTalks;
    int supersededTalks;
    internal void QueueTalk(byte[] bytes, Func<bool>? still)
    {
        var pages = LazyInitializer.EnsureInitialized(ref pendingTalks);
        lock (pages) pages.Add((bytes, still));
    }
    internal void SupersedeTalks()
    {
        if (Volatile.Read(ref pendingTalks) is { } pages)
            lock (pages) supersededTalks = pages.Count;
    }
    internal bool TakeTalk(byte[] bytes)
    {
        var pages = pendingTalks;
        if (pages is null) return false;
        Func<bool>? still;
        lock (pages)
        {
            int index = pages.FindIndex(p => ReferenceEquals(p.Bytes, bytes));
            if (index < 0)
            {
                for (int i = 0; i < pages.Count; i++)
                    if (pages[i].Bytes.AsSpan().SequenceEqual(bytes)) { index = i; break; }
                if (index < 0) return false;
            }
            still = pages[index].Still;
            pages.RemoveAt(index);
            if (index < supersededTalks)
            {
                supersededTalks--;
                return false;
            }
        }
        // An immediate panel can replace a queued page without sending another Talk.
        // Evaluate the original guard at frame delivery, outside the queue lock.
        return still is null || still();
    }
    // The mode-only C→S messages this connection (one area) has had, by mode (ClientPackets, 07 §6). A client sends
    // only one mode's, so the first one is the mode the handlers serve; one of each is a fault to report. Until then a
    // client is served in Lockstep, the default way of playing: the mode with no desync, which a local server's latency
    // suits and Auto picks on it. Whoever drives a player with no client sets the mode of the messages it gives it.
    readonly Lock _modeLock = new();
    readonly SortedSet<ushort> _predictiveIds = [], _lockstepIds = [];
    volatile bool _modeSeen, _lockstep;
    bool _mixedReported;
    // Set: the mode is known (a test, or a connection whose mode is given).
    public bool LockstepClient
    {
        get => !_modeSeen || _lockstep;
        set { _lockstep = value; _modeSeen = true; }
    }

    /// <summary>Whether this connection has established that its client is in lockstep.</summary>
    public bool LockstepConfirmed => _modeSeen && _lockstep;

    /// <summary>Notes a C→S message from the client's wire (not the server's own made-up inputs). Returns the ids of
    /// both modes the first time this area has had messages of both, else null.</summary>
    public (ushort[] Predictive, ushort[] Lockstep)? NotePacket(string remote, ushort id)
    {
        var mode = ClientPackets.ModeOf(id);
        if (mode == PacketMode.Shared) return null;
        lock (_modeLock)
        {
            var ids = mode == PacketMode.Lockstep ? _lockstepIds : _predictiveIds;
            if (!ids.Add(id)) return null;
            if (_predictiveIds.Count + _lockstepIds.Count == 1)
            {
                _lockstep = mode == PacketMode.Lockstep;
                _modeSeen = true;
                Console.WriteLine($"[gateway] {remote} the client sends {mode.ToString().ToLowerInvariant()} messages (first 0x{id:x4})" +
                    (_lockstep ? "" : ": served in predictive, but Lockstep is the preferred mode " +
                        "(Options > Game > Network Mode, then log out to the character screen and Play again)"));
            }
            if (_mixedReported || _predictiveIds.Count == 0 || _lockstepIds.Count == 0) return null;
            _mixedReported = true;
            return ([.. _predictiveIds], [.. _lockstepIds]);
        }
    }
    // What the default attack's last skill record was built for: a lockstep client (DefaultAttackRecordLockstep), and
    // the projectile whose count it carries (DefaultArrow or WandProjectile), which the client then draws itself
    // (Game.PlayerDefaultSkills); null when it carries none.
    public volatile bool DefaultAttackRecordLockstep;
    public volatile string? ClientDrawnShot;
    // The real round trip (LockstepLatency), its probe in flight and the next one's time. LockstepProbeSentAt is the
    // Stopwatch timestamp written when the frame takes the probe into WritePackets (before awaiting socket completion),
    // 0 for none, or the negated claim timestamp while a probe is queued for its frame write (so no late answer can
    // match an unwritten probe).
    public LockstepLatency LockstepLatency = new();
    public long LockstepProbeSentAt;
    // Where the player was at each recent frame start (Game.LockstepClientCell), and the teleport epoch it belongs to.
    public readonly Queue<(double At, (int X, int Y) Cell)> LockstepTrail = new();
    public int LockstepTrailTeleportCount;
    public double LockstepNextProbeAt;
    // The frame now being sent, on Clock (PlayerWalk.FrameOf).
    public (double Start, double End)? LockstepFrame;
    // Kept as a no-op for binary compatibility with compiled mods; no callers await frame turns.
    public void TurnFrame() { }
    /// <summary>Sends to this connection's client, for another connection (Program.Social).</summary>
    public Func<byte[], string?, Task>? Outbox;
}
