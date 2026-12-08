using GameServer.Core.Protocol.Instance;
using static Game;

internal static class BloodChieftainThrow
{
    const int Throw = 10090, Bomb = 9770;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 382 && effect == Throw;

    internal static MonsterAttack? Build(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(player);
        if (catalog.MonsterProjectile(Bomb, includeWeaponAttacks: true) is not { } shot) return null;
        var payload = BossKits.AttackFor(player, variety, level, Bomb, 0x4000);
        return payload with
        {
            Effect = Throw, Ranged = true, Range = 55, Seconds = catalog.CastTimeMs(Throw) / 1000d,
            Projectile = shot with { Lobbed = true, Variation = 0, MinimumRange = 0, SpreadRadius = 0, AreaRadius = 15 },
            Release = new("throw_monkey_01", 1.06395 / 1.87, new ContactPoint(8.61849f, -154.168f, -69.3236f), false),
            Use = new(MonsterSkillShape.TargetDebuff, 0, 0, GolemData.Skill(catalog, Throw, level).Stats),
        };
    }

    static KeyValuePair<uint, SpawnedMonster> Monkey(Player player, SpawnedMonster caster, double now)
    {
        var from = caster.Walk.Position(now);
        return player.Area.Monsters.Where(pair => pair.Value.Variety?.Row is 369 or 372 or 373 or 374
                && MonsterPresent(player, pair.Key, pair.Value))
            .Select(pair => (Pair: pair, Distance: Dist(from, pair.Value.Walk.Position(now))))
            .Where(candidate => candidate.Distance <= 14)
            .OrderBy(candidate => candidate.Distance).Select(candidate => candidate.Pair).FirstOrDefault();
    }

    internal static bool CanUse(Player player, SpawnedMonster caster, double now) =>
        Monkey(player, caster, now).Key != 0;

    internal static async Task Play(Player player, uint id, SpawnedMonster caster, int action, MonsterAttack attack)
    {
        if (attack.Projectile is not { } shot || attack.Release is not { } release) return;
        ushort sequence = 0;
        double grab = 0, face = 0, contact = 0;
        KeyValuePair<uint, SpawnedMonster> monkey = default;
        if (!await SendMonsterAction(player, id, caster, action, () =>
        {
            double now = AreaTime(player);
            monkey = Monkey(player, caster, now);
            if (monkey.Value is not { } target
                || MonsterSwingOrderLocked(player, caster, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            var at = target.Walk.Position(order.StartedAt);
            sequence = order.Sequence;
            grab = order.StartedAt + order.Seconds * (.026666 / 1.87);
            face = order.StartedAt + order.Seconds * (.702549 / 1.87);
            contact = order.StartedAt + order.Seconds * release.Fraction;
            return InstanceProtocol.ActionStarted(id, order.From.X, order.From.Y, at.X, at.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: monkey.Key);
        })) return;
        if (!await WaitMonsterActionTime(player, id, caster, action, grab)
            || !MonsterPresent(player, monkey.Key, monkey.Value)
            || !await WaitMonsterActionTime(player, id, caster, action, face)) return;
        var aim = player.Walk.Position(face);
        if (!await WaitMonsterActionTime(player, id, caster, action, contact)) return;
        LaunchMonsterProjectile(player, id, caster, attack with { Effect = Bomb, Use = null }, shot, action,
            orderedAim: aim, releaseAt: contact, sequence: sequence);
    }
}
