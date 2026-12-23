using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Shared helper for non-quest HUD mission trackers (<c>S→C 0x015f</c>, <see cref="InstanceTimers.NonQuestTrackerRecord"/>).
/// Resolves <c>ClientStrings</c> and <c>QuestFlags</c> row indices dynamically by <c>Id</c> from 3.29 <c>client.db</c>.
/// </summary>
public static class MissionTrackers
{
    sealed record CacheSnapshot(Dictionary<string, ushort> ClientStrings, Dictionary<string, ushort> QuestFlags);

    static readonly Lock CacheGate = new();
    static volatile CacheSnapshot? _cache;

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
        lock (CacheGate)
            _cache = new CacheSnapshot(cs, qf);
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

    public static ushort ClientStringRow1Based(string id) => EnsureCache().ClientStrings.GetValueOrDefault(id);

    public static ushort QuestFlagRow1Based(string id) => EnsureCache().QuestFlags.GetValueOrDefault(id);

    /// <summary>Sends a hideout discovery tracker (<c>TrackerKind.Hideout</c> = 5) for a claimable hideout, optionally
    /// clearing a prior line (e.g. <c>HideoutFound</c>) in the same <c>0x015f</c> packet.</summary>
    public static Task SendHideoutTracker(Player player, ushort hideoutRow, string questFlagId, string clientStringId,
        string? clearQuestFlagId = null, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (qf == 0 || cs == 0) return Task.CompletedTask;
        List<InstanceTimers.TrackerEntry> entries = clearQuestFlagId is { Length: > 0 } clr
            && QuestFlagRow1Based(clr) is ushort clrQf and > 0
                ? [InstanceTimers.TrackerEntry.ForFlag(0, clrQf, 0), InstanceTimers.TrackerEntry.ForFlag(0, qf, cs)]
                : [InstanceTimers.TrackerEntry.ForFlag(0, qf, cs)];
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(hideoutRow, InstanceTimers.TrackerKind.Hideout, entries),
            log ?? $"0x015f hideout tracker row={hideoutRow} {clientStringId}");
    }

    /// <summary>Sends a master NPC mission tracker (<c>TrackerKind.MasterNpc</c> = 3) with optional <c>{0}/{1}</c>
    /// progress counters. Both numeric arguments strictly use format byte <c>0</c> (matching <c>BestiaryEncounter.cs:360</c>;
    /// format <c>1</c> displays an unwanted leading <c>+</c> sign).</summary>
    public static Task SendMasterTracker(Player player, ushort npcRow, string questFlagId, string clientStringId,
        int done = 0, int total = 0, bool showProgress = false, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || npcRow == 0) return Task.CompletedTask;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (qf == 0 || cs == 0) return Task.CompletedTask;
        var entry = InstanceTimers.TrackerEntry.ForFlag(0, qf, cs, showProgress ? [(0, done), (0, total)] : null);
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(npcRow, InstanceTimers.TrackerKind.MasterNpc, [entry]),
            log ?? (showProgress
                ? $"0x015f master tracker npc={npcRow} {clientStringId} ({done}/{total})"
                : $"0x015f master tracker npc={npcRow} {clientStringId}"));
    }

    /// <summary>Sends a full multi-entry master NPC mission tracker batch (<c>TrackerKind.MasterNpc</c> = 3).</summary>
    public static Task SendMasterTrackerEntries(Player player, ushort npcRow,
        IReadOnlyList<InstanceTimers.TrackerEntry> entries, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || npcRow == 0) return Task.CompletedTask;
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(npcRow, InstanceTimers.TrackerKind.MasterNpc, entries),
            log ?? $"0x015f master tracker npc={npcRow} ({entries.Count} entries)");
    }

    /// <summary>Clears a non-quest HUD tracker (<c>S→C 0x015f</c> with empty entries, matching <c>BestiaryEncounter.cs:343</c>).</summary>
    public static Task ClearTracker(Player player, ushort trackerId, byte kind, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || trackerId == 0) return Task.CompletedTask;
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(trackerId, kind, []),
            log ?? $"0x015f clear tracker id={trackerId} kind={kind}");
    }
}
