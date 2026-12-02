using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class Wave8PlayerState
    {
        // Tidebreaker: Brine Charges (replaces Endurance Charges when rolled).
        public int BrineCharges;
        public double BrineChargesUntil = double.NegativeInfinity;

        // The Broken Elegy: Flesh Shield pool from nearby minion death (absorbs hit damage).
        public uint FleshShield;
        public double FleshShieldUntil = double.NegativeInfinity;

        // Wine of the Prophet: Divination buff on flask use (duration_cs = centiseconds).
        public int DivinationBuffKind;
        public double DivinationBuffUntil = double.NegativeInfinity;

        // Garb of the Ephemeral: Divine Charges -> Divinity buff (+10s, +15% more damage, -10% damage taken).
        public int DivineCharges;
        public double DivinityUntil = double.NegativeInfinity;

        // Hale Negator: periodic Spirit Charge timer.
        public double NextSpiritChargeAt = double.NegativeInfinity;

        // The Goddess Unleashed: Her Blessing (3s on ignite: +20% atk/move speed, 100% ele ailment avoid).
        public double HerBlessingUntil = double.NegativeInfinity;

        // Chains of Emancipation: tracks active Temporal Chains debuff so losing it grants max Rage.
        public bool HadTemporalChains;
        public double TemporalChainsUntil = double.NegativeInfinity;

        // Shackles of the Wretched: ailment prevention windows after receiving an ailment.
        public double ChillPreventUntil = double.NegativeInfinity;
        public double FreezePreventUntil = double.NegativeInfinity;
        public double IgnitePreventUntil = double.NegativeInfinity;
        public double ShockPreventUntil = double.NegativeInfinity;

        // Instruments of Zeal (Inquisitor Fanaticism): 1 charge/sec if attacked in past second -> 4s Fanaticism at max.
        public int FanaticCharges;
        public double LastFanaticTickAt = double.NegativeInfinity;
        public double FanaticismUntil = double.NegativeInfinity;

        // Unhallowed Rite: Spirit Infusion stacks while channelling spells.
        public int SpiritInfusionStacks;
        public double NextSpiritInfusionAt = double.NegativeInfinity;
        public double SpiritInfusionUntil = double.NegativeInfinity;

        // Vaal Carnage / Vaal Dominion cooldowns.
        public double NextVaalCarnageSoulAt = double.NegativeInfinity;
        public double NextVaalDominionAt = double.NegativeInfinity;
        public double SoulRegenerationUntil = double.NegativeInfinity;

        // Marshal of Divinity: lightning-as-extra-phys stacks from ally Hallowing Flame consumption (up to 80%).
        public int MarshalLightningPct;
        public double MarshalLightningUntil = double.NegativeInfinity;

        // Lightbane Raiment: Desecrated ground patches on block (at, radius, chaosDps, until).
        public readonly List<((int X, int Y) At, int Radius, double ChaosDps, double Until)> DesecratedGrounds = [];

        // Inextricable Fate: periodic stationary-enemy vine tick.
        public double NextInextricableVineAt = double.NegativeInfinity;

        // The Sands of Time: Sand Mirage positions created on spell contact.
        public readonly List<((int X, int Y) At, double Until)> SandMirages = [];

        // Cowards' Wail: active ghost totems.
        public readonly List<((int X, int Y) At, double Until)> GhostTotems = [];
    }

    static readonly Store<Player, Wave8PlayerState> Wave8States = new();
    static Wave8PlayerState Wave8Of(Player player) => Wave8States.GetValue(player, static _ => new());

    static readonly string[] OmniTotalInputs = ["base_omni", "added_omni", "str", "dex", "intel"],
        OmniStepInputs = ["total_omni", "per_15"];
    static (int Version, Formula? Total, Formula? Step) _omniFormulas = (-1, null, null);

    static (int Version, Formula? Total, Formula? Step) OmniFormulas()
    {
        var cached = _omniFormulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v, Quantities.For("omniscience_total_value", OmniTotalInputs), Quantities.For("omniscience_step_bonus", OmniStepInputs));
        _omniFormulas = cached;
        return cached;
    }

    public static int ComputeOmniscienceTotal(int baseOmni, int addedOmni, int str, int dex, int intel)
    {
        long omni = Math.Max(0L, (long)baseOmni + addedOmni + Math.Max(0, str) + Math.Max(0, dex) + Math.Max(0, intel));
        int code = (int)Math.Clamp(omni, 0, int.MaxValue);
        return OmniFormulas().Total is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [baseOmni, addedOmni, str, dex, intel]), 0, int.MaxValue) : code;
    }

    public static int ComputeOmniscienceStepBonus(int totalOmni, int per15)
    {
        int code = ActorScale.Saturate((long)(totalOmni / 15) * per15);
        return OmniFormulas().Step is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [totalOmni, per15]), int.MinValue, int.MaxValue) : code;
    }

    /// <summary>Crystallised Omniscience: converts attribute modifiers to Ascendance (Omniscience),
    /// granting +1% All Elemental Resistances and +1% Elemental Penetration per 15 Omniscience.</summary>
    public static (int Omniscience, int ElementalResistPct, int ElementalPenPct) ComputeOmniscienceBonuses(
        IReadOnlyDictionary<uint, int> stats, int baseStr, int baseDex, int baseInt)
    {
        if (stats.GetValueOrDefault(Stat.ModifiersToAttributesInsteadApplyToAscendance) == 0)
            return (0, 0, 0);
        int totalOmni = ComputeOmniscienceTotal(
            stats.GetValueOrDefault(Stat.BaseAscendance), stats.GetValueOrDefault(Stat.Ascendance),
            baseStr, baseDex, baseInt);
        int resPer15 = stats.GetValueOrDefault(Stat.ElementalResistancePlusPctPer15Ascendance);
        int penPer15 = stats.GetValueOrDefault(Stat.PenetrateElementalResistancePctPer15Ascendance);
        return (totalOmni, ComputeOmniscienceStepBonus(totalOmni, resPer15), ComputeOmniscienceStepBonus(totalOmni, penPer15));
    }

    /// <summary>Plume of Pursuit: spell skills never crit except on final repeat (guaranteed crit), and non-crits scale by non_critical_damage_multiplier_+%.</summary>
    public static (bool ForceCrit, bool ForceNoCrit, double NonCritDamageFactor) PlumeOfPursuitSpellCritRule(
        IReadOnlyDictionary<uint, int> stats, bool isSpell, bool isFinalRepeat)
    {
        if (!isSpell) return (false, false, 1.0);
        bool alwaysFinal = stats.GetValueOrDefault(Stat.SpellSkillsAlwaysCritOnFinalRepeat) != 0;
        bool neverExceptFinal = stats.GetValueOrDefault(Stat.SpellSkillsNeverCritExceptOnFinalRepeat) != 0;
        int nonCritPct = stats.GetValueOrDefault(Stat.NonCriticalDamageMultiplierPlusPct);
        bool forceCrit = alwaysFinal && isFinalRepeat;
        bool forceNoCrit = neverExceptFinal && !isFinalRepeat;
        double nonCritFactor = nonCritPct == 0 ? 1.0 : Math.Max(0.0, 1.0 + nonCritPct / 100.0);
        return (forceCrit, forceNoCrit, nonCritFactor);
    }

    /// <summary>Dyadus: +25% Ignite chance in Main Hand, added Cold damage in Off Hand.</summary>
    public static (int MainHandIgniteChance, int OffHandMinCold, int OffHandMaxCold) DyadusHandBonuses(Player player)
    {
        var mods = ItemsFor(player).Mods;
        int ignite = 0, minCold = 0, maxCold = 0;
        if (ActiveMainHand(player) is { Item: var mh })
            ignite = PlainItemSum(mh, mods).GetValueOrDefault(Stat.UniqueIgniteChancePctWhenInMainHand);
        if (ActiveOffHand(player) is { Item: var oh })
        {
            var sum = PlainItemSum(oh, mods);
            minCold = sum.GetValueOrDefault(Stat.UniqueLocalMinimumAddedColdDamageWhenInOffHand);
            maxCold = sum.GetValueOrDefault(Stat.UniqueLocalMaximumAddedColdDamageWhenInOffHand);
        }
        return (ignite, minCold, maxCold);
    }

    /// <summary>Spinesnatch: local attack speed / crit / phys per socketed Searching / Hypnotic / Murderous Abyss Jewel.</summary>
    public static (int AttackSpeedPct, int CritChancePct, int PhysDamagePct) SpinesnatchSocketedAbyssBonuses(
        Item host, ItemCatalog catalog)
    {
        var local = ItemModStats.Local(host, catalog.Mods);
        int perSearch = local.GetValueOrDefault(Stat.LocalAttackSpeedPlusPctPerSocketedSearchingJewel);
        int perHypno = local.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPctPerSocketedHypnoticJewel);
        int perMurder = local.GetValueOrDefault(Stat.LocalPhysicalDamagePlusPctPerSocketedMurderousJewel);
        if (perSearch == 0 && perHypno == 0 && perMurder == 0) return (0, 0, 0);
        int searching = 0, hypnotic = 0, murderous = 0;
        foreach (var socket in host.Sockets)
        {
            if (socket.Gem is not { } jewel || catalog.ByHash(jewel.TypeHash) is not { } bt) continue;
            if (bt.Id.Contains("AbyssJewelRanged", StringComparison.OrdinalIgnoreCase) || bt.Name.Contains("Searching", StringComparison.OrdinalIgnoreCase))
                searching++;
            else if (bt.Id.Contains("AbyssJewelCaster", StringComparison.OrdinalIgnoreCase) || bt.Name.Contains("Hypnotic", StringComparison.OrdinalIgnoreCase))
                hypnotic++;
            else if (bt.Id.Contains("AbyssJewelMelee", StringComparison.OrdinalIgnoreCase) || bt.Name.Contains("Murderous", StringComparison.OrdinalIgnoreCase))
                murderous++;
        }
        return (searching * perSearch, hypnotic * perHypno, murderous * perMurder);
    }

    /// <summary>Xoph's Inception: arrows always pierce burning enemies + added fire damage per enemy pierced.</summary>
    public static (bool AlwaysPierce, int AddedMinFire, int AddedMaxFire) XophsInceptionArrowBonuses(
        IReadOnlyDictionary<uint, int> stats, SpawnedMonster target, int pierceCount, double now)
    {
        bool alwaysPierce = stats.GetValueOrDefault(Stat.AlwaysPierceBurningEnemies) != 0 && target.Ignites.BurningAt(now);
        int minPer = stats.GetValueOrDefault(Stat.MinimumArrowFireDamageAddedForEachPierce);
        int maxPer = stats.GetValueOrDefault(Stat.MaximumArrowFireDamageAddedForEachPierce);
        int count = Math.Max(0, pierceCount);
        return (alwaysPierce, count * minPer, count * maxPer);
    }

    /// <summary>Reach of the Council: firing point modifiers for arrows 1..4 (pierce, fork, return, +2 chains) &amp; Selective Precision (first/final barrage projectiles return).</summary>
    public static (bool AlwaysPierce, bool Fork, bool Return, int ExtraChains) Wave8ArrowFiringPointModifiers(
        IReadOnlyDictionary<uint, int> stats, int firingPointIndex, int totalBarrageProjectiles = 0)
    {
        bool pierce = firingPointIndex == 0 && stats.GetValueOrDefault(Stat.ArrowsFromFirstFiringPointAlwaysPierce) != 0;
        bool fork = firingPointIndex == 1 && stats.GetValueOrDefault(Stat.ArrowsFromSecondFiringPointFork) != 0;
        bool ret = (firingPointIndex == 2 && stats.GetValueOrDefault(Stat.ArrowsFromThirdFiringPointReturn) != 0)
            || (totalBarrageProjectiles > 0 && (firingPointIndex == 0 || firingPointIndex == totalBarrageProjectiles - 1)
                && stats.GetValueOrDefault(Stat.FirstAndFinalBarrageProjectilesReturn) != 0);
        int chains = firingPointIndex == 3 ? stats.GetValueOrDefault(Stat.ArrowsFromFourthFiringPointAdditionalChains) : 0;
        return (pierce, fork, ret, chains);
    }

    /// <summary>Combat Focus: Elemental Hit 50% less damage for blocked element when 40 of its paired attributes are in radius.</summary>
    public static (bool BlockCold, bool BlockFire, bool BlockLightning) CombatFocusBlockedElements(IReadOnlyDictionary<uint, int> stats) => (
        stats.GetValueOrDefault(Stat.LocalUniqueJewelElementalHit50PctLessColdDamagePer40StrAndInt) != 0,
        stats.GetValueOrDefault(Stat.LocalUniqueJewelElementalHit50PctLessFireDamagePer40IntAndDex) != 0,
        stats.GetValueOrDefault(Stat.LocalUniqueJewelElementalHit50PctLessLightningDamagePer40StrAndDex) != 0);

    /// <summary>The Arkhon's Tools: Fire Skitterbot (Scorch aura), skitterbot auras affect player, +50-75% non-damaging ailment effect.</summary>
    public static (bool FireSkitterbot, bool AffectsSelf, int AilmentEffectPct) ArkhonsToolsSkitterbotState(IReadOnlyDictionary<uint, int> stats) => (
        stats.GetValueOrDefault(Stat.SummonFireSkitterbot) != 0,
        stats.GetValueOrDefault(Stat.SummonedSkitterbotsAurasAlsoAffectYou) != 0,
        stats.GetValueOrDefault(Stat.SummonedSkitterbotsNonDamagingAilmentEffectPlusPct));

    /// <summary>Coiling Whisper: targets are unaffected by your hexes, and expiring a hex past 90% grants a Soul Eater soul.</summary>
    public static bool CoilingWhisperHexesDoNothing(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.TargetsAreUnaffectedByYourHexes) != 0;

    internal static bool TryCoilingWhisperEatSoulOnHexEndLocked(Player player, MonsterCurses.Curse curse,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (curse.Aura || curse.Mark || stats.GetValueOrDefault(Stat.EatSoulAfterHex90PctCurseExpire) == 0) return false;
        if (!double.IsFinite(curse.Until) || curse.Until <= curse.Applied) return false;
        double frac = (now - curse.Applied) / (curse.Until - curse.Applied);
        if (frac < 0.90) return false;
        player.SoulEater.Enabled = true;
        player.SoulEater.Soul(now);
        return true;
    }

    /// <summary>Sign of the Sin Eater: elemental ailments inflicted on nearby allies are redirected to the aura owner.</summary>
    public static bool RedirectAllyElementalAilmentToOwner(IReadOnlyDictionary<uint, int> ownerStats) =>
        ownerStats.GetValueOrDefault(Stat.RedirectElementalAilmentsToAuraOwner) != 0
        || ownerStats.GetValueOrDefault(Stat.LocalDisplayYouGetElementalAilmentsInsteadOfAllies) != 0;

    /// <summary>Soulbound &amp; Deep Connections: link target cannot die for X seconds and player loses no XP on link target death.</summary>
    public static (int TargetCannotDieSeconds, bool NoXpLoss) Wave8LinkProtection(IReadOnlyDictionary<uint, int> stats) => (
        Math.Max(0, stats.GetValueOrDefault(Stat.LinkSkillLinkTargetCannotDieForXSeconds)),
        stats.GetValueOrDefault(Stat.LinkSkillLoseNoExperienceOnLinkTargetDeath) != 0);

    /// <summary>Chains of Emancipation: immune to curses at >= X Rage; taking a hit inflicts Temporal Chains; losing Temporal Chains grants max Rage.</summary>
    public static bool ChainsOfEmancipationCurseImmune(IReadOnlyDictionary<uint, int> stats)
    {
        int threshold = stats.GetValueOrDefault(Stat.ImmuneToCursesWhileAtLeastXRage);
        return threshold > 0 && stats.GetValueOrDefault(Stat.CurrentRage) >= threshold;
    }

    internal static void OnWave8PlayerHitLocked(Player player, SpawnedMonster? attacker, int damage, bool isCrit,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (player.PlayerLife == 0) return;
        var st = Wave8Of(player);

        // Chains of Emancipation: enemies that hit you inflict Temporal Chains (unless curse-immune at >=25 Rage).
        if (stats.GetValueOrDefault(Stat.EnemiesThatHitYouInflictTemporalChains) != 0)
        {
            if (ChainsOfEmancipationCurseImmune(stats))
                CheckChainsOfEmancipationLossLocked(player, stats, now, forceLost: true);
            else
            {
                st.HadTemporalChains = true;
                st.TemporalChainsUntil = now + 5.0;
            }
        }

        // Inextricable Fate: gain X Grasping Vines when you take a critical strike.
        if (isCrit && stats.GetValueOrDefault(Stat.GainXGraspingVinesWhenYouTakeACriticalStrike) is int vines and > 0)
            MarkPlayerStats(player, PlayerStatStep.Sources);

        // Hale Negator: lose Spirit Charges on Savage Hit (>=15% max life) and recover % Life & % ES per charge lost.
        if (stats.GetValueOrDefault(Stat.LoseSpiritChargesOnSavageHitTaken) != 0
            && player.PlayerMaxLife > 0 && (long)damage * 100 >= (long)player.PlayerMaxLife * 15
            && SpiritCharges.TryGetValue(player, out var sp) && sp.Held > 0)
        {
            int lost = sp.Held;
            ChangeSpiritCharges(player, sp, 0, now);
            ApplyHaleNegatorRecoveryLocked(player, lost, stats);
        }
    }

    internal static void CheckChainsOfEmancipationLossLocked(Player player, IReadOnlyDictionary<uint, int> stats,
        double now, bool forceLost = false)
    {
        var st = Wave8Of(player);
        if (!st.HadTemporalChains) return;
        if (!forceLost && st.TemporalChainsUntil > now && !ChainsOfEmancipationCurseImmune(stats)) return;
        st.HadTemporalChains = false;
        st.TemporalChainsUntil = double.NegativeInfinity;
        if (stats.GetValueOrDefault(Stat.GainMaxRageOnLosingTemporalChainsDebuff) != 0)
        {
            var inputs = RageStats.Inputs(player, stats.GetValueOrDefault);
            if (inputs.Maximum > 0)
                player.Rage.Gain(inputs.Maximum, now, inputs, stats.GetValueOrDefault(Stat.HasSoulGainPrevention) != 0);
        }
    }

    static void ApplyHaleNegatorRecoveryLocked(Player player, int chargesLost, IReadOnlyDictionary<uint, int> stats)
    {
        if (chargesLost <= 0 || player.PlayerLife == 0) return;
        int lifePct = stats.GetValueOrDefault(Stat.GainPctLifeWhenSpiritChargeExpiresOrConsumed);
        int esPct = stats.GetValueOrDefault(Stat.GainPctEsWhenSpiritChargeExpiresOrConsumed);
        if (lifePct > 0 && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            double carry = 0;
            double heal = player.PlayerMaxLife * (lifePct * chargesLost / 100.0);
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, heal, ref carry);
        }
        if (esPct > 0 && stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
            && stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
        {
            uint esGain = (uint)Math.Clamp(Math.Floor(player.EnergyShield.Maximum * (esPct * chargesLost / 100.0)), 0, uint.MaxValue);
            if (esGain > 0)
                player.EnergyShield.Gain(esGain, EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, stats));
        }
    }

    /// <summary>Inextricable Fate: reduced extra crit damage taken from poisoned enemies.</summary>
    public static int InextricableFateCritExtraTakenMod(SpawnedMonster? attacker, IReadOnlyDictionary<uint, int> defenderStats, double now) =>
        attacker is not null && attacker.Poisons.Stacks(now) > 0
            ? defenderStats.GetValueOrDefault(Stat.ExtraDamageTakenFromCritPlusPctFromPoisonedEnemy) : 0;

    /// <summary>Shackles of the Wretched: grants temporary ailment prevention after receiving Chill/Freeze/Ignite/Shock.</summary>
    public static bool RecordOrPreventShacklesAilment(Player player, PlayerElementalAilments.Kind kind,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        var st = Wave8Of(player);
        int ms = kind switch
        {
            PlayerElementalAilments.Kind.Chill => stats.GetValueOrDefault(Stat.ChillPreventionMsWhenChilled),
            PlayerElementalAilments.Kind.Freeze => stats.GetValueOrDefault(Stat.FreezePreventionMsWhenFrozen),
            PlayerElementalAilments.Kind.Ignite => stats.GetValueOrDefault(Stat.IgnitePreventionMsWhenIgnited),
            PlayerElementalAilments.Kind.Shock => stats.GetValueOrDefault(Stat.ShockPreventionMsWhenShocked),
            _ => 0,
        };
        if (ms <= 0) return false;
        ref double until = ref st.ChillPreventUntil;
        if (kind == PlayerElementalAilments.Kind.Freeze) until = ref st.FreezePreventUntil;
        else if (kind == PlayerElementalAilments.Kind.Ignite) until = ref st.IgnitePreventUntil;
        else if (kind == PlayerElementalAilments.Kind.Shock) until = ref st.ShockPreventUntil;
        if (until > now) return true; // Prevented by active window!
        until = now + ms / 1000.0;
        return false;
    }

    /// <summary>Zahndethus' Cassock (Consecrated Ground on block) &amp; Lightbane Raiment (Desecrated Ground on block).</summary>
    internal static void OnWave8PlayerBlockLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var origin = player.Walk.Position(now);

        // Zahndethus' Cassock: create Consecrated Ground on block with radius, duration, and custom regen/min.
        int consRadius = stats.GetValueOrDefault(Stat.ConsecrateOnBlockBaseRadius);
        int consMs = stats.GetValueOrDefault(Stat.ConsecrateOnBlockDurationMs);
        int consRegen = stats.GetValueOrDefault(Stat.ConsecrateOnBlockPctLifeRegenPerMinute);
        if (consRadius > 0 && consMs > 0 && consRegen >= 0)
            player.FlaskGrounds.Add(CreateOwnConsecratedGroundLocked(player, origin, consRadius, now + consMs / 1000.0, stats));

        // Lightbane Raiment: #% chance to create Desecrated Ground on block dealing chaos DPS.
        int desChance = stats.GetValueOrDefault(Stat.DesecrateOnBlockPctChanceToCreate);
        int desRadius = stats.GetValueOrDefault(Stat.DesecrateOnBlockBaseRadius);
        int desMs = stats.GetValueOrDefault(Stat.DesecrateOnBlockDurationMs);
        int desDpm = stats.GetValueOrDefault(Stat.DesecrateOnBlockBaseChaosDamageToDealPerMinute);
        if (desChance > 0 && desRadius > 0 && desMs > 0 && RandomRolls.Chance(desChance, 100, player.IncomingHitRandom))
        {
            var st = Wave8Of(player);
            st.DesecratedGrounds.RemoveAll(g => g.Until <= now);
            st.DesecratedGrounds.Add((origin, desRadius, desDpm / 60.0, now + desMs / 1000.0));
        }
    }

    public static bool MonsterOnDesecratedGround(Player player, SpawnedMonster monster, double now)
    {
        if (!Wave8States.TryGetValue(player, out var st) || st.DesecratedGrounds.Count == 0) return false;
        var pos = monster.Walk.Position(now);
        foreach (var g in st.DesecratedGrounds)
            if (g.Until > now && Dist(pos, g.At) <= g.Radius) return true;
        return false;
    }

    /// <summary>Garb of the Ephemeral (Divine Charges -> Divinity), The Goddess Unleashed (Her Blessing on ignite),
    /// The Flame of Hope (Fire Exposure vs max Resentment), Vaal Carnage / Vaal Dominion (soul gain on hit),
    /// The Sands of Time (Sand Mirage on spell contact), Instruments of Zeal (attacked in past second).</summary>
    internal static void OnWave8PlayerHitMonsterLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> stats, bool isAttack, bool isSpell, bool isChannelled, bool isVaalSkill,
        bool inflictedIgnite, double now)
    {
        if (target.Dead || target.Life == 0) return;
        var st = Wave8Of(player);

        // Garb of the Ephemeral: gain Divine Charge on hit; at max charges gain Divinity for X ms.
        int divChance = stats.GetValueOrDefault(Stat.GainDivineChargeOnHitPct);
        int maxDiv = stats.GetValueOrDefault(Stat.MaximumDivineCharges);
        int divMs = stats.GetValueOrDefault(Stat.GainDivinityMsWhenReachingMaximumDivineCharges);
        if (divChance > 0 && maxDiv > 0 && divMs > 0 && RandomRolls.Chance(divChance, 100, AreaRng(player)))
        {
            st.DivineCharges++;
            if (st.DivineCharges >= maxDiv)
            {
                st.DivineCharges = 0;
                st.DivinityUntil = now + divMs / 1000.0;
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }
        }

        // The Goddess Unleashed: gain Her Blessing for 3s on Ignite + chance to blind nearby enemies.
        if (inflictedIgnite && stats.GetValueOrDefault(Stat.GainHerBlessingFor3SecondsOnIgnitePct) is int blessChance and > 0
            && RandomRolls.Chance(blessChance, 100, AreaRng(player)))
        {
            st.HerBlessingUntil = now + 3.0;
            int blindChance = stats.GetValueOrDefault(Stat.BlindNearbyEnemiesWhenGainingHerBlessingPct);
            if (blindChance > 0 && RandomRolls.Chance(blindChance, 100, AreaRng(player)))
            {
                var origin = player.Walk.Position(now);
                foreach (var (id, enemy) in player.Area.MonstersNear(origin, 30))
                    if (enemy.Hostile && !enemy.Dead && enemy.Life > 0 && Dist(enemy.Walk.Position(now), origin) <= 30)
                        InflictMonsterBlind(player, id, enemy, now, (100, stats.GetValueOrDefault(Stat.BlindEffectPlusPct), 4.0));
            }
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        // The Flame of Hope: Fire Exposure on hit vs max Resentment stacks.
        if (stats.GetValueOrDefault(Stat.FireExposureOnHitMagnitudeVsMaxStacksResentmentDebuff) is int expMag and < 0)
            Expose(target, 0, expMag, now, 4.0);

        // The Sands of Time: create Sand Mirage on contact for damaging non-channelling spells.
        if (isSpell && !isChannelled && stats.GetValueOrDefault(Stat.CreateSandMirageOnContactForDamagingNonChannelSpells) != 0)
        {
            st.SandMirages.RemoveAll(m => m.Until <= now);
            st.SandMirages.Add((target.Walk.Position(now), now + 4.0));
        }

        // Vaal Carnage (keystone): grant Vaal Attack Soul on hitting Rare or Unique with non-Vaal skill every X ms.
        if (!isVaalSkill && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            && stats.GetValueOrDefault(Stat.GrantVaalAttackSoulOnHittingRareOrUniqueWithNonVaalSkillEveryXMs) is int carnageMs and > 0
            && now >= st.NextVaalCarnageSoulAt)
        {
            st.NextVaalCarnageSoulAt = now + carnageMs / 1000.0;
            CollectVaalSoulAtDeathLocked(player, target);
        }

        // Vaal Dominion (keystone): gain Soul Regeneration for X seconds on hit every 500 ms.
        if (stats.GetValueOrDefault(Stat.GainSoulRegenerationForXSecondsOnHitEvery500Ms) is int domSec and > 0
            && now >= st.NextVaalDominionAt)
        {
            st.NextVaalDominionAt = now + 0.5;
            st.SoulRegenerationUntil = Math.Max(st.SoulRegenerationUntil, now + domSec);
        }

        // Instruments of Zeal: gain Fanatic charges if attacked in past second (handled on advance + attack hit).
        if (isAttack)
            AdvanceFanaticismLocked(player, stats, now, attackedNow: true);
    }

    /// <summary>Instruments of Zeal (Inquisitor): gain X Fanatic charges/sec after attacking; reaching max grants Fanaticism for 4s.</summary>
    public static bool AdvanceFanaticismLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool attackedNow = false)
    {
        int maxCharges = stats.GetValueOrDefault(Stat.MaximumFanaticismCharges);
        int perSec = stats.GetValueOrDefault(Stat.GainXFanaticChargesEverySecondIfHaveAttackedInPastSecond);
        if (maxCharges <= 0 || perSec <= 0) return false;
        var st = Wave8Of(player);
        if (st.FanaticismUntil > now) return true;
        bool attackedRecently = attackedNow || player.RecentEvents.Happened(StatConditions.UsedAttack, now);
        if (!attackedRecently) return false;
        if (double.IsNegativeInfinity(st.LastFanaticTickAt) || now - st.LastFanaticTickAt >= 1.0)
        {
            st.LastFanaticTickAt = now;
            st.FanaticCharges += perSec;
            if (st.FanaticCharges >= maxCharges)
            {
                if (stats.GetValueOrDefault(Stat.LoseAllFanaticChargesOnReachingMaximumFanaticCharges) != 0)
                    st.FanaticCharges = 0;
                if (stats.GetValueOrDefault(Stat.GainFanaticismFor4SecondsOnReachingMaximumFanaticCharges) != 0)
                {
                    st.FanaticismUntil = now + 4.0;
                    MarkPlayerStats(player, PlayerStatStep.Sources);
                    return true;
                }
            }
        }
        return st.FanaticismUntil > now;
    }

    public static bool HasFanaticism(Player player, double now) =>
        Wave8States.TryGetValue(player, out var st) && st.FanaticismUntil > now;

    public static bool HasDivinity(Player player, double now) =>
        Wave8States.TryGetValue(player, out var st) && st.DivinityUntil > now;

    public static bool HasHerBlessing(Player player, double now) =>
        Wave8States.TryGetValue(player, out var st) && st.HerBlessingUntil > now;

    /// <summary>Tidebreaker: #% chance to gain Brine Charge instead of Endurance Charge.</summary>
    public static bool TryGainBrineChargeInsteadOfEndurance(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int chance = stats.GetValueOrDefault(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return false;
        var st = Wave8Of(player);
        st.BrineCharges = Math.Min(3, st.BrineChargesUntil > now ? st.BrineCharges + 1 : 1);
        st.BrineChargesUntil = now + 10.0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }

    public static int ActiveBrineCharges(Player player, double now) =>
        Wave8States.TryGetValue(player, out var st) && st.BrineChargesUntil > now ? st.BrineCharges : 0;

    /// <summary>Spinehail: sacrifice one active minion on bow attack to fire X additional arrows.</summary>
    public static int TrySpinehailSacrificeMinionForArrows(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int extraArrows = stats.GetValueOrDefault(Stat.SacrificeMinionToFireXAdditionalArrows);
        if (extraArrows <= 0) return 0;
        foreach (var g in player.Golems.All.Values)
        {
            if (g.Monster.Dead || g.Monster.Life == 0) continue;
            GolemDieLocked(player, g, now, emitLife: false, canReform: false);
            return extraArrows;
        }
        return 0;
    }

    /// <summary>The Broken Elegy: gain #% of dying nearby minion's max life as Flesh Shield.</summary>
    internal static void OnWave8MinionDiedLocked(Player player, GolemState.Golem minion, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.MinionLifePctToGainAsFleshShieldOnNearbyMinionDeath);
        if (pct <= 0 || minion.Monster.MaxLife == 0) return;
        if (Dist(minion.Monster.Walk.Position(now), player.Walk.Position(now)) > 60) return;
        var st = Wave8Of(player);
        uint gain = (uint)Math.Max(1L, (long)minion.Monster.MaxLife * pct / 100L);
        st.FleshShield = st.FleshShieldUntil > now ? (uint)Math.Min(uint.MaxValue, (ulong)st.FleshShield + gain) : gain;
        st.FleshShieldUntil = now + 4.0;
    }

    public static uint ActiveFleshShield(Player player, double now) =>
        Wave8States.TryGetValue(player, out var st) && st.FleshShieldUntil > now ? st.FleshShield : 0;

    /// <summary>Wine of the Prophet: grants a random Divination buff for duration_cs centiseconds on flask use.</summary>
    internal static void OnWave8FlaskUsedLocked(Player player, Item flaskItem, double now)
    {
        int cs = ItemModStats.Local(flaskItem, ItemsFor(player).Mods).GetValueOrDefault(Stat.DivinationBuffOnFlaskUsedDurationCs);
        if (cs <= 0) return;
        var st = Wave8Of(player);
        st.DivinationBuffKind = AreaRng(player).Next(4);
        st.DivinationBuffUntil = now + cs / 100.0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Waxen Soul: #% chance on kill to trigger Exploding Toad dealing 10% monster max life as AoE fire damage.</summary>
    internal static int OnWave8KillLocked(Player player, SpawnedMonster slain, double now, IReadOnlyDictionary<uint, int>? statsOverride = null)
    {
        if (!slain.Hostile) return 0;
        var stats = statsOverride ?? PlayerStatValues(player);
        int toadChance = stats.GetValueOrDefault(Stat.ExplodingToadTriggerPctChanceFromUnique);
        if (toadChance <= 0 || !RandomRolls.Chance(toadChance, 100, AreaRng(player))) return 0;
        var origin = slain.Walk.Position(now);
        int rawFire = (int)Math.Max(1L, slain.MaxLife / 10L);
        int hit = 0;
        foreach (var (id, enemy) in player.Area.MonstersNear(origin, 25))
        {
            if (ReferenceEquals(enemy, slain) || !enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable) continue;
            if (Dist(enemy.Walk.Position(now), origin) > 25) continue;
            enemy.Life = (uint)Math.Max(0, (long)enemy.Life - rawFire);
            hit++;
        }
        return hit;
    }

    /// <summary>Holy Word (notable): Warcries inflict Hallowing Flame on nearby enemies.
    /// Fiery Aegis (notable): Hallowing Flame magnitude +% per 2% Attack Block Chance.
    /// Marshal of Divinity (ascendancy): additional Hallowing Flame allowed &amp; phys-as-extra-lightning up to 80%.</summary>
    internal static void OnWave8WarcryLocked(Player player, int radius, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (stats.GetValueOrDefault(Stat.WarcriesInflictHallowingFlame) == 0) return;
        var origin = player.Walk.Position(now);
        int extraMag = Wave8HallowingFlameBonusMagnitudePct(player, stats);
        foreach (var (id, enemy) in player.Area.MonstersNear(origin, Math.Max(20, radius)))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable) continue;
            if (Dist(enemy.Walk.Position(now), origin) > Math.Max(20, radius)) continue;
            enemy.HallowingFlameUntil = Math.Max(enemy.HallowingFlameUntil, now + 4.0);
            enemy.HallowingFlamePct = 25.0 * Math.Max(0, 1.0 + extraMag / 100.0);
        }
    }

    public static int Wave8HallowingFlameBonusMagnitudePct(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int per2Block = stats.GetValueOrDefault(Stat.HallowingFlameMagnitudePlusPctPer2PctAttackBlockChance);
        return per2Block == 0 ? 0 : (Math.Max(0, player.Pools.BlockChance) / 2) * per2Block;
    }

    public static int Wave8MaxHallowingFlames(IReadOnlyDictionary<uint, int> stats) =>
        1 + Math.Max(0, stats.GetValueOrDefault(Stat.NumberOfAdditionalHallowingFlameAllowed));

    public static void RecordMarshalHallowingFlameConsumed(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int perFlame = stats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsLightningDamagePerHallowingFlameConsumedByAllyUpTo80Pct);
        if (perFlame <= 0) return;
        var st = Wave8Of(player);
        st.MarshalLightningPct = Math.Min(80, (st.MarshalLightningUntil > now ? st.MarshalLightningPct : 0) + perFlame);
        st.MarshalLightningUntil = now + 4.0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Occupying Force (Deadeye): max Mirage Archers, spacing, and ground-placement mode.</summary>
    public static (int MaxMirageArchers, bool Detached, int MinSpacingRadius) Wave8MirageArcherRules(IReadOnlyDictionary<uint, int> stats) => (
        1 + Math.Max(0, stats.GetValueOrDefault(Stat.AdditionalMaxMirageArchers)),
        stats.GetValueOrDefault(Stat.MirageArchersDoNotAttach) != 0,
        Math.Max(0, stats.GetValueOrDefault(Stat.CannotSummonMirageArcherIfNearMirageArcherRadius)));

    /// <summary>Cowards' Wail: ghost totem cap, duration, and final damage modifier.</summary>
    public static (int MaxGhostTotems, double DurationSeconds, double DamageFactor) Wave8GhostTotemRules(IReadOnlyDictionary<uint, int> stats) => (
        Math.Max(0, stats.GetValueOrDefault(Stat.NumberOfGhostTotemsAllowed)),
        Math.Max(0, stats.GetValueOrDefault(Stat.BaseGhostTotemDuration)) / 1000.0,
        Math.Max(0, 1.0 + stats.GetValueOrDefault(Stat.GhostTotemSkillDamagePlusPctFinal) / 100.0));

    /// <summary>Disciples (notable): Sentinel minion cooldown recovery speed +%.</summary>
    public static double Wave8SentinelCooldownFactor(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0.1, 1.0 + stats.GetValueOrDefault(Stat.SentinelMinionCooldownSpeedPlusPct) / 100.0);

    /// <summary>Marionettes (ascendancy): Animated Guardian's equipment defences apply to Animated Weapons.</summary>
    public static bool AnimatedGuardianDefencesApplyToAnimatedWeapon(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.DefencesFromAnimatedGuardiansItemsApplyToAnimatedWeapon) != 0;

    /// <summary>Greatwolf's Call (Guardian): nearby allies share Endurance, Frenzy, and Power charges.</summary>
    public static bool GuardianSharesChargesWithAllies(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.GuardianNearbyAlliesShareCharges) != 0;

    /// <summary>Unhallowed Rite: gain Spirit Infusion every X ms while channelling spells.</summary>
    public static int AdvanceSpiritInfusionWhileChannelling(Player player, IReadOnlyDictionary<uint, int> stats, bool channellingSpell, double now)
    {
        int intervalMs = stats.GetValueOrDefault(Stat.GainSpiritInfusionEveryXMsWhileChannellingSpells);
        if (intervalMs <= 0) return 0;
        var st = Wave8Of(player);
        if (channellingSpell && (double.IsNegativeInfinity(st.NextSpiritInfusionAt) || now >= st.NextSpiritInfusionAt))
        {
            st.NextSpiritInfusionAt = now + intervalMs / 1000.0;
            st.SpiritInfusionStacks = Math.Min(10, st.SpiritInfusionUntil > now ? st.SpiritInfusionStacks + 1 : 1);
            st.SpiritInfusionUntil = now + 4.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        return st.SpiritInfusionUntil > now ? st.SpiritInfusionStacks : 0;
    }

    /// <summary>Advances Wave 8 periodic effects: Hale Negator Spirit Charge generation, Chains of Emancipation expiry,
    /// Lightbane Raiment desecrated ground DoT, Inextricable Fate stationary vines, and Instruments of Zeal.</summary>
    internal static void AdvanceWave8EffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        double dt = now - from;
        if (dt <= 0 || player.PlayerLife == 0) return;
        var st = Wave8Of(player);

        // Chains of Emancipation: check if Temporal Chains debuff just ended.
        CheckChainsOfEmancipationLossLocked(player, stats, now);

        // Hale Negator: gain 1 Spirit Charge every X ms.
        int spInterval = stats.GetValueOrDefault(Stat.GainSpiritChargeEveryXMs);
        if (spInterval > 0)
        {
            if (double.IsNegativeInfinity(st.NextSpiritChargeAt)) st.NextSpiritChargeAt = now + spInterval / 1000.0;
            if (now >= st.NextSpiritChargeAt)
            {
                st.NextSpiritChargeAt = now + spInterval / 1000.0;
                GainSpiritChargeLocked(player, now);
            }
        }

        // Lightbane Raiment: Desecrated Ground chaos DoT ticks.
        if (st.DesecratedGrounds.Count > 0)
        {
            st.DesecratedGrounds.RemoveAll(g => g.Until <= now);
            var origin = player.Walk.Position(now);
            foreach (var (id, enemy) in player.Area.MonstersNear(origin, 70))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable) continue;
                var epos = enemy.Walk.Position(now);
                foreach (var g in st.DesecratedGrounds)
                {
                    if (Dist(epos, g.At) <= g.Radius)
                    {
                        int chaosRes = DamageModel.Capped(enemy.Effects[Stat.BaseChaosDamageResistancePct], MonsterModEffects.MaxResistance);
                        int dmg = (int)Math.Floor(g.ChaosDps * dt * (1.0 - chaosRes / 100.0));
                        if (dmg > 0) enemy.Life = (uint)Math.Max(0, (long)enemy.Life - dmg);
                    }
                }
            }
        }

        // Inextricable Fate: nearby stationary enemies gain a Grasping Vine every X ms.
        int vineMs = stats.GetValueOrDefault(Stat.LocalDisplayNearbyStationaryEnemiesGainAGraspingVineEveryXMs);
        if (vineMs > 0 && (double.IsNegativeInfinity(st.NextInextricableVineAt) || now >= st.NextInextricableVineAt))
        {
            st.NextInextricableVineAt = now + vineMs / 1000.0;
            var origin = player.Walk.Position(now);
            foreach (var (id, enemy) in player.Area.MonstersNear(origin, 60))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Walk.Moving(now)) continue;
                if (Dist(enemy.Walk.Position(now), origin) > 60) continue;
                var mst = Wave7MonsterOf(enemy);
                mst.VinesAnchor = enemy.Walk.Position(now);
                mst.GraspingVines = Math.Min(10, mst.GraspingVines + 1);
            }
        }

        // Instruments of Zeal: tick fanaticism check.
        AdvanceFanaticismLocked(player, stats, now);
    }

    /// <summary>Applies all Wave 8 derived/timed player stats in PlayerStatStep.Sources.</summary>
    internal static void ApplyWave8PlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        // Crystallised Omniscience: +All Elemental Resistances & +Elemental Penetration per 15 Omniscience.
        if (Get(stats, Stat.ModifiersToAttributesInsteadApplyToAscendance) != 0)
        {
            var (_, omniRes, omniPen) = ComputeOmniscienceBonuses(
                new Dictionary<uint, int>
                {
                    [Stat.ModifiersToAttributesInsteadApplyToAscendance] = 1,
                    [Stat.BaseAscendance] = Get(stats, Stat.BaseAscendance),
                    [Stat.Ascendance] = Get(stats, Stat.Ascendance),
                    [Stat.ElementalResistancePlusPctPer15Ascendance] = Get(stats, Stat.ElementalResistancePlusPctPer15Ascendance),
                    [Stat.PenetrateElementalResistancePctPer15Ascendance] = Get(stats, Stat.PenetrateElementalResistancePctPer15Ascendance),
                },
                Get(stats, Stat.BaseStrength), Get(stats, Stat.BaseDexterity), Get(stats, Stat.BaseIntelligence));
            if (omniRes != 0)
            {
                AddTo(stats, Stat.BaseFireDamageResistancePct, omniRes);
                AddTo(stats, Stat.BaseColdDamageResistancePct, omniRes);
                AddTo(stats, Stat.BaseLightningDamageResistancePct, omniRes);
            }
            if (omniPen != 0)
                AddTo(stats, Stat.BasePenetrateElementalResistancesPct, omniPen);
        }

        // Mask of the Tribunal: Mana Reservation Efficiency per 250 total attributes + Dominance ally bonuses.
        int mrePer250 = Get(stats, Stat.ManaReservationEfficiencyPlusPctPer250TotalAttributes);
        if (mrePer250 != 0)
        {
            long totalAttr = Math.Max(0L, player.Pools.Strength) + Math.Max(0L, player.Pools.Dexterity) + Math.Max(0L, player.Pools.Intelligence);
            long steps = totalAttr / 250;
            if (steps > 0) AddTo(stats, Stat.BaseManaReservationEfficiencyPlusPct, steps * mrePer250);
        }
        int domBlock = Get(stats, Stat.DominanceAdditionalBlockPctOnNearbyAlliesPer100Strength);
        int domCast = Get(stats, Stat.DominanceCastSpeedPlusPctOnNearbyAlliesPer100Intelligence);
        int domCrit = Get(stats, Stat.DominanceCriticalStrikeMultiplierPlusOnNearbyAlliesPer100Dexterity);
        if (domBlock != 0 && player.Pools.Strength >= 100) AddTo(stats, Stat.AdditionalBlockPct, (player.Pools.Strength / 100L) * domBlock);
        if (domCast != 0 && player.Pools.Intelligence >= 100) AddTo(stats, Stat.BaseCastSpeedPlusPct, (player.Pools.Intelligence / 100L) * domCast);
        if (domCrit != 0 && player.Pools.Dexterity >= 100) AddTo(stats, Stat.BaseCriticalStrikeMultiplierPlus, (player.Pools.Dexterity / 100L) * domCrit);

        // Mantra of Flames: added Fire Attack & Spell damage per active buff on the player.
        int mfAtkMin = Get(stats, Stat.MinimumAddedFireAttackDamagePerActiveBuff);
        int mfAtkMax = Get(stats, Stat.MaximumAddedFireAttackDamagePerActiveBuff);
        int mfSplMin = Get(stats, Stat.MinimumAddedFireSpellDamagePerActiveBuff);
        int mfSplMax = Get(stats, Stat.MaximumAddedFireSpellDamagePerActiveBuff);
        if (mfAtkMin != 0 || mfAtkMax != 0 || mfSplMin != 0 || mfSplMax != 0)
        {
            int buffs = Math.Max(1, player.Auras.Count + (player.FortificationOfCount(now) > 0 ? 1 : 0));
            if (mfAtkMin != 0) AddTo(stats, Stat.AttackMinimumAddedFireDamage, (long)buffs * mfAtkMin);
            if (mfAtkMax != 0) AddTo(stats, Stat.AttackMaximumAddedFireDamage, (long)buffs * mfAtkMax);
            if (mfSplMin != 0) AddTo(stats, Stat.SpellMinimumAddedFireDamage, (long)buffs * mfSplMin);
            if (mfSplMax != 0) AddTo(stats, Stat.SpellMaximumAddedFireDamage, (long)buffs * mfSplMax);
        }

        // Dyadus: main-hand ignite chance & off-hand added cold damage.
        var (dyadusIgnite, dyadusMinCold, dyadusMaxCold) = DyadusHandBonuses(player);
        if (dyadusIgnite != 0) AddTo(stats, Stat.BaseChanceToIgnitePct, dyadusIgnite);
        if (dyadusMinCold != 0) AddTo(stats, Stat.AttackMinimumAddedColdDamage, dyadusMinCold);
        if (dyadusMaxCold != 0) AddTo(stats, Stat.AttackMaximumAddedColdDamage, dyadusMaxCold);

        // Garb of the Ephemeral: local_strength_and_intelligence_requirement_+ (600) is an item requirement stat.
        _ = Get(stats, Stat.LocalStrengthAndIntelligenceRequirementPlus);

        if (!Wave8States.TryGetValue(player, out var st)) return;

        // Garb of the Ephemeral: Divinity (+15% more damage, -10% damage taken).
        if (st.DivinityUntil > now)
        {
            AddTo(stats, Stat.ActiveSkillDamagePlusPctFinal, 15);
            AddTo(stats, Stat.DamageTakenPlusPctFinal, -10);
            StatsChangeIn(st.DivinityUntil - now);
        }

        // The Goddess Unleashed: Her Blessing (+20% atk/move speed, 100% avoid chill/freeze/ignite).
        if (st.HerBlessingUntil > now)
        {
            int speed = Get(stats, Stat.AttackAndMovementSpeedPlusPctWithHerBlessing);
            int avoid = Get(stats, Stat.AvoidFreezeChillIgnitePctWithHerBlessing);
            if (speed != 0)
            {
                AddTo(stats, Stat.AttackSpeedPlusPct, speed);
                AddTo(stats, Stat.BaseMovementVelocityPlusPct, speed);
            }
            if (avoid != 0)
            {
                AddTo(stats, Stat.BaseAvoidChillPct, avoid);
                AddTo(stats, Stat.BaseAvoidFreezePct, avoid);
                AddTo(stats, Stat.BaseAvoidIgnitePct, avoid);
            }
            StatsChangeIn(st.HerBlessingUntil - now);
        }

        // Instruments of Zeal: Fanaticism (+75% more Cast Speed, +75% AoE, 75% reduced mana cost).
        if (st.FanaticismUntil > now)
        {
            AddTo(stats, Stat.BaseCastSpeedPlusPct, 75);
            AddTo(stats, Stat.BaseSkillAreaOfEffectPlusPct, 75);
            AddTo(stats, Stat.ManaCostPlusPct, -75);
            StatsChangeIn(st.FanaticismUntil - now);
        }

        // Marshal of Divinity: physical damage added as lightning per consumed Hallowing Flame (up to 80%).
        if (st.MarshalLightningUntil > now && st.MarshalLightningPct > 0)
        {
            AddTo(stats, Stat.PhysicalDamagePctToAddAsLightning, st.MarshalLightningPct);
            StatsChangeIn(st.MarshalLightningUntil - now);
        }

        // Wine of the Prophet: active Divination buff.
        if (st.DivinationBuffUntil > now)
        {
            switch (st.DivinationBuffKind)
            {
                case 0: AddTo(stats, Stat.DamagePlusPct, 40); break;
                case 1: AddTo(stats, Stat.CriticalStrikeChancePlusPct, 100); break;
                case 2: AddTo(stats, Stat.AttackAndCastSpeedPlusPct, 25); break;
                default: AddTo(stats, Stat.BaseMovementVelocityPlusPct, 30); break;
            }
            StatsChangeIn(st.DivinationBuffUntil - now);
        }

        // Unhallowed Rite: Spirit Infusion stacks (+5% spell damage & +5% cast speed per stack).
        if (st.SpiritInfusionUntil > now && st.SpiritInfusionStacks > 0)
        {
            AddTo(stats, Stat.SpellDamagePlusPct, st.SpiritInfusionStacks * 5L);
            AddTo(stats, Stat.BaseCastSpeedPlusPct, st.SpiritInfusionStacks * 5L);
            StatsChangeIn(st.SpiritInfusionUntil - now);
        }
    }

    static int FortificationOfCount(this Player player, double now) =>
        FortificationSessions.TryGetValue(player, out var f) ? f.Read(now).Current : 0;
}
