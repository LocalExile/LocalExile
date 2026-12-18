using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const string VaalLightningArrowEffect = "VaalLightningArrow";

    static ProjectileUse PrepareVaalLightningArrow(ProjectileUse use, double attackSeconds, int anglePercent)
    {
        var profile = use.Profile;
        // The frozen data specifies redirect count and an aim-distance angle input. Segment and release times
        // are provisional until they can be read from the native action's flight records.
        double spacing = Math.Max(ProjectileRuntime.TickQuanta / (double)ProjectileRuntime.QuantaPerSecond,
            attackSeconds / Math.Max(1, profile.Count + 1));
        return use with
        {
            Profile = profile with
            {
                SequentialDelay = profile.Count > 1 ? ProjectileRuntime.Time(spacing) : 0,
                ShareSequentialHits = false,
                NativeVolley = null,
                AimSpreadDistance = 0,
                SpreadRadians = 0,
                Legs = index => new VaalLightningArrowLegs(profile.Speed, profile.Range, profile.ZigZags, anglePercent,
                    unchecked(use.Sequence * 397 ^ (int)use.Emitter.Id ^ index * 31)),
            },
        };
    }

    sealed class VaalLightningArrowLegs(double speed, double range, int redirects, int anglePercent, int seed) : IProjectileLegs
    {
        const double LegSeconds = .18;
        readonly Random random = new(seed);
        ProjectileVector aim, direction;
        double distance;
        int turns;

        public double Lifetime => (redirects + 1) * LegSeconds + .05;
        public bool EndsAfterLegs => true;

        public ProjectileLeg First(ProjectileVector from, ProjectileVector target) => First(from, target, speed);

        public ProjectileLeg First(ProjectileVector from, ProjectileVector target, double launchSpeed)
        {
            speed = launchSpeed;
            aim = target;
            direction = (target - from).Unit;
            if (direction.Length == 0) direction = new(1, 0);
            distance = Math.Max(.001, Math.Min(range, speed * LegSeconds));
            return Leg(from);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked) => Leg(from);

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
        {
            if (blocked || turns >= redirects) return null;
            turns++;
            return new ProjectileLegTurn(Leg(from)) { ResetDirectHits = true };
        }

        ProjectileLeg Leg(ProjectileVector from)
        {
            var toward = aim - from;
            if (toward.Length < distance * .2 && turns > 0) toward = direction * -1;
            double scale = Math.Clamp(toward.Length / distance, .25, 1);
            double angle = (2 * random.NextDouble() - 1) * Math.Clamp(anglePercent, 0, 100) * .01 * Math.PI * scale;
            direction = toward.Unit.Rotate(angle);
            return new(from + direction * distance, speed);
        }
    }
}
