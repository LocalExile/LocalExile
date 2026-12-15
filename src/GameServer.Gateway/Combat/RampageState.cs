/// <summary>
/// One streak on a pausable game clock. Callers submit already-qualified increments after committing combat.
/// Hit cooldowns, hit-plus-kill credit, ownership and duplicate-event rejection belong to that caller: the primary
/// sources do not establish those policies. In particular this class invents no melee-hit cooldown.
/// </summary>
public sealed class RampageState
{
    public const int MaximumStacks = 1000;
    public const double DurationSeconds = 5;
    readonly int[] thresholds;
    int stacks;
    double? expiresAt;
    double acceptedThrough, duration = DurationSeconds;

    public RampageState(IEnumerable<int> thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        this.thresholds = thresholds.ToArray();
        if (this.thresholds.Any(t => t is < 1 or > MaximumStacks)
            || this.thresholds.Zip(this.thresholds.Skip(1)).Any(p => p.First >= p.Second))
            throw new ArgumentException("Rampage thresholds must be strictly increasing and between 1 and 1000.", nameof(thresholds));
    }

    public readonly record struct Value(int Stacks, double? ExpiresAt)
    {
        static readonly string[] s_rampageDamagePctInputs = ["stacks"];
        static readonly string[] s_rampageMovementPctInputs = ["stacks"];
        static readonly string[] s_rampageRemainingSecondsInputs = ["until", "now"];

        // Character.ot's names say per_10, but pinned PoB 16de4b82 CalcSetup.lua 593-594 divides by 20.
        // ModStore.lua 382 floors the complete groups. These are increased damage/movement, never attack speed.
        public int DamagePercent
        {
            get
            {
                int code = Math.Clamp(Stacks, 0, MaximumStacks) / 20 * 2;
                return !Quantities.HasOverrides ? code
                    : (int)Math.Clamp(Quantities.OfDouble("rampage_damage_pct", code, s_rampageDamagePctInputs, [Stacks]),
                        int.MinValue, int.MaxValue);
            }
        }
        public int MovementPercent
        {
            get
            {
                int code = Math.Clamp(Stacks, 0, MaximumStacks) / 20;
                return !Quantities.HasOverrides ? code
                    : (int)Math.Clamp(Quantities.OfDouble("rampage_movement_pct", code, s_rampageMovementPctInputs, [Stacks]),
                        int.MinValue, int.MaxValue);
            }
        }
        public double Duration { get; init; } = DurationSeconds;
        public bool Active => Stacks > 0 && ExpiresAt is not null;
        public double RemainingSeconds(double now)
        {
            if (!(ExpiresAt is double until && double.IsFinite(until) && double.IsFinite(now) && now >= 0)) return 0;
            double code = Math.Clamp(until - now, 0, Duration);
            return !Quantities.HasOverrides ? code
                : Quantities.OfDouble("rampage_remaining_seconds", code, s_rampageRemainingSecondsInputs, [until, now]);
        }
    }

    public sealed record Change(bool Accepted, Value Before, Value After, IReadOnlyList<int> CrossedThresholds)
    {
        public bool Changed => Before != After;
    }

    /// <summary>Last observed state. Advance the clock before using it for damage, movement or presentation.</summary>
    public Value Current => new(stacks, expiresAt) { Duration = duration };
    public readonly record struct Carried(int Stacks, double Remaining)
    {
        public double Duration { get; init; } = DurationSeconds;
        public int KillsInStreak { get; init; }
    }
    public Carried Carry(double now)
    {
        Advance(now);
        // A transfer timestamp can trail the last projectile contact. Never rewind the streak.
        var result = new Carried(stacks, Current.RemainingSeconds(acceptedThrough)) { Duration = duration };
        Clear();
        return result;
    }
    public void Restore(Carried carried, double now) => TryRestore(carried, now);

    internal bool TryRestore(Carried carried, double now)
    {
        if (!AcceptTime(now)) return false;
        stacks = carried.Remaining > 0 ? Math.Clamp(carried.Stacks, 0, MaximumStacks) : 0;
        duration = stacks > 0 && double.IsFinite(carried.Duration) && carried.Duration > 0 ? carried.Duration : DurationSeconds;
        expiresAt = stacks > 0 ? now + Math.Clamp(carried.Remaining, 0, duration) : null;
        return true;
    }

    /// <summary>
    /// Expires at the exact deadline. A paused clock simply supplies the same timestamp; wall time is never consulted.
    /// Non-finite, negative, backwards or unrepresentable-deadline timestamps leave the state untouched.
    /// </summary>
    public Change Advance(double now)
    {
        var before = Current;
        if (!AcceptTime(now)) return new(false, before, before, []);
        Expire(now);
        return new(true, before, Current, []);
    }

    /// <summary>
    /// Applies one or more qualified increments and refreshes the five-second deadline even at the cap.
    /// Every crossed tier is returned once in ascending order during this streak. Expiry/Clear permits new crossings.
    /// A zero or out-of-range count is refused without advancing time or refreshing a streak.
    /// </summary>
    public Change GainQualified(double now, int count = 1) => GainQualified(now, count, 0);

    internal Change GainQualified(double now, int count, int durationIncreasePct)
    {
        var before = Current;
        double seconds = DurationSeconds * (1 + durationIncreasePct / 100d);
        if (count is < 1 or > MaximumStacks || seconds <= 0 || now + seconds <= now || !AcceptTime(now)) return new(false, before, before, []);
        Expire(now);
        int previous = stacks;
        stacks = Math.Min(MaximumStacks, stacks + count);
        duration = seconds;
        expiresAt = now + duration;
        return new(true, before, Current, Array.AsReadOnly(thresholds.Where(t => previous < t && stacks >= t).ToArray()));
    }

    /// <summary>
    /// Removes the current streak, for an integration's source/death/connection policy. Keep the accepted-time
    /// watermark so a delayed older event cannot recreate it. A new game clock requires a new state instance.
    /// </summary>
    public bool Clear()
    {
        bool changed = stacks != 0 || expiresAt is not null;
        stacks = 0;
        duration = DurationSeconds;
        expiresAt = null;
        return changed;
    }

    bool AcceptTime(double now)
    {
        double deadline = now + DurationSeconds;
        if (!double.IsFinite(now) || now < acceptedThrough || now < 0
            || !double.IsFinite(deadline) || deadline <= now) return false;
        acceptedThrough = now;
        return true;
    }

    void Expire(double now)
    {
        if (expiresAt is double deadline && now >= deadline) Clear();
    }
}
