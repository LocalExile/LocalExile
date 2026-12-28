using System.Net.Sockets;
using GameServer.Core.Protocol.Login;

public sealed record VaalUseReservation(ushort Skill, int Effect, int Action, int Epoch, int Rage, uint Souls,
    uint Mana, uint Life, double PreventionSeconds, SkillCriticalRoll? CriticalRoll = null)
{
    public bool Executed;
    public long WorkGeneration;
    public int RecoveryGeneration;
    public bool RageConverted;
    public int? TotemPlacements;
    internal int? PlacedCopies { get; init; }
    internal bool SacrificePools { get; init; }
    internal int TemptationPerMinute { get; init; }
    internal int SoulRefundChance { get; init; }
    internal Game.KtashEmpowerment? Ktash { get; init; }
    internal Game.RighteousFireSacrifice? FireSacrifice { get; init; }
    internal double SoulDamageMore { get; init; } = 1;
    // Every more-damage factor of this one use.
    internal double PactDamageMore => (Ktash?.DamageMore ?? 1) * SoulDamageMore;
}

public static partial class Game
{
    // A Vaal name never opts into the generic area fallback. Each executor is admitted explicitly.
    public static bool VaalExecutor(Player player, int effect)
    {
        string id = SkillsFor(player).EffectId(effect) ?? "";
        return id is "VaalGroundSlam" or "VaalColdSnap" or "VaalFireball" or "VaalSpark" or "VaalMoltenStrike" or "VaalFireTrap" or "VaalLightningTrap" or "VaalSweep" or VaalReaveEffect
            or VaalImmortalCallEffect or VaalArcticArmourEffect or VaalRejuvenationTotemEffect or VaalRighteousFireEffect
            or "VaalHaste" or "VaalSmite" or "VaalHeavyStrike" or VaalMoltenShellEffect or VaalLightningWarpEffect
            or VaalBladeFlurryEffect or VaalCycloneEffect or VaalFlickerStrikeEffect or VaalLightningStrikeEffect or VaalEarthquakeEffect
            or VaalAncestralWarchiefEffect or "VaalDetonateDead" or VaalArcEffect or VaalBladeVortexEffect or VaalVenomGyreEffect or VaalReapEffect
            or VaalBurningArrowEffect or VaalCausticArrowEffect or VaalLightningArrowEffect or VaalPowerSiphonEffect
            or VaalSpectralThrowEffect or VaalSplitArrowEffect or VaalRainOfArrowsEffect
            or "VaalCleave" or VaalDoubleStrikeEffect or VaalGlacialHammerEffect or VaalVolcanicFissureEffect
            or VaalFlameblastEffect or VaalBlightEffect or VaalIceShotEffect
            or VaalFirestormEffect or VaalIceNovaEffect or VaalStormCallEffect
            || IsVaalMinion(id) || TimedVaalAuraBuffRows.ContainsKey(id);
    }
    static double VaalResourceTime(Player player) => player.LeavingArea && player.RampageTransferAt is double frozen
        ? frozen : ProjectileWorldTime(player);

    const string DuringSoulGainPrevention = "_during_soul_gain_prevention";

    static void WithVaalPrevention(Player player, StatMap stats)
    {
        if (player.PlayerLife == 0) { player.VaalPreventionUntil = 0; player.VaalUse = null; }
        double now = VaalResourceTime(player);
        if (player.VaalPreventionUntil > now && Stat.HasSoulGainPrevention is var key)
        {
            stats[key] = 1;
            if (stats.GetValueOrDefault(Stat.AvoidElementalDamageChancePctDuringSoulGainPrevention) is int avoid and not 0)
            {
                AddTo(stats, Stat.AvoidFireDamagePct, avoid);
                AddTo(stats, Stat.AvoidColdDamagePct, avoid);
                AddTo(stats, Stat.AvoidLightningDamagePct, avoid);
            }
            StatsChangeAt(player.VaalPreventionUntil, () => VaalResourceTime(player));
        }
    }

    static VaalUseReservation? PlanVaalUse(Player player, ushort id)
    {
        var gem = SupportedSkill(player, id);
        if (!gem.RequirementsMet || !VaalMinionAvailable(player, id) || WeaponRestricted(player, gem.Effect) is not null
            || SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is not { } definition) return null;
        var playerStats = CharacterPlayerStats(player);
        int Get(uint name) => VaalSoulInput(player, playerStats, gem.Stats, name);
        int Sum(params uint[] names) => (int)Math.Clamp(names.Sum(n => (long)Get(n)), int.MinValue, int.MaxValue);
        bool conversion = VaalRageCost.ReplacesSouls(Get(Stat.VaalAttackRageCostInsteadOfSoulsPerUse) != 0,
            true, SkillsFor(player).IsAttack(gem.Effect), true);
        bool free = Get(Stat.NoCost) != 0 || Get(Stat.VirtualNoCost) != 0 || Get(Stat.SkillNoCostOrReservation) != 0;
        int rage = VaalRageCost.Calculate(Math.Max(0, Get(Stat.TotalBaseRageCost)), (int)definition.BaseCost,
            conversion, true, SkillsFor(player).IsAttack(gem.Effect), true, new(Get(Stat.BaseCostPlusPct), Get(Stat.BaseRageCostPlusPct),
                Get(Stat.CostPlusPctFinal), Sum(Stat.BaseSkillCostEfficiencyPlusPct, Stat.BaseAttackSkillCostEfficiencyPlusPct),
                Get(Stat.BaseRageCostEfficiencyPlusPct), free));
        rage = ActorScale.Saturate((long)rage + ChainbreakerRageCost(Get));
        uint souls = conversion || free || TotemIgnoresVaalSoulCost(gem.Stats) ? 0
            : (uint)VaalSoulCost.Required(definition.BaseCost, Get);
        uint mana = 0, life = 0;
        if (!free)
        {
            var costStats = SupportedStats(player, id);
            mana = (uint)Math.Max(0, costStats.GetValueOrDefault(Stat.ManaCost));
            if (Lifetap.ConvertsCostToLife(gem.Stats, costStats, SkillsFor(player).IsAttack(gem.Effect)))
            {
                life = mana;
                mana = 0;
            }
        }
        if (mana > 0 && NoManaCostFor(player, Get(Stat.NoManaCost))) mana = 0;
        if (mana > player.PlayerMana && Get(Stat.ReclaimedMalevolenceNotableAbyssHypnotic) != 0
            && SkillsFor(player).IsSpell(gem.Effect))
            mana = player.PlayerMana;
        int preventionMs = SkillsFor(player).SoulGainPreventionMs(gem.Effect, gem.Level);
        // Vaal auras: "Modifiers to Buff Duration also apply to this Skill's Soul Gain Prevention".
        bool buffScaled = Get(Stat.ModifiersToBuffEffectDurationAlsoAffectSoulPreventionDuration) != 0;
        bool skillScaled = Get(Stat.ModifiersToSkillEffectDurationAlsoAffectSoulPreventionDuration) != 0;
        int preventionIncrease = Get(Stat.VaalSkillSoulGainPreventationDurationPlusPct);
        if (Get(Stat.ModifiersToTotemDurationAlsoAffectSoulPreventionDuration) != 0)
            preventionIncrease = ActorScale.Saturate((long)preventionIncrease + Get(Stat.TotemDurationPlusPct));
        int PreventionPlayer(uint name) => ActorScale.Saturate((long)GolemStat(playerStats, name)
            + (name == SkillDurationModifiers.IncreasedDuration ? preventionIncrease : 0));
        double preventionBase = buffScaled || skillScaled
            ? SkillDurationModifiers.Seconds(preventionMs, PreventionPlayer, n => GolemStat(gem.Stats, n),
                (buffScaled ? SkillDurationModifiers.Kinds.Buff : SkillDurationModifiers.Kinds.None)
                    | (skillScaled ? SkillDurationModifiers.Kinds.Vaal : SkillDurationModifiers.Kinds.None))
            : preventionMs / 1000d * Math.Max(0, 1 + preventionIncrease / 100d);
        double prevention = Get(Stat.VaalSkillDoesNotApplySoulGainPrevention) != 0
            || Get(Stat.MapPlayerDisableSoulGainPrevention) != 0 ? 0
            : Math.Max(0, preventionBase
                * (1 + Get(Stat.VaalSkillSoulGainPreventionPlusPctFinalFromPactOfKtash) / 100.0));
        return new(id, gem.Effect, player.ActionCount, player.ProjectileEpoch, rage, souls, mana, life, prevention)
        {
            RageConverted = conversion,
            // Priest of Kopec: "Vaal Skills deal 1% more Damage per Soul Required", the souls of this very use.
            SoulDamageMore = Math.Max(0, 1 + (double)souls
                * playerStats.GetValueOrDefault(Stat.AlternateAscendancyVaalSkillsDamagePlusPctFinalPerSoulRequired) / 100),
            SoulRefundChance = Math.Clamp(Get(Stat.VaalSkillSoulRefundChancePct), 0, 100),
            SacrificePools = Get(Stat.SkillsSacrificeAllButOneLifeAndEnergyShieldOnUse) != 0,
            TemptationPerMinute = Math.Max(0, Get(Stat.SupportVaalTemptationPhysicalDamageTakenPerMinuteInsteadOfSoulGainPrevention)),
            FireSacrifice = SkillsFor(player).EffectId(gem.Effect) == VaalRighteousFireEffect
                ? PlanRighteousFireSacrifice(player, life, Get(Stat.VaalRighteousFireLifeAndEsPctToLoseOnUse))
                : null,
        };
    }

    static bool CanPayVaalUse(Player player, VaalUseReservation plan)
    {
        var stats = CharacterPlayerStats(player);
        var rage = player.Rage.Read(VaalResourceTime(player), RageStats.Inputs(player, n => RageStat(stats, n)));
        if (player.PlayerMana < plan.Mana || plan.Life > 0 && player.PlayerLife <= plan.Life
            || rage.Spendable < plan.Rage || plan.FireSacrifice is { Total: 0 }) return false;
        if (plan.Souls == 0) return true;
        RefreshVaalSouls(player);
        var definition = SkillsFor(player).VaalBudget(plan.Effect, SupportedSkill(player, plan.Skill).Level)!.Value;
        return player.VaalSouls.Read().Any(b => b.ActiveSkillsRow == definition.ActiveSkillsRow && b.Current >= plan.Souls);
    }

    // Paid attacks reserve the same cadence as ordinary attacks, before an action/echo or any resource is spent.
    // Approach-only checks leave the timer alone; arrival must reserve the actual swing under its action token.
    static bool TryVaalAttackDeadline(Player player, VaalUseReservation plan, out double? deadline)
    {
        deadline = null;
        if (!SkillsFor(player).IsAttack(plan.Effect)) return true;
        double now = AreaTime(player), duration = SupportedAttackSeconds(player, plan.Skill);
        if (!AttackReadyAt(player, now, player.NextAttackAt, duration)) return false;
        deadline = AttackTiming.After(now, player.NextAttackAt, duration);
        return true;
    }

    static bool CommitVaalUse(Player player, VaalUseReservation plan, double? attackDeadline)
    {
        // The caller checked every resource under this same combat lock before changing action/cooldown state.
        var stats = CharacterPlayerStats(player);
        double now = VaalResourceTime(player);
        if (!player.Rage.Spend(plan.Rage, now, RageStats.Inputs(player, n => RageStat(stats, n))))
            throw new InvalidOperationException("Vaal Rage reservation changed inside admission");
        if (plan.Souls > 0)
        {
            var definition = SkillsFor(player).VaalBudget(plan.Effect, SupportedSkill(player, plan.Skill).Level)!.Value;
            int chance = Math.Min(100, plan.SoulRefundChance + (plan.Ktash?.RefundChance ?? 0));
            bool refund = chance >= 100 || chance > 0 && AreaRng(player).Next(100) < chance;
            if (!player.VaalSouls.TryConsume(definition.ActiveSkillsRow, plan.Souls, refund))
                throw new InvalidOperationException("Vaal soul reservation changed inside admission");
        }
        if (plan.Ktash is { } admitted) UseKtashEmpowerment(player, admitted);
        player.PlayerMana -= plan.Mana;
        player.PlayerLife -= plan.Life;
        if (plan.FireSacrifice is { } fireSacrifice)
        {
            player.EnergyShield.Spend(fireSacrifice.Shield);
            player.PlayerLife -= fireSacrifice.Life;
        }
        ManaSpentLocked(player, plan.Mana, stats);
        if (plan.Life > 0)
        {
            player.RecentEvents.RecordAmount(StatConditions.SpentLife, now, plan.Life);
            LifeSpentForArcaneSurge(player, plan.Life, stats, now);
        }
        if (plan.Life > 0 || plan.Mana > 0)
            ApplyPaidSupportCostsLocked(player, plan.Skill, SupportedSkill(player, plan.Skill).Stats, plan.Mana, (int)plan.Life, now);
        if (!SettleSkillPaymentLocked(player, plan.Effect, plan.Mana, (long)plan.Mana + plan.Life + plan.Rage, stats))
            return false;
        uint adrenaline = Stat.AdrenalineOnVaalSkillUseDurationMs;
        int adrenalineMs = stats.GetValueOrDefault(adrenaline);
        if (adrenalineMs > 0 && !AlreadyHasAdrenaline(player, now, stats)
            && player.WardBreak.GrantAdrenaline(now, adrenalineMs, adrenaline))
        {
            OnAdrenalineGainedLocked(player, now, stats);
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
        }
        uint sacrificed = SacrificeItemLifeLocked(player, plan.Effect, stats) + (plan.FireSacrifice?.Life ?? 0u);
        uint shieldSacrificed = 0;
        if (plan.SacrificePools)
        {
            // The 3.29 support leaves one of each pool, without refilling an empty pool. Repeats share this payment.
            uint life = player.PlayerLife - Math.Min(1u, player.PlayerLife);
            player.PlayerLife -= life;
            sacrificed += life;
            uint shield = player.EnergyShield.Current;
            shieldSacrificed = shield - Math.Min(1u, shield);
            player.EnergyShield.Spend(shieldSacrificed);
        }
        if (plan.Life + sacrificed > 0 || shieldSacrificed > 0) PresentStats(player);
        if (attackDeadline is double next) player.NextAttackAt = next;
        double prevention = plan.PlacedCopies is null
            ? StartVaalPrevention(player, plan.Skill, now, plan.PreventionSeconds, plan.TemptationPerMinute)
            : 0;
        Console.WriteLine($"[gateway] Vaal use paid: skill 0x{plan.Skill:x4} {SkillsFor(player).EffectId(plan.Effect)}, " +
            $"-{plan.Souls} souls, -{plan.Rage} Rage, soul gain prevention {prevention:0.##} s (until t={player.VaalPreventionUntil:0.000})");
        player.VaalUse = plan with { Action = player.ActionCount, Epoch = player.ProjectileEpoch, Life = plan.Life + sacrificed,
            CriticalRoll = CaptureSkillCriticalRoll(player, plan.Skill), RecoveryGeneration = player.ActionInterruptionGeneration };
        return true;
    }

    static double StartVaalPrevention(Player player, ushort skill, double now, double seconds, int temptationPerMinute)
    {
        if (seconds <= 0) return 0;
        if (temptationPerMinute > 0)
        {
            StartVaalTemptation(player, skill, now, seconds, temptationPerMinute);
            return 0;
        }
        player.VaalPreventionUntil = Math.Max(player.VaalPreventionUntil, now + seconds);
        return seconds;
    }

    public const uint MaximumPowerOnVaalUse = Stat.GainMaximumPowerChargesOnVaalSkillUse;
    public static void GrantVaalUseChargesLocked(Player player, double at)
    {
        if (player.Paused || player.Closed || player.LeavingArea || player.PlayerLife == 0 || !CurrentGameWork) return;
        var stats = CharacterPlayerStats(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(MaximumPowerOnVaalUse) <= 0) return;
        var session = ChargesOf(player); session.Observe(Get);
        var step = session.Admit(at, [new ChargeEvent.Grant(ChargeType.Power, session.Limits(ChargeType.Power).Maximum,
            Stats.Name(MaximumPowerOnVaalUse))], Get, () => WeaponProfileFor(player), true, AreaRng(player));
        if (step.CountsChanged) { player.Pools = PoolsFor(player, player.Pools.Level); player.ApplyMovementSpeed(); }
    }

    static VaalUseReservation? ExecuteVaalUse(Player player, ushort id, int effect)
    {
        if (!VaalExecutor(player, effect) || player.VaalUse is not { Executed: false } paid || paid.Skill != id
            || paid.Effect != effect || paid.Action != player.ActionCount || paid.Epoch != player.ProjectileEpoch
            || !VaalAdmissionCurrent(player, paid) || !PlayerActionCurrent(player, paid.Action)) return null;
        paid.Executed = true;
        double useTime = VaalResourceTime(player);
        player.RecentEvents.Record(StatConditions.UsedVaalSkill, useTime);
        RecordShepherdVaalUse(player, useTime);
        GrantVaalUseChargesLocked(player, useTime);
        var stats = SupportedSkill(player, id).Stats;
        if (stats.GetValueOrDefault(Stat.SkillGrantElusiveWhenUsed) != 0)
            GrantVaalElusiveLocked(player);
        if (stats.GetValueOrDefault(Stat.SelfTailwindIfUsedThisSkillRecently) != 0
            && CaptureGemSourceLifetimeLocked(player, id, effect) is { Retired: false } source)
        {
            var state = ResourceEffectsOf(player);
            if (ResourceEffectsCurrent(player, state))
            {
                var uses = state.VaalTailwindUses ??= [];
                double now = ResourceEffectsTime(player);
                foreach (var (used, until) in uses)
                    if (until <= now || !player.GemSourceLifetimes.IsCurrent(used)) uses.Remove(used);
                uses[source] = now + RecentEvents.WindowSeconds;
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }
        }
        int soulEaterMs = CharacterPlayerStats(player).GetValueOrDefault(Stat.GainSoulEaterForXMsOnVaalSkillUse);
        if (soulEaterMs > 0)
            player.SoulEater.GrantNearbyUntil(AreaTime(player) + soulEaterMs / 1000.0);
        return paid;
    }

    static double VaalTailwindUntil(Player player)
    {
        if (player.PlayerLife == 0 || player.LeavingArea
            || player.ResourceEffectsState is not ResourceEffectsState { VaalTailwindUses: { Count: > 0 } uses } state
            || !ResourceEffectsCurrent(player, state)) return 0;
        double now = ResourceEffectsTime(player), activeUntil = 0;
        foreach (var (source, until) in uses)
            if (until > now && player.GemSourceLifetimes.IsCurrent(source))
                activeUntil = Math.Max(activeUntil, until);
        return activeUntil;
    }

    static bool VaalAdmissionCurrent(Player player, VaalUseReservation paid) =>
        ReferenceEquals(player.VaalUse, paid) && VaalPaymentOwnerCurrent(player, paid);

    static bool RetainedVaalPaymentCurrent(Player player, VaalUseReservation paid, ushort skill, int effect) =>
        paid.Executed && paid.Skill == skill && paid.Effect == effect && VaalPaymentOwnerCurrent(player, paid);

    static bool VaalPaymentOwnerCurrent(Player player, VaalUseReservation paid) => CurrentGameRules
        && paid.Epoch == player.ProjectileEpoch && player.OwnedCombatState is RampageWorld world
        && ReferenceEquals(world.SourceOwner, AscendancyPolicies.SourceOwner(player))
        && player.OwnedCombatWorker.Current(CombatLifetime!, world.SourceOwner, world, paid.WorkGeneration)
        && (!paid.RageConverted || Stat.VaalAttackRageCostInsteadOfSoulsPerUse is var conversion
            && StatSourceValues(player).GetValueOrDefault(conversion) != 0);

    // All native action acknowledgements share the same accepted-use guard at their send gate.
    public static bool SkillAcknowledgementAllowed(Player player, int effect, ushort skillId, Func<bool> nativeUse)
    {
        if (SkillsFor(player).VaalBudget(effect, 1) is not null
            && (player.VaalUse is not { } paid || paid.Skill != skillId || paid.Effect != effect
                || !VaalAdmissionCurrent(player, paid) || !PlayerActionCurrent(player, paid.Action))) return false;
        return OwnAuraAcknowledgementAllowed(player, effect, skillId, nativeUse);
    }

    static void PublishVaalRageCost(Player player, ushort id, SkillStatMap stats)
    {
        if (PlanVaalUse(player, id) is not { } plan) return;
        void Put(uint name, int value) { if (name is var key) stats[key] = value; }
        Put(Stat.RageCost, plan.Rage);
        var gem = SupportedSkill(player, id);
        var playerStats = CharacterPlayerStats(player);
        if (VaalSoulInput(player, playerStats, gem.Stats, Stat.VaalAttackRageCostInsteadOfSoulsPerUse) != 0
            && SkillsFor(player).IsAttack(gem.Effect)) Put(Stat.VirtualVaalSkillRequireNoSoulsPerUse, 1);
        if (TotemIgnoresVaalSoulCost(gem.Stats)) Put(Stat.VirtualVaalSkillRequireNoSoulsPerUse, 1);
    }

    static async Task PublishVaalUse(Player player,
        VaalUseReservation paid)
    {
        var previous = Program.ProjectileOutputGuard.Value;
        // A use paid in Rage reads the equipment again, and that read asks CurrentGameWork: it must not meet this guard,
        // or the two call each other without end.
        bool Current()
        {
            var held = Program.ProjectileOutputGuard.Value;
            Program.ProjectileOutputGuard.Value = previous;
            try
            {
                return VaalAdmissionCurrent(player, paid) && PlayerActionCurrent(player, paid.Action)
                    && (previous?.Invoke() ?? true);
            }
            finally { Program.ProjectileOutputGuard.Value = held; }
        }
        Program.ProjectileOutputGuard.Value = Current;
        try
        {
            if (!Current()) return;
            await SendRage(player);
            if (!Current()) return;
            await SendVaalSouls(player);
            if (!Current()) return;
            await SendChargeStats(player, "accepted Vaal use");
            if (!Current()) return;
            await SendSkillCost(player, paid.Life, "Vaal use paid");
        }
        finally { Program.ProjectileOutputGuard.Value = previous; }
    }
}
