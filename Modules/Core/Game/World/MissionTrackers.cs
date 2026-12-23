using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Shared helper for non-quest HUD mission trackers (<c>S→C 0x015f</c>, <see cref="InstanceTimers.NonQuestTrackerRecord"/>).
/// Resolves <c>ClientStrings</c> and <c>QuestFlags</c> row indices dynamically by <c>Id</c> from 3.29 <c>client.db</c>.
/// </summary>
public static class MissionTrackers
{
    static readonly Lock CacheGate = new();
    static volatile Dictionary<string, ushort>? _clientStrings;
    static volatile Dictionary<string, ushort>? _questFlags;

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
        {
            _clientStrings = cs;
            _questFlags = qf;
        }
    }

    public static ushort ClientStringRow1Based(string id)
    {
        var map = _clientStrings;
        if (map is null)
        {
            lock (CacheGate)
            {
                if (_clientStrings is null) LoadGameData();
                map = _clientStrings!;
            }
        }
        return map.GetValueOrDefault(id);
    }

    public static ushort QuestFlagRow1Based(string id)
    {
        var map = _questFlags;
        if (map is null)
        {
            lock (CacheGate)
            {
                if (_questFlags is null) LoadGameData();
                map = _questFlags!;
            }
        }
        return map.GetValueOrDefault(id);
    }

    /// <summary>Sends a hideout discovery tracker (<c>TrackerKind.Hideout</c> = 5) for a claimable hideout, optionally
    /// clearing a prior line (e.g. <c>HideoutFound</c>) in the same <c>0x015f</c> packet.</summary>
    public static Task SendHideoutTracker(Player player, ushort hideoutRow, string questFlagId, string clientStringId,
        string? clearQuestFlagId = null, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (cs == 0) return Task.CompletedTask;
        List<InstanceTimers.TrackerEntry> entries = clearQuestFlagId is { Length: > 0 } clr
            && QuestFlagRow1Based(clr) is ushort clrQf and > 0
                ? [InstanceTimers.TrackerEntry.ForFlag(0, clrQf, 0), InstanceTimers.TrackerEntry.ForFlag(0, qf, cs)]
                : [InstanceTimers.TrackerEntry.ForFlag(0, qf, cs)];
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(hideoutRow, InstanceTimers.TrackerKind.Hideout, entries),
            log ?? $"0x015f hideout tracker row={hideoutRow} {clientStringId}");
    }
}
