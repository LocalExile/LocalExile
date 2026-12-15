using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

/// <summary>Harvest's quality-effect enchantments: "Quality does not increase Physical Damage / Defences" (handled by
/// the weapon and defence calculations) plus "1% increased Attack Speed per 8% Quality", "Grants +1 to Strength per 2%
/// Quality" and the like. The per-quality stats become their plain stats here, whole steps only (rounded down; quality
/// above 20% counts, a local rule). The client's descriptions decide where each goes: the weapon's own attack speed,
/// critical strike chance and range ("has") stay local to it; what it "Grants" (accuracy, elemental damage, Area of
/// Effect, attributes, life, mana, resistances) goes to the character.</summary>
static class QualityReplacement
{
    // (per-quality stat, quality per step, target stat, target is local)
    static readonly (uint Source, int Step, uint Target, bool Local)[] Rules =
    [
        (Stat.LocalAttackSpeedPlusPctPer8PctQuality, 8, Stat.LocalAttackSpeedPlusPct, true),
        (Stat.LocalCriticalStrikeChancePlusPctPer4PctQuality, 4, Stat.LocalCriticalStrikeChancePlusPct, true),
        (Stat.LocalWeaponRangePlusPer10PctQuality, 10, Stat.LocalWeaponRangePlus, true),
        (Stat.LocalAccuracyRatingPlusPctPer2PctQuality, 2, Stat.AccuracyRatingPlusPct, false),
        (Stat.LocalElementalDamagePlusPctPer2PctQuality, 2, Stat.ElementalDamagePlusPct, false),
        (Stat.LocalAreaOfEffectPlusPctPer4PctQuality, 4, Stat.BaseSkillAreaOfEffectPlusPct, false),
        (Stat.LocalMaximumLifePer2PctQuality, 2, Stat.BaseMaximumLife, false),
        (Stat.LocalMaximumManaPer2PctQuality, 2, Stat.BaseMaximumMana, false),
        (Stat.LocalStrengthPer2PctQuality, 2, Stat.AdditionalStrength, false),
        (Stat.LocalDexterityPer2PctQuality, 2, Stat.AdditionalDexterity, false),
        (Stat.LocalIntelligencePer2PctQuality, 2, Stat.AdditionalIntelligence, false),
        (Stat.LocalFireResistancePctPer2PctQuality, 2, Stat.BaseFireDamageResistancePct, false),
        (Stat.LocalColdResistancePctPer2PctQuality, 2, Stat.BaseColdDamageResistancePct, false),
        (Stat.LocalLightningResistancePctPer2PctQuality, 2, Stat.BaseLightningDamageResistancePct, false),
    ];

    // The answer is a pure function of the item (an immutable record), the mod catalog and the extra mods the item
    // carries (GameEvents.ItemExtraMods): remembered for exactly those inputs, as WornItemSums does (performance.md).
    sealed record Answer(ModCatalog Mods, long ExtraModsRevision, ItemModStats.DerivedValue[]? Values);
    static readonly RuleTable<Item, Answer> Answers = new();

    public static ItemModStats.DerivedValue[]? For(Item item, ModCatalog mods)
    {
        long extraRevision = GameEvents.ItemExtraMods.Revision;
        if (Answers.TryGetValue(item, out var known) && ReferenceEquals(known.Mods, mods)
            && known.ExtraModsRevision == extraRevision)
            return known.Values;
        var values = AbyssSocketBonuses.Apply(item, mods, Work(item, mods));
        Answers.AddOrUpdate(item, new(mods, extraRevision, values));
        return values;
    }

    static ItemModStats.DerivedValue[]? Work(Item item, ModCatalog mods)
    {
        long quality = item.Quality;
        List<(int Rule, long Value)>? found = null;
        foreach (var mod in ItemModStats.AllMods(item))
            if (mods.ByHash(mod.Hash) is { } row)
                for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                {
                    uint id = row.Stats[s].Id;
                    if (id == Stat.LocalItemQualityPlus) { quality += mod.Values[s]; continue; }
                    for (int rule = 0; rule < Rules.Length; rule++)
                        if (Rules[rule].Source == id) { (found ??= []).Add((rule, mod.Values[s])); break; }
                }
        if (found is null || quality <= 0) return null;
        var values = new ItemModStats.DerivedValue[found.Count];
        for (int i = 0; i < found.Count; i++)
        {
            var (rule, value) = found[i];
            long total = value * (quality / Rules[rule].Step);
            values[i] = new(Rules[rule].Target, (int)Math.Clamp(total, int.MinValue, int.MaxValue), Rules[rule].Local);
        }
        return values;
    }
}
