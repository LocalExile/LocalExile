namespace GameServer.Core.Projectiles;

/// <summary>Optional broad phase for a world with its own spatial index. Both <see cref="CollectSweepActors"/> and
/// <see cref="IOrderedProjectileWorld.CollectActorsNear"/> / <see cref="IProjectileWorld.ActorsNear"/> must include all
/// actors whose body radius/size can overlap the supplied circle (expanding by each actor's radius or max actor size).
/// Return false without writing to request ordinary collection. Positions must be stable within a single Take.</summary>
public interface IProjectileSweepWorld : IOrderedProjectileWorld
{
    ProjectileRuntime Runtime { get; }
    bool CollectSweepActors(long from, long until, ProjectileVector centre, double radius, double sizeFactor,
        List<ProjectileActor> actors);
}

public sealed partial class ProjectileRuntime
{
    /// <summary>Skip acquiring a search for an empty interval. A due command or pending ledger cleanup
    /// must still run, including commands scheduled for the current instant.</summary>
    public bool TryAdvanceIdleTo(long until)
    {
        if (until < Now || moving.Count != 0 || activeSearch is not null || removals != prunedAt && ledger.Count != 0
            || scheduled.TryPeek(out _, out var next) && next.At <= until) return false;
        Now = until;
        return true;
    }

    // Bound the union of flight segments, including both endpoints. A square contact can reach a
    // corner sqrt(2) times as far as its half-width. Continuations (Split, Chain, ForceWall) query
    // sweepWorld.CollectActorsNear around their contact point when a sweep is active, and Repeat != Once checks
    // world.Actor for forgotten contacts that left the sweep region.
    bool CollectSweep(IProjectileSweepWorld host, long from, long until, List<ProjectileActor> actors)
    {
        double left = double.PositiveInfinity, top = left, right = double.NegativeInfinity, bottom = right;
        double factor = 1;
        double seconds = (until - from) / (double)QuantaPerSecond;
        for (int i = 0; i < moving.Count; i++)
        {
            var p = moving[i];
            if (p.WaitUntil > from || !p.Profile.DirectDamage || p.Profile is { Lobbed: true, LobbedEnemyContacts: false })
                continue;
            double reach = p.Profile.Radius;
            if (p.Profile.ContactCells is int cells)
            {
                if (cells < 0) return false;
                factor = Math.Sqrt(2);
                reach = (cells + .5) * factor;
            }
            var start = p.Position;
            var end = start + p.Direction * Math.Min(p.Remaining, TravelDistance(p, seconds));
            left = Math.Min(left, Math.Min(start.X, end.X) - reach);
            right = Math.Max(right, Math.Max(start.X, end.X) + reach);
            top = Math.Min(top, Math.Min(start.Y, end.Y) - reach);
            bottom = Math.Max(bottom, Math.Max(start.Y, end.Y) + reach);
        }
        if (left == double.PositiveInfinity) return true;
        var centre = new ProjectileVector((left + right) * .5, (top + bottom) * .5);
        double radius = new ProjectileVector(right - left, bottom - top).Length * .5 + ContactSearch.Slack;
        return double.IsFinite(radius) && double.IsFinite(centre.X) && double.IsFinite(centre.Y)
            && host.CollectSweepActors(from, until, centre, radius, factor, actors);
    }

    /// <summary>
    /// One simulation step's actors where they are at its start and at its horizon, in the order contacts are decided in
    /// (id, then generation), and a grid over them so that a flight looks only at the actors it can reach. Every flight
    /// used to be tested against every actor at each step, and a step is taken for every contact and every flight's end:
    /// Tornado Shot into 1000 monsters spent 4.5 of 10 seconds there, under the instance's lock (2026-11-13).
    /// <para>The grid leaves out only actors the plain scan would pass over without doing anything, and gives the rest in
    /// the scan's order, so the contacts and their order are the same. A test moves an actor straight from its start to
    /// its horizon position, so it stays inside the box of the two, and a contact needs it within the flight's reach of
    /// the flight's path at one instant: its box, grown by the reach, crosses the path. A box lies in the cells it is
    /// entered in, so one of those cells, grown the same, crosses the path too, and those are the cells looked into.</para>
    /// </summary>
    sealed class ContactSearch
    {
        // Added to every reach: far more than any rounding in the cell arithmetic, far less than a cell.
        public const double Slack = .01;

        readonly List<ProjectileActor> orderedActors = [];
        public readonly List<ProjectileActor> ContinuationScratch = [];
        bool stablePositions;
        public bool UsedSweep { get; private set; }
        public IReadOnlyList<ProjectileActor> Actors(IProjectileWorld world, long from, long until)
        {
            UsedSweep = false;
            if (world is not IOrderedProjectileWorld ordered) return world.Actors(from, until);
            orderedActors.Clear();
            stablePositions = ordered is IProjectileSweepWorld;
            if (ordered is IProjectileSweepWorld host && ReferenceEquals(host.Runtime.activeSearch, this)
                && host.Runtime.CollectSweep(host, from, until, orderedActors))
            {
                UsedSweep = true;
                return orderedActors;
            }
            ordered.CollectActors(from, until, orderedActors);
            return orderedActors;
        }

        public ActorMotion[] Motion = [];
        public int Count { get; private set; }
        /// <summary>Whether <see cref="Near"/> can be asked; otherwise every actor is scanned.</summary>
        public bool Indexed { get; private set; }
        /// <summary>The largest <see cref="ProjectileActor.Radius"/> and <see cref="ProjectileActor.Size"/> here.</summary>
        public double MaxRadius { get; private set; }
        public int MaxSize { get; private set; }
        /// <summary>Scratch for the keys a flight may forget (ProjectileRuntime.ForgetLeft).</summary>
        public readonly List<ProjectileActorKey> Keys = [];

        // A flight can stay clear only while its horizon and the terrain snapshot stand. Each actor's old
        // swept box is valid even when its interpolated position changes, as long as its new box fits inside.
        public bool TrackFlights { get; private set; }

        // A hit or notification can change any shared surface. Include inactive,
        // depleted and friendly walls in the bounds until the next sweep.
        (double X0, double Y0, double X1, double Y1)? walls;
        public bool TrackAreaWalls(IReadOnlyList<ProjectileInteraction>? surfaces)
        {
            if (surfaces is not { Count: > 0 }) { walls = null; return true; }
            if (surfaces is not List<ProjectileInteraction> list) return false;
            double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = x0, y1 = x1;
            lock (list)
            {
                foreach (var wall in list)
                {
                    x0 = Math.Min(x0, Math.Min(wall.Start.X, wall.End.X));
                    y0 = Math.Min(y0, Math.Min(wall.Start.Y, wall.End.Y));
                    x1 = Math.Max(x1, Math.Max(wall.Start.X, wall.End.X));
                    y1 = Math.Max(y1, Math.Max(wall.Start.Y, wall.End.Y));
                }
            }
            // A new box invalidates every flight deferred by the previous Take.
            if (walls != (x0, y0, x1, y1)) TrackFlights = false;
            walls = (x0, y0, x1, y1);
            return true;
        }

        // A crossing flight can still skip sweeps until it could reach the box.
        public double FirstWall(ProjectileVector from, ProjectileVector to) => walls is { } box
            ? Math.Min(1, Entry(from, to, box.X0 - Slack, box.Y0 - Slack, box.X1 + Slack, box.Y1 + Slack))
            : 1;

        bool checkedBounds;
        bool reuseFlights;
        public readonly PriorityQueue<ProjectileEntity, (long At, long Id)> Deferred = new();
        public readonly List<ProjectileEntity> Pending = [];
        long trackedEpoch;
        ActorMotion[] previous = [];
        int saved;
        readonly List<int> changed = [];
        readonly List<int> unbounded = [];

        double left, top, cell;
        int columns, rows, query;
        long takenAt = -1, takenUntil = -1;
        int[] starts = [], cursor = [], items = [], seen = [], found = [];

        static bool Before(ProjectileActorKey a, ProjectileActorKey b) =>
            a.Id != b.Id ? a.Id < b.Id : a.Generation < b.Generation;

        /// <summary>Takes the step's actors and asks each where it is. False when they are the same actors at the same
        /// places as the step before, between the same two instants: every actor is asked every time, so whatever the
        /// host did in between (a hit, a notification, anything) shows here if it moved, removed or added one. Then the
        /// grid stands, and so does what each flight worked out from these actors.</summary>
        public bool Take(IReadOnlyList<ProjectileActor> actors, long now, long horizon, int fewest, bool track, long epoch)
        {
            int before = Count;
            reuseFlights = track && TrackFlights && trackedEpoch == epoch && takenUntil == horizon;
            TrackFlights = track;
            trackedEpoch = epoch;
            changed.Clear();
            bool sameTime = takenAt == now && takenUntil == horizon;
            bool sameActors = before == actors.Count;
            if (reuseFlights && !sameActors) SaveActors();
            Count = actors.Count; takenAt = now; takenUntil = horizon;
            if (Motion.Length < Count) Motion = new ActorMotion[Math.Max(Count, Motion.Length * 2)];
            if (ReferenceEquals(actors, orderedActors))
                for (int i = 0; i < Count; i++) TakeActor(i, orderedActors[i]);
            else if (InOrder(actors))
                for (int i = 0; i < Count; i++) TakeActor(i, actors[i]);
            else
            {
                int i = 0;
                foreach (var actor in actors.OrderBy(a => a.Key.Id).ThenBy(a => a.Key.Generation)) TakeActor(i++, actor);
            }
            // The exact midpoint can change even with identical endpoints. Previously deferred short
            // flights need a new sweep if any actor can now leave its box during the step.
            bool recheck = reuseFlights && checkedBounds && unbounded.Count == 0;
            checkedBounds = false;
            if (recheck && !CanBoundShortFlights()) reuseFlights = false;
            if (before > Count) Array.Clear(Motion, Count, before - Count);
            if (reuseFlights && !sameActors)
            {
                FindChanges(before);
                // Same keys in the same slots, with every new swept box inside its old one.
                // Keep the broad-phase grid. Motion already has the exact new endpoints, so
                // still invalidate the previous contact results.
                if (Indexed && before == Count && changed.Count == 0) return true;
                // For a crowd that changed course together, use the grid instead of checking each against every flight.
                if (changed.Count >= 16) reuseFlights = false;
            }
            if (sameActors && (Count < fewest || Indexed)) return !sameTime;
            Indexed = false;
            if (Count >= fewest) Index();
            return true;

            bool InOrder(IReadOnlyList<ProjectileActor> list)
            {
                for (int i = 1; i < Count; i++)
                    if (Before(list[i].Key, list[i - 1].Key)) return false;
                return true;
            }

            void TakeActor(int i, ProjectileActor actor)
            {
                var from = actor.Position(now);
                var taken = new ActorMotion(actor, from, stablePositions && now == horizon ? from : actor.Position(horizon));
                // Most bodies hold still through thousands of consecutive hits. Keep asking each
                // time, but avoid rewriting the record and its actor reference when identical.
                ref readonly var prior = ref Motion[i];
                if (ReferenceEquals(prior.Actor, actor) && Identical(prior.From, taken.From)
                    && Identical(prior.To, taken.To)) return;
                if (sameActors && !Same(in Motion[i], in taken))
                {
                    if (reuseFlights) SaveActors();
                    sameActors = false;
                }
                Motion[i] = taken;
            }

            // Even a signed-zero flip can be observed by a later callback.
            static bool Identical(ProjectileVector a, ProjectileVector b) =>
                BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X)
                && BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y);

            // Save on the first change. All already replaced entries compare equal, and a static
            // crowd pays no array copy for the thousands of contacts within the same tick.
            void SaveActors()
            {
                if (previous.Length < before) previous = new ActorMotion[Math.Max(before, previous.Length * 2)];
                Array.Copy(Motion, previous, before);
                saved = Math.Max(saved, before);
            }
        }

        // Most steps have no short flights. Ask about intermediate positions only when needed,
        // keeping the exceptions in contact order so a turn need not disable the whole grid.
        public bool CanBoundShortFlights()
        {
            if (!TrackFlights) return false;
            if (!checkedBounds)
            {
                unbounded.Clear();
                for (int i = 0; i < Count && unbounded.Count <= Count / 2; i++)
                    if (Motion[i].Actor.InsideEndpoints?.Invoke(takenAt, takenUntil) != true) unbounded.Add(i);
                checkedBounds = true;
            }
            return unbounded.Count == 0;
        }

        // Both snapshots are sorted by key. Losing an actor can only postpone a collision.
        void FindChanges(int before)
        {
            int old = 0;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var current = ref Motion[i];
                while (old < before && Before(previous[old].Actor.Key, current.Actor.Key)) old++;
                if (old == before || previous[old].Actor.Key != current.Actor.Key)
                {
                    changed.Add(i);
                    continue;
                }
                ref readonly var prior = ref previous[old++];
                if (prior.Actor.Team != current.Actor.Team || prior.Actor.Size != current.Actor.Size
                    || prior.Actor.Radius != current.Actor.Radius || prior.To != current.To
                    || !Between(current.From.X, prior.From.X, prior.To.X)
                    || !Between(current.From.Y, prior.From.Y, prior.To.Y)) changed.Add(i);
            }

            static bool Between(double x, double a, double b) => x >= Math.Min(a, b) && x <= Math.Max(a, b);
        }

        // Spawn adds every new flight to Pending, including children created during a contact.
        // A count mismatch now means a callback consumed some other flight from the queue.
        public void Prepare(List<ProjectileEntity> flights, long now)
        {
            if (reuseFlights && changed.Count == 0 && Deferred.Count + Pending.Count == flights.Count)
                return;
            Deferred.Clear();
            Pending.Clear();
            for (int i = 0; i < flights.Count; i++)
            {
                var p = flights[i];
                if (reuseFlights && p.SweepFrom >= now && !NeedsSweep(p)) Deferred.Enqueue(p, (p.SweepFrom, p.Id));
                else Pending.Add(p);
            }
        }

        bool NeedsSweep(ProjectileEntity p)
        {
            foreach (int i in changed)
            {
                ref readonly var m = ref Motion[i];
                if (m.Actor.Team == p.Use.Team || m.Actor.Key == p.Use.Owner) continue;
                double reach = p.Profile.ContactCells is int cells ? cells + m.Actor.Size + .5 : p.Profile.Radius + m.Actor.Radius;
                if (Earliest(p.Position, p.ContactTo, in m, reach) <= 1) return true;
            }
            return false;
        }

        // Everything a contact test reads of an actor. The host may give a new record for the same actor each time.
        static bool Same(in ActorMotion a, in ActorMotion b) =>
            (ReferenceEquals(a.Actor, b.Actor) || a.Actor.Key == b.Actor.Key && a.Actor.Team == b.Actor.Team
                && a.Actor.Radius == b.Actor.Radius && a.Actor.Size == b.Actor.Size)
            && a.From == b.From && a.To == b.To;

        /// <summary>Lets go of the actors: the search is kept between advances, the actors are the host's.</summary>
        public void Release()
        {
            Deferred.Clear();
            Pending.Clear();
            orderedActors.Clear();
            ContinuationScratch.Clear();
            UsedSweep = false;
            Array.Clear(previous, 0, saved);
            saved = 0;
            TrackFlights = false;
            Array.Clear(Motion, 0, Count);
            Count = 0;
            Indexed = false;
            takenAt = takenUntil = -1;
        }

        void Index()
        {
            double l = double.PositiveInfinity, t = double.PositiveInfinity, r = double.NegativeInfinity, b = double.NegativeInfinity;
            double radius = 0;
            int size = int.MinValue;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var m = ref Motion[i];
                l = Math.Min(l, Math.Min(m.From.X, m.To.X)); r = Math.Max(r, Math.Max(m.From.X, m.To.X));
                t = Math.Min(t, Math.Min(m.From.Y, m.To.Y)); b = Math.Max(b, Math.Max(m.From.Y, m.To.Y));
                radius = Math.Max(radius, m.Actor.Radius);
                size = Math.Max(size, m.Actor.Size);
            }
            // A position that is not a number has no cell: the plain scan decides, as it always did.
            if (!double.IsFinite(l) || !double.IsFinite(t) || !double.IsFinite(r) || !double.IsFinite(b) || !double.IsFinite(radius)) return;
            cell = Math.Max(4, Math.Max(r - l, b - t) / 48);
            left = l; top = t;
            columns = (int)((r - l) / cell) + 1;
            rows = (int)((b - t) / cell) + 1;
            int cells = columns * rows;
            if (starts.Length < cells + 1) { starts = new int[cells + 1]; cursor = new int[cells + 1]; }
            Array.Clear(starts, 0, cells + 1);
            for (int i = 0; i < Count; i++)
            {
                var (c0, c1, r0, r1) = Cells(in Motion[i]);
                for (int row = r0; row <= r1; row++)
                    for (int column = c0; column <= c1; column++) starts[row * columns + column + 1]++;
            }
            for (int i = 0; i < cells; i++) starts[i + 1] += starts[i];
            int total = starts[cells];
            // Actors that cross most of the area in one step (a teleport) would fill every cell: scan them plainly.
            if (total > 16 * Count + 4096) return;
            if (items.Length < total) items = new int[Math.Max(total, items.Length * 2)];
            Array.Copy(starts, cursor, cells);
            for (int i = 0; i < Count; i++)
            {
                var (c0, c1, r0, r1) = Cells(in Motion[i]);
                for (int row = r0; row <= r1; row++)
                    for (int column = c0; column <= c1; column++) items[cursor[row * columns + column]++] = i;
            }
            if (seen.Length < Count) { seen = new int[Math.Max(Count, seen.Length * 2)]; found = new int[seen.Length]; }
            Array.Clear(seen, 0, Count);
            query = 0;
            (MaxRadius, MaxSize) = (radius, size);
            Indexed = true;
        }

        int Column(double x) => Math.Clamp((int)((x - left) / cell), 0, columns - 1);
        int Row(double y) => Math.Clamp((int)((y - top) / cell), 0, rows - 1);

        (int C0, int C1, int R0, int R1) Cells(in ActorMotion m) =>
            (Column(Math.Min(m.From.X, m.To.X)), Column(Math.Max(m.From.X, m.To.X)),
             Row(Math.Min(m.From.Y, m.To.Y)), Row(Math.Max(m.From.Y, m.To.Y)));

        /// <summary>The indices in <see cref="Motion"/>, ascending, of every actor that can come within
        /// <paramref name="reach"/> (per axis) of the straight path <paramref name="from"/> to <paramref name="to"/> during
        /// this step, and possibly more. False when the path is not one the grid can place: scan every actor.</summary>
        public bool Near(ProjectileVector from, ProjectileVector to, double reach, bool shortened, out ReadOnlySpan<int> near)
        {
            near = default;
            if (shortened && (!checkedBounds || unbounded.Count > Count / 2)) return false;
            reach += Slack;
            double x0 = Math.Min(from.X, to.X) - reach, x1 = Math.Max(from.X, to.X) + reach;
            double y0 = Math.Min(from.Y, to.Y) - reach, y1 = Math.Max(from.Y, to.Y) + reach;
            if (!Indexed || !double.IsFinite(x0) || !double.IsFinite(x1) || !double.IsFinite(y0) || !double.IsFinite(y1)) return false;
            if (++query == int.MaxValue) { Array.Clear(seen, 0, Count); query = 1; }
            int c0 = Column(x0), c1 = Column(x1), r0 = Row(y0), r1 = Row(y1), n = 0;
            for (int row = r0; row <= r1; row++)
                for (int column = c0; column <= c1; column++)
                {
                    int at = row * columns + column;
                    if (starts[at] == starts[at + 1]) continue;
                    double cx = left + column * cell, cy = top + row * cell;
                    if (!Crosses(from, to, cx - reach, cy - reach, cx + cell + reach, cy + cell + reach)) continue;
                    for (int k = starts[at]; k < starts[at + 1]; k++)
                    {
                        int i = items[k];
                        if (seen[i] == query) continue;
                        seen[i] = query;
                        found[n++] = i;
                    }
                }
            // A single walker turning a corner need not put every other actor back in the scan.
            if (shortened)
                foreach (int i in unbounded)
                    if (seen[i] != query) found[n++] = i;
            Array.Sort(found, 0, n);
            near = found.AsSpan(0, n);
            return true;
        }

        /// <summary>Whether the path from <paramref name="a"/> to <paramref name="b"/> touches the rectangle.</summary>
        static bool Crosses(ProjectileVector a, ProjectileVector b, double x0, double y0, double x1, double y1) =>
            Entry(a, b, x0, y0, x1, y1) <= 1;

        // Earliest possible contact with any position inside the actor's swept box. Expanding the box slightly
        // keeps tangent paths and rounding of successive movement steps on the side of an extra sweep.
        public static double Earliest(ProjectileVector from, ProjectileVector to, in ActorMotion m, double reach) =>
            Entry(from, to, Math.Min(m.From.X, m.To.X) - reach - Slack, Math.Min(m.From.Y, m.To.Y) - reach - Slack,
                Math.Max(m.From.X, m.To.X) + reach + Slack, Math.Max(m.From.Y, m.To.Y) + reach + Slack);

        static double Entry(ProjectileVector a, ProjectileVector b, double x0, double y0, double x1, double y1)
        {
            double enter = 0, exit = 1;
            return Slab(a.X, b.X, x0, x1) && Slab(a.Y, b.Y, y0, y1) ? enter : double.PositiveInfinity;

            bool Slab(double p, double q, double low, double high)
            {
                double d = q - p;
                if (d == 0) return p >= low && p <= high;
                double t0 = (low - p) / d, t1 = (high - p) / d;
                if (t0 > t1) (t0, t1) = (t1, t0);
                enter = Math.Max(enter, t0); exit = Math.Min(exit, t1);
                return enter <= exit;
            }
        }

        /// <summary>Where the actors with <paramref name="key"/> are in <see cref="Motion"/> (a key is one actor's).</summary>
        public (int First, int Last) Find(ProjectileActorKey key)
        {
            int low = 0, high = Count - 1;
            while (low <= high)
            {
                int middle = (low + high) >>> 1;
                var other = Motion[middle].Actor.Key;
                if (other == key)
                {
                    int first = middle, last = middle;
                    while (first > 0 && Motion[first - 1].Actor.Key == key) first--;
                    while (last < Count - 1 && Motion[last + 1].Actor.Key == key) last++;
                    return (first, last);
                }
                if (Before(other, key)) low = middle + 1; else high = middle - 1;
            }
            return (0, -1);
        }
    }

    // Kept between advances so a step allocates nothing for its actors. An advance that starts inside another (a hit's
    // callback that advances the runtime) takes a search of its own.
    ContactSearch? spareSearch, activeSearch;

    // Changes whenever something a flight's first actor contact was worked out from may have changed: the step's actors
    // or its two instants (ContactSearch.Take), a hit's admission (Damage: the ledger), a scheduled command (it can do
    // anything), the end of an advance. A flight keeps its contact while this stands and the flight itself has not been
    // resolved (ProjectileEntity.ContactEpoch): most steps are one flight ending, which changes nothing for the others.
    long contactEpoch;

    /// <summary>Whether a flight keeps the first actor contact it worked out while nothing it came from has changed
    /// (contactEpoch). Off, every flight works it out again at every step: the same contacts either way.</summary>
    public bool KeepContacts { get; init; } = true;

    /// <summary>The number of actors from which a step looks for contacts through the grid (ContactSearch); with fewer
    /// the plain scan of every actor is as cheap. Both find the same contacts in the same order.</summary>
    public int IndexActorsFrom { get; init; } = 48;
}
