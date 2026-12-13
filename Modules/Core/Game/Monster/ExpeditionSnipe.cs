using GameServer.Core;

public static partial class Game
{
    internal const int ExpeditionSnipe = 3836, ExpeditionSnipePod = 11870, ExpeditionSnipeBurst = 11929;

    internal static MonsterAttack? BuildExpeditionSnipe(Player player, MonsterAttack cast)
    {
        const string art = "Metadata/Projectiles/ExpeditionArbalestSnipeProjectile";
        var skills = SkillsFor(player);
        if (skills.Projectile(art) is not { } projectile) return null;
        var shot = new SkillCatalog.MonsterProjectileInfo(art, projectile.Speed, false, skills.ProjectileContactCells(art) ?? 2);
        return cast with
        {
            Effect = ExpeditionSnipe, Ranged = true, Range = Math.Clamp(cast.Range, 35, 80),
            Seconds = skills.CastTimeMs(ExpeditionSnipe) / 1000d,
            Projectile = shot, ReleaseEffect = ExpeditionSnipe,
            Release = new("powershot_01", .997 / 2, new(0, -140.863f, -120.524f), false),
        };
    }

    static async Task LandExpeditionSnipe(Player player, GameArea area, uint id, SpawnedMonster m, (int X, int Y) at)
    {
        if (!ReferenceEquals(player.Area, area) || !MonsterPresent(player, id, m) || m.Variety is not { } variety
            || ClientTables.TableOrNull("GeometryAttack")?.Row(751) is not { } geometry) return;
        var hit = BossKits.AttackFor(player, variety, m.Level, ExpeditionSnipeBurst, 0);
        hit = hit with
        {
            Effect = ExpeditionSnipeBurst,
            Damage = m.Effects.Hit(hit.Damage, m.Level, hit.SkillPhysicalToCold),
            AreaRadius = geometry.Int("__col6") * m.Effects.AreaScaleFactor,
        };
        const string pod = "Metadata/Effects/Spells/monsters_effects/League_Expedition/general/arbalest/ao/virulent_arrow_pod.ao";
        var strike = new MonsterDelayedStrike(1, pod, ExpeditionGeometryArt(751), .8, StrikesTogether: false);
        await PlaceMonsterMarker(player, id, m, hit, strike, at);
    }
}
