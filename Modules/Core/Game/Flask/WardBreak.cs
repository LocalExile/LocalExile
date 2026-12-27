using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using DamagePacket = GameServer.Core.World.DamagePacket;

public static partial class Game
{
    public static bool AlreadyHasAdrenaline(Player player, double now, IReadOnlyDictionary<uint, int> stats) =>
        player.WardBreak.Adrenaline(now) || stats.GetValueOrDefault(Stat.HasAdrenaline) != 0;

    public static void OnAdrenalineGainedLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int recovery = Get(Stat.RecoverPctLifeWhenGainingAdrenaline);
        if (recovery > 0 && !LifeRecovery.NonLeechBlocked(Get))
        {
            uint before = player.PlayerLife;
            double carry = 0;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, (long)player.PlayerMaxLife * recovery / 100,
                ref carry, minimum: 1, ceilingPct: PetrifiedBlood.RecoveryCeilingPct(Get));
            if (player.PlayerLife != before)
            {
                TrimLeechLocked(player);
                PresentStats(player);
            }
        }
        if (Get(Stat.RemoveAilmentsAndBurningOnGainingAdrenaline) == 0) return;
        ApplyPlayerAilmentsLocked(player, now, ailments =>
        {
            for (int count = ailments.ActiveIgnites(now); count > 0; count--)
                ailments.EndIgnite(now, 0);
            ailments.RemoveOrProtectChillFreeze(now, 0);
            ailments.RemoveOrProtectShock(now, 0);
        });
        for (int count = player.IncomingAilments.ActiveDamagingAilments(now); count > 0; count--)
            player.IncomingAilments.EndDamagingAilment(now, 0);
        RemovePlayerAlternateElementalAilments(player, now);
        if (PlanRighteousFireDetachLocked(player, expected: null) is { } fire)
            QueueRighteousFireCleanupLocked(player, fire, "Adrenaline removed Righteous Fire burning");
    }

    static void TryRestoreBrokenWard(Player player, double now, int chance, Random random)
    {
        AdvanceWardLocked(player, now);
        if (!player.Ward.Broken || !RandomRolls.Chance(chance, 100, random)) return;
        player.Ward.Restore();
        WardRestoredLocked(player, now);
    }

    static void TryRestoreWardOnHitLocked(Player player, double now, IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (!player.Ward.Broken) return;
        int chance = (stats ?? StatSourceValues(player)).GetValueOrDefault(Stat.RestoreWardOnHitPct);
        if (chance > 0) TryRestoreBrokenWard(player, now, chance, AreaRng(player));
    }

    static void AdvanceWardLocked(Player player, double now)
    {
        double restoredAt = player.Ward.RestoresAt;
        if (player.Ward.Advance(now))
            WardRestoredLocked(player, restoredAt);
    }

    static void WardRestoredLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || player.Ward.Current == 0
            || StatSourceValues(player).GetValueOrDefault(Stat.RemoveRandomDamagingAilmentWhenWardRestores) == 0) return;
        int incoming = player.IncomingAilments.ActiveDamagingAilments(now);
        int total = incoming + player.ElementalAilments.ActiveIgnites(now);
        if (total == 0) return;
        int index = total == 1 ? 0 : AreaRng(player).Next(total);
        if (index < incoming) player.IncomingAilments.EndDamagingAilment(now, index);
        else player.ElementalAilments.EndIgnite(now, index - incoming);
    }

    static void GrantWardBreakResourcesLocked(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        void Grant(ChargeType type, uint key)
        {
            if (stats.GetValueOrDefault(key) is > 0 and var amount)
                ChargesOf(player).Enqueue(new ChargeEvent.Grant(type, amount, "Ward break"));
        }

        Grant(ChargeType.Endurance, Stat.GainXEnduranceChargeWhenWardBreaks);
        Grant(ChargeType.Power, Stat.GainXPowerChargeWhenWardBreaks);
        Grant(ChargeType.Frenzy, Stat.GainXFrenzyChargeWhenWardBreaks);
        if (stats.GetValueOrDefault(Stat.IronFlasksGainXChargeWhenWardBreaks) is not (> 0 and var charges)) return;
        int epoch = player.ProjectileEpoch;
        // A self-hit can break Ward inside a paid flask use. Reuse the normal bar transaction after that use releases it.
        _ = AreaFrames.Start(() => CurrentGameWork && player.ProjectileActive(epoch) && player.PlayerLife > 0
            ? GainFlaskCharges(player, (flask, _) =>
                ItemsFor(player).ByHash(flask.Item.TypeHash)?.Id == "Metadata/Items/Flasks/FlaskUtility18" ? charges : 0, "Ward break")
            : Task.CompletedTask);
    }

    public static bool PlayerAlwaysHits(Player player) => Stat.GlobalAlwaysHit is var key
        && CharacterPlayerStats(player).GetValueOrDefault(key) != 0;

    static void OnPlayerWardBrokenLocked(Player player, uint wardBefore, double now,
        IReadOnlyDictionary<uint, int> stats, uint attacker = 0)
    {
        WardShatterOnBreakLocked(player, wardBefore, now);
        RecordWardBreakTriggers(player, now, attacker);
        int adrenalineMs = stats.GetValueOrDefault(WardBreakEffects.AdrenalineSource);
        if (adrenalineMs > 0 && !AlreadyHasAdrenaline(player, now, stats)
            && player.WardBreak.GrantAdrenaline(now, adrenalineMs))
        {
            OnAdrenalineGainedLocked(player, now, stats);
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
        }
        EndOnWardBreakLocked(player, now);
        GrantWardBreakResourcesLocked(player, stats);
    }

    public static Dictionary<uint, int> WithWardBreak(Player player, Dictionary<uint, int> sources,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null, IReadOnlySet<uint>? inactive = null)
    {
        bool flameTouched = FlameTouchedActive(player, equipment, inactive);
        if (flameTouched) sources[Stat.AffectedByTouchOfFire] = 1;
        var state = player.WardBreak;
        double now = AreaTime(player);
        bool timedAdrenaline = sources.GetValueOrDefault(AdrenalineSource(state)) > 0
            && now < state.TimedAdrenalineUntil && StatsChangeInAnd(state.TimedAdrenalineUntil - now);
        if (player.PlayerLife > 0 && (timedAdrenaline || flameTouched && state.SustainedAdrenaline))
            foreach (var (key, value) in WardBreakEffects.AdrenalineStats)
                sources[key] = (int)Math.Clamp((long)sources.GetValueOrDefault(key) + value, int.MinValue, int.MaxValue);
        return sources;
    }

    static uint AdrenalineSource(WardBreakState state) => state.TimedAdrenalineSource is > 0 and var source
        ? source : WardBreakEffects.AdrenalineSource;

    static void WardBreakOnStunLocked(Player player, double now, Func<uint, int> get)
    {
        uint maximumEnergyShield = player.Pools.EnergyShield;
        player.WardBreak.Stunned(now, PanelStats.ZealotsOath(get) ? maximumEnergyShield : player.PlayerMaxLife,
            get(WardBreakEffects.StunRecoverySource), maximumEnergyShield,
            get(Stat.RegeneratePctEnergyShieldOver1SecondWhenStunned));
    }

    // The sources as the stats give them (PlayerStatsUpdated): a lost source or death ends its effect.
    static void ObserveWardBreak(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        player.WardBreak.Observe(AreaTime(player), Get(AdrenalineSource(player.WardBreak)) > 0,
            Get(WardBreakEffects.StunRecoverySource) > 0, player.PlayerLife > 0 && !player.RageRetired,
            Get(Stat.RegeneratePctEnergyShieldOver1SecondWhenStunned) > 0);
    }

    public static void EnsureWardBreakPools(Player player)
    {
        ReconcileFlameTouched(player, AreaTime(player));
        bool active = player.PlayerLife > 0 && !player.RageRetired
            && player.WardBreak.Adrenaline(AreaTime(player));
        if (player.AppliedAdrenaline != active)
        {
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
        }
    }

    // Called under the combat lock after block/mitigation. Ward absorbs once, before ES, and never absorbs DoT; mana takes
    // its share of what is left before Life. types: the hit's damage by type (only its proportions count).
    public static int DamagePlayerHit(Player player, int nonChaos, int chaos, double now,
        IReadOnlyDictionary<uint, int> stats, DamagePacket types) => DamagePlayerHitTyped(player, 0, nonChaos, chaos, now, stats, types);

    public static void ClearWardBreakOnDeath(Player player)
    {
        if (player.PlayerLife != 0) return;
        if (player.ResourceEffectsState is ResourceEffectsState resources) RetireFlameTouched(player, resources);
        player.WardBreak.Clear(); player.Ward.SetMaximum(0);
        WardShatterBreaks.Remove(player);
    }

    public static byte[]? WardBreakPresentation(Player player)
    {
        if (!player.CanPublishToArea || player.RageRetired) return null;
        EnsureWardBreakPools(player);
        AdvanceWardLocked(player, ResourceEffectsTime(player));
        var ward = (player.Ward.Maximum, player.Ward.Broken);
        double adrenaline = player.PlayerLife > 0 && player.WardBreak.Adrenaline(AreaTime(player))
            ? player.WardBreak.AdrenalineUntil : double.NegativeInfinity;
        double recovery = player.WardBreak.RecoveryUntil(AreaTime(player));
        if (player.SentWard == ward && player.SentAdrenalineUntil == adrenaline
            && player.SentStunRecoveryUntil == recovery
            && (!ward.Broken || ward.Maximum == 0 || player.Area.Buffs.Has(player.Id, WardBreakEffects.WardBrokenDefinition, player.Id))
            && (double.IsNegativeInfinity(adrenaline) || player.Area.Buffs.Has(player.Id, WardBreakEffects.AdrenalineDefinition, player.Id)))
            return null;
        // The first area tick can reuse the entry baseline when Ward, Adrenaline and Stun Recovery are inactive.
        if (player.SentWard is null && ward == (0u, false)
            && double.IsNegativeInfinity(adrenaline) && double.IsNegativeInfinity(recovery))
        {
            player.SentWard = ward; player.SentAdrenalineUntil = adrenaline;
            player.SentStunRecoveryUntil = recovery;
            return null;
        }
        var bytes = new List<byte>();
        var buffs = player.Area.Buffs;
        if (ward.Maximum > 0 && ward.Broken) buffs.SetForPlayer(player, new(WardBreakEffects.WardBrokenDefinition, player.Id));
        else buffs.ClearForPlayer(player, WardBreakEffects.WardBrokenDefinition, player.Id);
        if (adrenaline > double.NegativeInfinity)
            buffs.SetForPlayer(player, new(WardBreakEffects.AdrenalineDefinition, player.Id,
                U68: double.IsFinite(adrenaline) ? Buff.Seconds(adrenaline - AreaTime(player)) : null));
        else buffs.ClearForPlayer(player, WardBreakEffects.AdrenalineDefinition, player.Id);
        bytes.AddRange(PlayerStatsOffFrames(player));
        // The native client predicts regeneration between corrections. Removing the rate alone leaves
        // its predicted overshoot in place when the server has no further recovery tick to publish.
        player.Frames.Area?.Life.Resend(player);
        bytes.AddRange(PlayerSkillsIfChanged(player, PlayerSkills(player)));
        player.SentWard = ward; player.SentAdrenalineUntil = adrenaline;
        player.SentStunRecoveryUntil = recovery;
        if (ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] Ward {player.Ward.Current}/{player.Ward.Maximum}, "
                + $"broken={player.Ward.Broken}, Adrenaline={adrenaline > double.NegativeInfinity} (t={AreaTime(player):0.000})");
        return [.. bytes];
    }

    public static Task SendWardBreak(Player player) =>
        Send(player, [], null, atGate: () => WardBreakPresentation(player));

    public sealed record WardBreakTransfer(string Character, DateTime At, WardBreakState.Carried Buffs,
        bool Broken, double WardSeconds, (double Remaining, int Regeneration) Cry)
    {
        public double RecentBreakRemaining { get; init; }
        public double CryElapsed { get; init; }
    }
    public static readonly ConcurrentDictionary<uint, WardBreakTransfer> CarriedWardBreak = new();

    public static void CarryWardBreak(Player player, uint ticket)
    {
        if (player.Closed || player.RageRetired) return;
        if (player.PlayerLife == 0) ClearWardBreakOnDeath(player);
        double now = AreaTime(player);
        AdvanceWardLocked(player, now);
        foreach (var (old, entry) in CarriedWardBreak)
            if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedWardBreak.TryRemove(old, out _);
        var cry = CarryEnduringCry(player, now);
        CarriedWardBreak.TryAdd(ticket, new(CharacterName(player), DateTime.UtcNow,
            player.WardBreak.Carry(now), player.Ward.Broken, Math.Max(0, player.Ward.RestoresAt - now),
            (cry.Remaining, cry.Regeneration))
        {
            CryElapsed = cry.Elapsed,
            RecentBreakRemaining = WardShatterBreaks.TryGetValue(player, out var history)
                ? Math.Max(0, RecentWardBreakSeconds - (now - history.LastBreakAt)) : 0,
        });
    }

    public static void RestoreWardBreak(Player player)
    {
        if (!CarriedWardBreak.TryGetValue(player.Ticket, out var carry)
            || carry.Character != CharacterName(player)
            || !CarriedWardBreak.TryRemove(new KeyValuePair<uint, WardBreakTransfer>(player.Ticket, carry))) return;
        if (player.PlayerLife == 0 || DateTime.UtcNow - carry.At > TimeSpan.FromMinutes(5)) return;
        double now = AreaTime(player);
        player.WardBreak.Restore(carry.Buffs, now);
        if (carry.RecentBreakRemaining > 0)
            WardShatterBreaks.GetOrCreateValue(player).LastBreakAt = now - RecentWardBreakSeconds + carry.RecentBreakRemaining;
        RestoreEnduringCry(player, now, (carry.Cry.Remaining, carry.Cry.Regeneration, carry.CryElapsed));
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.Ward.RestoreCarried(carry.Broken, carry.WardSeconds, now);
        player.ApplyMovementSpeed();
    }
}
