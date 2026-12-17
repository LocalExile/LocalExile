using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// One instance's Betrayal mission, as plain state: its plan, the objects it put in the area, how far it has gone and what
/// is due when. It belongs to the area instance, so a second party member and a portal re-entry read the same one. It survives a module reload through the encounter's instance-owned primitive snapshot. Its clock is the frames the area has run (<see cref="Step"/>), not real time.
/// </summary>
public sealed class BetrayalRun(BetrayalPlan.Plan plan, byte level)
{
    /// <summary>Waiting: Jun and the mission stand, nobody came close. Fight: the member is out. Defeated: it kneels by its
    /// MakeChoice. Chosen: the choice is made and the member is about to leave. Done: it has left.</summary>
    public enum Stage { Waiting, Fight, Defeated, Chosen, Done }

    /// <summary>What a timer does when it is due.</summary>
    public enum Due
    {
        // Numeric values are part of the retained encounter. Keep the field timer
        // range separate from rewards as new actions are added.
        RemovePortal = 0, RemoveSpawners = 1, Shackles = 2, Interrogate = 3, Leave = 4, FinishWalkEmerge = 5,
        Medallion = 6, Cache = 7, Unique = 8, Currency = 9, Map = 10, Scarabs = 11, Reward = 16,
    }

    /// <summary>One frame at 30 a second.</summary>
    public const double FrameSeconds = 1.0 / 30;

    /// <summary>Frames from each step to what follows it [capture 1/1 each]: the entrance portal lives 71; the portals are
    /// removed 31 after they close; a non-Transportation member's shackles go 1 to 2 52 after the kneel; after the choice the
    /// member's interrogate state is set at 46 and it leaves with Jun and the carts at 47.</summary>
    public const int PortalFrames = 71, SpawnersFrames = 31, ShacklesFrames = 52, InterrogateFrames = 46, LeaveFrames = 47;

    readonly object gate = new();
    readonly List<(double At, Due What)> timers = [];
    Stage stage;
    double clock;

    public sealed record GearCast(int Effect, double Ready, uint[] Summons, bool Pending = false, int X = 0, int Y = 0,
        double Expires = 0, Dictionary<uint, int>? Gaze = null, uint CorpseLife = 0);
    internal GearCast[] Casts { get; set; } = [];

    public sealed record Stop(int X, int Y, double At);

    // Straight-formation fallback in cells per second. Escape is the lead cart's arrival.
    const double TransportSpeed = 4;
    public readonly record struct CartTravel((int X, int Y) Offset, double Seconds, double StartedAt, double? StoppedAt = null)
    {
        // Straight routes translate the formation. Longer routes lead all three
        // carts along the same path, each starting at its own stop.
        public Stop[]? Stops { get; init; }
        public double? Start { get; init; } // area time for a path, run clock (StartedAt) for an offset
        public double Progress(double now) => Math.Clamp(((StoppedAt ?? now) - (Start ?? StartedAt)) / Seconds, 0, 1);
    }

    CartTravel? transport;
    bool failed;

    public sealed record Evidence(uint Id, uint Scientist, int Icon = 0);
    public sealed record Laboratory(double Start, Evidence[] Targets, int Damage);
    internal Laboratory? Research { get; set; }

    // BetrayalChoices row, shared by multiple BetrayalChoiceActions.
    internal enum Departure { Interrogate, Execute, Betray, Bargain, Release }
    internal double? ExecutedAt { get; private set; }

    public sealed record Snapshot(BetrayalPlan.Plan Plan, byte Level, Stage Stage, double Clock,
        (double At, Due What)[] Timers, uint Jun, uint[] Carts, uint[] Spawners, uint Portal, uint Member,
        uint Choice, (int X, int Y)? ChoiceCell, CartTravel? Transport = null, bool Failed = false,
        uint Cache = 0, GearCast[]? Casts = null, Laboratory? Research = null, double? ExecutedAt = null);

    public Snapshot Save()
    {
        lock (gate) return new(Plan, Level, stage, clock, [.. timers], Jun, [.. Carts], [.. Spawners], Portal, Member, Choice, ChoiceCell, transport, failed, Cache, Casts.Length == 0 ? null : [.. Casts], Research, ExecutedAt);
    }

    public static BetrayalRun Restore(Snapshot saved)
    {
        var run = new BetrayalRun(saved.Plan, saved.Level)
        {
            stage = saved.Stage, clock = saved.Clock, ExecutedAt = saved.ExecutedAt, Jun = saved.Jun, Portal = saved.Portal,
            Member = saved.Member, Choice = saved.Choice, ChoiceCell = saved.ChoiceCell, Cache = saved.Cache, Casts = saved.Casts ?? [], Research = saved.Research, transport = saved.Transport, failed = saved.Failed,
        };
        // Older path saves have Start and Stops, but no explicit duration.
        if (run.transport is { Seconds: <= 0, Stops.Length: > 3 } path)
            run.transport = path with { Seconds = path.Stops[^1].At };
        foreach (var (at, what) in saved.Timers)
        {
            // Older instances scheduled a generic item with 5 immediately after
            // choosing. A combat timer must never award an item during the fight.
            if ((int)what != 5) run.timers.Add((at, what));
            else if (saved.Stage == Stage.Chosen) run.timers.Add((at, Due.Reward));
        }
        run.Carts.AddRange(saved.Carts);
        run.Spawners.AddRange(saved.Spawners);
        return run;
    }

    public BetrayalPlan.Plan Plan { get; } = plan;
    public byte Level { get; } = level;

    // The objects the mission put in the area. Set by the one caller that made them.
    public uint Jun { get; set; }
    public List<uint> Carts { get; } = [];
    public List<uint> Spawners { get; } = [];
    public uint Portal { get; set; }
    public uint Member { get; set; }
    public object? MemberBody { get; set; }
    public uint Choice { get; set; }
    public uint Cache { get; set; }

    /// <summary>The cell the MakeChoice was created on (set at the kneel): the cell a character walks to to use it.</summary>
    public (int X, int Y)? ChoiceCell { get; set; }

    public Stage Current { get { lock (gate) return stage; } }
    public bool HasTimers { get { lock (gate) return timers.Count > 0 || transport is { StoppedAt: null }; } }
    public bool Failed { get { lock (gate) return failed; } }

    public bool BeginTransport((int X, int Y) offset)
    {
        lock (gate)
        {
            if (stage != Stage.Fight || Plan.Job != Job.Transportation || transport is not null || offset == (0, 0)) return false;
            transport = new(offset, double.Hypot(offset.X, offset.Y) / TransportSpeed, clock);
            return true;
        }
    }

    internal void FollowPath(Stop[] stops, double now)
    {
        lock (gate)
            transport = new CartTravel((stops[^1].X - stops[2].X, stops[^1].Y - stops[2].Y), stops[^1].At, clock) { Start = now, Stops = stops };
    }

    // Paths progress on the area clock. Advancing one does not dirty its whole
    // snapshot on every tick. A retained straight convoy still uses its run clock.
    internal bool NeedsSave { get { lock (gate) return timers.Count > 0 || transport is { Start: null, StoppedAt: null }; } }
    public (CartTravel Travel, double Fraction)? TransportState() => TransportState(null);

    internal (CartTravel Travel, double Fraction)? TransportState(double? now)
    {
        lock (gate)
            return transport is { } move ? (move, move.Progress(TimeOf(move, now))) : null;
    }

    double TimeOf(CartTravel move, double? now) => move.Start is { } origin ? now ?? (origin + clock - move.StartedAt) : clock;

    public void StopTransport() => StopTransport(null);

    internal void StopTransport(double? now)
    {
        lock (gate)
            if (transport is { StoppedAt: null } move) transport = move with { StoppedAt = TimeOf(move, now) };
    }

    public bool Fail()
    {
        lock (gate) return stage is (Stage.Fight or Stage.Defeated) && MarkFailed();
    }

    internal bool OnInterventionDeath(bool anotherMemberFighting = false)
    {
        lock (gate)
        {
            if (Plan.Raid != null || Plan.MastermindStage != 0 || Plan.Job != Job.Intervention || failed
                || !(stage == Stage.Fight || stage == Stage.Defeated && anotherMemberFighting)) return false;
            Retreat();
            return true;
        }
    }

    bool MarkFailed()
    {
        failed = true;
        stage = Stage.Done;
        timers.Clear();
        StopTransport();
        return true;
    }

    /// <summary>The Intervention's ruleset data (0x2c9 of JobAssassinationRules): 1 while the member fights, else 0 [capture:
    /// 0 at the area's entry and at the defeat, 1 at the start]. Null for a Transportation, which has no ruleset, and once the
    /// mission is done.</summary>
    public byte? RulesetPayload
    {
        get { lock (gate) return Plan.Raid != null || Plan.Job != Job.Intervention || stage == Stage.Done ? null : stage == Stage.Fight ? (byte)1 : (byte)0; }
    }

    /// <summary>Moves the mission from <paramref name="from"/> to the next stage: true for the one caller that does it.</summary>
    public bool Advance(Stage from)
    {
        lock (gate)
        {
            if (stage != from || stage == Stage.Done) return false;
            stage = from + 1;
            return true;
        }
    }

    // Arm departure before the first network send. The owner may leave during
    // dialogue and a party member may then drive the next world tick.
    internal bool Choose(Departure action, double now)
    {
        lock (gate)
        {
            if (!Advance(Stage.Defeated)) return false;
            if (action == Departure.Execute)
                ExecutedAt = now;
            else
            {
                if (action == Departure.Interrogate) After(InterrogateFrames, Due.Interrogate);
                // All member rigs use the same 2333 ms bargain_01.
                After(action == Departure.Bargain ? 70 : LeaveFrames, Due.Leave);
            }
            return true;
        }
    }

    // A failed field encounter skips choices and their rewards. Use the normal
    // departure cleanup for every member, including any that already knelt.
    internal void Retreat()
    {
        lock (gate)
        {
            if (stage != Stage.Done) stage = Stage.Chosen;
            timers.Clear();
            transport = null;
            failed = true;
            Research = null;
        }
    }

    public bool WithdrawReinforcement()
    {
        lock (gate)
        {
            if (stage != Stage.Fight) return false;
            stage = Stage.Done;
            timers.Clear();
            return true;
        }
    }

    /// <summary>Puts <paramref name="what"/> <paramref name="frames"/> frames from now.</summary>
    public void After(int frames, Due what)
    {
        lock (gate)
            if (stage != Stage.Done) timers.Add((clock + frames * FrameSeconds, what));
    }

    /// <summary>The area ran <paramref name="seconds"/>: what is due now, the earliest first.</summary>
    public IReadOnlyList<Due> Step(double seconds)
    {
        lock (gate)
        {
            clock += seconds;
            if (timers.Count == 0) return [];
            var due = timers.Where(t => clock + 1e-9 >= t.At).OrderBy(t => t.At).Select(t => t.What).ToList();
            timers.RemoveAll(t => clock + 1e-9 >= t.At);
            return due;
        }
    }
}
