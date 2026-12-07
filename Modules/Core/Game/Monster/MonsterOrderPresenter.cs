using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>Turns movement intents into the records an AI pass sends. The presenter is the only place that knows
    /// lockstep placement, sequence selection, and packet flags; the planner will hand it intents in a later slice.</summary>
    static class MonsterOrderPresenter
    {
        public static List<(uint Id, SpawnedMonster M, int Action, Func<byte[]?> Packet, string? Log)> Orders(
            Player player, MonsterAiPlan plan, IReadOnlyList<MonsterOrderIntent> intents)
        {
            var orders = new List<(uint Id, SpawnedMonster M, int Action, Func<byte[]?> Packet, string? Log)>(intents.Count);
            const ushort Move = 0x2909;
            for (int i = 0; i < intents.Count; i++)
            {
                var intent = intents[i];
                var (id, m, action) = (intent.Id, intent.Monster, intent.Action);
                var (from, to) = (intent.From, intent.To);
                switch (intent.Kind)
                {
                    case MonsterOrderKind.Move:
                        string? why = intent.Why;
                        orders.Add((id, m, action, () => PlanMoveAtGate(player, plan, id, m, action, from, to, why!),
                            ServerTrace.Ai || why == "gives up" ? $"0x01ab monster 0x{id:x} {why}: move from {from} to {to}" : null));
                        break;
                    case MonsterOrderKind.Chase:
                        orders.Add((id, m, action, () => ChaseAtGate(player, plan, id, m, action, from, to),
                            ServerTrace.Ai ? $"0x01ab monster 0x{id:x} chases the player from {from} to {to}" : null));
                        break;
                    case MonsterOrderKind.Leg:
                        orders.Add((id, m, action, () =>
                            {
                                var aim = to;
                                bool noWay = false;
                                if (LockstepOrderFrom(player, plan, id, m, action, from, at =>
                                {
                                    var (here, leg, attack) = PlaceLockstepLeg(player, m, action, at);
                                    (aim, noWay) = (leg, attack);
                                    return here;
                                }) is not { } start) return null;
                                if (noWay)
                                {
                                    if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) leg finds no way from {start}: attack order at the player {aim}");
                                    return InstanceProtocol.ActionStarted(id, start.X, start.Y, aim.X, aim.Y, m.Attack!.SkillId, m.NextSequence(), 0, targetObjectId: player.Id);
                                }
                                return InstanceProtocol.ActionStarted(id, start.X, start.Y, aim.X, aim.Y, Move, NextMonsterMoveSequence(player, m), player.MonsterOrderFlags);
                            },
                            ServerTrace.Ai ? $"0x01ab monster 0x{id:x} chases a leg from {from} to {to}" : null));
                        break;
                    case MonsterOrderKind.MoveLeg:
                        orders.Add((id, m, action, () =>
                            {
                                var aim = to;
                                bool taken = true;
                                if (LockstepOrderFrom(player, plan, id, m, action, from, at =>
                                {
                                    var (here, leg, take) = PlaceLockstepMoveLeg(m, to, at);
                                    (aim, taken) = (leg, take);
                                    return here;
                                }) is not { } start) return null;
                                if (!taken)
                                {
                                    if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) Move to {aim} within 2 cells of {start}: not sent, its walk goes on");
                                    return null;
                                }
                                return InstanceProtocol.ActionStarted(id, start.X, start.Y, aim.X, aim.Y, Move, NextMonsterMoveSequence(player, m), player.MonsterOrderFlags);
                            },
                            ServerTrace.Ai ? $"0x01ab monster 0x{id:x} chases from {from} to {to}" : null));
                        break;
                }
            }
            return orders;
        }
    }
}
