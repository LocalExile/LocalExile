using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static async Task ExecuteAreaSkillHitAsync(SkillCastContext context)
    {
        var state = new AreaHitExecutionState(context);
        state.SharedCastStats = !context.Player.Frames.Running;
        using var sharedCastStats = state.SharedCastStats ? new PlayerStatScope(context.Player) : default;
        IDisposable? conduitCast = null;
        bool unwinding = false;
        try
        {
            // Stage 1: Admission, pre-contact plan, UseOverlay resolution & windup delay
            if (!await PrepareAreaHitPlanAsync(state, hold => conduitCast = hold)) { return; }

            // Stage 2: Contact geometry, delegated skill schedules & target selection
            if (!SelectAreaHitTargetsLocked(state)) { return; }

            // Trarthus already dispatches one breakable hit for the entire volley at contact.
            if (CampaignChests.HasBreakables(state.Player)
                && !(state.Overlay.ScheduledSession is not null && IsBladefallTrarthus(state.Gem.Effect)))
            {
                int breakRadius = state.Cleave is { } cleaveArea ? Math.Max(2, cleaveArea.Radius)
                    : state.ReaveArc is { } reaveArea ? Math.Max(2, reaveArea.Radius)
                    : state.Wave ? Math.Max(2, state.Radius)
                    : state.Radius > 0 ? Math.Max(2, state.Radius)
                    : Math.Max(2, HandMeleeSkillReach(state.Player, state.Gem.Effect, state.Hand, state.Context.Sequence, state.SkillStats, state.Weapon));
                if (state.Overlay.ScheduledSession is { } scheduled)
                {
                    var breakPlayer = state.Player;
                    var centre = state.Centre;
                    var from = state.From;
                    bool fissure = state.Fissure && state.FissureEnd != default;
                    var fissureEnd = state.FissureEnd;
                    bool wave = !fissure && state.Wave && state.WaveLength > 0;
                    var waveEnd = wave
                        ? ((int)Math.Round(from.X + state.WaveDir.X * state.WaveLength),
                           (int)Math.Round(from.Y + state.WaveDir.Y * state.WaveLength))
                        : default;
                    int segmentRadius = Math.Max(fissure ? 3 : 4, state.Radius);
                    scheduled.Enqueue(async () =>
                    {
                        await GameEvents.RunBreakablesHit(breakPlayer, centre, breakRadius);
                        if (fissure)
                            await CampaignChests.BreakablesAlongSegment(breakPlayer, from, fissureEnd, segmentRadius);
                        else if (wave)
                            await CampaignChests.BreakablesAlongSegment(breakPlayer, from, waveEnd, segmentRadius);
                    });
                }
                else
                {
                    await GameEvents.RunBreakablesHit(state.Player, state.Centre, breakRadius);
                    if (state.Fissure && state.FissureEnd != default)
                        await CampaignChests.BreakablesAlongSegment(state.Player, state.From, state.FissureEnd, Math.Max(3, state.Radius));
                    else if (state.Wave && state.WaveLength > 0)
                        await CampaignChests.BreakablesAlongSegment(state.Player, state.From,
                            ((int)Math.Round(state.From.X + state.WaveDir.X * state.WaveLength),
                             (int)Math.Round(state.From.Y + state.WaveDir.Y * state.WaveLength)),
                            Math.Max(4, state.Radius));
                }
            }

            // Stage 3-5: Sweep loop (Snapshot -> Hit -> Delivery), settlement & multi-strike chaining
            await ExecuteSweepLoopAsync(state);
            await SettleSweepAsync(state);
            await FinalizeAreaHitAsync(state);
        }
        catch
        {
            unwinding = true;
            throw;
        }
        finally
        {
            try
            {
                conduitCast?.Dispose();
            }
            finally
            {
                // Not inside the sweep: its wire batch keeps the send gate, which the holder of the flask bar may be waiting for.
                // Only live hits fill this. A scheduled hit must not yield; its session commits the charges.
                await AwaitCritFlasksAsync(state.CritFlasks, unwinding);
            }
        }
    }

    static async Task<bool> PrepareAreaHitPlanAsync(AreaHitExecutionState state, Action<IDisposable?> registerConduit)
    {
        var context = state.Context;
        var overlay = state.Overlay;
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;

        state.PaidVaal = SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null ? null
            : overlay.SavedVaalPayment ?? player.VaalUse;
        state.HitPlan = SkillHitPlan.ForSkill(SkillsFor(player), gem.Effect, gem.Level, gem.Quality);
        if (overlay.TriggeredSpellSource?.CapturedSpellBase is { } capturedBase && state.HitPlan.Kind == SkillHitKind.Spell)
            state.HitPlan = state.HitPlan with { SpellBase = capturedBase };
        state.Spell = state.HitPlan.Kind == SkillHitKind.Spell;
        state.Melee = !state.Spell && (overlay.Melee ?? MeleeAttack(player, gem.Effect));
        state.Attack = state.HitPlan.Kind == SkillHitKind.Attack;
        // A gem melee swing keeps its hit when the player only walks on: the client queues a Move until its clip's
        // cut-in instead of running it, so the Move the server hears first is a queued order, not a replacement.
        state.HoldsItsSwing = context.Repeat == 0 && !state.Spell && !context.Immediate
            && context.ChannelGeneration is null && SkillsFor(player).IsMelee(gem.Effect);
        state.PreservesSwing = context.Repeat == 0
            && (context.StrikeIndex > 0 || overlay.ShieldUse is not null || overlay.Lacerate is not null)
            && !state.Spell && context.ChannelGeneration is null && SkillsFor(player).IsMelee(gem.Effect);
        state.InterruptionGeneration = player.ActionInterruptionGeneration;
        state.Lacerate = overlay.Lacerate;
        state.ShieldUse = overlay.ShieldUse;
        state.RadiusOverride = overlay.RetainedAttack is { MirageProxy: true } smiteProxy
            && overlay.SingleStrikeTarget is not null && IsSmite(gem.Effect)
            ? smiteProxy.Weapon.Range + 4 : overlay.RadiusOverride;
        state.RadiusMore = overlay.RadiusMore;
        state.DamageMore = overlay.DamageMore;
        state.HitAndAilmentMore = overlay.HitAndAilmentMore;
        state.Sacrifice = overlay.Sacrifice;
        state.Discharge = overlay.Discharge;
        state.CryExerted = overlay.CryExerted;
        state.SeismicExerted = overlay.SeismicExerted;
        state.AncestralTargets = overlay.AncestralTargets;
        state.RallyingDamage = overlay.RallyingDamage;

        if (!state.Current()) return false;
        if (context.Repeat > 0 && overlay.RepeatTargets is not null && context.SwingAt is double began)
        {
            await WaitForMeleeRepeat(player, began + context.RepeatDelay);
            if (!state.Current() || !PlayerStateAllowsAction(player)) return false;
            using (ProjectileMutation(player))
            {
                double now = ProjectileWorldTime(player);
                state.From = player.Walk.Position(now);
                (state.TargetId, state.To) = overlay.RepeatTargets.Select(context.Repeat, now);
            }
        }

        using var setupStats = new PlayerStatScope(player);
        var currentGem = SupportedSkill(player, skillId);
        state.AdmittedGem = state.Lacerate?.Source ?? overlay.FlurryRelease?.Source ?? overlay.InfernalBlast?.Source
            ?? overlay.RetainedAttack?.Gem ?? overlay.SuspendedSpell?.Source ?? overlay.TriggeredSpellSource ?? currentGem;
        state.ProxyActor = overlay.RetainedAttack?.ProxyActor
            ?? (overlay.SuspendedSpell is { } mirage ? (mirage.Actor, mirage.Origin ?? state.From) : null);
        state.OwnerContact = state.ProxyActor is null;
        if (overlay.SuspendExtraAreas is not null && state.OwnerContact && context.TriggeredCurrent is null)
            state.SuspendedArt = overlay.RingArt ?? SentSkillStat(player, skillId, Stat.SkillArtVariation, gem.Effect);
        state.LinkedSource = state.OwnerContact && (overlay.RetainedAttack is null && overlay.InfernalBlast is null
            && overlay.FlurryRelease is null && state.Lacerate is null
            || currentGem.Effect == state.AdmittedGem.Effect
            && currentGem.Host == state.AdmittedGem.Host && ReferenceEquals(currentGem.SourceGem, state.AdmittedGem.SourceGem));
        state.CriticalTrigger = state.Spell || !state.LinkedSource ? null : CaptureCriticalTriggerSource(player, skillId);
        state.MeleeKillTrigger = state.Spell || !state.LinkedSource ? null : CaptureMeleeKillTriggerSource(player, skillId);
        state.SkillStats = state.AdmittedGem.Stats;
        if (overlay.RetainedAttack is null && overlay.InfernalBlast is null && state.Sacrifice is null)
            state.Sacrifice = new SacrificeUse(player, skillId, gem.Effect, gem.Gem,
                triggered: context.TriggeredCurrent is not null, captured: currentGem);
        state.MirageProxy = overlay.RetainedAttack?.MirageProxy == true;
        state.PresentAttacker = !state.MirageProxy || overlay.RetainedAttack?.ProxyActor is { } mirageActor
            && player.Area.Monsters.ContainsKey(mirageActor.Id);
        state.ShockwaveSupport = state.LinkedSource && !state.Spell
            && state.SkillStats.GetValueOrDefault(global::Stat.SupportBluntChanceToTriggerShockwaveOnHitPct) > 0;
        state.PyreSupport = state.LinkedSource && !state.Spell && state.SkillStats.GetValueOrDefault(PyreTriggerChance) > 0;
        state.WildStrike = IsWildStrike(gem.Effect);
        if (state.WildStrike && WildStrikeElements.TryGetValue(player, out var choices)
            && choices.TryGetValue(gem.Effect, out var strikeElement))
        {
            state.AdmittedGem = WildStrikeDamageSource(state.AdmittedGem, strikeElement, followup: false);
            state.SkillStats = state.AdmittedGem.Stats;
        }
        // Vaal Heavy Strike's action knocks back its target on contact.
        if (SkillsFor(player).EffectId(gem.Effect) == "VaalHeavyStrike")
            state.SkillStats = new Dictionary<uint, int>(state.SkillStats) { [global::Stat.GlobalKnockback] = 1 };
        state.Retaliation = SkillsFor(player).IsRetaliation(gem.Effect);
        state.DualStrikeBonuses = DualStrikeBonuses.From(state.SkillStats);
        if (state.SkillStat(global::Stat.BaseDealNoDamage) != 0) return false;
        int perChargeDamage = state.SkillStat(global::Stat.ActiveSkillAttackDamagePlusPctFinalPerEnduranceCharge);
        // Normal Tectonic Slam resolves its per-Endurance-Charge area in CommitTectonicSlamLocked before spending on every 3rd slam.
        int perChargeArea = SkillsFor(player).EffectId(gem.Effect) == "TectonicSlam" ? 0
            : state.SkillStat(global::Stat.ActiveSkillAreaOfEffectPlusPctFinalPerEnduranceCharge);
        if (!state.Spell && (perChargeDamage != 0 || perChargeArea != 0))
        {
            int charges = context.CooldownUse?.EnduranceChargesAfterCost ?? EffectiveEnduranceCharges(player);
            state.ChargeAttackMore = Math.Max(0, 1 + perChargeDamage * (double)charges / 100);
            state.ChargeRadius = SkillArea.RadiusMultiplier(ActorScale.Saturate((long)perChargeArea * charges));
        }
        state.HitPlan = ManaStaffHitPlan(player, state.HitPlan, state.SkillStats);
        if (!state.HitPlan.CanHit && (overlay.BaseExtra is null || state.HitPlan.Kind != SkillHitKind.Spell))
        {
            setupStats.Dispose();
            if (IsBane(player, gem.Effect))
                await CastBane(player, skillId, state.AdmittedGem, state.From, state.To, context.Repeat, state.RadiusMore, state.Current);
            else if (ContagionCast(player, skillId, gem.Effect) is { } contagion)
                await CastContagion(player, gem.Effect, skillId, state.From, state.To,
                    contagion with { SpreadAo = ContagionSkinAo(player, gem.Gem) }, context.Repeat, state.RadiusMore,
                    context.ActionToken ?? context.CooldownUse?.ActionToken ?? player.ActionCount, context.CooldownUse?.Instant == true,
                    state.Current);
            if (state.Current()) CastingIntensity(player, skillId)?.Complete();
            return false;
        }
        state.CriticalRoll = overlay.CriticalRoll ?? CaptureSkillCriticalRoll(player, skillId);
        if (state.CryExerted is null)
        {
            var (intimidating, seismicArea, extraStrikes, rallying) = ConsumeMeleeWarcryExertsLocked(player, skillId, gem.Effect,
                state.CriticalRoll,
                eligible: !context.Immediate && context.TriggeredCurrent is null && context.Repeat == 0 && context.ChannelGeneration is null,
                sequence: context.Sequence);
            state.CryExerted = intimidating;
            state.SeismicExerted = seismicArea.HasValue;
            state.AncestralTargets = extraStrikes;
            state.RallyingDamage = rallying;
            if (seismicArea is int area) state.RadiusMore *= SkillArea.RadiusMultiplier(area);
        }
        state.WarcryTriggers = !state.Attack ? null : MeleeWarcryTriggersFor(state.CriticalRoll);
        state.OtherWarcries = (state.SeismicExerted ? 1 : 0) + (state.AncestralTargets > 0 ? 1 : 0)
            + (state.WarcryTriggers?.Count ?? 0) + overlay.ExtraOtherWarcries;
        // Discharge: the charges it spends are counted as the use starts; with none it deals nothing.
        if (state.HitPlan.SpendsCharges) state.Discharge ??= new(RemovableCharges(player));
        if (state.Discharge is not null && state.Discharge.Total == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name}: no removable charges, nothing discharged");
            return false;
        }
        var swingHands = state.Lacerate?.Hand ?? overlay.RetainedAttack?.Hand
            ?? (state.Spell ? AttackHand.Main : AttackHandFor(player, skillId, context.Sequence));
        if (state.Lacerate is null && !context.Immediate && !state.Spell && LacerateEffect(SkillsFor(player).EffectId(gem.Effect)))
            state.Lacerate = StartLacerate(player, state.AdmittedGem, skillId, state.From, state.To, swingHands,
                (context.SwingAt ?? AreaTime(player)) + context.RepeatDelay, state.RadiusMore);
        state.Hand = state.Lacerate?.Hand ?? swingHands;
        state.ItemCriticalTrigger = state.Spell || !state.OwnerContact ? null : CaptureItemCriticalTriggerSource(player, skillId, state.Hand);
        state.Weapon = overlay.RetainedAttack?.Weapon ?? HandWeapon(player, state.Hand);
        state.HandNote = state.Spell ? "" : HandNote(player, state.Hand);
        state.OffCritical = state.Hand != AttackHand.Main && EquippedOffhandWeaponFor(player) is not null
            ? HandWeaponCritical(player, AttackHand.Off) : null;
        state.SwingCritical = state.Hand == AttackHand.Off ? state.OffCritical : null;
        int? castDuration = state.Spell && !context.Immediate ? CastMs(player, gem.Effect, skillId) : 0;
        if (castDuration is null) return false;
        state.AreaAction = SkillsFor(player).ActionHash(gem.Effect);
        state.EffectId = SkillsFor(player).EffectId(gem.Effect);
        state.Bladestorm = !state.Spell && IsBladestorm(state.EffectId);
        state.Swordstorm = !state.Spell && IsSwordstorm(state.EffectId);
        state.CrushingFist = state.AreaAction == CrushingFistAction && overlay.RetainedAttack is null;
        state.FistStartedAt = state.CrushingFist ? context.SwingAt ?? AreaTime(player) : null;
        state.StormPeriod = state.Bladestorm && overlay.RetainedAttack is null
            ? context.StrikeSeconds ?? SupportedAttackSeconds(player, skillId, state.Hand) : null;
        state.OwnSlam = !state.Spell && (context.TriggeredCurrent is null || IsLeapSlam(player, gem.Effect)
            || overlay.RetainedAttack is not null)
            && (state.SkillStat(global::Stat.SupportFissureTriggerFissureOnSlamSkillImpactChancePct) != 0
                || state.SkillStat(global::Stat.SupportCrystalfallChanceToTriggerCrystalfallOnHitPct) != 0)
            && SkillsFor(player).HasType(gem.Effect, "Slam");

        if (state.Lacerate is not null)
        {
            state.ContactClip = state.Lacerate.Clip;
            state.ContactFraction = state.Lacerate.Fraction;
            state.Delay = state.Lacerate.DueAt - (context.SwingAt ?? AreaTime(player));
        }
        else if (state.CrushingFist)
        {
            state.Delay = CrushingFistContactDelay(player, state.Hand,
                context.StrikeSeconds ?? SupportedAttackSeconds(player, skillId, state.Hand),
                out state.FistPlacementDelay, out state.ContactClip, out state.ContactFraction) + context.RepeatDelay;
        }
        else if (overlay.FrostboltNova is not null)
        {
            double seconds = castDuration.Value / 1000d;
            double contact = seconds * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
            state.Delay = Math.Max(.05, contact) + context.Repeat * Math.Max(TickSeconds, seconds) + context.RepeatDelay;
        }
        else
        {
            state.Delay = overlay.RetainedAttack is not null ? 0 : state.Spell
                ? castDuration.Value / 1000.0
                    * (context.Repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject))
                    + context.RepeatDelay
                : (state.AreaAction == HolyHammersAction
                    ? HolyHammersContactDelay(player, context.StrikeSeconds ?? SupportedAttackSeconds(player, skillId, state.Hand),
                        out state.ContactClip, out state.ContactFraction)
                    : GemAttackContactDelay(player, gem.Effect, state.StormPeriod ?? context.StrikeSeconds ?? SupportedAttackSeconds(player, skillId, state.Hand),
                        out state.ContactClip, out state.ContactFraction))
                    + context.RepeatDelay;
        }

        state.FinalSpellRepeat = state.Spell && context.Repeat > 0 && context.Repeat == SpellRepeats(player, skillId, gem.Effect);
        int RepeatAreaStat(uint key) => key == global::Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct
            ? ActorScale.Saturate((long)state.SkillStat(key) + PlayerStat(player, key)) : state.SkillStat(key);
        int repeatArea = state.Spell ? RepeatSpellAreaIncrease(RepeatAreaStat, context.Repeat, state.FinalSpellRepeat) : 0;
        state.AreaStats = WithIncreasedSkillArea(state.SkillStats, ActorScale.Saturate((long)repeatArea + overlay.FistArea));

        state.FlameSurgeBurningMore = state.EffectId == "FlameSurge" ? state.SkillStat(global::Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies) : 0;
        state.FlameSurgeExistingIgnite = state.EffectId == "FlameSurge" ? state.SkillStat(global::Stat.FlameSurgeIgniteDamageAsBurningGroundDamagePct) : 0;
        state.FlameSurgeNewIgnite = state.EffectId == "FlameSurgeAltX" ? state.SkillStat(global::Stat.FlameSurgeBurningGroundOnIgniteDamagePct) : 0;
        state.DivineBlast = state.EffectId is "DivineBlast" or "DivineBlastAltX";
        state.Reave = IsReave(state.EffectId);
        state.InfernalStrike = overlay.InfernalBlast is null && IsInfernalBlow(state.EffectId);
        state.ViperStrike = IsViperStrike(state.EffectId);
        state.Immolation = state.EffectId == "InfernalBlowAltX";
        if (state.InfernalStrike && state.Immolation) state.ImmolationUse = overlay.ImmolationUse ?? new();
        state.PestilentStrike = IsPestilentStrike(state.EffectId);
        state.KatabasisStrike = state.EffectId == "FrostBladesAltX";
        state.FlickerStrike = !state.Spell && state.AreaAction == FlickerStrike.Action;
        state.HolyPath = !state.Spell && !context.Immediate && context.StrikeIndex == 0 && IsConsecratedPath(state.EffectId);
        state.PhaseDamageMore = state.DivineBlast && context.Immediate && overlay.ScheduledSession is not null
            ? Math.Max(0, 1 + state.SkillStat(global::Stat.DiscusSlamDamagePlusPctFinalForShockwave) / 100d)
            : overlay.InfernalBlast is not null ? state.DamageMore : 1;

        if (state.ShieldUse is null && !state.Spell && state.AreaAction == ShieldCrushWaves.Action)
        {
            var shieldStats = SkillAreaStats(player, state.AreaStats, gem.Effect);
            var waves = ShieldCrushWaves.At(state.From, state.To, key => shieldStats.GetValueOrDefault(key), state.RadiusMore);
            var actor = VisualClassFor(player);
            string ao = PlayerAnimatedObject(actor);
            var animation = Animations.ActAnimationEvents(ao, AnimationWeaponProfileFor(player), "ShieldBash", "wave");
            double attackSeconds = SupportedAttackSeconds(player, skillId, state.Hand);
            double start = context.SwingAt ?? AreaTime(player);
            state.ShieldUse = new(waves, reversed: actor.IntegerId == (int)CharacterClass.Templar, start + context.RepeatDelay, attackSeconds, animation);
            state.ContactFraction = state.ShieldUse.Fraction(state.ContactFraction);
            state.ContactClip = state.ShieldUse.Clip ?? state.ContactClip;
            state.Delay = AttackTiming.ContactDelay(attackSeconds, state.ContactFraction, 0) + context.RepeatDelay;
        }
        var shieldWaves = state.ShieldUse?.Waves;
        state.CleaveAttack = !state.Spell && CleaveAttack(state.EffectId);
        state.TumultContact = context.ChannelGeneration is not null && state.EffectId == "CycloneAltX" && state.RadiusOverride is null;
        if (context.ChannelGeneration is int paidGeneration && state.RadiusOverride is null
            && player.PaidChannel is { } paidRadius && paidRadius.Generation == paidGeneration
            && paidRadius.Skill == skillId && paidRadius.Effect == gem.Effect
            && state.SkillStat(global::Stat.LightningTendrilsChannelledBaseRadiusPlusPerSecondWhileChannelling) is > 0 and var radiusPerSecond)
        {
            double elapsed = Math.Max(0, AreaTime(player) - paidRadius.StartedAt);
            int basis = SkillArea.BaseRadius(state.EffectId, key => state.AreaStats.GetValueOrDefault(key));
            int expanded = (int)Math.Min(int.MaxValue, basis + Math.Floor(elapsed * radiusPerSecond));
            state.RadiusOverride = SkillRadius(player, expanded, state.AreaStats, state.Spell, gem.Effect);
        }
        state.Radius = state.TumultContact || state.CleaveAttack ? 0 : state.Lacerate?.Waves.Radius ?? shieldWaves?.CentreRadius
            ?? (int)Math.Round((state.RadiusOverride ?? (state.DivineBlast && !context.Immediate
            ? SkillRadius(player, state.SkillStat(global::Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), state.AreaStats, spell: false, gem.Effect)
            : SkillRadius(player, state.AreaStats, state.Spell, gem.Effect))) * state.RadiusMore * state.ChargeRadius);

        state.Wave = !context.Immediate && !state.Spell && state.AreaAction == GroundSlamWave.Action;
        state.VaalSlam = SkillsFor(player).EffectId(gem.Effect) == "VaalGroundSlam";
        state.VaalSweep = state.EffectId == "VaalSweep";
        state.VaalWave = !context.Immediate && !state.Spell && state.VaalSlam;
        state.Fissure = !context.Immediate && IsVolcanicFissure(gem.Effect);
        state.WaveLength = state.Wave ? GroundSlamWave.Length(state.Radius, state.SkillStats.GetValueOrDefault(global::Stat.ActiveSkillBaseRadiusPlus)) : 0;
        state.WaveCloseDamage = state.Wave ? state.SkillStat(global::Stat.GroundslamDamageToCloseTargetsPlusPctFinal) : 0;
        state.WaveHalfAngle = state.Wave ? GroundSlamWave.HalfAngle(state.SkillStat) : 0;
        state.WaveDir = state.Wave ? GroundSlamWave.Direction(state.From, state.To) : (0, 0);
        state.CascadePush = state.Spell && GlacialCascadeHasFinalBurst(state.EffectId)
            ? GroundSlamWave.Direction(state.From, state.To) : default;

        state.Centre = shieldWaves is { } shieldArea ? shieldArea.Origin
            : state.KatabasisStrike || state.FlickerStrike || state.EffectId == VaalBladeFlurryEffect || overlay.ContactTargets is not null || overlay.InfernalBlast is not null
                || state.Swordstorm && overlay.RetainedAttack is not null || IsSmite(gem.Effect) && overlay.SingleStrikeTarget is null ? state.To
            : state.Wave || state.VaalSlam || state.Bladestorm || state.VaalSweep || state.EffectId == VaalCycloneEffect ? state.From
            : state.Spell ? SpellCentre(player, gem.Effect, state.From, state.To)
            : MeleeAreaCentre.Of(SkillsFor(player).ActionHash(gem.Effect), state.From, state.To,
                state.Radius + HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon));

        state.Action = context.ActionToken ?? context.CooldownUse?.ActionToken ?? player.ActionCount;
        if (state.HolyPath)
        {
            using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
            {
                const uint range = global::Stat.HolyPathTeleportRangePlusPct;
                int increased = ActorScale.Saturate((long)state.SkillStat(range) + CharacterPlayerStats(player).GetValueOrDefault(range));
                state.HolyPathUse = PlanConsecratedPath(player, state.From, state.To, state.TargetId, state.Radius, increased,
                    ProjectileWorldTime(player));
            }
            state.Centre = state.HolyPathUse.Impact;
        }
        if (state.DivineBlast) state.Centre = state.To;
        if (state.Lacerate is not null) state.Centre = state.Lacerate.Waves.Origin;
        if (state.CleaveAttack) state.Centre = state.From;
        if (state.Spell && IsColdSnap(state.EffectId) && state.Centre != state.From && player.Layout.Sight is { } coldSnapSight
            && GameServer.Core.World.ClientPathfinder.LineBelow(state.From, state.Centre, coldSnapSight, 1, out var coldSnapSeen))
        {
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[gateway] Cold Snap aimed out of sight at ({state.Centre.X},{state.Centre.Y}) from ({state.From.X},{state.From.Y}): " +
                $"lands at ({coldSnapSeen.X},{coldSnapSeen.Y})");
            state.Centre = coldSnapSeen;
        }
        if (state.Replaced()) return false;

        state.Spirit = overlay.AdditionalStrikeTargets ?? [];
        byte[]? memoryBuff = null;
        if (overlay.RetainedAttack is null && overlay.InfernalBlast is null && !state.Spell && context.ChannelGeneration is null
            && overlay.SingleStrikeTarget is null && context.StrikeIndex == 0 && overlay.AdditionalStrikeTargets is null
            && state.ShieldUse is null && overlay.Hammer is null && overlay.Boneshatter?.Pulse != true && !IsSmite(gem.Effect))
            using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
                (state.Spirit, state.Echo, memoryBuff) = StrikeExtrasLocked(player, skillId, gem.Effect, state.SkillStats,
                    state.From, state.Centre, context.Sequence, state.TargetId, ProjectileWorldTime(player),
                    exertedTargets: state.AncestralTargets, hitHydrosphere: state.OwnerContact, meleeOnly: state.Melee);
        if (memoryBuff is not null)
        {
            string description = $"0x01c1 player buff skill_location_memory for skill 0x{skillId:x4}";
            if (overlay.ScheduledSession is not null) overlay.ScheduledSession.World(player.Id, memoryBuff, description);
            else await SendWorldRecord(player, player.Id, memoryBuff, description);
        }

        setupStats.Dispose();
        if (state.FistStartedAt is { } fistStart)
        {
            if (!context.Immediate)
            {
                double remaining = fistStart + context.RepeatDelay + state.FistPlacementDelay - AreaTime(player);
                if (remaining > 0) await AreaDelay(player, remaining);
                await WhilePaused(player);
                if (state.Replaced() || player.Closed || !state.Current()) return false;
            }
            using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
                state.Centre = PlaceCrushingFist(player, gem.Effect, state.Weapon, state.SkillStats, state.To, state.TargetId);
        }
        if ((context.SwingAt ?? state.FistStartedAt) is { } swung) state.Delay -= AreaTime(player) - swung;
        state.ShockConduit = ConsumesConduitShock(state.EffectId);
        state.FeedbackSequence = ConduitFeedbackSequence(state.EffectId, context.Sequence);
        if (state.ShockConduit && !context.Immediate)
            registerConduit(HoldConduitShocks(player, state.Centre, state.Radius, Math.Max(.05, state.Delay),
                () => state.Current() && (context.CooldownUse?.Instant == true || player.ActionCount == state.Action),
                context.CooldownUse?.Instant == true ? null : state.Action));
        if (!context.Immediate)
        {
            // Respect AttackTiming.ContactDelay (already 0 at high APS) for Flicker Strike instead of imposing a
            // 50 ms floor per swing that stretches 4-hit Multistrike sequences far past NextAttackAt.
            bool exactDelay = state.CrushingFist || state.FlickerStrike;
            if (!exactDelay || state.Delay > 0) await AreaDelay(player, exactDelay ? state.Delay : Math.Max(0.05, state.Delay));
            await WhilePaused(player);
            if (state.Replaced() || player.Closed || !state.Current()) return false;
        }
        else if (state.Spell && context.RepeatDelay > 0 && state.SkillStat(global::Stat.SupportSpellCascadeNumberOfCascadesPerSide) > 0)
        {
            // A repeat which has already reached its landing waits only for its own cascade wave.
            await AreaDelay(player, context.RepeatDelay);
            if (state.Replaced() || player.Closed || !state.Current()) return false;
        }
        if (state.HolyPath && state.HolyPathUse.Landing != state.From
            && await CommitTravelLanding(player, state.HolyPathUse.Landing, state.Current) is null)
            return false;
        if (state.Lacerate is not null && !SameTriggerSource(state.Lacerate.Source, SupportedSkill(player, skillId)))
            return false;
        return true;
    }

    static bool SelectAreaHitTargetsLocked(AreaHitExecutionState state)
    {
        var context = state.Context;
        var overlay = state.Overlay;
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        var shieldWaves = state.ShieldUse?.Waves;

        state.ShatterFrozen = !state.Spell && state.SkillStat(global::Stat.GlacialHammerShatterFrozenEnemiesAt33PctLife) != 0;
        state.ContactAt = context.FirstContactAt ?? AreaTime(player);
        state.Strikes = state.Lacerate is not null ? 1
            : SkillMultiStrike.StrikeCount(SkillsFor(player).EffectId(gem.Effect), state.SkillStat(global::Stat.BaseSkillNumberOfAdditionalHits),
                context.Immediate, context.ChannelGeneration is not null, state.Spell, state.Wave);
        state.AlreadyHit = overlay.PriorTargets ?? SkillMultiStrike.SnapshotPriorTargets(overlay.Once, state.Strikes);
        state.Ring = (!context.Immediate || overlay.SuspendedSpell is not null) && SkillsFor(player).ActionHash(gem.Effect) == IceNovaRing.Action;
        state.TravellingSweep = state.Ring || state.Wave || state.VaalWave || state.Fissure || overlay.IncinerateWave is not null;
        int frostboltCap = state.Ring ? state.SkillStat(global::Stat.IceNovaNumberOfFrostBoltsToCastOn) : 0;
        state.Hexblast = IsHexblastEffect(state.EffectId);
        state.ConduitHitPct = state.ShockConduit ? state.SkillStat(global::Stat.EnergyReleaseDamagePlusPctFinalPer5PctIncreasedDamageTakenFromShockOnTarget) : 0;
        state.ElementalHit = !state.Spell && state.SkillStat(global::Stat.ElementalHitNoDamageOfUnchosenElementalType) != 0;
        state.ElementalHitPerAilment = state.ElementalHit ? state.SkillStat(global::Stat.ElementalHitDamagePlusPctFinalPerEnemyElementalAilment) : 0;
        int artVariation = state.Ring ? overlay.SuspendedSpell?.Art
            ?? overlay.RingArt
            ?? state.SuspendedArt
            ?? SentSkillStat(player, skillId, Stat.SkillArtVariation, gem.Effect)
            ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem), state.SkillStat(Stat.SkillArtVariation))
            : 0;
        state.Epoch = player.ProjectileEpoch;
        string? vaalEarthquakeAo = overlay.RetainedAttack is null && context.StrikeIndex == 0
            && state.EffectId == VaalEarthquakeEffect && context.TriggeredCurrent is null
            && state.PaidVaal is { Executed: true }
            ? PlayerAnimatedObject(player)
            : null;

        using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
        {
            using var collectStats = new PlayerStatScope(player);
            double now = ProjectileWorldTime(player);
            if (!state.Current() || state.Sacrifice is { Current: false }) return false;
            if (state.HolyPath)
                CreateConsecratedPathGroundLocked(player, state.Centre, state.AreaStats, state.AdmittedGem.Effect, now,
                    state.RadiusMore * state.ChargeRadius);
            if (state.EffectId == VaalReapEffect)
                ReleasePlayerVaalReapLocked(player, state.AdmittedGem, skillId, state.Centre, state.Radius,
                    state.DamageMore * (state.PaidVaal?.PactDamageMore ?? 1), now, firstUse: context.Repeat == 0);
            if (state.EffectId == VaalDoubleStrikeEffect && overlay.RetainedAttack is null
                && context.TriggeredCurrent is null && state.PaidVaal is { Executed: true })
                QueueVaalDoubleLocked(player, skillId, state.AdmittedGem, state.From, state.PaidVaal.PactDamageMore);
            state.AddedChaos = state.Sacrifice?.AddedChaos() ?? 0;
            if (overlay.SuspendExtraAreas is { } extraAreas && state.OwnerContact && context.TriggeredCurrent is null
                && player.ActionInterruptionGeneration == state.InterruptionGeneration)
                (overlay.ScheduledSession ?? ProjectilesFor(player)).SuspendAreaSpell(gem, state.AdmittedGem, state.From, state.To,
                    state.Radius, extraAreas, state.DamageMore, state.HitAndAilmentMore, state.AddedChaos, state.Discharge,
                    state.Ring ? artVariation : state.SuspendedArt);
            // A freeze or stun that landed after this stage was paid interrupts it before the sweep.
            if (context.ChannelGeneration is not null
                && PlayerActionBlocked(player, AreaTime(player), AreaTime(player))) return false;
            state.Ruthless = (overlay.RuthlessUse ?? (state.Spell || overlay.Hammer is not null
                ? RuthlessUse.None : CaptureRuthlessUse(player, skillId, state.SkillStat))).Release();
            state.RuthlessMelee = !state.Spell && overlay.InfernalBlast is null && SkillsFor(player).IsMelee(gem.Effect);
            state.RuthlessAilmentMore = state.RuthlessMelee ? state.Ruthless.AilmentMore : 1;
            CastingIntensity(player, skillId)?.Complete();
            if (!state.Spell && state.AreaAction == IceCrashUse.Action && IceCrashUse.Handles(state.EffectId) && overlay.ScheduledSession is null)
            {
                state.Centre = IceCrashUse.Impact(player, state.From, state.To, HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon));
                state.IceCrash = new(player, state.Centre, state.Epoch, state.Hand, IceCrashUse.Cadence(state.EffectId),
                    SkillAreaStats(player, state.AreaStats, gem.Effect), state.SkillStats, state.RadiusMore * state.ChargeRadius,
                    state.RadiusOverride, overlay.ExcludeMonster, overlay.SingleStrikeTarget, overlay.Once, overlay.TargetFilter);
                state.Radius = state.IceCrash.Extent;
            }
            if (!state.Spell && !context.Immediate && context.TriggeredCurrent is null && context.StrikeIndex == 0)
            {
                int freezeMore = state.SkillStat(global::Stat.GlacialHammerThirdHitFreezeAsThoughDealtDamagePlusPct);
                bool alwaysCrit = state.SkillStat(global::Stat.GlacialHammerThirdHitAlwaysCrits) != 0;
                if ((freezeMore != 0 || alwaysCrit)
                    && ThirdGlacialHammerStrikeLocked(player, skillId, gem.Effect, state.Action, now))
                {
                    state.GlacialFreezeMore = freezeMore;
                    state.ShatteringCritical = alwaysCrit;
                }
            }
            if (state.OwnSlam && overlay.RetainedAttack is null && context.StrikeIndex == 0)
            {
                var slamOrigin = state.HolyPath ? state.HolyPathUse.Landing : state.From;
                var fissureAt = slamOrigin;
                foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(slamOrigin, state.Centre))
                {
                    if (!player.Layout.WalkableFor(cell.X, cell.Y, 0) || player.Barrier.Contains(cell)) break;
                    fissureAt = cell;
                }
                TriggerSlamSupportLocked(player, skillId, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical, fissureAt, now,
                    global::Stat.SupportFissureTriggerFissureOnSlamSkillImpactChancePct, "TriggeredSupportFissure");
            }
            if (!state.Spell && context.StrikeIndex == 0 && overlay.RetainedAttack is null
                && player.ProjectileRuntime is { HasBonespires: true } bonespires
                && (!context.Immediate || IsLeapSlam(player, gem.Effect)) && SkillsFor(player).HasType(gem.Effect, "Slam"))
            {
                double spikeRange = state.Wave ? SkillRadius(player, 37, state.AreaStats, spell: false, gem.Effect) * state.RadiusMore : state.Radius;
                bonespires.DetonateBonespires(state.Centre, spikeRange, now);
            }
            if (!state.Spell && overlay.RetainedAttack is null && state.AreaAction == EarthshatterFissures.Action)
            {
                ScheduleEarthshatterLocked(player, skillId, gem, state.AdmittedGem, state.From, state.To, context.Sequence, context.Repeat,
                    state.Hand, state.Weapon, state.OffCritical, state.CriticalRoll, state.RadiusMore * state.ChargeRadius,
                    state.DamageMore * state.HitAndAilmentMore, state.Ruthless,
                    state.CryExerted == true, state.SeismicExerted, state.RallyingDamage, now);
                return false;
            }
            if (overlay.RetainedAttack is null && context.StrikeIndex == 0 && state.AreaAction == PerforateAction)
            {
                SchedulePerforateLocked(player, gem, state.AdmittedGem, state.From, state.To, context.Sequence, context.Repeat,
                    state.Hand, state.Weapon, state.OffCritical, state.CriticalRoll, state.RadiusMore * state.ChargeRadius,
                    state.DamageMore * state.HitAndAilmentMore, state.Ruthless, state.CryExerted == true, state.SeismicExerted, now, state.RallyingDamage, areaStats: state.AreaStats);
                return false;
            }
            if (state.StormPeriod is double interval && context.StrikeIndex == 0)
                CreateBladestormLocked(player, gem, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical, state.From, state.To,
                    interval, context.Sequence, now, state.RadiusMore * state.ChargeRadius, state.DamageMore * state.HitAndAilmentMore,
                    state.Ruthless, state.CryExerted, state.RallyingDamage, state.OtherWarcries, state.CriticalRoll);
            if (overlay.RetainedAttack is null && context.StrikeIndex == 0 && IsRageVortex(state.EffectId))
                TryCreateRageVortexLocked(player, gem, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical, state.From, state.To,
                    SupportedAttackSeconds(player, skillId, state.Hand), context.Sequence, now, state.RadiusMore * state.ChargeRadius,
                    state.DamageMore * state.HitAndAilmentMore, state.Ruthless, state.CryExerted, state.RallyingDamage, state.OtherWarcries, state.CriticalRoll);
            if (state.Swordstorm && overlay.RetainedAttack is null)
            {
                ScheduleSwordstormLocked(player, gem, state.AdmittedGem, state.Weapon, state.CriticalRoll, state.To, context.Sequence,
                    now, state.Radius, state.DamageMore * state.HitAndAilmentMore, state.Ruthless);
                return false;
            }
            if (state.AreaAction == GlacialShieldSwipeAction && overlay.RetainedAttack is null)
            {
                ScheduleGlacialShieldSwipeLocked(player, gem, state.AdmittedGem, state.CriticalRoll, state.To, context.Sequence,
                    now, state.Radius, state.DamageMore * state.HitAndAilmentMore, state.Ruthless);
                return false;
            }
            if (state.AreaAction == EviscerateAction && overlay.RetainedAttack is null)
            {
                int width = (int)Math.Round(SkillSecondaryRadius(player, state.AreaStats, spell: false, gem.Effect)
                    * state.RadiusMore * state.ChargeRadius);
                ScheduleEviscerateLocked(player, gem, state.AdmittedGem, state.Weapon, state.CriticalRoll, state.To, context.Sequence,
                    now, state.Radius, width, state.DamageMore * state.HitAndAilmentMore, state.Ruthless);
                return false;
            }
            if (state.AreaAction == ShieldOfLightAction && overlay.RetainedAttack is null)
            {
                int allyRadius = (int)Math.Round(SkillSecondaryRadius(player, state.AreaStats, spell: false, gem.Effect)
                    * state.RadiusMore * state.ChargeRadius);
                ScheduleShieldOfLightLocked(player, gem, state.AdmittedGem, state.CriticalRoll, state.To, context.Sequence,
                    now, state.Radius, allyRadius, state.DamageMore * state.HitAndAilmentMore, state.Ruthless);
                return false;
            }
            if (overlay.RetainedAttack is null && context.StrikeIndex == 0 && state.AreaAction == HolyHammersAction)
            {
                ScheduleHolyHammersLocked(player, gem, state.AdmittedGem, state.From, state.To, context.Sequence, context.Repeat,
                    state.Hand, state.Weapon, state.OffCritical, state.CriticalRoll, state.Radius, state.DamageMore * state.HitAndAilmentMore,
                    state.Ruthless, state.CryExerted == true, now, state.RallyingDamage, state.SeismicExerted);
                return false;
            }
            if (state.DivineBlast && !context.Immediate && context.StrikeIndex == 0)
                ProjectilesFor(player).PlaceDivineBlastOrb(gem, state.Centre, state.AdmittedGem, state.CriticalRoll);
            if (context.StrikeIndex == 0 && overlay.RetainedAttack is null)
            {
                if (IsColdSnap(state.EffectId))
                    ProjectilesFor(player).PlaceColdSnapGround(gem, state.Centre, state.AdmittedGem,
                        state.DamageMore * (state.PaidVaal?.PactDamageMore ?? 1));
                else if (!context.Immediate && IsVortexGround(state.EffectId))
                    ProjectilesFor(player).PlaceVortexGround(state.Centre, gem.Effect, state.AdmittedGem.Stats,
                        state.DamageMore * GhorrDotMore(player, skillId));
            }
            if (context.ChannelGeneration is not null)
            {
                state.Centre = player.Walk.Position(now);
                if (state.TumultContact)
                    state.Radius = (int)Math.Round(CycloneHitRadius(player, skillId, gem.Effect, state.AreaStats) * state.RadiusMore * state.ChargeRadius);
            }
            BladeFlurryChannel? flurry = overlay.FlurryRelease;
            if (context.ChannelGeneration is int stageGeneration && IsBladeFlurry(player, gem.Effect))
            {
                if (!BladeFlurryChannels.TryGetValue(player, out flurry) || flurry.Generation != stageGeneration) return false;
                GainBladeFlurryStage(player, flurry);
            }
            if (flurry is not null)
            {
                bool releasing = state.MirageProxy ? flurry.ReleaseRemaining > 0 : overlay.FlurryRelease is not null;
                if (!BladeFlurryContact(player, flurry, state.AreaStats, now, releasing, out state.Centre, out state.Radius,
                    state.ProxyActor))
                    return false;
                state.FlurryBonus = BladeFlurryStageBonus(flurry.Source.Stats, flurry.Stages, flurry.Maximum);
                state.HitAndAilmentMore *= state.FlurryBonus.Damage;
            }
            if (overlay.RetainedAttack is null && context.StrikeIndex == 0 && IsDirectedFissure(state.EffectId) && state.AreaAction is { } fissureAction)
            {
                if (state.EffectId == VaalVolcanicFissureEffect
                    && (context.TriggeredCurrent is not null || state.PaidVaal is not { Executed: true })) return false;
                var source = CaptureExertedAreaAttack(player, skillId, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical,
                    state.DamageMore * state.HitAndAilmentMore, state.DamageMore * state.HitAndAilmentMore, "fissure", state.CryExerted == true, state.OtherWarcries, state.RallyingDamage, state.CriticalRoll);
                ScheduleSnakingFissureLocked(player, skillId, gem, source, state.OffCritical, state.OwnSlam, state.From, state.To, now, fissureAction,
                    context.Sequence, context.Repeat, state.RadiusMore * state.ChargeRadius, state.CriticalRoll,
                    state.Ruthless, state.CryExerted == true, state.SeismicExerted, state.RallyingDamage, state.PaidVaal, state.AreaStats);
                return false;
            }
            if (overlay.RetainedAttack is null && context.StrikeIndex == 0 && state.EffectId == VaalEarthquakeEffect)
            {
                if (context.TriggeredCurrent is null && state.PaidVaal is { Executed: true } payment)
                    ScheduleVaalEarthquakeLocked(player, skillId, gem, state.AdmittedGem, state.Centre, context.Sequence,
                        state.Hand, state.Weapon, state.OffCritical, state.CriticalRoll, now, state.RadiusMore * state.ChargeRadius,
                        state.DamageMore * state.HitAndAilmentMore, state.Ruthless, state.CryExerted == true, state.SeismicExerted, state.RallyingDamage, state.AreaStats,
                        payment, state.Radius, vaalEarthquakeAo!);
            }
            else if (overlay.RetainedAttack is null && context.StrikeIndex == 0 && state.SkillStat(global::Stat.IsPlayerEarthquake) != 0)
                ScheduleEarthquakeAftershockLocked(player, skillId, gem, state.AdmittedGem, state.Centre, context.Sequence,
                    state.Hand, state.Weapon, state.OffCritical, state.CriticalRoll, now, state.RadiusMore,
                    state.DamageMore * state.HitAndAilmentMore,
                    state.Ruthless, state.CryExerted == true, state.SeismicExerted, state.RallyingDamage, areaStats: state.AreaStats);
            if (!state.Spell && context.StrikeIndex == 0 && overlay.ScheduledSession is null && context.TriggeredCurrent is null)
            {
                bool cataclysm = state.SkillStat(global::Stat.QualityDisplayAlternateTectonicSlamIsGem) != 0;
                if (cataclysm || SkillsFor(player).EffectId(gem.Effect) == "TectonicSlam")
                {
                    var slam = CommitTectonicSlamLocked(player, skillId, gem.Effect, cataclysm, state.SkillStat, now);
                    state.Radius = (int)Math.Floor(state.Radius * slam.RadiusFactor);
                    state.TectonicSlamMore = slam.HitFactor;
                    state.DamageMore *= slam.HitFactor;
                    if (state.AreaAction == TectonicFissures.Action)
                    {
                        uint repeatsLeft = (uint)Math.Max(0, MeleeAttackRepeats(player, skillId) - context.Repeat);
                        var paths = PlanTectonicFissures(player, state.AreaStats, gem.Effect, state.From, state.To,
                            context.Sequence, player.Id, repeatsLeft, slam.BranchChance, slam.ExtraBranch,
                            state.RadiusMore * slam.RadiusFactor);
                        state.Tectonic = new(player, paths, AreaTime(player), state.Epoch, overlay.ExcludeMonster,
                            overlay.SingleStrikeTarget, overlay.Once, overlay.TargetFilter);
                    }
                }
            }
            if (!state.Spell && context.StrikeIndex == 0 && state.AreaAction != EarthshatterFissures.Action
                && EarthshatterSpikes.TryGetValue(player.Area, out var spikes) && spikes.Count != 0
                && (!context.Immediate || IsLeapSlam(player, gem.Effect) || overlay.RetainedAttack is not null)
                && SkillsFor(player).HasType(gem.Effect, "Slam"))
            {
                double spikeRange = state.Wave ? SkillRadius(player, 37, state.AreaStats, spell: false, gem.Effect) * state.RadiusMore : state.Radius;
                TriggerEarthshatterSpikesLocked(player, state.Centre, spikeRange, now);
            }
            if (!state.Spell && overlay.RetainedAttack is null && IsTrarthusChainHook(state.EffectId))
            {
                if (GemSkillInstanceDisabled(player, gem.Effect, skillId) is null
                    && SameTriggerSource(state.AdmittedGem, SupportedSkill(player, skillId)))
                    AttachTrarthusLocked(player, gem, state.AdmittedGem, state.To, state.TargetId, now, state.Hand, state.Weapon,
                        state.OffCritical, state.CriticalRoll, context.Sequence, state.RadiusMore * state.ChargeRadius,
                        state.DamageMore * state.HitAndAilmentMore, state.Ruthless, state.CryExerted, state.RallyingDamage);
                return false;
            }
            if (state.CleaveAttack)
            {
                var cleaveFrom = player.Walk.Position(now);
                int arcRadius = CleaveRadius(player, gem.Effect, state.AreaStats, cleaveFrom, now);
                var direction = cleaveFrom == state.To ? (0d, -1d) : GroundSlamWave.Direction(cleaveFrom, state.To);
                state.Radius = Math.Max(0, (int)(arcRadius * state.RadiusMore * state.ChargeRadius));
                state.Cleave = new(cleaveFrom, direction, state.Radius);
                state.Centre = cleaveFrom;
            }
            var reaveFrom = state.From;
            if (state.Reave)
            {
                int stages = ReaveStages(player);
                var reaveStats = SkillAreaStats(player, state.SkillStats, gem.Effect);
                double stageMore = 1 + state.SkillStat(global::Stat.ReaveAreaOfEffectPlusPctFinalPerStage) * stages / 100d;
                state.Radius = (int)Math.Floor(SkillArea.Radius(22, key => reaveStats.GetValueOrDefault(key),
                    spell: false, stageMore) * state.RadiusMore);
                reaveFrom = player.Walk.Position(now);
                state.ReaveArc = ReaveArea(reaveFrom, state.To, state.Radius, state.SkillStat(global::Stat.ReaveRotationOnRepeat), context.Repeat);
                state.Centre = state.ReaveArc.Value.Origin;
                if (state.SkillStat(global::Stat.SkillConvertPctPhysicalDamageToRandomElement) is int conversion and > 0)
                {
                    state.AdmittedGem = ReaveConversion(player, state.AdmittedGem, conversion);
                    state.SkillStats = state.AdmittedGem.Stats;
                }
            }
            double reachLimit = state.Wave ? state.WaveLength : state.Radius;
            if (state.AreaAction == SunderWave.Action && !state.Spell && !context.Immediate)
                state.Sunder = new(player, state.From, state.To, state.SkillStats, SkillAreaStats(player, state.AreaStats, gem.Effect),
                    state.RadiusMore * state.ChargeRadius, state.Epoch, overlay.ExcludeMonster,
                    overlay.SingleStrikeTarget, overlay.Once, overlay.TargetFilter);

            var centres = frostboltCap > 0 ? FrostboltNovaCentres(state, frostboltCap, now) : null;
            if (centres is { Count: 0 }) return false;
            if (centres is not null)
                state.FrostboltMore = Math.Max(0, 1 + state.SkillStat(global::Stat.IceNovaDamageWhenCastOnFrostboltPlusPctFinal) / 100.0);

            bool shapeUsesNearby = overlay.Boneshatter is not null || state.Lacerate is not null
                || state.Cleave is not null || state.ReaveArc is not null || state.CrushingFist || overlay.NearbyOnly || state.ShockConduit;
            bool flameDashSegment = state.Spell && IsFlameDashEffect(state.EffectId) && state.From != state.Centre && overlay.ContactTargets is null;
            static double PointToSegmentDistance((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                if (lenSq <= 0) return Dist(p, a);
                double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
                double px = a.X + t * dx - p.X, py = a.Y + t * dy - p.Y;
                return Math.Sqrt(px * px + py * py);
            }
            var contactTargets = overlay.ContactTargets;
            var onceTargets = overlay.Once;
            var targetFilter = overlay.TargetFilter;
            uint excludeMonster = overlay.ExcludeMonster;
            uint? singleTarget = overlay.SingleStrikeTarget;
            bool crushFist = state.CrushingFist;
            bool cyclone = !state.Spell && SkillArea.IsCyclone(state.EffectId);
            var lacerateShape = state.Lacerate;
            var cleaveShape = state.Cleave;
            var reaveShape = state.ReaveArc;
            bool waveShape = state.Wave;
            bool shieldWaveShape = shieldWaves is not null;
            bool skipReach = contactTargets is not null || shieldWaveShape || lacerateShape is not null
                || cleaveShape is not null || reaveShape is not null;
            var waveDir = state.WaveDir;
            var waveFrom = state.From;
            double waveHalfAngle = state.WaveHalfAngle, waveLength = state.WaveLength;
            bool skipPrior = context.StrikeIndex > 0;
            void CollectTargetsAt((int X, int Y) c, List<(uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance)> into,
                uint skipKey = 0, uint onlyKey = 0)
            {
                void Consider(uint key, SpawnedMonster value)
                {
                    if (value is null) return;
                    var at = value.Walk.Position(now);
                    double distance = flameDashSegment
                        ? PointToSegmentDistance(at, state.From, c) : Dist(at, c);
                    if (key == excludeMonster || !value.Hostile || value.Dead || value.Life == 0 || value.NonTargetable || value.OwnerId is not null) return;
                    if (state.Melee && !MonsterFlight.IsMeleeReachable(value)) return;
                    if (singleTarget is uint only && key != only) return;
                    int size = crushFist || lacerateShape is not null || cleaveShape is not null || reaveShape is not null
                        ? LivingCollision.Size(value) : 0;
                    if (!(distance <= reachLimit + (crushFist ? size : 0) || skipReach)) return;
                    if (cyclone && (value.WorldHidden || !MeleeArcSight(player, c, at))) return;
                    if (crushFist && (value.WorldHidden || !MeleeArcSight(player, c, at))) return;
                    if (lacerateShape is not null
                        && (value.WorldHidden || !lacerateShape.Waves.Covers(lacerateShape.Phase, at, size)
                            || !MeleeArcSight(player, state.From, at))) return;
                    if (cleaveShape is { } arc
                        && (value.WorldHidden || !arc.Covers(at, distance, size) || !MeleeArcSight(player, c, at))) return;
                    if (reaveShape is { } sweep
                        && (value.WorldHidden || !sweep.Covers(at, size) || !MeleeArcSight(player, reaveFrom, at))) return;
                    if (skipPrior ? SkillMultiStrike.WasHitBeforeUse(state.AlreadyHit, key) : onceTargets?.Contains(key) == true) return;
                    if (waveShape && !GroundSlamWave.Covers(waveDir, waveFrom, at, waveHalfAngle, waveLength)) return;
                    if (targetFilter is not null && !targetFilter(key, at)) return;
                    if (onlyKey != 0 && key != onlyKey) return;
                    if (skipKey != 0 && key == skipKey) return;
                    into.Add((key, value, at, distance));
                }
                if (contactTargets is not null)
                {
                    for (int i = 0; i < contactTargets.Count; i++)
                    {
                        uint id = contactTargets[i];
                        Consider(id, player.Area.Monsters.GetValueOrDefault(id)!);
                    }
                }
                else if (shapeUsesNearby)
                {
                    foreach (var entry in player.Area.MonstersNear(c, state.Radius))
                        Consider(entry.Key, entry.Value);
                }
                else
                {
                    foreach (var entry in player.Area.Monsters)
                        Consider(entry.Key, entry.Value);
                }
            }

            bool meleeSingleStrike = state.Melee && overlay.SingleStrikeTarget is null && overlay.ContactTargets is null
                && overlay.TargetFilter is null && overlay.Boneshatter?.Pulse != true && overlay.InfernalBlast is null && overlay.Hammer is null
                && !IsSmite(gem.Effect) && state.Sunder is null && state.IceCrash is null && state.Tectonic is null && state.ShieldUse is null
                && state.Lacerate is null && state.Cleave is null && state.ReaveArc is null && !state.CrushingFist && !state.Wave
                && !state.VaalWave && !state.Fissure && !state.InfernalStrike && !state.KatabasisStrike && !state.ElementalHit
                && !state.PestilentStrike && SkillsFor(player).IsStrike(gem.Effect);

            List<(uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance)> found;
            if (state.Fissure)
                found = [];
            else if (state.Spell && IsBloodTendrils(state.EffectId) && overlay.ContactTargets is null)
            {
                var caster = CharacterPlayerStats(player);
                bool Allowed(uint id, (int X, int Y) at) => id != overlay.ExcludeMonster
                    && (overlay.SingleStrikeTarget is null || id == overlay.SingleStrikeTarget) && overlay.Once?.Contains(id) != true
                    && overlay.TargetFilter?.Invoke(id, at) != false;
                found = SelectBloodTendrils(player, state.From, state.To, state.TargetId, now, state.SkillStats, caster, Allowed)
                    .Select(pair =>
                    {
                        var at = pair.Value.Walk.Position(now);
                        return (pair.Key, pair.Value, at, Dist(at, state.From));
                    }).ToList();
            }
            else if (state.InfernalStrike && overlay.SingleStrikeTarget is null)
            {
                int extraReach = HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon) - WeaponFor(player).Range;
                uint primary = context.Repeat > 0 && overlay.RepeatTargets is not null && state.TargetId == 0
                    ? 0 : LightningStrikeTarget(player, player.Walk.Position(now), state.To, state.TargetId, now, extraReach);
                found = [];
                if (primary != 0 && player.Area.Monsters.TryGetValue(primary, out var struckTarget))
                    CollectTargetsAt(struckTarget.Walk.Position(now), found, onlyKey: primary);
            }
            else if (state.KatabasisStrike)
            {
                uint requested = overlay.SingleStrikeTarget ?? state.TargetId;
                if (requested != 0 && player.Area.Monsters.TryGetValue(requested, out var selected))
                    state.Centre = selected.Walk.Position(now);
                int strikeReach = HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon) + 2;
                found = [];
                if (!(requested == 0 && context.Repeat > 0 && overlay.RepeatTargets is not null))
                {
                    var nearby = new List<(uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance)>();
                    CollectTargetsAt(state.Centre, nearby);
                    (uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance) best = default;
                    bool hasBest = false;
                    for (int i = 0; i < nearby.Count; i++)
                    {
                        var entry = nearby[i];
                        if ((requested != 0 && entry.Key != requested) || entry.Value.WorldHidden || entry.Value.NonTargetable
                            || !SwingInReach(player, entry.Value, state.From, entry.At, strikeReach)) continue;
                        if (!hasBest || entry.Distance < best.Distance
                            || (entry.Distance == best.Distance && entry.Key < best.Key))
                        {
                            best = entry;
                            hasBest = true;
                        }
                    }
                    if (hasBest) found.Add(best);
                }
            }
            else if (state.FlickerStrike && overlay.SingleStrikeTarget is null)
            {
                int strikeReach = HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon) + 2;
                bool Eligible(uint id, SpawnedMonster monster, (int X, int Y) pos) =>
                    id != overlay.ExcludeMonster && monster.Hostile && !monster.Dead && monster.Life > 0
                    && monster.OwnerId is null && !monster.WorldHidden && !monster.NonTargetable && MonsterFlight.IsMeleeReachable(monster)
                    && SwingInReach(player, monster, state.From, pos, strikeReach)
                    && (context.StrikeIndex > 0 ? !SkillMultiStrike.WasHitBeforeUse(state.AlreadyHit, id) : overlay.Once?.Contains(id) != true)
                    && (overlay.TargetFilter is null || overlay.TargetFilter(id, pos));
                uint requested = state.TargetId;
                if (requested != 0 && player.Area.Monsters.TryGetValue(requested, out var selected)
                    && !selected.Dead && selected.Life > 0 && !selected.NonTargetable)
                {
                    var selectedAt = selected.Walk.Position(now);
                    state.Centre = selectedAt;
                    found = Eligible(requested, selected, selectedAt) ? [(requested, selected, selectedAt, 0d)] : [];
                }
                else if (requested != 0 && context.Repeat == 0)
                    found = [];
                else
                {
                    found = [];
                    (uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance) best = default;
                    bool hasBest = false;
                    foreach (var entry in player.Area.MonstersNear(state.From, strikeReach + 4, now))
                    {
                        uint id = entry.Key;
                        var monster = entry.Value;
                        if (id == overlay.ExcludeMonster || !monster.Hostile || monster.Dead || monster.Life == 0
                            || monster.NonTargetable || monster.OwnerId is not null || monster.WorldHidden
                            || !MonsterFlight.IsMeleeReachable(monster)) continue;
                        if (skipPrior ? SkillMultiStrike.WasHitBeforeUse(state.AlreadyHit, id) : onceTargets?.Contains(id) == true) continue;
                        var pos = monster.Walk.Position(now);
                        if (!SwingInReach(player, monster, state.From, pos, strikeReach)) continue;
                        if (targetFilter is not null && !targetFilter(id, pos)) continue;
                        double distance = Dist(pos, state.Centre);
                        if (!hasBest || distance < best.Distance || (distance == best.Distance && id < best.Key))
                        {
                            best = (id, monster, pos, distance);
                            hasBest = true;
                        }
                    }
                    if (hasBest) found.Add(best);
                }
            }
            else if (meleeSingleStrike)
            {
                int strikeReach = HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon) + 2;
                bool EligibleStrike(uint id, SpawnedMonster m) =>
                    id != overlay.ExcludeMonster && m.Hostile && !m.Dead && m.Life > 0 && !m.NonTargetable && m.OwnerId is null && !m.WorldHidden
                    && MonsterFlight.IsMeleeReachable(m)
                    && (context.StrikeIndex > 0 ? !SkillMultiStrike.WasHitBeforeUse(state.AlreadyHit, id) : overlay.Once?.Contains(id) != true);
                (uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance) primary = default;
                if (state.TargetId != 0 && player.Area.Monsters.TryGetValue(state.TargetId, out var targeted)
                    && EligibleStrike(state.TargetId, targeted))
                {
                    var targetedAt = targeted.Walk.Position(now);
                    if (SwingInReach(player, targeted, state.From, targetedAt, strikeReach)
                        && (overlay.TargetFilter is null || overlay.TargetFilter(state.TargetId, targetedAt)))
                        primary = (state.TargetId, targeted, targetedAt, Dist(targetedAt, state.To));
                }
                if (primary.Value is null)
                {
                    double aimDx = state.To.X - state.From.X, aimDy = state.To.Y - state.From.Y;
                    double aimLen = Math.Sqrt(aimDx * aimDx + aimDy * aimDy);
                    bool InStrikeArc((int X, int Y) at)
                    {
                        if (aimLen == 0) return true;
                        double tx = at.X - state.From.X, ty = at.Y - state.From.Y;
                        double tLen = Math.Sqrt(tx * tx + ty * ty);
                        return tLen == 0 || aimDx * tx + aimDy * ty >= aimLen * tLen * 0.5;
                    }
                    foreach (var entry in player.Area.MonstersNear(state.From, strikeReach + 4, now))
                    {
                        uint id = entry.Key;
                        var monster = entry.Value;
                        if (id == overlay.ExcludeMonster || !monster.Hostile || monster.Dead || monster.Life == 0
                            || monster.NonTargetable || monster.OwnerId is not null || monster.WorldHidden
                            || !MonsterFlight.IsMeleeReachable(monster)) continue;
                        if (skipPrior ? SkillMultiStrike.WasHitBeforeUse(state.AlreadyHit, id) : onceTargets?.Contains(id) == true) continue;
                        var pos = monster.Walk.Position(now);
                        if (!SwingInReach(player, monster, state.From, pos, strikeReach) || !InStrikeArc(pos)) continue;
                        if (targetFilter is not null && !targetFilter(id, pos)) continue;
                        double distance = Dist(pos, state.To);
                        if (primary.Value is null || distance < primary.Distance
                            || (distance == primary.Distance && id < primary.Key))
                            primary = (id, monster, pos, distance);
                    }
                }
                found = primary.Value is not null ? [primary] : [];
                if (primary.Value is not null) state.Centre = primary.At;
            }
            else
            {
                found = [];
                if (state.Sunder is null && state.IceCrash is null && state.Tectonic is null)
                {
                    if (centres is null) CollectTargetsAt(state.Centre, found);
                    else
                        for (int i = 0; i < centres.Count; i++)
                            CollectTargetsAt(centres[i], found);
                    if (state.ShieldUse is { } shieldUse)
                        found.RemoveAll(target => !shieldUse.Includes(target.Key, target.At, LivingCollision.Size(target.Value)));
                }
                if (state.ElementalHit)
                {
                    state.Element = SelectElementalHitElement(player, skillId, state.AdmittedGem, context.Sequence, context.Repeat);
                    if (state.Element >= ElementalHitOnly.Length) return false;
                    state.SkillStats = new Dictionary<uint, int>(state.SkillStats) { [ElementalHitOnly[state.Element]] = 1 };
                    state.AdmittedGem = state.AdmittedGem with { Stats = state.SkillStats };
                    int strikeReach = HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon) + 2;
                    var primary = found.Where(entry => (state.TargetId == 0 || entry.Key == state.TargetId)
                            && !entry.Value.WorldHidden && SwingInReach(player, entry.Value, state.From, entry.At, strikeReach))
                        .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key).FirstOrDefault();
                    found.Clear();
                    if (primary.Value is not null) found.Add(primary);
                }
                if (state.PestilentStrike && overlay.SingleStrikeTarget is null)
                {
                    int strikeReach = HandMeleeSkillReach(player, gem.Effect, state.Hand, context.Sequence, state.SkillStats, state.Weapon) + 2;
                    var origin = player.Walk.Position(now);
                    var primary = found.Where(entry => (state.TargetId == 0 || entry.Key == state.TargetId)
                            && !entry.Value.WorldHidden && SwingInReach(player, entry.Value, origin, entry.At, strikeReach))
                        .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key).FirstOrDefault();
                    found.Clear();
                    if (primary.Value is not null) found.Add(primary);
                }
            }
            if (state.Hexblast)
            {
                (uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance) primary = default;
                if (state.TargetId != 0)
                {
                    for (int i = 0; i < found.Count; i++)
                        if (found[i].Key == state.TargetId) { primary = found[i]; break; }
                }
                else
                {
                    bool hasBest = false, bestHex = false;
                    for (int i = 0; i < found.Count; i++)
                    {
                        var entry = found[i];
                        bool hasHex = HexblastHex(entry.Value, now) is not null;
                        if (!hasBest || (hasHex && !bestHex)
                            || (hasHex == bestHex && (entry.Distance < primary.Distance
                                || (entry.Distance == primary.Distance && entry.Key < primary.Key))))
                        {
                            primary = entry;
                            hasBest = true;
                            bestHex = hasHex;
                        }
                    }
                }
                found.Clear();
                if (primary.Value is not null)
                {
                    found.Add(primary);
                    state.Centre = primary.At;
                    if (HexblastHex(primary.Value, now) is not null)
                        CollectTargetsAt(primary.At, found, skipKey: primary.Key);
                }
            }
            if (overlay.Once is not null) foreach (var f in found) overlay.Once.Add(f.Key);
            if (state.TravellingSweep) state.SweepStart = AreaTime(player);
            if (state.TravellingSweep && !state.Fissure)
            {
                found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                state.Reach = state.VaalWave
                    ? [.. found.Select(f => GroundSlamWave.VaalAdvanceSeconds(f.Distance, state.Radius))]
                    : state.Wave
                        ? [.. found.Select(f => GroundSlamWave.AdvanceSeconds(f.Distance))]
                        : overlay.IncinerateWave is { } fireWave
                            ? [.. found.Select(f => f.Distance / fireWave.Speed)]
                            : [.. found.Select(f => IceNovaRing.Reach(f.Distance, state.Radius, artVariation))];
            }
            if (state.Fissure)
            {
                state.FissureEnd = VolcanicFissureSweep.End(player.Layout, state.From, state.To, state.Radius);
                ScheduleFissureEruption(player, ProjectilesFor(player), skillId, gem, state.From, state.FissureEnd,
                    now, state.Epoch, state.CriticalRoll, context.Sequence, context.Repeat, state.DamageMore * state.HitAndAilmentMore,
                    state.CryExerted == true, state.SeismicExerted, state.RadiusMore, state.RallyingDamage, overlay.FistArea,
                    slam: state.OwnSlam ? state.AdmittedGem : null, hand: state.Hand, weapon: state.Weapon, offCritical: state.OffCritical);
            }
            state.Targets.Clear();
            state.Targets.EnsureCapacity(state.Targets.Count + found.Count);
            for (int i = 0; i < found.Count; i++)
                state.Targets.Add((found[i].Key, found[i].Value));
            if (state.VaalSweep && state.OwnerContact && state.SkillStat(global::Stat.VaalSweepAdditionalBaseRadiusForPush) is > 0 and var extraPushRadius)
            {
                var pushStats = SkillAreaStats(player, state.AreaStats, gem.Effect);
                int pushBase = SkillArea.BaseRadius(state.EffectId, pushStats.GetValueOrDefault) + extraPushRadius;
                double pushRadius = SkillArea.Radius(pushBase, pushStats.GetValueOrDefault, spell: false) * state.RadiusMore * state.ChargeRadius;
                PushVaalSweepOuterRingLocked(player, state.Centre, state.Radius, pushRadius, now, state.SkillStats);
            }
            bool nova = overlay.TargetFilter is not null && ShockNovaEffect(SkillsFor(player).EffectId(gem.Effect));
            bool winterOrb = overlay.TargetFilter is not null && IsWinterOrb(gem.Effect);
            if (!state.TravellingSweep && state.TargetId == 0 && overlay.ContactTargets is null
                && (overlay.TargetFilter is null || nova || winterOrb)
                && state.OwnerContact && player.ProjectileRuntime is { Active: true } hydroRuntime)
                hydroRuntime.HydrospheresInArea(skillId, gem.Effect, state.Centre, state.Radius, state.Spell, state.CriticalRoll,
                    overlay.TargetFilter, nova || winterOrb ? state.DamageMore * state.HitAndAilmentMore : 1, overlay.ExtraShockChance);

            HashSet<uint>? struck = null;
            HashSet<uint> StruckSet()
            {
                if (struck is not null) return struck;
                struck = new HashSet<uint>(state.Targets.Count + state.Spirit.Count);
                for (int i = 0; i < state.Targets.Count; i++) struck.Add(state.Targets[i].Id);
                state.Struck = struck;
                return struck;
            }
            if (state.Spirit.Count > 0)
            {
                var struckSet = StruckSet();
                foreach (uint id in state.Spirit)
                {
                    if (struckSet.Contains(id)) continue;
                    if (player.Area.Monsters.TryGetValue(id, out var s))
                    {
                        if (!s.Dead && s.Life > 0 && !s.NonTargetable && (!state.Melee || MonsterFlight.IsMeleeReachable(s))
                            && (overlay.AdditionalStrikeTargets is null || s is { Hostile: true, OwnerId: null, WorldHidden: false })
                            && struckSet.Add(id))
                            state.Targets.Add((id, s));
                    }
                    else if (struckSet.Add(id) && state.OwnerContact && overlay.AdditionalStrikeTargets is null
                        && player.ProjectileRuntime is { Active: true } spiritRuntime)
                        spiritRuntime.HydrosphereSkillHit(id, skillId, state.AdmittedGem, spell: false,
                            state.CriticalRoll, area: false, weapon: state.Weapon, weaponCritical: state.SwingCritical,
                            criticalOverride: state.ShatteringCritical,
                            freezeDamageMore: state.GlacialFreezeMore,
                            more: state.PhaseDamageMore * state.HitAndAilmentMore * overlay.HitMore);
                }
            }
            if (state.Echo?.Centre is { } at)
            {
                var struckSet = StruckSet();
                foreach (var entry in player.Area.MonstersNear(at, state.Radius))
                    if (entry.Value.Hostile && !entry.Value.Dead && entry.Value.Life > 0
                        && (!state.Melee || MonsterFlight.IsMeleeReachable(entry.Value))
                        && Dist(entry.Value.Walk.Position(now), at) <= state.Radius && struckSet.Add(entry.Key))
                        state.Targets.Add((entry.Key, entry.Value));
            }
            if (state.ElementalHit)
            {
                state.ElementalHitStruck = StruckSet();
                state.ElementalHitContacts = state.Targets.Count;
            }
            if (state.Melee && overlay.Hammer is null && overlay.AllowMeleeSplash && overlay.Boneshatter?.Pulse != true
                && overlay.InfernalBlast is null && (state.Targets.Count > 0 || state.ElementalHit)
                && SkillsFor(player).IsStrike(gem.Effect))
            {
                var merged = SkillAreaStats(player, SupportedSkill(player, skillId).Stats, gem.Effect);
                int SplashStat(uint key) => merged.GetValueOrDefault(key);
                var ordinarySplash = MeleeSplash.Settings(SplashStat);
                if (ordinarySplash is null && IsDualStrike(state.EffectId)
                    && (SplashStat(global::Stat.DualStrikeMeleeSplashWhileWieldingMace) != 0 && WeaponProfileFor(player).Mace
                        || SplashStat(global::Stat.DualStrikeMeleeSplashWithOffHandWeapon) != 0 && state.Hand == AttackHand.Both))
                {
                    state.OffHandSplash = SplashStat(global::Stat.DualStrikeMeleeSplashWithOffHandWeapon) != 0;
                    ordinarySplash = MeleeSplash.Settings(SplashStat, inherentDamagePct: 0);
                }
                if (state.ElementalHit) state.ElementalHitSplash = ordinarySplash;
                else if (ordinarySplash is { } splash)
                    SetPendingMeleeSplash(state, splash);
                else if (state.EffectId == "GlacialHammer" && SplashStat(global::Stat.GlacialHammerMeleeSplashWithColdDamage) != 0
                    && MeleeSplash.Settings(SplashStat, inherentDamagePct: 0) is { } coldSplash)
                {
                    state.ColdOnlySplash = true;
                    SetPendingMeleeSplash(state, coldSplash);
                }
            }
        }

        state.FissureOrigin = ProjectileSession.Vector(state.From);
        var fissurePath = state.Fissure ? ProjectileSession.Vector(state.FissureEnd) - state.FissureOrigin : default;
        state.FissureLength = fissurePath.Length;
        state.FissureDirection = fissurePath.Unit;
        state.FissureContacts = state.Fissure ? [] : null;
        state.FortificationGranted = state.ShieldUse?.FortificationGranted == true || state.Lacerate?.FortificationGranted == true;
        state.RageGranted = overlay.Hammer is not null || state.ShieldUse?.RageGranted == true || state.Lacerate?.RageGranted == true;
        state.HolyHammers = overlay.Hammer is null && !state.Spell ? HolySweepHammers.For(state.SkillStat) : null;
        state.HammerTargets = state.HolyHammers is not null ? [] : null;
        state.BloodMore = BloodChargeDamageMore(player, state.SkillStat);
        state.BloodSpell = state.Spell && IsBloodSpell(state.EffectId);
        state.Reap = state.BloodSpell && IsReap(state.EffectId);
        state.ImpactArt = !state.Spell && overlay.Hammer is null ? MeleeImpactArt(state.EffectId) : null;
        return true;
    }

    static async Task<bool> AddFissureContactsAsync(AreaHitExecutionState state)
    {
        var player = state.Player;
        var overlay = state.Overlay;
        var contacts = state.FissureContacts!;
        contacts.Clear();
        var struck = state.Struck ??= new HashSet<uint>();
        while (state.FissureFront < state.FissureLength)
        {
            double speed = GroundSlamWave.CellsPerSecond;
            double next = state.FissureFront < 0 ? 0 : Math.Min(state.FissureLength, state.FissureFront + speed * FrameMs / 1000d);
            if (!await WaitProjectileTime(player, state.SweepStart + GroundSlamWave.AdvanceSeconds(next), state.Epoch))
                return false;
            using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
            {
                if (!player.ProjectileActive(state.Epoch) || player.PlayerLife == 0) return false;
                double start = Math.Max(0, state.FissureFront);
                if (state.FissureFront >= 0)
                    next = Math.Clamp((AreaTime(player) - state.SweepStart) * speed, next, state.FissureLength);
                state.FissureFront = next;

                var midpoint = state.FissureOrigin + state.FissureDirection * ((start + next) / 2);
                double now = ProjectileWorldTime(player);
                foreach (var (id, monster) in player.Area.MonstersNear((midpoint.X, midpoint.Y), state.Radius + (next - start) / 2))
                {
                    if (id == overlay.ExcludeMonster || !monster.Hostile || monster.Dead || monster.Life == 0 || monster.NonTargetable || monster.OwnerId is not null
                        || monster.WorldHidden || struck.Contains(id) || (state.Melee && !MonsterFlight.IsMeleeReachable(monster))
                        || (overlay.SingleStrikeTarget is not null && id != overlay.SingleStrikeTarget)
                        || (state.Context.StrikeIndex > 0
                            ? SkillMultiStrike.WasHitBeforeUse(state.AlreadyHit, id) : overlay.Once?.Contains(id) == true))
                        continue;
                    var at = monster.Walk.Position(now);
                    double distance = VolcanicFissureSweep.ContactDistance(state.FissureOrigin, state.FissureDirection, start, next, at, state.Radius);
                    if (double.IsFinite(distance) && (overlay.TargetFilter is null || overlay.TargetFilter(id, at)))
                        contacts.Add((id, monster, distance));
                }
                contacts.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Id.CompareTo(b.Id));
                foreach (var (id, monster, _) in contacts)
                {
                    struck.Add(id);
                    overlay.Once?.Add(id);
                    state.Targets.Add((id, monster));
                }
            }
            if (contacts.Count > 0) return true;
        }
        return false;
    }
}
