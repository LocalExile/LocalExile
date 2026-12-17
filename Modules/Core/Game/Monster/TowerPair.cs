using GameServer.Core.Protocol.Instance;
using static Game;

internal static class TowerPair
{
    internal const string Area = "MapWorldsTower";
    internal const int Bazur = 5484, Liantra = 5489;
    const int Empower = 6691;
    const ushort EmpowerBeam = 47;

    sealed record Link(uint CasterId, SpawnedMonster Caster, uint TargetId, SpawnedMonster Target,
        uint BeamId, double Until);
    static readonly RuleTable<GameArea, Link> Links = new();

    internal static bool EmpowerSkill(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == Liantra && effect == Empower;

    internal static bool EmpoweredSkill(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == Bazur && effect is 493 or 6368 or 6369 or 6712;

    internal static bool Allows(Player player, SpawnedMonster monster, int? effect, double now)
    {
        if (EmpowerSkill(monster.Variety, effect))
            return player.Layout.Id == Area && Partner(player, monster, now).Value is { } bazur
                && !Empowered(player, bazur, now);
        if (monster.Variety?.Row != Bazur) return true;
        if (EmpoweredSkill(monster.Variety, effect)) return Empowered(player, monster, now);
        return effect is not (492 or 6367 or 6710) || !Empowered(player, monster, now);
    }

    static bool Empowered(Player player, SpawnedMonster bazur, double now) =>
        Links.TryGetValue(player.Area, out var link) && ReferenceEquals(link.Target, bazur) && Active(player, link, now);

    static bool Active(Player player, Link link, double now) =>
        now < link.Until && MonsterPresent(player, link.CasterId, link.Caster)
            && MonsterPresent(player, link.TargetId, link.Target);

    static KeyValuePair<uint, SpawnedMonster> Partner(Player player, SpawnedMonster caster, double now) =>
        player.Area.Monsters.FirstOrDefault(pair => pair.Value.Variety?.Row == Bazur
            && MonsterPresent(player, pair.Key, pair.Value)
            && Dist(pair.Value.Walk.Position(now), caster.Walk.Position(now)) <= 85);

    internal static async Task Play(Player player, uint id, SpawnedMonster caster, int action,
        MonsterAttack attack, double duration)
    {
        var area = player.Area;
        KeyValuePair<uint, SpawnedMonster> partner = default;
        double contact = 0;
        if (!await SendMonsterAction(player, id, caster, action, () =>
        {
            double now = AreaTime(player);
            partner = Partner(player, caster, now);
            if (partner.Value is not { } bazur || Empowered(player, bazur, now)
                || MonsterSwingOrderLocked(player, caster, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            var at = bazur.Walk.Position(order.StartedAt);
            contact = order.StartedAt + order.Seconds * (CustomAnimationContact(player, caster, attack, order.Sequence)
                ?? StanceContact(player, caster, attack, order.Sequence) ?? .6);
            return InstanceProtocol.ActionStarted(id, order.From.X, order.From.Y, at.X, at.Y,
                attack.SkillId, order.Sequence, player.MonsterOrderFlags, targetObjectId: partner.Key);
        })) return;
        if (!await WaitMonsterActionTime(player, id, caster, action, contact)) return;

        var target = partner.Value;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, caster, action)
            && MonsterPresent(player, partner.Key, target);
        if (!Current()) return;
        double now = AreaTime(player);
        var from = caster.Walk.Position(now);
        var to = target.Walk.Position(now);
        uint beamId = player.TakeObjectId();
        var beam = new BeamEffectObject(from.X, from.Y, id, to.X * BeamEffectObject.WorldPerCell,
            to.Y * BeamEffectObject.WorldPerCell, partner.Key, EmpowerBeam);
        var link = new Link(id, caster, partner.Key, target, beamId, now + duration);
        if (!await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(beamId,
            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), "Liantra empowers Bazur",
            still: Current, awaitBirth: false)) return;
        if (Current() && !Links.TryGetValue(area, out _))
            Links.AddOrUpdate(area, link);
        else
            ArenaHazards.RetireObjects(area, [beamId]);
    }

    internal static void CleanupOnUnload()
    {
        foreach (var (area, link) in Links)
            ArenaHazards.RetireObjects(area, [link.BeamId]);
    }

    internal static async Task Tick(Player player)
    {
        if (!IsMonsterRunner(player) || !Links.TryGetValue(player.Area, out var link)
            || Active(player, link, AreaTime(player))) return;
        Links.Remove(player.Area);
        await SendWorldRemoval(player, link.BeamId, null);
    }
}
