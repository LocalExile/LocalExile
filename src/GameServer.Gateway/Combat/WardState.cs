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

    public static Func<int, int, double, double>? DelayFormula;
    public static Func<decimal, int, decimal, int, decimal, uint, uint>? MaxFormula;
    public static Func<int, int, int, int>? BypassFormula;
    public static Func<uint, int, int, int, int>? AbsorbedFormula;

    public static int ComputeAbsorbed(uint maximum, int amount, int bypass)
    {
        int code = (int)Math.Min(maximum, (uint)Math.Max(0, amount - bypass));
        return AbsorbedFormula is { } f ? f(maximum, amount, bypass, code) : code;
    }

    public static double Delay(Func<uint, int> get)
    {
        int overrideMs = get(Stat.BaseWardDelayOverride);
        int recoveryInc = get(Stat.WardDelayRecoveryPlusPct);
        double code = (overrideMs is > 0 ? overrideMs / 1000.0 : 2)
            / Math.Max(.01, 1 + recoveryInc / 100.0);
        return DelayFormula is { } f ? f(overrideMs, recoveryInc, code) : code;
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
        return MaxFormula is { } f ? f(flat, increased, equipmentWard, equipmentIncreased, morePct, code) : code;
    }

    public bool Advance(double now)
    {
        if (!Broken || now < RestoresAt) return false;
        Restore();
        return true;
    }

    public int Damage(int amount, double now, Func<uint, int> get)
    {
        Advance(now);
        if (amount <= 0 || Broken || Maximum == 0) return Math.Max(0, amount);
        int bypassPct = get(Stat.BaseDamageBypassWardPct);
        int bypassCode = (int)((long)amount * Math.Clamp(bypassPct, 0, 100) / 100);
        int bypass = BypassFormula is { } f ? f(amount, bypassPct, bypassCode) : bypassCode;
        int absorbed = ComputeAbsorbed(Maximum, amount, bypass);
        if (absorbed > 0 && get(Stat.WardDoesNotBreak) == 0)
        {
            Broken = true;
            RestoresAt = now + Delay(get);
            Changed?.Invoke();
        }
        return amount - absorbed;
    }
}
