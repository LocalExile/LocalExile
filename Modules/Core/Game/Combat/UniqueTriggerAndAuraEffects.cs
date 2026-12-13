using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FireHitDamageTakenEvent = "fire_hit_damage_taken";

    sealed class UniqueTriggerPlayerState
    {
        public long KalisaManaSpent;
        public double KalisaCritUntil = double.NegativeInfinity;
        public int ManastormMaxLightning;
        public double ManastormUntil = double.NegativeInfinity;
        public double StunEsRegenPerSecond;
        public double StunEsRegenUntil = double.NegativeInfinity;
        public double StunEsCarry;
        public double GuaranteedAttackCritUntil = double.NegativeInfinity;
    }

    static readonly Store<Player, UniqueTriggerPlayerState> UniqueTriggerStates = new();

    static UniqueTriggerPlayerState UniqueTriggerStateOf(Player player) => UniqueTriggerStates.GetValue(player, static _ => new());

    /// <summary>Kalisa's Grace: tracks cumulative mana spent in 800-mana windows for temporary critical strike chance.</summary>
    internal static void RecordKalisaManaSpentLocked(Player player, uint amount, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (amount == 0) return;
        int critBonus = stats.GetValueOrDefault(Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana);
        if (critBonus == 0) return;
        var st = UniqueTriggerStateOf(player);
        st.KalisaManaSpent += amount;
        if (st.KalisaManaSpent >= 800)
        {
            st.KalisaManaSpent %= 800;
            st.KalisaCritUntil = now + 2.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    /// <summary>Manastorm: sacrifices all current Mana on spell cast to grant Added Maximum Lightning Damage for 4 seconds.</summary>
    internal static void OnUniqueTriggerSkillUseLocked(Player player, int effect, bool activated,
        IReadOnlyDictionary<uint, int> raw, double now)
    {
        if (!activated || player.PlayerLife == 0 || effect < 0) return;
        var skills = SkillsFor(player);
        if (!skills.IsSpell(effect) || skills.IsAttack(effect)) return;

        if (raw.GetValueOrDefault(Stat.OnCastLoseAllManaGainPctAsMaximumLightningDamageFor4Seconds) is int manastormPct and > 0
            && player.PlayerMana > 0)
        {
            uint sacrificed = player.PlayerMana;
            player.PlayerMana = 0;
            var st = UniqueTriggerStateOf(player);
            st.ManastormMaxLightning = ActorScale.Saturate((long)sacrificed * manastormPct / 100);
            st.ManastormUntil = now + 4.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            player.Frames.Area?.Life.Resend(player);
        }
    }

    /// <summary>Advances Energy Shield regeneration triggered when stunned.</summary>
    internal static void AdvanceUniqueTriggerDegenAndRegenLocked(Player player, double from, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        double dt = now - from;
        if (dt <= 0 || player.PlayerLife == 0) return;

        if (UniqueTriggerStates.TryGetValue(player, out var state) && state.StunEsRegenPerSecond > 0
            && state.StunEsRegenUntil > from)
        {
            double activeDt = Math.Max(0, Math.Min(now, state.StunEsRegenUntil) - from);
            if (activeDt > 0 && stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                && stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
            {
                double gain = state.StunEsRegenPerSecond * activeDt + state.StunEsCarry;
                uint whole = (uint)Math.Floor(gain);
                state.StunEsCarry = gain - whole;
                if (whole > 0)
                    player.EnergyShield.Gain(whole, EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, stats));
            }
            if (now >= state.StunEsRegenUntil)
            {
                state.StunEsRegenPerSecond = 0;
                state.StunEsCarry = 0;
            }
        }
    }

    /// <summary>Notable: Regenerate #% of Energy Shield over 1 second when Stunned.</summary>
    internal static void RecordUniqueTriggerStunnedLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.RegeneratePctEnergyShieldOver1SecondWhenStunned);
        if (pct <= 0 || player.EnergyShield.Maximum == 0) return;
        var st = UniqueTriggerStateOf(player);
        st.StunEsRegenPerSecond = player.EnergyShield.Maximum * (pct / 100.0);
        st.StunEsRegenUntil = now + 1.0;
    }

    /// <summary>Lash of Retribution: Your next non-Channelling Attack within X ms after being Crit is a guaranteed Critical Strike.</summary>
    internal static void RecordUniqueTriggerCritHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int ms = stats.GetValueOrDefault(Stat.AlwaysCritOnNextNonChannellingAttackWithinXMsAfterBeingCrit);
        if (ms <= 0) return;
        UniqueTriggerStateOf(player).GuaranteedAttackCritUntil = now + ms / 1000.0;
    }

    internal static bool ConsumeLashOfRetributionCritLocked(Player player, bool attack, bool channelled, double now)
    {
        if (!attack || channelled || !UniqueTriggerStates.TryGetValue(player, out var st)) return false;
        if (st.GuaranteedAttackCritUntil <= now) return false;
        st.GuaranteedAttackCritUntil = double.NegativeInfinity;
        return true;
    }

    /// <summary>Dawnbreaker: records fire hit damage taken recently (reduces attack block per 200 fire hit damage).</summary>
    internal static void RecordUniqueTriggerFireHitTakenLocked(Player player, int fireDamage, double now)
    {
        if (fireDamage <= 0) return;
        player.RecentEvents.RecordAmount(FireHitDamageTakenEvent, now, fireDamage);
        if (StatSourceValues(player).GetValueOrDefault(Stat.AttackBlockPctPer200FireHitDamageTakenRecently) != 0)
            MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Notable: Claw hits have #% chance to Steal a Power, Frenzy, or Endurance Charge on Hit.</summary>
    internal static void ClawStealChargeOnHitLocked(Player player, SkillCatalog.Unarmed weapon,
        IReadOnlyDictionary<uint, int> playerStats, SpawnedMonster target)
    {
        if (!target.Hostile) return;
        int chance = playerStats.GetValueOrDefault(Stat.ClawStealPowerFrenzyEnduranceChargesOnHitPct);
        if (chance <= 0 || !WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw")) return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var stolen = (ChargeType)AreaRng(player).Next(3);
        ChargesOf(player).Enqueue(new ChargeEvent.Grant(stolen, 1, "claw steal charge"));
    }

    /// <summary>Applies derived and timed unique/notable stats in PlayerStatStep.Sources.</summary>
    internal static void ApplyUniqueTriggerPlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        // Dawnbreaker: -1% Attack Block per 200 Fire Damage Taken from Hits Recently.
        int blockPerFire = Get(stats, Stat.AttackBlockPctPer200FireHitDamageTakenRecently);
        if (blockPerFire != 0)
        {
            long fireTaken = player.RecentEvents.Amount(FireHitDamageTakenEvent, now);
            long steps = fireTaken / 200;
            if (steps > 0) AddTo(stats, Stat.AdditionalBlockPct, steps * blockPerFire);
        }

        // Notable: #% less/more Damage Taken per active Totem.
        int takenPerTotem = Get(stats, Stat.DamageTakenPlusPctFinalPerTotem);
        if (takenPerTotem != 0)
        {
            int activeTotems = 0;
            foreach (var totem in player.Totems.All)
                if (totem.Alive(now)) activeTotems++;
            if (activeTotems > 0)
                AddTo(stats, Stat.DamageTakenPlusPctFinal, (long)takenPerTotem * activeTotems);
        }

        // Notable: Physical Damage Taken + per Character Level.
        int physPerLevel = Get(stats, Stat.PhysicalDamageTakenPlusPerLevel);
        if (physPerLevel != 0)
            AddTo(stats, Stat.PhysicalDamageTakenPlus, (long)physPerLevel * player.Pools.Level);

        if (!UniqueTriggerStates.TryGetValue(player, out var st)) return;

        // Kalisa's Grace: Critical Strike Chance for 2s when you spend 800 Mana.
        if (st.KalisaCritUntil > now)
        {
            int bonus = Get(stats, Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana);
            if (bonus != 0) AddTo(stats, Stat.AdditionalBaseCriticalStrikeChance, bonus);
            StatsChangeIn(st.KalisaCritUntil - now);
        }

        // Manastorm: Added maximum lightning damage for 4s.
        if (st.ManastormUntil > now && st.ManastormMaxLightning > 0)
        {
            AddTo(stats, Stat.GlobalMaximumAddedLightningDamage, st.ManastormMaxLightning);
            StatsChangeIn(st.ManastormUntil - now);
        }
    }
}
