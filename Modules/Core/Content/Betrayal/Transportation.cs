using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // The carts face away from the tail of the captured formation. Extend that line over
    // reachable ground in short pathfinder searches. Speed and escape distance are estimates.
    const double CartSpeed = 7;

    static BetrayalRun.Convoy? Route(AreaLayout layout, BetrayalPlan.Plan plan, double now)
    {
        if (plan.Carts.Count != 3) return null;
        bool Floor(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1);
        var start = plan.Carts[0];
        var tracks = new List<BetrayalRun.Stop>();
        for (int i = 2; i >= 0; i--)
        {
            var cell = plan.Carts[i];
            if (i > 0 && ClientPathfinder.Line(cell, plan.Carts[i - 1]).Any(c => !Floor(c.X, c.Y))) return null;
            tracks.Add(new(cell.X, cell.Y, -Distance(cell, start) / CartSpeed));
        }
        var from = start;
        double elapsed = 0;
        for (int i = 0; i < 3; i++)
        {
            var before = from;
            for (int turn = 0; turn < 8; turn++)
            {
                double angle = plan.Angle + Math.PI + ((turn + 1) / 2) * (turn % 2 == 0 ? -1 : 1) * Math.PI / 4;
                var goal = (from.X + (int)(84 * Math.Cos(angle)), from.Y + (int)(84 * Math.Sin(angle)));
                if (BetrayalPlan.Snap(Floor, goal, 8) is not { } to || Distance(start, to) < Distance(start, from) + 30) continue;
                var path = ClientPathfinder.FindPath(from, to, Floor, layout.GridW, layout.GridH);
                if (path.Count == 0 || path[^1] != to) continue;
                foreach (var target in path)
                {
                    if (target == from) continue;
                    elapsed += Distance(from, target) / CartSpeed;
                    tracks.Add(new(target.X, target.Y, elapsed));
                    from = target;
                }
                break;
            }
            if (before == from) break;
        }
        // Skip the escape timer in a cramped area, never fail on an unseen/too-short route.
        if (elapsed < 15) return null;
        return new(now, [.. tracks]);
    }

    static (int Leg, double Seconds) CartLeg(BetrayalRun.Convoy route, int index, double now)
    {
        var stops = route.Stops;
        double seconds = Math.Max(0, now - route.Start) + stops[2 - index].At;
        int leg = 3 - index;
        while (leg + 1 < stops.Length && stops[leg].At <= seconds) leg++;
        return (leg, seconds);
    }

    static (int X, int Y) CartLocation(BetrayalRun.Convoy route, int index, double now)
    {
        var (leg, seconds) = CartLeg(route, index, route.StoppedAt ?? now);
        var a = route.Stops[leg - 1];
        var b = route.Stops[leg];
        double fraction = Math.Clamp((seconds - a.At) / (b.At - a.At), 0, 1);
        return (a.X + (int)Math.Round((b.X - a.X) * fraction), a.Y + (int)Math.Round((b.Y - a.Y) * fraction));
    }

    static void ShowCarts(Player player, Live live)
    {
        // PlayerEntered can precede AreaObjectRecords.Join. The client's create phase
        // is last, so calculate the remaining leg only after its first frame ends.
        var instance = player.Instance;
        player.Frames.AfterFirstFrame(player, () =>
        {
            if (Current(player) && ReferenceEquals(player.Instance, instance) && !instance.ContentState.ContainsKey(FailedKey))
                MoveCarts(player, live, AreaTime(player), join: true);
        });
    }

    static bool MoveCarts(Player player, Live live, double now, bool join = false)
    {
        var run = live.Run;
        if (run.Transport is not { } route || run.Carts.Count != 3) return false;
        bool finish = route.StoppedAt.HasValue;
        now = route.StoppedAt ?? now;
        var stops = route.Stops;
        if (!finish && now - route.Start >= stops[^1].At) return true;
        live.CartLegs ??= new int[3];
        List<Player>? viewers = null;
        for (int i = 0; i < run.Carts.Count; i++)
        {
            uint id = run.Carts[i];
            var (leg, seconds) = CartLeg(route, i, now);
            if (!join && !finish && live.CartLegs[i] == leg) continue;
            var a = stops[leg - 1];
            var b = stops[leg];
            var records = new List<byte[]>();
            if (join || finish || live.CartLegs[i] == 0)
            {
                var (x, y) = CartLocation(route, i, now);
                records.Add(InstanceProtocol.Teleport(id, x, y, worldZ: InstanceProtocol.FollowTerrainZ));
                // BetrayalEscortCartBase.ot maps movement 0/1 to idle_01/run_01.
                var state = BetrayalWire.CartStates.Set("movement", finish ? 0 : 1).Set("cart_finished", finish ? 1 : 0);
                records.Add(InstanceEntities.StateMachineUpdate(id, BetrayalWire.CartStateMachine, state));
            }
            if (!finish)
            {
                records.Add(InstanceProtocol.Orientation(id, (float)Math.Atan2(b.X - a.X, a.Y - b.Y)));
                records.Add(InstanceProtocol.MoveTo(id, b.X, b.Y, (float)Math.Max(.05, b.At - seconds), InstanceProtocol.FollowTerrain));
            }
            // Retain the shared create and wake, never a time-relative MoveTo. A
            // joining viewer gets its own position without restarting a peer's leg.
            viewers ??= join ? [player] : Clients(player);
            string log = $"Betrayal cart 0x{id:x} leg {leg}";
            foreach (var viewer in viewers)
                if (!viewer.Frames.WaitingFirstFrame(viewer))
                    foreach (var packet in records)
                        player.Area.Delta.Add(id, packet, log, only: viewer);
            if (!join) live.CartLegs[i] = leg;
        }
        return false;
    }
}
