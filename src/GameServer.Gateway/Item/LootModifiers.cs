/// <summary>
/// Generic multiplicative loot modifier buckets separating independent sources so callers apply each bucket only to the
/// drop targets it governs:
/// - Player IIQ / IIR (diminishing returns): applies only to monster kills, never to chests, strongboxes, league reward
///   chests, map drops, or boss-guaranteed pools.
/// - Area IIQ / IIR (linear, from map explicits scaled by Atlas modifier effect, map quality, fragments, Atlas nodes,
///   scarabs): applies to monster kills, map drops, gold, cards, scarabs, strongboxes, and ordinary chests; never to
///   fixed-reward league chests.
/// - Party Quantity (multiplicative per additional player): applies to eligible monster drops (currency, gold, gems,
///   equipment, uniques), never to map drops or excluded containers.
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
    double OverlevelPenalty)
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

    /// <summary>Safe party quantity multiplier (&gt;= 1.0).</summary>
    public double SafePartyFactor => double.IsFinite(PartyQuantityFactor) ? Math.Max(1.0, PartyQuantityFactor) : 1.0;

    /// <summary>Total monster-kill item quantity multiplier (Player × Area × Monster; Party applied per drop rules).</summary>
    public double MonsterQuantityFactor =>
        PlayerQuantityFactor * AreaQuantityFactor * Math.Max(0.0, MonsterIiqFactor);

    /// <summary>Total monster-kill item quantity multiplier including party scaling.</summary>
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
