/// <summary>Continuous recovery in whole resource points, preserving the fraction between updates.</summary>
public static class RecoveryPool
{
    public static Func<uint, double, uint, uint, uint, uint>? ClampedTargetFormula;

    public static uint ComputeClampedTarget(uint current, double whole, uint minimum, uint maximum)
    {
        uint effMin = Math.Min(minimum, maximum);
        uint code = (uint)Math.Clamp(current + whole, effMin, maximum);
        return ClampedTargetFormula is { } f ? f(current, whole, minimum, maximum, code) : code;
    }

    public static uint Advance(uint current, uint maximum, double amount, ref double carry, uint minimum = 0)
    {
        // Life regeneration and flasks never resurrect. Mana can recover from zero.
        if (current == 0 && minimum > 0) { carry = 0; return 0; }
        minimum = Math.Min(minimum, maximum);
        double change = carry + amount;
        double whole = Math.Truncate(change);
        carry = change - whole;
        double target = current + whole;
        uint after = ComputeClampedTarget(current, whole, minimum, maximum);
        // Recovery beyond a full pool (or RF below its nonlethal floor) cannot be banked for a later hit.
        if (after != target || (after == maximum && carry > 0) || (after == minimum && carry < 0)) carry = 0;
        return after;
    }
}
