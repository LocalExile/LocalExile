using GameServer.Core.Protocol.Instance;
using static Game;

internal static class JeineiCloneArrows
{
    internal const int Blink = 4634;
    const int Mirror = 4639;
    internal const int Trap = 4640;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 4585 && effect is Blink or Mirror or Trap;

    internal static bool IsTrap(MonsterCatalog.Variety? variety, int? effect) =>
        effect == Trap && Handles(variety, effect);

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, int action, MonsterAttack attack)
    {
        if (attack.Effect is not int effect) return;
        (int X, int Y) from = default, aim = default;
        double contact = 0;
        bool sent = await SendMonsterAction(player, id, boss, action, () =>
        {
            double now = AreaTime(player);
            if (MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            from = order.From;
            aim = player.Layout.WalkableFor(order.Player.X, order.Player.Y, 0) && !player.Barrier.Contains(order.Player)
                ? order.Player : player.Layout.Near(order.Player);
            contact = order.StartedAt + order.Seconds * (CustomAnimationContact(player, boss, attack, order.Sequence)
                ?? StanceContact(player, boss, attack, order.Sequence) ?? .6);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y,
                attack.SkillId, order.Sequence, player.MonsterOrderFlags);
        });
        if (!sent || !await WaitMonsterActionTime(player, id, boss, action, contact)) return;
        if (effect == Blink)
        {
            sent = await SendMonsterAction(player, id, boss, action, () =>
            {
                if (!player.Layout.WalkableFor(aim.X, aim.Y, 0) || player.Barrier.Contains(aim)) return null;
                boss.Walk.Teleport(aim.X, aim.Y, AreaTime(player));
                return InstanceProtocol.Teleport(id, aim.X, aim.Y, worldZ: InstanceProtocol.FollowTerrainZ);
            });
            if (!sent) return;
        }
        await Summon(player, id, boss, effect, effect == Blink ? from : aim);
    }

    internal static async Task Summon(Player player, uint id, SpawnedMonster boss, int effect, (int X, int Y) position)
    {
        if (!Handles(boss.Variety, effect)) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, boss.Level).Stats;
        if (stats.GetValueOrDefault(Stat.AlternateMinion) != 5) return;
        int count = stats.GetValueOrDefault(Stat.NumberOfMonstersToSummon);
        int duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (count <= 0 || duration <= 0) return;
        var clone = new SkillCatalog.MonsterSummonInfo(4587, count, 0, NoRewards: true, 0, 0)
        {
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
            Lifetime = duration / 1000d,
            Limit = stats.GetValueOrDefault(Stat.Of("base_number_of_clones_allowed")),
        };
        await MonsterSummon(player, id, boss, clone, position);
    }
}
