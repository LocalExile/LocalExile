using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const string VaalCausticArrowEffect = "VaalCausticArrow";
    internal const string VaalCausticArrowProjectile = "Metadata/Projectiles/VaalCausticArrow";
    internal const int MercenaryVaalCausticArrow = 12244;
    const int ChestVaalCausticArrow = 12246;
    const int VaalCausticBaseRadius = 12;

    static ProjectileUse ReleaseVaalCausticArrow(ProjectileReleaseContext context, ProjectileUse use,
        ProjectileOffense shot, Func<uint, int> area)
    {
        double speed = use.Profile.Speed, range = use.Profile.Range;
        var profile = use.Profile with { Legs = _ => new VaalCausticArrowLegs(speed, range) };
        int AreaStat(uint key) => key == SkillArea.BaseIncreased
            ? ActorScale.Add(key, area(key), area(Stat.CausticArrowRadiusPlusPct)) : area(key);
        int radius = SkillArea.Radius(VaalCausticBaseRadius, AreaStat, spell: false, context.SingleBowProjectileAreaMultiplier);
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

    static MonsterGroundSpec? MercenaryCausticTrail(SpawnedMonster monster, Func<uint, int> skill, double now)
    {
        if (MonsterDamageSuppressed(monster, now)) return null;
        var effects = monster.Effects;
        int AreaStat(uint key) => key == SkillArea.BaseIncreased
            ? skill(key) + skill(Stat.CausticArrowRadiusPlusPct) + effects[Stat.CausticArrowRadiusPlusPct]
            : skill(key);
        double radius = SkillArea.Radius(VaalCausticBaseRadius, AreaStat, spell: false) * effects.AreaScaleFactor;
        double duration = SkillDurationModifiers.Seconds(skill(Stat.BaseSkillEffectDuration),
            key => effects[key], key => key == Stat.SkillEffectDurationPlusPct
                ? skill(key) + skill(Stat.CausticArrowDurationPlusPct) + effects[Stat.CausticArrowDurationPlusPct]
                : skill(key), SkillDurationModifiers.Kinds.Vaal);
        int extra = skill(Stat.DamagePlusPct) + skill(Stat.ChaosDamagePlusPct) + skill(Stat.DamageOverTimePlusPct)
            + skill(Stat.ProjectileDamagePlusPct) + effects[Stat.ProjectileDamagePlusPct]
            + skill(Stat.AreaDamagePlusPct) + effects[Stat.AreaDamagePlusPct];
        int perMinute = (int)Math.Clamp(effects.OverTime(skill(Stat.BaseChaosDamageToDealPerMinute), DamageType.Chaos, extra),
            0, int.MaxValue);
        return radius > 0 && duration > 0 && perMinute > 0
            ? new("CausticCloud", skill(Stat.VaalCausticArrowGroundArtVariation),
                new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute }, radius, duration)
            : null;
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

        void VaalCausticTrailEvent(ProjectileEvent value, bool valid)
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
            if (!valid || !Active || value.Reason == ProjectileEndReason.Teardown
                || previous.At == value.Position) return;
            if (projectile.Use.Payload is HostileProjectileOffense { CausticTrail: { } caustic } hostile)
            {
                if (!ended) starts[projectile.Id] = (value.Position, null);
                if (GroundKindOf(caustic.Type, caustic.ArtVariation) is not { } kind) return;
                var area = Player.Area;
                var participants = hostile.Monster.CombatParticipants;
                // A dead member's copy of the box daemon's arrows flies on and lays no more ground: a dead opener no
                // longer counts, and a living member's own copy lays the same paths.
                bool box = (hostile.Attack.Effect ?? hostile.Attack.ReleaseEffect) == ChestVaalCausticArrow;
                Enqueue(() => Active && ReferenceEquals(Player.Area, area) && (!box || Player.PlayerLife > 0)
                    ? PlaceHostileGround(Player, hostile.MonsterId, kind, caustic.Stats, RoundCell(previous.At),
                        caustic.Radius, caustic.Seconds, trailEnd: RoundCell(value.Position), combatParticipants: participants)
                    : Task.CompletedTask);
                return;
            }
            if (projectile.Use.Payload is not ProjectileOffense { CausticTrail: { } ground } shot) return;
            AddDamageGround(previous.At, ground.Radius, ground.Duration, DamageType.Chaos, ground.Dps, value.At,
                segmentEnd: value.Position, loot: KillLootSupport.Read(shot.SkillStats));
            var lastArt = previous.Art;
            if ((lastArt is null || (value.Position - lastArt.Value).Length >= ground.Radius)
                && (GroundArt.Of("CausticCloud", ground.ArtVariation) ?? GroundArt.Of("CausticCloud", 14)) is { } art)
            {
                Effect((int)Math.Round(previous.At.X), (int)Math.Round(previous.At.Y), art.Pieces[0],
                    ProjectileRuntime.Time(ground.Duration), ground.Radius, artRadius: art.PieceRadius);
                lastArt = previous.At;
            }
            if (!ended) starts[projectile.Id] = (value.Position, lastArt);
        }
    }
}
