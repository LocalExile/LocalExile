/// <summary>Category-specific true multiplicative drop multipliers applied directly inside <see cref="ItemDrops.Roll"/>.
/// <see cref="PartyScaled"/> decides which drops the party quantity bonus covers (null: every drop); the others are
/// kept at the solo rate.</summary>
public readonly record struct DropCategoryMultipliers(
    double CurrencyMore = 1.0,
    double ScarabMore = 1.0,
    double CardMore = 1.0,
    double CardIncreased = 1.0,
    double ScarabRarityExponent = 1.0,
    double PartyCurrencyRatio = 1.0,
    double PartyUniqueMultiplier = 1.0,
    double ScarabQuantityRatio = 1.0,
    double PartyQuantityFactor = 1.0,
    Func<ItemDrops.Drop, bool>? PartyScaled = null)
{
    /// <summary>Optional stack size by map tier and relative published weight for single scarab rolls.</summary>
    public Func<int, double, int>? ScarabStackSize { get; init; }

    public DropCategoryMultipliers() : this(1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, null) { }
    public static DropCategoryMultipliers Neutral { get; } = new(1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, null);
}

/// <summary>Retail Path of Exile Map Drop Equity accumulator: each tier is worth 3^(tier - 1) equity. When a dropped
/// map rolls below the Atlas minimum tier (e.g. T1–T15 in a 4-Voidstone quadrant), its equity is banked until it
/// reaches a target tier's threshold, guaranteeing sustain without discarding lower rolls.</summary>
public sealed class MapDropEquity
{
    double _banked;
    readonly Lock _gate = new();

    public static double ValueOfTier(int tier) => Math.Pow(3.0, Math.Clamp(tier, 1, 16) - 1);

    public double Banked
    {
        get { lock (_gate) return _banked; }
    }

    /// <summary>Deposits <paramref name="droppedTier"/> equity and returns true (consuming <paramref name="targetTier"/>
    /// equity) if the accumulated pool is now enough to promote the drop to <paramref name="targetTier"/>.</summary>
    public bool TryDepositAndPromote(int droppedTier, int targetTier)
    {
        double add = ValueOfTier(droppedTier);
        double needed = ValueOfTier(targetTier);
        lock (_gate)
        {
            _banked += add;
            if (_banked >= needed)
            {
                _banked -= needed;
                return true;
            }
            return false;
        }
    }
}
