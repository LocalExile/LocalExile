namespace GameServer.Core.World;

/// <summary>
/// Lightweight bridge allowing <c>GameServer.Core</c> world math to evaluate opt-in <c>fx_quantities</c>
/// overrides wired by <c>GameServer.Gateway</c>, with a single volatile branch when retail defaults apply.
/// </summary>
public static class CoreQuantities
{
    public delegate decimal DecimalEvaluator(string id, decimal code, IReadOnlyList<string> names, ReadOnlySpan<decimal> values);
    public delegate double DoubleEvaluator(string id, double code, IReadOnlyList<string> names, ReadOnlySpan<double> values);

    static int _hasOverrides;
    static DecimalEvaluator? _decimal;
    static DoubleEvaluator? _double;

    public static bool HasOverrides => Volatile.Read(ref _hasOverrides) != 0;

    public static void Connect(DecimalEvaluator decimalEvaluator, DoubleEvaluator doubleEvaluator)
    {
        Volatile.Write(ref _decimal, decimalEvaluator);
        Volatile.Write(ref _double, doubleEvaluator);
    }

    public static void SetHasOverrides(bool value) => Volatile.Write(ref _hasOverrides, value ? 1 : 0);

    public static decimal Of(string id, decimal code, IReadOnlyList<string> names, ReadOnlySpan<decimal> values) =>
        Volatile.Read(ref _hasOverrides) != 0 && Volatile.Read(ref _decimal) is { } fn ? fn(id, code, names, values) : code;

    public static double OfDouble(string id, double code, IReadOnlyList<string> names, ReadOnlySpan<double> values) =>
        Volatile.Read(ref _hasOverrides) != 0 && Volatile.Read(ref _double) is { } fn ? fn(id, code, names, values) : code;
}
