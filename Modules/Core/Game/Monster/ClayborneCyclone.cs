using GameServer.Core.Protocol.Instance;
using static Game;

internal static class ClayborneCyclone
{
    internal const int Begin = 11701, Spin = 11702;
    internal const int IceSpin = 2562;
    internal const double LoopSeconds = 2;
    static readonly IReadOnlyDictionary<uint, int> IceChill = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 };

    internal static bool IsIceSpin(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 1364 && effect == IceSpin;
    // The contact events in BrutalPirateLord.ao's cyclone_01a view.
    internal static ReadOnlySpan<double> ContactOffsets => [0.2, 0.6, 1.0, 1.4, 1.8];

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8750 && effect is Begin or Spin;

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, int action, MonsterAttack begin)
    {
        if (boss.Kit.FirstOrDefault(entry => entry.Effect == Spin && entry.ContinuationOnly)?.Attack is not { } spin)
            return;

        if (await Windup(player, id, boss, action, begin))
            await PlaySpin(player, id, boss, action, spin, LoopSeconds, channelled: true);
    }

    static async Task<bool> Windup(Player player, uint id, SpawnedMonster boss, int action, MonsterAttack begin)
    {
        double windupEnds = 0;
        return await SendMonsterAction(player, id, boss, action, () =>
        {
            if (MonsterSwingOrderLocked(player, boss, begin, action, false, begin.Seconds, AreaTime(player),
                player.NextActionSequence()) is not { } order) return null;
            windupEnds = order.StartedAt + order.Seconds;
            boss.BusyUntil = windupEnds + Math.Max(0.1, player.LockstepActionTail);
            var from = order.From;
            boss.Walk.StopAt(order.StartedAt);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, from.X, from.Y, begin.SkillId,
                order.Sequence, player.MonsterOrderFlags);
        }, "Clayborne begins Cyclone")
            && await WaitMonsterActionTime(player, id, boss, action, windupEnds);
    }

    internal static async Task PlaySpin(Player player, uint id, SpawnedMonster boss, int action, MonsterAttack spin,
        double duration, bool channelled)
    {
        var area = player.Area;
        double startedAt = 0;
        ushort sequence = 0;
        var stats = GolemData.Skill(SkillsFor(player), spin.Effect ?? Spin, boss.Level).Stats;
        var ice = stats.GetValueOrDefault(Stat.CyclonePlacesGroundIce) != 0 ? GroundKindOf("Ice") : null;
        double iceSeconds = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        int iceRadius = stats.GetValueOrDefault(Stat.CycloneIcePathRadius);
        double moveFactor = Math.Max(.01, 1 + stats.GetValueOrDefault(Stat.CycloneMovementSpeedPlusPctFinal) / 100d);
        bool moving = false;
        try
        {
            if (!await SendMonsterAction(player, id, boss, action, () =>
            {
                double now = AreaTime(player);
                if (MonsterSwingOrderLocked(player, boss, spin, action, false, duration, now,
                    player.NextActionSequence()) is not { } order) return null;
                startedAt = order.StartedAt;
                sequence = order.Sequence;
                boss.BusyUntil = startedAt + duration + player.LockstepActionTail;
                boss.ClientActionWalkStop = null;
                boss.Walk.SetSpeed(boss.Walk.Speed * moveFactor, startedAt);
                moving = true;
                var target = order.Player;
                var from = boss.Walk.Order(target.X, target.Y, startedAt);
                return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y,
                    spin.SkillId, sequence, player.MonsterOrderFlags);
            }, "Monster starts Cyclone")) return;

            double endsAt = startedAt + duration;
            var trail = boss.Walk.Position(startedAt);
            if (ice is { } startIce && iceRadius > 0 && iceSeconds > 0)
                await PlaceHostileGround(player, id, startIce, IceChill, trail, iceRadius, iceSeconds);
            foreach (double offset in ContactOffsets.ToArray())
            {
                double contact = startedAt + offset * duration / LoopSeconds;
                if (!await WaitMonsterActionTime(player, id, boss, action, contact)) return;
                var at = boss.Walk.Position(contact);
                if (ice is { } pathIce && iceRadius > 0 && iceSeconds > 0 && at != trail)
                {
                    await PlaceHostileGround(player, id, pathIce, IceChill, at, iceRadius, iceSeconds);
                    trail = at;
                }
                await MonsterAreaHit(player, id, boss, spin, action, at, spin.AreaRadius, sequence);
            }
            if (!await WaitMonsterActionTime(player, id, boss, action, endsAt)) return;
            var end = boss.Walk.Position(endsAt);
            if (ice is { } endIce && iceRadius > 0 && iceSeconds > 0 && end != trail)
                await PlaceHostileGround(player, id, endIce, IceChill, end, iceRadius, iceSeconds);
            await SendMonsterAction(player, id, boss, action, () =>
            {
                boss.Walk.StopAfter(AreaTime(player));
                return channelled
                    ? [.. InstanceProtocol.ChannelFinished(id, sequence), .. InstanceProtocol.ActionEnded(id)]
                    : InstanceProtocol.ActionEnded(id);
            }, "Monster finishes Cyclone");
        }
        finally
        {
            if (moving && ReferenceEquals(player.Area, area))
            {
                using var frame = ProjectileMutation(player);
                if (ReferenceEquals(area.Monsters.GetValueOrDefault(id), boss) && !boss.Dead)
                    boss.Walk.SetSpeed(boss.Walk.Speed / moveFactor, AreaTime(player));
            }
        }
    }
}
