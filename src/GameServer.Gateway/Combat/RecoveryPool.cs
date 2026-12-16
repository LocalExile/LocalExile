/// <summary>Continuous recovery in whole resource points, preserving the fraction between updates.</summary>
public static class RecoveryPool
{
    static readonly string[] ClampedTargetInputs = ["current", "whole", "minimum", "maximum"];

    // Percentage multipliers and split ticks can leave a whole point just below the integer boundary.
    // Only snap upwards, so tiny positive amounts continue to accumulate across frames.
    public static double SnapWholePoint(double amount)
    {
        if (!(amount > 0) || !double.IsFinite(amount)) return amount;
        double next = Math.Ceiling(amount);
        return next - amount <= 1e-9 ? next : amount;
    }

    public static uint Advance(uint current, uint maximum, double amount, ref double carry, uint minimum = 0)
    {
        // Life regeneration and flasks never resurrect. Mana can recover from zero.
        if (current == 0 && minimum > 0) { carry = 0; return 0; }
        minimum = Math.Min(minimum, maximum);
        double change = carry + amount;
        if (change > 0) change = SnapWholePoint(change);
        double whole = Math.Truncate(change);
        carry = change - whole;
        double target = current + whole;
        uint after = (uint)Math.Clamp(target, minimum, maximum);
        if (Quantities.HasOverrides)
            after = (uint)Math.Clamp(Quantities.OfDouble("recovery_pool_clamped_target", after, ClampedTargetInputs, [current, whole, minimum, maximum]), minimum, maximum);
        // Recovery beyond a full pool (or RF below its nonlethal floor) cannot be banked for a later hit.
        if (after != target || (after == maximum && carry > 0) || (after == minimum && carry < 0)) carry = 0;
        return after;
    }
}
