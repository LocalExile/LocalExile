/// <summary>A paid skill's finite recovery, integrated once on the owner's pausable clock.</summary>
public sealed class TimedLifeRecovery
{
    public double Until { get; private set; }
    double started, last, rate, pending;
    public double Rate(double now) => now >= started && now < Until ? rate : 0;
    /// <summary>A recovery began, was cleared or was carried in (the stat steps that read it run again).</summary>
    public Action? Changed;
    public void Begin(double now, double seconds, double perSecond)
    {
        Integrate(now);
        started = last = now; Until = now + Math.Max(0, seconds); rate = Math.Max(0, perSecond);
        Changed?.Invoke();
    }
    static readonly string[] s_timedRecoveryIntegratedInputs = ["now", "until", "last_at", "rate"];

    void Integrate(double now)
    {
        double gain = Math.Max(0, Math.Min(now, Until) - last) * rate;
        if (Quantities.HasOverrides)
            gain = Quantities.OfDouble("timed_recovery_integrated", gain, s_timedRecoveryIntegratedInputs, [now, Until, last, rate]);
        pending += gain;
        last = Math.Max(now, last);
    }
    public double Take(double now)
    {
        Integrate(now); double result = pending; pending = 0; return result;
    }
    public void Clear()
    {
        bool had = Until != 0;
        Until = started = last = rate = pending = 0;
        if (had) Changed?.Invoke();
    }
    public readonly record struct Carried(double Remaining, double Rate, double Pending);
    public Carried Carry(double now) { Integrate(now); return new(Math.Max(0, Until - now), rate, pending); }
    public void Restore(Carried value, double now)
    { Clear(); Until = now + value.Remaining; started = last = now; rate = value.Rate; pending = value.Pending; Changed?.Invoke(); }
}
