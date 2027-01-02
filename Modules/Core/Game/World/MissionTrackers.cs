using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Shared helper for non-quest HUD mission trackers (<c>S→C 0x015f</c>, <see cref="InstanceTimers.NonQuestTrackerRecord"/>).
/// Resolves <c>ClientStrings</c> and <c>QuestFlags</c> row indices dynamically by <c>Id</c> from 3.29 <c>client.db</c>.
/// </summary>
public static class MissionTrackers
{
    sealed record CacheSnapshot(Dictionary<string, ushort> ClientStrings, Dictionary<string, ushort> QuestFlags, Dictionary<string, ushort> Npcs);

    static readonly Lock CacheGate = new();
    static volatile CacheSnapshot? _cache;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, HashSet<(ushort Id, byte Kind)>> ActiveTrackers = new();

    public static void LoadGameData()
    {
        var cs = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (ClientTables.Has("ClientStrings"))
            foreach (var r in ClientTables.Table("ClientStrings"))
                if (r.TextOrNull("Id") is { Length: > 0 } key && r.Index >= 0 && r.Index < ushort.MaxValue)
                    cs.TryAdd(key, (ushort)(r.Index + 1));
        var qf = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (ClientTables.Has("QuestFlags"))
            foreach (var r in ClientTables.Table("QuestFlags"))
                if (r.TextOrNull("Id") is { Length: > 0 } key && r.Index >= 0 && r.Index < ushort.MaxValue)
                    qf.TryAdd(key, (ushort)(r.Index + 1));
        var npcs = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (ClientTables.Has("NPCs"))
            foreach (var r in ClientTables.Table("NPCs"))
                if (r.TextOrNull("Id") is { Length: > 0 } key && r.Index is >= 0 and <= ushort.MaxValue)
                    npcs.TryAdd(key, (ushort)r.Index);
        lock (CacheGate)
            _cache = new CacheSnapshot(cs, qf, npcs);
    }

    static CacheSnapshot EnsureCache()
    {
        var snapshot = _cache;
        if (snapshot is null)
        {
            lock (CacheGate)
            {
                if (_cache is null) LoadGameData();
                snapshot = _cache!;
            }
        }
        return snapshot;
    }

    public static ushort NpcRow0Based(string id) => EnsureCache().Npcs.GetValueOrDefault(id);

    public static ushort ClientStringRow1Based(string id) => EnsureCache().ClientStrings.GetValueOrDefault(id);

    public static ushort QuestFlagRow1Based(string id) => EnsureCache().QuestFlags.GetValueOrDefault(id);

    static void MarkActive(Player player, ushort trackerId, byte kind)
    {
        var set = ActiveTrackers.GetOrCreateValue(player);
        lock (set) set.Add((trackerId, kind));
    }

    static bool TakeActive(Player player, ushort trackerId, byte kind)
    {
        if (!ActiveTrackers.TryGetValue(player, out var set)) return false;
        lock (set) return set.Remove((trackerId, kind));
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, SemaphoreSlim> TrackerGates = new();

    /// <summary>Sends a hideout discovery tracker (<c>TrackerKind.Hideout</c> = 5) for a claimable hideout, optionally
    /// clearing a prior line (e.g. <c>HideoutFound</c>) in the same <c>0x015f</c> packet.</summary>
    public static async Task SendHideoutTracker(Player player, ushort hideoutRow, string questFlagId, string clientStringId,
        string? clearQuestFlagId = null, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (qf == 0 || cs == 0) return;
        List<InstanceTimers.TrackerEntry> entries = clearQuestFlagId is { Length: > 0 } clr
            && QuestFlagRow1Based(clr) is ushort clrQf and > 0
                ? [InstanceTimers.TrackerEntry.ForFlag(0, clrQf, 0), InstanceTimers.TrackerEntry.ForFlag(0, qf, cs)]
                : [InstanceTimers.TrackerEntry.ForFlag(0, qf, cs)];
        var gate = TrackerGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
            await Program.Send(player, InstanceTimers.NonQuestTrackerRecord(hideoutRow, InstanceTimers.TrackerKind.Hideout, entries),
                log ?? $"0x015f hideout tracker row={hideoutRow} {clientStringId}");
            if (!player.Closed) MarkActive(player, hideoutRow, InstanceTimers.TrackerKind.Hideout);
        }
        finally { gate.Release(); }
    }

    /// <summary>Sends a master NPC mission tracker (<c>TrackerKind.MasterNpc</c> = 3) with optional <c>{0}/{1}</c>
    /// progress counters. Both numeric arguments strictly use format byte <c>0</c> (matching <c>BestiaryEncounter.cs:360</c>;
    /// format <c>1</c> displays an unwanted leading <c>+</c> sign).</summary>
    public static Task SendMasterTracker(Player player, ushort npcRow, string questFlagId, string clientStringId,
        int done = 0, int total = 0, bool showProgress = false, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || npcRow == 0)
            return Task.CompletedTask;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (qf == 0 || cs == 0) return Task.CompletedTask;
        var entry = InstanceTimers.TrackerEntry.ForFlag(0, qf, cs, showProgress ? [(0, done), (0, total)] : null);
        return SendMasterTrackerEntries(player, npcRow, [entry],
            log ?? (showProgress
                ? $"0x015f master tracker npc={npcRow} {clientStringId} ({done}/{total})"
                : $"0x015f master tracker npc={npcRow} {clientStringId}"));
    }

    static bool IsOutputFailure(Player player, Exception ex) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || (ex is OperationCanceledException or InvalidOperationException
            && (player.Closed || player.LeavingArea || Program.OutputEnded(player)
                || player.Connection.Ended.Task.IsCompleted));

    /// <summary>Sends a master NPC mission tracker (<c>TrackerKind.MasterNpc</c> = 3) containing multiple entries
    /// (for example, full Betrayal map tracker registration on zone enter).</summary>
    public static Task SendMasterTrackerEntries(Player player, ushort npcRow,
        IReadOnlyList<InstanceTimers.TrackerEntry> entries, string? log = null, Func<bool>? still = null) =>
        entries.Count == 0
            ? Task.CompletedTask
            : SendMasterTrackerEntries(player, npcRow, () => (entries, log), still);

    public static async Task SendMasterTrackerEntries(Player player, ushort npcRow,
        Func<(IReadOnlyList<InstanceTimers.TrackerEntry> Entries, string? Log)?> build, Func<bool>? still = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || npcRow == 0
            || (still is not null && !still()))
            return;
        var instance = player.Instance;
        var gate = TrackerGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || !ReferenceEquals(player.Instance, instance) || (still is not null && !still())) return;
            var built = build();
            if (built is not { Entries.Count: > 0 } payload) return;
            try
            {
                await Program.Send(player,
                    InstanceTimers.NonQuestTrackerRecord(npcRow, InstanceTimers.TrackerKind.MasterNpc, payload.Entries),
                    payload.Log ?? $"0x015f master tracker npc={npcRow} entries={payload.Entries.Count}");
                if (!player.Closed) MarkActive(player, npcRow, InstanceTimers.TrackerKind.MasterNpc);
            }
            catch (Exception ex) when (IsOutputFailure(player, ex)) { }
        }
        finally { gate.Release(); }
    }

    /// <summary>Clears a non-quest HUD tracker (<c>S→C 0x015f</c> with empty entries, matching <c>BestiaryEncounter.cs:343</c>)
    /// when it was previously sent to <paramref name="player"/>.</summary>
    public static async Task ClearTracker(Player player, ushort trackerId, byte kind, string? log = null)
    {
        if (player.Closed || !player.HasClient || !player.Connection.PlayerSent || trackerId == 0) return;
        var gate = TrackerGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (player.Closed || !player.HasClient || !player.Connection.PlayerSent) return;
            if (!TakeActive(player, trackerId, kind)) return;
            try
            {
                await Program.Send(player, InstanceTimers.NonQuestTrackerRecord(trackerId, kind, []),
                    log ?? $"0x015f clear tracker id={trackerId} kind={kind}");
            }
            catch
            {
                MarkActive(player, trackerId, kind);
                throw;
            }
        }
        finally { gate.Release(); }
    }
}
