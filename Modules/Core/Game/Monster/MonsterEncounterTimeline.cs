/// <summary>What moves an encounter from one phase or timeline point to the next.</summary>
enum TriggerKind
{
    LifePercent,
    Elapsed,
    AddsDead,
    AddsAlive,
    PlayerCount,
    Interrupted,
    Custom,
}

/// <summary>One authored condition. <see cref="Value"/> is a percentage, seconds, or count according to
/// <see cref="Kind"/>; <see cref="Key"/> names a custom predicate or encounter flag.</summary>
sealed record Trigger(TriggerKind Kind, double Value, string? Key = null)
{
    public bool Matches(in TriggerContext context) => Kind switch
    {
        TriggerKind.LifePercent => context.LifePercent <= Value,
        TriggerKind.Elapsed => context.Elapsed >= Value,
        TriggerKind.AddsDead => context.AddsDead >= Value,
        // "AddsAlive 0" is the common "all adds are gone" gate; a higher value means "at most this many remain".
        TriggerKind.AddsAlive => context.AddsAlive <= Value,
        TriggerKind.PlayerCount => context.PlayerCount >= Value,
        TriggerKind.Interrupted => context.Interrupted,
        TriggerKind.Custom => context.Custom?.Invoke(Key ?? "") == true,
        _ => false,
    };
}

/// <summary>The values a trigger reads. Supplied by the encounter, never by a packet or a wall clock.</summary>
readonly record struct TriggerContext(
    double Elapsed,
    double LifePercent,
    int AddsDead = 0,
    int AddsAlive = 0,
    int PlayerCount = 1,
    bool Interrupted = false,
    Func<string, bool>? Custom = null);

enum TargetSelectorKind
{
    Self,
    CurrentTarget,
    AllPlayers,
    RandomPlayer,
    LowestLifePlayer,
    Marker,
}

/// <summary>The small set of actions a timeline can request. Outliers use <see cref="Custom"/>.</summary>
enum EncounterActionKind
{
    Cast,
    Move,
    Teleport,
    SpawnAdd,
    SpawnEffect,
    Say,
    SetState,
    Wait,
    Custom,
}

sealed record EncounterAction(
    EncounterActionKind Kind,
    int Effect = 0,
    TargetSelectorKind Target = TargetSelectorKind.CurrentTarget,
    (int X, int Y)? At = null,
    double Seconds = 0,
    string? Key = null,
    int Value = 0,
    string? Text = null)
{
    public static EncounterAction Cast(int effect, TargetSelectorKind target = TargetSelectorKind.CurrentTarget) =>
        new(EncounterActionKind.Cast, effect, target);

    public static EncounterAction Move((int X, int Y) at) => new(EncounterActionKind.Move, At: at);

    public static EncounterAction Teleport((int X, int Y) at) => new(EncounterActionKind.Teleport, At: at);

    public static EncounterAction SpawnAdd(string variety, (int X, int Y) at, int count = 1) =>
        new(EncounterActionKind.SpawnAdd, At: at, Key: variety, Value: count);

    public static EncounterAction SpawnEffect(string art, (int X, int Y) at, double seconds = 0) =>
        new(EncounterActionKind.SpawnEffect, At: at, Seconds: seconds, Key: art);

    public static EncounterAction Say(string text) => new(EncounterActionKind.Say, Text: text);

    public static EncounterAction SetState(string key, int value) =>
        new(EncounterActionKind.SetState, Key: key, Value: value);

    public static EncounterAction Wait(double seconds) => new(EncounterActionKind.Wait, Seconds: seconds);

    public static EncounterAction Custom(string actionId) => new(EncounterActionKind.Custom, Key: actionId);
}

/// <summary>One point on an encounter's authored timeline. <see cref="At"/> is seconds from the fight's start.</summary>
sealed record TimelineEvent(
    double At,
    Trigger? Condition,
    TargetSelectorKind Selector,
    EncounterAction Action,
    bool Once = true);

/// <summary>An add wave a phase can request; the arena director executes it.</summary>
sealed record AddWave(string Variety, int Count = 1, double Interval = 0);

/// <summary>A hazard or arena object a phase can request.</summary>
sealed record ArenaEffect(string Art, (int X, int Y) At, double Scale = 1, double Duration = 0);

/// <summary>One authored phase. <see cref="Enter"/> says when it begins; <see cref="Exit"/> is optional and lets a
/// controller end a phase before the next life gate.</summary>
sealed record PhaseDefinition(
    int Index,
    string Name,
    Trigger Enter,
    IReadOnlyList<AbilityDefinition>? Abilities = null,
    IReadOnlyList<AddWave>? Adds = null,
    IReadOnlyList<ArenaEffect>? Hazards = null,
    Trigger? Exit = null,
    bool Invulnerable = false);

/// <summary>Ordered phase list. It owns only the index; the boss keeps its own life gate and state.</summary>
sealed class PhaseController
{
    readonly PhaseDefinition[] phases;
    int index;

    public PhaseController(IReadOnlyList<PhaseDefinition> phases)
    {
        if (phases.Count == 0) throw new ArgumentException("An encounter needs at least one phase.", nameof(phases));
        this.phases = [.. phases];
    }

    public PhaseDefinition Current => phases[index];
    public int Index => index;

    /// <summary>Whether the next phase's enter trigger matches right now, without changing the active phase.</summary>
    public bool CanAdvance(in TriggerContext context) =>
        index + 1 < phases.Length && phases[index + 1].Enter.Matches(context);

    /// <summary>Advances once when the next phase's enter trigger matches. Returns false at the last phase or while
    /// the trigger is still false; the current phase stays active.</summary>
    public bool TryAdvance(in TriggerContext context, out PhaseDefinition phase)
    {
        phase = Current;
        if (!CanAdvance(context)) return false;
        index++;
        phase = phases[index];
        return true;
    }

    /// <summary>Moves directly to a saved phase index (an instance restored after a reload).</summary>
    public void Seek(int phaseIndex)
    {
        if ((uint)phaseIndex >= (uint)phases.Length)
            throw new ArgumentOutOfRangeException(nameof(phaseIndex));
        index = phaseIndex;
    }
}

/// <summary>An ordered timeline. Definitions are immutable; fired flags are runtime state owned by the encounter.</summary>
sealed class EncounterTimeline
{
    readonly TimelineEvent[] events;
    readonly bool[] fired;

    public EncounterTimeline(IReadOnlyList<TimelineEvent> events)
    {
        this.events = [.. events];
        fired = new bool[this.events.Length];
    }

    public IReadOnlyList<TimelineEvent> Events => events;

    /// <summary>Events whose time has arrived and whose condition (if any) is true. A one-shot event is marked fired
    /// only when it is returned; a condition that is still false waits for a later tick.</summary>
    public IReadOnlyList<TimelineEvent> Due(double elapsed, in TriggerContext context)
    {
        List<TimelineEvent> due = [];
        for (int i = 0; i < events.Length; i++)
        {
            var e = events[i];
            if (fired[i] || e.At > elapsed) continue;
            if (e.Condition is { } condition && !condition.Matches(context)) continue;
            if (e.Once) fired[i] = true;
            due.Add(e);
        }
        return due;
    }

    /// <summary>The next unfired events at or after <paramref name="elapsed"/>, for the debug trace.</summary>
    public IReadOnlyList<TimelineEvent> Next(double elapsed, int count = 3)
    {
        List<TimelineEvent> next = [];
        for (int i = 0; i < events.Length && next.Count < count; i++)
            if (!fired[i] && events[i].At >= elapsed)
                next.Add(events[i]);
        return next;
    }

    /// <summary>One-line descriptions of the next events, including their conditions, for a `/ai timeline` or trace.</summary>
    public IReadOnlyList<string> DescribeNext(double elapsed, int count = 3)
    {
        var next = Next(elapsed, count);
        string[] lines = new string[next.Count];
        for (int i = 0; i < next.Count; i++)
        {
            var e = next[i];
            string condition = e.Condition is { } c ? $" if {c.Kind} {c.Value:0.###}" : "";
            lines[i] = $"{e.At:0.###}s {e.Action.Kind} ({e.Selector}){condition}";
        }
        return lines;
    }

    /// <summary>Whether all events are one-shot and have fired. A repeating event keeps the timeline open.</summary>
    public bool Finished
    {
        get
        {
            for (int i = 0; i < events.Length; i++)
                if (!events[i].Once || !fired[i]) return false;
            return true;
        }
    }
}
