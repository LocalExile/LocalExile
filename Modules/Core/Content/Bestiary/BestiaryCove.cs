using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// Craiceann's Cove (BestiaryLeague_CrabBoss): its boss cave has two exits, crab_entrance (back to the arena) and
/// transition_up, whose room line is named "teleport3disabled" and has no partner, so the level pairs it with the cave's
/// own second telepad and it leaves the player in the cave. The scripted fight that would open it is not implemented, so
/// transition_up leads where crab_entrance does: out to the arena, beside the arena's crab_entrance.
/// </summary>
public static class BestiaryCove
{
    public const string AreaId = "BestiaryLeague_CrabBoss";

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>GameEvents.ObjectUse: a gate of the cove whose partner is in its own room takes the cave's way out instead.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Layout.Id != AreaId) return false;
        var gates = player.Layout.AreaTransitions;
        var (_, self) = gates.FirstOrDefault(g => g.Id == use.TargetId);
        if (self?.TeleportTo is not { } to || Distance((self.GridX, self.GridY), to) > 80) return false;
        // The cave's way out: a gate near this one whose partner is far away (the arena).
        var exit = gates.Where(g => g.Id != use.TargetId && g.Transition.TeleportTo is { } d
                && Distance((g.Transition.GridX, g.Transition.GridY), (self.GridX, self.GridY)) < 250
                && Distance((g.Transition.GridX, g.Transition.GridY), d) > 300)
            .OrderBy(g => Distance((g.Transition.GridX, g.Transition.GridY), (self.GridX, self.GridY))).FirstOrDefault();
        if (exit.Transition is null) return false;
        var near = player.Layout.Near((self.GridX, self.GridY));
        if (!TryBeginObjectWalk(player, at, near.X, near.Y, 13, out var walk)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (!PlayerWalk.InWalkUpRange(walk.Stop, near, 13)) return true;
        var (tx, ty) = GateArrival(player.Layout, exit.Transition);
        using (ProjectileMutation(player))
        {
            if (!PlayerActionCurrent(player, walk.Action)) return true;
            player.Walk.Teleport(tx, ty, ProjectileWorldTime(player));
        }
        await SendTransitionFade(player, (tx, ty), $"Craiceann's Cove gate 0x{use.TargetId:x}");
        if (player.Connection.WorldOutput.Closed) return true;
        if (await SendWorldRecord(player, player.Id, () => InstanceProtocol.Teleport(player.Id, tx, ty, worldZ: InstanceProtocol.FollowTerrainZ),
            $"0x01b7 player out of Craiceann's cave through 0x{use.TargetId:x} to ({tx}, {ty})",
            still: () => PlayerActionCurrent(player, walk.Action)))
            await GameEvents.RunLocalGateUsed(player);
        return true;
    }
}
