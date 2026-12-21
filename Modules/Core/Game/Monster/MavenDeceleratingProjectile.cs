using GameServer.Core.Projectiles;

public static partial class Game
{
    /// <summary>The Maven's Decelerating Projectiles (GE 11752 / 11753 / 11754): the big orb flies straight to the
    /// aimed landing point; there it turns into the small orb (<c>proj_ground</c> clip of
    /// <c>brain/decelerating_projectile/rig.ao</c>), slows down and homes on the player, and explodes on contact
    /// (its <c>OnEnd</c> hook leaves the Gravity Well).</summary>
    internal static class MavenDeceleratingProjectile
    {
        // 0x1b2 clip index, 1-based in ParticleEffects order of brain/decelerating_projectile/rig.ao:
        // 1 chargeup, 2 proj (the big orb in flight), 3 proj_ground (the small homing orb), 4 proj_transition.
        internal const uint GroundClip = 3;
        // 0x1b2 clip 4 = proj_transition: the burst played where the big orb turns into the small one.
        internal const uint TransitionClip = 4;
        const string TransitionArt =
            "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/brain/decelerating_projectile/rig.ao";
        const double ChaseStartSpeed = 38;    // cells/s at the transition (was 20; the small orb felt too slow)
        const double ChaseDeceleration = 5;   // cells/s^2 while homing
        const double ChaseMinSpeed = 16;      // cells/s floor, still slightly slower than a running player
        const double ChaseSeconds = 8;        // longest homing flight before it bursts where it is
        const double TurnStepCells = 3;       // leg length while homing: re-aims at the player this often

        internal static (ProjectileProfile Profile, ProjectilePresentation? Presentation) Shape(
            ProjectileProfile profile, ProjectilePresentation? presentation, Player player, ProjectileSession session,
            ProjectileVector origin, ProjectileVector aim)
        {
            double landing = Math.Max(0.25, (aim - origin).Length);
            bool transitionBurst = false;
            presentation = (presentation ?? new ProjectilePresentation()) with
            {
                SecondFormClip = GroundClip,
                // The first Redirect after the launch is the landing: spawn the AO's own proj_transition burst
                // (its 0.62 s ping included) at the landing cell while the projectile switches to proj_ground.
                EventEffect = value =>
                {
                    if (value.Kind != ProjectileEventKind.Redirect || transitionBurst) return null;
                    transitionBurst = true;
                    return TransitionArt;
                },
                EventEffectStartClip = TransitionClip,
                EffectAnimatedFlags = 8,
                EffectLifetime = ProjectileRuntime.Time(1.6),
            };
            profile = profile with
            {
                Legs = _ => new Flight(player, session),
                // The form change fires when the first leg reaches the aim: it switches the projectile visual to
                // the small orb (SecondFormClip) through the Redirect event's UpdateForm.
                FormChange = new ProjectileFormRecipe(landing, 1, profile.Pierce),
            };
            return (profile, presentation);
        }

        sealed class Flight(Player player, ProjectileSession session) : IProjectileLegs
        {
            double flightSeconds;
            bool chasing;
            double chaseStarted;

            public double Lifetime => flightSeconds + ChaseSeconds + 1.0;
            public bool EndsAfterLegs => true;

            public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, 100);

            public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed)
            {
                double distance = Math.Max(0.25, (aim - from).Length);
                flightSeconds = distance / Math.Max(1, launchSpeed);
                return new ProjectileLeg(aim, launchSpeed);
            }

            public ProjectileLeg Next(ProjectileVector from, bool blocked) =>
                NextTurn(from, blocked)?.Leg ?? new(from, ChaseMinSpeed);

            public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
            {
                if (blocked) return null;
                double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                if (!chasing)
                {
                    chasing = true;
                    chaseStarted = now;
                }
                else if (now - chaseStarted > ChaseSeconds) return null;
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return null;
                var target = ProjectileSession.Vector(player.Walk.Position(now));
                var delta = target - from;
                double distance = delta.Length;
                if (distance < 1e-3) return null;
                double elapsed = now - chaseStarted;
                double speed = Math.Max(ChaseMinSpeed, ChaseStartSpeed - ChaseDeceleration * elapsed);
                double step = Math.Min(distance, TurnStepCells);
                return new ProjectileLegTurn(new ProjectileLeg(from + delta.Unit * step, speed));
            }
        }
    }
}
