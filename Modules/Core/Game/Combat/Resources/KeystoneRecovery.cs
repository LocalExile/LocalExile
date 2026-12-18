public static partial class Game
{
    sealed class KeystoneRecoveryState
    {
        public double LifeInterruptedAt = double.NegativeInfinity;
        public double LifeRechargeBeganAt = double.NegativeInfinity;
        public double ShieldLossCarry;
    }

    static readonly Store<Player, KeystoneRecoveryState> KeystoneRecovery = new();

    const ushort EverlastingSacrificeRow = 1843;
    const double EverlastingSacrificeSeconds = 4;
    const int EverlastingSacrificeResistance = 5;
    static readonly IReadOnlyDictionary<uint, int> EverlastingSacrificeStats =
        new Dictionary<uint, int> { [Stat.AdditionalMaximumAllResistancesPct] = EverlastingSacrificeResistance };
    sealed record EverlastingSacrificeWindow(GameArea Area, double Until);
    static readonly RuleTable<Player, EverlastingSacrificeWindow> EverlastingSacrifices = new();

    static EverlastingSacrificeWindow? ActiveEverlastingSacrifice(Player player) =>
        EverlastingSacrifices.TryGetValue(player, out var sacrifice) && player.PlayerLife > 0
        && ReferenceEquals(sacrifice.Area, player.Frames.Area) && ProjectileWorldTime(player) < sacrifice.Until
            ? sacrifice : null;

    static bool HasEverlastingSacrifice(Func<uint, int> get) =>
        get(Stat.KeystoneEverlastingSacrifice) != 0 || get(Stat.VirtualKeystoneEverlastingSacrifice) != 0;

    /// <summary>After the stats are built (PlayerStatsUpdated), never inside them: hooks the keystone to the shield, a shield
    /// already full is sacrificed at once, and the pools follow the window.</summary>
    static void EnsureEverlastingSacrificePools(Player player, Func<uint, int> get)
    {
        var shield = player.EnergyShield;
        if (HasEverlastingSacrifice(get) && CombatLifetime is not { IsActive: false })
        {
            var callback = EverlastingSacrificeCallbacks.GetValue(player, static owner => () => SacrificeFullShield(owner));
            if (!ReferenceEquals(Volatile.Read(ref shield.RecoveryReachedFull), callback))
                Volatile.Write(ref shield.RecoveryReachedFull, callback);
            if (shield.Full) SacrificeFullShield(player);
        }
        else if (EverlastingSacrificeCallbacks.TryGetValue(player, out var callback))
            Interlocked.CompareExchange(ref shield.RecoveryReachedFull, null, callback);
        if (ConditionalItemPools.TryGetValue(player, out var pools)
            && pools.AppliedEverlastingSacrifice != (ActiveEverlastingSacrifice(player) is not null))
            player.Pools = PoolsFor(player, player.Pools.Level);
    }

    /// <summary>A refill to full (area entry, resurrection) reaches full Energy Shield too; the callback only sees recovery.</summary>
    static void SacrificeRefilledShield(Player player)
    {
        if (player.EnergyShield.Full && EverlastingSacrificeCallbacks.TryGetValue(player, out var callback)
            && ReferenceEquals(Volatile.Read(ref player.EnergyShield.RecoveryReachedFull), callback))
            SacrificeFullShield(player);
    }

    static readonly RuleTable<Player, Action> EverlastingSacrificeCallbacks = new();

    internal sealed class EverlastingSacrificeCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, callback) in EverlastingSacrificeCallbacks)
                Interlocked.CompareExchange(ref player.EnergyShield.RecoveryReachedFull, null, callback);
        }
    }

    static void ApplyRecoveryKeystoneStats(Player player, Dictionary<uint, int> stats)
    {
        // A stat read: the sacrifice itself happens on the shield's callback or after the stats (EnsureEverlastingSacrificePools).
        if (ActiveEverlastingSacrifice(player) is { } sacrifice)
        {
            StatsChangeAt(sacrifice.Until, () => ProjectileWorldTime(player));
            const uint key = Stat.AdditionalMaximumAllResistancesPct;
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + EverlastingSacrificeResistance);
        }
        if (stats.GetValueOrDefault(Stat.KeystoneEternalYouth) != 0)
            stats[Stat.CannotRechargeEnergyShield] = 1;
        if (stats.GetValueOrDefault(Stat.KeystoneSoulTether) != 0)
            stats[Stat.NoEnergyShieldRechargeOrRegeneration] = 1;
        if (stats.GetValueOrDefault(Stat.KeystoneFocusedRage) != 0)
        {
            if (stats.GetValueOrDefault(Stat.NoManaRegeneration) == 0)
                stats.TryAdd(Stat.Regenerate1RagePerXManaRegeneration, 25);
            stats[Stat.NoManaRegeneration] = 1;
        }
        // From Below (Reclaimed Malevolence): "Insufficient Mana doesn't prevent your Spells / Cannot recover Mana".
        if (stats.GetValueOrDefault(Stat.ReclaimedMalevolenceNotableAbyssHypnotic) != 0)
            stats[Stat.NoManaRecovery] = 1;
    }

    static void SacrificeFullShield(Player player)
    {
        if (CombatLifetime is { IsActive: false } || player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.Paused
            || player.Frames.Area is not { } area) return;
        player.EnergyShield.Empty();
        EverlastingSacrifices.AddOrUpdate(player, new(area, ProjectileWorldTime(player) + EverlastingSacrificeSeconds));
        area.Buffs.Set(player.Id, BuffRows.Spec(EverlastingSacrificeRow, player.Id, EverlastingSacrificeStats,
            EverlastingSacrificeSeconds));
        MarkPlayerStats(player, PlayerStatStep.Sources);
        PresentStats(player);
    }

    /// <summary>Death ends the window and its buff (BuffDefinitions 1843 is CancelOnDeath), an in-area respawn included.</summary>
    static void ClearEverlastingSacrifice(Player player)
    {
        if (EverlastingSacrifices.TryGetValue(player, out var sacrifice))
            sacrifice.Area.Buffs.Clear(player.Id, EverlastingSacrificeRow, player.Id);
        else
            player.Frames.Area?.Buffs.Clear(player.Id, EverlastingSacrificeRow, player.Id);
        EverlastingSacrifices.Remove(player);
    }

    static int ChainbreakerRageCost(Func<uint, int> get)
    {
        return get(Stat.KeystoneFocusedRage) != 0 && get(Stat.NoCost) == 0 && get(Stat.VirtualNoCost) == 0
            && get(Stat.SkillNoCostOrReservation) == 0 ? 3 : 0;
    }

    internal static double LifeRegenerationKeystoneFactor(Func<uint, int> get) =>
        PanelStats.ZealotsOath(get) ? 1 : (get(Stat.KeystoneEternalYouth) != 0 ? .5 : 1)
            * (HasSacrificeOfBlood(get) ? .5 : 1);

    static void InitializePlayerEnergyShield(Player player)
    {
        var stats = PlayerStatValues(player);
        bool startsEmpty = stats.GetValueOrDefault(Stat.KeystoneSoulTether) != 0
            || stats.GetValueOrDefault(Stat.StartAtZeroEnergyShield) != 0;
        player.EnergyShield.SetMaximum(player.Pools.EnergyShield, refill: !startsEmpty);
        if (startsEmpty) player.EnergyShield.Empty();
        KeystoneRecovery.Remove(player);
        SacrificeRefilledShield(player);
    }

    public static void RefillPlayerEnergyShield(Player player)
    {
        player.EnergyShield.SetMaximum(player.Pools.EnergyShield, refill: PlayerStat(player, Stat.KeystoneSoulTether) == 0);
        SacrificeRefilledShield(player);
    }

    internal static void RecordRechargeLifeDamage(Player player, long lifeDamage, double at, IReadOnlyDictionary<uint, int> stats)
    {
        if (lifeDamage <= 0 || stats.GetValueOrDefault(Stat.KeystoneEternalYouth) == 0) return;
        var state = KeystoneRecovery.GetOrCreateValue(player);
        if (stats.GetValueOrDefault(Stat.KeystoneWickedWard) != 0
            && at >= state.LifeRechargeBeganAt && at < state.LifeRechargeBeganAt + 4) return;
        state.LifeInterruptedAt = Math.Max(at, state.LifeInterruptedAt);
        state.LifeRechargeBeganAt = double.NegativeInfinity;
    }

    static double LifeRechargePerMinute(Player player, Func<uint, int> get) =>
        EnergyShield.BaseRechargePerMinute(player.PlayerMaxLife, get)
        * Math.Max(0, 1 + get(Stat.LifeRecoveryRatePlusPct) / 100d)
        * PanelStats.MapRecoveryMultiplier(get)
        * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.LifeRecoverySpeedPlusPctFinalFromMap);

    static void StartLifeRechargeLocked(Player player, double now, Func<uint, int> get)
    {
        if (player.PlayerLife >= LifeCap(player) || LifeRecovery.NonLeechBlocked(get)
            || get(Stat.CannotRecoverLife) != 0 || LifeRechargePerMinute(player, get) <= 0) return;
        var state = KeystoneRecovery.GetOrCreateValue(player);
        if (double.IsFinite(state.LifeRechargeBeganAt)) return;
        state.LifeInterruptedAt = double.NegativeInfinity;
        state.LifeRechargeBeganAt = now;
    }

    /// <summary>Advance the keystones on the same time interval as the resource writer.</summary>
    public static double AdvanceKeystoneRecovery(Player player, double from, double now, bool needsLife, Func<uint, int> get)
    {
        bool youth = get(Stat.KeystoneEternalYouth) != 0, ambition = get(Stat.KeystoneSoulTether) != 0;
        if (!youth && !ambition)
        {
            KeystoneRecovery.Remove(player);
            return 0;
        }

        var state = KeystoneRecovery.GetOrCreateValue(player);
        if (ambition && player.EnergyShield.Current > 0 && now > from)
            player.EnergyShield.Lose(player.EnergyShield.Maximum * .05 * (now - from), ref state.ShieldLossCarry);
        else
            state.ShieldLossCarry = 0;

        if (!youth) state.LifeInterruptedAt = double.NegativeInfinity;
        if (!youth || !needsLife || LifeRecovery.NonLeechBlocked(get) || get(Stat.CannotRecoverLife) != 0)
        {
            state.LifeRechargeBeganAt = double.NegativeInfinity;
            return 0;
        }

        double rechargeAt = double.IsFinite(state.LifeRechargeBeganAt) ? state.LifeRechargeBeganAt
            : EnergyShield.NotDelayed(get) ? from : state.LifeInterruptedAt + EnergyShield.Delay(get);
        double start = Math.Max(from, rechargeAt);
        if (now <= start) return 0;
        double rate = LifeRechargePerMinute(player, get);
        if (rate > 0 && !double.IsFinite(state.LifeRechargeBeganAt)) state.LifeRechargeBeganAt = start;
        return rate * (now - start) / 60;
    }
}
