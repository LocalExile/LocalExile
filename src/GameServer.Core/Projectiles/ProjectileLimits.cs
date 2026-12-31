namespace GameServer.Core.Projectiles;

/// <summary>The bounds for a projectile profile that comes from outside the game's own rules (a mod's): far above every
/// skill's, and low enough that no time overflows the clock and no release floods its area with projectiles or area hits.
/// What the profile's own functions and leg paths do is up to who wrote them.</summary>
public static class ProjectileLimits
{
    public const int Count = 256, Forks = 8, Flights = 10_000, Areas = 100_000, Nesting = 4;
    public const double Distance = 10_000, MinimumSpeed = .1, MaximumSpeed = 100_000;
    public const long Duration = 3600 * ProjectileRuntime.QuantaPerSecond;

    /// <summary>Whether the profile can be released (<see cref="ProjectileRuntime.IsValid"/>) and it and the projectiles it
    /// emits stay within the limits. Forks, flights and areas may be as many as <paramref name="own"/>'s, the game's
    /// profile it was made from: a build can stack more of them. Its speed counts against the game's too, which is 1 where
    /// only the projectiles are counted (a skill panel). What the server settles after this, for the range, count and path it then
    /// gives the flight, is not the profile's to set: slowing down, return rolls and the angle of each projectile.</summary>
    public static bool Allows(ProjectileProfile p, ProjectileProfile own)
    {
        // The depth first: everything else follows the emissions all the way down.
        if (!Nests(p, 0) || !ProjectileRuntime.IsValid(p) || !Settled(p, own)
            || !Within(p, Math.Max(Forks, own.Fork), Math.Min(MinimumSpeed, own.Speed * .001))) return false;
        var (flights, areas) = CostOf(p);
        if (flights <= Flights && areas <= Areas) return true;
        var stock = CostOf(own);
        return flights <= Math.Max(Flights, stock.Flights) && areas <= Math.Max(Areas, stock.Areas);
    }

    static bool Nests(ProjectileProfile? p, int depth) => p is null || depth <= Nesting
        && Nests(p.EndEmission?.Child, depth + 1) && Nests(p.TravelEmission?.Child, depth + 1);

    static bool Settled(ProjectileProfile? p, ProjectileProfile? own) => p is null || p.Acceleration >= 0
        && (p.ReturnRolls is null || ReferenceEquals(p.ReturnRolls, own?.ReturnRolls))
        && (p.NativeVolley?.Angles is null || ReferenceEquals(p.NativeVolley.Angles, own?.NativeVolley?.Angles))
        && Settled(p.EndEmission?.Child, own?.EndEmission?.Child) && Settled(p.TravelEmission?.Child, own?.TravelEmission?.Child);

    static bool Within(ProjectileProfile p, int forks, double slowest) => p.Id is not null && p.HitRule is not null && Rule(p.HitRule) && Rule(p.ReturnHitRule)
        && Speed(p.Speed, slowest) && Speed(p.Speed * p.ReturnSpeedMultiplier, slowest) && Size(p.Acceleration)
        && Far(p.Range) && Far(p.Radius) && Far(p.ChainRange) && Far(p.SplitRange) && Far(p.ReturnOvershoot) && Far(p.LegLeash)
        && Far(p.ForkAfterDistance) && Far(p.PierceAllNearbyDistance) && Far(p.GroundBounceDistance) && Far(p.AimSpreadDistance)
        && Far(p.BounceMaxLegCells) && Far(p.BounceMaxTotalCells)
        && Size(p.SpreadRadians) && Size(p.ForkAngleRadians) && Size(p.ArcHeight) && p.ContactCells is null or <= (int)Distance
        && p.Lifetime <= Duration && p.SequentialDelay <= Duration && (p.WanderInterval <= 0 || Repeats(p.WanderInterval))
        && p.Fork <= forks && p.Split <= Count && p.Chain <= Count && p.TerrainBounces <= Count && p.GroundChains <= Count
        && p.ZigZags <= Count
        && (p.NativeVolley is not { } volley || Size(volley.Width) && volley.Angles?.All(Size) != false)
        && (p.ParallelOrigins is not { } origins || Size(origins.Lateral) && Size(origins.Forward) && origins.ChainFourth <= Count)
        && Area(p.LaunchArea) && Area(p.ContactArea) && Area(p.EndArea)
        && (p.SplitForm is not { } split || split.ContactCells is null or <= (int)Distance && Area(split.EndArea) && Speed(p.Speed * split.SpeedMultiplier, slowest))
        && (p.FormChange is not { } form || Far(form.Distance) && Speed(p.Speed * form.SpeedMultiplier, slowest) && Size(form.DamageMultiplier))
        && (p.ContactTargets is not { } targets || targets.Stage is not null && targets.Count is >= 0 and <= Count && Far(targets.Radius))
        && (p.Pulse is not { } pulse || pulse.Stage is not null && Repeats(pulse.Interval) && Far(pulse.Radius) && Rule(pulse.HitRule))
        && (p.Steering is not { } steering || steering.Direction is not null && Repeats(steering.TurnInterval) && steering.TargetInterval <= Duration)
        && Emission(p.EndEmission, forks, slowest) && Emission(p.TravelEmission, forks, slowest);

    static bool Emission(ProjectileEmissionRecipe? e, int forks, double slowest) => e is null
        || (e.Interval <= 0 || Repeats(e.Interval)) && e.Delay is >= 0 and <= Duration && e.LaunchWindow is >= 0 and <= Duration
            && e.Waves?.All(w => w.Delay is >= 0 and <= Duration && w.Count is > 0 and <= Count
                && ProjectileRuntime.IsValid(e.Child with { Count = w.Count })) != false && Within(e.Child, forks, slowest);

    static bool Area(ProjectileAreaRecipe? a) => a is null || a.Stage is not null && Far(a.Radius) && a.Count is >= 0 and <= Count && a.Delay <= Duration
        && a.Interval <= Duration && a.PlacementAttempts <= Count && Far(a.Offset) && Far(a.MinimumOffset) && Size(a.Multiplier);

    static bool Rule(ProjectileHitRule? rule) => rule is null || rule.Repeat == ProjectileRepeat.Once || rule.Period is > 0 and <= Duration;

    // Each of these repeats while the projectile flies: at most once a server tick.
    static bool Repeats(long interval) => interval is >= ProjectileRuntime.TickQuanta and <= Duration;

    static bool Far(double? distance) => distance is null or >= 0 and <= Distance;

    static bool Speed(double speed, double slowest) => speed >= slowest && speed <= MaximumSpeed;

    static bool Size(double value) => Math.Abs(value) <= MaximumSpeed;

    // The flights and areas one release can become when every projectile forks and splits all it can, those that forked included, and
    // emits its children: at its end, at every landing it bounces on from, and also at every contact it goes on from, or at
    // each interval of its lifetime.
    static (double Flights, double Areas) CostOf(ProjectileProfile p)
    {
        double all = p.Count * Forked(p) * (1 + Math.Max(0, p.Split)), contacts = Contacts(p), groups = Groups(p);
        double ends = 1 + Landings(p) + (p.EndEmission?.EmitOnContinueContact == true ? contacts : 0);
        var (endFlights, endAreas) = Children(p.EndEmission);
        var (travelFlights, travelAreas) = p.TravelEmission is { } travel ? CostOf(travel.Child) : default; // no waves on the way
        // An end area comes at the end, at every landing and where it turns back; a contact's also where the flight ends
        // and at every wall it bounces off.
        double own = Math.Max(Of(p.EndArea), Of(p.SplitForm?.EndArea)) * (2 + Math.Max(0, p.GroundChains))
            + (Of(p.ContactArea) + (p.ContactTargets?.Count ?? 0)) * (1 + contacts + Math.Max(0, p.TerrainBounces));
        return (all * (1 + endFlights * ends + travelFlights * groups),
            Math.Max(1, p.Count) * Of(p.LaunchArea) + all * (own + endAreas * ends + travelAreas * groups));
    }

    static double Of(ProjectileAreaRecipe? a) => a is null ? 0 : a.Count + (a.ExtraCountChancePercent > 0 ? 1.0 : 0);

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
        double legs = p.ResetHitsOnTerrainBounce ? 1 + Math.Max(0, p.TerrainBounces) : 1;
        return (all ? Count * legs : pierce + Math.Min(Count, p.OutboundHitLimit ?? 0))
            + (!returns ? 0 : all || p.PierceAllOnReturn ? Count * legs : 1)
            + Math.Max(0, p.Chain) + (double)Math.Max(0, p.ParallelOrigins?.ChainFourth ?? 0)
            + (Forked(p) > 1 || p.Split > 0 ? 1 : 0);
    }

    static double Groups(ProjectileProfile p) => p.TravelEmission is { Interval: > 0 } e
        ? Math.Min(Math.Max(1, e.TravelGroups ?? int.MaxValue), p.Lifetime / e.Interval) : 0;

    static (double Flights, double Areas) Children(ProjectileEmissionRecipe? e)
    {
        if (e is null) return default;
        if (e.Waves is not { } waves) return CostOf(e.Child);
        var costs = waves.Select(w => CostOf(e.Child with { Count = w.Count })).ToArray();
        return (costs.Sum(c => c.Flights), costs.Sum(c => c.Areas));
    }
}
