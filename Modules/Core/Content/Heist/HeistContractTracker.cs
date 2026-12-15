using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

// Ordinary contracts share one heading and one line. Quest contracts have
// their own QuestStates, and a blueprint has no single objective item.
static class HeistContractTracker
{
    const string Reached = "Heist.reachedDisplay";

    internal static byte[] Packet(int objective)
    {
        var flags = ClientTables.Table("QuestFlags");
        var strings = ClientTables.Table("ClientStrings");
        var quest = ClientTables.Table("Quest").First("Id", "heist")!.Value;
        // 0x142200d90 case 10 formats a zero-based BaseItemTypes row.
        InstanceTimers.TrackerEntry Line(string phase, string text, bool item = false) =>
            InstanceTimers.TrackerEntry.ForFlag(0,
                checked((ushort)(flags.First("Id", "HeistMission" + phase)!.Value.Index + 1)),
                checked((ushort)(strings.First("Id", "HeistQuestTracker" + text)!.Value.Index + 1)),
                item ? [(10, objective)] : null);
        return InstanceTimers.NonQuestTrackerRecord(checked((ushort)quest.Index), InstanceTimers.TrackerKind.Quest,
        [
            Line("Failed", "Failed"), Line("Complete", "Complete"),
            Line("AcquiredObjective", "EscapeObjective", true), Line("ReachedObjective", "FoundTargetItem", true),
            Line("Lockdown", "EscapeLockdown"), Line("Alarm", "StealAlarm", true),
            Line("EnteredWing", "StealQuiet", true), Line("InArea", "EnterArea", true),
        ]);
    }

    internal static IReadOnlyList<string> Flags(Player p, HeistMissionController missions)
    {
        if (p.Instance is null || HeistTrip.Current(p) is not { Blueprint: false, Quest: null } plan) return [];
        if (HeistExtraction.Phase(p, plan) is { } phase) return [phase];
        var state = missions.For(p, plan);
        if (state.LockdownFinished) return ["HeistMissionLockdown"];
        if (p.Instance.HasState(Reached)) return ["HeistMissionReachedObjective"];
        if (state.LockdownActive) return ["HeistMissionAlarm"];
        return HeistTrip.WingAt(p) is null ? ["HeistMissionInArea"] : ["HeistMissionEnteredWing"];
    }

    internal static Task Refresh(Player p, HeistContractPlan plan) => plan.Blueprint || plan.Quest is not null
        ? Task.CompletedTask : SendPlayerQuestFlags(p, "Heist contract tracker");

    internal static async Task RefreshAll(Player p, HeistContractPlan plan, bool includeSelf = true)
    {
        if (plan.Blueprint || plan.Quest is not null) return;
        var instance = p.Instance;
        foreach (var peer in p.Frames.Players())
        {
            if ((!includeSelf && ReferenceEquals(peer, p)) || !ReferenceEquals(peer.Instance, instance)
                || peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
            try { await SendPlayerQuestFlags(peer, "Heist contract tracker"); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                peer.Connection.CloseReason ??= $"Heist contract tracker failed: {e.Message}";
                peer.Closed = true;
                peer.Connection.Disconnect();
            }
        }
    }

    internal static Task Found(Player p, HeistContractPlan plan) =>
        !plan.Blueprint && plan.Quest is null && p.Instance.SetState(Reached) ? RefreshAll(p, plan) : Task.CompletedTask;
}
