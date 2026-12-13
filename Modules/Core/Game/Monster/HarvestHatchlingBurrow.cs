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
        if (emerge is null || blast is null || player.Instance is not { } instance) return;
        double radius = (ClientTables.TableOrNull("GeometryAttack")?.Row(509)?.Int("__col6") ?? 12) * monster.Effects.AreaScaleFactor;
        double fuse = GolemData.Skill(SkillsFor(player), Burrow, monster.Level).Stats
            .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * (.17 / 1.333))) return;

        var end = ArenaHazards.Landing(player, monster, origin, aim);
        bool blocking = monster.NonBlocking, immune = monster.DamageImmune;
        using (ProjectileMutation(player))
        {
            monster.DamageImmune = true;
            monster.NonBlocking = true;
            monster.BusyUntil = Math.Max(monster.BusyUntil, start + seconds + fuse + emerge.Seconds);
        }
        var marker = new List<CampaignBossHelpers.TimedEffect>();
        try
        {
            double opens = start + seconds + fuse;
            await CampaignBossHelpers.SpawnTimedEffect(player, marker, end, Marker, opens + EmergeContact);
            if (!await WaitMonsterActionTime(player, id, monster, action, opens)) return;
            if (!await SendMonsterAction(player, id, monster, action, () =>
            {
                monster.Walk.Teleport(end.X, end.Y, AreaTime(player));
                return InstanceProtocol.ActionStartedNow(id, end.X, end.Y, end.X, end.Y, emerge.SkillId, sequence,
                    player.MonsterOrderFlags, targetObjectId: 0);
            })) return;
            if (!await WaitMonsterActionTime(player, id, monster, action, opens + EmergeContact)) return;
            using (ProjectileMutation(player))
            {
                monster.DamageImmune = immune;
                monster.NonBlocking = blocking;
            }
            await CampaignBossHelpers.ClearAllEffects(player, marker);
            if (!await SendMonsterAction(player, id, monster, action, () => InstanceProtocol.InstantAction(id,
                blast.SkillId, end.X, end.Y, end, targetObjectId: 0, sequence: sequence, triggered: true))) return;
            await MonsterAreaHit(player, id, monster, blast, action, end, radius, sequence);
        }
        finally
        {
            var viewer = instance.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(peer =>
                ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea);
            using (ProjectileMutation(viewer ?? player))
            {
                monster.DamageImmune = immune;
                monster.NonBlocking = blocking;
            }
            if (viewer is not null) await CampaignBossHelpers.ClearAllEffects(viewer, marker);
        }
    }
}
