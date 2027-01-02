using System.Collections.Frozen;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static readonly FrozenSet<int> OrdinaryRangedSkillTypes = new[] { 0, 2 }.ToFrozenSet();

    // WandProjectile's own rig plays its impact (index 0, 500 ms) with the WandTrailImpact sound and wand_impact particles.
    public static readonly ProjectilePresentation OrdinaryWandPresentation = new()
    {
        ImpactClip = OrdinaryRangedAttack.WandImpactAnimation,
        ImpactLifetime = ProjectileRuntime.Time(OrdinaryRangedAttack.WandImpactSeconds),
    };

    // DefaultArrow's rig has no impact clip (Projectiles.dat gives it stuck and bounce art the client plays only for its own
    // arrows): the stopped arrow object stays in its target or wall for a second, then goes.
    public static readonly ProjectilePresentation OrdinaryArrowPresentation = new()
    {
        StayOnImpact = true,
        ImpactLifetime = ProjectileRuntime.Time(OrdinaryRangedAttack.ArrowStuckSeconds),
    };

    // An ordinary bow or wand shot on the shared runtime. The release waits for the weapon's contact (attack1_bow, or
    // the ACT-selected wand clip for this input's sequence), then freezes damage, chance and multiplier; conditional
    // critical rules read the live owner at impact, and target evasion and impales resolve at contact.
    public static Task ScheduleOrdinaryRanged(Player player,
        (int X, int Y) aim, double attackSeconds, int action, int epoch, string projectileId, ushort sequence,
        SkillCriticalRoll criticalRoll, double? swingAt = null) =>
        ScheduleOrdinaryRanged(player, aim, attackSeconds, action, epoch, projectileId, sequence, criticalRoll,
            swingAt, MasterDistillerBonus.None);

    public static Task ScheduleOrdinaryRanged(Player player,
        (int X, int Y) aim, double attackSeconds, int action, int epoch, string projectileId, ushort sequence,
        SkillCriticalRoll criticalRoll, double? swingAt, MasterDistillerBonus distiller)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        // The attack clock starts with the swing. Only the release is rounded to a lockstep frame,
        // so hit recovery, freeze or death before that frame still cancels the shot.
        bool lockstep = player.Connection.LockstepClient;
        double acceptedAt = swingAt ?? (lockstep ? LockstepFrameStart(player) : AreaTime(player));
        if (projectileId == OrdinaryRangedAttack.Arrow)
        {
            QueueAsenathBowSpell(player, aim);
            QueueMaloneyBowAttack(player, aim);
        }
        var (delay, release) = OrdinaryRangedContact(player, attackSeconds, projectileId, sequence, clientClock: lockstep);
        var pen = projectileId == OrdinaryRangedAttack.Wand
            ? SchedulePoetsPen(player, session, SkillCatalog.FirstSkillId, sequence, action, acceptedAt + attackSeconds, aim) : null;
        int repeats = DefaultRangedAttackRepeats(CharacterPlayerStats(player));
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            int ordinal = repeat;
            double started = acceptedAt + ordinal * attackSeconds;
            double due = lockstep ? LockstepRangedShotAt(player, started, delay) : started + AttackReleaseDelay(delay);
            session.Schedule(ProjectileRuntime.Time(due),
                () => OrdinaryRangedReleaseCurrent(player, action, epoch)
                    && OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) == projectileId
                    && (ordinal == 0 || DefaultRangedAttackRepeats(CharacterPlayerStats(player)) >= ordinal),
                () => CaptureOrdinaryRangedProjectile(player, session, aim, projectileId, sequence, criticalRoll,
                    release, distiller, (uint)(repeats - ordinal), ordinal == 0 ? TakeDefaultBowArrows(player) : 0),
                ordinal == 0 ? pen : null);
        }
        return Task.CompletedTask;
    }

    public static ProjectileUse CaptureOrdinaryRangedProjectile(Player player, ProjectileSession session,
        (int X, int Y) aim, string projectileId, ushort sequence, SkillCriticalRoll criticalRoll, ContactPoint? release) =>
        CaptureOrdinaryRangedProjectile(player, session, aim, projectileId, sequence, criticalRoll, release, MasterDistillerBonus.None);

    public static ProjectileUse CaptureOrdinaryRangedProjectile(Player player, ProjectileSession session,
        (int X, int Y) aim, string projectileId, ushort sequence, SkillCriticalRoll criticalRoll, ContactPoint? release,
        MasterDistillerBonus distiller) =>
        CaptureOrdinaryRangedProjectile(player, session, aim, projectileId, sequence, criticalRoll, release, distiller, 0);

    static ProjectileUse CaptureOrdinaryRangedProjectile(Player player, ProjectileSession session,
        (int X, int Y) aim, string projectileId, ushort sequence, SkillCriticalRoll criticalRoll, ContactPoint? release,
        MasterDistillerBonus distiller, uint repeatsLeft, int additionalArrows = 0)
    {
        // A delayed release reads current combat state once, independently of the input handler's earlier snapshot.
        using var snapshot = new PlayerStatScope(player, fresh: true);
        // The client draws the shot when the record it has carries this projectile's count, as it stands at the
        // release: a record of the other weapon (a swap whose skills have not gone yet) fires nothing there, so
        // the server sends the object.
        bool clientDrawn = player.Connection.ClientDrawnShot == projectileId;
        var character = CharacterPlayerStats(player);
        int celestialCold = CelestialAttackCold(player, SkillCatalog.FirstSkillId);
        if (celestialCold > 0 || distiller.AilmentDotMultiplierPlus != 0)
            character = WithDefaultAttackDamageBonuses(character, 0, 0, celestialCold, distiller.AilmentDotMultiplierPlus);
        int Get(uint key) => key == Stat.BaseChanceToIgnitePct
            ? ActorScale.Saturate((long)character.GetValueOrDefault(key) + character.GetValueOrDefault(Stat.ProjectileIgniteChancePct))
            : character.GetValueOrDefault(key);
        int RawCritical(uint name) => IsCriticalProhibition(name) ? 0 : Get(name);
        int effect = SkillEffectId(player, SkillCatalog.FirstSkillId) is { } id ? SkillsFor(player).EffectRow(id) : -1;
        var weapon = WeaponProfileFor(player, activeSet: true);
        // Two wands alternate: this use's hand (AttackHands) fires its own bolt.
        var hand = DefaultAttackHand(player, sequence);
        var sourceWeapon = HandWeapon(player, hand);
        int handAccuracy = HandAccuracy(player, hand, character);
        int criticalChance = CriticalProhibited(player, attack: true)
            ? AttackBaseCriticalStrike.Chance(!weapon.Unarmed, HandWeaponCritical(player, hand, character),
                player.Pools.CriticalStrikeChancePct + distiller.CriticalChancePct
                    + JewelRound5AttackCriticalChanceBonusPct(character, hand), RawCritical)
            : HandAttackCriticalChance(player, hand, character, 0, extraIncreasedCrit: distiller.CriticalChancePct);
        var ownStats = SkillsFor(player).EffectStats(effect, 1).ToDictionary(s => s.Item1, s => s.Item2);
        if (distiller.Any) AddMasterDistillerStats(ownStats, distiller);
        var shotCharacter = distiller.PhysicalAsChaosPct != 0
            ? WithDefaultAttackDamageBonuses(character, 0, distiller.PhysicalAsChaosPct)
            : character;
        var impale = WeaponImpaleRules(character, Stats, attack: true, ownStats, sourceWeapon);
        int criticalMultiplier = ActorScale.Saturate((long)player.Pools.CriticalStrikeMultiplier
            + JewelRound5HandCriticalMultiplierBonus(shotCharacter, hand));
        var captured = OrdinaryRangedShot.Capture(sourceWeapon, shotCharacter, ownStats, Stats,
            handAccuracy, criticalChance, criticalMultiplier, impale.Base);
        bool wand = projectileId == OrdinaryRangedAttack.Wand;
        ArrowDistanceCritical? distanceCritical = null;
        int arrowDistanceCrit = Get(Stat.ArrowCriticalStrikeChancePlusPctMaxAsDistanceTravelledIncreases);
        if (!wand && arrowDistanceCrit > 0 && Get(Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance) == 0)
        {
            int basis = AttackBaseCriticalStrike.OfMainHand(true, weapon.Critical, RawCritical);
            long increased = player.Pools.CriticalStrikeChancePct
                + JewelRound5AttackCriticalChanceBonusPct(character, AttackHand.Main);
            distanceCritical = CaptureArrowDistanceCritical(player, arrowDistanceCrit, Get(VsBlindedCriticalStat),
                extra => AttackBaseCriticalStrike.ChanceOfBase(basis, increased + extra, RawCritical));
        }
        long additionalBlindedIncreased = PlayerHitDamage.VsBlindedDamageStat is var blindedDamageKey
            ? character.GetValueOrDefault(blindedDamageKey) : 0;
        var blindedCapture = additionalBlindedIncreased == 0 ? null
            : OrdinaryRangedShot.Capture(sourceWeapon, shotCharacter, ownStats, Stats,
                handAccuracy, criticalChance, criticalMultiplier, impale.Base,
                additionalBlindedIncreased);
        if (Get(Stat.KeystoneLightningPurist) != 0)
        {
            captured = captured with { Hit = ApplyRoilingTempest(captured.Hit, Get) };
            if (blindedCapture is not null)
                blindedCapture = blindedCapture with { Hit = ApplyRoilingTempest(blindedCapture.Hit, Get) };
        }
        var raw = SupportedAttackDamage.Raw(sourceWeapon, Get, new(handAccuracy));
        var conversion = SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(shotCharacter, Stats, attack: true), sourceWeapon, Get);
        var ailmentContext = new AilmentPanelStats.Context("main_hand", Spell: false)
        {
            WeaponStats = sourceWeapon.LocalSources,
            CapturePoisonAgainstVines = true,
        };
        var ailmentRows = AilmentPanelStats.Compute(ailmentContext, raw, conversion, Get);
        var blindedRows = blindedCapture is null ? null
            : AilmentPanelStats.Compute(ailmentContext, raw, conversion, Get, additionalBlindedIncreased);
        int damagePerChain = Get(Stat.ProjectileDamagePlusPctPerChain);
        int damagePerPierce = Get(Stat.ProjectileDamagePlusPctPerPiercedEnemy);
        int damagePerRemainingChain = Get(Stat.ProjectileDamagePlusPctPerRemainingChain);
        var distanceDamage = ProjectileDistanceDamage.Capture(Get, !wand);
        int projectileIgnite = character.GetValueOrDefault(Stat.ProjectileIgniteChancePct);
        IReadOnlyDictionary<uint, int> spiderStats = projectileIgnite == 0 ? character
            : new Dictionary<uint, int>(character)
            {
                [Stat.BaseChanceToIgnitePct] = ActorScale.Saturate(
                    (long)character.GetValueOrDefault(Stat.BaseChanceToIgnitePct) + projectileIgnite),
            };
        var shot = new ProjectileOffense(captured.Hit, false, captured.Accuracy, captured.CriticalChance,
            captured.CriticalMultiplier, wand ? "ordinary wand" : "ordinary bow")
        {
            DistanceCritical = distanceCritical,
            WeaponAttack = true,
            CloseArrowHitMorePct = wand ? 0 : Get(Stat.UniqueChinSolCloseRangeBowDamagePlusPctFinal),
            OwnerAttackProjectile = true,
            WeaponClass = sourceWeapon.ItemClass,
            BowKillTrigger = CaptureBowKillTrigger(player, sourceWeapon, character),
            DirectAttackContact = true,
            FreezingBowTrigger = !wand && hand == AttackHand.Main ? CaptureFreezingBowTrigger(player,
                SkillCatalog.FirstSkillId, Get(Stat.MainHandTriggerSocketedSpellOnFreezingHit)) : null,
            TinctureKill = TinctureKillBonusFor(player, character, hand),
            NoExtraCriticalDamage = CriticalHitsDealNoExtraDamage(character, weaponLocal: sourceWeapon.LocalSources),
            TargetCritical = TargetCriticalBonuses.From(character, null),
            DistanceDamage = distanceDamage,
            DamageIncreasePerChain = damagePerChain,
            DamageIncreasePerRemainingChain = damagePerRemainingChain,
            DamageIncreasePerPierce = damagePerPierce,
            Spider = new(raw, conversion, spiderStats, character, true, false, false, true, [], OrdinaryRangedSkillTypes, 1,
                WieldingWand: sourceWeapon.WieldingWand, Volatile: false,
                Local: sourceWeapon.LocalSources,
                Bow: !wand, WeaponIncreased: SupportedAttackDamage.WeaponIncrease(sourceWeapon, Get),
                WeaponTypedIncreases: WeaponTypeDamage.Of(sourceWeapon, Get))
            {
                Armed = WeaponAttributeDamage.Armed(sourceWeapon), OffHand = hand == AttackHand.Off,
                HasTargetConditions = conversion.HasRandomElementGain || damagePerChain != 0 || damagePerPierce != 0
                    || distanceDamage.HasIncrease
                    || HasSpiderDamage(Get) || HasLowLifeDamage(Get) || HasTypedTargetDamage(Get)
                    || HasContactDamage(Get) || HasLocalTargetDamage(sourceWeapon.LocalSources)
                    || Get(Stat.AttackDamagePlusPctVsMaimedEnemies) != 0
                    || TargetStateModifiers.HasAnyHitModifier(Get, sourceWeapon.LocalSources),
                ProjectileAttackHitIncrease = (long)SupportedAttackDamage.HitModifiers(sourceWeapon, Get, handAccuracy)(Stat.ProjectileDamagePlusPct)
                    - Get(Stat.ProjectileDamagePlusPct),
            },
            SkillStats = ProjectileAilmentStats(character, ownStats),
            VsBlindedCriticalChance = AttackCriticalChanceVsBlinded(player, character, release: true, hand: hand, extraBaseCrit: 0, extraIncreasedCrit: distiller.CriticalChancePct),
            VsGroundCriticalChance = AttackCriticalChanceVsGround(player, character, release: true, hand: hand, extraBaseCrit: 0, extraIncreasedCrit: distiller.CriticalChancePct),
            Penetration = captured.Penetration, ResistanceMods = captured.ResistanceMods, ImpaleChance = captured.ImpaleChance,
            ImpaleSettings = captured.ImpaleSettings,
            ImpaleMasteries = new(impale),
            AccuracyProfile = captured.AccuracyProfile,
            Ignite = VoraciousFlame(IgniteWithTargetCondition(ailmentRows, ailmentContext, raw, conversion, Get, Get, 0, player: player), Get),
            Poison = PoisonSettingsFrom(ailmentRows, "main_hand", Get, sourceWeapon.LocalSources,
                projectileAttack: true, player: player),
            Bleed = BleedSettings(ailmentRows, "main_hand", Get, sourceWeapon.LocalSources, melee: false, bow: !wand,
                projectileAttack: true, player: player),
            VsBlinded = blindedCapture is null || blindedRows is null ? null : new(blindedCapture.Hit, null,
                VoraciousFlame(IgniteWithTargetCondition(blindedRows, ailmentContext, raw, conversion, Get, Get, additionalBlindedIncreased, player: player), Get),
                BleedSettings(blindedRows, "main_hand", Get, sourceWeapon.LocalSources, melee: false, bow: !wand,
                    projectileAttack: true, player: player),
                PoisonSettingsFrom(blindedRows, "main_hand", Get, sourceWeapon.LocalSources,
                    projectileAttack: true, player: player)),
            MaimChance = ActorScale.Saturate((long)Get(Stat.ProjectileAttacksChanceToMaimOnHitPctIfYouHaveBeastMinion)
                + (Get(Stat.KeystoneBarbedTips) != 0 ? 100 : 0)),
            CriticalRoll = criticalRoll, Leech = captured.Leech, WeaponLocal = sourceWeapon.LocalSources,
            OffHandWeapon = hand == AttackHand.Off,
            AccuracyMoreUnique = player.Pools.AccuracyMoreVsUniquePct, AccuracyMoreClose = player.Pools.AccuracyMoreInCloseRangePct,
            LocalStunThresholdReduction = sourceWeapon.LocalSources?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0,
            AlwaysHits = AttackAccuracyProfile.AlwaysHits(Get, null, sourceWeapon.LocalSources), FarShot = Get(Stat.PlayerFarShot) != 0,
            PointBlank = Get(Stat.KeystonePointBlank) != 0,
            FarArrowHitMorePct = wand ? 0 : Get(Stat.UniqueFoulbornChinSolNotCloseRangeBowDamagePlusPctFinal),
            ReturnMultiplier = ProjectileReturn.DamageMore(Get), Blind = BlindHitInput.Capture(character, weaponLocal: sourceWeapon.LocalSources),
            // The object flies at the height the clip releases it (the bow's nock, the wand's tip).
            Presentation = WithArrowTerrainAttachment(
                (wand ? OrdinaryWandPresentation : OrdinaryArrowPresentation) with { LaunchHeight = release?.HeightSteps },
                player, projectileId, Get),
            // The target's blood and particles on contact, matched to this shot's action (0x1af, kind 3).
            HitPacket = true, ActionSequence = sequence, ClientPredicted = clientDrawn,
            FiresWandProjectiles = wand && Get(Stat.ProjectilesAreNotFired) == 0
        };
        var origin = ProjectileSession.Vector(player.Walk.Position(session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond));
        var target = ProjectileSession.Vector(aim);
        // 3.29.3c client spawn forward offset (0x141ba7840 -> 0x141ba7c30): 30 world units (~2.76 cells) for ordinary
        // bows/wands (projectile_uses_contact_position is 0 on PlayerMelee), clamped so a close aim is not behind origin.
        double ahead = NativeProjectileForwardCells(Get, release);
        if (ahead > 0)
            origin += (target - origin).Unit * Math.Min(ahead, (target - origin).Length / 2);
        var local = sourceWeapon.LocalSources;
        var profile = OrdinaryRangedProfile(player, projectileId, weapon.Bow, key => key switch
        {
            Stat.AttacksNumberOfAdditionalProjectiles => ActorScale.Saturate((long)Get(key) + OffHandProjectiles(hand, local)),
            Stat.NumberOfAdditionalArrows => ActorScale.Saturate((long)Get(key) + additionalArrows),
            Stat.NumberOfAdditionalChainsForProjectiles when hand == AttackHand.Main =>
                ActorScale.Saturate((long)Get(key) + (local?.GetValueOrDefault(Stat.AttacksNumOfAdditionalChainsWhenInMainHand) ?? 0)),
            _ => Get(key)
        });
        profile = clientDrawn ? ClientDrawnProfile(player, profile, Get, sequence, target - origin, repeatsLeft)
            : NativeVolley(profile, Get, sequence, target - origin, player.Id, repeatsLeft);
        SpendProjectileSteelShards(player, session, skillCost: 0,
            Get(Stat.SteelAmmoConsumedPerUseWithAttacksThatFireProjectiles),
            Get(Stat.SkillsFireXAdditionalProjectilesFor4SecondsAfterConsuming8SteelAmmo));
        return new(profile, new(player.Id, session.Player.ProjectileEpoch), new(player.Id, session.Player.ProjectileEpoch), 1,
            origin, target)
        {
            Payload = shot, ReturnAnchor = new(player.Id, session.Player.ProjectileEpoch),
            EnemyContactsFrom = Get(Stat.CloseRangeEnemiesAvoidYourProjectiles) != 0 ? TargetAccuracy.CloseRangeCells : 0,
            TargetPierce = Get(Stat.AlwaysPierceBurningEnemies) != 0
                ? key => player.Area.Monsters.TryGetValue(key.Id, out var monster)
                    && monster is { Hostile: true, Dead: false, Life: > 0 }
                    && BurningTarget(player, monster, session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond)
                : null,
        };
    }

    static int TakeDefaultBowArrows(Player player) =>
        WeaponProfileFor(player, activeSet: true).Bow
            ? ChargesOf(player).TakeBowArrows() + TakeMinionArrows(player, MinionArrows(player, CharacterPlayerStats(player))) : 0;

    // The ordinary shot's flight as the server simulates it, and with it the count the client's record carries.
    static ProjectileProfile OrdinaryRangedProfile(Player player, string projectileId, bool bow, Func<uint, int> get)
    {
        var ranged = SkillsFor(player).Projectile(projectileId);
        double speed = ProjectileSpeed.CellsPerSecond(ranged?.Speed ?? 3260, get, _ => 0,
            Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED"), firesArrows: bow);
        int Get(uint key) => key switch
        {
            Stat.SkillCanFireArrows when bow => 1,
            Stat.SkillCanFireWandProjectiles when projectileId == OrdinaryRangedAttack.Wand => 1,
            _ => get(key),
        };
        var profile = GatewayProjectileDefaults.Resolve(ranged?.Id ?? projectileId, Get, speed, attack: true, arrows: bow);
        return projectileId == OrdinaryRangedAttack.Wand
            ? profile with { ContactCells = SkillsFor(player).ProjectileContactCells(projectileId) }
            : profile;
    }

    /// <summary>
    /// The default attack's record stats that let a lockstep client draw its own wand bolt or arrow: its release
    /// (<c>0x141ba7c30</c>) fires nothing without a count, which <c>0x141ba8b00</c> reads from
    /// virtual_total_number_of_arrows for a bow with skill_can_fire_arrows and from virtual_total_number_of_projectiles
    /// otherwise, and the flight resource (<c>0x141acc8d0</c>) is the bow's arrow or WandProjectile. The count is the one
    /// the server simulates; a bow's record also carries the arrow totals, as GGG's bow records do. Empty for melee and on
    /// a predictive client (its release is not traced: a predictive Burning Arrow with a count drew no arrow, 2026-10-31).
    /// </summary>
    public static IReadOnlyList<(uint, int)> OrdinaryRangedCountStats(Player player, IReadOnlyDictionary<uint, int> character)
    {
        var weapon = WeaponProfileFor(player, activeSet: true);
        if (!player.Connection.LockstepClient || OrdinaryRangedAttack.ProjectileId(weapon) is not { } projectileId) return [];
        int bowArrows = weapon.Bow ? NextBowArrows(player, character) : 0;
        int Get(uint key) => ActorScale.Saturate((long)character.GetValueOrDefault(key)
            + (key == Stat.NumberOfAdditionalArrows ? bowArrows : 0));
        // A single default attack record cannot express alternating wand counts. Send the actual
        // projectile objects for these volleys, as for a predictive client.
        if (weapon.DualWield && OffHandProjectiles(AttackHand.Off, EquippedOffhandWeaponFor(player)?.LocalSources) != 0)
            return [];
        int n = OrdinaryRangedProfile(player, projectileId, weapon.Bow, Get).Count;
        return weapon.Bow
            ? [(Stat.TotalNumberOfProjectilesToFire, n), (Stat.VirtualTotalNumberOfProjectiles, n),
                (Stat.TotalNumberOfArrowsToFire, n), (Stat.VirtualTotalNumberOfArrows, n)]
            : [(Stat.TotalNumberOfProjectilesToFire, n), (Stat.VirtualTotalNumberOfProjectiles, n)];
    }

    // The default attack's record, with the ordinary shot's count on a lockstep client (OrdinaryRangedCountStats), which
    // then draws those shots itself: a release of that projectile creates no object from here on (ClientPredicted). The
    // record is built in the send gate that writes it (SendSkills, the charge and buff updates), so ClientDrawnShot is
    // the record the client has by the frame of a release, which reads it then.
    static readonly SkillStatOverlay DefaultExcludedOverlay = new(
        new Dictionary<uint, int>(0),
        [],
        new HashSet<uint> { Stat.PhysicalDamageReductionRating, Stat.PhysicalDamageReductionRatingPlusPct });

    public static IReadOnlyList<GrantedSkill> PlayerDefaultSkills(Player player, IReadOnlyList<(uint, int)> stats,
        IReadOnlyDictionary<uint, int> character) =>
        PlayerDefaultSkills(player, stats, character, baseSnapshot: null);

    internal static IReadOnlyList<GrantedSkill> PlayerDefaultSkills(Player player, IReadOnlyList<(uint, int)> stats,
        IReadOnlyDictionary<uint, int> character, SkillBaseStats? baseSnapshot)
    {
        var counts = OrdinaryRangedCountStats(player, character);
        Dictionary<uint, int>? overrides = counts.Count == 0 ? null : counts.ToDictionary(s => s.Item1, s => s.Item2);
        if (OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) is not null
            && DefaultRangedAttackRepeats(character) is int defaultRepeats and > 0)
            (overrides ??= [])[Stat.AttackRepeatCount] = defaultRepeats;
        if (StrikesPreviousLocation(character)
            && SkillEffectId(player, SkillCatalog.FirstSkillId) is { } attack
            && SkillsFor(player).IsStrike(SkillsFor(player).EffectRow(attack)))
            (overrides ??= [])[Stat.MeleeStrikeSkillNumberOfPreviousLocationsToStrike] = 1;
        if (character.GetValueOrDefault(Stat.ModifiersToClawAttackSpeedAlsoAffectUnarmedMeleeAttackSpeed) != 0
            || character.GetValueOrDefault(Stat.UniqueBodyArmourUnarmedMeleeAttackSpeedPlusPctFinal) != 0
            || character.GetValueOrDefault(Stat.HollowPalmTechniqueMeleeSkillAttackSpeedPlusPctFinalFromKeystone) != 0
            || character.GetValueOrDefault(Stat.SuppressingFireDebuffNonMeleeAttackSpeedPlusPctFinal) != 0
            || character.GetValueOrDefault(Stat.AttacksYouUseYourselfAttackSpeedPlusPctFinalFromLioneyeGlare) != 0
            || character.GetValueOrDefault(Stat.EchoingShrineAttackSpeedPlusPctFinal) != 0
            || character.GetValueOrDefault(Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal) != 0)
        {
            var weapon = WeaponFor(player);
            int speed = weapon.IncreasedAttackSpeed(character);
            foreach (var (key, value) in stats)
                if (key == Stat.MainHandAttackSpeedPlusPct) speed = value;
            int defaultSpeed = DefaultMainHandAttackSpeed(player.Pools, weapon, character, speed);
            if (defaultSpeed != speed)
            {
                // This projection is for the default attack record. Gem skills start with the shared character speed
                // and apply their own melee and weapon conditions.
                var weaponStats = WeaponStats(player, weapon, character, defaultMainHandSpeed: defaultSpeed);
                foreach (var (key, value) in weaponStats)
                    if (key is Stat.MainHandAttackSpeedPlusPct or Stat.OffHandAttackSpeedPlusPct
                        or Stat.HundredTimesAttacksPerSecond or Stat.HundredTimesDamagePerSecond)
                        (overrides ??= [])[key] = value;
            }
        }
        IReadOnlyList<(uint, int)> defaultStats;
        if (overrides is null && baseSnapshot is not null)
        {
            defaultStats = new OverlaySkillStats(baseSnapshot, DefaultExcludedOverlay);
        }
        else if (overrides is null)
        {
            var list = new List<(uint, int)>(stats.Count);
            for (int i = 0; i < stats.Count; i++)
            {
                var pair = stats[i];
                if (pair.Item1 is not (Stat.PhysicalDamageReductionRating or Stat.PhysicalDamageReductionRatingPlusPct))
                    list.Add(pair);
            }
            defaultStats = list;
        }
        else
        {
            var list = new List<(uint, int)>(stats.Count + overrides.Count);
            for (int i = 0; i < stats.Count; i++)
            {
                var pair = stats[i];
                if (pair.Item1 is not (Stat.PhysicalDamageReductionRating or Stat.PhysicalDamageReductionRatingPlusPct)
                    && !overrides.ContainsKey(pair.Item1))
                    list.Add(pair);
            }
            foreach (var (k, v) in overrides) list.Add((k, v));
            defaultStats = list;
        }
        var skills = SkillsFor(player).PlayerDefaults(defaultStats);
        player.Connection.DefaultAttackRecordLockstep = player.Connection.LockstepClient;
        player.Connection.ClientDrawnShot = counts.Count > 0 && skills.Count > 0
            ? OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) : null;
        return skills;
    }

    // The player's record goes out before the client has shown it runs lockstep (a lag byte or a request), so it has no
    // count; it goes again once it has, if a wand or bow is in hand. Beside the frames, which must not wait for it.
    public static void SendLockstepDefaultAttack(Player player)
    {
        if (!player.Connection.LockstepClient || player.Connection.DefaultAttackRecordLockstep || !player.Connection.PlayerSent) return;
        player.Connection.DefaultAttackRecordLockstep = true;
        if (OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) is null) return;
        _ = AreaFrames.Start(async () =>
        {
            try { await SendSkills(player); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        });
    }

    // A queued swing can start partway through a frame. Count that fraction with the contact delay
    // before rounding, or a Move on the release tick can cancel a shot the client has already fired.
    // The swing can belong to an earlier frame (a walk-up) or a later one (a repeat).
    static double LockstepRangedShotAt(Player player, double started, double delay)
    {
        double frame = FrameMs / 1000d;
        double origin = player.Connection.LockstepFrame?.Start ?? started;
        double start = origin + Math.Floor((started - origin) / frame + 1e-6) * frame;
        return LockstepShotAt(start, started - start + delay);
    }

    // The start of the lockstep frame now being sent, which a player action echoed now begins in.
    static double LockstepFrameStart(Player player)
    {
        return player.Connection.LockstepFrame?.Start ?? AreaTime(player);
    }

    /// <summary>
    /// When a lockstep client's own shot leaves: on the frame tick in which its clip clock passes the release, the
    /// first whole number of frames (at least one) after the start of the frame its action began in. Live 2026-11-05,
    /// from the order's frame start: the wand's 0.367 s release on frame 12 (38 of 39), the bow's 0.268 s on frame 9
    /// (36 of 37), each within about 4 ms of the tick.
    /// </summary>
    public static double LockstepShotAt(double frameStart, double delay)
    {
        double frame = FrameMs / 1000d;
        return frameStart + Math.Max(1, Math.Ceiling(delay / frame - 1e-6)) * frame;
    }
}
