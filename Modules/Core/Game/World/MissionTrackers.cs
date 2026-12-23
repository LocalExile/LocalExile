using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Shared helper for non-quest HUD mission trackers (<c>S→C 0x015f</c>, <see cref="InstanceTimers.NonQuestTrackerRecord"/>).
/// Resolves <c>ClientStrings</c> and <c>QuestFlags</c> row indices dynamically by <c>Id</c> from 3.29 <c>client.db</c>.
/// </summary>
public static class MissionTrackers
{
    static readonly Lock CacheGate = new();
    static Dictionary<string, ushort>? _clientStrings;
    static Dictionary<string, ushort>? _questFlags;

    public static ushort ClientStringRow1Based(string id)
    {
        var map = _clientStrings;
        if (map is null)
        {
            lock (CacheGate)
            {
                if (_clientStrings is null)
                {
                    var d = new Dictionary<string, ushort>(StringComparer.Ordinal);
                    if (ClientTables.Has("ClientStrings"))
                        foreach (var r in ClientTables.Table("ClientStrings"))
                            if (r.TextOrNull("Id") is { Length: > 0 } key && r.Index >= 0 && r.Index < ushort.MaxValue)
                                d.TryAdd(key, (ushort)(r.Index + 1));
                    _clientStrings = d;
                }
                map = _clientStrings;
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
                if (_questFlags is null)
                {
                    var d = new Dictionary<string, ushort>(StringComparer.Ordinal);
                    if (ClientTables.Has("QuestFlags"))
                        foreach (var r in ClientTables.Table("QuestFlags"))
                            if (r.TextOrNull("Id") is { Length: > 0 } key && r.Index >= 0 && r.Index < ushort.MaxValue)
                                d.TryAdd(key, (ushort)(r.Index + 1));
                    _questFlags = d;
                }
                map = _questFlags;
            }
        }
        return map.GetValueOrDefault(id);
    }

    /// <summary>Sends a master NPC mission tracker (<c>TrackerKind.MasterNpc</c> = 3) with optional progress args.</summary>
    public static Task SendMasterTracker(Player player, ushort npcRow, string questFlagId, string clientStringId,
        int done = 0, int total = 0, bool showProgress = false, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (cs == 0) return Task.CompletedTask;
        IReadOnlyList<(byte Slot, int Value)>? nums = showProgress ? [(0, done), (1, total)] : null;
        var entry = InstanceTimers.TrackerEntry.ForFlag(0, qf, cs, nums);
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(npcRow, InstanceTimers.TrackerKind.MasterNpc, [entry]),
            log ?? $"0x015f master tracker npc={npcRow} {clientStringId}" + (showProgress ? $" ({done}/{total})" : ""));
    }

    /// <summary>Sends a hideout discovery tracker (<c>TrackerKind.Hideout</c> = 5) for a claimable hideout.</summary>
    public static Task SendHideoutTracker(Player player, ushort hideoutRow, string questFlagId, string clientStringId, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        ushort qf = QuestFlagRow1Based(questFlagId);
        ushort cs = ClientStringRow1Based(clientStringId);
        if (cs == 0) return Task.CompletedTask;
        var entry = InstanceTimers.TrackerEntry.ForFlag(0, qf, cs);
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(hideoutRow, InstanceTimers.TrackerKind.Hideout, [entry]),
            log ?? $"0x015f hideout tracker row={hideoutRow} {clientStringId}");
    }

    /// <summary>Clears a previously sent non-quest tracker entry on the client.</summary>
    public static Task ClearTracker(Player player, ushort trackerId, byte kind, ushort key = 0, string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        var entry = InstanceTimers.TrackerEntry.ForFlag(key, 0, 0);
        return Program.Send(player, InstanceTimers.NonQuestTrackerRecord(trackerId, kind, [entry]),
            log ?? $"0x015f clear tracker id={trackerId} kind={kind}");
    }
}
