using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int MercenaryStationaryShield = 6273;

    static readonly IReadOnlySet<ProjectileEndReason> ShieldImpact = new HashSet<ProjectileEndReason>
        { ProjectileEndReason.Enemy, ProjectileEndReason.Terrain };
    static readonly IReadOnlySet<ProjectileEndReason> ShieldAtTarget = new HashSet<ProjectileEndReason>
        { ProjectileEndReason.Distance, ProjectileEndReason.Terrain };

    static void RegisterSpectralShieldThrows(Dictionary<string, ProjectileSkillDefinition> definitions)
    {
        foreach (var (effect, stationary) in new[]
        {
            ("SpectralShieldThrow", false), ("SpectralShieldThrowAltX", false), ("SpectralShieldThrowAltY", true),
        })
        {
            string primary = stationary ? "Metadata/Projectiles/TrarthanShieldThrow" : "Metadata/Projectiles/ShieldThrow";
            string secondary = stationary ? "Metadata/Projectiles/TrarthanShieldThrowSecondary" : "Metadata/Projectiles/ShieldThrowSecondary";
            definitions[effect] = SkillProjectileDefinition(effect, primary, new((get, speed, _) =>
            {
                var shard = GatewayProjectileDefaults.Create(secondary, get, speed);
                double more = Math.Max(0, 1 + get(Stat.ThrownShieldSecondaryProjectileDamagePlusPctFinal) / 100d);
                var burst = new ProjectileEmissionRecipe(shard, Radial: true,
                    RandomDirections: get(Stat.ThrownShieldProjectileFireRandomDirections) != 0)
                {
                    ChildPayload = payload => payload is ProjectileOffense offense ? offense.ScaleDamage(more) : payload,
                    ExcludeImpactTarget = true,
                    EmitOnContinueContact = !stationary,
                    EndReasons = stationary ? ShieldAtTarget : ShieldImpact,
                };
                var profile = GatewayProjectileDefaults.Create(primary, get, speed) with
                {
                    Count = 1, CountConsumer = ProjectileCountConsumer.Children, EndEmission = burst,
                    CannotPierce = !stationary, Pierce = stationary ? -1 : 0,
                    Chain = Math.Max(0, get(Stat.PrimaryProjectileChainsPlus)),
                    CannotReturn = stationary,
                };
                return GatewayProjectileModifiers.Resolve(profile, get, attack: true);
            }));
        }
    }

    static ProjectileUse StationaryShieldRelease(ProjectileReleaseContext context, ProjectileUse use) =>
        StationaryShieldRelease(use, context.Own);

    public static ProjectileUse StationaryShieldRelease(ProjectileUse use, Func<uint, int> own)
    {
        var profile = use.Profile;
        if (profile.EndEmission is not { } burst) return use;
        var (flight, lifetime) = StationaryShieldWaves(use, burst, own);
        var presentation = new ProjectilePresentation
            { StayAtEndOfRange = true, ImpactLifetime = lifetime };
        var payload = use.Payload switch
        {
            ProjectileOffense shot => shot with { Presentation = presentation },
            ObjectProjectileOffense shot => shot with { Presentation = presentation },
            _ => use.Payload,
        };
        return use with
        {
            Profile = flight,
            Payload = payload,
        };
    }

    static ProjectileUse MercenaryStationaryShieldRelease(ProjectileUse use, Func<uint, int> get, double shardSpeed)
    {
        var primary = use.Profile;
        const string shardArt = "Metadata/Projectiles/TrarthanShieldThrowSecondary";
        var shard = GatewayProjectileModifiers.Resolve(
            GatewayProjectileDefaults.Create(shardArt, get, shardSpeed),
            get, attack: true);
        var shot = (HostileProjectileOffense)use.Payload!;
        var secondary = shot with
        {
            Attack = shot.Attack with
            {
                Damage = shot.Attack.Damage.Scale(DamageFactor(get(Stat.ThrownShieldSecondaryProjectileDamagePlusPctFinal))),
            },
            Presentation = null,
        };
        var burst = new ProjectileEmissionRecipe(shard, Radial: true)
        {
            ChildPayload = _ => secondary, ExcludeImpactTarget = true, EndReasons = ShieldAtTarget,
        };
        var (flight, lifetime) = StationaryShieldWaves(use with { Profile = primary with
        {
            Count = 1, CountConsumer = ProjectileCountConsumer.Children, EndEmission = burst, Pierce = -1,
            ContactArea = null, CannotReturn = true, NativeVolley = null,
        } }, burst, get);
        return use with
        {
            Profile = flight with
            {
                Count = 1, CountConsumer = ProjectileCountConsumer.Children, Pierce = -1,
                ContactArea = null, CannotReturn = true, NativeVolley = null,
            },
            Payload = shot with { Presentation = (shot.Presentation ?? new()) with { StayAtEndOfRange = true, ImpactLifetime = lifetime } },
        };
    }

    static (ProjectileProfile Profile, long Lifetime) StationaryShieldWaves(ProjectileUse use, ProjectileEmissionRecipe burst,
        Func<uint, int> own)
    {
        int size = Math.Max(1, own(Stat.StationaryShieldThrowProjectilesPerInterval));
        double interval = Math.Max(1, own(Stat.StationaryShieldThrowFiringIntervalMs)) / 1000d;
        double acceleration = Math.Max(0, own(Stat.StationaryShieldThrowIntervalAccelerationPctPerInterval)) / 100d;
        var waves = new List<(long Delay, int Count)>();
        double delay = 0;
        for (int left = burst.Child.Count; left > 0; left -= size)
        {
            delay += interval / (1 + acceleration * waves.Count);
            waves.Add((ProjectileRuntime.Time(delay), Math.Min(left, size)));
        }
        return (use.Profile with
        {
            Range = Math.Max(.001, Math.Min(use.Profile.Range, (use.Aim - use.Origin).Length)),
            EndEmission = burst with { Waves = waves },
        }, ProjectileRuntime.Time(delay + .1));
    }
}
