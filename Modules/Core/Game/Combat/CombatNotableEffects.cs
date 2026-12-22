using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class CombatNotablePlayerState
    {
        public int BloodPhylactery;
        public double BloodBarrier;
        public double ThrillOfTheKillUntil = double.NegativeInfinity;
        public int ThrillOfTheKillPct;
    }

    static readonly Store<Player, CombatNotablePlayerState> CombatNotableStates = new();
    static CombatNotablePlayerState CombatNotableStateOf(Player player) =>
        CombatNotableStates.TryGetValue(player, out var state) ? state : CombatNotableStates.GetOrCreateValue(player);

    internal static void RetireNotableEffects(Player player)
    {
        if (CombatNotableStates.TryGetValue(player, out var state)) HoldBloodPhylactery(player, state, 0);
        CombatNotableStates.Remove(player);
        HierophantManaSpendStates.Remove(player);
        KalandraDegenStates.Remove(player);
        if (UniqueKeystoneStates.Remove(player) && player.Frames.Area is { } area)
        {
            area.Buffs.Clear(player.Id, 34, player.Id);
            area.Buffs.Clear(player.Id, 512, player.Id);
            area.Buffs.Clear(player.Id, 1292, player.Id);
        }
    }

    static readonly string[] BloodPhylMaxInputs = ["max_life", "max_pct"],
        BloodPhylGainInputs = ["life_spent", "per_20"];

    /// <summary>Bound Flesh: maximum Blood Phylactery pool from max life and percentage stat.</summary>
    public static int ComputeBloodPhylacteryMax(uint maxLife, int maxPct, LeagueRuntime? league = null)
    {
        int code = (int)Math.Clamp((long)maxLife * Math.Max(0, maxPct) / 100L, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("blood_phylactery_max", code, BloodPhylMaxInputs, [maxLife, maxPct], league), 0, int.MaxValue);
    }

    /// <summary>Bound Flesh: Blood Phylactery gained per 20 life spent on upfront spell cost.</summary>
    public static int ComputeBloodPhylacteryGain(int lifeSpent, int per20, LeagueRuntime? league = null)
    {
        int code = (int)Math.Clamp((long)(Math.Max(0, lifeSpent) / 20) * Math.Max(0, per20), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("blood_phylactery_gain", code, BloodPhylGainInputs, [lifeSpent, per20], league), 0, int.MaxValue);
    }

    // The client shows the pool as the number on its icon (BuffDefinitions "blood_phylactery", "Baryatic Tension": ShowCount).
    static ushort BloodPhylacteryBuffRow => BuffRows.Find("blood_phylactery");

    static void HoldBloodPhylactery(Player player, CombatNotablePlayerState state, int held)
    {
        if (state.BloodPhylactery == held) return;
        state.BloodPhylactery = held;
        if (player.Frames.Area is not { } area || BloodPhylacteryBuffRow is not (> 0 and var row)) return;
        if (held > 0) area.Buffs.Set(player.Id, new(row, player.Id, Stacks: (ushort)Math.Min(held, ushort.MaxValue)));
        else area.Buffs.Clear(player.Id, row, player.Id);
    }

    // The client lets the player remove the icon with a right click: the pool goes with it.
    internal static bool CancelBloodPhylacteryLocked(Player player, Buff buff)
    {
        if (buff.Row != BloodPhylacteryBuffRow || buff.Source != player.Id
            || !CombatNotableStates.TryGetValue(player, out var state) || state.BloodPhylactery <= 0) return false;
        HoldBloodPhylactery(player, state, 0);
        return true;
    }

    // A refund of the passive ends the pool, and a lower maximum life lowers it.
    static void ReconcileBloodPhylactery(Player player, Func<uint, int> get)
    {
        if (CombatNotableStates.TryGetValue(player, out var state) && state.BloodPhylactery > 0)
            HoldBloodPhylactery(player, state, Math.Min(state.BloodPhylactery,
                ComputeBloodPhylacteryMax(player.PlayerMaxLife, get(Stat.MaximumBloodPhylacteryPctOfLife), LeagueFor(player))));
    }

    /// <summary>Bound Flesh: stores Blood Phylactery when spending life on upfront spell costs.</summary>
    public static void RecordBloodPhylacterySpellLifeSpent(Player player, int lifeSpent, IReadOnlyDictionary<uint, int> stats)
    {
        int maxPct = stats.GetValueOrDefault(Stat.MaximumBloodPhylacteryPctOfLife);
        int per20 = stats.GetValueOrDefault(Stat.GainXBloodPhylacteryPer20LifeSpentOnUpfrontCostOfSpells);
        if (maxPct <= 0 || per20 <= 0 || lifeSpent <= 0) return;
        int cap = ComputeBloodPhylacteryMax(player.PlayerMaxLife, maxPct, LeagueFor(player));
        int gain = ComputeBloodPhylacteryGain(lifeSpent, per20, LeagueFor(player));
        if (cap <= 0 || gain <= 0) return;
        var st = CombatNotableStateOf(player);
        HoldBloodPhylactery(player, st, (int)Math.Min(cap, (long)st.BloodPhylactery + gain));
    }

    /// <summary>Bound Flesh: recover stored Blood Phylactery on taking a Savage Hit (&gt;= 15% of maximum life).</summary>
    internal static void RecoverBloodPhylacteryOnSavageHitLocked(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0 || player.PlayerMaxLife == 0) return;
        if (stats.GetValueOrDefault(Stat.RecoverFromBloodPhylacteryOnSavageHitTaken) == 0) return;
        if (LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)) return;
        if (!CombatNotableStates.TryGetValue(player, out var st) || st.BloodPhylactery <= 0) return;
        int cap = ComputeBloodPhylacteryMax(player.PlayerMaxLife, stats.GetValueOrDefault(Stat.MaximumBloodPhylacteryPctOfLife), LeagueFor(player));
        int heal = (int)Math.Min(Math.Min(st.BloodPhylactery, cap), Math.Max(0L, (long)player.PlayerMaxLife - player.PlayerLife));
        HoldBloodPhylactery(player, st, Math.Min(st.BloodPhylactery, cap) - heal);
        if (heal == 0) return;
        double carry = 0;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, heal, ref carry, minimum: 1);
    }

    static bool HasSacrificeOfBlood(Func<uint, int> get) =>
        get(Stat.KeystoneSacrificeOfBlood) != 0 || get(Stat.VirtualKeystoneSacrificeOfBlood) != 0;

    static uint BloodBarrierLimit(Player player) => (uint)((long)player.PlayerMaxLife * 30 / 100);

    static void ReconcileBloodBarrier(Player player, Func<uint, int> get)
    {
        if (CombatNotableStates.TryGetValue(player, out var state) && state.BloodBarrier > 0)
            state.BloodBarrier = HasSacrificeOfBlood(get) ? Math.Min(state.BloodBarrier, BloodBarrierLimit(player)) : 0;
    }

    // Only regeneration builds the barrier. Keep fractional recovery between ticks, as for life.
    internal static void RegenerateBloodBarrier(Player player, double regeneration, Func<uint, int> get)
    {
        if (regeneration <= 0 || !HasSacrificeOfBlood(get) || LifeRecovery.NonLeechBlocked(get)
            || !CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, get)) return;
        var state = CombatNotableStateOf(player);
        state.BloodBarrier = Math.Min(BloodBarrierLimit(player), state.BloodBarrier + regeneration);
    }

    internal static void AbsorbBloodBarrier(Player player, ref int physical, ref int other, ref int chaos)
    {
        if (!CombatNotableStates.TryGetValue(player, out var state) || state.BloodBarrier < 1) return;
        long total = (long)physical + other + chaos;
        if (total <= 0) return;
        long spent = Math.Min(total, Math.Min((long)state.BloodBarrier, BloodBarrierLimit(player)));
        state.BloodBarrier -= spent;
        long remaining = total - spent;
        long nonChaos = (long)(((Int128)physical + other) * remaining / total);
        physical = (int)((Int128)physical * remaining / total);
        other = (int)(nonChaos - physical);
        chaos = (int)(remaining - nonChaos);
    }

    /// <summary>Thrill of the Kill (4s recovery rate on killing degen-affected enemy).</summary>
    internal static void OnCombatNotableKillLocked(Player player, SpawnedMonster slain, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (!slain.Hostile) return;

        int thrillPct = stats.GetValueOrDefault(Stat.LifeEsAndManaRecoveryPlusPctFor4SecondsOnKillingEnemiesAffectedByYourDegen);
        if (thrillPct <= 0) return;
        bool Mine(AilmentType type) => AilmentMarked(slain, player.Id, type, own: false, now);
        if (((slain.Ignites.Burning || slain.Ignites.DiedBurning) && Mine(AilmentType.Ignite))
            || ((slain.Poisons.DiedPoisoned || slain.Poisons.Stacks(now) > 0) && Mine(AilmentType.Poison))
            || slain.BleedSourcesAtDeath?.Contains(player.Id) == true
            || ((slain.Bleeds.Burning || slain.Bleeds.DiedBurning) && Mine(AilmentType.Bleed)))
        {
            var st = CombatNotableStateOf(player);
            st.ThrillOfTheKillPct = thrillPct;
            st.ThrillOfTheKillUntil = now + 4.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    // PassiveSkills[4888] is the Royale notable. The five-ally condition also exists on a charm.
    internal static readonly uint RadiantDamage = Stat.Of("server_radiant_crusade_damage_+%_final");
    static readonly RuleTable<InstanceState, GuardianWarcryTracker> RadiantInstances = new();

    static uint[] RadiantBearers(Player player) =>
        player.Instance is { } instance && RadiantInstances.TryGetValue(instance, out var tracker)
            ? Volatile.Read(ref tracker.Bearers) : [];

    static void TrackRadiantBearer(Player player, IReadOnlyDictionary<uint, int>? sources)
    {
        if (player.Instance is not { } instance) return;
        if (sources is not null && (sources.GetValueOrDefault(Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies) != 0
            || sources.GetValueOrDefault(Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught) != 0))
            RadiantInstances.GetOrCreateValue(instance).SetBearer(player.Id, true);
        else if (RadiantInstances.TryGetValue(instance, out var tracker))
            tracker.SetBearer(player.Id, false);
    }

    // Count once per bearer on the area tick. Receivers only check range and the strongest active effect.
    static (int Damage, bool Onslaught) RadiantEmission(Player player, IReadOnlyDictionary<uint, int>? stats, double now)
    {
        if (player.PlayerLife == 0 || stats is null || !RadiantBearers(player).AsSpan().Contains(player.Id))
            return default;
        int allies = RallyingCryNearbyAlliesLocked(player, player.Walk.Position(now), Slayer.NearbyRadius, now);
        return (allies > 0 ? stats.GetValueOrDefault(Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies) : 0,
            allies >= 5 && stats.GetValueOrDefault(Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught) != 0);
    }

    static (int Damage, bool Onslaught) RadiantEffects(Player player, (int X, int Y) at, double now)
    {
        int damage = 0;
        bool onslaught = false;
        foreach (uint id in RadiantBearers(player))
        {
            if (player.Instance?.Player(id) is not { PlayerLife: > 0, Closed: false, LeavingArea: false } source
                || source.Area != player.Area || !KeystoneStates.TryGetValue(source, out var state)
                || Dist(source.Walk.Position(now), at) > Slayer.NearbyRadius) continue;
            damage = Math.Max(damage, state.EmittedRadiant.Damage);
            onslaught |= state.EmittedRadiant.Onslaught;
        }
        return (damage, onslaught);
    }

    static bool HasRadiantOnslaught(Player player) => player.PlayerLife > 0
        && KeystoneStates.TryGetValue(player, out var state) && state.Radiant.Onslaught;

    /// <summary>Applies combat notable derived stats (Radiant Crusade, Thrill of the Kill) in PlayerStatStep.Sources.</summary>
    internal static void ApplyCombatNotablePlayerStats(Player player, StatMap stats, double now)
    {
        if (KeystoneStates.TryGetValue(player, out var state) && state.Radiant.Damage != 0)
            stats[RadiantDamage] = state.Radiant.Damage;

        if (CombatNotableStates.TryGetValue(player, out var st) && st.ThrillOfTheKillUntil > now && st.ThrillOfTheKillPct > 0)
        {
            AddTo(stats, Stat.LifeRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            AddTo(stats, Stat.EnergyShieldRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            AddTo(stats, Stat.ManaRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            StatsChangeIn(st.ThrillOfTheKillUntil - now);
        }
    }
}
