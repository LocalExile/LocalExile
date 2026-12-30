using System.Collections.Concurrent;
using System.Diagnostics;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The frames of one area: an instance's (InstanceWorld.Frames), shared by every connection in it, or a connection's own
/// outside any instance. One driver steps them on the area's Clock grid (frame n ends at n × FrameMs), and it is the only
/// one that changes the area: every connection's messages, entry and close, every loop and every continuation of game code
/// run in its frame (FrameContext), on its thread. At each boundary it runs what the last step left, handles the messages
/// (Input), ends every member's frame (their records and the area's delta go out, then S→C 0x2b7), steps the area, and
/// completes the loop waits that fall due, in PlayerUpdateRole order and, within a role, in the order the connections came.
/// What a step sends goes out in the frame that starts at the boundary, the one its frame time (Time) names. With no
/// connection the area has no frames: it stands still until someone comes (InstanceRegistry.Lifetime forgets it 6 minutes
/// after the last one left).
/// </summary>
/// <remarks>
/// A wait is a whole number of frames, rounded to the nearest (at least 1): 16 and 32 ms are 1 frame, 50 ms 2, 100 ms 3,
/// 250 ms 8. The loops integrate the time that passed between their steps, so their per-second rates are kept. While the
/// area has no driver (before the first member's frames start, after the last one left), a wait is a plain delay.
/// Differs from GGG: its server steps its world in frames, so a frame is a tick of the simulation. Ours walks on the clock,
/// so frames are laid over it, and a frame missed by a late timer goes out at once instead of being lost (a free 33 ms
/// timer drifted 28 to 47 ms apart, with gaps to 390 ms; GGG's spacing is 30 to 36 ms). The Clock stops in the Escape
/// menu's pause, and so do the frames.
/// </remarks>
public sealed class AreaFrames
{
    public const int BudgetFrames = 256;
    static readonly int Roles = Enum.GetValues<PlayerUpdateRole>().Length;

    sealed class Waiter(long due, PlayerUpdateRole role, int member, long order) : TaskCompletionSource(TaskCreationOptions.None)
    {
        public readonly long Due = due, Order = order;
        public readonly int Member = member;
        public readonly PlayerUpdateRole Role = role;
        public CancellationTokenRegistration Cancel;
    }

    sealed class Member(Player player, ClientInbox? inbox, CancellationTokenSource? reading, int order)
    {
        public readonly Player Player = player;
        public readonly ClientInbox? Inbox = inbox;
        public readonly CancellationTokenSource? Reading = reading;
        public readonly int Order = order;
        // Its frames to the client, from Join on.
        public string Remote = "";
        public System.Net.Sockets.NetworkStream Stream = null!;
        public GameServer.Core.Protocol.Login.ConnectionCiphers Ciphers = null!;
        public double First = double.NaN;
        public double LastEnded = double.NaN;
        // The creates its client was missing are in the area's delta (Program.Joining).
        public bool Joined;
        public bool Framed => !double.IsNaN(First);
        // The message batch its handler is on: one at a time, in the order sent.
        public Task Handling = Task.CompletedTask;
        public Action? OnFirstFrame;
        public bool Detached;
    }

    /// <summary>
    /// The area's frame as a SynchronizationContext: what the game's code awaits continues here, in the frame's pumps on the
    /// driver's thread (<see cref="Pump"/>), and never on another thread. The area's state then has one owner, its frame,
    /// and nothing in it locks.
    /// </summary>
    public sealed class FrameContext(AreaFrames owner) : SynchronizationContext
    {
        readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> posted = new();
        TaskCompletionSource? waiting;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            lock (owner.gate)
            {
                if (owner.running || owner.stopping || owner.restartPending)
                {
                    EnqueueLocked(callback, state);
                    return;
                }
            }
            // No driver runs this area anymore: run off-frame so posted continuations never strand,
            // while gating against a newly started driver.
            ThreadPool.QueueUserWorkItem(static work => work.Owner.RunOffFrameFallback(work.Callback, work.State),
                (Owner: owner, Callback: callback, State: state), preferLocal: false);
        }

        internal void EnqueueLocked(SendOrPostCallback callback, object? state)
        {
            posted.Enqueue((callback, state));
            Interlocked.Exchange(ref waiting, null)?.TrySetResult();
        }

        /// <summary>Completes when something is posted (at once if something waits already).</summary>
        internal Task Posted()
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref waiting, signal);
            if (!posted.IsEmpty) signal.TrySetResult();
            return signal.Task;
        }
        public override void Send(SendOrPostCallback callback, object? state)
        {
            if (Current == this) { callback(state); return; }
            if (owner.IsCurrentOffFrame())
                throw new InvalidOperationException(
                    "Cannot synchronously Send to AreaFrames from its own off-frame fallback callback.");
            using var done = new ManualResetEventSlim();
            Post(_ => { try { callback(state); } finally { done.Set(); } }, null);
            done.Wait();
        }
        public override SynchronizationContext CreateCopy() => this;
        internal bool TryTake(out (SendOrPostCallback Callback, object? State) work) => posted.TryDequeue(out work);
        internal bool IsEmpty => posted.IsEmpty;
    }

    readonly FrameContext context;
    readonly Action? onIdle;

    public AreaFrames(Func<Stopwatch> clock, Action? onIdle = null)
    {
        this.clock = clock;
        this.onIdle = onIdle;
        context = new(this);
    }

    readonly Func<Stopwatch> clock;

    /// <summary>One frame's costs: the step's loops run on the driver (StepMs), the wait for the ones that went on
    /// asynchronously (SettleMs), and the members' frame writes (WriteMs, Records, Bytes). RoleMs[r] is how long the loops of
    /// role r ran on the driver in the step (up to their next await); Contention is the process's lock contentions during it.</summary>
    public readonly record struct FrameBudget(long Frame, double Time, int Members, double StepMs, double SettleMs, double WriteMs,
        int Records, int Bytes, long Contention, int Unsettled, double[] RoleMs, double InputMs = 0, int Inputs = 0, int Spilled = 0)
    {
        public double TotalMs => StepMs + SettleMs + WriteMs + InputMs;
    }

    sealed class FrameYield(long targetFrame, TaskCompletionSource<bool> signal)
    {
        public readonly long TargetFrame = targetFrame;
        public readonly TaskCompletionSource<bool> Signal = signal;
        public CancellationTokenRegistration Cancel;
    }

    readonly Lock gate = new();
    readonly List<Waiter> waiting = [];
    readonly List<FrameYield> frameYields = [];
    readonly List<Member> members = [];
    int membersVersion;
    Member[] cachedSnapshot = [];
    int cachedSnapshotVersion = -1;
    Player[] cachedPlayers = [];
    int cachedPlayersVersion = -1;
    bool cachedPlayersHasExcluded;
    readonly int[] active = new int[Roles];
    readonly double[] roleMs = new double[Roles];
    readonly FrameBudget[] ring = new FrameBudget[BudgetFrames];
    List<FrameBudget>? keptBudgets;
    Task<bool>[] writesScratch = [];
    int activeTotal, unsettled, joined;
    long order, ringCount, stepStarted, contentionAtStep;
    double stepMs, settleMs, writeMs, inputMs;
    int records, bytes, inputs, spilled;
    string unsettledRoles = "";
    Task driver = Task.CompletedTask;
    volatile bool running;
    bool stopping;
    bool restartPending;
    sealed class OffFrameScope(AreaFrames owner, OffFrameScope? previous)
    {
        public readonly AreaFrames Owner = owner;
        public readonly OffFrameScope? Previous = previous;
    }
    int offFrameRunning;
    Queue<Action<GameArea>>? offFramePending;
    static readonly SendOrPostCallback RunAreaWork = static state =>
    {
        var (area, work) = ((GameArea, Action<GameArea>))state!;
        work(area);
    };
    long driverGeneration;
    [ThreadStatic] static OffFrameScope? offFrameScope;

    bool IsCurrentOffFrame()
    {
        for (var s = offFrameScope; s is not null; s = s.Previous)
            if (ReferenceEquals(s.Owner, this)) return true;
        return false;
    }

    /// <summary>Frames stepped so far.</summary>
    public long Frame { get; private set; }
    /// <summary>The time on the area's Clock of the last step's boundary, NaN before the first.</summary>
    public double Time { get; private set; } = double.NaN;
    // The boundary of the last frame end that took the area's delta: its writes run before Time reaches it.
    double taken = double.NegativeInfinity;
    // The boundary before the one the driver resynced to after a stall: Time and taken still say where it stalled.
    double resumed = double.NegativeInfinity;
    /// <summary>Whether a driver steps the frames (the area has members).</summary>
    public bool Running => running;

    /// <summary>The area's own world (GameArea), made when the first member joins, with that member's area seed; stepped in
    /// every frame after the input phase, before the loops. Its players are its members' player entities.</summary>
    public GameArea? Area { get; private set; }
    /// <summary>The area's seeded randomness for rules (AreaSeededRandom); the shared one until the first member joins.</summary>
    public Random Rng { get; private set; } = Random.Shared;
    readonly TaskCompletionSource<GameArea> areaReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>The area's world, once the first member joined.</summary>
    public Task<GameArea> AreaReady => areaReady.Task;

    static readonly List<WeakReference<AreaFrames>> live = [];

    /// <summary>The areas whose world runs now, with their view (AreaFrames.View): a module that loads adds its systems to
    /// them (GameArea.Defer, at their next frame).</summary>
    public static (GameArea Area, Player View)[] LiveAreas()
    {
        var areas = new List<(GameArea, Player)>();
        foreach (var frames in KnownFrames())
            if (frames.View is { } view) areas.Add((frames.Area!, view));
        return [.. areas];
    }

    static AreaFrames[] KnownFrames()
    {
        lock (live)
        {
            live.RemoveAll(w => !w.TryGetTarget(out _));
            return [.. live.Select(w => w.TryGetTarget(out var f) ? f : null).OfType<AreaFrames>()];
        }
    }

    HashSet<string>? pendingRules;
    bool rulesScheduled;

    /// <summary>Installs one module's current area rules on the next occupied frame in each league that uses it.</summary>
    public static void RefreshModuleRules(string module)
    {
        foreach (var frames in KnownFrames())
        {
            if (frames.Area!.League?.Modules.Contains(module) != true) continue;
            lock (frames.gate)
            {
                (frames.pendingRules ??= new(StringComparer.OrdinalIgnoreCase)).Add(module);
                frames.SchedulePendingRules();
            }
        }
    }

    // Under gate. A parked area retains only module ids and takes its player from the frame that actually applies them.
    void SchedulePendingRules()
    {
        if (pendingRules is null || rulesScheduled || members.Count == 0) return;
        rulesScheduled = true;
        Area!.Defer(ApplyPendingRules);
    }

    void ApplyPendingRules(GameArea area)
    {
        Player player;
        HashSet<string> pending;
        lock (gate)
        {
            rulesScheduled = false;
            if (members.FirstOrDefault(m => !m.Detached && !m.Player.Closed) is not { } member) return;
            player = member.Player;
            pending = pendingRules!;
            pendingRules = null;
        }
        foreach (var subscriber in GameEvents.AreaStarted.Snapshot)
            if (subscriber.Rank == GameEventOwners.ModuleRank && pending.Contains(subscriber.Owner))
                GameEventOwners.Guard(subscriber.Owner, nameof(GameEvents.AreaStarted), () => subscriber.Run(area, player));
    }

    /// <summary>Asks the rules of <paramref name="player"/>'s league to set up <paramref name="area"/> (GameEvents.AreaStarted).</summary>
    public static void StartRules(GameArea area, Player player)
    {
        foreach (var (owner, run) in GameEvents.AreaStarted.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(GameEvents.AreaStarted), () => run(area, player));
    }

    /// <summary>The frame time for the loops: the last boundary stepped while the frames run, else the Clock.</summary>
    public double Now(Player player) => Running && !double.IsNaN(Time) ? Time : player.Clock.Elapsed.TotalSeconds;

    public static int FramesFor(int milliseconds) =>
        Math.Max(1, (int)Math.Round(milliseconds / (double)Math.Max(1, (int)Program.FrameMs), MidpointRounding.AwayFromZero));

    public int MemberCount { get { lock (gate) return members.Count; } }

    /// <summary>The area's players, in the order they joined: its members still in it.</summary>
    public Player[] Players()
    {
        lock (gate)
        {
            if (cachedPlayersVersion == membersVersion && !cachedPlayersHasExcluded)
            {
                bool valid = true;
                for (int i = 0; i < cachedPlayers.Length; i++)
                {
                    var c = cachedPlayers[i];
                    if (c.Closed || c.LeavingArea || c.Connection.WorldOutput.Closed) { valid = false; break; }
                }
                if (valid) return cachedPlayers.Length == 0 ? [] : (Player[])cachedPlayers.Clone();
            }
            int framedCount = 0;
            for (int i = 0; i < members.Count; i++)
                if (members[i].Framed) framedCount++;
            if (framedCount == 0)
            {
                cachedPlayers = [];
                cachedPlayersVersion = membersVersion;
                cachedPlayersHasExcluded = false;
                return [];
            }
            List<Player>? list = null;
            bool excluded = false;
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (!m.Framed) continue;
                var c = m.Player;
                if (!c.Closed && !c.LeavingArea && !c.Connection.WorldOutput.Closed)
                    (list ??= new(framedCount)).Add(c);
                else
                    excluded = true;
            }
            cachedPlayers = list is null ? [] : [.. list];
            cachedPlayersVersion = membersVersion;
            cachedPlayersHasExcluded = excluded;
            return cachedPlayers.Length == 0 ? [] : (Player[])cachedPlayers.Clone();
        }
    }

    /// <summary>The area's view: its first member (in join order) still in it, whose loops step what the area steps once
    /// (its monsters); null while the frames do not run.</summary>
    public Player? View
    {
        get
        {
            lock (gate)
            {
                if (!Running) return null;
                foreach (var m in members)
                    if (m.Framed && !m.Player.Closed && !m.Player.LeavingArea && !m.Player.Connection.WorldOutput.Closed) return m.Player;
                return null;
            }
        }
    }

    // ---- members ----

    /// <summary>The area's world (GameArea), made for the first connection, with its area seed, and set up by its league's rules
    /// in its first frame.</summary>
    public GameArea World(Player player) => seeded ? Area! : Create(player);

    /// <summary>The area's world before anyone came (the instance's own setup, a tool's): the first player seeds it.</summary>
    public GameArea World()
    {
        lock (gate) return Area ??= new GameArea(0);
    }

    volatile bool seeded;

    GameArea Create(Player player)
    {
        GameArea? started = null;
        lock (gate)
            if (!seeded)
            {
                if (Area is null) Area = new GameArea(player.Seed); else Area.Seed = player.Seed;
                Area.League = Program.LeagueFor(player);
                Area.SeedPlayerEntities(player);
                Rng = new AreaSeededRandom(player.Seed);
                areaReady.TrySetResult(started = Area);
                seeded = true;
            }
        if (started is not null)
        {
            lock (live) live.Add(new(this));
            started.Defer(a => StartRules(a, player));
        }
        return Area!;
    }

    /// <summary>The connection is in the area from now until <see cref="Detach"/>: its messages (its inbox), its entry, its
    /// loops and its close run in the area's frames, which run while the area has a connection. Its frames to the client
    /// start later (<see cref="Join"/>).</summary>
    public void Attach(Player player, ClientInbox inbox, CancellationTokenSource reading)
    {
        World(player);
        lock (gate)
        {
            members.Add(new(player, inbox, reading, joined++));
            membersVersion++;
            StartDriver();
        }
    }

    /// <summary>The connection has gone: the frames forget it (the driver stops with the last one).</summary>
    public void Detach(Player player)
    {
        lock (gate)
        {
            bool changed = false;
            foreach (var m in members)
                if (ReferenceEquals(m.Player, player)) { m.Detached = true; m.OnFirstFrame = null; changed = true; }
            if (changed) membersVersion++;
        }
    }

    /// <summary>The connection's message batch running now, if any.</summary>
    public Task Handling(Player player)
    {
        lock (gate) return members.FirstOrDefault(m => ReferenceEquals(m.Player, player))?.Handling ?? Task.CompletedTask;
    }

    // Under gate.
    void StartDriver()
    {
        SchedulePendingRules();
        if (running) return;
        if (stopping || offFrameRunning > 0)
        {
            restartPending = true;
            ForwardAreaOffFramePendingLocked();
            return;
        }
        LaunchDriverLocked();
    }

    // Under gate.
    void LaunchDriverLocked()
    {
        restartPending = false;
        running = true;
        long generation = ++driverGeneration;
        if (Area is { } area) area.Driven = true;
        if (ExecutionContext.IsFlowSuppressed()) driver = Task.Run(() => Drive(generation));
        else using (ExecutionContext.SuppressFlow()) driver = Task.Run(() => Drive(generation));
    }

    // Under gate. Preserves FIFO order into context before any caller observes restartPending == true.
    void ForwardAreaOffFramePendingLocked()
    {
        if (offFramePending is null || offFramePending.Count == 0 || Area is not { } area) return;
        while (offFramePending.TryDequeue(out var work))
            context.EnqueueLocked(RunAreaWork, (area, work));
    }

    void FinishOffFrame(OffFrameScope? previous)
    {
        bool becameIdle = false;
        try
        {
            while (true)
            {
                GameArea? nextArea = null;
                Action<GameArea>? nextWork = null;
                lock (gate)
                {
                    if (offFrameRunning > 1)
                    {
                        offFrameRunning--;
                        return;
                    }
                    if (Area is { } area)
                        while (offFramePending is { Count: > 0 })
                        {
                            var work = offFramePending.Dequeue();
                            if (running || stopping || restartPending)
                                context.EnqueueLocked(RunAreaWork, (area, work));
                            else if (area.Driven)
                                area.Defer(work);
                            else
                            {
                                nextArea = area;
                                nextWork = work;
                                break;
                            }
                        }
                    if (nextWork is null)
                    {
                        offFrameRunning--;
                        if (offFrameRunning == 0 && !running && !stopping)
                        {
                            if (restartPending) LaunchDriverLocked();
                            else if (members.Count == 0 && offFramePending is not { Count: > 0 }) becameIdle = true;
                        }
                        break;
                    }
                }
                try
                {
                    nextWork(nextArea!);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[frames] off-frame work failed: {ServerLog.Describe(ex)}");
                }
            }
        }
        finally
        {
            offFrameScope = previous;
        }
        if (becameIdle) onIdle?.Invoke();
    }

    void RunOffFrameFallback(SendOrPostCallback callback, object? state)
    {
        lock (gate)
        {
            if (running || stopping || restartPending)
            {
                context.EnqueueLocked(callback, state);
                return;
            }
            offFrameRunning++;
        }
        var previous = offFrameScope;
        offFrameScope = new(this, previous);
        try
        {
            callback(state);
        }
        finally
        {
            FinishOffFrame(previous);
        }
    }

    /// <summary>Runs <paramref name="work"/> immediately if the current thread owns <paramref name="area"/>'s frame
    /// or this driver is idle. When this driver is running, stopping, or restarting, <paramref name="work"/> enqueues
    /// onto <see cref="context"/> so <see cref="Pump"/> or <see cref="Stop"/> runs it on-frame before
    /// <see cref="GameArea.Driven"/> clears. Concurrent idle off-frame calls queue into <see cref="offFramePending"/>
    /// and drain serially before <see cref="offFrameRunning"/> drops to zero. Throws <see cref="ArgumentException"/>
    /// if <paramref name="area"/> does not belong to this <see cref="AreaFrames"/>.</summary>
    public void RunOrDefer(GameArea area, Action<GameArea> work)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(work);
        if (area.Owned && ReferenceEquals(area, Area)) { work(area); return; }
        lock (gate)
        {
            if (!ReferenceEquals(area, Area))
                throw new ArgumentException("Area does not belong to this AreaFrames.", nameof(area));
            if (running || stopping || restartPending)
            {
                context.EnqueueLocked(RunAreaWork, (area, work));
                return;
            }
            if (area.Driven)
            {
                area.Defer(work);
                return;
            }
            if (offFrameRunning > 0 && !IsCurrentOffFrame())
            {
                (offFramePending ??= new()).Enqueue(work);
                return;
            }
            offFrameRunning++;
        }
        var previous = offFrameScope;
        offFrameScope = new(this, previous);
        try
        {
            work(area);
        }
        finally
        {
            FinishOffFrame(previous);
        }
    }

    /// <summary>The connection's frames start (S→C 0x21 already sent FrameMs; no redundant 0x2b8 on join): from the next
    /// frame end on, the driver ends its frames.</summary>
    public async Task Join(string remote, System.Net.Sockets.NetworkStream stream,
        GameServer.Core.Protocol.Login.ConnectionCiphers ciphers, Player player)
    {
        try
        {
            double first = await Program.BeginWorldFrames(player, Program.FrameMs / 1000d);
            World(player);
            lock (gate)
            {
                if (player.Closed) return;
                var member = members.FirstOrDefault(m => ReferenceEquals(m.Player, player));
                if (member is null) members.Add(member = new(player, null, null, joined++));
                if (member.Framed) return;
                (member.Remote, member.Stream, member.Ciphers, member.First) = (remote, stream, ciphers, first);
                membersVersion++;
                StartDriver();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    int MemberOrder(Player player)
    {
        foreach (var m in members) if (ReferenceEquals(m.Player, player)) return m.Order;
        return int.MaxValue;
    }

    Member? WaitingFirstFrameLocked(Player player)
    {
        foreach (var member in members)
            if (!member.Detached && ReferenceEquals(member.Player, player))
                return double.IsNaN(member.LastEnded) ? member : null;
        return null;
    }

    /// <summary>True while <paramref name="player"/> is an attached member whose first area frame has not ended yet.</summary>
    public bool WaitingFirstFrame(Player player)
    {
        lock (gate) return WaitingFirstFrameLocked(player) is not null;
    }

    /// <summary>Runs <paramref name="action"/> once <paramref name="player"/>'s first area frame has ended (or now if it
    /// already ended or is not attached to an area driver).</summary>
    public void AfterFirstFrame(Player player, Action action)
    {
        lock (gate)
        {
            if (WaitingFirstFrameLocked(player) is { } member)
            {
                member.OnFirstFrame += action;
                return;
            }
        }
        action();
    }

    // ---- the frame's work ----

    /// <summary>Runs <paramref name="work"/> in the area's frame and completes with it: what a connection does to the game
    /// besides its messages (its entry, its close) goes through here. Never awaited from the frame itself.</summary>
    public Task Run(Func<Task> work) => Run(async () => { await work(); return true; });
    public Task<T> Run<T>(Func<Task<T>> work)
    {
        lock (gate)
        {
            if (restartPending && IsCurrentOffFrame())
                throw new InvalidOperationException(
                    "Cannot re-enter AreaFrames.Run from an off-frame fallback callback while restart is pending.");
            if (running || stopping || restartPending) return Start(context, work);
        }
        return Task.Run(work);
    }
    public Task Run(Action work) => Run(() => { work(); return Task.CompletedTask; });

    /// <summary>Starts <paramref name="work"/> in the frame it is called from, as Task.Run does elsewhere: a skill's own
    /// timeline, a boss's fight. It runs in the frame's next pump, and what it awaits continues in the frame.</summary>
    public static Task Start(Func<Task> work) =>
        SynchronizationContext.Current is FrameContext frame ? Start(frame, async () => { await work(); return true; }) : Task.Run(work);
    public static Task<T> Start<T>(Func<Task<T>> work) =>
        SynchronizationContext.Current is FrameContext frame ? Start(frame, work) : Task.Run(work);
    public static Task Start(Action work) => Start(() => { work(); return Task.CompletedTask; });

    static Task<T> Start<T>(FrameContext frame, Func<Task<T>> work)
    {
        var started = new TaskCompletionSource<Task<T>>();
        var flow = ExecutionContext.Capture();
        frame.Post(_ =>
        {
            if (flow is null) Begin();
            else ExecutionContext.Run(flow, _ => Begin(), null);
        }, null);
        return started.Task.Unwrap();

        void Begin()
        {
            try { started.SetResult(work()); }
            catch (Exception ex) { started.SetResult(Task.FromException<T>(ex)); }
        }
    }

    // Runs work as the frame: on its context, owning the area (GameArea.Owned).
    void OnFrame(Action work)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        var owner = GameArea.Own(Area);
        try { work(); }
        finally
        {
            GameArea.Own(owner);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // Runs what was posted to the frame (continuations, started work), and what that posts in turn, for at most a frame.
    void Pump()
    {
        if (context.IsEmpty) return;
        long from = Stopwatch.GetTimestamp();
        OnFrame(() =>
        {
            while (context.TryTake(out var work))
            {
                try { work.Callback(work.State); }
                catch (Exception ex) { Console.WriteLine($"[frames] frame work failed: {ServerLog.Describe(ex)}"); }
                if (Stopwatch.GetElapsedTime(from).TotalMilliseconds >= Program.FrameMs)
                {
                    if (!context.IsEmpty) lock (gate) spilled++;
                    break;
                }
            }
        });
    }

    // What the driver awaits itself (a frame's write) may wait for a send gate the frame's work holds or was just handed:
    // the frame goes on running that work meanwhile, or both would wait for ever.
    async Task Pumping(Task work)
    {
        while (!work.IsCompleted)
        {
            Pump();
            if (work.IsCompleted) break;
            await Task.WhenAny(work, context.Posted());
        }
        await work;
    }

    async Task<T> Pumping<T>(Task<T> work)
    {
        await Pumping((Task)work);
        return await work;
    }

    // The input phase: each connection, in the order they came, handles the message batches it was sent since the last
    // frame, one after another; a batch that waits on something goes on in the pumps, and that connection's next batch
    // waits for it.
    void Input()
    {
        long from = Stopwatch.GetTimestamp();
        OnFrame(() =>
        {
            foreach (var m in Snapshot())
                // Leave input in order until hooks are registered again. Reads and the frame pump continue.
                while (m.Handling.IsCompleted && !m.Player.Closed && m.Inbox is { } inbox
                    && !Program.ServerModules.ReplacingRules && inbox.TryTake(out var batch))
                {
                    inputs++;
                    m.Handling = Program.Handle(m.Player, inbox, batch, m.Reading!);
                }
        });
        Pump();
        inputMs = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
    }

    // ---- loop waits ----

    public Task Wait(Player player, PlayerUpdateRole role, int milliseconds, CancellationToken stopping)
    {
        if (stopping.IsCancellationRequested) return Task.FromCanceled(stopping);
        Waiter waiter;
        lock (gate)
        {
            if (!Running) return Task.Delay(Math.Max(0, milliseconds), stopping);
            Settled(role);
            waiter = new(Frame + FramesFor(milliseconds), role, MemberOrder(player), order++);
            waiting.Add(waiter);
        }
        if (stopping.CanBeCanceled)
            waiter.Cancel = stopping.Register(static o =>
            {
                var (frames, w) = ((AreaFrames, Waiter))o!;
                lock (frames.gate) frames.waiting.Remove(w);
                w.TrySetCanceled();
            }, (this, waiter));
        return waiter.Task;
    }

    /// <summary>Waits until <see cref="Frame"/> advances past its current value. Returns <c>true</c> when the next
    /// frame
    /// begins, or <c>false</c> if no driver is running, the driver stops or prunes empty, or <paramref name="ct"/>
    /// cancels.</summary>
    public Task<bool> WaitNextFrameAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromResult(false);
        FrameYield yield;
        lock (gate)
        {
            if (!Running) return Task.FromResult(false);
            yield = new(Frame + 1, new(TaskCreationOptions.RunContinuationsAsynchronously));
            frameYields.Add(yield);
        }
        if (ct.CanBeCanceled)
        {
            var reg = ct.Register(static o =>
            {
                var (frames, y) = ((AreaFrames, FrameYield))o!;
                bool removed;
                CancellationTokenRegistration toDispose = default;
                lock (frames.gate)
                {
                    removed = frames.frameYields.Remove(y);
                    if (removed) { toDispose = y.Cancel; y.Cancel = default; }
                }
                toDispose.Dispose();
                if (removed) y.Signal.TrySetResult(false);
            }, (this, yield));
            bool completed;
            lock (gate)
            {
                completed = !frameYields.Contains(yield);
                if (!completed) yield.Cancel = reg;
            }
            if (completed) reg.Dispose();
        }
        return yield.Signal.Task;
    }

    // Under gate.
    List<FrameYield>? DrainFrameYieldsLocked()
    {
        if (frameYields.Count == 0) return null;
        var drained = new List<FrameYield>(frameYields);
        frameYields.Clear();
        return drained;
    }

    void ResolveFrameYields(List<FrameYield>? yields, bool result)
    {
        if (yields is null) return;
        foreach (var y in yields)
        {
            CancellationTokenRegistration toDispose;
            lock (gate) { toDispose = y.Cancel; y.Cancel = default; }
            toDispose.Dispose();
            y.Signal.TrySetResult(result);
        }
    }

    // A role's loop that waits again has finished its step.
    void Settled(PlayerUpdateRole role)
    {
        int r = (int)role;
        if (active[r] == 0) return;
        active[r]--;
        activeTotal--;
    }

    /// <summary>A role's loop ended: it will not wait again this step.</summary>
    public void Ended(PlayerUpdateRole role)
    {
        lock (gate) Settled(role);
    }

    // ---- the driver ----

    async Task Drive(long generation)
    {
        double frame = Program.FrameMs / 1000d;
        var watch = clock();
        double next = Math.Ceiling(watch.Elapsed.TotalSeconds / frame) * frame;
        long pausedStep = 0;
        List<Member> dueMembers = [];
        List<Player> duePlayers = [];
        List<Member> pausedMembers = [];
        List<Waiter> dueScratch = [];
        try
        {
            while (Prune() > 0)
            {
                // Paused only when solo or when every active framed member is paused (e.g. a shared module pause):
                // a single paused player cannot freeze a multi-player co-op area. The Clock stands and no frame falls
                // due: it looks again a third of a frame later. The loops still step once a frame length of real time.
                if (TryGetPaused(pausedMembers))
                {
                    // The messages are still handled: the resume (C→S 0x1d4 0) is one of them.
                    Input();
                    if (GameEvents.PausedTick.Any)
                        for (int i = 0; i < pausedMembers.Count; i++)
                        {
                            var paused = pausedMembers[i];
                            Task<bool> tick = null!;
                            OnFrame(() => tick = Guard(paused, async () =>
                            {
                                foreach (var (owner, run) in GameEvents.PausedTick.Subscribers(paused.Player))
                                    await GameEventOwners.Guard(owner, nameof(GameEvents.PausedTick), () => run(paused.Player));
                                return true;
                            }));
                            await Pumping(tick);
                            Pump();
                        }
                    if (!TryGetPaused(pausedMembers))
                    {
                        next = Math.Max(next, Math.Ceiling(watch.Elapsed.TotalSeconds / frame) * frame);
                        continue;
                    }
                    await EndPausedFrames(pausedMembers);
                    await Task.Delay(Math.Max(1, Program.FrameMs / 3));
                    if (Stopwatch.GetElapsedTime(pausedStep).TotalMilliseconds >= Program.FrameMs)
                    {
                        pausedStep = Stopwatch.GetTimestamp();
                        // Keep AreaFrames.Time pinned to the last frame boundary while paused so walkers never step
                        // a fractional mid-frame interval while no lockstep frame ended.
                        try
                        {
                            var dueNow = BeginStep(double.IsNaN(Time) ? watch.Elapsed.TotalSeconds : Time, dueScratch);
                            OnFrame(() => Step(dueNow));
                            Pump();
                            lock (gate) stepMs = Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds;
                        }
                        finally { dueScratch.Clear(); }
                    }
                    continue;
                }
                // Wait until the next frame boundary with a clean OS sleep (no sub-ms Thread.Yield busy spin).
                if (!watch.IsRunning)
                {
                    // The Clock stands with no unclosed member paused, e.g. a pauser closed in the read loop (Exit to Log
                    // In Screen, 0x001a). Posted work still runs: that close is what ends the pause.
                    Input();
                    await Task.Delay(Math.Max(1, Program.FrameMs / 3));
                    continue;
                }
                double wait = next - watch.Elapsed.TotalSeconds;
                if (wait > 0)
                {
                    await Task.Delay(Math.Max(1, (int)Math.Ceiling(wait * 1000)));
                    continue;
                }
                double now = watch.Elapsed.TotalSeconds;
                // Massive stall (> 1 s, e.g. process suspend / debugger pause): resync onto the frame grid instead of spiraling catch-up.
                if (now - next > frame * 30)
                {
                    next = Math.Floor(now / frame) * frame;
                    lock (gate) resumed = next - frame;
                }
                // A frame missed by a late timer goes out now; cap catch-up burst per wake so we never starve IO/pause checks.
                const int MaxCatchUpFrames = 2;
                for (int caughtUp = 0; next <= now && caughtUp < MaxCatchUpFrames; next += frame, caughtUp++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    // What the last step's work still had to do, before its frame ends.
                    Pump();
                    // The pump can detach the last member during catch-up. Stop before stepping an empty area.
                    if (Prune() == 0) return;
                    long t1 = Stopwatch.GetTimestamp();
                    lock (gate) settleMs = Ms(t0, t1);
                    BeginBudget();
                    double boundary = next;
                    // The messages that came during the last step are handled before the frame ends, so what they did (a
                    // skill's buff, a stat change) goes out with this end instead of waiting out the next step.
                    Input();
                    if (IsPaused()) break;
                    long t2 = Stopwatch.GetTimestamp();
                    // A member's first frame: the game puts what its client is missing in the area's frame, and its player
                    // for the others (Program.Joining).
                    var snap = Snapshot();
                    dueMembers.Clear();
                    duePlayers.Clear();
                    foreach (var m in snap)
                        if (Due(m, boundary, frame))
                        {
                            dueMembers.Add(m);
                            duePlayers.Add(m.Player);
                            if (double.IsNaN(m.LastEnded))
                            {
                                if (Program.Joining is { } joining) OnFrame(() => joining(m.Player));
                                lock (gate) m.Joined = true;
                                double firstStart = m.Player.Connection.LockstepFrame?.Start ?? (boundary - frame);
                                OnFrame(() => m.Player.ApplyMovementSpeedAt(firstStart));
                            }
                        }
                    // Start this ending frame's lockstep actions right after Input() and BEFORE EndWorldFrame so clicks
                    // and 0x0192 updates parsed above emit their 0x01ab + 0x01b1 in THIS frame's 0x02b7 instead of waiting
                    // an extra 33 ms frame.
                    if (Program.GameLogicOrNull is { } rules && dueMembers.Count > 0)
                    {
                        Task? ended = null;
                        OnFrame(() =>
                        {
                            if (dueMembers.Count == 1)
                            {
                                var m = dueMembers[0];
                                double frameStart = m.Player.Connection.LockstepFrame?.Start ?? (boundary - frame);
                                ended = Logged(rules.WorldFrameEnded(m.Player, frameStart));
                            }
                            else
                            {
                                var endedTasks = new Task[dueMembers.Count];
                                for (int i = 0; i < dueMembers.Count; i++)
                                {
                                    var m = dueMembers[i];
                                    double frameStart = m.Player.Connection.LockstepFrame?.Start ?? (boundary - frame);
                                    endedTasks[i] = Logged(rules.WorldFrameEnded(m.Player, frameStart));
                                }
                                ended = Task.WhenAll(endedTasks);
                            }
                        });
                        if (ended is not null) await Pumping(ended);
                        Pump();
                    }
                    // The frame's changes, made once, go to every member with its end. Never drain Area.Delta when no
                    // member is due to receive this frame (e.g. catch-up frames while a slow entry's First is ahead of
                    // boundary), or creates queued into Area.Delta during those frames are lost before the first frame.
                    if (dueMembers.Count > 0)
                    {
                        IReadOnlyList<AreaDelta.Record> delta = [];
                        HashSet<uint>? monsterCreates = null;
                        if (Area is { } components)
                            OnFrame(() =>
                            {
                                components.Buffs.Publish();
                                components.Stats.Publish();
                                components.Life.Publish();
                                delta = components.Delta.TakeForFrame(duePlayers, Program.GameLogicOrNull);
                                lock (gate) taken = boundary;
                                monsterCreates = CollectMonsterCreates(components, delta, duePlayers);
                            });
                        if (dueMembers.Count == 1)
                        {
                            var m = dueMembers[0];
                            if (await Pumping(Guard(m, () => Program.EndWorldFrame(m.Player, (boundary, boundary + frame), delta, monsterCreates))))
                                CompleteFrameEnd(m, boundary);
                        }
                        else
                        {
                            if (writesScratch.Length != dueMembers.Count)
                                writesScratch = new Task<bool>[dueMembers.Count];
                            var writes = writesScratch;
                            for (int i = 0; i < dueMembers.Count; i++)
                            {
                                var m = dueMembers[i];
                                writes[i] = Guard(m, () => Program.EndWorldFrame(m.Player, (boundary, boundary + frame), delta, monsterCreates));
                            }
                            bool[] results;
                            try { results = await Pumping(Task.WhenAll(writes)); }
                            finally { Array.Clear(writes); }
                            for (int i = 0; i < dueMembers.Count; i++)
                                if (results[i]) CompleteFrameEnd(dueMembers[i], boundary);
                        }
                        dueMembers.Clear();
                        duePlayers.Clear();
                    }
                    long t3 = Stopwatch.GetTimestamp();
                    // The frame's time first: the area's systems and the loops then see the same Now.
                    try
                    {
                        var due = BeginStep(boundary, dueScratch);
                        await Pumping(StepArea(boundary));
                        long t4 = Stopwatch.GetTimestamp();
                        OnFrame(() => Step(due));
                        Pump();
                        lock (gate) stepMs = Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds;
                        // A frame whose steps took 100 ms or more, by stage: what the client waited for.
                        if (Stopwatch.GetElapsedTime(t0).TotalMilliseconds >= 100)
                            Console.WriteLine($"[frames] slow frame {Frame}: settle {Ms(t0, t1):0} ms, input {Ms(t1, t2):0} ms" +
                                $", frame ends {Ms(t2, t3):0} ms, area {Ms(t3, t4):0} ms (its step {Area?.LastStepMs:0}: {Area?.LastStepParts}), loops {Ms(t4, Stopwatch.GetTimestamp()):0} ms" +
                                $" ({due.Count} due: {string.Join(" ", due.GroupBy(w => w.Role).Select(g => $"{g.Key}x{g.Count()}"))})" +
                                (Area is { Systems.All.Count: > 0 } slow ? "; slowest systems: " + string.Join(", ", slow.Systems.Slowest(3).Select(s => $"{s.Name} {s.LastMs:0} ms")) : ""));
                    }
                    finally { dueScratch.Clear(); }
                }
                if (next <= now && !IsPaused()) await Task.Yield();
            }
        }
        catch (Exception ex) { Console.WriteLine($"[frames] area driver failed: {ServerLog.Describe(ex)}"); }
        finally { Stop(generation); }
    }

    void CompleteFrameEnd(Member m, double boundary)
    {
        Action? onFirstFrame = null;
        lock (gate)
        {
            if (double.IsNaN(m.LastEnded))
            {
                onFirstFrame = m.OnFirstFrame;
                m.OnFirstFrame = null;
            }
            m.LastEnded = boundary;
        }
        if (onFirstFrame is not null) OnFrame(onFirstFrame);
    }

    /// <summary>A paused member's frame of 0 ms (Program.EndPausedFrame). What its messages changed meanwhile (a passive
    /// point's maximum life and mana, its pools) is the area's components': the Stats phase steps it and they publish it
    /// here, as a frame's end does, so it goes out now and not at the resume.</summary>
    internal Task EndPausedFrame(Player player)
    {
        var (delta, monsterCreates) = TakePausedDelta([player]);
        return Program.EndPausedFrame(player, delta, monsterCreates);
    }

    async Task EndPausedFrames(List<Member> pausedMembers)
    {
        if (pausedMembers.Count == 0) return;
        if (pausedMembers.Count == 1)
        {
            var single = pausedMembers[0];
            var (singleDelta, singleMonsters) = TakePausedDelta([single.Player]);
            await Pumping(Guard(single, async () =>
            {
                if (single.Player.Connection.LockstepClient)
                    await Program.EndPausedFrame(single.Player, singleDelta, singleMonsters);
                else
                    await Program.SendPausedDelta(single.Player, singleDelta, singleMonsters);
                return true;
            }));
            return;
        }
        var pausedPlayers = new Player[pausedMembers.Count];
        for (int i = 0; i < pausedMembers.Count; i++) pausedPlayers[i] = pausedMembers[i].Player;
        var (delta, monsterCreates) = TakePausedDelta(pausedPlayers);
        var writes = new Task<bool>[pausedMembers.Count];
        for (int i = 0; i < pausedMembers.Count; i++)
        {
            var m = pausedMembers[i];
            writes[i] = Guard(m, async () =>
            {
                if (m.Player.Connection.LockstepClient)
                    await Program.EndPausedFrame(m.Player, delta, monsterCreates);
                else
                    await Program.SendPausedDelta(m.Player, delta, monsterCreates);
                return true;
            });
        }
        await Pumping(Task.WhenAll(writes));
    }

    (IReadOnlyList<AreaDelta.Record> Delta, HashSet<uint>? MonsterCreates) TakePausedDelta(IReadOnlyList<Player>? duePlayers = null)
    {
        IReadOnlyList<AreaDelta.Record> delta = [];
        HashSet<uint>? monsterCreates = null;
        if (Area is { } area)
        {
            OnFrame(() => area.Systems.Run(area, AreaPhase.Stats, AreaPhase.Stats));
            Pump();
            OnFrame(() =>
            {
                area.Buffs.Publish();
                area.Stats.Publish();
                area.Life.Publish();
                delta = duePlayers is null ? area.Delta.Take() : area.Delta.Take(duePlayers);
                monsterCreates = CollectMonsterCreates(area, delta, duePlayers);
            });
        }
        return (delta, monsterCreates);
    }

    // Classifies non-shared-ID monster creates synchronously on the area frame so EndWorldFrame/EndPausedFrame never
    // read unsynchronized Area.Monsters/Area.DormantRoster off-frame while Pumping runs continuations.
    static HashSet<uint>? CollectMonsterCreates(GameArea area, IReadOnlyList<AreaDelta.Record> delta, IReadOnlyList<Player>? players)
    {
        HashSet<uint>? monsters = null;
        for (int i = 0; i < delta.Count; i++)
        {
            var record = delta[i];
            if (record.Kind == AreaDelta.Kind.Create && (record.Entity & 0xF8000000) != 0x08000000
                && (area.Monsters.ContainsKey(record.Entity) || area.DormantRoster.ContainsKey(record.Entity)))
                (monsters ??= []).Add(record.Entity);
        }
        if (players is not null)
        {
            List<uint>? pending = null;
            for (int i = 0; i < players.Count; i++)
                players[i].Connection.WorldOutput.CollectPendingCreateIds(ref pending);
            if (pending is not null)
                for (int i = 0; i < pending.Count; i++)
                {
                    uint id = pending[i];
                    if ((id & 0xF8000000) != 0x08000000
                        && (area.Monsters.ContainsKey(id) || area.DormantRoster.ContainsKey(id)))
                        (monsters ??= []).Add(id);
                }
        }
        return monsters;
    }

    static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    static async Task Logged(Task work)
    {
        try { await work; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
        catch (Exception ex) { Console.WriteLine($"[frames] frame end failed: {ServerLog.Describe(ex)}"); }
    }

    // A member whose connection broke leaves; the others go on.
    async Task<bool> Guard(Member m, Func<Task<bool>> write)
    {
        try { return await write(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            m.Player.Connection.CloseReason ??= $"its frame failed to write: {ex.Message}";
            m.Reading?.Cancel();
            return false;
        }
    }

    Member[] Snapshot()
    {
        lock (gate) return SnapshotLocked();
    }

    Member[] SnapshotLocked()
    {
        if (cachedSnapshotVersion != membersVersion)
        {
            cachedSnapshot = members.Count == 0 ? [] : [.. members];
            cachedSnapshotVersion = membersVersion;
        }
        return cachedSnapshot;
    }

    // Leaves the closed members; with none left the driver ends (running off under the same lock, so a Join starts a new one).
    int Prune()
    {
        static bool Departed(Member m) => m.Detached
            || m.Inbox is null && (m.Player.Closed || m.Player.Connection.WorldOutput.Closed);

        Member[] gone;
        int count;
        lock (gate)
        {
            bool anyDeparted = false;
            for (int i = 0; i < members.Count; i++)
                if (Departed(members[i])) { anyDeparted = true; break; }
            if (members.Count > 0 && !anyDeparted) return members.Count;
            gone = [.. members.Where(Departed)];
            foreach (var m in gone)
            {
                members.Remove(m);
                players.Remove(new EntityId(m.Player.Id));
            }
            if (gone.Length > 0)
            {
                membersVersion++;
                cachedSnapshot = [];
                cachedSnapshotVersion = -1;
                cachedPlayers = [];
                cachedPlayersVersion = -1;
                cachedPlayersHasExcluded = false;
            }
            if (gone.Length == 0)
            {
                List<FrameYield>? emptyYields = null;
                if (members.Count == 0)
                {
                    Area?.Delta.DiscardPending();
                    emptyYields = DrainFrameYieldsLocked();
                }
                if (emptyYields is not null)
                    _ = Task.Run(() => ResolveFrameYields(emptyYields, false));
                return members.Count;
            }
        }
        if (Area is { } owned)
            OnFrame(() =>
            {
                foreach (var m in gone)
                {
                    // The successor may already own the entity. Private subscriptions
                    // always leave with this connection.
                    owned.RetireEntity(m.Player)?.Invoke();
                    owned.Delta.RemoveViewer(m.Player);
                    owned.Objects.RemoveRecipient(m.Player);
                    owned.Life.RemovePlayer(m.Player);
                }
            });
        List<FrameYield>? prunedYields = null;
        lock (gate)
        {
            if (members.Count == 0)
            {
                // Nobody remains to receive pending frame deltas; discard them before Stop drains and releases
                // the driver so a returning player starts from Join's authoritative snapshot.
                Area?.Delta.DiscardPending();
                prunedYields = DrainFrameYieldsLocked();
            }
            else if (gone.Any(m => m.Framed) && members.All(m => !m.Framed))
            {
                // A newcomer attached during the inter-frame sleep before Prune drained the departed occupant's deltas.
                Area?.Delta.DiscardPending();
            }
            count = members.Count;
        }
        ResolveFrameYields(prunedYields, false);
        return count;
    }

    internal void AddFramedMemberForTest(Player player, double firstFrame = 0)
    {
        lock (gate)
        {
            members.Add(new Member(player, null, null, members.Count) { First = firstFrame });
            membersVersion++;
        }
    }

    // Whether the frame end at the boundary is the member's: from the one a frame length after it joined.
    static bool Due(Member m, double boundary, double frame) => m.Framed && boundary >= m.First + frame - 1e-9;

    /// <summary>Whether a record about <paramref name="entity"/> ordered before the creates (an action) and put into the
    /// area's delta now is written to this player's connection: the frame end that takes it is due for the player and its
    /// output is open. That is the next end that takes the delta, or the one after while the entity's create waits for
    /// the next. A pause does not count: it stops the whole area's Clock, and the record waits or goes in a paused
    /// frame. A member yet to have its first frame reads it only when that frame is an earlier one: the creates its
    /// client is missing go in its first frame, and the client applies them after the record. It reads the area's
    /// delta, so call it in the area owner's frame.</summary>
    public bool Writes(Player player, uint entity)
    {
        double frame = Program.FrameMs / 1000d;
        int ends = Area?.Delta.Holds(entity, player) == true ? 2 : 1;
        lock (gate)
        {
            Member? member = null;
            for (int i = 0; i < members.Count && member is null; i++)
                if (ReferenceEquals(members[i].Player, player)) member = members[i];
            if (member is null || member.Detached || Program.OutputEnded(player)) return false;
            // The delta waits while no member is due, so the end that takes it is not before the first one due to
            // anybody. Time is NaN until the driver's first step.
            double first = double.PositiveInfinity;
            foreach (var m in members)
                if (m.Framed && !m.Detached) first = Math.Min(first, m.First);
            double last = Math.Max(double.IsNaN(Time) ? taken : Math.Max(Time, taken), resumed);
            double takes = Math.Max(last, first) + ends * frame;
            // Not joined: with one end to go there is no earlier one for its first frame.
            return member.Joined ? Due(member, takes, frame) : ends == 2 && Due(member, takes - frame, frame);
        }
    }

    internal bool IsPaused()
    {
        lock (gate)
        {
            bool any = false;
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (!m.Framed || m.Detached || m.Player.Closed) continue;
                if (!m.Player.Paused) return false;
                any = true;
            }
            return any;
        }
    }

    bool TryGetPaused(List<Member> pausedMembers)
    {
        pausedMembers.Clear();
        lock (gate)
        {
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (!m.Framed || m.Detached || m.Player.Closed) continue;
                if (!m.Player.Paused)
                {
                    pausedMembers.Clear();
                    return false;
                }
                pausedMembers.Add(m);
            }
            return pausedMembers.Count > 0;
        }
    }

    /// <summary>The driver ends: every waiting loop resumes now, any posted work drains on-frame before Driven clears,
    /// and next waits are plain delays until a member joins again.</summary>
    void Stop(long generation)
    {
        Waiter[] all;
        List<FrameYield>? yields;
        lock (gate)
        {
            if (driverGeneration != generation) return;
            stopping = true;
            running = false;
            all = [.. waiting];
            waiting.Clear();
            yields = DrainFrameYieldsLocked();
            Array.Clear(active);
            activeTotal = 0;
        }
        bool becameIdle = false;
        try
        {
            foreach (var w in all) { w.Cancel.Dispose(); w.TrySetResult(); }
            ResolveFrameYields(yields, false);
            while (true)
            {
                OnFrame(() =>
                {
                    while (context.TryTake(out var work))
                    {
                        try { work.Callback(work.State); }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[frames] frame work failed: {ServerLog.Describe(ex)}");
                        }
                    }
                });
                lock (gate)
                {
                    if (!context.IsEmpty) continue;
                    if (driverGeneration == generation)
                    {
                        stopping = false;
                        if (restartPending || members.Count > 0)
                        {
                            if (offFrameRunning == 0) LaunchDriverLocked();
                            else restartPending = true;
                        }
                        else
                        {
                            if (Area is { } area) area.Driven = false;
                            becameIdle = offFrameRunning == 0 && offFramePending is not { Count: > 0 };
                        }
                    }
                    break;
                }
            }
        }
        finally
        {
            lock (gate)
            {
                if (stopping && driverGeneration == generation)
                {
                    stopping = false;
                    if (restartPending || members.Count > 0)
                    {
                        if (offFrameRunning == 0) LaunchDriverLocked();
                        else restartPending = true;
                    }
                    else
                    {
                        if (Area is { } area) area.Driven = false;
                        becameIdle = offFrameRunning == 0 && offFramePending is not { Count: > 0 };
                    }
                }
            }
        }
        if (becameIdle) onIdle?.Invoke();
    }

    /// <summary>Begins the frame at <paramref name="time"/> (its number and Now) and takes the waits due in it, in role
    /// order, then member order; <see cref="Step"/> completes them, after the area's world stepped.</summary>
    List<Waiter> BeginStep(double time, List<Waiter> due)
    {
        due.Clear();
        List<FrameYield>? dueYields = null;
        lock (gate)
        {
            if (!Running) return due;
            Frame++;
            Time = time;
            stepStarted = Stopwatch.GetTimestamp();
            contentionAtStep = Monitor.LockContentionCount;
            Array.Clear(roleMs);
            stepMs = settleMs = 0;
            // The loops the last step ran that have not waited again (still awaiting something else).
            unsettled = activeTotal;
            unsettledRoles = activeTotal == 0 ? ""
                : string.Join(" ", Enumerable.Range(0, Roles).Where(r => active[r] > 0).Select(r => (PlayerUpdateRole)r));
            Array.Clear(active);
            activeTotal = 0;
            for (int i = waiting.Count - 1; i >= 0; i--)
                if (waiting[i].Due <= Frame) { due.Add(waiting[i]); waiting.RemoveAt(i); }
            for (int i = frameYields.Count - 1; i >= 0; i--)
                if (frameYields[i].TargetFrame <= Frame)
                {
                    (dueYields ??= []).Add(frameYields[i]);
                    frameYields.RemoveAt(i);
                }
            due.Sort(static (a, b) => a.Role != b.Role ? a.Role.CompareTo(b.Role)
                : a.Member != b.Member ? a.Member.CompareTo(b.Member) : a.Order.CompareTo(b.Order));
            // A monster action's wait ends in the action itself, which need not wait again: it is not waited for.
            foreach (var w in due)
                if (w.Role != PlayerUpdateRole.MonsterAction) { active[(int)w.Role]++; activeTotal++; }
        }
        ResolveFrameYields(dueYields, true);
        return due;
    }

    /// <summary>Completes the frame's due waits here, in order: each loop's continuation runs inline up to its next await.</summary>
    void Step(List<Waiter> due)
    {
        foreach (var w in due)
        {
            w.Cancel.Dispose();
            // Runs the loop's continuation here, up to its next await.
            long from = Stopwatch.GetTimestamp();
            w.TrySetResult();
            double ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            lock (gate) roleMs[(int)w.Role] += ms;
        }
        lock (gate) stepMs = Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds;
    }

    /// <summary>The area's world steps the coming frame (its players first follow the members), and what it wrote for each
    /// player is admitted at once, so it opens the frame that starts at <paramref name="time"/>, before anything else sent
    /// in it.</summary>
    async Task StepArea(double time)
    {
        GameArea? area;
        (EntityId Id, bool In)[] changes;
        Member[] now;
        lock (gate)
        {
            if (!Running || Area is null) return;
            area = Area;
            changes = PlayerChanges();
            now = SnapshotLocked();
        }
        try
        {
            OnFrame(() =>
            {
                // Removing a member runs owner cancellation callbacks synchronously.
                foreach (var (id, joined) in changes)
                    if (joined) area.Entities.Add(id, EntityKind.Player); else area.Entities.Remove(id);
                // Paused driver frames do not advance the area's timers.
                area.Step(area.Frame + 1, time);
            });
        }
        catch (Exception ex) { Console.WriteLine($"[area] frame {Frame} failed: {ServerLog.Describe(ex)}"); }
        foreach (var m in now)
        {
            var records = area.Output.Take(new EntityId(m.Player.Id));
            if (records.Count == 0) continue;
            await Guard(m, async () =>
            {
                foreach (var record in records) await Program.SendAreaRecord(m.Player, record);
                return true;
            });
        }
        area.Output.Clear();
    }

    // The members that joined or left since the last step, as the area's player entities.
    readonly HashSet<EntityId> players = [];
    readonly HashSet<EntityId> currentPlayers = [];
    (EntityId Id, bool In)[] PlayerChanges()
    {
        currentPlayers.Clear();
        bool anyAdded = false;
        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (!m.Framed || m.Player.Closed) continue;
            var id = new EntityId(m.Player.Id);
            if (currentPlayers.Add(id) && !players.Contains(id)) anyAdded = true;
        }
        if (!anyAdded && currentPlayers.Count == players.Count) return [];

        List<(EntityId Id, bool In)>? changes = null;
        foreach (var id in currentPlayers)
            if (!players.Contains(id)) (changes ??= []).Add((id, true));
        foreach (var id in players)
            if (!currentPlayers.Contains(id)) (changes ??= []).Add((id, false));
        players.Clear();
        players.UnionWith(currentPlayers);
        return changes is null ? [] : [.. changes];
    }

    // ---- budget ----

    // Closes the last frame's entry (its step, settle and the writes since) and opens the next one's write totals.
    void BeginBudget()
    {
        FrameBudget entry;
        lock (gate)
        {
            if (Frame == 0) { records = bytes = inputs = spilled = 0; writeMs = inputMs = 0; return; }
            entry = new(Frame, Time, members.Count, stepMs, settleMs, writeMs, records, bytes,
                Monitor.LockContentionCount - contentionAtStep, unsettled, [.. roleMs], inputMs, inputs, spilled);
            ring[ringCount++ % BudgetFrames] = entry;
            if (keptBudgets is not null) keptBudgets.Add(entry);
            records = bytes = inputs = spilled = 0; writeMs = inputMs = 0;
        }
        if (ServerTrace.Budget && entry.TotalMs > Program.FrameMs)
            Console.WriteLine($"[budget] {Label()} frame {entry.Frame} at {entry.Time:0.000} s: {entry.TotalMs:0.0} ms" +
                $" (step {entry.StepMs:0.0}, settle {entry.SettleMs:0.0}{(entry.Unsettled > 0 ? $" with {entry.Unsettled} unsettled: {unsettledRoles}" : "")}," +
                $" write {entry.WriteMs:0.0}, input {entry.InputMs:0.0} for {entry.Inputs}{(entry.Spilled > 0 ? $", {entry.Spilled} spilled" : "")}), {entry.Members} member(s), {entry.Records} records {entry.Bytes} B, {entry.Contention} contentions; " +
                string.Join(", ", entry.RoleMs.Select((ms, r) => (ms, r)).Where(p => p.ms > 0).OrderByDescending(p => p.ms).Take(4)
                    .Select(p => $"{(PlayerUpdateRole)p.r} {p.ms:0.0}")));
    }

    string Label()
    {
        lock (gate) return members.Count == 0 ? "area" : members[0].Remote;
    }

    /// <summary>A member's frame write, counted in the frame's budget.</summary>
    public void Wrote(int frameRecords, int frameBytes, double ms)
    {
        lock (gate) { records += frameRecords; bytes += frameBytes; writeMs += ms; }
    }

    /// <summary>The last frames' budgets, oldest first.</summary>
    public FrameBudget[] Budget()
    {
        lock (gate)
        {
            long n = Math.Min(ringCount, BudgetFrames);
            return [.. Enumerable.Range(0, (int)n).Select(i => ring[(ringCount - n + i) % BudgetFrames])];
        }
    }

    /// <summary>Keeps every completed frame budget from now until <see cref="EndBudgetRecording"/>, for a benchmark
    /// window longer than the ring buffer.</summary>
    public void BeginBudgetRecording()
    {
        lock (gate) keptBudgets = [];
    }

    /// <summary>Whether the budget recording has completed an entry for <paramref name="frame"/>.</summary>
    public bool BudgetRecordedThrough(long frame)
    {
        lock (gate) return keptBudgets is { Count: > 0 } kept && kept[^1].Frame >= frame;
    }

    /// <summary>Releases transient frame-budget and member-snapshot caches while the area has no active
    /// connections.</summary>
    internal void TrimIdle(InstanceWorld? world = null, Func<bool>? canTrim = null)
    {
        lock (gate)
        {
            if (running || stopping || restartPending || offFrameRunning > 0
                || offFramePending is { Count: > 0 } || members.Count > 0) return;
            if (canTrim is not null && !canTrim()) return;
            cachedSnapshot = [];
            cachedSnapshotVersion = -1;
            cachedPlayers = [];
            cachedPlayersVersion = -1;
            cachedPlayersHasExcluded = false;
            keptBudgets = null;
            Array.Clear(ring);
            ringCount = 0;
            if (world is not null) world.AreaBodies = null;
            Area?.TrimIdle();
        }
    }

    /// <summary>Releases all transient caches and heavy area state once the owning instance has been closed.</summary>
    internal void ReleaseOnClose(Action? onAreaClose = null)
    {
        GameArea? areaToClose;
        lock (gate)
        {
            cachedSnapshot = [];
            cachedSnapshotVersion = -1;
            cachedPlayers = [];
            cachedPlayersVersion = -1;
            cachedPlayersHasExcluded = false;
            keptBudgets = null;
            Array.Clear(ring);
            ringCount = 0;
            areaToClose = Area;
        }
        if (areaToClose is not null)
            RunOrDefer(areaToClose, a =>
            {
                onAreaClose?.Invoke();
                a.ReleaseOnClose();
            });
        else
            onAreaClose?.Invoke();
    }

    /// <summary>The frame budgets kept since <see cref="BeginBudgetRecording"/>, oldest first.</summary>
    public FrameBudget[] EndBudgetRecording()
    {
        lock (gate)
        {
            var kept = keptBudgets;
            keptBudgets = null;
            return kept is null ? [] : [.. kept];
        }
    }
}
