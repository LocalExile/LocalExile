namespace GameServer.Core.World;

/// <summary>
/// The server's copy of the local player's client-predicted walk (Agents/docs/protocol/07-latency-visibility-movement.md
/// §5). Each order takes the client's own path (<see cref="ClientPathfinder"/>) from the player's cell, and the walker
/// moves as the client's Positioned does (0x141e37740 → 0x141e50880, ticked by 0x141e35a50 → 0x141e50a90): every
/// segment between two waypoints is a Bresenham line of cells, one step per (|segment| / speed) / (major-axis steps)
/// seconds, so the cell is always a whole grid cell. A new order mid-step keeps the step's elapsed fraction (the
/// client rescales its time accumulator to the new step time). Each step is checked against terrain and bodies by the
/// Gateway's step pass, which replays all walkers together, on a lockstep client frame by frame in the client's object
/// order (<see cref="Steps"/>, <see cref="StopAt"/>, <see cref="Repath"/>).
/// The 0x1ab echo reports <see cref="Position"/>; the client snaps to it only when it is ~92+ cells off (Actor handler
/// 0x14219aa10).
/// </summary>
public sealed class PlayerWalk
{
    private readonly Func<int, int, bool> _walkable;
    private byte[]? _walkCells;
    private byte _walkMinValue;
    private Func<IReadOnlySet<(int X, int Y)>?>? _barrierProvider;
    private readonly Func<int, int, int>? _sight, _ground;
    private readonly Func<IReadOnlyList<ClientPathfinder.Blocker>> _blockers;
    private readonly int _w, _h, _size;
    private readonly ClientPathfinder.SearchLimit _limit;
    private double _speed;
    private double _orderSpeedScale = 1.0;
    private Func<IReadOnlyList<ClientPathfinder.Blocker>>? _orderBodies;
    private double _movementBlockedUntil = double.NegativeInfinity;
    private static readonly List<Segment> EmptySegments = [];
    private List<Segment> _segments_ = EmptySegments;
    // Every new walk or change of one goes through here: Changed tells the owner (whether it moves can change).
    private List<Segment> _segments
    {
        get => Volatile.Read(ref _segments_);
        set
        {
            var previous = Interlocked.Exchange(ref _segments_, value);
            if (previous.Count != 0 || value.Count != 0) PathChanged?.Invoke();
            Changed?.Invoke();
        }
    }

    /// <summary>Elapsed movement ends at the first time. Positions and steps are valid only through the
    /// second time, which excludes the rejected cell when a step was blocked.</summary>
    public event Action<double, double>? PathEnding;
    public event Action? PathChanged;
    public bool HasPath => _segments.Count != 0;
    public bool SettledSince(double at)
    {
        var walk = _segments;
        return walk.Count == 0 || Frame(at) >= walk[^1].End;
    }

    /// <summary>The walk changed (a new path, a stop, a hold, a teleport, a speed).</summary>
    public Action? Changed;

    /// <summary>A placement or teleport has committed its new cell, outside ordinary path stepping.</summary>
    public event Action<(int X, int Y)>? Placed;

    /// <summary>Seconds until <see cref="Moving"/> next changes by itself (the walk starting or arriving); null when it will not.</summary>
    public double? MovingChangesIn(double now)
    {
        var walk = _segments;
        if (walk.Count == 0 || now >= walk[^1].End) return null;
        return walk[0].T0 > now ? walk[0].T0 - now : walk[^1].End - now;
    }
    // Readers outside the step pass must see both coordinates from the same placement or turn.
    private struct Cell
    {
        private long _packed;
        public (int X, int Y) Value
        {
            get
            {
                long v = Volatile.Read(ref _packed);
                return ((int)v, (int)(v >> 32));
            }
            set => Volatile.Write(ref _packed, (uint)value.X | ((long)value.Y << 32));
        }
    }

    private Cell _restCell, _facingCell;
    private (int X, int Y) _rest { get => _restCell.Value; set => _restCell.Value = value; }
    private double _restSince;
    private (int X, int Y) _target;
    private (int X, int Y) _facing { get => _facingCell.Value; set => _facingCell.Value = value; }
    // Face() set an explicit heading that wins over historical path segments until a new walk starts.
    private bool _explicitFacing;
    private int _maxRange, _tolerance = -1;
    // The current order's precision (MoveTo +0x528): the projectile grid value its line to the target needs; 1 again once
    // a search above 1 found nothing (0x141e82010), for the rest of the order.
    private int _precision = 1;
    // The order's line layer (MoveTo's +0x178): the projectile grid (1), or the walk grid (0) when this is set.
    private bool _onGround;
    private Func<int, int, int>? Grid => _onGround ? _ground : _sight;
    // The client's step accumulator (+0x244) on a walker that a stop left standing mid-step. The stop waits for the
    // frame's steps (0x141e38420), and the tick after them clears only the step time (0x141e35a50), so the time since
    // the last step stays; a forced set keeps it on a standing walker (0x141e34b40 zeroes it only on one under way), and
    // the next walk takes it as it is, with no step time to rescale it from (0x141e50880). Zero while walking and after
    // a walk the step loop ended (its path's end, a blocked step). From: the end of the tick that stops the walk, from
    // which it holds; a walk set up before then, in the stop's own frame, does not take it (Walk).
    private (double Seconds, double From) _kept;
    private (double At, double Moving, int Teleports)? _travel;
    private (double At, double Cells) _distance;
    private double _skillTravelCells;

    public bool TrackDistance { get; init; }

    // Joined: the next segment goes on along the same piece of the path (steps already due, split off by InFrame), so
    // this one's last cell is no waypoint (EndsPiece). Value type avoids per-segment heap allocations on every walk order.
    private readonly record struct Segment((int X, int Y) From, (int X, int Y)[] Cells, double T0, double Step, bool Joined = false,
        (int X, int Y)? Displacement = null)
    {
        public double End => T0 + Cells.Length * (double)Step;
    }

    /// <param name="walkable">Whether a cell's walk value is ≥ the mover's size + 1 (all cells when null).</param>
    /// <param name="speed">Walking speed in cells per second (Pathfinding base_speed 37 × movement speed).</param>
    /// <param name="blockers">The blocking objects now standing (NPCs, the stash).</param>
    /// <param name="size">The mover's Positioned size (object_size − 1: the player is 1).</param>
    /// <param name="ground">The walk grid's values (layer 0), for an order that tests its line there
    /// (<see cref="Approach"/> with walkGrid).</param>
    /// <param name="limit">The client's search budget for this mover: the player's by default, a monster's by its rarity.</param>
    /// <param name="sight">The projectile grid (the client's walk layer 1, 0 … 5): what an order's line to its target is
    /// tested on (<see cref="ClientPathfinder.InReach"/>). Null: no line test, any cell in range is a goal.</param>
    public PlayerWalk(int x, int y, double speed, Func<int, int, bool>? walkable = null, int width = 4096, int height = 4096,
        Func<IReadOnlyList<ClientPathfinder.Blocker>>? blockers = null, int size = 1,
        ClientPathfinder.SearchLimit limit = ClientPathfinder.SearchLimit.Player, Func<int, int, int>? sight = null)
        : this(x, y, speed, walkable, width, height, blockers, size, limit, sight, ground: null) { }

    public PlayerWalk(int x, int y, double speed, Func<int, int, bool>? walkable, int width, int height,
        Func<IReadOnlyList<ClientPathfinder.Blocker>>? blockers, int size,
        ClientPathfinder.SearchLimit limit, Func<int, int, int>? sight,
        Func<int, int, int>? ground)
    {
        _walkable = walkable ?? ((_, _) => true);
        _sight = sight;
        _ground = ground;
        _blockers = blockers ?? (() => []);
        (_w, _h, _size, _limit) = (width, height, size, limit);
        _speed = speed;
        _rest = (x, y);
    }

    public double Speed => _speed;

    /// <summary>Refuses new walk orders until the given simulation time: an order leaves the walker where it stands. The
    /// walk under way goes on until the caller stops it (with an order). Teleports remain possible.</summary>
    public void BlockMovementUntil(double until, double now)
    {
        if (until <= now) return;
        _movementBlockedUntil = Math.Max(_movementBlockedUntil, until);
    }

    public bool MovementBlocked(double now) => now < _movementBlockedUntil;

    /// <summary>The frame a time's messages take effect in on this client, if it runs on frames: a lockstep client applies
    /// them at the frame's start, and its walkers only move on frames.</summary>
    /// <remarks>Differs from GGG: the client counts a walker's step time in a float accumulator (33 ms as a float added
    /// each tick, 0x141e35a50), and its server is that same simulation. The times here are doubles on the frames' grid, so
    /// a step due exactly on a frame's end can fall a frame apart from the client's (about 1 walker-frame in 40 000 in
    /// the traced fights of 2026-11-10, each for one frame).</remarks>
    public Func<double, (double Start, double End)?>? FrameOf { get; init; }

    /// <summary>Allow Position to skip a side-effect-free FrameOf while there is no path to sample.</summary>
    public bool SkipFrameAtRest { get; init; }

    private double Frame(double now) => FrameOf?.Invoke(now)?.Start ?? now;

    /// <summary>Attaches direct byte-grid walkability so pathfinding and step checks avoid delegate indirection and can
    /// reuse coarse-edge connectivity across searches on the same immutable terrain grid.</summary>
    public void SetFastWalkGrid(byte[] cells, byte minValue, Func<IReadOnlySet<(int X, int Y)>?>? barrierProvider = null)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Length < (long)_w * _h)
            throw new ArgumentException($"Walk grid length {cells.Length} is smaller than {_w}x{_h}.", nameof(cells));
        _walkCells = cells;
        _walkMinValue = minValue;
        _barrierProvider = barrierProvider;
    }

    /// <summary>The mover's Positioned size.</summary>
    public int Size => _size;

    /// <summary>Whether a cell's walk value lets this mover stand on it.</summary>
    public bool Floor(int x, int y)
    {
        if (_walkCells is { } cells)
        {
            if ((uint)x >= (uint)_w || (uint)y >= (uint)_h || cells[y * _w + x] < _walkMinValue) return false;
            var barrier = _barrierProvider?.Invoke();
            return barrier is not { Count: > 0 } || !barrier.Contains((x, y));
        }
        return _walkable(x, y);
    }

    /// <summary>Whether the current path ends in the order's range. A path the search cut short is walked to its end, and
    /// then the client paths again from there (<see cref="Repath"/>; 0x141e825b0 → 0x141e82010).</summary>
    public bool Reached { get; private set; } = true;

    /// <summary>Whether the walk ended at its goal: the search found the goal and every step was taken. False for a walk
    /// the search cut short, one that found no path (<see cref="Reached"/> is set as there is no step to take), or one
    /// a blocked step ended (<see cref="StopAt"/>): the walker stands, but not where it was going.</summary>
    public bool ReachedGoal => Reached && _goalReached;
    private bool _goalReached = true;

    /// <summary>The path began on a blocked cell (0x141e50f90's out flag → Positioned +0x1e5 &amp; 4): the walker steps
    /// through bodies until its first free step; terrain still stops it (0x141e35a50).</summary>
    public bool WalksThrough { get; set; }

    /// <summary>A monster's charge is running: the client's run passes other bodies, so the step pass lets it; terrain
    /// still stops it. Set and cleared by the charge.</summary>
    public bool ChargesThrough { get; set; }

    /// <summary>What stands in the current order's way when that is not what stops the walker otherwise: its searches use
    /// it, and the step pass checks its steps against it. Null: the walker's own bodies.</summary>
    public Func<IReadOnlyList<ClientPathfinder.Blocker>>? OrderBodies => _orderBodies;

    /// <summary>A <see cref="Slide"/> is under way: its steps cross gaps and bodies, so the step pass checks none of them.
    /// Any other order or a teleport ends it.</summary>
    public bool Slides { get; private set; }

    private (int? Owner, bool Stopped) _displacement;

    /// <summary>The action that owns this displacement. A speed change or a restored snapshot keeps it.
    /// A stop or a new order, even another slide to the same cell, drops it.</summary>
    public int? DisplacementAction
    {
        get => _displacement.Stopped ? null : _displacement.Owner;
        set => _displacement = (value, false);
    }

    /// <summary>A stop can retain steps for earlier frames. They still belong to the same order
    /// until a placement or another path replaces them.</summary>
    public int? DisplacementHistoryOwner => _displacement.Owner;

    /// <summary>Carry a stopped order across a placement without restoring its path or making it active.
    /// The next order or placement clears the marker just like the history left by StopAt.</summary>
    public void RememberStoppedDisplacement(int owner)
    {
        if (!HasPath && _displacement.Owner is null) _displacement = (owner, true);
    }

    /// <summary>The steps of the current walk after <paramref name="from"/> up to <paramref name="to"/>: when each cell is
    /// entered, in order, as <see cref="Position"/> reports them. A hold delays them.</summary>
    public List<(double At, (int X, int Y) Cell)> Steps(double from, double to)
    {
        var steps = new List<(double At, (int X, int Y) Cell)>();
        Steps(from, to, steps);
        return steps;
    }

    /// <summary>Zero-allocation overload of <see cref="Steps(double, double)"/>: clears <paramref name="output"/> and
    /// appends due steps in (<paramref name="from"/>, <paramref name="to"/>].</summary>
    public void Steps(double from, double to, List<(double At, (int X, int Y) Cell)> output)
    {
        output.Clear();
        var segments = _segments;
        if (segments.Count == 0 || segments[^1].End <= from) return;
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (s.End <= from) continue;
            for (int k = 1; k <= s.Cells.Length; k++)
            {
                double at = s.T0 + k * (double)s.Step;
                if (at > to) return;
                if (at > from) output.Add((at, s.Cells[k - 1]));
            }
        }
    }

    private static int ClampStep(double raw, int length) =>
        !(raw > 0) ? 0 : raw >= length ? length : (int)raw;

    /// <summary>Ends the walk before its step at <paramref name="at"/> (a time from <see cref="Steps"/>): the client found
    /// that step blocked and stands where it is, with no new path (0x141e35a50, whose blocked callback ends the pathing:
    /// 0x141e82310). The steps before stay, so a position asked for an earlier time is still the walked cell.</summary>
    public void StopAt(double at)
    {
        _displacement.Stopped = true;
        var segments = _segments;
        if (segments.Count != 0) PathEnding?.Invoke(at, Math.BitDecrement(at));
        double before = at - 1e-9;
        var here = At(segments, before, out _);
        _facing = PathFacing(segments, before);
        var kept = new List<Segment>();
        foreach (var s in segments)
        {
            if (before >= s.End) { kept.Add(s); continue; }
            int done = ClampStep((before - s.T0) / s.Step, s.Cells.Length);
            if (done > 0) kept.Add(done == s.Cells.Length ? s : s with { Cells = s.Cells[..done] });
            break;
        }
        _rest = here;
        _restSince = at;
        _segments = kept;
        _kept = default;
        _orderBodies = null;
        Reached = true;
        _goalReached = false;
        WalksThrough = false;
        ChargesThrough = false;
        Slides = false;
    }

    /// <summary>Whether the step at <paramref name="at"/> (a time from <see cref="Steps"/>) ends a piece of the path: the
    /// walker steps into one of its waypoints, where the client's MoveTo tests its goal (0x141e825b0).</summary>
    public bool EndsPiece(double at)
    {
        var segments = _segments;
        foreach (var s in segments)
            if (s.Cells.Length > 0 && s.End == at) return !s.Joined;
        return false;
    }

    /// <summary>Ends the walk at its goal once it has taken its steps up to <paramref name="until"/> (a lockstep client's
    /// MoveTo found its goal, 0x141e82310). Mid-piece the stop (0x141e38420) waits for the next tick, whose due steps the
    /// walker still takes: <paramref name="until"/> is that tick's end. At a waypoint the piece's step time is already
    /// spent and the walker stands there at once: <paramref name="until"/> is that step's time. The steps up to then stay,
    /// so a position asked for an earlier time is still the walked cell, and the time since the last step stays for the
    /// next walk as after any stop that waits for a tick (the stop clears only the step time, 0x141e35a50); none when the
    /// walk's own steps ended by then (the step loop ended it). A stop that waits for the tick from
    /// <paramref name="from"/> ends at the first waypoint that tick steps into, as at a path's end: the walker stands
    /// there, does not go on into the next piece, and keeps nothing of the step time (<see cref="WaypointIn"/>).</summary>
    public void StopAfter(double until, double? from = null)
    {
        _displacement.Stopped = true;
        var segments = _segments;
        bool atWaypoint = false;
        if (from is { } tick && WaypointIn(segments, tick, until) is { } waypoint)
            (until, atWaypoint) = (waypoint, true);
        // A stop scheduled at the start of a frame keeps its pending steps. Collision
        // can still reject them, so only settle through the already elapsed part.
        double elapsed = from is { } start ? Math.Min(start, until) : until;
        if (segments.Count != 0) PathEnding?.Invoke(elapsed, elapsed);
        _facing = PathFacing(segments, until);
        var kept = new List<Segment>();
        double last = segments.Count > 0 ? segments[0].T0 : until;
        bool beyond = false;
        foreach (var s in segments)
        {
            int k = 0;
            while (k < s.Cells.Length && s.T0 + (k + 1) * (double)s.Step <= until) k++;
            if (k > 0)
            {
                kept.Add(k == s.Cells.Length ? s : s with { Cells = s.Cells[..k] });
                last = s.T0 + k * (double)s.Step;
            }
            if (k < s.Cells.Length)
            {
                beyond = true;
                break;
            }
        }
        _rest = kept.Count > 0 ? kept[^1].Cells[^1] : segments.Count > 0 ? segments[0].From : _rest;
        _restSince = until;
        bool displacement = segments.Count > 0 && segments[0].Displacement is not null;
        _segments = kept;
        _kept = beyond && !atWaypoint && !displacement ? (Math.Max(0, until - last), until) : default;
        // 0x141e38420 clears +0x2c2 bit 4 (the per-order pass-through flag) before the stop frame's tick runs.
        _orderBodies = null;
        Reached = true;
        _goalReached = true;
        WalksThrough = false;
        ChargesThrough = false;
        Slides = false;
    }

    // When the tick from `from` to `until` steps the walker into a waypoint (the end of a piece of its path), if it does.
    // A stop pending in that tick ends the walk there: the client's step loop finds the piece done and no next one set
    // up, as at a path's end, and leaves the accumulator at zero (tick traces 2026-11-10: 19 of 19 such stops, where 31
    // of 31 that ended mid-piece kept the time since their last step).
    private static double? WaypointIn(List<Segment> segments, double from, double until)
    {
        foreach (var s in segments)
        {
            if (s.Cells.Length == 0 || s.End <= from) continue;
            if (s.End > until) break;
            if (!s.Joined) return s.End;
        }
        return null;
    }

    /// <summary>Ends the walk for an action that cancels it at <paramref name="now"/> (a hit's recovery, 0x141e9c700): the
    /// cancelled Move stops its walker with the same stop (0x141e38420), which waits for the tick. A walker on a client
    /// that runs on frames still takes the steps due in that frame and keeps the time since its last one
    /// (<see cref="StopAfter"/>); without frames it stands where it is. Returns where it stands.</summary>
    public (int X, int Y) Cancel(double now)
    {
        _displacement.Stopped = true;
        bool displacement = Slides || ChargesThrough;
        ChargesThrough = false;
        _orderSpeedScale = 1.0;
        if (FrameOf?.Invoke(now) is { } frame)
        {
            // A walker already standing has no step time for the stop to act on (0x141e38420 does nothing then): the
            // time an earlier stop left it stays for its next walk.
            if (Moving(frame.Start)) StopAfter(frame.End, frame.Start);
            else if (displacement && frame.Start < ArrivesAt)
            {
                var at = At(frame.Start, out _);
                Place(at.X, at.Y, frame.Start);
            }
            else _orderBodies = null;
        }
        else
        {
            var here = At(now, out _);
            Teleport(here.X, here.Y, now);
        }
        return _rest;
    }

    /// <summary>Whether the walker's client runs on frames at <paramref name="now"/>: a stop then belongs to the frame its
    /// message is written in, not to the moment the server decided it.</summary>
    public bool OnFrames(double now) => FrameOf?.Invoke(now) is not null;

    /// <summary>Paths again to the current order's target from where the walk ended, at <paramref name="at"/>.</summary>
    public (int X, int Y) Repath(double at) => Walk(_target, _maxRange, _tolerance, at, _precision, _onGround, speedScale: _orderSpeedScale, orderBodies: _orderBodies);

    /// <summary>Whether a cell meets the current order's goal for a target (0x141e81950, what the client's action tests
    /// before it swings): within <paramref name="reach"/> of it, the target's size (<paramref name="tolerance"/>, −1 for
    /// none) widening the reach, and with the line to the target's body on the projectile grid at the order's precision
    /// (<see cref="ClientPathfinder.InReach"/>).</summary>
    public bool InReachOf((int X, int Y) from, (int X, int Y) target, int reach, int tolerance) =>
        ClientPathfinder.InReach(from, target, 0, reach, tolerance, Grid, _precision);

    /// <summary>The current order's precision (MoveTo +0x528): 1 again once a search above 1 found nothing.</summary>
    public int Precision => _precision;

    /// <summary>Whether the current order tests its line on the walk grid (layer 0) rather than the projectile grid (layer 1).</summary>
    public bool WalkGrid => _onGround;

    /// <summary>The target's cell the current order last searched toward (MoveTo +0x550, which 0x141e82010 stores).</summary>
    public (int X, int Y) SearchedFor => _target;

    /// <summary>Changes the walking speed. As in the client, the segment in progress starts again from the walker's cell
    /// at the new pace, at once (a held walk when its hold ends), and the following segments are set up at the new speed.</summary>
    public void SetSpeed(double speed, double now)
    {
        if (!(speed > 0) || !double.IsFinite(speed)) throw new ArgumentOutOfRangeException(nameof(speed));
        if (Math.Abs(speed - _speed) < 1e-9) return;
        SetSpeedCore(speed, now);
    }

    private void SetSpeedCore(double speed, double now)
    {
        _speed = speed;
        // A slide keeps its own time: the walking speed is not what carries it.
        if (Slides) return;
        // On frames the message takes effect at the frame's start, on the cell the walker stands on then.
        now = Frame(now);
        var segments = _segments;
        // A frame stop pending (Cancel: StopAfter until the frame end) leaves the client's steps in this frame and
        // does not re-lay the active MoveTo for a movement stat; changing only Speed keeps the same stop-frame steps.
        if (Reached && _restSince > now && segments.Count > 0) return;
        var here = At(segments, now, out double fraction);
        int i = segments.FindIndex(s => now < s.End);
        if (i < 0) return;
        // The piece in progress, to its waypoint: steps already due were split off it (Joined), and go with it again.
        int last = i;
        while (segments[last].Joined && last + 1 < segments.Count) last++;
        var left = segments[i];
        var end = segments[last].Cells[^1];
        if (end == here) return;
        Volatile.Write(ref _explicitFacing, false);
        // A charge is the mover's direct move, not a MoveTo: the client lays its piece again only for an active MoveTo
        // (0x141ea3840 tests the Pathfinding's +0x54c bit 0 before 0x141e81de0), so a charge keeps its line and only its
        // speed changes. Live 2026-12-08: the charge's own speed message laid a charge again from a cell along it, and the
        // new line clipped a wall the client's went past.
        (int X, int Y)[] cells;
        float step;
        if (ChargesThrough)
        {
            var rest = new List<(int X, int Y)>();
            for (int j = i; j <= last; j++) rest.AddRange(segments[j].Cells);
            int at = rest.IndexOf(here);
            cells = rest.Skip(at + 1).ToArray();
            if (cells.Length == 0) return;
            step = StepTime(segments[i].From, end);
        }
        else
        {
            cells = ClientPathfinder.LineRest(here, end);
            step = StepTime(here, end);
        }
        double start = now < left.T0 ? left.T0 : left.Joined ? now : now - fraction * step;
        var walk = new List<Segment>(segments.Count - last) { new(here, cells, start, step) };
        for (int j = last + 1; j < segments.Count; j++)
        {
            var next = segments[j];
            walk.Add(next with { T0 = walk[^1].End, Step = StepTime(next.From, next.Cells[^1]) });
        }
        SettleTravel(now);
        _segments = walk;
    }

    /// <summary>Lays the piece in progress again from the walker's cell at the speed it has. The client does this to a
    /// walking actor for every stats message that names a movement stat, changed or not (its stat listener 0x141ea3840
    /// runs the active MoveTo's piece again, 0x141e81de0 → 0x141e37740): the straight line from here to the waypoint can
    /// step sideways at another cell than the line from where the piece began.</summary>
    public void Relay(double now) => SetSpeedCore(_speed, now);

    /// <summary>The walker's cell at <paramref name="now"/> (seconds, any monotonic clock).</summary>
    public (int X, int Y) Position(double now)
    {
        var walk = _segments;
        return SkipFrameAtRest && walk.Count == 0 ? _rest : At(walk, Frame(now), out _);
    }

    /// <summary>Whether positions between these instants stay inside their endpoints' box.
    /// A path can turn back, so check the intermediate walked cells as well as segment boundaries.</summary>
    public bool InsideEndpoints(double from, double until)
    {
        var walk = _segments;
        if (walk.Count == 0) return true;
        double start = Frame(from), end = Frame(until);
        if (start == end || start >= walk[^1].End) return true;
        var a = At(walk, start, out _);
        var b = At(walk, end, out _);
        bool Inside((int X, int Y) p) => p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X)
            && p.Y >= Math.Min(a.Y, b.Y) && p.Y <= Math.Max(a.Y, b.Y);
        foreach (var segment in walk)
        {
            if (segment.End <= start) continue;
            int first = ClampStep((start - segment.T0) / segment.Step, segment.Cells.Length);
            if (first == 0 && !Inside(segment.From)) return false;
            int last = ClampStep((end - segment.T0) / segment.Step, segment.Cells.Length);
            for (int i = Math.Max(0, first - 1); i < last; i++)
                if (!Inside(segment.Cells[i])) return false;
            if (segment.End >= end) break;
        }
        return true;
    }

    /// <summary>Facing of the path piece at this cell, or the last known facing when standing.</summary>
    public (int X, int Y) Facing(double now) => KnownFacing(now) ?? (0, -1);

    /// <summary>Returns null until a path or explicit turn establishes a heading.</summary>
    public (int X, int Y)? KnownFacing(double now)
    {
        var direction = PathFacing(Frame(now));
        return direction == default ? null : direction;
    }

    public void Face((int X, int Y) from, (int X, int Y) target)
    {
        if (from == target) return;
        _facing = (target.X - from.X, target.Y - from.Y);
        Volatile.Write(ref _explicitFacing, true);
    }

    (int X, int Y) PathFacing(double now) => PathFacing(_segments, now);

    (int X, int Y) PathFacing(List<Segment> walk, double now)
    {
        // An explicit turn (standing attack, lockstep walk-up swing, teleport face) wins over the last path segment.
        if (Volatile.Read(ref _explicitFacing)) return _facing;
        for (int i = walk.Count - 1; i >= 0; i--)
        {
            var segment = walk[i];
            if (now < segment.T0 || segment.Cells.Length == 0) continue;
            if (segment.Displacement is { } displacement) return displacement;
            var end = segment.Cells[^1];
            if (end != segment.From) return (end.X - segment.From.X, end.Y - segment.From.Y);
        }
        return _facing;
    }

    /// <summary>Where the current walk has the walker <paramref name="seconds"/> after <paramref name="now"/>: a cell
    /// ahead on its path. <see cref="Position"/> cannot answer that on frames: a time past the current frame reads as the
    /// frame's start (the walker has not stepped there yet).</summary>
    public (int X, int Y) Ahead(double now, double seconds) => At(Frame(now) + seconds, out _);

    /// <summary>The walk as it stands, to put back with <see cref="Restore"/> when an order turns out not to be taken.</summary>
    public Snapshot Save() => new(this);

    /// <summary>Puts back a walk saved with <see cref="Save"/>.</summary>
    public void Restore(Snapshot saved) => saved.Into(this);

    /// <summary>A walk's state (<see cref="Save"/>).</summary>
    public sealed class Snapshot
    {
        readonly List<Segment> _segments;
        readonly (int X, int Y) _rest, _target, _facing;
        readonly double _restSince;
        readonly (double At, double Moving, int Teleports)? _travel;
        readonly (double At, double Cells) _distance;
        readonly double _skillTravelCells;
        readonly double _orderSpeedScale;
        readonly Func<IReadOnlyList<ClientPathfinder.Blocker>>? _orderBodies;
        readonly (double, double) _kept;
        readonly int _maxRange, _tolerance, _precision;
        readonly (int? Owner, bool Stopped) _displacement;
        readonly bool _explicitFacing, _reached, _goalReached, _walksThrough, _chargesThrough, _slides, _onGround;

        internal Snapshot(PlayerWalk w)
        {
            _displacement = w._displacement;
            _travel = w._travel;
            _distance = w._distance;
            _skillTravelCells = w._skillTravelCells;
            _orderSpeedScale = w._orderSpeedScale;
            _orderBodies = w._orderBodies;
            _explicitFacing = Volatile.Read(ref w._explicitFacing);
            _facing = w._facing;
            _onGround = w._onGround;
            (_segments, _rest, _target, _restSince, _kept, _maxRange, _tolerance, _precision, _reached, _goalReached,
                _walksThrough, _chargesThrough, _slides) =
                (w._segments, w._rest, w._target, w._restSince, w._kept, w._maxRange, w._tolerance,
                    w._precision, w.Reached, w._goalReached, w.WalksThrough, w.ChargesThrough, w.Slides);
        }

        internal void Into(PlayerWalk w)
        {
            bool movedRest = w._rest != _rest;
            w._onGround = _onGround;
            (w._rest, w._target, w._restSince, w._kept, w._maxRange, w._tolerance, w._precision) =
                (_rest, _target, _restSince, _kept, _maxRange, _tolerance, _precision);
            (w.Reached, w._goalReached, w.WalksThrough, w.ChargesThrough, w.Slides) = (_reached, _goalReached, _walksThrough, _chargesThrough, _slides);
            w._displacement = _displacement;
            w._travel = _travel;
            w._distance = _distance;
            w._skillTravelCells = _skillTravelCells;
            w._orderSpeedScale = _orderSpeedScale;
            w._orderBodies = _orderBodies;
            w._facing = _facing;
            Volatile.Write(ref w._explicitFacing, _explicitFacing);
            w._segments = _segments;
            if (movedRest && !w.HasPath) w.Placed?.Invoke(_rest);
        }
    }

    /// <summary>Where the walker is within its current step at <paramref name="now"/>: the seconds since the step before
    /// (the client's accumulator, +0x244) and the step's length; (0, 0) when it stands or is held.</summary>
    public (double Into, double Step) StepPhase(double now) => Phase(Frame(now));

    private (double Into, double Step) Phase(double now)
    {
        var segments = _segments;
        foreach (var s in segments)
        {
            if (now >= s.End) continue;
            if (now < s.T0 || s.Displacement is not null) return (0, 0);
            double steps = (now - s.T0) / s.Step;
            return ((steps - Math.Floor(steps)) * s.Step, s.Step);
        }
        return (0, 0);
    }

    private (int X, int Y) At(double now, out double fraction) => At(_segments, now, out fraction);

    private (int X, int Y) At(List<Segment> segments, double now, out double fraction)
    {
        fraction = 0;
        foreach (var s in segments)
        {
            if (now >= s.End) continue;
            double steps = (now - s.T0) / s.Step;
            if (!(steps > 0)) return s.From;
            int done = ClampStep(steps, s.Cells.Length);
            if (s.Displacement is null && done < s.Cells.Length) fraction = steps - done;
            return done == 0 ? s.From : s.Cells[done - 1];
        }
        return segments.Count == 0 ? _rest : segments[^1].Cells[^1];
    }

    /// <summary>A new walk order at <paramref name="now"/> (a Move click, C→S 0x25). Returns where the walker is now
    /// (what the echo must report).</summary>
    public (int X, int Y) Order(int targetX, int targetY, double now) => Walk((targetX, targetY), 0, -1, now);

    private const double MaxOrderSpeedScale = 1000.0;

    /// <summary>A walk order whose segments advance at <paramref name="speedScale"/> times the walker's speed. An
    /// ordinary <see cref="Order(int,int,double)"/> or <see cref="Cancel"/> resets the scale to 1.</summary>
    public (int X, int Y) Order(int targetX, int targetY, double now, double speedScale) =>
        Order(targetX, targetY, now, speedScale, null);

    /// <summary>A scaled walk order that only <paramref name="bodies"/> stand in the way of (<see cref="OrderBodies"/>);
    /// null: the walker's own.</summary>
    public (int X, int Y) Order(int targetX, int targetY, double now, double speedScale,
        Func<IReadOnlyList<ClientPathfinder.Blocker>>? bodies)
    {
        if (!double.IsFinite(speedScale) || speedScale <= 0 || speedScale > MaxOrderSpeedScale)
            throw new ArgumentOutOfRangeException(nameof(speedScale), speedScale,
                $"Speed scale must be finite, positive, and at most {MaxOrderSpeedScale}.");
        return Walk((targetX, targetY), 0, -1, now, speedScale: speedScale, orderBodies: bodies);
    }

    public (int X, int Y) Order(int targetX, int targetY, double now, IReadOnlyList<ClientPathfinder.Blocker> bodies) =>
        Walk((targetX, targetY), 0, -1, now, snapshot: bodies);

    /// <summary>Puts the walker at a cell (a teleport, e.g. S→C 0x1b7): no walk in progress.</summary>
    public void Teleport(int x, int y, double now) => Put(x, y, now, displaced: true);

    /// <summary>Commits a travel skill's displacement at its actual landing.</summary>
    public void TeleportForSkill(int x, int y, double now) => Put(x, y, now, displaced: true, skillTravel: true);

    /// <summary>Puts the walker at a cell without counting it as a teleport (<see cref="ObserveTravel"/>): a
    /// correction of where the server thinks the walker is, not a displacement. No walk in progress.</summary>
    public void Place(int x, int y, double now) => Put(x, y, now, displaced: false);

    /// <summary>Monotonic counter incremented whenever <see cref="Teleport"/> actually moves the walker to a different cell.</summary>
    public int TeleportCount { get; private set; }
    public double LastDisplacementAt { get; private set; } = double.NegativeInfinity;

    void Put(int x, int y, double now, bool displaced, bool skillTravel = false)
    {
        DisplacementAction = null;
        var from = displaced ? At(now, out _) : (x, y);
        if (from != (x, y))
        {
            TeleportCount++;
            LastDisplacementAt = now;
            if (skillTravel && TrackDistance)
            {
                double dx = (double)x - from.Item1, dy = (double)y - from.Item2;
                _skillTravelCells += Math.Sqrt(dx * dx + dy * dy);
            }
        }
        if (displaced && _travel is not null)
        {
            SettleTravel(now);
            if (_travel is { } travel && from != (x, y))
                _travel = (travel.At, travel.Moving, travel.Teleports + 1);
        }
        else SettleDistance(now);
        Slides = false;
        _orderSpeedScale = 1.0;
        _orderBodies = null;
        bool relocated = HasPath || _rest != (x, y);
        // SettleDistance already notified listeners for an existing path.
        if (relocated && !HasPath) PathEnding?.Invoke(now, now);
        _rest = (x, y);
        _restSince = now;
        _segments = EmptySegments;
        Reached = true;
        _goalReached = true;
        WalksThrough = false;
        ChargesThrough = false;
        if (relocated) Placed?.Invoke(_rest);
    }

    /// <summary>Holds the walker where it is for <paramref name="seconds"/>; then the walk goes on, as the client's does
    /// after a hit's recovery. A hold already running that lasts longer keeps its end.</summary>
    public void Pause(double now, double seconds)
    {
        if (!double.IsFinite(now) || !double.IsFinite(seconds)) return;
        // As a stop: the hold starts after the frame's steps.
        if (FrameOf?.Invoke(now) is { } frame) (now, seconds) = (frame.End, seconds - (frame.End - frame.Start));
        if (!double.IsFinite(now) || !double.IsFinite(seconds) || seconds <= 0) return;
        var segments = _segments;
        var here = At(segments, now, out double fraction);
        int i = segments.FindIndex(s => now < s.End);
        if (i < 0) return;
        var left = segments[i];
        int done = ClampStep((now - left.T0) / left.Step, left.Cells.Length);
        // A rounding boundary can put the entire piece before the hold. Never publish an empty Cells array.
        var walk = new List<Segment>(segments.Count - i);
        double start = Math.Max(left.T0, now + seconds - fraction * left.Step);
        if (done < left.Cells.Length)
            walk.Add(left with { From = here, Cells = left.Cells[done..], T0 = start });
        for (int j = i + 1; j < segments.Count; j++)
            walk.Add(segments[j] with { T0 = walk.Count == 0 ? start : walk[^1].End });
        if (walk.Count == 0) return;
        Volatile.Write(ref _explicitFacing, false);
        SettleTravel(now);
        _segments = walk;
    }

    /// <summary>When the current walk ends (when it ended, once the walker stands), holds included.</summary>
    public double ArrivesAt
    {
        get
        {
            var walk = _segments;
            return walk.Count == 0 ? _restSince : walk[^1].End;
        }
    }

    /// <summary>The current path's moving interval, excluding any hold before its first step.</summary>
    public (double From, double Until)? MovingInterval
    {
        get
        {
            var walk = _segments;
            return walk.Count == 0 ? null : (walk[0].T0, walk[^1].End);
        }
    }

    /// <summary>Whether the walker is under way: it has a walk left and is not held (<see cref="Pause"/>).</summary>
    public bool Moving(double now)
    {
        var walk = _segments;
        return walk.Count > 0 && walk[0].T0 <= now && now < walk[^1].End;
    }

    /// <summary>The exact part of an interval the walker is under way, with holds and arrival boundaries included.</summary>
    public double MovingSeconds(double from, double until)
    {
        if (!(until > from)) return 0;
        var segments = _segments;
        double seconds = 0;
        foreach (var segment in segments)
            if (segment.Displacement is null)
                seconds += Math.Max(0, Math.Min(segment.End, until) - Math.Max(segment.T0, from));
        return Math.Min(until - from, seconds);
    }

    /// <summary>Elapsed moving time and displaced teleports, including superseded walk orders.</summary>
    public (double Moving, int Teleports) ObserveTravel(double now)
    {
        _travel ??= (now, 0, 0);
        var travel = _travel.Value;
        return (travel.Moving + MovingSeconds(travel.At, now), travel.Teleports);
    }

    private void SettleTravel(double now)
    {
        if (_travel is { } travel && now > travel.At)
            _travel = (now, travel.Moving + MovingSeconds(travel.At, now), travel.Teleports);
        SettleDistance(now);
    }

    /// <summary>Distance along the walked cells, excluding teleports and corrections.</summary>
    public double TravelledCells(double now) => TrackDistance
        ? _distance.Cells + PathDistance(_distance.At, Frame(now)) : 0;

    public double TravelledCellsWithSkills(double now) => TravelledCells(now) + _skillTravelCells;

    private void SettleDistance(double now)
    {
        if (HasPath) PathEnding?.Invoke(now, now);
        _facing = PathFacing(now);
        if (!TrackDistance || now <= _distance.At) return;
        _distance = (now, _distance.Cells + PathDistance(_distance.At, now));
    }

    private double PathDistance(double from, double until)
    {
        if (until <= from) return 0;
        var segments = _segments;
        double cells = 0;
        foreach (var segment in segments)
        {
            if (segment.End <= from) continue;
            if (segment.T0 >= until) break;
            if (segment.Displacement is not null) continue;
            int first = from <= segment.T0 ? 0 : ClampStep((from - segment.T0) / segment.Step, segment.Cells.Length);
            int last = until >= segment.End
                ? segment.Cells.Length : ClampStep((until - segment.T0) / segment.Step, segment.Cells.Length);
            if (first >= last) continue;
            var a = first == 0 ? segment.From : segment.Cells[first - 1];
            var b = segment.Cells[last - 1];
            int x = Math.Abs(b.X - a.X), y = Math.Abs(b.Y - a.Y);
            // Each piece is a Bresenham line, with one or two axes advancing at each step.
            cells += Math.Max(x, y) + (Math.Sqrt(2) - 1) * Math.Min(x, y);
        }
        return cells;
    }

    /// <summary>Where the current walk ends.</summary>
    public (int X, int Y) Destination
    {
        get
        {
            var walk = _segments;
            return walk.Count == 0 ? _rest : walk[^1].Cells[^1];
        }
    }

    /// <summary>
    /// Walks toward a target only until it is within <paramref name="reach"/> cells (a melee attack or a click on an
    /// object: the client walks into range first, the pathfinder's max range). Returns where the walker is now, where it
    /// stops and when; when it is already in reach it stays, on frames where the frame's steps leave it (the stop waits
    /// for them, 0x141e38420). <paramref name="tolerance"/> is the target object's size
    /// (ObjectSize − 1), subtracted from the distance before the range test, as the client's MoveTo sends it (a monster:
    /// its ObjectSize − 1; −1 for none). Without it the stop lands up to that many cells closer to the target than the
    /// client's. <paramref name="precision"/> is the order's: the projectile grid value every cell of the line from the
    /// stop to the target must hold (1 for a melee attack, 3 for a bow's), when the walk has the grid.
    /// </summary>
    public ((int X, int Y) Here, (int X, int Y) Stop, double At) Approach(int targetX, int targetY, double reach, double now,
        int tolerance = -1, int precision = 1) =>
        Approach(targetX, targetY, reach, now, tolerance, precision, walkGrid: false);

    public ((int X, int Y) Here, (int X, int Y) Stop, double At) Approach(int targetX, int targetY, double reach, double now,
        int tolerance, int precision, bool walkGrid)
    {
        var here = Walk((targetX, targetY), (int)reach, tolerance, now, precision, walkGrid);
        var walk = _segments;
        return (here, walk.Count == 0 ? _rest : walk[^1].Cells[^1], walk.Count == 0 ? _restSince : walk[^1].End);
    }

    /// <summary>
    /// Walks up to an object to use it (C→S 0x24 on an NPC, the stash, a waypoint, an area transition), as the client
    /// does: max range the object's size + 3 and the size as the tolerance (live 2026-10-21: an NPC, size 4, walks with
    /// max 7, tolerance 4; the stash, 2, with 5 and 2; a waypoint, 5, with 8 and 5).
    /// </summary>
    /// <param name="objectSize">The object's Positioned size (object_size − 1).</param>
    public ((int X, int Y) Here, (int X, int Y) Stop, double At) WalkUpTo(int targetX, int targetY, int objectSize, double now)
    {
        var here = Walk((targetX, targetY), objectSize + 3, objectSize, now);
        var walk = _segments;
        return (here, walk.Count == 0 ? here : walk[^1].Cells[^1], walk.Count == 0 ? _restSince : walk[^1].End);
    }

    /// <summary>Whether a cell is in walk-up range of an object (the pathfinder's goal test for <see cref="WalkUpTo"/>:
    /// the distance less the object's size within the size + 3).</summary>
    public static bool InWalkUpRange((int X, int Y) cell, (int X, int Y) target, int objectSize)
    {
        int dx = cell.X - target.X, dy = cell.Y - target.Y;
        return MathF.Max(MathF.Sqrt((uint)(dx * dx + dy * dy)) - objectSize, 0f) <= objectSize + 3;
    }

    /// <summary>Walk-up range for an object that may stand where nobody can walk (The Reliquary's Pearl Case on its
    /// pedestal, 7 cells from the nearest floor): in <see cref="InWalkUpRange"/>, or no farther than the nearest walkable
    /// cell within <paramref name="search"/> cells is, plus the usual reach of 3.</summary>
    public static bool InReach((int X, int Y) cell, (int X, int Y) target, int objectSize, Func<int, int, bool>? walkable, int search = 16)
    {
        if (InWalkUpRange(cell, target, objectSize)) return true;
        if (walkable is null) return false;
        double nearest = double.MaxValue;
        for (int y = target.Y - search; y <= target.Y + search; y++)
            for (int x = target.X - search; x <= target.X + search; x++)
                if (walkable(x, y)) nearest = Math.Min(nearest, Math.Sqrt((double)(x - target.X) * (x - target.X) + (double)(y - target.Y) * (y - target.Y)));
        double here = Math.Sqrt((double)(cell.X - target.X) * (cell.X - target.X) + (double)(cell.Y - target.Y) * (cell.Y - target.Y));
        return nearest < double.MaxValue && here <= nearest + 3;
    }

    /// <summary>
    /// Shield Charge's run (setup 0x141a6e4f0): no search, a straight line to the aim cut to <paramref name="range"/> cells,
    /// extended by <paramref name="extraDistance"/>, and raycast forward along walkable cells (0x141a7b120). When the
    /// resulting travel distance is below <paramref name="minDistance"/> (24 cells at 0x141a6ee79, dx²+dy² &lt; 0x240), the
    /// client does not move and performs the in-place end attack instead.
    /// </summary>
    public (int X, int Y) Charge(int targetX, int targetY, int range, double now) =>
        Charge(targetX, targetY, range, now, extraDistance: 0, minDistance: 0, out _);

    public (int X, int Y) Charge(int targetX, int targetY, int range, double now, int extraDistance, int minDistance, out bool charged) =>
        Charge(targetX, targetY, range, now, extraDistance, minDistance, out charged, 0);

    /// <summary>A charge whose windup starts now. The first step waits until after the windup, even on frames.</summary>
    public (int X, int Y) ChargeAfter(int targetX, int targetY, int range, double now, double delay) =>
        Charge(targetX, targetY, range, now, 0, 0, out _, delay);

    /// <summary>Move the start of a pending charge without reissuing its line or changing its step speed.</summary>
    public void RetimeChargeStart(double now, double start)
    {
        if (!double.IsFinite(now) || !double.IsFinite(start)) return;
        var path = _segments;
        if (!ChargesThrough || path.Count != 1 || path[0].T0 <= now || start < now) return;
        _segments = [path[0] with { T0 = start }];
    }

    private (int X, int Y) Charge(int targetX, int targetY, int range, double now, int extraDistance, int minDistance,
        out bool charged, double delay)
    {
        _orderSpeedScale = 1.0;
        _orderBodies = null;
        now = Frame(now);
        var here = At(now, out double fraction);
        if (MovementBlocked(now))
        {
            Teleport(here.X, here.Y, now);
            charged = false;
            return here;
        }
        int dx = targetX - here.X, dy = targetY - here.Y;
        (int X, int Y) end = (targetX, targetY);
        if (dx != 0 || dy != 0)
        {
            float length = MathF.Sqrt((float)dx * dx + (float)dy * dy);
            if (length > range)
            {
                float scale = range / length;
                end = (here.X + (int)MathF.Floor(dx * scale + .5f), here.Y + (int)MathF.Floor(dy * scale + .5f));
            }
            if (extraDistance != 0)
            {
                int edx = end.X - here.X, edy = end.Y - here.Y;
                float elen = MathF.Sqrt((float)edx * edx + (float)edy * edy);
                if (elen > 0f)
                {
                    float escale = (elen + extraDistance) / elen;
                    end = (here.X + (int)MathF.Floor(edx * escale + .5f), here.Y + (int)MathF.Floor(edy * escale + .5f));
                }
            }
            // Forward walkable raycast (0x141a7b120): stop at the last walkable cell before the first unwalkable cell.
            var last = here;
            foreach (var cell in ClientPathfinder.Line(here, end).Skip(1))
            {
                if (cell.X < 0 || cell.Y < 0 || cell.X >= _w || cell.Y >= _h || !Floor(cell.X, cell.Y)) break;
                last = cell;
            }
            end = last;
        }
        long cdx = end.X - here.X, cdy = end.Y - here.Y;
        if (end == here || (minDistance > 0 && cdx * cdx + cdy * cdy < (long)minDistance * minDistance))
        {
            Cancel(now);
            charged = false;
            return here;
        }
        (_target, _maxRange, _tolerance) = (end, 0, -1);
        Follow([here, end], here, delay > 0 ? 0 : fraction, 0, now, delay);
        ChargesThrough = true;
        Reached = true;
        _goalReached = true;
        WalksThrough = false;
        charged = true;
        return here;
    }

    private (int X, int Y) Walk((int X, int Y) target, int maxRange, int tolerance, double now, int precision = 1,
        bool walkGrid = false, IReadOnlyList<ClientPathfinder.Blocker>? snapshot = null, double speedScale = 1.0,
        Func<IReadOnlyList<ClientPathfinder.Blocker>>? orderBodies = null)
    {
        now = Frame(now);
        _orderSpeedScale = speedScale;
        _orderBodies = orderBodies;
        var here = At(now, out double fraction);
        if (MovementBlocked(now))
        {
            Teleport(here.X, here.Y, now);
            return here;
        }
        var bodies = snapshot ?? (orderBodies ?? _blockers)();
        _precision = precision;
        _onGround = walkGrid;
        var grid = Grid;
        // MoveTo tries the goal where the walker stands first (0x141e81950): in range with the line to the target's body,
        // there is nothing to walk.
        bool reached = ClientPathfinder.InReach(here, target, 0, maxRange, tolerance, grid, precision);
        List<(int X, int Y)> path = [];
        bool startWalkable;
        if (_walkCells is { } walkCells)
        {
            var barrier = _barrierProvider?.Invoke();
            if (barrier is { Count: > 0 })
            {
                var fastGrid = new ClientPathfinder.BarrierByteWalkGrid(walkCells, _w, _h, _walkMinValue, barrier);
                if (!reached)
                    path = ClientPathfinder.FindPath(here, target, fastGrid, _w, _h, bodies, _size, 0, maxRange, tolerance, _limit, grid, precision, out reached);
                startWalkable = fastGrid.Walkable(here.X, here.Y);
            }
            else
            {
                var fastGrid = new ClientPathfinder.ByteWalkGrid(walkCells, _w, _h, _walkMinValue);
                if (!reached)
                    path = ClientPathfinder.FindPath(here, target, fastGrid, _w, _h, bodies, _size, 0, maxRange, tolerance, _limit, grid, precision, out reached);
                startWalkable = fastGrid.Walkable(here.X, here.Y);
            }
        }
        else
        {
            if (!reached)
                path = ClientPathfinder.FindPath(here, target, _walkable, _w, _h, bodies, _size, 0, maxRange, tolerance, _limit, grid, precision, out reached);
            startWalkable = _walkable(here.X, here.Y);
        }
        if (!reached && path.Count == 0 && precision > 1)
        {
            // Nothing found at a precision above 1: the goal is tried where the walker stands at 1, which the order then
            // keeps (0x141e82010); the client shoots from here when that holds.
            _precision = 1;
            reached = ClientPathfinder.InReach(here, target, 0, maxRange, tolerance, grid, 1);
        }
        (_target, _maxRange, _tolerance) = (target, maxRange, tolerance);
        // No step to take: the client ends the action instead of pathing again (0x141e82010 with nothing found).
        Reached = reached || path.Count < 2;
        _goalReached = reached;
        WalksThrough = !startWalkable || ClientPathfinder.ObjectBlocks(bodies, here.X, here.Y, _size + 1, _size + 4);
        // A stop takes effect after the frame's steps (0x141e38420). The caller reports here, where the client is now; the
        // walker stands where the client will, or the next start puts the client back up to two cells, and keeps the time
        // since its last step for the next walk (_kept).
        if (path.Count < 2 && Moving(now))
        {
            if (FrameOf?.Invoke(now) is { } frame)
            {
                // On frames the steps still due in the tick stay steps of the walk, so the step pass checks each against
                // the bodies as the client's tick does (a blocked one ends the walk where it stands, nothing kept), and
                // the tick ends the walk at a waypoint it steps into (StopAfter).
                StopAfter(frame.End, now);
                _goalReached = reached;
                return here;
            }
            // Predictive uses a continuous clock: its frame boundary is unknown, but the same stop retains time.
            double stopAt = now;
            var stop = At(stopAt, out _);
            var kept = (Phase(stopAt).Into, stopAt);
            Teleport(stop.X, stop.Y, now);
            // At its goal only when it was in range where it stood, not when the search found no path (ReachedGoal).
            _goalReached = reached;
            _kept = kept;
            return here;
        }
        // The stop's own frame went to the old walk's steps already: a walk set up in it takes no kept time.
        Follow(path, here, fraction, now >= _kept.From ? _kept.Seconds : 0, now);
        return here;
    }

    // `kept`: the time since the last step that a walk from a stand starts with.
    /// <summary>A straight run to a cell, evenly over <paramref name="seconds"/> from <paramref name="now"/>, that no gap or
    /// body stops (<see cref="Slides"/>): a travel skill whose client action carries the mover along the line in its own
    /// time, not at the walking speed.</summary>
    public void Slide(int x, int y, double seconds, double now) =>
        SlideAfter(x, y, 0, seconds, now);

    /// <summary>Starts a slide after a windup. Only the order time goes through FrameOf, which clamps
    /// future times to the current frame. No steps are due while the actor is winding up.</summary>
    public void SlideAfter(int x, int y, double delay, double seconds, double now)
    {
        if (!double.IsFinite(now) || !double.IsFinite(delay) || !double.IsFinite(seconds)) return;
        now = Frame(now);
        if (!double.IsFinite(now)) return;
        var here = At(now, out _);
        var cells = ClientPathfinder.LineRest(here, (x, y));
        if (cells.Length == 0 || seconds <= 0)
        {
            Teleport(x, y, now);
            return;
        }
        if (delay > 0)
            StartSlide(here, (x, y), now, [new Segment(here, cells, now + delay, seconds / cells.Length,
                Displacement: (x - here.X, y - here.Y))]);
        else
            StartSlide(here, (x, y), now, [new Segment(here, cells, now, (float)(seconds / cells.Length))]);
    }

    /// <summary>Scales only the time remaining on a slide, including any windup. Preserve the
    /// original cells and the fraction of the step in progress when the new rate took effect.</summary>
    public void RetimeSlide(double now, double timeScale)
    {
        var segments = _segments;
        if (!double.IsFinite(now) || !Slides || segments.Count == 0 || now >= segments[^1].End || timeScale == 1
            || !(timeScale > 0) || !double.IsFinite(timeScale)) return;
        var retimed = new List<Segment>(segments.Count + 1);
        foreach (var segment in segments)
        {
            if (segment.End <= now) { retimed.Add(segment); continue; }
            int done = ClampStep((now - segment.T0) / segment.Step, segment.Cells.Length);
            // Steps tests the timestamps themselves. Match its inclusive upper bound even on a rounding boundary.
            if (done < segment.Cells.Length && segment.T0 + (done + 1) * segment.Step <= now) done++;
            if (done > 0 && segment.T0 + done * segment.Step > now) done--;
            if (done > 0) retimed.Add(segment with { Cells = segment.Cells[..done], Joined = true });
            double start = segment.T0 + done * segment.Step;
            retimed.Add(segment with
            {
                From = done == 0 ? segment.From : segment.Cells[done - 1],
                Cells = done == 0 ? segment.Cells : segment.Cells[done..],
                T0 = now + (start - now) * timeScale,
                Step = segment.Step * timeScale,
            });
        }
        SettleTravel(now);
        _segments = retimed;
    }

    /// <summary>Displaces the actor in a straight line with each axis rounded independently during the action.</summary>
    public void SlideToRoundedCell((int X, int Y) from, (int X, int Y) to, double seconds, double now)
    {
        if (from == to || seconds <= 0)
        {
            Teleport(to.X, to.Y, now);
            return;
        }
        var delta = (X: to.X - from.X, Y: to.Y - from.Y);
        var direction = (X: Math.Sign(delta.X), Y: Math.Sign(delta.Y));
        double end = now + seconds, start = now;
        var cell = from;
        var segments = new List<Segment>();
        while (cell != to)
        {
            double nextX = cell.X == to.X ? double.PositiveInfinity : Crossing(cell.X - from.X, delta.X);
            double nextY = cell.Y == to.Y ? double.PositiveInfinity : Crossing(cell.Y - from.Y, delta.Y);
            double at = Math.Min(nextX, nextY);
            var next = (cell.X + (nextX == at ? direction.X : 0), cell.Y + (nextY == at ? direction.Y : 0));
            if (at > start) segments.Add(new(cell, [next], start, at - start, Joined: true, Displacement: delta));
            (start, cell) = (at, next);
        }
        if (start < end) segments.Add(new(to, [to], start, end - start, Displacement: delta));

        // floor(delta * progress + .5) enters a negative step just after its half-cell boundary.
        double Crossing(int offset, int distance)
        {
            double at = now + seconds * ((Math.Abs(offset) + .5) / Math.Abs(distance));
            return distance < 0 ? Math.BitIncrement(at) : at;
        }

        StartSlide(from, to, now, segments);
        TeleportCount++;
        if (_travel is { } travel) _travel = (travel.At, travel.Moving, travel.Teleports + 1);
    }

    private void StartSlide((int X, int Y) here, (int X, int Y) to, double now, List<Segment> segments)
    {
        DisplacementAction = null;
        Volatile.Write(ref _explicitFacing, false);
        _orderSpeedScale = 1.0;
        _orderBodies = null;
        (_target, _maxRange, _tolerance) = (to, 0, -1);
        _kept = default;
        _rest = here;
        _restSince = now;
        if (here != to) LastDisplacementAt = now;
        SettleTravel(now);
        Reached = true;
        _goalReached = true;
        WalksThrough = false;
        ChargesThrough = false;
        Slides = true;
        _segments = segments;
    }

    private void Follow(IReadOnlyList<(int X, int Y)> path, (int X, int Y) here, double fraction, double kept, double now, double delay = 0)
    {
        DisplacementAction = null;
        Slides = false;
        ChargesThrough = false;
        if (path.Count < 2)
        {
            _rest = here;
            _restSince = now;
            SettleTravel(now);
            _segments = EmptySegments;
            return;
        }
        Volatile.Write(ref _explicitFacing, false);
        bool standing = !Moving(now);
        var walk = new List<Segment>(path.Count - 1);
        double t = now + delay;
        for (int i = 1; i < path.Count; i++)
        {
            var cells = ClientPathfinder.LineRest(path[i - 1], path[i]);
            float step = StepTime(path[i - 1], path[i]);
            // The first step comes when the step in progress would have: its elapsed fraction carries over. From a stand,
            // the time a stop kept carries over as it is.
            if (i == 1) t -= standing ? kept : fraction * step;
            walk.Add(new Segment(path[i - 1], cells, t, step));
            t += cells.Length * (double)step;
        }
        if (walk.Count > 0) _kept = default;
        // Whole: monsters' walks are read outside the lock too (Rampage's weapons).
        _rest = here;
        _restSince = now;
        SettleTravel(now);
        _segments = InFrame(walk, now);
    }

    // A kept time of a step or more leaves steps due before the order's frame. The client's first tick takes them all, as
    // its loop steps while the accumulator holds a step (0x141e35a50), so they go in the order's frame, in order, before
    // the walk's first step not yet due and the frame's end (evenly: the step pass reads only a step's frame and order),
    // not before the frame, where no frame's pass would check them and the frame's start would show them.
    private List<Segment> InFrame(List<Segment> walk, double now)
    {
        static int Due(Segment s, double at)
        {
            int n = 0;
            while (n < s.Cells.Length && s.T0 + (n + 1) * (double)s.Step <= at) n++;
            return n;
        }
        int due = 0;
        double next = double.PositiveInfinity;
        foreach (var s in walk)
        {
            int d = Due(s, now);
            due += d;
            if (d < s.Cells.Length)
            {
                next = s.T0 + (d + 1) * (double)s.Step;
                break;
            }
        }
        if (due == 0) return walk;
        float minGap = Math.Max(float.Epsilon, (float)(Math.BitIncrement(now) - now));
        while (now + (double)minGap <= now) minGap = MathF.BitIncrement(minGap);
        float gap;
        if (FrameOf?.Invoke(now) is { } frame)
        {
            if (frame.End <= now) return walk;
            gap = (float)((Math.Min(next, frame.End) - now) / (due + 1));
            if (!(gap > 0f) || now + (double)gap <= now) gap = minGap;
        }
        else
        {
            // With no known client frame, retain the continuous clock. Due steps belong just after the order, so its
            // origin stays put and the collision pass sees every step. Use clock precision, not an invented tick delay.
            gap = minGap;
        }
        var placed = new List<Segment>();
        int before = 0;
        foreach (var s in walk)
        {
            int d = Due(s, now);
            if (d == 0)
            {
                placed.Add(s);
                continue;
            }
            placed.Add(new Segment(s.From, s.Cells[..d], now + before * (double)gap, gap, Joined: d < s.Cells.Length));
            if (d < s.Cells.Length) placed.Add(s with { From = s.Cells[d - 1], Cells = s.Cells[d..], T0 = s.T0 + d * (double)s.Step });
            before += d;
        }
        return placed;
    }

    // 0x141e50880: the segment's time is its length over the speed, spread evenly over its major-axis steps.
    private float StepTime((int X, int Y) a, (int X, int Y) b)
    {
        int dx = b.X - a.X, dy = b.Y - a.Y;
        double speed = _speed * _orderSpeedScale;
        float total = MathF.Sqrt(dx * dx + dy * dy) / (float)Math.Max(1e-9, speed);
        return total / Math.Max(Math.Abs(dx), Math.Abs(dy));
    }
}
