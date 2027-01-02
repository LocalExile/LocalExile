using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Hostile monster Energy Shield: initialized from MonsterCatalog.BaseEnergyShield (Game.exe 0x141e780ef:
// 40% × MonsterTypes.EnergyShield% of base life) plus ES mods (maximum_life_%_to_add_as_maximum_energy_shield,
// maximum_energy_shield_+%). Non-chaos hit and DoT damage is absorbed before Life, chaos bypasses ES unless the
// monster has chaos_damage_does_not_bypass_energy_shield or Chaos Inoculation, and recharge begins after 4 s without
// taking damage (scaled by energy_shield_delay_-%) at 33.333%/s (2000%/min per Monster.ot, scaled by
// energy_shield_recharge_rate_+%, e.g. Merveil/Piety -65%).
public static partial class Game
{
    const double MonsterEsBaseRechargeDelaySeconds = 4.0;

    sealed class MonsterEsState
    {
        public uint Max;
        public uint Current;
        public double LastHitAt = double.NegativeInfinity;
        public double RechargeCarry;
        public double RegenerationCarry;
        public double LeechCarry;
        public LeechRecoveryState? Leech;
        public bool Counted;
        /// <summary>The maximum life a converted monster's shield was last read from.</summary>
        public uint Life;
    }

    sealed class AreaMonsterEsCounter
    {
        public int Count;
    }

    static readonly RuleTable<SpawnedMonster, MonsterEsState> MonsterEsStates = new();
    static readonly Store<GameArea, AreaMonsterEsCounter> AreaMonsterEsCounts = new();
    static volatile bool AnyMonsterEsState;

    sealed class KosisBeamState
    {
        public int Generation;
        public ushort Sequence;
    }

    // Module-owned so a hot reload/unload drops it with the module (RuleTable empties on unload), keeping Kosis beam
    // state out of the Gateway actor.
    static readonly RuleTable<SpawnedMonster, KosisBeamState> KosisBeams = new();

    internal static bool HasKosisBeam(SpawnedMonster m) => KosisBeams.TryGetValue(m, out _);

    internal static (int Generation, ushort Sequence)? KosisBeamOf(SpawnedMonster m) =>
        KosisBeams.TryGetValue(m, out var beam) ? (beam.Generation, beam.Sequence) : null;

    internal static void SetKosisBeam(SpawnedMonster m, int generation, ushort sequence)
    {
        if (KosisBeams.TryGetValue(m, out var beam))
        {
            beam.Generation = generation;
            beam.Sequence = sequence;
        }
        else KosisBeams.Add(m, new KosisBeamState { Generation = generation, Sequence = sequence });
    }

    internal static (int Generation, ushort Sequence)? ClearKosisBeam(SpawnedMonster m)
    {
        if (!KosisBeams.TryGetValue(m, out var beam)) return null;
        KosisBeams.Remove(m);
        return (beam.Generation, beam.Sequence);
    }

    static bool HasAreaMonsterEs(GameArea area) =>
        AnyMonsterEsState && AreaMonsterEsCounts.TryGetValue(area, out var c) && c.Count > 0;

    static bool MonsterEsEnabled => SystemSettings.Default.MonsterEsEnabled;
    static bool MonsterSpeciesModsEnabled => SystemSettings.Default.MonsterSpeciesModsEnabled;
    static bool MonsterArmourEnabled => SystemSettings.Default.MonsterArmourEnabled;
    static int MonsterBaseCritChancePermyriad => SystemSettings.Default.MonsterBaseCritChancePermyriad;
    static double MonsterAilmentThresholdScaling => SystemSettings.Default.MonsterAilmentThresholdScaling;

    /// <summary>Computes a hostile monster's maximum Energy Shield from its variety's base ES and its current
    /// <see cref="MonsterModEffects"/>. Returns 0 when <c>monster_es_enabled</c> is 0, except for a converted monster:
    /// for it the setting is read only as it becomes hostile.</summary>
    public static uint ComputeMonsterMaxEnergyShield(MonsterCatalog.Variety? variety, int level, long baseLife,
        uint maxLife, MonsterModEffects effects) =>
        ComputeMonsterMaxEnergyShield(variety, level, baseLife, maxLife, effects, converted: false);

    /// <summary>As above; <paramref name="converted"/> when <paramref name="maxLife"/> is what
    /// <see cref="SpawnedMonster.LifeConvertedToShield"/>'s conversion left.</summary>
    public static uint ComputeMonsterMaxEnergyShield(MonsterCatalog.Variety? variety, int level, long baseLife,
        uint maxLife,
        MonsterModEffects effects, bool converted)
    {
        if (!converted && !MonsterEsEnabled) return 0;
        int baseEs = (variety is not null ? Monsters.BaseEnergyShield(variety, level, baseLife) ?? 0 : 0)
            + Math.Max(0, effects[Stat.BaseMaximumEnergyShield]);
        int convertPct = converted ? effects[Stat.MaximumLifePctToConvertToMaximumEnergyShield] : 0;
        if (convertPct > 0)
        {
            // maxLife is what the conversion left: scale the unconverted figure by any life change outside the effects.
            uint raw = (uint)effects.MaxLife((int)Math.Clamp(baseLife, 1, int.MaxValue), level);
            maxLife = (uint)Math.Min(uint.MaxValue,
                Math.Round((double)raw * maxLife / effects.LifeAfterConversion(raw)));
        }
        return effects.MaxEnergyShield(baseEs, maxLife, convertPct);
    }

    // chill_and_freeze_duration_based_on_%_energy_shield: chill effect and freeze duration read the shield, not life.
    // Kept as a share of the life the ailment threshold reads, so that threshold's scaling applies to it too.
    static void SetMonsterColdThreshold(SpawnedMonster m, uint maxEs)
    {
        int pct = m.Effects[Stat.ChillAndFreezeDurationBasedOnPctEnergyShield];
        if (pct > 0 && m.LifeConvertedToShield)
            m.Ailments.ColdThresholdScale = SoloMonsterShield(m, maxEs) * pct / 100
                / Math.Max(1u, m.MaxLifeWithoutParty ?? m.MaxLife);
    }

    /// <summary>The shield without the party's share, as life-based thresholds read MaxLifeWithoutParty.</summary>
    internal static double SoloMonsterShield(SpawnedMonster m, uint shield)
    {
        if (m.MaxLifeWithoutParty is not uint solo) return shield;
        long baseLife = m.Variety is { } variety ? Monsters.BaseLife(variety, m.Level) ?? (long)solo : solo;
        return ComputeMonsterMaxEnergyShield(m.Variety, m.Level, baseLife, solo, m.Effects, m.LifeConvertedToShield);
    }

    // A converted monster keeps 1% of its life, so the shield follows that life: after a maximum life change the pool
    // keeps its fraction, and after a module reload emptied the state the shield comes back full.
    static void FollowConvertedLifeLocked(GameArea area, uint id, SpawnedMonster m)
    {
        if (m.Dead || m.Life == 0) return;
        if (!MonsterEsStates.TryGetValue(m, out var state))
        {
            long baseLife = m.Variety is { } variety
                ? Monsters.BaseLife(variety, m.Level) ?? (long)m.MaxLife : m.MaxLife;
            InitMonsterEnergyShield(area, m,
                ComputeMonsterMaxEnergyShield(m.Variety, m.Level, baseLife, m.MaxLife, m.Effects, converted: true));
            if (id != 0 && MonsterEsStates.TryGetValue(m, out state))
                area.Life.Set(id, AreaLife.EnergyShieldPool, state.Current);
            return;
        }
        if (state.Life != m.MaxLife) RefreshMonsterMaxEnergyShieldLocked(area, id, m);
    }

    public static void RefreshMonsterMaxEnergyShieldLocked(GameArea area, uint id, SpawnedMonster monster)
    {
        monster.RebuildStats();
        if ((!monster.LifeConvertedToShield && !MonsterEsEnabled) || monster.Dead || monster.Life == 0) return;
        long baseLife = monster.Variety is { } variety
            ? Monsters.BaseLife(variety, monster.Level) ?? (long)monster.MaxLife : monster.MaxLife;
        uint maximum = ComputeMonsterMaxEnergyShield(monster.Variety, monster.Level, baseLife, monster.MaxLife,
            monster.Effects,
            monster.LifeConvertedToShield);
        SyncMonsterMaxEnergyShieldLocked(area, id, monster, maximum);
    }

    static uint InitialMonsterEnergyShield(MonsterModEffects effects, uint maxEs) =>
        effects[Stat.StartAtZeroEnergyShield] != 0 ? 0 : maxEs;

    /// <summary>Initializes Energy Shield state for a newly spawned hostile monster. No-op when <paramref name="maxEs"/> is 0.</summary>
    public static void InitMonsterEnergyShield(GameArea area, SpawnedMonster m, uint maxEs)
    {
        if (maxEs == 0) return;
        AnyMonsterEsState = true;
        var state = MonsterEsStates.GetValue(m, _ => new MonsterEsState());
        if (!state.Counted)
        {
            state.Counted = true;
            AreaMonsterEsCounts.GetValue(area, _ => new AreaMonsterEsCounter()).Count++;
        }
        state.Max = maxEs;
        state.Life = m.MaxLife;
        SetMonsterColdThreshold(m, maxEs);
        state.Current = InitialMonsterEnergyShield(m.Effects, maxEs);
        state.LastHitAt = double.NegativeInfinity;
        state.RechargeCarry = state.RegenerationCarry = state.LeechCarry = 0;
        state.Leech = null;
    }

    /// <summary>Updates a monster's maximum Energy Shield dynamically (e.g., entering/leaving an allied Discipline aura)
    /// and syncs the client's <c>maximum_energy_shield</c> stat (via <see cref="AreaStats"/> so late joiners see it)
    /// and ES pool when it changes.</summary>
    public static void SyncMonsterMaxEnergyShieldLocked(GameArea area, uint id, SpawnedMonster m, uint newMax)
    {
        if ((!m.LifeConvertedToShield && !MonsterEsEnabled) || m.Dead || m.Life == 0) return;
        bool had = MonsterEsStates.TryGetValue(m, out var state);
        uint oldMax = had ? state!.Max : 0;
        // A converted monster's shield is its life: when maximum life moved, the pool keeps its fraction.
        bool keepFraction = m.LifeConvertedToShield && oldMax > 0 && state!.Life != m.MaxLife;
        if (had) state!.Life = m.MaxLife;
        if (oldMax == newMax) return;
        if (!had && newMax == 0) return;
        AnyMonsterEsState = true;
        state ??= MonsterEsStates.GetValue(m, _ => new MonsterEsState());
        if (newMax > 0 && !state.Counted)
        {
            state.Counted = true;
            AreaMonsterEsCounts.GetValue(area, _ => new AreaMonsterEsCounter()).Count++;
        }
        else if (newMax == 0 && state.Counted)
        {
            state.Counted = false;
            if (AreaMonsterEsCounts.TryGetValue(area, out var c) && c.Count > 0) c.Count--;
        }
        state.Max = newMax;
        state.Life = m.MaxLife;
        SetMonsterColdThreshold(m, newMax);
        if (keepFraction)
        {
            state.Current = (uint)Math.Min(newMax, Math.Round((double)state.Current * newMax / oldMax));
        }
        else if (newMax > oldMax)
        {
            uint gained = newMax - oldMax;
            state.Current = (uint)Math.Min(newMax, (long)state.Current + gained);
        }
        else
        {
            state.Current = Math.Min(state.Current, newMax);
        }
        if (state.Current >= newMax) state.RechargeCarry = state.RegenerationCarry = 0;
        if (state.Current == state.Max)
        {
            state.Leech = null;
            state.LeechCarry = 0;
        }
        area.Stats.Set(id, Stat.MaximumEnergyShield, (int)newMax);
        area.Life.Set(id, AreaLife.EnergyShieldPool, state.Current);
    }

    /// <summary>True if the monster currently has a positive Energy Shield pool.</summary>
    public static bool HasMonsterEnergyShield(SpawnedMonster m) =>
        AnyMonsterEsState && MonsterEsStates.TryGetValue(m, out var s) && s.Max > 0;

    /// <summary>Current and maximum Energy Shield of <paramref name="m"/> (0, 0 when it has none).</summary>
    public static (uint Current, uint Max) MonsterEnergyShieldOf(SpawnedMonster m) =>
        AnyMonsterEsState && MonsterEsStates.TryGetValue(m, out var s) ? (s.Current, s.Max) : (0u, 0u);

    /// <summary>True when a monster is immune to <paramref name="type"/> (stat or CI).</summary>
    internal static bool MonsterIsImmuneTo(MonsterModEffects effects, DamageType type) =>
        effects.IsImmuneTo(type) || (type == DamageType.Chaos && effects[Stat.KeystoneChaosInoculation] != 0);

    /// <summary>True when a monster is immune to chaos damage (Chaos Immunity stat or Chaos Inoculation).</summary>
    internal static bool MonsterChaosImmune(SpawnedMonster m) =>
        MonsterIsImmuneTo(m.Effects, DamageType.Chaos);

    /// <summary>Computes a monster's effective Energy Shield bypass percentages (0..100) and chaos immunity,
    /// matching <see cref="AbsorbMonsterEnergyShieldLocked"/>.</summary>
    internal static (bool ChaosImmune, int NonChaosBypassPct, int ChaosBypassPct)
        MonsterEnergyShieldBypass(SpawnedMonster m)
    {
        var effects = m.Effects;
        bool chaosImmune = MonsterChaosImmune(m);
        bool divine = effects[Stat.KeystoneDivineFlesh] != 0;
        if (divine || effects[Stat.VirtualEnergyShieldProtectsMana] != 0 || effects[Stat.KeystoneEldritchBattery] != 0)
            return (chaosImmune, 100, 100);
        int nonChaosBypass = Math.Clamp(effects[Stat.BaseNonChaosDamageBypassEnergyShieldPct], 0, 100);
        int chaosBypass = 0;
        if (!chaosImmune && effects[Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
            && effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0
            && (effects[Stat.ChaosDamageDoesNotBypassEnergyShieldWhileNotLowLife] == 0
                || (long)m.Life * 100 <= (long)m.MaxLife * LowLifeThresholdPct(effects.Stats)))
        {
            long protectedPct = (long)effects[Stat.BaseChaosDamageDamagesEnergyShieldPct]
                + effects[Stat.ChaosDamageDamagesEnergyShieldPct];
            chaosBypass = (int)Math.Clamp(100 - protectedPct, 0, 100);
        }
        return (chaosImmune, nonChaosBypass, chaosBypass);
    }

    // A single damage type reaches life through either the bypassed points or the exhausted shield.
    static uint DotDamageToKill(SpawnedMonster m, bool chaos)
    {
        uint shield = MonsterEnergyShieldOf(m).Current;
        if (shield == 0) return m.Life;
        var bypasses = MonsterEnergyShieldBypass(m);
        int bypass = chaos ? bypasses.ChaosBypassPct : bypasses.NonChaosBypassPct;
        long throughShield = (long)m.Life + shield;
        long lethal = bypass == 0 ? throughShield : Math.Min(throughShield, (m.Life * 100L + bypass - 1) / bypass);
        return (uint)Math.Min(uint.MaxValue, lethal);
    }

    static MonsterIgnites.Projection MonsterDotProjection(SpawnedMonster monster, DamageType primary)
    {
        var (immune, nonChaosBypass, chaosBypass) = MonsterEnergyShieldBypass(monster);
        return new(monster.Life, MonsterEnergyShieldOf(monster).Current,
            primary == DamageType.Chaos ? chaosBypass : nonChaosBypass, chaosBypass, immune);
    }

    /// <summary>Absorbs non-chaos hit or DoT damage into the monster's Energy Shield before Life, interrupts ES recharge,
    /// publishes the updated ES pool via S→C 0x1b1 (pool 2), and returns the remaining damage to apply to Life.</summary>
    public static int AbsorbMonsterEnergyShieldLocked(GameArea area, SpawnedMonster m, int damage, int chaosDamage, double now)
    {
        if (damage > 0 && m.LifeConvertedToShield && !MonsterEsStates.TryGetValue(m, out _))
            FollowConvertedLifeLocked(area, m.ObjectId, m);
        if (damage <= 0) return damage;
        chaosDamage = Math.Clamp(chaosDamage, 0, damage);
        if (chaosDamage > 0 && MonsterChaosImmune(m))
        {
            damage -= chaosDamage;
            if (damage == 0) return 0;
            chaosDamage = 0;
        }
        if (!HasAreaMonsterEs(area)) return damage;
        if (!MonsterEsStates.TryGetValue(m, out var state) || state.Max == 0) return damage;
        var effects = m.Effects;
        var (_, nonChaosBypassPct, chaosBypassPct) = MonsterEnergyShieldBypass(m);
        bool divine = effects[Stat.KeystoneDivineFlesh] != 0;
        if (!divine && (effects[Stat.VirtualEnergyShieldProtectsMana] != 0 || effects[Stat.KeystoneEldritchBattery] != 0))
            return damage;
        if (effects[Stat.EnergyShieldRechargeNotDelayedByDamage] == 0)
        {
            if (double.IsFinite(now)) state.LastHitAt = now;
            state.RechargeCarry = 0;
        }
        if (divine) return damage;
        int bypassDamage = (int)((long)(damage - chaosDamage) * nonChaosBypassPct / 100)
            + (int)((long)chaosDamage * chaosBypassPct / 100);
        int shieldDamage = damage - bypassDamage;
        uint absorbed = state.Current > 0 && shieldDamage > 0 ? Math.Min(state.Current, (uint)shieldDamage) : 0;
        if (absorbed > 0)
        {
            state.Current -= absorbed;
            if (state.Current == 0) QueueArcaneNovaLocked(area, m);
            if (state.Current == 0 && KosisBeamOf(m) is { } beam && beam.Generation == m.ActionGeneration)
            {
                m.ActionGeneration++;
                CancelMonsterAction(area, m);
            }
            if (m.ObjectId != 0) area.Life.Set(m.ObjectId, AreaLife.EnergyShieldPool, state.Current);
        }
        return (shieldDamage - (int)absorbed) + bypassDamage;
    }

    /// <summary>Routes a damage-over-time tick through Energy Shield absorption: non-chaos DoTs deplete ES before Life
    /// and interrupt recharge; chaos DoTs interrupt recharge and bypass ES unless CI or Shavronne's-style non-bypass
    /// applies.</summary>
    public static int ApplyMonsterDotEnergyShieldLocked(GameArea area, SpawnedMonster m, int damage, bool chaos, double now) =>
        ApplyMonsterDotEnergyShieldLocked(area, m, damage, chaos ? damage : 0, now);

    static int ApplyMonsterDotEnergyShieldLocked(GameArea area, SpawnedMonster m, int damage, int chaosDamage, double now)
    {
        int lifeDamage = AbsorbMonsterEnergyShieldLocked(area, m, damage, chaosDamage, now);
        if (lifeDamage > 0 && m.Kit.Count > 0 && !m.Invulnerable && !m.EntranceGrace)
            BossKits.TakeDamage(m, Math.Min(m.Life, (long)lifeDamage), dot: true);
        return lifeDamage;
    }

    static void GrantMonsterShieldLeechLocked(SpawnedMonster monster, double now, double amount)
    {
        if (amount <= 0 || monster is not { Hostile: true, Dead: false, Life: > 0 }
            || !MonsterEsStates.TryGetValue(monster, out var state) || state.Current >= state.Max)
            return;
        var effects = monster.Effects;
        if (effects[Stat.BaseCannotLeech] != 0 || effects[Stat.CannotLeech] != 0
            || effects[Stat.BaseCannotLeechEnergyShield] != 0 || effects[Stat.CannotLeechEnergyShield] != 0)
            return;
        var leech = state.Leech ??= new();
        leech.Configure(now, new(1, state.Max * LeechLimits.BaseEnergyShieldRatePercentPerMinute / 6000d, 1));
        leech.Grant(now, amount, state.Max, state.Max * LeechLimits.BaseInstancePercent / 100d);
    }

    static void StepMonsterShieldLeechLocked(GameArea area, uint id, SpawnedMonster monster, MonsterEsState state, double now)
    {
        if (state.Leech is not { } leech) return;
        double recovery = leech.TakeRecovery(now);
        var effects = monster.Effects;
        if (state.Current < state.Max && effects[Stat.CannotRecoverEnergyShield] == 0 && effects[Stat.NoEnergyShieldRecovery] == 0)
        {
            uint before = state.Current;
            state.Current = RecoveryPool.Advance(before, MonsterRecoveryCeiling(monster, before, state.Max),
                recovery * Math.Max(0, 1 + effects[Stat.EnergyShieldRecoveryRatePlusPct] / 100d), ref state.LeechCarry);
            if (state.Current != before) area.Life.Set(id, AreaLife.EnergyShieldPool, state.Current);
        }
        if (state.Current == state.Max) state.RechargeCarry = state.RegenerationCarry = state.LeechCarry = 0;
        if (state.Current == state.Max || leech.Count == 0) state.Leech = null;
    }

    // Split a long frame at curse boundaries. Overlapping blockers and Enervation only cost time once.
    static double MonsterRechargeSeconds(SpawnedMonster monster, double from, double until)
    {
        if (!monster.HasCurses) return until - from - EnervationOverlap(monster, from, until);
        double elapsed = 0;
        while (from < until)
        {
            double next = until, blockedUntil = from;
            foreach (var (applied, ends) in monster.Curses.RechargeBlockedPeriods())
            {
                if (ends <= from) continue;
                if (applied <= from) blockedUntil = Math.Max(blockedUntil, ends);
                else next = Math.Min(next, applied);
            }
            if (blockedUntil > from) from = blockedUntil;
            else
            {
                elapsed += next - from - EnervationOverlap(monster, from, next);
                from = next;
            }
        }
        return elapsed;
    }

    /// <summary>Advances a living monster's Energy Shield recharge and converted life regeneration.
    /// Recharge starts after its post-hit delay. Converted regeneration runs during that delay.</summary>
    public static void StepMonsterEnergyShieldLocked(GameArea area, uint id, SpawnedMonster m, double seconds, double now)
    {
        if (m.LifeConvertedToShield) FollowConvertedLifeLocked(area, id, m);
        if (!HasAreaMonsterEs(area) || seconds <= 0 || m.Dead || m.EntranceGrace || m.OnNonLethalZero is not null || m.Life == 0) return;
        double from = now - seconds;
        m.ExistingCurses?.ForgetRechargeBlocksThrough(from);
        if (!MonsterEsStates.TryGetValue(m, out var state) || state.Max == 0) return;
        StepMonsterShieldLeechLocked(area, id, m, state, now);
        if (state.Current >= state.Max) return;

        uint ceiling = MonsterRecoveryCeiling(m, state.Current, state.Max);
        if (state.Current >= ceiling)
        {
            state.RechargeCarry = state.RegenerationCarry = 0;
            return;
        }
        var effects = m.Effects;
        double delay = MonsterEsBaseRechargeDelaySeconds / Math.Max(0.01, 1 + effects[Stat.EnergyShieldDelayMinusPct] / 100.0);
        // Monster.ot has a four-second base delay, but shares the 2000% per minute recharge rate.
        int Get(uint key) => key is Stat.MapPlayersNoRegenerationIncludingEs or Stat.MapPlayerLifeAndEsRecoverySpeedPlusPctFinal
            or Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap or Stat.LifeRecoverySpeedPlusPctFinalFromMap ? 0 : effects[key];
        double rechargeStart = EnergyShield.NotDelayed(Get) ? from : Math.Max(from, state.LastHitAt + delay);
        // ElderNoEnergyShieldRecharge (including the Omnitect) leaves deliberate refills and regeneration intact.
        double rechargeSeconds = rechargeStart < now && effects[Stat.CannotRechargeEnergyShield] == 0
            ? MonsterRechargeSeconds(m, rechargeStart, now) : 0;
        double rechargeRate = rechargeSeconds > 0 && effects[Stat.CannotRecoverEnergyShield] == 0
            && effects[Stat.NoEnergyShieldRecovery] == 0 ? EnergyShield.RechargePerMinute(state.Max, Get) / 60d : 0;
        double recharge = state.RechargeCarry + rechargeRate * rechargeSeconds;
        double perMinute = EnergyShield.RegenPerMinute(state.Max, Get);
        if (PanelStats.ZealotsOath(Get) || effects[Stat.XPctLifeRegenerationAppliesToEnergyShield] > 0
            || PanelStats.PiousPathActive(Get))
            perMinute += PanelStats.LifeRegeneration(Get, m.MaxLife, state.Max).EnergyShield;
        // A Rejuvenation Totem's life regeneration is no stat of the monster: what of it reaches Energy Shield
        // (Zealot's Oath, a share of life regeneration, Pious Path) is added here, under the same rules as its own.
        // An allied companion takes none of it, as on the Life side.
        if (!m.IsAlliedCompanion)
            perMinute += PanelStats.FlatLifeRegeneration(Get, MonsterRejuvenationPerMinute(m, now), 1).EnergyShield;
        double regeneration = state.RegenerationCarry;
        if (perMinute > 0)
            regeneration += perMinute * Math.Max(0, seconds - EnervationOverlap(m, from, now)) / 60d;

        double rechargeWhole = Math.Floor(recharge + 1e-9), regenerationWhole = Math.Floor(regeneration + 1e-9);
        state.RechargeCarry = Math.Max(0, recharge - rechargeWhole);
        state.RegenerationCarry = Math.Max(0, regeneration - regenerationWhole);
        uint whole = (uint)Math.Min(ceiling - state.Current, rechargeWhole + regenerationWhole);
        if (whole == 0) return;
        state.Current += whole;
        if (state.Current == ceiling)
            { state.RechargeCarry = state.RegenerationCarry = state.LeechCarry = 0; state.Leech = null; }
        area.Life.Set(id, AreaLife.EnergyShieldPool, state.Current);
    }

    /// <summary>Restores a living monster's Energy Shield pool to maximum (if it has one) and publishes the update.</summary>
    public static void RefillMonsterEnergyShieldLocked(GameArea area, uint id, SpawnedMonster m) =>
        RestoreMonsterEnergyShieldLocked(area, id, m, 0, 100, 100, reset: true);

    public static void RestoreMonsterEnergyShieldLocked(GameArea area, uint id, SpawnedMonster m, int percent) =>
        RestoreMonsterEnergyShieldLocked(area, id, m, 0, percent, 100);

    // Credit only the difference between cumulative shares. This carries integer rounding across
    // several restores without replacing shield lost to damage between them.
    public static void RestoreMonsterEnergyShieldLocked(GameArea area, uint id, SpawnedMonster m,
        int previous, int current, int parts) =>
        RestoreMonsterEnergyShieldLocked(area, id, m, previous, current, parts, reset: false);

    static void RestoreMonsterEnergyShieldLocked(GameArea area, uint id, SpawnedMonster m,
        int previous, int current, int parts, bool reset)
    {
        if (previous < 0 || previous >= parts || current <= previous
            || !MonsterEsStates.TryGetValue(m, out var state) || state.Max == 0) return;
        if (!reset && (m.Dead || m.Life == 0 || m.Effects[Stat.CannotRecoverEnergyShield] != 0
            || m.Effects[Stat.NoEnergyShieldRecovery] != 0)) return;
        uint before = state.Current;
        long max = state.Max;
        long gain = max * Math.Min(current, parts) / parts - max * previous / parts;
        uint ceiling = reset ? state.Max : MonsterRecoveryCeiling(m, before, state.Max);
        state.Current = (uint)Math.Min(ceiling, state.Current + gain);
        if (state.Current >= ceiling) { state.RechargeCarry = state.RegenerationCarry = state.LeechCarry = 0; state.Leech = null; }
        if (state.Current != before) area.Life.Set(id, AreaLife.EnergyShieldPool, state.Current);
    }

    /// <summary>Clears Energy Shield state and per-area counter on death so the client ES bar zeroes cleanly.</summary>
    public static void ClearMonsterEnergyShieldLocked(GameArea area, SpawnedMonster m)
    {
        if (!MonsterEsStates.TryGetValue(m, out var state)) return;
        if (state.Counted)
        {
            state.Counted = false;
            if (AreaMonsterEsCounts.TryGetValue(area, out var c) && c.Count > 0) c.Count--;
        }
        state.RechargeCarry = state.RegenerationCarry = state.LeechCarry = 0;
        state.Leech = null;
        if (state.Current == 0) return;
        state.Current = 0;
        if (m.ObjectId != 0) area.Life.Set(m.ObjectId, AreaLife.EnergyShieldPool, 0);
    }

    /// <summary>Unified monster death cleanup for ES, Temporal proximity shield counters, and charge buffs across
    /// hit, default melee, and damage-over-time kills.</summary>
    public static void CleanupDeadMonsterLocked(GameArea area, uint id, SpawnedMonster m, Player? reapHitOwner = null,
        double? reapDamageEnd = null)
    {
        MonsterSoulEaterDeathLocked(area, id, m, area.Time);
        // A dead body owns no action or pending pull slide: release the executor entry so a later body with the same identity is free.
        m.SlidePending = null;
        // A Predictive walker has no stop frame. Corpse skills can sample the body before
        // the kill's presentation runs, so end the displacement with the lethal hit.
        if ((m.Walk.Slides || m.Walk.ChargesThrough) && !m.Walk.OnFrames(area.Time)
            && ReferenceEquals(m.ActiveArea, area))
            InterruptMonsterWalk(m, area.Time);
        ForgetMonsterAction(area, m);
        // First: what reads a slain monster from here on takes its whole growth.
        GrowSlainMonsterBerserking(area, id, m);
        if (m.Variety?.Row == 7783) SanctusShatterShield.Retire(m);
        SettleReapMarksOnDeathLocked(area, m, reapHitOwner, reapDamageEnd);
        UnionOfSoulsDeathLocked(area, id, m);
        MaimDotTaken.Remove(m);
        TimedWitherResistances.Remove(m);
        WitherHistories.Remove(m);
        ClearMonsterEnergyShieldLocked(area, m);
        ClearMonsterWardLocked(area, id, m);
        ClearMonsterAegisLocked(area, id, m);
        MonsterSkills.ClearMonsterBuffsLocked(area, id, m);
        RemoveMercenaryFrostShieldLocked(area, m);
        CleanupMercenaryTrarthusOnDeath(area, id, m);
        ClearMercenarySteelLocked(area, id, m);
        CleanupMercenaryRelicsOnDeath(area, id, m);
        ClearMonsterAuraCarrier(area, m);
        ClearMonsterChargesLocked(area, id, m);
        ClearSomaticShellLocked(m);
        EndMercenaryWitheringStep(area, m);
        ClearMercenaryMoltenShell(area, m);
        ClearExtinguishedLocked(area, id, m);
        ClearNearbyLifeReservationOnDeathLocked(area, id, m);
        ClearMaledictionOnDeathLocked(area, id, m);
        MonsterSkills.ClearMercenaryAllyGuard(area, m);
        CleanupMercenaryOfferingsOnDeath(area, id, m);
        ClearHostileVenomGyre(area, id, m);
        KillHostileFlameLinkCasterLocked(area, m);
        // Clear CancelOnDeath visuals (Wildwood wisps, rarity glows, shrine buffs, sentinel tags, astral empowerment)
        // in one per-entity sweep so dead corpses do not retain particle emitters or replay them on re-entry.
        // Intentionally preserve CancelOnDeath == 0 buffs and leave non-lethal stasis targets (Legion, Mao Kun)
        // untouched.
        if (id != 0 && m.OnNonLethalZero is null)
        {
            if (m.Mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0) MapWisps.Clear(area, id);
            area.Buffs.ClearWhere(id, static b => BuffRows.Of(b.Row)?.CancelOnDeath == true);
        }
        if (id == 0 || m.CorpseConsumed || m.Effects[Stat.BaseMonsterWillBeDeletedOnDeath] == 0) return;
        // Exclude the body immediately from corpse selection, then remove its object after the lethal frame.
        m.CorpseConsumed = true;
        var instanceWorld = (reapHitOwner ?? Program.ActingPlayer.Value ?? Program.ViewOf.Value)?.Instance?.World;
        area.Defer(world =>
        {
            if (ReferenceEquals(world.Monsters.GetValueOrDefault(id), m) && m.Dead && m.Life == 0)
            {
                world.Monsters.Remove(id);
                if (instanceWorld is not null && ReferenceEquals(instanceWorld.Frames.Area, world))
                {
                    instanceWorld.MonsterOrigins.TryRemove(id, out _);
                    foreach (var peer in instanceWorld.Frames.Players()) peer.ReleaseCorpseBody(id, m);
                }
                world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
            }
        });
    }
}
