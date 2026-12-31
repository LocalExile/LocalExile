using System.Runtime.CompilerServices;

namespace GameServer.Core.Projectiles;

/// <summary>A deterministic connection/instance-owned combat simulator. The caller serializes all access.
/// Simulation never awaits presentation. Global earliest contacts run before later contacts in other flights.</summary>
public sealed partial class ProjectileRuntime(IProjectileWorld world, IReadOnlyList<ProjectileInteraction>? areaInteractions)
{
    public ProjectileRuntime(IProjectileWorld world) : this(world, null) { }

    public const long QuantaPerSecond = 120000, TickQuanta = 4000;
    // Successive fractional steps can leave an inclusive tangent or area edge a few ulps outside the circle.
    const double CircleTolerance = 1e-9;
    // O(1) lookup by id + dense moving list (avoids SortedDictionary's per-foreach Stack<Node> allocations and O(log N) ops).
    readonly Dictionary<long, ProjectileEntity> projectiles = [];
    // Movement has no callbacks or ordering constraints. A dense list avoids walking the id tree or
    // copying the heap's (flight, time, id) entries for every flight at every contact in ReadyToRun builds.
    readonly List<ProjectileEntity> moving = [];
    readonly PriorityQueue<Action, (long At, long Order)> scheduled = new();
    readonly ProjectileHitLedger ledger = new();
    readonly Dictionary<long, (ProjectileEntity Flight, IProjectileAreaPreview? Preview)> pendingAreas = [];
    readonly HashSet<long> pendingEmissions = [];
    readonly HashSet<long> activeGroups = [];
    long sequence, commandSequence, terrainEpoch;
    // Counts every moment a hit-ledger group can stop being active: a flight, emission, child emission or delayed area
    // leaving its set, or a group that resolves at once and never enters one (impacts, targeted hits, immediate areas).
    // The ledger is pruned only when this moved, because otherwise no key can have become stale.
    long removals, prunedAt;
    public long Now { get; private set; }
    public Func<Action, Action>? WrapScheduled { get; set; }
    public IReadOnlyCollection<ProjectileEntity> Projectiles => projectiles.Values;
    /// <summary>Changes on a new flight or scheduled operation, even at the same instant.</summary>
    public (long Flight, long Command) Activity => (sequence, commandSequence);
    public bool InFlight(long id) => projectiles.ContainsKey(id);
    public static long Time(double seconds) => checked((long)Math.Round(seconds * QuantaPerSecond));

    public void Schedule(long at, Action command)
    {
        if (at < Now) throw new ArgumentOutOfRangeException(nameof(at), "Cannot insert a command in committed history.");
        if (WrapScheduled is { } wrap) command = wrap(command);
        scheduled.Enqueue(command, (at, ++commandSequence));
    }

    public long Release(ProjectileUse use)
    {
        Validate(use.Profile);
        if (!double.IsFinite(use.EnemyContactsFrom) || use.EnemyContactsFrom < 0)
            throw new ArgumentOutOfRangeException(nameof(use), "EnemyContactsFrom must be finite and non-negative.");
        if (use.ProjectilePayloads is { } payloads && payloads.Count != use.Profile.Count)
            throw new ArgumentException("Payload count must match initial projectile count.", nameof(use));
        if (use.ProjectileTargets is { } targets)
        {
            if (targets.Count != use.Profile.Count)
                throw new ArgumentException("Target count must match initial projectile count.", nameof(use));
            if (use.Profile.Acceleration < 0)
            {
                double minSpeed = use.Profile.Speed * (1 - use.Profile.SpeedVariationPercent / 100d);
                foreach (var target in targets)
                    if (minSpeed * minSpeed + 2 * use.Profile.Acceleration * (target - use.Origin).Length <= 1e-6)
                        throw new ArgumentOutOfRangeException(nameof(use), "Decelerating projectile must keep positive speed to its target.");
            }
        }
        if (use.ProjectileSpeeds is { } speeds)
        {
            if (speeds.Count != use.Profile.Count)
                throw new ArgumentException("Speed count must match initial projectile count.", nameof(use));
            foreach (double s in speeds)
                if (!double.IsFinite(s) || s <= 0
                    || use.Profile.Acceleration < 0 && s * s + 2 * use.Profile.Acceleration * use.Profile.Range <= 1e-6)
                    throw new ArgumentOutOfRangeException(nameof(use), "Per-projectile speed must be finite and positive across its range.");
        }
        long useId = ++sequence, emission = ++sequence;
        // One sample per released use, independent of spread, damage and child RNG streams.
        int returnRoll = new Random(unchecked(use.Seed * 397 ^ (int)useId ^ 0x3172c85d)).Next(100);
        var unresolved = use.Profile;
        use = use with { Profile = ResolveReturn(use.Profile, returnRoll),
            AllocateContinuationIndex = use.Profile.EndEmission is null && !Aims(use.Profile.TravelEmission)
                ? null : ContinuationSlots(use.Profile.Count) };

        static Func<int> ContinuationSlots(int next) => () => next++;
        // Whether the recipe or one of its children's asks for a child's number in the use.
        static bool Aims(ProjectileEmissionRecipe? e) => e is not null
            && (e.ChildTarget is not null || Aims(e.Child.EndEmission) || Aims(e.Child.TravelEmission));
        bool independentSeries = use.Profile.SequentialDelay > 0 && !use.Profile.ShareSequentialHits && use.Profile.Count > 1;
        var launchArea = use.Profile.LaunchArea;
        if (!independentSeries && launchArea is { } area && use.CanEmit?.Invoke() != false)
        {
            var direction = (use.Aim - use.Origin).Unit;
            Area(new ProjectileEntity(++sequence, useId, ++sequence, 0, use, use.Origin, direction, Now), area);
        }
        var random = use.Profile.RandomSpread ? new Random(unchecked(use.Seed * 397 ^ (int)useId)) : null;
        var speedRandom = use.ProjectileSpeeds is null && use.Profile.SpeedVariationPercent > 0
            ? new Random(unchecked(use.Seed * 397 ^ (int)useId ^ 0x4e79da25)) : null;
        var distanceAngleRandom = use.Profile.AngleByAimDistanceDegrees != 0
            ? new Random(unchecked(use.Seed * 397 ^ (int)useId ^ 0x21ae)) : null;
        var angleRandom = use.Profile.AngleVarianceDegrees != 0
            ? new Random(unchecked(use.Seed * 397 ^ (int)useId ^ 0x1b26)) : null;
        int count = use.Profile.Count;
        double spread = use.Profile.SpreadRadians;
        if (spread is > 0 and < Math.PI && use.Profile.AimSpreadDistance > 0)
            spread = 2 * Math.Atan(Math.Tan(spread / 2) * use.Profile.AimSpreadDistance
                / Math.Max(.001, (use.Aim - use.Origin).Length));
        var ray = use.Aim - use.Origin;
        var forward = ray.Unit;
        var parallel = use.Profile.ParallelOrigins;
        var layout = parallel?.Distribution(count);
        bool sharedSeries = use.Profile.SequentialDelay > 0 && use.Profile.ShareSequentialHits && count > 1;
        if (sharedSeries) pendingEmissions.Add(emission);
        for (int i = 0; i < count; i++)
        {
            var (point, slot, groupCount) = layout?[i] ?? (0, i, count);
            double angle = use.Profile.NativeVolley is { } volley ? volley.Angle(slot, groupCount, ray.Length)
                : random is not null ? spread * (random.NextDouble() - .5) : groupCount <= 1 ? 0 : spread *
                (slot / (double)((use.Profile.CircularSpread ?? spread >= Math.Tau) ? groupCount : groupCount - 1) - .5);
            if (distanceAngleRandom is not null && ray.Length > .0092)
            {
                double width = Math.Max(5, use.Profile.AngleByAimDistanceDegrees * (100 - ray.Length) / 100);
                int samples = distanceAngleRandom.Next(1, 4);
                double sum = 0;
                for (int sample = 0; sample < samples; sample++)
                    sum += distanceAngleRandom.NextDouble() - .5;
                angle += sum / samples * width * Math.PI / 180;
            }
            if (angleRandom is not null)
                angle += (angleRandom.NextDouble() - .5) * use.Profile.AngleVarianceDegrees * Math.PI / 180;
            var direction = forward.Rotate(angle);
            long group = independentSeries && i > 0 ? ++sequence : emission;
            var projectileUse = use.ProjectilePayloads is { } snapshots
                ? use with { Payload = snapshots[i], ProjectilePayloads = null } : use;
            var origin = use.Origin;
            if (use.RadialLaunchOffset > 0)
            {
                origin += direction * use.RadialLaunchOffset;
                projectileUse = projectileUse with { Origin = origin, Aim = origin + direction * use.Profile.Range };
            }
            if (point != 0 && parallel is not null)
            {
                origin += new ProjectileVector(forward.Y, -forward.X) * (point * parallel.Lateral)
                    + forward * (Math.Abs(point) * parallel.Forward);
                projectileUse = projectileUse with { Origin = origin, Aim = origin + ray };
            }
            if (unresolved.ReturnRolls is { } rolls)
                projectileUse = projectileUse with { Profile = ResolveReturn(unresolved, rolls[i]) };
            if (point != 0 && parallel is not null && projectileUse.Profile.Acceleration >= 0)
            {
                var adjusted = parallel.AtPoint(projectileUse.Profile, point);
                if (!ReferenceEquals(adjusted, projectileUse.Profile))
                    projectileUse = projectileUse with { Profile = adjusted };
            }
            if (use.ProjectileTargets is { } destinations)
            {
                var target = destinations[i];
                direction = (target - origin).Unit;
                projectileUse = projectileUse with { Aim = target, ProjectileTargets = null,
                    Profile = projectileUse.Profile with { Range = Math.Max(.001, (target - origin).Length) } };
            }
            if (use.ProjectileSpeeds is { } projectileSpeeds)
                projectileUse = projectileUse with { ProjectileSpeeds = null,
                    Profile = projectileUse.Profile with { Speed = projectileSpeeds[i] } };
            else if (speedRandom is not null)
            {
                double factor = 1 + (2 * speedRandom.NextDouble() - 1) * use.Profile.SpeedVariationPercent / 100d;
                projectileUse = projectileUse with { Profile = projectileUse.Profile with { Speed = projectileUse.Profile.Speed * factor } };
            }
            int index = i;
            void Emit()
            {
                if (sharedSeries && index == count - 1 && pendingEmissions.Remove(emission)) removals++;
                if (use.CanEmit?.Invoke() == false || point != 0 && world.TraceTerrain(use.Origin, origin) is not null) return;
                if (use.InitialAim?.Invoke(origin) is { } aim && double.IsFinite(aim.X) && double.IsFinite(aim.Y) && aim != origin)
                {
                    projectileUse = projectileUse with { Aim = aim, InitialAim = null };
                    direction = (aim - origin).Unit;
                }
                if (independentSeries && launchArea is { } cone)
                    Area(new ProjectileEntity(++sequence, useId, ++sequence, 0, projectileUse, origin, direction, Now), cone);
                Spawn(projectileUse, useId, group, 0, origin, direction, index: index);
            }
            if (use.Profile.SequentialDelay > 0 && i > 0) Schedule(Now + i * use.Profile.SequentialDelay, Emit);
            else Emit();
        }
        return useId;
    }

    static void Validate(ProjectileProfile p)
    {
        if (!Fires(p)) throw new ArgumentOutOfRangeException(nameof(p));
    }

    /// <summary>Whether the profile and those of the projectiles it emits can be released: a release with any other throws.</summary>
    public static bool IsValid(ProjectileProfile p) => Fires(p) && (p.NativeVolley?.Angles is not { } angles || angles.Count >= p.Count)
        && (p.EndEmission is not { } end || IsValid(end.Child)) && (p.TravelEmission is not { } travel || IsValid(travel.Child));

    static bool Fires(ProjectileProfile p)
    {
        double minSpeed = p.Speed * (1 - p.SpeedVariationPercent / 100d);
        if (p.Count is < 0 or > 256 || p.Count == 0 && p.LaunchArea is null || !double.IsFinite(p.Speed) || p.Speed <= 0
            || !double.IsFinite(p.Range) || p.Range <= 0 || !double.IsFinite(p.Radius) || p.Radius < 0
            || !double.IsFinite(p.ForkAfterDistance) || p.ForkAfterDistance < 0
            || !double.IsFinite(p.BounceMaxLegCells) || p.BounceMaxLegCells < 0
            || !double.IsFinite(p.BounceMaxTotalCells) || p.BounceMaxTotalCells < 0
            || p.Lifetime <= 0 || p.SequentialDelay < 0 || p.ReturnChancePercent is < 0 or > 100
            || !double.IsFinite(p.Acceleration)
            || p.Acceleration < 0 && (p.Returns || p.ReturnChancePercent > 0
                || p.Fork > 0 || p.Chain > 0 || p.Split > 0 || p.TerrainBounces > 0
                || p.GroundChains > 0 || p.TerrainChainChance > 0 || p.Legs is not null
                || minSpeed * minSpeed + 2 * p.Acceleration * p.Range <= 1e-6)
            || p.SpeedVariationPercent is < 0 or > 99
            || p.ReturnRolls is { } rolls && rolls.Count < p.Count
            || !double.IsFinite(p.ReturnSpeedMultiplier) || p.ReturnSpeedMultiplier <= 0
            || !double.IsFinite(p.ReturnOvershoot) || p.ReturnOvershoot < 0 || p.ReturnHitLimit < 0 || p.OutboundHitLimit < 0
            || p.Steering is { } s && (s.TargetInterval < s.TurnInterval || s.TurnInterval <= 0
                || !double.IsFinite(s.MaximumTurn) || s.MaximumTurn <= 0 || s.MaximumTurn > Math.PI))
            return false;
        foreach (var area in new[] { p.LaunchArea, p.ContactArea, p.EndArea, p.SplitForm?.EndArea })
            if (area is { Delay: < 0 } or { Interval: < 0 } or { ConeHalfAngle: < 0 or > Math.PI }
                || area is not null && (!double.IsFinite(area.ConeHalfAngle)
                    || !double.IsFinite(area.ConeAxisRotation) || !double.IsFinite(area.ConeAxisStep)))
                return false;
        return true;
    }

    static ProjectileProfile ResolveReturn(ProjectileProfile profile, int roll) => profile with
    {
        Returns = !profile.CannotReturn && (profile.Returns || roll < profile.ReturnChancePercent),
        // Child emissions share this use's roll; continuation children already share its profile.
        EndEmission = profile.EndEmission is { } end ? end with { Child = ResolveReturn(end.Child, roll) } : null,
        TravelEmission = profile.TravelEmission is { } travel ? travel with { Child = ResolveReturn(travel.Child, roll) } : null
    };

    ProjectileEntity Spawn(ProjectileUse use, long useId, long emission, long parent,
        ProjectileVector position, ProjectileVector direction, ProjectileEntity? continuing = null, bool split = false,
        int index = 0, bool fork = false, ProjectileChainTargets? sharedChainTargets = null, double initialDistance = 0)
    {
        var splitForm = split ? use.Profile.SplitForm : null;
        if (splitForm is { } form && (form.Metadata is not null || form.ContactCells is not null || form.EndArea is not null || form.HidePredictedVisual))
        {
            var profile = use.Profile;
            use = use with { Profile = profile with
            {
                Id = form.Metadata ?? profile.Id,
                ContactCells = form.ContactCells ?? profile.ContactCells,
                EndArea = form.EndArea ?? profile.EndArea,
                HidePredictedVisual = form.HidePredictedVisual || profile.HidePredictedVisual,
            } };
        }
        var p = new ProjectileEntity(++sequence, useId, emission, parent, use, position, direction, Now)
        {
            VolleyIndex = index, ContinuationIndex = split ? use.AllocateContinuationIndex?.Invoke() ?? index : index,
            EmittedAfterReturn = use.EmittedAfterReturn,
            HasSplit = split || continuing?.HasSplit == true,
            SharedChainTargets = sharedChainTargets ?? continuing?.SharedChainTargets,
            ContinuesFlight = continuing is not null, Distance = initialDistance,
        };
        // Named by the use and its place in it, never by the runtime's flight counter: a party's copy of the shot is
        // released in another runtime and must take the same random bounces.
        p.BounceKey = continuing is null ? BounceHash((uint)use.Seed, index)
            : BounceHash(continuing.BounceKey, continuing.Continuations++);
        projectiles.Add(p.Id, p);
        p.MoveIndex = moving.Count;
        moving.Add(p);
        if (activeSearch is { TrackFlights: true } search) search.Pending.Add(p);
        if (continuing is { } previous)
        {
            // Fork and split start a new movement instance: the client caps each instance separately (150 units =
            // 15 m), so the child gets a fresh range budget while the total travelled distance keeps accumulating.
            p.Remaining = p.Profile.Range; p.Distance = p.DistanceAtSpawn = previous.Distance;
            p.ExpiresAt = previous.ExpiresAt;
            p.Speed = previous.Speed; p.Form = previous.Form; p.DamageMultiplier = previous.DamageMultiplier;
            p.CompletedChains = previous.CompletedChains; p.EnemiesPierced = previous.EnemiesPierced;
            p.SuccessfulHits = previous.SuccessfulHits;
            p.OutboundContacts = previous.OutboundContacts;
            p.Phase = previous.Phase; p.BouncePhase = previous.BouncePhase; p.ReturnContacts = previous.ReturnContacts;
            p.TurnaroundTarget = previous.TurnaroundTarget;
            p.Pierce = fork && p.Profile.PierceAllAfterFork && !p.Profile.CannotPierce ? -1 : previous.Pierce;
            p.Fork = previous.Fork; p.Chain = previous.Chain; p.Split = 0;
            p.ContactedForceWall = previous.ContactedForceWall;
            p.Augmentation = previous.Augmentation;
            // A random bounce's clone keeps the executed bounces (continuation-and-memory.md §9): the count left, and
            // whether the first is past (then its next one consumes the whole travel).
            if (p.BounceRandomly)
            {
                p.TerrainBounces = previous.TerrainBounces;
                p.SawFirstBounce = previous.SawFirstBounce;
            }
            p.Contacts.UnionWith(previous.Contacts); p.Interactions.UnionWith(previous.Interactions);
        }
        if (splitForm is not null)
        {
            p.Form = 1; p.Speed *= splitForm.SpeedMultiplier;
            if (!splitForm.PreservePierce) p.Pierce = splitForm.Pierce;
        }
        // A lobbed child still lands at the use's aim, never past it.
        if (p.Profile.Lobbed || (p.Profile.EndsAtAim && continuing is null)) p.Remaining = Math.Max(.001, Math.Min(p.Remaining, (use.Aim - position).Length));
        if (continuing is null && p.Profile.Legs is { } legs)
        {
            p.Legs = legs(index); p.LegStart = position;
            // The first leg aims where the volley put this projectile's aim point, at the use's aim distance.
            var legAim = p.Legs.EndsAfterLegs && (use.Aim - use.Origin).Length <= 1e-6
                ? position + direction
                : position + direction * (use.Aim - use.Origin).Length;
            var first = p.Legs.First(position, legAim, p.Speed);
            p.ExpiresAt = Now + Time(p.Legs.Lifetime);
            StartLeg(p, first, publish: false);
        }
        else if (split && continuing is { } cont && p.Profile.Legs is not null && cont.Legs?.Continue(direction) is { } continuedLegs)
        {
            p.Legs = continuedLegs; p.LegStart = position;
            StartLeg(p, continuedLegs.First(position, position + direction * p.Profile.Range), publish: false);
        }
        Publish(ProjectileEventKind.Spawn, p);
        StartStages(p);
        return p;
    }

    public void AdvanceTo(long until)
    {
        if (until < Now) throw new ArgumentOutOfRangeException(nameof(until));
        terrainEpoch++;
        var search = Interlocked.Exchange(ref spareSearch, null) ?? new ContactSearch();
        var outer = activeSearch;
        activeSearch = search;
        try
        {
            while (true)
            {
                while (scheduled.TryPeek(out _, out var due) && due.At <= Now)
                {
                    contactEpoch++;
                    terrainEpoch++;
                    scheduled.Dequeue()();
                }
                if (projectiles.Count == 0)
                {
                    if (Now == until) break;
                    Now = scheduled.TryPeek(out _, out var idleNext) ? Math.Min(until, idleNext.At) : until;
                    continue;
                }
                long horizon = Math.Min(until, (Now / TickQuanta + 1) * TickQuanta);
                if (scheduled.TryPeek(out _, out var next)) horizon = Math.Min(horizon, next.At);
                var actors = search.Actors(world, Now, horizon);
                // Every projectile used to sort the same actors and evaluate their walks repeatedly.
                // This snapshot lasts only until the next contact/scheduled callback: deaths, new actors
                // and motion changes from a hit are read again on the very next simulation iteration.
                bool track = KeepContacts && projectiles.Count >= 8
                    && Interactions.Count == 0 && search.TrackAreaWalls(areaInteractions);
                if (search.Take(actors, Now, horizon, IndexActorsFrom, track, terrainEpoch)) contactEpoch++;
                Contact? first = FirstContact(horizon, search);
                // The upper bound is inclusive: another flight may have a contact at the same instant.
                if (first is null && Now == until) break;
                long at = first?.At ?? horizon;
                // Contacts sharing a quantum still resolve one at a time, but no flight moves between them.
                if (at != Now)
                {
                    double seconds = (at - Now) / (double)QuantaPerSecond;
                    foreach (var p in moving) Move(p, Now, seconds);
                    Now = at;
                }
                if (first is { } contact)
                {
                    Resolve(contact, actors, search);
                    if (track && projectiles.ContainsKey(contact.Projectile.Id)) search.Pending.Add(contact.Projectile);
                }
            }
        }
        finally
        {
            contactEpoch++;
            activeSearch = outer;
            search.Release();
            spareSearch = search;
        }
        // Detached delayed areas still need the triggering flight's phase-specific admission history.
        if (ledger.Count > 0 && removals != prunedAt)
        {
            prunedAt = removals;
            activeGroups.Clear();
            for (int i = 0; i < moving.Count; i++)
            {
                var p = moving[i];
                activeGroups.Add(p.Id);
                activeGroups.Add(p.EmissionId);
                activeGroups.Add(p.ChildEmission);
            }
            foreach (var (p, _) in pendingAreas.Values)
            {
                activeGroups.Add(p.Id);
                activeGroups.Add(p.EmissionId);
                activeGroups.Add(p.ChildEmission);
            }
            foreach (var id in pendingEmissions) activeGroups.Add(id);
            ledger.RetainGroups(activeGroups);
        }
    }

    readonly record struct Contact(long At, ProjectileEntity Projectile, ProjectileActor? Target,
        ProjectileEndReason? End, ProjectileVector Normal, ProjectileInteraction? Interaction = null,
        ProjectileVector? TerrainPoint = null) : IComparable<Contact>
    {
        public int CompareTo(Contact other)
        {
            int c = At.CompareTo(other.At);
            if (c != 0) return c;
            c = Projectile.Id.CompareTo(other.Projectile.Id);
            return c != 0 ? c : (Target?.Key.Id ?? 0).CompareTo(other.Target?.Key.Id ?? 0);
        }
    }

    readonly record struct ActorMotion(ProjectileActor Actor, ProjectileVector From, ProjectileVector To);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Move(ProjectileEntity p, long now, double seconds)
    {
        if (p.WaitUntil > now) return;
        double distance = Math.Min(p.Remaining, TravelDistance(p, seconds));
        p.Speed = Math.Max(0, p.Speed + seconds * p.Acceleration);
        p.Position += p.Direction * distance;
        p.Remaining -= distance;
        p.Distance += distance;
    }

    static double TravelDistance(ProjectileEntity p, double seconds)
    {
        if (p.Acceleration < 0) seconds = Math.Min(seconds, -p.Speed / p.Acceleration);
        return seconds * (p.Speed + .5 * p.Acceleration * seconds);
    }

    static double TravelSeconds(ProjectileEntity p, double distance) =>
        p.Acceleration == 0 ? distance / p.Speed
            : 2 * distance / (p.Speed + Math.Sqrt(Math.Max(0, p.Speed * p.Speed + 2 * p.Acceleration * distance)));

    // A step commits just one contact. Search changed flights first, then only the flights that can still beat
    // or tie the best time. A deferred time never decides a contact: the winning sweep always uses this step.
    Contact? FirstContact(long horizon, ContactSearch search)
    {
        Contact? first = null;
        if (!search.TrackFlights)
        {
            for (int i = 0; i < moving.Count; i++) Check(moving[i]);
            return first;
        }
        search.Prepare(moving, Now);
        var pending = search.Pending;
        var deferred = search.Deferred;
        foreach (var p in pending) Check(p);
        while (deferred.TryPeek(out _, out var next) && (first is null || next.At < first.Value.At
            || next.At == first.Value.At && next.Id < first.Value.Projectile.Id))
        {
            var p = deferred.Dequeue();
            pending.Add(p);
            Check(p);
        }
        // Leave flights without a useful bound in the next step's scan. Resolve puts the winner back if it lives.
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var p = pending[i];
            if (p != first?.Projectile)
            {
                if (p.SweepFrom < Now) continue;
                deferred.Enqueue(p, (p.SweepFrom, p.Id));
            }
            pending[i] = pending[^1];
            pending.RemoveAt(pending.Count - 1);
        }
        return first;

        void Check(ProjectileEntity p)
        {
            // An immediate contact already beats any higher id. A repeating flight still has to
            // forget actors it has left, even if it cannot win this step.
            if (search.TrackFlights && first is { } winner && winner.At == Now && winner.Projectile.Id < p.Id
                && DirectHitRule(p).Repeat == ProjectileRepeat.Once)
            {
                p.SweepFrom = Now;
                return;
            }
            if (NextContact(p, horizon, search) is { } c && (first is null || c.CompareTo(first.Value) < 0)) first = c;
        }
    }

    Contact? NextContact(ProjectileEntity p, long horizon, ContactSearch search)
    {
        p.SweepFrom = -1;
        long actorHorizon = horizon;
        var fork = p.WaitUntil > Now ? null : ForkContact(p, horizon);
        if (fork is { } timedFork) horizon = timedFork.At;
        if (p.WaitUntil > Now)
            return p.ExpiresAt <= horizon ? new(p.ExpiresAt, p, null, ProjectileEndReason.Lifetime, default) : null;
        long end = Math.Min(horizon, p.ExpiresAt);
        long rangeEnd = Now + (long)Math.Ceiling(TravelSeconds(p, Math.Max(0, p.Remaining)) * QuantaPerSecond);
        end = Math.Min(end, rangeEnd);
        Contact? best = end == p.ExpiresAt ? new(end, p, null, ProjectileEndReason.Lifetime, default)
            : end == rangeEnd ? new(end, p, null, p.Profile.Lobbed ? ProjectileEndReason.Landing
                : p.Phase == 0 ? ProjectileEndReason.Distance : ProjectileEndReason.Returned, default) : null;
        if (fork is { } split && best is null)
            best = split;
        else if (best is { End: ProjectileEndReason.Landing } && p.Phase > 0)
            best = best.Value with { End = ProjectileEndReason.Returned };
        double stepSeconds = (end - Now) / (double)QuantaPerSecond;
        double distance = Math.Min(p.Remaining, p.Acceleration == 0 ? p.Speed * (end - Now) / QuantaPerSecond
            : TravelDistance(p, stepSeconds));
        var to = p.Position + p.Direction * distance;
        if (best is { End: ProjectileEndReason.Fork, TerrainPoint: { } forkAt })
        {
            to = forkAt;
            distance = (to - p.Position).Length;
        }
        double travelSeconds = p.Acceleration == 0 ? stepSeconds : Math.Min(stepSeconds, TravelSeconds(p, distance));
        var curve = p.Direction * (.5 * p.Acceleration * travelSeconds * travelSeconds);
        long TimeAtDistanceFraction(double fraction) => Now + (long)Math.Ceiling(p.Acceleration == 0
            ? (end - Now) * fraction : TravelSeconds(p, distance * fraction) * QuantaPerSecond);
        if (!(p.Phase > 0 && p.Profile.IgnoreTerrainOnReturn) && TraceFlightCached(p, p.Position, to) is { } wall)
        {
            double fraction = Math.Clamp(wall.Fraction, 0, 1);
            best = new(TimeAtDistanceFraction(fraction), p, null,
                ProjectileEndReason.Terrain, wall.Normal, TerrainPoint: wall.StopPosition ?? p.Position + (to - p.Position) * fraction);
        }
        int? contactLimit = p.Phase == 0 ? p.Profile.OutboundHitLimit : p.Profile.ReturnHitLimit;
        int contacts = p.Phase == 0 ? p.OutboundContacts : p.ReturnContacts;
        bool contactsEnemies = p.Profile.DirectDamage && (!p.Profile.Lobbed || p.Profile.LobbedEnemyContacts)
            && (contactLimit is not int limit || contacts < limit);
        bool freeFlight = best is null || best.Value.End is ProjectileEndReason.Distance or ProjectileEndReason.Lifetime;
        if (Interactions.Count != 0) ConsiderInteractions(Interactions);
        if (areaInteractions is { Count: > 0 }) ConsiderInteractions(areaInteractions);

        void ConsiderInteractions(IReadOnlyList<ProjectileInteraction> surfaces)
        {
            for (int i = 0; i < surfaces.Count; i++)
            {
                var surface = surfaces[i];
                if (surface.Capacity <= 0 || p.Interactions.Contains(surface.Id)
                    || (surface.Team is int team && team != p.Use.Team)
                    || (surface.Kind == ProjectileInteractionKind.ForceWall
                        && (!contactsEnemies || p.ContactedForceWall || p.Use.IgnoreForceWall))) continue;
                if (Crossing(p.Position, to, surface) is not double fraction) continue;
                long at = TimeAtDistanceFraction(fraction);
                if (at < surface.StartsAt || at >= surface.EndsAt) continue;
                if (best is null || at < best.Value.At || (at == best.Value.At && best.Value.Interaction is { } other
                    && surface.Id < other.Id))
                    best = new(at, p, null, null, default, surface, p.Position + (to - p.Position) * fraction);
            }
        }

        if (!contactsEnemies) return best;
        if (p.Distance < p.Use.EnemyContactsFrom - CircleTolerance)
        {
            // No enemy is contacted yet: stop where that ends, so that the next sweep starts there.
            double closed = p.Use.EnemyContactsFrom - p.Distance;
            if (closed > p.Remaining) return best;
            double opensIn = Math.Max(1, Math.Ceiling(TravelSeconds(p, closed) * QuantaPerSecond));
            if (opensIn > end - Now) return best;
            long at = Now + (long)opensIn;
            return best is null || at < best.Value.At ? new(at, p, null, null, default) : best;
        }
        var directRule = DirectHitRule(p);
        bool skipDenied = p.Phase == 0 ? p.Profile.SkipDeniedContacts || p.Profile.OutboundHitLimit is not null
            : p.Profile.SkipDeniedReturnContacts || p.Profile.ReturnHitLimit is not null;
        // The client's contact (0x141e4b3a0, 11-skills.md): Chebyshev cells against reach + the actor's size, with
        // cells centred on integers, so the square's half-width is half a cell wider.
        int? cells = p.Profile.ContactCells;
        var motion = search.Motion;
        // The first actor the flight meets, by itself: the earliest contact, and of several at one instant the first in
        // the actors' order. It is set against the flight's own end, terrain and walls below.
        Contact? hit = null;
        int met = -1;
        // With the actor where it is at the horizon (or still at its start), a contact needs the actor near the path:
        // only those are looked at, in the same order (ContactSearch). For an earlier end, include
        // any actor that may leave its box and only defer if all its bounds hold.
        bool straight = end == actorHorizon || end == Now;
        // A range end rounded up to this horizon can fall a quantum earlier after another move.
        bool bounded = straight && end != rangeEnd || search.CanBoundShortFlights();
        bool bound = search.TrackFlights && bounded && p.Acceleration == 0
            && freeFlight && directRule.Repeat == ProjectileRepeat.Once;
        double earliest = bound ? search.FirstWall(p.Position, to) : 1;
        if (straight && KeepContacts && p.ContactEpoch == contactEpoch && p.ContactEnd == end && p.ContactFrom == p.Position && p.ContactTo == to)
        {
            // Worked out in an earlier step of this instant, and nothing it came from has changed (contactEpoch).
            if (p.ContactIndex >= 0) hit = new(p.ContactAt, p, motion[p.ContactIndex].Actor, null, default);
        }
        else
        {
            double reach = cells is int most ? most + search.MaxSize + .5 : p.Profile.Radius + search.MaxRadius;
            if (search.Near(p.Position, to, reach, !straight, out var near))
            {
                ForgetLeft(p, search, cells, directRule);
                foreach (int i in near) Sweep(i);
            }
            else
            {
                if (search.UsedSweep) ForgetLeft(p, search, cells, directRule);
                for (int i = 0; i < search.Count; i++) Sweep(i);
            }
            if (bound)
            {
                p.SweepFrom = Now + Math.Max(0, (long)Math.Floor((end - Now) * earliest) - 1);
                if (!straight) { p.ContactTo = to; p.ContactEpoch = -1; }
            }
            if (straight)
                (p.ContactEpoch, p.ContactEnd, p.ContactFrom, p.ContactTo, p.ContactIndex, p.ContactAt) =
                    (contactEpoch, end, p.Position, to, met, hit?.At ?? 0);
        }
        // Terrain wins coincident contact. An actor at the range endpoint still receives its contact.
        if (hit is { } actorHit && (best is null || actorHit.At < best.Value.At
            || (actorHit.At == best.Value.At && best.Value.End != ProjectileEndReason.Terrain && best.Value.Target is null)))
            return hit;
        return best;

        void Sweep(int index)
        {
            ref readonly var sweep = ref motion[index];
            var actor = sweep.Actor;
            if (actor.Team == p.Use.Team || actor.Key == p.Use.Owner || actor.Key == p.TurnaroundTarget) return;
            if (cells is not null && actor.Size < 0) return;
            double reach = cells is int c ? c + actor.Size + .5 : p.Profile.Radius + actor.Radius + CircleTolerance;
            var gap = p.Position - sweep.From;
            if (p.Contacts.Contains(actor.Key) && directRule.Repeat != ProjectileRepeat.Once
                && (cells is null ? gap.Length : Math.Max(Math.Abs(gap.X), Math.Abs(gap.Y))) > reach + .001)
                p.Contacts.Remove(actor.Key);
            if (p.Contacts.Contains(actor.Key)) return;
            if (bound)
            {
                double entry = cells is null && sweep.From == sweep.To
                    ? ProjectileGeometry.Contact(gap, to - sweep.To, reach + ContactSearch.Slack) ?? double.PositiveInfinity
                    : ContactSearch.Earliest(p.Position, to, in sweep, reach);
                if (entry < earliest)
                {
                    // This emission has already hit the actor. A Once rule cannot reopen while the
                    // flight lives, even when many sibling arrows still overlap the same target.
                    if (skipDenied && !ledger.CanHit(directRule.Scope == ProjectileHitScope.Projectile ? p.Id : p.EmissionId,
                        HitPhase(p), "direct", actor.Key, Now, p.CreatedAt, directRule)) return;
                    earliest = entry;
                }
            }
            // Near expiry/range ends can precede horizon; use that exact walk position, not an
            // interpolation across a bend in the actor's path.
            var endPosition = end == actorHorizon ? sweep.To : end == Now ? sweep.From : actor.Position(end);
            var endGap = to - endPosition;
            long at;
            if (p.Acceleration != 0 && stepSeconds > 0 && endPosition != sweep.From)
            {
                var actorTravel = (endPosition - sweep.From) * (travelSeconds / stepSeconds);
                var linear = to - p.Position - curve - actorTravel;
                if (ProjectileGeometry.AcceleratedContact(gap, linear, curve, reach, cells is not null) is not double t) return;
                at = Now + (long)Math.Ceiling(t * travelSeconds * QuantaPerSecond);
            }
            else
            {
                if (Math.Min(gap.X, endGap.X) > reach || Math.Max(gap.X, endGap.X) < -reach
                    || Math.Min(gap.Y, endGap.Y) > reach || Math.Max(gap.Y, endGap.Y) < -reach) return;
                double? t = cells is null ? ProjectileGeometry.Contact(gap, endGap, reach)
                    : ProjectileGeometry.SquareContact(gap, endGap, reach);
                if (t is not double f) return;
                at = endPosition == sweep.From ? TimeAtDistanceFraction(f)
                    : Now + (long)Math.Ceiling((end - Now) * f);
            }
            if (Now == p.CreatedAt && at == p.CreatedAt && p.VolleyIndex > 0 && p.Profile.SkipFollowUpLaunchContacts)
            {
                p.Contacts.Add(actor.Key);
                return;
            }
            if (skipDenied && !ledger.CanHit(directRule.Scope == ProjectileHitScope.Projectile ? p.Id : p.EmissionId,
                HitPhase(p), "direct", actor.Key, at, p.CreatedAt, directRule)) return;
            if (hit is null || at < hit.Value.At || at == hit.Value.At && hit.Value.Target is { } previous
                && world.ContactScanOrder(actor, at).CompareTo(world.ContactScanOrder(previous, at)) < 0)
            {
                hit = new(at, p, actor, null, default);
                met = index;
            }
        }
    }

    // A flight that may hit an actor again forgets it once it has left it, wherever the actor is now: the plain scan
    // does that as it passes each actor, so the near ones' scan does it here first for all of them.
    void ForgetLeft(ProjectileEntity p, ContactSearch search, int? cells, ProjectileHitRule directRule)
    {
        if (p.Contacts.Count == 0 || directRule.Repeat == ProjectileRepeat.Once) return;
        var keys = search.Keys;
        keys.Clear();
        keys.AddRange(p.Contacts);
        for (int ki = 0; ki < keys.Count; ki++)
        {
            var key = keys[ki];
            var (first, last) = search.Find(key);
            if (first <= last)
            {
                for (int i = first; i <= last; i++)
                {
                    ref readonly var sweep = ref search.Motion[i];
                    var actor = sweep.Actor;
                    if (actor.Team == p.Use.Team || actor.Key == p.Use.Owner || actor.Key == p.TurnaroundTarget) continue;
                    if (cells is not null && actor.Size < 0) continue;
                    double reach = cells is int c ? c + actor.Size + .5 : p.Profile.Radius + actor.Radius + CircleTolerance;
                    var gap = p.Position - sweep.From;
                    if ((cells is null ? gap.Length : Math.Max(Math.Abs(gap.X), Math.Abs(gap.Y))) > reach + .001)
                        p.Contacts.Remove(key);
                }
            }
            else if (search.UsedSweep && world.Actor(key, Now) is { } distant)
            {
                if (distant.Team == p.Use.Team || distant.Key == p.Use.Owner || distant.Key == p.TurnaroundTarget) continue;
                if (cells is not null && distant.Size < 0) continue;
                double reach = cells is int c ? c + distant.Size + .5 : p.Profile.Radius + distant.Radius + CircleTolerance;
                var gap = p.Position - distant.Position(Now);
                if ((cells is null ? gap.Length : Math.Max(Math.Abs(gap.X), Math.Abs(gap.Y))) > reach + .001)
                    p.Contacts.Remove(key);
            }
        }
    }

    // Only IProjectileSweepWorld implementations guarantee body-radius expansion in CollectActorsNear (matching
    // SelectChainTarget/HasSplitTarget's range + max(0, a.Size)); other IProjectileWorld hosts use world.Actors(Now, Now).
    IReadOnlyList<ProjectileActor> QueryActorsNear(ProjectileVector centre, double radius, ContactSearch search)
    {
        if (world is IProjectileSweepWorld sweepWorld)
        {
            search.ContinuationScratch.Clear();
            sweepWorld.CollectActorsNear(centre, radius, Now, search.ContinuationScratch);
            return search.ContinuationScratch;
        }
        return world.Actors(Now, Now);
    }

    void Resolve(Contact c, IReadOnlyList<ProjectileActor> actors, ContactSearch search)
    {
        var p = c.Projectile;
        bool usedSweep = search.UsedSweep;
        p.ContactEpoch = -1;
        p.SweepFrom = -1;
        if (c.TerrainPoint is { } point)
        {
            // Contact time is quantized upward, but geometry must stay on the surface. Otherwise
            // fast reflected/split flights can start inside the blocked cell and die immediately.
            double excess = (p.Position - point).Dot(p.Direction);
            p.Distance -= excess; p.Remaining += excess; p.Position = point;
        }
        if (c.Interaction is { } interaction)
        {
            var wallActors = usedSweep && interaction.Kind == ProjectileInteractionKind.ForceWall && !p.Profile.CannotChain
                ? QueryActorsNear(p.Position, p.Profile.ChainRange, search)
                : actors;
            Interact(p, interaction, wallActors);
            return;
        }
        if (c.Target is null && c.End is null) return; // Enemy contacts open here (ProjectileUse.EnemyContactsFrom).
        if (c.Target is { } target)
        {
            p.Contacts.Add(target.Key);
            if (p.SharedChainTargets is { } shared)
            {
                shared.Reservations.Remove(p.Id);
                shared.Contacts.Add(target.Key);
            }
            if (p.Phase > 0) p.ReturnContacts++;
            else p.OutboundContacts++;
            bool targetPierces = !p.Profile.CannotPierce && !p.Profile.StopOnEnemy
                && (p.Use.TargetPierce?.Invoke(target.Key) == true
                    || (p.Profile.PierceAllNearbyDistance > 0 && p.Distance <= p.Profile.PierceAllNearbyDistance));
            int splitBonus = p.Profile is { DirectDamage: true, CannotSplit: false, StopOnEnemy: false } && !p.HasSplit
                ? Math.Clamp(p.Use.TargetSplit?.Invoke(target.Key, Now) ?? 0, 0, 256) : 0;
            bool splitImpact = p.Split > 0 && p.Profile is { CannotSplit: false, StopOnEnemy: false, SplitWithoutTargets: true }
                && p.Profile.EndAreaReasons?.Contains(ProjectileEndReason.Split) == true;
            var targetPos = target.Position(Now);
            double splitRange = p.Profile.SplitRange ?? p.Profile.ChainRange;
            double chainRange = p.Profile.ChainRange;
            IReadOnlyList<ProjectileActor>? preHitNear = null;
            IReadOnlyList<ProjectileActor> PreHitContinuationActors(double range) =>
                usedSweep ? (preHitNear ??= QueryActorsNear(targetPos, Math.Max(range, Math.Max(splitRange, chainRange)), search)) : actors;
            var terminal = p.Profile.EndArea is { ReplacesDirectContact: true } endArea
                && (splitImpact || AllowsEndArea(p, ProjectileEndReason.Enemy) && splitBonus == 0
                    && !CanContinue(p, PreHitContinuationActors(Math.Max(splitRange, chainRange)), targetPierces, targetPos)
                    && ReturnDestination(p, ProjectileEndReason.Enemy) is null)
                ? endArea : null;
            var contactArea = p.Phase == 0 || p.Profile.ContactAreaOnReturn ? p.Profile.ContactArea : null;
            ProjectileVector? centre = contactArea is { } contactRecipe
                && (contactRecipe.CentreOnContactTarget || contactRecipe.CentreOnContactTargetBelowSize > 0
                    && target.Size < contactRecipe.CentreOnContactTargetBelowSize) ? targetPos : null;
            var contactDamage = terminal ?? (p.Profile.ContactAreaReplacesDirectContact ? contactArea : null);
            // Contact modifiers follow the same priority as Continue. A split takes precedence over pierce and fork.
            bool pierces = targetPierces || !p.Profile.CannotPierce
                && (p.Pierce != 0 || p.Phase > 0 && p.Profile.PierceAllOnReturn);
            bool forks = !pierces && !p.Profile.CannotFork && p.Fork > 0;
            if ((pierces || forks) && (p.Profile.StopOnEnemy
                || p.Phase == 0 && (p.Profile.OutboundHitLimit is not null || p.Legs is { TurnsOnEnemy: true })
                || splitBonus > 0 || p.Split > 0 && !p.Profile.CannotSplit
                    && (p.Profile.SplitWithoutTargets || HasSplitTarget(p, PreHitContinuationActors(splitRange), splitRange, targetPos))))
                pierces = forks = false;
            var result = Damage(p, target, contactDamage?.Stage ?? "direct", multiplier: contactDamage?.Multiplier ?? 1,
                admissionStage: "direct", isArea: contactDamage is not null, isDirectContact: true,
                pierces: pierces, forks: forks);
            if (result == ProjectileHitResult.Miss) return;
            if (contactArea is not null && (!contactArea.RequiresEnemyHit || result == ProjectileHitResult.Hit))
                Area(p, contactArea, contactArea.ExcludeContactTarget ? target.Key : null, centre);
            if (result == ProjectileHitResult.Hit && p.Profile.ContactTargets is { } strikes)
                TargetedHits(p, target, strikes);
            if (result != ProjectileHitResult.Hit) splitBonus = 0;
            bool needsSplit = !p.Profile.CannotSplit && (p.Split > 0 || splitBonus > 0);
            bool needsChain = !p.Profile.CannotChain && p.Chain > 0;
            IReadOnlyList<ProjectileActor> postHitActors = needsSplit || needsChain
                ? QueryActorsNear(target.Position(Now), Math.Max(needsSplit ? splitRange : 0, needsChain ? chainRange : 0), search)
                : [];
            if (Continue(p, postHitActors, splitBonus, targetPierces, target))
            {
                if (p.Profile.EndEmission is { EmitOnContinueContact: true } emission
                    && (emission.EmitIf?.Invoke(p) ?? true))
                    EmitAfterEnd(p, emission, emission.ExcludeImpactTarget ? target.Key : null);
                return;
            }
            End(p, ProjectileEndReason.Enemy, victim: target.Key, hitTarget: result == ProjectileHitResult.Hit ? target.Key : null);
        }
        else if (c.End == ProjectileEndReason.Fork)
            ForkProjectiles(p, p.Direction);
        else if (c.End == ProjectileEndReason.Terrain && p.Legs is { } blockedLegs && p.Phase == 0
            && blockedLegs.NextTurn(p.Position + c.Normal * .001, blocked: true) is { } blockedTurn)
        {
            p.Position += c.Normal * .001;
            ApplyLegTurn(p, blockedTurn);
            p.WaitUntil = (Now / TickQuanta + 1) * TickQuanta;
        }
        else if (c.End == ProjectileEndReason.Distance && p.Legs is { } legs && p.Phase == 0 && !p.LegLeashed)
        {
            if (legs.NextTurn(p.Position, blocked: false) is { } turn)
                ApplyLegTurn(p, turn);
            else if (legs.EndsAfterLegs)
                End(p, ProjectileEndReason.Distance);
        }
        else if (c.End == ProjectileEndReason.Terrain)
        {
            p.SharedChainTargets?.Reservations.Remove(p.Id);
            if (AllowsTerminalArea(p) && (p.Phase == 0 || p.Profile.ContactAreaOnReturn)
                && p.Profile.ContactArea is { RequiresEnemyHit: false } area) Area(p, area);
            if (p.Profile.SplitOnTerrain && !p.Profile.CannotSplit && p.Split > 0)
            {
                p.Position += c.Normal * .001; // Children start on the incident side of the blocking surface.
                var splitActors = usedSweep ? QueryActorsNear(p.Position, p.Profile.SplitRange ?? p.Profile.ChainRange, search) : actors;
                if (Split(p, splitActors, p.Split, fill: true, terrainNormal: c.Normal)) return;
            }
            // "chance to be able to Chain when colliding with terrain": the Chain off the wall needs and spends one of the
            // projectile's remaining chains, and its target must be in sight of the point hit (as a terrain split's). Every
            // wall it meets with chains left may chain it again, and the client's terminal tries the Chain before a Bounce
            // (Agents/docs/re/projectiles/continuation-and-memory.md: eligibility 0x141bb0250, "Chain before Bounce").
            if (p.TerrainChainChance > 0 && !p.Profile.CannotChain && p.Chain > 0
                && SelectChainTarget(p, usedSweep ? QueryActorsNear(p.Position, p.Profile.ChainRange, search) : actors, p.Position + c.Normal * .001) is { } chainTarget
                && p.Random.Next(100) < p.TerrainChainChance)
            {
                p.Chain--;
                p.CompletedChains++;
                if (p.SharedChainTargets is { } shared) shared.Reservations[p.Id] = chainTarget.Key;
                if (p.Profile.PierceAllAfterChain && !p.Profile.CannotPierce) p.Pierce = -1;
                p.TerrainLeg = null;
                p.Position += c.Normal * .001;
                p.SegmentOrigin = p.Position;
                p.Direction = (chainTarget.Position(Now) - p.Position).Unit;
                p.Remaining = p.Profile.Range;
                Publish(ProjectileEventKind.Redirect, p);
            }
            else if (p.TerrainBounces > 0)
            {
                p.TerrainBounces--;
                p.TerrainLeg = null;
                p.SegmentOrigin = p.Position;
                double maxNormal = Math.Max(Math.Abs(c.Normal.X), Math.Abs(c.Normal.Y));
                bool validNormal = double.IsFinite(maxNormal) && maxNormal > 0;
                ProjectileVector unitNormal = validNormal
                    ? new ProjectileVector(c.Normal.X / maxNormal, c.Normal.Y / maxNormal).Unit
                    : default;
                double maxDir = Math.Max(Math.Abs(p.Direction.X), Math.Abs(p.Direction.Y));
                ProjectileVector reverseDir = double.IsFinite(maxDir) && maxDir > 0
                    ? new ProjectileVector(-p.Direction.X / maxDir, -p.Direction.Y / maxDir).Unit
                    : new(1, 0);
                if (p.BounceRandomly)
                {
                    // a random direction in the half-plane away from the wall (the client, with no variance stat, draws
                    // from the full circle; we keep a leg from starting into the wall). The leg is
                    // min(per bounce, all bounces - consumed), as Agents/docs/re/projectiles/continuation-and-memory.md
                    // §9.2 has it: the first bounce consumes nothing; a terrain bounce goes on as a clone without the
                    // baseline, so from the second one the whole travel since launch is consumed.
                    var n = validNormal ? unitNormal : reverseDir;
                    var remaining = p.BounceMaxTotal - (p.SawFirstBounce ? p.Distance : 0);
                    p.SawFirstBounce = true;
                    if (remaining <= 0)
                    {
                        End(p, c.End.Value, terrainNormal: c.Normal);
                        return;
                    }
                    var budget = Math.Min(p.BounceMaxLeg, remaining);
                    var perp = new ProjectileVector(-n.Y, n.X);
                    // Not p.Random: its seed holds the runtime's flight counter. The count left names the bounce.
                    var a = (BounceHash(p.BounceKey, p.TerrainBounces) >> 11) * (Math.PI / (1UL << 53)) - Math.PI / 2;
                    var dir = n * Math.Cos(a) + perp * Math.Sin(a);
                    if (!double.IsFinite(dir.X) || !double.IsFinite(dir.Y) || dir.Length <= 0)
                        dir = (p.Direction - n * (2 * p.Direction.Dot(n)));
                    if (!double.IsFinite(dir.X) || !double.IsFinite(dir.Y) || dir.Length <= 0) dir = n;
                    p.Direction = dir.Unit;
                    p.Position += n * .001;
                    p.Remaining = budget;
                    // The legs were drawn along the launch line: the flight goes on straight, on the bounce's budget.
                    p.Legs = null;
                    p.LegLeashed = false;
                    Publish(ProjectileEventKind.Redirect, p);
                    return;
                }
                ProjectileVector reflected = validNormal
                    ? p.Direction - unitNormal * (2 * p.Direction.Dot(unitNormal))
                    : reverseDir;
                bool validReflected = double.IsFinite(reflected.X) && double.IsFinite(reflected.Y)
                    && double.IsFinite(reflected.Length) && reflected.Length > 0;
                p.Direction = validReflected
                    ? reflected.Unit
                    : (validNormal ? unitNormal : reverseDir);
                p.Position += (validNormal ? unitNormal : p.Direction) * .001;
                if (p.Profile.RefreshRangeOnTerrainBounce) p.Remaining = p.Profile.Range;
                if (p.Profile.ResetHitsOnTerrainBounce)
                {
                    p.BouncePhase++;
                    p.Contacts.Clear();
                    p.TurnaroundTarget = null;
                }
                Publish(ProjectileEventKind.Redirect, p);
            }
            else End(p, c.End.Value, terrainNormal: c.Normal);
        }
        else if (c.End == ProjectileEndReason.Distance && p.Profile.SplitAtEndOfRange
            && !p.Profile.CannotSplit && p.Split > 0)
            Split(p, usedSweep ? QueryActorsNear(p.Position, p.Profile.SplitRange ?? p.Profile.ChainRange, search) : actors, p.Split, fill: true);
        else End(p, c.End!.Value);
    }

    // SplitMix64's finalizer over the key and the next number.
    static ulong BounceHash(ulong key, int next)
    {
        ulong z = unchecked(key * 0x100000001b3UL + (uint)next + 0x9e3779b97f4a7c15UL);
        z = unchecked((z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94d049bb133111ebUL);
        return z ^ (z >> 31);
    }

    void ApplyLegTurn(ProjectileEntity p, ProjectileLegTurn turn)
    {
        if (turn.SecondaryProfile is { } secondaryProfile)
        {
            var secondaryDir = turn.SecondaryDirection.Length > 0 ? turn.SecondaryDirection.Unit : p.Direction;
            var secondaryUse = p.Use with
            {
                Profile = secondaryProfile,
                Origin = p.Position,
                Aim = p.Position + secondaryDir * secondaryProfile.Range
            };
            var secondary = Spawn(secondaryUse, p.UseId, p.EmissionId, p.Id, p.Position, secondaryDir, continuing: p);
            secondary.Split = p.Split;
        }
        StartLeg(p, turn.Leg);
    }

    void StartLeg(ProjectileEntity p, ProjectileLeg leg, bool publish = true)
    {
        if (p.Profile.TerrainSteps is not null) p.TerrainLeg = (p.Position, leg.Target);
        var delta = leg.Target - p.Position;
        double length = delta.Length;
        p.SegmentOrigin = p.Position;
        if (length > 0) p.Direction = delta.Unit;
        p.Speed = leg.Speed; p.Remaining = length; p.LegLeashed = false;
        if (p.Profile.LegLeash > 0 && (leg.Target - p.LegStart).Length >= p.Profile.LegLeash)
        {
            // Where this leg crosses the leash circle around the start.
            var o = p.Position - p.LegStart;
            double b = o.Dot(p.Direction), c = o.Dot(o) - p.Profile.LegLeash * p.Profile.LegLeash;
            p.Remaining = Math.Clamp(-b + Math.Sqrt(Math.Max(0, b * b - c)), 0, length);
            p.LegLeashed = true;
        }
        if (publish) Publish(ProjectileEventKind.Redirect, p);
    }

    bool CanContinue(ProjectileEntity p, IReadOnlyList<ProjectileActor> actors, bool targetPierces, ProjectileVector contact) => !p.Profile.StopOnEnemy
        && (targetPierces || p.Phase == 0 && p.Profile.OutboundHitLimit is not null
            || p.Phase == 0 && p.Legs is { TurnsOnEnemy: true }
            || p.Phase > 0 && p.Profile.PierceAllOnReturn && !p.Profile.CannotPierce
            || (!p.Profile.CannotSplit && p.Split > 0 && (p.Profile.SplitWithoutTargets || HasSplitTarget(p, actors, p.Profile.SplitRange ?? p.Profile.ChainRange, contact)))
            || (!p.Profile.CannotPierce && p.Pierce != 0) || (!p.Profile.CannotFork && p.Fork > 0)
            || (!p.Profile.CannotChain && !p.Profile.CannotChainFromEnemies && p.Chain > 0 && SelectChainTarget(p, actors, contact: contact) is not null));

    bool HasSplitTarget(ProjectileEntity p, IReadOnlyList<ProjectileActor> actors, double range, ProjectileVector centre)
    {
        for (int i = 0; i < actors.Count; i++)
        {
            var a = actors[i];
            if (!a.CanBeSplitTarget || a.Team == p.Use.Team || p.Contacts.Contains(a.Key)
                || a.Key == p.Use.Owner || a.Key == p.TurnaroundTarget) continue;
            if ((a.Position(Now) - centre).Length <= range + Math.Max(0, a.Size)) return true;
        }
        return false;
    }

    ProjectileHitResult Damage(ProjectileEntity p, ProjectileActor target, string stage,
        long? group = null, ProjectileHitRule? rule = null, double multiplier = 1, string? admissionStage = null,
        bool isArea = false, int? admissionPhase = null, bool isDirectContact = false,
        bool pierces = false, bool forks = false)
    {
        rule ??= (admissionStage ?? stage) == "direct" ? DirectHitRule(p) : p.Profile.HitRule;
        long g = group ?? (rule.Scope == ProjectileHitScope.Projectile ? p.Id : p.EmissionId);
        contactEpoch++;
        var result = ProjectileHitResult.Blocked;
        int phase = admissionPhase ?? HitPhase(p);
        ledger.TryHit(g, phase, admissionStage ?? stage, target.Key, Now, p.CreatedAt, rule, () =>
        {
            if (p.Profile.LifetimeDamageGainPercent != 0)
            {
                long life = Math.Max(1, p.ExpiresAt - p.CreatedAt);
                multiplier *= Math.Max(0, 1 + p.Profile.LifetimeDamageGainPercent / 100d
                    * Math.Clamp((Now - p.CreatedAt) / (double)life, 0, 1));
            }
            result = world.Hit(new(p, target.Key, Now, stage, p.Position, multiplier * p.DamageMultiplier)
                { IsArea = isArea, IsDirectContact = isDirectContact, PiercesTarget = pierces, ForksAtTarget = forks });
            return result != ProjectileHitResult.Miss || p.Profile.RememberMissedContacts;
        });
        if (result == ProjectileHitResult.Hit)
        {
            p.SuccessfulHits++;
            world.Publish(new(ProjectileEventKind.Hit, p, Now, target.Position(Now), Stage: stage));
        }
        return result;
    }

    static int HitPhase(ProjectileEntity p) => p.BouncePhase * 2 + (p.Phase > 0 ? 1 : 0);

    static ProjectileHitRule DirectHitRule(ProjectileEntity p) =>
        p.Phase > 0 ? p.Profile.ReturnHitRule ?? p.Profile.HitRule : p.Profile.HitRule;

    bool Continue(ProjectileEntity p, IReadOnlyList<ProjectileActor> actors, int splitBonus, bool targetPierces, ProjectileActor target)
    {
        var victim = target.Key;
        var profile = p.Profile;
        if (profile.StopOnEnemy) return false;
        // Explicit contact budgets limit actor attempts, never the remaining flight.
        if (p.Phase == 0 && profile.OutboundHitLimit is not null) return true;
        int split = p.Split + Math.Min(splitBonus, Math.Max(0, 256 - p.Split));
        if (split > 0 && !profile.CannotSplit
            && Split(p, actors, split, profile.SplitWithoutTargets || splitBonus > 0, victim: victim, allowHistory: splitBonus > 0, centre: target.Position(Now))) return true;
        if (p.Phase == 0 && p.Legs is { TurnsOnEnemy: true } legs && legs.NextTurn(p.Position, blocked: false) is { } turn)
        {
            ApplyLegTurn(p, turn);
            return true;
        }
        bool piercesWithoutSpending = p.Phase > 0 && profile.PierceAllOnReturn || targetPierces;
        if (!profile.CannotPierce && (piercesWithoutSpending || p.Pierce != 0))
        {
            if (!piercesWithoutSpending && p.Pierce > 0) p.Pierce--;
            p.EnemiesPierced++;
            return true;
        }
        if (!profile.CannotFork && p.Fork > 0)
        {
            var axis = target.Position(Now) - p.SegmentOrigin;
            ForkProjectiles(p, axis.Length > 0 ? axis.Unit : p.Direction);
            return true;
        }
        if (!profile.CannotChain && !profile.CannotChainFromEnemies && p.Chain > 0
            && SelectChainTarget(p, actors, contact: target.Position(Now)) is { } next)
        {
            p.Chain--;
            p.CompletedChains++;
            if (p.SharedChainTargets is { } shared) shared.Reservations[p.Id] = next.Key;
            if (p.Profile.PierceAllAfterChain && !p.Profile.CannotPierce) p.Pierce = -1;
            p.SegmentOrigin = p.Position;
            p.Direction = (next.Position(Now) - p.Position).Unit;
            // A chain jump starts a new movement instance, so its 15 m cap is fresh; Distance stays total for Far Shot.
            p.Remaining = p.Profile.Range;
            Publish(ProjectileEventKind.Redirect, p);
            return true;
        }
        return false;
    }

    ProjectileActor? SelectChainTarget(ProjectileEntity p, IReadOnlyList<ProjectileActor> actors,
        ProjectileVector? terrainOrigin = null, ProjectileVector? contact = null)
    {
        var shared = p.SharedChainTargets;
        ProjectileActor? best = null;
        int bestPriority = int.MaxValue;
        double bestDist = double.PositiveInfinity;
        (int Y, int X, long Arrival) bestOrder = (int.MaxValue, int.MaxValue, long.MaxValue);
        uint bestId = uint.MaxValue;
        int bestGen = int.MaxValue;
        double range = p.Profile.ChainRange;
        var origin = contact ?? p.Position;
        var aim = p.Use.Aim;
        bool byAim = contact.HasValue;

        for (int i = 0; i < actors.Count; i++)
        {
            var a = actors[i];
            if (!a.CanBeChainTarget || a.Team == p.Use.Team || p.Contacts.Contains(a.Key)
                || a.Key == p.Use.Owner || a.Key == p.TurnaroundTarget) continue;
            var pos = a.Position(Now);
            double distFromOrigin = (pos - origin).Length;
            if (!(distFromOrigin <= range + Math.Max(0, a.Size))) continue;

            int priority = 0;
            if (shared is not null)
            {
                if (shared.Contacts.Contains(a.Key)) priority += 2;
                if (shared.Reservations.ContainsValue(a.Key)) priority += 1;
                if (priority > bestPriority) continue;
            }

            double dist = byAim ? (pos - aim).Length : distFromOrigin;
            if (!double.IsFinite(dist)) continue;
            if (priority == bestPriority)
            {
                if (dist > bestDist) continue;
                if (dist == bestDist)
                {
                    if (byAim)
                    {
                        var order = world.ContactScanOrder(a, Now);
                        if (order.CompareTo(bestOrder) >= 0) continue;
                        if (terrainOrigin is { } fromT && world.TraceTerrain(fromT, pos) is not null) continue;
                        best = a;
                        bestPriority = priority;
                        bestDist = dist;
                        bestOrder = order;
                        continue;
                    }
                    if (a.Key.Id > bestId || (a.Key.Id == bestId && a.Key.Generation >= bestGen)) continue;
                }
            }
            if (terrainOrigin is { } from && world.TraceTerrain(from, pos) is not null) continue;
            best = a;
            bestPriority = priority;
            bestDist = dist;
            if (byAim) bestOrder = world.ContactScanOrder(a, Now);
            else { bestId = a.Key.Id; bestGen = a.Key.Generation; }
        }
        return best;
    }

    IEnumerable<ProjectileActor> Nearby(ProjectileEntity p, IReadOnlyList<ProjectileActor> actors, double? range = null,
        bool allowHistory = false, ProjectileActorKey? exclude = null, ProjectileVector? centre = null) => actors
        .Where(a => a.Team != p.Use.Team && (allowHistory || !p.Contacts.Contains(a.Key)) && a.Key != exclude
            && a.Key != p.Use.Owner && a.Key != p.TurnaroundTarget
            && (a.Position(Now) - (centre ?? p.Position)).Length <= (range ?? p.Profile.ChainRange) + Math.Max(0, a.Size))
        .OrderBy(a => allowHistory && p.Contacts.Contains(a.Key))
        .ThenBy(a => (a.Position(Now) - (centre ?? p.Position)).Length).ThenBy(a => a.Key.Id).ThenBy(a => a.Key.Generation);

    bool Split(ProjectileEntity p, IReadOnlyList<ProjectileActor> actors, int count, bool fill,
        ProjectileVector? terrainNormal = null, ProjectileActorKey? victim = null, bool allowHistory = false, ProjectileVector? centre = null)
    {
        var origin = centre ?? p.Position;
        var targets = Nearby(p, actors, p.Profile.SplitRange, allowHistory, victim, origin)
            .Where(a => a.CanBeSplitTarget && (terrainNormal is null || world.TraceTerrain(p.Position, a.Position(Now)) is null))
            .Take(count).ToArray();
        if (targets.Length == 0 && !fill) return false;
        foreach (var other in targets)
            Spawn(p.Use, p.UseId, p.EmissionId, p.Id, origin, (other.Position(Now) - origin).Unit,
                continuing: p, split: true);
        if (fill)
            for (int i = targets.Length; i < count; i++)
            {
                double angle = p.Random.Next(7001) * (Math.Tau / 7000);
                var aim = new ProjectileVector(Math.Truncate(Math.Sin(angle) * 60), Math.Truncate(Math.Cos(angle) * 60));
                Spawn(p.Use, p.UseId, p.EmissionId, p.Id, origin, aim.Unit, continuing: p, split: true);
            }
        if (p.Profile.EndAreaReasons?.Contains(ProjectileEndReason.Split) == true
            && p.Profile.EndArea is { } area && AllowsEndArea(p, ProjectileEndReason.Split))
            Area(p, area, victim);
        End(p, ProjectileEndReason.Split, allowReturn: false);
        return true;
    }

    void ForkProjectiles(ProjectileEntity p, ProjectileVector axis)
    {
        var profile = p.Profile;
        p.Fork--;
        // Greater Fork's "chance for an additional Projectile when Forking": a third child straight ahead.
        if (profile.ForkExtraProjectileChancePercent > 0 && (profile.ForkExtraProjectileChancePercent >= 100
            || (profile.ForkExtraProjectileRoll?.Invoke(p) ?? p.Random.Next(100)) < profile.ForkExtraProjectileChancePercent))
            ContinueChild(p, axis);
        ContinueChild(p, axis.Rotate(profile.ForkAngleRadians));
        ContinueChild(p, axis.Rotate(-profile.ForkAngleRadians));
        End(p, ProjectileEndReason.Fork, allowReturn: false);
    }

    void ContinueChild(ProjectileEntity p, ProjectileVector direction)
    {
        Spawn(p.Use, p.UseId, p.EmissionId, p.Id, p.Position, direction, continuing: p, fork: true);
    }

    void End(ProjectileEntity p, ProjectileEndReason reason, bool allowReturn = true, ProjectileActorKey? victim = null,
        ProjectileVector? terrainNormal = null, ProjectileActorKey? hitTarget = null)
    {
        p.SharedChainTargets?.Reservations.Remove(p.Id);
        if (allowReturn && ReturnDestination(p, reason) is { } destination)
        {
            if (p.Profile.EndAreaOnReturnTurnaround && AllowsEndArea(p, reason) && p.Profile.EndArea is { } turnArea)
                Area(p, turnArea, victim);
            if (victim is { } contact && world.Actor(contact, Now) is { } actor)
                p.Position = actor.Position(Now);
            if (terrainNormal is { } normal) p.Position += normal * .001;
            p.Phase = 1; p.Contacts.Clear();
            if (p.Profile.ExcludeTurnaroundTarget) p.TurnaroundTarget = victim;
            if (!p.Profile.Lobbed && p.Profile.CoincidentReturnOffset is { } offset && SameCell(p.Position, destination))
            {
                destination = new(Math.Round(p.Position.X), Math.Round(p.Position.Y));
                p.Position = destination;
                destination += SameCell(p.Position, p.Use.Origin) && p.EnemiesPierced == 0
                    && p.CompletedChains == 0 && !p.ContinuesFlight
                    ? new ProjectileVector(Math.Round(-60 * p.Direction.X), Math.Round(-60 * p.Direction.Y))
                    : offset(p);
            }
            p.ReturnAim = destination;
            var delta = destination - p.Position;

            static bool SameCell(ProjectileVector a, ProjectileVector b) =>
                Math.Round(a.X) == Math.Round(b.X) && Math.Round(a.Y) == Math.Round(b.Y);
            p.SegmentOrigin = p.Position;
            p.Direction = delta.Unit; p.Remaining = Math.Max(.001, delta.Length + p.Profile.ReturnOvershoot);
            p.Speed *= p.Profile.ReturnSpeedMultiplier;
            Publish(ProjectileEventKind.Redirect, p);
            return;
        }
        if (reason is ProjectileEndReason.Enemy or ProjectileEndReason.Terrain or ProjectileEndReason.Distance
            or ProjectileEndReason.Lifetime or ProjectileEndReason.Landing or ProjectileEndReason.Returned)
        {
            if (AllowsEndArea(p, reason) && p.Profile.EndArea is { } area) Area(p, area, victim);
            if (p.Profile.EndEmission is { } emission && emission.EndReasons?.Contains(reason) != false
                && (emission.EmitIf?.Invoke(p) ?? true))
                EmitAfterEnd(p, emission, emission.ExcludeImpactTarget ? victim : null);
        }
        if (reason == ProjectileEndReason.Landing && p.GroundChains > 0)
        {
            p.SegmentOrigin = p.Position;
            p.GroundChains--;
            p.GroundBounces++;
            p.CompletedChains++;
            p.Remaining = Math.Max(.001, p.Profile.GroundBounceKeepsRange ? p.Profile.Range : p.Profile.GroundBounceDistance);
            if (p.Profile.RandomGroundBounceDirection)
            {
                // Re-query after the landing's damage: a target killed by this impact cannot direct the next one.
                var target = Nearby(p, world.ActorsNear(p.Position, p.Remaining, Now), p.Remaining)
                    .FirstOrDefault(a => a.CanBeChainTarget && (a.Position(Now) - p.Position).Length > .001);
                if (target is not null)
                    p.Direction = (target.Position(Now) - p.Position).Unit;
                else
                {
                    double angle = p.Random.NextDouble() * Math.Tau;
                    p.Direction = new(Math.Cos(angle), Math.Sin(angle));
                }
            }
            Publish(ProjectileEventKind.Redirect, p);
            return;
        }
        if (projectiles.Remove(p.Id))
        {
            removals++;
            var last = moving[^1];
            moving[p.MoveIndex] = last;
            last.MoveIndex = p.MoveIndex;
            moving.RemoveAt(moving.Count - 1);
        }
        world.Publish(new(ProjectileEventKind.End, p, Now, p.Position, reason) { HitTarget = hitTarget });
    }

    TerrainContact? TraceFlightCached(ProjectileEntity p, ProjectileVector from, ProjectileVector to)
    {
        if (p.TerrainEpoch == terrainEpoch && p.TerrainPhase == p.Phase && p.TerrainDirection == p.Direction)
        {
            var offset = from - p.TerrainOrigin;
            double cross = offset.X * p.Direction.Y - offset.Y * p.Direction.X;
            if (Math.Abs(cross) <= 1e-9)
            {
                double s0 = offset.Dot(p.Direction);
                double s1 = (to - p.TerrainOrigin).Dot(p.Direction);
                if (s0 >= -1e-9 && s1 <= p.TerrainClearLength + 1e-9) return null;
            }
        }
        var hit = world.TraceFlight(p, from, to);
        if (hit is null)
        {
            p.TerrainEpoch = terrainEpoch;
            p.TerrainPhase = p.Phase;
            p.TerrainOrigin = from;
            p.TerrainDirection = p.Direction;
            p.TerrainClearLength = (to - from).Dot(p.Direction);
        }
        return hit;
    }

    ProjectileVector? ReturnDestination(ProjectileEntity p, ProjectileEndReason reason) =>
        p.Phase == 0 && p.Profile.Returns && !p.Profile.CannotReturn
        && Now < p.ExpiresAt
        && (reason != ProjectileEndReason.Enemy || !p.Profile.StopOnEnemy)
        && (reason != ProjectileEndReason.Distance || p.Profile.ReturnOnDistance)
        && (reason != ProjectileEndReason.Landing || p.GroundChains == 0)
        && reason is ProjectileEndReason.Enemy or ProjectileEndReason.Distance
            or ProjectileEndReason.Terrain or ProjectileEndReason.Landing
            ? p.Use.ReturnPosition(world, Now) : null;

    static bool AllowsEndArea(ProjectileEntity p, ProjectileEndReason reason) =>
        AllowsTerminalArea(p) && (p.Profile.EndAreaReasons is null || p.Profile.EndAreaReasons.Contains(reason));

    static bool AllowsTerminalArea(ProjectileEntity p) =>
        !p.Profile.TerminalAreaRequiresNoContact || p.Phase > 0 || p.OutboundContacts == 0;

    void Publish(ProjectileEventKind kind, ProjectileEntity p, ProjectileEndReason? reason = null) =>
        world.Publish(new(kind, p, Now, p.Position, reason));

    /// <summary>Consumes one still-active flight without triggering its ordinary landing, fork, or return.</summary>
    public bool Consume(long id)
    {
        if (!projectiles.TryGetValue(id, out var projectile)) return false;
        End(projectile, ProjectileEndReason.Consumed, allowReturn: false);
        return true;
    }

    /// <summary>Retires one owner's live flights and delayed areas without disturbing other actors' uses.</summary>
    public void Discard(Func<ProjectileUse, bool> matches)
    {
        contactEpoch++;
        terrainEpoch++;
        var toEnd = projectiles.Values.Where(p => matches(p.Use)).OrderBy(p => p.Id).ToArray();
        foreach (var p in toEnd)
            End(p, ProjectileEndReason.Teardown, allowReturn: false);
        foreach (var pair in pendingAreas.Where(pair => matches(pair.Value.Flight.Use)).ToArray())
            if (pendingAreas.Remove(pair.Key, out var pending))
            {
                pending.Preview?.Dispose();
                removals++;
            }
    }

    public void Clear()
    {
        contactEpoch++;
        terrainEpoch++;
        var toEnd = projectiles.Values.OrderBy(p => p.Id).ToArray();
        foreach (var p in toEnd) End(p, ProjectileEndReason.Teardown, allowReturn: false);
        foreach (var pending in pendingAreas.Values) pending.Preview?.Dispose();
        scheduled.Clear(); pendingEmissions.Clear(); pendingAreas.Clear(); ledger.Clear(); prunedAt = removals; Interactions.Clear();
    }

    Contact? ForkContact(ProjectileEntity p, long horizon)
    {
        if (p.Profile.ForkAfterDistance <= 0 || p.Profile.CannotFork || p.Fork <= 0 || p.Phase != 0) return null;
        double distance = Math.Max(0, p.Profile.ForkAfterDistance - (p.Distance - p.DistanceAtSpawn));
        if (distance >= p.Remaining) return null;
        double duration = Math.Ceiling(TravelSeconds(p, distance) * QuantaPerSecond);
        if (duration > horizon - Now || duration >= p.ExpiresAt - Now) return null;
        return new(Now + (long)duration, p, null, ProjectileEndReason.Fork, default,
            TerrainPoint: p.Position + p.Direction * distance);
    }
}
