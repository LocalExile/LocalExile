/// <summary>
/// Generic multiplicative loot modifier buckets separating independent sources so callers apply each bucket only to the
/// drop targets it governs:
/// - Player IIQ / IIR (diminishing returns): applies only to monster kills, never to chests, strongboxes, league reward
///   chests, map drops, or boss-guaranteed pools.
/// - Area IIQ / IIR (linear, from map explicits scaled by Atlas modifier effect, map quality, fragments, Atlas nodes,
///   scarabs, Eldritch Altars, Delirium fog): applies to monster kills, map drops, gold, cards, scarabs, strongboxes,
///   and ordinary chests; never to fixed-reward league chests.
/// - Party Quantity (per additional nearby living player; a mercenary is not a party member): armour, jewellery and
///   gems, currency and gold (+100%/player), and uniques each get their own factor (cards, weapons and the rest stay
///   at the solo rate); never applied to map drops or scarabs,
///   Cartographer's/Diviner's strongboxes, or fixed league chests.
/// - Monster IIQ / IIR (species, rarity, monster mods, league empowerment): applies to that monster's kills only.
/// - Over-level drop penalty: applies exclusively to currency and divination cards.
/// </summary>
public readonly record struct LootModifiers(
    int RawPlayerIiqPct,
    int RawPlayerIirPct,
    int SkillKillIiqPct,
    int SkillKillIirPct,
    int AreaIiqPct,
    int AreaIirPct,
    int MapDroppedMapsRarityPct,
    double PartyQuantityFactor,
    double MonsterIiqFactor,
    double MonsterIirFactor,
    double OverlevelPenalty,
    double PartyCurrencyFactor = 0,
    double PartyUniqueFactor = 0)
{
    public static LootModifiers Neutral { get; } = new(0, 0, 0, 0, 0, 0, 0, 1.0, 1.0, 1.0, 1.0);

    /// <summary>Player IIQ multiplier after PoE diminishing returns. On-kill skill IIQ (Item Quantity Support) adds to
    /// player gear IIQ before diminishing returns, matching retail PoE.</summary>
    public double PlayerQuantityFactor =>
        Math.Max(0.0, 1.0 + ItemDrops.EffectivePlayerIiq(RawPlayerIiqPct + Math.Max(0, SkillKillIiqPct)));

    /// <summary>Effective player IIR percentage after PoE diminishing returns. On-kill skill IIR (Item Rarity Support)
    /// adds to player gear IIR before diminishing returns, matching retail PoE.</summary>
    public double EffectivePlayerIirPct =>
        ItemDrops.EffectivePlayerIir(RawPlayerIirPct + Math.Max(0, SkillKillIirPct));

    /// <summary>Area IIQ multiplier (linear; no diminishing returns).</summary>
    public double AreaQuantityFactor => Math.Max(0.0, 100.0 + AreaIiqPct) / 100.0;

    /// <summary>Area IIR multiplier (linear; no diminishing returns).</summary>
    public double AreaRarityFactor => Math.Max(0.0, 100.0 + AreaIirPct) / 100.0;

    /// <summary>Safe party equipment/generic quantity multiplier (&gt;= 1.0).</summary>
    public double SafePartyFactor => double.IsFinite(PartyQuantityFactor) ? Math.Max(1.0, PartyQuantityFactor) : 1.0;

    /// <summary>Safe party Currency &amp; Gold quantity multiplier (&gt;= 1.0; defaults to <see cref="SafePartyFactor"/> when unset).</summary>
    public double SafePartyCurrencyFactor =>
        double.IsFinite(PartyCurrencyFactor) && PartyCurrencyFactor > 0 ? Math.Max(1.0, PartyCurrencyFactor) : SafePartyFactor;

    /// <summary>Safe party Unique-item multiplier (&gt;= 1.0; defaults to 1.0 when unset).</summary>
    public double SafePartyUniqueFactor =>
        double.IsFinite(PartyUniqueFactor) && PartyUniqueFactor > 0 ? Math.Max(1.0, PartyUniqueFactor) : 1.0;

    /// <summary>Total monster-kill item quantity multiplier (Player × Area × Monster; Party applied per drop rules).</summary>
    public double MonsterQuantityFactor =>
        PlayerQuantityFactor * AreaQuantityFactor * Math.Max(0.0, MonsterIiqFactor);

    /// <summary>Total monster-kill item quantity multiplier including generic party scaling.</summary>
    public double MonsterQuantityWithPartyFactor => MonsterQuantityFactor * SafePartyFactor;

    /// <summary>Total monster-kill increased item rarity percentage (Player × Area × Monster).</summary>
    public int MonsterIncreasedRarityPct
    {
        get
        {
            double factor = Math.Max(0.0, 100.0 + EffectivePlayerIirPct) / 100.0
                * AreaRarityFactor
                * Math.Max(0.0, MonsterIirFactor);
            return (int)Math.Round((factor - 1.0) * 100.0);
        }
    }

    /// <summary>Map-drop quantity multiplier: Area IIQ ONLY (never Player IIQ or Party IIQ).</summary>
    public double MapDropQuantityFactor => AreaQuantityFactor;

    /// <summary>Map-drop rarity percentage: Atlas map-drop rarity ONLY (never Player IIR).</summary>
    public int MapDropIncreasedRarityPct => MapDroppedMapsRarityPct;

    /// <summary>Container/strongbox quantity multiplier: Area IIQ × container's own IIQ (never Player IIQ).</summary>
    public double ContainerQuantityFactor(int containerIiqPct = 0) =>
        AreaQuantityFactor * Math.Max(0.0, 100.0 + containerIiqPct) / 100.0;

    /// <summary>Container/strongbox increased rarity percentage: Area IIR × container's own IIR (never Player IIR).</summary>
    public int ContainerIncreasedRarityPct(int containerIirPct = 0)
    {
        double factor = AreaRarityFactor * Math.Max(0.0, 100.0 + containerIirPct) / 100.0;
        return (int)Math.Round((factor - 1.0) * 100.0);
    }

    /// <summary>Effective over-level penalty multiplier (currency and divination cards only).</summary>
    public double CurrencyAndCardPenalty => double.IsFinite(OverlevelPenalty) ? Math.Clamp(OverlevelPenalty, 0.0, 1.0) : 1.0;
}

/// <summary>Category-specific true multiplicative drop multipliers (e.g. T17 More Currency/Scarabs, Maven Chisels,
/// Atlas Scarab notables, party currency/unique split) applied directly inside <see cref="ItemDrops.Roll"/>.</summary>
public readonly record struct DropCategoryMultipliers(
    double CurrencyMore = 1.0,
    double ScarabMore = 1.0,
    double CardMore = 1.0,
    double CardIncreased = 1.0,
    double ScarabRarityExponent = 1.0,
    double PartyCurrencyRatio = 1.0,
    double PartyUniqueMultiplier = 1.0,
    double ScarabQuantityRatio = 1.0,
    double PartyQuantityFactor = 1.0)
{
    public DropCategoryMultipliers() : this(1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0) { }
    public static DropCategoryMultipliers Neutral { get; } = new(1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);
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
