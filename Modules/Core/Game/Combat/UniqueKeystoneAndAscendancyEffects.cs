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
        public SelfFireExposure? BlessingExposure;
        public double BlessingStart;
        public double NextVaalCarnageSoulAt = double.NegativeInfinity;
        public SoulHarvest? Harvest;
        public SingleUseCooldownState? ToadCooldown;
    }

    static readonly Store<Player, UniqueKeystonePlayerState> UniqueKeystoneStates = new();
    static UniqueKeystonePlayerState UniqueKeystoneStateOf(Player player) =>
        UniqueKeystoneStates.TryGetValue(player, out var state) ? state : UniqueKeystoneStates.GetOrCreateValue(player);

    static readonly string[] OmniTotalInputs = ["flat", "increased"],
        OmniStepInputs = ["total_omni", "per_15"],
        OmniRequirementInputs = ["omniscience", "percent"];

    // Each hybrid or all-attribute modifier converts once, before class starting values are added.
    internal static int ComputeOmniscienceTotal(IReadOnlyDictionary<uint, long> attributes, int baseOmni, LeagueRuntime? league)
    {
        decimal flat = baseOmni, increased = 0;
        foreach (var (key, value) in attributes)
        {
            if (key is Stat.StrengthPlusPct or Stat.DexterityPlusPct or Stat.IntelligencePlusPct or Stat.AllAttributesPlusPct)
                increased += value;
            else if (key != Stat.IntelligenceIs0 && AttributeModifiers.IsInput(key)) flat += value;
        }
        decimal code = decimal.Floor(flat * (100 + increased) / 100 + .5m);
        decimal valueOfStat = !Quantities.HasOverrides ? code
            : Quantities.Of("omniscience_total_value", code, OmniTotalInputs, [flat, increased], league);
        return (int)Math.Clamp(valueOfStat, 0, int.MaxValue);
    }

    internal static int ComputeOmniscienceStepBonus(int totalOmni, int per15, LeagueRuntime? league)
    {
        int code = ActorScale.Saturate((long)(totalOmni / 15) * per15);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("omniscience_step_bonus", code, OmniStepInputs, [totalOmni, per15], league),
                int.MinValue, int.MaxValue);
    }

    static int OmniscienceRequirement(int total, int percent, LeagueRuntime? league)
    {
        if (percent <= 0) return 0;
        long code = (long)total * percent / 100;
        return !Quantities.HasOverrides ? ActorScale.Saturate(code)
            : (int)Math.Clamp(Quantities.Of("omniscience_attribute_requirement", code, OmniRequirementInputs,
                [total, percent], league), 0, int.MaxValue);
    }

    public static void ConvertOmniscience(Dictionary<uint, int> sources, Dictionary<uint, long> raw, LeagueRuntime? league)
    {
        int total = ComputeOmniscienceTotal(raw, ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.BaseAscendance)
            + sources.GetValueOrDefault(Stat.Ascendance)), league);
        foreach (uint key in raw.Keys.ToArray())
            if (key != Stat.IntelligenceIs0 && AttributeModifiers.IsInput(key))
            {
                sources.Remove(key);
                raw.Remove(key);
            }
        sources.Remove(Stat.BaseAscendance);
        sources[Stat.Ascendance] = total;
        sources[Stat.OmniscienceForAttributeRequirements] = OmniscienceRequirement(total,
            sources.GetValueOrDefault(Stat.AttributeRequirementsCanBeSatisfiedByPctOfAscendance), league);
        Add(Stat.BaseResistAllElementsPct, Stat.ElementalResistancePlusPctPer15Ascendance);
        Add(Stat.BasePenetrateElementalResistancesPct, Stat.PenetrateElementalResistancePctPer15Ascendance);

        void Add(uint key, uint coefficient)
        {
            int per15 = sources.GetValueOrDefault(coefficient);
            if (per15 != 0) sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key)
                + ComputeOmniscienceStepBonus(total, per15, league));
        }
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

    /// <summary>Player hits an enemy: Garb of the Ephemeral (Divine Charges -> Divinity).</summary>
    internal static void OnUniqueKeystonePlayerHitEnemyLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!target.Hostile || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        int divChance = stats.GetValueOrDefault(Stat.GainDivineChargeOnHitPct);
        if (divChance <= 0) return;
        var st = UniqueKeystoneStateOf(player);
        int divMax = stats.GetValueOrDefault(Stat.MaximumDivineCharges);
        int divMs = stats.GetValueOrDefault(Stat.GainDivinityMsWhenReachingMaximumDivineCharges);
        if (divMax > 0 && divMs > 0 && st.DivinityUntil <= now
            && stats.GetValueOrDefault(Stat.CannotGainDivineCharges) == 0
            && RandomRolls.Chance(divChance, 100, AreaRng(player)))
        {
            if (++st.DivineCharges >= divMax)
            {
                st.DivineCharges = 0;
                st.DivinityUntil = now + divMs / 1000d;
                player.Area.Buffs.Clear(player.Id, 34, player.Id);
                player.Area.Buffs.Set(player.Id, new(1292, player.Id, U68: Buff.Seconds(divMs / 1000d)));
            }
            else player.Area.Buffs.Set(player.Id, new(34, player.Id, Stacks: (ushort)Math.Min(st.DivineCharges, ushort.MaxValue)));
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    // PassiveSkills[1886] uses a presence flag. Each Soul Harvest has an independent four-second clock.
    internal sealed class SoulHarvest
    {
        readonly double[] starts = new double[4];
        int held;
        double next = double.NegativeInfinity;

        public bool Add(double now)
        {
            if (now < next || held == starts.Length) return false;
            starts[held++] = now;
            next = now + .5;
            return true;
        }

        public int Advance(double from, double now)
        {
            int souls = 0;
            for (int i = held - 1; i >= 0; i--)
            {
                double start = starts[i];
                souls += (int)Math.Clamp(Math.Floor(now - start), 0, 4) - (int)Math.Clamp(Math.Floor(from - start), 0, 4);
                if (now >= start + 4) starts[i] = starts[--held];
            }
            return souls;
        }
    }

    static bool CanGainUniqueSoul(Player player, double now, IReadOnlyDictionary<uint, int> stats) =>
        !player.Closed && !player.LeavingArea && !player.VaalSoulsRetired && !player.Paused
        && player.PlayerLife > 0 && !InTown(player) && player.VaalPreventionUntil <= VaalResourceTime(player)
        && !VaalImmortalCallActive(player, now) && !SoulGainPreventedByStats(stats);

    static void VaalKeystoneHit(Player player, bool spell, int effect, double now)
    {
        int value = PlayerStat(player, spell ? Stat.GainSoulRegenerationForXSecondsOnHitEvery500Ms
            : Stat.GrantVaalAttackSoulOnHittingRareOrUniqueWithNonVaalSkillEveryXMs);
        if (value <= 0 || effect >= 0 && SkillsFor(player).IsVaal(effect)) return;
        if (spell)
        {
            if (effect >= 0 && SkillsFor(player).IsSpell(effect))
                (UniqueKeystoneStateOf(player).Harvest ??= new()).Add(now);
            return;
        }
        if (effect >= 0 && !SkillsFor(player).IsAttack(effect)) return;
        // PassiveSkills[1885] encodes the keystone as 1 and specifies 250 ms in its reminder text.
        int interval = value == 1 ? 250 : value;
        var state = UniqueKeystoneStateOf(player);
        if (now < state.NextVaalCarnageSoulAt) return;
        var stats = PlayerStatValues(player);
        if (!CanGainUniqueSoul(player, now, stats) || stats.GetValueOrDefault(Stat.PreventVaalSoulsOnHit) != 0) return;
        RefreshVaalSouls(player, onlyWhenChanged: true);
        if (!VaalRefreshCaches.TryGetValue(player, out var cache) || cache.AttackRows is not { Count: > 0 } rows
            || !player.VaalSouls.GainEligible(rows)) return;
        state.NextVaalCarnageSoulAt = now + interval / 1000d;
        QueueVaalSoulPresentationLocked(player, "Vaal Carnage");
    }

    /// <summary>The Goddess Unleashed: chance on ignite to gain Her Blessing for 3s and optionally blind nearby enemies.</summary>
    internal static void OnUniqueKeystoneIgniteLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int blessChance = stats.GetValueOrDefault(Stat.GainHerBlessingFor3SecondsOnIgnitePct);
        if (player.PlayerLife == 0 || blessChance <= 0 || !RandomRolls.Chance(blessChance, 100, AreaRng(player))) return;
        var st = UniqueKeystoneStateOf(player);
        bool fresh = st.HerBlessingUntil <= now;
        st.HerBlessingUntil = now + 3.0;
        if (fresh) st.BlessingStart = now;
        player.Area.Buffs.Set(player.Id, new(512, player.Id, U68: Buff.Seconds(3)));
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (!fresh) return;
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
            double heal = (double)player.PlayerMaxLife * lifePct * lostCharges / 100d;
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

    static void LostTemporalChains(Player player, double now)
    {
        if (player.RageRetired || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || HasPlayerDebuff(player, TemporalChainsPlayerBuffRow)) return;
        var stats = PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.GainMaxRageOnLosingTemporalChainsDebuff) == 0) return;
        var inputs = RageStats.Inputs(player, stats.GetValueOrDefault);
        if (player.Rage.Gain(inputs.Maximum, now, inputs, stats.GetValueOrDefault(Stat.HasSoulGainPrevention) != 0))
            MarkPlayerStats(player, PlayerStatStep.Rage);
    }

    internal static void AdvanceUniqueKeystoneEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (now <= from || player.PlayerLife == 0 || player.Closed || player.LeavingArea || InTown(player)) return;
        int interval = stats.GetValueOrDefault(Stat.GainSpiritChargeEveryXMs);
        if (!UniqueKeystoneStates.TryGetValue(player, out var st))
        {
            if (interval <= 0) return;
            st = UniqueKeystoneStateOf(player);
        }

        if (interval <= 0) st.NextSpiritChargeAt = double.NegativeInfinity;
        else
        {
            double step = interval / 1000d;
            if (double.IsNegativeInfinity(st.NextSpiritChargeAt)) st.NextSpiritChargeAt = from + step;
            if (now >= st.NextSpiritChargeAt)
            {
                double ticks = Math.Floor((now - st.NextSpiritChargeAt) / step) + 1;
                st.NextSpiritChargeAt += ticks * step;
                GainSpiritChargeLocked(player, st.NextSpiritChargeAt - step, (int)Math.Min(ushort.MaxValue, ticks));
            }
        }

        if (st.HerBlessingUntil > from)
        {
            // BuffDefinitions[512] burns for 33% of maximum Life plus ES per second.
            double start = Math.Max(from, st.BlessingStart), end = Math.Min(now, st.HerBlessingUntil);
            if (end > start && stats.GetValueOrDefault(Stat.GainHerBlessingFor3SecondsOnIgnitePct) > 0)
            {
                var exposure = st.BlessingExposure ??= new();
                exposure.Accrue(player, start, end, .33 * (player.PlayerMaxLife + (double)player.Pools.EnergyShield));
                TakeSelfFireDamage(player, now, stats, exposure);
            }
            else st.BlessingExposure?.Clear();
            if (now >= st.HerBlessingUntil)
            {
                st.BlessingExposure?.Clear();
                player.Area.Buffs.Clear(player.Id, 512, player.Id);
            }
        }
        if (st.DivinityUntil > from && now >= st.DivinityUntil) player.Area.Buffs.Clear(player.Id, 1292, player.Id);
        if (st.Harvest is not { } harvest) return;
        if (stats.GetValueOrDefault(Stat.GainSoulRegenerationForXSecondsOnHitEvery500Ms) <= 0)
        {
            st.Harvest = null;
            return;
        }
        int grants = harvest.Advance(from, now);
        if (grants == 0 || !CanGainUniqueSoul(player, now, stats)) return;
        RefreshVaalSouls(player, onlyWhenChanged: true);
        if (!VaalRefreshCaches.TryGetValue(player, out var cache) || cache.HarvestRows is not { Count: > 0 } rows
            || !player.VaalSouls.GainEligible(rows)) return;
        while (--grants > 0 && player.VaalSouls.GainEligible(rows)) { }
        QueueVaalSoulPresentationLocked(player, "Vaal Dominion");
    }

    /// <summary>Applies derived and timed unique/keystone player stats (Garb Divinity, Goddess Blessing) in PlayerStatStep.Sources.</summary>
    internal static void ApplyUniqueKeystonePlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        if (!UniqueKeystoneStates.TryGetValue(player, out var st)) return;

        if (st.DivineCharges > 0 && Get(stats, Stat.MaximumDivineCharges) > 0)
            stats[Stat.CurrentDivineCharges] = st.DivineCharges;
        if (st.DivinityUntil > now && Get(stats, Stat.GainDivinityMsWhenReachingMaximumDivineCharges) > 0)
        {
            // BuffDefinitions[1292], Divinity. Both final modifiers apply only to elemental damage.
            AddTo(stats, Stat.BaseActorScalePlusPct, 20);
            stats[Stat.ImmuneToCurses] = 1;
            stats[Stat.CannotGainDivineCharges] = 1;
            stats[Stat.DivinityElementalDamagePlusPctFinal] = 75;
            stats[Stat.DivinityElementalDamageTakenPlusPctFinal] = -25;
            stats[Stat.CombinedElementalDamagePlusPctFinal] = ActorScale.Saturate(
                Math.Max(0, 100L + Get(stats, Stat.CombinedElementalDamagePlusPctFinal)) * 175 / 100 - 100);
            stats[Stat.ElementalDamageTakenPlusPctFinal] = ActorScale.Saturate(
                Math.Max(0, 100L + Get(stats, Stat.ElementalDamageTakenPlusPctFinal)) * 75 / 100 - 100);
            StatsChangeIn(st.DivinityUntil - now);
        }

        if (st.HerBlessingUntil > now && Get(stats, Stat.GainHerBlessingFor3SecondsOnIgnitePct) > 0)
        {
            stats[Stat.HaveHerBlessing] = 1;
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
