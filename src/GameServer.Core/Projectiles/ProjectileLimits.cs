namespace GameServer.Core.Projectiles;

/// <summary>The bounds for a projectile profile that comes from outside the game's own rules (a mod's): far above every
/// skill's, and low enough that no time overflows the clock and no release floods its area with projectiles. What the profile's own
/// functions and leg paths do is up to who wrote them.</summary>
public static class ProjectileLimits
{
    public const int Count = 256, Forks = 8, Flights = 10_000, Nesting = 4;
    public const double Distance = 10_000, MinimumSpeed = .1, MaximumSpeed = 100_000;
    public const long Duration = 3600 * ProjectileRuntime.QuantaPerSecond;

    /// <summary>Whether the profile can be released (<see cref="ProjectileRuntime.IsValid"/>) and it and the projectiles it
    /// emits stay within the limits. Forks and flights may be as many as <paramref name="own"/>'s, the game's profile it was
    /// made from: a build can stack more of them.</summary>
    public static bool Allows(ProjectileProfile p, ProjectileProfile own) => ProjectileRuntime.IsValid(p)
        && Within(p, Math.Max(Forks, own.Fork), 0) && FlightsOf(p) <= Math.Max(Flights, FlightsOf(own));

    static bool Within(ProjectileProfile p, int forks, int depth) => depth <= Nesting
        && p.Id is not null && Rule(p.HitRule) && Rule(p.ReturnHitRule)
        && Speed(p.Speed) && Speed(p.Speed * p.ReturnSpeedMultiplier) && Size(p.Acceleration)
        && Far(p.Range) && Far(p.Radius) && Far(p.ChainRange) && Far(p.SplitRange) && Far(p.ReturnOvershoot) && Far(p.LegLeash)
        && Far(p.ForkAfterDistance) && Far(p.PierceAllNearbyDistance) && Far(p.GroundBounceDistance) && Far(p.AimSpreadDistance)
        && Size(p.SpreadRadians) && Size(p.ForkAngleRadians) && Size(p.ArcHeight) && p.ContactCells is null or <= (int)Distance
        && p.Lifetime <= Duration && p.SequentialDelay <= Duration && (p.WanderInterval <= 0 || Repeats(p.WanderInterval))
        && p.Fork <= forks && p.Split <= Count && p.Chain <= Count && p.TerrainBounces <= Count && p.GroundChains <= Count
        && p.ZigZags <= Count
        && (p.NativeVolley is not { } volley || Size(volley.Width) && volley.Angles?.All(Size) != false)
        && (p.ParallelOrigins is not { } origins || Size(origins.Lateral) && Size(origins.Forward) && origins.ChainFourth <= Count)
        && Area(p.LaunchArea) && Area(p.ContactArea) && Area(p.EndArea)
        && (p.SplitForm is not { } split || Area(split.EndArea) && Speed(p.Speed * split.SpeedMultiplier))
        && (p.FormChange is not { } form || Far(form.Distance) && Speed(p.Speed * form.SpeedMultiplier) && Size(form.DamageMultiplier))
        && (p.ContactTargets is not { } targets || targets.Count <= Count && Far(targets.Radius))
        && (p.Pulse is not { } pulse || Repeats(pulse.Interval) && Far(pulse.Radius) && Rule(pulse.HitRule))
        && (p.Steering is not { } steering || Repeats(steering.TurnInterval) && steering.TargetInterval <= Duration)
        && Emission(p.EndEmission, forks, depth) && Emission(p.TravelEmission, forks, depth);

    static bool Emission(ProjectileEmissionRecipe? e, int forks, int depth) => e is null
        || (e.Interval <= 0 || Repeats(e.Interval)) && e.Delay is >= 0 and <= Duration && e.LaunchWindow is >= 0 and <= Duration
            && e.Waves?.All(w => w.Delay is >= 0 and <= Duration && w.Count is > 0 and <= Count) != false && Within(e.Child, forks, depth + 1);

    static bool Area(ProjectileAreaRecipe? a) => a is null || Far(a.Radius) && a.Count is >= 0 and <= Count && a.Delay <= Duration
        && a.Interval <= Duration && a.PlacementAttempts <= Count && Far(a.Offset) && Far(a.MinimumOffset) && Size(a.Multiplier);

    static bool Rule(ProjectileHitRule? rule) => rule is null || rule.Repeat == ProjectileRepeat.Once || rule.Period is > 0 and <= Duration;

    // Each of these repeats while the projectile flies: at most once a server tick.
    static bool Repeats(long interval) => interval is >= ProjectileRuntime.TickQuanta and <= Duration;

    static bool Far(double? distance) => distance is null or >= 0 and <= Distance;

    static bool Speed(double speed) => speed is >= MinimumSpeed and <= MaximumSpeed;

    static bool Size(double value) => Math.Abs(value) <= MaximumSpeed;

    // The flights one release can become when every projectile forks and splits all it can, those that forked included, and
    // emits its children: at its end, at every landing it bounces on from, and also at every contact it goes on from, or at
    // each interval of its lifetime.
    static double FlightsOf(ProjectileProfile p) => p.Count * Forked(p) * (1 + Math.Max(0, p.Split))
        * (1 + Children(p.EndEmission) * (1 + Landings(p) + (p.EndEmission?.EmitOnContinueContact == true ? Contacts(p) : 0))
            + Children(p.TravelEmission) * Groups(p));

    // One projectile and all it forks into: two each time, or three with a chance for one more.
    static double Forked(ProjectileProfile p)
    {
        int forks = Math.Max(p.Fork, p.ParallelOrigins?.ForkSecond == true ? 1 : 0), children = p.ForkExtraProjectileChancePercent > 0 ? 3 : 2;
        return forks <= 0 ? 1 : (Math.Pow(children, forks + 1) - 1) / (children - 1);
    }

    static double Landings(ProjectileProfile p) =>
        p.EndEmission?.EndReasons?.Contains(ProjectileEndReason.Landing) == false ? 0 : Math.Max(0, p.GroundChains);

    // The contacts a flight goes on from. One that nothing limits meets Count enemies on its way out, and again on its way back.
    static double Contacts(ProjectileProfile p)
    {
        double pierce = Math.Max(p.Pierce, Math.Max(p.FormChange?.Pierce ?? 0, p.SplitForm?.Pierce ?? 0));
        bool all = p.Pierce < 0 || p.FormChange?.Pierce < 0 || p.SplitForm?.Pierce < 0 || p.PierceAllAfterFork || p.PierceAllAfterChain
            || p.PierceAllNearbyDistance > 0 || p.ParallelOrigins?.PierceFirst == true;
        bool returns = p.Returns || p.ReturnChancePercent > 0 || p.ParallelOrigins?.ReturnThird == true;
        return (all ? Count : pierce + Math.Min(Count, p.OutboundHitLimit ?? 0)) + (returns && (all || p.PierceAllOnReturn) ? Count : 0)
            + Math.Max(0, p.Chain) + (double)Math.Max(0, p.ParallelOrigins?.ChainFourth ?? 0) + (Forked(p) > 1 || p.Split > 0 ? 1 : 0);
    }

    static double Groups(ProjectileProfile p) => p.TravelEmission is { Interval: > 0 } e
        ? Math.Min(Math.Max(1, e.TravelGroups ?? int.MaxValue), p.Lifetime / e.Interval) : 0;

    static double Children(ProjectileEmissionRecipe? e) => e is null ? 0
        : e.Waves is { } waves ? waves.Sum(w => FlightsOf(e.Child with { Count = w.Count })) : FlightsOf(e.Child);
}
