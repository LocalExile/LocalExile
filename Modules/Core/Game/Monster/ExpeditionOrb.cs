using GameServer.Core;
using GameServer.Core.World;
using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int ExpeditionOrb = 1881, ExpeditionOrbBurst = 1874;

    internal static MonsterAttack? BuildExpeditionOrb(Player player, MonsterCatalog.Variety variety, byte level, MonsterAttack cast)
    {
        var skills = SkillsFor(player);
        if (ClientTables.TableOrNull("GeometryProjectiles")?.Row(63) is not { } geometry
            || ClientTables.Table("Projectiles").Row(geometry.Int("Projectile")) is not { } art
            || art.TextOrNull("Id") is not { } metadata)
            return null;
        var shot = new SkillCatalog.MonsterProjectileInfo(metadata, art.Int("ProjectileSpeed"), false,
            skills.ProjectileContactCells(metadata) ?? art.Int("CollisionRadius"))
        {
            LandingArt = ExpeditionGeometryArt(752),
        };
        return cast with
        {
            Effect = ExpeditionOrb, Seconds = skills.CastTimeMs(ExpeditionOrb) / 1000d,
            Spell = true, Ranged = true, Range = Math.Clamp(cast.Range, 35, 80),
            Projectile = shot, ReleaseEffect = ExpeditionOrb,
            Release = new("spellcast_meteor_01", 2.154 / 3, new(4.61589f, 32.4914f, -310), false),
        };
    }

    static (ProjectileProfile, MonsterAttack?) ExpeditionOrbLanding(Player player, SpawnedMonster m,
        MonsterAttack attack, ProjectileProfile profile, double flight)
    {
        if (m.Variety is not { } variety || ClientTables.TableOrNull("GeometryAttack")?.Row(752) is not { } geometry)
            return (profile, null);
        var hit = BossKits.AttackFor(player, variety, m.Level, ExpeditionOrbBurst, attack.SkillId);
        int chaos = GolemData.Skill(SkillsFor(player), ExpeditionOrbBurst, m.Level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos);
        var damage = hit.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos, chaos));
        return (profile with
        {
            Count = 1, Range = Math.Max(.5, flight), StopOnEnemy = true, Pierce = 0, Chain = 0, HideVisual = false,
            EndArea = new("Expedition Druid orb burst", geometry.Int("__col6") * m.Effects.AreaScaleFactor),
            EndAreaReasons = new HashSet<ProjectileEndReason>
            {
                ProjectileEndReason.Enemy, ProjectileEndReason.Terrain, ProjectileEndReason.Distance,
            },
        }, hit with { Effect = ExpeditionOrbBurst, Spell = true,
            // The mods' own hit: MonsterTemporaryHit adds the temporary stats when it lands.
            Damage = m.Mods.Effects.Hit(damage, m.Level, hit.SkillPhysicalToCold) });
    }

    static string? ExpeditionGeometryArt(int row) =>
        ClientTables.TableOrNull("GeometryAttack")?.Row(row) is { } geometry
            ? ClientTables.TableOrNull("MiscAnimated")?.Row(geometry.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile")
            : null;
}
