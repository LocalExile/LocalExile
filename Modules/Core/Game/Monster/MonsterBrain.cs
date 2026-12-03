using System.Runtime.CompilerServices;

/// <summary>The explicit lifecycle of a monster's AI. The coarse state answers "what is it doing"; the action below
/// answers "which skill is it playing". The two are separate on purpose: a chase can be interrupted by a flinch, a
/// wind-up can be cancelled by a freeze, and a recovery can roll into a new chase.</summary>
enum MonsterState
{
    Idle,
    Alert,
    Chase,
    Windup,
    Recover,
    Flee,
    Return,
    Dead,
}

/// <summary>Where one action is in its own lifecycle. <see cref="Windup"/> waits for the contact, <see cref="Contact"/>
/// is the frame the hit lands, <see cref="Recover"/> is the attack tail, and <see cref="Done"/>/<see cref="Cancelled"/>
/// are terminal. A stale action cannot contact.</summary>
enum MonsterActionPhase
{
    Windup,
    Contact,
    Recover,
    Done,
    Cancelled,
}

/// <summary>One skill use, owned by a <see cref="MonsterBrain"/>. The id is monotonic per brain; every later step
/// (contact, recovery, packet) must name the same id to be accepted.</summary>
sealed record MonsterAction(
    int Id,
    int Effect,
    MonsterActionPhase Phase,
    double StartedAt,
    double ContactAt,
    double RecoveryUntil,
    ushort Sequence)
{
    public bool IsTerminal => Phase is MonsterActionPhase.Done or MonsterActionPhase.Cancelled;
    public bool IsActive => !IsTerminal;
}

/// <summary>The decision state of one monster. It is intentionally small in stage 1: state, target, current action,
/// and phase. Existing fields on <see cref="SpawnedMonster"/> stay authoritative until each group is migrated in a
/// later stage, one commit at a time.</summary>
sealed class MonsterBrain
{
    int nextActionId;

    public MonsterState State { get; private set; } = MonsterState.Idle;
    public Player? Target;
    public (int X, int Y) LastKnownTarget;
    public double NextThinkAt;
    public MonsterAction? Action { get; private set; }
    public int Phase;
    public double PhaseEnteredAt;
    public readonly Dictionary<int, double> Cooldowns = [];

    /// <summary>Whether the coarse lifecycle allows <paramref name="next"/>. Same-state transitions are a no-op and
    /// allowed; <see cref="MonsterState.Dead"/> is terminal; everything else is explicit.</summary>
    public static bool CanEnter(MonsterState from, MonsterState to) => (from, to) switch
    {
        _ when from == to => true,
        (_, MonsterState.Dead) => true,
        (MonsterState.Idle, MonsterState.Alert or MonsterState.Windup) => true,
        (MonsterState.Alert, MonsterState.Idle or MonsterState.Chase or MonsterState.Windup or MonsterState.Flee or MonsterState.Return) => true,
        (MonsterState.Chase, MonsterState.Idle or MonsterState.Alert or MonsterState.Windup or MonsterState.Flee or MonsterState.Return) => true,
        (MonsterState.Windup, MonsterState.Recover or MonsterState.Idle) => true,
        (MonsterState.Recover, MonsterState.Idle or MonsterState.Alert or MonsterState.Chase or MonsterState.Flee or MonsterState.Return) => true,
        (MonsterState.Flee, MonsterState.Idle or MonsterState.Chase or MonsterState.Return) => true,
        (MonsterState.Return, MonsterState.Idle or MonsterState.Alert or MonsterState.Chase) => true,
        (MonsterState.Dead, _) => false,
        _ => false,
    };

    public bool TryEnter(MonsterState next, double now, out string? reason)
    {
        if (!CanEnter(State, next))
        {
            reason = $"{State}->{next}";
            return false;
        }
        if (State != next)
        {
            State = next;
            PhaseEnteredAt = now;
        }
        reason = null;
        return true;
    }

    /// <summary>Starts one action. The wind-up begins now; contact is <paramref name="contactFraction"/> through
    /// <paramref name="seconds"/>; recovery ends at the action's full duration. Returns false when another action is
    /// still active or the lifecycle does not allow a wind-up from the current state.</summary>
    public bool TryBeginAction(int effect, ushort sequence, double now, double seconds, double contactFraction,
        out MonsterAction? action, out string? reason)
    {
        action = null;
        if (Action is { IsActive: true })
        {
            reason = "another action is active";
            return false;
        }
        if (!TryEnter(MonsterState.Windup, now, out reason)) return false;
        double duration = Math.Max(0, seconds);
        double contact = now + duration * Math.Clamp(contactFraction, 0, 1);
        action = new MonsterAction(++nextActionId, effect, MonsterActionPhase.Windup, now, contact,
            now + duration, sequence);
        Action = action;
        return true;
    }

    /// <summary>Accepts the contact for the named action exactly once and moves the monster into recovery. A stale or
    /// cancelled action is rejected.</summary>
    public bool TryContact(int actionId, out MonsterAction? contacted)
    {
        contacted = null;
        if (Action is not { } action || action.Id != actionId || action.Phase != MonsterActionPhase.Windup)
            return false;
        contacted = action with { Phase = MonsterActionPhase.Contact };
        Action = contacted;
        State = MonsterState.Recover;
        return true;
    }

    /// <summary>Ends the named action. Recovery is allowed to complete; a stale or cancelled action is rejected.</summary>
    public bool TryComplete(int actionId, double now, out string? reason)
    {
        if (Action is not { } action || action.Id != actionId)
        {
            reason = "stale action";
            return false;
        }
        if (action.IsTerminal)
        {
            reason = $"action is {action.Phase}";
            return false;
        }
        Action = action with { Phase = MonsterActionPhase.Done };
        return TryEnter(MonsterState.Idle, now, out reason);
    }

    /// <summary>Cancels the named action. No later contact may land for it.</summary>
    public bool TryCancel(int actionId, double now, out string? reason)
    {
        if (Action is not { } action || action.Id != actionId)
        {
            reason = "stale action";
            return false;
        }
        if (action.IsTerminal)
        {
            reason = $"action is {action.Phase}";
            return false;
        }
        Action = action with { Phase = MonsterActionPhase.Cancelled };
        return TryEnter(MonsterState.Idle, now, out reason);
    }
}

/// <summary>Per-monster brains, kept in the Game module so the Gateway does not learn AI rules. The table is
/// transient: a hot reload creates new brains, as it already does for <c>BossKits.KitState</c>. Durable encounter
/// state stays in <c>Area</c>/<c>InstanceState</c> and is migrated in a later stage.</summary>
static class MonsterBrains
{
    static readonly ConditionalWeakTable<SpawnedMonster, MonsterBrain> Table = new();

    public static MonsterBrain Of(SpawnedMonster monster) =>
        Table.GetValue(monster, static _ => new MonsterBrain());

    public static MonsterBrain? Find(SpawnedMonster monster) =>
        Table.TryGetValue(monster, out var brain) ? brain : null;
}
