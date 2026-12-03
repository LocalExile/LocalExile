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
    public bool Aggro;
    public (int X, int Y) LastKnownTarget;
    public double NextThinkAt; // owned by the area scheduler; the planner never writes it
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

    /// <summary>Updates the mirror used while the old fields are still authoritative. It bypasses the transition
    /// matrix on purpose: it records what the existing code already decided, so it cannot reject a real state. Later
    /// stages replace this with the authoritative <see cref="TryEnter"/> path.</summary>
    public void Observe(MonsterState state, Player? target, bool aggro, (int X, int Y) lastKnownTarget, double now)
    {
        ForceState(state, now);
        Target = target;
        Aggro = aggro;
        LastKnownTarget = lastKnownTarget;
    }

    /// <summary>Records a state the existing code already decided, without validating the transition. Used only by
    /// the migration mirror; authoritative writes use <see cref="TryEnter"/>.</summary>
    public void ForceState(MonsterState state, double now)
    {
        if (State == state) return;
        State = state;
        PhaseEnteredAt = now;
    }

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
    static readonly RuleTable<SpawnedMonster, MonsterBrain> Table = new();

    public static MonsterBrain Of(SpawnedMonster monster) =>
        Table.GetOrCreateValue(monster);

    public static MonsterBrain? Find(SpawnedMonster monster) =>
        Table.TryGetValue(monster, out var brain) ? brain : null;

    /// <summary>Writes aggro to the old field and, on the new path, to the brain. One setter keeps the two in step
    /// while reads still come from the field.</summary>
    public static void SetAggro(SpawnedMonster monster, bool aggro)
    {
        monster.Aggro = aggro;
        if (Game.MonsterAiNextEnabled) Of(monster).Aggro = aggro;
    }

    /// <summary>Writes the acting player to the old field and, on the new path, to the brain.</summary>
    public static void SetTarget(SpawnedMonster monster, Player? target)
    {
        monster.Target = target;
        if (Game.MonsterAiNextEnabled) Of(monster).Target = target;
    }

    /// <summary>Writes the flee flag to the old field and, on the new path, mirrors it as <see cref="MonsterState.Flee"/>.
    /// Clearing it returns the mirror to idle; the next planner pass derives alert/chase from aggro.</summary>
    public static void SetFleeing(SpawnedMonster monster, bool fleeing, double now)
    {
        monster.Fleeing = fleeing;
        if (!Game.MonsterAiNextEnabled) return;
        var brain = Of(monster);
        brain.ForceState(fleeing ? MonsterState.Flee : MonsterState.Idle, now);
    }

    /// <summary>Writes the leash-return flag to the old field and, on the new path, mirrors it as
    /// <see cref="MonsterState.Return"/>.</summary>
    public static void SetReturningHome(SpawnedMonster monster, bool returning, double now)
    {
        monster.ReturningHome = returning;
        if (!Game.MonsterAiNextEnabled) return;
        var brain = Of(monster);
        brain.ForceState(returning ? MonsterState.Return : MonsterState.Idle, now);
    }

    /// <summary>An event (damage, entering a player's wake zone) makes an idle brain think now instead of at its LOD
    /// deadline. A brain that the scheduler owns is pulled forward; no new brain is created for anyone else.</summary>
    public static void Wake(SpawnedMonster monster, double now)
    {
        if (!Game.MonsterAiLodEnabled) return;
        if (Find(monster) is not { } brain) return;
        if (brain.NextThinkAt > now) brain.NextThinkAt = now;
    }
}

/// <summary>Read-only bridge from the current fields to <see cref="MonsterBrain"/> while stage 1 migrates them. It
/// derives the coarse state from what the planner already decided; it never changes the monster.</summary>
static class MonsterBrainObservation
{
    public static void Observe(SpawnedMonster monster, double now)
    {
        var brain = MonsterBrains.Of(monster);
        brain.Observe(Derive(monster, now), monster.Target, monster.Aggro,
            monster.LastTarget ?? monster.Walk.Position(now), now);
    }

    static MonsterState Derive(SpawnedMonster monster, double now)
    {
        if (monster.Dead || monster.Life == 0) return MonsterState.Dead;
        if (monster.Fleeing) return MonsterState.Flee;
        if (monster.ReturningHome) return MonsterState.Return;
        if (monster.BusyUntil > now) return MonsterState.Recover;
        if (monster.Aggro) return monster.LastTarget is not null ? MonsterState.Chase : MonsterState.Alert;
        return MonsterState.Idle;
    }
}
