using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // Read sources, count and clock together. Development input cannot replace either authoritative output.
    public static (int Count, int Chance) RecentEnemyHitStatsLocked(Player player, IReadOnlyDictionary<uint, int> sources)
    {
        int count = player.RecentEnemyHits.Count(AreaTime(player));
        int Get(uint key) => sources.GetValueOrDefault(key);
        return (count, RecentEnemyHits.Chance(count, Get(RecentEnemyHits.PerHit), Get(RecentEnemyHits.GenericChance)));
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
        int generic = stats.GetValueOrDefault(RecentEnemyHits.GenericChance);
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
        IReadOnlyDictionary<uint, int> stats, bool projectile = false) =>
        IncomingArmourLocked(player, relevant, priorContacts, stats, projectile, attack: false);

    public static RecentEnemyHits.Decision IncomingArmourLocked(Player player, bool relevant, int priorContacts,
        IReadOnlyDictionary<uint, int> stats, bool projectile, bool attack)
    {
        // The caller captures membership before ALL stat readers, which may prune a later clock boundary.
        EnsureConditionalItemPools(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        int doubleArmourChance = RecentEnemyHits.Chance(priorContacts, Get(RecentEnemyHits.PerHit), Get(RecentEnemyHits.GenericChance));
        int armour = HitArmour(player, stats, projectile);
        int rangedAttackArmour = projectile && attack ? Get(Stat.DefendWithPctArmourAgainstRangedAttacks) : 0;
        if (rangedAttackArmour > 0) armour = ActorScale.Saturate((long)armour * rangedAttackArmour / 100);
        // The mitigation pass already applies Imbalanced Guard's guaranteed 200% armour.
        if (Get(Stat.KeystoneSacredBastion) != 0) return new(armour, doubleArmourChance, false);
        if (!relevant || armour <= 0 || doubleArmourChance == 100)
            return RecentEnemyHits.Resolve(armour, doubleArmourChance, relevant, player.IncomingHitRandom);
        int perMissingShield = Get(Stat.ChanceToDefendWith150PctArmourPctPer5PctMissingEnergyShield);
        uint maximumShield = player.EnergyShield.Maximum;
        if (perMissingShield <= 0 || maximumShield == 0)
            return RecentEnemyHits.Resolve(armour, doubleArmourChance, relevant, player.IncomingHitRandom);
        long missing = maximumShield - Math.Min(maximumShield, player.EnergyShield.Current);
        int masteryChance = (int)Math.Min(100L, 20 * missing / maximumShield * perMissingShield);
        if (masteryChance == 0)
            return RecentEnemyHits.Resolve(armour, doubleArmourChance, relevant, player.IncomingHitRandom);

        // One draw accounts for both chances. Double armour wins if both would succeed.
        int doubleThreshold = doubleArmourChance * 100;
        int masteryThreshold = doubleThreshold + (100 - doubleArmourChance) * masteryChance;
        int roll = player.IncomingHitRandom.Next(10_000);
        if (roll < doubleThreshold) return new(ActorScale.Saturate(2L * armour), doubleArmourChance, true);
        if (roll < masteryThreshold) armour = ActorScale.Saturate(3L * armour / 2);
        return new(armour, doubleArmourChance, false);
    }

    static int HitArmour(Player player, IReadOnlyDictionary<uint, int> stats, bool projectile)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneVoranasAdaption) != 0) return WardDefenceRating(player);
        int armour = player.Pools.ArmourAt(player.Walk.Moving(AreaTime(player)));
        return projectile
            ? PanelStats.ProjectileArmour(player.Pools with { Armour = armour },
                stats.GetValueOrDefault(Stat.PhysicalDamageReductionRatingPlusPctAgainstProjectiles))
            : armour;
    }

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
