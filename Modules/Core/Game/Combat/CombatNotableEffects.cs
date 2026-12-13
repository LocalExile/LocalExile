using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class CombatNotablePlayerState
    {
        public int BloodPhylactery;
        public double ThrillOfTheKillUntil = double.NegativeInfinity;
        public int ThrillOfTheKillPct;
    }

    static readonly Store<Player, CombatNotablePlayerState> CombatNotableStates = new();
    static CombatNotablePlayerState CombatNotableStateOf(Player player) =>
        CombatNotableStates.TryGetValue(player, out var state) ? state : CombatNotableStates.GetOrCreateValue(player);

    internal static void RetireNotableEffects(Player player)
    {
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
        st.BloodPhylactery = (int)Math.Min(cap, (long)st.BloodPhylactery + gain);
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
        st.BloodPhylactery = Math.Min(st.BloodPhylactery, cap) - heal;
        if (heal == 0) return;
        double carry = 0;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, heal, ref carry, minimum: 1);
    }

    /// <summary>Thrill of the Kill (4s recovery rate on killing degen-affected enemy).</summary>
    internal static void OnCombatNotableKillLocked(Player player, SpawnedMonster slain, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (!slain.Hostile) return;

        int thrillPct = stats.GetValueOrDefault(Stat.LifeEsAndManaRecoveryPlusPctFor4SecondsOnKillingEnemiesAffectedByYourDegen);
        if (thrillPct <= 0) return;
        bool Mine(AilmentType type) => slain.SourceMarked(player.Id, InflictedKeys[(int)type], now);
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

    /// <summary>Applies combat notable derived stats (Radiant Crusade, Corruption's Embrace, Thrill of the Kill) in PlayerStatStep.Sources.</summary>
    internal static void ApplyCombatNotablePlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        int rcDmg = Get(stats, Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies);
        int rcOns = Get(stats, Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught);
        if (rcDmg != 0 || rcOns != 0)
        {
            int allies = 0;
            foreach (var g in player.Golems.All.Values)
                if (!g.Monster.Dead && g.Monster.Life > 0) allies++;
            foreach (var t in player.Totems.All)
                if (t.Alive(now)) allies++;
            if (allies >= 1 && rcDmg != 0) AddTo(stats, Stat.ActiveSkillDamagePlusPctFinal, rcDmg);
            if (allies >= 5 && rcOns != 0) stats[Stat.BaseShouldHaveOnslaughtFromStat] = 1;
        }

        bool checkShepherd = Get(stats, Stat.KeystoneShepherdOfSoulsIfAtLeast4CorruptedItemsEquipped) != 0;
        bool checkEverlasting = Get(stats, Stat.KeystoneEverlastingSacrificeIfAtLeast6CorruptedItemsEquipped) != 0;
        bool checkSacrifice = Get(stats, Stat.KeystoneSacrificeOfBloodIfAtLeast8CorruptedItemsEquipped) != 0;
        if (checkShepherd || checkEverlasting || checkSacrifice)
        {
            int corrupted = 0;
            foreach (var (_, entry) in EquipmentForStats(player))
                if (entry.Item.Corrupted && !IsInactive(player, entry.Id)) corrupted++;
            if (checkShepherd && corrupted >= 4) stats[Stat.KeystoneShepherdOfSouls] = 1;
            if (checkEverlasting && corrupted >= 6) stats[Stat.KeystoneEverlastingSacrifice] = 1;
            if (checkSacrifice && corrupted >= 8) stats[Stat.KeystoneSacrificeOfBlood] = 1;
        }

        if (CombatNotableStates.TryGetValue(player, out var st) && st.ThrillOfTheKillUntil > now && st.ThrillOfTheKillPct > 0)
        {
            AddTo(stats, Stat.LifeRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            AddTo(stats, Stat.EnergyShieldRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            AddTo(stats, Stat.ManaRecoveryRatePlusPct, st.ThrillOfTheKillPct);
            StatsChangeIn(st.ThrillOfTheKillUntil - now);
        }
    }
}
