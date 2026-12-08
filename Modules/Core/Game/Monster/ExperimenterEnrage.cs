using GameServer.Core.Protocol.Instance;
using static Game;

internal static class ExperimenterEnrage
{
    const int Enrage = 9669;
    const string TargetState = "generic1";
    const double Reach = 45;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 1387 && effect == Enrage;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(player);
        return BossKits.AttackFor(player, variety, level, Enrage, 0x4000) with
        {
            Effect = Enrage, Spell = true, Ranged = true, Range = Reach,
            Seconds = catalog.CastTimeMs(Enrage) / 1000d,
            Use = new(MonsterSkillShape.TargetDebuff, 0, 0, GolemData.Skill(catalog, Enrage, level).Stats),
        };
    }

    static bool Eligible(Player player, uint id, SpawnedMonster target) =>
        target.Hostile && target.Variety?.Row is 1467 or 1481 or 1485 or 1488
        && target.States is { } states && states.TryGet(TargetState, out int value) && value == 0
        && MonsterPresent(player, id, target);

    static KeyValuePair<uint, SpawnedMonster> FindTarget(Player player, SpawnedMonster caster, double now)
    {
        var source = caster.Walk.Position(now);
        return player.Area.Monsters.Where(pair => Eligible(player, pair.Key, pair.Value))
            .Select(pair => (Pair: pair, Distance: Dist(source, pair.Value.Walk.Position(now))))
            .Where(candidate => candidate.Distance <= Reach)
            .OrderBy(candidate => candidate.Distance).ThenBy(candidate => candidate.Pair.Key)
            .Select(candidate => candidate.Pair).FirstOrDefault();
    }

    internal static bool CanUse(Player player, SpawnedMonster caster, double now) =>
        FindTarget(player, caster, now).Key != 0;

    internal static async Task Play(Player player, uint id, SpawnedMonster caster, int action, MonsterAttack attack)
    {
        KeyValuePair<uint, SpawnedMonster> selected = default;
        double contact = 0;
        if (!await SendMonsterAction(player, id, caster, action, () =>
        {
            double now = AreaTime(player);
            selected = FindTarget(player, caster, now);
            if (selected.Value is not { } target
                || MonsterSwingOrderLocked(player, caster, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            var at = target.Walk.Position(order.StartedAt);
            contact = order.StartedAt + order.Seconds * (StanceContact(player, caster, attack, order.Sequence) ?? .65);
            return InstanceProtocol.ActionStarted(id, order.From.X, order.From.Y, at.X, at.Y,
                attack.SkillId, order.Sequence, player.MonsterOrderFlags, targetObjectId: selected.Key);
        })) return;
        if (!await WaitMonsterActionTime(player, id, caster, action, contact)) return;
        await SendMonsterAction(player, id, caster, action, () =>
        {
            var target = selected.Value;
            return Eligible(player, selected.Key, target)
                && MonsterStateMachine.TrySet(player, selected.Key, target, TargetState, 1, out var packet) ? packet : null;
        }, recordId: selected.Key);
    }
}
