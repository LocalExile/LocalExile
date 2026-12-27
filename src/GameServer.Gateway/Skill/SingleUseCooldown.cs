/// <summary>Generic recovery for ordinary stored uses. The native record retains BaseMilliseconds and
/// consumes base-time units at RecoveryRate; it must not receive a pre-divided cooldown.</summary>
public readonly record struct SingleUseCooldown(int BaseMilliseconds, int RecoveryPercent, int Uses = 1, int? SharedGroup = null)
{
    /// <summary>Path of Exile server tick duration (33 ms). Single-use cooldown durations round up to whole server ticks.</summary>
    public const double ServerTickSeconds = 0.033;

    static readonly string[] s_cooldownRecoveryRateInputs = ["recovery_percent"];
    static readonly string[] s_cooldownFinalRecoveryPctInputs = ["recovery_pct", "final_player", "final_own", "specific_player", "specific_own"];

    public double RecoveryRate
    {
        get
        {
            double code = Math.Max(0, 1 + RecoveryPercent / 100.0);
            return !Quantities.HasOverrides ? code
                : Quantities.OfDouble("cooldown_recovery_rate", code, s_cooldownRecoveryRateInputs, [RecoveryPercent]);
        }
    }

    /// <summary>Rounds a positive finite duration in seconds up to a whole multiple of <see cref="ServerTickSeconds"/>
    /// (e.g. 0.150 s -&gt; 0.165 s).</summary>
    public static double RoundUpToServerTick(double seconds)
    {
        if (seconds <= 0) return 0;
        if (!double.IsFinite(seconds)) return double.PositiveInfinity;
        return Math.Max(1, Math.Ceiling(seconds / ServerTickSeconds - 1e-9)) * ServerTickSeconds;
    }

    /// <summary>Effective duration in seconds for a cooldown of <paramref name="baseMilliseconds"/> at
    /// <paramref name="rate"/>. Single-use cooldowns (<paramref name="uses"/> == 1) round up to whole 33 ms server
    /// ticks; multi-use stored-charge cooldowns (<paramref name="uses"/> &gt; 1) are exempt per PoE rules.</summary>
    public static double EffectiveSeconds(int baseMilliseconds, double rate, int uses = 1)
    {
        if (baseMilliseconds <= 0) return 0;
        if (!(rate > 0)) return double.PositiveInfinity;
        double raw = baseMilliseconds / (1000.0 * rate);
        return uses == 1 ? RoundUpToServerTick(raw) : raw;
    }

    public double EffectiveSeconds() => EffectiveSeconds(BaseMilliseconds, RecoveryRate, Uses);

    public static SingleUseCooldown? ForSkill(SkillCatalog skills, StatCatalog catalog, int effect, int level,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own)
        => ForSkill(skills, catalog, effect, level, player, own, additionalMilliseconds: 0);

    public static SingleUseCooldown? ForSkill(SkillCatalog skills, StatCatalog catalog, int effect, int level,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own, int additionalMilliseconds)
        => ForSkill(skills, catalog, effect, level, player, own, additionalMilliseconds, minimumUses: 0, managesActivePause: false);

    public static SingleUseCooldown? ForSkill(SkillCatalog skills, StatCatalog catalog, int effect, int level,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own, int additionalMilliseconds, int minimumUses)
        => ForSkill(skills, catalog, effect, level, player, own, additionalMilliseconds, minimumUses, managesActivePause: false);

    public static SingleUseCooldown? ForSkill(SkillCatalog skills, StatCatalog catalog, int effect, int level,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own, int additionalMilliseconds,
        int minimumUses, bool managesActivePause)
    {
        int Get(IReadOnlyDictionary<uint, int> values, uint name) => name is var key ? values.GetValueOrDefault(key) : 0;
        int native = skills.CooldownMs(effect, level);
        int overrideMs = Get(own, Stat.SkillCooldownTimeOverrideMs) is > 0 and var ownOverride
            ? ownOverride
            : Get(player, Stat.SkillCooldownTimeOverrideMs);
        bool warcry = skills.IsWarcry(effect);
        // "Warcry Skills' Cooldown Time is 4 seconds" (the Reliquarian's Al Dhih) is the warcry-only form of the 4 s rule.
        int baseMs = overrideMs > 0
            ? overrideMs
            : (Get(own, Stat.SkillCooldownIs4Seconds) != 0 || Get(player, Stat.SkillCooldownIs4Seconds) != 0
                || warcry && (Get(own, Stat.WarcrySkillsCooldownIs4Seconds) != 0 || Get(player, Stat.WarcrySkillsCooldownIs4Seconds) != 0))
                ? 4000
                : native;
        int ms = ActorScale.Saturate((long)baseMs + additionalMilliseconds
            + Get(player, Stat.VirtualCooldownModifierMs) + Get(own, Stat.VirtualCooldownModifierMs));
        // Attack Mastery: "Stance Skills have +6 seconds to Cooldown".
        // Only that stat makes a stance skill castable here, so a stance without it keeps the old path.
        int stanceMs = skills.HasType(effect, "Stance")
            ? Get(player, Stat.StanceSwapCooldownModifierMs) + Get(own, Stat.StanceSwapCooldownModifierMs)
            : 0;
        if (stanceMs != 0) ms = ActorScale.Saturate((long)ms + stanceMs);
        long uses = Math.Max(skills.CooldownUses(effect, level), minimumUses);
        if (uses <= 0 && ms > 0) uses = 1;
        // The hidden "Trigger level X Summon Spirit of ..." skills (the Ancestral Spirit options and the Loyalty
        // tattoos) are neither spells, attacks nor warcries, but their shared cooldown is still a plain stored use.
        string? effectId = skills.EffectId(effect);
        bool castable = effectId == "Unhinge" || skills.IsSpell(effect) || skills.IsAttack(effect) || warcry
            || ms > 0 && stanceMs > 0
            || effectId?.StartsWith("TriggerSummonedAncestor", StringComparison.Ordinal) == true;
        if (ms <= 0 || uses <= 0 || !castable || skills.CooldownPausesWhileActive(effect) && !managesActivePause)
            return null;
        uses += (long)Get(player, Stat.BaseAddedCooldownCount) + Get(own, Stat.BaseAddedCooldownCount)
            + Get(player, Stat.VirtualAddedCooldownCount) + Get(own, Stat.VirtualAddedCooldownCount);
        if (effectId is "Dash" or "DashHardMode" or "DashArborix" or "DashRoyale")
            uses += (long)Get(player, Stat.QuickDodgeAddedCooldownCount) + Get(own, Stat.QuickDodgeAddedCooldownCount);
        if (effectId is "SupportBluntWeaponShockwave" or "TriggeredSupportVoidShockwave" or "GoreShockwave")
            uses += (long)Get(player, Stat.ShockwaveSupportAddedCooldownCount) + Get(own, Stat.ShockwaveSupportAddedCooldownCount);
        // Second Wind adds a stored use only to a non-instant skill. Its recovery penalty still affects instant skills.
        if (!skills.IsInstant(effect)) uses += Math.Max(0, Get(own, Stat.SupportAddedCooldownCountIfNotInstant));
        if (Get(own, Stat.SupportDoubleNumberOfCooldownUses) != 0 || Get(player, Stat.SupportDoubleNumberOfCooldownUses) != 0)
            uses *= 2;
        if (Get(own, Stat.SupportTripleNumberOfCooldownUses) != 0 || Get(player, Stat.SupportTripleNumberOfCooldownUses) != 0)
            uses *= 3;
        uses = Math.Clamp(uses, 1, 255);
        // The player's virtual total already includes its base input. Skill inputs are separate, including quality.
        long recovery = (long)Get(player, Stat.VirtualCooldownSpeedPlusPct)
            + Get(own, Stat.BaseCooldownSpeedPlusPct) + Get(own, Stat.VirtualCooldownSpeedPlusPct);
        // Warcry recovery is an increase for the Warcry type (PoB ModParser); the client adds it when is_warcry (0x142824b50).
        if (warcry)
            recovery += (long)Get(player, Stat.WarcryCooldownSpeedPlusPct) + Get(own, Stat.WarcryCooldownSpeedPlusPct);
        if (skills.IsMovement(effect))
            recovery += (long)Get(player, Stat.MovementSkillsCooldownSpeedPlusPct) + Get(own, Stat.MovementSkillsCooldownSpeedPlusPct);
        if (skills.HasType(effect, "Stance"))
            recovery += (long)Get(player, Stat.StanceSkillCooldownSpeedPlusPct) + Get(own, Stat.StanceSkillCooldownSpeedPlusPct);
        if (effectId is "GeneralsCry" or "GeneralsCryAltX" or "GeneralsCryAltY")
            recovery += (long)Get(player, Stat.GeneralsCryCooldownSpeedPlusPct) + Get(own, Stat.GeneralsCryCooldownSpeedPlusPct);
        if (effectId is { } id && id.StartsWith("Summon", StringComparison.Ordinal) && id.Contains("Golem", StringComparison.Ordinal))
            recovery += (long)Get(player, Stat.GolemSkillCooldownRecoveryPlusPct) + Get(own, Stat.GolemSkillCooldownRecoveryPlusPct);
        int preRecoveryPct = (int)Math.Clamp(recovery, -100, int.MaxValue - 100);
        int recoveryPercent = preRecoveryPct;
        int finalPlayer = Get(player, Stat.BaseCooldownSpeedPlusPctFinal);
        int finalOwn = Get(own, Stat.BaseCooldownSpeedPlusPctFinal);
        int specificPlayer = Get(player, Stat.ActiveSkillCooldownSpeedPlusPctFinalFromSkillSpecificStat);
        int specificOwn = Get(own, Stat.ActiveSkillCooldownSpeedPlusPctFinalFromSkillSpecificStat);
        if (finalPlayer != 0 || finalOwn != 0 || specificPlayer != 0 || specificOwn != 0)
        {
            double rate = Math.Max(0, 1 + preRecoveryPct / 100.0);
            if (finalPlayer != 0) rate *= Math.Max(0, 1 + finalPlayer / 100.0);
            if (finalOwn != 0) rate *= Math.Max(0, 1 + finalOwn / 100.0);
            if (specificPlayer != 0) rate *= Math.Max(0, 1 + specificPlayer / 100.0);
            if (specificOwn != 0) rate *= Math.Max(0, 1 + specificOwn / 100.0);
            recoveryPercent = (int)Math.Clamp(Math.Round((rate - 1) * 100), -100, int.MaxValue - 100);
        }
        if (Quantities.HasOverrides)
            recoveryPercent = (int)Math.Clamp(Quantities.OfDouble("cooldown_final_recovery_pct", recoveryPercent,
                s_cooldownFinalRecoveryPctInputs, [preRecoveryPct, finalPlayer, finalOwn, specificPlayer, specificOwn]),
                -100, int.MaxValue - 100);
        // Native construction adds 100 in a signed i32. Zero recovery stalls rather than reversing the clock.
        return new(ms, recoveryPercent, (int)uses);
    }
}

/// <summary>Elapsed game-time budget, used in the area's frame. Rate changes settle the old rate
/// first, preserving progress through equipment/stat refreshes and pause.</summary>
public sealed class SingleUseCooldownState(double at, double rate, double remainingBaseMilliseconds = 0,
    int totalBaseMilliseconds = 0)
{
    public double RemainingBaseMilliseconds { get; private set; } = remainingBaseMilliseconds;
    public int TotalBaseMilliseconds { get; private set; } = totalBaseMilliseconds;
    /// <summary>The entry does not recover: a guard's buff holds it at full and the bar publishes it with a zero rate
    /// (the official client's frozen entry, measured 2026-11-18). Held also stops the state's own clock, so the cooldown
    /// starts only when the buff ends (Resume).</summary>
    public bool Held { get; private set; }
    int? deferredUseVersion;
    public bool RecoveryFrozen => Held || deferredUseVersion.HasValue && SpentUses == 1;
    public double Rate { get; private set; } = rate;
    public int UseVersion { get; private set; }
    public ushort NativeSkillId { get; private set; }
    double? nativeRate;
    bool nativeAcknowledged, nativeDirty;
    long nativeRefreshFrame;
    double spentRate;
    int useRecoveryBonusPercent;
    bool reservationCompleted;
    double? sharedRateOverride;
    SingleUseCooldownState? sharedRateSource;
    List<SingleUseCooldownState>? sharedRateFollowers;
    bool notifyingFollowers;
    double tickPaddingBaseMilliseconds;
    double lastAt = at;
    public int Uses { get; private set; } = 1;
    public int SpentUses { get; private set; } = remainingBaseMilliseconds > 0 ? 1 : 0;
    public bool FullyRecovered => SpentUses == 0;

    static double SingleUseBudgetMilliseconds(double baseMilliseconds, double rate, int uses)
    {
        if (uses != 1 || !(baseMilliseconds > 0) || !(rate > 0) || !double.IsFinite(rate))
            return baseMilliseconds;
        return SingleUseCooldown.RoundUpToServerTick(baseMilliseconds / (1000.0 * rate)) * 1000.0 * rate;
    }

    void SetTickRoundedBudget(double baseMilliseconds, double rate)
    {
        double padded = SingleUseBudgetMilliseconds(baseMilliseconds, rate, Uses);
        tickPaddingBaseMilliseconds = Math.Max(0, padded - baseMilliseconds);
        RemainingBaseMilliseconds = padded;
    }

    void RebaseTickPaddingForRate(double nextRate)
    {
        if (FullyRecovered || Uses != 1 || !(TotalBaseMilliseconds > 0)) return;
        double unpaddedRemaining = Math.Max(0, RemainingBaseMilliseconds - tickPaddingBaseMilliseconds);
        double newPadding = Math.Max(0, SingleUseBudgetMilliseconds(TotalBaseMilliseconds, nextRate, Uses) - TotalBaseMilliseconds);
        tickPaddingBaseMilliseconds = newPadding;
        RemainingBaseMilliseconds = unpaddedRemaining + newPadding;
    }

    void ClearSharedRate()
    {
        if (sharedRateSource is { sharedRateFollowers: { } list })
            list.Remove(this);
        sharedRateSource = null;
        sharedRateOverride = null;
    }

    void DetachSharedRateFollowers()
    {
        if (sharedRateFollowers is not { Count: > 0 } followers) return;
        for (int i = followers.Count - 1; i >= 0; i--)
            followers[i].ClearSharedRate();
        followers.Clear();
    }

    void SyncSharedRate(double now, bool rebase)
    {
        if (FullyRecovered) { ClearSharedRate(); return; }
        if (sharedRateSource is not { } source) return;
        double next = source.Rate;
        sharedRateOverride = next;
        Refresh(now, next);
        if (!FullyRecovered && rebase)
            RebaseTickPaddingForRate(next);
        if (FullyRecovered) ClearSharedRate();
    }

    void NotifySharedRateFollowers(double now, bool rebase = false)
    {
        if (notifyingFollowers || sharedRateFollowers is not { Count: > 0 } followers) return;
        notifyingFollowers = true;
        try
        {
            for (int i = followers.Count - 1; i >= 0; i--)
                followers[i].SyncSharedRate(now, rebase);
        }
        finally { notifyingFollowers = false; }
    }

    // A capacity change never erases recharge debt (including when a support is removed then re-linked).
    public void Capacity(int uses)
    {
        int next = Math.Max(1, uses);
        if (next != Uses && !FullyRecovered) nativeDirty = true;
        Uses = next;
    }

    // Equipping a new member of a cooling group cannot grant a fresh pool. Keep the existing recovery fraction.
    public void InheritDebt(SingleUseCooldownState source, double now, SingleUseCooldown plan) =>
        InheritDebt(source, now, plan, useSourceRate: false);

    public void InheritDebt(SingleUseCooldownState source, double now, SingleUseCooldown plan, bool useSourceRate)
    {
        source.Refresh(now, source.Rate);
        if (source.FullyRecovered) return;
        ClearSharedRate();
        Capacity(plan.Uses);
        SpentUses = Math.Min(Uses, source.SpentUses);
        TotalBaseMilliseconds = plan.BaseMilliseconds;
        double effectiveRate = useSourceRate ? source.Rate : plan.RecoveryRate;
        // Both full budgets include their tick padding. Rounding the remaining part again makes a
        // newly equipped copy finish later than its identical peer.
        double sourceBudget = source.TotalBaseMilliseconds + source.tickPaddingBaseMilliseconds;
        double fraction = sourceBudget > 0 ? Math.Min(1.0, source.RemainingBaseMilliseconds / sourceBudget) : 1.0;
        SetTickRoundedBudget(plan.BaseMilliseconds, effectiveRate);
        RemainingBaseMilliseconds *= fraction;
        lastAt = now;
        spentRate = Rate = effectiveRate;
        if (useSourceRate)
        {
            sharedRateOverride = effectiveRate;
            sharedRateSource = source;
            (source.sharedRateFollowers ??= []).Add(this);
        }
    }

    public void Refresh(double now, double rate)
    {
        double next = Math.Max(0, rate);
        if (Held)
        {
            // The buff is running: the entry keeps its full remaining time and the bar shows it with a zero rate.
            if (UseVersion > 0 && next != Rate) nativeDirty = true;
            Rate = next;
            lastAt = Math.Max(lastAt, now);
            return;
        }
        double recovered = Math.Max(0, now - lastAt) * 1000 * Rate;
        // A deferred use is the last one in the queue. Earlier charges recover while the skill is held.
        int deferred = deferredUseVersion.HasValue ? 1 : 0;
        bool frozen = RecoveryFrozen;
        while (SpentUses > deferred && recovered + 1e-6 >= RemainingBaseMilliseconds)
        {
            recovered = Math.Max(0, recovered - RemainingBaseMilliseconds);
            SpentUses--;
            tickPaddingBaseMilliseconds = 0;
            RemainingBaseMilliseconds = SpentUses > 0 ? TotalBaseMilliseconds : 0;
        }
        if (SpentUses > deferred) RemainingBaseMilliseconds = Math.Max(0, RemainingBaseMilliseconds - recovered);
        if (RecoveryFrozen != frozen) nativeDirty = true;
        if (FullyRecovered)
        {
            tickPaddingBaseMilliseconds = 0;
            ClearSharedRate();
            DetachSharedRateFollowers();
            if (!nativeDirty && nativeRate == Rate) nativeRate = null; // Known aligned completion.
        }
        lastAt = Math.Max(lastAt, now);
        bool rateChanged = next != Rate;
        if (Rate == 0 && next > 0 && !FullyRecovered && !RecoveryFrozen && Uses == 1
            && RemainingBaseMilliseconds == TotalBaseMilliseconds && tickPaddingBaseMilliseconds == 0)
            SetTickRoundedBudget(TotalBaseMilliseconds, next);
        if (!FullyRecovered && UseVersion > 0 && rateChanged) nativeDirty = true;
        Rate = next;
        if (!FullyRecovered && rateChanged) NotifySharedRateFollowers(now);
    }

    /// <summary>Settles a stat refresh while retaining the bonus captured for the current use (or the used Blink peer's rate).</summary>
    public void RefreshForPlan(double now, double rate)
    {
        if (sharedRateOverride is double shared && !FullyRecovered)
        {
            double activeShared = sharedRateSource is { FullyRecovered: false } source ? source.Rate : shared;
            sharedRateOverride = activeShared;
            Refresh(now, activeShared);
            if (!FullyRecovered) return;
        }
        Refresh(now, rate + useRecoveryBonusPercent / 100.0);
        if (useRecoveryBonusPercent == 0 || !FullyRecovered) return;
        useRecoveryBonusPercent = 0;
        Refresh(now, rate);
    }

    /// <summary>Applies a conditional recovery bonus to the current single-use reservation.</summary>
    public void ApplyUseRecoveryBonus(double now, int version, int percent)
    {
        if (percent <= 0 || version != UseVersion || Uses != 1 || useRecoveryBonusPercent != 0) return;
        Refresh(now, Rate);
        if (FullyRecovered) return;
        useRecoveryBonusPercent = percent;
        double nextRate = Rate + percent / 100.0;
        Refresh(now, nextRate);
        if (!FullyRecovered)
            RebaseTickPaddingForRate(nextRate);
        nativeDirty = true;
        NotifySharedRateFollowers(now, rebase: true);
    }

    /// <summary>Holds the entry at full while its skill is active: the official client shows that as the skill's own
    /// cooldown at a zero recovery rate (measured 3.00 / 3.00 / rate 0), and this client takes a zero rate on an entry
    /// it did not just predict (the press prediction is replaced by this entry).</summary>
    public void Hold(int baseMilliseconds)
    {
        Held = true;
        TotalBaseMilliseconds = Math.Max(1, baseMilliseconds);
        tickPaddingBaseMilliseconds = 0;
        RemainingBaseMilliseconds = TotalBaseMilliseconds;
        nativeDirty = true;
    }

    /// <summary>Starts the skill's own cooldown after the effect ends: the held entry becomes the plan's base and
    /// counts down at the character's recovery rate.</summary>
    public void Resume(double now, int baseMilliseconds)
    {
        Held = false;
        lastAt = Math.Max(lastAt, now);
        TotalBaseMilliseconds = Math.Max(1, baseMilliseconds);
        SetTickRoundedBudget(TotalBaseMilliseconds, Rate);
        nativeDirty = true;
    }

    public bool Ready => SpentUses < Uses;
    // After losing stored uses more than one recharge may be needed before another cast.
    public double RemainingSeconds => Ready ? 0 : RecoveryFrozen || deferredUseVersion.HasValue && Uses <= 1 || Rate <= 0
        ? double.PositiveInfinity
        : (RemainingBaseMilliseconds + (SpentUses - Uses) * (double)TotalBaseMilliseconds) / (1000 * Rate);

    public bool TryUse(double now, SingleUseCooldown plan) => TryUse(now, plan, sharedRateSource: null);

    public bool TryUse(double now, SingleUseCooldown plan, SingleUseCooldownState? sharedRateSource)
    {
        // A rejected use must leave the current Blink rate and its followers attached.
        double planRate = plan.RecoveryRate;
        RefreshForPlan(now, planRate);
        Capacity(plan.Uses);
        if (!Ready) return false;
        ClearSharedRate();
        DetachSharedRateFollowers();
        if (sharedRateSource is not null)
        {
            double sourceRate = Math.Max(0, sharedRateSource.Rate);
            this.sharedRateSource = sharedRateSource;
            sharedRateOverride = sourceRate;
            (sharedRateSource.sharedRateFollowers ??= []).Add(this);
            Rate = sourceRate;
        }
        else Rate = Math.Max(0, planRate + useRecoveryBonusPercent / 100.0);
        // A newly accepted use ends any previous deferral on this skill.
        deferredUseVersion = null;
        reservationCompleted = false;
        if (FullyRecovered) SetTickRoundedBudget(plan.BaseMilliseconds, Rate);
        SpentUses++;
        Held = false;
        TotalBaseMilliseconds = plan.BaseMilliseconds;
        spentRate = Rate;
        nativeRate = null; // No native entry may be fabricated before the original acknowledgement reaches its gate.
        nativeAcknowledged = nativeDirty = false;
        nativeRefreshFrame = 0;
        lock (nativeHoldGate)
        {
            nativeRefreshHolds = 0;
            nativeRefreshHoldVersion = 0;
            nativeRefreshHoldEpoch = 0;
        }
        NativeSkillId = 0;
        UseVersion++;
        return true;
    }

    public bool DeferUseRecovery(int version, double now)
    {
        if (version != UseVersion || Held || FullyRecovered) return false;
        Refresh(now, Rate);
        if (FullyRecovered) return false;
        deferredUseVersion = version;
        if (SpentUses == 1)
        {
            tickPaddingBaseMilliseconds = 0;
            RemainingBaseMilliseconds = TotalBaseMilliseconds;
        }
        nativeDirty = true;
        return true;
    }

    public bool StartDeferredUseRecovery(int version, double now)
    {
        if (deferredUseVersion != version) return false;
        Refresh(now, Rate);
        deferredUseVersion = null;
        if (SpentUses == 1) SetTickRoundedBudget(RemainingBaseMilliseconds, Rate);
        nativeDirty = true;
        return true;
    }

    /// <summary>Adjusts the reservation of a single use that creates one entity per stored charge.</summary>
    public bool CompleteReservedUse(double now, int version, int count)
    {
        if (version == 0 || UseVersion != version || reservationCompleted || count < 0) return false;
        Refresh(now, Rate);
        int change = count - 1;
        if (change > Math.Max(0, Uses - SpentUses)) return false;
        reservationCompleted = true;
        SpentUses = Math.Max(0, SpentUses + change);
        if (SpentUses == 0)
        {
            RemainingBaseMilliseconds = 0;
            tickPaddingBaseMilliseconds = 0;
            useRecoveryBonusPercent = 0;
            deferredUseVersion = null;
            ClearSharedRate();
            DetachSharedRateFollowers();
        }
        if (change > 0 && RemainingBaseMilliseconds == 0) RemainingBaseMilliseconds = TotalBaseMilliseconds;
        if (change != 0 && nativeAcknowledged) nativeDirty = true;
        return true;
    }

    public void ConfirmNativeUse(int version, ushort skillId, bool synchronizeProgress)
    {
        if (version != UseVersion || nativeAcknowledged) return;
        nativeAcknowledged = true;
        nativeRate = spentRate;
        NativeSkillId = skillId;
        nativeDirty |= synchronizeProgress || Uses > 1;
    }

    /// <summary>Reconcile an acknowledged use without spending it again or changing its rate or frame barrier.</summary>
    public void RequestNativeProgress(int version)
    {
        if (version == UseVersion && nativeAcknowledged) nativeDirty = true;
    }

    /// <summary>Marks a skill whose use triggered an instant cooldown reset/prevention (0x50cd/0x52e2) so the next
    /// <c>PlayerSingleUseCooldowns</c> update clears the client's predicted cooldown sweep.</summary>
    public void SynchronizeNativeReset(ushort skillId, int baseMilliseconds)
    {
        TotalBaseMilliseconds = Math.Max(1, baseMilliseconds);
        NativeSkillId = skillId;
        nativeAcknowledged = true;
        nativeDirty = true;
    }
    public bool NeedsNativeRefresh => nativeAcknowledged && nativeDirty;
    readonly object nativeHoldGate = new();
    int nativeRefreshHolds;
    int nativeRefreshHoldVersion;
    int nativeRefreshHoldEpoch;

    public void HoldNativeRefresh(int version, int projectileEpoch)
    {
        lock (nativeHoldGate)
        {
            if (version != UseVersion) return;
            if (nativeRefreshHoldVersion != version || nativeRefreshHoldEpoch != projectileEpoch)
            {
                nativeRefreshHolds = 0;
                nativeRefreshHoldVersion = version;
                nativeRefreshHoldEpoch = projectileEpoch;
            }
            nativeRefreshHolds++;
        }
    }

    public void ReleaseNativeRefresh(int version, int projectileEpoch, long frame)
    {
        lock (nativeHoldGate)
        {
            if (version != UseVersion || nativeRefreshHoldVersion != version || nativeRefreshHoldEpoch != projectileEpoch)
                return;
            if (nativeRefreshHolds > 0) nativeRefreshHolds--;
            if (frame > 0) nativeRefreshFrame = Math.Max(nativeRefreshFrame, frame);
        }
    }

    public void ClearNativeRefreshHolds(int projectileEpoch)
    {
        lock (nativeHoldGate)
        {
            if (nativeRefreshHoldEpoch == projectileEpoch) nativeRefreshHolds = 0;
        }
    }

    public bool NativeRefreshDue(long frame)
    {
        bool held;
        lock (nativeHoldGate)
            held = nativeRefreshHolds > 0 && nativeRefreshHoldVersion == UseVersion;
        return NeedsNativeRefresh && !held && frame >= nativeRefreshFrame;
    }

    public bool NativeRefreshDue(long frame, int currentProjectileEpoch)
    {
        bool held;
        lock (nativeHoldGate)
            held = nativeRefreshHolds > 0 && nativeRefreshHoldVersion == UseVersion
                && nativeRefreshHoldEpoch == currentProjectileEpoch;
        return NeedsNativeRefresh && !held && frame >= nativeRefreshFrame;
    }
    public void DeferNativeRefreshUntil(long frame) => nativeRefreshFrame = Math.Max(nativeRefreshFrame, frame);

    public void NativeRefreshed()
    {
        nativeRate = FullyRecovered ? null : Rate;
        nativeDirty = false;
    }
}
