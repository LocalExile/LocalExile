using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int PyroSuicide = 2204;

    internal static bool IsIncineratorExplosion(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 1674 && effect == PyroSuicide;

    internal static MonsterAttack IncineratorExplosionAttack(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, PyroSuicide, level).Stats;
        var attack = BossKits.AttackFor(player, variety, level, PyroSuicide, 0x4000);
        return attack with
        {
            Effect = PyroSuicide, Spell = true, Secondary = true, Projectile = null, AreaAtSelf = true,
            Seconds = catalog.CastTimeMs(PyroSuicide) / 1000d, Range = 15, AreaRadius = 15,
            Damage = DamagePacket.Of(DamageType.Fire, stats.GetValueOrDefault(Stat.SecondaryMinimumBaseFireDamage),
                stats.GetValueOrDefault(Stat.SecondaryMaximumBaseFireDamage)),
            Use = new(MonsterSkillShape.TargetDebuff, 0, 0, stats),
        };
    }

    internal static async Task PlayIncineratorExplosion(Player player, uint id, SpawnedMonster source, int action,
        MonsterAttack attack)
    {
        var area = player.Area;
        double contact = 0;
        ushort sequence = 0;
        if (!await SendMonsterAction(player, id, source, action, () =>
        {
            if (MonsterSwingOrderLocked(player, source, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            sequence = order.Sequence;
            contact = order.StartedAt + order.Seconds;
            return InstanceProtocol.ActionStarted(id, order.From.X, order.From.Y, order.From.X, order.From.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        })) return;
        if (!await WaitMonsterActionTime(player, id, source, action, contact)) return;

        (int X, int Y) at = default;
        double radius = attack.AreaRadius * source.Effects.AreaScaleFactor;
        MonsterHitOutcome? primary = null;
        if (!await SendMonsterAction(player, id, source, action, () =>
        {
            double now = AreaTime(player);
            at = source.Walk.Position(now);
            primary = AreaHitLocked(player, id, source, attack, at, radius, sequence);
            source.Life = 0;
            source.Dead = true;
            source.Aggro = false;
            source.ActionGeneration++;
            source.Walk.Teleport(at.X, at.Y, now);
            CleanupDeadMonsterLocked(area, id, source);
            CollectVaalSoulAtDeathLocked(player, source);
            byte[] hit = primary?.HitPacket ?? [];
            return [.. hit, .. InstanceProtocol.ActionEnded(id),
                .. InstanceEntities.StatsUpdate(id, [(Stat.HideMiniLifeBar, 1)]), .. InstanceProtocol.LifeUpdate(id, 0)];
        }, "Undying Incinerator detonates")) return;
        if (primary is not null) await PresentMonsterHit(player, id, primary);
        foreach (var member in player.Instance.PlayersExcept(player.Id).ToArray())
            await ArenaHazards.Hit(member, id, source, attack, position => Dist(position, at) <= radius,
                () => CurrentGameWork && ReferenceEquals(member.Area, area));
        if (ReferenceEquals(player.Area, area))
            await MonsterKilled(player, id, source, byHit: false);
    }
}
