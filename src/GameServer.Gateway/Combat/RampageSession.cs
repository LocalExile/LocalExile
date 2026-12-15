/// <summary>Combat streak and pending tier crossings. Explicit policy v1: one stack per accepted owner melee
/// contact and one per owner kill, including both on a melee killing blow. A counter alone is not full Rampage.</summary>
public sealed class RampageSession
{
    public const uint Source = Stat.MeleeHitsGrantRampageStacks;
    /// <summary>The other way to start a streak: kills grant the stacks instead of melee hits.</summary>
    public const uint KillSource = Stat.PlayerGainRampageStacks;
    public static readonly int[] Thresholds = [15, 30, 45, 70, 100, 135, 175, 220, 270, 325, 385, 450, 520];
    readonly RampageState state = new(Thresholds);
    // A delayed notice still holds its victim. Once nothing else does, the corpse can be collected.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> creditedKills = new();
    readonly Queue<int> pendingTiers = new();
    // The same crossings feed the "on Rampage threshold" item mods; the tier executor keeps its own queue.
    readonly Queue<int> pendingThresholds = new();
    public IReadOnlyList<int> PendingTiers => pendingTiers.ToArray();
    /// <summary>The streak grew, was cleared or was carried in (the stat steps that read it run again).</summary>
    public Action? Changed;

    public RampageState.Value Current => state.Current;
    public int KillsInStreak { get; private set; }

    public RampageState.Carried Carry(double now)
    {
        pendingTiers.Clear();
        pendingThresholds.Clear();
        bool active = Current.Active;
        var carried = state.Carry(now);
        int kills = KillsInStreak;
        KillsInStreak = 0;
        if (active) Changed?.Invoke();
        return carried with { KillsInStreak = carried.Remaining > 0 ? kills : 0 };
    }
    public void Restore(RampageState.Carried carried, double now)
    {
        if (!state.TryRestore(carried, now)) return;
        pendingTiers.Clear();
        pendingThresholds.Clear();
        KillsInStreak = Current.Active ? carried.KillsInStreak : 0;
        Changed?.Invoke();
    }
    public int[] TakeTiers()
    {
        int[] result = pendingTiers.ToArray(); pendingTiers.Clear(); return result;
    }
    public int[] TakeThresholds()
    {
        int[] result = pendingThresholds.ToArray(); pendingThresholds.Clear(); return result;
    }

    public RampageState.Value Observe(double now, bool enabled, bool alive, bool active)
    {
        var before = Current;
        state.Advance(now);
        if (before.Active && !Current.Active)
        {
            pendingTiers.Clear();
            pendingThresholds.Clear();
            KillsInStreak = 0;
            Changed?.Invoke();
        }
        else if (!enabled || !alive || !active) Clear();
        return Current;
    }

    public bool MeleeHit(double now, bool enabled, bool alive, bool active, bool melee, bool hostile) =>
        MeleeHit(now, enabled, alive, active, melee, hostile, 0);

    public bool MeleeHit(double now, bool enabled, bool alive, bool active, bool melee, bool hostile, int durationIncreasePct)
    {
        Observe(now, enabled, alive, active);
        if (!enabled || !alive || !active || !melee || !hostile) return false;
        return Gain(now, 1, durationIncreasePct);
    }

    public bool Kill(double now, object monster, bool enabled, bool alive, bool active, bool hostile) =>
        Kill(now, monster, enabled, alive, active, hostile, 0, 0, null);

    public bool Kill(double now, object monster, bool enabled, bool alive, bool active, bool hostile,
        int durationIncreasePct, int doubleChance, Random? random)
    {
        Observe(now, enabled, alive, active);
        if (!enabled || !alive || !active || !hostile || creditedKills.TryGetValue(monster, out _)) return false;
        int count = doubleChance >= 100 || doubleChance > 0 && random?.Next(100) < doubleChance ? 2 : 1;
        if (!Gain(now, count, durationIncreasePct)) return false;
        creditedKills.Add(monster, this);
        KillsInStreak += count;
        return true;
    }

    bool Gain(double now, int count, int durationIncreasePct)
    {
        var change = state.GainQualified(now, count, durationIncreasePct);
        if (!change.Accepted) return false;
        Changed?.Invoke();
        foreach (int tier in change.CrossedThresholds) { pendingTiers.Enqueue(tier); pendingThresholds.Enqueue(tier); }
        return true;
    }

    public void Clear()
    {
        KillsInStreak = 0;
        if (state.Clear()) Changed?.Invoke();
        pendingTiers.Clear(); pendingThresholds.Clear();
        // Keep credited kills across source changes/expiry: delayed notices cannot grant them again.
    }
}
