using GameServer.Core.Protocol.Instance;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageType = GameServer.Core.World.DamageType;
using HitResistances = GameServer.Core.World.HitResistances;
using RandomRolls = GameServer.Core.World.RandomRolls;

public static partial class Game
{
    static SweepHitCoreFast CaptureSweepHitCoreFast(Player player, IReadOnlyDictionary<uint, int> playerStats) => new()
    {
        LifeFlaskChargeOnHit = playerStats.GetValueOrDefault(global::Stat.LifeFlasksGainAChargeOnHitOncePerSecond) > 0,
        NonUniqueFlaskChargeOnHit = playerStats.GetValueOrDefault(global::Stat.FlasksGainXChargesOnHitOncePerSecondVsNonUnique) > 0,
        DivineChargeOnHit = playerStats.GetValueOrDefault(global::Stat.GainDivineChargeOnHitPct) > 0,
        HallowOnHit = playerStats.GetValueOrDefault(global::Stat.InflictHallowingFlameOnHitWhileOnConsecratedGround) != 0,
        MonsterChargeWhenHit = !ItemEffectRules.Enabled || ItemEffectRules.For(player).MonsterWhenHitCharges.Length > 0,
        MapRadiusBlock = MapModsOf(player)?.Get(global::Stat.MapCanOnlyDamageEnemiesInXRadius) > 0,
    };

    static readonly uint[] OnHitChargeBuffStats =
    [
        global::Stat.GainArcaneSurgeOnHitChanceWithSpellsWhileAtMaximumPowerChargesPct,
        global::Stat.GainOnslaughtOnHitChanceWhileAtMaximumFrenzyChargesPct,
        global::Stat.IntimidateOnHitChanceWithAttacksWhileAtMaximumEnduranceChargesPct,
    ];

    static readonly IReadOnlyDictionary<uint, int> EmptySweepLocal = new Dictionary<uint, int>();

    readonly record struct VictimHitOutcome(
        MonsterHit? Applied,
        byte HitCode,
        int Damage,
        bool Critical,
        string? Resistance,
        List<byte[]>? Ignited,
        List<byte[]>? Bled,
        string IgniteLog,
        string BleedLog,
        StunHit Stun,
        SpawnedMonster.NativeKnockback? NativeKnockback,
        bool StopLoop,
        bool Evaded = false,
        bool MonsterBlocked = false,
        byte BlockedAngle = 0,
        ushort BlockedRecoveryMs = 0,
        bool BlockedCritical = false,
        bool ImpaleReflected = false,
        bool CriticalCut = false);

    sealed class PendingMeleeSplash((int Radius, double More) settings)
    {
        public readonly (int Radius, double More) Settings = settings;
    }

    static readonly RuleTable<AreaHitExecutionState, PendingMeleeSplash> PendingMeleeSplashes = new();
    static readonly RuleTable<AreaSweepSnapshot, AreaSweepSnapshot> SplashAreaSnapshots = new();

    static Penetration.PerType WithLowManaLightningPenetration(Player player,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats,
        Penetration.PerType pen)
    {
        long bonus = (long)playerStats.GetValueOrDefault(global::Stat.LightningPenetrationPctWhileOnLowMana)
            + (skillStats?.GetValueOrDefault(global::Stat.LightningPenetrationPctWhileOnLowMana) ?? 0);
        if (bonus == 0 || player.Pools.Mana == 0 || (ulong)player.PlayerMana * 2 > player.Pools.Mana
            || playerStats.GetValueOrDefault(Penetration.ElementalProhibition) != 0
            || skillStats?.GetValueOrDefault(Penetration.ElementalProhibition) != 0)
            return pen;
        return pen with { Lightning = ActorScale.Saturate((long)pen.Lightning + bonus) };
    }

    static void SetPendingMeleeSplash(AreaHitExecutionState state, (int Radius, double More) settings) =>
        PendingMeleeSplashes.AddOrUpdate(state, new(settings));

    static void ExpandMeleeSplashLocked(AreaHitExecutionState state, uint strikeId, SpawnedMonster struck,
        double at, (int Radius, double More) splash)
    {
        var player = state.Player;
        var splashAt = struck.Walk.Position(at);
        foreach (var (sid, sm) in player.Area.MonstersNear(splashAt, splash.Radius + 10))
            if (sid != strikeId && sm.Hostile && !sm.Dead && sm.Life > 0 && !sm.NonTargetable && sm.OwnerId is null && !sm.WorldHidden
                && MonsterFlight.IsMeleeReachable(sm) && sm.Walk.Position(at) is var smAt
                && MeleeSplash.InRange(splash.Radius, Dist(smAt, splashAt), LivingCollision.Size(sm))
                && MeleeArcSight(player, splashAt, smAt))
            {
                (state.SplashIndexMore ??= [])[state.Targets.Count] = splash.More;
                state.Targets.Add((sid, sm));
                state.Overlay.Once?.Add(sid);
            }
    }

    // The helmet enchant's stat names these gems (Stats.BelongsActiveSkillsKey), not Heavy Strike alone.
    static int HeavyStrikeDoubleDamageChance(string? effectId, IReadOnlyDictionary<uint, int> playerStats) =>
        effectId is "HeavyStrike" or "HeavyStrikeAltX" or "HeavyStrikeAltY" or "VaalHeavyStrike"
            ? playerStats.GetValueOrDefault(global::Stat.HeavyStrikeChanceToDealDoubleDamagePct) : 0;

    static HitRollModifiers WithAddedDoubleDamage(HitRollModifiers rolls, int chance) =>
        chance == 0 ? rolls : rolls with { DoubleDamageChance = ActorScale.Saturate(
            (long)rolls.DoubleDamageChance + chance) };

    static AreaSweepSnapshot? BuildSweepOffensiveSnapshotLocked(AreaHitExecutionState state, SpawnedMonster firstVictim,
        bool forceArea = false)
    {
        var context = state.Context;
        var overlay = state.Overlay;
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        var skillStats = state.SkillStats;

        IReadOnlyDictionary<uint, int> playerStats;
        BloodSpellCast? bloodDebuff = null;
        if (overlay.SuspendedSpell is { } saved)
            playerStats = saved.HitInputs.Caster;
        else
        {
            playerStats = CharacterPlayerStats(player);
            if (state.BloodSpell)
                bloodDebuff = CaptureBloodSpell(player, skillId, state.Reap, playerStats, skillStats,
                    state.BloodMore * state.DamageMore, ProjectileWorldTime(player));
        }
        PlayerSkillSource? goreShockwave = !state.Spell && state.LinkedSource && SkillsFor(player).IsMelee(gem.Effect)
            && state.AdmittedGem.WornGrant is not { EffectId: GoreShockwaveEffect }
            ? GoreShockwaveForHit(player, playerStats)
            : null;
        int extraArcRolls = state.Spell ? (overlay.SuspendedSpell?.ExtraDamageRolls ?? ArcExtraRolls(player, state.EffectId, playerStats)) : 0;

        var shield = state.Spell || overlay.RetainedAttack is not null ? null : ShieldWeapon(player, skillId);
        var swingWeapon = overlay.RetainedAttack?.Weapon ?? shield ?? OffHandSwing(player, state.Hand);
        var sourceWeapon = overlay.RetainedAttack?.Weapon ?? shield ?? HandWeapon(player, state.Hand);
        string? sweepWeaponClass = !state.Spell ? (sourceWeapon.ItemClass ?? "") : null;
        var local = state.Spell || shield is not null ? null : sourceWeapon.LocalSources;
        bool attackContact = !state.Spell && shield is null && SkillsFor(player).IsAttack(gem.Effect);
        bool weaponAttack = attackContact && sourceWeapon.ItemClass is not null;
        bool clawAttack = false;
        TinctureKillBonus? tinctureKill = null;
        Item? weaponContactSource = null;
        int weaponWitherChance = 0;
        bool sweepMeleeWeapon = false;
        if (weaponAttack)
        {
            clawAttack = WeaponIdentity.CountsAs(sourceWeapon.ItemClass, local, "Claw");
            tinctureKill = TinctureKillBonusFor(player, playerStats, state.Hand);
            weaponContactSource = SkeletonWeaponContactSource(player, state.Hand, local);
            sweepMeleeWeapon = sourceWeapon.Melee;
            weaponWitherChance = local?.GetValueOrDefault(global::Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0;
        }
        bool? hitArea = forceArea ? true
            : overlay.Boneshatter?.Pulse ?? (overlay.InfernalBlast is not null ? true
                : state.InfernalStrike || state.PestilentStrike || state.EffectId == "StaticStrike" ? false
                : IsSmite(gem.Effect) ? overlay.SingleStrikeTarget is null : (bool?)null);
        var capturedInputs = overlay.SuspendedSpell?.HitInputs ?? SupportedHitInputsFor(player, skillId, area: hitArea,
            weapon: sourceWeapon, charges: state.Discharge?.Charges, capturedGem: state.AdmittedGem,
            projectile: false, addedChaos: 0, totem: false, projectileTotemLife: null,
            baseExtra: overlay.BaseExtra, meleeSplash: forceArea);
        if (capturedInputs is null)
            return null;

        var bothOff = shield is null && state.Hand == AttackHand.Both ? OffhandWeaponFor(player) : null;
        var offInputs = bothOff is not null
            ? SupportedHitInputsFor(player, skillId, area: hitArea, weapon: bothOff, charges: state.Discharge?.Charges,
                capturedGem: state.AdmittedGem, projectile: false, addedChaos: 0, totem: false, projectileTotemLife: null,
                meleeSplash: forceArea)
            : null;
        if (forceArea && state.ColdOnlySplash)
        {
            capturedInputs = capturedInputs with { AilmentSourceType = DamageType.Cold };
            if (offInputs is not null) offInputs = offInputs with { AilmentSourceType = DamageType.Cold };
        }
        if (overlay.RetainedAttack?.OverheatMore is double overheatMore)
        {
            capturedInputs = capturedInputs with { ReleaseAilmentMore = overheatMore };
            if (offInputs is not null) offInputs = offInputs with { ReleaseAilmentMore = overheatMore };
        }
        WeaponHitTrigger[]? weaponTriggers = null;
        bool splitDualStrike = offInputs is not null && IsDualStrike(state.EffectId);
        if (state.OwnerContact && attackContact && !capturedInputs.Secondary
            && (weaponAttack || sourceWeapon.Melee && SkillsFor(player).IsMelee(gem.Effect)))
        {
            weaponTriggers = overlay.RetainedAttack is null
                ? CaptureWeaponHitTriggers(player, skillId, state.Hand, sourceWeapon, offInputs is null ? null : bothOff,
                    meleeHit: SkillsFor(player).IsMelee(gem.Effect))
                : overlay.RetainedAttack.WeaponHitTriggers;
            if (!forceArea)
                TriggerGhostCannonsOnAttackLocked(player, state.Hand, sourceWeapon, offInputs is null ? null : bothOff,
                    firstVictim.Walk.Position(AreaTime(player)), AreaTime(player));
        }
        BowKillTrigger? bowKillTrigger = state.OwnerContact && weaponAttack && !capturedInputs.Secondary && overlay.RetainedAttack is null
            ? CaptureBowKillTrigger(player, sourceWeapon, playerStats)
            : null;
        IReadOnlyDictionary<uint, int>? offHandLocal = null;
        Item? secondWeaponContactSource = null;
        string? secondSweepWeaponClass = null;
        if (weaponAttack && offInputs is not null)
        {
            offHandLocal = bothOff?.LocalSources;
            secondWeaponContactSource = SkeletonWeaponContactSource(player, AttackHand.Off, offHandLocal);
            sweepMeleeWeapon |= bothOff is { Melee: true, ItemClass: not null };
            secondSweepWeaponClass = bothOff?.ItemClass;
            clawAttack |= WeaponIdentity.CountsAs(secondSweepWeaponClass, bothOff?.LocalSources, "Claw");
            weaponWitherChance = Math.Max(weaponWitherChance,
                offHandLocal?.GetValueOrDefault(global::Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0);
        }
        if (state.AddedChaos > 0 || overlay.PrepaidRawExtra > 0 || overlay.BaseChaos > 0)
        {
            double added = overlay.BaseChaos
                + ((double)state.AddedChaos + overlay.PrepaidRawExtra) * AddedEffectiveness(player, state.AdmittedGem.Effect, state.AdmittedGem.Level);
            capturedInputs = capturedInputs with { Raw = capturedInputs.Raw.Add(DamageType.Chaos, new(added, added)) };
            offInputs = offInputs is null ? null : offInputs with { Raw = offInputs.Raw.Add(DamageType.Chaos, new(added, added)) };
        }
        int totalExertWarcries = !state.Attack ? 0 : (state.CryExerted == true ? 1 : 0) + state.OtherWarcries + (state.RallyingDamage.HasValue ? 1 : 0);
        int rollWarcries = state.CriticalRoll.MirageWarcryExerted ? Math.Max(1, totalExertWarcries) : totalExertWarcries;
        long exertedIncreased = (!state.Attack ? 0 : ExertedAttackIncreasedDamage(playerStats, skillStats,
            rollWarcries,
            state.SeismicExerted, state.AncestralTargets > 0)) + overlay.ExtraDamageIncreased;
        long additionalIncreased = PlayerHitDamage.VsBlindedDamageStat is var blindKey
            ? (long)playerStats.GetValueOrDefault(blindKey) + state.AdmittedGem.Stats.GetValueOrDefault(blindKey) : 0;

        bool primaryChills = attackContact && !capturedInputs.Secondary
            && MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats, false, sourceWeapon.ItemClass, local);
        bool secondChills = offInputs is { Secondary: false }
            && MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats, false, bothOff?.ItemClass, bothOff?.LocalSources);
        bool onlyOff = forceArea && state.OffHandSplash && offInputs is not null;
        bool doubleMain = !onlyOff && offInputs is not null && IsDualStrike(state.EffectId)
            && playerStats.GetValueOrDefault(global::Stat.DualStrikeMainHandDealsDoubleDamagePct) is int chance and > 0
            && RandomRolls.Chance(chance, 100, AreaRng(player));
        bool captureHandHits = offInputs is not null && primaryChills != secondChills;

        // A mirage's area hit takes no SkillDamageContext, unlike its projectiles and target-dependent hits.
        double mirageMore = state.MirageProxy
            ? CoveredInSpidersMore(playerStats.GetValueOrDefault(global::Stat.CoveredInSpidersDamagePlusPctFinal)) : 1;

        DamagePacket Hit(long increased, out SweepHandHits? handHits, bool? burning = null)
        {
            SweepHandHits? capturedHands = null;
            DamagePacket HandHit(SupportedHitInputs inputs) => SupportedHitFrom(
                burning is bool active ? inputs with
                { BurningWeaponMeleeBonus = active ? inputs.BurningWeaponMeleeModifier : 0 } : inputs,
                suppress: !state.MirageProxy, additionalIncreased: increased).Scale(mirageMore);
            var hit = shield is not null ? HandHit(capturedInputs)
                : SupportedSwingHit(player, skillId, state.Hand, w =>
                {
                    bool isOff = w is not null && offInputs is not null;
                    if (onlyOff && !isOff) return DamagePacket.Empty;
                    var result = HandHit(isOff ? offInputs! : capturedInputs);
                    if (doubleMain && !isOff) result = result.Scale(2);
                    if (captureHandHits)
                    {
                        var captured = capturedHands ?? new SweepHandHits(DamagePacket.Empty, DamagePacket.Empty);
                        capturedHands = isOff ? captured with { Off = result } : captured with { Main = result };
                    }
                    return result;
                });
            handHits = capturedHands;
            if (handHits is { } parts)
            {
                var (mainMore, _) = HandDamageMore(player, state.AdmittedGem.Stats);
                handHits = parts with { Main = mainMore == 1 ? parts.Main : parts.Main.Scale(mainMore) };
            }
            if (state.Ruthless.HitMore != 1) hit = hit.Scale(state.Ruthless.HitMore);
            if (overlay.ScaledBlastChaos > 0) hit = hit.Add(DamageType.Chaos, new(overlay.ScaledBlastChaos, overlay.ScaledBlastChaos));
            return hit;
        }

        int burningMain = capturedInputs.BurningWeaponMeleeModifier;
        int burningOff = offInputs?.BurningWeaponMeleeModifier ?? 0;
        bool initiallyBurning = false;
        SweepHandHits? alternateBurningHands = null, alternateBlindedBurningHands = null;
        DamagePacket? alternateBurningHit = null, alternateBlindedBurningHit = null;
        if (burningMain != 0 || burningOff != 0)
        {
            initiallyBurning = capturedInputs.BurningWeaponMeleeBonus != 0 || (offInputs?.BurningWeaponMeleeBonus ?? 0) != 0;
            alternateBurningHit = Hit(exertedIncreased, out alternateBurningHands, !initiallyBurning);
            if (additionalIncreased != 0)
                alternateBlindedBurningHit = Hit(exertedIncreased + additionalIncreased, out alternateBlindedBurningHands, !initiallyBurning);
        }

        AreaSkillDamageProfile Profile(long increased)
        {
            var hit = Hit(increased, out var handHits);
            var (handMain, handDual) = !state.Spell && shield is null
                ? HandDamageMore(player, state.AdmittedGem.Stats) : (1d, 1d);
            if (state.Hand == AttackHand.Off) handMain = 1;
            bool isMelee = SkillsFor(player).IsMelee(gem.Effect);
            string primaryHand = state.Spell ? "spell" : state.Hand == AttackHand.Off ? "off_hand" : "main_hand";
            var mainIgnite = SupportedHandIgnite(player, skillId, state.Spell, primaryHand, playerStats, capturedInputs, increased);
            var mainBleed = SupportedHandBleed(player, skillId, state.Spell, primaryHand, playerStats, swingWeapon, isMelee, capturedInputs, increased);
            var mainPoison = SupportedHandPoison(player, skillId, state.Spell, primaryHand, playerStats, swingWeapon, capturedInputs, increased);
            MonsterIgnites.Settings? offIgnite = null, offBleed = null;
            MonsterPoisons.Settings? offPoison = null;
            if (!state.Spell && shield is null && offInputs is not null && bothOff is not null)
            {
                offIgnite = SupportedHandIgnite(player, skillId, false, "off_hand", playerStats, offInputs, increased);
                offBleed = SupportedHandBleed(player, skillId, false, "off_hand", playerStats, bothOff, isMelee, offInputs, increased);
                offPoison = SupportedHandPoison(player, skillId, false, "off_hand", playerStats, bothOff, offInputs, increased);
            }
            return new(hit,
                MergeSwingAilment(mainIgnite, offIgnite, handMain, handDual),
                MergeSwingAilment(mainBleed, offBleed, handMain, handDual),
                MergeSwingPoison(mainPoison, offPoison, handMain, handDual)) { HandHits = handHits };
        }

        var sweepProfile = Profile(exertedIncreased);
        double targetEffectiveness = AddedEffectiveness(player, state.AdmittedGem.Effect, state.AdmittedGem.Level);
        var sweepSpider = CaptureSpiderDamage(player, capturedInputs, targetEffectiveness, context: true, local: local,
            bow: false, offHand: state.Hand == AttackHand.Off,
            required: splitDualStrike || HasLocalTargetDamage(bothOff?.LocalSources)
                || (offInputs?.Conversion.HasRandomElementGain ?? false),
            extraIncreased: exertedIncreased, forMarkedTarget: true);
        double mainHandMore = 1, dualWieldMore = 1;
        SpiderDamageSource? sweepOffSpider = null;
        if (sweepSpider is not null && !state.Spell && shield is null)
        {
            if (state.Hand != AttackHand.Off)
                (mainHandMore, dualWieldMore) = HandDamageMore(player, state.AdmittedGem.Stats);
            else
                (_, dualWieldMore) = HandDamageMore(player, state.AdmittedGem.Stats);
            if (offInputs is not null)
                sweepOffSpider = CaptureSpiderDamage(player, offInputs, targetEffectiveness, context: true,
                    local: EquippedOffhandWeaponFor(player)?.LocalSources, bow: false, offHand: true, required: true,
                    extraIncreased: exertedIncreased);
        }
        var blindedProfile = additionalIncreased != 0 ? Profile(exertedIncreased + additionalIncreased) : null;
        var pen = WithLowManaLightningPenetration(player, playerStats, skillStats,
            Penetration.Of(playerStats, Stats, attack: !state.Spell, skillStats, local));
        if (!state.Spell && state.EffectId == "FrostBlades"
            && playerStats.GetValueOrDefault(Penetration.ElementalProhibition) == 0
            && skillStats.GetValueOrDefault(Penetration.ElementalProhibition) == 0)
            pen = pen with
            {
                Cold = ActorScale.Saturate((long)pen.Cold
                    + playerStats.GetValueOrDefault(global::Stat.FrostBladesMeleeDamagePenetratesPctColdResistance)
                    + skillStats.GetValueOrDefault(global::Stat.FrostBladesMeleeDamagePenetratesPctColdResistance)),
            };
        var mods = HitResistMods(playerStats, skillStats, local);
        int sweepMultiplier = (overlay.RetainedAttack?.CriticalMultiplier ?? overlay.SuspendedSpell?.CriticalMultiplier
                ?? SupportedCriticalMultiplier(player, skillId, sourceWeapon))
            + state.FlurryBonus.CriticalMultiplier + overlay.ExtraCriticalMultiplier;
        if (state.FinalSpellRepeat)
            sweepMultiplier = CriticalStrikePolicy.FinalRepeatMultiplier(sweepMultiplier, playerStats, skillStats);
        AttackAccuracyProfile accuracy = default;
        AttackAccuracyProfile offHandAccuracy = default;
        if (!state.Spell)
        {
            long exertedAcc = !state.Attack ? 0 : ExertedAttackAccuracyIncrease(totalExertWarcries, playerStats, skillStats);
            accuracy = overlay.RetainedAttack is { } retained && (!state.Bladestorm || state.MirageProxy)
                ? retained.Accuracy
                : SupportedAccuracy(player, skillId, splitDualStrike ? AttackHand.Main : state.Hand, exertedAcc);
            if (state.Hand == AttackHand.Both && overlay.RetainedAttack is null)
                offHandAccuracy = SupportedAccuracy(player, skillId, AttackHand.Off, exertedAcc);
        }
        var skillCatalog = SkillsFor(player);
        bool isMeleeSkill = !state.Spell && skillCatalog.IsMelee(gem.Effect);
        bool isAttackSkill = !state.Spell && skillCatalog.IsAttack(gem.Effect);
        bool isStrikeSkill = !state.Spell && skillCatalog.IsStrike(gem.Effect);
        bool isMovementSkill = skillCatalog.IsMovement(gem.Effect);
        var leech = Game.WithExertedAttackLeech(
            MasteryMechanics.WithClawHandGain(
                HitLeechSources(playerStats, !state.Spell, skillStats, local, isMeleeSkill,
                    secondary: state.HitPlan.Kind == SkillHitKind.Secondary),
                playerStats, sourceWeapon, state.Hand == AttackHand.Off),
            totalExertWarcries, playerStats, skillStats,
            ambush: overlay.RetainedAttack?.AmbushExerted ?? state.CriticalRoll.AmbushExerted);
        var impale = WeaponImpaleRules(playerStats, Stats, !state.Spell, skillStats,
            state.Spell || shield is not null ? null : sourceWeapon, melee: isMeleeSkill);
        var criticalImpale = WeaponImpaleRules(playerStats, Stats, !state.Spell, skillStats,
            state.Spell || shield is not null ? null : sourceWeapon, critical: true, melee: isMeleeSkill);

        int exertKnockback = totalExertWarcries > 0
            ? ActorScale.Saturate((long)playerStats.GetValueOrDefault(global::Stat.ExertedAttackKnockbackChancePct)
                + skillStats.GetValueOrDefault(global::Stat.ExertedAttackKnockbackChancePct)) : 0;
        IReadOnlyDictionary<uint, int> ailmentSkillStats;
        if (overlay.RemoveStunAndKnockback)
        {
            var adjusted = new Dictionary<uint, int>(skillStats)
            {
                [global::Stat.BaseGlobalChanceToKnockbackPct] = -playerStats.GetValueOrDefault(global::Stat.BaseGlobalChanceToKnockbackPct),
            };
            if (overlay.ExtraUnnerveOnHit)
                adjusted[global::Stat.ChanceToUnnerveOnHitPct] = 100;
            ailmentSkillStats = adjusted;
        }
        else if (exertKnockback != 0 || overlay.ExtraKnockbackDistancePct != 0 || overlay.ExtraUnnerveOnHit
            || (overlay.OffHandWeapon && skillStats.GetValueOrDefault(global::Stat.GlobalKnockback) != 0))
        {
            var adjusted = new Dictionary<uint, int>(skillStats);
            if (exertKnockback != 0)
                adjusted[global::Stat.BaseGlobalChanceToKnockbackPct] = ActorScale.Saturate((long)exertKnockback
                    + adjusted.GetValueOrDefault(global::Stat.BaseGlobalChanceToKnockbackPct));
            if (overlay.ExtraKnockbackDistancePct != 0)
                adjusted[global::Stat.KnockbackDistancePlusPct] = adjusted.GetValueOrDefault(global::Stat.KnockbackDistancePlusPct) + overlay.ExtraKnockbackDistancePct;
            if (overlay.ExtraUnnerveOnHit)
                adjusted[global::Stat.ChanceToUnnerveOnHitPct] = 100;
            if (overlay.OffHandWeapon && adjusted.GetValueOrDefault(global::Stat.GlobalKnockback) != 0
                && adjusted.GetValueOrDefault(global::Stat.BaseGlobalChanceToKnockbackPct) < 100)
                adjusted[global::Stat.BaseGlobalChanceToKnockbackPct] = 100;
            ailmentSkillStats = adjusted;
        }
        else
            ailmentSkillStats = skillStats;
        if (state.Retaliation)
        {
            uint durationKey = global::Stat.RetaliationSkillsAllAilmentDurationPlusPct;
            long duration = (long)playerStats.GetValueOrDefault(durationKey) + skillStats.GetValueOrDefault(durationKey);
            if (duration != 0)
            {
                uint ailmentDurationKey = global::Stat.BaseAllAilmentDurationPlusPct;
                ailmentSkillStats = new Dictionary<uint, int>(ailmentSkillStats)
                {
                    [ailmentDurationKey] = ActorScale.Saturate(ailmentSkillStats.GetValueOrDefault(ailmentDurationKey) + duration),
                };
            }
        }
        if (weaponAttack)
            ailmentSkillStats = WithWeaponHandDebuffStats(ailmentSkillStats, playerStats, local,
                offHand: state.Hand == AttackHand.Off, otherWeapon: offInputs is not null ? bothOff?.LocalSources : null,
                weaponClass: sourceWeapon.ItemClass)
                ?? ailmentSkillStats;

        var hitRolls = HitRollsFor(playerStats);
        bool finalSpellRepeat = context.Repeat == SpellRepeats(player, skillId, gem.Effect);
        var sweepDamageRoll = WithExertedAttackRollModifiers(hitRolls.WithoutDamageScaling()
            .ForSkill(state.SkillStat, state.Spell, finalRepeat: finalSpellRepeat,
                intelligence: player.Pools.Intelligence, elementalSkill: IsElementalSkill(player, gem.Effect),
                effectId: state.EffectId, area: forceArea || skillCatalog.IsArea(gem.Effect)),
            state.CryExerted == true, rollWarcries, playerStats, skillStats)
            .ForWeapon(local).WithSkillLuck(extraArcRolls);
        // Mace Mastery: "chance to deal Double Damage with Attacks if Attack Time is longer than 1 second".
        int longAttackDouble = !state.Spell && state.Attack
            ? playerStats.GetValueOrDefault(global::Stat.ChanceToDealDoubleAttackDamagePctIfAttackTimeLongerThan1Second) : 0;
        if (longAttackDouble > 0
            && (context.StrikeSeconds ?? SupportedAttackSeconds(player, skillId, state.Hand)) > 1.0)
            sweepDamageRoll = sweepDamageRoll with
            {
                DoubleDamageChance = ActorScale.Saturate((long)sweepDamageRoll.DoubleDamageChance + longAttackDouble),
            };

        bool hasElusiveCrit = skillStats.GetValueOrDefault(global::Stat.AdditionalCriticalStrikeChancePermyriadWhileAffectedByElusive) != 0;
        int heavyStrikeDoubleDamage = HeavyStrikeDoubleDamageChance(state.EffectId, playerStats);
        Func<uint, int> playerGet = key => playerStats.GetValueOrDefault(key);
        Func<uint, int> skillGet = key => skillStats.GetValueOrDefault(key);
        var sweepBlind = WithWeaponHandBlind(
            BlindHitInput.Capture(playerStats, skillStats, local).WithWeapon(offHandLocal),
            playerStats, skillStats, overlay.OffHandWeapon || state.Hand == AttackHand.Off || offHandLocal is not null);
        double ailmentArea = AilmentArea(playerGet, skillGet, state.Spell);
        var ailmentContext = BuildHitAilmentContext(player, playerStats, skillStats, ailmentSkillStats,
            sweepBlind, weaponWitherChance, state.Spell, skillId, ailmentArea,
            weaponAllDamageChills: primaryChills && !captureHandHits, extraShockChance: overlay.ExtraShockChance,
            effectId: state.EffectId);

        bool rageSpellFastPath = state.Spell && !state.Retaliation;
        RageState.Inputs rageInputs = rageSpellFastPath ? RageStats.Inputs(player, key =>
            (int)Math.Clamp((long)playerStats.GetValueOrDefault(key) + skillStats.GetValueOrDefault(key), int.MinValue, int.MaxValue)) : default;
        var snapshotResult = new AreaSweepSnapshot
        {
            PlayerStats = playerStats,
            PlayerStatsVersion = overlay.SuspendedSpell is null ? PlayerStatVersion(player, playerStats) : -1L,
            PlayerGet = playerGet,
            SkillGet = skillGet,
            AilmentArea = ailmentArea,
            AilmentSkillStats = ailmentSkillStats,
            FortifySkill = WithStrikeFortifySkillStat(playerStats, skillStats, isStrikeSkill, state.CleaveAttack) ?? skillStats,
            Penetration = pen,
            ResistMods = mods,
            ExtraArcRolls = extraArcRolls,
            SweepProfile = sweepProfile,
            BlindedProfile = blindedProfile,
            AlternateBurningHit = alternateBurningHit,
            AlternateBlindedBurningHit = alternateBlindedBurningHit,
            InitiallyBurning = initiallyBurning,
            BurningMain = burningMain,
            BurningOff = burningOff,
            SweepSpider = sweepSpider,
            SweepOffSpider = sweepOffSpider,
            MainHandMore = mainHandMore,
            DualWieldMore = dualWieldMore,
            PrimaryChills = primaryChills,
            SplitChill = captureHandHits,
            AlternateBurningHands = alternateBurningHands,
            AlternateBlindedBurningHands = alternateBlindedBurningHands,
            SweepMultiplier = sweepMultiplier,
            Accuracy = accuracy,
            OffHandAccuracy = offHandAccuracy,
            SplitDualStrike = splitDualStrike,
            OffHandSourceMultiplier = splitDualStrike
                ? ActorScale.Saturate((long)SupportedCriticalMultiplier(player, skillId, bothOff, AttackHand.Off)
                    + state.CriticalRoll.AmbushCritMultiplier)
                : 0,
            OffHandPenetration = splitDualStrike ? WithLowManaLightningPenetration(player, playerStats, skillStats,
                Penetration.Of(playerStats, Stats, attack: true, skillStats, offHandLocal)) : default,
            Leech = leech,
            LeechSourcesZero = leech.IsZero,
            CrueltyPossible = MasteryMechanics.GrantsCruelty(skillStats),
            OnHitChargeBuffsPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                OnHitChargeBuffStats),
            CritParams = CaptureSweepCritical(player, playerStats, skillStats, state.Spell, state.FinalSpellRepeat),
            CritRequiresShock = playerStats.GetValueOrDefault(global::Stat.CannotCritNonShockedEnemies) != 0,
            // An off-hand-only splash stuns with the off hand's weapon, not the main hand's.
            SweepStun = CaptureSweepStun(player, playerStats, skillStats, gem.Effect, isMeleeSkill, state.Spell,
                onlyOff ? bothOff?.ItemClass ?? "" : sweepWeaponClass, skillGet,
                onlyOff ? bothOff?.LocalSources : local),
            OffSweepStun = offInputs is not null
                ? CaptureSweepStun(player, playerStats, skillStats, gem.Effect, isMeleeSkill, state.Spell,
                    !state.Spell ? (secondSweepWeaponClass ?? "") : null, skillGet,
                    offHandLocal ?? EmptySweepLocal)
                : null,
            HitCoreFast = CaptureSweepHitCoreFast(player, playerStats),
            WeaponAttack = weaponAttack,
            ClawAttack = clawAttack,
            TotalExertWarcries = totalExertWarcries,
            WeaponContactSource = weaponContactSource,
            SecondWeaponContactSource = secondWeaponContactSource,
            WeaponTriggers = weaponTriggers,
            BowKillTrigger = bowKillTrigger,
            GoreShockwave = goreShockwave,
            TinctureKill = tinctureKill,
            WeaponLocal = local,
            OffHandLocal = offHandLocal,
            WeaponWitherChance = weaponWitherChance,
            SweepWeaponClass = sweepWeaponClass,
            SecondSweepWeaponClass = secondSweepWeaponClass,
            SweepMeleeWeapon = sweepMeleeWeapon,
            TwoHandedMeleeSweep = weaponAttack
                && (IsTwoHandMeleeClass(sweepWeaponClass) || IsTwoHandMeleeClass(secondSweepWeaponClass)),
            Impale = impale,
            CriticalImpale = criticalImpale,
            SweepDamageRoll = sweepDamageRoll,
            DoubleMainHand = doubleMain,
            HeavyStrikeDoubleDamage = heavyStrikeDoubleDamage,
            CriticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, skillStats),
            VsBleedingCritIncrease = state.Spell ? 0
                : (long)state.SkillStat(global::Stat.CriticalStrikeChancePlusPctVsBleedingEnemies)
                    + playerStats.GetValueOrDefault(global::Stat.CriticalStrikeChancePlusPctVsBleedingEnemies),
            VsFullLifeCritIncrease = (long)state.SkillStat(global::Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct)
                + playerStats.GetValueOrDefault(global::Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct),
            OverexertionMore = !state.Attack || state.CriticalRoll.MirageWarcryExerted
                ? 1 : ExertedAttackMore(skillStats, state.CryExerted == true,
                state.OtherWarcries, state.RallyingDamage, playerStats,
                ambush: overlay.RetainedAttack?.AmbushExerted ?? state.CriticalRoll.AmbushExerted),
            ExertedCritBonus = !state.Attack ? 0 : ActorScale.Saturate(
                (long)ExertedAttackBonusCritPermyriad(totalExertWarcries, playerStats, skillStats)
                + state.CriticalRoll.AmbushBaseCrit),
            BaseSourceMultiplier = ActorScale.Saturate((long)sweepMultiplier
                + (state.Attack && overlay.RetainedAttack is null ? state.CriticalRoll.AmbushCritMultiplier : 0)),
            PerChill = GolemStat(skillStats, global::Stat.FrostblinkDamagePlusPctFinalPer5PctChillEffectOnTarget),
            OverlordFortifyMs = ClusterNotableMechanics.OverlordFortifyMs(playerStats, sweepWeaponClass, secondSweepWeaponClass),
            OverwhelmPhysicalPct = TargetStateModifiers.OverwhelmPhysicalPct(playerStats, skillStats, local, attack: !state.Spell),
            HasTargetStateCritMod = TargetStateModifiers.HasAnyCriticalModifier(playerStats, skillStats, state.Spell, isMeleeSkill,
                includeFullLifeIncrease: false),
            IsMeleeSkill = isMeleeSkill,
            IsAttackSkill = isAttackSkill,
            IsStrikeSkill = isStrikeSkill,
            IsMovementSkill = isMovementSkill,
            IsLeapSlam = IsLeapSlam(player, gem.Effect),
            IgnoresProximityShield = state.SkillStat(global::Stat.IgnoresProximityShield) != 0,
            RemoveChillOnHit = GolemStat(skillStats, global::Stat.RemoveChillOnEnemyWhenYouHit) != 0,
            HasProfaneGroundChance = FlaskGrounds.ProfaneChance(key => playerStats.GetValueOrDefault(key)) > 0,
            HasElusiveCrit = hasElusiveCrit,
            CachedElusiveActive = hasElusiveCrit && ElusiveFactor(player) > 0,
            CullNormal = Cull.Of(playerStats, skillStats, critical: false, state.Spell, weaponHit: weaponAttack && !state.Spell,
                bowAttack: weaponAttack && sourceWeapon.Bow && capturedInputs is { Attack: true, Secondary: false })
                .WithWeapon(local).WithWeapon(offHandLocal).WithHand(playerStats, weaponAttack ? state.Hand : null),
            CullCritical = Cull.Of(playerStats, skillStats, critical: true, state.Spell, weaponHit: weaponAttack && !state.Spell,
                bowAttack: weaponAttack && sourceWeapon.Bow && capturedInputs is { Attack: true, Secondary: false })
                .WithWeapon(local).WithWeapon(offHandLocal).WithHand(playerStats, weaponAttack ? state.Hand : null),
            SweepKillLoot = KillLootSupport.Read(skillStats),
            SweepBlind = sweepBlind,
            AilmentContext = ailmentContext,
            GloveOnHit = GloveEnchantsOnHitPossible(player),
            ItemElementalOnHit = ItemElementalOnHitPossible(player),
            SweepAttackGains = AttackAilmentGains.Capture(playerStats, state.OwnerContact && isAttackSkill),
            BloodDebuff = bloodDebuff,
            BaseHitLabel = $"{gem.Name}{(overlay.Hammer is not null ? " (holy hammer)" : "")}{state.HandNote}",
            HasConditionalSupportDamage = AnyConditionalSupportStat(skillStats),
            HasResonance = ElementalResonance.Supports(skillStats) || UnholyResonance.Supports(skillStats),
            HasStrikeDamageModifier = playerStats.GetValueOrDefault(global::Stat.CriticalStrikesDealNoDamage) != 0
                || playerStats.GetValueOrDefault(global::Stat.NonCriticalStrikesDealNoDamage) != 0
                || playerStats.GetValueOrDefault(global::Stat.NonCriticalDamageMultiplierPlusPct) != 0,
            WitheredElementalTakenPct = playerStats.GetValueOrDefault(global::Stat.EnemiesWitheredByYouTakePlusPctIncreasedElementalDamageFromYourHits),
            CannotSuppressSpell = playerStats.GetValueOrDefault(global::Stat.YourSpellsCannotBeSuppressed) != 0
                || skillStats.GetValueOrDefault(global::Stat.YourSpellsCannotBeSuppressed) != 0,
            MarkedCannotBlockOrSuppress = playerStats.GetValueOrDefault(global::Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed) != 0
                || skillStats.GetValueOrDefault(global::Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed) != 0,
            RageSpellFastPath = rageSpellFastPath,
            RageInputs = rageInputs,
            RageSoulGainPrevention = rageSpellFastPath
                && (playerStats.GetValueOrDefault(global::Stat.HasSoulGainPrevention) != 0
                    || skillStats.GetValueOrDefault(global::Stat.HasSoulGainPrevention) != 0),
            HitChargeEventPossible = state.EffectId == "Frenzy"
                || (EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.SkillHit))
                || (ItemEffectRules.Enabled
                    ? ItemEffectRules.For(player).AnyHitChargeStat(playerGet, skillGet)
                    : ChargeGains.AnyLegacyHitStat(playerGet, skillGet)),
            StunEventsPossible = GameEvents.Combat.Any
                || (EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Stun))
                || (ItemEffectRules.Enabled
                    ? ItemEffectRules.For(player).AnyStunChargeStat(playerGet, skillGet)
                    : ChargeGains.AnyLegacyStunStat(playerGet, skillGet)),
            SkipNearbyCharges = CurrentFrameStatSources(player) is null && !HasNearbyChargeRecipients(player),
            StunCruciblePossible = state.EffectId is "HeavyStrike" or "HeavyStrikeAltX" or "HeavyStrikeAltY" or "HeavyStrikeRoyale"
                or "Boneshatter" or "BoneshatterAltX" or "BoneshatterAltY",
        };
        return snapshotResult;
    }

    static StunHit WithPriorStun(StunHit stun, Action<double> priorStun, Player player, SpawnedMonster m, int effect,
        double at, bool twoHandedMeleeStun, bool crucible) =>
        stun with
        {
            OnStunDuration = seconds =>
            {
                priorStun(seconds);
                OwnerStunDurationLocked(player, m, effect, at, twoHandedMeleeStun, crucible);
            }
        };

    static Action HallowConsumeAction(Player player, SpawnedMonster m, HallowingFlameEntry flame, double at) =>
        () => ConsumeHallowingFlameLocked(player, m, flame, at);

    static VictimHitOutcome ExecuteVictimHitLocked(AreaHitExecutionState state, int victim, uint id, SpawnedMonster m,
        bool isSplashVictim, double splashScale, bool sunderShockwave, bool advanceProjectiles = true)
    {
        var context = state.Context;
        var overlay = state.Overlay;
        if (state.TectonicSlamMore != 1 || overlay.Boneshatter is not null)
            overlay = overlay with { DecayMore = overlay.DecayMore * state.TectonicSlamMore * (overlay.Boneshatter?.More ?? 1) };
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        var skillStats = state.SkillStats;

        using (ProjectileMutationFast(player, advance: advanceProjectiles && overlay.ScheduledSession is null))
        {
            double at = ProjectileWorldTime(player);
            if (player.Closed || player.LeavingArea || player.RageRetired
                || (context.TriggeredCurrent is null && player.PlayerLife == 0) || player.Paused
                || (state.Sunder is not null || state.IceCrash is not null || state.Tectonic is not null) && !player.ProjectileActive(state.Epoch)
                || !(state.TravellingSweep || overlay.Hammer is not null || state.Sunder is not null || state.IceCrash is not null || state.Tectonic is not null)
                    && (!state.Current() || !state.HoldsItsSwing && !state.PreservesSwing && context.CooldownUse is null
                        && context.TriggeredCurrent is null && !PlayerActionCurrent(player, state.Action)))
                return new(null, 0, 0, false, null, null, null, "", "", default, null, StopLoop: true);

            if (m.Dead || m.Life == 0 || m.NonTargetable || !m.Hostile || (state.Melee && !MonsterFlight.IsMeleeReachable(m))
                || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m))
                return default;
            double conduitShock = state.ShockConduit ? m.Ailments.Magnitude(ConduitShock, at) : 0;
            if (state.ShockConduit && (conduitShock <= 0 || !ConduitTarget(player, id, m)))
                return default;
            if (overlay.IncinerateWave is not null && overlay.TargetFilter is not null
                && !overlay.TargetFilter(id, m.Walk.Position(AreaTime(player))))
                return default;

            if (state.SweepStats is null)
            {
                state.SweepStats = state.SharedCastStats ? new PlayerStatScope(player) : new PlayerStatScope(player, fresh: true);
                state.Snapshot?.InvalidateCritCache();
            }
            bool freshPlayer = state.Snapshot is null;
            if (state.Snapshot is null)
            {
                state.Snapshot = BuildSweepOffensiveSnapshotLocked(state, m);
                if (state.Snapshot is null)
                {
                    return new(null, 0, 0, false, null, null, null, "", "", default, null, StopLoop: true);
                }
            }
            var snap = state.Snapshot;
            bool coldSplash = isSplashVictim && state.ColdOnlySplash;
            if (isSplashVictim)
            {
                if (!SplashAreaSnapshots.TryGetValue(snap, out var splashSnap))
                {
                    splashSnap = BuildSweepOffensiveSnapshotLocked(state, m, forceArea: true) ?? snap;
                    SplashAreaSnapshots.AddOrUpdate(snap, splashSnap);
                }
                snap = splashSnap;
            }
            var playerStats = snap.PlayerStats;

            // The target's condition is chosen before accuracy, crit RNG, on-hit hooks and the hit's own Blind.
            bool useBlindedProfile = snap.BlindedProfile is not null && Blinded(player, id);
            var profile = useBlindedProfile ? snap.BlindedProfile! : snap.SweepProfile;
            double hitAt = at;
            bool burningChanged = snap.AlternateBurningHit is not null && PlayerBurningAt(player, hitAt) != snap.InitiallyBurning;
            if (burningChanged)
                profile = profile with
                {
                    Hit = useBlindedProfile ? snap.AlternateBlindedBurningHit! : snap.AlternateBurningHit!,
                    HandHits = useBlindedProfile ? snap.AlternateBlindedBurningHands : snap.AlternateBurningHands,
                };
            bool splitDualStrike = snap.SplitDualStrike;
            int mainAccuracy = 100;
            bool mainHit = true, offHit = false;
            if (splitDualStrike)
            {
                mainHit = HandHits(WithSwordMeleeAccuracy(player, snap.Accuracy, playerStats, state.OwnerContact), out mainAccuracy);
                offHit = HandHits(snap.OffHandAccuracy, out _);
                if (isSplashVictim && state.OffHandSplash) mainHit = false;
                if (!mainHit && !offHit)
                    return new(null, 0, 0, false, null, null, null, "", "", default, null, StopLoop: false, Evaded: true);
            }
            bool mainApplies = mainHit && !(isSplashVictim && state.OffHandSplash);

            bool HandHits(AttackAccuracyProfile accuracy, out int chance)
            {
                var effective = AccuracyAgainst(player, id, hitAt, accuracy);
                chance = AttackHitChanceAt(player, id, m, hitAt, effective, playerStats, state.OwnerContact);
                return effective.CannotBeEvaded || m.AttackEvasion.Hits(chance, hitAt, player.AttackAccuracyRandom);
            }

            // A victim whose hit is only the off hand's (main missed, or OffHandSplash) takes the off hand's
            // local stun reduction; everywhere else the swinging-weapon hit (main) does.
            var victimSweepStun = !mainHit && snap.OffSweepStun is not null ? snap.OffSweepStun : snap.SweepStun!;

            var mainContact = DamagePacket.Empty;
            var offContact = DamagePacket.Empty;
            bool needBlindedForPen = snap.Penetration.FireVsBlinded != 0
                || splitDualStrike && snap.OffHandPenetration.FireVsBlinded != 0;
            bool blindedAtContact = needBlindedForPen && Blinded(player, id, hitAt);
            var addedPhysical = PoachersAddedPhysical(m, hitAt).Add(MasterOfMetalAddedPhysical(playerStats, m));
            var immolateFire = snap.SweepSpider is not null
                ? ImmolateAddedFire(player, snap.SweepSpider.Stats, m, hitAt) : default;
            var flame = !state.Spell && !coldSplash && m.HallowingFlameUntil > hitAt && snap.SweepSpider is { Secondary: false } sourceAttack
                && overlay.FlickerCuts?.Targets.GetValueOrDefault(m)?.Flame is null
                && (sourceAttack.Raw[DamageType.Physical].Max > 0 || snap.SweepOffSpider?.Raw[DamageType.Physical].Max > 0 || addedPhysical.Max > 0)
                ? SelectHallowingFlameLocked(m, player, false, hitAt, state.MirageProxy ? state.ProxyActor?.Id : null) : null;
            int flameGain = (int)Math.Round((double)(flame?.Pct ?? 0));
            if (snap.SweepSpider is { } spider && (splitDualStrike || flameGain > 0 || spider.HasTargetConditions || !addedPhysical.IsZero || !immolateFire.IsZero))
            {
                var effectiveSpider = immolateFire.IsZero ? spider
                    : spider with { Raw = spider.Raw.Add(DamageType.Fire, immolateFire.Scale(spider.AddedDamageEffectiveness)) };
                if (burningChanged)
                    effectiveSpider = effectiveSpider with { BurningWeaponMeleeBonus = snap.InitiallyBurning ? 0 : snap.BurningMain };
                int webs = m.SpiderWebs.Count(hitAt);
                bool maimed = EnemyMaimed(m, hitAt), lowLife = EnemyOnLowLife(m);
                bool targetIgnited = m.Ignites.IgnitedAt(hitAt), bleeding = m.Bleeds.IgnitedAt(hitAt);
                bool close = spider.Melee && (spider.Stats.GetValueOrDefault(global::Stat.MeleeDamagePlusPctAtCloseRange) != 0
                        || spider.Stats.GetValueOrDefault(global::Stat.CloseCombatDamageToCloseRangePlusPct) != 0)
                    && InCloseRange(player, m, hitAt);
                bool nearbyTarget = spider.Projectile && Dist(state.From, m.Walk.Position(hitAt)) <= TargetStateModifiers.NearbyProjectileCells;
                bool targetBlinded = needBlindedForPen ? blindedAtContact : Blinded(player, id, hitAt);
                var tsSnapshot = TargetStateSnapshotLocked(player, id, m, hitAt, blinded: targetBlinded, nearby: nearbyTarget);
                var tsContext = new TargetStateContext(
                    Spell: !spider.Attack && !spider.Secondary,
                    Secondary: spider.Secondary,
                    Melee: spider.Melee,
                    Projectile: spider.Projectile,
                    Bow: spider.Bow,
                    HasWeapon: spider.Local is not null,
                    EffectId: state.EffectId)
                {
                    UsesShield = SkillsFor(player).RequiresShield(state.Gem.Effect),
                };
                var tsEffects = TargetStateModifiers.Evaluate(in tsSnapshot, tsContext, spider.Stats, null, spider.Local);
                var conditionalDamage = ContactDamage(player, m, hitAt, spider.Stats, spider.Local, state.ViperStrike)
                    with { AddedPhysical = addedPhysical };
                var woven = SpiderDamageProfile(effectiveSpider, webs, targetBlinded, targetIgnited, bleeding,
                    lowLife, maimed, close, conditionalDamage, evaluatedEffects: tsEffects, random: AreaRng(player),
                        ailmentSourceType: coldSplash ? DamageType.Cold : null, physicalAsExtraFire: flameGain);
                var conditionalHit = snap.MainHandMore == 1 ? woven.Hit : woven.Hit.Scale(snap.MainHandMore);
                if (!mainApplies) conditionalHit = DamagePacket.Empty;
                if (snap.DoubleMainHand) conditionalHit = conditionalHit.Scale(2);
                var conditionalMain = conditionalHit;
                PlacedSkills.DamageProfile? offWoven = null;
                if ((!splitDualStrike || offHit) && snap.SweepOffSpider is { } off)
                {
                    var effectiveOff = immolateFire.IsZero ? off
                        : off with { Raw = off.Raw.Add(DamageType.Fire, immolateFire.Scale(off.AddedDamageEffectiveness)) };
                    if (burningChanged)
                        effectiveOff = effectiveOff with { BurningWeaponMeleeBonus = snap.InitiallyBurning ? 0 : snap.BurningOff };
                    var offContext = tsContext with { HasWeapon = off.Local is not null };
                    var offEffects = TargetStateModifiers.Evaluate(in tsSnapshot, offContext, off.Stats, null, off.Local);
                    offWoven = SpiderDamageProfile(effectiveOff, webs, targetBlinded, targetIgnited, bleeding,
                        lowLife, maimed, close, ContactDamage(player, m, hitAt, off.Stats, off.Local, state.ViperStrike)
                            with { AddedPhysical = addedPhysical }, evaluatedEffects: offEffects, random: AreaRng(player),
                        ailmentSourceType: coldSplash ? DamageType.Cold : null, physicalAsExtraFire: flameGain);
                    conditionalHit = conditionalHit.Add(offWoven.Hit);
                }
                var handHits = snap.SplitChill
                    ? new SweepHandHits(conditionalMain, offWoven?.Hit ?? DamagePacket.Empty)
                    : profile.HandHits;
                double contactMore = state.Ruthless.HitMore * snap.DualWieldMore;
                if (splitDualStrike)
                {
                    if (mainApplies) mainContact = woven.Hit.Scale(snap.MainHandMore * contactMore * (snap.DoubleMainHand ? 2 : 1));
                    offContact = offWoven?.Hit.Scale(contactMore) ?? DamagePacket.Empty;
                    if (overlay.ScaledBlastChaos > 0)
                    {
                        if (mainApplies) mainContact = mainContact.Add(DamageType.Chaos, new(overlay.ScaledBlastChaos, overlay.ScaledBlastChaos));
                        else offContact = offContact.Add(DamageType.Chaos, new(overlay.ScaledBlastChaos, overlay.ScaledBlastChaos));
                    }
                }
                if (contactMore != 1) conditionalHit = conditionalHit.Scale(contactMore);
                if (overlay.ScaledBlastChaos > 0) conditionalHit = conditionalHit.Add(DamageType.Chaos, new(overlay.ScaledBlastChaos, overlay.ScaledBlastChaos));
                profile = new(conditionalHit,
                    MergeSwingAilment(mainApplies ? woven.Ignite : default, offWoven?.Ignite, snap.MainHandMore, snap.DualWieldMore),
                    MergeSwingAilment(mainApplies ? woven.Bleed : default, offWoven?.Bleed, snap.MainHandMore, snap.DualWieldMore),
                    MergeSwingPoison(mainApplies ? woven.Poison : default, offWoven?.Poison, snap.MainHandMore, snap.DualWieldMore)) { HandHits = handHits };
            }
            if (InfernalIgniteMore(state.WarcryTriggers, playerStats) is var igniteMore && igniteMore != 1)
                profile = profile with { Ignite = RepeatAilment(profile.Ignite, igniteMore) };
            var fullLifeStrike = state.DualStrikeBonuses.Against(m);
            double profileMore = state.PhaseDamageMore * state.HitAndAilmentMore * fullLifeStrike.DamageMore;
            if (overlay.Boneshatter is not null)
            {
                profileMore *= overlay.Boneshatter.More;
                if (m.FlinchUntil > at)
                    profileMore *= Math.Max(0, 1 + state.SkillStat(global::Stat.ActiveSkillDamagePlusPctFinalVsStunnedEnemies) / 100d);
            }
            if (profileMore != 1 || overlay.HitMore != 1 || overlay.SpellMore != 1 || overlay.AilmentMore != 1 || state.RuthlessAilmentMore != 1)
            {
                double damagingAilments = profileMore * overlay.AilmentMore * state.RuthlessAilmentMore;
                profile = new(profile.Hit.Scale(profileMore * overlay.HitMore * overlay.SpellMore), RepeatAilment(profile.Ignite, damagingAilments),
                    RepeatAilment(profile.Bleed, damagingAilments), RepeatAilment(profile.Poison, damagingAilments))
                { HandHits = profile.HandHits };
            }
            if (overlay.IncinerateWave is { } fireWave)
            {
                var ignite = RepeatAilment(profile.Ignite, fireWave.IgniteMore);
                if (fireWave.AlwaysIgnites) ignite = ignite with { Chance = 100 };
                profile = profile with { Ignite = ignite };
            }
            if (!state.Spell && context.Repeat > 0 && overlay.RetainedAttack is null)
            {
                double repeatMore = MeleeRepeatDamageMore(player, skillId, context.Repeat);
                profile = profile with
                {
                    Ignite = RepeatAilment(profile.Ignite, repeatMore),
                    Bleed = RepeatAilment(profile.Bleed, repeatMore),
                    Poison = RepeatAilment(profile.Poison, repeatMore),
                };
            }
            if (snap.OverexertionMore != 1)
            {
                profile = profile with
                {
                    Ignite = RepeatAilment(profile.Ignite, snap.OverexertionMore),
                    Bleed = RepeatAilment(profile.Bleed, snap.OverexertionMore),
                    Poison = RepeatAilment(profile.Poison, snap.OverexertionMore),
                };
            }
            double elementalAt = state.ElementalHit || state.Hexblast ? at : 0;
            var elementalAilments = state.ElementalHit ? ElementalHitAilmentsOn(m, elementalAt) : ElementalHitAilments.None;
            double elementalMore = state.ElementalHit ? ElementalHitDamageMore(state.ElementalHitPerAilment, elementalAilments) : 1;
            var hex = state.Hexblast ? HexblastHex(m, elementalAt) : null;
            double targetAilmentMore = hex is null ? elementalMore
                : Math.Max(0, 1 + state.SkillStat(global::Stat.HexblastAilmentDamagePlusPctFinalIfHexed) / 100d);
            if (targetAilmentMore != 1)
                profile = profile with
                {
                    Ignite = RepeatAilment(profile.Ignite, targetAilmentMore),
                    Bleed = RepeatAilment(profile.Bleed, targetAilmentMore),
                    Poison = RepeatAilment(profile.Poison, targetAilmentMore),
                };
            var contactHit = elementalMore == 1 ? profile.Hit : profile.Hit.Scale(elementalMore);
            if (state.ShockConduit) contactHit = contactHit.Scale(ConduitHitMore(conduitShock, state.ConduitHitPct));
            if (overlay.RetainedAttack is { } savedAttack)
            {
                contactHit = contactHit.Scale(savedAttack.HitMore);
                profile = profile with
                {
                    Ignite = RepeatAilment(profile.Ignite, savedAttack.AilmentMore),
                    Bleed = RepeatAilment(profile.Bleed, savedAttack.AilmentMore),
                    Poison = RepeatAilment(profile.Poison, savedAttack.AilmentMore),
                };
            }
            double waveDamageMore = sunderShockwave ? state.Sunder!.ShockwaveMore : state.IceCrash?.DamageMore ?? 1;
            if (waveDamageMore != 1)
            {
                contactHit = contactHit.Scale(waveDamageMore);
                profile = profile with
                {
                    Ignite = RepeatAilment(profile.Ignite, waveDamageMore),
                    Bleed = RepeatAilment(profile.Bleed, waveDamageMore),
                    Poison = RepeatAilment(profile.Poison, waveDamageMore),
                };
            }
            if (state.FrostboltMore != 1) contactHit = contactHit.Scale(state.FrostboltMore);
            if (state.ChargeAttackMore != 1) contactHit = contactHit.Scale(state.ChargeAttackMore);
            if (state.Spell && context.Repeat > 0) contactHit = contactHit.Scale(GreaterEchoHitMore(context.Repeat, state.SkillStat));
            if (state.WaveCloseDamage != 0 && victim < state.Reach.Length)
                contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(
                    state.Reach[victim] * GroundSlamWave.CellsPerSecond, state.WaveLength, state.WaveCloseDamage));
            else if (state.HolyPath)
                contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(
                    Dist(state.HolyPathUse.Landing, m.Walk.Position(at)), state.Radius,
                    state.SkillStat(global::Stat.GroundslamDamageToCloseTargetsPlusPctFinal)));
            else if (state.VaalSlam)
            {
                double distance = state.VaalWave && victim < state.Reach.Length
                    ? state.Reach[victim] * state.Radius / GroundSlamWave.VaalTravelSeconds
                    : Dist(state.From, m.Walk.Position(at));
                contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(distance, state.Radius,
                    state.SkillStat(global::Stat.GroundslamDamageToCloseTargetsPlusPctFinal)));
            }
            var proximityOrigin = state.MirageProxy && overlay.RetainedAttack?.ProxyActor is { } proxy
                ? player.Area.Monsters.GetValueOrDefault(proxy.Id)?.Walk.Position(hitAt) ?? proxy.At
                : ((int X, int Y)?)null;
            if (splitDualStrike)
            {
                double scale = profileMore * overlay.HitMore * overlay.SpellMore * state.ChargeAttackMore
                    * (overlay.RetainedAttack?.HitMore ?? 1);
                mainContact = WithMeleeProximityLocked(player, playerStats, skillStats, m, mainContact.Scale(scale), hitAt, proximityOrigin);
                offContact = WithMeleeProximityLocked(player, playerStats, skillStats, m, offContact.Scale(scale), hitAt, proximityOrigin);
                contactHit = mainContact.Add(offContact);
            }
            else if (snap.IsMeleeSkill)
                contactHit = WithMeleeProximityLocked(player, playerStats, skillStats, m, contactHit, hitAt, proximityOrigin);

            var effectiveAccuracy = state.Spell || sunderShockwave || splitDualStrike ? default
                : AccuracyAgainst(player, id, at,
                    WithSwordMeleeAccuracy(player, snap.Accuracy, playerStats, (overlay.Melee ?? snap.IsMeleeSkill) && state.OwnerContact));
            int hitChance = splitDualStrike ? mainAccuracy : state.Spell || sunderShockwave ? 100 : AttackHitChanceAt(player, id, m,
                at, effectiveAccuracy, playerStats, state.OwnerContact);
            if (!splitDualStrike && !state.Spell && !sunderShockwave && !effectiveAccuracy.CannotBeEvaded && overlay.Hammer?.CannotBeEvaded != true
                && !m.AttackEvasion.Hits(hitChance, at, player.AttackAccuracyRandom))
                return new(null, 0, 0, false, null, null, null, "", "", default, null, StopLoop: false, Evaded: true);
            bool monsterBlocked = MonsterBlocks(m, AreaRng(player), state.Spell, hitAt, skillStats,
                attacker: playerStats, playerId: player.Id, weaponClass: snap.SweepWeaponClass, weaponLocal: snap.WeaponLocal);
            if (monsterBlocked)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name} on 0x{id:x} ({m.Label}) blocked");
                if (state.OwnerContact) QueueMonsterTempestShieldLocked(player, m, AreaTime(player));
                if (MonsterBlockedDamagePct(m) == 0 && (overlay.RemoveStunAndKnockback || m.Invulnerable || m.CannotBeStunned || m.Effects.CannotBeStunned
                    || m.Effects[global::Stat.CannotBeStunnedByBlockedHits] != 0 || hitAt < m.StunImmuneUntil))
                {
                    var fromPos = state.ProxyActor?.At ?? player.Walk.Position(hitAt);
                    var targetPos = m.Walk.Position(hitAt);
                    return new(null, 0, 0, false, null, null, null, "", "", default, null, StopLoop: false,
                        MonsterBlocked: true, BlockedAngle: HitAngle(targetPos.X - fromPos.X, targetPos.Y - fromPos.Y));
                }
            }

            var damageRoll = snap.SweepDamageRoll.Against(m, hitAt);
            damageRoll = WithAddedDoubleDamage(damageRoll, snap.HeavyStrikeDoubleDamage);
            damageRoll = WithAilmentDoubleDamage(damageRoll, player.Id, m, hitAt, playerStats);
            bool cannotSuppress = snap.CannotSuppressSpell
                || (snap.MarkedCannotBlockOrSuppress && TargetStateModifiers.CannotBeBlockedOrSuppressed(m, hitAt, player.Id, playerStats, skillStats));
            bool? suppressed = CaptureMonsterSuppressionRoll(m, state.Spell, cannotSuppress, AreaRng(player), ref damageRoll);
            if (!monsterBlocked && !state.Spell && state.OwnerContact && snap.IsMeleeSkill)
            {
                double bleedMore = 1;
                int fullLifeMore = skillStats.GetValueOrDefault(global::Stat.SupportDamageWhileOnFullLifePlusPctFinal);
                if (fullLifeMore != 0 && AttackSupportOnFullLife(player))
                    bleedMore *= Math.Max(0, 1 + fullLifeMore / 100d);
                if (bleedMore != 1) profile = profile with { Bleed = RepeatAilment(profile.Bleed, bleedMore) };
            }
            int chilledMore = skillStats.GetValueOrDefault(global::Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal);
            if (chilledMore != 0 && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at) > 0)
            {
                double ailmentMore = Math.Max(0, 1 + chilledMore / 100d);
                profile = profile with
                {
                    Ignite = RepeatAilment(profile.Ignite, ailmentMore),
                    Poison = RepeatAilment(profile.Poison, ailmentMore),
                    Bleed = RepeatAilment(profile.Bleed, ailmentMore),
                };
            }
            var baseRoll = damageRoll.RollBeforeCritical(contactHit, AreaRng(player), snap.CriticalDoubleDamage,
                out var lightningLuck, out var rollRange, deferPairedRoll: splitDualStrike);
            DamagePacket mainRolled = DamagePacket.Empty, offRolled = DamagePacket.Empty;
            bool critical = ResolveVictimCriticalLocked(state, snap, id, m, hitAt, at, hitChance, fullLifeStrike,
                out bool twiceCritical, out var handCrits, mainHit, !splitDualStrike || offHit);
            bool mainCritical = handCrits?.Main ?? critical, offCritical = handCrits?.Off ?? false;
            int weaponMultiplier = snap.BaseSourceMultiplier;
            int multiplier = 100;
            if (critical)
            {
                if (snap.WeaponLocal is not null)
                    weaponMultiplier = CriticalMultiplierWithWeapon(snap.BaseSourceMultiplier, m, snap.WeaponLocal);
                multiplier = CriticalMultiplierOn(m, weaponMultiplier, at, playerStats, skillStats, player, snap.WeaponLocal);
            }
            if (splitDualStrike)
            {
                int offMultiplier = 100;
                if (offCritical)
                {
                    int offSourceMultiplier = snap.OffHandLocal is null ? snap.OffHandSourceMultiplier
                        : CriticalMultiplierWithWeapon(snap.OffHandSourceMultiplier, m, snap.OffHandLocal);
                    offMultiplier = CriticalMultiplierOn(m, offSourceMultiplier, at, playerStats, skillStats, player, snap.OffHandLocal);
                }
                (mainRolled, offRolled) = damageRoll.RollPairedHit(mainContact, offContact, AreaRng(player),
                    mainCritical ? multiplier : 100, offCritical ? offMultiplier : 100,
                    mainCritical, offCritical, snap.CriticalDoubleDamage);
                mainRolled = HitRollModifiers.ApplyStrikeDamage(mainRolled, mainCritical, playerStats);
                offRolled = HitRollModifiers.ApplyStrikeDamage(offRolled, offCritical, playerStats);
                baseRoll = mainRolled.Add(offRolled);
                rollRange = contactHit;
            }
            var outgoing = GameEvents.WithOutgoingDamageCached(ref snap.OutgoingDamageCache, player, playerStats, m, baseRoll);
            var rolled = snap.HasConditionalSupportDamage
                ? WithConditionalSupportDamageLocked(player, skillStats, !state.Spell, m, outgoing,
                    at, immolateResolved: snap.SweepSpider is not null, controlledBlaze: profile.Ignite.ControlledBlaze)
                : outgoing;
            double targetHitMore = hex is null ? 1
                : Math.Max(0, 1 + state.SkillStat(global::Stat.HexblastHitDamagePlusPctFinalIfHexed) / 100d);
            if (targetHitMore != 1) rolled = rolled.Scale(targetHitMore);
            // Add an eligible Hallowing Flame's damage now, and remove that stack only on an accepted hit.
            double fireBeforeHallow = profile.HandHits is null ? 0 : rolled[DamageType.Fire].Min;
            var hallowingFlame = state.Spell || coldSplash
                    || overlay.FlickerCuts?.Targets.GetValueOrDefault(m)?.Flame is not null ? null
                : flameGain > 0 ? flame
                : AddHallowingFlameDamageLocked(player, m, ref rolled, at,
                    actor: state.MirageProxy ? state.ProxyActor?.Id : null);
            double hallowFire = hallowingFlame is null ? 0 : rolled[DamageType.Fire].Min - fireBeforeHallow;
            double decayMore = overlay.DecayMore;
            if (state.Attack && (long)skillStats.GetValueOrDefault(DecayOnHit) + playerStats.GetValueOrDefault(DecayOnHit) > 0)
            {
                int cries = (state.CryExerted == true ? 1 : 0) + state.OtherWarcries + (state.RallyingDamage.HasValue ? 1 : 0);
                if (cries > 0 || (overlay.RetainedAttack?.AmbushExerted ?? state.CriticalRoll.AmbushExerted))
                    decayMore *= OverexertionDamageMore(skillStats, cries);
            }
            if (state.Attack && !state.CriticalRoll.MirageWarcryExerted)
                rolled = WithExertedAttackDamage(rolled, skillStats, state.CryExerted == true, state.OtherWarcries, state.RallyingDamage,
                    playerStats, ambush: overlay.RetainedAttack?.AmbushExerted ?? state.CriticalRoll.AmbushExerted);

            if (!splitDualStrike) rolled = damageRoll.CompleteCriticalMultiplier(rolled, AreaRng(player), critical, snap.CriticalDoubleDamage, lightningLuck);

            var mainPen = snap.Penetration.FireVsBlinded != 0 ? snap.Penetration.ResolveTarget(blindedAtContact) : snap.Penetration;
            DamagePacket resonancePacket;
            HitResistances.Mods resonanceMods;
            Penetration.PerType resonancePen;
            if (snap.HasResonance)
            {
                var resonance = WithResonanceHitLocked(player, skillStats, rolled, snap.ResistMods, mainPen, at,
                    out double unholyMultiplier, out double elementalMultiplier);
                double igniteResonance = elementalMultiplier * unholyMultiplier;
                if (igniteResonance != 1 && (profile.Ignite.Max > 0 || profile.Ignite.CriticalMax > 0))
                    profile = profile with { Ignite = profile.Ignite.ScaleDamage(igniteResonance) };
                if (unholyMultiplier != 1)
                {
                    if (profile.Bleed.Max > 0 || profile.Bleed.CriticalMax > 0)
                        profile = profile with { Bleed = profile.Bleed.ScaleDamage(unholyMultiplier) };
                    if (profile.Poison.Max > 0 || profile.Poison.CriticalMax > 0)
                        profile = profile with { Poison = profile.Poison.ScaleDamage(unholyMultiplier) };
                }
                (resonancePacket, resonanceMods, resonancePen) = (resonance.Packet, resonance.Mods, resonance.Penetration);
            }
            else
            {
                resonancePacket = rolled;
                resonanceMods = snap.ResistMods;
                resonancePen = mainPen;
            }
            rolled = splitDualStrike ? resonancePacket
                : snap.HasStrikeDamageModifier ? HitRollModifiers.ApplyStrikeDamage(resonancePacket, critical, playerStats)
                : resonancePacket;
            // Winter Burial splashes only the cold component after conversion. The direct hit retains every type.
            if (coldSplash)
                rolled = DamagePacket.Empty.Add(DamageType.Cold, rolled[DamageType.Cold]);
            SplitWeaponResistance? weaponResistance = null;
            if (splitDualStrike)
            {
                var offPen = snap.OffHandPenetration.FireVsBlinded != 0 ? snap.OffHandPenetration.ResolveTarget(blindedAtContact) : snap.OffHandPenetration;
                offPen = offPen with
                {
                    Fire = offPen.Fire + resonancePen.Fire - mainPen.Fire,
                    Cold = offPen.Cold + resonancePen.Cold - mainPen.Cold,
                    Lightning = offPen.Lightning + resonancePen.Lightning - mainPen.Lightning,
                };
                weaponResistance = new(mainRolled, offRolled, PenetrationAgainst(player, id, at, offPen),
                    mainCritical, offCritical);
            }
            uint? witherAttacker = state.MirageProxy ? state.ProxyActor?.Id : null;
            int witheredElemental = snap.WitheredElementalTakenPct == 0 ? 0
                : witherAttacker is uint proxyId ? WitheredElementalHitTaken(m, proxyId, at, snap.WitheredElementalTakenPct)
                : WitheredElementalHitTaken(m, player.Id, at, snap.WitheredElementalTakenPct);
            (int damage, string? resistance, var mitigated, var takenRules) = ResolveMonsterHitWithTaken(m, rolled, critical,
                attack: !state.Spell, at, resonanceMods, PenetrationAgainst(player, id, at, resonancePen),
                !state.Spell && OffHandInvertsElementalResistance(state.Hand, playerStats)
                    || damageRoll.InvertsResistance(AreaRng(player)), AreaRng(player),
                trapOrMine: false,
                additionalTakenPct: overlay.ProjectileImpact ? ProjectileCurseStat(m, global::Stat.ProjectileDamageTakenPlusPct, at) : 0,
                additionalElementalTakenPct: witheredElemental, spell: null,
                overwhelmPhysicalReduction: snap.OverwhelmPhysicalPct, cannotSuppress: cannotSuppress, weaponResistance: weaponResistance,
                taken: out var takenPacket, suppressed: suppressed);
            byte hitCode = HitCode(mitigated);
            var taken = takenPacket;
            bool takenRulesDefault = takenRules is { General: 0, Elemental: 0, IgnorePhysicalReduction: false, OverwhelmPhysicalReduction: 0 };
            double arctic = MonsterArcticArmourFactor(m, ProjectileWorldTime(player));
            if (!splitDualStrike && critical)
                damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(multiplier, twiceCritical));
            double more = (overlay.InfernalBlast is null ? state.DamageMore : 1) * state.BloodMore;
            if (state.FlameSurgeBurningMore != 0 && BurningTarget(player, m, at))
                more *= Math.Max(0, 1 + state.FlameSurgeBurningMore / 100d);
            double flameSurgeGroundDps = state.FlameSurgeExistingIgnite > 0
                ? m.Ignites.PerSecond(at) * state.FlameSurgeExistingIgnite / 100d : 0;
            if (snap.PerChill > 0)
            {
                double chill = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at);
                if (chill >= 5) more *= 1 + Math.Floor(chill / 5.0) * snap.PerChill / 100.0;
            }
            if (ReferenceEquals(overlay.BrandedTarget, m))
                more *= Math.Max(0, 1 + GolemStat(skillStats, global::Stat.TriggerBrandSupportHitDamagePlusPctFinalVsBrandedEnemy) / 100.0);
            if (isSplashVictim) more *= splashScale;
            if (state.CleaveAttack) more *= VaalCleaveExecutionerLowLifeMore(player, m, at);
            if (more != 1) damage = (int)Math.Floor(damage * Math.Max(0, more));
            if (monsterBlocked)
            {
                ushort blockMs = 0;
                if (!overlay.RemoveStunAndKnockback && damage > 0)
                {
                    var blockedStun = OwnerStunSweep(player, m, damage, mitigated, critical, playerStats, skillStats,
                        victimSweepStun, overlay.OffHandWeapon ? 0 : null, takenRulesDefault ? taken : null)
                        with { Blocked = true };
                    long thresholdReduction = overlay.ExtraStunThresholdReduction;
                    if (state.Retaliation)
                        thresholdReduction -= (long)playerStats.GetValueOrDefault(global::Stat.RetaliationSkillStunThresholdPlusPct)
                            + skillStats.GetValueOrDefault(global::Stat.RetaliationSkillStunThresholdPlusPct);
                    if (thresholdReduction != 0)
                        blockedStun = blockedStun with
                        {
                            ThresholdReductionPct = ActorScale.Saturate(blockedStun.ThresholdReductionPct + thresholdReduction),
                        };
                    blockMs = RollActionHitRecoveryLocked(player, id, m, blockedStun, at, AreaRng(player));
                }
                if (MonsterBlockedDamagePct(m) is > 0 and var blockedPct)
                    ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage,
                        MonsterHitChaosDamage(m, mitigated, state.Spell, at, damage, takenRules), at,
                        allyAt: state.ProxyActor?.At, ignoresProximityShield: snap.IgnoresProximityShield,
                        cannotKill: (critical ? snap.CullCritical : snap.CullNormal).PreventsKill(m, at),
                        byMinion: state.MirageProxy, skillStats: skillStats, meleeKill: snap.IsMeleeSkill,
                        onAccepted: hallowingFlame is null ? null
                            : HallowConsumeAction(player, m, hallowingFlame, at));
                var fromPos = state.ProxyActor?.At ?? player.Walk.Position(at);
                var targetPos = m.Walk.Position(at);
                return new(null, hitCode, 0, critical, null, null, null, "", "", default, null, StopLoop: false,
                    MonsterBlocked: true, BlockedAngle: HitAngle(targetPos.X - fromPos.X, targetPos.Y - fromPos.Y),
                    BlockedRecoveryMs: blockMs, BlockedCritical: critical);
            }
            int chaosDamage = MonsterHitChaosDamage(m, mitigated, state.Spell, at, damage, takenRules);
            int impaleMultiplier = 100;
            if (critical)
                impaleMultiplier = BifurcatedCriticalMultiplier(ActorScale.Saturate((long)weaponMultiplier
                    + ImpaleCriticalBonus(m, playerStats, skillStats, at, player)), twiceCritical);
            var impaleRules = critical ? snap.CriticalImpale : snap.Impale;
            if (overlay.FlickerCuts is { } flickerCuts)
            {
                if (m is { Invulnerable: false, EntranceGrace: false }
                    && m.Effects[global::Stat.BaseCannotBeDamaged] == 0 && (damage <= 0 || !AvoidsMonsterHit(m)))
                {
                    var captured = profile;
                    var ailmentStats = snap.AilmentSkillStats;
                    var attackGains = snap.SweepAttackGains;
                    var capturedLeech = snap.Leech!;
                    int capturedDamage = damage;
                    bool cursed = false;
                    int weaponWither = snap.SweepSpider is { Secondary: true } ? 0 : snap.WeaponWitherChance;
                    bool weaponChills = snap.PrimaryChills && !snap.SplitChill;
                    var handChill = profile.HandHits?.TakenFromHand(snap.PrimaryChills, rollRange, baseRoll,
                        mitigated, fireBeforeHallow, hallowFire);
                    flickerCuts.Add(id, m, damage, chaosDamage, critical, hitCode, critical ? snap.CullCritical : snap.CullNormal,
                        ImpalePhysical(rolled, critical, impaleMultiplier, more), impaleRules, hallowingFlame,
                        (when, part, impaleToken) =>
                        {
                            if (part != CutPart.KillDamaging)
                            {
                                LeechOnHitTargetLocked(player, m, taken, capturedDamage, capturedLeech, id, critical);
                                cursed = m.HasCurses && m.Curses.HasActive(when);
                                AilmentsOnHitLocked(player, id, m, mitigated, false, critical, multiplier, playerStats,
                                    ailmentStats, when, AreaRng(player), sourceEffect: gem.Effect,
                                    poison: part == CutPart.Survived ? captured.Poison : default,
                                    sourceSkill: skillId, attackGains: attackGains, projectileDamage: false, projectileFreezeChance: 0,
                                    meleeStrike: true, resolvesKill: part != CutPart.KillElemental,
                                    weaponWitherChance: weaponWither, weaponAllDamageChills: weaponChills,
                                    maceChillDamage: handChill, blind: snap.SweepBlind, hallowHandledByMelee: true);
                                // Once a release, from its first cut with a source of Hallowing Flame.
                                if (!m.Invulnerable && flickerCuts.Targets[m] is { Hallowed: false } wound
                                    && (ailmentStats?.GetValueOrDefault(
                                            global::Stat.SupportHallowInflictHallowingFlameOnMeleeHit) > 0
                                        || ailmentStats?.GetValueOrDefault(
                                            global::Stat.LocalInflictHallowingFlameOnHit) > 0
                                        || playerStats.GetValueOrDefault(
                                            global::Stat.InflictHallowingFlameOnMeleeHitChancePct) > 0))
                                {
                                    wound.Hallowed = true;
                                    HallowOnMeleeHit(player, m, ailmentStats, when, playerStats);
                                }
                                if (part != CutPart.Survived) return;
                            }
                            else
                                HitPoisonLocked(player, id, m, mitigated, spell: false, critical, playerStats, ailmentStats,
                                    when, AreaRng(player), captured.Poison, default, gem.Effect, skillId, playerHit: true,
                                    owned: true, playerAilmentOwned: true, cursed, notChilledBefore: null, context: null,
                                    playerStats.GetValueOrDefault);
                            if (IgniteOnHitLocked(player, id, m, captured.Ignite, critical, when, attackGains, out _,
                                playerIgnite: true, ownIgnite: true, playerStats: playerStats,
                                skillStats: skillStats, cursedBeforeHit: cursed) is { } flames)
                                foreach (var packet in flames) ProjectilesFor(player).Packet(packet, null);
                            bool physical = rolled[DamageType.Physical].Max > 0;
                            if (!m.Ailments.Shattered && (physical || CanAggravateBleed(captured.Bleed))
                                && BleedOnHitLocked(player, id, m, captured.Bleed, critical, when, BleedReflected(playerStats),
                                    playerOwned: true, playerStats: playerStats, skillStats: skillStats,
                                    cursedBeforeHit: cursed, physicalHit: physical, impaleToken: impaleToken) is { } bleeding)
                                foreach (var packet in bleeding) ProjectilesFor(player).Packet(packet, null);
                        });
                    // The cut itself is a hit for 0 damage now: it gains what a hit gains and sets off the impales on the target.
                    ChargesOnHit(player, m, critical, false, gem.Effect, gem.Level, gem.Quality, melee: true, skillStats: skillStats);
                    if (!state.RageGranted)
                        state.RageGranted = RageOnHitWithWeaponLocked(player, attack: true, melee: true, critical,
                            snap.SweepWeaponClass, skillStats, playerStats: playerStats,
                            secondWeaponClass: snap.SecondSweepWeaponClass, target: m, skillEffect: state.EffectId);
                    ReflectImpalesOnCutLocked(player, id, m, impaleRules, playerStats, skillId, skillStats);
                    if (m.Dead || m.Life == 0) flickerCuts.ClearTarget(id);
                    if (critical) return default(VictimHitOutcome) with { CriticalCut = true };
                }
                return default;
            }
            if (state.OwnerContact)
                LeechOnHitTargetLocked(player, m, MonsterArcticPacket(taken, arctic),
                    MonsterArcticInt(damage, arctic), snap.Leech!, id, critical, snap.LeechSourcesZero);
            bool impaledBeforeBowHit = snap.WeaponAttack && !state.Spell && snap.SweepWeaponClass == "Bow"
                && m.Impale.LiveStacks(at) > 0;
            int directDamage = damage;
            var impaleResult = WithImpaleHitLocked(player, m, damage, rolled, critical, impaleMultiplier, impaleRules, more);
            damage = impaleResult.Damage;
            ulong impaleToken = impaleResult.Applied ? m.Impale.LastStoredToken : 0;
            if (impaleResult.Applied && state.OwnerContact) player.RecentEvents.Record("impaled", at);
            StunHit stun;
            if (overlay.RemoveStunAndKnockback)
                stun = default;
            else
            {
                stun = OwnerStunSweep(player, m, MonsterArcticInt(damage, arctic), mitigated, critical, playerStats, skillStats,
                    victimSweepStun, overlay.OffHandWeapon ? 0 : null, takenRulesDefault ? taken : null);
                if (state.RuthlessMelee && state.Ruthless.BaseStunSeconds > 0)
                    stun = stun with { BaseSeconds = state.Ruthless.BaseStunSeconds };
                long thresholdReduction = overlay.ExtraStunThresholdReduction;
                long stunDuration = overlay.ExtraStunDurationPct;
                if (state.Retaliation)
                {
                    long Bonus(uint key) => (long)playerStats.GetValueOrDefault(key) + skillStats.GetValueOrDefault(key);
                    thresholdReduction -= Bonus(global::Stat.RetaliationSkillStunThresholdPlusPct);
                    stunDuration += Bonus(global::Stat.RetaliationSkillStunDurationPlusPct);
                }
                if (thresholdReduction != 0 || stunDuration != 0)
                    stun = stun with
                    {
                        ThresholdReductionPct = ActorScale.Saturate(stun.ThresholdReductionPct + thresholdReduction),
                        DurationPct = ActorScale.Saturate(stun.DurationPct + stunDuration),
                    };
                if (state.OwnerContact)
                {
                    var priorStun = stun.OnStunDuration;
                    bool twoHandedMeleeStun = m.Hostile && snap.TwoHandedMeleeSweep;
                    if (priorStun is null)
                        stun = stun with
                        {
                            OwnerStunNotify = true, OwnerStunEffect = gem.Effect, OwnerStunAt = at,
                            OwnerStunTwoHanded = twoHandedMeleeStun, OwnerStunCrucible = snap.StunCruciblePossible,
                        };
                    else
                        stun = WithPriorStun(stun, priorStun, player, m, gem.Effect, at, twoHandedMeleeStun, crucible: snap.StunCruciblePossible);
                }
            }

            // Only reuse playerStats for Rampage when PlayerStatSnapshotCurrent confirms it is still the active frame
            // graph's clean, unchanged snapshot (same graph version, same area, !graph.MarksPending, and
            // CurrentFrameStatSources(player) is not null — covering passives, clusters, items/gems, tattoos, flasks,
            // level, and clock/revision). Otherwise resolve fresh so a refund, item/flask change, invalidation, or
            // transfer between victims cannot keep granting from the old snapshot.
            var rampagePlayer = freshPlayer || PlayerStatSnapshotCurrent(player, playerStats, snap.PlayerStatsVersion)
                ? playerStats : null;
            var rampageSource = RampageOnMeleeHitLocked(player, m, state.OwnerContact && snap.IsMeleeSkill, rampagePlayer);
            bool pyreTarget = state.PyreSupport && m.Ignites.IgnitedAt(at);
            bool targetFrozen = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, at) > 0;
            uint lifeBefore = m.Life;
            bool targetLowLifeBeforeHit = EnemyOnLowLife(m);
            uint shieldBefore = state.OwnerContact ? MonsterEnergyShieldOf(m).Current : 0;
            var cull = critical ? snap.CullCritical : snap.CullNormal;
            if (state.ShatterFrozen && !isSplashVictim) cull = cull with { ShatterFrozen = true };
            if (state.CleaveAttack && VaalCleaveExecutionerCullingActive(player, at) && !cull.PreventsKill(m, at))
                cull = cull with { Threshold = Math.Max(cull.Threshold, 10) };
            // A mirage's area hit stuns with the owner's stats too. The stunning-hit ignite bonus stays off it.
            if (state.MirageProxy) stun = stun with { StunningMeleeIgniteMorePct = 0 };
            // A proxy's stun is not the player's: none of their on-stun gains, bleed aggravation or chill.
            if (!state.OwnerContact || state.MirageProxy)
                stun = stun.NotThePlayers();
            if (state.OwnerContact || state.MirageProxy)
                cull = StunCullsLocked(ref stun, cull, m, playerStats, skillStats, at, AreaRng(player));
            var applied = ApplyMonsterHitCoreLocked(player, m, damage, rampageSource, rampagePlayer, allyAt: state.ProxyActor?.At,
                cull: cull, cullPlayer: playerStats, chaosDamage: chaosDamage,
                ignoresProximityShield: snap.IgnoresProximityShield,
                ownHit: state.OwnerContact,
                reapHitOwner: state.Reap ? player : null, critical: critical,
                onAccepted: hallowingFlame is null ? null : HallowConsumeAction(player, m, hallowingFlame, at),
                breakdown: taken, impaleBonus: damage - directDamage, fast: snap.HitCoreFast);

            List<byte[]>? ignited = null, bled = null;
            string igniteLog = "", bleedLog = "";
            SpawnedMonster.NativeKnockback? nativeKnockback = null;
            if (applied is not null)
            {
                if (snap.BloodDebuff is not null) ApplyBloodSpellLocked(player.Area, id, m, snap.BloodDebuff, at);
                if (!isSplashVictim && PendingMeleeSplashes.TryGetValue(state, out var pendingSplash))
                    ExpandMeleeSplashLocked(state, id, m, at, pendingSplash.Settings);
                if (state.ElementalHitStruck is not null && victim < state.ElementalHitContacts)
                {
                    int splashRadius = state.SkillStat(global::Stat.ElementalHitAreaOfEffectPlus100PctFinalVsEnemyWithAssociatedAilment) != 0
                        ? ElementalHitRadius(state.Radius, state.Element, elementalAilments) : state.Radius;
                    AddElementalHitNearby(player, m.Walk.Position(at), at, splashRadius, state.ElementalHitSplash,
                        state.Targets, state.ElementalHitStruck, state.SplashMore, overlay.Once, state.Melee);
                }
                if (snap.HasResonance && state.OwnerContact
                    && (applied.Value.Life < lifeBefore || MonsterEnergyShieldOf(m).Current < shieldBefore))
                    RecordResonanceHitLocked(player, m, skillStats, rolled, at);
                if (state.OwnerContact && snap.CrueltyPossible) CrueltyOnHitLocked(player, skillId, MonsterArcticInt(damage, arctic), lifeBefore, m.MaxLife, skillStats, at);
                if (!state.Spell)
                {
                    ReleaseCriticalTrigger(player, ProjectilesFor(player),
                        state.CriticalTrigger, critical, m.Hostile, m.Walk.Position(at), at);
                    ReleaseItemCriticalTrigger(player, ProjectilesFor(player),
                        state.ItemCriticalTrigger, critical, m.Hostile, m.Walk.Position(at), at);
                }
                else if (snap.AilmentContext.ArcaneSurgeOnSpellHitPossible)
                    ArcaneSurgeOnSpellHitLocked(player, playerStats, m);
                if (state.OwnSlam)
                    TriggerSlamSupportLocked(player, skillId, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical,
                        m.Walk.Position(at), at, global::Stat.SupportCrystalfallChanceToTriggerCrystalfallOnHitPct, "TriggeredSupportCrystalfall");
                if (!state.Spell && applied.Value.Life == 0) ReleaseMeleeKillTrigger(player,
                    ProjectilesFor(player), state.MeleeKillTrigger, true, m.Hostile, m.Walk.Position(at), at);
                if (state.OwnerContact) player.RecentEvents.RecordCriticalOutcome(at, critical, attack: state.HitPlan.Kind == SkillHitKind.Attack);
                if (state.OwnerContact && ElementalOverloadCritLocked(player, skillId, state.EffectId, playerStats, critical)
                    is { } eoBuff)
                    ProjectilesFor(player).Packet(eoBuff, $"elemental overload on skill 0x{skillId:x4}");
                state.Landed++;
                if (state.InfernalStrike && (!state.Immolation || state.ImmolationUse!.TryGain()))
                {
                    var use = new InfernalBlowUse(skillId, gem, state.AdmittedGem, state.CriticalRoll, context.Sequence, state.Ruthless,
                        context.Repeat, state.CryExerted == true, state.OwnerContact);
                    ApplyInfernalBlowContact(player, id, m, use, state.Immolation, !state.Immolation && isSplashVictim, playerStats, at);
                }
                else if (overlay.InfernalBlast is not null && !state.Immolation
                    && (m.Life == 0 || RandomRolls.Chance(
                        playerStats.GetValueOrDefault(global::Stat.InfernalBlowExplosionAppliesUnchargedDebuffOnHitPctChance)
                            + state.SkillStat(global::Stat.InfernalBlowExplosionAppliesUnchargedDebuffOnHitPctChance), 100, AreaRng(player))))
                    ApplyInfernalBlowContact(player, id, m, overlay.InfernalBlast, immolation: false,
                        splash: true, playerStats, at);
                if (state.PestilentStrike && !isSplashVictim)
                    MarkPestilentStrike(player, id, m, gem.Effect, skillStats, playerStats, at);
                if (IsFrostBladesOfKatabasis(gem.Effect) && !isSplashVictim)
                    PlaceFrostBladesKatabasisGroundLocked(player, gem.Effect, state.AdmittedGem.Stats, playerStats, m.Walk.Position(at));
                state.HammerTargets?.Add((id, m.Walk.Position(at)));
                snap.SweepKillLoot.Record(m);
                if (state.OwnerContact) SoulEaterHit(player, m);
                if (state.OwnerContact)
                {
                    bool secondContact = !splitDualStrike || offHit;
                    var mainSource = mainHit ? snap.WeaponContactSource : null;
                    var offSource = secondContact ? snap.SecondWeaponContactSource : null;
                    string? mainClass = mainHit ? snap.SweepWeaponClass : null;
                    string? secondClass = secondContact ? snap.SecondSweepWeaponClass : null;
                    if (splitDualStrike
                        ? WeaponIdentity.CountsAs(mainClass, mainHit ? snap.WeaponLocal : null, "Claw")
                            || WeaponIdentity.CountsAs(secondClass, offHit ? snap.OffHandLocal : null, "Claw")
                        : snap.ClawAttack)
                        player.RecentEvents.Record(ClawHitRecently, at);
                    if (snap.WeaponAttack)
                    {
                        ClawStealChargeOnHitLocked(player, mainClass, mainHit ? snap.WeaponLocal : null, playerStats, m, at,
                            secondClass, secondContact ? snap.OffHandLocal : null);
                        RecordWeaponContactLocked(player, at, mainSource, handCrits?.Main ?? critical,
                            offSource, handCrits?.Off == true);
                        if (m.Hostile)
                            RecordWeaponHitEventsLocked(player, at,
                                !mainHit ? AttackHand.Off : !secondContact ? AttackHand.Main : state.Hand,
                                mainHit ? mainClass : secondClass, mainHit ? snap.WeaponLocal : snap.OffHandLocal, critical,
                                mainHit ? secondClass : null, mainHit && secondContact ? snap.OffHandLocal : null);
                    }
                    if (snap.WeaponTriggers is not null)
                        ReleaseWeaponHitTriggers(player, snap.WeaponTriggers, m, at, critical,
                            splitDualStrike ? (mainHit, mainCritical) : null, splitDualStrike ? (offHit, offCritical) : null);
                    if (snap.GloveOnHit)
                        TriggerGloveEnchantsOnHitLocked(player, m, attack: !state.Spell, critical, at);
                    if (snap.ItemElementalOnHit)
                        TriggerItemElementalOnHitLocked(player, m, attack: !state.Spell, critical, at, targetFrozen,
                            melee: snap.IsMeleeSkill, impaledBeforeBowHit: impaledBeforeBowHit);
                    if (snap.WeaponAttack && critical)
                    {
                        if (handCrits?.Main != false) ItemMinionsOnWeaponCriticalLocked(player, snap.WeaponContactSource, m, at);
                        if (handCrits?.Off == true && !ReferenceEquals(snap.WeaponContactSource, snap.SecondWeaponContactSource))
                            ItemMinionsOnWeaponCriticalLocked(player, snap.SecondWeaponContactSource, m, at);
                    }
                }
                if (state.OwnerContact && applied.Value.Life == 0)
                {
                    if (snap.BowKillTrigger is { } bow) ReleaseBowKillTrigger(player, ProjectilesFor(player), bow, m, at);
                    if (snap.IsMeleeSkill) UnholyMightOnMeleeKill(player, m, playerStats);
                    RecordTinctureKill(m, snap.TinctureKill);
                    if (snap.WeaponAttack)
                    {
                        SoulEaterWeaponKill(player, m, snap.WeaponLocal, at);
                        if (state.Hand == AttackHand.Both && snap.OffHandLocal is not null
                            && !ReferenceEquals(snap.WeaponLocal, snap.OffHandLocal))
                            SoulEaterWeaponKill(player, m, snap.OffHandLocal, at);
                    }
                    ReflectKillingBlowImpalesLocked(player, m,
                        skillStats.GetValueOrDefault(global::Stat.ApplyEnemyImpaleDamageToNearbyEnemiesOnKillingBlowPctChance),
                        at, playerStats, playerKill: true);
                }
                if (state.OwnerContact && !state.Spell && player.TinctureEffects.AnyEffective)
                    TinctureOnWeaponHitLocked(player, playerStats, m, lifeBefore, at, AreaRng(player), meleeWeapon: snap.SweepMeleeWeapon);
                if (state.OwnerContact && applied.Value.Life == 0)
                {
                    DevourOnKill(player, m, skillStats);
                    if (snap.IsAttackSkill)
                        CaptureAttackKillEffectsLocked(m, playerStats,
                            wand: snap.SweepWeaponClass == "Wand" || snap.SecondSweepWeaponClass == "Wand");
                }
                int ignitedBleedChance = IgnitedBleedChance(m, at, snap.WeaponLocal);
                bool preCursed = m.HasCurses && m.Curses.HasActive(at);
                AilmentsOnHitLocked(player, id, m, mitigated, state.Spell, critical, multiplier, playerStats, snap.AilmentSkillStats, at,
                    AreaRng(player), sourceEffect: gem.Effect, reflected: state.OwnerContact ? state.Reflected : null,
                    poison: profile.Poison, sourceSkill: skillId,
                    blind: snap.SweepBlind,
                    hitOrigin: state.CascadePush == default ? state.ProxyActor?.At ?? (state.VaalSweep || snap.IsLeapSlam ? state.Centre : null)
                        : CascadeKnockbackOrigin(m.Walk.Position(at), state.CascadePush),
                    attackGains: snap.SweepAttackGains,
                    playerHit: state.OwnerContact, attackerSize: state.OwnerContact ? LivingCollision.PlayerSize : 1, ownHit: state.OwnerContact,
                    projectileDamage: false, projectileFreezeChance: 0, glacialFreezeMore: state.GlacialFreezeMore,
                    weaponWitherChance: snap.SweepSpider is { Secondary: true } ? 0 : snap.WeaponWitherChance,
                    extraShockChance: overlay.ExtraShockChance, cascadeBurst: overlay.CascadeBurst,
                    targetLowLifeBeforeHit: targetLowLifeBeforeHit, meleeSplashHit: isSplashVictim,
                    decay: decayMore == 1 ? default : new(DecayActor.Player, More: decayMore),
                    meleeStrike: snap.IsStrikeSkill && !isSplashVictim, witherAttacker: witherAttacker,
                    weaponAllDamageChills: snap.PrimaryChills && !snap.SplitChill,
                    playerLookup: snap.PlayerGet, skillLookup: snap.SkillGet, ailmentAreaOverride: snap.AilmentArea,
                    maceChillDamage: profile.HandHits?.TakenFromHand(snap.PrimaryChills, rollRange, baseRoll,
                        mitigated, fireBeforeHallow, hallowFire),
                    precomputedTaken: takenRulesDefault ? taken : null,
                    context: snap.AilmentContext,
                    hallowHandledByMelee: snap.IsMeleeSkill);
                if (state.OwnerContact && snap.OnHitChargeBuffsPossible)
                    MasteryMechanics.OnHitChargeBuffsLocked(player, playerStats, skillStats, m, state.Spell, !state.Spell, at, AreaRng(player));
                if (state.OwnerContact && critical && state.HitPlan.Kind == SkillHitKind.Attack)
                    TryDeathmarkedLocked(player, m, at, playerStats);
                if (snap.RemoveChillOnHit)
                    if (m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Chill, at)) EndGlacialCageChills(m, at);
                if (state.ShockConduit) m.Ailments.RemoveActive(ConduitShock, at);
                if (state.PresentAttacker && (overlay.ScheduledSession is not null || (overlay.Melee ?? !state.Spell) || damage > 0))
                    nativeKnockback = TakeNativeKnockbackLocked(m);
                if (flameSurgeGroundDps > 0)
                    ProjectilesFor(player).PlaceFlameSurgeGround(m, gem.Effect, combusting: false, at,
                        flameSurgeGroundDps, skillStats, playerStats);
                var hitIgnite = StunningMeleeIgnite(profile.Ignite, stun);
                if ((critical ? hitIgnite.CriticalMax : hitIgnite.Max) > 0
                    && IgniteOnHitLocked(player, id, m, hitIgnite, critical, at,
                        snap.SweepAttackGains,
                        out double igniteDps, playerIgnite: state.OwnerContact, ownIgnite: state.OwnerContact,
                        playerStats: playerStats, skillStats: skillStats, cursedBeforeHit: preCursed) is { } packets)
                {
                    (ignited, igniteLog) = (packets, IgnitedLog(id, m, critical, at));
                    if (state.FlameSurgeNewIgnite > 0)
                        ProjectilesFor(player).PlaceFlameSurgeGround(m, gem.Effect, combusting: true, at,
                            igniteDps * state.FlameSurgeNewIgnite / 100d, skillStats, playerStats);
                }
                bool physicalBleedHit = rolled[DamageType.Physical].Max > 0;
                if (!m.Ailments.Shattered && !state.Spell && (physicalBleedHit || CanAggravateBleed(profile.Bleed, m, at)
                        || (snap.TotalExertWarcries > 0 && MasteryMechanics.ExertedAggravateChance(playerStats, skillStats) > 0))
                    && BleedOnHitLocked(player, id, m, profile.Bleed, critical, at,
                        BleedReflected(playerStats), playerOwned: state.OwnerContact, playerStats: playerStats,
                        skillStats: skillStats, cursedBeforeHit: preCursed, physicalHit: physicalBleedHit,
                        attackHit: true, exerted: snap.TotalExertWarcries > 0, impaleToken: impaleToken,
                        ignitedBleedChance: ignitedBleedChance, spreadOwner: player) is { } cut)
                    (bled, bleedLog) = (cut, BleedingLog(id, m, critical, at));
                if (victim == 0 && hex is not null)
                {
                    state.HexblastExpanded = true;
                    TryConsumeHexblastHex(player, id, m, hex, playerStats, skillStats, at);
                }
            }
            if (applied is { StageStarts: true } staged)
            {
                CommitBossStage(player, id, m, at);
                applied = staged with { StageStarts = false };
            }
            if (state.MirageProxy && applied is not null)
            {
                if (!isSplashVictim) ApplyCorruptingCryExertionLocked(player, state.CriticalRoll, id, m, at);
                if (!m.Invulnerable && (overlay.Melee ?? snap.IsMeleeSkill))
                    HallowOnMeleeHit(player, m, snap.AilmentSkillStats, at, playerStats, actor: state.ProxyActor?.Id);
            }
            if (state.OwnerContact && applied is not null)
            {
                if (!state.Spell && (overlay.Melee ?? snap.IsMeleeSkill))
                    IntimidateOnRuthlessHitLocked(m, state.Ruthless.HitMore, playerStats, at);
                if (IsDualStrike(state.EffectId) && playerStats.GetValueOrDefault(global::Stat.DualStrikeIntimidateOnHitWhileWieldingAxe) != 0
                    && WeaponProfileFor(player).Axe)
                    ApplyPlayerIntimidateLocked(player, m, at, at + HitDebuffSeconds / m.RecipientDebuffRate, 0);
                if (state.Sunder is not null && !sunderShockwave) state.Sunder.RecordEmitter(id, m.Walk.Position(at));
                var fortificationDamage = snap.IsMeleeSkill ? RawFortificationDamage(rolled, critical, multiplier) : 0m;
                if (snap.IsStrikeSkill) BeheadOnStrikeLocked(player, m, skillStats, applied.Value.Life == 0, snap.WeaponAttack && state.Weapon.Melee);
                if (state.EffectId == VaalGlacialHammerEffect && state.PaidVaal is { Executed: true }
                    && context.TriggeredCurrent is null && !isSplashVictim && !state.VaalGlacialHammerRingReleased)
                {
                    state.VaalGlacialHammerRingReleased = true;
                    var areaStats = SkillAreaStats(player, state.AreaStats, gem.Effect);
                    double radius = SkillArea.Radius(20, areaStats.GetValueOrDefault, spell: false)
                        * state.RadiusMore * state.ChargeRadius;
                    ReleasePlayerVaalGlacialHammerRing(player, gem.Effect, skillStats, m.Walk.Position(at), radius, at);
                }
                if (state.EffectId == "VaalCleave" && applied.Value.Life == 0)
                    VaalCleaveOnKillLocked(player, m, skillStats, playerStats);
                int vigil = !state.VigilGranted && !isSplashVictim && state.EffectId is ("VigilantStrike" or "VigilantStrikeRoyale")
                    ? playerStats.GetValueOrDefault(global::Stat.VigilantStrikeAppliesToNearbyAlliesForXSeconds) : 0;
                if (vigil > 0)
                {
                    state.VigilGranted = true;
                    FortifyVigilAlliesLocked(player, vigil, at);
                }
                bool fortifiedThisHit = snap.IsMeleeSkill && !(IsSmite(gem.Effect) && overlay.SingleStrikeTarget is null)
                    && !state.FortificationGranted && (state.FortificationGranted = FortificationOnHitLocked(player, m,
                    fortificationDamage, snap.IsMeleeSkill, playerStats, snap.FortifySkill, random: null,
                    movement: snap.IsMovementSkill, retaliation: state.Retaliation,
                    extraFortifyMs: Math.Max(vigil * 1000, snap.OverlordFortifyMs)));
                if (fortifiedThisHit) AfterFortificationGainLocked(player, playerStats);
                stun = stun with { FortificationDamage = fortificationDamage, Fortified = fortifiedThisHit };
                if (!state.RageGranted)
                {
                    if (snap.RageSpellFastPath)
                    {
                        if (player.Character.Name is null || player.Closed || player.LeavingArea || player.RageRetired
                            || player.Paused || player.PlayerLife == 0)
                            state.RageGranted = false;
                        else
                            state.RageGranted = player.Rage.Hit(at, snap.RageInputs, attack: false, melee: false, critical,
                                AreaRng(player).Next(100), soulGainPrevention: snap.RageSoulGainPrevention);
                    }
                    else state.RageGranted = RageOnHitWithWeaponLocked(player, attack: !state.Spell,
                        melee: snap.IsMeleeSkill, critical, snap.SweepWeaponClass, skillStats, playerStats: playerStats,
                        secondWeaponClass: snap.SecondSweepWeaponClass, target: m, retaliation: state.Retaliation, skillEffect: state.EffectId);
                }
                if (snap.IsMeleeSkill)
                {
                    if ((state.CriticalRoll.CorruptingCryExerts is not null || state.WarcryTriggers is not null) && !isSplashVictim)
                    {
                        if (state.CriticalRoll.CorruptingCryExerts is not null)
                            ApplyCorruptingCryExertionLocked(player, state.CriticalRoll, id, m, at);
                        if (state.WarcryTriggers is not null) ExertedMeleeHitLocked(player, state.WarcryTriggers, m.Walk.Position(at), at);
                    }
                    if (state.ShockwaveSupport)
                        TriggerShockwaveLocked(player, skillId, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical, m.Walk.Position(at), at, id);
                    if (pyreTarget)
                        TriggerPyreLocked(player, skillId, state.AdmittedGem, state.Hand, state.Weapon, state.OffCritical, m.Walk.Position(at), at);
                    if (snap.GoreShockwave is { } gore)
                        TriggerGoreShockwaveLocked(player, gore, m.Walk.Position(at), at);
                    GainValourFromMeleeLocked(player, m, applied.Value.Life == 0, at, playerStats);
                    CombatRushOnHit(player, skillStats, at, playerStats);
                    HallowOnMeleeHit(player, m, snap.AilmentSkillStats, at, playerStats);
                    ExcommunicateOnMeleeHit(player, m, skillStats, at, playerStats);
                }
                ApplyMonsterReflectToPlayerLocked(player, id, m, MonsterArcticPacket(taken, arctic),
                    MonsterArcticInt(directDamage, arctic), critical, at, playerStats, skillStats,
                    spell: state.Spell, secondary: state.HitPlan.Kind == SkillHitKind.Secondary);
                if (snap.IsAttackSkill && m.Hostile && !m.Invulnerable)
                    ReflectAttackSelfHitLocked(player, playerStats, at, skillStats, critical, monster: m);
            }
            return new(applied, hitCode, MonsterArcticInt(damage, arctic), critical, resistance, ignited, bled, igniteLog, bleedLog, stun, nativeKnockback,
                StopLoop: false, ImpaleReflected: impaleResult.Reflected > 0);
        }
    }

    sealed class BothHandCritCache
    {
        public int Version;
        public bool SweepReady;
        public int MainUseCrit, OffUseCrit;
        public int? MainVsBlinded, OffVsBlinded;
        public GroundCritical MainVsGround, OffVsGround;
        public bool ExtraReady;
        public long CachedExtra;
        public int ExtraMainUseCrit, ExtraOffUseCrit;
        public int? ExtraMainVsBlinded, ExtraOffVsBlinded;
        public GroundCritical ExtraMainVsGround, ExtraOffVsGround;
    }

    static readonly RuleTable<AreaSweepSnapshot, BothHandCritCache> BothHandCritCaches = new();

    static bool ResolveVictimCriticalLocked(AreaHitExecutionState state, AreaSweepSnapshot snap, uint id, SpawnedMonster m,
        double hitAt, double at, int hitChance, DualStrikeBonuses fullLifeStrike, out bool twiceCritical,
        out (bool Main, bool Off)? handCrits, bool mainHit, bool offHit)
    {
        handCrits = null;
        twiceCritical = false;
        if (m.Effects.CannotBeCrit || (snap.CritRequiresShock
            && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, at) <= 0))
        { return false; }
        var player = state.Player;
        var overlay = state.Overlay;
        ushort skillId = state.SkillId;
        var playerStats = snap.PlayerStats;
        var skillStats = state.SkillStats;

        if (!state.LinkedSource && overlay.RetainedAttack is { } source)
        {
            int capturedChance = TargetStateCriticalChance(player, m,
                CriticalChanceOn(player, id, source.CriticalChance, source.CriticalVsBlind, source.CriticalVsGround,
                    applyTargetStateFactors: false),
                playerStats, skillStats, spell: false, includeFullLifeIncrease: true, at: at, targetId: id, melee: snap.IsMeleeSkill);
            return RollCriticalStrike(player, WeaponCriticalChanceOverride(capturedChance, snap.WeaponLocal),
                    skillStats, attack: true, skillRoll: state.CriticalRoll, playerStats: playerStats)
                && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
        }
        if (overlay.SuspendedSpell is { } savedCrit)
        {
            int chance = CriticalChanceOn(player, id, savedCrit.CriticalChance, savedCrit.CriticalVsBlind, savedCrit.CriticalVsGround);
            return RollCriticalStrikeCore(player, chance, out _, skillStats, attack: false, spell: true,
                state.CriticalRoll, playerStats, forced: false, random: null, state.FinalSpellRepeat);
        }

        if (snap.HasElusiveCrit)
        {
            bool elusiveNow = ElusiveFactor(player) > 0;
            if (elusiveNow != snap.CachedElusiveActive)
            {
                snap.CachedElusiveActive = elusiveNow;
                snap.InvalidateCritCache();
                BothHandCritCaches.Remove(snap);
            }
        }
        long targetExtraCrit = (snap.VsBleedingCritIncrease != 0 && m.Bleeds.IgnitedAt(hitAt) ? snap.VsBleedingCritIncrease : 0)
            + (snap.VsFullLifeCritIncrease != 0 && m.MaxLife > 0 && m.Life >= m.MaxLife ? snap.VsFullLifeCritIncrease : 0);
        if (state.FinalSpellRepeat)
            targetExtraCrit += CriticalStrikePolicy.FinalRepeatIncrease(playerStats, skillStats);
        if (state.Hand == AttackHand.Both && state.OffCritical is int offCritical && !state.Spell)
        {
            var both = BothHandCritCaches.GetOrCreateValue(snap);
            if (both.Version != snap.CritCacheVersion)
            {
                both.SweepReady = false;
                both.ExtraReady = false;
                both.Version = snap.CritCacheVersion;
            }
            int mainUseCrit, offUseCrit;
            int? mainVsBlinded, offVsBlinded;
            GroundCritical mainVsGround, offVsGround;
            long totalCritIncrease = overlay.ExtraCriticalIncrease + targetExtraCrit;
            if (targetExtraCrit == 0)
            {
                if (!both.SweepReady)
                {
                    both.MainUseCrit = SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: overlay.ExtraCriticalIncrease, weaponCritical: null, extraBaseCrit: snap.ExertedCritBonus);
                    both.OffUseCrit = SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: overlay.ExtraCriticalIncrease, weaponCritical: offCritical, extraBaseCrit: snap.ExertedCritBonus);
                    both.MainVsBlinded = SupportedCriticalChanceVsBlinded(player, skillId, release: false, null, extraIncrease: overlay.ExtraCriticalIncrease, extraBaseCrit: snap.ExertedCritBonus);
                    both.OffVsBlinded = SupportedCriticalChanceVsBlinded(player, skillId, release: false, offCritical, extraIncrease: overlay.ExtraCriticalIncrease, extraBaseCrit: snap.ExertedCritBonus);
                    both.MainVsGround = SupportedCriticalChanceVsGround(player, skillId, release: false, null, extraIncrease: overlay.ExtraCriticalIncrease, extraBaseCrit: snap.ExertedCritBonus);
                    both.OffVsGround = SupportedCriticalChanceVsGround(player, skillId, release: false, offCritical, extraIncrease: overlay.ExtraCriticalIncrease, extraBaseCrit: snap.ExertedCritBonus);
                    both.SweepReady = true;
                }
                (mainUseCrit, offUseCrit, mainVsBlinded, offVsBlinded, mainVsGround, offVsGround) =
                    (both.MainUseCrit, both.OffUseCrit, both.MainVsBlinded, both.OffVsBlinded, both.MainVsGround, both.OffVsGround);
            }
            else if (both.ExtraReady && both.CachedExtra == targetExtraCrit)
            {
                (mainUseCrit, offUseCrit, mainVsBlinded, offVsBlinded, mainVsGround, offVsGround) =
                    (both.ExtraMainUseCrit, both.ExtraOffUseCrit, both.ExtraMainVsBlinded, both.ExtraOffVsBlinded, both.ExtraMainVsGround, both.ExtraOffVsGround);
            }
            else
            {
                mainUseCrit = SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: totalCritIncrease, weaponCritical: null, extraBaseCrit: snap.ExertedCritBonus);
                offUseCrit = SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: totalCritIncrease, weaponCritical: offCritical, extraBaseCrit: snap.ExertedCritBonus);
                mainVsBlinded = SupportedCriticalChanceVsBlinded(player, skillId, release: false, null, extraIncrease: totalCritIncrease, extraBaseCrit: snap.ExertedCritBonus);
                offVsBlinded = SupportedCriticalChanceVsBlinded(player, skillId, release: false, offCritical, extraIncrease: totalCritIncrease, extraBaseCrit: snap.ExertedCritBonus);
                mainVsGround = SupportedCriticalChanceVsGround(player, skillId, release: false, null, extraIncrease: totalCritIncrease, extraBaseCrit: snap.ExertedCritBonus);
                offVsGround = SupportedCriticalChanceVsGround(player, skillId, release: false, offCritical, extraIncrease: totalCritIncrease, extraBaseCrit: snap.ExertedCritBonus);
                both.CachedExtra = targetExtraCrit;
                both.ExtraMainUseCrit = mainUseCrit;
                both.ExtraOffUseCrit = offUseCrit;
                both.ExtraMainVsBlinded = mainVsBlinded;
                both.ExtraOffVsBlinded = offVsBlinded;
                both.ExtraMainVsGround = mainVsGround;
                both.ExtraOffVsGround = offVsGround;
                both.ExtraReady = true;
            }
            bool forcedCrit = overlay.ForceCritical || state.ShatteringCritical;
            int FinalHandChance(int useCrit, int? vsBlinded, GroundCritical vsGround, IReadOnlyDictionary<uint, int>? local)
            {
                int chance = CriticalChanceOn(player, id, useCrit, vsBlinded, vsGround, applyTargetStateFactors: false);
                if (state.FlurryBonus.CriticalMore != 0)
                    chance = Math.Min(10_000, (int)(chance * state.FlurryBonus.CriticalMore));
                if (snap.HasTargetStateCritMod || MaimCriticalChanceMore(m, at) != 0)
                    chance = TargetStateCriticalChance(player, m, chance, playerStats, skillStats, spell: false,
                        includeFullLifeIncrease: false, at: at, targetId: id, melee: snap.IsMeleeSkill);
                int targetChance = forcedCrit ? 10_000 : fullLifeStrike.CriticalChance(chance);
                return WeaponCriticalChanceOverride(targetChance, local);
            }
            int mainChance = FinalHandChance(mainUseCrit, mainVsBlinded, mainVsGround, snap.WeaponLocal);
            int offChance = FinalHandChance(offUseCrit, offVsBlinded, offVsGround, snap.OffHandLocal);
            var offEffectiveAccuracy = AccuracyAgainst(player, id, hitAt, snap.OffHandAccuracy);
            int offHitChance = AttackHitChanceAt(player, id, m, hitAt, offEffectiveAccuracy, playerStats, state.OwnerContact);
            bool critical = RollDualWieldBothHandsCriticalStrike(player, mainChance, offChance, out var confirmed, skillStats,
                mainHitChance: hitChance, offHitChance: offHitChance, skillRoll: state.CriticalRoll,
                playerStats: playerStats, forced: forcedCrit);
            handCrits = (mainHit && confirmed.Main, offHit && confirmed.Off);
            return critical && (handCrits.Value.Main || handCrits.Value.Off);
        }
        int useCriticalChance;
        int? vsBlindedCrit;
        GroundCritical vsGroundCrit;
        if (targetExtraCrit == 0)
        {
            if (!snap.SweepCritReady)
            {
                snap.SweepUseCrit = overlay.ExtraCriticalIncrease == 0
                    ? SupportedCriticalChance(player, skillId, state.Hand, state.OffCritical, extraIncrease: 0, extraBaseCrit: snap.ExertedCritBonus)
                    : SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: overlay.ExtraCriticalIncrease, weaponCritical: null, extraBaseCrit: snap.ExertedCritBonus);
                snap.SweepCritVsBlinded = SupportedCriticalChanceVsBlinded(player, skillId, release: false, state.SwingCritical, extraIncrease: 0, extraBaseCrit: snap.ExertedCritBonus);
                snap.SweepCritVsGround = SupportedCriticalChanceVsGround(player, skillId, release: false, state.SwingCritical, extraIncrease: 0, extraBaseCrit: snap.ExertedCritBonus);
                snap.SweepCritReady = true;
            }
            useCriticalChance = snap.SweepUseCrit;
            vsBlindedCrit = snap.SweepCritVsBlinded;
            vsGroundCrit = snap.SweepCritVsGround;
        }
        else if (snap.ExtraCritCached && snap.CachedTargetExtraCrit == targetExtraCrit)
        {
            useCriticalChance = snap.CachedExtraUseCrit;
            vsBlindedCrit = snap.CachedExtraCritVsBlinded;
            vsGroundCrit = snap.CachedExtraCritVsGround;
        }
        else
        {
            long totalCritIncrease = overlay.ExtraCriticalIncrease + targetExtraCrit;
            useCriticalChance = totalCritIncrease == 0
                ? SupportedCriticalChance(player, skillId, state.Hand, state.OffCritical, extraIncrease: 0, extraBaseCrit: snap.ExertedCritBonus)
                : overlay.ExtraCriticalIncrease == 0
                    ? SupportedCriticalChance(player, skillId, state.Hand, state.OffCritical, targetExtraCrit, snap.ExertedCritBonus)
                    : SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: totalCritIncrease, weaponCritical: null, extraBaseCrit: snap.ExertedCritBonus);
            vsBlindedCrit = SupportedCriticalChanceVsBlinded(player, skillId, release: false, state.SwingCritical, extraIncrease: targetExtraCrit, extraBaseCrit: snap.ExertedCritBonus);
            vsGroundCrit = SupportedCriticalChanceVsGround(player, skillId, release: false, state.SwingCritical, extraIncrease: targetExtraCrit, extraBaseCrit: snap.ExertedCritBonus);
            snap.CachedTargetExtraCrit = targetExtraCrit;
            snap.CachedExtraUseCrit = useCriticalChance;
            snap.CachedExtraCritVsBlinded = vsBlindedCrit;
            snap.CachedExtraCritVsGround = vsGroundCrit;
            snap.ExtraCritCached = true;
        }
        int criticalChance = CriticalChanceOn(player, m, id, useCriticalChance, vsBlindedCrit, vsGroundCrit,
            applyTargetStateFactors: false, at);
        if (state.FlurryBonus.CriticalMore != 0)
            criticalChance = Math.Min(10_000, (int)(criticalChance * state.FlurryBonus.CriticalMore));
        if (snap.HasTargetStateCritMod || MaimCriticalChanceMore(m, at) != 0)
            criticalChance = TargetStateCriticalChance(player, m, criticalChance, playerStats, skillStats, state.Spell,
                includeFullLifeIncrease: false, at: at, targetId: id, melee: snap.IsMeleeSkill);
        int targetChance = overlay.ForceCritical || state.ShatteringCritical ? 10_000 : fullLifeStrike.CriticalChance(criticalChance);
        bool critResult = RollSweepCritical(state.CriticalRoll, player,
                WeaponCriticalChanceOverride(targetChance, snap.WeaponLocal), out twiceCritical, snap.CritParams,
                overlay.ForceCritical || state.ShatteringCritical)
            && (state.Spell || GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom));
        return critResult;
    }

    static async Task ExecuteSweepLoopAsync(AreaHitExecutionState state)
    {
        var player = state.Player;
        var overlay = state.Overlay;
        ushort skillId = state.SkillId;
        var gem = state.Gem;
        var wireBatch = Program.BeginWireBatch(player);

        bool needsAdvance = overlay.ScheduledSession is null;
        try
        {
            for (int victim = 0; ; victim++)
            {
                if (victim == state.Targets.Count)
                {
                    if (wireBatch is not null) await wireBatch.PauseAsync();
                    needsAdvance = overlay.ScheduledSession is null;
                    if (state.Sunder is not null)
                    {
                        state.SweepStats?.Dispose();
                        state.SweepStats = null;
                        state.Snapshot?.InvalidateCritCache();
                        await SettleSweepAsync(state);
                        if (!await state.Sunder.AppendContacts(state.Targets)) break;
                    }
                    else if (state.IceCrash is not null)
                    {
                        state.SweepStats?.Dispose();
                        state.SweepStats = null;
                        state.Snapshot?.InvalidateCritCache();
                        await SettleSweepAsync(state);
                        if (!await state.IceCrash.AppendContacts(state.Targets)) break;
                    }
                    else if (state.Tectonic is not null)
                    {
                        state.SweepStats?.Dispose();
                        state.SweepStats = null;
                        state.Snapshot?.InvalidateCritCache();
                        await SettleSweepAsync(state);
                        if (!await state.Tectonic.AppendContacts(state.Targets)) break;
                    }
                    else if (!state.Fissure || !await AddFissureContactsAsync(state)) break;
                    wireBatch?.Resume();
                }
                if (state.Hexblast && victim > 0 && !state.HexblastExpanded) break;
                var (id, m) = state.Targets[victim];
                double splashScale = 1;
                bool isSplashVictim = (state.SplashIndexMore?.TryGetValue(victim, out splashScale) == true)
                    || state.SplashMore.TryGetValue(id, out splashScale);
                bool sunderShockwave = state.Sunder?.IsShockwave == true;
                if (state.TravellingSweep && victim < state.Reach.Length && state.Reach[victim] > 0)
                {
                    if (wireBatch is not null) await wireBatch.PauseAsync();
                    needsAdvance = overlay.ScheduledSession is null;
                    if (!await WaitProjectileTime(player, state.SweepStart + state.Reach[victim], state.Epoch))
                    {
                        if (state.Wave || state.VaalWave)
                            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: the wave was retired "
                                + $"{AreaTime(player) - state.SweepStart:0.###} s in, {state.Targets.Count - victim} monster(s) left unhit");
                        break;
                    }
                    wireBatch?.Resume();
                }
                if ((state.Wave || state.VaalWave) && victim < state.Reach.Length)
                {
                    double cellsPerSecond = state.VaalWave ? state.Radius / GroundSlamWave.VaalTravelSeconds : GroundSlamWave.CellsPerSecond;
                    Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name} wave reaches 0x{id:x} at {state.Reach[victim] * cellsPerSecond:0.#} cells {state.Reach[victim]:0.###} s after the slam");
                }

                var outcome = ExecuteVictimHitLocked(state, victim, id, m, isSplashVictim, splashScale, sunderShockwave, advanceProjectiles: needsAdvance);
                needsAdvance = false;
                if (outcome.StopLoop) break;
                if (outcome.Evaded)
                {
                    if (state.PresentAttacker && state.FeedbackSequence != 0 && state.FeedbackSequence != 0xffff)
                    {
                        var evadeOrder = HitOrder(player, player.Id);
                        var evadePacket = InstanceProtocol.ActionResultFlag(player.Id, state.FeedbackSequence, id, flag: false,
                            actionByte: state.Context.ChannelActionByte, skillIndex: state.Context.FeedbackDerived,
                            orderKey: evadeOrder.Key, checkpoint: evadeOrder.Hit);
                        if (overlay.ScheduledSession is { } scheduledEvade)
                            scheduledEvade.World(player.Id, evadePacket);
                        else
                        {
                            var evadeTask = SendWorldRecord(player, player.Id, evadePacket,
                                $"0x01b0 {gem.Name} on monster 0x{id:x} evaded (sequence 0x{state.FeedbackSequence:x4})");
                            if (!evadeTask.IsCompleted)
                            {
                                await evadeTask;
                                needsAdvance = overlay.ScheduledSession is null;
                            }
                            else evadeTask.GetAwaiter().GetResult();
                        }
                    }
                    continue;
                }
                if (outcome.MonsterBlocked)
                {
                    if (state.PresentAttacker)
                    {
                        var blockOrder = HitOrder(player, player.Id);
                        var blockPacket = MeleeHitFeedback(player.Id, state.FeedbackSequence, id, outcome.HitCode,
                            outcome.BlockedAngle, outcome.BlockedCritical, impactArt: null,
                            orderKey: blockOrder.Key, checkpoint: blockOrder.Hit,
                            actionByte: state.Context.ChannelActionByte, skillIndex: state.Context.FeedbackDerived,
                            stunMs: outcome.BlockedRecoveryMs, blocked: true);
                        if (overlay.ScheduledSession is { } scheduledBlocked)
                            scheduledBlocked.World(player.Id, blockPacket);
                        else
                        {
                            var blockTask = SendWorldRecord(player, player.Id, blockPacket,
                                $"0x01af {gem.Name} on monster 0x{id:x} blocked (sequence 0x{state.FeedbackSequence:x4})");
                            if (!blockTask.IsCompleted)
                            {
                                await blockTask;
                                needsAdvance = overlay.ScheduledSession is null;
                            }
                            else blockTask.GetAwaiter().GetResult();
                        }
                    }
                    continue;
                }
                if (outcome.CriticalCut && overlay.FlickerCuts is { } cuts) StartCritFlaskCharges(player, ref cuts.CritFlasks);
                if (outcome.Applied is not { } hit) continue;

                if (!state.WildStrike || !isSplashVictim) overlay.OnHit?.Invoke(id);
                if (overlay.OnDirectHit is not null && !sunderShockwave && !isSplashVictim) overlay.OnDirectHit(id);
                if (state.Reave && !state.ReaveGained && !isSplashVictim)
                {
                    state.ReaveGained = true;
                    GainReaveStage(player, state.SkillStat);
                }
                var stun = outcome.Stun;
                if (overlay.Boneshatter is { Pulse: false } traumaStrike && !isSplashVictim)
                {
                    traumaStrike.DirectHits.Add(id);
                    var source = m.Walk.Position(ProjectileWorldTime(player));
                    var priorStun = stun.OnStunDuration;
                    stun = stun with { OnStunDuration = seconds => { priorStun?.Invoke(seconds); traumaStrike.Stuns.Add((source, seconds)); } };
                }

                if (overlay.ScheduledSession is { } scheduled)
                {
                    DeliverScheduledVictimHit(state, scheduled, id, m, hit, outcome, stun);
                    continue;
                }
                bool pauseDelivery = hit.Life == 0 || hit.StageStarts || m.ThresholdReached
                    || (outcome.Critical && state.Snapshot?.HasProfaneGroundChance == true);
                if (pauseDelivery && wireBatch is not null)
                {
                    var pauseTask = wireBatch.PauseAsync();
                    if (!pauseTask.IsCompleted)
                    {
                        await pauseTask;
                        needsAdvance = overlay.ScheduledSession is null;
                    }
                    else pauseTask.GetAwaiter().GetResult();
                }
                if (outcome.Critical) StartCritFlaskCharges(player, ref state.CritFlasks);
                var deliverTask = DeliverLiveVictimHitAsync(state, id, m, hit, outcome, stun, sunderShockwave);
                if (!deliverTask.IsCompleted)
                {
                    await deliverTask;
                    needsAdvance = overlay.ScheduledSession is null;
                }
                else deliverTask.GetAwaiter().GetResult();
                if (pauseDelivery && wireBatch is not null) wireBatch.Resume();
            }
        }
        finally
        {
            try { if (wireBatch is not null) await wireBatch.DisposeAsync(); }
            finally
            {
                state.SweepStats?.Dispose();
                state.SweepStats = null;
            }
        }
    }

    static void DeliverScheduledVictimHit(AreaHitExecutionState state, ProjectileSession scheduled, uint id, SpawnedMonster m,
        MonsterHit hit, VictimHitOutcome outcome, StunHit stun)
    {
        var player = state.Player;
        var overlay = state.Overlay;
        var gem = state.Gem;
        using (ProjectileMutation(player, advance: false))
        {
            if (state.OwnerContact)
            {
                ChargesOnHit(player, m, outcome.Critical, state.Spell, state.CriticalRoll, gem.Effect, gem.Level, gem.Quality,
                    primary: !state.PrimaryChargeUsed, skillStats: state.SkillStats,
                    skipHitEvent: state.Snapshot?.HitChargeEventPossible == false,
                    skipNearbyCharges: state.Snapshot?.SkipNearbyCharges == true);
                state.PrimaryChargeUsed = true;
            }
            if (state.Reflected.Count > 0 && state.Snapshot is { } snap)
                ReflectPendingAilmentsLocked(player, state.Reflected, ProjectileWorldTime(player), snap.PlayerStats, AreaRng(player));
            CommitScheduledMeleeHit(scheduled, id, m, hit, outcome.Damage, outcome.Critical, stun, state.FeedbackSequence,
                overlay.InfernalBlast is not null ? $"{gem.Name} charge explosion"
                    : overlay.RetainedAttack is null ? gem.Name : $"{gem.Name} ({overlay.RetainedAttack.Phase})",
                settleKill: overlay.SingleStrikeTarget is not null, hitCode: outcome.HitCode, knockback: outcome.NativeKnockback,
                actionHit: overlay.InfernalBlast is null && state.PresentAttacker, proxyActor: overlay.RetainedAttack?.ProxyActor,
                playerKill: state.OwnerContact, meleeKill: state.Snapshot?.IsMeleeSkill == true, skillStats: state.SkillStats,
                actionByte: state.Context.ChannelActionByte, skillIndex: state.Context.FeedbackDerived);
            if (outcome.ImpaleReflected && state.PresentAttacker)
            {
                double now = ProjectileWorldTime(player);
                var actorPos = overlay.RetainedAttack?.ProxyActor?.At ?? player.Walk.Position(now);
                var victimPos = m.Walk.Position(now);
                var impaleOrder = HitOrder(player, player.Id);
                scheduled.World(player.Id, SecondaryHitFeedback(player.Id, id,
                    HitAngle(victimPos.X - actorPos.X, victimPos.Y - actorPos.Y), killingBlow: hit.Life == 0,
                    orderKey: impaleOrder.Key, checkpoint: impaleOrder.Hit));
            }
            if (overlay.SingleStrikeTarget is null && hit.Life == 0) state.Deaths.Add((id, m));
        }
        scheduled.Enqueue(() => SendDotBuff(player, outcome.Ignited, outcome.IgniteLog));
        scheduled.Enqueue(() => SendDotBuff(player, outcome.Bled, outcome.BleedLog));
    }

    static async Task DeliverLiveVictimHitAsync(AreaHitExecutionState state, uint id, SpawnedMonster m, MonsterHit hit,
        VictimHitOutcome outcome, StunHit stun, bool sunderShockwave)
    {
        var player = state.Player;
        var overlay = state.Overlay;
        var gem = state.Gem;
        var snap = state.Snapshot!;
        if (outcome.Critical && snap.HasProfaneGroundChance)
            await MaybeCreateProfaneGround(player, m.Walk.Position(ProjectileWorldTime(player)));
        string hitLabel = snap.BaseHitLabel;
        if ((GameServer.Core.Diagnostics.ServerTrace.Hits || hit.Life == 0)
            && (sunderShockwave || outcome.Critical || outcome.Resistance is not null))
            hitLabel = $"{gem.Name}{(overlay.Hammer is not null ? " (holy hammer)" : sunderShockwave ? " (shockwave)" : "")}{(outcome.Critical ? " (critical)" : "")}{state.HandNote}{(outcome.Resistance is null ? "" : $", {outcome.Resistance}")}";
        await NotifyMonsterHitCore(player, id, m, hit, outcome.Damage, hitLabel,
            melee: overlay.Melee ?? !state.Spell, sequence: state.FeedbackSequence, deaths: state.Deaths,
            hitCode: outcome.HitCode, stun: stun, critical: outcome.Critical,
            impactArt: state.ImpactArt, knockback: outcome.NativeKnockback,
            actionByte: state.Context.ChannelActionByte, impaleReflected: outcome.ImpaleReflected,
            stunEventsPossible: snap.StunEventsPossible, skillIndex: state.Context.FeedbackDerived);
        await SendDotBuff(player, outcome.Ignited, outcome.IgniteLog);
        await SendDotBuff(player, outcome.Bled, outcome.BleedLog);
        ChargesOnHit(player, m, outcome.Critical, state.Spell, state.CriticalRoll, gem.Effect, gem.Level, gem.Quality,
            primary: !state.PrimaryChargeUsed, skillStats: state.SkillStats, skillLookup: snap.SkillGet,
            skipHitEvent: !snap.HitChargeEventPossible, skipNearbyCharges: snap.SkipNearbyCharges);
        state.PrimaryChargeUsed = true;
    }

    static async Task SettleSweepAsync(AreaHitExecutionState state)
    {
        var player = state.Player;
        var overlay = state.Overlay;
        if (state.Reflected.Count > 0 && state.Snapshot is { } snap)
            using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
                ReflectPendingAilmentsLocked(player, state.Reflected, ProjectileWorldTime(player), snap.PlayerStats, AreaRng(player));
        if (state.SettledDeaths < state.Deaths.Count)
        {
            bool sentRemaining = false;
            using (HoldMonstersRemaining(player))
            {
                while (state.SettledDeaths < state.Deaths.Count)
                {
                    var (deadId, dead) = state.Deaths[state.SettledDeaths++];
                    if (overlay.ScheduledSession is { } scheduled)
                        CommitProjectileKill(scheduled, deadId, dead, scheduled.Runtime.Now, AreaRng(player),
                            playerKill: state.OwnerContact, skillStats: state.SkillStats, meleeKill: state.Snapshot?.IsMeleeSkill == true,
                            killerId: state.ProxyActor?.Id ?? 0);
                    else
                    {
                        sentRemaining = true;
                        await MonsterKilled(player, deadId, dead, byMinion: false, byHit: true, skillStats: state.SkillStats,
                            meleeKill: state.Snapshot?.IsMeleeSkill == true);
                    }
                }
            }
            if (sentRemaining) await SendRemainingMonsters(player);
        }
    }

    static async Task FinalizeAreaHitAsync(AreaHitExecutionState state)
    {
        var context = state.Context;
        var overlay = state.Overlay;
        var player = state.Player;
        ushort skillId = state.SkillId;
        var gem = state.Gem;

        if (state.Landed > 0 && state.OwnerContact && !state.Spell && overlay.TraumaUse is { Gained: false }
            && overlay.Boneshatter is null && overlay.InfernalBlast is null && overlay.Hammer is null && overlay.RetainedAttack is null)
            using (ProjectileMutation(player, advance: overlay.ScheduledSession is null))
                TryGainTraumaLocked(player, overlay.ScheduledSession, state.AdmittedGem, overlay.TraumaUse, ProjectileWorldTime(player), "Trauma");
        if (state.HolyPath) await PublishFlaskChanges(player);

        string shape = state.Wave
            ? $"in a wave {state.WaveLength:0.#} cells long from ({state.From.X}, {state.From.Y}) toward ({state.WaveDir.X:0.##}, {state.WaveDir.Y:0.##}), "
                + $"half angle {state.WaveHalfAngle:0.#} deg at {GroundSlamWave.CellsPerSecond:0.#} cells/s"
            : state.ShieldUse is { } shieldWave
                ? $"in shield wave {shieldWave.Phase + 1} from ({state.Centre.X}, {state.Centre.Y}), "
                    + $"side radius {shieldWave.Waves.SideRadius}, centre radius {shieldWave.Waves.CentreRadius}"
                : state.Sunder is not null ? "along the Sunder wave"
                : state.Tectonic is not null ? $"along fissures starting at ({state.From.X}, {state.From.Y})"
                : state.Lacerate is { } slash
                    ? $"in Lacerate wave {slash.Phase + 1}, {slash.Waves.Angle} deg, {state.Radius} cells from ({state.Centre.X}, {state.Centre.Y})"
                    : state.Cleave is { }
                        ? $"in Cleave's forward arc of {state.Radius} cells from ({state.Centre.X}, {state.Centre.Y})"
                        : $"within {state.Radius} cells of ({state.Centre.X}, {state.Centre.Y})";
        string contact = state.HoldsItsSwing
            ? $", contact {state.ContactFraction:0.###} of the attack ({(state.ContactClip is null ? "the attack1 fallback" : state.ContactClip)})"
            : "";
        Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {(overlay.Hammer is not null ? "holy hammer" : state.Spell ? "spell" : "attack")} hit {state.Targets.Count} monster(s) {shape}{contact}{state.HandNote} (t={AreaTime(player):0.000})");

        if (state.OwnerContact && state.Discharge is not null
            && SpendDischargedCharges(player, gem.Name, gem.Gem, state.Discharge, state.SkillStat(global::Stat.DischargeChanceNotToConsumeChargesPct), state.Targets.Count)
            && context.Immediate && state.Spell)
            await ShowTriggeredDischarge(player, gem.Gem, state.Discharge, state.Centre, state.Radius);

        if (state.HolyHammers is { } hammers)
            _ = RunHolyHammers(player, skillId, gem, hammers, state.SkillStats, state.From, state.To, state.Radius,
                state.HammerTargets!, state.DamageMore, context.Sequence, context.Repeat, state.CriticalRoll, state.CryExerted == true,
                state.HitAndAilmentMore);

        if (state.OwnerContact && state.EffectId != VaalReapEffect && BloodCharges.Uses(state.SkillStat) && state.Snapshot is { } snap)
        {
            bool changed = player.PlayerLife > 0
                && SettleBloodChargesLocked(player, snap.PlayerStats, state.Deaths.Count, state.Landed - state.Deaths.Count);
            if (changed)
            {
                if (overlay.ScheduledSession is { } scheduled)
                    scheduled.Enqueue(() => SendBloodCharges(player, $"{gem.Name}: {state.Landed} hit, {state.Deaths.Count} killed"));
                else await SendBloodCharges(player, $"{gem.Name}: {state.Landed} hit, {state.Deaths.Count} killed");
            }
        }

        bool nextWave = state.ShieldUse?.TryAdvance() == true || state.Lacerate?.TryAdvance() == true;
        if (nextWave || state.ShieldUse is null && context.StrikeIndex == 0 && state.Strikes > 1)
        {
            double next;
            string? clip = state.ContactClip;
            if (nextWave)
            {
                if (state.Lacerate is not null)
                {
                    state.Lacerate.FortificationGranted = state.FortificationGranted;
                    state.Lacerate.RageGranted = state.RageGranted;
                    next = state.Lacerate.DueAt;
                }
                else
                {
                    state.ShieldUse!.FortificationGranted = state.FortificationGranted;
                    state.ShieldUse.RageGranted = state.RageGranted;
                    next = state.ShieldUse.DueAt;
                }
            }
            else
            {
                (double gap, bool keyframe) = GemAttackStrikeGap(player, clip);
                next = state.ContactAt + gap * (context.StrikeSeconds ?? SupportedAttackSeconds(player, skillId, state.Hand));
                if (!keyframe) clip = null;
            }
            double wait = next - AreaTime(player);
            if (!nextWave || wait > 0) await AreaDelay(player, Math.Max(0, wait));
            await WhilePaused(player);
            if (state.Replaced() || player.Closed || !state.Current()) return;
            if (!nextWave)
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: strike 2 at {next:0.000} "
                    + $"({clip ?? "modelled half-attack gap"})");

            var followup = new SkillCastContext
            {
                Player = player,
                SkillId = skillId,
                Gem = gem,
                From = state.From,
                To = state.To,
                TargetId = state.TargetId,
                Sequence = context.Sequence,
                ActionToken = context.ActionToken,
                CooldownUse = context.CooldownUse,
                Immediate = true,
                ChannelGeneration = context.ChannelGeneration,
                Repeat = context.Repeat,
                RepeatDelay = context.RepeatDelay,
                SwingAt = null,
                StrikeIndex = nextWave ? 0 : 1,
                FirstContactAt = next,
                TriggeredCurrent = context.TriggeredCurrent,
                UseOverlay = new SkillUseModifiers
                {
                    Melee = overlay.Melee,
                    DamageMore = state.DamageMore,
                    HitAndAilmentMore = overlay.HitAndAilmentMore,
                    ExcludeMonster = overlay.ExcludeMonster,
                    CriticalRoll = state.CriticalRoll,
                    RadiusOverride = state.RadiusOverride,
                    Once = null,
                    RadiusMore = state.RadiusMore,
                    Sacrifice = state.Sacrifice,
                    Discharge = state.Discharge,
                    RuthlessUse = state.Ruthless,
                    PriorTargets = state.AlreadyHit,
                    ScaledBlastChaos = overlay.ScaledBlastChaos,
                    SingleStrikeTarget = overlay.SingleStrikeTarget,
                    OnHit = overlay.OnHit,
                    ScheduledSession = overlay.ScheduledSession,
                    CryExerted = state.CryExerted,
                    PrepaidRawExtra = overlay.PrepaidRawExtra,
                    BaseChaos = overlay.BaseChaos,
                    Hammer = overlay.Hammer,
                    BrandedTarget = overlay.BrandedTarget,
                    TargetFilter = overlay.TargetFilter,
                    ExtraStunThresholdReduction = overlay.ExtraStunThresholdReduction,
                    ExtraStunDurationPct = overlay.ExtraStunDurationPct,
                    ExtraKnockbackDistancePct = overlay.ExtraKnockbackDistancePct,
                    RemoveStunAndKnockback = overlay.RemoveStunAndKnockback,
                    OffHandWeapon = overlay.OffHandWeapon,
                    ShieldUse = state.ShieldUse,
                    AdditionalStrikeTargets = overlay.AdditionalStrikeTargets,
                    Lacerate = state.Lacerate,
                    SeismicExerted = state.SeismicExerted,
                    AncestralTargets = state.AncestralTargets,
                    RallyingDamage = state.RallyingDamage,
                    TraumaUse = overlay.TraumaUse,
                    FistArea = overlay.FistArea,
                },
            };
            await ExecuteAreaSkillHitAsync(followup);
        }
    }
}
