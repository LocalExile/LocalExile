/// <summary>A time-limited damage taken multiplier integrated over a continuous damage source's own interval.</summary>
public readonly record struct DamageTakenWindow(double Start, double End, double Multiplier)
{
    public static Func<double, double, double, double, double, double, double>? SecondsFormula;
    public static Func<double, double, double, double, double, double, double, double, double>? MovingSecondsFormula;

    public static double ComputeSeconds(double from, double until, double start, double end, double multiplier)
    {
        double code = Math.Max(0, until - from)
            + (multiplier - 1) * Math.Max(0, Math.Min(until, end) - Math.Max(from, start));
        return SecondsFormula is { } f ? f(from, until, start, end, multiplier, code) : code;
    }

    public static double ComputeMovingSeconds(double from, double until, double start, double end,
        double multiplier, double moved, double movedOverlap)
    {
        double code = until <= from ? 0
            : end > start && moved > 0 && multiplier != 1
                ? Math.Max(0, moved + (multiplier - 1) * Math.Clamp(movedOverlap, 0, Math.Min(moved, end - start)))
                : moved;
        return MovingSecondsFormula is { } f ? f(from, until, start, end, multiplier, moved, movedOverlap, code) : code;
    }

    public double Seconds(double from, double until) => ComputeSeconds(from, until, Start, End, Multiplier);

    public double MovingSeconds(double from, double until, Func<double, double, double> moving)
    {
        if (until <= from) return 0;
        double moved = Math.Clamp(moving(from, until), 0, until - from);
        double start = Math.Max(from, Start), end = Math.Min(until, End);
        double overlap = end > start && moved > 0 && Multiplier != 1 ? moving(start, end) : 0;
        return ComputeMovingSeconds(from, until, start, end, Multiplier, moved, overlap);
    }
}
