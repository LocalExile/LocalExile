using GameServer.Core.World;

public static partial class Game
{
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
        return ApplyVaalSoulsOnFlaskUseLocked(player, local, spent, now);
    }

    static void AccrueUtilityFlaskDamage(Player player, double now, int? flaskChaosPerMinute = null)
    {
        var effects = player.UtilityFlaskEffects;
        var progress = effects.SelfDamage;
        double from = progress.Through;
        if (now <= from) return;
        progress.Through = now;
        if (double.IsNaN(from)) return;
        if ((effects.Any || HasLinkedPeerFlasks(player))
            && (flaskChaosPerMinute ?? PlayerStat(player, Stat.ChaosDamagePerMinuteWhileAffectedByFlask)) > 0)
        {
            if (effects.Any)
                foreach (var effect in effects.All())
                    progress.CoverFlaskInterval(Math.Max(from, effect.Started), Math.Min(now, effect.Ends));
            CoverLinkedPeerFlasks(player, from, now, progress);
        }
        if (!effects.HasSelfDamage) return;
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
        progress.ClearFlaskCoverage();
    }

    static void AdvanceUtilityFlaskChaosDamageLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int flaskChaosPerMinute = stats.GetValueOrDefault(Stat.ChaosDamagePerMinuteWhileAffectedByFlask);
        AccrueUtilityFlaskDamage(player, now, flaskChaosPerMinute);
        var progress = player.UtilityFlaskEffects.SelfDamage;
        // The character's penalty applies once whenever at least one flask effect is active.
        double raw = progress.Pending + progress.TakeFlaskSeconds() * Math.Max(0, flaskChaosPerMinute) / 60;
        progress.Pending = 0;
        const DamageType type = DamageType.Chaos;
        if (raw <= 0 || player.Closed || player.LeavingArea || player.Immune || InGracePeriod(player) || InTown(player)
            || HardcoreProgressBlocked(player) || PlayerImmunities(player, stats).Contains(type)) return;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int resistance = ActorScale.Saturate((long)Resistance(player, type) + Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct));
        double resisted = DamageModel.Mitigate(raw, resistance, MaxResistance(player, type));
        int damage = PlayerTakenOverTime(player, resisted, Get, ref progress.TakenCarry,
            IncomingResourceDefences.LessTakenPct(player.Pools, Get), typedIncreasedPct: Get(Stat.ChaosDamageTakenPlusPct),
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
