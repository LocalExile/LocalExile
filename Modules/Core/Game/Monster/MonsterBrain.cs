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

/// <summary>The decision state of one monster. It is intentionally small in stage 1: state, target, and phase.
/// Existing fields on <see cref="SpawnedMonster"/> stay authoritative until each group is migrated in a later stage,
/// one commit at a time.</summary>
sealed class MonsterBrain
{
    static readonly Dictionary<int, double> EmptyCooldowns = [];
    public MonsterState State { get; private set; } = MonsterState.Idle;
    public Player? Target;
    public bool Aggro;
    public (int X, int Y) LastKnownTarget;
    public double NextThinkAt; // owned by the area scheduler; the planner never writes it
    public int Phase;
    public double PhaseEnteredAt;
    internal SpawnedMonster? Body;
    internal uint ObjectId;
    internal long DueStamp;
    public Dictionary<int, double> Cooldowns => EmptyCooldowns;

    /// <summary>Updates the mirror used while the old fields are still authoritative. It records what the existing
    /// code already decided, so it cannot reject a real state.</summary>
    public void Observe(MonsterState state, Player? target, bool aggro, (int X, int Y) lastKnownTarget, double now)
    {
        ForceState(state, now);
        Target = target;
        Aggro = aggro;
        LastKnownTarget = lastKnownTarget;
    }

    /// <summary>Records a state the existing code already decided, without validating the transition. Used only by
    /// the migration mirror.</summary>
    public void ForceState(MonsterState state, double now)
    {
        if (State == state) return;
        State = state;
        PhaseEnteredAt = now;
    }

}

/// <summary>Per-monster brains stored directly on <see cref="SpawnedMonster.AiComp"/> (<see cref="MonsterAiComponent.Brain"/>).</summary>
static class MonsterBrains
{
    public static MonsterBrain Of(SpawnedMonster monster)
    {
        if (monster.AiComp.Brain is MonsterBrain existing) return existing;
        var created = new MonsterBrain { Body = monster, ObjectId = monster.ObjectId };
        monster.AiComp.Brain = created;
        return created;
    }

    public static MonsterBrain? Find(SpawnedMonster monster) =>
        monster.AiComp.Brain as MonsterBrain;

    /// <summary>Writes aggro to the old field and to the brain. One setter keeps the two in step while reads still come
    /// from the field.</summary>
    public static void SetAggro(SpawnedMonster monster, bool aggro)
    {
        monster.Aggro = aggro;
        Of(monster).Aggro = aggro;
    }

    /// <summary>Writes the acting player to the old field and to the brain.</summary>
    public static void SetTarget(SpawnedMonster monster, Player? target)
    {
        monster.Target = target;
        Of(monster).Target = target;
    }

    /// <summary>Writes the flee flag to the old field and mirrors it as <see cref="MonsterState.Flee"/>. Clearing it
    /// returns the mirror to idle; the next planner pass derives alert/chase from aggro.</summary>
    public static void SetFleeing(SpawnedMonster monster, bool fleeing, double now)
    {
        monster.Fleeing = fleeing;
        var brain = Of(monster);
        brain.ForceState(fleeing ? MonsterState.Flee : MonsterState.Idle, now);
    }

    /// <summary>Writes the leash-return flag to the old field and mirrors it as
    /// <see cref="MonsterState.Return"/>.</summary>
    public static void SetReturningHome(SpawnedMonster monster, bool returning, double now)
    {
        monster.ReturningHome = returning;
        var brain = Of(monster);
        brain.ForceState(returning ? MonsterState.Return : MonsterState.Idle, now);
    }

    /// <summary>An event (damage, entering a player's wake zone) makes an idle brain think now instead of at its LOD
    /// deadline. A brain that the scheduler owns is pulled forward; no new brain is created for anyone else.</summary>
    public static void Wake(SpawnedMonster monster, double now)
    {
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
