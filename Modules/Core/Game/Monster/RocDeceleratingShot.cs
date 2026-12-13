using GameServer.Core;
using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int RocDeceleratingShot = 8893, RocDeceleratingBurst = 10741;
    const string RocDeceleratingArt = "Metadata/Projectiles/LegionMarakethSergeantDecelerating";

    internal static MonsterAttack? BuildRocDeceleratingShot(Player player, MonsterCatalog.Variety variety, byte level, MonsterAttack attack)
    {
        var catalog = SkillsFor(player);
        if (catalog.Projectile(RocDeceleratingArt) is not { } row) return null;
        var projectile = new SkillCatalog.MonsterProjectileInfo(row.Id, row.Speed, false,
            catalog.ProjectileContactCells(row.Id) ?? 2) { LandingArt = ExpeditionGeometryArt(266) };
        return attack with
        {
            Effect = RocDeceleratingShot, Projectile = projectile, Ranged = true, Range = 50,
            Release = MonsterReleaseFor(player, variety, RocDeceleratingShot,
                catalog.MaxLevelAt(RocDeceleratingShot, level), projectile),
        };
    }

    static (ProjectileProfile Profile, MonsterAttack? Hit) RocDeceleratingProfile(Player player, SpawnedMonster monster,
        MonsterCatalog.Variety variety, MonsterAttack cast, ProjectileProfile profile)
    {
        if (ClientTables.TableOrNull("GeometryAttack")?.Row(266) is not { } geometry) return (profile, null);
        var hit = BossKits.AttackFor(player, variety, monster.Level, RocDeceleratingBurst, cast.SkillId);
        double speed = profile.Speed;
        return (profile with
        {
            Count = 1, Legs = _ => new DefiledExtractorSawblade.DeceleratingFlight(speed),
            DirectDamage = false, StopOnEnemy = false, Pierce = -1, Chain = 0, Split = 0, Fork = 0,
            HideVisual = false,
            EndArea = new("Roc Sentinel decelerating arrow", geometry.Int("__col6") * monster.Effects.AreaScaleFactor),
            EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Distance, ProjectileEndReason.Terrain },
        }, hit with
        {
            Effect = RocDeceleratingBurst, Ranged = true,
            Damage = monster.Effects.Hit(hit.Damage, monster.Level, hit.SkillPhysicalToCold),
        });
    }
}
