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
    }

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
    // families that may use it. Data/code exclusions enforced before route matching (explicit reasons):
    //  - spell trigger supports: only Spell, Triggerable (ActiveSkillType 31) without DisallowTriggerSupports (122),
    //    not Retaliation/Channel/trap-or-mine PlacedKind, exactly one support adding Triggered (36), no reservation
    //    (SupportedReservation), no Vaal (type Vaal / VaalBudget), no SummonsTotem (Searing Bond / of Detonation),
    //    and no unrouted InbuiltTrigger/Triggered effect row (e.g. Combust);
    //  - Automation: SupportAutomation, exactly one Triggered support, instant non-attack Spell with a cooldown, not
    //    placed/totem, no reservation/Vaal/Retaliation; routes must be Automation-capable (self-buffs, RF, guards,
    //    mine detonation, Brand Recall, Frostblink, banners, Bladefall of Trarthus, Minion Utility);
    //  - Autoexertion: SupportAutoexertion warcries with a cooldown (warcries are not Triggerable in client data);
    //  - bow-attack triggers (Manaforged Arrows, Maloney's Mechanism, Snipe): their support/stat gates, attack/ranged,
    //    non-channelled, not placed/totem, no Vaal, and only ArrowRain / projectile / summon-or-clone attack routes
    //    where the specific trigger family accepted them before (no melee attack executor; InbuiltTrigger rows fall
    //    through to an explicit reason);
    //  - socketed warcry trigger (Eternal Apple): UniqueSocketedWarcryTriggered and exactly one Triggered support;
    //  - Hextouch/Mark on Hit: curse/mark support stats on the linked curse gem.
    static readonly TriggerPayloadRoute[] TriggerPayloadRoutes =
    [
        new("jun-blood-rage", TriggerPayloadKind.JunBloodRageGrant, TriggerPayloadSources.Spell,
            l => l.Gem.WornGrant is { EffectId: JunBloodRageEffect },
            PrepareJunBloodRageRoute,
            Excluded: l => l.Gem.Supports.Any(s => s.Effect.Added.Any(t => t is 25 or 32 or 35 or 36))
                ? "item-granted Blood Rage cannot be linked with these supports" : null,
            WrapTriggerbots: false),
        new("wintry-blast", TriggerPayloadKind.WintryBlast, TriggerPayloadSources.Spell,
            l => l.Effect == "FrostblinkAltX", PrepareWintryBlastRoute),
        new("frostblink", TriggerPayloadKind.Frostblink, TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => IsFrostblinkEffect(l.Effect), PrepareFrostblinkRoute),
        new("flame-dash", TriggerPayloadKind.FlameDash, TriggerPayloadSources.Spell,
            l => IsFlameDashEffect(l.Effect), PrepareFlameDashRoute),
        new("ambush", TriggerPayloadKind.Ambush, TriggerPayloadSources.Spell,
            l => l.Effect == AmbushEffect, PrepareAmbushRoute),
        new("lightning-warp", TriggerPayloadKind.LightningWarp, TriggerPayloadSources.Spell,
            l => IsRegularLightningWarp(l.Effect), PrepareLightningWarpRoute),
        new("bodyswap", TriggerPayloadKind.Bodyswap, TriggerPayloadSources.Spell,
            l => l.Effect is CorpseBodyswapEffect or BodyswapTriggeredEffect, PrepareBodyswapRoute),
        new("bodyswap-sacrifice", TriggerPayloadKind.BodyswapSacrifice, TriggerPayloadSources.Spell,
            l => l.Effect == BodyswapSacrificeEffect, PrepareBodyswapSacrificeRoute),
        new("crucible-clone-arrow", TriggerPayloadKind.CrucibleCloneArrow,
            TriggerPayloadSources.Spell | TriggerPayloadSources.Manaforged | TriggerPayloadSources.Maloney,
            l => l.Effect is MirrorArrowTriggeredEffect or BlinkArrowTriggeredEffect, PrepareCrucibleCloneArrowRoute),
        new("crucible-stance-swap", TriggerPayloadKind.CrucibleStanceSwap, TriggerPayloadSources.Spell,
            l => l.Effect == BloodSandTriggeredEffect, PrepareCrucibleStanceSwapRoute),
        new("crucible-bone-corpses", TriggerPayloadKind.CrucibleBoneCorpses, TriggerPayloadSources.Spell,
            l => l.Effect == BoneCorpsesTriggeredEffect, PrepareCrucibleBoneCorpsesRoute),
        new("arrow-rain", TriggerPayloadKind.ArrowRain, TriggerPayloadSources.Spell | TriggerPayloadSources.BowAttack,
            l => TriggeredArrowRain(l.Effect), PrepareArrowRainRoute, WrapTriggerbots: false),
        new("zone-spell", TriggerPayloadKind.ZoneSpell, TriggerPayloadSources.Spell,
            l => l.Effect is FrostShieldEffect or SigilOfPowerEffect && l.Gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0,
            PrepareZoneSpellRoute, WrapTriggerbots: false),
        new("self-buff", TriggerPayloadKind.SelfBuff, TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => IsTriggerSelfBuffEffect(l.Effect), PrepareSelfBuffRoute, WrapTriggerbots: false),
        new("righteous-fire", TriggerPayloadKind.RighteousFire, TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => IsRighteousFireEffect(l.Effect), PrepareRighteousFireRoute, WrapTriggerbots: false),
        new("guard", TriggerPayloadKind.Guard, TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => TriggerGuardSpell(l.Player, l.Gem), PrepareGuardRoute),
        new("mine-detonation", TriggerPayloadKind.MineDetonation,
            TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => IsMineDetonation(l.Effect), PrepareMineDetonationRoute),
        new("brand-recall", TriggerPayloadKind.BrandRecall,
            TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => IsBrandRecall(l.Player, l.Gem.Effect), PrepareBrandRecallRoute),
        new("warcry", TriggerPayloadKind.Warcry, TriggerPayloadSources.Autoexertion | TriggerPayloadSources.WarcryItem,
            l => SkillsFor(l.Player).IsWarcry(l.Gem.Effect), PrepareWarcryRoute),
        new("banner", TriggerPayloadKind.Banner, TriggerPayloadSources.Automation,
            l => BannerAuraRow(l.Effect) != 0, PrepareBannerRoute),
        new("bladefall-trarthus", TriggerPayloadKind.Bladefall, TriggerPayloadSources.Automation,
            l => IsBladefallTrarthus(l.Gem.Effect), PrepareBladefallRoute),
        new("brand", TriggerPayloadKind.Brand, TriggerPayloadSources.Spell,
            l => TriggerBrandSpell(l.Player, l.Gem.Effect), PrepareBrandRoute),
        new("chaos-debuff", TriggerPayloadKind.ChaosDebuff, TriggerPayloadSources.Spell,
            l => TriggerChaosDebuff(l.Effect), PrepareChaosDebuffRoute),
        new("curse", TriggerPayloadKind.Curse,
            TriggerPayloadSources.Spell | TriggerPayloadSources.Hextouch | TriggerPayloadSources.MarkOnHit,
            l => CurseCatalog.All.ContainsKey(l.Effect ?? ""), PrepareCurseRoute),
        new("summon", TriggerPayloadKind.Summon,
            TriggerPayloadSources.Spell | TriggerPayloadSources.Manaforged | TriggerPayloadSources.Maloney,
            l => TriggerSummonSpell(l.Player, l.Gem), PrepareSummonRoute),
        new("minion-utility", TriggerPayloadKind.MinionUtility,
            TriggerPayloadSources.Spell | TriggerPayloadSources.Automation,
            l => MinionUtility(l.Effect), PrepareMinionUtilityRoute),
        new("portal", TriggerPayloadKind.Portal, TriggerPayloadSources.Spell,
            l => l.Effect == "Portal", PreparePortalRoute),
        new("consecrate-grant", TriggerPayloadKind.ConsecrateGrant, TriggerPayloadSources.Spell,
            l => l.Gem.WornGrant is { } grant && IsConsecrateGrant(grant), PrepareConsecrateRoute),
        new("timed-area", TriggerPayloadKind.TimedArea, TriggerPayloadSources.Spell,
            l => TimedAreaSpellEffect(l.Effect) && l.Effect is not ("VaalDetonateDead" or VaalBladeVortexEffect),
            PrepareTimedAreaRoute),
        new("placed-arc", TriggerPayloadKind.PlacedArc, TriggerPayloadSources.Spell,
            l => PlacedArcPayload(l.Effect), PreparePlacedArcRoute),
        new("storm-call", TriggerPayloadKind.StormCall, TriggerPayloadSources.Spell,
            l => IsStormCall(l.Effect) && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareStormCallRoute),
        new("falling-storm", TriggerPayloadKind.FallingStorm, TriggerPayloadSources.Spell,
            l => IsFallingStorm(l.Player, l.Gem.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareFallingStormRoute),
        new("projectile", TriggerPayloadKind.Projectile,
            TriggerPayloadSources.Spell | TriggerPayloadSources.BowAttack,
            l => UsesProjectileRuntime(l.Gem.Effect) && ResolveProjectileDefinition(l.Gem.Effect) is not null
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareProjectileRoute),
        new("spatial-spell", TriggerPayloadKind.SpatialSpell, TriggerPayloadSources.Spell,
            l => SpatialSpellEffect(l.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareSpatialRoute),
        new("dark-bargain", TriggerPayloadKind.DarkBargain, TriggerPayloadSources.Spell,
            l => IsDarkBargain(l.Player, l.Gem.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareDarkBargainRoute),
        new("affliction", TriggerPayloadKind.Affliction, TriggerPayloadSources.Spell,
            l => IsAfflictionEffect(l.Effect), PrepareAfflictionRoute),
        new("blood-spell", TriggerPayloadKind.HitSpell, TriggerPayloadSources.Spell,
            l => IsBloodSpell(l.Effect), PrepareHitSpellRoute),
        new("hit-spell", TriggerPayloadKind.HitSpell, TriggerPayloadSources.Spell,
            l => !UsesProjectileRuntime(l.Gem.Effect)
                && SkillHitPlan.ForSkill(SkillsFor(l.Player), l.Gem.Effect, l.Gem.Level, l.Gem.Quality).CanHit,
            PrepareHitSpellRoute),
    ];

    internal static bool IsTriggerSelfBuffEffect(string? effect) => effect is "PhaseRun" or "PhaseRunRoyale" or "BloodRage"
        or WitheringStepEffect or BerserkEffect or CorruptingFeverEffect or PlagueBearerEffect;

    internal static bool IsFrostblinkEffect(string? effect) =>
        effect is "Frostblink" or "FrostblinkHardMode" or "FrostblinkAltY" or "FrostblinkRoyale";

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
        bool anySource = family == TriggerSourceFamily.ItemGrant;
        foreach (var route in TriggerPayloadRoutes)
        {
            if (!anySource && (route.Sources & source) == 0 || !route.Matches(lookup)) continue;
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

    static string? ValidateTriggerPayloadSource(Player player, ushort skillId, SupportedGem gem, SkillCatalog skills,
        string effect, TriggerSourceFamily family)
    {
        switch (family)
        {
            case TriggerSourceFamily.Spell:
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
                if (SupportedReservation(player, skillId) is not null)
                    return "reservation skills cannot be triggered by trigger supports";
                if (skills.VaalBudget(gem.Effect, gem.Level) is not null) return "Vaal skills cannot be triggered (data: VaalBudget)";
                return null;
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
                if (PlacedKind(gem) is not (false, false) || IsTotemSkill(player, skillId))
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
                // Worn/implicit item triggers own their trigger; the payload still needs a registered release route.
                if (skills.IsRetaliation(gem.Effect)) return "retaliation skills cannot be triggered";
                if (skills.IsVaal(gem.Effect)) return "Vaal skills cannot be triggered (client data: Vaal)";
                return null;
            default:
                return $"unsupported trigger source {family}";
        }
    }

    internal static bool TriggerPayloadExecutable(Player player, ushort skillId, SupportedGem gem,
        TriggerSourceFamily family) => ResolveTriggerPayload(player, skillId, gem, family).Available;

    internal static bool TriggerPayloadExecutableForGem(Player player, ushort skillId, SupportedGem gem)
    {
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.Spell)) return true;
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.Automation)) return true;
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.Autoexertion)) return true;
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.ManaforgedAttack)) return true;
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.MaloneyAttack)) return true;
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.SnipeAttack)) return true;
        if (TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.WarcryItem)) return true;
        return TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.ItemGrant);
    }

    internal static string? TriggerPayloadExclusionReason(Player player, ushort skillId, SupportedGem gem)
    {
        if (CooldownTriggerSupport(gem) is { } cooldown)
            return ResolveTriggerPayload(player, skillId, gem,
                cooldown.Effect.Id == AutoexertionSupport ? TriggerSourceFamily.Autoexertion : TriggerSourceFamily.Automation).Reason;
        if (GolemStat(gem.Stats, Stat.SkillTriggeredBySnipe) != 0)
            return ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.SnipeAttack).Reason;
        if (gem.Stats.GetValueOrDefault(Stat.SupportManaforgedArrowsManaCostPctThreshold) > 0)
            return ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.ManaforgedAttack).Reason;
        if (MaloneySupport(gem) is not null)
            return ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.MaloneyAttack).Reason;
        if (GolemStat(gem.Stats, Stat.UniqueSocketedWarcryTriggered) != 0)
            return ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.WarcryItem).Reason;
        return ResolveTriggerPayload(player, skillId, gem, TriggerSourceFamily.Spell).Reason;
    }
}
