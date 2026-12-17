using GameServer.Core.World;

/// <summary>
/// Resolves raw player hit damage through conversion before applying modifiers. A converted portion inherits each
/// visited damage type, so its increased bucket and typed more modifiers cannot be reconstructed from merged totals.
/// Pinned PoB CalcOffence.lua (16de4b82), calcDamage:35-140, uses the same visited-type set.
/// </summary>
public static class PlayerHitDamage
{
    public const uint VsBlindedDamageStat = Stat.HitAndAilmentDamagePlusPctVsBlindedEnemies;

    public static double PreciseTechniqueMore(int enabled, int accuracy, long maximumLife) =>
        enabled != 0 && accuracy > maximumLife ? 1.4 : 1;

    // Each damage type's increased stat ({type}_damage_+%), by DamageType.
    static readonly uint[] TypedIncreased = [.. Enum.GetValues<DamageType>().Select(t => Stat.Of($"{t.ToString().ToLowerInvariant()}_damage_+%"))];

    /// <summary>The modified hit. With a chance to gain non-chaos damage as extra chaos, or a gain once a projectile has
    /// chained, the packet also carries the chaos a 100% gain adds through this same pipeline
    /// (<see cref="DamagePacket.PendingChaosGain"/>), so the gained chaos takes chaos modifiers and those of its source
    /// types and obeys damage-type prohibitions; the hit roll adds the share it rolls, a chained projectile's contact its
    /// own share.</summary>
    static readonly string[] s_hitSpellScaleFactorInputs = ["increased", "spell_more", "charges"];
    static readonly string[] s_hitMoreFactorFromPctInputs = ["pct"];
    static readonly string[] s_ryslathaMinDamageScaledInputs = ["val", "more_pct"];
    static readonly string[] s_hitMaxBoundScaledInputs = ["min_val", "max_val", "max_more_pct"];
    static readonly string[] s_hitPerCountMoreFactorInputs = ["per_unit", "count"];
    static readonly string[] s_spellHitMoreFactorInputs = ["aura_more", "rf_more", "vrf_more", "surge_more", "pain_attune", "low_life", "rage_spell", "rage_more", "is_lightning", "wrath_more"];

    public static DamagePacket Resolve(DamagePacket raw, Func<uint, int> get, DamageConversion conversion,
        bool spell, bool melee = false, bool area = false, bool projectile = false,
        IEnumerable<(uint Id, int Value)>? supportModifiers = null, IReadOnlySet<int>? skillTypes = null,
        bool secondary = false, bool wieldingWand = false, bool retaliation = false, long additionalIncreased = 0, bool wieldingBow = false,
        HitIncreases additional = default, bool trackPhysicalOrigin = false, Func<DamageTypeHistory, double>? typedMore = null)
    {
        var modifiers = supportModifiers?.ToArray() ?? [];
        var hit = ResolveOnce(raw, get, conversion, spell, melee, area, projectile, modifiers, skillTypes, secondary,
            wieldingWand, retaliation, additionalIncreased, wieldingBow, additional, trackPhysicalOrigin, typedMore);
        if (get(Stat.PctChanceToGain25PctNonChaosDamageToAddAsChaosDamage) <= 0
            && get(Stat.PctChanceToGain50PctNonChaosDamageToAddAsChaosDamage) <= 0
            && get(Stat.PctChanceToGain100PctNonChaosDamageToAddAsChaosDamage) <= 0
            && get(Stat.ProjectileNonChaosDamageToAddAsChaosDamagePctIfChained) <= 0
            && get(Stat.ProjectileNonChaosDamageToAddAsChaosDamagePctPerChain) <= 0) return hit;
        // Gains are linear in their percentage, so the 100% difference scales to any rolled sum of the three.
        var fullGain = conversion.Clone();
        foreach (var type in DamageTypes.ConversionOrder)
            if (type != DamageType.Chaos) fullGain.AddGain(type, DamageType.Chaos, 100);
        var gained = ResolveOnce(raw, get, fullGain, spell, melee, area, projectile, modifiers, skillTypes, secondary,
            wieldingWand, retaliation, additionalIncreased, wieldingBow, additional, trackPhysicalOrigin, typedMore);
        return hit.WithPendingChaosGainFrom(gained);
    }

    static DamagePacket ResolveOnce(DamagePacket raw, Func<uint, int> get, DamageConversion conversion,
        bool spell, bool melee, bool area, bool projectile, (uint Id, int Value)[] modifiers, IReadOnlySet<int>? skillTypes,
        bool secondary, bool wieldingWand, bool retaliation, long additionalIncreased, bool wieldingBow,
        HitIncreases additional, bool trackPhysicalOrigin, Func<DamageTypeHistory, double>? typedMore)
    {
        // Secondary damage (Bear Trap, Herald of Ice's shatter) is neither an attack nor a spell: only the generic,
        // area and projectile buckets apply, and no attack/spell support classification.
        spell = spell && !secondary;
        melee = !spell && !secondary && melee;
        // Preserve native area/projectile support classification, but do not let contradictory supplied flags turn
        // an attack into a spell or admit melee-only modifiers on a spell. The explicit hit context owns that family.
        var supportTypes = new HashSet<int>(skillTypes ?? ContextTypes(spell, melee, area, projectile));
        supportTypes.Remove(0);
        supportTypes.Remove(1);
        supportTypes.Remove(19);
        if (!secondary) supportTypes.Add(spell ? 1 : 0);
        if (melee) supportTypes.Add(19);
        double common = DamageStats.GlobalDamageIncrease(get)
            + (secondary ? 0 : spell ? DamageStats.SpellIncrease(get)
                : get(Stat.AttackDamagePlusPct) + DamageStats.SpellAttackIncrease(get, wieldingWand, retaliation, includeIronWill: false))
            + (melee ? get(Stat.MeleeDamagePlusPct) : 0) + (area ? get(Stat.AreaDamagePlusPct) : 0)
            + (projectile ? get(Stat.ProjectileDamagePlusPct) : 0)
            + (!secondary && supportTypes.Contains(47) ? get(Stat.ChannelledSkillDamagePlusPct) : 0)
            + (supportTypes.Contains(64) || get(Stat.SkillGetsBrandDamageCritModifiers) != 0 ? get(Stat.SigilDamagePlusPct) : 0)
            + (spell && get(Stat.IsTotem) != 0 ? get(Stat.TotemSpellsDamagePlusPct) : 0)
            + additionalIncreased;
        bool lifeLeech = get(Stat.IsLifeLeeching) != 0, manaLeech = get(Stat.IsManaLeeching) != 0,
            shieldLeech = get(Stat.IsEsLeeching) != 0, fullShield = get(Stat.OnFullEnergyShield) != 0;
        bool anyLeech = lifeLeech || manaLeech || shieldLeech;
        common += (anyLeech ? (double)get(Stat.DamagePlusPctWhileLeeching) + (spell || secondary ? 0 : get(Stat.AttackDamagePlusPctWhileLeeching)) : 0)
            + (lifeLeech ? get(Stat.DamagePlusPctWhileLifeLeeching) : 0)
            + (manaLeech ? get(Stat.DamagePlusPctWhileManaLeeching) : 0)
            + (shieldLeech ? get(Stat.DamagePlusPctWhileEsLeeching) : 0)
            + (fullShield ? get(Stat.DamagePlusPctOnFullEnergyShield) : 0);
        bool bowAttack = wieldingBow && !spell && !secondary;
        if (bowAttack) common += (double)get(Stat.BowDamagePlusPct) + get(Stat.BowHitAndAilmentDamagePlusPct)
            + get(Stat.DamagePlusPctWithBowSkills);
        bool attack = !spell && !secondary;
        double preciseTechnique = attack
            ? PreciseTechniqueMore(get(Stat.KeystonePreciseTechnique), get(Stat.AccuracyRating), get(Stat.MaximumLife)) : 1;
        var typed = DamageTypes.ConversionOrder.Select(type =>
            (History: DamageTypes.HistoryOf(type), Increased: get(TypedIncreased[(int)type]))).ToArray();
        int elemental = get(Stat.ElementalDamagePlusPct)
            + (attack ? get(Stat.ElementalDamageWithAttackSkillsPlusPct) : 0), meleePhysical = melee ? get(Stat.MeleePhysicalDamagePlusPct) : 0;
        int physicalAttack = attack ? get(Stat.PhysicalAttackDamagePlusPct) : 0;
        int attackFire = (attack ? get(Stat.FireDamageWithAttackSkillsPlusPct) : 0)
                + (melee ? get(Stat.MeleeFireDamagePlusPct) : 0),
            attackCold = attack ? get(Stat.ColdDamageWithAttackSkillsPlusPct) : 0,
            attackLightning = attack ? get(Stat.LightningDamageWithAttackSkillsPlusPct) : 0;
        int spellPhysical = !secondary && spell ? get(Stat.PhysicalDamageWithSpellSkillsPlusPct) : 0,
            spellFire = !secondary && spell ? get(Stat.FireDamageWithSpellSkillsPlusPct) : 0,
            spellCold = !secondary && spell ? get(Stat.ColdDamageWithSpellSkillsPlusPct) : 0,
            spellLightning = !secondary && spell ? get(Stat.LightningDamageWithSpellSkillsPlusPct) : 0,
            spellChaos = !secondary && spell ? get(Stat.ChaosDamageWithSpellSkillsPlusPct) : 0,
            attackSkillPhysical = !secondary && !spell ? get(Stat.PhysicalDamageWithAttackSkillsPlusPct) : 0,
            attackSkillChaos = !secondary && !spell ? get(Stat.ChaosDamageWithAttackSkillsPlusPct) : 0;
        double charges = ChargeEffects.DamageMore(get, spell);
        double elementalMore = DamageStats.ElementalMore(get(Stat.CombinedElementalDamagePlusPctFinal));
        var result = DamagePacket.Empty;
        foreach (var path in conversion.Trace(raw))
        {
            // Prohibitions constrain the final damage dealt, not a type the portion used to have.
            if (DamageStats.HitProhibited(path.Type, get, spell, secondary)
                || GemSupportDamage.HitProhibited(path.Type, modifiers, spell, secondary)) continue;
            double increased = common;
            if (bowAttack && (path.History & DamageTypeHistory.Physical) != 0) increased += get(Stat.PhysicalBowDamagePlusPct);
            if (bowAttack && (path.History & DamageTypeHistory.Elemental) != 0) increased += get(Stat.BowElementalDamagePlusPct);
            foreach (var source in typed)
                if ((path.History & source.History) != 0) increased += source.Increased;
            if (attackFire != 0 && (path.History & DamageTypeHistory.Fire) != 0) increased += attackFire;
            if (attackCold != 0 && (path.History & DamageTypeHistory.Cold) != 0) increased += attackCold;
            if (attackLightning != 0 && (path.History & DamageTypeHistory.Lightning) != 0) increased += attackLightning;
            if ((path.History & DamageTypeHistory.Elemental) != 0) increased += elemental + additional.Elemental;
            bool physicalHistory = (path.History & DamageTypeHistory.Physical) != 0;
            if (physicalHistory)
                increased += (double)physicalAttack + meleePhysical + additional.Physical
                    + (lifeLeech ? (double)get(Stat.PhysicalDamagePlusPctWhileLifeLeeching) : 0);
            if (additional.Fire != 0 && (path.History & DamageTypeHistory.Fire) != 0) increased += additional.Fire;
            if (additional.Cold != 0 && (path.History & DamageTypeHistory.Cold) != 0) increased += additional.Cold;
            if (additional.Lightning != 0 && (path.History & DamageTypeHistory.Lightning) != 0) increased += additional.Lightning;
            if (additional.Chaos != 0 && (path.History & DamageTypeHistory.Chaos) != 0) increased += additional.Chaos;
            if (!secondary)
            {
                if (spell)
                {
                    if (spellPhysical != 0 && physicalHistory) increased += spellPhysical;
                    if (spellFire != 0 && (path.History & DamageTypeHistory.Fire) != 0) increased += spellFire;
                    if (spellCold != 0 && (path.History & DamageTypeHistory.Cold) != 0) increased += spellCold;
                    if (spellLightning != 0 && (path.History & DamageTypeHistory.Lightning) != 0) increased += spellLightning;
                    if (spellChaos != 0 && (path.History & DamageTypeHistory.Chaos) != 0) increased += spellChaos;
                }
                else
                {
                    if (attackSkillPhysical != 0 && physicalHistory) increased += attackSkillPhysical;
                    if (attackSkillChaos != 0 && (path.History & DamageTypeHistory.Chaos) != 0) increased += attackSkillChaos;
                }
            }
            if (!spell && !secondary)
                increased += DamageStats.AttackStrengthBonus(get, melee, projectile, physicalHistory, wieldingWand, retaliation);
            if (additional.Typed is { } extra)
                foreach (var source in extra)
                    if ((path.History & source.History) != 0) increased += source.Increased;

            // Preserve the existing attack multiply-before-divide projection and spell factor construction.
            // Clamp the complete increased bucket once: a negative original-type subtotal must survive until here.
            bool hasOverrides = Quantities.HasOverrides;
            DamageRange range;
            if (spell)
            {
                double spellMore = SpellDamageMore(get, path.History);
                double spellScale = Math.Max(0, 1 + increased / 100.0) * (spellMore * charges);
                if (hasOverrides)
                    spellScale = Quantities.OfDouble("hit_spell_scale_factor", spellScale, s_hitSpellScaleFactorInputs,
                        [increased, spellMore, charges]);
                range = path.Range.Scale(spellScale);
            }
            else
            {
                range = DamageStats.IncreaseAttackRange(path.Range, increased);
            }
            var support = GemSupportDamage.Multipliers(path.History, modifiers, supportTypes, fullShield, shieldLeech);
            range = range.Scale(support.GeneralOrPhysical).Scale(support.ElementalOrChaos);
            if (typedMore is not null) range = range.Scale(typedMore(path.History));
            double MoreFactor(int pct)
            {
                double code = Math.Max(0, 1 + pct / 100.0);
                return !hasOverrides ? code : Quantities.OfDouble("hit_more_factor_from_pct", code, s_hitMoreFactorFromPctInputs, [pct]);
            }
            if ((path.History & DamageTypeHistory.Physical) != 0)
            {
                range = range.Scale(MoreFactor(get(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal)));
                if (attack)
                {
                    range = range.Scale(MoreFactor(get(Stat.CombinedAttackPhysicalDamagePlusPctFinal)));
                    int ryslathaMin = get(Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal);
                    int ryslathaMax = get(Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal);
                    if (ryslathaMin != 0 || ryslathaMax != 0)
                    {
                        double min = range.Min * Math.Max(0, 100d + ryslathaMin) / 100d;
                        if (hasOverrides)
                            min = Quantities.OfDouble("ryslatha_min_damage_scaled", min, s_ryslathaMinDamageScaledInputs, [range.Min, ryslathaMin]);
                        double max = Math.Max(min, range.Max * Math.Max(0, 100d + ryslathaMax) / 100d);
                        if (hasOverrides)
                            max = Quantities.OfDouble("hit_max_bound_scaled", max, s_hitMaxBoundScaledInputs, [min, range.Max, ryslathaMax]);
                        range = new(min, max);
                    }
                    int runicMaximum = get(Stat.MaximumPhysicalAttackDamagePlusPctFinalAzmeriMegaSkeleton);
                    if (runicMaximum != 0)
                        range = range with { Max = Math.Max(range.Min, range.Max * Math.Max(0, 100d + runicMaximum) / 100d) };
                }
                if (melee && additional.AdditionalMeleePhysicalMorePct != 0)
                    range = range.Scale(MoreFactor(additional.AdditionalMeleePhysicalMorePct));
                if (melee && additional.MeleePhysicalMorePct != 0)
                    range = range.Scale(MoreFactor(additional.MeleePhysicalMorePct));
                if (attack && melee && additional.UnarmedMeleePhysicalMorePct != 0)
                    range = range.Scale(MoreFactor(additional.UnarmedMeleePhysicalMorePct));
            }
            if (melee && area)
                range = range.Scale(MoreFactor(get(get(Stat.InSandStance) != 0
                    ? Stat.BloodSandStanceMeleeSkillsAreaDamagePlusPctFinalInSandStance
                    : Stat.BloodSandStanceMeleeSkillsAreaDamagePlusPctFinalInBloodStance)));
            if (preciseTechnique != 1) range = range.Scale(preciseTechnique);
            // Elemental Overload: "40% more Elemental Damage with Hits and Ailments" while its window is open. The
            // stat is the client's own carrier, published by the live stat view; a converted portion is elemental by
            // its history, as the other elemental buckets are.
            if ((path.History & DamageTypeHistory.Elemental) != 0)
                range = range.Scale(elementalMore * MoreFactor(get(Stat.KeystoneElementalOverloadDamagePlusPctFinal)));
            if ((path.History & DamageTypeHistory.Cold) != 0
                && get(Stat.OccultistColdDamagePlusPctFinal) is var occultistCold and not 0)
                range = range.Scale(MoreFactor(occultistCold));
            if ((path.History & DamageTypeHistory.Cold) != 0
                && get(Stat.HatredAuraColdDamagePlusPctFinal) is var hatredCold and not 0)
                range = range.Scale(MoreFactor(hatredCold));
            if ((path.History & DamageTypeHistory.Chaos) != 0
                && get(Stat.OccultistChaosDamagePlusPctFinal) is var occultistChaos and not 0)
                range = range.Scale(MoreFactor(occultistChaos));
            if ((path.History & DamageTypeHistory.Chaos) != 0 && additional.ChaosMorePct != 0)
                range = range.Scale(MoreFactor(additional.ChaosMorePct));
            if ((path.History & additional.MaximumMore.History) != 0 && additional.MaximumMore.Percent != 0)
            {
                double max = Math.Max(range.Min, range.Max * Math.Max(0, 100d + additional.MaximumMore.Percent) / 100d);
                if (hasOverrides)
                    max = Quantities.OfDouble("hit_max_bound_scaled", max, s_hitMaxBoundScaledInputs,
                        [range.Min, range.Max, additional.MaximumMore.Percent]);
                range = range with { Max = max };
            }
            result = result.Add(path.Type, range, trackPhysicalOrigin && (path.History & DamageTypeHistory.Physical) != 0,
                (path.History & DamageTypeHistory.Elemental) != 0);
        }
        bool hasFinalOverrides = Quantities.HasOverrides;
        double FinalMoreFactor(int pct)
        {
            double code = Math.Max(0, 1 + pct / 100.0);
            return !hasFinalOverrides ? code : Quantities.OfDouble("hit_more_factor_from_pct", code, s_hitMoreFactorFromPctInputs, [pct]);
        }
        // WithCharges expands increases and additions, but leaves more multipliers separate. Spell portions retain
        // their existing aura/charge factor grouping before support scaling; attack packets receive the common
        // multiplier here. Both routes apply it once. Rage remains outside this resolver in the attack caller.
        if (skillTypes?.Contains(32) == true || skillTypes?.Contains(35) == true)
            result = result.Scale(FinalMoreFactor(get(Stat.SkitterbotsTrapMineDamagePlusPctFinal)));
        // Ritual of Awakening: "3% more Damage per Summoned Totem", the count the server sends (Hierophant). Here, not
        // per hit, so the skill's damage stats (its tooltip) carry it too; a totem's hits read its owner's stats.
        if (get(Stat.HierophantPassiveDamagePlusPctFinalPerTotem) is var perTotem and not 0)
        {
            int totems = get(Stat.NumberOfActiveTotems);
            double factor = Math.Max(0, 1 + (double)perTotem * totems / 100);
            if (hasFinalOverrides)
                factor = Quantities.OfDouble("hit_per_count_more_factor", factor, s_hitPerCountMoreFactorInputs, [perTotem, totems]);
            result = result.Scale(factor);
        }
        // Aspect of Carnage (Berserker 40% / Ascendant 15%): "X% more Damage".
        if (DamageStats.HeraldOfTheHiveMore(get) is var hiveMore and not 1) result = result.Scale(hiveMore);
        if (DamageStats.ReflectedChillDamageFactor(get) is var chillDamage and not 1) result = result.Scale(chillDamage);
        if (get(Stat.BerserkerDamagePlusPctFinal) is var berserkerMore and not 0)
            result = result.Scale(FinalMoreFactor(berserkerMore));
        if (get(Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap) is int equipmentPenalty and not 0)
            result = result.Scale(Math.Max(0, 1 + equipmentPenalty / 100d));
        // Quill Rain: "30% less Damage" (unique_quill_rain_damage_+%_final).
        if (DamageStats.QuillRainMore(get) is var quillRainMore and not 1) result = result.Scale(quillRainMore);
        if (DamageStats.WeaponTreeDamageMore(get) is var treeMore and not 1) result = result.Scale(treeMore);
        if ((retaliation || skillTypes?.Contains(120) == true)
            && get(Stat.WeaponTreeCounterattacksDamagePlusPctFinal) is int retaliationMore and not 0)
            result = result.Scale(FinalMoreFactor(retaliationMore));
        // Trickster Polymath: "3% more Damage for each different type of Mastery you have Allocated" (1% Ascendant).
        if (get(Stat.TricksterDamagePlusPctFinalPerDifferentMastery) is var perMastery and not 0)
        {
            int masteries = get(Stat.NumberOfDifferentMasteries);
            double factor = Math.Max(0, 1 + (double)perMastery * masteries / 100);
            if (hasFinalOverrides)
                factor = Quantities.OfDouble("hit_per_count_more_factor", factor, s_hitPerCountMoreFactorInputs, [perMastery, masteries]);
            result = result.Scale(factor);
        }
        // Saboteur Perfect Crime: triggered spells from Triggerbots deal less damage.
        if (spell && supportTypes.Contains(36) && get(Stat.TriggeredSkillsTriggerFromTriggerbots) != 0
            && get(Stat.TriggerbotsDamagePlusPctFinalWithTriggeredSpells) is var triggerbotMore and not 0)
            result = result.Scale(FinalMoreFactor(triggerbotMore));
        if (spell) result = GameEvents.WithSpellHit(result, get, supportTypes);
        double essenceLowLife = DamageStats.EssenceLowLifeMore(get);
        if (essenceLowLife != 1) result = result.Scale(essenceLowLife);
        if (attack && additional.AttackMorePct is int attackMore and not 0)
            result = result.Scale(FinalMoreFactor(attackMore));
        // Black Zenith is hit damage only. Ailments resolve independently from the unscaled raw skill damage.
        if (get(Stat.UniqueEbbAndFlowSupportHitDamagePlusPctFinal) is int zenithMore and not 0)
            result = result.Scale(FinalMoreFactor(zenithMore));
        double final = (spell ? 1 : charges) * DamageStats.ElementalMore(get(Stat.EnfeebleDamagePlusPctFinal));
        return final == 1 ? result : result.Scale(final);
    }

    /// <summary>The caster's spell damage multipliers, including those inherited through conversion.</summary>
    public static double SpellDamageMore(Func<uint, int> get, DamageTypeHistory history)
    {
        bool hasOverrides = Quantities.HasOverrides;
        int auraMore = get(Stat.SpellDamageAuraSpellDamagePlusPctFinal);
        int rfMore = get(Stat.RighteousFireSpellDamagePlusPctFinal);
        int vrfMore = get(Stat.VaalRighteousFireSpellDamagePlusPctFinal);
        int surgeMore = get(Stat.SpellDamagePlusPctFinalFromArcaneSurge);
        int painAttune = get(Stat.KeystonePainAttunement);
        int lowLife = painAttune != 0 || hasOverrides ? get(Stat.OnLowLife) : 0;
        int rageSpell = get(Stat.RageGrantsSpellDamageInstead);
        bool halfRage = rageSpell == 0 && get(Stat.RageGrantsSpellDamageInsteadAt50PctValue) != 0;
        if (halfRage) rageSpell = 1;
        int rageMore = rageSpell != 0 ? get(Stat.EffectiveRageForPerRageEffects) : 0;
        if (halfRage) rageMore /= 2;
        bool isLightning = (history & DamageTypeHistory.Lightning) != 0;
        int wrathMore = isLightning ? get(Stat.WrathAuraSpellLightningDamagePlusPctFinal) : 0;
        double code = Math.Max(0, 1 + auraMore / 100.0)
            * Math.Max(0, 1 + rfMore / 100.0)
            * Math.Max(0, 1 + vrfMore / 100.0)
            * (rageSpell != 0 ? 1 + rageMore / 100d : 1)
            // Arcane Surge's own more Spell Damage (Arcane Blessing), a stat of the buff on the player.
            * Math.Max(0, 1 + surgeMore / 100.0)
            // Pain Attunement: "30% more Spell Damage when on Low Life".
            * (painAttune != 0 && lowLife != 0 ? 1.3 : 1)
            * (isLightning ? Math.Max(0, 1 + wrathMore / 100.0) : 1);
        return !hasOverrides ? code
            : Quantities.OfDouble("spell_hit_more_factor", code, s_spellHitMoreFactorInputs,
                [auraMore, rfMore, vrfMore, surgeMore, painAttune, lowLife, rageSpell, rageMore, isLightning ? 1 : 0, wrathMore]);
    }

    static IReadOnlySet<int> ContextTypes(bool spell, bool melee, bool area, bool projectile)
    {
        var types = new HashSet<int> { spell ? 1 : 0 };
        if (melee) types.Add(19);
        if (area) types.Add(7);
        if (projectile) types.Add(2);
        return types;
    }
}

/// <summary>Additional modifiers supplied by the caller. Typed modifiers follow the conversion history so a portion keeps
/// each damage type it inherited.</summary>
public readonly record struct HitIncreases(int Physical = 0, int Elemental = 0,
    IReadOnlyList<(DamageTypeHistory History, int Increased)>? Typed = null)
{
    public int MeleePhysicalMorePct { get; init; }
    /// <summary>A second, independently multiplied more/less melee physical modifier supplied by the caller.</summary>
    public int AdditionalMeleePhysicalMorePct { get; init; }
    public int UnarmedMeleePhysicalMorePct { get; init; }
    public (DamageTypeHistory History, int Percent) MaximumMore { get; init; }
    public int AttackMorePct { get; init; }
    public int Fire { get; init; }
    public int Cold { get; init; }
    public int Lightning { get; init; }
    public int Chaos { get; init; }
    public int ChaosMorePct { get; init; }
}
