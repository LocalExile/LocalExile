/// <summary>
/// The Ruptures a player's critical bleeding hits have put on one monster (Rupture Support): up to four, each lasting
/// three seconds, and each raising the damage the monster takes from bleeding by the support's share.
/// Owned by the area's frame; times are projectile-world seconds.
/// </summary>
public sealed class MonsterRuptures
{
    public const int Maximum = 4;
    public const double Seconds = 3;

    /// <summary>Rupture Support's bleed time-passed share, kept for callers that predate the stat.</summary>
    public const int DefaultTimePassedPercent = 25;

    // The three-parameter positional shape is the original record: TimePassedPercent is an init property
    // (defaulting to the 25% per stack the old hardcoded Rupture clock used) so existing callers keep compiling.
    public sealed record Rupture(long Id, double Until, int Percent)
    {
        public int TimePassedPercent { get; init; } = DefaultTimePassedPercent;

        public Rupture(long Id, double Until, int Percent, int TimePassedPercent) : this(Id, Until, Percent)
        {
            this.TimePassedPercent = TimePassedPercent;
        }
    }
    readonly List<Rupture> active = [];
    long nextId;
    double expiryRate = 1;

    /// <summary>The surviving independent timers; settle bleeding before pruning them.</summary>
    public IReadOnlyList<Rupture> Active => active;

    /// <summary>Rupture is a recipient debuff (BuffDefinitions category 2), so its own timer is slowed too.</summary>
    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        for (int i = 0; i < active.Count; i++)
            active[i] = active[i] with { Until = RecipientEffectTime.RetimedDeadline(active[i].Until, now, expiryRate, rate) };
        expiryRate = rate;
    }

    /// <summary>The next change in the active set, before pruning, so a caller can settle elapsed effects first.</summary>
    public double NextExpiry => active.Count == 0 ? double.PositiveInfinity : active.Min(r => r.Until);

    public int Stacks(double now)
    {
        active.RemoveAll(r => now >= r.Until);
        return active.Count;
    }

    static readonly string[] DurationInputs = ["rate"];
    static readonly string[] MoreFactorInputs = ["stacks", "sum_pct"];

    /// <summary>The more multiplier the live Ruptures give bleeding: 1 + the support's share per stack.</summary>
    public double More(double now)
    {
        int stacks = Stacks(now);
        double sumPct = stacks == 0 ? 0 : active.Sum(r => (double)r.Percent);
        double code = stacks == 0 ? 1 : 1 + sumPct / 100.0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("monster_rupture_more_factor", code, MoreFactorInputs, [stacks, sumPct]);
    }

    /// <summary>The bleeding expiry-rate multiplier from the live Ruptures' time-passed shares.</summary>
    public double TimePassedMultiplier(double now) => 1 + TimePassedPercent(now) / 100.0;

    /// <summary>The sum of live Ruptures' support_rupture_bleeding_time_passed_+%_final values.</summary>
    public int TimePassedPercent(double now)
    {
        Stacks(now);
        int sum = 0;
        for (int i = 0; i < active.Count; i++) sum += active[i].TimePassedPercent;
        return sum;
    }

    /// <summary>Compatibility overload for callers without Rupture Support time-passed scaling: the original 25% per stack.</summary>
    public void Add(double now, int percent) => Add(now, percent, DefaultTimePassedPercent);

    /// <summary>Adds one Rupture, replacing the one that ends first when there are already four.</summary>
    public void Add(double now, int percent, int timePassedPercent)
    {
        Stacks(now);
        if (active.Count >= Maximum) active.RemoveAt(active.FindIndex(r => r.Until == active.Min(x => x.Until)));
        double duration = Seconds / expiryRate;
        if (Quantities.HasOverrides) duration = Quantities.OfDouble("monster_rupture_duration", duration, DurationInputs, [expiryRate]);
        active.Add(new(++nextId, now + duration, percent, Math.Max(0, timePassedPercent)));
    }

    public void Clear() => active.Clear();
}
