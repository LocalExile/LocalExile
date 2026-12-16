using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public enum TriggerSourceFamily
    {
        Spell,
        Automation,
        Autoexertion,
        ManaforgedAttack,
        MaloneyAttack,
        SnipeAttack,
        WarcryItem,
        Hextouch,
        MarkOnHit,
        ItemGrant,
    }

    [Flags]
    internal enum TriggerPayloadSources
    {
        None = 0,
        Spell = 1 << 0,
        Automation = 1 << 1,
        Autoexertion = 1 << 2,
        Manaforged = 1 << 3,
        Maloney = 1 << 4,
        Snipe = 1 << 5,
        BowAttack = Manaforged | Maloney | Snipe,
        WarcryItem = 1 << 6,
        Hextouch = 1 << 7,
        MarkOnHit = 1 << 8,
        ItemGrant = 1 << 9,
        // Item grants can release any route a Triggerable spell uses (item trigger supports) plus worn/implicit grants.
        SpellOrItem = Spell | ItemGrant,
        All = SpellOrItem | Automation | Autoexertion | BowAttack | WarcryItem | Hextouch | MarkOnHit,
    }

    internal enum TriggerPayloadKind
    {
        None,
        JunBloodRageGrant,
        ConsecrateGrant,
        WintryBlast,
        Frostblink,
        FlameDash,
        Ambush,
        LightningWarp,
        Bodyswap,
        BodyswapSacrifice,
        CrucibleCloneArrow,
        CrucibleStanceSwap,
        CrucibleBoneCorpses,
        ArrowRain,
        ZoneSpell,
        SelfBuff,
        RighteousFire,
        Pact,
        Guard,
        MineDetonation,
        BrandRecall,
        Warcry,
        Banner,
        Bladefall,
        Brand,
        ChaosDebuff,
        Curse,
        Summon,
        MinionUtility,
        Portal,
        TimedArea,
        PlacedArc,
        StormCall,
        FallingStorm,
        Projectile,
        SpatialSpell,
        DarkBargain,
        Affliction,
        HitSpell,
        Registered,
    }

    internal readonly record struct TriggerPayloadLookup(Player Player, ushort SkillId, SupportedGem Gem, string? Effect);

    internal sealed class TriggerPayloadContext
    {
        public required Player Player;
        public required ProjectileSession Session;
        public required ushort SkillId;
        public required (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Skill;
        public required SupportedGem Gem;
        public required (int X, int Y) Aim;
        public required Func<bool> Current;
        public required TriggerSourceFamily Family;
        public (int X, int Y)? BrandOrigin;
        public SpawnedMonster? BrandedTarget;
        public uint PreferredTarget;
        public bool AllowDead;
        public bool TriggerbotsMayReplaceOrigin;
        public TriggerPayloadOptions Options = DefaultTriggerPayloadOptions;
        public CombatSourceContext Source;
        public Action? Prepared;

        public void Release()
        {
            using var attribution = new CombatSourceScope(Source);
            var cast = CastLifecycle.Begin(Player, Source, Aim, PreferredTarget, 0);
            var previous = schedulingCast;
            schedulingCast = cast;
            try
            {
                // Some routes also notify their caller when the trigger is no longer valid.
                bool current = cast is null || Current();
                Prepared!();
                if (cast is { Deferred: false }) cast.Finish(current);
            }
            catch (OperationCanceledException)
            {
                cast?.CancelUnscheduled("cancelled");
                throw;
            }
            finally
            {
                schedulingCast = previous;
                cast?.CancelUnscheduled();
            }
        }

        // Capture this release, not a mutable context field. The output queue can run after another use
        // or be discarded on teardown, so the session tracks the cast until delivery or invalidation.
        public void Enqueue(Func<Task> deliver) => Enqueue(async () =>
        {
            await deliver();
            return true;
        });

        public void Enqueue(Func<Task<bool>> deliver)
        {
            var cast = Session.DeferCast(schedulingCast);
            var source = Source;
            Session.Enqueue(async () =>
            {
                try
                {
                    if (!Session.Active || !Current()) { Session.SettleCast(cast, false); return; }
                    Task<bool> delivery;
                    using (new CombatSourceScope(source)) delivery = deliver();
                    Session.SettleCast(cast, await delivery);
                }
                catch (Exception ex)
                {
                    Session.SettleCast(cast, false, ex is OperationCanceledException ? "cancelled" : "error");
                    throw;
                }
            });
        }

        public Task<bool> ReleaseUtility()
        {
            using var attribution = new CombatSourceScope(Source);
            return TryReleaseTriggeredNonProjectile(Player, Session, SkillId, Aim, Current, PreferredTarget, AllowDead);
        }
    }

    public sealed class TriggeredActionToken
    {
        public ushort Sequence;
        public bool HasAction;
        public void Bind(ushort sequence) { Sequence = sequence; HasAction = true; }
    }

    public sealed record TriggerPayloadOptions
    {
        public static readonly TriggerPayloadOptions Default = new();
        public TriggeredActionToken? ActionToken { get; init; }
        public Func<SkillCriticalRoll>? CriticalRollFactory { get; init; }
        public Action<bool>? ReleaseCompleted { get; init; }
        public SpawnedMonster? CurseTarget { get; init; }
        public bool CurseFromPlacement { get; init; }
        public (int X, int Y)? CurseCascadeFrom { get; init; }
        public double? At { get; init; }
        public bool WrapTriggerbots { get; init; } = true;
        public Func<ProjectileOffense, ProjectileOffense>? OffenseTransform { get; init; }
        public bool ClientDrawnVolley { get; init; } = true;
        public bool UseSacrifice { get; init; } = true;
        public bool ImmediateProjectileRelease { get; init; }
        public double ArrowRainPodDamageFactor { get; init; } = 1;
        public Action<int>? FrostblinkRecovery { get; init; }
        public bool UnnerveOnHit { get; init; }
    }

    static readonly TriggerPayloadOptions DefaultTriggerPayloadOptions = TriggerPayloadOptions.Default;

    internal sealed record TriggerPayloadRoute(
        string Name,
        TriggerPayloadKind Kind,
        TriggerPayloadSources Sources,
        Func<TriggerPayloadLookup, bool> Matches,
        Func<TriggerPayloadContext, Action?>? Prepare = null,
        Func<TriggerPayloadLookup, string?>? Excluded = null,
        bool WrapTriggerbots = true);

    internal sealed record TriggerPayloadResolution(TriggerPayloadRoute? Route, TriggerPayloadKind Kind, string? Reason)
    {
        public bool Available => Route is not null;
    }

    // One capability registry for every trigger source. A route declares the release family and the source
    // families that may use it; no driver keeps a payload-availability list. Data/code exclusions before route match:
    //  - Spell (trigger supports): only Spell, Triggerable (ActiveSkillType 31) without DisallowTriggerSupports (122),
    //    not Retaliation/Channel/trap-or-mine PlacedKind, exactly one support adding Triggered (36), no reservation
    //    (SupportedReservation), no Vaal (type Vaal / VaalBudget), no SummonsTotem (Searing Bond / of Detonation),
    //    and no unrouted InbuiltTrigger/Triggered effect row (e.g. Combust);
    //  - Automation/Autoexertion: support + one Triggered support, cooldown, not placed/totem, no Vaal/Retaliation;
    //    Automation = instant non-attack Spell only (self-buffs, RF, guards, mine detonation, Brand Recall, Frostblink,
    //    banners, Bladefall of Trarthus, Minion Utility); Autoexertion = warcries only;
    //  - bow attacks (Manaforged Arrows, Maloney's Mechanism, Snipe): their support/stat gates, attack/ranged,
    //    non-channelled, not placed/totem, no Vaal, and only ArrowRain/projectile/summon-or-clone routes
    //    (no melee attack executor; unrouted attacks return an explicit reason);
    //  - WarcryItem (Eternal Apple): UniqueSocketedWarcryTriggered + exactly one Triggered support + warcry;
    //  - Hextouch/MarkOnHit: linked curse/mark support stats; Hextouch = non-mark curses, MarkOnHit = marks only;
    //  - ItemGrant (worn/implicit item triggers and item-support triggers): one Triggered support must satisfy the
    //    Spell rules for spells or the item-trigger checks for attacks; without one, the effect must be a worn/implicit
    //    grant whose client row is Triggerable or InbuiltTrigger/Triggered, not placed/totem/Vaal/Retaliation/Channel/
    //    reservation. A Trigger/ItemGrant matrix representative must carry its trigger support/stat or WornGrant.
    // Route coverage: every Spell route is also tagged SpellOrItem because an item trigger support can release any
    // Triggerable spell route; non-spell families use only their tagged routes (Automation/Autoexertion/WarcryItem,
    // bow routes, Hextouch/MarkOnHit curse). Worn triggers use the explicit ItemGrant-tagged payload route.
    // Unmatched effects return an explicit no-executor reason (totem type, inbuilt trigger row, bow attack, or effect).
    static readonly TriggerPayloadRoute[] TriggerPayloadRoutes =
    [
        new("registered", TriggerPayloadKind.Registered, TriggerPayloadSources.All,
            l => SkillExecutionRegistry.Find(l.Player, l.Effect) is not null,
            c =>
            {
                if (SkillExecutionRegistry.Find(c.Player, SkillsFor(c.Player).EffectId(c.Gem.Effect)) is not { Id: var registration }) return null;
                return () =>
                {
                    bool ran = c.Current() && RunModSkill(new(c.Player, c.SkillId, c.Gem,
                        c.BrandOrigin ?? c.Player.Walk.Position(AreaTime(c.Player)), c.Aim, c.PreferredTarget,
                        c.Options.ActionToken?.Sequence ?? 0, SkillDelivery.Trigger, c.Player.Id), registration);
                    if (!ran) schedulingCast?.Finish(false, "aborted");
                    c.Options.ReleaseCompleted?.Invoke(ran);
                };
            }),
        new("jun-blood-rage", TriggerPayloadKind.JunBloodRageGrant, TriggerPayloadSources.SpellOrItem,
            l => l.Gem.WornGrant is { EffectId: JunBloodRageEffect },
            PrepareJunBloodRageRoute,
            Excluded: l => l.Gem.Supports.Any(s => s.Effect.Added.Any(t => t is 25 or 32 or 35 or 36))
                ? "item-granted Blood Rage cannot be linked with these supports" : null,
            WrapTriggerbots: false),
        new("wintry-blast", TriggerPayloadKind.WintryBlast, TriggerPayloadSources.SpellOrItem,
            l => l.Effect == "FrostblinkAltX", PrepareWintryBlastRoute, WrapTriggerbots: false),
        new("frostblink", TriggerPayloadKind.Frostblink, TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => IsFrostblinkEffect(l.Effect), PrepareFrostblinkRoute, WrapTriggerbots: false),
        new("flame-dash", TriggerPayloadKind.FlameDash, TriggerPayloadSources.SpellOrItem,
            l => IsFlameDashEffect(l.Effect), PrepareFlameDashRoute, WrapTriggerbots: false),
        new("ambush", TriggerPayloadKind.Ambush, TriggerPayloadSources.SpellOrItem,
            l => l.Effect == AmbushEffect, PrepareAmbushRoute, WrapTriggerbots: false),
        new("lightning-warp", TriggerPayloadKind.LightningWarp, TriggerPayloadSources.SpellOrItem,
            l => IsRegularLightningWarp(l.Effect), PrepareLightningWarpRoute, WrapTriggerbots: false),
        new("bodyswap", TriggerPayloadKind.Bodyswap, TriggerPayloadSources.SpellOrItem,
            l => l.Effect is CorpseBodyswapEffect or BodyswapTriggeredEffect, PrepareBodyswapRoute, WrapTriggerbots: false),
        new("bodyswap-sacrifice", TriggerPayloadKind.BodyswapSacrifice, TriggerPayloadSources.SpellOrItem,
            l => l.Effect == BodyswapSacrificeEffect, PrepareBodyswapSacrificeRoute, WrapTriggerbots: false),
        new("crucible-clone-arrow", TriggerPayloadKind.CrucibleCloneArrow,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Manaforged | TriggerPayloadSources.Maloney,
            l => l.Effect is MirrorArrowTriggeredEffect or BlinkArrowTriggeredEffect, PrepareCrucibleCloneArrowRoute,
            WrapTriggerbots: false),
        new("crucible-stance-swap", TriggerPayloadKind.CrucibleStanceSwap, TriggerPayloadSources.SpellOrItem,
            l => l.Effect == BloodSandTriggeredEffect, PrepareCrucibleStanceSwapRoute, WrapTriggerbots: false),
        new("crucible-bone-corpses", TriggerPayloadKind.CrucibleBoneCorpses, TriggerPayloadSources.SpellOrItem,
            l => l.Effect == BoneCorpsesTriggeredEffect, PrepareCrucibleBoneCorpsesRoute),
        new("arrow-rain", TriggerPayloadKind.ArrowRain, TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.BowAttack,
            l => TriggeredArrowRain(l.Effect), PrepareArrowRainRoute, WrapTriggerbots: false),
        new("zone-spell", TriggerPayloadKind.ZoneSpell, TriggerPayloadSources.SpellOrItem,
            l => l.Effect is FrostShieldEffect or SigilOfPowerEffect or PetrificationStatueEffect && l.Gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0,
            PrepareZoneSpellRoute, WrapTriggerbots: false),
        new("self-buff", TriggerPayloadKind.SelfBuff, TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => IsTriggerSelfBuffEffect(l.Effect), PrepareSelfBuffRoute, WrapTriggerbots: false),
        new("righteous-fire", TriggerPayloadKind.RighteousFire, TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => IsRighteousFireEffect(l.Effect), PrepareRighteousFireRoute, WrapTriggerbots: false),
        new("pact", TriggerPayloadKind.Pact, TriggerPayloadSources.SpellOrItem,
            l => IsPactSkill(l.Player, l.Gem.Effect), PreparePactRoute, WrapTriggerbots: false),
        new("guard", TriggerPayloadKind.Guard, TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => TriggerGuardSpell(l.Player, l.Gem), PrepareGuardRoute, WrapTriggerbots: false),
        new("mine-detonation", TriggerPayloadKind.MineDetonation,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => IsMineDetonation(l.Effect), PrepareMineDetonationRoute, WrapTriggerbots: false),
        new("brand-recall", TriggerPayloadKind.BrandRecall,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => IsBrandRecall(l.Player, l.Gem.Effect), PrepareBrandRecallRoute),
        new("warcry", TriggerPayloadKind.Warcry, TriggerPayloadSources.Autoexertion | TriggerPayloadSources.WarcryItem,
            l => SkillsFor(l.Player).IsWarcry(l.Gem.Effect), PrepareWarcryRoute, WrapTriggerbots: false),
        new("banner", TriggerPayloadKind.Banner, TriggerPayloadSources.Automation,
            l => BannerAuraRow(l.Effect) != 0, PrepareBannerRoute, WrapTriggerbots: false),
        new("bladefall-trarthus", TriggerPayloadKind.Bladefall, TriggerPayloadSources.Automation,
            l => IsBladefallTrarthus(l.Gem.Effect), PrepareBladefallRoute, WrapTriggerbots: false),
        new("brand", TriggerPayloadKind.Brand, TriggerPayloadSources.SpellOrItem,
            l => TriggerBrandSpell(l.Player, l.Gem.Effect), PrepareBrandRoute),
        new("chaos-debuff", TriggerPayloadKind.ChaosDebuff, TriggerPayloadSources.SpellOrItem,
            l => TriggerChaosDebuff(l.Effect), PrepareChaosDebuffRoute),
        new("curse", TriggerPayloadKind.Curse,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Hextouch | TriggerPayloadSources.MarkOnHit,
            l => CurseCatalog.All.ContainsKey(l.Effect ?? ""), PrepareCurseRoute),
        new("summon", TriggerPayloadKind.Summon,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Manaforged | TriggerPayloadSources.Maloney,
            l => TriggerSummonSpell(l.Player, l.Gem), PrepareSummonRoute),
        new("minion-utility", TriggerPayloadKind.MinionUtility,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.Automation,
            l => MinionUtility(l.Effect), PrepareMinionUtilityRoute),
        new("portal", TriggerPayloadKind.Portal, TriggerPayloadSources.SpellOrItem,
            l => l.Effect == "Portal", PreparePortalRoute),
        new("consecrate-grant", TriggerPayloadKind.ConsecrateGrant, TriggerPayloadSources.SpellOrItem,
            l => l.Gem.WornGrant is { } grant && IsConsecrateGrant(grant), PrepareConsecrateRoute),
        new("timed-area", TriggerPayloadKind.TimedArea, TriggerPayloadSources.SpellOrItem,
            l => TimedAreaSpellEffect(l.Effect) && l.Effect is not ("VaalDetonateDead" or VaalBladeVortexEffect),
            PrepareTimedAreaRoute),
        new("placed-arc", TriggerPayloadKind.PlacedArc, TriggerPayloadSources.SpellOrItem,
            l => PlacedArcPayload(l.Effect), PreparePlacedArcRoute),
        new("storm-call", TriggerPayloadKind.StormCall, TriggerPayloadSources.SpellOrItem,
            l => IsStormCall(l.Effect) && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareStormCallRoute),
        new("falling-storm", TriggerPayloadKind.FallingStorm, TriggerPayloadSources.SpellOrItem,
            l => IsFallingStorm(l.Player, l.Gem.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareFallingStormRoute),
        new("projectile", TriggerPayloadKind.Projectile,
            TriggerPayloadSources.SpellOrItem | TriggerPayloadSources.BowAttack,
            l => UsesProjectileRuntime(l.Player, l.Gem.Effect) && ResolveProjectileDefinition(l.Player, l.Gem.Effect) is not null
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareProjectileRoute),
        new("spatial-spell", TriggerPayloadKind.SpatialSpell, TriggerPayloadSources.SpellOrItem,
            l => SpatialSpellEffect(l.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareSpatialRoute),
        new("dark-bargain", TriggerPayloadKind.DarkBargain, TriggerPayloadSources.SpellOrItem,
            l => IsDarkBargain(l.Player, l.Gem.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareDarkBargainRoute),
        new("affliction", TriggerPayloadKind.Affliction, TriggerPayloadSources.SpellOrItem,
            l => IsAfflictionEffect(l.Effect), PrepareAfflictionRoute, WrapTriggerbots: false),
        new("blood-spell", TriggerPayloadKind.HitSpell, TriggerPayloadSources.SpellOrItem,
            l => IsBloodSpell(l.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareHitSpellRoute),
        new("hit-spell", TriggerPayloadKind.HitSpell, TriggerPayloadSources.SpellOrItem,
            l => TriggerAreaSpell(l.Player, l.Gem)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareHitSpellRoute),
    ];

    internal static bool IsTriggerSelfBuffEffect(string? effect) => effect is "PhaseRun" or "PhaseRunRoyale" or "BloodRage"
        or WitheringStepEffect or BerserkEffect or CorruptingFeverEffect or PlagueBearerEffect;

    internal static bool IsFrostblinkEffect(string? effect) =>
        effect is "Frostblink" or "FrostblinkHardMode" or "FrostblinkAltY" or "FrostblinkRoyale";

    // Explicit area-hit spell allowlist: the trigger area executor (AreaSkillHit / AreaHitPipeline) can only be used
    // by these payload families; every other area spell needs a dedicated route instead of a generic hit fallback.
    internal static bool TriggerAreaSpell(Player player, SupportedGem gem)
    {
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        return effect is "IceNova" or "IceNovaAltX" or "IceNovaAltY" or IceNovaTriggeredEffect or "BladeBlastAltY"
            || ConsumesConduitShock(effect) || IsBloodSpell(effect) || IsHexblastEffect(effect) || IsDischarge(effect)
            || IsAbsolutionHitSpell(player, gem.Effect) || IsColdSnap(effect);
    }

    // Travel payloads are refused for trigger supports unless the registry has a dedicated travel release recipe.
    static bool TriggerTravelPayloadAllowed(string? effect) =>
        IsRegularLightningWarp(effect) || IsFrostblinkEffect(effect) || effect == "FrostblinkAltX"
        || IsFlameDashEffect(effect) || effect == AmbushEffect
        || effect is CorpseBodyswapEffect or BodyswapTriggeredEffect or BodyswapSacrificeEffect
        || effect is BlinkArrowTriggeredEffect or MirrorArrowTriggeredEffect
        || SummonData?.Find(effect) is { Family: "Clone" }
        || effect is "PhaseRun" or "PhaseRunRoyale" or WitheringStepEffect;

    static TriggerPayloadSources SourceFlag(TriggerSourceFamily family) => family switch
    {
        TriggerSourceFamily.Spell => TriggerPayloadSources.Spell,
        TriggerSourceFamily.Automation => TriggerPayloadSources.Automation,
        TriggerSourceFamily.Autoexertion => TriggerPayloadSources.Autoexertion,
        TriggerSourceFamily.ManaforgedAttack => TriggerPayloadSources.Manaforged,
        TriggerSourceFamily.MaloneyAttack => TriggerPayloadSources.Maloney,
        TriggerSourceFamily.SnipeAttack => TriggerPayloadSources.Snipe,
        TriggerSourceFamily.WarcryItem => TriggerPayloadSources.WarcryItem,
        TriggerSourceFamily.Hextouch => TriggerPayloadSources.Hextouch,
        TriggerSourceFamily.MarkOnHit => TriggerPayloadSources.MarkOnHit,
        TriggerSourceFamily.ItemGrant => TriggerPayloadSources.ItemGrant,
        _ => TriggerPayloadSources.None,
    };

    internal static TriggerPayloadResolution ResolveTriggerPayload(Player player, ushort skillId, SupportedGem gem,
        TriggerSourceFamily family)
    {
        var skills = SkillsFor(player);
        string? effect = skills.EffectId(gem.Effect);
        if (effect is null) return new(null, TriggerPayloadKind.None, "skill has no effect id");
        var failure = ValidateTriggerPayloadSource(player, skillId, gem, skills, effect, family);
        if (failure is not null) return new(null, TriggerPayloadKind.None, failure);
        var lookup = new TriggerPayloadLookup(player, skillId, gem, effect);
        var source = SourceFlag(family);
        if (source == TriggerPayloadSources.None)
            return new(null, TriggerPayloadKind.None, $"unsupported trigger source {family}");
        foreach (var route in TriggerPayloadRoutes)
        {
            if ((route.Sources & source) == 0 || !route.Matches(lookup)) continue;
            if (route.Excluded?.Invoke(lookup) is { } excluded)
                return new(null, TriggerPayloadKind.None, excluded);
            return new(route, route.Kind, null);
        }
        if (skills.HasType(gem.Effect, "SummonsTotem") || skills.HasType(gem.Effect, "TotemCastsAlone"))
            return new(null, TriggerPayloadKind.None,
                "totem-deployed skills have no trigger payload executor (data: SummonsTotem/TotemCastsAlone)");
        if (HasInbuiltTriggerType(gem.Effect))
            return new(null, TriggerPayloadKind.None,
                "InbuiltTrigger/Triggered effect rows cannot be triggered through this family (client data)");
        if (family is TriggerSourceFamily.ManaforgedAttack or TriggerSourceFamily.MaloneyAttack or TriggerSourceFamily.SnipeAttack)
            return new(null, TriggerPayloadKind.None,
                "no server trigger payload executor for this attack (bow triggers require a projectile or arrow-rain attack)");
        return new(null, TriggerPayloadKind.None,
            $"no server trigger payload executor for effect '{effect}' in this trigger family");
    }

    static bool HasTriggerReservation(Player player, ushort skillId, SupportedGem gem, SkillCatalog skills)
    {
        if (skillId != 0) return SupportedReservation(player, skillId) is not null;
        if (skills.Reservation(gem.Effect, gem.Level) is not null) return true;
        return CurseCatalog.Hex(skills.EffectId(gem.Effect) ?? "")
            && gem.Supports.Any(s => IsBlasphemySupport(s.Effect.Id));
    }

    static string? ValidateSpellTriggerSource(Player player, ushort skillId, SupportedGem gem, SkillCatalog skills,
        string effect)
    {
        if (!skills.IsSpell(gem.Effect) || skills.IsAttack(gem.Effect))
            return "only spells can use spell trigger supports";
        if (skills.HasType(gem.Effect, "SummonsTotem"))
            return "totem-deployed skills have no trigger payload executor (client data: SummonsTotem)";
        if (skills.IsVaal(gem.Effect))
            return "Vaal skills cannot be triggered (client data: Vaal)";
        if (!IsTriggerableByData(gem.Effect))
            return Supports.Of(gem.Effect)?.Types.Contains(ActiveSkillTypeDisallowTriggerSupports) == true
                ? "client data excludes trigger supports for this skill (DisallowTriggerSupports)"
                : "client data does not mark this skill Triggerable";
        if (skills.IsRetaliation(gem.Effect)) return "retaliation skills cannot be triggered";
        if (Supports.Of(gem.Effect)?.Types.Contains(ActiveSkillTypeChannel) == true)
            return "channelled skills cannot be triggered by trigger supports";
        if (PlacedKind(gem) is not (false, false)) return "trap/mine-placed skills cannot be triggered";
        if (gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)) != 1)
            return "this trigger payload needs exactly one Triggered support";
        if (HasTriggerReservation(player, skillId, gem, skills))
            return "reservation skills cannot be triggered by trigger supports";
        if (skills.VaalBudget(gem.Effect, gem.Level) is not null) return "Vaal skills cannot be triggered (data: VaalBudget)";
        if (skills.IsTravel(gem.Effect) && !TriggerTravelPayloadAllowed(effect)
            && !(FocusTriggerSupport(gem) is not null && IsTriggerSelfBuffEffect(effect)))
            return "travel skills cannot be triggered without a dedicated travel payload route";
        return null;
    }

    static string? ValidateItemSupportTriggerSource(Player player, ushort skillId, SupportedGem gem, SkillCatalog skills,
        string effect)
    {
        if (!IsTriggerableByData(gem.Effect))
            return Supports.Of(gem.Effect)?.Types.Contains(ActiveSkillTypeDisallowTriggerSupports) == true
                ? "client data excludes trigger supports for this skill (DisallowTriggerSupports)"
                : "client data does not mark this skill Triggerable";
        if (Supports.Of(gem.Effect)?.Types.Contains(ActiveSkillTypeChannel) == true)
            return "channelled skills cannot be triggered by trigger supports";
        if (PlacedKind(gem) is not (false, false)) return "trap/mine-placed skills cannot be triggered";
        if (HasTriggerReservation(player, skillId, gem, skills))
            return "reservation skills cannot be triggered by trigger supports";
        if (skills.VaalBudget(gem.Effect, gem.Level) is not null) return "Vaal skills cannot be triggered (data: VaalBudget)";
        if (skills.IsTravel(gem.Effect) && !TriggerTravelPayloadAllowed(effect))
            return "travel skills cannot be triggered without a dedicated travel payload route";
        return null;
    }

    static string? ValidateTriggerPayloadSource(Player player, ushort skillId, SupportedGem gem, SkillCatalog skills,
        string effect, TriggerSourceFamily family)
    {
        if (skills.IsRetaliation(gem.Effect)) return "retaliation skills cannot be triggered";
        switch (family)
        {
            case TriggerSourceFamily.Spell:
                return ValidateSpellTriggerSource(player, skillId, gem, skills, effect);
            case TriggerSourceFamily.Automation:
                if (CooldownTriggerSupport(gem)?.Effect.Id != AutomationSupport)
                    return "Automation is not linked to this skill";
                if (gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)) != 1)
                    return "this trigger payload needs exactly one Triggered support";
                if (PlacedKind(gem) is not (false, false) || GolemStat(gem.Stats, Stat.IsTotem) != 0)
                    return "placed or totem skills cannot be triggered by Automation";
                if (skills.CooldownMs(gem.Effect, gem.Level) <= 0) return "Automation requires a skill with a cooldown";
                if (skills.IsVaal(gem.Effect)) return "Vaal skills cannot be triggered";
                if (skills.IsRetaliation(gem.Effect)) return "retaliation skills cannot be triggered";
                if (!skills.IsSpell(gem.Effect) || skills.IsAttack(gem.Effect)) return "Automation supports spells only";
                if (!skills.IsInstant(gem.Effect)) return "Automation supports instant spells only";
                if (skills.Reservation(gem.Effect, gem.Level) is not null)
                    return "reservation skills cannot be triggered by Automation";
                return null;
            case TriggerSourceFamily.Autoexertion:
                if (CooldownTriggerSupport(gem)?.Effect.Id != AutoexertionSupport)
                    return "Autoexertion is not linked to this skill";
                if (gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)) != 1)
                    return "this trigger payload needs exactly one Triggered support";
                if (PlacedKind(gem) is not (false, false) || GolemStat(gem.Stats, Stat.IsTotem) != 0)
                    return "placed or totem skills cannot be triggered by Autoexertion";
                if (skills.CooldownMs(gem.Effect, gem.Level) <= 0) return "Autoexertion requires a warcry with a cooldown";
                if (skills.IsVaal(gem.Effect)) return "Vaal skills cannot be triggered";
                if (skills.IsRetaliation(gem.Effect)) return "retaliation skills cannot be triggered";
                if (!skills.IsWarcry(gem.Effect)) return "Autoexertion supports warcries only";
                return null;
            case TriggerSourceFamily.ManaforgedAttack:
                if (gem.Stats.GetValueOrDefault(Stat.SupportManaforgedArrowsManaCostPctThreshold) <= 0)
                    return "Manaforged Arrows is not linked to this skill";
                if (!skills.IsAttack(gem.Effect) || skills.IsChannelled(gem.Effect))
                    return "Manaforged Arrows supports non-channelled attacks only";
                if (PlacedKind(gem) is not (false, false) || gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0)
                    return "placed or totem attacks cannot be triggered by Manaforged Arrows";
                if (gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)) != 1)
                    return "this trigger payload needs exactly one Triggered support";
                if (skills.VaalBudget(gem.Effect, gem.Level) is not null) return "Vaal skills cannot be triggered";
                return null;
            case TriggerSourceFamily.MaloneyAttack:
                if (MaloneySupport(gem) is null) return "Maloney's Mechanism support is not linked to this skill";
                if (!skills.IsAttack(gem.Effect) || !skills.HasType(gem.Effect, "RangedAttack")
                    || skills.IsChannelled(gem.Effect))
                    return "Maloney's Mechanism supports non-channelled ranged attacks only";
                if (PlacedKind(gem) is not (false, false) || gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0)
                    return "placed or totem attacks cannot be triggered by Maloney's Mechanism";
                if (gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)) != 1)
                    return "this trigger payload needs exactly one Triggered support";
                if (skills.VaalBudget(gem.Effect, gem.Level) is not null) return "Vaal skills cannot be triggered";
                return null;
            case TriggerSourceFamily.SnipeAttack:
                if (GolemStat(gem.Stats, Stat.SkillTriggeredBySnipe) == 0)
                    return "Channelled Snipe Support is not linked to this skill";
                if (!skills.IsAttack(gem.Effect) || skills.IsChannelled(gem.Effect))
                    return "Snipe triggers non-channelled attacks only";
                if (PlacedKind(gem) is not (false, false) || GolemStat(gem.Stats, Stat.IsTotem) != 0)
                    return "placed or totem attacks cannot be triggered by Snipe";
                if (skills.VaalBudget(gem.Effect, gem.Level) is not null) return "Vaal skills cannot be triggered";
                if (SummonData?.Find(effect) is { Family: "Clone" })
                    return "Channelled Snipe cannot trigger clone-arrow attacks (no immediate release executor)";
                return null;
            case TriggerSourceFamily.WarcryItem:
                if (GolemStat(gem.Stats, Stat.UniqueSocketedWarcryTriggered) == 0)
                    return "this skill has no socketed warcry trigger";
                if (gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)) != 1)
                    return "this trigger payload needs exactly one Triggered support";
                if (!skills.IsWarcry(gem.Effect)) return "only warcries can use the socketed warcry trigger";
                return null;
            case TriggerSourceFamily.Hextouch:
                if (!CurseCatalog.All.TryGetValue(effect, out var hextouchCurse))
                    return "Hextouch applies curses only";
                if (hextouchCurse.Mark) return "Hextouch does not apply marks";
                if (GolemStat(gem.Stats, Stat.CurseTriggeredByHextouch) == 0)
                    return "Hextouch support is not linked to this curse";
                return null;
            case TriggerSourceFamily.MarkOnHit:
                if (!CurseCatalog.All.TryGetValue(effect, out var markOnHit))
                    return "Mark on Hit applies marks only";
                if (!markOnHit.Mark) return "Mark on Hit applies only mark curses";
                if (GolemStat(gem.Stats, Stat.TriggerOnAttackHitAgainstRareOrUnique) == 0)
                    return "Mark on Hit support is not linked to this mark";
                return null;
            case TriggerSourceFamily.ItemGrant:
            {
                // Worn/implicit item triggers own their trigger; item trigger supports follow the spell/attack gate.
                if (skills.IsVaal(gem.Effect)) return "Vaal skills cannot be triggered (client data: Vaal)";
                if (skills.VaalBudget(gem.Effect, gem.Level) is not null)
                    return "Vaal skills cannot be triggered (data: VaalBudget)";
                if (skills.HasType(gem.Effect, "SummonsTotem"))
                    return "totem-deployed skills have no trigger payload executor (client data: SummonsTotem)";
                int triggeredSupports = gem.Supports.Count(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered));
                if (triggeredSupports > 1) return "this trigger payload needs exactly one Triggered support";
                if (triggeredSupports == 1)
                {
                    if (skills.IsSpell(gem.Effect) && !skills.IsAttack(gem.Effect))
                        return ValidateSpellTriggerSource(player, skillId, gem, skills, effect);
                    if (skills.IsAttack(gem.Effect) && (MaloneySupport(gem) is not null
                        || gem.Stats.GetValueOrDefault(Stat.SupportManaforgedArrowsManaCostPctThreshold) > 0
                        || GolemStat(gem.Stats, Stat.SkillTriggeredBySnipe) != 0))
                        return ValidateItemSupportTriggerSource(player, skillId, gem, skills, effect);
                    return "item-triggered skills require a spell trigger support or a linked item attack trigger";
                }
                if (gem.WornGrant is null)
                    return "item-triggered payload requires a worn or implicit grant or a Triggered support";
                if (!IsTriggerableByData(gem.Effect) && !HasInbuiltTriggerType(gem.Effect))
                    return "client data does not mark this skill Triggerable";
                if (PlacedKind(gem) is not (false, false)) return "trap/mine-placed skills cannot be triggered";
                if (Supports.Of(gem.Effect)?.Types.Contains(ActiveSkillTypeChannel) == true)
                    return "channelled skills cannot be triggered by trigger supports";
                if (HasTriggerReservation(player, skillId, gem, skills))
                    return "reservation skills cannot be triggered by trigger supports";
                if (skills.IsTravel(gem.Effect) && !TriggerTravelPayloadAllowed(effect))
                    return "travel skills cannot be triggered without a dedicated travel payload route";
                return null;
            }
            default:
                return $"unsupported trigger source {family}";
        }
    }

    internal static bool TriggerPayloadExecutable(Player player, ushort skillId, SupportedGem gem,
        TriggerSourceFamily family) => ResolveTriggerPayload(player, skillId, gem, family).Available;

    // The source family implied by the gem's own trigger support/stat, when one names it. Generic trigger supports
    // (CWDT, CoC, CwC, Spellslinger, block, unique supports) keep the Spell/ItemGrant validation path.
    static TriggerSourceFamily? TriggerSourceFamilyOfGem(SupportedGem gem)
    {
        if (CooldownTriggerSupport(gem) is { } cooldown)
            return cooldown.Effect.Id == AutoexertionSupport ? TriggerSourceFamily.Autoexertion : TriggerSourceFamily.Automation;
        if (GolemStat(gem.Stats, Stat.SkillTriggeredBySnipe) != 0) return TriggerSourceFamily.SnipeAttack;
        if (gem.Stats.GetValueOrDefault(Stat.SupportManaforgedArrowsManaCostPctThreshold) > 0)
            return TriggerSourceFamily.ManaforgedAttack;
        if (MaloneySupport(gem) is not null) return TriggerSourceFamily.MaloneyAttack;
        if (GolemStat(gem.Stats, Stat.UniqueSocketedWarcryTriggered) != 0) return TriggerSourceFamily.WarcryItem;
        if (GolemStat(gem.Stats, Stat.CurseTriggeredByHextouch) != 0) return TriggerSourceFamily.Hextouch;
        if (GolemStat(gem.Stats, Stat.TriggerOnAttackHitAgainstRareOrUnique) != 0) return TriggerSourceFamily.MarkOnHit;
        return null;
    }

    internal static bool TriggerPayloadExecutableForGem(Player player, ushort skillId, SupportedGem gem)
    {
        if (TriggerSourceFamilyOfGem(gem) is { } family)
            return TriggerPayloadExecutable(player, skillId, gem, family);
        return TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.Spell)
            || TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.ItemGrant);
    }

    internal static string? TriggerPayloadExclusionReason(Player player, ushort skillId, SupportedGem gem)
    {
        if (TriggerSourceFamilyOfGem(gem) is { } family)
            return ResolveTriggerPayload(player, skillId, gem, family).Reason;
        var spell = ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.Spell);
        if (spell is { Reason: { } spellReason }
            && (gem.WornGrant is null || spellReason is not "this trigger payload needs exactly one Triggered support"))
            return spellReason;
        if (ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.ItemGrant) is { Reason: { } itemReason })
            return itemReason;
        return spell.Reason;
    }
}
