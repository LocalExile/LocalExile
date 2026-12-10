/// <summary>A time-limited damage taken multiplier integrated over a continuous damage source's own interval.</summary>
public readonly record struct DamageTakenWindow(double Start, double End, double Multiplier)
{
    static readonly string[] s_damageTakenWindowSecondsInputs = ["from_t", "until", "start_t", "end_t", "mult"];
    static readonly string[] s_damageTakenWindowMovingSecondsInputs = ["from_t", "until", "start_t", "end_t", "mult", "moved", "moved_overlap"];

    public double Seconds(double from, double until)
    {
        double code = Math.Max(0, until - from) + (Multiplier - 1) * Math.Max(0, Math.Min(until, End) - Math.Max(from, Start));
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("damage_taken_window_seconds", code, s_damageTakenWindowSecondsInputs, [from, until, Start, End, Multiplier]);
    }

    public double MovingSeconds(double from, double until, Func<double, double, double> moving)
    {
        if (until <= from) return 0;
        double moved = Math.Clamp(moving(from, until), 0, until - from);
        double start = Math.Max(from, Start), end = Math.Min(until, End);
        double overlapMoved = end > start && moved > 0 && Multiplier != 1 ? moving(start, end) : 0;
        double code = end > start && moved > 0 && Multiplier != 1
            ? Math.Max(0, moved + (Multiplier - 1) * Math.Clamp(overlapMoved, 0, Math.Min(moved, end - start)))
            : moved;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("damage_taken_window_moving_seconds", code, s_damageTakenWindowMovingSecondsInputs,
                [from, until, start, end, Multiplier, moved, overlapMoved]);
    }
}
