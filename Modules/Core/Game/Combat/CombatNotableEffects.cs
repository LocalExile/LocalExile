using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class CombatNotablePlayerState
    {
        // Cruel Retort: counts retaliation skill uses so every 4th is a guaranteed critical strike.
        public int RetaliationUseCount;

        // Prepared Response: random extra retaliation window unlocked on retaliation use.
        public double PreparedRetaliationUntil = double.NegativeInfinity;

        // Bound Flesh: Blood Phylactery pool stored from spell upfront life costs, recovered on Savage Hit.
        public int BloodPhylactery;

        // Thrill of the Kill: 4s recovery rate buff after killing an enemy affected by your degen.
        public double ThrillOfTheKillUntil = double.NegativeInfinity;
        public int ThrillOfTheKillPct;

        // Volatile Runes: tracks ward break timestamps in past 2 seconds & Ward Shatter triggers.
        public double LastWardBrokenAt = double.NegativeInfinity;
        public int WardShatterTriggers;

        // You're the crazy one!: periodic Mania pulse while affected by Glorious Madness.
        public double NextManiaPulseAt = double.NegativeInfinity;
    }

    static readonly Store<Player, CombatNotablePlayerState> CombatNotableStates = new();
    static CombatNotablePlayerState CombatNotableStateOf(Player player) => CombatNotableStates.GetValue(player, static _ => new());

    static readonly string[] BloodPhylMaxInputs = ["max_life", "max_pct"],
        BloodPhylGainInputs = ["life_spent", "per_20"],
        FarewellMoreInputs = ["reserved_pct", "per_1_pct"],
        UnlightChaosInputs = ["life_cost", "pct"];
    static (int Version, Formula? Max, Formula? Gain, Formula? Farewell, Formula? Unlight) _wave9Formulas = (-1, null, null, null, null);

    static (int Version, Formula? Max, Formula? Gain, Formula? Farewell, Formula? Unlight) CombatNotableFormulas()
    {
        var cached = _wave9Formulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v,
            Quantities.For("blood_phylactery_max", BloodPhylMaxInputs),
            Quantities.For("blood_phylactery_gain", BloodPhylGainInputs),
            Quantities.For("farewell_herald_reserved_more_pct", FarewellMoreInputs),
            Quantities.For("unlight_silhouette_added_chaos", UnlightChaosInputs));
        _wave9Formulas = cached;
        return cached;
    }

    /// <summary>Bound Flesh: maximum Blood Phylactery pool from max life and percentage stat.</summary>
    public static int ComputeBloodPhylacteryMax(uint maxLife, int maxPct)
    {
        int code = (int)Math.Clamp((long)maxLife * Math.Max(0, maxPct) / 100L, 0, int.MaxValue);
        return CombatNotableFormulas().Max is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [maxLife, maxPct]), 0, int.MaxValue) : code;
    }

    /// <summary>Bound Flesh: Blood Phylactery gained per 20 life spent on upfront spell cost.</summary>
    public static int ComputeBloodPhylacteryGain(int lifeSpent, int per20)
    {
        int code = (int)Math.Clamp((long)(Math.Max(0, lifeSpent) / 20) * Math.Max(0, per20), 0, int.MaxValue);
        return CombatNotableFormulas().Gain is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [lifeSpent, per20]), 0, int.MaxValue) : code;
    }

    /// <summary>Farewell to Flesh: more Herald buff effect per 1% reserved mana or more Herald/minion damage per 1% reserved life.</summary>
    public static int ComputeFarewellHeraldMorePct(int reservedPct, int per1Pct)
    {
        int code = ActorScale.Saturate((long)Math.Max(0, reservedPct) * per1Pct);
        return CombatNotableFormulas().Farewell is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [reservedPct, per1Pct]), int.MinValue, int.MaxValue) : code;
    }

    /// <summary>Unlight Silhouette: added chaos damage equal to #% of payable life cost.</summary>
    public static int ComputeUnlightSilhouetteAddedChaos(int lifeCost, int pct)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, lifeCost) * Math.Max(0, pct) / 100L, 0, int.MaxValue);
        return CombatNotableFormulas().Unlight is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [lifeCost, pct]), 0, int.MaxValue) : code;
    }

    /// <summary>Bound Flesh: stores Blood Phylactery when spending life on upfront spell costs.</summary>
    public static int RecordBloodPhylacterySpellLifeSpent(Player player, int lifeSpent, IReadOnlyDictionary<uint, int> stats)
    {
        int maxPct = stats.GetValueOrDefault(Stat.MaximumBloodPhylacteryPctOfLife);
        int per20 = stats.GetValueOrDefault(Stat.GainXBloodPhylacteryPer20LifeSpentOnUpfrontCostOfSpells);
        if (maxPct <= 0 || per20 <= 0 || lifeSpent <= 0) return 0;
        int cap = ComputeBloodPhylacteryMax(player.PlayerMaxLife, maxPct);
        int gain = ComputeBloodPhylacteryGain(lifeSpent, per20);
        if (cap <= 0 || gain <= 0) return 0;
        var st = CombatNotableStateOf(player);
        st.BloodPhylactery = Math.Min(cap, st.BloodPhylactery + gain);
        return st.BloodPhylactery;
    }

    public static int ActiveBloodPhylactery(Player player) =>
        CombatNotableStates.TryGetValue(player, out var st) ? st.BloodPhylactery : 0;

    /// <summary>Retaliation wheel: Cruel Retort (every 4th retaliation guaranteed crit) + Prepared Response (chance to gain random retaliation requirement).</summary>
    public static (bool GuaranteedCrit, bool GainedExtraRetaliation) OnCombatNotableRetaliationUsedLocked(
        Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var st = CombatNotableStateOf(player);
        st.RetaliationUseCount++;
        bool crit = stats.GetValueOrDefault(Stat.EveryFourthRetaliationUsedIsACriticalStrike) != 0
            && (st.RetaliationUseCount % 4) == 0;
        bool extra = false;
        int chance = stats.GetValueOrDefault(Stat.GainRandomRetaliationRequirementOnRetaliationUsedChancePct);
        if (chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(player)))
        {
            st.PreparedRetaliationUntil = Math.Max(st.PreparedRetaliationUntil, now + 4.0);
            extra = true;
        }
        return (crit, extra);
    }

    public static bool HasPreparedRetaliationWindow(Player player, double now) =>
        CombatNotableStates.TryGetValue(player, out var st) && st.PreparedRetaliationUntil > now;

    /// <summary>Crushing Reply (Fortify on retaliation melee hit) &amp; Flow of Battle (Rage per enemy hit with retaliation).</summary>
    internal static void OnCombatNotablePlayerHitMonsterLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> stats, bool isRetaliation, bool isMelee, double now)
    {
        if (!isRetaliation || target.Dead || target.Life == 0) return;

        if (isMelee && stats.GetValueOrDefault(Stat.RetaliationSkillsFortifyOnMeleeHit) != 0)
            GrantFortificationStacksLocked(player, 1, 6, stats, now);

        int ragePerHit = stats.GetValueOrDefault(Stat.RetaliationSkillsGainXRagePerEnemyHit);
        if (ragePerHit > 0)
        {
            var inputs = RageStats.Inputs(player, stats.GetValueOrDefault);
            if (inputs.Maximum > 0)
                player.Rage.Gain(ragePerHit, now, inputs, stats.GetValueOrDefault(Stat.HasSoulGainPrevention) != 0);
        }
    }

    /// <summary>Bound Flesh (recover Blood Phylactery on Savage Hit) &amp; Volatile Runes (Ward Shatter / 2s ward break tracking).</summary>
    internal static void OnCombatNotablePlayerHitLocked(Player player, int damage, bool wardBroken,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (player.PlayerLife == 0) return;
        var st = CombatNotableStateOf(player);

        // Bound Flesh: recover stored Blood Phylactery when taking a Savage Hit (>=15% max life).
        if (stats.GetValueOrDefault(Stat.RecoverFromBloodPhylacteryOnSavageHitTaken) != 0
            && st.BloodPhylactery > 0 && player.PlayerMaxLife > 0
            && (long)damage * 100 >= (long)player.PlayerMaxLife * 15
            && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            int heal = st.BloodPhylactery;
            st.BloodPhylactery = 0;
            double carry = 0;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, heal, ref carry);
        }

        // Volatile Runes: track ward break in past 2s and trigger Ward Shatter on ward break.
        if (wardBroken)
        {
            if (stats.GetValueOrDefault(Stat.TrackWardBrokenInThePast2Seconds) != 0)
                st.LastWardBrokenAt = now;
            if (stats.GetValueOrDefault(Stat.HasTriggerWhenWardBreaks) != 0
                || stats.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXWardShatterOnWardBreak) != 0)
                st.WardShatterTriggers++;
        }
    }

    public static bool WardBrokenInPast2Seconds(Player player, double now) =>
        CombatNotableStates.TryGetValue(player, out var st) && !double.IsNegativeInfinity(st.LastWardBrokenAt)
        && now - st.LastWardBrokenAt <= 2.0;

    public static int VolatileRunesWardShatterCount(Player player) =>
        CombatNotableStates.TryGetValue(player, out var st) ? st.WardShatterTriggers : 0;

    /// <summary>Thrill of the Kill (4s recovery rate on killing degen-affected enemy) &amp; Foul Pact (Penance Mark phantasm flask/Vaal soul bonuses).</summary>
    internal static (int FlaskChargeBonusPct, bool GrantedVaalSoul) OnCombatNotableKillLocked(
        Player player, SpawnedMonster slain, double now, IReadOnlyDictionary<uint, int>? statsOverride = null, bool isPenancePhantasm = false)
    {
        if (!slain.Hostile) return (0, false);
        var stats = statsOverride ?? PlayerStatValues(player);

        // Thrill of the Kill: killing an enemy affected by your DoT (ignite/poison/bleed) grants 4s recovery rate.
        int thrillPct = stats.GetValueOrDefault(Stat.LifeEsAndManaRecoveryPlusPctFor4SecondsOnKillingEnemiesAffectedByYourDegen);
        bool hasDegen = slain.Ignites.BurningAt(now) || slain.Poisons.Stacks(now) > 0 || slain.Bleeds.IgnitedAt(now);
        if (thrillPct > 0 && hasDegen)
        {
            var st = CombatNotableStateOf(player);
            st.ThrillOfTheKillPct = thrillPct;
            st.ThrillOfTheKillUntil = now + 4.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        // Foul Pact: Penance Mark phantasms grant increased flask charges & chance to grant a Vaal soul on death.
        int flaskBonus = isPenancePhantasm ? stats.GetValueOrDefault(Stat.PenanceMarkPhantasmsGrantPctIncreasedFlaskCharges) : 0;
        bool soul = false;
        if (isPenancePhantasm
            && stats.GetValueOrDefault(Stat.PenanceMarkPhantasmsChanceToGrantVaalSoulOnDeathPct) is int soulChance and > 0
            && RandomRolls.Chance(soulChance, 100, AreaRng(player)))
        {
            CollectVaalSoulAtDeathLocked(player, slain);
            soul = true;
        }
        return (flaskBonus, soul);
    }

    public static bool HasThrillOfTheKill(Player player, double now) =>
        CombatNotableStates.TryGetValue(player, out var st) && st.ThrillOfTheKillUntil > now;

    /// <summary>Cryogenesis: replaces added damage type with Lightning (Int highest) or Cold (Dex highest), excluding Elemental Hit.</summary>
    public static DamageType? NotableCryogenesisAddedDamageType(IReadOnlyDictionary<uint, int> stats,
        int strength, int dexterity, int intelligence, bool isElementalHit = false)
    {
        _ = stats.GetValueOrDefault(Stat.DisplayAddedDamageTypeReplacementNoElementalHit);
        if (isElementalHit) return null;
        if (stats.GetValueOrDefault(Stat.AllAddedDamageTreatedAsAddedLightningDamageIfIntHigherThanDexAndStrength) != 0
            && intelligence > dexterity && intelligence > strength)
            return DamageType.Lightning;
        if (stats.GetValueOrDefault(Stat.AllAddedDamageTreatedAsAddedColdDamageIfDexHigherThanIntAndStrength) != 0
            && dexterity > intelligence && dexterity > strength)
            return DamageType.Cold;
        return null;
    }

    /// <summary>Afarud Ritual: minion damage +% and damage taken +% per second the minion has been alive.</summary>
    public static (int MinionDamagePct, int MinionDamageTakenPct) NotableAfarudRitualMinionScaling(
        IReadOnlyDictionary<uint, int> stats, double aliveSeconds)
    {
        int secs = (int)Math.Max(0, Math.Floor(aliveSeconds));
        return (ActorScale.Saturate((long)secs * stats.GetValueOrDefault(Stat.MinionsHaveDamagePlusPctPerSecondTheyHaveBeenAlive)),
            ActorScale.Saturate((long)secs * stats.GetValueOrDefault(Stat.MinionsHaveDamageTakenPlusPctPerSecondTheyHaveBeenAlive)));
    }

    /// <summary>Prolonged Servitude: minions cannot be killed for X seconds after reaching 1 life &amp; low-life more minion damage.</summary>
    public static (int LingerSeconds, int LowLifeMoreDamagePct) NotableProlongedServitudeRules(
        IReadOnlyDictionary<uint, int> stats, bool minionOnLowLife) => (
        Math.Max(0, stats.GetValueOrDefault(Stat.MinionsCannotBeKilledButDieXSecondsAfterReaching1Life)),
        minionOnLowLife ? stats.GetValueOrDefault(Stat.MinionDamagePlusPctFinalWhileOnLowLifeFromCatarinaBloodline) : 0);

    /// <summary>Bitter Heresy: Profane Ground inflicts Malediction on enemies and grants Chaotic Might to allies.</summary>
    public static (bool InflictsMalediction, bool GrantsChaoticMightToAllies) NotableBitterHeresyProfaneGround(
        IReadOnlyDictionary<uint, int> stats) => (
        stats.GetValueOrDefault(Stat.ProfaneGroundYouCreateInflictsMaledictionOnEnemies) != 0,
        stats.GetValueOrDefault(Stat.YourProfaneGroundAlsoAffectsAlliesGrantingChaoticMight) != 0);

    /// <summary>Machinist's Guarantee: duration (seconds) traps are invulnerable after landing.</summary>
    public static double NotableTrapInvulnerableSeconds(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, stats.GetValueOrDefault(Stat.TrapsInvulnerableForDurationMs)) / 1000.0;

    /// <summary>Death Offering: Offerings kill affected damageable targets when Offering duration expires.</summary>
    public static bool NotableDeathOfferingKillsOnExpire(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.OfferingsKillAffectedDamagableTargetsWhenOfferingDurationExpires) != 0;

    /// <summary>Bitter Lash: main-hand skills supported by Cruelty.</summary>
    public static bool NotableMainHandSupportedByCruelty(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.SareshBloodlineMainHandSupportedByCruelty) != 0;

    /// <summary>Pride of the Arena: Berserker rage-on-attack-hit cooldown override in seconds (default 0.5s if unset).</summary>
    public static double NotableBerserkerRageCooldownSeconds(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.BerserkerGainRageOnAttackHitCooldownMs) is int ms and > 0 ? ms / 1000.0 : 0.5;

    /// <summary>The Primal Owl: rapid-fire support more damage per reoccurrence.</summary>
    public static double NotablePrimalOwlRapidFireMoreFactor(IReadOnlyDictionary<uint, int> stats, int reoccurrences)
    {
        int per = stats.GetValueOrDefault(Stat.AlternateAscendancyRapidFireSupportUseDamagePlusPctFinalPerReoccurance);
        return per == 0 || reoccurrences <= 0 ? 1.0 : Math.Max(0.0, 1.0 + (double)per * reoccurrences / 100.0);
    }

    /// <summary>The Vivid Cat: 50% chance to remove &amp; reapply Elusive at X% Elusive effect threshold.</summary>
    public static bool TryNotableVividCatRefreshElusive(IReadOnlyDictionary<uint, int> stats, int currentElusiveEffectPct, Random rng)
    {
        int threshold = stats.GetValueOrDefault(Stat.ElusiveHas50PctChanceToBeRemovedAndReappliedAtPctElusiveEffect);
        return threshold > 0 && currentElusiveEffectPct <= threshold && RandomRolls.Chance(50, 100, rng);
    }

    /// <summary>That didn't happen! / It wasn't me! / Insanity bloodline rules.</summary>
    public static (bool DisableNonClusterJewels, bool InsanityWeird, int MistyReflectionLevel) NotableInsanityBloodlineRules(
        IReadOnlyDictionary<uint, int> stats) => (
        stats.GetValueOrDefault(Stat.SocketedNonClusterJewelsHaveNoEffect) != 0,
        stats.GetValueOrDefault(Stat.UniqueInsanityDoWeirdThings) != 0,
        stats.GetValueOrDefault(Stat.LocalDisplayGrantsLevelXMistyReflection));

    /// <summary>Radiant Crusade (Guardian): count nearby allies; >=1 grants more damage, >=5 grants Onslaught.</summary>
    public static (int MoreDamagePct, bool GrantsOnslaught) NotableRadiantCrusadeBonuses(
        IReadOnlyDictionary<uint, int> stats, int nearbyAllies) => (
        nearbyAllies >= 1 ? stats.GetValueOrDefault(Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies) : 0,
        nearbyAllies >= 5 && stats.GetValueOrDefault(Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught) != 0);

    /// <summary>Advances Wave 9 periodic effects (e.g. You're the crazy one!: Mania pulse every second during Glorious Madness).</summary>
    internal static void AdvanceCombatNotableEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (now <= from || player.PlayerLife == 0) return;
        if (stats.GetValueOrDefault(Stat.InflictManiaOnNearbyEnemiesEverySecondWhileAffectedByGloriousMadness) != 0
            && player.Madness.Active)
        {
            var st = CombatNotableStateOf(player);
            if (double.IsNegativeInfinity(st.NextManiaPulseAt) || now >= st.NextManiaPulseAt)
            {
                st.NextManiaPulseAt = now + 1.0;
                var origin = player.Walk.Position(now);
                foreach (var (id, enemy) in player.Area.MonstersNear(origin, 40))
                    if (enemy.Hostile && !enemy.Dead && enemy.Life > 0 && Dist(enemy.Walk.Position(now), origin) <= 40)
                        InflictMonsterBlind(player, id, enemy, now, (100, stats.GetValueOrDefault(Stat.BlindEffectPlusPct), 4.0));
            }
        }
    }

    /// <summary>Applies Wave 9 combat notable stats in PlayerStatStep.Sources.</summary>
    internal static void ApplyCombatNotablePlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        // Radiant Crusade: count nearby minions & totems -> more damage (>=1) & Onslaught (>=5).
        int rcDmg = Get(stats, Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies);
        int rcOns = Get(stats, Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught);
        if (rcDmg != 0 || rcOns != 0)
        {
            int allies = 0;
            foreach (var g in player.Golems.All.Values)
                if (!g.Monster.Dead && g.Monster.Life > 0) allies++;
            foreach (var t in player.Totems.All)
                if (t.Alive(now)) allies++;
            var (moreDmg, onslaught) = NotableRadiantCrusadeBonuses(
                new Dictionary<uint, int>
                {
                    [Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies] = rcDmg,
                    [Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught] = rcOns,
                }, allies);
            if (moreDmg != 0) AddTo(stats, Stat.ActiveSkillDamagePlusPctFinal, moreDmg);
            if (onslaught) stats[Stat.BaseShouldHaveOnslaughtFromStat] = 1;
        }

        // Umbral Army: global defences +% per active spectre & movement speed +% per active phantasm.
        int defPerSpectre = Get(stats, Stat.GlobalDefencesPlusPctPerRaisedSpectre);
        if (defPerSpectre != 0)
        {
            int spectres = Get(stats, Stat.NumberOfActiveSpectres);
            if (spectres > 0) AddTo(stats, Stat.GlobalDefencesPlusPct, (long)spectres * defPerSpectre);
        }
        int spdPerPhantasm = Get(stats, Stat.MovementSpeedPlusPctPerSummonedPhantasm);
        if (spdPerPhantasm != 0)
        {
            int phantasms = player.Golems.All.Values.Count(g => !g.Monster.Dead && g.Monster.Life > 0);
            if (phantasms > 0) AddTo(stats, Stat.BaseMovementVelocityPlusPct, (long)phantasms * spdPerPhantasm);
        }

        // Farewell to Flesh: Herald buff effect per 1% mana reserved & Herald/minion damage per 1% life reserved.
        int heraldPerMana = Get(stats, Stat.AlternateAscendancyHeraldBuffEffectPlusPctFinalPer1PctManaReserved);
        if (heraldPerMana != 0 && player.Pools.Mana > 0)
        {
            int reservedMana = Math.Max(0, (int)player.Pools.Mana - (int)UnreservedMana(player));
            int reservedManaPct = (int)((long)reservedMana * 100L / player.Pools.Mana);
            int bonus = ComputeFarewellHeraldMorePct(reservedManaPct, heraldPerMana);
            if (bonus != 0) AddTo(stats, Stat.HeraldEffectOnSelfPlusPct, bonus);
        }
        int heraldPerLife = Get(stats, Stat.AlternateAscendancyHeraldMinionAndHeraldDamagePlusPctFinalPer1PctLifeReserved);
        if (heraldPerLife != 0 && player.PlayerMaxLife > 0)
        {
            int reservedLife = Math.Max(0, (int)player.PlayerMaxLife - (int)player.PlayerUnreservedLife);
            int reservedLifePct = (int)((long)reservedLife * 100L / player.PlayerMaxLife);
            int bonus = ComputeFarewellHeraldMorePct(reservedLifePct, heraldPerLife);
            if (bonus != 0) AddTo(stats, Stat.MinionDamagePlusPct, bonus);
        }

        // Corruption's Embrace & Esh of the Storm / Tul of the Blizzard: check equipped corrupted & unique counts.
        bool checkShepherd = Get(stats, Stat.KeystoneShepherdOfSoulsIfAtLeast4CorruptedItemsEquipped) != 0;
        bool checkSacrifice = Get(stats, Stat.KeystoneSacrificeOfBloodIfAtLeast8CorruptedItemsEquipped) != 0;
        int eshLevel = Get(stats, Stat.LightningSkillGemLevelPlusIfAtLeast4FoulbornUniquesEquipped);
        int tulLevel = Get(stats, Stat.ColdSkillGemLevelPlusIfAtLeast4FoulbornUniquesEquipped);
        if (checkShepherd || checkSacrifice || eshLevel != 0 || tulLevel != 0)
        {
            int corrupted = 0, uniques = 0;
            foreach (var item in EquippedItems(player))
            {
                if (item.Corrupted) corrupted++;
                if (item.Rarity == ItemRarity.Unique) uniques++;
            }
            if (checkShepherd && corrupted >= 4) stats[Stat.KeystoneShepherdOfSouls] = 1;
            if (checkSacrifice && corrupted >= 8) stats[Stat.KeystoneSacrificeOfBlood] = 1;
            if (eshLevel != 0 && uniques >= 4) AddTo(stats, Stat.LightningSkillGemLevelPlus, eshLevel);
            if (tulLevel != 0 && uniques >= 4) AddTo(stats, Stat.ColdSkillGemLevelPlus, tulLevel);
        }

        // Thrill of the Kill: active 4s recovery rate bonus for Life, ES, and Mana.
        if (CombatNotableStates.TryGetValue(player, out var st) && st.ThrillOfTheKillUntil > now && st.ThrillOfTheKillPct > 0)
        {
            AddTo(stats, Stat.LifeRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            AddTo(stats, Stat.EnergyShieldRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            AddTo(stats, Stat.ManaRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            StatsChangeIn(st.ThrillOfTheKillUntil - now);
        }
    }

    static IEnumerable<Item> EquippedItems(Player player)
    {
        foreach (var entry in ItemsOf(player).EquipmentSnapshot())
            if (!IsInactive(player, entry.Item.Id))
                yield return entry.Item.Item;
    }
}
