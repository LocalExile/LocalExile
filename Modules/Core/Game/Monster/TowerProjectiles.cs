using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly double[] TowerBarrageReleases =
        [.837, 1.342, 1.847, 2.347, 2.858, 3.342, 3.868, 4.342, 4.842, 5.363, 5.874, 6.353, 6.842, 7.347, 7.837, 8.347];
    static readonly double[] TowerLevitationReleases = [4.73, 5.17, 5.60];
    static readonly int[] TowerProjectileLanes = [0, -1, 1, -2, 2];

    internal static bool TowerProjectiles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == TowerPair.Liantra && effect is 6673 or 6715;

    internal static async Task PlayTowerProjectiles(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack, double baseCast)
    {
        if (baseCast <= 0 || attack.Projectile is not { } shot) return;
        (int X, int Y) from = default, aim = default;
        double start = 0, seconds = 0;
        ushort sequence = 0;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            if (MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            (from, aim, sequence) = (order.From, order.Player, order.Sequence);
            (start, seconds) = (order.StartedAt, order.Seconds);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        })) return;

        double bearing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double reach = Math.Min(attack.Range, Dist(from, aim) + 6);
        var releases = attack.Effect == 6715 ? TowerBarrageReleases : TowerLevitationReleases;
        var payload = attack with { Use = null, Projectile = shot with { Count = 1 } };
        for (int i = 0; i < releases.Length; i++)
        {
            double angle = bearing + TowerProjectileLanes[i % TowerProjectileLanes.Length] * .24;
            var target = CampaignBossHelpers.WalkableNear(player, (from.X + (int)Math.Round(Math.Cos(angle) * reach),
                from.Y + (int)Math.Round(Math.Sin(angle) * reach)));
            double release = start + releases[i] * seconds / baseCast;
            using var frame = ProjectileMutation(player);
            if (!MonsterActionCurrent(player, id, boss, action)) return;
            LaunchMonsterProjectile(player, id, boss, payload, payload.Projectile!, action,
                target, release, sequence, releasedFrom: from);
        }
    }
}
