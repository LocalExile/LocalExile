using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class GemCastExecutionState(SkillCastContext context)
    {
        public SkillCastContext Context { get; } = context;
        public Player Player => Context.Player;
        public ushort SkillId => Context.SkillId;
        public (int X, int Y) From = context.From;
        public (int X, int Y) To => Context.To;
        public uint TargetId => Context.TargetId;
        public ushort Sequence => Context.Sequence;
        public int? ActionToken => Context.ActionToken;
        public CooldownUseTicket? CooldownUse = context.CooldownUse;
        public DashUseReceipt? DashReceipt = context.DashReceipt;

        public int Action = context.ActionToken ?? context.Player.ActionCount;
        public int RecoveryGeneration;
        public int? ChannelGeneration;
        public VaalUseReservation? VaalUse;
        public SupportedGem? BeastCompanion;
        public PlacedCastAdmission? PlacedAdmission;
        public SupportedGem? PaidIntensity;
        public SupportedGem? PaidMomentum;
        public GhorrCast? PactSpell;
        public BeidatCast? BeidatSpell;
        public (double Moving, int Teleports) MomentumTravel;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem;
        public bool Spell;
        public int? SpellCastMs;
        public bool VaalCast;
        public bool ShieldCharge;
        public SpawnedMonster? PlannedCorpse;
        public (uint Id, SpawnedMonster Corpse)? RavenousCorpse;
        public BodyswapDestination? CorporealTarget;
        public SpawnedMonster? BodyswapTarget;
        public double? ReservedNextAttackAt;
        public DoubleStrikePairs? DoubleStrikePairs;
        public bool Dash;
        public (int X, int Y) DashFrom;
        public (int X, int Y) DashTo;
        public SkillCriticalRoll? CriticalRoll;
        public uint PaidMana;
        public PlayerStatScope? PostPaymentScope;

        public bool Current() =>
            !Player.Closed && !Player.LeavingArea && !Player.RageRetired && Player.PlayerLife > 0
            && (CooldownUse?.Current(Player) ?? (ActionToken is null || PlayerActionCurrent(Player, Action)))
            && (VaalUse is null || VaalAdmissionCurrent(Player, VaalUse))
            && (ChannelGeneration is not int generation || ChannelCurrent(Player, SkillId, Action, generation));

        // Placements wait 0.6-1.0 s while the client lets the player act, so they do not inherit the action token
        // (everything else — cooldown ticket, Vaal admission, lifetime, SourceCurrent — still holds them honest).
        public bool TotemPlacementCurrent() =>
            !Player.Closed && !Player.LeavingArea && !Player.RageRetired
            && (CooldownUse?.Current(Player, ignoreAction: true) ?? true)
            && (VaalUse is null || VaalAdmissionCurrent(Player, VaalUse))
            && (ChannelGeneration is not int generation || ChannelCurrent(Player, SkillId, Action, generation));

        public void RecordSpellWindup(string? visualAo = null)
        {
            if (ActionToken is null || Context.LocationInstant) return;
            double now = AreaTime(Player);
            RecordNonInstantSkillBusyLocked(Player, SkillId, Gem.Effect, Sequence, Action, now, overwrite: true);
            if (PlacedAdmission is not null
                || SkillsFor(Player).IsInstant(Gem.Effect) || SkillsFor(Player).IsChannelled(Gem.Effect)
                || IsTotemSkill(Player, SkillId)) return;
            var supportedStats = SupportedSkill(Player, SkillId).Stats;
            if (SpellCastMs is > 0)
            {
                double duration = SpellCastMs.Value / 1000d * (1d + SpellRepeats(Player, SkillId, Gem.Effect));
                var stats = CharacterPlayerStats(Player);
                if (stats.GetValueOrDefault(Stat.AvoidInterruptionWhileCastingPct) > 0
                    || stats.GetValueOrDefault(Stat.SpellDamagePlusPctFinalIfYouHaveBeenStunnedWhileCastingRecently) != 0)
                    SpellWindups.AddOrUpdate(Player, new(Action, Player.ActionInterruptionGeneration, Player.ProjectileEpoch,
                        now + duration));
                double contact = SpellCastMs.Value / 1000d
                    * Animations.SpellAreaRelease(visualAo ?? VisualClassFor(Player).AnimatedObject);
                RecordActiveSkillImmunity(Player, Action, supportedStats, now, duration, contact, Gem.Effect);
            }
            else if (SkillsFor(Player).IsAttack(Gem.Effect))
            {
                double attackSeconds = SupportedAttackSeconds(Player, SkillId, Sequence);
                double contact = GemAttackContactDelay(Player, Gem.Effect, attackSeconds, out _, out _);
                RecordActiveSkillImmunity(Player, Action, supportedStats, now, attackSeconds, contact, Gem.Effect);
            }
        }
    }

    static async Task<bool> ExecuteGemSkillCastAsync(SkillCastContext context)
    {
        var state = new GemCastExecutionState(context);
        var castScope = new PlayerStatScope(state.Player);
        try
        {
            // Stage 1: Admission & preflight checks
            var admitted = await AdmitGemSkillCastAsync(state);
            if (admitted is bool immediateResult) return immediateResult;

            // Stage 2: Early toggle/link/reservation dispatch & attack timing reservation
            var early = await TryDispatchEarlyGemCastAsync(state);
            if (early is bool earlyResult) return earlyResult;

            // Stage 3: Cost payment, channel start & UseOverlay scopes.
            // Keep PlayerStatScope transitions in this async ExecutionContext so AsyncLocal<SkillBuildScope?>
            // flows cleanly into SendSkillCost, Master Distiller, Intensity and Delivery.
            if (state.Gem.Name is not null && !state.VaalCast)
            {
                if (!TryPayGemSkillCostLocked(state, ref castScope, out uint cost, out uint lifeCost))
                    return false;
                state.PaidMana = cost;
                if (cost > 0 || lifeCost > 0)
                {
                    if (lifeCost > 0) { state.PostPaymentScope?.Dispose(); state.PostPaymentScope = null; }
                    if (UsesProjectileRuntime(state.Gem.Effect) || context.Leap is not null || state.ShieldCharge)
                        ProjectilesFor(state.Player).Enqueue(() => SendSkillCost(state.Player, lifeCost, $"skill cost paid: {state.Gem.Name}"));
                    else
                        await SendSkillCost(state.Player, lifeCost,
                            $"0x01b1 player cost {state.Player.PlayerMana} mana, {state.Player.PlayerLife} life (-{cost} mana, -{lifeCost} life for {state.Gem.Name}) (t={AreaTime(state.Player):0.000})");
                }
            }
            var activated = await ActivatePaidGemCastAsync(state);
            if (activated is bool activationOutcome) return activationOutcome;

            var skills = SkillsFor(state.Player);
            bool directAttack = context.TriggeredCurrent is null && !context.LocationInstant && state.Current()
                && state.PlacedAdmission is null && skills.IsAttack(state.Gem.Effect)
                && !skills.IsChannelled(state.Gem.Effect) && !IsTotemSkill(state.Player, state.SkillId);
            if (directAttack && state.CriticalRoll is { } roll)
                roll.Forced |= ConsumeLashOfRetributionCritLocked(state.Player, AreaTime(state.Player));
            using var celestialAttack = directAttack ? BeginCelestialAttack(state.Player, state.SkillId) : null;
            var distiller = !context.LocationInstant && state.Gem.Name is not null
                ? await ConsumeMasterDistillerAsync(state.Player,
                    channelled: SkillsFor(state.Player).IsChannelled(state.Gem.Effect) && !IsTotemSkill(state.Player, state.SkillId),
                    still: () => state.Current() && (state.PlacedAdmission is not null || state.ActionToken is null
                        || PlayerActionCurrent(state.Player, state.Action)),
                    attack: directAttack)
                : MasterDistillerBonus.None;
            using var distillerScope = distiller.Any ? new MasterDistillerScope(new(state.Player, state.SkillId, distiller)) : null;
            using var pactScope = state.PactSpell is null ? null : new GhorrCastScope(state.PactSpell);
            using var beidatScope = state.BeidatSpell is null ? null : new BeidatCastScope(state.BeidatSpell);
            var intensity = CaptureIntensityCast(state.Player, state.SkillId, state.PaidIntensity);
            using var intensityScope = intensity is null ? null : new IntensityScope(intensity);

            // Stage 4: Delivery dispatch
            return await DispatchGemSkillDeliveryAsync(state, intensity);
        }
        finally
        {
            state.PostPaymentScope?.Dispose();
            castScope.Dispose();
        }
    }

    static async Task<bool?> AdmitGemSkillCastAsync(GemCastExecutionState state)
    {
        var player = state.Player;
        var context = state.Context;
        ushort skillId = state.SkillId;
        state.MomentumTravel = player.Walk.ObserveTravel(AreaTime(player));
        var baseSkill = BaseSupportedSkill(player, skillId);
        if (SkillsFor(player).EffectId(baseSkill.Effect) is TwisterEffect or CatStealthCryEffect or KineticAnomalyEffect
            or ThunderburstEffect or FleshrendEffect or HydrosphereTriggeredEffect
            or TornadoTriggeredEffect or DeathAuraEffect
            || IsCrucibleWeaponTriggerEffect(SkillsFor(player).EffectId(baseSkill.Effect)))
            return false;
        if (state.ActionToken is not null
            && (player.ActionCount != state.Action
                || player.ElementalAilments.ActionFactor(AreaTime(player)) == 0
                || player.HitRecovery.Active(AreaTime(player))))
            return false;
        if (VaalArcticArmourActive(player, AreaTime(player)) && state.CooldownUse?.Instant != true && !context.LocationInstant
            && !SkillsFor(player).IsInstant(baseSkill.Effect))
            return false;
        if (!TryCapturePlacedCastAdmissionLocked(player, skillId, out state.PlacedAdmission)) return false;
        if (InTown(player) || player.PlayerLife == 0) return false;
        // Direct callers do not go through the action handler that already reserves placed-skill cooldowns.
        if (state.ActionToken is null && state.CooldownUse is null && !context.LocationInstant
            && state.PlacedAdmission is { } placement
            && CooldownForSkill(player, skillId) is { } placedCooldown
            && !TryBeginSkillCooldownUse(player, skillId, placement.Effect, placedCooldown, false, () => { },
                out state.CooldownUse, requestedAt: AreaTime(player),
                admit: () => PlacedCastAdmissionCurrent(player, placement) && GemSkillInstanceDisabled(player, placement.Effect, skillId) is null))
            return false;
        await EndGracePeriod(player, action: true);
        state.Gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        var gem = state.Gem;
        if (gem.Name is null) return false;
        if (VaalArcticArmourActive(player, AreaTime(player)) && state.CooldownUse?.Instant != true && !context.LocationInstant
            && !SkillsFor(player).IsInstant(gem.Effect))
            return false;
        if (!PlacedCastFamilyCurrent(player, skillId, state.PlacedAdmission)) return false;
        if (IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            if (state.DashReceipt is null)
            {
                if (state.CooldownUse is not null || !TryCommitDashUse(player, skillId, gem.Effect, state.To, out state.DashReceipt,
                        beginAction: false))
                    return false;
            }
            if (state.DashReceipt is null || !state.DashReceipt.Matches(skillId, gem.Effect)) return false;
            return await PublishDashUse(player, state.DashReceipt)
                && await AcknowledgeDashUse(player, state.DashReceipt, state.To, context.Sequence, gem.Name, gem.Level,
                    context.TargetId == 0 ? null : context.TargetId);
        }
        if (!state.Current()) return false;
        if (gem.Name is not null && !ProjectilePathAvailable(player, skillId, gem.Effect)) return false;
        if (context.LocationInstant && (gem.Name is null || !InstantLocationSkill.Supported(SkillsFor(player), gem.Effect)))
            return false;
        state.Spell = CastingSpell(player, gem.Effect);
        state.SpellCastMs = state.Spell ? CastMs(player, gem.Effect, skillId) : null;
        if (state.Spell && state.SpellCastMs is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: invalid cast duration (no effect or mana cost)");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (invalid cast duration, cost back)");
            return false;
        }
        // Shared backstop for actor restrictions and gem requirements, before cooldown/payment/effect admission.
        if (GemSkillInstanceDisabled(player, gem.Effect, skillId) is { } disabled)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {disabled} (disabled)");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (disabled skill, cost back)");
            return false;
        }
        if (gem.Name is not null && SelfBuffRefused(player, gem.Effect, skillId) is { } refused)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {refused}");
            return false;
        }
        if (gem.Name is not null && AilmentBearerRefused(player, gem.Effect) is { } ailmentBearerRefused)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {ailmentBearerRefused}");
            return false;
        }
        if (gem.Name is not null && RighteousFireRequiresMana(player, gem.Effect))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: requires maximum mana");
            return false;
        }
        if (SkillsFor(player).EffectId(gem.Effect) == AmbushEffect)
        {
            string visualAo = VisualClassFor(player).AnimatedObject;
            using var mutation = ProjectileMutation(player, advance: false);
            double now = ProjectileWorldTime(player);
            if (state.CooldownUse is not { Reserved: false } || state.SpellCastMs is not int duration
                || FindAmbushTarget(player, gem.Effect, state.TargetId, state.To, now) is not { } target)
                return false;
            state.RecordSpellWindup(visualAo);
            return ScheduleAmbush(player, skillId, gem.Effect, target, duration, state.Action,
                context.SwingAt, state.Current, visualAo);
        }
        // A placed cast (trap, mine) looks for its corpse at the trigger point, and a cost paid when the cooldown use was
        // accepted is already spent: both keep the release's own check.
        if (gem.Name is not null && state.PlacedAdmission is null && state.CooldownUse?.Paid is null
            && !TryPlanSummonCorpse(player, skillId, gem.Effect, state.To, state.TargetId, out state.PlannedCorpse))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: no corpse in reach");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
            return false;
        }
        if (state.PlacedAdmission is null && state.CooldownUse?.Paid is null && !IsTotemSkill(player, skillId)
            && IsOfferingEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            bool available;
            using (ProjectileMutation(player, advance: false))
                available = CanTriggerOfferingLocked(player, SupportedSkill(player, skillId), state.To, state.TargetId,
                    ProjectileWorldTime(player));
            if (!available)
            {
                await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no offering corpse, nothing paid)");
                return false;
            }
        }
        if (gem.Name is not null && state.PlacedAdmission is null && state.CooldownUse?.Paid is null
            && SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null
            && !IsTotemSkill(player, skillId)
            && DetonateDeadEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            bool inReach;
            using (ProjectileMutation(player, advance: false))
                inReach = DetonateDeadCorpseInReachLocked(player, skillId, gem.Effect, state.From, state.To, state.TargetId,
                    ProjectileWorldTime(player));
            if (!inReach)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: no corpse in reach");
                await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
                return false;
            }
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == RavenousEffect)
        {
            using (ProjectileMutation(player, advance: false))
                state.RavenousCorpse = FindRavenousCorpseLocked(player, state.To, state.TargetId);
            if (state.RavenousCorpse is null)
            {
                await SendPlayerMana(player, "Ravenous: no usable corpse");
                return false;
            }
        }
        if (SkillsFor(player).EffectId(gem.Effect) == CorpseBodyswapEffect && state.PlacedAdmission is null
            && !IsTotemSkill(player, skillId))
        {
            using (ProjectileMutation(player, advance: false))
            {
                double now = ProjectileWorldTime(player);
                state.CorporealTarget = FindCorpseBodyswapTarget(player, gem.Effect, player.Walk.Position(now), state.To, state.TargetId, now);
            }
            if (state.CorporealTarget is null)
            {
                await SendPlayerMana(player, "Bodyswap: no valid target");
                return false;
            }
        }
        if (IsSummonBeastialCompanionEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            state.BeastCompanion = SupportedSkill(player, skillId);
            if (state.BeastCompanion.Effect != gem.Effect
                || !BeastCompanionAdmissionCurrent(player, state.BeastCompanion, skillId))
                return false;
        }
        if (SkillsFor(player).EffectId(gem.Effect) == BodyswapSacrificeEffect
            && state.PlacedAdmission is null && !IsTotemSkill(player, skillId)
            && (state.BodyswapTarget = BodyswapSacrificeTarget(player, state.From, state.To, state.TargetId, AreaTime(player))) is null)
        {
            await SendPlayerMana(player, "Bodyswap of Sacrifice: no valid target");
            return false;
        }
        state.VaalCast = SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is not null;
        if (state.PlacedAdmission is { } placedPreflight && (!PlacedCastAdmissionCurrent(player, placedPreflight)
            || placedPreflight.Mine && state.CooldownUse?.Paid is null
                && !CanReserveMineThrow(player, skillId, SupportedSkill(player, skillId))))
            return false;
        if (state.VaalCast && (state.VaalUse = ExecuteVaalUse(player, skillId, gem.Effect)) is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: no executable paid Vaal admission");
            return false;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == ApproachingFlamesEffect
            && (InTown(player) || SupportedSkill(player, skillId).WornGrant is not { EffectId: ApproachingFlamesEffect } flameSource
                || !FlameSourceCurrent(player, flameSource)))
            return false;
        state.ShieldCharge = gem.Name is not null && ShieldChargeBonusPct(player, skillId, gem.Effect) != 0;
        if (state.CooldownUse is null && RetaliationOpportunity(SkillsFor(player).EffectId(gem.Effect)) is not null
            && !TryBeginSkillCooldownUse(player, skillId, gem.Effect, CooldownForSkill(player, skillId),
                instant: false, () => { }, out state.CooldownUse, state.ActionToken))
            return false;
        // Eligible uses arrive with their one original preflight reservation. Never reserve again after an await.
        if (state.CooldownUse is not null)
        {
            if (!state.CooldownUse.TryExecute(player, gem.Effect)) return false;
            if (!state.CooldownUse.Instant)
            {
                if (UsesProjectileRuntime(gem.Effect) || context.Leap is not null || state.ShieldCharge)
                    ProjectilesFor(player).Enqueue(() => SendNativeCooldownRefresh(player));
                else
                    await SendNativeCooldownRefresh(player);
            }
            if (!state.Current()) return false;
        }
        else if (gem.Name is not null && CooldownForSkill(player, skillId) is not null)
            return false;
        // Multi-use and unsupported cooldown mechanics retain their existing raw-deadline behavior.
        else if (gem.Name is not null && SkillsFor(player).CooldownMs(gem.Effect, gem.Level) is int cooldown and > 0)
        {
            double now = AreaTime(player);
            int key = CooldownKey(player, gem.Effect, skillId);
            double readyAt = player.SkillReadyAt.GetValueOrDefault(key);
            if (now >= readyAt)
            {
                player.SkillReadyAt[key] = now + cooldown / 1000.0;
                player.SingleUseCooldowns.Remove(key);
            }
            if (now < readyAt)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: on cooldown for {(readyAt - now) * 1000:0} ms more");
                return false;
            }
        }
        return null;
    }

    static async Task<bool?> TryDispatchEarlyGemCastAsync(GemCastExecutionState state)
    {
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;

        if (gem.Name is not null && BannerAuraRow(SkillsFor(player).EffectId(gem.Effect)) != 0)
        {
            var (accepted, activated) = await ToggleBanner(player, skillId, state.Current);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
            }
            return accepted;
        }
        if (gem.Name is not null && CooldownTriggerController(SkillsFor(player).EffectId(gem.Effect)) != 0)
        {
            var (accepted, activated) = await ToggleCooldownTrigger(player, skillId, state.Current);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
            }
            return accepted;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == ApproachingFlamesEffect)
        {
            var (accepted, activated) = await ToggleApproachingFlames(player, skillId, state.Current);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
            }
            return accepted;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == UnhingeEffect)
        {
            var (accepted, activated) = await ToggleUnhingedWithActivation(player, skillId, gem.Effect, state.Current);
            if (accepted) RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
            return accepted;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == MadnessEffect)
        {
            var (accepted, activated) = await ToggleMadnessWithActivation(player, skillId, gem.Effect, state.Current, state.CooldownUse);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
            }
            return accepted;
        }
        // Paid Vaal admission already reserved this swing atomically with its cost, before the native echo.
        if (state.CooldownUse?.Attack is { } admittedAttack
            && (admittedAttack.Skill != skillId || state.CooldownUse.Effect != gem.Effect))
            return false;
        // A trapped or mined attack is a throw: it neither waits for the weapon's attack time nor reserves it.
        if (state.VaalUse is null && state.CooldownUse?.Attack is null && gem.Name is not null
            && !IsTotemSkill(player, skillId) && SkillsFor(player).IsAttack(gem.Effect)
            && PlacedKind(SupportedSkill(player, skillId)) is { Trap: false, Mine: false })
        {
            double duration = ShieldWeapon(player, skillId) is { } shieldWeapon
                ? SupportedOffHandAttackSeconds(player, skillId, shieldWeapon)
                : PreBypassOrAttackSeconds(player, skillId, state.Sequence, state.CooldownUse, starting: true);
            if (!player.Connection.LockstepClient && IsWhirlingBlades(SkillsFor(player).EffectId(gem.Effect)))
            {
                var wbLanding = state.ActionToken is not null || state.Context.MovedByCast
                    ? state.To
                    : MovementLanding(player, gem.Effect, state.From, state.To, skillId, state.Context.Flags);
                duration = WhirlingBladesDuration(duration, state.From, wbLanding);
            }
            double now = state.Context.SwingAt ?? AreaTime(player);
            double next = player.NextAttackAt;
            bool ready = AttackReadyAt(player, now, next, duration);
            if (ready)
            {
                state.ReservedNextAttackAt = next;
                player.NextAttackAt = AttackTiming.After(now, next, duration);
            }
            if (!ready)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: ignored, {next - now:0.000} s before the next attack (t={now:0.000})");
                return false;
            }
        }
        // A link gem (Soul Link …) links its target at the end of its cast; it has no upfront cost, only its cost over time.
        if (gem.Name is not null && IsLinkSkill(player, gem.Effect))
        {
            state.RecordSpellWindup();
            if (!await CastLink(player, skillId, gem.Effect, state.TargetId, state.Current)) return false;
            TryTriggerBrineTorrent(player, skillId, gem.Effect, state.To, AreaTime(player));
            return true;
        }
        if (state.PlacedAdmission is null && !state.VaalCast && gem.Name is not null
            && PlacedKind(SupportedSkill(player, skillId)) is { Trap: false, Mine: false }
            && SkillsFor(player).EffectId(gem.Effect) != BloodSacramentEffect
            && SupportedReservationCost(player, skillId) is { } reservation)
        {
            if (!state.Current()) return false;
            bool accepted;
            bool activated = true;
            string? effectId = SkillsFor(player).EffectId(gem.Effect);
            if (StanceCatalog.IsSource(effectId))
            {
                if (state.CooldownUse?.Stance is not { } stanceUse) return false;
                accepted = await PublishStanceUse(player, stanceUse, gem.Name);
            }
            else if (effectId == PetrifiedBlood.EffectId)
            {
                activated = !player.PetrifiedBlood.Active;
                accepted = await TogglePetrifiedBlood(player, skillId, gem.Effect, gem.Name, reservation,
                    SupportedSkill(player, skillId).Level, SupportedSkill(player, skillId).Quality);
            }
            else if (IsCraftedAspectEffect(effectId))
            {
                activated = !CraftedAspectActive(player, effectId!);
                accepted = await ToggleCraftedAspect(player, skillId, gem.Effect, gem.Name, reservation);
            }
            else if (effectId == ThirstForBloodEffect)
            {
                activated = !ThirstForBloodActive(player);
                accepted = await ToggleThirstForBlood(player, skillId, gem.Effect, gem.Name, reservation);
            }
            else
            {
                if (effectId == "TemporalRift")
                {
                    state.RecordSpellWindup();
                    if (state.Context.TriggeredCurrent is null && !state.Context.LocationInstant
                        && state.SpellCastMs is int castMs and > 0)
                    {
                        await AreaDelay(player, castMs / 1000d);
                        await WhilePaused(player);
                        if (!state.Current()) return false;
                    }
                }
                activated = effectId == "TemporalRift" || !player.Auras.ContainsKey(skillId);
                accepted = await ToggleAura(player, skillId, gem.Effect, gem.Name, reservation,
                    SupportedSkill(player, skillId).Level, SupportedSkill(player, skillId).Quality);
                if (accepted)
                {
                    if (effectId == "TemporalRift" && state.CooldownUse?.Instant != true)
                        RecordNonInstantSpellUseLocked(player, gem.Effect, AreaTime(player));
                    RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
                }
                return accepted;
            }
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, state.To, activated, skillId);
            }
            return accepted;
        }
        state.Dash = gem.Name is not null && IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect));
        if (state.Dash && !TryDashLanding(player, gem.Effect, state.To, out state.DashFrom, out state.DashTo,
            skill: skillId, flags: state.Context.Flags))
            return false;
        state.CriticalRoll = state.VaalUse?.CriticalRoll;
        return null;
    }

    static bool TryPayGemSkillCostLocked(GemCastExecutionState state, ref PlayerStatScope castScope,
        out uint cost, out uint lifeCost)
    {
        var player = state.Player;
        var context = state.Context;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        cost = 0;
        lifeCost = 0;

        bool paid;
        int? channelWalk = ChannelWalkPercent(player, skillId, gem.Effect);
        {
            if (!state.Current()) return false;
            if (state.Dash && !TryDashLanding(player, gem.Effect, state.To, out state.DashFrom, out state.DashTo,
                skill: skillId, flags: context.Flags))
                return false;
            // Dispose the pre-payment scope before opening the fresh post-payment scope so disposing on
            // lifeCost > 0 does not fall back to pre-payment stats, while lifeCost == 0 reuses this snapshot.
            castScope.Dispose();
            state.PostPaymentScope = new PlayerStatScope(player, fresh: true);
            var paymentGem = SupportedSkill(player, skillId);
            if (state.PlacedAdmission is { } admission)
            {
                if (!PlacedCastAdmissionCurrentLocked(player, admission, paymentGem)) return false;
            }
            else
            {
                var currentKind = PlacedKind(paymentGem);
                if (currentKind.Trap || currentKind.Mine) return false;
            }
            if (player.BladefallTrarthus is not null && state.PlacedAdmission is null
                && IsBladefallTrarthus(gem.Effect) && !IsTotemSkill(player, skillId)) return false;
            // A cooldown use paid when it was accepted (TryBeginCooldownUseCore) is not paid again.
            if (state.CooldownUse?.Paid is { } prepaid) (paid, cost, lifeCost) = (true, prepaid.Mana, prepaid.Life);
            else
            {
                if (state.PlacedAdmission is { Mine: true } && !CanReserveMineThrow(player, skillId, paymentGem))
                    return false;
                paid = PayMana(player, skillId, out cost, out lifeCost);
            }
            if (paid && state.Dash) player.Walk.TeleportForSkill(state.DashTo.X, state.DashTo.Y, ProjectileWorldTime(player));
            if (paid)
            {
                bool stunImmuneUntilContact = paymentGem.Stats.GetValueOrDefault(Stat.SkillCannotBeStunnedBeforeContactPoint) != 0;
                if (state.PlacedAdmission is null && stunImmuneUntilContact && !IsTotemSkill(player, skillId))
                {
                    double activeAt = AreaTime(player);
                    double duration = context.LocationInstant ? FrameSeconds
                        : state.SpellCastMs is int castMs && castMs > 0 ? castMs / 1000d : SupportedAttackSeconds(player, skillId);
                    double until = activeAt + Math.Max(FrameSeconds, duration);
                    var skills = SkillsFor(player);
                    if (skills.IsWarcry(gem.Effect))
                        until = activeAt + WarcryCastSeconds(player, gem.Effect, AreaPlayerStats(player), paymentGem.Stats);
                    else if (!context.LocationInstant && skills.IsAttack(gem.Effect))
                        until = (context.SwingAt ?? state.CooldownUse?.Attack?.At ?? activeAt)
                            + GemAttackContactDelay(player, gem.Effect, SupportedAttackSeconds(player, skillId, state.Sequence), out _, out _);
                    else if (!context.LocationInstant)
                        until = activeAt + duration
                            * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
                    RetaliationWindups.AddOrUpdate(player, new(state.Action, player.ActionInterruptionGeneration,
                        player.ProjectileEpoch, until));
                }
                state.RecordSpellWindup();
                if (!context.LocationInstant && state.PlacedAdmission is null)
                {
                    if (state.Spell)
                    {
                        state.PactSpell = TakeGhorrSpell(player, skillId, paymentGem);
                        state.BeidatSpell = TakeBeidatSpell(player, skillId, paymentGem);
                    }
                    if (paymentGem.Stats.GetValueOrDefault(Stat.VirtualSkillGainsIntensity) != 0) state.PaidIntensity = paymentGem;
                    if (paymentGem.Stats.GetValueOrDefault(Stat.SupportMomentumMaxStacks) > 0
                        && !IsTotemSkill(player, skillId)) state.PaidMomentum = paymentGem;
                }
                state.CriticalRoll = CaptureSkillCriticalRoll(player, skillId, state.CooldownUse?.RetaliationCritical == true);
                // Reserve the whole paid use before cost publication can yield to another held input.
                if (state.PlacedAdmission is null && !IsTotemSkill(player, skillId) && SkillsFor(player).IsAttack(gem.Effect)
                    && !SkillsFor(player).IsChannelled(gem.Effect) && !state.ShieldCharge)
                {
                    double? pairBase = state.ReservedNextAttackAt ?? state.CooldownUse?.Attack?.At;
                    if (pairBase is double previous && SkillsFor(player).EffectId(gem.Effect) == "DoubleStrikeAltY")
                        state.DoubleStrikePairs = BeginDoubleStrikeUse(player, skillId, paymentGem, state.Sequence,
                            state.CooldownUse?.Attack?.At ?? context.SwingAt ?? AreaTime(player), previous);
                    if (state.DoubleStrikePairs is null)
                        ReserveMeleeRepeats(player, skillId, PreBypassOrAttackSeconds(player, skillId, state.Sequence, state.CooldownUse, starting: false));
                }
            }
            if (paid && cost > 0)
                RecordPaidBowAttackLocked(player, skillId, paymentGem, cost, state.To);
            if (paid && state.BeastCompanion is { } beast)
                QueueBeastCompanionLocked(player, beast, skillId, state.ActionToken);
            if (paid && Supports.Of(gem.Effect)?.Types.Contains(47) == true && !IsTotemSkill(player, skillId))
                BeginPaidGemChannelLocked(state, paymentGem, channelWalk, cost);
            // Capture at paid admission, before output or release scheduling can catch up other hits.
            state.RecoveryGeneration = player.ActionInterruptionGeneration;
        }
        if (!paid)
        {
            if (state.ReservedNextAttackAt is double prevNext) player.NextAttackAt = prevNext;
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: not enough mana or life " +
                $"({player.PlayerMana} < {cost}, {player.PlayerLife} life for {lifeCost})");
            return false;
        }
        return true;
    }

    static async Task<bool?> ActivatePaidGemCastAsync(GemCastExecutionState state)
    {
        var player = state.Player;
        var context = state.Context;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        bool bladefall = state.PlacedAdmission is null && !context.LocationInstant && gem.Name is not null
            && IsBladefallTrarthus(gem.Effect) && !IsTotemSkill(player, skillId);
        if (!bladefall && gem.Name is not null) ChargesOnSkillUse(player, gem.Effect, state.VaalCast, state.To, skillId);
        if (state.VaalCast)
        {
            state.RecoveryGeneration = state.VaalUse!.RecoveryGeneration;
            if (state.Current())
            {
                state.RecordSpellWindup();
                if (SkillsFor(player).EffectId(gem.Effect) == VaalBladeFlurryEffect)
                    lock (LevelUpdatesFor(player).Gate)
                    {
                        var source = SupportedSkill(player, skillId);
                        state.ChannelGeneration = BeginPaidChannel(player, skillId, gem.Effect, state.Action, state.Sequence);
                        BeginBladeFlurry(player, source, skillId, state.Action, state.ChannelGeneration.Value,
                            state.Sequence, state.To, state.VaalUse);
                        if (player.PaidChannel is { } paidChannel)
                            CaptureChannelHitSupport(player, paidChannel, source, ItemsOf(player));
                        if (SupportedChannelSeconds(player, skillId) is double duration)
                            RecordActiveSkillImmunity(player, state.Action, source.Stats, AreaTime(player), duration, effect: gem.Effect);
                        player.LockstepChannelAimPending = false;
                        player.LastLockstepChannelAim = null;
                    }
            }
            await PublishVaalUse(player, state.VaalUse);
            if (state.Current() && OnslaughtOnVaalUse(player)) await SendKillOnslaught(player);
        }
        if (!state.Current() || gem.Name is not null && GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null)
        {
            AbortStartedChannel(player, state.ChannelGeneration);
            return false;
        }
        if (!PlacedCastFamilyCurrent(player, skillId, state.PlacedAdmission))
        {
            AbortStartedChannel(player, state.ChannelGeneration);
            return false;
        }
        if (!context.LocationInstant && gem.Name is not null && state.PlacedAdmission is null)
        {
            if (bladefall)
            {
                if (context.TriggeredCurrent?.Invoke() == false || !TryActivateBladefall(player, skillId, out uint drain))
                    return false;
                state.PaidMana += drain;
                ChargesOnSkillUse(player, gem.Effect, state.VaalCast, state.To, skillId);
            }
            if (RecordAcceptedGemUse(player, gem.Effect, state.To, manualSkill: skillId, criticalRoll: state.CriticalRoll,
                    triggered: context.TriggeredCurrent is not null, manaCost: state.PaidMana) is { } origin)
                state.From = origin;
            if (player.PlayerLife == 0)
            {
                AbortStartedChannel(player, state.ChannelGeneration);
                return true;
            }
            if (player.ProjectileRuntime is { Active: true } stormRuntime)
            {
                lock (LevelUpdatesFor(player).Gate)
                    if (stormRuntime.HasStormOrb(player.Id) && !IsTotemSkill(player, skillId))
                        stormRuntime.StormOrbOnLightningUse(gem.Effect, AreaTime(player));
            }
            if (state.Spell && state.CooldownUse?.Instant != true && !SkillsFor(player).IsInstant(gem.Effect)
                && !IsTotemSkill(player, skillId))
                RecordNonInstantSpellUseLocked(player, gem.Effect, AreaTime(player));
            NoteGemAttackUse(player, skillId, gem.Effect, state.To);
            if (!state.VaalCast && !IsTotemSkill(player, skillId) && IsTawhoaEligibleSkill(player, gem.Effect))
                using (ProjectileMutation(player, advance: false))
                    TryTriggerTawhoasChosenLocked(player, skillId, state.From, state.To, state.TargetId, ProjectileWorldTime(player));
            PhaseRunOnSkillUse(player, skillId);
            WitheringStepOnSkillUse(player, skillId);
        }
        return null;
    }

    static void BeginPaidGemChannelLocked(GemCastExecutionState state, SupportedGem paymentGem, int? channelWalk, uint cost)
    {
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        bool bladeFlurry = IsBladeFlurry(player, gem.Effect);
        bool chargedDash = IsChargedDash(player, gem.Effect);
        lock (LevelUpdatesFor(player).Gate)
        {
            state.ChannelGeneration = BeginPaidChannel(player, skillId, gem.Effect, state.Action, state.Sequence);
            DeferPaidChannelCooldown(player, paymentGem, state.CooldownUse);
            if (player.PaidChannel is { } paidChannel)
                CaptureChannelHitSupport(player, paidChannel, paymentGem, ItemsOf(player));
            if (IsDivineIre(player, gem.Effect))
                BeginDivineIre(player, skillId, state.Sequence, paymentGem, state.ChannelGeneration.Value, state.Action, state.To);
            if (IsStormbind(player, gem.Effect))
                BeginStormbind(player, paymentGem, gem, state.Sequence, state.ChannelGeneration.Value, state.Action, state.To, cost);
            string? aimedEffect = SkillsFor(player).EffectId(gem.Effect);
            if (aimedEffect == WitherEffect)
                WitherChannels.AddOrUpdate(player, new(skillId, state.ChannelGeneration.Value, state.To));
            if (IsAimedPulseEffect(aimedEffect))
                AimedPulseChannels.AddOrUpdate(player, new(skillId, state.ChannelGeneration.Value, state.To)
                {
                    Incinerate = IsIncinerate(aimedEffect) ? BeginIncinerate(player, paymentGem, state.Action) : null,
                    StormBurst = IsStormBurst(aimedEffect)
                        ? BeginStormBurst(player, skillId, state.Sequence, paymentGem, state.Action) : null,
                });
            if (IsFlameblast(aimedEffect))
                BeginFlameblast(player, paymentGem, skillId, state.Action, state.ChannelGeneration.Value, state.Sequence, state.To);
            if (IsDeathWish(aimedEffect))
                BeginDeathWish(player, paymentGem, skillId, state.Action, state.ChannelGeneration.Value, state.Sequence);
            if (bladeFlurry)
                BeginBladeFlurry(player, paymentGem, skillId, state.Action, state.ChannelGeneration.Value, state.Sequence, state.To);
            if (chargedDash)
                BeginChargedDash(player, paymentGem, skillId, state.Sequence, state.Action, state.ChannelGeneration.Value,
                    player.Walk.Position(AreaTime(player)), state.To, AreaTime(player), state.CriticalRoll);
            if (state.PaidMomentum is { } channelMomentum)
            {
                GainMomentumOnUse(player, skillId, channelMomentum, state.Action, state.ChannelGeneration, AreaTime(player));
                state.PaidMomentum = null;
            }
            bool walkChanges = channelWalk is not null || player.ChannelMovement.Skill != 0;
            double at = player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame
                ? frame.Start : AreaTime(player);
            player.ChannelMovement = channelWalk is int walkPercent ? (skillId, walkPercent) : default;
            BeginCycloneStages(player, skillId, paymentGem, state.Action, state.ChannelGeneration.Value, at);
            if (player.ChannelMovement.Skill != 0) SyncCycloneMovementStats(player, at);
            else if (walkChanges) player.ApplyMovementSpeedAt(at);
            if (IsMovingChannel(player, gem.Effect) && !player.Connection.LockstepClient)
            {
                // A lockstep client's first path waits for the next frame's start (RepathLockstepCyclone).
                ChannelAimedAt(player, state.To.X, state.To.Y, at);
            }
        }
        player.LastLockstepChannelAim = null;
        player.LastLockstepChannelSentAim = null;
        player.LockstepChannelAimPending = HeldLockstepAimedChannel(player);
        if (IsMovingChannel(player, gem.Effect) && player.Connection.LockstepClient)
        {
            double at = player.Connection.LockstepFrame?.Start ?? AreaTime(player);
            // Due at the next frame's start, then every 100 ms from this one.
            player.LastLockstepChannelAim = (state.To, at - CycloneRepathInterval);
            player.LastLockstepChannelSentAim = state.To;
            player.LockstepChannelAimPending = false;
        }
        if (bladeFlurry || chargedDash
            || GolemStat(SupportedSkill(player, skillId).Stats, Stat.CastWhileChannellingTimeMs) > 0)
            BeginChannelTriggers(player, ProjectilesFor(player), skillId,
                state.Action, player.ChannelGeneration, state.To, AreaTime(player));
    }

    static async Task<bool> DispatchGemSkillDeliveryAsync(GemCastExecutionState state, IntensityCast? intensity)
    {
        var player = state.Player;
        var context = state.Context;
        ushort skillId = state.SkillId;
        var gem = state.Gem;

        bool CompleteSupportedUse(bool accepted)
        {
            if (!accepted) return false;
            intensity?.Complete();
            if (state.PaidMomentum is { } momentum)
            {
                double now = AreaTime(player);
                bool movedDuringUse = context.MovedByCast || (context.Leap is not null && context.Leap.Landing != context.Leap.From)
                    || player.Walk.ObserveTravel(now) != state.MomentumTravel;
                GainMomentumOnUse(player, skillId, momentum, state.Action, state.ChannelGeneration, now, movedDuringUse);
            }
            return true;
        }

        if (state.BeastCompanion is not null) return true;
        if (state.ChannelGeneration is not null)
        {
            if (!state.Current()) { AbortStartedChannel(player, state.ChannelGeneration); return false; }
            if (SupportedChannelSeconds(player, skillId) is not double interval)
            { AbortStartedChannel(player, state.ChannelGeneration); return false; }
            double firstInterval = IsSnipe(gem.Effect) ? interval / 2 : IsIncinerate(SkillsFor(player).EffectId(gem.Effect))
                ? interval * IncinerateFirstStageFraction : interval;
            player.NextChannelHitAt = AreaTime(player) + firstInterval;
            _ = RunChannel(player, skillId, gem, state.Action, state.To, initialCostPaid: true);
            if (IsDivineIre(player, gem.Effect) || IsStormbind(player, gem.Effect)
                || IsFlameblast(SkillsFor(player).EffectId(gem.Effect))
                || IsDeathWish(SkillsFor(player).EffectId(gem.Effect))
                || SkillsFor(player).EffectId(gem.Effect) == VaalBladeFlurryEffect
                || IsAimedPulseEffect(SkillsFor(player).EffectId(gem.Effect)))
            {
                _ = GameEvents.RunSkillCast(player, SkillsFor(player).EffectId(gem.Effect), skillId, state.From,
                    () => !player.Closed && PlayerActionCurrent(player, state.Action) && state.Current());
                return CompleteSupportedUse(true);
            }
            if (SkillsFor(player).EffectId(gem.Effect) == WitherEffect)
            {
                using (ProjectileMutation(player))
                {
                    if (!state.Current()) return false;
                    WitherPulseLocked(player, SupportedSkill(player, skillId), state.To, AreaTime(player));
                }
                return CompleteSupportedUse(true);
            }
            if (IsChargedDash(player, gem.Effect))
            {
                if (SkillsFor(player).IsTravel(gem.Effect))
                {
                    QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel);
                    LoyaltyTravelSkillTriggered(player);
                }
                return CompleteSupportedUse(true);
            }
        }
        // The instant's two areas are resolved at the endpoints accepted by the outgoing movement record.
        if (context.LocationInstant) return true;
        if (gem.Name is not null && IsMineDetonation(SkillsFor(player).EffectId(gem.Effect)))
        {
            using (ProjectileMutation(player, advance: false))
            {
                if (!CanDetonateMines(player)) return false;
                if (!context.DeferMineDetonation) DetonateMinesLocked(player, AreaTime(player), state.To, skillId);
            }
            return true;
        }
        if (state.PlacedAdmission is { } placed)
            return await PlaceSkill(player, TryTriggerSocketedFlameDash(player, skillId, gem.Effect, state.To) ?? state.From,
                state.To, placed, state.RecoveryGeneration, state.Current, state.VaalUse,
                state.PaidMana, context.TriggeredCurrent is not null, state.CooldownUse);
        if (gem.Name is not null)
        {
            if (SkillsFor(player).IsTravel(gem.Effect)) { QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel); LoyaltyTravelSkillTriggered(player); }
            if (SkillsFor(player).IsGuard(gem.Effect)) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Guard);
        }
        // The Portal skill: a town portal, as the Portal Scroll's, once its cast (2.5 s) is over.
        if (state.ActionToken is not null && !PlayerActionCurrent(player, state.Action)) return false;
        if (gem.Name is not null)
            foreach (var handler in GameEvents.SkillCastAt.For(player))
                if (handler(player, SkillsFor(player).EffectId(gem.Effect), skillId, state.To,
                    () => !player.Closed && PlayerActionCurrent(player, state.Action) && state.Current()) is { } accepted)
                    return CompleteSupportedUse(accepted);
        if (gem.Name is not null && GameEvents.RunSkillCast(player, SkillsFor(player).EffectId(gem.Effect), skillId, state.From,
                () => !player.Closed && PlayerActionCurrent(player, state.Action) && state.Current()) is { } taken)
            return CompleteSupportedUse(taken);
        if (gem.Name is not null && CurseCatalog.All.ContainsKey(SkillsFor(player).EffectId(gem.Effect) ?? "")
            && !IsTotemSkill(player, skillId))
            return CompleteSupportedUse(await CastCurse(player, skillId, state.To, state.TargetId, state.RecoveryGeneration, state.Current));
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && IsVaalMinion(SkillsFor(player).EffectId(gem.Effect)))
            return await RepeatSummonCast(player, skillId, state.RecoveryGeneration, state.Current, false,
                () => ReleaseVaalMinions(player, skillId, state.To, state.Current, state.TargetId));
        if (gem.Name is not null && MinionUtility(SkillsFor(player).EffectId(gem.Effect)) && !IsTotemSkill(player, skillId))
            return await CastMinionUtility(player, skillId, state.To, state.TargetId, state.RecoveryGeneration, state.Current);
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && GolemData.Find(SkillsFor(player).EffectId(gem.Effect)) is { } golem)
            return await CastGolem(player, skillId, golem, state.To, state.RecoveryGeneration, state.Current);
        if (state.BodyswapTarget is not null && state.SpellCastMs is int bodyswapCast)
            return CompleteSupportedUse(ScheduleBodyswapSacrifice(player, gem, state.BodyswapTarget, bodyswapCast, state.Sequence,
                context.SwingAt, state.RecoveryGeneration, state.Current, state.CriticalRoll, state.VaalUse?.PactDamageMore ?? 1));
        if (gem.Name is not null && !IsTotemSkill(player, skillId)
            && IsLightningWarpEffect(SkillsFor(player).EffectId(gem.Effect)))
            return CompleteSupportedUse(ScheduleLightningWarp(player, gem, state.To, state.Current, state.CriticalRoll, state.VaalUse?.PactDamageMore ?? 1));
        if (gem.Name is not null && state.SpellCastMs is int warpCast && SkillsFor(player).EffectId(gem.Effect) == IllusoryWarpEffect)
            return CompleteSupportedUse(ScheduleIllusoryWarp(player, skillId, gem.Effect, state.To, warpCast, context.SwingAt, state.Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == MistyReflectionEffect)
            return CompleteSupportedUse(context.MovedByCast && await CreateMistyReflection(player, skillId, state.From, state.TotemPlacementCurrent));
        if (state.CorporealTarget is { } body && state.SpellCastMs is int corporealCast)
            return CompleteSupportedUse(ScheduleCorpseBodyswap(player, gem, body, corporealCast, state.Sequence,
                context.SwingAt, state.RecoveryGeneration, state.Current, state.CriticalRoll));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == DarkEffigyEffect)
            return await RepeatSummonCast(player, skillId, state.RecoveryGeneration, state.TotemPlacementCurrent, triggered: false,
                () => ReleaseDarkEffigy(player, skillId, state.To, state.TotemPlacementCurrent));
        if (state.RavenousCorpse is { } food)
            return CompleteSupportedUse(await RepeatSummonCast(player, skillId, state.RecoveryGeneration, state.TotemPlacementCurrent, triggered: false,
                () => Task.FromResult(ReleaseRavenous(player, skillId, food, state.TotemPlacementCurrent))));
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && SkillsFor(player).EffectId(gem.Effect) == AfflictionEffect)
            return CompleteSupportedUse(await RepeatSummonCast(player, skillId, state.RecoveryGeneration, state.TotemPlacementCurrent, triggered: false,
                () => Task.FromResult(ReleaseAffliction(player, SupportedSkill(player, skillId), state.To, state.TotemPlacementCurrent))));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == ShaperMemoryEffect)
            return CompleteSupportedUse(await CastShaperMemory(player, skillId, state.To, state.Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == PetrificationStatueEffect)
            return CompleteSupportedUse(await CastPetrificationStatue(player, skillId, state.To, state.Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == QueensDemandEffect && state.SpellCastMs is int queenCast)
            return CompleteSupportedUse(ScheduleQueensDemand(player, skillId, state.To, queenCast,
                context.SwingAt ?? AreaTime(player), state.RecoveryGeneration, state.Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) is string sentinel
            && IsSentinelOfRadianceSkill(sentinel) && !IsTotemSkill(player, skillId))
            return await RepeatSummonCast(player, skillId, state.RecoveryGeneration, state.TotemPlacementCurrent, false,
                async () => await SummonSentinelOfRadianceAsync(player, skillId, sentinel, state.To, state.TotemPlacementCurrent) != 0);
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && SummonData.Find(SkillsFor(player).EffectId(gem.Effect)) is { } summon)
        {
            var at = context.TriggeredCurrent is null && summon.Family is "RagingSpirit" or "HolyRelic"
                ? state.From : state.To;
            return await CastSummon(player, skillId, summon, at, state.TargetId, state.RecoveryGeneration, state.TotemPlacementCurrent,
                plannedCorpse: state.PlannedCorpse,
                walkTo: context.TriggeredCurrent is null && summon.Family == "RagingSpirit" ? state.To : null);
        }
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && IsDesecrateEffect(SkillsFor(player).EffectId(gem.Effect)))
            return CompleteSupportedUse(await Desecrate(player, skillId, state.To, state.Current));
        if (gem.Name is not null && IsTotemSkill(player, skillId)
            && TotemVariety(player, skillId, gem.Effect, SupportedSkill(player, skillId).Stats) is { } totem)
        {
            _ = PlaceTotem(player, skillId, gem.Effect, gem.Level, totem,
                TotemPlacementPoint(player, skillId, state.From, state.To), state.TotemPlacementCurrent,
                state.VaalUse?.TotemPlacements ?? state.CooldownUse?.TotemPlacements ?? TotemsPerUse(player, skillId));
            return true;
        }
        if (gem.Name is not null && UseWarcryInstance(player, skillId, gem.Effect, state.To)) return true;
        if (gem.Name is not null && IsBrandSkill(player, gem.Effect))
            return CompleteSupportedUse(await CastBrand(player, skillId, gem, state.From, state.To, state.RecoveryGeneration, state.Current, state.CriticalRoll));
        if (gem.Name is not null && IsBrandRecall(player, gem.Effect))
            return CompleteSupportedUse(await CastBrandRecall(player, skillId, gem, state.Current));
        if (gem.Name is not null && IsBrandsurge(player, gem.Effect))
            return CompleteSupportedUse(await CastBrandsurge(player, skillId, gem, state.From, state.To, state.RecoveryGeneration, state.Current, state.CriticalRoll));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == CallOfSteelEffect)
            return CompleteSupportedUse(ScheduleCallOfSteel(player, skillId, state.RecoveryGeneration, state.Current));
        if (gem.Name is not null && IsBladefallTrarthus(gem.Effect))
            return CompleteSupportedUse(!IsTotemSkill(player, skillId)); // Started before RecordAcceptedGemUse.
        if (state.VaalUse is not null && SkillsFor(player).EffectId(gem.Effect) == VaalRainOfArrowsEffect)
        {
            double attack = SupportedAttackSeconds(player, skillId, state.Sequence);
            double release = (context.SwingAt ?? AreaTime(player)) + AttackReleaseDelay(AttackContactDelay(player, attack, false));
            return CompleteSupportedUse(ProjectilesFor(player).ScheduleVaalRainOfArrows(gem, state.To, state.Sequence, release,
                () => state.Current() && player.ActionInterruptionGeneration == state.RecoveryGeneration, state.VaalUse));
        }
        if (state.VaalUse?.FireSacrifice is not null)
        {
            StartVaalRighteousFire(player, state.VaalUse);
            return CompleteSupportedUse(true);
        }
        if (state.VaalUse is not null && SkillsFor(player).EffectId(gem.Effect) == VaalArcticArmourEffect)
        {
            StartVaalArcticArmour(player, skillId, CastMs(player, gem.Effect, skillId) ?? SkillsFor(player).CastTimeMs(gem.Effect), AreaTime(player));
            return true;
        }
        if (state.VaalUse is not null && state.SpellCastMs is int arcCast && SkillsFor(player).EffectId(gem.Effect) == VaalArcEffect)
        {
            ScheduleVaalArc(player, gem, state.To, state.TargetId, state.Sequence, arcCast, context.SwingAt ?? AreaTime(player), state.VaalUse, state.Current);
            return CompleteSupportedUse(true);
        }
        if (state.VaalUse is not null && state.SpellCastMs is int vaalFlameCast && SkillsFor(player).EffectId(gem.Effect) == VaalFlameblastEffect)
        {
            ScheduleVaalFlameblast(player, gem, state.To, state.Sequence, vaalFlameCast, context.SwingAt ?? AreaTime(player), state.VaalUse, state.Current);
            return CompleteSupportedUse(true);
        }
        if (state.VaalUse is not null && state.SpellCastMs is int novaCast && SkillsFor(player).EffectId(gem.Effect) == VaalIceNovaEffect)
        {
            double releaseAt = (context.SwingAt ?? AreaTime(player)) + novaCast / 1000d
                * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
            return CompleteSupportedUse(ProjectilesFor(player).ScheduleVaalIceNova(gem, state.Sequence, releaseAt,
                () => state.Current() && player.ActionInterruptionGeneration == state.RecoveryGeneration, state.VaalUse));
        }
        if (state.VaalUse is not null && state.SpellCastMs is int stormCallCast && SkillsFor(player).EffectId(gem.Effect) == VaalStormCallEffect)
        {
            double releaseAt = (context.SwingAt ?? AreaTime(player)) + stormCallCast / 1000d
                * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
            return CompleteSupportedUse(ProjectilesFor(player).ScheduleVaalStormCall(gem, state.To, state.Sequence, releaseAt,
                () => state.Current() && player.ActionInterruptionGeneration == state.RecoveryGeneration, state.VaalUse));
        }
        if (state.VaalUse is not null && state.SpellCastMs is int firestormCast && SkillsFor(player).EffectId(gem.Effect) == VaalFirestormEffect)
        {
            double releaseAt = (context.SwingAt ?? AreaTime(player)) + firestormCast / 1000d
                * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
            return CompleteSupportedUse(ProjectilesFor(player).ScheduleVaalFirestorm(gem, state.From, state.To, state.Sequence, releaseAt,
                () => state.Current() && player.ActionInterruptionGeneration == state.RecoveryGeneration, state.VaalUse));
        }
        if (state.VaalUse is not null && state.SpellCastMs is int vaalBlightCast && SkillsFor(player).EffectId(gem.Effect) == VaalBlightEffect)
        {
            ScheduleVaalBlight(player, gem, state.To, vaalBlightCast, context.SwingAt ?? AreaTime(player), state.VaalUse, state.Current);
            return CompleteSupportedUse(true);
        }
        if (state.VaalUse is not null && SkillsFor(player).EffectId(gem.Effect) == VaalCycloneEffect)
            return CompleteSupportedUse(StartVaalCyclone(player, gem, state.Action, state.Sequence, state.VaalUse, state.Current));
        if (state.VaalUse is not null && SkillsFor(player).EffectId(gem.Effect) == VaalFlickerStrikeEffect)
            return CompleteSupportedUse(StartVaalFlickerStrike(player, gem, state.To, state.TargetId, state.Sequence,
                context.SwingAt ?? AreaTime(player), state.VaalUse, context.MovedByCast, state.Current));
        if (state.VaalUse is not null && SkillsFor(player).EffectId(gem.Effect) == VaalLightningStrikeEffect)
        {
            double attack = SupportedAttackSeconds(player, skillId, state.Sequence);
            double contact = GemAttackContactDelay(player, gem.Effect, attack, out _, out _);
            return CompleteSupportedUse(ProjectilesFor(player).ScheduleVaalLightningStrike(gem, state.To, state.TargetId, state.Sequence,
                (context.SwingAt ?? AreaTime(player)) + contact,
                () => state.Current() && player.ActionInterruptionGeneration == state.RecoveryGeneration, state.VaalUse));
        }
        if (gem.Name is not null && state.VaalUse is not null && VaalImmortalCallSpell(player, gem.Effect))
        {
            var session = ProjectilesFor(player);
            StartVaalImmortalCall(player, session, skillId, AreaTime(player));
            return true;
        }
        if (gem.Name is not null && state.VaalUse is not null && SkillsFor(player).EffectId(gem.Effect) is { } auraEffect
            && TimedVaalAuraBuffRows.TryGetValue(auraEffect, out ushort auraRow))
            return await ActivateTimedVaalAura(player, skillId, auraEffect, auraRow, state.Current);
        if (gem.Name is not null && IsBlessing(SupportedSkill(player, skillId)))
            return ScheduleBlessing(player, skillId, state.RecoveryGeneration, state.Current);
        // The instant action publishes its buff after the skill acknowledgement and before secondary casts.
        bool focus = SkillsFor(player).EffectId(gem.Effect) == FocusEffect;
        if (context.InstantBuffStart is not null && (focus || GuardSpellEffect(SkillsFor(player).EffectId(gem.Effect))))
            return true;
        if (focus)
            return StartFocus(player, skillId, state.To);
        if (state.SpellCastMs is int pactCast && IsPactSkill(player, gem.Effect))
            return CompleteSupportedUse(SchedulePact(player, skillId, state.To == state.From ? null : state.To, pactCast,
                state.RecoveryGeneration, context.SwingAt, state.Current));
        if (state.SpellCastMs is int frozenCast && IsFrozenLegionEffect(SkillsFor(player).EffectId(gem.Effect)))
            return CompleteSupportedUse(ScheduleFrozenLegion(player, gem, state.From, state.To, state.Sequence, frozenCast,
                state.RecoveryGeneration, context.SwingAt, state.CooldownUse, state.Current));
        if (state.SpellCastMs is int bladeCast && SkillsFor(player).EffectId(gem.Effect) == EnergyBladeEffect)
            return CompleteSupportedUse(ScheduleEnergyBlade(player, skillId, gem.Effect, bladeCast,
                state.RecoveryGeneration, context.SwingAt, state.Current));
        // The self buffs a player casts by hand: the guards, Phase Run, Blood Rage.
        if (gem.Name is not null && await CastSelfBuff(player, skillId, gem.Effect,
            cooldownReset: state.CooldownUse?.CooldownReset == true)) return true;
        if (gem.Name is not null && IsRighteousFire(gem.Effect))
            await ActivateRighteousFire(player, skillId, gem.Effect, gem.Level, gem.Quality, gem.Gem);
        else
            await LaunchProjectileForUse(player, context.OnShieldChargeReady, skillId, state.From, state.To, state.RecoveryGeneration,
                state.TargetId, sequence: state.Sequence, actionToken: state.ActionToken, cooldownUse: state.CooldownUse,
                criticalRoll: state.CriticalRoll, channelGeneration: state.ChannelGeneration,
                swingAt: state.CooldownUse?.Attack?.At ?? context.SwingAt, leap: context.Leap,
                previousNextAttackAt: state.ReservedNextAttackAt, doubleStrikePairs: state.DoubleStrikePairs,
                useDamageMore: state.VaalUse?.PactDamageMore ?? LyciaDamageMore(player, skillId, state.ChannelGeneration),
                movedByCast: context.MovedByCast);
        return CompleteSupportedUse(true);
    }
}
