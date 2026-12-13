using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string CartObject = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalEscortCart_Safehouse";
    const string TriggerObject = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalEscortCart_Trigger";
    const string GoalObject = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalEscortGoal";

    internal sealed record Wagon(uint Id, (int X, int Y) From, double Duration);
    internal sealed record Caravan((int X, int Y) Trigger, (int X, int Y) Goal, uint Portal, Wagon[] Carts)
    {
        public double? Started { get; set; }
        public int Arrived { get; set; }
        public int Removed { get; set; }
        public double? Closed { get; set; }
    }

    // Each placed canyon or exit has its own non-serialised trigger, three carts and one goal.
    // The trigger radius and speed use the field estimates. The safehouse type has no
    // cart_finished control zone. These departures do not decide the leader fight.
    static async Task PlaceCaravans(Player player, Live leader)
    {
        if (player.Layout.Level is not { } level) return;
        List<Caravan> lanes = [];
        foreach (var room in level.RoomObjects.Where(o => o.SourceRoom != null && o.Type is CartObject or TriggerObject or GoalObject)
                     .GroupBy(o => o.SourceRoom))
        {
            var carts = room.Where(o => o.Type == CartObject).ToArray();
            if (carts.Length == 0 || room.FirstOrDefault(o => o.Type == TriggerObject) is not { } trigger
                || room.FirstOrDefault(o => o.Type == GoalObject) is not { } goal) continue;
            uint portal = player.Instance.World.TakeObjectId();
            var gate = new QuestObject(goal.X, goal.Y, ["Positioned", "BaseEvents", "Animated", "Transitionable"], goal.Rotation);
            await SendWorldCreate(player, portal, () => BetrayalWire.Create(portal, GoalObject, gate.Blob()),
                $"0x02bb safehouse goal 0x{portal:x}", wake: false, awaitBirth: false);
            List<Wagon> wagons = [];
            foreach (var cart in carts)
            {
                uint id = player.Instance.World.TakeObjectId();
                var at = (cart.X, cart.Y);
                var body = BetrayalWire.SafehouseCartBody(at, cart.Rotation);
                await SendWorldCreate(player, id, () => BetrayalWire.Create(id, CartObject, body),
                    $"0x02bb safehouse cart 0x{id:x}", wake: false, awaitBirth: false);
                wagons.Add(new(id, at, Distance(at, (goal.X, goal.Y)) / CartSpeed));
            }
            lanes.Add(new((trigger.X, trigger.Y), (goal.X, goal.Y), portal, [.. wagons.OrderBy(c => c.Duration)]));
        }
        if (lanes.Count != 0) leader.Caravans = [.. lanes];
    }

    // A late viewer receives only the remaining leg after the shared birth and wake.
    // The one-shot run_in_01 must also start at the goal, never at the birth position.
    static void ShowCaravan(Player viewer, Caravan lane, double now)
    {
        if (lane.Started is not double start || viewer.Frames.WaitingFirstFrame(viewer)) return;
        for (int i = lane.Removed; i < lane.Carts.Length; ++i)
        {
            var cart = lane.Carts[i];
            var leg = new Leg(1, cart.From, lane.Goal, now - start, cart.Duration);
            var at = leg.Position;
            void Send(byte[] bytes) => viewer.Area.Delta.Add(cart.Id, bytes, "safehouse cart", only: viewer);
            Send(InstanceProtocol.Teleport(cart.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ));
            if (i < lane.Arrived) Send(InstanceEntities.TransitionableUpdate(cart.Id, 4, 2));
            else Send(InstanceProtocol.MoveTo(cart.Id, lane.Goal.X, lane.Goal.Y, (float)Math.Max(.05, leg.Duration - leg.Seconds), InstanceProtocol.FollowTerrain));
        }
    }

    static bool AtTrigger(List<Player> viewers, Caravan lane, double now)
    {
        foreach (var p in viewers)
            if (p.PlayerLife > 0 && Distance(p.Walk.Position(now), lane.Trigger) <= StartDistance) return true;
        return false;
    }

    static async Task<bool> AdvanceCaravans(Player player, Live leader, List<Player> viewers, double now, bool clear)
    {
        if (leader.Caravans is not { } lanes) return false;
        bool changed = false;
        foreach (var lane in lanes)
        {
            if (lane.Started == null && !clear)
            {
                if (!AtTrigger(viewers, lane, now)) continue;
                lane.Started = now;
                changed = true;
                await SendWorldRecord(player, lane.Portal, InstanceProtocol.EnterWakeZone(lane.Portal), "wake safehouse goal");
                await SendWorldRecord(player, lane.Portal, InstanceEntities.TransitionableUpdate(lane.Portal, 3, 2), "open safehouse goal");
                foreach (var cart in lane.Carts)
                {
                    await SendWorldRecord(player, cart.Id, InstanceProtocol.EnterWakeZone(cart.Id), "wake safehouse cart");
                    await SendWorldRecord(player, cart.Id, InstanceEntities.StateMachineUpdate(cart.Id, 5,
                        BetrayalWire.SafehouseCartStates.Set("movement", 1)), "run safehouse cart");
                }
                foreach (var viewer in viewers) ShowCaravan(viewer, lane, now);
            }

            double elapsed = now - lane.Started.GetValueOrDefault();
            while (!clear && lane.Arrived < lane.Carts.Length && elapsed >= lane.Carts[lane.Arrived].Duration)
            {
                var cart = lane.Carts[lane.Arrived++];
                foreach (var viewer in viewers)
                    if (!viewer.Frames.WaitingFirstFrame(viewer))
                        viewer.Area.Delta.Add(cart.Id, InstanceEntities.TransitionableUpdate(cart.Id, 4, 2), "cart run_in_01", only: viewer);
                changed = true;
            }
            // CatarinaCart/rig.amd run_in_01 ends with Delete() at 1500ms.
            while (lane.Removed < lane.Carts.Length && (clear || elapsed >= lane.Carts[lane.Removed].Duration + 1.5))
            {
                await SendWorldRemoval(player, lane.Carts[lane.Removed++].Id, "safehouse cart gone");
                changed = true;
            }
            if (lane.Removed < lane.Carts.Length) continue;
            if (lane.Closed == null && !clear)
            {
                lane.Closed = now;
                await SendWorldRecord(player, lane.Portal, InstanceEntities.TransitionableUpdate(lane.Portal, 3, 4), "close safehouse goal");
                changed = true;
            }
            if (!clear && now < lane.Closed + .266) continue; // EscortGoal/rig.amd townportal_off
            await SendWorldRemoval(player, lane.Portal, "safehouse goal gone");
            leader.Caravans = leader.Caravans!.Length == 1 ? null : [.. leader.Caravans.Where(l => l != lane)];
            changed = true;
        }
        return changed;
    }
}
