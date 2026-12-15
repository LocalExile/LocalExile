using GameServer.Core.World;

public static partial class Game
{
    sealed class UniqueTriggerPlayerState
    {
        public readonly List<(int Maximum, double Until)> Manastorm = [];
        public double StunEsRegenFrom;
        public double StunEsRegenPerSecond;
        public double StunEsRegenUntil = double.NegativeInfinity;
        public double StunEsCarry;
        public double GuaranteedAttackCritUntil = double.NegativeInfinity;
    }

    static readonly Store<Player, UniqueTriggerPlayerState> UniqueTriggerStates = new();

    static UniqueTriggerPlayerState UniqueTriggerStateOf(Player player) => UniqueTriggerStates.GetValue(player, static _ => new());

    /// <summary>Direct spell casts can start life regeneration and sacrifice mana for Manastorm.</summary>
    static void OnManualSpellCastLocked(Player player, ushort skillId, int effect,
        IReadOnlyDictionary<uint, int> raw, double now)
    {
        int regenerate = raw.GetValueOrDefault(Stat.RegenerateXLifeOver1SecondOnCast);
        int manastormPct = raw.GetValueOrDefault(Stat.OnCastLoseAllManaGainPctAsMaximumLightningDamageFor4Seconds);
        if (regenerate > 0 || manastormPct > 0 && player.PlayerMana > 0)
        {
            var skills = SkillsFor(player);
            if (!skills.IsSpell(effect) || skills.IsAttack(effect) || IsTotemSkill(player, skillId)
                || skills.HasType(effect, "Triggered") || skills.HasType(effect, "InbuiltTrigger")
                || PlacedKind(SupportedSkill(player, skillId)) != (false, false)) return;
            if (regenerate > 0)
                BeginOneSecondRegeneration(player.CastRegenRecovery ??= new(), now, regenerate, raw.GetValueOrDefault);
            if (manastormPct <= 0 || player.PlayerMana == 0) return;
            uint sacrificed = player.PlayerMana;
            player.PlayerMana = 0;
            var st = UniqueTriggerStateOf(player);
            int maximum = ActorScale.Saturate((long)sacrificed * manastormPct / 100);
            // A weaker cast must neither replace the stronger buff nor refresh its duration.
            for (int i = st.Manastorm.Count - 1; i >= 0; i--)
                if (st.Manastorm[i].Until <= now || st.Manastorm[i].Maximum <= maximum) st.Manastorm.RemoveAt(i);
            st.Manastorm.Add((maximum, now + 4));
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
            double activeDt = Math.Max(0, Math.Min(now, state.StunEsRegenUntil) - Math.Max(from, state.StunEsRegenFrom));
            if (activeDt > 0 && stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                && stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
            {
                double gain = state.StunEsRegenPerSecond * activeDt + state.StunEsCarry;
                uint whole = (uint)Math.Min(uint.MaxValue, Math.Floor(gain));
                state.StunEsCarry = gain - Math.Floor(gain);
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

    /// <summary>Start recharge and apply the separate one-second regeneration effect on stun.</summary>
    internal static void RecordUniqueTriggerStunnedLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (stats.GetValueOrDefault(Stat.SpellDamagePlusPctFinalIfYouHaveBeenStunnedWhileCastingRecently) != 0
            && InSpellCast(player, now))
            RecordUniqueHitPlayerStunnedWhileCastingLocked(player, now);
        if (stats.GetValueOrDefault(Stat.EnergyShieldRechargeStartWhenStunned) != 0)
        {
            if (stats.GetValueOrDefault(Stat.KeystoneEternalYouth) != 0)
                StartLifeRechargeLocked(player, now, stats.GetValueOrDefault);
            else player.EnergyShield.StartRecharge(now, stats.GetValueOrDefault);
        }
        int pct = stats.GetValueOrDefault(Stat.RegeneratePctEnergyShieldOver1SecondWhenStunned);
        if (pct <= 0 || player.EnergyShield.Maximum == 0) return;
        var st = UniqueTriggerStateOf(player);
        st.StunEsRegenPerSecond = player.EnergyShield.Maximum * (pct / 100.0);
        st.StunEsRegenFrom = now;
        st.StunEsRegenUntil = now + 1.0;
    }

    /// <summary>Lash of Retribution: Your next non-Channelling Attack within X ms after being Crit is a guaranteed Critical Strike.</summary>
    internal static void RecordUniqueTriggerCritHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int ms = stats.GetValueOrDefault(Stat.AlwaysCritOnNextNonChannellingAttackWithinXMsAfterBeingCrit);
        if (ms <= 0) return;
        UniqueTriggerStateOf(player).GuaranteedAttackCritUntil = now + ms / 1000.0;
    }

    internal static bool ConsumeLashOfRetributionCritLocked(Player player, double now)
    {
        if (!UniqueTriggerStates.TryGetValue(player, out var st)) return false;
        if (st.GuaranteedAttackCritUntil <= now) return false;
        st.GuaranteedAttackCritUntil = double.NegativeInfinity;
        return true;
    }

    static void ClawStealChargeOnHitLocked(Player player, string? weaponClass, IReadOnlyDictionary<uint, int>? local,
        IReadOnlyDictionary<uint, int> stats, SpawnedMonster target, double now,
        string? secondClass = null, IReadOnlyDictionary<uint, int>? secondLocal = null)
    {
        int chance = stats.GetValueOrDefault(Stat.ClawStealPowerFrenzyEnduranceChargesOnHitPct);
        if (chance > 0 && (WeaponIdentity.CountsAs(weaponClass, local, "Claw")
            || secondClass is not null && WeaponIdentity.CountsAs(secondClass, secondLocal, "Claw")))
            StealMonsterChargesOnHitLocked(player, target, now, chance, AreaRng(player));
    }

    static int RecentFireBlock(Player player, IReadOnlyDictionary<uint, int> stats, int block, double now)
    {
        int per200 = stats.GetValueOrDefault(Stat.AttackBlockPctPer200FireHitDamageTakenRecently);
        if (per200 == 0) return block;
        long steps = player.RecentEvents.Amount(StatConditions.TakenFireHitDamage, now) / 200;
        long uncapped = Math.Max(player.Pools.BlockChanceUncapped, player.Pools.BlockChance);
        return (int)Math.Clamp(uncapped + block - player.Pools.BlockChance + steps * per200, 0, player.Pools.BlockChanceMax);
    }

    /// <summary>Applies derived and timed unique/notable stats in PlayerStatStep.Sources.</summary>
    internal static void ApplyUniqueTriggerPlayerStats(Player player, StatMap stats, double now)
    {
        if (!UniqueTriggerStates.TryGetValue(player, out var st)) return;

        // Manastorm: Added maximum lightning damage for 4s.
        foreach (var buff in st.Manastorm)
        {
            if (buff.Until <= now) continue;
            AddTo(stats, Stat.GlobalMaximumAddedLightningDamage, buff.Maximum);
            StatsChangeIn(buff.Until - now);
            break;
        }
    }
}
