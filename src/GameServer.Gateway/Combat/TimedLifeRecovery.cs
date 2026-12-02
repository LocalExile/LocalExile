/// <summary>A paid skill's finite recovery, integrated once on the owner's pausable clock.</summary>
public sealed class TimedLifeRecovery
{
    public double Until { get; private set; }
    double last, rate, pending;
    public double Rate(double now) => now < Until ? rate : 0;
    /// <summary>A recovery began, was cleared or was carried in (the stat steps that read it run again).</summary>
    public Action? Changed;
    public void Begin(double now, double seconds, double perSecond)
    {
        Integrate(now);
        last = now; Until = now + Math.Max(0, seconds); rate = Math.Max(0, perSecond);
        Changed?.Invoke();
    }
    public static Func<double, double, double, double, double, double>? IntegratedFormula;

    public static double ComputeIntegrated(double now, double until, double lastAt, double ratePerSec)
    {
        double code = Math.Max(0, Math.Min(now, until) - lastAt) * ratePerSec;
        return IntegratedFormula is { } f ? f(now, until, lastAt, ratePerSec, code) : code;
    }

    void Integrate(double now)
    {
        pending += ComputeIntegrated(now, Until, last, rate);
        last = Math.Max(now, last);
    }
    public double Take(double now)
    {
        Integrate(now); double result = pending; pending = 0; return result;
    }
    public void Clear()
    {
        bool had = Until != 0;
        Until = last = rate = pending = 0;
        if (had) Changed?.Invoke();
    }
    public readonly record struct Carried(double Remaining, double Rate, double Pending);
    public Carried Carry(double now) { Integrate(now); return new(Math.Max(0, Until - now), rate, pending); }
    public void Restore(Carried value, double now)
    { Clear(); Until = now + value.Remaining; last = now; rate = value.Rate; pending = value.Pending; Changed?.Invoke(); }
}
