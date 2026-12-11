using GameServer.Core.Protocol.Instance;

/// <summary>
/// Zero-allocation item-local explicit modifier magnitude scaling by modifier tag for the 11 tagged explicit-mod
/// effect stats verified against <c>ModEffectStats.dat</c> and <c>Tags.dat</c>.
/// <para>
/// Heist tempering/tailoring enchantments (<see cref="ModSection.Enchant"/>) carrying the 8
/// <c>heist_enchantment_*_mod_effect_+%</c> stats are already handled by <c>HeistModifierMagnitudes</c> when
/// <c>GameLogic</c> is loaded; to avoid double-counting them, those 8 stats are collected here only from non-enchant
/// sections (e.g. non-enchant item mods or <c>GameEvents.ItemExtraMods</c>) unless <c>includeHeistEnchants</c> is set.
/// The 3 <c>local_explicit_*_mod_effect_+%</c> stats are collected from every section.
/// </para>
/// </summary>
public static class ExplicitModTagScaling
{
    public struct TaggedExplicitModEffects
    {
        public long Attribute;
        public long CasterDamage;
        public long Critical;
        public long Defence;
        public long Life;
        public long Mana;
        public long Resistance;
        public long Speed;
        public long ElementalDamage;
        public long Minion;
        public long PhysicalAndChaosDamage;

        public readonly bool Any =>
            Attribute != 0 || CasterDamage != 0 || Critical != 0 || Defence != 0
            || Life != 0 || Mana != 0 || Resistance != 0 || Speed != 0
            || ElementalDamage != 0 || Minion != 0 || PhysicalAndChaosDamage != 0;
    }

    public static bool IsTaggedExplicitEffectStat(uint id) => id is
        Stat.HeistEnchantmentAttributeModEffectPlusPct
        or Stat.HeistEnchantmentCasterdamageModEffectPlusPct
        or Stat.HeistEnchantmentCriticalModEffectPlusPct
        or Stat.HeistEnchantmentDefenceModEffectPlusPct
        or Stat.HeistEnchantmentLifeModEffectPlusPct
        or Stat.HeistEnchantmentManaModEffectPlusPct
        or Stat.HeistEnchantmentResistanceModEffectPlusPct
        or Stat.HeistEnchantmentSpeedModEffectPlusPct
        or Stat.LocalExplicitElementalDamageModEffectPlusPct
        or Stat.LocalExplicitMinionModEffectPlusPct
        or Stat.LocalExplicitPhysicalAndChaosDamageModEffectPlusPct;

    public static void Accumulate(ref TaggedExplicitModEffects effects, ModSection section, uint statId, int value,
        bool includeHeistEnchants = false)
    {
        if (value == 0) return;
        bool allowHeist = includeHeistEnchants || section != ModSection.Enchant;
        switch (statId)
        {
            case Stat.HeistEnchantmentAttributeModEffectPlusPct: if (allowHeist) effects.Attribute += value; break;
            case Stat.HeistEnchantmentCasterdamageModEffectPlusPct: if (allowHeist) effects.CasterDamage += value; break;
            case Stat.HeistEnchantmentCriticalModEffectPlusPct: if (allowHeist) effects.Critical += value; break;
            case Stat.HeistEnchantmentDefenceModEffectPlusPct: if (allowHeist) effects.Defence += value; break;
            case Stat.HeistEnchantmentLifeModEffectPlusPct: if (allowHeist) effects.Life += value; break;
            case Stat.HeistEnchantmentManaModEffectPlusPct: if (allowHeist) effects.Mana += value; break;
            case Stat.HeistEnchantmentResistanceModEffectPlusPct: if (allowHeist) effects.Resistance += value; break;
            case Stat.HeistEnchantmentSpeedModEffectPlusPct: if (allowHeist) effects.Speed += value; break;
            case Stat.LocalExplicitElementalDamageModEffectPlusPct: effects.ElementalDamage += value; break;
            case Stat.LocalExplicitMinionModEffectPlusPct: effects.Minion += value; break;
            case Stat.LocalExplicitPhysicalAndChaosDamageModEffectPlusPct: effects.PhysicalAndChaosDamage += value; break;
        }
    }

    public static long BonusPercentFor(ModCatalog.Mod row, in TaggedExplicitModEffects effects)
    {
        if (!effects.Any || row.Unscalable || row.GrantedEffects != 0) return 0;
        var tags = row.Tags;
        if (tags.Count == 0) return 0;

        long bonus = 0;
        if (effects.Attribute != 0 && tags.Contains("attribute")) bonus += effects.Attribute;
        if (effects.CasterDamage != 0 && tags.Contains("caster_damage")) bonus += effects.CasterDamage;
        if (effects.Critical != 0 && tags.Contains("critical")) bonus += effects.Critical;
        if (effects.Defence != 0 && tags.Contains("defences")) bonus += effects.Defence;
        if (effects.Life != 0 && tags.Contains("life")) bonus += effects.Life;
        if (effects.Mana != 0 && tags.Contains("mana")) bonus += effects.Mana;
        if (effects.Resistance != 0 && tags.Contains("resistance")) bonus += effects.Resistance;
        if (effects.Speed != 0 && tags.Contains("speed")) bonus += effects.Speed;
        if (effects.ElementalDamage != 0 && tags.Contains("elemental_damage")) bonus += effects.ElementalDamage;
        if (effects.Minion != 0 && tags.Contains("minion")) bonus += effects.Minion;
        if (effects.PhysicalAndChaosDamage != 0 && (tags.Contains("physical_damage") || tags.Contains("chaos_damage")))
            bonus += effects.PhysicalAndChaosDamage;
        return bonus;
    }
}
