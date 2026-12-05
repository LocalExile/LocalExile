using GameServer.Core.World;

public static partial class Game
{
    sealed record CoruscatingRegeneration(double From, double Until, int PerMinute);
    sealed class CoruscatingRecovery(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly List<CoruscatingRegeneration> Periods = [];
    }
    static readonly RuleTable<Player, CoruscatingRecovery> CoruscatingRegenerations = new();

    static double CoruscatingShieldRate(Player player, double now, Func<uint, int> get)
    {
        if (player.PlayerLife == 0 || !CoruscatingRegenerations.TryGetValue(player, out var recovery)
            || recovery.Area != player.Area || recovery.Periods.Count == 0
            || recovery.Periods[^1] is not { } active || now < active.From || now >= active.Until) return 0;
        StatsChangeIn(active.Until - now);
        return EnergyShield.RegenPerMinute(player.Pools.EnergyShield, key => CoruscatingShieldStat(get, key, active.PerMinute))
            - EnergyShield.RegenPerMinute(player.Pools.EnergyShield, get);
    }

    static int CoruscatingShieldStat(Func<uint, int> get, uint key, int rate) =>
        key == Stat.BaseEnergyShieldRegenerationRatePerMinute ? ActorScale.Add(key, get(key), rate) : get(key);

    static void AdvanceCoruscatingShield(Player player, double from, double until, Func<uint, int> get)
    {
        var shield = player.EnergyShield;
        if (CoruscatingRegenerations.TryGetValue(player, out var recovery) && recovery.Area == player.Area)
        {
            foreach (var period in recovery.Periods)
            {
                double start = Math.Max(from, period.From), end = Math.Min(until, period.Until);
                if (end <= start) continue;
                if (from < start) shield.Advance(from, start, get, alive: true);
                shield.Advance(start, end, key => CoruscatingShieldStat(get, key, period.PerMinute), alive: true);
                from = end;
            }
            if (recovery.Periods.RemoveAll(period => period.Until <= until) != 0)
                MarkPlayerStats(player, PlayerStatStep.Recovery);
        }
        if (until > from) shield.Advance(from, until, get, alive: true);
    }

    static bool ApplyUtilityResourceEffectsLocked(Player player, IReadOnlyDictionary<uint, int> local,
        int spent, double now, double effectPower, Func<uint, int> character)
    {
        double lifeRecovery = 0;
        if (local.GetValueOrDefault(Stat.LocalUniqueFlaskInstantlyRecoversPctMaximumLife) is > 0 and var heal
            && !LifeRecovery.NonLeechBlocked(character))
            lifeRecovery = Math.Floor(player.PlayerMaxLife * (double)heal * effectPower / 100);
        if (local.GetValueOrDefault(Stat.LocalFlaskLoseAllEnduranceChargesAndRecoverPctLifeForEachOnUse) is > 0 and var healPerCharge)
        {
            int consumed = SpendCharacterChargesOnFlaskUse(player, ChargeType.Endurance, int.MaxValue, now);
            if (consumed > 0 && player.PlayerLife > 0 && !LifeRecovery.NonLeechBlocked(character))
                lifeRecovery += Math.Floor(player.PlayerMaxLife * (double)consumed * healPerCharge / 100);
        }
        if (lifeRecovery > 0)
        {
            uint life = (uint)Math.Min(LifeCap(player), player.PlayerLife + lifeRecovery);
            if (life > player.PlayerLife)
            {
                player.PlayerLife = life;
                Automation(player).Packets.Add(new([], $"player life {life} (flask)", FlaskOutputPool.Life));
            }
        }
        if (local.GetValueOrDefault(Stat.LocalUniqueRemoveLifeAndRegenEsFromRemovedLife) != 0
            && local.GetValueOrDefault(Stat.LocalUniqueRegenEsFromRemovedLifeDurationMs) is > 0 and var duration
            && player.PlayerLife > 1)
        {
            uint removed = player.PlayerLife - 1;
            player.PlayerLife = 1;
            if (!CoruscatingRegenerations.TryGetValue(player, out var recovery) || recovery.Area != player.Area)
                CoruscatingRegenerations.AddOrUpdate(player, recovery = new(player.Area));
            var periods = recovery.Periods;
            if (periods.Count > 0 && periods[^1].Until > now)
                periods[^1] = periods[^1] with { Until = now };
            periods.Add(new(now, now + duration / 1000d, ActorScale.Saturate(removed * 60_000L / duration)));
            MarkPlayerStats(player, PlayerStatStep.Sources);
            Automation(player).Packets.Add(new([], "player life 1 (flask)", FlaskOutputPool.Life));
        }
        if (local.GetValueOrDefault(Stat.LocalFlaskGainChargesConsumedAsVaalSoulsOnUse) == 0
            || player.VaalSoulsRetired || player.VaalPreventionUntil > VaalResourceTime(player)
            || VaalImmortalCallActive(player, now)
            || SoulGainPreventedByStats(CharacterPlayerStats(player))) return false;
        RefreshVaalSouls(player);
        int gained = 0;
        while (gained < spent && player.VaalSouls.Gain()) gained++;
        return gained > 0;
    }

    static void AccrueUtilityFlaskDamage(Player player, double now)
    {
        var effects = player.UtilityFlaskEffects;
        var progress = effects.SelfDamage;
        double from = progress.Through;
        if (now <= from) return;
        progress.Through = now;
        if (double.IsNaN(from) || !effects.HasSelfDamage) return;
        var active = effects.SelfDamageEffects();
        // Equal flask effects overlap at their strongest rate. Every start and expiry splits the elapsed interval.
        while (from < now)
        {
            int percentRate = 0, flatRate = 0;
            double next = now;
            foreach (var effect in active)
            {
                if (effect.Ends <= from) continue;
                if (effect.Started > from) next = Math.Min(next, effect.Started);
                else
                {
                    next = Math.Min(next, effect.Ends);
                    percentRate = Math.Max(percentRate, effect.SelfChaosDamageLifePctPerMinute);
                    flatRate = Math.Max(flatRate, effect.SelfChaosDamageFlatPerMinute);
                }
            }
            double perSecond = player.PlayerMaxLife * (double)percentRate / 6000 + flatRate / 60d;
            progress.Pending += perSecond * (next - from);
            from = next;
        }
    }

    static void ClearUtilityFlaskDamage(Player player, double now)
    {
        var progress = player.UtilityFlaskEffects.SelfDamage;
        progress.Through = now;
        progress.Pending = progress.TakenCarry = progress.BypassCarry = 0;
    }

    static void AdvanceUtilityFlaskChaosDamageLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        AccrueUtilityFlaskDamage(player, now);
        var progress = player.UtilityFlaskEffects.SelfDamage;
        double raw = progress.Pending;
        progress.Pending = 0;
        const DamageType type = DamageType.Chaos;
        if (raw <= 0 || player.Closed || player.LeavingArea || player.Immune || InGracePeriod(player) || InTown(player)
            || HardcoreProgressBlocked(player) || PlayerImmunities(player, stats).Contains(type)) return;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int resistance = ActorScale.Saturate((long)Resistance(player, type) + Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct));
        double resisted = DamageModel.Mitigate(raw, resistance, MaxResistance(player, type));
        int damage = PlayerTakenOverTime(player, resisted, Get, ref progress.TakenCarry,
            IncomingResourceDefences.LessTakenPct(player.Pools, Get),
            typedIncreasedPct: IncomingResourceDefences.ChaosOverTimeIncreasedPct(Get, player.InCausticCloud),
            finalTakenPct: Get(IncomingResourceDefences.UnhingedSaneDamageFinal));
        int life = DamagePlayerChaosOverTime(player, damage, now, stats);
        life = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, life, now, stats);
        player.PlayerLife = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - life), now);
        if (player.PlayerLife > 0) return;
        ClearUtilityFlaskDamage(player, now);
        player.InvalidateIncomingHits();
        RecordHardcoreDeath(player);
    }

    /// <summary>Grants life leech from incoming hit damage when <c>life_leech_on_damage_taken_%_permyriad</c> is active (e.g. Cinderswallow Urn).</summary>
    public static void LeechOnHitTakenLocked(Player player, int damageTaken, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int permyriad = stats.GetValueOrDefault(Stat.LifeLeechOnDamageTakenPctPermyriad);
        if (permyriad <= 0 || damageTaken <= 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        ApplyOwnedLeechLocked(player, LeechOf(player), damageTaken * (permyriad / 10000d), 0, now);
    }
}
