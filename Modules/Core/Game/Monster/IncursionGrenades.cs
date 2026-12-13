using GameServer.Core.World;
using GameServer.Core;
using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int HayoxiGrenade = 4451;
    const int HayoxiGrenadeChild = 4452, HayoxiBlast = 6901, HayoxiChildBlast = 6902;
    const string GrenadeArt = "Metadata/Projectiles/IncursionGrenadeMortar";
    const string ChildGrenadeArt = "Metadata/Projectiles/IncursionGrenadeMortarSecondary";

    internal static bool IsHayoxiGrenadeContinuation(MonsterCatalog.Variety variety, int effect) =>
        effect is HayoxiGrenadeChild or HayoxiBlast or HayoxiChildBlast
        && variety.GrantedEffects?.Contains(HayoxiGrenade) == true;

    internal static MonsterAttack? BuildHayoxiGrenade(Player player, MonsterCatalog.Variety variety, byte level, MonsterAttack cast)
    {
        var catalog = SkillsFor(player);
        if (catalog.Projectile(GrenadeArt) is not { } art) return null;
        var projectile = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, true,
            catalog.ProjectileContactCells(art.Id) ?? 2)
        {
            MinimumRange = GolemData.Skill(catalog, HayoxiGrenade, level).Stats.GetValueOrDefault(Stat.ProjectileMinimumRange),
        };
        return cast with
        {
            Effect = HayoxiGrenade, Seconds = catalog.CastTimeMs(HayoxiGrenade) / 1000d,
            Spell = true, Ranged = true, Range = 55, Projectile = projectile, ReleaseEffect = HayoxiGrenade,
            Release = MonsterReleaseFor(player, variety, HayoxiGrenade, level, projectile),
        };
    }

    static (ProjectileProfile Profile, MonsterAttack Hit, string? LandingArt) HayoxiGrenadeLanding(
        Player player, SpawnedMonster architect, MonsterAttack attack, ProjectileProfile profile)
    {
        var table = ClientTables.TableOrNull("GeometryAttack");
        var catalog = SkillsFor(player);
        if (architect.Variety is not { } variety
            || table?.Row(25) is not { } initial || table.Row(26) is not { } next
            || catalog.Projectile(ChildGrenadeArt) is not { } art) return (profile, attack, null);
        MonsterAttack Payload(int effect)
        {
            var source = BossKits.AttackFor(player, variety, architect.Level, effect, attack.SkillId);
            int fire = GolemData.Skill(catalog, effect, architect.Level).Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
            var converted = source.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, fire));
            return source with { Effect = effect, Spell = true,
                Damage = architect.Effects.Hit(converted, architect.Level, source.SkillPhysicalToCold) };
        }

        var stats = GolemData.Skill(catalog, HayoxiGrenadeChild, architect.Level).Stats;
        double distance = Math.Max(1, stats.GetValueOrDefault(Stat.MortarProjectileDistanceOverride));
        int count = Math.Clamp(1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 32);
        bool swap = stats.GetValueOrDefault(Stat.ProjectileSwapFromToLocations) != 0;
        var initialHit = Payload(HayoxiBlast);
        var childHit = Payload(HayoxiChildBlast);
        string? Art(ClientRow row) => ClientTables.TableOrNull("MiscAnimated")?.Row(row.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile");
        string? effectArt = Art(next);
        var presentation = MonsterProjectilePresentation(catalog.Clips(art.Id), distance / profile.Speed);
        if (effectArt is not null)
            presentation = (presentation ?? new ProjectilePresentation()) with
            {
                EventEffect = e => e.Kind == ProjectileEventKind.Area ? effectArt : null,
                EffectAnimatedFlags = 8, EffectLifetime = ProjectileRuntime.Time(1.4),
            };
        double scale = architect.Effects.AreaScaleFactor;
        var landing = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain };
        var child = new ProjectileProfile(art.Id)
        {
            Count = count, Speed = profile.Speed, Radius = catalog.ProjectileContactCells(art.Id) ?? 2,
            Range = distance, Lobbed = true, DirectDamage = false,
            EndArea = new("Hayoxi secondary blast", next.Int("__col6") * scale), EndAreaReasons = landing,
        };
        return (profile with
        {
            Count = 1, HideVisual = false, EndArea = new("Hayoxi grenade blast", initial.Int("__col6") * scale),
            EndEmission = new(child, Radial: true, BaseDirection: parent => swap ? parent.Direction * -1 : parent.Direction)
            {
                EndReasons = landing,
                ChildPayload = p => p is HostileProjectileOffense shot
                    ? shot with { Attack = childHit, Label = $"{architect.Label} {art.Id}", Presentation = presentation, OnEnd = null }
                    : p,
            },
        }, initialHit, Art(initial));
    }
}
