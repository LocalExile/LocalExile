

/// <summary>Owner-local leech state. All callers hold the owner's combat lock and use its pausable game clock.</summary>
public sealed class LeechSession(UtilityFlasks.Effects? manaRestrictions)
{
    public LeechSession() : this(null) { }

    static readonly string[] ClawsCommonInputs = ["pct_instant", "claws", "per_claw_instant"],
        InstantFractionInputs = ["common_instant", "pool_extra"],
        SpeedInputs = ["speed_inc"];

    public LeechRecoveryState Life { get; } = new();
    public LeechRecoveryState Mana { get; } = new(manaRestrictions);
    public LeechRecoveryState EnergyShield { get; } = new();
    LeechLimits.Snapshot? limits;
    bool keepLife, keepEnergyShield, keepAttackEnergyShield;
    bool convertLifeToEnergyShield;
    bool immortalAmbition, fullLife, fullShield;
    bool lifeRecoveryRedirected;
    double routedAt, pendingLifeRecovery, pendingShieldRecovery;
    public bool ConvertsLifeToEnergyShield => convertLifeToEnergyShield;
    /// <summary>No leech instance, carry or redirect is held: a hit with no leech sources is a no-op.</summary>
    internal bool IsIdle => Count == 0 && LifeInstantCarry == 0 && ManaInstantCarry == 0
        && pendingLifeRecovery == 0 && pendingShieldRecovery == 0 && !lifeRecoveryRedirected;
    double lifeInstant, manaInstant, shieldInstant, convertedLifeInstant;
    bool lifeInstantReplaced, manaInstantReplaced, shieldInstantReplaced;
    bool instantOnCritical;
    // Vaal Pact: "Life Leech from Melee Damage is Instant" — the life instant fraction a melee hit uses instead.
    double meleeLifeInstant;
    bool recoverLife = true, recoverEnergyShield = true, recoverMana = true;
    public bool RecoversLife => recoverLife;
    public bool RecoversEnergyShield => recoverEnergyShield;
    // Vaal Pact's "Cannot Recover Life other than from Leech": life gain on hit is not leech, so the keystone blocks it
    // while leech itself keeps recovering. Regeneration and the other non-leech sources are gated where they commit.
    bool vaalPact;
    public bool LifeGainOnHitBlocked => vaalPact;
    public bool InstantLifeChanged, InstantManaChanged;
    public double LifeInstantCarry, ManaInstantCarry;
    // What a kill recovers (RecoverOnKill), from the same stat snapshot as this configuration.
    public KillRecovery OnKill { get; set; }
    internal int LifeLeechReflectionPercent { get; private set; }
    public int LifeOnIgnite { get; private set; }
    /// <summary>When running Life leech was last removed because Life became full (Leech Mastery's "Leech was removed
    /// by Filling Unreserved Life").</summary>
    public double LifeRemovedByFillingAt { get; private set; } = double.NegativeInfinity;
    internal Action<double, int, int>? LifeRemovedByFilling;
    int adrenalineOnFill, onslaughtOnFill;

    /// <summary>Leeching of a resource started or stopped (the stats that read it follow).</summary>
    public Action? Changed;
    /// <summary>An instance was granted or removed, or the rates were configured (the orbs' leech buffs follow).</summary>
    public Action? DisplayChanged;

    int Count => Life.Count + Mana.Count + EnergyShield.Count;

    internal void SetLifeRecoveryRedirected(double now, bool redirected)
    {
        if (redirected == lifeRecoveryRedirected) return;
        SettleRedirectedLife(now);
        if (!immortalAmbition && fullLife && redirected) Life.TakeRecovery(now);
        lifeRecoveryRedirected = redirected;
        DisplayChanged?.Invoke();
    }

    // Reports a start or stop, and a granted or removed instance, against the state before a change.
    void Report(double now, (bool, bool, bool) before, int count, bool displayChanged = false)
    {
        if (Active(now) != before) Changed?.Invoke();
        if (displayChanged || Count != count) DisplayChanged?.Invoke();
    }

    /// <summary>When the next instance ends; null without one.</summary>
    public double? NextExpiry(double now)
    {
        SettleRedirectedLife(now);
        double next = double.PositiveInfinity;
        foreach (var state in new[] { Life, Mana, EnergyShield })
            if (state.NextExpiry(now) is double expires) next = Math.Min(next, expires);
        return double.IsFinite(next) ? next : null;
    }

    /// <summary>When the leech of a resource next stops on its own; null while none leeches.</summary>
    public double? NextChangeAt(double now)
    {
        SettleRedirectedLife(now);
        double next = double.PositiveInfinity;
        foreach (var state in new[] { Life, Mana, EnergyShield })
            if (state.Until(now) is double until) next = Math.Min(next, until);
        return double.IsFinite(next) ? next : null;
    }

    public void Configure(double now, LeechLimits.Snapshot value, Func<uint, int> get,
        Func<uint, int?>? replacements = null, int equippedClaws = 0) =>
        Configure(now, value, get, replacements, equippedClaws, null);

    internal void Configure(double now, LeechLimits.Snapshot value, Func<uint, int> get,
        Func<uint, int?>? replacements, int equippedClaws, double? lifeMaximumPerSecondOverride)
    {
        var before = Active(now);
        int count = Count;
        ConfigureCore(now, value, get, replacements, equippedClaws, lifeMaximumPerSecondOverride);
        Report(now, before, count);
        DisplayChanged?.Invoke();
    }

    void ConfigureCore(double now, LeechLimits.Snapshot value, Func<uint, int> get,
        Func<uint, int?>? replacements, int equippedClaws, double? lifeMaximumPerSecondOverride)
    {
        int? replacement(uint key) => replacements?.Invoke(key);
        limits = value;
        convertLifeToEnergyShield = replacement(Stat.VirtualLeechEnergyShieldInsteadOfLife) is int converted
            ? converted != 0 : get(Stat.KeystoneGhostReaver) != 0 || get(Stat.LeechEnergyShieldInsteadOfLife) != 0;
        bool redirect = replacement(Stat.VirtualLifeLeechAppliesToEnergyShieldOnFullLife) is int route
            ? route != 0 : get(Stat.KeystoneSoulTether) != 0 || get(Stat.LifeLeechAppliesToEnergyShieldOnFullLife) != 0
                || get(Stat.VirtualLifeLeechAppliesToEnergyShieldOnFullLife) != 0;
        if (redirect && !immortalAmbition)
        {
            if (fullLife && !lifeRecoveryRedirected) Life.TakeRecovery(now);
            routedAt = now;
        }
        // Active(now) settled the old route. Previously earned ES still belongs to the next payout.
        immortalAmbition = redirect;
        keepLife = immortalAmbition || (replacement(Stat.VirtualLifeLeechDoesNotStopAtFullLife) is int lifeOverleech
            ? lifeOverleech != 0 : get(Stat.LifeLeechDoesNotStopAtFullLife) != 0
                || get(Stat.VirtualLifeLeechDoesNotStopAtFullLife) != 0);
        keepEnergyShield = get(Stat.EnergyShieldLeechDoesNotStopOnFullEnergyShield) != 0;
        keepAttackEnergyShield = get(Stat.EnergyShieldLeechFromAttacksDoesNotStopOnFullEnergyShield) != 0;
        recoverLife = get(Stat.CannotRecoverLife) == 0;
        adrenalineOnFill = get(Stat.ChanceToGainAdrenalineFor2SecondsOnLeechRemovedByFillingUnreservedLifePct);
        onslaughtOnFill = get(Stat.ChanceToGainOnslaughtFor4SecondsOnLeechRemovedByFillingUnreservedLifePct);
        recoverEnergyShield = get(Stat.CannotRecoverEnergyShield) == 0 && get(Stat.NoEnergyShieldRecovery) == 0;
        recoverMana = get(Stat.CannotLeechOrRegenerateMana) == 0 && get(Stat.NoManaRecovery) == 0;
        vaalPact = get(Stat.KeystoneVaalPact) != 0;
        LifeLeechReflectionPercent = get(Stat.LifeLeechAppliesToEnemiesPct);
        LifeOnIgnite = recoverLife && !vaalPact ? get(Stat.RecoverXLifeOnEnemyIgnited) : 0;
        equippedClaws = Math.Clamp(equippedClaws, 0, 2);
        bool allInstant = get(Stat.LeechIsInstant) != 0;
        instantOnCritical = get(Stat.BaseLeechIsInstantOnCritical) != 0 || get(Stat.LifeAndManaLeechIsInstantOnCritical) != 0;
        bool hasOverrides = Quantities.HasOverrides;
        double commonInstant;
        if (allInstant) commonInstant = 100;
        else
        {
            int pctInstant = get(Stat.LeechPctIsInstant);
            int perClawInstant = equippedClaws > 0 || hasOverrides ? get(Stat.LeechPctIsInstantWhileWieldingClaw) : 0;
            commonInstant = (double)pctInstant + (equippedClaws > 0 ? perClawInstant : 0);
            if (hasOverrides)
                commonInstant = Quantities.OfDouble("leech_claws_common_instant", commonInstant, ClawsCommonInputs, [pctInstant, equippedClaws, perClawInstant]);
        }
        var lifeReplacement = replacement(Stat.VirtualLifeLeechPctIsInstant);
        var manaReplacement = replacement(Stat.VirtualManaLeechPctIsInstant);
        var shieldReplacement = replacement(Stat.VirtualEnergyShieldLeechPctIsInstant);
        lifeInstantReplaced = lifeReplacement.HasValue;
        manaInstantReplaced = manaReplacement.HasValue;
        shieldInstantReplaced = shieldReplacement.HasValue;
        bool lifeIsInstant = allInstant || get(Stat.BaseLifeLeechIsInstant) != 0 || get(Stat.LifeLeechIsInstant) != 0;
        if (lifeIsInstant) lifeInstant = 100;
        else if (lifeReplacement is int lr) lifeInstant = Math.Clamp(lr, 0, 100);
        else
        {
            double lifePoolExtra = (double)get(Stat.LifeLeechPctIsInstant)
                + (equippedClaws > 0 ? (double)equippedClaws * get(Stat.LifeLeechPctIsInstantPerEquippedClaw) : 0);
            lifeInstant = Math.Clamp(commonInstant + lifePoolExtra, 0, 100);
            if (hasOverrides)
                lifeInstant = Math.Clamp(Quantities.OfDouble("leech_instant_fraction", lifeInstant, InstantFractionInputs, [commonInstant, lifePoolExtra]), 0, 100);
        }
        // Vaal Pact: "Life Leech from Melee Damage is Instant". A melee hit's life leech is fully instant; a non-melee
        // hit keeps the ordinary fraction. Ghost Reaver's life-to-ES conversion keeps its own (no interaction).
        meleeLifeInstant = get(Stat.KeystoneVaalPact) != 0 || get(Stat.MeleeDamageLifeLeechIsInstant) != 0
            ? 100 : lifeInstant;
        bool manaIsInstant = allInstant || get(Stat.ManaLeechIsInstant) != 0;
        if (manaIsInstant) manaInstant = 100;
        else if (manaReplacement is int mr) manaInstant = Math.Clamp(mr, 0, 100);
        else
        {
            manaInstant = Math.Clamp(commonInstant, 0, 100);
            if (hasOverrides)
                manaInstant = Math.Clamp(Quantities.OfDouble("leech_instant_fraction", manaInstant, InstantFractionInputs, [commonInstant, 0]), 0, 100);
        }
        if (shieldReplacement is int sr) shieldInstant = Math.Clamp(sr, 0, 100);
        else
        {
            shieldInstant = Math.Clamp(commonInstant, 0, 100);
            if (!allInstant && hasOverrides)
                shieldInstant = Math.Clamp(Quantities.OfDouble("leech_instant_fraction", shieldInstant, InstantFractionInputs, [commonInstant, 0]), 0, 100);
        }
        // GGG 3.22.1d explicitly preserves Life-instant sources through Ghost Reaver. Keep that source scope:
        // native ES grants do not inherit a Life-only bonus.
        convertedLifeInstant = lifeInstant;
        foreach (var resource in value.Resources)
        {
            var state = State(resource.Pool);
            double speed = (double)get(Stat.Of($"{resource.Pool}_leech_speed_+%")) + get(Stat.LifeManaEsLeechSpeedPlusPct);
            double total = Math.Max(0, 1 + speed / 100);
            if (hasOverrides)
                total = Math.Max(0, Quantities.OfDouble("leech_speed_multiplier", total, SpeedInputs, [speed]));
            // Both raw flags describe the same boolean doubling; two copies do not quadruple recovery.
            if (resource.Pool == "life" && (get(Stat.LifeLeechSpeedIsDoubled) != 0
                || get(Stat.TotalRecoveryPerMinuteFromLifeLeechIsDoubled) != 0)) total *= 2;
            double recovery = Math.Max(0, 1 + get(Stat.Of($"{resource.Pool}_recovery_rate_+%")) / 100.0);
            if (resource.Pool is "life" or "energy_shield") recovery *= PanelStats.MapRecoveryMultiplier(get);
            recovery *= PanelStats.FinalRecoverySpeedMultiplier(get, resource.Pool switch
            {
                "life" => Stat.LifeRecoverySpeedPlusPctFinalFromMap,
                "mana" => Stat.ManaRecoverySpeedPlusPctFinalFromMap,
                _ => Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap,
            });
            if (resource.Pool == "life" && (!recoverLife || get(Stat.KeystoneStrengthOfBlood) != 0)
                || resource.Pool == "energy_shield" && !recoverEnergyShield) recovery = 0;
            double maxPerSecond = resource.Pool == "life" && lifeMaximumPerSecondOverride is double capOverride
                ? capOverride : resource.MaximumPerSecond;
            state.Configure(now, new(total, maxPerSecond, recovery));
            if (resource.CannotLeech) state.Clear(now);
        }
    }

    /// <summary>Strength of Blood uses the maximum leech rate while a Life Leech instance is active.</summary>
    public int StrengthOfBloodReduction(double now)
    {
        if (limits is null || !Life.Active(now)) return 0;
        // 3% per second is 18,000 permyriad per minute in the native leech-limit units.
        return (int)Math.Clamp(2 * decimal.Truncate(limits.Resources[0].RatePermyriadPerMinute / 18_000), 0, int.MaxValue);
    }

    internal (double Life, double Mana, double EnergyShield) OwnedLeech(double now,
        (double Life, double Mana, double EnergyShield) amounts, bool lifeFull, bool manaFull, bool shieldFull,
        int increasedPerSecond) =>
        ApplyHit(now, amounts, lifeFull, manaFull, shieldFull, attack: false, melee: false, weaponLifeInstant: false,
            weaponInstantPercent: 0, weaponManaInstant: false, critical: false, increasedPerSecond);

    public (double Life, double Mana, double EnergyShield) Hit(double now,
        (double Life, double Mana, double EnergyShield) amounts, bool lifeFull, bool manaFull, bool shieldFull,
        bool attack = false, bool melee = false) =>
        HitWithWeapon(now, amounts, lifeFull, manaFull, shieldFull, attack, melee, false, 0);

    internal (double Life, double Mana, double EnergyShield) HitWithWeapon(double now,
        (double Life, double Mana, double EnergyShield) amounts, bool lifeFull, bool manaFull, bool shieldFull,
        bool attack, bool melee, bool weaponLifeInstant, double weaponInstantPercent,
        bool weaponManaInstant = false, bool critical = false) =>
        ApplyHit(now, amounts, lifeFull, manaFull, shieldFull, attack, melee, weaponLifeInstant,
            weaponInstantPercent, weaponManaInstant, critical, increasedPerSecond: 0);

    (double Life, double Mana, double EnergyShield) ApplyHit(double now,
        (double Life, double Mana, double EnergyShield) amounts, bool lifeFull, bool manaFull, bool shieldFull,
        bool attack, bool melee, bool weaponLifeInstant, double weaponInstantPercent,
        bool weaponManaInstant, bool critical, int increasedPerSecond)
    {
        var before = Active(now);
        int count = Count;
        bool routeChanged = immortalAmbition && (fullLife != lifeFull || fullShield != shieldFull) && Life.Count > 0;
        bool instantCrit = critical && instantOnCritical;
        var instant = HitCore(now, amounts, lifeFull, manaFull, shieldFull, attack, melee,
            weaponLifeInstant || instantCrit, weaponInstantPercent, weaponManaInstant || instantCrit, increasedPerSecond);
        Report(now, before, count, routeChanged);
        return instant;
    }

    internal (double Instant, double Rate, double Seconds) LifeLeechReflection(double amount, bool lifeFull, bool melee,
        bool weaponLifeInstant, double weaponInstantPercent, bool critical = false)
    {
        if (limits is null || convertLifeToEnergyShield) return default;
        var life = limits.Resources[0];
        if (life.CannotLeech || life.MaximumPool == 0) return default;
        if (lifeFull && !keepLife && !lifeRecoveryRedirected) return default;
        if (!recoverLife && !lifeRecoveryRedirected) return default;
        amount = Math.Min(amount, life.MaximumPerInstance);
        if (!(amount > 0)) return default;
        double fraction = LifeInstantFraction(melee ? meleeLifeInstant : lifeInstant,
            weaponLifeInstant || critical && instantOnCritical, weaponInstantPercent);
        double rawInstant = amount * Math.Clamp(fraction, 0, 100) / 100;
        double instant = !lifeFull || lifeRecoveryRedirected ? rawInstant : 0;
        double rate = life.MaximumPool * .02;
        return (instant, rate, (amount - rawInstant) / rate);
    }

    double LifeInstantFraction(double baseline, bool weaponLifeInstant, double weaponInstantPercent) =>
        lifeInstantReplaced ? baseline : weaponLifeInstant ? 100 : baseline + weaponInstantPercent;

    (double Life, double Mana, double EnergyShield) HitCore(double now,
        (double Life, double Mana, double EnergyShield) amounts, bool lifeFull, bool manaFull, bool shieldFull,
        bool attack, bool melee, bool weaponLifeInstant, double weaponInstantPercent, bool weaponManaInstant, int increasedPerSecond)
    {
        if (limits is null) return default;
        ClearFullCore(now, lifeFull, manaFull, shieldFull);
        double Grant(int index, double amount, bool full, bool keep, double instant, bool recover)
        {
            var resource = limits.Resources[index];
            if (resource.CannotLeech || full && !keep) return 0;
            double value = State(resource.Pool).Grant(now, amount, resource.MaximumPool, resource.MaximumPerInstance,
                instant, attack, increasedPerSecond);
            return recover && (!full || index == 0 && lifeRecoveryRedirected) ? value : 0;
        }
        // Life and ES source categories create independent ES instances under Ghost Reaver, each with its own cap
        // and duration. They share the ES recovery rate/cap, retaining the Life source's instant fraction.
        bool keepShield = keepEnergyShield || attack && keepAttackEnergyShield;
        double LifeFraction(double baseline) => LifeInstantFraction(baseline, weaponLifeInstant, weaponInstantPercent);
        double convertedShield = convertLifeToEnergyShield && !limits.Resources[0].CannotLeech
            ? Grant(2, amounts.Life, shieldFull, keepShield, LifeFraction(convertedLifeInstant), recoverEnergyShield) : 0;
        return (convertLifeToEnergyShield ? 0 : Grant(0, amounts.Life, lifeFull, keepLife || lifeRecoveryRedirected,
                LifeFraction(melee ? meleeLifeInstant : lifeInstant), recoverLife),
            Grant(1, amounts.Mana, manaFull, false,
                manaInstantReplaced ? manaInstant : weaponManaInstant ? 100 : manaInstant + weaponInstantPercent, recoverMana),
            convertedShield + Grant(2, amounts.EnergyShield, shieldFull, keepShield,
                shieldInstant + (shieldInstantReplaced ? 0 : weaponInstantPercent), recoverEnergyShield));
    }

    public void ClearFull(double now, bool life, bool mana, bool shield)
    {
        var before = Active(now);
        int count = Count;
        bool routeChanged = immortalAmbition && (fullLife != life || fullShield != shield) && Life.Count > 0;
        ClearFullCore(now, life, mana, shield);
        Report(now, before, count, routeChanged);
    }

    void ClearFullCore(double now, bool life, bool mana, bool shield)
    {
        // Full Life, not Low Life: Petrified Blood ignores leech recovery above Low Life without removing the
        // instance, so it keeps its full-pool cap and can resume when Life drops.
        // Keep the instances, not recovery earned while the destination was full.
        // SettleRedirectedLife has already credited any eligible Life interval to ES.
        if (fullLife && !life && !lifeRecoveryRedirected) Life.TakeRecovery(now);
        if (fullShield && !shield) EnergyShield.TakeRecovery(now);
        fullLife = life; fullShield = shield;
        if (life)
        {
            LifeInstantCarry = 0;
            if (!lifeRecoveryRedirected) pendingLifeRecovery = 0;
        }
        if (shield) pendingShieldRecovery = 0;
        if (mana) ManaInstantCarry = 0;
        if (life && !keepLife && !lifeRecoveryRedirected)
        {
            bool removed = Life.Active(now);
            Life.Clear(now);
            if (removed)
            {
                LifeRemovedByFillingAt = now;
                // The gain can itself trim leech. Clear the instances before dispatching it.
                if (adrenalineOnFill > 0 || onslaughtOnFill > 0)
                    LifeRemovedByFilling?.Invoke(now, adrenalineOnFill, onslaughtOnFill);
            }
        }
        if (mana) Mana.Clear(now);
        if (shield && !keepEnergyShield)
        {
            if (keepAttackEnergyShield) EnergyShield.ClearNonAttack(now);
            else EnergyShield.Clear(now);
        }
    }

    double RedirectedRate(double at)
    {
        double freeRate = Math.Max(0, EnergyShield.MaximumPerSecond - EnergyShield.OfferedPerSecond(at));
        return Math.Min(freeRate, Life.OfferedPerSecond(at)) * EnergyShield.RecoveryMultiplier;
    }

    // Accrue to each expiry so the additional ES recovery shares the remaining native ES cap at every interval.
    // Instances retain the original Life grant's duration and base rate when the destination pool changes.
    void SettleRedirectedLife(double now)
    {
        if (!immortalAmbition || now <= routedAt) return;
        if (fullLife && !fullShield && !lifeRecoveryRedirected)
        {
            while (routedAt < now)
            {
                double end = Math.Min(now, Math.Min(Life.NextExpiry(routedAt) ?? now, EnergyShield.NextExpiry(routedAt) ?? now));
                pendingShieldRecovery += (end - routedAt) * RedirectedRate(routedAt);
                routedAt = end;
            }
        }
        double life = Life.TakeRecovery(now);
        if (!fullLife || lifeRecoveryRedirected) pendingLifeRecovery += life;
        routedAt = now;
    }

    public (double Life, double Mana, double EnergyShield) TakeRecovery(double now)
    {
        SettleRedirectedLife(now);
        double life = Life.TakeRecovery(now) + pendingLifeRecovery;
        double mana = Mana.TakeRecovery(now);
        double shield = EnergyShield.TakeRecovery(now) + pendingShieldRecovery;
        pendingLifeRecovery = pendingShieldRecovery = 0;
        return (recoverLife ? life : 0, recoverMana ? mana : 0, recoverEnergyShield ? shield : 0);
    }

    public (LeechRecoveryState.DisplayState Life, LeechRecoveryState.DisplayState Mana,
        LeechRecoveryState.DisplayState EnergyShield) Display(double now)
    {
        SettleRedirectedLife(now);
        var life = Life.Display(now);
        var shield = EnergyShield.Display(now);
        if (immortalAmbition && fullLife && !lifeRecoveryRedirected)
        {
            double bonus = fullShield ? 0 : RedirectedRate(now) * 60;
            if (bonus > 0)
                shield = new((int)Math.Min(int.MaxValue, Math.Floor(shield.PerMinute + bonus + 1e-9)), Math.Max(shield.Expiry, life.Expiry));
            life = new(0, now);
        }
        return (lifeRecoveryRedirected ? new(0, now) : life, Mana.Display(now), shield);
    }

    // Reading conditions expires instances without consuming the recovery accumulated for the resource writer.
    public (bool Life, bool Mana, bool EnergyShield) Active(double now)
    {
        SettleRedirectedLife(now);
        bool life = Life.Active(now);
        return (life, Mana.Active(now), EnergyShield.Active(now)
            || immortalAmbition && fullLife && !fullShield && !lifeRecoveryRedirected && life);
    }

    public void Clear(double now)
    {
        var before = Active(now);
        int count = Count;
        Life.Clear(now); Mana.Clear(now); EnergyShield.Clear(now);
        Report(now, before, count);
        LifeInstantCarry = ManaInstantCarry = 0;
        pendingLifeRecovery = pendingShieldRecovery = 0;
        fullLife = fullShield = false;
        routedAt = now;
        InstantLifeChanged = InstantManaChanged = false;
        LifeRemovedByFillingAt = double.NegativeInfinity;
    }

    LeechRecoveryState State(string pool) => pool == "life" ? Life : pool == "mana" ? Mana : EnergyShield;
}
