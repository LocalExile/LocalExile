/// <summary>Modern Arcane Might grants. Consumes resolved spell INC/RED; does not produce spell modifiers.</summary>
public static class ArcaneMight
{
    public const uint Basic = Stat.AdditiveSpellDamageModifiersApplyToAttackDamage;
    public const uint Ratio = Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue;
    public const uint Fixed150 = Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue;
    public const uint Wand = Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValueWhileWieldingWand;
    public const uint Retaliation = Stat.AdditiveSpellDamageModifiersApplyToRetaliationAttackDamageAtPctValue;
    public const uint Skill = Stat.ActiveSkillAdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue;

    public static Func<int, int, int, int, int, bool, int, bool, int, int>? RatioPercentFormula;
    public static Func<int, int, double, bool, bool, double, double>? IncreaseFormula;

    public static int ComputeRatioPercent(int basic, int fixed150, int ratio, int skill, int wand, bool wieldingWand, int retal, bool retaliation)
    {
        int r = Math.Max(basic != 0 ? 100 : 0, fixed150 != 0 ? 150 : 0);
        r = Math.Max(r, Math.Max(ratio, skill));
        if (wieldingWand) r = Math.Max(r, wand);
        if (retaliation) r = Math.Max(r, retal);
        return RatioPercentFormula is { } f ? f(basic, fixed150, ratio, skill, wand, wieldingWand, retal, retaliation, r) : r;
    }

    public static double ComputeIncrease(int ratio, int spellInc, double strBonus, bool includeIronWill, bool strongCasting)
    {
        double code = ratio == 0 ? 0 : (spellInc + (includeIronWill && strongCasting ? strBonus : 0)) * (ratio / 100.0);
        return IncreaseFormula is { } f ? f(ratio, spellInc, strBonus, includeIronWill, strongCasting, code) : code;
    }

    public static int RatioPercent(Func<uint, int> get, bool wieldingWand = false, bool retaliation = false) =>
        ComputeRatioPercent(get(Basic), get(Fixed150), get(Ratio), get(Skill), get(Wand), wieldingWand, get(Retaliation), retaliation);

    public static double Increase(Func<uint, int> get, bool wieldingWand = false, bool retaliation = false) =>
        Increase(get, wieldingWand, retaliation, includeIronWill: true);

    public static double Increase(Func<uint, int> get, bool wieldingWand, bool retaliation, bool includeIronWill)
    {
        int ratio = RatioPercent(get, wieldingWand, retaliation);
        if (ratio == 0) return 0;
        bool strongCasting = includeIronWill && get(Stat.StrongCasting) != 0;
        double strBonus = strongCasting ? DamageStats.StrengthDamageBonus(get) : 0;
        return ComputeIncrease(ratio, get(Stat.SpellDamagePlusPct), strBonus, includeIronWill, strongCasting);
    }

    public static double Increase(IReadOnlyDictionary<uint, int>? stats, bool wieldingWand = false, bool retaliation = false) =>
        Increase(stats, wieldingWand, retaliation, includeIronWill: true);

    public static double Increase(IReadOnlyDictionary<uint, int>? stats, bool wieldingWand, bool retaliation, bool includeIronWill) =>
        Increase(name => stats?.GetValueOrDefault(name) ?? 0, wieldingWand, retaliation, includeIronWill);

    public static bool IsGrant(uint key) => key is Stat.AdditiveSpellDamageModifiersApplyToAttackDamage
        or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue
        or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValueWhileWieldingWand or Stat.AdditiveSpellDamageModifiersApplyToRetaliationAttackDamageAtPctValue
        or Stat.ActiveSkillAdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue;

    // Only independent grants use this merge. A skill's own base + quality still adds in EffectStats.
    public static int Combine(uint key, int a, int b) => key switch
    {
        Stat.AdditiveSpellDamageModifiersApplyToAttackDamage or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue
            => a != 0 || b != 0 ? 1 : 0,
        _ => IsGrant(key) ? Math.Max(a, b) : ActorScale.Add(key, a, b),
    };
}
