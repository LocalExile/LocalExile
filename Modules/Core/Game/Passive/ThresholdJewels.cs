using GameServer.Core.Protocol.Instance;


/// <summary>
/// The server side of the threshold jewels. Each threshold mod names the attribute mask and the required total
/// (<c>local_unique_jewel_..._with_40_dex_in_radius</c>), and the stat to grant. Path of Building's
/// <c>getThreshold</c> sums the attributes of every ordinary passive in radius, allocated or not, and adds the
/// effect once the total reaches the threshold; the client applies the same local mods itself.
///
/// The projections feed server skill calculations only. The item keeps its original local client modifiers.
/// </summary>
public static class ThresholdJewels
{
    [Flags]
    public enum Attributes
    {
        None = 0,
        Strength = 1,
        Dexterity = 2,
        Intelligence = 4,
    }

    public sealed record Effect(Attributes Attributes, int Required, uint Key, int Value);

    /// <summary>A stat whose local name does not match its client stat key, or whose local value is a flag/ms
    /// value that has to be converted.</summary>
    sealed record Alias(uint Target, int? FixedValue = null);

    static readonly IReadOnlyDictionary<string, Alias> Aliases = new Dictionary<string, Alias>
    {
        ["blight_applies_wither_for_two_seconds"] = new(Stat.BlightTertiarySkillEffectDuration, 2000),
        ["blight_applies_wither_for_ms"] = new(Stat.BlightTertiarySkillEffectDuration),
        ["blight_hinder_duration_+%"] = new(Stat.BlightSecondarySkillEffectDurationPlusPct),
        ["disable_combust"] = new(Stat.CombustIsDisabled, 1),
        ["infernal_cry_exerted_attacks_ignite_damage_+%_final"] =
            new(Stat.InfernalCryExertedAttacksIgniteDamagePlusPctFinalFromJewel),
        ["frostbolt_additional_projectiles"] = new(Stat.FrostboltNumberOfAdditionalProjectiles),
        ["ice_shot_explosion_skill_area_of_effect_+%"] = new(Stat.IceShotRadiusPlusPct),
        ["spectres_gain_soul_eater_on_kill_%_chance"] =
            new(Stat.SpectresGainSoulEaterFor20SecondsOnKillPctChance),
        ["molten_strike_projectiles_chain_count_+"] = new(Stat.MoltenStrikeChainCountPlus),
        ["molten_strike_projectiles_count_+%_final"] =
            new(Stat.ThresholdJewelMoltenStrikeDamageProjectileCountPlusPctFinal),
        ["magma_orb_damage_+%_final"] = new(Stat.ThresholdJewelMagmaOrbDamagePlusPctFinal),
        ["magma_orb_damage_+%_final_per_chain"] = new(Stat.ThresholdJewelMagmaOrbDamagePlusPctFinalPerChain),
        ["cold_snap_uses_gains_power_charges_instead_of_frenzy"] =
            new(Stat.ColdSnapUsesAndGainsPowerChargesInsteadOfFrenzy, 1),
        ["vigilant_strike_fortifies_nearby_allies_for_x_seconds"] =
            new(Stat.VigilantStrikeAppliesToNearbyAlliesForXSeconds),
    };

    /// <summary>The threshold effects on one item and the radius those effects use.</summary>
    public static (int Radius, IReadOnlyList<Effect> Effects) Read(Item item, ModCatalog mods)
    {
        var effects = new List<Effect>();
        int radius = 0;
        foreach (var mod in item.Mods)
        {
            if (mods.ByHash(mod.Hash) is not { } row) continue;
            for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
            {
                uint id = row.Stats[i].Id;
                if (id == Stat.LocalJewelEffectBaseRadius)
                {
                    radius = mod.Values[i];
                    continue;
                }
                int value = mod.Values[i];
                // These two client rows carry a zero marker for the fixed "an additional Projectile" line (its stat
                // description has no value placeholder).
                if (value == 0 && id is Stat.LocalUniqueJewelSparkNumberOfAdditionalProjectilesWith40IntInRadius
                    or Stat.LocalUniqueJewelEtherealKnivesNumberOfAdditionalProjectilesWith50DexInRadius)
                    value = 1;
                if (value == 0) continue;
                if (id == Stat.LocalUniqueJewelWith50IntInRadiusSummonXMeleeSkeletonsAsMageSkeletons)
                {
                    effects.Add(new(Attributes.Intelligence, 40, Stat.NumberOfMeleeSkeletonsToSummonAsMageSkeletons, value));
                    continue;
                }
                // Rolling Flames' Intelligence requirement is in its descriptions rather than its IDs.
                if (id is Stat.LocalJewelFireballCannotIgnite or Stat.LocalJewelFireballChanceToScorchPct)
                {
                    effects.Add(new(Attributes.Intelligence, 40, id == Stat.LocalJewelFireballCannotIgnite
                        ? Stat.FireballCannotIgnite : Stat.FireballChanceToScorchPct, value));
                    continue;
                }
                var combatFocus = id switch
                {
                    Stat.LocalUniqueJewelElementalHit50PctLessFireDamagePer40IntAndDex =>
                        new Effect(Attributes.Intelligence | Attributes.Dexterity, 40, Stat.ElementalHitDeals50PctLessFireDamage, 1),
                    Stat.LocalUniqueJewelElementalHit50PctLessColdDamagePer40StrAndInt =>
                        new Effect(Attributes.Strength | Attributes.Intelligence, 40, Stat.ElementalHitDeals50PctLessColdDamage, 1),
                    Stat.LocalUniqueJewelElementalHit50PctLessLightningDamagePer40StrAndDex =>
                        new Effect(Attributes.Strength | Attributes.Dexterity, 40, Stat.ElementalHitDeals50PctLessLightningDamage, 1),
                    _ => null,
                };
                if (combatFocus is not null)
                {
                    effects.Add(combatFocus);
                    continue;
                }
                if (!TryParse(Program.Stats.Name(id), out string target, out Attributes attributes, out int required)) continue;
                // Legacy *_with_50_*_in_radius threshold jewel keys all require 40 in current client stat descriptions.
                if (required == 50) required = 40;
                uint? key = Program.Stats.Key(target);
                if (Aliases.TryGetValue(target, out var alias))
                {
                    key = alias.Target;
                    value = alias.FixedValue ?? value;
                }
                if (key is null) continue;
                effects.Add(new(attributes, required, key.Value, value));
            }
        }
        return (RadiusJewelCatalogue.EffectRadius(radius > 0 ? radius : 1200), effects);
    }

    /// <summary>Whether the summed attributes in radius reach this effect's threshold.</summary>
    public static bool Met(Effect effect, IReadOnlyDictionary<uint, int> attributes)
    {
        int total = 0;
        if ((effect.Attributes & Attributes.Strength) != 0)
            total += Attribute(attributes, Stat.BaseStrength);
        if ((effect.Attributes & Attributes.Dexterity) != 0)
            total += Attribute(attributes, Stat.BaseDexterity);
        if ((effect.Attributes & Attributes.Intelligence) != 0)
            total += Attribute(attributes, Stat.BaseIntelligence);
        return total >= effect.Required;
    }

    static int Attribute(IReadOnlyDictionary<uint, int> attributes, uint name) =>
        attributes.GetValueOrDefault(name);

    /// <summary>Split a local threshold stat into its target and condition. The condition is the last
    /// <c>_with_..._in_radius</c> segment, so targets such as <c>..._with_cold_damage</c> stay intact.</summary>
    static bool TryParse(string id, out string target, out Attributes attributes, out int required)
    {
        target = "";
        attributes = Attributes.None;
        required = 0;
        if (!id.StartsWith("local_", StringComparison.Ordinal) ||
            !id.EndsWith("_in_radius", StringComparison.Ordinal)) return false;
        string rest = id.StartsWith("local_unique_jewel_", StringComparison.Ordinal)
            ? id["local_unique_jewel_".Length..]
            : id.StartsWith("local_jewel_", StringComparison.Ordinal) ? id["local_jewel_".Length..] : "";
        int at = rest.LastIndexOf("_with_", StringComparison.Ordinal);
        if (at < 0) return false;
        target = rest[..at];
        string condition = rest[(at + "_with_".Length)..^"_in_radius".Length];
        if (condition.Contains("str", StringComparison.Ordinal) ||
            condition.Contains("strength", StringComparison.Ordinal)) attributes |= Attributes.Strength;
        if (condition.Contains("dex", StringComparison.Ordinal) ||
            condition.Contains("dexterity", StringComparison.Ordinal)) attributes |= Attributes.Dexterity;
        if (condition.Contains("int", StringComparison.Ordinal) ||
            condition.Contains("intelligence", StringComparison.Ordinal)) attributes |= Attributes.Intelligence;
        if (attributes == Attributes.None) return false;
        // The Infernal Cry line says "for Strength" and its text is the usual 40 Strength.
        if (condition == "for_strength") required = 40;
        foreach (char c in condition)
        {
            if (!char.IsAsciiDigit(c)) continue;
            required = required * 10 + (c - '0');
        }
        return required > 0;
    }
}
