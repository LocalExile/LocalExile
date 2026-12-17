using GameServer.Core;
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

    public static int ComputeDamageVsCursedPerCurse(int perCursePct, int activeCurseCount, LeagueRuntime? league = null)
    {
        int code = (int)Math.Clamp((long)perCursePct * Math.Max(0, activeCurseCount), int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Round(Quantities.Of("damage_vs_cursed_per_curse", code, DamageVsCursedInputs, [perCursePct, activeCurseCount], league), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
    }

    public static double ComputeLifeDegenPerSecondNotInGrace(uint maxLife, int pctPerMinute, bool inGrace, LeagueRuntime? league = null)
    {
        double code = inGrace || pctPerMinute <= 0 || maxLife == 0 ? 0d : maxLife * (double)pctPerMinute / 6000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("life_degen_per_second", code, LifeDegenInputs, [maxLife, pctPerMinute, inGrace ? 1 : 0], league));
    }

    public static double ComputeEsDegenPerSecondNotInGrace(uint maxEs, int pctPerMinute, bool inGrace, LeagueRuntime? league = null)
    {
        double code = inGrace || pctPerMinute <= 0 || maxEs == 0 ? 0d : maxEs * (double)pctPerMinute / 6000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("es_degen_per_second", code, EsDegenInputs, [maxEs, pctPerMinute, inGrace ? 1 : 0], league));
    }

    public static double ComputeManaDegenPerSecond(int perMinute, bool inGrace, LeagueRuntime? league = null)
    {
        double code = inGrace || perMinute <= 0 ? 0d : perMinute / 60d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("mana_degen_per_second", code, ManaDegenInputs, [perMinute, inGrace ? 1 : 0], league));
    }

    public static int ComputeColdTakenPerFrenzy(int perCharge, int frenzyCharges, LeagueRuntime? league = null)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perCharge) * Math.Max(0, frenzyCharges), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Round(Quantities.Of("cold_taken_per_frenzy", code, ColdTakenFrenzyInputs, [perCharge, frenzyCharges], league), MidpointRounding.AwayFromZero), 0, int.MaxValue);
    }

    public static int ComputeLose10PctMaxMana(uint maxMana, LeagueRuntime? league = null)
    {
        int code = (int)((long)maxMana * 10L / 100L);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("lose_10pct_max_mana", code, LoseManaInputs, [maxMana], league)), 0, int.MaxValue);
    }

    public static double ComputeEnemyPhysChaosLeech(double physical, int physPermyriad, double chaos, int chaosPermyriad, LeagueRuntime? league = null)
    {
        double code = Math.Max(0d, physical) * Math.Max(0, physPermyriad) / 10_000d
            + Math.Max(0d, chaos) * Math.Max(0, chaosPermyriad) / 10_000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0d, Quantities.OfDouble("enemy_phys_chaos_leech", code, EnemyPhysChaosLeechInputs, [physical, physPermyriad, chaos, chaosPermyriad], league));
    }

    public static double ComputeEnemyElementalLeechAmount(double fire, int firePermyriad,
        double cold, int coldPermyriad, double lightning, int lightningPermyriad, LeagueRuntime? league = null)
    {
        double code = Math.Max(0, fire) * Math.Max(0, firePermyriad) / 10_000d
            + Math.Max(0, cold) * Math.Max(0, coldPermyriad) / 10_000d
            + Math.Max(0, lightning) * Math.Max(0, lightningPermyriad) / 10_000d;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("enemy_elemental_leech_amount", code, EnemyEleLeechInputs,
                [fire, firePermyriad, cold, coldPermyriad, lightning, lightningPermyriad], league));
    }

    static HashSet<int> AbyssalVarieties = [];

    static void LoadAbyssalVarieties()
    {
        int? tag = ClientTables.TableOrEmpty("Tags").Where(row => row.Text("Id") == "abyssal")
            .Select(row => (int?)row.Index).FirstOrDefault();
        AbyssalVarieties = tag is int index ? ClientTables.TableOrEmpty("MonsterVarieties")
            .Where(row => row.Ints("TagsKeys").Contains(index)).Select(row => row.Index).ToHashSet() : [];
    }

    internal static bool IsAbyssalMonster(SpawnedMonster monster) =>
        monster.Variety is { } variety && AbyssalVarieties.Contains(variety.Row);

    /// <summary>Rare mod: elemental resistance cannot be penetrated by enemy hits.</summary>
    public static bool PlayerResistanceCannotBePenetrated(IReadOnlyDictionary<uint, int> stats, DamageType type) => type switch
    {
        DamageType.Fire or DamageType.Cold or DamageType.Lightning
            when stats.GetValueOrDefault(Stat.ElementalResistanceCannotBePenetrated) != 0 => true,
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
        if (!HierophantManaSpendStates.TryGetValue(player, out var st)) st = HierophantManaSpendStates.GetOrCreateValue(player);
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
        int life = stats.GetValueOrDefault(Stat.LifeDegenerationPctPerMinuteNotInGrace);
        int es = stats.GetValueOrDefault(Stat.EnergyShieldDegenerationPctPerMinuteNotInGrace);
        int mana = stats.GetValueOrDefault(Stat.ManaDegenerationPerMinuteNotInGrace);
        if ((life <= 0 && es <= 0 && mana <= 0) || InGracePeriod(player)) return;
        var league = LeagueFor(player);
        double lifePerSec = life > 0 ? ComputeLifeDegenPerSecondNotInGrace(player.PlayerMaxLife, life, false, league) : 0;
        double esPerSec = es > 0 ? ComputeEsDegenPerSecondNotInGrace(player.EnergyShield.Maximum, es, false, league) : 0;
        double manaPerSec = mana > 0 ? ComputeManaDegenPerSecond(mana, false, league) : 0;
        if (lifePerSec <= 0 && esPerSec <= 0 && manaPerSec <= 0) return;

        double dt = now - from;
        if (!KalandraDegenStates.TryGetValue(player, out var st)) st = KalandraDegenStates.GetOrCreateValue(player);
        if (lifePerSec > 0)
        {
            uint remaining = RecoveryPool.Advance(player.PlayerLife, player.PlayerMaxLife, -lifePerSec * dt, ref st.LifeCarry);
            player.PlayerLife = VaalImmortalCallLife(player, remaining, now);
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
    internal static DamagePacket ApplyKalandraIncomingDamageMods(DamagePacket hitDamage,
        IReadOnlyDictionary<uint, int> stats, bool attackHit, Player player) =>
        ApplyIncomingDamageMods(hitDamage, stats, attackHit, player, stats.GetValueOrDefault(Stat.CurrentFrenzyCharges));

    static DamagePacket ApplyIncomingDamageMods(DamagePacket hitDamage,
        IReadOnlyDictionary<uint, int> stats, bool attackHit, Player player, int frenzy)
    {
        void Add(DamageType type, uint minStat, uint maxStat)
        {
            int min = Math.Max(0, stats.GetValueOrDefault(minStat));
            int max = Math.Max(min, stats.GetValueOrDefault(maxStat));
            if (max > 0) hitDamage = hitDamage.Add(type, new DamageRange(min, max));
        }
        if (attackHit)
        {
            Add(DamageType.Physical, Stat.FromSelfMinimumAddedAttackPhysicalDamageTaken, Stat.FromSelfMaximumAddedAttackPhysicalDamageTaken);
            Add(DamageType.Fire, Stat.FromSelfMinimumAddedAttackFireDamageTaken, Stat.FromSelfMaximumAddedAttackFireDamageTaken);
            Add(DamageType.Cold, Stat.FromSelfMinimumAddedAttackColdDamageTaken, Stat.FromSelfMaximumAddedAttackColdDamageTaken);
            Add(DamageType.Lightning, Stat.FromSelfMinimumAddedAttackLightningDamageTaken, Stat.FromSelfMaximumAddedAttackLightningDamageTaken);
            Add(DamageType.Chaos, Stat.FromSelfMinimumAddedAttackChaosDamageTaken, Stat.FromSelfMaximumAddedAttackChaosDamageTaken);
        }
        Add(DamageType.Fire, Stat.FromSelfMinimumAddedFireDamageTaken, Stat.FromSelfMaximumAddedFireDamageTaken);
        Add(DamageType.Cold, Stat.FromSelfMinimumAddedColdDamageTaken, Stat.FromSelfMaximumAddedColdDamageTaken);
        Add(DamageType.Lightning, Stat.FromSelfMinimumAddedLightningDamageTaken, Stat.FromSelfMaximumAddedLightningDamageTaken);

        int extraFirePct = stats.GetValueOrDefault(Stat.EnemyPhysicalDamagePctAsExtraFireVsYou);
        if (extraFirePct > 0 && hitDamage[DamageType.Physical].Max > 0)
            hitDamage = hitDamage.Add(DamageType.Fire, hitDamage[DamageType.Physical].Scale(extraFirePct / 100d));

        if (frenzy > 0 && stats.GetValueOrDefault(Stat.FromSelfMaximumAddedColdDamageTakenPerFrenzyCharge) is int max and > 0)
        {
            var league = LeagueFor(player);
            int min = ComputeColdTakenPerFrenzy(stats.GetValueOrDefault(Stat.FromSelfMinimumAddedColdDamageTakenPerFrenzyCharge), frenzy, league);
            hitDamage = hitDamage.Add(DamageType.Cold, new DamageRange(min, Math.Max(min, ComputeColdTakenPerFrenzy(max, frenzy, league))));
        }
        return hitDamage;
    }

    // Share the final elemental damage across types after mitigation and interception. All leech
    // from the same hit belongs to a single capped instance.
    internal static double KalandraEnemyHitLeech(Player player, IReadOnlyDictionary<uint, int> stats, bool attack,
        int phys, int chaos, int elemental, DamagePacket taken)
    {
        int physicalRate = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.EnemyLifeLeechFromPhysicalDamagePermyriad)
            + (attack ? stats.GetValueOrDefault(Stat.EnemyLifeLeechFromPhysicalAttackDamagePermyriad) : 0));
        int chaosRate = stats.GetValueOrDefault(Stat.EnemyLifeLeechFromChaosDamagePermyriad);
        double amount = physicalRate > 0 || chaosRate > 0
            ? ComputeEnemyPhysChaosLeech(phys, physicalRate, chaos, chaosRate, LeagueFor(player)) : 0;
        if (elemental <= 0) return amount;
        int fireRate = stats.GetValueOrDefault(Stat.EnemyLifeLeechFromFireDamagePermyriad);
        int coldRate = stats.GetValueOrDefault(Stat.EnemyLifeLeechFromColdDamagePermyriad);
        int lightRate = stats.GetValueOrDefault(Stat.EnemyLifeLeechFromLightningDamagePermyriad);
        if (fireRate <= 0 && coldRate <= 0 && lightRate <= 0) return amount;
        double fire = taken[DamageType.Fire].Min, cold = taken[DamageType.Cold].Min, light = taken[DamageType.Lightning].Min;
        double scale = fire + cold + light > 0 ? elemental / (fire + cold + light) : 0;
        return amount + ComputeEnemyElementalLeechAmount(fire * scale, fireRate, cold * scale, coldRate,
            light * scale, lightRate, LeagueFor(player));
    }
}
