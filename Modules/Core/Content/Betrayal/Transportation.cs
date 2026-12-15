using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // The carts face away from the tail of the captured formation. Extend that line over
    // reachable ground in short pathfinder searches. Speed and escape distance are estimates.
    const double CartSpeed = 7;

    static BetrayalRun.Stop[]? Route(AreaLayout layout, BetrayalPlan.Plan plan)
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
        return elapsed < 15 ? null : [.. tracks];
    }

    // 0x0250/0x0251 drive the Transportation caravan HUD as IEEE-754 floats (0x140386860 / 0x140386bb0):
    // 0..1 shows progress, -1 displays the red escape banner and fades out, >1 hides cleanly on victory.
    static async Task SyncTransportHud(Player player, float progress, float speed, Player? only = null)
    {
        byte[] p250 = InstanceBetrayal.State250(BitConverter.SingleToUInt32Bits(progress));
        byte[] p251 = InstanceBetrayal.State251(BitConverter.SingleToUInt32Bits(speed));
        string log250 = $"0x0250 Transportation caravan progress {progress:F2}";
        string log251 = $"0x0251 Transportation caravan speed {speed:F3}";
        if (only is not null)
        {
            await Send(only, p250, log250);
            await Send(only, p251, log251);
        }
        else
        {
            await Broadcast(player, p250, log250);
            await Broadcast(player, p251, log251);
        }
    }

    static async Task StartCarts(Player player, BetrayalRun run)
    {
        var plan = run.Plan;
        double now = AreaTime(player);
        if (Route(player.Layout, plan) is { } path) run.FollowPath(path, now);
        else
        {
            // A shorter straight route moves the formation together. Its rounded
            // trajectory must be clear for every cart, including the endpoints.
            bool Floor(int x, int y) => (uint)x < player.Layout.GridW && (uint)y < player.Layout.GridH
                && player.Layout.WalkableFor(x, y, 0);
            if ((plan.CartOffset ?? BetrayalPlan.FindCartRoute(plan.Carts, plan.Angle, Floor)) is not { } offset
                || !run.BeginTransport(offset)) return;
        }
        if (run.TransportState(now) is { Travel: var route, Fraction: var frac })
        {
            float speed = (float)(1.0 / Math.Max(0.05, route.Seconds));
            await SyncTransportHud(player, (float)frac, speed);
            Console.WriteLine($"[betrayal] Transportation: {route.Stops?.Length ?? 2} points, escape in {route.Seconds:F1}s");
        }
    }

    readonly record struct Leg(int Index, (int X, int Y) From, (int X, int Y) To, double Seconds, double Duration)
    {
        public (int X, int Y) Position
        {
            get
            {
                double t = Math.Clamp(Seconds / Duration, 0, 1);
                return (From.X + (int)Math.Round((To.X - From.X) * t), From.Y + (int)Math.Round((To.Y - From.Y) * t));
            }
        }
    }

    static Leg CartLeg(BetrayalPlan.Plan plan, (BetrayalRun.CartTravel Travel, double Fraction) state, int index)
    {
        var route = state.Travel;
        double elapsed = state.Fraction * route.Seconds;
        if (route.Stops is not { Length: > 3 } stops)
        {
            var cell = plan.Carts[index];
            return new(1, cell, (cell.X + route.Offset.X, cell.Y + route.Offset.Y), elapsed, route.Seconds);
        }
        double seconds = elapsed + stops[2 - index].At;
        int leg = 3 - index;
        while (leg + 1 < stops.Length && stops[leg].At <= seconds) leg++;
        var a = stops[leg - 1];
        var b = stops[leg];
        return new(leg, (a.X, a.Y), (b.X, b.Y), seconds - a.At, b.At - a.At);
    }

    static void ShowCarts(Player player, Live live)
    {
        // PlayerEntered can precede AreaObjectRecords.Join. The client's create phase
        // is last, so calculate the remaining leg only after its first frame ends.
        var instance = player.Instance;
        player.Frames.AfterFirstFrame(player, () =>
        {
            if (Current(player) && ReferenceEquals(player.Instance, instance) && !instance.ContentState.ContainsKey(FailedKey))
            {
                double now = AreaTime(player);
                if (live.Caravans != null)
                    foreach (var lane in live.Caravans) ShowCaravan(player, lane, now);
                else MoveCarts(player, live, now, join: true);
            }
        });
    }

    static bool MoveCarts(Player player, Live live, double now, bool join = false)
    {
        var run = live.Run;
        if (run.TransportState(now) is not { } motion || run.Carts.Count != 3) return false;
        bool finish = motion.Travel.StoppedAt.HasValue;
        if (!finish && motion.Fraction >= 1) return true;
        live.CartLegs ??= new int[3];
        List<Player>? viewers = null;
        for (int i = 0; i < run.Carts.Count; i++)
        {
            uint id = run.Carts[i];
            var leg = CartLeg(run.Plan, motion, i);
            if (!join && !finish && live.CartLegs[i] == leg.Index) continue;
            var records = new List<byte[]>();
            if (join || finish || live.CartLegs[i] == 0)
            {
                var (x, y) = leg.Position;
                records.Add(InstanceProtocol.Teleport(id, x, y, worldZ: InstanceProtocol.FollowTerrainZ));
                // BetrayalEscortCartBase.ot maps movement 0/1 to idle_01/run_01.
                var state = BetrayalWire.CartStates.Set("movement", finish ? 0 : 1).Set("cart_finished", finish ? 1 : 0);
                records.Add(InstanceEntities.StateMachineUpdate(id, BetrayalWire.CartStateMachine, state));
            }
            // A returning viewer never saw the leg that set the stopped cart's facing.
            records.Add(InstanceProtocol.Orientation(id, (float)Math.Atan2(leg.To.X - leg.From.X, leg.From.Y - leg.To.Y)));
            if (!finish)
                records.Add(InstanceProtocol.MoveTo(id, leg.To.X, leg.To.Y, (float)Math.Max(.05, leg.Duration - leg.Seconds), InstanceProtocol.FollowTerrain));
            // Retain the shared create and wake, never a time-relative MoveTo. A
            // joining viewer gets its own position without restarting a peer's leg.
            viewers ??= join ? [player] : Clients(player);
            string log = $"Betrayal cart 0x{id:x} leg {leg.Index}";
            foreach (var viewer in viewers)
                if (!viewer.Frames.WaitingFirstFrame(viewer))
                    foreach (var packet in records)
                        player.Area.Delta.Add(id, packet, log, only: viewer);
            if (!join) live.CartLegs[i] = leg.Index;
        }
        return false;
    }
}
