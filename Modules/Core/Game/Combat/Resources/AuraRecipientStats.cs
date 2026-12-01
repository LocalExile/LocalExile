public static partial class Game
{
    /// <summary>Beneficial aura stats on a non-player recipient, at each caster's captured effect.</summary>
    public static Dictionary<uint, int> AuraRecipientStats(IEnumerable<AuraCatalog.Aura> candidates, SkillCatalog skills)
    {
        var auras = candidates.ToArray();
        var values = AuraCatalog.RawStats(auras, 0, skills, Stats).ToDictionary(p => p.Key, p => p.Value);
        WithTemporaryAuraStats(auras, 0, values);
        var bonus = WithTemporaryAuraBonus(auras, 0, AuraCatalog.Bonus(auras, 0, skills, Stats));
        void Add(uint key, decimal value)
        {
            if (value != 0) values[key] = ActorScale.Saturate((long)values.GetValueOrDefault(key) + (long)value);
        }
        Add(Stat.BaseFireDamageResistancePct, bonus.FireResistance);
        Add(Stat.BaseColdDamageResistancePct, bonus.ColdResistance);
        Add(Stat.BaseLightningDamageResistancePct, bonus.LightningResistance);
        Add(Stat.BaseMaximumFireDamageResistancePct, bonus.FireMaxResistance);
        Add(Stat.BaseMaximumColdDamageResistancePct, bonus.ColdMaxResistance);
        Add(Stat.BaseMaximumLightningDamageResistancePct, bonus.LightningMaxResistance);
        Add(Stat.AccuracyRating, bonus.Accuracy); Add(Stat.AttackSpeedPlusPct, bonus.AttackSpeedPct);
        Add(Stat.BaseMovementVelocityPlusPct, bonus.MovementVelocityPct);
        Add(Stat.BasePhysicalDamageReductionRating, bonus.Armour);
        Add(Stat.DeterminationAuraArmourPlusPctFinal, bonus.ArmourMorePct);
        Add(Stat.BaseEvasionRating, bonus.Evasion); Add(Stat.GraceAuraEvasionRatingPlusPctFinal, bonus.EvasionMorePct);
        return values;
    }
}
