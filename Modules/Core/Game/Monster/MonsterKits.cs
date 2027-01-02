using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>
/// Cached multi-skill kits, on-death skill specs, Discharge charge scaling, and kin-death charge triggers for
/// ordinary Normal/Magic/Rare monsters (and shared helpers for uniques/bosses). Templates are cached per
/// <c>(Variety.Row, Level)</c> inside a <see cref="RuleTable{TKey, TValue}"/> so hot-path monster spawning stays O(kit)
/// without re-reading client tables or allocating skill graphs, and clears automatically on module reload.
/// </summary>
public static class MonsterKits
{
    public const int MaxOrdinaryKitSkills = 16;
    const double KinDeathChargeRadiusCells = 60.0;
    const string ParasiteSwarmEffect = "SummonParasitesOnDeath";
    const string Collector = "Metadata/Monsters/AbyssTwoLeague/Collector";
    const int CollectorDeathTrigger = 7742, CollectorLivingBlood = 5783;
    const int IcebearerDeathTrigger = 11918, IcebearerDeathCloud = 5722;

    /// <summary>Cached un-modded template for one <c>(Variety.Row, Level)</c>, including pre-built base
    /// <see cref="GrantedSkill"/> wire entries so unmodified spawns avoid per-skill stat-table rebuilds.</summary>
    public sealed record CachedKit(
        IReadOnlyList<MonsterKitSkill> BaseKit,
        IReadOnlyList<DeathSkillSpec> DeathSkills,
        IReadOnlyDictionary<uint, int> AuraStats,
        IReadOnlyList<ushort> AuraRows,
        bool HasMeleeFallback,
        IReadOnlyList<GrantedSkill>? BaseSkills = null,
        IReadOnlyList<MonsterKitSkill>? UnmoddedKit = null)
    {
        internal bool HasActorModifiers { get; } = BaseKit.Any(static skill => UsesActorModifiers(skill.Effect));
    }

    // These native actions read final speed or area stats derived from the actor's modifiers.
    internal static bool UsesActorModifiers(int effect) =>
        MonsterBlastRain(effect) || MonsterCombos.GuardConeArrow(effect) || Game.IsMonsterBladefall(effect);

    /// <summary>Pre-resolved on-death skill specification (Porcupine Goliath spine nova, death explosions, chilled/caustic ground, on-death curses).</summary>
    public sealed record DeathSkillSpec(
        int Effect,
        MonsterAttack BaseAttack,
        SkillCatalog.MonsterProjectileInfo? Projectile,
        double AreaRadius,
        MonsterGroundSpec? Ground,
        MonsterSkillUse? CurseUse,
        bool IsNovaProjectile,
        int ChancePct = 100);

    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int VarietyRow, byte Level, int FilterVersion, int ComboVersion, long CooldownVersion), CachedKit>> Cache = new();

    const int EyeSpawnerFleshCall = 3070;

    static readonly string[] ExcludedOrdinaryTokens =
    [
        "Spectre", "WhileSpectred", "EmptyAction", "Wait", "Taunt", "ChangeToStance",
        "ClaimSoldier", "ExecuteGeal", "SuicideExplosion", "Teleport", "Daemon",
        "MemoryGame", "Bond", "Mark", "Souls", "Emerge", "Retreat", "Burrow",
        "Impact", "Trigger", "NoEffects", "InAoE", "OutAoE", "Flee",
        "SpiderGodActivateLaser", "MapBoss", "Beacon",
    ];

    static bool IsGenericMelee(string? effectId) =>
        effectId is "Melee" or "MeleeAtAnimationSpeed" or "MeleeAtAnimationSpeedUnique" or "MeleeAtAnimationSpeedFireUnique";

    static bool IsExcludedOrdinaryEffect(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, string? id,
        bool comboParent = false)
    {
        if (effect < 0 || string.IsNullOrEmpty(id)) return true;
        if (SkillCatalog.ActionTypeId(effect) == "SuicideExplosion") return true;
        if (variety.Row == 5219 && effect == MonsterSkills.BlackguardTeleportStrike) return false;
        // AbyssTwoCollector.act has Melee and OffMelee, no SpellAreaOfEffect for an active ground cast.
        if (effect == CollectorLivingBlood && variety.Id == Collector) return true;
        if (effect == 2332 && variety.Row is 9559 or 9561) return false;
        if (effect == MonsterSkills.LegionProximityShieldEffect) return false;
        if (MonsterCandidateCues.IsInternalPayload(variety, effect)) return true;
        if (variety.Row == 8552 && effect == 955) return true;
        if (effect == MonsterSkills.BramblebackEnrage) return variety.Row != MonsterSkills.Brambleback;
        if (comboParent && MonsterCandidateCues.IsDirectCombo(variety, effect)) return false;
        if (Game.IsAttackHitSpell(catalog, effect) || Game.IsCycloneSpell(catalog, effect) || catalog.CastsOnDeath(effect) || effect != EyeSpawnerFleshCall && BossKits.IsDamageTakenTrigger(catalog, effect)
            || catalog.IsAura(effect) && !MonsterSkills.TemporaryExileAura(effect)
                && effect != Game.MonsterRejuvenationTotemEffect
            || (BossKits.IsUnsafeGenericTarget(effect) && MonsterSkills.AllyThornsRow(effect) == 0
                && !MonsterSkills.TargetsMonsterAlly(effect))
            || BossKits.IsMissingContactAnimationPool(catalog, variety, effect)
            || BossKits.IsMissingTransitionable(variety, effect))
            return true;
        if ((effect != EyeSpawnerFleshCall && catalog.HasType(effect, "Triggered")) || catalog.HasType(effect, "RemoteMined"))
            return true;
        // Skip skills flagged skill_unusable (they are script/death-only), combo parents included.
        if (catalog.EffectStats(effect, 1).Any(s => s.Item1 == Stat.SkillUnusable && s.Item2 != 0))
            return true;
        if (effect == MapVaultMechanism.DelayedBlastEffect && MapVaultMechanism.HasHidePair(variety)) return true;
        if (id == "DelayedBlastSpectre" || MonsterDirectedAttacks.Handles(effect))
            return false;
        // CageSpiderCycloneTriggerSandstorms is the Cyclone itself, not the spell that it triggers.
        if (MonsterSkills.IsCyclone(effect) && catalog.EffectStats(effect, 1).Any(s => s is (Stat.CycloneHasTriggeredSkill, not 0)))
            return false;
        // A bound EmptyAction* combo parent is a castable combo opener; one without a combo plays as it did before.
        // Its children leave the kit in BuildTemplate, and only once the parent has built.
        if (comboParent)
            return false;
        if (id.StartsWith("GS", StringComparison.Ordinal) || id.StartsWith("GT", StringComparison.Ordinal)
            || id.StartsWith("EAS", StringComparison.Ordinal) || id.StartsWith("GA", StringComparison.Ordinal))
            return true;
        for (int i = 0; i < ExcludedOrdinaryTokens.Length; i++)
            if (id.Contains(ExcludedOrdinaryTokens[i], StringComparison.Ordinal)
                && (ExcludedOrdinaryTokens[i] != "Taunt" || variety.Row != 451 || effect != 224)
                && (ExcludedOrdinaryTokens[i] != "Mark" || MonsterSkills.MonsterMark(effect) == 0)) return true;
        return false;
    }

    /// <summary>Returns the cached template for <paramref name="variety"/> at <paramref name="level"/> (built once per
    /// catalog load and cleared automatically on module reload).</summary>
    public static CachedKit TemplateFor(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(player);
        var map = Cache.GetValue(catalog, static _ => new ConcurrentDictionary<(int, byte, int, int, long), CachedKit>());
        var key = (variety.Row, level, MonsterKitHooks.EffectFilterVersion, MonsterKitHooks.ComboProviderVersion,
            SkillCatalog.CooldownHookRevision);
        return map.GetOrAdd(key, _ => BuildTemplate(player, catalog, variety, level));
    }

    /// <summary>Returns the actor's <see cref="GrantedSkill"/> list for an ordinary kit, reusing pre-built base skills
    /// from <see cref="CachedKit.BaseSkills"/> for every slot whose wire-visible fields (speed, projectile count,
    /// variation, flags) match the un-modded template. Zero allocations on unmodified Normal spawns.</summary>
    public static IReadOnlyList<GrantedSkill> SkillsForOrdinary(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<MonsterKitSkill> kit) => SkillsForOrdinary(player, variety, level, kit, null);

    internal static IReadOnlyList<GrantedSkill> SkillsForOrdinary(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<MonsterKitSkill> kit, MonsterModEffects? effects)
    {
        var template = TemplateFor(player, variety, level);
        if (template.HasActorModifiers && effects is not null)
            return BossKits.SkillsOf(player, variety, level, kit, effects);
        var unmodded = template.UnmoddedKit ?? template.BaseKit;
        if (template.BaseSkills is not { } baseSkills || baseSkills.Count != kit.Count || unmodded.Count != kit.Count)
            return BossKits.SkillsOf(player, variety, level, kit);
        if (ReferenceEquals(kit, unmodded))
            return baseSkills;

        bool allSame = true;
        for (int i = 0; i < kit.Count; i++)
            if (!SameWireSkill(kit[i], unmodded[i])) { allSame = false; break; }
        if (allSame) return baseSkills;

        var catalog = SkillsFor(player);
        var skills = new List<GrantedSkill>(kit.Count);
        for (int i = 0; i < kit.Count; i++)
        {
            var entry = kit[i];
            if (SameWireSkill(entry, unmodded[i]))
            {
                skills.Add(baseSkills[i]);
                continue;
            }
            int effectLevel = catalog.MaxLevelAt(entry.Effect, level);
            var stats = MonsterActionSkillStats(player, entry.Effect, effectLevel, entry.Attack);
            if (catalog.FindByRow((ushort)(0x4000 + i), entry.Effect, effectLevel, stats) is { } granted)
                skills.Add(granted);
        }
        return skills;
    }

    static bool SameWireSkill(MonsterKitSkill a, MonsterKitSkill b) =>
        a.Effect == b.Effect
        && a.Attack.SkillId == b.Attack.SkillId
        && a.Attack.Seconds == b.Attack.Seconds
        && a.Attack.Range == b.Attack.Range
        && a.Attack.Spell == b.Attack.Spell
        && a.Attack.DualWielding == b.Attack.DualWielding
        && a.Attack.InPlace == b.Attack.InPlace
        && a.Attack.Proxy == b.Attack.Proxy
        && a.Attack.Ranged == b.Attack.Ranged
        && (a.Attack.Projectile is not null) == (b.Attack.Projectile is not null)
        && a.Attack.Projectile?.Count == b.Attack.Projectile?.Count
        && a.Attack.Projectile?.Variation == b.Attack.Projectile?.Variation
        && (a.Attack.Spell || SameAttackDamage(a.Attack.Damage, b.Attack.Damage));

    static bool SameAttackDamage(DamagePacket a, DamagePacket b)
    {
        if (ReferenceEquals(a, b)) return true;
        var pa = a[DamageType.Physical];
        var pb = b[DamageType.Physical];
        var ca = a[DamageType.Chaos];
        var cb = b[DamageType.Chaos];
        return (int)Math.Floor(pa.Min) == (int)Math.Floor(pb.Min)
            && (int)Math.Floor(pa.Max) == (int)Math.Floor(pb.Max)
            && (int)Math.Floor(ca.Min) == (int)Math.Floor(cb.Min)
            && (int)Math.Floor(ca.Max) == (int)Math.Floor(cb.Max)
            && (int)Math.Floor(a.MinTotal) == (int)Math.Floor(b.MinTotal)
            && (int)Math.Floor(a.MaxTotal) == (int)Math.Floor(b.MaxTotal);
    }

    /// <summary>Builds a modded multi-skill kit for an ordinary hostile monster, or empty if the variety only has a
    /// single plain attack matching <paramref name="defaultEffect"/> (which stays on the fast single-attack path).</summary>
    public static (IReadOnlyList<MonsterKitSkill> Kit, IReadOnlyDictionary<uint, int> AuraStats, IReadOnlyList<ushort> AuraRows)
        ForOrdinary(Player player, MonsterCatalog.Variety variety, byte level, int defaultEffect, MonsterModEffects mods,
            double mapBossDamage = 1.0, bool applyAuraStats = true)
    {
        var template = TemplateFor(player, variety, level);
        if (template.BaseKit.Count == 0 || (template.BaseKit.Count == 1 && template.BaseKit[0].Effect == defaultEffect
            && !IsIncursionPipe(variety) && !IsCarnagePillarBoneSpire(variety, defaultEffect)
            && template.BaseKit[0].Attack.Use is null && template.BaseKit[0].Attack.ComboSteps is null))
            return ([], template.AuraStats, template.AuraRows);
        var effectiveMods = applyAuraStats && template.AuraStats.Count > 0 ? mods.Combine(template.AuraStats) : mods;
        if (effectiveMods.Ids.Count == 0 && mapBossDamage == 1.0 && template.UnmoddedKit is { } unmodded)
            return (unmodded, template.AuraStats, template.AuraRows);
        return (ApplyMods(template.BaseKit, effectiveMods, level, mapBossDamage), template.AuraStats, template.AuraRows);
    }

    /// <summary>Instantiates a cached kit with a live monster's <see cref="MonsterModEffects"/> (speed, damage,
    /// additional projectiles, AoE scaling) in O(kit.Count) without touching client tables.</summary>
    internal static IReadOnlyList<MonsterKitSkill> ApplyMods(IReadOnlyList<MonsterKitSkill> baseKit, MonsterModEffects mods,
        byte level, double mapBossDamage, bool nativeConverted = false)
    {
        var result = new MonsterKitSkill[baseKit.Count];
        int extraProj = mods.AdditionalProjectiles;
        double aoeScale = mods.AreaScaleFactor;
        for (int i = 0; i < baseKit.Count; i++)
        {
            var entry = baseKit[i];
            var atk = entry.Attack;
            if (atk.ComboSteps is { Count: > 0 })
            {
                result[i] = entry with
                {
                    Attack = MonsterCombos.ScaleComboAttack(atk, mods,
                        c => ApplyModToAttack(c, mods, level, mapBossDamage, extraProj, aoeScale, nativeConverted))
                };
                continue;
            }
            result[i] = entry with
            {
                Attack = ApplyModToAttack(atk, mods, level, mapBossDamage, extraProj, aoeScale, nativeConverted)
            };
        }
        return result;
    }

    static MonsterAttack ApplyModToAttack(MonsterAttack atk, MonsterModEffects mods, byte level, double mapBossDamage,
        int extraProj, double aoeScale, bool nativeConverted)
    {
        var damage = atk.Damage;
        if (!damage.IsZero)
        {
            if (mapBossDamage != 1.0) damage = damage.Scale(mapBossDamage);
            damage = nativeConverted
                ? mods.Hit(damage, level, skillPhysicalToFire: 0, skillPhysicalToCold: 0, skillPhysicalToLightning: 0)
                : mods.Hit(damage, level, atk.SkillPhysicalToFire, atk.SkillPhysicalToCold, atk.SkillPhysicalToLightning);
        }
        double seconds = atk.Summon is { KeepsAttack: false } ? atk.Seconds : mods.AttackSeconds(atk.Seconds, atk.Spell);
        var proj = atk.Projectile;
        if (proj is not null && (extraProj > 0 || aoeScale != 1.0))
        {
            int nextCount = Math.Max(1, proj.Count) + extraProj;
            double nextSpread = nextCount > 1 && proj.SpreadRadians == 0 ? 0.45 : proj.SpreadRadians;
            proj = proj with
            {
                Count = nextCount,
                SpreadRadians = nextSpread,
                AreaRadius = proj.AreaRadius > 0 ? proj.AreaRadius * aoeScale : proj.AreaRadius,
            };
        }
        return atk with
        {
            Damage = damage,
            SkillPhysicalToFire = nativeConverted ? 0 : atk.SkillPhysicalToFire,
            SkillPhysicalToCold = nativeConverted ? 0 : atk.SkillPhysicalToCold,
            SkillPhysicalToLightning = nativeConverted ? 0 : atk.SkillPhysicalToLightning,
            AreaRadius = atk.Effect == ExpeditionEgg ? atk.AreaRadius * aoeScale : atk.AreaRadius,
            Seconds = Math.Max(0.25, seconds),
            Range = atk.Spell && atk.Ranged && atk.Summon is null ? atk.Range * MonsterSpellReachFactor(mods) : atk.Range,
            Projectile = proj,
        };
    }

    internal static double NativeCooldown(Player player, int effect, byte level)
    {
        var catalog = SkillsFor(player);
        return catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d;
    }

    static CachedKit BuildTemplate(Player player, SkillCatalog catalog, MonsterCatalog.Variety variety, byte level)
    {
        var effects = variety.GrantedEffects;
        if (effects is not { Count: > 0 })
            return new([], [], EmptyStats, [], false);

        var (auraStats, auraRows) = MonsterSkills.Auras(catalog, variety, level);
        var daemonEffects = DeathDaemons.TryGetValue(variety.Id, out var daemon) && Monsters.Find(daemon)?.GrantedEffects is { } d ? d : [];
        var deathSkills = BuildDeathSkills(player, catalog, variety, level, [.. effects, .. daemonEffects], daemonEffects);

        // Single-effect plain attacks stay on the fast single-attack path; utility/corpse/combo single-effect monsters still build a kit.
        if (effects.Count == 1 && !IsCarnagePillarBoneSpire(variety, effects[0])
            && MonsterSkills.UseOf(catalog, effects[0], level) is null
            && !MonsterCombos.HasCombo(catalog, variety, effects[0]))
            return new([], deathSkills, auraStats, auraRows, false);

        // Classify usable effects into priority buckets:
        //   0 = primary iconic caster/ranged/trap/summon/totem offensive skill (beats generic Melee!)
        //   1 = generic melee fallback (Melee / MeleeAtAnimationSpeed)
        //   2 = signature specials: movement attacks (Shield Charge, Leap Slam, Flicker Strike, Whirling Blades),
        //       curses, rally/buffs (MassFrenzy, MassPower, Enduring Cry, Molten Shell, Lightning Thorns), Discharge
        var primaries = new List<(int Priority, MonsterKitSkill Skill)>();
        MonsterKitSkill? meleeFallback = null;
        var seen = new HashSet<int>();
        var comboChildIds = new Dictionary<int, ushort>();

        foreach (int effect in effects)
        {
            if (!seen.Add(effect)) continue;
            string? id = catalog.EffectId(effect);
            if (KaruiDashSlam.Handles(variety, effect))
            {
                var dash = KaruiDashSlam.Build(player, variety, level, 0x4000);
                primaries.Add((1, new MonsterKitSkill(effect, dash,
                    NativeCooldown(player, effect, level))));
                continue;
            }
            if (ScorpionBackstab.Handles(variety, effect))
            {
                primaries.Add((2, new MonsterKitSkill(effect, ScorpionBackstab.Build(player, variety, level, effect, 0x4000),
                    NativeCooldown(player, effect, level))
                {
                    ContinuationOnly = effect == ScorpionBackstab.Strike,
                }));
                continue;
            }
            if (SinPurgerGroundBeams.Handles(variety, effect))
            {
                var cast = SinPurgerGroundBeams.Build(player, variety, level, 0x4000);
                primaries.Add((1, new MonsterKitSkill(effect, cast,
                    NativeCooldown(player, effect, level))));
                continue;
            }
            if (DropBearAmbush.Handles(variety, effect))
            {
                var fall = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                primaries.Add((2, new MonsterKitSkill(effect, fall with { Effect = effect }, 0) { ContinuationOnly = true }));
                continue;
            }
            if (effect == MonsterSkills.BirdmanConsumeCorpse)
            {
                primaries.Add((2, MonsterSkills.BirdmanCorpseSkill(player, variety, level, 0x4000)));
                continue;
            }
            if (MonsterKitHooks.HasEffectFilters && !MonsterKitHooks.AllowEffect(variety, effect, id)) continue;
            if (IsCarnagePillarBoneSpire(variety, effect))
            {
                var spire = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                primaries.Add((2, new(effect, spire with { Effect = effect, Ranged = true, StationaryAttack = true },
                    NativeCooldown(player, effect, level))));
                continue;
            }
            if (variety.Row == 9262 && effect == ExpeditionIceQuake)
            {
                var quake = BuildExpeditionIceQuake(player, variety, level, 0x4000);
                primaries.Add((2, new(effect, quake, NativeCooldown(player, effect, level))));
                continue;
            }
            if (BossKits.IsStagedCast(variety, effect))
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
                if (BossKits.Shaped(player, variety, level, effect, raw) is { } cast)
                    primaries.Add((effect == ExpeditionOrb ? 1 : 2, new(effect, cast, NativeCooldown(player, effect, level))));
                continue;
            }
            bool comboParent = effect != MonsterSkills.BramblebackEnrage && MonsterCombos.HasCombo(catalog, variety, effect);
            if (variety.Row == 6869 && effect == IncursionSummonPipe || IsIncursionPipe(variety) && effect == IncursionPipeSpark)
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                if (BuildIncursionPipeSkill(player, variety, level, effect, raw) is { } pipe)
                    primaries.Add((0, new MonsterKitSkill(effect, pipe,
                        catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (variety.Row == 10652 && effect == PitAbominationCrystal)
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                var cast = raw with
                {
                    Effect = effect, Seconds = PitAbominationChargeSeconds, Range = 45,
                    Ranged = true, StationaryAttack = true, Damage = DamagePacket.Empty,
                };
                primaries.Add((2, new MonsterKitSkill(effect, cast,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (UsesPitSerpentCrystals(variety, effect))
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                var cast = raw with
                {
                    Effect = effect, Seconds = effect == PitSerpentSummon ? 1.5 : PitSerpentSpinSeconds,
                    Range = 55, Ranged = true, StationaryAttack = true, Damage = DamagePacket.Empty,
                };
                primaries.Add((2, new MonsterKitSkill(effect, cast,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (variety.Row == 10667 && effect is PitStriderLightningToss or PitStriderSpear or PitStriderBolt)
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
                if (effect == PitStriderLightningToss)
                    primaries.Add((2, new MonsterKitSkill(effect, raw with
                    {
                        Seconds = PitStriderTossSeconds, Range = 50, Ranged = true, StationaryAttack = true,
                        Damage = DamagePacket.Empty,
                    }, catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                else if (effect == PitStriderSpear && BossKits.ArtShot(catalog, effect, level) is { } spear)
                    primaries.Add((2, new MonsterKitSkill(effect, raw with
                    {
                        Projectile = spear with { Lobbed = true, Count = 1 },
                        Release = new("spear_throw_01", .652567 / 1.5,
                            new ContactPoint(-6.49795f, -89.6237f, -112.186f).Scaled(variety.ModelScale), false),
                    }, 0) { ContinuationOnly = true }));
                else if (effect == PitStriderBolt)
                    primaries.Add((2, new MonsterKitSkill(effect, raw, 0) { ContinuationOnly = true }));
                continue;
            }
            if (UsesPitStriderBlades(variety, effect))
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                var cast = raw with
                {
                    Effect = effect, Seconds = effect == PitStriderStab ? 4.666 : 3.333,
                    Range = effect == PitStriderStab ? 50 : 60,
                    Ranged = true, StationaryAttack = true, Damage = DamagePacket.Empty,
                };
                primaries.Add((2, new MonsterKitSkill(effect, cast,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (variety.Row == 10665 && effect is FungoidArtillery or FungoidImpact)
            {
                var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
                if (effect == FungoidArtillery)
                {
                    var cannon = BossKits.Shaped(player, variety, level, effect, attack);
                    if (cannon is not null)
                        primaries.Add((0, new MonsterKitSkill(effect, cannon,
                            catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                }
                else
                {
                    int radius = ClientTables.TableOrNull("GeometryAttack")?.Row(1311)?.Int("__col6") ?? 10;
                    primaries.Add((2, new MonsterKitSkill(effect, attack with { AreaRadius = radius, Spell = true }, 0)
                        { ContinuationOnly = true }));
                }
                continue;
            }
            if (UsesPitCrystalBreath(variety, effect) || UsesPitPrimordialLeap(variety, effect))
            {
                bool leap = effect == PitPrimordialLeap;
                var form = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
                {
                    Effect = effect, Seconds = leap ? PitPrimordialLeapSeconds : 2,
                    Ranged = true, Range = 45, StationaryAttack = true,
                };
                primaries.Add((2, new MonsterKitSkill(effect, form,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (UsesBreachDemonFlame(variety, effect) || UsesBreachDemonFireballs(variety, effect))
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
                if (BossKits.Shaped(player, variety, level, effect, raw) is { } shapedDemonAttack)
                    primaries.Add((2, new MonsterKitSkill(effect, shapedDemonAttack,
                        catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (IsBreachPaleDashSkill(variety, effect))
            {
                primaries.Add((2, BuildBreachPaleDash(player, variety, level, effect)));
                continue;
            }
            if (UsesBreachSniperLaser(variety, effect) || UsesBreachSpikerBarrage(variety, effect))
            {
                var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000);
                var cast = BossKits.Shaped(player, variety, level, effect, attack) ?? attack;
                primaries.Add((2, new MonsterKitSkill(effect, cast with { Effect = effect },
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)));
                continue;
            }
            if (HarvestChieftainStrike.Handles(variety, effect))
            {
                if (HarvestChieftainStrike.Build(player, variety, level, effect) is { } strike)
                    primaries.Add((1, strike));
                continue;
            }
            if (HarvestSquidBarrage.Handles(variety, effect))
            {
                if (HarvestSquidBarrage.Build(player, variety, level, effect) is { } barrage)
                    primaries.Add((1, barrage));
                continue;
            }
            if (HarvestHatchlingBurrow.Handles(variety, effect))
            {
                primaries.Add((1, HarvestHatchlingBurrow.Build(player, variety, level, effect)));
                continue;
            }
            if (HarvestHoundBreath.Handles(variety, effect))
            {
                primaries.Add((1, HarvestHoundBreath.Build(player, variety, level, effect)));
                continue;
            }
            if (HarvestSpikebackBarrage.Handles(variety, effect))
            {
                if (HarvestSpikebackBarrage.Build(player, variety, level, effect) is { } spike)
                    primaries.Add((1, spike));
                continue;
            }
            if (HarvestVultureSwarm.Handles(variety, effect))
            {
                if (effect == HarvestVultureSwarm.Cast)
                    primaries.Add((1, HarvestVultureSwarm.Build(player, variety, level)));
                continue;
            }
            if (HarvestDevourerRing.Handles(variety, effect))
            {
                if (HarvestDevourerRing.Build(player, variety, level, effect) is { } ring)
                    primaries.Add((1, ring));
                continue;
            }
            if (HarvestIguanaBreath.Handles(variety, effect))
            {
                primaries.Add((1, HarvestIguanaBreath.Build(player, variety, level, effect)));
                continue;
            }
            if (HarvestLanternSporeBlast.Handles(variety, effect))
            {
                primaries.Add((1, HarvestLanternSporeBlast.Build(player, variety, level, effect)));
                continue;
            }
            if (IsExcludedOrdinaryEffect(catalog, variety, effect, id, comboParent)) continue;
            // Granted to the client, never chosen: the variety's corpse skill casts it (MonsterSkills.CastOnConsume).
            if (MonsterSkills.CastOnConsume(catalog, effects, effect))
            {
                var triggered = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
                primaries.Add((5, new MonsterKitSkill(effect, triggered, 0) { ContinuationOnly = true }));
                continue;
            }
            // No consume path takes it (CastOnConsume above found no corpse skill): never an ordinary move.
            if (MonsterSkills.WaitsForCorpseConsume(catalog, effect)) continue;

            if (DefiledExtractorSawblade.Handles(variety, effect))
            {
                if (DefiledExtractorSawblade.Build(player, variety, level) is { } saw)
                    primaries.Add((0, new(effect, saw, DefiledExtractorSawblade.Cooldown(catalog, level))));
                continue;
            }

            // 0. S3 EmptyAction* combo parent (fires bound children on clip events via 0x1ce / 0x2bb); one whose combo
            // does not build plays as any other skill.
            if (comboParent)
            {
                int comboLvl = catalog.MaxLevelAt(effect, level);
                double comboCd = catalog.CooldownMs(effect, comboLvl) / 1000d;
                if (MonsterCombos.BuildParentAttack(player, variety, level, effect, 0x4000, comboChildIds) is { } comboAttack)
                {
                    // Cap ordinary non-projectile spell combos (e.g. Disruptor's EASHeistScienceUnarmedGasTime ->
                    // EDSHeistScienceUnarmedGas) to the same on-screen reach limit applied to direct spells below,
                    // instead of inheriting the child spell's raw 105-135 cell aggro-range action distance.
                    if (!MonsterCandidateCues.IsBurstCascade(effect) && !MonsterCandidateCues.IsSentinelCascade(effect)
                        && comboAttack is { Ranged: true, Range: > 45, ComboSteps: { Count: > 0 } steps }
                        && (comboAttack.Spell || steps.All(static s => s.ChildAttack.Spell))
                        && steps.All(static s => s.ChildAttack.Projectile is null && s.ChildAttack.Summon is null))
                        comboAttack = comboAttack with { Range = 32 };
                    if (effect != MonsterCandidateCues.SewerCascade && !MonsterCandidateCues.IsSentinelCascade(effect))
                        comboCd = Math.Max(comboCd, Math.Max(comboAttack.Seconds + 1.5, 4.0));
                    primaries.Add((1, new MonsterKitSkill(effect, comboAttack, comboCd)));
                    continue;
                }
                if (IsExcludedOrdinaryEffect(catalog, variety, effect, id)) continue;
            }

            // 1. Utility / Movement / Curse / Self-buff / Rally / Corpse detonation skills (MonsterSkills.UseOf)
            if (MonsterSkills.UseOf(catalog, effect, level) is { } use)
            {
                // Skip non-rally, non-curse, non-travel, non-corpse self-buffs that have no stats and no buff icon.
                if (use.Shape == MonsterSkillShape.Self && use.RallyCharge is null && use.BuffRow == 0 && use.Stats.Count == 0)
                    continue;

                int effectLevel = catalog.MaxLevelAt(effect, level);
                double cooldown = catalog.CooldownMs(effect, effectLevel) / 1000d;
                var built = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
                // Its name reads as a summon of skeletons; it only stands up bodies that lie there.
                if (MonsterSkills.IsNecromancerRevive(effect)) built = built with { Summon = null };
                if (use.Shape == MonsterSkillShape.Corpse && !Game.IsNonPlayerOffering(effect)
                    && (built.Summon is not null
                    || (built.Damage.IsZero && !MonsterSkills.HasCorpseExplosionLifeDamage(catalog, effect, level)
                        && effect != MonsterSkills.RevenantReviveUndead && !MonsterSkills.IsNecromancerRevive(effect))))
                    continue;

                // Ensure signature travel attacks (Shield Charge, Leap Slam, Flicker Strike, Whirling Blades) have
                // proper range gating and cooldowns so packs engage dynamically without spamming movement every swing.
                double reach = use.Shape == MonsterSkillShape.Travel ? MonsterSkills.TravelReach
                    : use.Shape is MonsterSkillShape.Curse or MonsterSkillShape.Corpse or MonsterSkillShape.TargetDebuff
                        ? Math.Max(built.Range, Math.Min(variety.AggroRange, 45))
                        : Math.Max(variety.AggroRange, built.Range);
                double minRange = use.Shape == MonsterSkillShape.Travel ? MonsterSkills.TravelMinRange : use.MinRange;
                if (use.Shape == MonsterSkillShape.Travel)
                {
                    if (BossKits.AreaRadius(catalog, effect, level) is > 0 and var areaR)
                        built = built with { AreaRadius = areaR };
                    else if (id is not null && id.Contains("LeapSlam", StringComparison.Ordinal))
                        built = built with { AreaRadius = 15 };
                    if (effect != MonsterSkills.BramblebackEnragedLeap || variety.Row != MonsterSkills.Brambleback)
                        cooldown = Math.Max(cooldown, 5.0);
                }
                else if (use.Shape == MonsterSkillShape.Corpse)
                {
                    cooldown = Math.Max(cooldown, 3.0);
                }
                else if (use.RallyCharge is not null)
                {
                    cooldown = Math.Max(cooldown, 8.0);
                }
                else if (use.Shape == MonsterSkillShape.Curse)
                {
                    cooldown = Math.Max(cooldown, 8.0);
                }
                else
                {
                    cooldown = Math.Max(cooldown, use.Seconds + 3.0);
                }

                if (MonsterSkills.UseNativeCooldown(effect)) cooldown = NativeCooldown(player, effect, level);
                var attack = built with { Use = use with { MinRange = minRange }, Range = reach };
                int prio = use.RallyCharge is not null ? 2 : use.Shape == MonsterSkillShape.Corpse ? 2 : use.Shape == MonsterSkillShape.Curse ? 3 : 4;
                primaries.Add((prio, new MonsterKitSkill(effect, attack, cooldown)));
                continue;
            }

            // 2. Direct offensive / summon / trap / totem skills
            if (MonsterSkills.IsCorpseSkill(effect)) continue;
            if (!(catalog.IsAttack(effect) || catalog.IsSpell(effect) || catalog.IsProjectile(effect))
                && effect is not (BossSummons.SummonEyeEffect or ParasiteTreeSummonEffect)) continue;

            int lvl = catalog.MaxLevelAt(effect, level);
            double cd = catalog.CooldownMs(effect, lvl) / 1000d;
            cd = Math.Max(cd, MonsterStormOrbCooldown(effect, GolemData.Skill(catalog, effect, level).Stats));
            var rawAttack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect };
            if (effect == ParasiteTreeSummonEffect && rawAttack.Summon is null) continue;
            if (rawAttack.Damage.IsZero && rawAttack.Projectile is null && rawAttack.Summon is null && rawAttack.Ground is null
                && MonsterCombos.GeometryTriggerChildEffect(catalog, effect) is int geoChild)
            {
                var subRaw = BossKits.AttackFor(player, variety, level, geoChild, 0x4000) with { Effect = geoChild };
                if (!subRaw.Damage.IsZero || subRaw.Projectile is not null || subRaw.Summon is not null || subRaw.Ground is not null)
                    rawAttack = subRaw with { Effect = effect };
            }

            // Generic melee fallback: keep separately so iconic spells/ranged/summons win slot 0.
            if (IsGenericMelee(id))
            {
                // Bow/wand varieties whose melee row is actually their ranged weapon attack keep Ranged = true.
                if (variety.RangedWeapon && catalog.IsAttack(effect))
                    rawAttack = rawAttack with { Ranged = true, Range = Math.Max(variety.AttackRange, 35) };
                meleeFallback ??= new MonsterKitSkill(effect, rawAttack, 0);
                continue;
            }

            // A delayed spark's cast leaves its daemon's nova (DelayedSparks.cs), so it stays, even when the cast
            // itself has no hit (the Atlas uber's 7810 has no spell damage). The area shape below keeps it off the
            // melee path, which returns before that call.
            bool spark = SparkSummonOf(variety, effect) is not null;

            // Shape the skill using BossKits.Shaped (handles traps, totems, summons, projectiles, areas, chains).
            MonsterAttack? shaped;
            if (IsSandwornFrostBlades(variety, effect) || IsOrdinaryMoltenStrike(variety, effect))
                shaped = rawAttack;
            else if (rawAttack.Summon is { Effect: >= 0 } totem)
            {
                if (BossKits.BodyAttack(player, Monsters.Find(totem.Variety.ToString()), level, totem.Effect, 0x4000) is null)
                    continue;
                shaped = rawAttack;
                cd = Math.Max(cd, Math.Max(totem.CooldownSeconds, 8.0));
            }
            else if (rawAttack.Summon is not null)
            {
                shaped = effect == BossSummons.SummonEyeEffect
                    ? rawAttack with { Range = Math.Max(rawAttack.Range, Math.Min(variety.AggroRange, 45)) }
                    : rawAttack;
                cd = Math.Max(cd, rawAttack.Summon.CooldownSeconds);
                if (effect != ParasiteTreeSummonEffect) cd = Math.Max(cd, 6.0);
            }
            else
            {
                shaped = BossKits.Shaped(player, variety, level, effect, rawAttack);
                if (shaped is null && rawAttack.Spell && (spark || !rawAttack.Damage.IsZero)
                    && !catalog.HasType(effect, "ProjectilesFromUser"))
                {
                    // Non-projectile monster spells without an explicit Area tag (e.g. SeaWitchScreech) land as an area hit.
                    shaped = rawAttack with { AreaRadius = 16, Range = Math.Min(variety.AggroRange, 28) };
                }
            }
            if (shaped is null || !spark && !BossKits.Acts(shaped)) continue;

            // Cap unmodified ranged spell reach to on-screen distance (consistent with Monsters.MonsterSpellReach).
            bool selfBurn = SkillCatalog.ActionTypeId(effect) is "RighteousFire" or "InvisibleFire";
            if (selfBurn && shaped.AreaRadius > 0)
                shaped = shaped with { AreaAtSelf = true, Range = shaped.AreaRadius, Ranged = false };
            else if (!MonsterStormOrb(effect) && shaped.Spell && shaped.Ranged && shaped.Summon is null && shaped.Range > 45)
                shaped = shaped with { Range = Math.Min(shaped.Range, shaped.Projectile is not null ? 45 : 32) };

            if (effect == EyeSpawnerFleshCall)
            {
                int threshold = BossKits.DamageTakenThreshold(catalog, effect, lvl);
                if (threshold > 0)
                    primaries.Add((5, new MonsterKitSkill(effect, shaped, cd)
                    {
                        TriggerThreshold = threshold,
                        TriggerTracksDot = GolemData.Skill(catalog, effect, level).Stats.GetValueOrDefault(Stat.CastOnDamageTakenAlsoTracksDot) != 0,
                    }));
            }
            else if (effect == ExileFrostWallEffect)
            {
                primaries.Add((2, new MonsterKitSkill(effect, shaped, Math.Max(8, cd))));
            }
            else if (shaped.IsDischarge)
            {
                cd = Math.Max(cd, 4.0);
                primaries.Add((2, new MonsterKitSkill(effect, shaped, cd)));
            }
            else if (selfBurn)
            {
                // Self-centered burning pulse (e.g. WickerManRighteousFire): only fires inside its own radius on a
                // cooldown so Wicker Men close in and swing WickerManMoltenStrike rather than spamming AoE nukes.
                cd = Math.Max(cd, 2.5);
                primaries.Add((2, new MonsterKitSkill(effect, shaped, cd)));
            }
            else if (shaped.Summon is not null || shaped.Trap is not null)
            {
                if (shaped.Trap is not null) cd = Math.Max(cd, 4.0);
                primaries.Add((1, new MonsterKitSkill(effect, shaped, cd)));
            }
            else if (shaped.Ranged || shaped.Spell || shaped.Projectile is not null || shaped.AreaRadius > 0)
            {
                // Iconic zero-cooldown or short-cooldown caster/ranged primary skill (Spark, Arc, Flamebearer,
                // Fireball, Split Arrow, Burning Arrow, Caustic Arrow, Delayed Blast, Shock Nova, etc.)!
                primaries.Add((0, new MonsterKitSkill(effect, shaped, Math.Max(0, cd))));
            }
            else
            {
                // Non-generic melee attack (Cleave, Ground Slam, Puncture, Molten Strike, etc.)
                primaries.Add((1, new MonsterKitSkill(effect, shaped, Math.Max(0, cd))));
            }
        }

        // A built combo parent fires its children from its clip events: they leave the kit (they stay registered in
        // 0x2bb for 0x1ce). A child whose parent did not build keeps its own slot.
        HashSet<int>? bound = null;
        foreach (var (_, skill) in primaries)
            if (skill.Attack.ComboSteps is { } steps)
                foreach (var step in steps)
                    if (step.Dispatch != MonsterComboDispatch.ParentArea)
                        (bound ??= []).Add(step.ChildEffect);
        if (bound is not null)
        {
            primaries.RemoveAll(p => bound.Contains(p.Skill.Effect));
            if (meleeFallback is not null && bound.Contains(meleeFallback.Effect)) meleeFallback = null;
        }

        if (primaries.Count == 0)
            return new([], deathSkills, auraStats, auraRows, meleeFallback is not null);

        primaries.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));

        // Assemble final kit with sequential 0x4000+i SkillIds.
        // If the monster has an iconic ranged/caster primary (Priority == 0 and no cooldown, or Trap/Summon),
        // put it FIRST (ahead of generic MeleeAtAnimationSpeed) so casters/archers lead with their signature skill!
        // If the monster is a melee + movement/special archetype (e.g. Rhoa = Melee + ShieldCharge, Goatman = Melee +
        // LeapSlam, Grappler = Melee + FlickerStrike + Discharge), put Melee at slot 0 and specials after it!
        bool hasPrimaryOffensive = primaries[0].Priority == 0;
        var ordered = new List<MonsterKitSkill>(Math.Min(MaxOrdinaryKitSkills, primaries.Count + (meleeFallback is not null ? 1 : 0)));

        if (!hasPrimaryOffensive && meleeFallback is not null)
            ordered.Add(meleeFallback);

        foreach (var (_, skill) in primaries)
        {
            if (ordered.Count >= MaxOrdinaryKitSkills - (hasPrimaryOffensive && meleeFallback is not null ? 1 : 0))
                break;
            ordered.Add(skill);
        }

        if (hasPrimaryOffensive && meleeFallback is not null && ordered.Count < MaxOrdinaryKitSkills)
            ordered.Add(meleeFallback);

        // Only use a multi-skill kit if we actually have >= 2 distinct skills OR if our single chosen iconic skill
        // differs from what single-attack MavenNucleus.CombatEffect would pick (e.g. Voidbearer / Blackguard Mage).
        var finalKit = new MonsterKitSkill[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            ushort sid = (ushort)(0x4000 + i);
            var entry = ordered[i];
            var (minRange, cdGroup) = BossKits.KitSkillConstraints(catalog, entry.Effect, level, entry.Attack.Range);
            finalKit[i] = entry with
            {
                Attack = WithOrdinaryWeaponShot(player, variety, level, entry.Attack with { SkillId = sid }),
                MinRange = Math.Max(entry.MinRange, minRange),
                CooldownGroup = entry.CooldownGroup != 0 ? entry.CooldownGroup : cdGroup,
            };
        }

        // Pre-build base GrantedSkill wire records once per (Variety.Row, Level) for H4 zero-alloc Normal spawning.
        // Strictly 1:1 with finalKit (BossKits.SkillsOf invariant); S3 0x4400+ children are appended by MonsterCombos.WithChildSkills.
        // The kit as an unmodded spawn gets it: ApplyMods rounds the hit (MonsterModEffects.Hit) as main always did.
        var unmoddedKit = finalKit.Length > 0 ? ApplyMods(finalKit, MonsterModEffects.None, level, 1.0) : finalKit;
        var baseSkills = finalKit.Length > 0 ? BossKits.SkillsOf(player, variety, level, unmoddedKit) : [];
        return new(finalKit, deathSkills, auraStats, auraRows, meleeFallback is not null, baseSkills, unmoddedKit);
    }

    static readonly IReadOnlyDictionary<uint, int> EmptyStats = new Dictionary<uint, int>();

    // ---- CastsOnDeath resolution & execution -------------------------------------------------------------------------

    static bool IsKamikazeSuicideEffect(int effect, string? id) =>
        id is not null && (id.Contains("SuicideExplosion", StringComparison.Ordinal)
            || SkillCatalog.ActionTypeId(effect) == "SuicideExplosion")
        && !id.Contains("SuicideExplosionSelf", StringComparison.Ordinal)
        && !id.Contains("Daemon", StringComparison.Ordinal)
        && !id.Contains("Support", StringComparison.Ordinal);

    /// <summary>Monsters whose object script (not in the tables we read) spawns a daemon in the death frame; the daemon's
    /// skills are cast on death from where the monster died. Retail capture 201228: 54 of 57 SwordShield Blood Champions, shattered or not; the capture shows no cause for the other 3,
    /// so the daemon always fires (no chance stat names one).</summary>
    static readonly Dictionary<string, string> DeathDaemons = new()
    {
        ["Metadata/Monsters/SkeletonSoldier/SkeletonSoldierSwordShieldBloodChampion"] = "Metadata/Monsters/Daemon/SkeletonSoldierBloodProjectileDaemon",
        // Eater of Worlds Consuming Phantasm: the shock ground daemon (12191) stays where the phantasm bursts.
        ["Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumePhantasm"] = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/ConsumePhantasmGroundDaemon",
    };

    static IReadOnlyList<DeathSkillSpec> BuildDeathSkills(Player player, SkillCatalog catalog, MonsterCatalog.Variety variety,
        byte level, IReadOnlyList<int> effects, IReadOnlyList<int> daemonEffects)
    {
        List<DeathSkillSpec>? list = null;
        foreach (int effect in effects)
        {
            if (effect == CollectorDeathTrigger && variety.Id == Collector && effects.Contains(CollectorLivingBlood))
            {
                // Infer the ground trigger from the paired GSCollectorAbyssExplodeOnDeath and
                // CGECollectorAbyssGround grants and the pop on Collector.ao's death_01.
                // Only Living Blood has a radius source (GroundEffects 140). No separate hit.
                var blood = GolemData.Skill(catalog, CollectorLivingBlood, level).Stats;
                int variation = blood.GetValueOrDefault(Stat.GroundBloodArtVariation);
                int physical = blood.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute);
                int duration = blood.GetValueOrDefault(Stat.BaseSkillEffectDuration);
                if (physical > 0 && duration > 0 && GroundKindOf("Blood", variation) is { ArtCells: > 0 } kind)
                {
                    int cells = SkillArea.Radius((int)Math.Round(kind.ArtCells), blood.GetValueOrDefault, spell: true);
                    var pool = new MonsterGroundSpec(kind.Type, variation,
                        new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = physical }, cells, duration / 1000d);
                    var payload = new MonsterAttack(SkillCatalog.FirstSkillId, 0, 0, DamagePacket.Empty) { Ground = pool };
                    (list ??= []).Add(new DeathSkillSpec(effect, payload, null, cells, pool, null, false));
                }
                continue;
            }
            if (MonsterCandidateCues.IsHarvestHellionDeathGround(variety, effect))
            {
                // Hellion.ot names GroundFireOnDeathEffect. Only the ground deals damage.
                var fire = GolemData.Skill(catalog, effect, level).Stats;
                var pool = BossKits.SkillGround(null, new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.Landing),
                    ActionClasses.GroundAt.Landing, fire.GetValueOrDefault, [], radius: null, spell: true);
                if (pool is not null && pool.Stats.GetValueOrDefault(Stat.BaseFireDamageTakenPerMinute) > 0)
                {
                    var payload = new MonsterAttack(SkillCatalog.FirstSkillId, 0, 0, DamagePacket.Empty) { Ground = pool };
                    (list ??= []).Add(new DeathSkillSpec(effect, payload, null, pool.Radius, pool, null, false));
                }
                continue;
            }
            if (effect == IcebearerDeathTrigger)
            {
                // basiczombie.ao's death cloudspawn calls GeometryTrigger 285, then CGEExpeditionZombie.
                var cloud = GolemData.Skill(catalog, IcebearerDeathCloud, level).Stats;
                int variation = cloud.GetValueOrDefault(Stat.GroundMaelstromArtVariation);
                int cold = cloud.GetValueOrDefault(Stat.BaseColdDamageToDealPerMinute);
                double seconds = cloud.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                if (cold > 0 && seconds > 0 && GroundKindOf("Maelstorm", variation) is { ArtCells: > 0 } kind)
                {
                    double cloudRadius = kind.ArtCells * Math.Sqrt(Math.Max(0, 1 + cloud.GetValueOrDefault(Stat.BaseSkillAreaOfEffectPlusPct) / 100d));
                    var coldGround = new MonsterGroundSpec(kind.Type, variation,
                        new Dictionary<uint, int> { [Stat.BaseColdDamageTakenPerMinute] = cold }, cloudRadius, seconds);
                    var payload = new MonsterAttack(SkillCatalog.FirstSkillId, 0, 0, DamagePacket.Empty) { Ground = coldGround };
                    (list ??= []).Add(new DeathSkillSpec(effect, payload, null, cloudRadius, coldGround, null, false));
                }
                continue;
            }
            if (effect < 0) continue;
            string? id = catalog.EffectId(effect);
            bool daemon = daemonEffects.Contains(effect);
            bool maliceDeath = MonsterCandidateCues.IsMaliceDeathPayload(variety, effect);
            bool hellionSpark = variety.Row == 8552 && effect == 955;
            bool castsOnDeath = hellionSpark || daemon || maliceDeath || catalog.CastsOnDeath(effect);
            bool kamikaze = !castsOnDeath && IsKamikazeSuicideEffect(effect, id);
            if (!castsOnDeath && !kamikaze) continue;
            if (id is null || id.Contains("Beacon", StringComparison.Ordinal)
                || id.Contains("Support", StringComparison.Ordinal))
                continue;
            // Other death summons may have their own encounter controller.
            bool deathSummon = id is "SummonSilverOrbOnDeath" or ParasiteSwarmEffect;
            if (!deathSummon && (catalog.HasType(effect, "Minion") || id.Contains("Summon", StringComparison.Ordinal)))
                continue;

            var attack = BossKits.AttackFor(player, variety, level, effect, SkillCatalog.FirstSkillId) with { Effect = effect };
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            int Get(uint key) => stats.GetValueOrDefault(key);
            if (kamikaze)
            {
                var dmg = attack.Damage;
                if (dmg.IsZero)
                {
                    var (min, max) = Monsters.BaseDamage(variety, level) ?? (15, 25);
                    int more = Get(Stat.ActiveSkillDamagePlusPctFinal);
                    dmg = DamagePacket.Of(DamageType.Physical, min, max).Scale(Math.Max(0.25, 1 + more / 100.0));
                }
                double fireShare = Math.Clamp(Get(Stat.SkillPhysicalDamagePctToConvertToFire), 0, 100) / 100.0;
                if (fireShare > 0 && !dmg[DamageType.Physical].IsZero)
                {
                    var phys = dmg[DamageType.Physical];
                    var converted = DamagePacket.Empty;
                    foreach (var type in DamageTypes.ConversionOrder)
                    {
                        if (type == DamageType.Physical)
                            converted = converted.Add(DamageType.Physical, new(phys.Min * (1 - fireShare), phys.Max * (1 - fireShare)));
                        else if (type == DamageType.Fire)
                            converted = converted.Add(DamageType.Fire, dmg[DamageType.Fire].Add(phys.Scale(fireShare)));
                        else if (!dmg[type].IsZero)
                            converted = converted.Add(type, dmg[type]);
                    }
                    dmg = converted;
                }
                // SuicideExplosion::execute (3.29.3d, 0x141a462cc): floor(15 * radius_percentage / 100), honoring
                // active_skill_area_of_effect_radius_+%_final (e.g. SpawnSuicideExplosion's -20% -> 12 cells).
                double kRadius = BossKits.AreaRadius(catalog, effect, level) is > 0 and var kr ? kr
                    : Math.Max(1, SkillArea.Radius(15, Get, spell: true));
                attack = attack with { Damage = dmg, AreaRadius = kRadius, AreaAtSelf = true, Secondary = true, Spell = catalog.IsSpell(effect) };
                (list ??= []).Add(new DeathSkillSpec(effect, attack, null, kRadius, null, null, false, 100));
                continue;
            }
            int chancePct = hellionSpark || daemon || maliceDeath ? 100 : Math.Clamp(Math.Max(Get(Stat.CastOnDeathPct), Get(Stat.AttackOnDeathPct)), 1, 100);
            if (deathSummon)
            {
                var summon = id == ParasiteSwarmEffect
                    ? ParasiteSwarm(catalog, effect, Get(Stat.AlternateMinion), Get(Stat.NumberOfMonstersToSummon))
                    : catalog.MonsterSummon(effect, catalog.MonsterEffectLevel(effect, level));
                if (summon is not null)
                    (list ??= []).Add(new DeathSkillSpec(effect, attack with { Summon = summon }, null, 0, null, null, false, chancePct));
                continue;
            }

            // Check for on-death curse (e.g. MonsterConductivityOnDeath)
            if (catalog.HasType(effect, "Hex") && MonsterSkills.UseOf(catalog, effect, level) is { } curseUse)
            {
                (list ??= []).Add(new DeathSkillSpec(effect, attack, null, 28, null, curseUse, false, chancePct));
                continue;
            }

            // Check for projectile death nova / shot (e.g. SpikerSpineDeathNova, MonsterIceSpearDeathNova)
            bool isNova = stats.GetValueOrDefault(Stat.ProjectilesNova) != 0 || id.Contains("Nova", StringComparison.Ordinal);
            SkillCatalog.MonsterProjectileInfo? proj = catalog.MonsterProjectile(effect, includeWeaponAttacks: true)
                ?? BossKits.ArtShot(catalog, effect, level);
            if (hellionSpark && catalog.Projectile("Metadata/Projectiles/HarvestHellionDeathSpark") is { } spark)
                proj = new(spark.Id, spark.Speed, false, catalog.ProjectileContactCells(spark.Id) ?? 2);
            if (proj is not null)
            {
                int count = Get(Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount ? fixedCount
                    : Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles);
                proj = proj with
                {
                    Count = Math.Clamp(Math.Max(proj.Count, count), 1, 16),
                    SpreadRadians = isNova ? Math.Tau : (proj.SpreadRadians > 0 ? proj.SpreadRadians : Math.PI / 4),
                    Variation = 0, // Detached server-created projectiles must be drawn by the server (HideVisual = false).
                    SpellMortarRow = 0,
                };
                if (!hellionSpark && attack.Damage.IsZero)
                {
                    var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
                    int more = Get(Stat.ActiveSkillDamagePlusPctFinal);
                    attack = attack with { Damage = DamagePacket.Of(DamageType.Physical, min, max).Scale(Math.Max(0.25, 1 + more / 100.0)) };
                }
                attack = attack with { Ranged = true, Projectile = proj, Range = Math.Max(attack.Range, 45) };
                (list ??= []).Add(new DeathSkillSpec(effect, attack, proj, 0, null, null, isNova, chancePct));
                continue;
            }

            // Check for ground effect on death (e.g. MonsterCastGroundEffectChilled, caustic clouds)
            MonsterGroundSpec? ground = null;
            var shaped = BossKits.Shaped(player, variety, level, effect, attack);
            if (shaped?.Ground is { } g) ground = g;
            else if (Get(Stat.GroundIceArtVariation) is > 0 and var iceVar && GroundKindOf("Ice", iceVar) is { } iceKind)
            {
                double dur = Math.Max(2.0, Get(Stat.BaseSkillEffectDuration) / 1000.0);
                var iceStats = ActionClasses.BuffStats(iceKind.BuffRow, Get);
                iceStats.TryAdd(Stat.ActionSpeedMinusPctFromChill,
                    Get(Stat.ChilledGroundBaseMagnitudeOverride) is > 0 and var chill ? chill : 10);
                ground = new("Ice", iceVar, iceStats, Math.Max(12, iceKind.ArtCells), dur);
            }
            else if (Get(Stat.GroundCausticArtVariation) is > 0 and var causticVar && GroundKindOf("CausticCloud", causticVar) is { } causticKind)
            {
                double dur = Math.Max(2.0, Get(Stat.BaseSkillEffectDuration) / 1000.0);
                var gStats = ActionClasses.BuffStats(causticKind.BuffRow, Get);
                int dps = Get(Stat.BaseChaosDamageToDealPerMinute);
                if (dps > 0) gStats.TryAdd(Stat.BaseChaosDamageTakenPerMinute, dps);
                ground = new("CausticCloud", causticVar, gStats, Math.Max(12, causticKind.ArtCells), dur);
            }

            // A daemon that only lays ground does not also hit: the tick estimated from its damage a minute
            // is the ground's.
            if (daemon && ground is not null) attack = attack with { Damage = DamagePacket.Empty };

            double radius = shaped?.AreaRadius is > 0 and var sr ? sr
                : BossKits.AreaRadius(catalog, effect, level) ?? (ground?.Radius ?? 16);
            if (attack.Damage.IsZero && ground is null) continue;
            attack = attack with { AreaRadius = radius, AreaAtSelf = true, Ground = ground, Secondary = id.Contains("Explode", StringComparison.Ordinal) };
            (list ??= []).Add(new DeathSkillSpec(effect, attack, null, radius, ground, null, false, chancePct));
        }
        return list is { Count: > 0 } ? list : [];
    }

    static SkillCatalog.MonsterSummonInfo? ParasiteSwarm(SkillCatalog catalog, int effect, int variant, int count) =>
        variant == 1 && count > 0
        && Monsters.Find("Metadata/Monsters/Parasite/ParasiteEmergeOnDeath") is { Supported: true } parasite
            ? new(parasite.Row, count, Offset: 0, NoRewards: true, CastSeconds: catalog.CastMs(effect) / 1000.0, CooldownSeconds: 0)
            : null;

    static bool CastsOnlyOnDeath(SkillCatalog catalog, MonsterCatalog.Variety variety) =>
        variety.GrantedEffects?.Any(effect => effect >= 0 && catalog.EffectStats(effect, 1)
            .Any(stat => stat.Item1 == Stat.SpellOnlyCastableOnDeath && stat.Item2 != 0)) == true;

    public static bool HasDeathDaemon(string? varietyId) => varietyId is not null
        && DeathDaemons.ContainsKey(varietyId);

    /// <summary>Executes all <c>CastsOnDeath</c> skills carried by <paramref name="m"/> (Porcupine Goliath spine nova,
    /// death explosions, chilled/caustic ground, on-death curses) once on death, safely guarded against retired/invalid
    /// states and running on the area clock.</summary>
    public static async Task ExecuteDeathSkills(Player player, uint id, SpawnedMonster m, (int X, int Y) at)
    {
        if (m.DeathSkillsTriggered) return;
        m.DeathSkillsTriggered = true;
        if (!CurrentGameWork || player.Closed || player.LeavingArea
            || !m.Hostile || m.CreatedAsCorpse || m.Variety is not { } variety)
            return;
        // Skip CastsOnDeath on monsters flagged NoRewards when they are retired/boss-phase escapes without a real death.
        // A spell_only_castable_on_death spell has no other cast: the skip would leave it never cast.
        // A type with a death daemon still leaves it: its no-rewards mod says nothing about the daemon.
        if (BossMods.NoRewards(variety) && !CastsOnlyOnDeath(SkillsFor(player), variety)
            && !HasDeathDaemon(variety.Id)) return;
        // A no-reward type let through for its death spell or daemon still leaves none of the altar's grounds.
        bool altarGrounds = !BossMods.NoRewards(variety);

        var instance = player.Instance;
        bool Still() => CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance);
        // Read before the first await: a corpse taken by the killing blow, not one used up while the cloud is placed.
        bool corpseGone = m.CorpseConsumed;

        // A killing blow that destroys or consumes the corpse does not take the caustic cloud with it.
        await LeaveDeathGround(Stat.MonsterCausticCloudOnDeathPctMaxDamageToDealPerMinute,
            Stat.MonsterCausticCloudOnDeathBaseAreaOfEffectRadius, "CausticCloud", Stat.BaseChaosDamageTakenPerMinute);
        // Nor the Tarred Ground of the tar on death mod, which only slows.
        if (altarGrounds && Still()
            && m.Effects[Stat.MonsterGroundTarOnDeathBaseAreaOfEffectRadius] is > 0 and var tarRadius
            && m.Effects[Stat.MonsterGroundTarOnDeathMonvementSpeedPluspercent] is not 0 and var tarSlow
            && m.Effects[Stat.MonsterGroundEffectOnDeathBaseDurationMs] is > 0 and var tarMs
            && GroundKindOf("Tar") is { } tar)
            await PlaceHostileGround(player, id, tar,
                new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = tarSlow }, at, tarRadius,
                tarMs / 1000d);
        if (corpseGone || !Still()) return;

        if (altarGrounds && m.Effects[Stat.PrimordialAltarChilledGroundOnDeathPct] is > 0 and var chilledChance
            && RandomRolls.Chance(chilledChance, 100, AreaRng(player))
            && GroundKindOf("Ice") is { ArtCells: > 0 } ice)
            await PlaceHostileGround(player, id, ice,
                new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 }, at, ice.ArtCells, 3);

        if (!Still()) return;
        if (altarGrounds && m.Effects[Stat.ShockedGroundOnDeathPct] is > 0 and var shockedChance
            && RandomRolls.Chance(shockedChance, 100, AreaRng(player))
            && GroundKindOf("Lightning") is { ArtCells: > 0 } lightning)
            await PlaceHostileGround(player, id, lightning,
                new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = 15 }, at, lightning.ArtCells, 3);

        // Burning and Caustic Ground on death: the mod's damage is a share of the monster's maximum hit.
        async Task LeaveDeathGround(uint rateStat, uint radiusStat, string type, uint takenStat)
        {
            // A no-reward type leaves no burning or caustic ground from its mods.
            if (BossMods.NoRewards(variety)) return;
            if (!Still() || m.Effects[rateStat] is not (> 0 and var rate)
                || m.Effects[radiusStat] is not (> 0 and var radius)
                || m.Effects[Stat.MonsterGroundEffectOnDeathBaseDurationMs] is not (> 0 and var ms)
                || GroundKindOf(type) is not { } ground || m.Attack is not { } baseAttack)
                return;
            int damagePerMinute = (int)Math.Clamp(Game.WithFightDamage(m, baseAttack.Damage).MaxTotal * rate / 100,
                0, int.MaxValue);
            if (damagePerMinute > 0)
                await PlaceHostileGround(player, id, ground,
                    new Dictionary<uint, int> { [takenStat] = damagePerMinute }, at, radius, ms / 1000d);
        }

        await LeaveDeathGround(Stat.MonsterGroundFireOnDeathPctMaxDamageToDealPerMinute,
            Stat.MonsterGroundFireOnDeathBaseAreaOfEffectRadius, "Fire", Stat.BaseFireDamageTakenPerMinute);

        if (variety.Row == 10658)
            await LaunchPitWalkerDeathMortar(player, id, m, at);
        var template = TemplateFor(player, variety, m.Level);
        if (template.DeathSkills.Count == 0 || !Still()) return;

        bool anyLivingPlayer = false;
        foreach (var peer in player.Frames.Players())
            if (!peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0 && !InGracePeriod(peer))
            { anyLivingPlayer = true; break; }

        var rng = AreaRng(player);
        foreach (var spec in template.DeathSkills)
        {
            if (!Still()) return;
            if (spec.Ground is null && spec.BaseAttack.Summon is null && !anyLivingPlayer) continue;
            if (m.Ailments.Shattered && SkillsFor(player).AttacksOnDeath(spec.Effect)) continue;
            if (spec.ChancePct < 100 && rng.Next(100) >= spec.ChancePct) continue;
            var attack = spec.BaseAttack;
            if (attack.Summon is { } summon)
            {
                if (Monsters.Find(summon.Variety.ToString()) is { Supported: true } summoned)
                {
                    bool swarm = SkillsFor(player).EffectId(spec.Effect) == ParasiteSwarmEffect;
                    double startAngle = swarm ? rng.NextDouble() * Math.Tau : 0;
                    for (int i = 0; i < summon.Count && Still(); i++)
                    {
                        var place = swarm ? CampaignBossHelpers.RingSpot(player, at, startAngle + i * Math.Tau / summon.Count, 4 + i % 5) : at;
                        // The source is set at admission: a buried body gets no owned callback.
                        await SpawnPackMonster(0, player, summoned, m.Level, MonsterRarity.Normal, place.X, place.Y,
                            alone: true, ownedAdmission: Still, onAdmission: (_, child) => child.SpawnedBy = id,
                            owned: (_, child) => child.NoRewards = summon.NoRewards);
                    }
                }
                continue;
            }
            bool maliceDeath = MonsterCandidateCues.IsMaliceDeathPayload(variety, spec.Effect);
            if (!attack.Damage.IsZero)
                attack = attack with { Damage = m.Mods.Effects.Hit(attack.Damage, m.Level,
                    maliceDeath ? attack.SkillPhysicalToCold : 0) };
            ushort seq = m.NextSequence();

            if (spec.CurseUse is { } curse)
            {
                double curseRadius = spec.AreaRadius * m.Effects.AreaScaleFactor;
                var curseStats = MonsterSkills.CursePlayerStats(curse.Stats);
                foreach (var peer in player.Frames.Players())
                {
                    // A reload while an earlier application was awaited retires these rules.
                    if (!CurrentGameRules) break;
                    // One who moved on while an earlier application was awaited is left alone.
                    if (!ReferenceEquals(peer.Instance, instance)
                        || peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
                    // Where the peer is now, not where it was when the first application of this curse began: an
                    // awaited application earlier in the loop lets it walk out of the radius.
                    if (Dist(at, peer.Walk.Position(AreaTime(peer))) > curseRadius) continue;
                    try { await AddPlayerDebuff(peer, curse.BuffRow, id, curseStats, curse.Seconds); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Console.WriteLine(
                            $"[monsters] on-death curse 0x{id:x} on {CharacterName(peer)}" +
                            $" failed: {ServerLog.Describe(ex)}");
                    }
                }
                continue;
            }

            if (spec.Projectile is { } proj)
            {
                if (m.Mods.Effects.AdditionalProjectiles > 0)
                    proj = proj with { Count = Math.Min(16, proj.Count + m.Mods.Effects.AdditionalProjectiles) };
                LaunchDetachedMonsterProjectile(player, id, m, attack with { Projectile = proj }, proj, at, Still, seq,
                    maliceDeath ? MonsterCandidateCues.MaliceDeathContactSeconds : 0);
                continue;
            }

            if (spec.AreaRadius > 0 && (!attack.Damage.IsZero || spec.Ground is not null))
            {
                double scaledRadius = spec.AreaRadius * m.Effects.AreaScaleFactor;
                if ((spec.Effect == CollectorDeathTrigger || MonsterCandidateCues.IsHarvestHellionDeathGround(variety, spec.Effect))
                    && spec.Ground is { } pool)
                {
                    // One shared patch per corpse, including replay for players returning to the area.
                    if (GroundKindOf(pool.Type, pool.ArtVariation) is { } kind)
                        await PlaceHostileGroundBatch(player, [(kind, MonsterDamageSuppressed(m, AreaTime(player))
                            ? EmptyStats : pool.Stats, at, scaledRadius)], pool.Seconds);
                    continue;
                }
                if (spec.Effect == IcebearerDeathTrigger && spec.Ground is { } cloud)
                {
                    foreach (var peer in player.Frames.Players())
                        if (Still() && ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea)
                        {
                            try
                            {
                                await LeaveSkillGround(peer, id,
                                    attack with { Ground = cloud with { Radius = scaledRadius } }, at);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                Console.WriteLine(
                                    $"[monsters] on-death cloud 0x{id:x} for {CharacterName(peer)}" +
                                    $" failed: {ServerLog.Describe(ex)}");
                            }
                        }
                    continue;
                }
                await MonsterDetachedAreaHit(player, id, m, attack, at, scaledRadius, seq, Still);
            }
        }
    }

    // ---- Monster Discharge live charge scaling -----------------------------------------------------------------------

    /// <summary>Computes a monster's live <c>MonsterDischarge</c> damage from its active Endurance (Fire), Frenzy (Cold)
    /// and Power (Lightning) charges, consuming all charges from <paramref name="m"/>. Returns null if the monster holds
    /// no charges.</summary>
    public static MonsterAttack? PrepareDischargeContactLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a)
    {
        var (endurance, frenzy, power) = MonsterChargesOf(m);
        if (endurance + frenzy + power <= 0) return null;
        var damage = DamagePacket.Empty;
        if (a.Effect is int effect)
        {
            var stats = GolemData.Skill(SkillsFor(player), effect, m.Level).Stats;
            damage = DischargeBaseDamage(key => stats.GetValueOrDefault(key), endurance, frenzy, power);
        }
        if (damage.IsZero) damage = a.Damage.Scale(endurance + frenzy + power);
        else damage = m.Mods.Effects.Hit(damage, m.Level);
        ClearMonsterChargesLocked(player.Area, id, m);
        return a with { Damage = damage };
    }

    internal static DamagePacket DischargeBaseDamage(Func<uint, int> get, int endurance, int frenzy, int power)
    {
        var damage = DamagePacket.Empty;
        Add(DamageType.Fire, endurance, Stat.SpellMinimumBaseFireDamagePerRemovableEnduranceCharge,
            Stat.SpellMaximumBaseFireDamagePerRemovableEnduranceCharge);
        Add(DamageType.Cold, frenzy, Stat.SpellMinimumBaseColdDamagePerRemovableFrenzyCharge,
            Stat.SpellMaximumBaseColdDamagePerRemovableFrenzyCharge);
        Add(DamageType.Lightning, power, Stat.SpellMinimumBaseLightningDamagePerRemovablePowerCharge,
            Stat.SpellMaximumBaseLightningDamagePerRemovablePowerCharge);
        return damage;

        void Add(DamageType type, int count, uint minimum, uint maximum)
        {
            if (count <= 0 || get(maximum) is not (> 0 and var max)) return;
            int min = get(minimum);
            damage = damage.Add(type, new((double)min * count, (double)Math.Max(min, max) * count));
        }
    }

    // ---- On-Kin-Death Frenzy & Power Charge Grants -------------------------------------------------------------------

    /// <summary>When a hostile monster dies, nearby living kin carrying <c>monster_gain_frenzy_charge_on_kin_death</c>
    /// (Dread Primates / Chieftain apes / Maternal Rhex) or <c>monster_gain_power_charge_on_kin_death</c> (Undying
    /// Grapplers) gain their respective charges. A death-side Frenzy grant can reach any nearby hostile ally.</summary>
    public static void GrantKinDeathChargesLocked(GameArea area, uint deadId, SpawnedMonster dead, double now) =>
        GrantKinDeathChargesLocked(area, deadId, dead, now, null);

    public static void GrantKinDeathChargesLocked(GameArea area, uint deadId, SpawnedMonster dead, double now, Player? killer)
    {
        Game.MonsterDeathRulesLocked(area, deadId, dead, killer, now);
        Game.MonsterSoulEaterDeathLocked(area, deadId, dead, now);
        if (dead.Hostile && killer is not null)
        {
            var deathAt = dead.Walk.Position(now);
            foreach (var p in Game.RuleAreaPlayers(killer))
                if (EffectRules.Listens(p, EffectRules.What.Death)
                    && Game.Dist(p.Walk.Position(Game.AreaTime(p)), deathAt) <= 60)
                    Game.RaiseDeathRuleEvent(p, "enemy_nearby", dead);
        }
        if (dead.KinDeathChargesGranted || !dead.Hostile) return;
        int frenzyRadius = dead.Effects[Stat.MonsterGrantsFrenzyChargesToAlliesWithinDistanceOnDeath];
        if (dead.Variety is null && frenzyRadius <= 0) return;
        dead.KinDeathChargesGranted = true;
        var origin = dead.Walk.Position(now);
        double r2 = KinDeathChargeRadiusCells * KinDeathChargeRadiusCells;
        double frenzyR2 = (double)frenzyRadius * frenzyRadius;
        int deadPack = dead.PackId;
        int deadType = dead.Variety?.MonsterType ?? -1;
        string deadFolder = dead.Variety is { } deadVariety ? FolderOf(deadVariety.Id) : "";

        int searchRadius = (int)Math.Max(KinDeathChargeRadiusCells, frenzyRadius) + 4;
        foreach (var (allyId, ally) in area.MonstersNear(origin, searchRadius))
        {
            if (allyId == deadId || !ally.Hostile || ally.Dead || ally.Life == 0) continue;
            var at = ally.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            double distanceSquared = dx * dx + dy * dy;
            if (frenzyRadius > 0 && distanceSquared <= frenzyR2)
                GrantMonsterChargeLocked(area, allyId, ally, ChargeType.Frenzy, now);

            if (distanceSquared > r2 || dead.Variety is null || ally.Variety is not { } allyVariety) continue;
            int frenzyOnKin = ally.Effects[Stat.MonsterGainFrenzyChargeOnKinDeath];
            int powerOnKin = ally.Effects[Stat.MonsterGainPowerChargeOnKinDeath];
            if (frenzyOnKin <= 0 && powerOnKin <= 0) continue;

            // Kin match: same pack, same MonsterType, or same variety folder (e.g. Monkeys / Grappler).
            bool sameKin = (deadPack > 0 && ally.PackId == deadPack)
                || (deadType >= 0 && allyVariety.MonsterType == deadType)
                || (deadFolder.Length > 0 && FolderOf(allyVariety.Id).Equals(deadFolder, StringComparison.OrdinalIgnoreCase));
            if (!sameKin) continue;

            if (frenzyOnKin > 0) GrantMonsterChargeLocked(area, allyId, ally, ChargeType.Frenzy, now);
            if (powerOnKin > 0) GrantMonsterChargeLocked(area, allyId, ally, ChargeType.Power, now);
        }
    }

    static string FolderOf(string id)
    {
        int slash = id.LastIndexOf('/');
        return slash > 0 ? id[..slash] : "";
    }
}
