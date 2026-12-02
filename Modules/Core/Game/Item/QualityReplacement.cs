using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

/// <summary>Harvest's quality-effect enchantments: "Quality does not increase Physical Damage / Defences" (handled by
/// the weapon and defence calculations) plus "1% increased Attack Speed per 8% Quality", "Grants +1 to Strength per 2%
/// Quality" and the like. The per-quality stats become their plain stats here, whole steps only (rounded down; quality
/// above 20% counts, a local rule). Weapon ones stay local to the weapon; the body armour ones and Area of Effect are
/// granted to the character (their descriptions say "Grants").</summary>
static class QualityReplacement
{
    // (per-quality stat, quality per step, target stat, target is local)
    static readonly (uint Source, int Step, uint Target, bool Local)[] Rules =
    [
        (Stat.LocalAttackSpeedPlusPctPer8PctQuality, 8, Stat.LocalAttackSpeedPlusPct, true),
        (Stat.LocalCriticalStrikeChancePlusPctPer4PctQuality, 4, Stat.LocalCriticalStrikeChancePlusPct, true),
        (Stat.LocalAccuracyRatingPlusPctPer2PctQuality, 2, Stat.LocalAccuracyRatingPlusPct, true),
        (Stat.LocalWeaponRangePlusPer10PctQuality, 10, Stat.LocalWeaponRangePlus, true),
        (Stat.LocalElementalDamagePlusPctPer2PctQuality, 2, Stat.LocalElementalDamagePlusPct, true),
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

    sealed record Answer(ItemModStats.DerivedValue[]? Values);

    // Items are immutable records: the answer is worked out once per item (performance.md, hot paths).
    static readonly RuleTable<Item, Answer> Answers = new();

    public static IReadOnlyList<ItemModStats.DerivedValue>? For(Item item, ModCatalog mods)
    {
        if (Answers.TryGetValue(item, out var known)) return known.Values;
        var answer = new Answer(Work(item, mods));
        Answers.AddOrUpdate(item, answer);
        return answer.Values;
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
                    int rule = Array.FindIndex(Rules, r => r.Source == id);
                    if (rule >= 0) (found ??= []).Add((rule, mod.Values[s]));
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
