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
    static CombatNotablePlayerState CombatNotableStateOf(Player player) => CombatNotableStates.GetValue(player, static _ => new());

    static readonly string[] BloodPhylMaxInputs = ["max_life", "max_pct"],
        BloodPhylGainInputs = ["life_spent", "per_20"];

    /// <summary>Bound Flesh: maximum Blood Phylactery pool from max life and percentage stat.</summary>
    public static int ComputeBloodPhylacteryMax(uint maxLife, int maxPct)
    {
        int code = (int)Math.Clamp((long)maxLife * Math.Max(0, maxPct) / 100L, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("blood_phylactery_max", code, BloodPhylMaxInputs, [maxLife, maxPct]), 0, int.MaxValue);
    }

    /// <summary>Bound Flesh: Blood Phylactery gained per 20 life spent on upfront spell cost.</summary>
    public static int ComputeBloodPhylacteryGain(int lifeSpent, int per20)
    {
        int code = (int)Math.Clamp((long)(Math.Max(0, lifeSpent) / 20) * Math.Max(0, per20), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("blood_phylactery_gain", code, BloodPhylGainInputs, [lifeSpent, per20]), 0, int.MaxValue);
    }

    /// <summary>Bound Flesh: stores Blood Phylactery when spending life on upfront spell costs.</summary>
    public static void RecordBloodPhylacterySpellLifeSpent(Player player, int lifeSpent, IReadOnlyDictionary<uint, int> stats)
    {
        int maxPct = stats.GetValueOrDefault(Stat.MaximumBloodPhylacteryPctOfLife);
        int per20 = stats.GetValueOrDefault(Stat.GainXBloodPhylacteryPer20LifeSpentOnUpfrontCostOfSpells);
        if (maxPct <= 0 || per20 <= 0 || lifeSpent <= 0) return;
        int cap = ComputeBloodPhylacteryMax(player.PlayerMaxLife, maxPct);
        int gain = ComputeBloodPhylacteryGain(lifeSpent, per20);
        if (cap <= 0 || gain <= 0) return;
        var st = CombatNotableStateOf(player);
        st.BloodPhylactery = Math.Min(cap, st.BloodPhylactery + gain);
    }

    /// <summary>Bound Flesh: recover stored Blood Phylactery on taking a Savage Hit (&gt;= 15% of maximum life).</summary>
    internal static void RecoverBloodPhylacteryOnSavageHitLocked(Player player, int damage, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0 || player.PlayerMaxLife == 0) return;
        if (stats.GetValueOrDefault(Stat.RecoverFromBloodPhylacteryOnSavageHitTaken) == 0) return;
        if ((long)damage * 100 < (long)player.PlayerMaxLife * 15) return;
        if (LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)) return;
        if (!CombatNotableStates.TryGetValue(player, out var st) || st.BloodPhylactery <= 0) return;
        int heal = st.BloodPhylactery;
        st.BloodPhylactery = 0;
        double carry = 0;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, heal, ref carry, minimum: 1);
    }

    /// <summary>Thrill of the Kill (4s recovery rate on killing degen-affected enemy) &amp; Foul Pact (Penance Mark phantasm Vaal soul).</summary>
    internal static void OnCombatNotableKillLocked(Player player, SpawnedMonster slain, double now)
    {
        if (!slain.Hostile) return;
        var stats = PlayerStatValues(player);

        int thrillPct = stats.GetValueOrDefault(Stat.LifeEsAndManaRecoveryPlusPctFor4SecondsOnKillingEnemiesAffectedByYourDegen);
        bool hasDegen = slain.Ignites.Burning || slain.Ignites.DiedBurning
            || slain.Poisons.Stacks(now) > 0
            || slain.Bleeds.Burning || slain.Bleeds.DiedBurning;
        if (thrillPct > 0 && hasDegen)
        {
            var st = CombatNotableStateOf(player);
            st.ThrillOfTheKillPct = thrillPct;
            st.ThrillOfTheKillUntil = now + 4.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        if (slain.Variety?.Id == PenancePhantasmVariety
            && stats.GetValueOrDefault(Stat.PenanceMarkPhantasmsChanceToGrantVaalSoulOnDeathPct) is int soulChance and > 0
            && RandomRolls.Chance(soulChance, 100, AreaRng(player)))
        {
            CollectVaalSoulAtDeathLocked(player, slain);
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
        bool checkSacrifice = Get(stats, Stat.KeystoneSacrificeOfBloodIfAtLeast8CorruptedItemsEquipped) != 0;
        if (checkShepherd || checkSacrifice)
        {
            int corrupted = 0;
            foreach (var (_, entry) in EquipmentForStats(player))
                if (entry.Item.Corrupted) corrupted++;
            if (checkShepherd && corrupted >= 4) stats[Stat.KeystoneShepherdOfSouls] = 1;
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
