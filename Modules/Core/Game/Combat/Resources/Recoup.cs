using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] PhysHitEsInputs = ["max_es", "pct"];

    static readonly Store<Player, RecoupRecovery> ShieldRecoup = new();

    // Life Recoup (poedb Recoup: modifiers "that recover some of the damage taken from hits as energy shield, life, or
    // mana over 4 seconds"; "Only Damage from Hits can be Recouped, over 4 seconds following the Hit"). PoB CalcDefence
    // scales it by the Life recovery rate and counts the hit's damage before ward, energy shield and life take it.
    // Nine Lives' recoup_effects_apply_over_3_seconds_instead shortens it to 3 s.
    static readonly (DamageType Type, uint Stat)[] LifeRecoupByType =
    [
        (DamageType.Physical, Stat.PhysicalDamageTakenRecoupedAsLifePct),
        (DamageType.Fire, Stat.FireDamageTakenGoesToLifeOver4SecondsPct),
        (DamageType.Cold, Stat.ColdDamageTakenGoesToLifeOver4SecondsPct),
        (DamageType.Lightning, Stat.LightningDamageTakenGoesToLifeOver4SecondsPct),
        (DamageType.Chaos, Stat.ChaosDamageTakenGoesToLifeOver4SecondsPct),
    ];

    /// <summary>The Life a hit's taken damage recoups: the general percentage of all of it plus the per-type ones,
    /// raised by the Life recovery rate; cannot_recover_life stops it.</summary>
    public static double LifeRecoupOf(Func<uint, int> get, DamagePacket taken) =>
        LifeRecovery.NonLeechBlocked(get) ? 0 : UnscaledLifeRecoup(get, taken, 0) * RecoupRate(get, shield: false) * RecoupRecoveryFactor(get);

    static double UnscaledLifeRecoup(Func<uint, int> get, DamagePacket taken, long additionalPct)
    {
        double life = taken.MinTotal * ((long)get(Stat.DamageTakenGoesToLifeOver4SecondsPct)
            + get(Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct) + additionalPct);
        foreach (var (type, stat) in LifeRecoupByType) life += taken[type].Min * get(stat);
        return life / 100;
    }

    static double UnscaledShieldRecoup(Func<uint, int> get, DamagePacket taken, bool suppressed)
    {
        double shield = taken.MinTotal * (long)get(Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct);
        double elemental = taken[DamageType.Fire].Min + taken[DamageType.Cold].Min + taken[DamageType.Lightning].Min;
        if (elemental > 0)
        {
            long elementalPct = get(Stat.ElementalDamagePctRecoupedAsEs);
            int absorption = get(Stat.CurrentAbsorptionCharges);
            if (absorption > 0)
            {
                int perCharge = get(Stat.ElementalDamageTakenGoesToEnergyShieldOver4SecondsPctPerAbsorptionCharge);
                if (perCharge <= 0)
                    perCharge = PanelStatDefaults.Default(Stat.ElementalDamageTakenGoesToEnergyShieldOver4SecondsPctPerAbsorptionCharge);
                elementalPct += (long)absorption * perCharge;
            }
            shield += elemental * elementalPct;
        }
        if (suppressed)
            shield += taken.MinTotal * (long)get(Stat.SuppressedSpellDamageTakenPctRecoupedAsEs);
        return shield / 100;
    }

    /// <summary>The Energy Shield a hit's taken damage recoups natively (triple-pool recoup, elemental ES recoup,
    /// Absorption Charges, and suppressed spell ES recoup), raised by Energy Shield recovery rate.</summary>
    public static double EnergyShieldRecoupOf(Func<uint, int> get, DamagePacket taken, bool suppressed = false) =>
        ShieldRecoupBlocked(get) ? 0 : UnscaledShieldRecoup(get, taken, suppressed) * RecoupRate(get, shield: true) * RecoupRecoveryFactor(get);

    // Reconstructed Essence: "50% less recovery from Recoup". Applies only to Recoup, not timed non-recoup recoveries.
    static double RecoupRecoveryFactor(Func<uint, int> get) =>
        get(Stat.KeystoneAbyssHypnotic) != 0 ? .5 : 1;

    static double RecoupRate(Func<uint, int> get, bool shield) => Math.Max(0,
        1 + get(shield ? Stat.EnergyShieldRecoveryRatePlusPct : Stat.LifeRecoveryRatePlusPct) / 100d);

    static bool ShieldRecoupBlocked(Func<uint, int> get) =>
        get(Stat.CannotRecoverEnergyShield) != 0 || get(Stat.NoEnergyShieldRecovery) != 0;

    static void AddShieldRecoupLocked(Player player, Func<uint, int> get, double now, double amount)
    {
        if (amount <= 0 || ShieldRecoupBlocked(get)) return;
        ShieldRecoup.GetValue(player, static _ => new()).Add(now, amount * RecoupRate(get, shield: true) * RecoupRecoveryFactor(get), ShieldRecoupSeconds(get));
    }

    static void AddLifeRecoupLocked(Player player, Func<uint, int> get, double now, double amount, double mirrorAmount = -1)
    {
        if (amount <= 0) return;
        bool reconstructed = get(Stat.KeystoneAbyssHypnotic) != 0;
        double recoupFactor = reconstructed ? .5 : 1;
        bool shieldInstead = get(Stat.LifeRecoupAppliesToEnergyShieldInstead) != 0;
        double mirrored = mirrorAmount >= 0 ? mirrorAmount : amount;
        if (shieldInstead)
        {
            if (!ShieldRecoupBlocked(get))
                ShieldRecoup.GetValue(player, static _ => new()).Add(now, amount * RecoupRate(get, shield: true) * recoupFactor, LifeRecoupSeconds(get));
        }
        else
        {
            if (!LifeRecovery.NonLeechBlocked(get))
                player.LifeRecoup.Add(now, amount * RecoupRate(get, shield: false) * recoupFactor, LifeRecoupSeconds(get));
            if (get(Stat.LifeRecoupAlsoAppliesToEnergyShield) != 0)
                AddShieldRecoupLocked(player, get, now, mirrored);
        }
        // Reconstructed Essence: "Life Recoup also recovers Mana" (client 0x14253e270 reads life recoup regardless of ES redirect;
        // excludes triple-pool recoup already handled natively).
        if (reconstructed && mirrored > 0 && get(Stat.NoManaRecovery) == 0 && !NonStatManaRecoveryBlocked(player, now))
        {
            var resources = ResourceEffectsOf(player);
            if (ResourceEffectsCurrent(player, resources))
                resources.Mana.RecoverOver(now, (decimal)mirrored, LifeRecoupSeconds(get), ManaRecoupRate(get) * recoupFactor);
        }
    }

    // Armour and Energy Shield Mastery: "Recover 5% of Energy Shield over 1 second when you take Physical Damage from
    // an Enemy Hit". Each such hit runs its own second next to the recoups, at the Energy Shield recovery rate.
    static void RecoverShieldOnPhysicalHitLocked(Player player, Func<uint, int> get, double now)
    {
        int pct = get(Stat.RecoverPctEnergyShieldOver1SecondWhenYouTakePhysicalDamageFromEnemyHits);
        if (pct <= 0 || player.EnergyShield.Maximum == 0 || ShieldRecoupBlocked(get)) return;
        double shieldBase = player.EnergyShield.Maximum * (pct / 100d);
        if (Quantities.HasOverrides)
            shieldBase = Math.Max(0, Quantities.OfDouble("wave12_phys_hit_es_recovery", shieldBase, PhysHitEsInputs,
                [player.EnergyShield.Maximum, pct], LeagueFor(player)));
        ShieldRecoup.GetValue(player, static _ => new())
            .Add(now, shieldBase * RecoupRate(get, shield: true), 1);
    }

    static void AdvanceShieldRecoupLocked(Player player, double now, Func<uint, int> get, double mapRecovery, uint esCeiling)
    {
        using var recoverySource = RecoverySourceScope.Enter("recoup");
        if (!ShieldRecoup.TryGetValue(player, out var recovery)) return;
        double amount = recovery.Take(now);
        if (amount > 0 && !ShieldRecoupBlocked(get))
            player.EnergyShield.Gain(amount * mapRecovery
                * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap), esCeiling);
    }

    public static double LifeRecoupSeconds(Func<uint, int> get) =>
        get(Stat.RecoupEffectsApplyOver3SecondsInstead) != 0
            || get(Stat.RecoupLifeEffectsApplyOver3SecondsInstead) != 0 ? 3 : 4;

    /// <summary>The Energy Shield recoup window: 4 seconds, shortened to 3 by "Recoup Effects instead occur over 3 seconds".</summary>
    public static double ShieldRecoupSeconds(Func<uint, int> get) =>
        get(Stat.RecoupEffectsApplyOver3SecondsInstead) != 0 ? 3 : 4;

    /// <summary>The Mana recoup rate multiplier (<c>mana_recovery_rate_+%</c>), matching Life and Energy Shield recoup.</summary>
    public static double ManaRecoupRate(Func<uint, int> get) => Math.Max(0, 1 + get(Stat.ManaRecoveryRatePlusPct) / 100d);

    /// <summary>The Mana recoup window. "Recoup Effects instead occur over 3 seconds" covers every kind of recoup; the
    /// stat has a Life-only form, which does not shorten this.</summary>
    public static double ManaRecoupSeconds(Func<uint, int> get) =>
        get(Stat.RecoupEffectsApplyOver3SecondsInstead) != 0 ? 3 : ManaRecoupState.RecoupSeconds;

    // A hit the player took (after block, mitigation and Fortification), in the area's frame: its recoup starts.
    public static void RecoupHitLocked(Player player, DamagePacket taken, double now,
        IReadOnlyDictionary<uint, int> stats, bool suppressed = false, bool critical = false)
    {
        if (player.Immune || player.PlayerLife == 0 || taken.IsZero) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int whileFrozen = Get(Stat.DamageTakenWhileFrozenRecoupedAsLifePct);
        if (whileFrozen != 0 && player.ElementalAilments.FreezeStatusUntil(now) <= now) whileFrozen = 0;
        // Leech Mastery: "25% of Damage taken Recouped as Life if Leech was removed by Filling Unreserved Life Recently".
        int afterLeechFilled = Get(Stat.DamageRecoupedAsLifePctIfLeechRemovedByFillingRecently);
        if (afterLeechFilled != 0)
        {
            double removedAt = LeechOf(player).LifeRemovedByFillingAt;
            if (!(now >= removedAt && now - removedAt <= RecentEvents.WindowSeconds))
                afterLeechFilled = 0;
        }
        int fromCritical = critical ? Get(Stat.DamageTakenFromCriticalsRecoupedAsLifePct) : 0;
        double lifeAmount = UnscaledLifeRecoup(Get, taken, (long)whileFrozen + afterLeechFilled + fromCritical);
        // Triple-pool recoup already contributes natively to Energy Shield below, so avoid mirroring it a second time.
        double tripleShare = taken.MinTotal * (long)Get(Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct) / 100d;
        AddLifeRecoupLocked(player, Get, now, lifeAmount, Math.Max(0, lifeAmount - tripleShare));
        AddShieldRecoupLocked(player, Get, now, UnscaledShieldRecoup(Get, taken, suppressed));
    }

    static void RecoupTotemHitLocked(Player owner, uint taken, double now, IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (taken == 0 || owner.PlayerLife == 0 || owner.LeavingArea) return;
        stats ??= PlayerStatValues(owner);
        int Get(uint key) => stats.GetValueOrDefault(key);
        int percent = Get(Stat.RecoupPctOfDamageTakenByYourTotemsAsLife);
        AddLifeRecoupLocked(owner, Get, now, taken * (double)percent / 100);
    }
}
