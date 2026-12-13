using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class HarvestLanternSporeBlast
{
    const int Cast = 11206, Blast = 11207;
    const double Contact = .619248;

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8635 && effect is Cast or Blast;
    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 8635 && effect == Cast;

    internal static MonsterKitSkill Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Use = null, Spell = true, Ranged = true,
            Seconds = SkillsFor(player).CastTimeMs(effect) / 1000d, Range = 45,
        };
        return effect == Cast
            ? new(effect, attack with { Damage = DamagePacket.Empty }, MonsterKits.NativeCooldown(player, effect, level))
            : new MonsterKitSkill(effect, attack with { AreaHitsAllPlayers = true }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action,
        (int X, int Y) origin, (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        if (monster.Kit.FirstOrDefault(skill => skill.Effect == Blast)?.Attack is not { } hit
            || ClientTables.TableOrNull("GeometryAttack")?.Row(461) is not { } shape) return;
        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * Contact)) return;

        var direction = GroundSlamWave.Direction(origin, aim);
        int offset = shape.Int("__col7");
        var at = (origin.X + (int)Math.Round(offset * direction.X), origin.Y + (int)Math.Round(offset * direction.Y));
        double radius = shape.Int("__col6") * monster.Effects.AreaScaleFactor;
        if (!await SendMonsterAction(player, id, monster, action, () => InstanceProtocol.InstantAction(id,
            hit.SkillId, origin.X, origin.Y, at, targetObjectId: 0, sequence: sequence, triggered: true))) return;
        await MonsterAreaHit(player, id, monster, hit, action, at, radius, sequence);
    }
}
