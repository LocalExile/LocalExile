using GameServer.Core.Projectiles;

// ThrownWeaponProjectile 3.29.3d (0x141ab83d0): the weapon slows to a stop, then accelerates
// back toward the thrower. The observed stationary cells around the turn are grid rounding.
sealed class SelfThrownWeapon(double speed, double variationFactor, float deceleration, bool returnAtWall) : IProjectileLegs
{
    const float MaxTravel = 130;
    const int OutboundSegments = 10;
    ProjectileVector start, direction;
    float launch, outwardTime;
    int segment;
    bool returning;

    public static float DistanceAt(float speed, float deceleration, float seconds) =>
        speed * seconds - .5f * deceleration * seconds * seconds;

    public double Lifetime => outwardTime + MaxTravel / SpectralThrowLegs.ReturnSpeed + 2;
    public bool EndsAfterLegs => true;
    public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, speed);
    public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed)
    {
        start = from;
        direction = (aim - from).Unit;
        launch = (float)(launchSpeed * variationFactor);
        // When travelled distance hits 130, 0x141ab862c starts the return early. Solve for the
        // time the outbound parabola first crosses that distance, including a straight flight.
        float discriminant = launch * launch - 2 * deceleration * MaxTravel;
        outwardTime = discriminant >= 0 ? 2 * MaxTravel / (launch + MathF.Sqrt(discriminant)) : launch / deceleration;
        return Next(from, false);
    }

    public ProjectileLeg Next(ProjectileVector from, bool blocked)
    {
        segment++;
        float t = outwardTime * segment / OutboundSegments;
        var target = start + direction * Math.Min(MaxTravel, DistanceAt(launch, deceleration, t));
        double length = (target - from).Length;
        return new(target, length > 0 ? length / (outwardTime / OutboundSegments) : 1);
    }

    public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
    {
        if (returning) return null;
        if (blocked && !returnAtWall && segment <= OutboundSegments)
        {
            // The native elapsed clock keeps running against terrain (0x141ab8533). Hold the same
            // cell for the rest of the outbound time. A sub-cell leg back into the last clear
            // segment supplies that wait without repeatedly colliding against the same wall.
            segment = OutboundSegments + 1;
            double travelled = Math.Max(0, (from - start).Dot(direction));
            double elapsed = 2 * travelled / (launch + Math.Sqrt(Math.Max(0, launch * launch - 2 * deceleration * travelled)));
            double wait = outwardTime - elapsed;
            if (wait > 0) return new(new(from - direction * .001, .001 / wait));
        }
        if (!blocked && segment < OutboundSegments) return new(Next(from, false));
        // A zero-length leg hands the turn to the existing return speed and hit handling.
        returning = true;
        return new(new(from, 1));
    }
}

/// <summary>
/// Spectral Throw's outbound flight as the client draws its own weapon (Frida 2026-11-02, trace-projectile-path.js): it
/// leaves at the row's speed, slows evenly to a stop 42 cells out over 0.85 s whatever the aim distance, and rests
/// there 0.26 s before it returns. The rest is a slow leg that ends on the profile's leash (<see cref="Leash"/>), so
/// the runtime's Return takes over from it at <see cref="ReturnSpeed"/>.
/// shortcut: the client's return speeds up from rest and reaches the thrower 0.84 s after the turn; this one flies
/// back at that average speed, so a return hit near the far end lands up to ~0.15 s early and near the thrower late.
/// shortcut: distance scales with projectile speed at the same 0.85 s; that is assumed, not traced.
/// Materialising starts its return at the blocked point when its outbound path meets terrain.
/// </summary>
public sealed class SpectralThrowLegs(double speed, double deceleration, bool returnAtWall) : IProjectileLegs
{
    public SpectralThrowLegs(double speed) : this(speed, 1) { }
    public SpectralThrowLegs(double speed, double deceleration) : this(speed, deceleration, false) { }
    public const double BaseSpeed = 92, BaseDistance = 42, OutboundSeconds = .85, RestSeconds = .26;
    const int Segments = 10;
    const double RestSpeed = 1;
    public const double ReturnSpeed = 50;

    readonly double distance = BaseDistance * speed / BaseSpeed / deceleration;
    readonly double outbound = OutboundSeconds / deceleration;
    ProjectileVector start, direction;
    int segment;
    bool returningAtWall;

    /// <summary>The rest leg ends here; the runtime then returns the projectile.</summary>
    public static double Leash(double speed) => Leash(speed, 1);
    public static double Leash(double speed, double deceleration) => BaseDistance * speed / BaseSpeed / deceleration + RestSpeed * RestSeconds;

    /// <summary>The rest leg's speed times this is the return's speed.</summary>
    public const double ReturnSpeedMultiplier = ReturnSpeed / RestSpeed;

    const double LifetimeMargin = 2;
    /// <summary>The <see cref="Lifetime"/> of an undecelerated throw: the speed does not change it.</summary>
    public const double UndeceleratedLifetime = OutboundSeconds + RestSeconds + LifetimeMargin;
    public double Lifetime => outbound + RestSeconds + LifetimeMargin;

    public ProjectileLeg First(ProjectileVector from, ProjectileVector aim)
    {
        start = from;
        direction = (aim - from).Length > 0 ? (aim - from).Unit : new(1, 0);
        return Next(from, blocked: false);
    }

    public bool EndsAfterLegs => returningAtWall;

    public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
    {
        if (returningAtWall) return null;
        if (!blocked || !returnAtWall) return new(Next(from, blocked));
        // End the outbound path just outside the wall at the same speed as the ordinary turnaround.
        returningAtWall = true;
        return new(new ProjectileLeg(from, RestSpeed));
    }

    public ProjectileLeg Next(ProjectileVector from, bool blocked)
    {
        if (blocked || segment >= Segments)
        {
            segment = Segments;
            return new(start + direction * (distance + RestSpeed * RestSeconds * 2), RestSpeed);
        }
        // Even deceleration: covered(t) = distance × (1 − (1 − t / T)²); each segment flies its share at its average speed.
        static double Covered(double f) => 1 - (1 - f) * (1 - f);
        double share = distance * (Covered((segment + 1d) / Segments) - Covered((double)segment / Segments));
        segment++;
        return new(start + direction * (distance * Covered((double)segment / Segments)), share / (outbound / Segments));
    }
}

/// <summary>
/// When the client lets Spectral Throw's weapon go. Its action plays the stance's Melee (the class ACT: SpectralThrow =
/// "@Melee"); with a one-handed sword, mace or axe and a shield that alternates two views of doublestrike_sword_shield
/// (the class's NoWind .ao), "attack_sword_shield_01a:attack_time=…" and then "01b". A view plays at its length over its
/// attack_time outside the slow_begin..slow_end span, which stretches to fill the rest of the attack (11-skills.md §4),
/// so the release is the attack time less the view's tail after its contact.
/// Frida 2026-11-02: the Scion's views played at 0.886 and 1.686 (length / attack_time) and alternated on all seven
/// throws, the slow span at 0.528 in a 0.574 s attack; the Witch's 01a released 0.543 s into a 0.66 s attack (0.548 here).
/// shortcut: the Witch's 01b played at 1.45, not at its length over attack_time=0.25 (2.8); the measured speed is kept.
/// shortcut: when the client starts the combo over at 01a is not known; the server only alternates.
/// shortcut: other classes and stances keep the attack1 contact (AttackContactDelay); their Melee is not read.
/// </summary>
public static class SpectralThrowRelease
{
    /// <summary>A view's length and contact (seconds into it) and how long its outside of the slow span takes.</summary>
    readonly record struct Swing(double Length, double Contact, double NormalSeconds);
    static readonly Dictionary<string, Swing[]> SwordShield = new(StringComparer.Ordinal)
    {
        // doublestrike_sword_shield 1100 ms, views split at 399; contacts 300 and 766.
        ["Metadata/Characters/Int/Int.ao"] = [new(.399, .300, .45), new(.701, .367, .701 / 1.45)],
        // doublestrike_sword_shield 1033 ms, views split at 443; contacts 333 and 699; attack_time 0.5 and 0.35.
        ["Metadata/Characters/StrDexInt/StrDexInt.ao"] = [new(.443, .333, .5), new(.590, .256, .35)],
    };
    static readonly Store<Player,
        System.Runtime.CompilerServices.StrongBox<int>> Swings = new();

    /// <summary>Seconds from the use to the release, or null where the stance's swings are not known.</summary>
    public static double? Delay(Player player, string animatedObject, WeaponProfile weapon, double attackSeconds)
    {
        // A one-handed mace or axe takes the sword's stance (the ACTs have no one-handed mace or axe stance).
        if (!SwordShield.TryGetValue(animatedObject, out var swings) || !weapon.Shield || !weapon.OneHandMelee
            || !(weapon.Sword || weapon.Mace || weapon.Axe))
        {
            Console.WriteLine($"[gateway] Spectral Throw swing unknown for {animatedObject} {weapon}: attack1 contact instead");
            return null;
        }
        var count = Swings.GetOrCreateValue(player);
        int index = count.Value++ % swings.Length;
        var swing = swings[index];
        // An attack shorter than the view's normal time plays the whole view linearly.
        double delay = attackSeconds >= swing.NormalSeconds
            ? attackSeconds - (swing.Length - swing.Contact) * swing.NormalSeconds / swing.Length
            : attackSeconds * swing.Contact / swing.Length;
        Console.WriteLine($"[gateway] Spectral Throw swing {(index == 0 ? "01a" : "01b")}: release {delay:0.000} s into a {attackSeconds:0.000} s attack");
        return delay;
    }
}
