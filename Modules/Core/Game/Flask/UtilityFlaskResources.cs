using GameServer.Core.World;

public static partial class Game
{
    sealed record CoruscatingRegeneration(GameArea Area, double Until, int PerMinute);
    static readonly RuleTable<Player, CoruscatingRegeneration> CoruscatingRegenerations = new();

    static void AddCoruscatingRegeneration(Player player, Dictionary<uint, int> stats, double now)
    {
        if (!CoruscatingRegenerations.TryGetValue(player, out var recovery)) return;
        if (recovery.Area != player.Area || player.PlayerLife == 0 || recovery.Until <= now)
        {
            CoruscatingRegenerations.Remove(player);
            return;
        }
        StatsChangeIn(recovery.Until - now);
        const uint rate = Stat.BaseEnergyShieldRegenerationRatePerMinute;
        stats[rate] = ActorScale.Add(rate, stats.GetValueOrDefault(rate), recovery.PerMinute);
    }

    static bool ApplyUtilityResourceEffectsLocked(Player player, IReadOnlyDictionary<uint, int> local,
        int spent, double now, double effectPower, Func<uint, int> character)
    {
        double lifeRecovery = 0;
        if (local.GetValueOrDefault(Stat.LocalUniqueFlaskInstantlyRecoversPctMaximumLife) is > 0 and var heal)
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
            CoruscatingRegenerations.AddOrUpdate(player,
                new(player.Area, now + duration / 1000d, ActorScale.Saturate(removed * 60_000L / duration)));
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
        player.PlayerLife = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - life), now);
        if (player.PlayerLife > 0) return;
        ClearUtilityFlaskDamage(player, now);
        player.InvalidateIncomingHits();
        RecordHardcoreDeath(player);
    }
}
