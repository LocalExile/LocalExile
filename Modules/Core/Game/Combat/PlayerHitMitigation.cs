using GameServer.Core.World;


/// <summary>Incoming player hits only, after resistance and per-type rounding, before Fortification and Energy Shield.
/// Callers retain immunity, suppression and block ordering. DoT uses resistance directly and never enters this pass.</summary>
public static class PlayerHitMitigation
{
    public const uint ArmourAppliesToChaos = Stat.BaseArmourAppliesToChaosDamage;

    public static long BlockLuck(Func<uint, int> get, bool spell, bool blockedRecently) =>
        (long)get(Stat.BaseBlockLuck)
        + get(spell ? Stat.SpellBlockLuck : Stat.AttackBlockLuck)
        + get(spell ? Stat.BaseSpellBlockLuck : Stat.BaseAttackBlockLuck)
        + (blockedRecently && get(Stat.SpellAndAttackBlockChanceIsLuckyIfBlockedRecently) != 0 ? 1 : 0);

    public const uint ArmourPercentToElemental = Stat.ArmourPctAppliesToFireColdLightningDamage,
        ArmourPercentToChaos = Stat.BaseArmourPctAppliesToChaosDamage;

    static readonly string[] ShareInputs = ["raw_pct"],
        DoubledArmourInputs = ["armour", "imbalanced"],
        ScaledArmourInputs = ["armour", "share"],
        CappedPdrInputs = ["cap", "from_armour", "extra_reduction"];

    /// <summary>The share of armour that applies to a hit's damage of this type, 0-100 (PoB CalcDefence
    /// percentOfArmourApplies, its BASE sum capped at 100): all of it to physical, and to chaos with
    /// base_armour_applies_to_chaos_damage; else "X% of Armour applies to Fire, Cold and Lightning / Chaos Damage from
    /// Hits" (Kahuturoa's Leadership).</summary>
    public static int ArmourPercent(CharacterStats.Pools pools, DamageType type, Func<uint, int> get)
        => ArmourPercent(pools, type, get, false);

    public static int ArmourPercent(CharacterStats.Pools pools, DamageType type, Func<uint, int> get, bool blockedRecently)
        => ArmourPercent(type, get, pools.ArmourAppliesToChaosDamage, blockedRecently);

    public static int ArmourPercent(DamageType type, Func<uint, int> get, bool chaos)
        => ArmourPercent(type, get, chaos, false);

    public static int ArmourPercent(DamageType type, Func<uint, int> get, bool chaos, bool blockedRecently)
    {
        int raw = type switch
        {
            DamageType.Physical => get(Stat.KeystonePrismaticBulwark) == 0 && get(Stat.NoPhysicalDamageReduction) == 0 ? 100 : 0,
            DamageType.Chaos => chaos ? 100 : get(ArmourPercentToChaos),
            DamageType.Lightning when get(Stat.BaseArmourAppliesToLightningDamage) != 0 => 100,
            _ when DamageTypes.IsElemental(type) => get(Stat.KeystonePrismaticBulwark) != 0 ? 100 : get(ArmourPercentToElemental),
            _ => 0,
        };
        if (blockedRecently && DamageTypes.IsElemental(type))
            raw = ActorScale.Saturate((long)raw + get(Stat.ArmourPctAppliesToFireColdLightningDamageIfHaveBlockedRecently));
        int code = Math.Clamp(raw, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("player_hit_armour_share_applies", code, ShareInputs, [raw]), 0, 100);
    }

    /// <summary>Reuse the ordinary armour model for non-physical hits that armour applies to (<paramref name="armourPercent"/>,
    /// <see cref="ArmourPercent"/>; without it, chaos with the 100% flag). Its denominator reads post-resistance damage (PoB
    /// CalcDefence 16de4b82, applyDmgTakenConversion) and its rating is that share of armour; it adds to the elemental
    /// damage reduction under the shared cap; additional physical reduction stays physical. A per-hit armour decision
    /// overrides only this calculation and never writes the permanent pools.</summary>
    public static int AfterResistance(CharacterStats.Pools pools, DamageType type, int damage,
        int physicalReduction = 0, int elementalReduction = 0, int? effectiveArmour = null, int? armourPercent = null,
        bool imbalancedGuard = false) =>
        AfterResistance(pools, type, damage, physicalReduction, elementalReduction, effectiveArmour, armourPercent,
            imbalancedGuard, overwhelm: 0);

    internal static int AfterResistance(CharacterStats.Pools pools, DamageType type, int damage,
        int physicalReduction, int elementalReduction, int? effectiveArmour, int? armourPercent,
        bool imbalancedGuard, int overwhelm)
    {
        int share = armourPercent ?? (type == DamageType.Physical || type == DamageType.Chaos && pools.ArmourAppliesToChaosDamage ? 100 : 0);
        return AfterResistance(type, damage, physicalReduction, elementalReduction, effectiveArmour ?? pools.Armour, share, imbalancedGuard, overwhelm);
    }

    public static int AfterResistance(DamageType type, int damage, int physicalReduction, int elementalReduction,
        int rating, int share, bool imbalancedGuard, int overwhelm)
    {
        int armour = rating;
        int cap = imbalancedGuard ? 50 : DamageModel.DamageReductionCap;
        if (imbalancedGuard) armour = ActorScale.Saturate(2L * armour);
        if (Quantities.HasOverrides)
            armour = (int)Math.Clamp(Quantities.Of("player_hit_armour_imbalanced_doubled", armour, DoubledArmourInputs,
                [rating, imbalancedGuard ? 1 : 0]), int.MinValue, int.MaxValue);
        int scaledArmour = (int)((long)armour * share / 100);
        if (Quantities.HasOverrides && share > 0)
            scaledArmour = (int)Math.Clamp(Quantities.Of("player_hit_armour_scaled_rating", scaledArmour, ScaledArmourInputs, [armour, share]), int.MinValue, int.MaxValue);
        int fromArmour = share > 0 ? DamageModel.ArmourReduction(scaledArmour, damage) : 0;
        int extra = type == DamageType.Physical ? physicalReduction
            : DamageTypes.IsElemental(type) ? elementalReduction : 0;
        if (type != DamageType.Physical && !DamageTypes.IsElemental(type))
            return share > 0 ? DamageModel.Reduce(damage, Math.Min(cap, fromArmour)) : damage;
        int capped = (int)Math.Min(cap, (long)fromArmour + extra);
        if (Quantities.HasOverrides)
            capped = (int)Math.Clamp(Quantities.Of("player_hit_mitigation_capped_pct", capped, CappedPdrInputs, [cap, fromArmour, extra]), int.MinValue, cap);
        // Overwhelm applies to a positive total reduction for this physical hit, including armour; a negative
        // additional physical damage reduction stays negative so it still increases the hit taken.
        if (type == DamageType.Physical && overwhelm > 0 && capped > 0)
            capped = (int)Math.Max(0L, (long)capped - overwhelm);
        if (type == DamageType.Physical && capped < 0)
        {
            // Negative additional physical damage reduction increases the physical hit taken (no lower cap in the game).
            long increased = Math.Max(0L, (long)damage * (100L - capped) / 100L);
            return (int)Math.Min(int.MaxValue, increased);
        }
        return DamageModel.Reduce(damage, capped);
    }
}
