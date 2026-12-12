/// <summary>Ward absorbs one hit, then restores in full after its delay. It never absorbs damage over time.
/// The 3.25 player-balance change set the base restoration delay to two seconds.</summary>
public sealed class WardState
{
    public uint Maximum { get; private set; }
    public uint Current => Broken ? 0 : Maximum;
    public bool Broken { get; private set; }
    public double RestoresAt { get; private set; } = double.PositiveInfinity;

    /// <summary>The maximum changed, or the ward broke or restored (the stat steps that read it run again).</summary>
    public Action? Changed;

    public void SetMaximum(uint maximum)
    {
        if (Maximum != maximum) { Maximum = maximum; Changed?.Invoke(); }
        if (maximum == 0) Restore();
    }

    public void Restore()
    {
        bool was = Broken;
        Broken = false; RestoresAt = double.PositiveInfinity;
        if (was) Changed?.Invoke();
    }
    public void RestoreCarried(bool broken, double remaining, double now)
    {
        Restore();
        if (Maximum > 0 && broken && remaining > 0) { Broken = true; RestoresAt = now + remaining; Changed?.Invoke(); }
    }

    static readonly string[] DelayInputs = ["override_ms", "recovery_increased"];
    static readonly string[] MaxWardInputs = ["flat", "increased", "equipment_ward", "equipment_increased", "more"];
    static readonly string[] BypassInputs = ["amount", "bypass_pct"];
    static readonly string[] AbsorbedInputs = ["maximum", "amount", "bypass"];

    public static double Delay(Func<uint, int> get)
    {
        int overrideMs = get(Stat.BaseWardDelayOverride);
        int recovery = get(Stat.WardDelayRecoveryPlusPct);
        double code = (overrideMs > 0 ? overrideMs / 1000.0 : 2) / Math.Max(.01, 1 + recovery / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ward_restoration_delay_seconds", code, DelayInputs, [overrideMs, recovery]);
    }

    public static uint Max(decimal flat, int increased) => Max(flat, increased, 0, 0);

    public static uint Max(decimal flat, int increased, decimal equipmentWard, int equipmentIncreased) =>
        Max(flat, increased, equipmentWard, equipmentIncreased, 0m);

    public static uint Max(decimal flat, int increased, decimal equipmentWard, int equipmentIncreased, decimal morePct)
    {
        long globalFactor = Math.Max(0L, 100L + increased);
        long equipmentFactor = Math.Max(0L, 100L + increased + equipmentIncreased);
        decimal ward = (Math.Max(0, flat + equipmentWard) * globalFactor
            + equipmentWard * (equipmentFactor - globalFactor)) / 100m;
        ward *= Math.Max(0m, (100m + morePct) / 100m);
        uint code = (uint)Math.Clamp(decimal.Truncate(ward), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (uint)Math.Clamp(Quantities.Of("maximum_ward", code, MaxWardInputs, [flat, increased, equipmentWard, equipmentIncreased, morePct]), 0, int.MaxValue);
    }

    public bool Advance(double now)
    {
        if (!Broken || now < RestoresAt) return false;
        Restore();
        return true;
    }

    public bool TryBreak(double now, Func<uint, int> get)
    {
        if (Current == 0 || get(Stat.WardDoesNotBreak) != 0) return false;
        Broken = true;
        RestoresAt = now + Delay(get);
        Changed?.Invoke();
        return true;
    }

    public int Damage(int amount, double now, Func<uint, int> get)
    {
        Advance(now);
        if (amount <= 0 || Broken || Maximum == 0) return Math.Max(0, amount);
        int bypassPct = get(Stat.BaseDamageBypassWardPct);
        int bypass = (int)((long)amount * Math.Clamp(bypassPct, 0, 100) / 100);
        if (Quantities.HasOverrides)
            bypass = (int)Math.Clamp(Quantities.Of("ward_bypass_damage", bypass, BypassInputs, [amount, bypassPct]), 0, amount);
        int absorbed = (int)Math.Min(Maximum, (uint)(amount - bypass));
        if (Quantities.HasOverrides)
            absorbed = (int)Math.Clamp(Quantities.Of("ward_absorbed_hit", absorbed, AbsorbedInputs, [Maximum, amount, bypass]),
                0, Math.Max(0, amount - bypass));
        if (absorbed > 0) TryBreak(now, get);
        return amount - absorbed;
    }
}
