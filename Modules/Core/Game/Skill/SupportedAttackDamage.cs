using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;


public static class SupportedAttackDamage
{
    const uint ColdPerDexterityMin = Stat.AttacksWithThisWeaponMinimumAddedColdDamagePer10Dexterity,
        ColdPerDexterityMax = Stat.AttacksWithThisWeaponMaximumAddedColdDamagePer10Dexterity,
        EphemeralEdgeLightningFromEs = Stat.EphemeralEdgeMaximumLightningDamageFromEsPct;

    static readonly (DamageType Type, uint Min, uint Max)[] WandAddedRanges =
    [
        (DamageType.Physical, Stat.Of("attack_minimum_added_physical_damage_with_wands"), Stat.Of("attack_maximum_added_physical_damage_with_wands")),
        (DamageType.Lightning, Stat.Of("attack_minimum_added_lightning_damage_with_wand"), Stat.Of("attack_maximum_added_lightning_damage_with_wand")),
        (DamageType.Cold, Stat.Of("attack_minimum_added_cold_damage_with_wand"), Stat.Of("attack_maximum_added_cold_damage_with_wand")),
        (DamageType.Fire, Stat.Of("attack_minimum_added_fire_damage_with_wand"), Stat.Of("attack_maximum_added_fire_damage_with_wand")),
    ];

    static readonly (string Family, (DamageType Type, uint Min, uint Max)[] Ranges)[] MeleeFamilyAddedRanges =
    [
        ("claw", [.. DamageTypes.ConversionOrder.Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_claws"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_claws")))]),
        ("dagger", [.. DamageTypes.ConversionOrder.Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_daggers"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_daggers")))]),
        ("axe", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_axes"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_axes")))]),
        ("sword", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_swords"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_swords")))]),
        ("mace", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_maces"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_maces")))]),
        ("staff", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_staves"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_staves")))]),
    ];

    static bool MatchesMeleeFamily(SkillCatalog.Unarmed weapon, string family) => family switch
    {
        "claw" => WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw"),
        "dagger" => WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Dagger") || weapon.ItemClass == "Rune Dagger",
        "axe" => WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "One Hand Axe") || weapon.ItemClass == "Two Hand Axe",
        "sword" => WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "One Hand Sword")
            || weapon.ItemClass is "Thrusting One Hand Sword" or "Two Hand Sword",
        "mace" => WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "One Hand Mace")
            || weapon.ItemClass is "Two Hand Mace" or "Sceptre",
        "staff" => weapon.ItemClass is "Staff" or "Warstaff",
        _ => false,
    };

    static readonly (DamageType Type, uint Min1, uint Min2, uint Max1, uint Max2)[] BowAddedRanges =
        [.. DamageTypes.ConversionOrder.Select(t => (t,
            Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_bow"),
            Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_bows"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_bow"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_bows")))];

    static readonly uint[] WeaponScopedStats =
    [
        // IsWeaponLocal but not IsLocal. Lightning per Dexterity already comes from ItemModStats.Local.
        ColdPerDexterityMin, ColdPerDexterityMax,
        Stat.AttackMinimumAddedFireDamagePer10Strength, Stat.AttackMaximumAddedFireDamagePer10Strength,
        Stat.AttackMinimumAddedLightningDamagePer10Int, Stat.AttackMaximumAddedLightningDamagePer10Int,
        Stat.WeaponPhysicalDamagePctToAddAsEachElement,
        Stat.WeaponPhysicalDamagePctToAddAsRandomElement, Stat.LocalPhysicalDamagePctToConvertToARandomElement,
        Stat.HitsHaveCriticalStrikeMultiplerPlusPerMonsterPower, Stat.HitsHaveLeechPctIsInstantPerMonsterPower,
        Stat.LocalAttacksWithThisWeaponElementalDamagePlusPct, Stat.LocalHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance,
        Stat.UniqueAttacksFireXAdditionalProjectilesWhileInOffHand,
        Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons, Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons,
        Stat.GhostCutlassMeleeDamagePlusPctFinalWhileBurning, Stat.UniqueIgniteChancePctWhenInMainHand,
        Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies, Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies,
    ];

    internal sealed record WeaponSourcesCacheEntry(long ModRevision, long ExtraRevision, int QuantityVersion, long ConditionRevision,
        LeagueRuntime? League, IReadOnlyDictionary<uint, int> Sources, bool HasConditionalLocal);

    static readonly RuleTable<ModCatalog, System.Runtime.CompilerServices.ConditionalWeakTable<Item, WeaponSourcesCacheEntry>> WeaponSourcesCache = new();

    internal static WeaponSourcesCacheEntry WeaponSourcesEntry(Item item, ModCatalog mods)
    {
        var byItem = WeaponSourcesCache.GetOrCreateValue(mods);
        long modRev = mods.Revision;
        long extraRev = GameEvents.ItemExtraMods.Revision;
        int qtyVer = Quantities.Version;
        long condRev = StatConditions.TableRevision;
        LeagueRuntime? league = (GameEvents.ItemExtraMods.Any || Quantities.HasOverrides || StatConditions.HasOverlays)
            ? ((Program.ViewOf.Value ?? Program.ActingPlayer.Value) is { } p ? Program.LeagueFor(p) : GameArea.Current?.League)
            : null;
        if (byItem.TryGetValue(item, out var cached)
            && cached.ModRevision == modRev && cached.ExtraRevision == extraRev
            && cached.QuantityVersion == qtyVer && cached.ConditionRevision == condRev
            && ReferenceEquals(cached.League, league))
            return cached;
        var local = ItemModStats.LocalReadOnly(item, mods);
        bool hasConditionalLocal = false;
        foreach (uint key in local.Keys)
            if (StatConditions.PlainOf(key, Program.Stats.Name(key)) is not null) { hasConditionalLocal = true; break; }
        var sources = new Dictionary<uint, int>(local);
        var other = Game.PlainItemSum(item, mods);
        for (int i = 0; i < WeaponScopedStats.Length; i++)
            if (other.TryGetValue(WeaponScopedStats[i], out int value)) sources[WeaponScopedStats[i]] = value;
        var entry = new WeaponSourcesCacheEntry(modRev, extraRev, qtyVer, condRev, league, sources.ToFrozenDictionary(), hasConditionalLocal);
        byItem.AddOrUpdate(item, entry);
        return entry;
    }

    // These weapon-scoped stats belong to attacks by their source hand; base weapon construction reads the local packet.
    public static IReadOnlyDictionary<uint, int> WeaponSources(Item item, ModCatalog mods) =>
        WeaponSourcesEntry(item, mods).Sources;

    public static Dictionary<uint, int> WeaponSources(Item item, ModCatalog mods,
        StatConditions.Subject subject, Func<string, bool>? statExists = null)
    {
        var sources = ItemModStats.Sum([item], mods, local: true, subject: subject, statExists: statExists);
        var other = ItemModStats.Sum([item], mods, local: false, subject: subject);
        for (int i = 0; i < WeaponScopedStats.Length; i++)
            if (other.TryGetValue(WeaponScopedStats[i], out int value)) sources[WeaponScopedStats[i]] = value;
        return sources;
    }

    // The tree's "with <weapon type>" rows for the attacking hand (issue #1102, batch 1), including ModParser's
    // "with Claws" (Claw + Hit, not an ailment increase). WeaponTypeDamage reads the hand's family through
    // WeaponIdentity, so a weapon that counts as all one-hand melee types (Varunastra) takes every family's row.
    public static int WeaponIncrease(SkillCatalog.Unarmed weapon, Func<uint, int> get) =>
        WeaponIncrease(weapon, get, melee: false);

    public static int WeaponIncrease(SkillCatalog.Unarmed weapon, Func<uint, int> get, bool melee) =>
        WeaponIncrease(weapon, get, skillProjectileSpeed: 0, melee: melee);

    internal static int WeaponIncrease(SkillCatalog.Unarmed weapon, Func<uint, int> get, int skillProjectileSpeed, bool melee)
    {
        int increased = WeaponTypeDamage.Any(weapon, get, melee);
        if (weapon.UnlinkedSockets > 0 && WeaponTypeDamage.TwoHanded(weapon.ItemClass))
            increased = ActorScale.Saturate((long)increased
                + (long)weapon.UnlinkedSockets * get(Stat.TwoHandedAttackDamagePlusPctPerUnlinkedSocketOnWeapon));
        if (get(Stat.ClawDamagePlusPctWhileOnLowLife) is int lowLifeClaw and not 0 && get(Stat.OnLowLife) != 0
            && (WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw")
                || WeaponTypeDamage.AppliesClawDamage(weapon, get, melee)))
            increased = ActorScale.Saturate((long)increased + lowLifeClaw);
        if (weapon.Bow && get(Stat.ArrowSpeedAdditiveModifiersAlsoApplyToBowDamage) != 0)
            increased = ActorScale.Saturate((long)increased + get(Stat.ProjectileSpeedPlusPct) + skillProjectileSpeed);
        return increased;
    }

    public static void AddWandGains(DamageConversion conversion, Func<uint, int> get)
    {
        conversion.AddGain(DamageType.Physical, DamageType.Fire, Math.Max(0, get(Stat.WandPhysicalDamagePctToAddAsFire)));
        conversion.AddGain(DamageType.Physical, DamageType.Cold, Math.Max(0, get(Stat.WandPhysicalDamagePctToAddAsCold)));
        conversion.AddGain(DamageType.Physical, DamageType.Lightning, Math.Max(0, get(Stat.WandPhysicalDamagePctToAddAsLightning)));
        conversion.AddGain(DamageType.Physical, DamageType.Chaos, Math.Max(0, get(Stat.WandPhysicalDamagePctToAddAsChaos)));
    }

    public static DamagePacket Hit(SkillCatalog.Unarmed weapon, Func<uint, int> get, IReadOnlySet<int> types,
        AttackAccuracyProfile accuracy)
    {
        get = WeaponAttributeDamage.Read(WeaponAttributeDamage.Armed(weapon), get);
        return PlayerHitDamage.Resolve(Raw(weapon, get, accuracy, melee: types.Contains(19)), HitModifiers(weapon, get, accuracy.Rating),
            WithWeaponGains(new(), weapon, get), spell: false,
            melee: types.Contains(19), area: types.Contains(7), projectile: types.Contains(2), skillTypes: types,
            wieldingBow: weapon.Bow, wieldingWand: weapon.WieldingWand, retaliation: types.Contains(120),
            additionalIncreased: WeaponIncrease(weapon, get, types.Contains(19)), additional: WeaponTypeDamage.Of(weapon, get, types.Contains(19)));
    }

    // Fan of Blades' damage is "with" the attacking weapon, unlike its either-hand "while wielding" count.
    // Keep this in the existing projectile-hit increase bucket, so it cannot increase melee hits or ailments.
    // "Increased Projectile Attack Damage" is the same bucket for every attack.
    public static Func<uint, int> HitModifiers(SkillCatalog.Unarmed weapon, Func<uint, int> get) => HitModifiers(weapon, get, 0);

    public static Func<uint, int> HitModifiers(SkillCatalog.Unarmed weapon, Func<uint, int> get, int accuracy)
    {
        long increased = (long)get(Stat.ProjectileAttackDamagePlusPct)
            + (long)get(Stat.ProjectileAttackDamagePlusPctPer200Accuracy) * (Math.Max(0, accuracy) / 200)
            + (long)get(Stat.ProjectileAttackDamagePlusPctPer400Accuracy) * (Math.Max(0, accuracy) / 400);
        if (WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw")
            || WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Dagger") || weapon.ItemClass == "Rune Dagger")
            increased += get(Stat.ProjectileAttackDamagePlusPctWithClawOrDagger);
        int unarmedPhysical = WeaponAttributeDamage.Armed(weapon) ? 0 : get(Stat.UnarmedMeleePhysicalDamagePlusPct);
        return increased == 0 && unarmedPhysical == 0 ? get : name => name switch
        {
            Stat.ProjectileDamagePlusPct => ActorScale.Saturate(get(name) + increased),
            Stat.MeleePhysicalDamagePlusPct => ActorScale.Saturate((long)get(name) + unarmedPhysical),
            _ => get(name),
        };
    }

    /// <summary>The weapon's own damage (its local packet, or its base physical plus any local added components a
    /// test or main's ItemWeapons constructs separately) with the global added ranges, before any increase. A bow's
    /// attacks also take the items' "Adds # to # ... Damage with Bows" stats (two spellings in the tables);
    /// wands, claws and both dagger classes take their corresponding weapon-family ranges.
    /// Item-local flat additions belong to the base coefficient; weapon-scoped attribute grants take added effectiveness.</summary>
    public static DamagePacket Raw(SkillCatalog.Unarmed weapon, Func<uint, int> get, AttackAccuracyProfile accuracy,
        int baseMultiplier = 10_000, int addedEffectiveness = 10_000, bool melee = false)
    {
        var local = WeaponBase(weapon);
        var added = DamageStats.RawAdded(DamagePacket.Empty, get, spell: false, effectiveness: 1, retype: false);
        added = AddScaledAttackDamage(added, get, accuracy.Rating, melee && !WeaponAttributeDamage.Armed(weapon));
        // Added damage the rule re-types: the global ranges, the weapon-class ones, and weapon-scoped added damage (not local weapon base damage).
        var weaponRanges = DamagePacket.Empty;
        if (WeaponAttributeDamage.Armed(weapon))
            weaponRanges = weaponRanges.Add(DamageType.Physical, new(
                get(Stat.AttackMinimumAddedPhysicalDamageWithWeapons),
                get(Stat.AttackMaximumAddedPhysicalDamageWithWeapons)));
        foreach (var (family, ranges) in MeleeFamilyAddedRanges)
            if (MatchesMeleeFamily(weapon, family))
                foreach (var (type, min, max) in ranges)
                    weaponRanges = weaponRanges.Add(type, new(get(min), get(max)));
        if (weapon.WieldingWand)
            foreach (var (type, min, max) in WandAddedRanges)
                weaponRanges = weaponRanges.Add(type, new(get(min), get(max)));
        if (weapon.Bow)
            foreach (var (type, min1, min2, max1, max2) in BowAddedRanges)
            {
                var bow = new DamageRange(get(min1) + get(min2), get(max1) + get(max2));
                if (bow.Min != 0 || bow.Max != 0) weaponRanges = weaponRanges.Add(type, bow);
            }
        added = added.Add(weaponRanges);
        if (weapon.LocalSources is { } source)
        {
            void AddPerTen(DamageType type, uint min, uint max, uint attribute)
            {
                int low = source.GetValueOrDefault(min), high = source.GetValueOrDefault(max);
                if (low == 0 && high == 0) return;
                double groups = Math.Max(0, get(attribute)) / 10;
                if (groups > 0) added = added.Add(type, new(groups * low, groups * high));
            }
            AddPerTen(DamageType.Cold, ColdPerDexterityMin, ColdPerDexterityMax, Stat.Dexterity);
            AddPerTen(DamageType.Fire, Stat.AttackMinimumAddedFireDamagePer10Strength,
                Stat.AttackMaximumAddedFireDamagePer10Strength, Stat.Strength);
            AddPerTen(DamageType.Lightning, Stat.AttackMinimumAddedLightningDamagePer10Dex,
                Stat.AttackMaximumAddedLightningDamagePer10Dex, Stat.Dexterity);
            AddPerTen(DamageType.Lightning, Stat.AttackMinimumAddedLightningDamagePer10Int,
                Stat.AttackMaximumAddedLightningDamagePer10Int, Stat.Intelligence);
            int esPct = source.GetValueOrDefault(EphemeralEdgeLightningFromEs);
            if (esPct > 0 && get(Stat.MaximumEnergyShield) is int maxEnergyShield and > 0)
                added = added.Add(DamageType.Lightning, new(0, (long)maxEnergyShield * esPct / 100.0));
            int lifePct = source.GetValueOrDefault(Stat.LocalFireDamageFromLifePct);
            if (lifePct > 0 && get(Stat.MaximumLife) is int life and > 0)
            {
                double fire = (long)life * lifePct / 100.0;
                added = added.Add(DamageType.Fire, new(fire, fire));
            }
        }
        if (DamageStats.AddedRetyper(get) is { } retype) added = retype(added, spell: false, effectiveness: 1);
        return WithCoefficients(local, added, baseMultiplier, addedEffectiveness);
    }

    // Flat ranges before added effectiveness, retyping and conversion. Rating belongs
    // to this attack, before the target's rarity or distance can change its hit chance.
    public static DamagePacket AddScaledAttackDamage(DamagePacket added, Func<uint, int> get, int rating, bool unarmedMelee)
    {
        if (unarmedMelee)
        {
            added = added.Add(DamageType.Lightning, new DamageRange(
                get(Stat.AttackMinimumAddedMeleeLightningDamageWhileUnarmed),
                get(Stat.AttackMaximumAddedMeleeLightningDamageWhileUnarmed)));
            var physical = Game.HollowPalmAddedPhysical(get, melee: true, armed: false);
            if (!physical.IsZero) added = added.Add(DamageType.Physical, physical);
        }
        // Use the hand/skill's resolved rating, before target-conditional hit-chance modifiers.
        long accuracyGroups = Math.Max(0, rating) / 200;
        added = added.Add(DamageType.Lightning, new(
            accuracyGroups * (double)get(Stat.AttackMinimumAddedLightningDamagePer200AccuracyRating),
            accuracyGroups * (double)get(Stat.AttackMaximumAddedLightningDamagePer200AccuracyRating)));
        double lightRadiusIncrease = Math.Max(0, get(Stat.LightRadiusPlusPct));
        added = added.Add(DamageType.Fire, new(
            lightRadiusIncrease * get(Stat.MinimumAddedFireDamageToAttacksPer1PctLightRadius),
            lightRadiusIncrease * get(Stat.MaximumAddedFireDamageToAttacksPer1PctLightRadius)));
        return added;
    }

    static DamagePacket WeaponBase(SkillCatalog.Unarmed weapon) => weapon.LocalDamage
        ?? DamagePacket.Of(DamageType.Physical, new(weapon.MinDamage, weapon.MaxDamage)).Add(weapon.LocalAdded);

    internal static DamageConversion WithWeaponGains(DamageConversion conversion, SkillCatalog.Unarmed weapon,
        Func<uint, int>? get = null)
    {
        if (!WeaponAttributeDamage.Armed(weapon)) return conversion;
        int gain = weapon.LocalSources?.GetValueOrDefault(Stat.WeaponPhysicalDamagePctToAddAsEachElement) ?? 0;
        if (gain > 0)
            conversion.AddGain(DamageType.Physical, DamageType.Lightning, gain)
                .AddGain(DamageType.Physical, DamageType.Cold, gain)
                .AddGain(DamageType.Physical, DamageType.Fire, gain);
        int randomGain = weapon.LocalSources is not null
            ? weapon.LocalSources.GetValueOrDefault(Stat.WeaponPhysicalDamagePctToAddAsRandomElement)
            : get?.Invoke(Stat.WeaponPhysicalDamagePctToAddAsRandomElement) ?? 0;
        if (randomGain > 0) conversion.AddPhysicalRandomElementGain(randomGain);
        int randomConvert = weapon.LocalSources is not null
            ? weapon.LocalSources.GetValueOrDefault(Stat.LocalPhysicalDamagePctToConvertToARandomElement)
            : get?.Invoke(Stat.LocalPhysicalDamagePctToConvertToARandomElement) ?? 0;
        if (randomConvert <= 0 && get is not null)
            randomConvert = get(weapon.OffHand
                ? Stat.OffHandPhysicalDamagePctToConvertToARandomElement
                : Stat.MainHandPhysicalDamagePctToConvertToARandomElement);
        if (randomConvert > 0) conversion.AddPhysicalRandomElementConvert(randomConvert);
        int coldOrLightningGain = weapon.LocalSources?.GetValueOrDefault(Stat.LocalPhysicalDamagePctToGainAsColdOrLightning) ?? 0;
        if (coldOrLightningGain > 0) conversion.AddPhysicalColdOrLightningGain(coldOrLightningGain);
        if (weapon.WieldingWand && get is not null)
        {
            conversion.AddGlobal(DamageType.Physical, DamageType.Lightning, get(Stat.WandPhysicalDamagePctToConvertToLightning));
            AddWandGains(conversion, get);
        }
        return conversion;
    }

    public static DamagePacket WithCoefficients(DamagePacket local, DamagePacket added,
        int baseMultiplier, int addedEffectiveness) => Scale(local, baseMultiplier).Add(Scale(added, addedEffectiveness));

    // Multiply before dividing so integral endpoints survive later hit/panel flooring.
    static DamagePacket Scale(DamagePacket packet, int coefficient) => coefficient == 10_000 ? packet
        : packet.Select((_, range) => new(range.Min * Math.Max(0, coefficient) / 10_000.0,
            range.Max * Math.Max(0, coefficient) / 10_000.0));
}
