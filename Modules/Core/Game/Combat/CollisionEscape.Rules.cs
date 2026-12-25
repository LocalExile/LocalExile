using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The client's position is the truth: the server's walk only estimates it. A body the estimate stands in moves the
    // estimate out (its next contacts and blockers), never the player: a teleport there snapped the player back to where
    // the server guessed them. Only the arrival (tell: Messages.cs, the area entry, before the client has moved) places
    // the player itself.
    public static async Task PushOutOfCollision(Player player, bool living = false,
        bool tell = false)
    {
        if (!player.Connection.PlayerSent || player.PlayerLife == 0 || player.PendingTransfer is not null || player.Closed
            || player.Layout.GridW <= 0 || player.Layout.GridH <= 0) return;
        // A lockstep client never silently teleports out of stationary blockers; moving the server's walk without
        // telling the client causes the next 0x1ab Move to snap the client onto the escaped cell.
        if (!tell && player.Connection.LockstepClient) return;
        (int X, int Y) from, to;
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            // A Dash or Shield Charge can cross cells that are blocked for walking. Correct only after it lands.
            if (!tell && (player.Walk.Slides || player.Walk.ChargesThrough) && now < player.Walk.ArrivesAt) return;
            from = player.Walk.Position(now);
            bool chainHookRest = false;
            if (player.ProjectileRuntimeState is ProjectileSession { ChainHookRest: { } landing } session)
            {
                if (from != landing || !player.Layout.WalkableFor(from.X, from.Y, 0)) session.ChainHookRest = null;
                else chainHookRest = true;
            }
            // A wall that rose round the player (a closed door, risen spikes) leaves them where they stand: the client
            // stamps it under them and never moves its player out of it (its search, from a closed cell, steps only to
            // open neighbours; 0x141e50f90), so moving the estimate put a lockstep player elsewhere on its next order.
            if (player.Barrier.Contains(from) && (chainHookRest || player.Layout.Walkable?.Invoke(from.X, from.Y) != false)) return;
            // Chain Hook admits a nonzero terrain cell. Preserve its landing until the player leaves that cell.
            bool Walkable(int x, int y) => (player.Layout.Walkable?.Invoke(x, y) != false || chainHookRest && (x, y) == from)
                && !player.Barrier.Contains((x, y));
            if (CollisionEscape.Find(from, player.Layout.GridW, player.Layout.GridH, Walkable,
                living ? player.CorrectionBlockers()
                    : player.PlayerStationaryBlockers) is not { } free) return;
            to = free;
            if (tell)
            {
                Interlocked.Increment(ref player.ActionCount);
                SetChannelSkill(player, 0, now);
                if (player.Connection.LockstepClient) player.LockstepSkill.Interrupt();
            }
            player.Walk.Teleport(to.X, to.Y, now);
            if (tell) player.EntryProtection.Reanchor(to);
        }
        if (!tell) return;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), "stop action before collision correction");
        await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, to.X, to.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
            $"collision escape: ({from.X},{from.Y}) -> ({to.X},{to.Y})");
    }
}
