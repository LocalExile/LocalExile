namespace GameServer.Core.Projectiles;

public readonly record struct ProjectileActorKey(uint Id, int Generation = 0);

public readonly record struct ProjectileVector(double X, double Y)
{
    public static ProjectileVector operator +(ProjectileVector a, ProjectileVector b) => new(a.X + b.X, a.Y + b.Y);
    public static ProjectileVector operator -(ProjectileVector a, ProjectileVector b) => new(a.X - b.X, a.Y - b.Y);
    public static ProjectileVector operator *(ProjectileVector a, double value) => new(a.X * value, a.Y * value);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double Dot(ProjectileVector b) => X * b.X + Y * b.Y;
    public ProjectileVector Unit => Length > 0 ? this * (1 / Length) : new(1, 0);
    public ProjectileVector Rotate(double angle) => new(X * Math.Cos(angle) - Y * Math.Sin(angle),
        X * Math.Sin(angle) + Y * Math.Cos(angle));
    public override string ToString() => $"({X}, {Y})";
}

public sealed record ProjectileActor(ProjectileActorKey Key, int Team, Func<long, ProjectileVector> Position, double Radius)
{
    /// <summary>The actor's Positioned size in cells (a monster's ObjectSize − 1), for <see cref="ProjectileProfile.ContactCells"/>;
    /// −1 is no footprint, which the client never contacts.</summary>
    public int Size { get; init; }
    public bool CanBeChainTarget { get; init; } = true;
    public bool CanBeSplitTarget { get; init; } = true;

    /// <summary>Optional guarantee that all positions in this interval stay in the rectangle of its endpoints.
    /// The runtime checks this actor unconditionally on a flight ending mid-step unless its current guarantee holds.</summary>
    public Func<long, long, bool>? InsideEndpoints { get; init; }
}
public readonly record struct TerrainContact(double Fraction, ProjectileVector Normal)
{
    // Grid-step movement rejects the attempted cell and leaves the projectile on its previous cell.
    public ProjectileVector? StopPosition { get; init; }
}
public enum ProjectileHitResult { Miss, Blocked, Hit }
public enum ProjectileHitScope { Emission, Projectile }
public enum ProjectileRepeat { Once, Interval, Window }
public sealed record ProjectileHitRule(ProjectileHitScope Scope = ProjectileHitScope.Emission,
    ProjectileRepeat Repeat = ProjectileRepeat.Once, long Period = 0);
public enum ProjectileEndReason { Enemy, Terrain, Distance, Lifetime, Landing, Consumed, Teardown, Fork, Split, Returned }
public enum ProjectileEventKind { Spawn, Redirect, End, Area, Hit }
public sealed record ProjectileAreaRecipe(string Stage, double Radius, int Count = 1, double Offset = 0,
    double Multiplier = 1, ProjectileHitScope Scope = ProjectileHitScope.Projectile)
{
    public bool ExcludeContactTarget { get; init; }
    /// <summary>A contact area that needs a successful enemy hit and never triggers on terrain.</summary>
    public bool RequiresEnemyHit { get; init; }
    /// <summary>Radius sampled with the number of completed ground bounces at the impact.</summary>
    public Func<int, double>? RadiusForGroundBounce { get; init; }
    /// <summary>Radius sampled with the projectile's total travelled distance in cells at the impact.</summary>
    public Func<double, double>? RadiusForTravel { get; init; }
    /// <summary>Angular limit from the cone axis. Zero keeps radial coverage.</summary>
    public double ConeHalfAngle { get; init; }
    public double ConeAxisRotation { get; init; }
    public double ConeAxisStep { get; init; }
    /// <summary>Start at the actor's centre on enemy contacts, or at the impact point on terrain.</summary>
    public bool CentreOnContactTarget { get; init; }
    public int CentreOnContactTargetBelowSize { get; init; }
    public bool IncludeTargetSize { get; init; }
    public bool RequireOpenAreaEndpoint { get; init; }
    /// <summary>The terminal impact supplies the direct victim's damage profile.</summary>
    public bool ReplacesDirectContact { get; init; } = true;
    /// <summary>Lower placement radius; offset is the upper radius.</summary>
    public double MinimumOffset { get; init; }
    /// <summary>Place one independently sampled centre in each angular sector.</summary>
    public bool SectorPlacement { get; init; }
    /// <summary>Creates an independent placement stream from a fresh action-derived slot.</summary>
    public Func<ProjectileEntity, int, Func<float>>? NativePlacementRandom { get; init; }
    /// <summary>Skip an offset centre whose path crosses blocked projectile terrain.</summary>
    public bool RespectTerrain { get; init; }
    /// <summary>Delay from the triggering contact to the first area, in simulation quanta.</summary>
    public long Delay { get; init; }
    /// <summary>Simulation quanta between generated areas; terrain-skipped centres consume no time.</summary>
    public long Interval { get; init; }
    /// <summary>Candidate angles tried per sector before it is omitted. Every failure draws once more, as in the
    /// client's decrement-before-test counter.</summary>
    public int PlacementAttempts { get; init; } = 1;
    /// <summary>Percent chance, rolled once per group (always sampled when set), of one more area.</summary>
    public int? ExtraCountChancePercent { get; init; }
    /// <summary>Emit through a per-update timer: one area per runtime update when due, adding Interval and keeping
    /// overdue time without catching up (the client's cluster timer).</summary>
    public bool UpdateTimer { get; init; }
}
public sealed record ProjectilePulseRecipe(string Stage, double Radius, long Interval)
{
    /// <summary>Whether each selected hit uses area damage modifiers.</summary>
    public bool AreaDamage { get; init; } = true;
    public ProjectileHitRule? HitRule { get; init; }
}
public sealed record ProjectileSteeringRecipe(long TargetInterval, long TurnInterval, double MaximumTurn,
    Func<ProjectileEntity, long, ProjectileVector?> Direction);
public sealed record ProjectileEmissionRecipe(ProjectileProfile Child, bool Radial = false, long Interval = 0,
    bool RandomDirections = false, Func<ProjectileEntity, ProjectileVector>? BaseDirection = null)
{
    /// <summary>Wait this long after the parent's end before emitting (Arrow Nova's rain delay).</summary>
    public long Delay { get; init; }
    /// <summary>Distribute ordered children across this half-open interval in simulation quanta.</summary>
    public long LaunchWindow { get; init; }
    /// <summary>Adapts the parent's release data once for each group of child projectiles.</summary>
    public Func<object?, object?>? ChildPayload { get; init; }
    public bool ExcludeImpactTarget { get; init; }
    /// <summary>Continuing siblings prefer chain targets the group has neither met nor picked.</summary>
    public bool ShareChainTargets { get; init; }
    /// <summary>Stop a travel recipe after this many emitted groups. Null keeps emitting until the flight ends.</summary>
    public int? TravelGroups { get; init; }
    /// <summary>Emit children on continuing enemy contacts (chain, fork, split, pierce) as well as terminal stops.</summary>
    public bool EmitOnContinueContact { get; init; }
    public IReadOnlySet<ProjectileEndReason>? EndReasons { get; init; }
    /// <summary>The cell where each child lands, from the projectile that ended, the child's place in its group and
    /// its number in the whole use (the first projectiles have the first numbers). The child flies there and not
    /// <see cref="ProjectileProfile.Range"/> cells along its direction. It keeps the direction of the first flight in
    /// <see cref="ProjectileUse.FirstDirection"/>.</summary>
    public Func<ProjectileEntity, int, int, ProjectileVector>? ChildTarget { get; init; }
    /// <summary>Emit these children only when this predicate holds for the projectile whose end or contact triggered them.</summary>
    public Func<ProjectileEntity, bool>? EmitIf { get; init; }
    /// <summary>Optional individually timed groups emitted after the parent stops.</summary>
    public IReadOnlyList<(long Delay, int Count)>? Waves { get; init; }
}
public sealed record ProjectileFormRecipe(double Distance, double SpeedMultiplier, int Pierce,
    double DamageMultiplier = 1);
public sealed record ProjectileSplitFormRecipe(double SpeedMultiplier, int Pierce)
{
    public string? Metadata { get; init; }
    public bool PreservePierce { get; init; }
    public bool HidePredictedVisual { get; init; }
    public int? ContactCells { get; init; }
    public ProjectileAreaRecipe? EndArea { get; init; }
}
public sealed record ProjectileTargetedRecipe(string Stage, int Count, double Radius);

/// <summary>The client's volley (0x141bb3e30 with 0x141bb39b0's stats). A nova (0x141bbbf90) puts projectile i at
/// i × 2π / count from the aim. A fan (0x141bbc1c0) steps <see cref="FixedDegrees"/> / (count − 1) when set, otherwise
/// atan(k × <see cref="Width"/> / aim distance), at most min(2π, k × 120°) / (count − 1) and at least 0.1428 rad, with
/// k = 1 + <see cref="SpreadPercent"/> / 100 (live 2026-10-31: 175 Spark volleys).</summary>
public sealed record ProjectileNativeVolley
{
    /// <summary>total_projectile_spread_angle_override, else 60 world units; in cells.</summary>
    public double Width { get; init; } = 60 / 10.869565;
    /// <summary>fixed_projectile_spread; −1 (projectile_remove_default_spread) sends every projectile along the aim.</summary>
    public int FixedDegrees { get; init; }
    /// <summary>multiple_projectiles_projectile_spread_+%.</summary>
    public int SpreadPercent { get; init; }
    public bool Nova { get; init; }
    /// <summary>The host's seeded direction of each projectile from the aim (random_projectile_direction, 0x141bbbd10).</summary>
    public IReadOnlyList<double>? Angles { get; init; }

    public double Angle(int index, int count, double distance)
    {
        if (Angles is { } angles) return angles[index];
        if (Nova) return index * (6.28318f / count);
        if (count <= 1) return 0;
        double step;
        if (FixedDegrees != 0) step = Math.Max(FixedDegrees, 0) * 0.017453292 / (count - 1);
        else
        {
            double k = (SpreadPercent + 100) / 100.0;
            step = Math.Max(Math.Min(Math.Atan(k * Width / Math.Max(.001, distance)),
                Math.Min(2 * Math.PI, k * 2.0943952) / (count - 1)), .14279968);
        }
        return (index - (count - 1) / 2.0) * step;
    }
}

/// <summary>Initial launch points on either side of the emitter, measured in cells.</summary>
public sealed record ProjectileParallelOrigins(int PointsPerSide, double Lateral, double Forward)
{
    public bool PierceFirst { get; init; }
    public bool ForkSecond { get; init; }
    public bool ReturnThird { get; init; }
    public int ChainFourth { get; init; }

    internal ProjectileProfile AtPoint(ProjectileProfile profile, int point) => Math.Abs(point) switch
    {
        1 when PierceFirst && !profile.CannotPierce => profile with { Pierce = -1 },
        2 when ForkSecond && !profile.CannotFork && profile.Fork == 0 => profile with { Fork = 1 },
        3 when ReturnThird && !profile.CannotReturn => profile with { Returns = true },
        4 when ChainFourth != 0 && !profile.CannotChain => profile with
        {
            Chain = (int)Math.Clamp((long)profile.Chain + ChainFourth, 0, int.MaxValue)
        },
        _ => profile,
    };

    internal (int Point, int Index, int Count)[] Distribution(int count)
    {
        int points = Math.Clamp(PointsPerSide, 0, count);
        int each = count / (2 * points + 1), extras = count % (2 * points + 1);
        var layout = new (int Point, int Index, int Count)[count];
        int next = 0;
        void Add(int point, int group)
        {
            for (int i = 0; i < group; i++) layout[next++] = (point, i, group);
        }
        Add(0, each + extras % 2);
        for (int k = 1; k <= points && next < count; k++)
        {
            int group = each + (k <= extras / 2 ? 1 : 0);
            Add(k, group);
            Add(-k, group);
        }
        return layout;
    }
}

/// <summary>A self-steering flight (Spark's wander): the host's source picks every leg, as the client does for the
/// projectiles it draws itself, so the server's flight is the one on screen.</summary>
public interface IProjectileLegs
{
    /// <summary>Seconds this flight can live, read when the first leg is ready.</summary>
    double Lifetime { get; }
    ProjectileLeg First(ProjectileVector from, ProjectileVector aim);
    /// <summary>Use the launch speed selected for this projectile when the path needs it.</summary>
    ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed) => First(from, aim);
    /// <summary>The leg after the last one ended (<paramref name="blocked"/> false) or terrain stopped it.</summary>
    ProjectileLeg Next(ProjectileVector from, bool blocked);
    /// <summary>Whether an enemy hit triggers the next leg before Pierce/Fork/Chain/Return.</summary>
    bool TurnsOnEnemy => false;
    /// <summary>When <see cref="NextTurn"/> returns null, end the flight instead of continuing infinitely.</summary>
    bool EndsAfterLegs => false;
    /// <summary>Optional turn step with an optional secondary projectile emitted at the turn.</summary>
    ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked) => new ProjectileLegTurn(Next(from, blocked));
    /// <summary>Clone remaining leg state for a continuation child (such as Split).</summary>
    IProjectileLegs? Continue(ProjectileVector direction) => null;
}
public readonly record struct ProjectileLeg(ProjectileVector Target, double Speed);
public readonly record struct ProjectileLegTurn(ProjectileLeg Leg, ProjectileProfile? SecondaryProfile = null,
    ProjectileVector SecondaryDirection = default);

/// <summary>Terrain clearance and launch height for flights that move in discrete grid steps at a fixed height.</summary>
public readonly record struct ProjectileTerrainSteps(int Clearance, int LaunchHeight);

/// <summary>Resolved stage parameters. Counts and restrictions are resolved before a use is released.</summary>
public sealed record ProjectileProfile(string Id)
{
    public int Count { get; init; } = 1;
    public double SpreadRadians { get; init; } = Math.PI / 6;
    /// <summary>Null infers circular emission from a spread of at least one full turn.</summary>
    public bool? CircularSpread { get; init; }
    /// <summary>Sample each launch direction within the spread instead of placing an evenly spaced fan.</summary>
    public bool RandomSpread { get; init; }
    /// <summary>The client's own volley, for projectiles the client draws itself. Overrides <see cref="SpreadRadians"/>.</summary>
    public ProjectileNativeVolley? NativeVolley { get; init; }
    public ProjectileParallelOrigins? ParallelOrigins { get; init; }
    /// <summary>Zero keeps a fixed fan; positive values widen it as aim approaches the emitter.
    /// The host adopts/calibrates the reference distance, independently of projectile count.</summary>
    public double AimSpreadDistance { get; init; }
    public double Speed { get; init; } = 100;
    /// <summary>Constant acceleration in cells per second squared.</summary>
    public double Acceleration { get; init; }
    /// <summary>Maximum flight distance of one movement instance, in cells (10 cells = 1 m): the client caps direct
    /// flight at 150 cells = 15 m. The Gateway seeds this from <c>system_settings.projectile_maximum_range_cells</c>;
    /// fork, chain and split start a new movement instance with a fresh budget.</summary>
    public double Range { get; init; } = 150;
    /// <summary>Bounce the flight off terrain in a random direction in the half-plane away from the wall
    /// (with per-bounce and all-bounce travel budgets, in cells) instead of the mirror bounce; the bounce count
    /// comes from <see cref="TerrainBounces"/>. The direction depends on the use's seed, not on the runtime, and a
    /// flight with <see cref="Legs"/> drops them at its first such bounce.</summary>
    public bool BounceRandomly { get; init; }
    public double BounceMaxLegCells { get; init; }
    public double BounceMaxTotalCells { get; init; }
    public double Radius { get; init; } = 4;
    /// <summary>The client's object contact, for projectiles it draws itself: its Projectiles.dat row's
    /// max(CollisionRadius, CollisionCandidateRadius). Set, a flight cell contacts an actor whose Chebyshev cell distance
    /// is at most this plus the actor's <see cref="ProjectileActor.Size"/>, and <see cref="Radius"/> is not used for actors.</summary>
    public int? ContactCells { get; init; }
    public ProjectileTerrainSteps? TerrainSteps { get; init; }
    /// <summary>Symmetric speed variation sampled for each initial launch with no explicit speed.</summary>
    public int SpeedVariationPercent { get; init; }
    public int AngleByAimDistanceDegrees { get; init; }
    public int AngleVarianceDegrees { get; init; }
    public long Lifetime { get; init; } = 1200000;
    public long SequentialDelay { get; init; }
    public bool ShareSequentialHits { get; init; }
    public bool DirectDamage { get; init; } = true;
    public int Pierce { get; init; }
    public int Fork { get; init; }
    /// <summary>The distance from each flight's launch at which it spends a fork without needing a target.</summary>
    public double ForkAfterDistance { get; init; }
    /// <summary>Half of the client's fork fan: two children at center -/+ 45 degrees (Agents/docs/re/projectiles/continuation-and-memory.md §8).</summary>
    public double ForkAngleRadians { get; init; } = Math.PI / 4;
    public bool PierceAllAfterFork { get; init; }
    public bool PierceAllAfterChain { get; init; }
    /// <summary>When positive, projectiles pierce all targets within this distance (cells) from launch without spending pierce count.</summary>
    public double PierceAllNearbyDistance { get; init; }
    /// <summary>"X% chance for an additional Projectile when Forking" (Greater Fork): the extra child flies straight
    /// ahead between the fork's two.</summary>
    public int ForkExtraProjectileChancePercent { get; init; }
    public Func<ProjectileEntity, int>? ForkExtraProjectileRoll { get; init; }
    public Func<ProjectileEntity, ProjectileVector>? CoincidentReturnOffset { get; init; }
    public int Chain { get; init; }
    public int Split { get; init; }
    public double ChainRange { get; init; } = 60;
    /// <summary>When provided, keeps split targeting independent of modifiers to chain range.</summary>
    public double? SplitRange { get; init; }
    public bool Returns { get; init; }
    public int ReturnChancePercent { get; init; }
    /// <summary>The host's 0–99 return roll of each initial projectile, for projectiles the client rolls itself; null
    /// rolls once for the whole use.</summary>
    public IReadOnlyList<int>? ReturnRolls { get; init; }
    public double ReturnSpeedMultiplier { get; init; } = 1;
    public double ReturnOvershoot { get; init; }
    /// <summary>Null retains unlimited return contacts; zero admits no return contacts.</summary>
    public int? ReturnHitLimit { get; init; }
    /// <summary>When set, limits outbound contact attempts while flight continues to its endpoint.</summary>
    public int? OutboundHitLimit { get; init; }
    public bool ReturnOnDistance { get; init; } = true;
    public bool IgnoreTerrainOnReturn { get; init; }
    /// <summary>Return-phase grant; CannotPierce still overrides it.</summary>
    public bool PierceAllOnReturn { get; init; }
    public bool ExcludeTurnaroundTarget { get; init; }
    /// <summary>Skip contacts denied by direct-hit admission before running contact stages.</summary>
    public bool SkipDeniedReturnContacts { get; init; }
    /// <summary>Skip outbound contacts denied by direct-hit admission before running contact stages.</summary>
    public bool SkipDeniedContacts { get; init; }
    public bool RememberMissedContacts { get; init; }
    /// <summary>After the first shot, ignore enemies already touching the projectile at launch.</summary>
    public bool SkipFollowUpLaunchContacts { get; init; }
    public bool CannotPierce { get; init; }
    public bool CannotFork { get; init; }
    public bool CannotChain { get; init; }
    public bool CannotChainFromEnemies { get; init; }
    public bool CannotSplit { get; init; }
    public bool CannotReturn { get; init; }
    public bool StopOnEnemy { get; init; }
    public int TerrainBounces { get; init; }
    /// <summary>When true, a mirror terrain bounce resets remaining leg distance to <see cref="Range"/>.</summary>
    public bool RefreshRangeOnTerrainBounce { get; init; }
    /// <summary>When true, a mirror terrain bounce increments the bounce hit phase and clears contact memory
    /// so rebounds can re-hit enemies.</summary>
    public bool ResetHitsOnTerrainBounce { get; init; }
    /// <summary>Chance (0-100) that a terrain collision redirects the projectile to a nearby enemy instead of ending,
    /// from "Projectiles have X% chance to be able to Chain when colliding with terrain"; one terrain chain per
    /// projectile.</summary>
    public int TerrainChainChance { get; init; }
    public ProjectileHitRule HitRule { get; init; } = new();
    /// <summary>Optional direct-hit admission during return. Null inherits HitRule.</summary>
    public ProjectileHitRule? ReturnHitRule { get; init; }
    public ProjectileAreaRecipe? LaunchArea { get; init; }
    public ProjectileAreaRecipe? EndArea { get; init; }
    public IReadOnlySet<ProjectileEndReason>? EndAreaReasons { get; init; }
    /// <summary>Emit an allowed end area before a successful return turnaround; end emissions stay deferred.</summary>
    public bool EndAreaOnReturnTurnaround { get; init; }
    public ProjectileAreaRecipe? ContactArea { get; init; }
    /// <summary>The contact area supplies the direct victim's damage profile.</summary>
    public bool ContactAreaReplacesDirectContact { get; init; }
    public bool ContactAreaOnReturn { get; init; } = true;
    public bool ContactAreaOnForceWall { get; init; }
    /// <summary>Suppress outbound terminal areas after actor contacts, including terrain contact areas.</summary>
    public bool TerminalAreaRequiresNoContact { get; init; }
    public ProjectileEmissionRecipe? EndEmission { get; init; }
    public ProjectileEmissionRecipe? TravelEmission { get; init; }
    public ProjectilePulseRecipe? Pulse { get; init; }
    public ProjectileSteeringRecipe? Steering { get; init; }
    /// <summary>Linear increase to the contact multiplier over this flight's lifetime, as a percentage.</summary>
    public int LifetimeDamageGainPercent { get; init; }
    public bool Lobbed { get; init; }
    /// <summary>A lobbed flight may resolve an enemy impact before its intended landing.</summary>
    public bool LobbedEnemyContacts { get; init; }
    /// <summary>A lobbed arc's apex in Positioned marker steps above the straight start-to-end line; the client's
    /// mortar template is 40. Arrow Nova's payload is fired high into the air, so it uses a much larger apex.</summary>
    public double ArcHeight { get; init; } = 40;
    public int GroundChains { get; init; }
    public double GroundBounceDistance { get; init; } = 20;
    public bool RandomGroundBounceDirection { get; init; }
    /// <summary>Reuse each projectile's resolved <see cref="Range"/> for ground-chain bounces instead of
    /// <see cref="GroundBounceDistance"/>.</summary>
    public bool GroundBounceKeepsRange { get; init; }
    public ProjectileCountConsumer CountConsumer { get; init; }
    public ProjectileFormRecipe? FormChange { get; init; }
    public ProjectileSplitFormRecipe? SplitForm { get; init; }
    /// <summary>End the initial flight at its aim when within range. Split and fork children get their own range.</summary>
    public bool EndsAtAim { get; init; }
    public bool SplitOnTerrain { get; init; }
    public bool SplitAtEndOfRange { get; init; }
    /// <summary>Fill this skill's split count even when there are fewer available target actors.</summary>
    public bool SplitWithoutTargets { get; init; }
    public ProjectileTargetedRecipe? ContactTargets { get; init; }
    public long WanderInterval { get; init; }
    /// <summary>Each initial projectile's leg source, by its index in the volley. Null flies straight.</summary>
    public Func<int, IProjectileLegs>? Legs { get; init; }
    /// <summary>A legged flight ends this far from where it started; zero has no limit.</summary>
    public double LegLeash { get; init; }
    /// <summary>Total zig-zag direction changes before normal continuation/termination.</summary>
    public int ZigZags { get; init; }
    /// <summary>The server simulates this flight for damage but sends no object: the client draws it itself (Tornado
    /// Shot's terminal secondary arrows).</summary>
    public bool HideVisual { get; init; }
    /// <summary>Hide this child flight's object when its owner use is <c>ClientPredicted</c> (client-spawned Kinetic Bolt
    /// secondaries).</summary>
    public bool HidePredictedVisual { get; init; }
}

public sealed record ProjectileUse(ProjectileProfile Profile, ProjectileActorKey Owner, ProjectileActorKey Emitter,
    int Team, ProjectileVector Origin, ProjectileVector Aim)
{
    internal Func<int>? AllocateContinuationIndex { get; init; }
    internal bool EmittedAfterReturn { get; init; }
    public Func<bool>? CanEmit { get; init; }
    public ProjectileActorKey? ReturnAnchor { get; init; }
    /// <summary>A fixed return location that stays valid after the emitting object is removed.</summary>
    public ProjectileVector? ReturnPoint { get; init; }
    public ProjectileVector? ReturnAnchorFallback { get; init; }
    public ProjectileVector? ReturnPosition(IProjectileWorld world, long at) => ReturnPoint
        ?? (ReturnAnchor is { } key ? world.Actor(key, at)?.Position(at) : null)
        ?? ReturnAnchorFallback;
    /// <summary>Extra split children granted by the current direct-hit recipient.</summary>
    public Func<ProjectileActorKey, long, int>? TargetSplit { get; init; }
    /// <summary>The current recipient grants a pierce without using a point of the projectile's own pierce budget.</summary>
    public Func<ProjectileActorKey, bool>? TargetPierce { get; init; }
    public bool IgnoreForceWall { get; init; }
    /// <summary>The distance in cells a projectile must have travelled in all, parents included, before it can contact an
    /// enemy. Terrain, interactions and area hits are not affected.</summary>
    public double EnemyContactsFrom { get; init; }
    public object? Payload { get; init; }
    /// <summary>Optional initial-projectile snapshots; continuation children inherit their parent's selected payload.</summary>
    public IReadOnlyList<object?>? ProjectilePayloads { get; init; }
    /// <summary>Optional per-projectile destinations. Each initial flight ends at its destination; children retain
    /// their own continuation geometry. Used when the native action scatters target cells instead of directions.</summary>
    public IReadOnlyList<ProjectileVector>? ProjectileTargets { get; init; }
    /// <summary>The direction of the flight that a chain of <see cref="ProjectileEmissionRecipe.ChildTarget"/> children began with.</summary>
    public ProjectileVector? FirstDirection { get; init; }
    /// <summary>Optional aim chosen at each initial emission. The selected direction keeps the projectile's flight range.</summary>
    public Func<ProjectileVector, ProjectileVector?>? InitialAim { get; init; }
    /// <summary>Offset each initial projectile from the origin along its own launch direction.</summary>
    public double RadialLaunchOffset { get; init; }
    /// <summary>Optional per-projectile speeds in cells per second. Each initial flight uses its entry instead of
    /// <see cref="ProjectileProfile.Speed"/>.</summary>
    public IReadOnlyList<double>? ProjectileSpeeds { get; init; }
    public int Seed { get; init; } = 1;
    /// <summary>The client action sequence that released this use, for the native terminal RNG.</summary>
    public ushort Sequence { get; init; }
    /// <summary>The cast's repeats left at release, for the native terminal RNG.</summary>
    public uint RepeatsLeft { get; init; }
}

internal sealed class ProjectileChainTargets
{
    public readonly HashSet<ProjectileActorKey> Contacts = [];
    public readonly Dictionary<long, ProjectileActorKey> Reservations = [];
}

public sealed class ProjectileEntity
{
    internal ProjectileEntity(long id, long useId, long emissionId, long parent, ProjectileUse use,
        ProjectileVector position, ProjectileVector direction, long at)
    {
        Id = id; UseId = useId; EmissionId = emissionId; ParentId = parent; Use = use;
        SegmentOrigin = Position = position; Direction = direction.Unit; CreatedAt = at;
        Remaining = use.Profile.Range; Pierce = use.Profile.Pierce;
        Fork = use.Profile.Fork; Chain = use.Profile.Chain; Split = use.Profile.Split;
        TerrainBounces = use.Profile.TerrainBounces;
        TerrainChainChance = use.Profile.TerrainChainChance;
        GroundChains = use.Profile.GroundChains;
        BounceRandomly = use.Profile.BounceRandomly;
        BounceMaxLeg = use.Profile.BounceMaxLegCells;
        BounceMaxTotal = use.Profile.BounceMaxTotalCells;
        int seed = unchecked(use.Seed * 397 ^ (int)id);
        Random = new(seed);
        RandomSource = new(seed ^ 0x2d53a1b7);
        RewardRandomSource = new(seed ^ 0x5e418ac3);
        ReactionRandomSource = new(seed ^ 0x1a736d49);
        Speed = use.Profile.Speed;
        Acceleration = use.Profile.Acceleration;
        ExpiresAt = at + use.Profile.Lifetime;
    }
    public long Id { get; }
    public long UseId { get; }
    public long EmissionId { get; }
    public long ParentId { get; }
    public bool ContinuesFlight { get; internal init; }
    public ProjectileUse Use { get; }
    public ProjectileProfile Profile => Use.Profile;
    internal ProjectileVector SegmentOrigin { get; set; }
    public ProjectileVector Position { get; internal set; }
    public ProjectileVector Direction { get; internal set; }
    public ProjectileVector? ReturnAim { get; internal set; }
    public long CreatedAt { get; }
    /// <summary>Per-use emitter slot for terminal projectile randomness.</summary>
    public int ContinuationIndex { get; internal init; }
    public bool EmittedAfterReturn { get; internal init; }
    public int VolleyIndex { get; internal set; }
    public long ExpiresAt { get; internal set; }
    public int Phase { get; internal set; }
    public double Remaining { get; internal set; }
    public double Distance { get; internal set; }
    internal double DistanceAtSpawn;
    /// <summary>Distance flown since this entity spawned (a fork child starts with its own flight length).</summary>
    public double FlightDistance => Distance - DistanceAtSpawn;
    public double Speed { get; internal set; }
    // Immutable for this flight. Keep it with Speed so moving every flight after each contact
    // does not dereference two cold objects (Use.Profile) per movement step.
    internal readonly double Acceleration;
    public int Form { get; internal set; }
    public int GroundBounces { get; internal set; }
    public int ChainsRemaining => Chain;
    public int PiercesRemaining => Pierce;
    public int CompletedChains { get; internal set; }
    public int EnemiesPierced { get; internal set; }
    public int SuccessfulHits { get; internal set; }
    public double DamageMultiplier { get; internal set; } = 1;
    internal int Pierce, Fork, Chain, Split, TerrainBounces;
    internal int BouncePhase;
    internal bool BounceRandomly;
    internal ulong BounceKey;
    // Flights spawned from this one, so each gets its own BounceKey.
    internal int Continuations;
    internal double BounceMaxLeg;
    internal double BounceMaxTotal;
    internal bool SawFirstBounce;
    internal bool HasSplit;
    internal int TerrainChainChance;
    internal int GroundChains;
    internal int ReturnContacts = 0;
    internal int OutboundContacts = 0;
    internal ProjectileActorKey? TurnaroundTarget;
    internal long ChildEmission;
    internal int EmissionNumber;
    internal IProjectileLegs? Legs;
    public (ProjectileVector Start, ProjectileVector Target)? TerrainLeg { get; internal set; }
    internal ProjectileVector LegStart;
    internal bool LegLeashed;
    /// <summary>A legged flight stopped by terrain picks its next leg at once but moves from the next tick, as the
    /// client's does from its next frame; otherwise a blocked turn could repeat at one instant.</summary>
    internal long WaitUntil;
    internal readonly Random Random;
    public Random RandomSource { get; }
    public Random RewardRandomSource { get; }
    public Random ReactionRandomSource { get; }
    internal readonly HashSet<ProjectileActorKey> Contacts = [];
    internal ProjectileChainTargets? SharedChainTargets;
    internal readonly HashSet<long> Interactions = [];
    internal bool ContactedForceWall;
    /// <summary>Host state acquired from an augmenting surface and carried by the continuing flight.</summary>
    public object? Augmentation { get; set; }
    // The first actor this flight meets (its place in the step's actors, -1 for none, and when), as last worked out
    // (ProjectileRuntime.NextContact), with the runtime's contactEpoch and the flight's path then: kept while both stand.
    internal long ContactEpoch = -1, ContactAt, ContactEnd;
    internal int MoveIndex;
    internal long SweepFrom = -1; // Earliest possible contact given the last sweep's actor boxes.
    internal int ContactIndex = -1;
    internal ProjectileVector ContactFrom, ContactTo;
    // Clear straight terrain segment already traced in this terrainEpoch (no wall between TerrainOrigin and
    // TerrainOrigin + TerrainDirection * TerrainClearLength).
    internal long TerrainEpoch = -1;
    internal int TerrainPhase;
    internal ProjectileVector TerrainOrigin, TerrainDirection;
    internal double TerrainClearLength;

    // Freeze trigger-time flight state while sharing the use's chronological combat RNG streams.
    internal ProjectileEntity AreaSnapshot() => (ProjectileEntity)MemberwiseClone();
}

public sealed record ProjectileDamage(ProjectileEntity Projectile, ProjectileActorKey Target, long At, string Stage,
    ProjectileVector Position, double Multiplier = 1)
{
    public int Phase { get; } = Projectile.Phase;
    /// <summary>Selects the host's area offensive snapshot without changing direct-hit admission.</summary>
    public bool IsArea { get; init; }
    /// <summary>The flight collided with this actor, even when splash damage replaces its direct damage.</summary>
    public bool IsDirectContact { get; init; }
    /// <summary>Continuation selected for a successful direct hit, before spending its flight budget.</summary>
    public bool PiercesTarget { get; init; }
    public bool ForksAtTarget { get; init; }
}

public sealed record ProjectileEvent(ProjectileEventKind Kind, ProjectileEntity Projectile, long At,
    ProjectileVector Position, ProjectileEndReason? Reason = null, double Radius = 0, string? Stage = null)
{
    /// <summary>The enemy damaged by the final contact, when the projectile did not continue or return.</summary>
    public ProjectileActorKey? HitTarget { get; init; }
}

/// <summary>An optional fast path for hosts that already enumerate actors in contact order.</summary>
public interface IOrderedProjectileWorld : IProjectileWorld
{
    /// <summary>Fill the empty list with the current actors in ascending id, then generation order.
    /// The runtime reuses the list after resolving this contact. Do not retain it.</summary>
    void CollectActors(long from, long until, List<ProjectileActor> actors);

    /// <summary>Fill the empty list with nearby actors. The runtime snapshots it before the first hit.</summary>
    void CollectActorsNear(ProjectileVector centre, double radius, long at, List<ProjectileActor> actors) =>
        actors.AddRange(ActorsNear(centre, radius, at));
}

/// <summary>Presentation held until the next timed impact. Begin runs directly before admission.
/// Dispose retires the outstanding preview after impact or on cancellation, even if Begin never ran.</summary>
public interface IProjectileAreaPreview : IDisposable
{
    void Begin();
}

/// <summary>All methods run synchronously under the host's combat lock. Hit commits gameplay before returning.
/// Publish records presentation intents; it must not perform network IO or delay simulation.</summary>
public interface IProjectileWorld
{
    (int Y, int X, long Arrival) ContactScanOrder(ProjectileActor actor, long at)
    {
        var point = actor.Position(at);
        return ((int)Math.Round(point.Y) / 23, (int)Math.Round(point.X) / 23, 0);
    }
    bool IsOpenAreaEndpoint(ProjectileVector at) => true;
    IReadOnlyList<ProjectileActor> Actors(long from, long until);
    /// <summary>Looks up a single actor by key (e.g. a returning projectile's anchor) without scanning the area.</summary>
    ProjectileActor? Actor(ProjectileActorKey key, long at) => Actors(at, at).FirstOrDefault(a => a.Key == key);
    /// <summary>Actors that may come within <paramref name="radius"/> of <paramref name="centre"/> at <paramref name="at"/>.
    /// A host with a spatial grid overrides this so area explosions avoid scanning every actor in the instance.</summary>
    IReadOnlyList<ProjectileActor> ActorsNear(ProjectileVector centre, double radius, long at) => Actors(at, at);
    TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to);
    /// <summary>The terrain contact of one flight segment of <paramref name="projectile"/>. A host that models flight
    /// height (a shot aimed at higher ground) overrides it; area placement and target selection keep the plain trace.</summary>
    TerrainContact? TraceFlight(ProjectileEntity projectile, ProjectileVector from, ProjectileVector to) => TraceTerrain(from, to);
    IProjectileAreaPreview? PreviewArea(ProjectileEntity flight, ProjectileAreaRecipe recipe,
        ProjectileVector centre, ProjectileActorKey? excluded) => null;
    ProjectileHitResult Hit(ProjectileDamage damage);
    void Publish(ProjectileEvent value);
}

/// <summary>The client's per-update cluster timer (3.29.3c 0x141ac99c0): subtract the update's elapsed time; when
/// the timer is not positive, emit the next area and add the interval. One area per update, no catch-up, overdue time
/// kept; the update after the last area retires the group.</summary>
public sealed class ProjectileAreaTimer(long delay, long interval, int count)
{
    long timer = delay;
    public int Emitted { get; private set; }
    public bool Retired { get; private set; }
    public long Timer => timer;

    /// <summary>Advance by one update; returns the index of the area to emit now, if any.</summary>
    public int? Update(long elapsed)
    {
        if (Retired) return null;
        if (Emitted >= count) { Retired = true; return null; }
        timer -= elapsed;
        if (timer > 0) return null;
        timer += interval;
        return Emitted++;
    }
}
