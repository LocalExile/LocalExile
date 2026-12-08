using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal static bool GorulisSlide(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 1612 && effect == 8449;

    internal static async Task PlayGorulisSlide(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack, double groundDuration)
    {
        const double trailRadius = 8.5;
        var kind = GroundKindOf("CausticCloud");
        if (kind is not null)
            kind = kind with
            {
                Art = "Metadata/Effects/Spells/monsters_effects/act7/Ryslatha/burrow/groundeffect_rig.ao",
                UseEffectObject = true, ArtRadius = 0,
            };
        var (min, max) = Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (22, 32);
        int damagePerMinute = (int)Math.Clamp(Math.Round(boss.Mods.Effects.OverTime((min + max) * .42 * 60,
            DamageType.Chaos)), 0, int.MaxValue);
        Dictionary<uint, int> groundStats = new() { [Stat.BaseChaosDamageTakenPerMinute] = damagePerMinute };
        (int X, int Y) from = default, end = default;
        double start = 0, seconds = 0;
        ushort sequence = 0;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            if (MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            end = IvoryFlameWall.Landing(player, boss, order.From, order.Player);
            if (end == order.From) return null;
            (from, start, seconds, sequence) = (order.From, order.StartedAt, order.Seconds, order.Sequence);
            boss.ClientActionWalkStop = null;
            boss.Walk.Slide(end.X, end.Y, seconds * .75, start);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, end.X, end.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        })) return;

        double arrival = start + seconds * .75;
        if (kind is not null && groundDuration > 0)
        {
            int segments = Math.Max(1, (int)Math.Ceiling(Dist(from, end) / trailRadius));
            for (int i = 0; i <= segments; i++)
            {
                double at = start + (arrival - start) * i / segments;
                if (!await WaitMonsterActionTime(player, id, boss, action, at)) return;
                await PlaceHostileGround(player, id, kind, groundStats, boss.Walk.Position(at), trailRadius, groundDuration);
            }
        }
        if (!await WaitMonsterActionTime(player, id, boss, action, arrival)) return;
        await MonsterAreaHit(player, id, boss, attack with { Use = null }, action, end,
            attack.AreaRadius * boss.Effects.AreaScaleFactor, sequence);
    }
}
