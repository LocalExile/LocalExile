using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal static bool TowerWallHook(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == TowerPair.Bazur && effect is 6367 or 6368;

    internal static async Task PlayTowerWallHook(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack)
    {
        (int X, int Y) from = default, aim = default;
        double contact = 0;
        ushort sequence = 0;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            double now = AreaTime(player);
            if (!TowerPair.Allows(player, boss, attack.Effect, now)
                || MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            (from, aim, sequence) = (order.From, order.Player, order.Sequence);
            contact = order.StartedAt + order.Seconds * (CustomAnimationContact(player, boss, attack, sequence)
                ?? StanceContact(player, boss, attack, sequence) ?? .4);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        })) return;
        if (!await WaitMonsterActionTime(player, id, boss, action, contact)) return;
        var direction = GroundSlamWave.Direction(from, aim);
        double length = Dist(from, aim);
        bool Caught((int X, int Y) at)
        {
            double x = at.X - from.X, y = at.Y - from.Y;
            double along = x * direction.X + y * direction.Y;
            double side = Math.Abs(-x * direction.Y + y * direction.X);
            return (Dist(at, aim) <= 9 || along >= 6 && along <= length + 6 && side <= 6.5)
                && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(from, at, sight, 1));
        }

        var area = player.Area;
        (int X, int Y)? landing = null;
        MonsterHitOutcome? hit = null;
        await SendMonsterAction(player, id, boss, action, () =>
        {
            double now = AreaTime(player);
            if (player.Paused || player.PlayerLife == 0 || InGracePeriod(player)) return null;
            var at = player.Walk.Position(now);
            if (!Caught(at)) return null;
            var source = boss.Walk.Position(now);
            hit = CommitMonsterHitLocked(player, id, boss, attack, now, at, source, checkRange: false, sequence: sequence);
            if (hit is { Blocked: false } && player.PlayerLife > 0 && Dist(at, source) > 7)
            {
                var stop = CampaignBossHelpers.RingSpot(player, source, Math.Atan2(at.Y - source.Y, at.X - source.X), 7);
                var reached = at;
                foreach (var step in ClientPathfinder.Line(at, stop).Skip(1))
                {
                    if (!player.Layout.WalkableFor(step.X, step.Y, 0) || player.Barrier.Contains(step)) break;
                    reached = step;
                }
                if (reached != at) landing = reached;
            }
            return hit?.HitPacket;
        });
        if (hit is not null) await PresentMonsterHit(player, id, hit);
        if (landing is { } destination)
            await CommitTravelLanding(player, destination, () => ReferenceEquals(player.Area, area)
                && MonsterActionCurrent(player, id, boss, action) && !InGracePeriod(player)
                && Caught(player.Walk.Position(AreaTime(player))));
    }
}
