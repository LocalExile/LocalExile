using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const string VaalCausticArrowEffect = "VaalCausticArrow";

    static ProjectileUse ReleaseVaalCausticArrow(ProjectileReleaseContext context, ProjectileUse use,
        ProjectileOffense shot, Func<uint, int> area)
    {
        double speed = use.Profile.Speed, range = use.Profile.Range;
        var profile = use.Profile with { Legs = _ => new VaalCausticArrowLegs(speed, range) };
        int AreaStat(uint key) => key == SkillArea.BaseIncreased
            ? ActorScale.Add(key, area(key), area(Stat.CausticArrowRadiusPlusPct)) : area(key);
        int radius = SkillArea.Radius(12, AreaStat, spell: false, context.SingleBowProjectileAreaMultiplier);
        double duration = SkillDurationModifiers.Seconds(context.Own(Stat.BaseSkillEffectDuration),
            context.PlayerStat, key => key == Stat.SkillEffectDurationPlusPct
                ? context.Own(key) + context.Get(Stat.CausticArrowDurationPlusPct) : context.Own(key),
            SkillDurationModifiers.Kinds.Vaal);
        var damage = new SkillDamageContext(SkillHitKind.Attack, shot.ActualCaster ?? CharacterPlayerStats(context.Player));
        double dps = damage.Suppressed ? 0 : CausticGroundDps(context.Get, context.Own) * shot.DotProfileMore;
        if (radius > 0 && duration > 0 && dps > 0)
            shot = shot with { CausticTrail = new(radius, duration, dps, context.Get(Stat.VaalCausticArrowGroundArtVariation)) };
        return use with { Profile = profile, Payload = shot };
    }

    sealed class VaalCausticArrowLegs(double speed, double range) : IProjectileLegs
    {
        const double WaypointSpacing = 6, Wavelength = 48, Amplitude = 6;
        ProjectileVector origin, axis, across;
        readonly double baseSpeed = speed;
        double advance, flightSpeed = speed;

        public double Lifetime => 1 + 2 * range / flightSpeed;
        public bool EndsAfterLegs => true;

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, baseSpeed);

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed)
        {
            origin = from;
            axis = (aim - from).Unit;
            across = new(-axis.Y, axis.X);
            flightSpeed = launchSpeed;
            return Next(from, blocked: false);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked) =>
            NextTurn(from, blocked)?.Leg ?? new(from, flightSpeed);

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
        {
            if (blocked || advance >= range) return null;
            advance = Math.Min(range, advance + WaypointSpacing);
            var target = origin + axis * advance + across * (Amplitude * Math.Sin(advance * Math.Tau / Wavelength));
            return new(new ProjectileLeg(target, flightSpeed));
        }
    }

    public sealed partial class ProjectileSession
    {
        Dictionary<long, (ProjectileVector At, ProjectileVector? Art)>? vaalCausticTrailStarts;

        void VaalCausticTrailEvent(ProjectileEvent value, ProjectileOffense shot, bool valid)
        {
            var projectile = value.Projectile;
            if (value.Kind == ProjectileEventKind.Spawn)
            {
                (vaalCausticTrailStarts ??= [])[projectile.Id] = (value.Position, null);
                return;
            }
            if (value.Kind is not (ProjectileEventKind.Redirect or ProjectileEventKind.End)
                || vaalCausticTrailStarts is not { } starts || !starts.TryGetValue(projectile.Id, out var previous)) return;
            bool ended = value.Kind == ProjectileEventKind.End;
            if (ended) starts.Remove(projectile.Id);
            if (!valid || !Active || value.Reason == ProjectileEndReason.Teardown || shot.CausticTrail is not { } ground
                || (previous.At - value.Position).Length <= 0) return;
            AddDamageGround(previous.At, ground.Radius, ground.Duration, DamageType.Chaos, ground.Dps, value.At,
                segmentEnd: value.Position, loot: KillLootSupport.Read(shot.SkillStats));
            var lastArt = previous.Art;
            if ((lastArt is null || (value.Position - lastArt.Value).Length >= ground.Radius)
                && (GroundKindOf("CausticCloud", ground.ArtVariation) ?? GroundKindOf("CausticCloud", 14)) is { Art.Length: > 0 } kind)
            {
                Effect((int)Math.Round(previous.At.X), (int)Math.Round(previous.At.Y), kind.Art,
                    ProjectileRuntime.Time(ground.Duration), ground.Radius, artRadius: (int)Math.Round(kind.ArtRadius));
                lastArt = previous.At;
            }
            if (!ended) starts[projectile.Id] = (value.Position, lastArt);
        }
    }
}
