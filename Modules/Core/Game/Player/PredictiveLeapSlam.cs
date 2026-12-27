using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The predictive owner has already started this jump or dash. Its positive-sequence 0x1ab only checks the old
    // source cell and snaps back when it is 92 cells away; 0x1ac alone acknowledges the pending action (07 §6).
    internal static bool PredictsMovementAction(Player player, string? effect, ushort sequence,
        bool shieldCharge = false) =>
        !player.Connection.LockstepClient && sequence < 0x8000
        && (effect is "LeapSlam" or "LeapSlamAltX" or "LeapSlamAltY" or "LeapSlamHardMode" or "LeapSlamRoyale"
            || IsWhirlingBlades(effect) || shieldCharge);

    // In the area's frame the owner's client gets the 0x1ac alone and every other client the whole action; nothing is
    // left for the caller to send.
    internal static byte[] LeapSlamAcknowledgement(Player owner, byte[]? peerAction)
    {
        var reply = InstanceProtocol.ActionEnded(owner.Id);
        if (peerAction is not null) SendPredictiveMovementToPeers(owner, peerAction);
        if (!InAreaFrame(owner)) return reply;
        Program.ToArea(owner, reply, null, only: owner);
        return [];
    }

    static void SendPredictiveMovementToPeers(Player owner, byte[] packet, Func<bool>? still = null)
    {
        if (!InAreaFrame(owner) && owner.Instance?.PlayersSnapshot.Length is not > 1) return;
        var area = owner.Area;
        if (area.Owned)
            Program.ToArea(owner, packet, null, except: owner);
        else
            area.Defer(_ =>
            {
                if (!owner.Closed && !owner.LeavingArea && ReferenceEquals(owner.Area, area) && (still?.Invoke() ?? true))
                    Program.ToArea(owner, packet, null, except: owner);
            });
    }
}
