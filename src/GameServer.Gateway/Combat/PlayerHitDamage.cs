using GameServer.Core.World;

/// <summary>
/// Resolves raw player hit damage through conversion before applying modifiers. A converted portion inherits each
/// visited damage type, so its increased bucket and typed more modifiers cannot be reconstructed from merged totals.
/// Pinned PoB CalcOffence.lua (16de4b82), calcDamage:35-140, uses the same visited-type set.
/// </summary>
public static class PlayerHitDamage
{
    public const uint VsBlindedDamageStat = Stat.HitAndAilmentDamagePlusPctVsBlindedEnemies;

    // Each damage type's increased stat ({type}_damage_+%), by DamageType.
    static readonly uint[] TypedIncreased = [.. Enum.GetValues<DamageType>().Select(t => Stat.Of($"{t.ToString().ToLowerInvariant()}_damage_+%"))];

    /// <summary>The modified hit. With a chance to gain non-chaos damage as extra chaos, the packet also carries the chaos
    /// a 100% gain adds through this same pipeline (<see cref="DamagePacket.PendingChaosGain"/>), so the gained chaos
    /// takes chaos modifiers and those of its source types and obeys damage-type prohibitions; the hit roll adds the
    /// share it rolls.</summary>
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
            && get(Stat.PctChanceToGain100PctNonChaosDamageToAddAsChaosDamage) <= 0) return hit;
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
            + (supportTypes.Contains(64) || get(Stat.SkillGetsBrandDamageCritModifiers) != 0 ? get(Stat.SigilDamagePlusPct) : 0)
            + (supportTypes.Contains(32) ? get(Stat.DamagePlusPctWithMovementSkills) : 0)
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
        // Precise Technique: "40% more Attack Damage if Accuracy Rating is higher than Maximum Life".
        bool preciseTechnique = attack && get(Stat.KeystonePreciseTechnique) != 0
            && get(Stat.AccuracyRating) > get(Stat.MaximumLife);
        var typed = DamageTypes.ConversionOrder.Select(type =>
            (History: DamageTypes.HistoryOf(type), Increased: get(TypedIncreased[(int)type]))).ToArray();
        int elemental = get(Stat.ElementalDamagePlusPct)
            + (attack ? get(Stat.ElementalDamageWithAttackSkillsPlusPct) : 0), meleePhysical = melee ? get(Stat.MeleePhysicalDamagePlusPct) : 0;
        int physicalAttack = attack ? get(Stat.PhysicalAttackDamagePlusPct) + get(Stat.PhysicalDamageWithAttackSkillsPlusPct) : 0;
        int attackFire = attack ? get(Stat.FireDamageWithAttackSkillsPlusPct) : 0,
            attackCold = attack ? get(Stat.ColdDamageWithAttackSkillsPlusPct) : 0,
            attackLightning = attack ? get(Stat.LightningDamageWithAttackSkillsPlusPct) : 0,
            attackChaos = attack ? get(Stat.ChaosDamageWithAttackSkillsPlusPct) : 0;
        int spellPhysical = spell ? get(Stat.PhysicalDamageWithSpellSkillsPlusPct) : 0,
            spellFire = spell ? get(Stat.FireDamageWithSpellSkillsPlusPct) : 0,
            spellCold = spell ? get(Stat.ColdDamageWithSpellSkillsPlusPct) : 0,
            spellLightning = spell ? get(Stat.LightningDamageWithSpellSkillsPlusPct) : 0,
            spellChaos = spell ? get(Stat.ChaosDamageWithSpellSkillsPlusPct) : 0;
        double charges = ChargeEffects.DamageMore(get, spell);
        double elementalMore = DamageStats.ElementalMore(get(Stat.CombinedElementalDamagePlusPctFinal));
        var result = DamagePacket.Empty;
        foreach (var path in conversion.Trace(raw))
        {
            // Prohibitions constrain the final damage dealt, not a type the portion used to have.
            if (DamageStats.Prohibited(path.Type, get, attack: attack)
                || GemSupportDamage.Prohibited(path.Type, modifiers)) continue;
            double increased = common;
            if (bowAttack && (path.History & DamageTypeHistory.Physical) != 0) increased += get(Stat.PhysicalBowDamagePlusPct);
            if (bowAttack && (path.History & DamageTypeHistory.Elemental) != 0) increased += get(Stat.BowElementalDamagePlusPct);
            foreach (var source in typed)
                if ((path.History & source.History) != 0) increased += source.Increased;
            if (attackFire != 0 && (path.History & DamageTypeHistory.Fire) != 0) increased += attackFire;
            if (attackCold != 0 && (path.History & DamageTypeHistory.Cold) != 0) increased += attackCold;
            if (attackLightning != 0 && (path.History & DamageTypeHistory.Lightning) != 0) increased += attackLightning;
            if (attackChaos != 0 && (path.History & DamageTypeHistory.Chaos) != 0) increased += attackChaos;
            if (spellFire != 0 && (path.History & DamageTypeHistory.Fire) != 0) increased += spellFire;
            if (spellCold != 0 && (path.History & DamageTypeHistory.Cold) != 0) increased += spellCold;
            if (spellLightning != 0 && (path.History & DamageTypeHistory.Lightning) != 0) increased += spellLightning;
            if (spellChaos != 0 && (path.History & DamageTypeHistory.Chaos) != 0) increased += spellChaos;
            if ((path.History & DamageTypeHistory.Elemental) != 0) increased += elemental + additional.Elemental;
            bool physicalHistory = (path.History & DamageTypeHistory.Physical) != 0;
            if (physicalHistory)
                increased += (double)physicalAttack + spellPhysical + meleePhysical + additional.Physical
                    + (lifeLeech ? (double)get(Stat.PhysicalDamagePlusPctWhileLifeLeeching) : 0)
                    + (get(Stat.HasUnholyMight) != 0 || get(Stat.HaveUnholyMight) != 0 || get(Stat.BaseShouldHaveUnholyMight) != 0
                        ? (double)get(Stat.PhysicalDamagePlusPctWithUnholyMight) : 0);
            if (additional.Fire != 0 && (path.History & DamageTypeHistory.Fire) != 0) increased += additional.Fire;
            if (additional.Cold != 0 && (path.History & DamageTypeHistory.Cold) != 0) increased += additional.Cold;
            if (additional.Lightning != 0 && (path.History & DamageTypeHistory.Lightning) != 0) increased += additional.Lightning;
            if (additional.Chaos != 0 && (path.History & DamageTypeHistory.Chaos) != 0) increased += additional.Chaos;
            if (!spell && !secondary)
                increased += DamageStats.AttackStrengthBonus(get, melee, projectile, physicalHistory, wieldingWand, retaliation);
            if (additional.Typed is { } extra)
                foreach (var source in extra)
                    if ((path.History & source.History) != 0) increased += source.Increased;

            // Preserve the existing attack multiply-before-divide projection and spell factor construction.
            // Clamp the complete increased bucket once: a negative original-type subtotal must survive until here.
            var range = spell
                ? path.Range.Scale(ComputeSpellScaleFactor(increased, SpellDamageMore(get, path.History), charges))
                : DamageStats.IncreaseAttackRange(path.Range, increased);
            var support = GemSupportDamage.Multipliers(path.History, modifiers, supportTypes, fullShield, shieldLeech);
            range = range.Scale(support.GeneralOrPhysical).Scale(support.ElementalOrChaos);
            if (typedMore is not null) range = range.Scale(typedMore(path.History));
            if ((path.History & DamageTypeHistory.Physical) != 0)
            {
                range = range.Scale(ComputeMoreFactor(get(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal)));
                if (attack)
                {
                    range = range.Scale(ComputeMoreFactor(get(Stat.CombinedAttackPhysicalDamagePlusPctFinal)));
                    int ryslathaMin = get(Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal);
                    int ryslathaMax = get(Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal);
                    if (ryslathaMin != 0 || ryslathaMax != 0)
                    {
                        double min = ComputeRyslathaBound(range.Min, ryslathaMin);
                        double max = ComputeRyslathaBound(range.Max, ryslathaMax);
                        range = new(min, Math.Max(min, max));
                    }
                }
                if (melee && additional.AdditionalMeleePhysicalMorePct != 0)
                    range = range.Scale(ComputeMoreFactor(additional.AdditionalMeleePhysicalMorePct));
                if (melee && additional.MeleePhysicalMorePct != 0)
                    range = range.Scale(ComputeMoreFactor(additional.MeleePhysicalMorePct));
            }
            if (melee && area)
                range = range.Scale(ComputeMoreFactor(get(get(Stat.InSandStance) != 0
                    ? Stat.BloodSandStanceMeleeSkillsAreaDamagePlusPctFinalInSandStance
                    : Stat.BloodSandStanceMeleeSkillsAreaDamagePlusPctFinalInBloodStance)));
            if (preciseTechnique) range = range.Scale(1.4);
            // Elemental Overload: "40% more Elemental Damage with Hits and Ailments" while its window is open. The
            // stat is the client's own carrier, published by the live stat view; a converted portion is elemental by
            // its history, as the other elemental buckets are.
            if ((path.History & DamageTypeHistory.Elemental) != 0)
                range = range.Scale(elementalMore * ComputeMoreFactor(get(Stat.KeystoneElementalOverloadDamagePlusPctFinal)));
            if ((path.History & DamageTypeHistory.Cold) != 0
                && get(Stat.OccultistColdDamagePlusPctFinal) is var occultistCold and not 0)
                range = range.Scale(ComputeMoreFactor(occultistCold));
            if ((path.History & DamageTypeHistory.Chaos) != 0
                && get(Stat.OccultistChaosDamagePlusPctFinal) is var occultistChaos and not 0)
                range = range.Scale(ComputeMoreFactor(occultistChaos));
            if ((path.History & DamageTypeHistory.Chaos) != 0 && additional.ChaosMorePct != 0)
                range = range.Scale(ComputeMoreFactor(additional.ChaosMorePct));
            if ((path.History & additional.MaximumMore.History) != 0 && additional.MaximumMore.Percent != 0)
                range = range with { Max = ComputeMaxBoundScaled(range.Min, range.Max, additional.MaximumMore.Percent) };
            result = result.Add(path.Type, range, trackPhysicalOrigin && (path.History & DamageTypeHistory.Physical) != 0);
        }
        // WithCharges expands increases and additions, but leaves more multipliers separate. Spell portions retain
        // their existing aura/charge factor grouping before support scaling; attack packets receive the common
        // multiplier here. Both routes apply it once. Rage remains outside this resolver in the attack caller.
        if (skillTypes?.Contains(32) == true || skillTypes?.Contains(35) == true)
            result = result.Scale(Math.Max(0, 1 + get(Stat.SkitterbotsTrapMineDamagePlusPctFinal) / 100.0));
        // Ritual of Awakening: "3% more Damage per Summoned Totem", the count the server sends (Hierophant). Here, not
        // per hit, so the skill's damage stats (its tooltip) carry it too; a totem's hits read its owner's stats.
        if (get(Stat.HierophantPassiveDamagePlusPctFinalPerTotem) is var perTotem and not 0)
            result = result.Scale(ComputePerCountMore(perTotem, get(Stat.NumberOfActiveTotems)));
        // Aspect of Carnage (Berserker 40% / Ascendant 15%): "X% more Damage".
        if (DamageStats.HeraldOfTheHiveMore(get) is var hiveMore and not 1) result = result.Scale(hiveMore);
        if (get(Stat.BerserkerDamagePlusPctFinal) is var berserkerMore and not 0)
            result = result.Scale(Math.Max(0, 1 + berserkerMore / 100.0));
        // Quill Rain: "30% less Damage" (unique_quill_rain_damage_+%_final).
        if (DamageStats.QuillRainMore(get) is var quillRainMore and not 1) result = result.Scale(quillRainMore);
        // Trickster Polymath: "3% more Damage for each different type of Mastery you have Allocated" (1% Ascendant).
        if (get(Stat.TricksterDamagePlusPctFinalPerDifferentMastery) is var perMastery and not 0)
            result = result.Scale(ComputePerCountMore(perMastery, get(Stat.NumberOfDifferentMasteries)));
        // Saboteur Perfect Crime: triggered spells from Triggerbots deal less damage.
        if (spell && supportTypes.Contains(36) && get(Stat.TriggeredSkillsTriggerFromTriggerbots) != 0
            && get(Stat.TriggerbotsDamagePlusPctFinalWithTriggeredSpells) is var triggerbotMore and not 0)
            result = result.Scale(Math.Max(0, 1 + triggerbotMore / 100.0));
        if (spell) result = GameEvents.WithSpellHit(result, get, supportTypes);
        double essenceLowLife = DamageStats.EssenceLowLifeMore(get);
        if (essenceLowLife != 1) result = result.Scale(essenceLowLife);
        if (attack && additional.AttackMorePct is int attackMore and not 0)
            result = result.Scale(Math.Max(0, 1 + attackMore / 100d));
        // Black Zenith is hit damage only. Ailments resolve independently from the unscaled raw skill damage.
        if (get(Stat.UniqueEbbAndFlowSupportHitDamagePlusPctFinal) is int zenithMore and not 0)
            result = result.Scale(Math.Max(0, 1 + zenithMore / 100d));
        double final = (spell ? 1 : charges) * DamageStats.ElementalMore(get(Stat.EnfeebleDamagePlusPctFinal))
            * DamageStats.ElementalMore(get(Stat.MapPlayersDamagePlusPctFinalPerEquippedItem));
        return final == 1 ? result : result.Scale(final);
    }

    public static Func<int, int, int, int, bool, bool, bool, int, bool, int, double, double>? SpellDamageMoreFormula;
    public static Func<int, int, double, double>? PerCountMoreFormula;
    public static Func<double, int, double, double>? RyslathaBoundFormula;
    public static Func<int, double, double>? MoreFactorFormula;
    public static Func<double, double, int, double, double>? MaxBoundScaledFormula;
    public static Func<double, double, double, double, double>? SpellScaleFactorFormula;

    public static double ComputeMoreFactor(int pct)
    {
        double code = Math.Max(0, 1 + pct / 100.0);
        return MoreFactorFormula is { } f ? f(pct, code) : code;
    }

    public static double ComputeMaxBoundScaled(double minVal, double maxVal, int maxMorePct)
    {
        double code = Math.Max(minVal, maxVal * Math.Max(0, 100d + maxMorePct) / 100d);
        return MaxBoundScaledFormula is { } f ? f(minVal, maxVal, maxMorePct, code) : code;
    }

    public static double ComputeSpellScaleFactor(double increased, double spellMore, double charges)
    {
        double code = Math.Max(0, 1 + increased / 100.0) * (spellMore * charges);
        return SpellScaleFactorFormula is { } f ? f(increased, spellMore, charges, code) : code;
    }

    public static double ComputePerCountMore(int perUnit, int count)
    {
        double code = perUnit == 0 ? 1 : Math.Max(0, 1 + (double)perUnit * count / 100);
        return PerCountMoreFormula is { } f ? f(perUnit, count, code) : code;
    }

    public static double ComputeRyslathaBound(double value, int morePct)
    {
        double code = value * Math.Max(0, 100d + morePct) / 100d;
        return RyslathaBoundFormula is { } f ? f(value, morePct, code) : code;
    }

    public static double ComputeSpellDamageMore(int auraMore, int rfMore, int vrfMore, int surgeMore,
        bool painAttune, bool lowLife, bool rageSpell, int rageMore, bool isLightning, int wrathMore)
    {
        double code = Math.Max(0, 1 + auraMore / 100.0)
            * Math.Max(0, 1 + rfMore / 100.0)
            * Math.Max(0, 1 + vrfMore / 100.0)
            * Math.Max(0, 1 + surgeMore / 100.0)
            * (painAttune && lowLife ? 1.3 : 1)
            * (rageSpell ? Math.Max(0, 1 + rageMore / 100.0) : 1)
            * (isLightning ? Math.Max(0, 1 + wrathMore / 100.0) : 1);
        return SpellDamageMoreFormula is { } f
            ? f(auraMore, rfMore, vrfMore, surgeMore, painAttune, lowLife, rageSpell, rageMore, isLightning, wrathMore, code)
            : code;
    }

    /// <summary>The caster's spell damage multipliers, including those inherited through conversion.</summary>
    public static double SpellDamageMore(Func<uint, int> get, DamageTypeHistory history) =>
        ComputeSpellDamageMore(
            get(Stat.SpellDamageAuraSpellDamagePlusPctFinal),
            get(Stat.RighteousFireSpellDamagePlusPctFinal),
            get(Stat.VaalRighteousFireSpellDamagePlusPctFinal),
            get(Stat.SpellDamagePlusPctFinalFromArcaneSurge),
            get(Stat.KeystonePainAttunement) != 0,
            get(Stat.OnLowLife) != 0,
            get(Stat.RageGrantsSpellDamageInstead) != 0,
            get(Stat.AttackDamagePlusPctFinalFromRage),
            (history & DamageTypeHistory.Lightning) != 0,
            get(Stat.WrathAuraSpellLightningDamagePlusPctFinal));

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
    public (DamageTypeHistory History, int Percent) MaximumMore { get; init; }
    public int AttackMorePct { get; init; }
    public int Fire { get; init; }
    public int Cold { get; init; }
    public int Lightning { get; init; }
    public int Chaos { get; init; }
    public int ChaosMorePct { get; init; }
}
