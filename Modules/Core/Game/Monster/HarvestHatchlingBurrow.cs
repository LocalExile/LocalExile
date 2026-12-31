using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class HarvestHatchlingBurrow
{
    const int Burrow = 2640, Emerge = 2650, Explosion = 7119;
    const double EmergeContact = .23882;
    const string Marker = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/thorn/Insect/emerge_smoke.ao";

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8534 && effect is Burrow or Emerge or Explosion;

    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8534 && effect == Burrow;

    internal static MonsterKitSkill Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var catalog = SkillsFor(player);
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Range = 36, Stationary = true, Seconds = catalog.CastTimeMs(effect) / 1000d, Use = null,
        };
        return effect == Burrow
            ? new(effect, attack with { Damage = DamagePacket.Empty, Ranged = true }, MonsterKits.NativeCooldown(player, effect, level))
            : new MonsterKitSkill(effect, attack with { AreaHitsAllPlayers = effect == Explosion }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var emerge = monster.Kit.FirstOrDefault(skill => skill.Effect == Emerge)?.Attack;
        var blast = monster.Kit.FirstOrDefault(skill => skill.Effect == Explosion)?.Attack;
        if (emerge is null || blast is null) return;
        double radius = (ClientTables.TableOrNull("GeometryAttack")?.Row(509)?.Int("__col6") ?? 12) * monster.Effects.AreaScaleFactor;
        double fuse = GolemData.Skill(SkillsFor(player), Burrow, monster.Level).Stats
            .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * (.17 / 1.333))) return;

        var end = ArenaHazards.Landing(player, monster, origin, aim);
        using var submerged = StagedAttack.Submerge(player, id, monster);
        double opens = start + seconds + fuse;
        double emerging = Game.MonsterBuffedSkillSeconds(monster, emerge, emerge.Seconds);
        double contact = emerge.Seconds > 0 ? EmergeContact * emerging / emerge.Seconds : EmergeContact;
        monster.BusyUntil = Math.Max(monster.BusyUntil, opens + emerging);
        var marker = new List<CampaignBossHelpers.TimedEffect>();
        using var cleanup = new StagedAttack(player.Area, area =>
            ArenaHazards.RetireObjects(area, [.. marker.Select(fx => fx.Id)]));
        await CampaignBossHelpers.SpawnTimedEffect(player, marker, end, Marker, opens + contact,
            still: () => MonsterActionCurrent(player, id, monster, action));
        if (!await WaitMonsterActionTime(player, id, monster, action, opens)) return;
        if (!await SendMonsterAction(player, id, monster, action, () =>
        {
            end = ArenaHazards.Landing(player, monster, origin, end);
            monster.Walk.Teleport(end.X, end.Y, AreaTime(player));
            return InstanceProtocol.ActionStartedNow(id, end.X, end.Y, end.X, end.Y, emerge.SkillId, sequence,
                player.MonsterOrderFlags, targetObjectId: 0);
        })) return;
        if (!await WaitMonsterActionTime(player, id, monster, action, opens + contact)) return;
        submerged.Dispose();
        cleanup.Dispose();
        if (!await SendMonsterAction(player, id, monster, action, () => InstanceProtocol.InstantAction(id,
            blast.SkillId, end.X, end.Y, end, targetObjectId: 0, sequence: sequence, triggered: true))) return;
        await MonsterAreaHit(player, id, monster, blast, action, end, radius, sequence);
    }
}
