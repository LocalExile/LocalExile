using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class ItemModPoolPlayerState
    {
        public double NextTakeCritFlaskChargeAt = double.NegativeInfinity;
        public long HierophantArcaneSurgeManaSpent;
        public double HierophantArcaneSurgeUntil = double.NegativeInfinity;
    }

    static readonly Store<Player, ItemModPoolPlayerState> ItemModPoolPlayers = new();
    static ItemModPoolPlayerState ItemModPoolStateOf(Player player) => ItemModPoolPlayers.GetValue(player, static _ => new());

    public const double TakeCritFlaskCooldownSeconds = 0.1;
    public const double FlaskHinderNearbyRadius = 60.0;
    public const double FlaskHinderDurationSeconds = 4.0;
    public const double HierophantArcaneSurgeDurationSeconds = 4.0;

    static readonly string[] ItemModPoolCurseDmgInputs = ["per_curse", "curse_count"],
        ItemModPoolPhysFireResInputs = ["reserved_pct", "per_pct"],
        ItemModPoolLifeDegenInputs = ["max_life", "pct_per_min", "in_grace"],
        ItemModPoolEsDegenInputs = ["max_es", "pct_per_min", "in_grace"],
        ItemModPoolColdFrenzyInputs = ["per_charge", "frenzy_charges"],
        ItemModPoolLoseManaInputs = ["max_mana"],
        ItemModPoolEnemyPhysChaosLeechInputs = ["phys", "phys_pm", "chaos", "chaos_pm"],
        ItemModPoolAbyssJewelScaleInputs = ["base_value", "effect_pct"];

    static (int Version, Formula? CurseDmg, Formula? PhysFireRes, Formula? LifeDegen, Formula? EsDegen,
        Formula? ColdFrenzy, Formula? LoseMana, Formula? EnemyLeech, Formula? AbyssScale) _wave11Formulas =
        (-1, null, null, null, null, null, null, null, null);

    static (int Version, Formula? CurseDmg, Formula? PhysFireRes, Formula? LifeDegen, Formula? EsDegen,
        Formula? ColdFrenzy, Formula? LoseMana, Formula? EnemyLeech, Formula? AbyssScale) ItemModPoolFormulas()
    {
        var cached = _wave11Formulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v,
            Quantities.For("wave11_damage_vs_cursed_per_curse", ItemModPoolCurseDmgInputs),
            Quantities.For("wave11_phys_as_fire_per_life_reserved", ItemModPoolPhysFireResInputs),
            Quantities.For("wave11_life_degen_per_second", ItemModPoolLifeDegenInputs, inDoubles: true),
            Quantities.For("wave11_es_degen_per_second", ItemModPoolEsDegenInputs, inDoubles: true),
            Quantities.For("wave11_cold_taken_per_frenzy", ItemModPoolColdFrenzyInputs),
            Quantities.For("wave11_lose_10pct_max_mana", ItemModPoolLoseManaInputs),
            Quantities.For("wave11_enemy_phys_chaos_leech", ItemModPoolEnemyPhysChaosLeechInputs, inDoubles: true),
            Quantities.For("wave11_abyss_jewel_scaled_stat", ItemModPoolAbyssJewelScaleInputs));
        _wave11Formulas = cached;
        return cached;
    }

    public static int ComputeDamageVsCursedPerCurse(int perCursePct, int activeCurseCount)
    {
        int code = (int)Math.Clamp((long)perCursePct * Math.Max(0, activeCurseCount), int.MinValue, int.MaxValue);
        return ItemModPoolFormulas().CurseDmg is { } f
            ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [perCursePct, activeCurseCount]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputePhysAsFirePerLifeReserved(int reservedLifePct, int perPct)
    {
        int code = perPct <= 0 ? 0 : Math.Max(0, reservedLifePct) / perPct;
        return ItemModPoolFormulas().PhysFireRes is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [reservedLifePct, perPct])), 0, int.MaxValue) : code;
    }

    public static double ComputeLifeDegenPerSecondNotInGrace(uint maxLife, int pctPerMinute, bool inGrace)
    {
        double code = inGrace || pctPerMinute <= 0 || maxLife == 0 ? 0d : maxLife * (double)pctPerMinute / 6000d;
        return ItemModPoolFormulas().LifeDegen is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [maxLife, pctPerMinute, inGrace ? 1 : 0])) : code;
    }

    public static double ComputeEsDegenPerSecondNotInGrace(uint maxEs, int pctPerMinute, bool inGrace)
    {
        double code = inGrace || pctPerMinute <= 0 || maxEs == 0 ? 0d : maxEs * (double)pctPerMinute / 6000d;
        return ItemModPoolFormulas().EsDegen is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [maxEs, pctPerMinute, inGrace ? 1 : 0])) : code;
    }

    public static int ComputeColdTakenPerFrenzy(int perCharge, int frenzyCharges)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perCharge) * Math.Max(0, frenzyCharges), 0, int.MaxValue);
        return ItemModPoolFormulas().ColdFrenzy is { } f
            ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [perCharge, frenzyCharges]), MidpointRounding.AwayFromZero), 0, int.MaxValue) : code;
    }

    public static int ComputeLose10PctMaxMana(uint maxMana)
    {
        int code = (int)((long)maxMana * 10L / 100L);
        return ItemModPoolFormulas().LoseMana is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [maxMana])), 0, int.MaxValue) : code;
    }

    public static double ComputeEnemyPhysChaosLeech(double physical, int physPermyriad, double chaos, int chaosPermyriad)
    {
        double code = Math.Max(0d, physical) * Math.Max(0, physPermyriad) / 10_000d
            + Math.Max(0d, chaos) * Math.Max(0, chaosPermyriad) / 10_000d;
        return ItemModPoolFormulas().EnemyLeech is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [physical, physPermyriad, chaos, chaosPermyriad])) : code;
    }

    public static int ComputeAbyssJewelScaledStat(int baseValue, int effectPct)
    {
        int code = (int)Math.Clamp((long)baseValue * Math.Max(0L, 100L + effectPct) / 100L, int.MinValue, int.MaxValue);
        return ItemModPoolFormulas().AbyssScale is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [baseValue, effectPct])), int.MinValue, int.MaxValue) : code;
    }

    /// <summary>Abyss Jewel / Synthesised mods: identifies monsters originating from Abyss encounters.</summary>
    public static bool IsAbyssalMonster(SpawnedMonster monster)
    {
        string? id = monster.Variety?.Id ?? monster.Label;
        return id is not null && id.Contains("Abyss", StringComparison.OrdinalIgnoreCase);
    }

    public static int AbyssalDamageIncrease(IReadOnlyDictionary<uint, int> stats, SpawnedMonster target) =>
        IsAbyssalMonster(target) ? stats.GetValueOrDefault(Stat.DamagePlusPctVsAbyssalMonsters) : 0;

    public static int AbyssalMinionDamageIncrease(IReadOnlyDictionary<uint, int> stats, SpawnedMonster target) =>
        IsAbyssalMonster(target) ? stats.GetValueOrDefault(Stat.MinionDamagePlusPctVsAbyssalMonsters) : 0;

    public static int AbyssalPhysicalReductionPct(IReadOnlyDictionary<uint, int> stats, SpawnedMonster attacker) =>
        IsAbyssalMonster(attacker) ? stats.GetValueOrDefault(Stat.AdditionalPhysicalDamageReductionPctVsAbyssalMonsters) : 0;

    /// <summary>Abyss Jewel mod: "Enemies you Wither have X% to all Resistances" (negative value lowers enemy res while Withered).</summary>
    public static int WitherEnemyAllResistancesDelta(IReadOnlyDictionary<uint, int> stats, SpawnedMonster target, double now)
    {
        int delta = stats.GetValueOrDefault(Stat.EnemiesYouWitherHaveAllResistancesPct);
        if (delta == 0 || ReadWithered(target, now).Count <= 0) return 0;
        return delta;
    }

    /// <summary>Flask suffix: "X% chance to Hinder nearby Enemies for 4 seconds on use if not on Full Mana".</summary>
    public static int TryFlaskHinderNearbyLocked(Player player, GameArea area, IReadOnlyDictionary<uint, int> localFlaskStats,
        double now, Random? rng = null)
    {
        int chance = localFlaskStats.GetValueOrDefault(Stat.LocalFlaskHinderNearbyEnemiesPctFor4SecondsIfNotOnFullMana);
        if (chance <= 0 || player.PlayerMana >= player.Pools.Mana) return 0;
        var pos = player.Walk.Position(now);
        var random = rng ?? AreaRng(player);
        int hindered = 0;
        foreach (var (_, m) in area.MonstersNear(pos, (int)FlaskHinderNearbyRadius))
        {
            if (!m.Hostile || m.Dead || m.Life == 0) continue;
            if (m.Effects[Stat.YouCannotBeHindered] != 0 || m.Effects[Stat.ImmuneToHinder] != 0) continue;
            if (!RandomRolls.Chance(chance, 100, random)) continue;
            m.HinderedUntil = Math.Max(m.HinderedUntil, now + FlaskHinderDurationSeconds);
            m.PresentationChanged?.Invoke();
            hindered++;
        }
        return hindered;
    }

    /// <summary>Flask prefix: "Gain 1 Charge when you take a Critical Strike" (Masochist's/Flagellant's, 100ms internal cooldown).</summary>
    public static bool TryFlaskRechargeOnTakeCritLocked(Player player, IReadOnlyDictionary<uint, int> localFlaskStats, double now)
    {
        if (localFlaskStats.GetValueOrDefault(Stat.LocalRechargeOnTakeCrit) <= 0) return false;
        var st = ItemModPoolStateOf(player);
        if (now < st.NextTakeCritFlaskChargeAt) return false;
        st.NextTakeCritFlaskChargeAt = now + TakeCritFlaskCooldownSeconds;
        return true;
    }

    /// <summary>Legacy flask mod: life leech % while healing from flask.</summary>
    public static int LegacyFlaskLifeLeechWhileHealingPct(IReadOnlyDictionary<uint, int> localFlaskStats) =>
        Math.Max(0, localFlaskStats.GetValueOrDefault(Stat.OldDoNotUseLocalFlaskLifeLeechPctWhileHealing));

    /// <summary>Synthesised / Animated Guardian implicit: equipped item drops on death instead of being destroyed.</summary>
    public static bool AnimateGuardianDropsItemOnDeath(IReadOnlyDictionary<uint, int> localItemStats) =>
        localItemStats.GetValueOrDefault(Stat.LocalItemDropsOnDeathIfEquippedByAnimateArmour) != 0;

    /// <summary>Elder weapon mod: "X% chance for Poisons inflicted with this Weapon to deal 100% more Damage".</summary>
    public static double RollWeaponDoublePoisonFactor(IReadOnlyDictionary<uint, int> localWeaponStats, Random rng) =>
        localWeaponStats.GetValueOrDefault(Stat.LocalChanceForPoisonDamagePlus100PctFinalInflictedWithThisWeapon) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng) ? 2.0 : 1.0;

    /// <summary>Elder weapon mod: "X% chance for Bleeding inflicted with this Weapon to deal 100% more Damage".</summary>
    public static double RollWeaponDoubleBleedingFactor(IReadOnlyDictionary<uint, int> localWeaponStats, Random rng) =>
        localWeaponStats.GetValueOrDefault(Stat.LocalChanceForBleedingDamagePlus100PctFinalInflictedWithThisWeapon) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng) ? 2.0 : 1.0;

    /// <summary>Essence of Hysteria weapon mod: chance to cast Fire Burst on Hit.</summary>
    public static int EssenceFireBurstOnHitChance(IReadOnlyDictionary<uint, int> localWeaponStats) =>
        Math.Clamp(localWeaponStats.GetValueOrDefault(Stat.LocalDisplayFireBurstOnHitPct), 0, 100);

    /// <summary>Essence of Horror / Hysteria buff parameters.</summary>
    public static (int EleTakenPct, int GroundFireDps, double GroundFireSeconds) EssenceBuffParams(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.EssenceBuffElementalDamageTakenPlusPct),
         stats.GetValueOrDefault(Stat.EssenceBuffGroundFireDamageToDealPerSecond),
         Math.Max(0, stats.GetValueOrDefault(Stat.EssenceBuffGroundFireDurationMs)) / 1000d);

    /// <summary>Rare item mod: "X% increased Damage with Hits and Ailments against Cursed Enemies per Curse on Enemy".</summary>
    public static int DamageVsCursedEnemiesBonusPct(IReadOnlyDictionary<uint, int> stats, SpawnedMonster target, double now)
    {
        int perCurse = stats.GetValueOrDefault(Stat.DamageVsCursedEnemiesPerEnemyCursePlusPct);
        if (perCurse == 0 || !target.HasCurses) return 0;
        int active = 0;
        foreach (var c in target.Curses.All.Values)
            if (c.Until > now) active++;
        return ComputeDamageVsCursedPerCurse(perCurse, active);
    }

    /// <summary>Rare boots mod: "X% increased Movement Speed while on Burning, Chilled or Shocked Ground".</summary>
    public static int MovementSpeedOnElementalGroundPct(IReadOnlyDictionary<uint, int> stats, bool onElementalGround) =>
        onElementalGround ? stats.GetValueOrDefault(Stat.MovementSpeedPlusPctWhileOnBurningChilledShockedGround) : 0;

    /// <summary>Rare mod: "Projectiles Chain any number of additional times when at Close Range".</summary>
    public static bool HasCloseRangeInfiniteChain(IReadOnlyDictionary<uint, int> stats, double distanceCells) =>
        stats.GetValueOrDefault(Stat.ProjectilesChainAnyNumberOfAdditionalTimesAtCloseRange) != 0
        && TargetAccuracy.InCloseRange(distanceCells);

    /// <summary>Left-ring slot mod: Anticipation / Rapid Fire count bonus.</summary>
    public static int LeftRingAnticipationRapidFireCount(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, stats.GetValueOrDefault(Stat.LocalLeftRingSlotSupportAnticipationRapidFireCount));

    /// <summary>Belt/Item mod: "Magic Utility Flasks gain X% increased Effect if no Flasks are adjacent".</summary>
    public static int MagicFlaskEffectNoAdjacentBonusPct(IReadOnlyDictionary<uint, int> stats, bool hasAdjacentFlask) =>
        !hasAdjacentFlask ? stats.GetValueOrDefault(Stat.MagicFlaskEffectPlusPctIfNoFlasksAdjacent) : 0;

    /// <summary>Unleash / Seal mod: "X% increased Spell Critical Strike Chance if you've removed the maximum number of Seals".</summary>
    public static int UnleashMaxSealsCritChancePct(IReadOnlyDictionary<uint, int> stats, bool removedMaxSeals) =>
        removedMaxSeals ? stats.GetValueOrDefault(Stat.SpellCriticalStrikeChancePlusPctIfRemovedMaximumNumberOfSeals) : 0;

    /// <summary>Rare mod: elemental resistance cannot be penetrated by enemy hits.</summary>
    public static bool PlayerResistanceCannotBePenetrated(IReadOnlyDictionary<uint, int> stats, DamageType type) => type switch
    {
        DamageType.Fire => stats.GetValueOrDefault(Stat.FireResistanceCannotBePenetrated) != 0,
        DamageType.Cold => stats.GetValueOrDefault(Stat.ColdResistanceCannotBePenetrated) != 0,
        DamageType.Lightning => stats.GetValueOrDefault(Stat.LightningResistanceCannotBePenetrated) != 0,
        _ => false,
    };

    /// <summary>Hierophant / Rare mod: "Gain Arcane Surge after Spending a total of X Mana".</summary>
    public static bool StepHierophantArcaneSurgeManaSpendLocked(Player player, IReadOnlyDictionary<uint, int> stats, int manaSpent, double now)
    {
        int threshold = stats.GetValueOrDefault(Stat.HierophantGainArcaneSurgeOnManaUseThreshold);
        if (threshold <= 0 || manaSpent <= 0) return false;
        var st = ItemModPoolStateOf(player);
        st.HierophantArcaneSurgeManaSpent += manaSpent;
        if (st.HierophantArcaneSurgeManaSpent < threshold) return false;
        st.HierophantArcaneSurgeManaSpent %= threshold;
        st.HierophantArcaneSurgeUntil = Math.Max(st.HierophantArcaneSurgeUntil, now + HierophantArcaneSurgeDurationSeconds);
        return true;
    }

    public static bool HasHierophantManaSpendArcaneSurge(Player player, double now) =>
        ItemModPoolPlayers.TryGetValue(player, out var st) && st.HierophantArcaneSurgeUntil > now;

    /// <summary>Weapon mod: "Gain 1% of Physical Damage as Extra Fire Damage per X% of Life Reserved".</summary>
    public static int LocalPhysAsExtraFirePerLifeReservedPct(IReadOnlyDictionary<uint, int> localStats, int reservedLifePct) =>
        ComputePhysAsFirePerLifeReserved(reservedLifePct,
            localStats.GetValueOrDefault(Stat.Local1PctOfPhysicalToAddAsFireDamagePerXPctLifeReserved));

    public enum AbyssJewelKind { Searching, Murderous, Hypnotic, Ghastly }

    /// <summary>Socketed Abyss Jewel effect bonus % by rarity (Magic/Rare) and jewel kind (Searching/Murderous/Hypnotic/Ghastly).</summary>
    public static int SocketedAbyssJewelEffectBonusPct(IReadOnlyDictionary<uint, int> containerLocalStats, bool isRare, AbyssJewelKind kind)
    {
        uint stat = (isRare, kind) switch
        {
            (false, AbyssJewelKind.Searching) => Stat.LocalSocketedMagicSearchingJewelEffectPlusPct,
            (false, AbyssJewelKind.Murderous) => Stat.LocalSocketedMagicMurderousJewelEffectPlusPct,
            (false, AbyssJewelKind.Hypnotic) => Stat.LocalSocketedMagicHypnoticJewelEffectPlusPct,
            (false, AbyssJewelKind.Ghastly) => Stat.LocalSocketedMagicGhastlyJewelEffectPlusPct,
            (true, AbyssJewelKind.Searching) => Stat.LocalSocketedRareSearchingJewelEffectPlusPct,
            (true, AbyssJewelKind.Murderous) => Stat.LocalSocketedRareMurderousJewelEffectPlusPct,
            (true, AbyssJewelKind.Hypnotic) => Stat.LocalSocketedRareHypnoticJewelEffectPlusPct,
            (true, AbyssJewelKind.Ghastly) => Stat.LocalSocketedRareGhastlyJewelEffectPlusPct,
            _ => 0,
        };
        return stat == 0 ? 0 : containerLocalStats.GetValueOrDefault(stat);
    }

    /// <summary>Kalandra reflected negative mods: Life & ES degeneration % per minute when not in area grace period.</summary>
    public static double PlayerLifeDegenPerSecondNotInGrace(IReadOnlyDictionary<uint, int> stats, uint maxLife, bool inGrace) =>
        ComputeLifeDegenPerSecondNotInGrace(maxLife, stats.GetValueOrDefault(Stat.LifeDegenerationPctPerMinuteNotInGrace), inGrace);

    public static double PlayerEsDegenPerSecondNotInGrace(IReadOnlyDictionary<uint, int> stats, uint maxEs, bool inGrace) =>
        ComputeEsDegenPerSecondNotInGrace(maxEs, stats.GetValueOrDefault(Stat.EnergyShieldDegenerationPctPerMinuteNotInGrace), inGrace);

    /// <summary>Kalandra reflected negative mod: enemies gain X% of physical damage as extra fire damage against you.</summary>
    public static int EnemyPhysicalAsExtraFireVsSelfPct(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, stats.GetValueOrDefault(Stat.EnemyPhysicalDamagePctAsExtraFireVsYou));

    /// <summary>Kalandra reflected negative mod: flat added cold damage taken per Frenzy Charge.</summary>
    public static DamageRange SelfAddedColdDamageTakenPerFrenzy(IReadOnlyDictionary<uint, int> stats, int currentFrenzyCharges)
    {
        int min = ComputeColdTakenPerFrenzy(stats.GetValueOrDefault(Stat.FromSelfMinimumAddedColdDamageTakenPerFrenzyCharge), currentFrenzyCharges);
        int max = Math.Max(min, ComputeColdTakenPerFrenzy(stats.GetValueOrDefault(Stat.FromSelfMaximumAddedColdDamageTakenPerFrenzyCharge), currentFrenzyCharges));
        return new(min, max);
    }

    /// <summary>Kalandra reflected negative mod: X% chance to lose 10% of maximum mana on skill use.</summary>
    public static int RollLose10PctMaxManaOnSkillUse(IReadOnlyDictionary<uint, int> stats, uint maxMana, Random rng) =>
        stats.GetValueOrDefault(Stat.Lose10PctOfMaximumManaOnSkillUsePctChance) is > 0 and int chance
        && RandomRolls.Chance(chance, 100, rng) ? ComputeLose10PctMaxMana(maxMana) : 0;

    /// <summary>Kalandra reflected negative mods: enemy life leeched from physical or chaos damage dealt to you.</summary>
    public static double EnemyPhysChaosLeechFromPlayerHit(double physDamage, double chaosDamage, IReadOnlyDictionary<uint, int> stats) =>
        ComputeEnemyPhysChaosLeech(
            physDamage, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromPhysicalDamagePermyriad),
            chaosDamage, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromChaosDamagePermyriad));
}
