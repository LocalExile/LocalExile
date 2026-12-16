using GameServer.Core.World;

public static partial class Game
{
    /// <summary>The execution contexts a skill can be delivered through. A skill family declares which contexts its
    /// payload is data-compatible with (client skill types and resolved support added types) and whether the server has
    /// an executor for that context.</summary>
    public enum SkillExecutionContext { Direct, Totem, Trap, Mine, Trigger, Brand, Link, Minion, Aura }

    [Flags]
    public enum SkillExecutionCaps
    {
        None = 0,
        Direct = 1 << 0,
        Totem = 1 << 1,
        Trap = 1 << 2,
        Mine = 1 << 3,
        Trigger = 1 << 4,
        Brand = 1 << 5,
        Link = 1 << 6,
        Minion = 1 << 7,
        Aura = 1 << 8,
    }

    /// <summary>Data compatibility and server execution support for every context of one resolved skill instance,
    /// with the refusal reason tied to the missing capability rather than a crash or a generic fallback hit.</summary>
    public readonly record struct SkillExecutionProfile(
        SkillExecutionCaps Data,
        SkillExecutionCaps Executable,
        string? DirectRefusal = null,
        string? TotemRefusal = null,
        string? TrapRefusal = null,
        string? MineRefusal = null,
        string? TriggerRefusal = null,
        string? BrandRefusal = null,
        string? LinkRefusal = null,
        string? MinionRefusal = null,
        string? AuraRefusal = null)
    {
        public bool Has(SkillExecutionCaps capability, SkillExecutionCaps context) => (capability & context) != 0;

        public string? Refusal(SkillExecutionContext context) => context switch
        {
            SkillExecutionContext.Direct => DirectRefusal,
            SkillExecutionContext.Totem => TotemRefusal,
            SkillExecutionContext.Trap => TrapRefusal,
            SkillExecutionContext.Mine => MineRefusal,
            SkillExecutionContext.Trigger => TriggerRefusal,
            SkillExecutionContext.Brand => BrandRefusal,
            SkillExecutionContext.Link => LinkRefusal,
            SkillExecutionContext.Minion => MinionRefusal,
            SkillExecutionContext.Aura => AuraRefusal,
            _ => null,
        };

        public bool Executes(SkillExecutionContext context) => context switch
        {
            SkillExecutionContext.Direct => Has(Executable, SkillExecutionCaps.Direct),
            SkillExecutionContext.Totem => Has(Executable, SkillExecutionCaps.Totem),
            SkillExecutionContext.Trap => Has(Executable, SkillExecutionCaps.Trap),
            SkillExecutionContext.Mine => Has(Executable, SkillExecutionCaps.Mine),
            SkillExecutionContext.Trigger => Has(Executable, SkillExecutionCaps.Trigger),
            SkillExecutionContext.Brand => Has(Executable, SkillExecutionCaps.Brand),
            SkillExecutionContext.Link => Has(Executable, SkillExecutionCaps.Link),
            SkillExecutionContext.Minion => Has(Executable, SkillExecutionCaps.Minion),
            SkillExecutionContext.Aura => Has(Executable, SkillExecutionCaps.Aura),
            _ => false,
        };
    }

    // The support-added types a resolved skill instance carries, identical to PlacedKind's test: a skill's own
    // ActiveSkillTypes plus every added type of its accepted supports.
    static bool SkillHasType(SupportedGem gem, int activeSkillType) =>
        Supports.Of(gem.Effect)?.Types.Contains(activeSkillType) == true
        || gem.Supports.Any(s => s.Effect.Added.Contains(activeSkillType));

    static bool IsSelfBuffProxyUnsupported(Player player, int effect)
    {
        string? id = SkillsFor(player).EffectId(effect);
        if (id is null) return false;
        return GuardSpellEffect(id) || IsRighteousFireEffect(id) && !IsRighteousFireTotem(id)
            || id is "BloodRage" or "PhaseRun" or "PhaseRunRoyale" or WitheringStepEffect or BerserkEffect
                or CorruptingFeverEffect or PlagueBearerEffect or FocusEffect or ApproachingFlamesEffect
                or UnhingeEffect or MadnessEffect or VaalImmortalCallEffect
            || id.StartsWith("Vaal", StringComparison.Ordinal)
                && (SkillsFor(player).HasType(effect, "Aura") || SkillsFor(player).IsGuard(effect));
    }

    static bool IsSelfBuffProxyUnsupported(Player player, SupportedGem gem) =>
        IsSelfBuffProxyUnsupported(player, gem.Effect);

    static bool IsProxyMovementEffectId(Player player, int effect)
    {
        string? id = SkillsFor(player).EffectId(effect);
        return (SkillsFor(player).IsTravel(effect) || SkillsFor(player).IsMovement(effect)
                || SkillsFor(player).HasType(effect, "Blink"))
            && id is not (CorpseBodyswapEffect or BodyswapSacrificeEffect or BodyswapTriggeredEffect);
    }

    static bool IsProxyMovementEffect(Player player, SupportedGem gem) =>
        IsProxyMovementEffectId(player, gem.Effect);

    static bool IsProxyMovementExecutableId(Player player, int effect)
    {
        string? id = SkillsFor(player).EffectId(effect);
        if (id is null) return false;
        if (id is CorpseBodyswapEffect or BodyswapSacrificeEffect or BodyswapTriggeredEffect) return true;
        if (IsLightningWarpEffect(id) || IsFlameDashEffect(id) || IsFrostblinkEffect(id) || id == "FrostblinkAltX")
            return true;
        return id.StartsWith("BlinkArrow", StringComparison.Ordinal)
            || id.StartsWith("MirrorArrow", StringComparison.Ordinal);
    }

    static string? ProxyMovementRefusal(Player player, SupportedGem gem, bool totem, string kind)
    {
        if (!IsProxyMovementEffect(player, gem)) return null;
        if (IsProxyMovementExecutableId(player, gem.Effect)) return null;
        string? id = SkillsFor(player).EffectId(gem.Effect);
        if (id == WitheringStepEffect)
            return totem ? "Withering Step has no spell-totem executor (shared Elusive/Phasing proxy not implemented)"
                : $"Withering Step has no {kind} executor";
        return totem ? "travel skills have no spell-totem executor" : $"travel skills have no {kind} executor";
    }

    // Vaal skills with a dedicated handler whose proxy form is not implemented. They are refused explicitly in proxy
    // contexts instead of executing as a generic hit.
    static bool IsUnsupportedVaalEffectId(string? id, bool totem)
    {
        return id is "VaalCyclone" or "VaalFlickerStrike"
            or "VaalLightningStrike" or VaalBladeFlurryEffect or "VaalGroundSlam" or "VaalEarthquake"
            or "VaalVolcanicFissure" or "VaalBreach" or "VaalRejuvenationTotem" or "VaalAncestralWarchief"
            or "VaalImmortalCall" or "VaalRighteousFire" or "VaalArcticArmour" or "VaalMoltenShell";
    }

    static bool IsUnsupportedVaalProxy(Player player, SupportedGem gem, bool totem) =>
        SkillsFor(player).IsVaal(gem.Effect) && IsUnsupportedVaalEffectId(SkillsFor(player).EffectId(gem.Effect), totem);

    /// <summary>Whether a spell-totemified skill has a real server executor in SpellTotems.cs. This is the capability
    /// half of SpellTotemEffect: data-compatible alone is not enough if the proxy cannot deliver the skill's payload.</summary>
    static bool SpellTotemExecutorEffect(Player player, int effect)
    {
        var skills = SkillsFor(player);
        if (!skills.IsSpell(effect) || skills.IsAttack(effect)) return false;
        string? effectId = skills.EffectId(effect);
        if (effectId is null) return false;
        if (SkillExecutionRegistry.Find(player, effectId) is not null) return true;
        // Dedicated totem skills (ShockwaveTotem, DecoyTotem, ballistae) use the local TotemUseLocked path, not a
        // spell-totemified proxy.
        if (skills.HasType(effect, TotemSkillType) || TotemAuras.ContainsKey(effectId) || NativeProjectileTotem(player, effect))
            return false;
        if (IsProxyMovementEffectId(player, effect) && !IsProxyMovementExecutableId(player, effect)) return false;
        if (skills.IsAura(effect) || skills.IsGuard(effect) || skills.IsWarcry(effect)
            || IsSelfBuffProxyUnsupported(player, effect)
            || skills.HasType(effect, "Link") || skills.HasType(effect, "Blessing") || skills.HasType(effect, "Banner")
            || skills.HasType(effect, "Stance") || skills.IsRetaliation(effect)) return false;
        if (Supports.Of(effect)?.Types.Contains(47) == true && !IsChannelledSpellTotemEffect(player, effect)
            && !IsStormbind(player, effect) && effectId != WitherEffect && !IsWinterOrb(effect)) return false;
        if (skills.IsVaal(effect) && IsUnsupportedVaalEffectId(effectId, totem: true)) return false;
        return GolemData.Find(effectId) is not null
            || TotemSummonEffect(player, effectId) is not null
            || IsDesecrateEffect(effectId) || IsOfferingEffect(effectId) || IsAfflictionEffect(effectId)
            || IsDarkBargain(player, effect) || effectId == TrarthanBargain
            || IsFallingStorm(player, effect) || CremationEffect(effectId)
            || DetonateDeadEffect(effectId) || VolatileDeadEffect(effectId)
            || CurseCatalog.All.ContainsKey(effectId) || IsContagionEffect(effectId)
            || IsRighteousFireTotem(effectId) || IsTotemBrandEffect(effectId)
            || IsChannelledSpellTotemEffect(player, effect) || IsStormbind(player, effect)
            || effectId is WitherEffect or ForceWallEffect or FlameWallEffect or FrostShieldEffect or SigilOfPowerEffect
                or CorpseBodyswapEffect or BodyswapSacrificeEffect or BodyswapTriggeredEffect
            || ArcProxyEffect(effectId) || IsAbsolutionHitSpell(player, effect) || SpellTotemNova(player, effect)
            || ShockNovaEffect(effectId) || GlacialCascadeEffect(effectId) || BladefallEffect(effectId)
            || FrostBombEffect(effectId) || VoidSphereEffect(effectId) || HydrosphereEffect(effectId)
            || TornadoEffect(effectId) || OrbOfStormsEffect(effectId)
            || IsPurifyingFlame(effectId) || IsWaveOfConviction(effectId)
            || IsGroundBladeBlast(effectId) || IsBladeBlastOfUnloading(effectId)
            || IsBladeVortex(effectId) || IsWinterOrb(effect)
            || effectId is VaalBladeVortexEffect or VaalReapEffect
            || IsCracklingLance(effectId) || IsHexblastEffect(effectId) || IsFlameSurgeTotemSpell(effectId)
            || IsLightningConduit(effectId) || IsBloodSpell(effectId)
            || effectId is ManabondEffect or IcestormEffect or "StormCall" or "StormCallAltX"
            || IsVortex(effectId) || IsColdSnap(effectId)
            || IsVoltaxicBurst(effectId) || IsFrostWall(effectId)
            || effectId is VaalArcEffect or "VaalIceNova" or VaalStormCallEffect or VaalFirestormEffect
                or "VaalFlameblast" or VaalBlightEffect or "VaalDetonateDead" or "VaalColdSnap"
                or "VaalLightningWarpInstant"
            || IsProxyMovementExecutableId(player, effect)
            || UsesProjectileRuntime(player, effect) && ResolveProjectileDefinition(player, effect) is not null;
    }

    static SummonCatalog.Definition? TotemSummonEffect(Player player, string effectId) =>
        SummonData.Find(effectId) is { Family: not "Clone", Id: not "AnimateWeaponAltX" } summon ? summon : null;

    static string? TotemExecutorRefusal(Player player, SupportedGem gem)
    {
        var skills = SkillsFor(player);
        int effect = gem.Effect;
        string? id = skills.EffectId(effect);
        if (id is null) return "skill has no effect";
        if (TriggerOnlyReason(player, gem) is { } trigger) return trigger;
        if (SkillExecutionRegistry.Find(player, id) is not null) return null;
        // Dedicated totem skills (Shockwave/Decoy/Devouring/ballistae/auras) have their own local path.
        bool earthbreaker = GolemStat(gem.Stats, Stat.SupportTotemTypeOverrideToSupportSlamAncestor) != 0
            && skills.IsAttack(effect);
        bool dedicated = skills.HasType(effect, TotemSkillType) || TotemAuras.ContainsKey(id)
            || NativeProjectileTotem(player, effect) || BallistaEffect(player, effect) || earthbreaker;
        if (dedicated)
        {
            if (skills.HasType(effect, TotemSkillType) && !NativeProjectileTotem(player, effect)
                && GolemStat(gem.Stats, Stat.IsRangedAttackTotem) == 0 && !earthbreaker
                && !(TotemDoesSomething(player, effect) || IsSearingBond(player, effect)))
                return "this totem skill has no totem executor";
            if (!earthbreaker && BallistaEffect(player, effect))
            {
                var hand = WeaponProfileFor(player, activeSet: true);
                if (GolemStat(gem.Stats, Stat.IsRangedAttackTotem) == 0 || !(hand.Bow || WeaponFor(player).WieldingWand)
                    || WeaponRestricted(player, effect) is not null)
                    return "this ballista skill has no totem executor";
            }
            if (earthbreaker && WeaponRestricted(player, effect) is { } weapon) return weapon;
            if (NativeProjectileTotem(player, effect) && ResolveProjectileDefinition(player, effect) is null)
                return "this projectile totem has no projectile recipe";
            return null;
        }
        if (IsUnsupportedVaalProxy(player, gem, totem: true)) return "this Vaal skill has no spell-totem executor";
        if (id is StormCascadeEffect or "StormCascade") return "this item-triggered cascade has no spell-totem executor";
        if (IsBrandsurge(player, effect)) return "brand detonation skills have no spell-totem executor";
        if (IsCloneArrowEffectId(id) && CloneArrowDefinition(id) is null)
            return "this clone arrow skill has no spell-totem executor";
        if (ProxyMovementRefusal(player, gem, totem: true, "spell-totem") is { } movement) return movement;
        if (skills.IsAura(effect) || skills.HasType(effect, "Aura")) return "aura skills have no spell-totem executor";
        if (skills.IsGuard(effect) || skills.HasType(effect, "Guard"))
            return "guard skills have no spell-totem executor";
        if (skills.HasType(effect, "Link")) return "link skills have no spell-totem executor";
        if (skills.HasType(effect, "Blessing")) return "blessings have no spell-totem executor";
        if (skills.HasType(effect, "Banner") || skills.HasType(effect, "Stance"))
            return "toggle skills have no spell-totem executor";
        if (skills.IsWarcry(effect)) return "warcry skills have no spell-totem executor";
        if (skills.IsRetaliation(effect)) return "retaliation skills have no spell-totem executor";
        if (IsSelfBuffProxyUnsupported(player, gem)) return "self-buff skills have no spell-totem executor";
        if (skills.IsChannelled(effect) && !IsChannelledSpellTotemEffect(player, effect) && !IsStormbind(player, effect)
            && id != WitherEffect && !IsWinterOrb(effect))
            return "this channelled skill has no spell-totem executor";
        if (SpellTotemExecutorEffect(player, effect)) return null;
        return "this skill has no spell-totem executor";
    }

    static string? PlacedExecutorRefusal(Player player, SupportedGem gem, bool mine)
    {
        var skills = SkillsFor(player);
        int effect = gem.Effect;
        string? id = skills.EffectId(effect);
        string kind = mine ? "mine" : "trap";
        if (id is null) return $"skill has no {kind} executor";
        if (TriggerOnlyReason(player, gem) is { } trigger) return trigger;
        if (SkillExecutionRegistry.Find(player, id) is not null) return null;
        if (IsVaalMinion(id) && (id != "VaalSummonSkeletons" || GolemStat(gem.Stats, Stat.IsTotem) != 0))
            return "This Vaal minion skill has no executor for the linked proxy";
        if (IsUnsupportedVaalProxy(player, gem, totem: false)) return $"this Vaal skill has no {kind} executor";
        if (id is StormCascadeEffect or "StormCascade") return "this item-triggered cascade has no " + kind + " executor";
        if (IsBrandsurge(player, effect)) return $"brand detonation skills have no {kind} executor";
        if (id is "VaalFlameblast" or VaalBlightEffect) return $"this Vaal skill has no {kind} executor";
        if (IsCloneArrowEffectId(id) && CloneArrowDefinition(id) is null)
            return $"this clone arrow skill has no {kind} executor";
        bool intrinsicPlaced = Supports.Of(effect)?.Types.Contains(mine ? 35 : 32) == true;
        if (!intrinsicPlaced && ProxyMovementRefusal(player, gem, totem: false, kind) is { } movement) return movement;
        if (!intrinsicPlaced && (skills.IsAura(effect) || skills.HasType(effect, "Aura")))
            return $"aura skills have no {kind} executor";
        if (skills.IsGuard(effect) || skills.HasType(effect, "Guard")) return $"guard skills have no {kind} executor";
        if (skills.HasType(effect, "Link")) return $"link skills have no {kind} executor";
        if (skills.HasType(effect, "Blessing")) return $"blessings have no {kind} executor";
        if (skills.HasType(effect, "Banner") || skills.HasType(effect, "Stance"))
            return $"toggle skills have no {kind} executor";
        if (skills.IsWarcry(effect)) return $"warcry skills have no {kind} executor";
        if (skills.IsRetaliation(effect)) return $"retaliation skills have no {kind} executor";
        if (IsSelfBuffProxyUnsupported(player, gem)) return $"self-buff skills have no {kind} executor";
        // Dedicated totem skills cannot be delivered through a trap or mine until a proxy totem placement exists.
        if (skills.HasType(effect, TotemSkillType) || skills.HasType(effect, "SummonsTotem")
            || TotemAuras.ContainsKey(id) || GolemStat(gem.Stats, Stat.IsTotem) != 0)
            return $"totem skills have no {kind} executor";
        if (!intrinsicPlaced && skills.IsChannelled(effect))
            return $"this channelled skill has no {kind} executor";
        bool hit = SkillHitPlan.ForSkill(skills, effect, 1).CanHit;
        bool utility = (TriggerSummonSpell(player, gem) && id != "AnimateWeaponAltX") || GolemData.Find(id) is not null
            || IsDesecrateEffect(id) || IsOfferingEffect(id)
            || CurseCatalog.All.ContainsKey(id) || IsContagionEffect(id)
            || IsAfflictionEffect(id) || IsDarkBargain(player, effect) || id == TrarthanBargain
            || TriggerBrandSpell(player, effect)
            || VolatileDeadEffect(id) || DetonateDeadEffect(id)
            || CremationEffect(id) || IsFallingStorm(player, effect) || IsStormCall(id)
            || ArcProxyEffect(id) || PlacedUtilityPayload(id) || UsesProjectileRuntime(player, effect)
            || IsProxyMovementExecutableId(player, effect)
            || id is VaalArcEffect or "VaalIceNova" or VaalStormCallEffect or VaalFirestormEffect
                or "VaalDetonateDead" or VaalRainOfArrowsEffect
                or "VaalColdSnap" or "VaalLightningWarpInstant"
            || IsSiphoningTrap(id) || IsFrostWall(id) || VoidSphereEffect(id) || HydrosphereEffect(id)
            || TornadoEffect(id) || OrbOfStormsEffect(id) || FrostBombEffect(id)
            || id is "ConversionTrap" or FlameWallEffect or ForceWallEffect
                or FrostShieldEffect or SigilOfPowerEffect or SmokeMineEffect or "SmokeMineRoyale";
        if (!hit && !utility) return $"this skill has no {kind} executor";
        return null;
    }

    static bool IsAfflictionEffect(string? effect) => effect == "Affliction";

    /// <summary>The full capability profile for one resolved skill instance. Data flags come from client skill types
    /// and support-added types; Executable flags require a real server delivery recipe for that context.</summary>
    public static SkillExecutionProfile SkillExecutionProfileOf(Player player, SupportedGem gem) =>
        SkillExecutionProfileOf(player, gem, 0);

    static SkillExecutionProfile SkillExecutionProfileOf(Player player, SupportedGem gem, ushort skillId)
    {
        var skills = SkillsFor(player);
        int effect = gem.Effect;
        string? id = skills.EffectId(effect);
        var data = SkillExecutionCaps.None;
        var executable = SkillExecutionCaps.None;
        string? directRefusal = null, totemRefusal = null, trapRefusal = null, mineRefusal = null, triggerRefusal = null;
        string? brandRefusal = null, linkRefusal = null, minionRefusal = null, auraRefusal = null;

        if (TriggerOnlyReason(player, gem) is { } triggerOnly)
        {
            directRefusal = triggerOnly;
        }
        else
        {
            data |= SkillExecutionCaps.Direct;
            executable |= SkillExecutionCaps.Direct;
        }

        bool totemData = gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0
            || skills.HasType(effect, TotemSkillType) || skills.HasType(effect, "SummonsTotem");
        if (totemData)
        {
            data |= SkillExecutionCaps.Totem;
            totemRefusal = TotemExecutorRefusal(player, gem);
            if (totemRefusal is null) executable |= SkillExecutionCaps.Totem;
        }
        var placedKind = PlacedKind(gem);
        if (placedKind.Trap)
        {
            data |= SkillExecutionCaps.Trap;
            trapRefusal = PlacedExecutorRefusal(player, gem, mine: false);
            if (trapRefusal is null) executable |= SkillExecutionCaps.Trap;
        }
        if (placedKind.Mine)
        {
            data |= SkillExecutionCaps.Mine;
            mineRefusal = PlacedExecutorRefusal(player, gem, mine: true);
            if (mineRefusal is null) executable |= SkillExecutionCaps.Mine;
        }
        bool triggerData = SkillHasType(gem, ActiveSkillTypeTriggerable) || SkillHasType(gem, ActiveSkillTypeTriggered)
            || SkillHasType(gem, ActiveSkillTypeInbuiltTrigger);
        if (triggerData)
        {
            data |= SkillExecutionCaps.Trigger;
            bool triggerExecutable = skillId != 0
                ? TriggerPayloadExecutableForGem(player, skillId, gem)
                : id is not null && TriggerPayloadAvailable(player, gem);
            if (triggerExecutable) executable |= SkillExecutionCaps.Trigger;
            else triggerRefusal = (id is not null ? TriggerPayloadExclusionReason(player, skillId, gem) : null)
                ?? "this trigger payload has no server executor";
        }
        if (SkillHasType(gem, 64) || skills.IsBrand(effect))
        {
            data |= SkillExecutionCaps.Brand;
            if (skills.IsBrand(effect) || IsBrandRecall(player, effect) || IsBrandsurge(player, effect))
                executable |= SkillExecutionCaps.Brand;
            else brandRefusal = "this brand skill has no standalone brand executor";
        }
        if (SkillHasType(gem, 106))
        {
            data |= SkillExecutionCaps.Link;
            if (id is not null && IsLinkSkill(player, effect)) executable |= SkillExecutionCaps.Link;
            else linkRefusal = "this skill has no link executor";
        }
        if (SkillHasType(gem, 5) || SkillHasType(gem, 76))
        {
            data |= SkillExecutionCaps.Minion;
            if (id is not null && (SummonData.Find(id) is not null || GolemData.Find(id) is not null
                || MinionUtility(id) || IsVaalMinion(id) || IsAfflictionEffect(id)
                || HitSummonDefinition(id) is not null || IsReservationMinionEffect(id))) executable |= SkillExecutionCaps.Minion;
            else minionRefusal = id is "DarkPact" or "BodyswapAltX"
                ? "this skill uses minions in its cast/proxy recipe, not as a standalone minion executor"
                : "this skill has no minion summon executor";
        }
        if (SkillHasType(gem, 38) || skills.IsAura(effect))
        {
            data |= SkillExecutionCaps.Aura;
            if (id is not null && (AuraCatalog.Supported(id) || IsTemporaryAuraEffect(id) || IsSmite(effect)))
                executable |= SkillExecutionCaps.Aura;
            else if (id is not null && id.StartsWith("Vaal", StringComparison.Ordinal)
                && IsUnsupportedVaalEffectId(id, totem: false))
                auraRefusal = "this Vaal aura has no proxy/persistent aura executor";
            else if (skills.HasType(effect, "Banner"))
                auraRefusal = "banner aura is delivered through the banner placement executor";
            else if (placedKind.Mine)
                auraRefusal = "armed mine aura is delivered through the mine executor";
            else if (id is not null && (TotemAuras.ContainsKey(id) || id is "RejuvenationTotem" or "VaalRejuvenationTotem"))
                auraRefusal = "totem aura is delivered through the totem executor";
            else auraRefusal = "this skill's aura is delivered by its attack/proxy executor, not a persistent aura executor";
        }
        return new(data, executable, directRefusal, totemRefusal, trapRefusal, mineRefusal, triggerRefusal,
            brandRefusal, linkRefusal, minionRefusal, auraRefusal);
    }

    /// <summary>Refuses a data-compatible but server-unsupported proxy combination before cost and cooldown are spent,
    /// returning the capability reason. Direct casts and trigger admission have their own checks.</summary>
    public static string? SkillProxyCapabilityRefusal(Player player, int effect, ushort skillId)
    {
        var gem = SupportedSkill(player, skillId);
        if (gem.Effect != effect) return null;
        bool totemContext = gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0;
        var kind = PlacedKind(gem);
        if (!totemContext && !kind.Trap && !kind.Mine) return null;
        // Hot path (called from GemSkillInstanceDisabled on every living totem tick): check only the active proxy
        // context(s) instead of building the full 9-context profile and scanning the trigger registry.
        if (kind.Trap && PlacedExecutorRefusal(player, gem, mine: false) is { } trapRefusal)
            return trapRefusal;
        if (kind.Mine && PlacedExecutorRefusal(player, gem, mine: true) is { } mineRefusal)
            return mineRefusal;
        if (totemContext && TotemExecutorRefusal(player, gem) is { } totemRefusal)
            return totemRefusal;
        return null;
    }
}
