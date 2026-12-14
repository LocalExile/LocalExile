using GameServer.Core.Projectiles;
using GameServer.Core.World;

internal static class VaganCleave
{
    const int OrdinaryVagan = 7367, Cleave = 7960;
    const int FirstCleave = 9147, SecondCleave = 9148, SecondSword = 6529;
    internal const int FirstSword = 6528;
    const double Radius = 21, HalfAngle = 80 * Math.PI / 180;
    static readonly double MinimumDot = Math.Cos(HalfAngle);

    internal static bool IsParent(int? variety, int effect) => variety == OrdinaryVagan && effect == Cleave;
    internal static bool IsSword(int? variety, int effect) => variety == OrdinaryVagan && effect is FirstSword or SecondSword;

    internal static MonsterAttack? Shape(SkillCatalog catalog, int variety, int effect, MonsterAttack attack)
    {
        if (variety != OrdinaryVagan) return null;
        if (effect is FirstCleave or SecondCleave)
            return attack with { AreaRadius = Radius, AreaHitsAllPlayers = true };
        if (!IsSword(variety, effect)) return null;

        string side = effect == FirstSword ? "Left" : "Right";
        string art = "Metadata/Projectiles/BetrayalVaganCleaveProjectile" + side;
        return catalog.Projectile(art) is { } row
            ? attack with { Ranged = true, AreaRadius = 0, Projectile = new(row.Id, row.Speed, false, catalog.ProjectileContactCells(art) ?? 2) }
            : null;
    }

    internal static bool InFan((int X, int Y) origin, (int X, int Y) at, double facing, double radius)
    {
        double dx = at.X - origin.X, dy = at.Y - origin.Y;
        double distance = double.Hypot(dx, dy);
        return distance <= radius && dx * Math.Cos(facing) + dy * Math.Sin(facing) >= MinimumDot * distance;
    }

    // The native action uses p = start + v*t + a*t*t/2. Short legs preserve the arc in collision and world movement.
    internal sealed class SwordFlight(bool left, int degrees, int accelerationX, int accelerationY, double nominalSpeed) : IProjectileLegs
    {
        const double Step = .1;
        ProjectileVector origin, velocity, acceleration;
        double time;
        public double Lifetime { get; private set; } = 900 / nominalSpeed;
        public bool EndsAfterLegs => true;

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, nominalSpeed);

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed)
        {
            origin = from;
            time = 0;
            Lifetime = 900 / launchSpeed;
            double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
            double sign = left ? -1 : 1;
            double angle = facing + sign * degrees * Math.PI / 180;
            velocity = new ProjectileVector(launchSpeed, 0).Rotate(angle);
            acceleration = new ProjectileVector(sign * accelerationX, accelerationY)
                .Rotate(angle + Math.PI / 2) * (1 / WorldUnits.PerCell);
            return Next(from, blocked: false);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked) =>
            NextTurn(from, blocked)?.Leg ?? new(from, nominalSpeed);

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
        {
            if (blocked || time >= Lifetime) return null;
            double end = Math.Min(Lifetime, time + Step);
            var target = origin + velocity * end + acceleration * (.5 * end * end);
            double speed = (target - from).Length / (end - time);
            time = end;
            return new(new ProjectileLeg(target, Math.Max(.01, speed)));
        }
    }
}
