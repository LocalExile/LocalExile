/// <summary>One monster's AI state as a debug command or a trace test reads it. It is a read-only copy: no live monster,
/// brain, or dictionary is handed out.</summary>
public sealed record MonsterAiSnapshot(
    uint Id,
    string Variety,
    string State,
    uint? TargetId,
    string TargetReason,
    int Phase,
    string? CurrentEffect,
    string? ActionPhase,
    double NextThinkAt,
    IReadOnlyDictionary<int, double> Cooldowns,
    IReadOnlyList<string> NextEvents);

/// <summary>The encounter timelines the debug view can describe. A controller registers its timeline when it binds; an
/// ordinary monster has none. Kept in a RuleTable so a module reload drops it.</summary>
static class MonsterAiTimelines
{
    sealed class Entry(EncounterTimeline timeline, double startedAt, PhaseController? phases)
    {
        public EncounterTimeline Timeline { get; } = timeline;
        public double StartedAt { get; } = startedAt;
        public PhaseController? Phases { get; } = phases;
    }

    static readonly RuleTable<SpawnedMonster, Entry> Timelines = new();

    public static void Register(SpawnedMonster monster, EncounterTimeline timeline, double startedAt,
        PhaseController? phases = null) =>
        Timelines.AddOrUpdate(monster, new Entry(timeline, startedAt, phases));

    public static IReadOnlyList<string> Next(SpawnedMonster monster, double now, int count) =>
        Timelines.TryGetValue(monster, out var entry) ? entry.Timeline.DescribeNext(now - entry.StartedAt, count) : [];

    public static int PhaseOf(SpawnedMonster monster) =>
        Timelines.TryGetValue(monster, out var entry) && entry.Phases is { } phases ? phases.Index : 0;
}

/// <summary>Scope for a per-monster trace. Disposing removes the ring and, when the last one goes, the player's registry.
/// </summary>
public static class MonsterAiTrace
{
    public sealed record Event(double At, uint MonsterId, string Kind, string Detail);

    sealed class Ring(int capacity)
    {
        readonly Event[] events = new Event[Math.Max(1, capacity)];
        int next, count;

        public void Add(Event value)
        {
            events[next] = value;
            next = (next + 1) % events.Length;
            if (count < events.Length) count++;
        }

        public Event[] Snapshot()
        {
            var copy = new Event[count];
            int start = (next - count + events.Length) % events.Length;
            for (int i = 0; i < count; i++) copy[i] = events[(start + i) % events.Length];
            return copy;
        }
    }

    sealed class Registry
    {
        readonly Dictionary<uint, Ring> rings = [];

        public bool Add(uint monsterId, int capacity)
        {
            lock (rings)
            {
                if (rings.ContainsKey(monsterId)) return false;
                rings[monsterId] = new Ring(capacity);
                return true;
            }
        }

        public bool Remove(uint monsterId)
        {
            lock (rings) return rings.Remove(monsterId);
        }

        public bool Empty
        {
            get { lock (rings) return rings.Count == 0; }
        }

        public void Record(uint monsterId, Event value)
        {
            lock (rings)
                if (rings.TryGetValue(monsterId, out var ring)) ring.Add(value);
        }

        public Event[] Of(uint monsterId)
        {
            lock (rings) return rings.TryGetValue(monsterId, out var ring) ? ring.Snapshot() : [];
        }

        public bool Contains(uint monsterId)
        {
            lock (rings) return rings.ContainsKey(monsterId);
        }
    }

    sealed class Subscription(Player player, uint monsterId) : IDisposable
    {
        public void Dispose()
        {
            if (!Registries.TryGetValue(player, out var registry)) return;
            if (!registry.Remove(monsterId)) return;
            Interlocked.Decrement(ref active);
            if (registry.Empty) Registries.Remove(player);
        }
    }

    sealed class NoSubscription : IDisposable
    {
        public void Dispose() { }
    }

    static readonly RuleTable<Player, Registry> Registries = new();
    static int active;

    /// <summary>Whether anything is traced. The hot path reads this once; when false nothing else runs or allocates.</summary>
    public static bool Enabled => Volatile.Read(ref active) > 0;

    public static IDisposable Trace(Player player, uint monsterId, int capacity = 256)
    {
        var registry = Registries.GetValue(player, static _ => new Registry());
        if (!registry.Add(monsterId, capacity)) return new NoSubscription();
        Interlocked.Increment(ref active);
        return new Subscription(player, monsterId);
    }

    public static IReadOnlyList<Event> Of(Player player, uint monsterId) =>
        Registries.TryGetValue(player, out var registry) ? registry.Of(monsterId) : [];

    public static bool Tracing(Player player, uint monsterId)
    {
        if (!Enabled || !Registries.TryGetValue(player, out var registry)) return false;
        return registry.Contains(monsterId);
    }

    /// <summary>Appends one event to every active ring for this player's monster. Callers check
    /// <see cref="Enabled"/> first on a hot path; a debug tool may record its own notes.</summary>
    public static void Record(Player? player, uint monsterId, double now, string kind, string detail)
    {
        if (!Enabled || player is null) return;
        if (!Registries.TryGetValue(player, out var registry)) return;
        registry.Record(monsterId, new Event(now, monsterId, kind, detail));
    }
}

public static partial class Game
{
    /// <summary>The debug snapshot of one monster in this player's area, or null when it is not there.</summary>
    public static MonsterAiSnapshot? Snapshot(Player player, uint monsterId) =>
        Snapshot(player, monsterId, AreaTime(player));

    internal static MonsterAiSnapshot? Snapshot(Player player, uint monsterId, double now)
    {
        if (!player.Area.Monsters.TryGetValue(monsterId, out var monster)) return null;
        var brain = MonsterBrains.Find(monster);
        // The brain mirror is written at the target phase; a swing ordered later in the pass is not in it yet. Prefer
        // the live fields so the snapshot answers what the monster is doing now.
        string state = monster.Dead || monster.Life == 0 ? "Dead"
            : monster.Fleeing ? "Flee"
            : monster.ReturningHome ? "Return"
            : monster.BusyUntil > now ? (monster.SwingGeneration is not null ? "Windup" : "Recover")
            : monster.Aggro ? (monster.LastTarget is not null ? "Chase" : "Alert")
            : brain?.State.ToString() ?? "Idle";
        string reason = monster.Target is null ? "none"
            : DecoyTarget(monster, now) is { } decoy && ReferenceEquals(decoy.Owner, monster.Target) ? "decoy"
            : monster.TauntedUntil > now ? "taunt" : "nearest";
        return new MonsterAiSnapshot(
            monsterId,
            monster.Variety?.Id ?? monster.Label,
            state,
            monster.Target?.Id,
            reason,
            MonsterAiTimelines.PhaseOf(monster),
            monster.Attack is { } attack ? $"0x{attack.SkillId:x4}" : null,
            null, // the brain action seam was removed; the live action fields are reported above
            brain?.NextThinkAt ?? 0,
            brain is { Cooldowns.Count: > 0 } ? new Dictionary<int, double>(brain.Cooldowns) : new Dictionary<int, double>(),
            MonsterAiTimelines.Next(monster, now, 3));
    }
}
