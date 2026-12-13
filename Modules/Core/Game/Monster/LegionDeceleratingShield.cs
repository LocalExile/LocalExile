using GameServer.Core;
using GameServer.Core.World;
using GameServer.Core.Projectiles;

public static partial class Game
{
    internal static bool IsLegionDeceleratingShield(MonsterCatalog.Variety? variety, int effect) =>
        (variety?.Row, effect) is (7780, 8890) or (7783, 8891);

    internal static MonsterAttack? BuildLegionDeceleratingShield(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterAttack attack, int effect)
    {
        var catalog = SkillsFor(player);
        if (ClientTables.Table("Projectiles").Row(effect == 8890 ? 690 : 692) is not { } row
            || row.TextOrNull("Id") is not { } art) return null;
        var shot = new SkillCatalog.MonsterProjectileInfo(art, row.Int("ProjectileSpeed"), false,
            catalog.ProjectileContactCells(art) ?? row.Int("CollisionRadius"));
        return attack with
        {
            Effect = effect, Ranged = true, Projectile = shot, Range = Math.Max(40, attack.Range),
            Release = MonsterReleaseFor(player, variety, effect, catalog.MaxLevelAt(effect, level), shot),
        };
    }

    static ProjectileProfile LegionShieldFragmentProfile(Player player, SpawnedMonster monster,
        MonsterCatalog.Variety variety, MonsterAttack parent, ProjectileProfile profile, int effect)
    {
        int childEffect = effect == 8890 ? 1838 : 1839;
        if (ClientTables.TableOrNull("GeometryProjectiles")?.Row(effect == 8890 ? 10 : 11) is not { } geometry
            || ClientTables.Table("Projectiles").Row(geometry.Int("Projectile")) is not { } row
            || row.TextOrNull("Id") is not { } art) return profile;

        var attack = BossKits.AttackFor(player, variety, monster.Level, childEffect, parent.SkillId);
        var stats = GolemData.Skill(SkillsFor(player), childEffect, monster.Level).Stats;
        int lightning = stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToLightning);
        var damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Lightning, lightning));
        var hit = attack with
        {
            Effect = childEffect, Ranged = true,
            Damage = monster.Effects.Hit(damage, monster.Level, attack.SkillPhysicalToCold),
        };
        int range = geometry.Int("__col3");
        var shards = new ProjectileProfile(art)
        {
            Count = Math.Clamp(geometry.Int("__col6"), 1, 32),
            Speed = row.Int("ProjectileSpeed") / 10d,
            Range = range > 0 ? range : 28,
            ContactCells = Math.Max(row.Int("CollisionRadius"), row.Int("CollisionCandidateRadius")),
        };
        double speed = profile.Speed;
        return profile with
        {
            Count = 1, Legs = _ => new DefiledExtractorSawblade.DeceleratingFlight(speed),
            Pierce = -1, StopOnEnemy = false, Chain = 0, Fork = 0, Split = 0,
            EndEmission = new(shards, Radial: true)
            {
                EndReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Distance, ProjectileEndReason.Terrain },
                ChildPayload = payload => payload is HostileProjectileOffense offense
                    ? offense with { Attack = hit, OnEnd = null, Presentation = null } : payload,
            },
        };
    }
}
