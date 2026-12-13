using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class UniqueKeystonePlayerState
    {
        public int DivineCharges;
        public double DivinityUntil = double.NegativeInfinity;
        public double NextSpiritChargeAt = double.NegativeInfinity;
        public double HerBlessingUntil = double.NegativeInfinity;
        public bool HadTemporalChains;
        public double NextVaalCarnageSoulAt = double.NegativeInfinity;
        public double NextVaalDominionAt = double.NegativeInfinity;
        public double NextSoulRegenTickAt = double.NegativeInfinity;
        public double SoulRegenerationUntil = double.NegativeInfinity;
    }

    static readonly Store<Player, UniqueKeystonePlayerState> UniqueKeystoneStates = new();
    static UniqueKeystonePlayerState UniqueKeystoneStateOf(Player player) => UniqueKeystoneStates.GetValue(player, static _ => new());

    static readonly string[] OmniTotalInputs = ["base_omni", "added_omni", "str", "dex", "intel"],
        OmniStepInputs = ["total_omni", "per_15"];

    public static int ComputeOmniscienceTotal(int baseOmni, int addedOmni, int str, int dex, int intel)
    {
        long omni = Math.Max(0L, (long)baseOmni + addedOmni + Math.Max(0, str) + Math.Max(0, dex) + Math.Max(0, intel));
        int code = (int)Math.Clamp(omni, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("omniscience_total_value", code, OmniTotalInputs, [baseOmni, addedOmni, str, dex, intel]), 0, int.MaxValue);
    }

    public static int ComputeOmniscienceStepBonus(int totalOmni, int per15)
    {
        int code = ActorScale.Saturate((long)(totalOmni / 15) * per15);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("omniscience_step_bonus", code, OmniStepInputs, [totalOmni, per15]), int.MinValue, int.MaxValue);
    }

    /// <summary>Crystallised Omniscience: computes all elemental resistance and penetration bonuses per 15 Omniscience.</summary>
    public static (int ElementalResistPct, int ElementalPenPct) ComputeOmniscienceBonuses(
        Func<uint, int> get, int baseStr, int baseDex, int baseInt)
    {
        if (get(Stat.ModifiersToAttributesInsteadApplyToAscendance) == 0)
            return (0, 0);
        int totalOmni = ComputeOmniscienceTotal(
            get(Stat.BaseAscendance), get(Stat.Ascendance),
            baseStr, baseDex, baseInt);
        return (
            ComputeOmniscienceStepBonus(totalOmni, get(Stat.ElementalResistancePlusPctPer15Ascendance)),
            ComputeOmniscienceStepBonus(totalOmni, get(Stat.PenetrateElementalResistancePctPer15Ascendance)));
    }

    /// <summary>Xoph's Inception / Pierce Fire: added fire attack damage per enemy pierced by the arrow.</summary>
    internal static DamageRange XophPierceAddedFireRange(IReadOnlyDictionary<uint, int> stats, int piercedEnemies)
    {
        if (piercedEnemies <= 0) return default;
        int min = Math.Max(0, stats.GetValueOrDefault(Stat.MinimumArrowFireDamageAddedForEachPierce));
        int max = Math.Max(min, stats.GetValueOrDefault(Stat.MaximumArrowFireDamageAddedForEachPierce));
        if (max == 0) return default;
        return new DamageRange((long)min * piercedEnemies, (long)max * piercedEnemies);
    }

    /// <summary>Dyadus: main-hand ignite chance and off-hand local added cold damage.</summary>
    static (int MainIgniteChancePct, int OffMinCold, int OffMaxCold) DyadusHandBonuses(Player player)
    {
        int ignite = 0, minCold = 0, maxCold = 0;
        var mods = ItemsFor(player).Mods;
        if (ActiveMainHand(player) is { } main)
            ignite = ItemModStats.Local(main.Item, mods).GetValueOrDefault(Stat.UniqueIgniteChancePctWhenInMainHand);
        if (ActiveOffHand(player) is { } off)
        {
            var local = ItemModStats.Local(off.Item, mods);
            minCold = local.GetValueOrDefault(Stat.UniqueLocalMinimumAddedColdDamageWhenInOffHand);
            maxCold = local.GetValueOrDefault(Stat.UniqueLocalMaximumAddedColdDamageWhenInOffHand);
        }
        return (ignite, minCold, Math.Max(minCold, maxCold));
    }

    /// <summary>Player hits an enemy: Garb of the Ephemeral (Divine Charges -> Divinity) &amp; Vaal Carnage / Vaal Dominion.</summary>
    internal static void OnUniqueKeystonePlayerHitEnemyLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!target.Hostile) return;
        var st = UniqueKeystoneStateOf(player);

        int divChance = stats.GetValueOrDefault(Stat.GainDivineChargeOnHitPct);
        int divMax = stats.GetValueOrDefault(Stat.MaximumDivineCharges);
        int divMs = stats.GetValueOrDefault(Stat.GainDivinityMsWhenReachingMaximumDivineCharges);
        if (divChance > 0 && divMax > 0 && st.DivinityUntil <= now && RandomRolls.Chance(divChance, 100, AreaRng(player)))
        {
            st.DivineCharges++;
            if (st.DivineCharges >= divMax)
            {
                st.DivineCharges = 0;
                st.DivinityUntil = now + (divMs > 0 ? divMs / 1000.0 : 10.0);
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }
        }

        if (target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
        {
            int vaalInterval = stats.GetValueOrDefault(Stat.GrantVaalAttackSoulOnHittingRareOrUniqueWithNonVaalSkillEveryXMs);
            if (vaalInterval > 0 && (double.IsNegativeInfinity(st.NextVaalCarnageSoulAt) || now >= st.NextVaalCarnageSoulAt))
            {
                st.NextVaalCarnageSoulAt = now + vaalInterval / 1000.0;
                if (stats.GetValueOrDefault(Stat.HasSoulGainPrevention) == 0 && player.VaalSouls.CanGain)
                    player.VaalSouls.Gain();
            }
        }

        int soulRegenSecs = stats.GetValueOrDefault(Stat.GainSoulRegenerationForXSecondsOnHitEvery500Ms);
        if (soulRegenSecs > 0 && (double.IsNegativeInfinity(st.NextVaalDominionAt) || now >= st.NextVaalDominionAt))
        {
            st.NextVaalDominionAt = now + 0.5;
            st.SoulRegenerationUntil = Math.Max(st.SoulRegenerationUntil, now + soulRegenSecs);
        }
    }

    /// <summary>The Goddess Unleashed: chance on ignite to gain Her Blessing for 3s and optionally blind nearby enemies.</summary>
    internal static void OnUniqueKeystoneIgniteLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int blessChance = stats.GetValueOrDefault(Stat.GainHerBlessingFor3SecondsOnIgnitePct);
        if (blessChance <= 0 || !RandomRolls.Chance(blessChance, 100, AreaRng(player))) return;
        var st = UniqueKeystoneStateOf(player);
        bool fresh = st.HerBlessingUntil <= now;
        st.HerBlessingUntil = now + 3.0;
        if (fresh) MarkPlayerStats(player, PlayerStatStep.Sources);
        int blindChance = stats.GetValueOrDefault(Stat.BlindNearbyEnemiesWhenGainingHerBlessingPct);
        if (blindChance > 0)
        {
            var origin = player.Walk.Position(now);
            int blindEffect = stats.GetValueOrDefault(Stat.BlindEffectPlusPct);
            foreach (var (id, enemy) in player.Area.MonstersNear(origin, Slayer.NearbyRadius))
                if (enemy.Hostile && !enemy.Dead && enemy.Life > 0 && Dist(enemy.Walk.Position(now), origin) <= Slayer.NearbyRadius)
                    InflictMonsterBlind(player, id, enemy, now, (blindChance, blindEffect, 4.0));
        }
    }

    /// <summary>Chains of Emancipation: immune to curses while at or above the configured Rage threshold.</summary>
    internal static bool HasChainsOfEmancipationCurseImmunity(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int req = stats.GetValueOrDefault(Stat.ImmuneToCursesWhileAtLeastXRage);
        if (req <= 0 || player.RageRetired) return false;
        return player.Rage.Read(now, RageStats.Inputs(player, stats.GetValueOrDefault)).Effective >= req;
    }

    /// <summary>Hale Negator: recovers % of maximum Life and ES when a Spirit Charge expires or is consumed.</summary>
    internal static void OnSpiritChargeRemovedOrExpiredLocked(Player player, int lostCharges, IReadOnlyDictionary<uint, int> stats)
    {
        if (lostCharges <= 0 || player.PlayerLife == 0) return;
        int lifePct = stats.GetValueOrDefault(Stat.GainPctLifeWhenSpiritChargeExpiresOrConsumed);
        if (lifePct > 0 && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            long heal = (long)player.PlayerMaxLife * lifePct * lostCharges / 100L;
            if (heal > 0)
            {
                double carry = 0;
                player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, heal, ref carry, minimum: 1);
            }
        }
        int esPct = stats.GetValueOrDefault(Stat.GainPctEsWhenSpiritChargeExpiresOrConsumed);
        if (esPct > 0 && player.EnergyShield.Maximum > 0)
        {
            double gain = (double)player.EnergyShield.Maximum * esPct * lostCharges / 100.0;
            if (gain > 0) player.EnergyShield.Gain(gain, EnergyShieldGainCeiling(player, stats));
        }
    }

    /// <summary>Advances periodic unique/keystone timers: Chains of Emancipation Temporal Chains loss -> max Rage, Hale Negator generation.</summary>
    internal static void AdvanceUniqueKeystoneEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (now <= from || player.PlayerLife == 0) return;
        var st = UniqueKeystoneStateOf(player);

        bool hasTc = HasPlayerDebuff(player, TemporalChainsPlayerBuffRow);
        if (st.HadTemporalChains && !hasTc
            && stats.GetValueOrDefault(Stat.GainMaxRageOnLosingTemporalChainsDebuff) != 0
            && !player.RageRetired)
        {
            var inputs = RageStats.Inputs(player, stats.GetValueOrDefault);
            player.Rage.Gain(inputs.Maximum, now, inputs, stats.GetValueOrDefault(Stat.HasSoulGainPrevention) != 0);
        }
        st.HadTemporalChains = hasTc;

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

        if (st.SoulRegenerationUntil > now
            && (double.IsNegativeInfinity(st.NextSoulRegenTickAt) || now >= st.NextSoulRegenTickAt))
        {
            st.NextSoulRegenTickAt = now + 1.0;
            if (stats.GetValueOrDefault(Stat.HasSoulGainPrevention) == 0 && player.VaalSouls.CanGain)
                player.VaalSouls.Gain();
        }
    }

    /// <summary>Applies derived and timed unique/keystone player stats (Omniscience pen, Dyadus, Garb Divinity, Goddess Blessing) in PlayerStatStep.Sources.</summary>
    internal static void ApplyUniqueKeystonePlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        if (Get(stats, Stat.ModifiersToAttributesInsteadApplyToAscendance) != 0)
        {
            var (_, omniPen) = ComputeOmniscienceBonuses(
                k => Get(stats, k),
                Get(stats, Stat.BaseStrength), Get(stats, Stat.BaseDexterity), Get(stats, Stat.BaseIntelligence));
            if (omniPen != 0) AddTo(stats, Stat.BasePenetrateElementalResistancesPct, omniPen);
        }

        var (dyadusIgnite, dyadusMinCold, dyadusMaxCold) = DyadusHandBonuses(player);
        if (dyadusIgnite != 0) AddTo(stats, Stat.BaseChanceToIgnitePct, dyadusIgnite);
        if (dyadusMinCold != 0) AddTo(stats, Stat.AttackMinimumAddedColdDamage, dyadusMinCold);
        if (dyadusMaxCold != 0) AddTo(stats, Stat.AttackMaximumAddedColdDamage, dyadusMaxCold);

        if (!UniqueKeystoneStates.TryGetValue(player, out var st)) return;

        if (st.DivinityUntil > now)
        {
            AddTo(stats, Stat.ActiveSkillDamagePlusPctFinal, 15);
            AddTo(stats, Stat.DamageTakenPlusPctFinal, -10);
            StatsChangeIn(st.DivinityUntil - now);
        }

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
    }
}
