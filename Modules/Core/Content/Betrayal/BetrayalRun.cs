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
    public enum Due { RemovePortal, RemoveSpawners, Shackles, Interrogate, Leave }

    // The estimated server travel speed in grid cells per second. The actual deadline is the convoy's arrival.
    const double TransportSpeed = 4;
    public readonly record struct CartTravel((int X, int Y) Offset, double Seconds, double StartedAt, double? StoppedAt = null)
    {
        public double Progress(double now) => Math.Clamp(((StoppedAt ?? now) - StartedAt) / Seconds, 0, 1);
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
    CartTravel? transport;
    bool failed;

    public sealed record Snapshot(BetrayalPlan.Plan Plan, byte Level, Stage Stage, double Clock,
        (double At, Due What)[] Timers, uint Jun, uint[] Carts, uint[] Spawners, uint Portal, uint Member,
        uint Choice, (int X, int Y)? ChoiceCell, CartTravel? Transport = null, bool Failed = false);

    public Snapshot Save()
    {
        lock (gate) return new(Plan, Level, stage, clock, [.. timers], Jun, [.. Carts], [.. Spawners], Portal, Member, Choice, ChoiceCell, transport, failed);
    }

    public static BetrayalRun Restore(Snapshot saved)
    {
        var run = new BetrayalRun(saved.Plan, saved.Level)
        {
            stage = saved.Stage, clock = saved.Clock, Jun = saved.Jun, Portal = saved.Portal,
            Member = saved.Member, Choice = saved.Choice, ChoiceCell = saved.ChoiceCell, transport = saved.Transport, failed = saved.Failed,
        };
        run.timers.AddRange(saved.Timers); run.Carts.AddRange(saved.Carts); run.Spawners.AddRange(saved.Spawners);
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

    public (CartTravel Travel, double Fraction)? TransportState()
    {
        lock (gate) return transport is { } move ? (move, move.Progress(clock)) : null;
    }

    public void StopTransport()
    {
        lock (gate)
            if (transport is { StoppedAt: null } move) transport = move with { StoppedAt = clock };
    }

    public bool Fail()
    {
        lock (gate) return stage is (Stage.Fight or Stage.Defeated) && MarkFailed();
    }

    internal bool OnInterventionDeath(bool anotherMemberFighting = false)
    {
        lock (gate) return Plan.Job == Job.Intervention
            && (stage == Stage.Fight || stage == Stage.Defeated && anotherMemberFighting) && MarkFailed();
    }

    bool MarkFailed()
    {
        failed = true;
        stage = Stage.Done;
        timers.Clear();
        if (transport is { StoppedAt: null } move) transport = move with { StoppedAt = clock };
        return true;
    }

    /// <summary>The Intervention's ruleset data (0x2c9 of JobAssassinationRules): 1 while the member fights, else 0 [capture:
    /// 0 at the area's entry and at the defeat, 1 at the start]. Null for a Transportation, which has no ruleset, and once the
    /// mission is done.</summary>
    public byte? RulesetPayload
    {
        get { lock (gate) return Plan.Job != Job.Intervention || stage == Stage.Done ? null : stage == Stage.Fight ? (byte)1 : (byte)0; }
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
