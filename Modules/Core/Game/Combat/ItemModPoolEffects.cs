using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] DamageVsCursedInputs = ["per_curse", "curse_count"],
        LifeDegenInputs = ["max_life", "pct_per_min", "in_grace"],
        EsDegenInputs = ["max_es", "pct_per_min", "in_grace"],
        ManaDegenInputs = ["per_minute", "in_grace"],
        ColdTakenFrenzyInputs = ["per_charge", "frenzy_charges"],
        LoseManaInputs = ["max_mana"],
        EnemyPhysChaosLeechInputs = ["phys", "phys_pm", "chaos", "chaos_pm"],
        EnemyEleLeechInputs = ["fire", "fire_pm", "cold", "cold_pm", "lightning", "lightning_pm"];

    public static int ComputeDamageVsCursedPerCurse(int perCursePct, int activeCurseCount)
    {
        int code = (int)Math.Clamp((long)perCursePct * Math.Max(0, activeCurseCount), int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Round(Quantities.Of("damage_vs_cursed_per_curse", code, DamageVsCursedInputs, [perCursePct, activeCurseCount]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
    }

    public static double ComputeLifeDegenPerSecondNotInGrace(uint maxLife, int pctPerMinute, bool inGrace)
    {
        double code = inGrace || pctPerMinute <= 0 || maxLife == 0 ? 0d : maxLife * (double)pctPerMinute / 6000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("life_degen_per_second", code, LifeDegenInputs, [maxLife, pctPerMinute, inGrace ? 1 : 0]));
    }

    public static double ComputeEsDegenPerSecondNotInGrace(uint maxEs, int pctPerMinute, bool inGrace)
    {
        double code = inGrace || pctPerMinute <= 0 || maxEs == 0 ? 0d : maxEs * (double)pctPerMinute / 6000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("es_degen_per_second", code, EsDegenInputs, [maxEs, pctPerMinute, inGrace ? 1 : 0]));
    }

    public static double ComputeManaDegenPerSecond(int perMinute, bool inGrace)
    {
        double code = inGrace || perMinute <= 0 ? 0d : perMinute / 60d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("mana_degen_per_second", code, ManaDegenInputs, [perMinute, inGrace ? 1 : 0]));
    }

    public static int ComputeColdTakenPerFrenzy(int perCharge, int frenzyCharges)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perCharge) * Math.Max(0, frenzyCharges), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Round(Quantities.Of("cold_taken_per_frenzy", code, ColdTakenFrenzyInputs, [perCharge, frenzyCharges]), MidpointRounding.AwayFromZero), 0, int.MaxValue);
    }

    public static int ComputeLose10PctMaxMana(uint maxMana)
    {
        int code = (int)((long)maxMana * 10L / 100L);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("lose_10pct_max_mana", code, LoseManaInputs, [maxMana])), 0, int.MaxValue);
    }

    public static double ComputeEnemyPhysChaosLeech(double physical, int physPermyriad, double chaos, int chaosPermyriad)
    {
        double code = Math.Max(0d, physical) * Math.Max(0, physPermyriad) / 10_000d
            + Math.Max(0d, chaos) * Math.Max(0, chaosPermyriad) / 10_000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("enemy_phys_chaos_leech", code, EnemyPhysChaosLeechInputs, [physical, physPermyriad, chaos, chaosPermyriad]));
    }

    public static double ComputeEnemyElementalLeechAmount(double fire, int firePermyriad,
        double cold, int coldPermyriad, double lightning, int lightningPermyriad)
    {
        double code = Math.Max(0, fire) * Math.Max(0, firePermyriad) / 10_000d
            + Math.Max(0, cold) * Math.Max(0, coldPermyriad) / 10_000d
            + Math.Max(0, lightning) * Math.Max(0, lightningPermyriad) / 10_000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("enemy_elemental_leech_amount", code, EnemyEleLeechInputs,
                [fire, firePermyriad, cold, coldPermyriad, lightning, lightningPermyriad]));
    }

    /// <summary>Abyss Jewel / Synthesised mods: identifies monsters originating from Abyss encounters.</summary>
    public static bool IsAbyssalMonster(SpawnedMonster monster)
    {
        string? id = monster.Variety?.Id ?? monster.Label;
        return id is not null && id.Contains("Abyss", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Rare mod: elemental resistance cannot be penetrated by enemy hits.</summary>
    public static bool PlayerResistanceCannotBePenetrated(IReadOnlyDictionary<uint, int> stats, DamageType type) => type switch
    {
        DamageType.Fire => stats.GetValueOrDefault(Stat.FireResistanceCannotBePenetrated) != 0,
        DamageType.Cold => stats.GetValueOrDefault(Stat.ColdResistanceCannotBePenetrated) != 0,
        DamageType.Lightning => stats.GetValueOrDefault(Stat.LightningResistanceCannotBePenetrated) != 0,
        _ => false,
    };

    /// <summary>Hierophant / Rare mod: "Gain Arcane Surge after Spending a total of X Mana".</summary>
    sealed class HierophantManaSpendState
    {
        public long Accumulated;
    }
    static readonly Store<Player, HierophantManaSpendState> HierophantManaSpendStates = new();

    public static void StepHierophantArcaneSurgeManaSpendLocked(Player player, IReadOnlyDictionary<uint, int> stats, uint manaSpent, double now)
    {
        int threshold = stats.GetValueOrDefault(Stat.HierophantGainArcaneSurgeOnManaUseThreshold);
        if (threshold <= 0 || manaSpent == 0) return;
        var st = HierophantManaSpendStates.GetValue(player, static _ => new());
        st.Accumulated += manaSpent;
        if (st.Accumulated < threshold) return;
        st.Accumulated %= threshold;
        GainArcaneSurgeLocked(player, now);
    }

    /// <summary>Kalandra reflected negative mods: Life, ES, and Mana degeneration when outside town and grace period.</summary>
    sealed class KalandraDegenState
    {
        public double LifeCarry;
        public double EsCarry;
        public double ManaCarry;
    }
    static readonly Store<Player, KalandraDegenState> KalandraDegenStates = new();

    static void AdvanceKalandraDegenLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (now <= from || player.PlayerLife == 0 || InTown(player) || player.Immune
            || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) > 0 || HardcoreProgressBlocked(player))
            return;
        bool inGrace = InGracePeriod(player);
        double lifePerSec = ComputeLifeDegenPerSecondNotInGrace(player.PlayerMaxLife,
            stats.GetValueOrDefault(Stat.LifeDegenerationPctPerMinuteNotInGrace), inGrace);
        double esPerSec = ComputeEsDegenPerSecondNotInGrace(player.EnergyShield.Maximum,
            stats.GetValueOrDefault(Stat.EnergyShieldDegenerationPctPerMinuteNotInGrace), inGrace);
        double manaPerSec = ComputeManaDegenPerSecond(
            stats.GetValueOrDefault(Stat.ManaDegenerationPerMinuteNotInGrace), inGrace);
        if (lifePerSec <= 0 && esPerSec <= 0 && manaPerSec <= 0) return;

        double dt = now - from;
        var st = KalandraDegenStates.GetValue(player, static _ => new());
        if (lifePerSec > 0)
        {
            uint life = RecoveryPool.Advance(player.PlayerLife, player.PlayerMaxLife, -lifePerSec * dt, ref st.LifeCarry);
            player.PlayerLife = VaalImmortalCallLife(player, life, now);
            if (player.PlayerLife == 0)
            {
                player.InvalidateIncomingHits();
                RecordHardcoreDeath(player);
                return;
            }
        }
        if (esPerSec > 0)
            player.EnergyShield.Lose(esPerSec * dt, ref st.EsCarry);
        if (manaPerSec > 0 && player.PlayerMana > 0)
            player.PlayerMana = RecoveryPool.Advance(player.PlayerMana, player.Pools.Mana, -manaPerSec * dt, ref st.ManaCarry);
    }

    /// <summary>Kalandra reflected negative mods: extra fire, flat added attack, and per-frenzy cold damage on incoming enemy hits.</summary>
    internal static DamagePacket ApplyKalandraIncomingDamageMods(DamagePacket hitDamage, IReadOnlyDictionary<uint, int> stats, bool attackHit)
    {
        int extraFirePct = Math.Max(0, stats.GetValueOrDefault(Stat.EnemyPhysicalDamagePctAsExtraFireVsYou));
        if (extraFirePct > 0 && hitDamage[DamageType.Physical].Max > 0)
            hitDamage = hitDamage.Add(DamageType.Fire, hitDamage[DamageType.Physical].Scale(extraFirePct / 100d));

        if (attackHit)
        {
            void AddAttack(DamageType type, uint minStat, uint maxStat)
            {
                int min = Math.Max(0, stats.GetValueOrDefault(minStat));
                int max = Math.Max(min, stats.GetValueOrDefault(maxStat));
                if (max > 0) hitDamage = hitDamage.Add(type, new DamageRange(min, max));
            }
            AddAttack(DamageType.Physical, Stat.FromSelfMinimumAddedAttackPhysicalDamageTaken, Stat.FromSelfMaximumAddedAttackPhysicalDamageTaken);
            AddAttack(DamageType.Fire, Stat.FromSelfMinimumAddedAttackFireDamageTaken, Stat.FromSelfMaximumAddedAttackFireDamageTaken);
            AddAttack(DamageType.Cold, Stat.FromSelfMinimumAddedAttackColdDamageTaken, Stat.FromSelfMaximumAddedAttackColdDamageTaken);
            AddAttack(DamageType.Lightning, Stat.FromSelfMinimumAddedAttackLightningDamageTaken, Stat.FromSelfMaximumAddedAttackLightningDamageTaken);
        }

        int frenzy = Math.Max(0, stats.GetValueOrDefault(Stat.CurrentFrenzyCharges));
        if (frenzy > 0)
        {
            int minCold = ComputeColdTakenPerFrenzy(stats.GetValueOrDefault(Stat.FromSelfMinimumAddedColdDamageTakenPerFrenzyCharge), frenzy);
            int maxCold = Math.Max(minCold, ComputeColdTakenPerFrenzy(stats.GetValueOrDefault(Stat.FromSelfMaximumAddedColdDamageTakenPerFrenzyCharge), frenzy));
            if (maxCold > 0) hitDamage = hitDamage.Add(DamageType.Cold, new DamageRange(minCold, maxCold));
        }

        return hitDamage;
    }

    /// <summary>Kalandra reflected negative mods: combined enemy life leeched from physical, chaos, and elemental hit damage.</summary>
    internal static double KalandraEnemyHitLeech(IReadOnlyDictionary<uint, int> stats, double phys, double fire, double cold, double lightning, double chaos) =>
        ComputeEnemyPhysChaosLeech(
            phys, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromPhysicalDamagePermyriad),
            chaos, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromChaosDamagePermyriad))
        + ComputeEnemyElementalLeechAmount(
            fire, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromFireDamagePermyriad),
            cold, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromColdDamagePermyriad),
            lightning, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromLightningDamagePermyriad));
}
