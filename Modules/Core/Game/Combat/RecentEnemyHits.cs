using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static int GenericDoubleArmourChance(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int chance = stats.GetValueOrDefault(RecentEnemyHits.GenericChance);
        int fromSuppression = stats.GetValueOrDefault(Stat.SpellSuppressionChanceModifiersApplyToChanceToDoubleArmourEffectOnHitAtPctValue);
        if (fromSuppression <= 0) return chance;
        long suppression = CharacterStats.UncappedSuppressionChance(player.Pools,
            CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats), player.Walk.Moving(now),
            now - player.LastEnemyHitAt <= RecentlySeconds, player.PlayerLife > 0 && player.EnergyShield.Full);
        return ActorScale.Saturate(chance + (long)ActorScale.Saturate(suppression) * fromSuppression / 100);
    }

    // Read sources, count and clock together. Development input cannot replace either authoritative output.
    public static (int Count, int Chance) RecentEnemyHitStatsLocked(Player player, IReadOnlyDictionary<uint, int> sources)
    {
        double now = AreaTime(player);
        int count = player.RecentEnemyHits.Count(now);
        return (count, RecentEnemyHits.Chance(count, sources.GetValueOrDefault(RecentEnemyHits.PerHit),
            GenericDoubleArmourChance(player, sources, now)));
    }

    public static void AddRecentEnemyHitStatsLocked(Player player, StatMap stats)
    {
        double now = AreaTime(player);
        int wardDelayPerHit = stats.GetValueOrDefault(Stat.WardDelayRecoveryPlusPctPerEnemyHitTakenRecently);
        int? recentCount = null;
        bool scheduledChange = false;
        if (wardDelayPerHit != 0)
        {
            recentCount = player.RecentEnemyHits.Count(now);
            if (player.RecentEnemyHits.NextChangeIn(now) is double wardLeft) StatsChangeIn(wardLeft);
            scheduledChange = true;
            if (recentCount.Value > 0)
                stats[Stat.WardDelayRecoveryPlusPct] = ActorScale.Saturate(
                    (long)stats.GetValueOrDefault(Stat.WardDelayRecoveryPlusPct) + (long)recentCount.Value * wardDelayPerHit);
        }
        int perHit = stats.GetValueOrDefault(RecentEnemyHits.PerHit);
        int armourSuppressPct = stats.GetValueOrDefault(Stat.SpellSuppressionChanceModifiersApplyToChanceToDoubleArmourEffectOnHitAtPctValue);
        if (armourSuppressPct > 0)
        {
            long suppression = CharacterStats.UncappedSuppressionChance(player.Pools,
                CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats), player.Walk.Moving(now),
                now - player.LastEnemyHitAt <= RecentlySeconds, player.PlayerLife > 0 && player.EnergyShield.Full);
            long bonus = Math.Clamp(suppression, 0, int.MaxValue) * armourSuppressPct / 100;
            if (bonus > 0)
                stats[RecentEnemyHits.GenericChance] = ActorScale.Saturate(
                    (long)stats.GetValueOrDefault(RecentEnemyHits.GenericChance) + bonus);
        }
        int generic = GenericDoubleArmourChance(player, stats, now);
        if (perHit == 0 && generic == 0)
        {
            if (stats.GetValueOrDefault(RecentEnemyHits.Counter) != 0) stats[RecentEnemyHits.Counter] = 0;
            if (stats.GetValueOrDefault(RecentEnemyHits.VirtualChance) != 0) stats[RecentEnemyHits.VirtualChance] = 0;
            return;
        }
        int count = recentCount ?? player.RecentEnemyHits.Count(now);
        int chance = RecentEnemyHits.Chance(count, perHit, generic);
        if (!scheduledChange && player.RecentEnemyHits.NextChangeIn(now) is double left) StatsChangeIn(left);
        if (RecentEnemyHits.Counter is var counter) stats[counter] = count;
        if (RecentEnemyHits.VirtualChance is var chanceStat) stats[chanceStat] = chance;
    }

    public static RecentEnemyHits.Decision IncomingArmourLocked(Player player, bool relevant, int priorContacts,
        IReadOnlyDictionary<uint, int> stats, bool projectile = false, bool nonPhysicalRelevant = false)
    {
        // The caller captures membership before ALL stat readers, which may prune a later clock boundary.
        EnsureConditionalItemPools(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        int doubleArmourChance = RecentEnemyHits.Chance(priorContacts, Get(RecentEnemyHits.PerHit),
            GenericDoubleArmourChance(player, stats, AreaTime(player)));
        bool wardSubstitutes = Get(Stat.KeystoneVoranasAdaption) != 0;
        int ordinary = OrdinaryHitArmour(player, stats, projectile);
        int armour = wardSubstitutes ? WardDefenceRating(player) : ordinary;
        int rollBasis = wardSubstitutes && nonPhysicalRelevant ? Math.Max(armour, ordinary) : armour;
        RecentEnemyHits.Decision WithScale(int percent, bool doubled) =>
            new(ActorScale.Saturate((long)armour * percent / 100), doubleArmourChance, doubled)
            {
                NonPhysicalArmour = wardSubstitutes ? ActorScale.Saturate((long)ordinary * percent / 100) : null,
            };
        RecentEnemyHits.Decision Standard()
        {
            bool doubled = RecentEnemyHits.Resolve(rollBasis, doubleArmourChance, relevant, player.IncomingHitRandom).Doubled;
            return WithScale(doubled ? 200 : 100, doubled);
        }

        if (!relevant || rollBasis <= 0 || doubleArmourChance == 100) return Standard();
        int perMissingShield = Get(Stat.ChanceToDefendWith150PctArmourPctPer5PctMissingEnergyShield);
        uint maximumShield = player.EnergyShield.Maximum;
        if (perMissingShield <= 0 || maximumShield == 0) return Standard();
        long missing = maximumShield - Math.Min(maximumShield, player.EnergyShield.Current);
        int masteryChance = (int)Math.Min(100L, 20 * missing / maximumShield * perMissingShield);
        if (masteryChance == 0) return Standard();

        // One draw accounts for both chances. Double armour wins if both would succeed.
        int doubleThreshold = doubleArmourChance * 100;
        int masteryThreshold = doubleThreshold + (100 - doubleArmourChance) * masteryChance;
        int roll = player.IncomingHitRandom.Next(10_000);
        if (roll < doubleThreshold) return WithScale(200, doubled: true);
        return WithScale(roll < masteryThreshold ? 150 : 100, doubled: false);
    }

    static int OrdinaryHitArmour(Player player, IReadOnlyDictionary<uint, int> stats, bool projectile)
    {
        int armour = player.Pools.ArmourAt(player.Walk.Moving(AreaTime(player)));
        return projectile
            ? PanelStats.ProjectileArmour(player.Pools with { Armour = armour },
                stats.GetValueOrDefault(Stat.PhysicalDamageReductionRatingPlusPctAgainstProjectiles))
            : armour;
    }

    static RecentEnemyHits.Decision WithRangedHitArmour(RecentEnemyHits.Decision armour,
        IReadOnlyDictionary<uint, int> stats, bool ranged) =>
        !ranged ? armour
            : armour.NonPhysicalArmour is int nonPhysical
                ? armour with { NonPhysicalArmour = EffectiveArmourForIncomingHit(nonPhysical, stats, ranged: true) }
                : armour with { EffectiveArmour = EffectiveArmourForIncomingHit(armour.EffectiveArmour, stats, ranged: true) };

    static int WardDefenceRating(Player player) => ActorScale.Saturate(2L * player.Pools.Ward);

    // A stat presentation (the RecentHits step times the expiry). Sample inside the shared send gate, including when
    // a queued refresh crosses a contact, death, modifier change or exact expiry boundary.
    public static Task SendRecentEnemyHits(Player player) =>
        Send(player, [], null, atGate: () =>
        {
            if (player.Closed || player.LeavingArea || player.Paused) return null;
            var sources = PlayerStatValues(player);
            if (sources.GetValueOrDefault(RecentEnemyHits.PerHit) == 0
                && sources.GetValueOrDefault(RecentEnemyHits.GenericChance) == 0
                && sources.GetValueOrDefault(Stat.SpellSuppressionChanceModifiersApplyToChanceToDoubleArmourEffectOnHitAtPctValue) == 0
                && player.PresentedRecentEnemyHits == (0, 0))
                return null;
            var value = RecentEnemyHitStatsLocked(player, sources);
            if (player.PresentedRecentEnemyHits == value) return null;
            var stats = new Dictionary<uint, int>();
            if (RecentEnemyHits.Counter is var counter) stats[counter] = value.Count;
            if (RecentEnemyHits.VirtualChance is var chance) stats[chance] = value.Chance;
            return PlayerStatsUpdateAtGate(player, stats.Select(kv => (kv.Key, kv.Value)).ToList());
        });
}
