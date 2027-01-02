using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>A boss's skill kit, played by the ordinary monster AI: every granted effect the client can play as an action,
/// each with the cooldown the tables give it, chosen one action at a time. A boss without a controller of its own
/// (Monsters.PlanMonsterAi skips those) used to walk up and swing its single default attack forever; this is what gives
/// it the rest of its list.</summary>
public static class BossKits
{
    public sealed record AttackWeapon(DamagePacket LocalDamage, int AttackMs, int BaseCritPermyriad, int Range, bool IsMelee);

    internal const int ThrusterEffect = 6916; // IncursionSaucerFlying
    internal const ushort ThrusterDebuff = 1162; // omnitect_thrusters

    internal const int GlaceIceNovaEffect = 75;
    internal const int VaultHunterFrenzyEffect = 371;
    internal const int BloodwingShieldThrow = 6278;
    // Overseer Krow (The Slave Pens 1_5_1, MV 5199): the five granted effects of the boss's own kit.
    internal const string KrowVariety = "Metadata/Monsters/TemplarSlaveDriver/TemplarSlaveDriverBoss";
    internal const int KrowSlaverTaunt = 5585, KrowMainHandAttack = 602, KrowOffHandAttack = 603,
        KrowStormBurst = 6786, KrowStormWhip = 6884;
    /// <summary>Brutus, Lord Incarcerator and the values his kit is tuned with: his spiked ground (16 cells of area,
    /// a 0.15 s delay before the impact, impact art for 3.5 s), his chain hook (ranged 30-80, its hit resolved by
    /// BrutusHookPolish) and his ground slam (ranged so he casts it from afar instead of walking into the player).
    /// </summary>
    public const string BrutusVariety = "Metadata/Monsters/Brute/BossBrute";
    public const double BrutusSpikeRadius = 16, BrutusSpikeDelay = 0.15, BrutusSpikeImpactSeconds = 3.5;
    internal const int BrutusGroundSlamEffect = 4003;
    internal const int BrutusMultiSlamEffect = 8089;
    public const double BrutusHookRange = 80, BrutusHookMinRange = 30, BrutusSlamRange = 60;

    static uint ProjectileMinimumRangeStat;
    static uint LeapSlamMinimumDistanceStat;

    /// <summary>Brutus's spike art: the <c>MiscAnimated</c> row <c>BrutusGroundSpike</c>, resolved once at load.</summary>
    static string BrutusSpikeArtPath = "Metadata/Effects/Spells/monsters_effects/act1/brute/spikes/spike.ao";

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadBossKitsData()
    {
        CampaignBosses = LoadCampaignBosses();
        EntityOrAllyOnlyTargets = LoadEntityOrAllyOnlyTargets();
        GemGranted = [.. ClientTables.TableOrEmpty("GemEffects")
            .SelectMany(g => new[] { g.IntOrNull("GrantedEffect"), g.IntOrNull("GrantedEffect2") }).OfType<int>()];
        ProjectileMinimumRangeStat = Stat.Of("projectile_minimum_range");
        LeapSlamMinimumDistanceStat = Stat.Of("leap_slam_minimum_distance");
        BrutusSpikeArtPath = LoadBrutusSpikeArt();
    }

    const int ChargedBlastSharedCooldownGroup = 100001;

    /// <summary>Extracts data-driven minimum distance (<c>projectile_minimum_range</c>, <c>leap_slam_minimum_distance</c>)
    /// and shared <c>GrantedEffectsPerLevel.CooldownGroup</c> (normalizing the independent sentinel 36 to 0) for a kit skill.</summary>
    internal static (double MinRange, int CooldownGroup) KitSkillConstraints(
        SkillCatalog catalog, int effect, byte level, double reach) =>
        KitSkillConstraints(catalog, effect, level, reach, GolemData.Skill(catalog, effect, level).Stats);

    static (double MinRange, int CooldownGroup) KitSkillConstraints(
        SkillCatalog catalog, int effect, byte level, double reach, Dictionary<uint, int> stats)
    {
        int effectLevel = catalog.MaxLevelAt(effect, level);
        int rawGroup = catalog.CooldownGroup(effect, effectLevel);
        int group = rawGroup is > 0 and not 36 ? rawGroup : 0;
        if (group == 0 && SkillCatalog.ActionTypeId(effect) == "ChargedBlast")
            group = ChargedBlastSharedCooldownGroup;
        uint projKey = ProjectileMinimumRangeStat != 0 ? ProjectileMinimumRangeStat : Stat.Of("projectile_minimum_range");
        uint leapKey = LeapSlamMinimumDistanceStat != 0 ? LeapSlamMinimumDistanceStat : Stat.Of("leap_slam_minimum_distance");
        int rawMin = Math.Max(stats.GetValueOrDefault(projKey), stats.GetValueOrDefault(leapKey));
        double minRange = rawMin > 0 && rawMin < reach ? rawMin : 0;
        return (minRange, group);
    }

    /// <summary>The 4 Shaper Guardians, 4 Elder Guardians, and 4 Conquerors: their MonsterVarieties rows have
    /// BossHealthBar = 0 in client.db, so they opt into BossKits explicitly to play their full GrantedEffects kits.</summary>
    public static bool IsAtlasGuardianOrConqueror(MonsterCatalog.Variety? variety) =>
        variety?.Id is string id && (
            id.StartsWith("Metadata/Monsters/AtlasBosses/ChimeraBoss", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasBosses/HydraBoss", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasBosses/MinotaurBoss", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasBosses/PhoenixBoss", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasExiles/AtlasExile1", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasExiles/AtlasExile2", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasExiles/AtlasExile3", StringComparison.Ordinal)
            || id.StartsWith("Metadata/Monsters/AtlasExiles/AtlasExile4", StringComparison.Ordinal));

    static HashSet<int> EntityOrAllyOnlyTargets = default!;

    /// <summary>GrantedEffects whose ActiveSkill only accepts entity/marker objects (target type 15) or allies (3)
    /// without accepting an enemy (1), ground (2), or self (4). Generic boss AI casts with <c>targetObjectId = 0</c>
    /// aimed at the player, which either crashes unchecked client handlers (ArakaaliHide, AbberathHide, LbBossFlee)
    /// or fails CanUse (ShavronneEmpowerBeam, PietyFireForm/IceForm, BirdmanConsume, BrineKingCharge).</summary>
    static HashSet<int> LoadEntityOrAllyOnlyTargets()
    {
        HashSet<int> effects = [];
        if (ClientTables.TableOrNull("ActiveSkills") is not { } active
            || ClientTables.TableOrNull("GrantedEffects") is not { } granted) return effects;
        HashSet<int> skills = [];
        int i = 0;
        foreach (var a in active)
        {
            int[] targets = [.. a.Ints("ActiveSkillTargetTypes")];
            if (targets.Length > 0 && (targets.Contains(15) || targets.Contains(3))
                && !targets.Contains(1) && !targets.Contains(2) && !targets.Contains(4))
                skills.Add(i);
            i++;
        }
        i = 0;
        foreach (var e in granted)
        {
            if (e.IntOrNull("ActiveSkill") is int a && skills.Contains(a)) effects.Add(i);
            i++;
        }
        return effects;
    }

    /// <summary>A boss the ordinary AI plays as a kit: a monster the campaign places as a boss (IsCampaignBoss: any of
    /// the ten acts' named monsters, big and small), one with a life bar, an Atlas Guardian/Conqueror, an Essence
    /// Karui spirit, or a Carrion Queen, with more than one effect the client can play.</summary>
    public static bool IsKitBoss(SkillCatalog catalog, MonsterCatalog.Variety? variety) =>
        variety is not null && (variety.BossHealthBar || IsCampaignBoss(variety) || IsAtlasGuardianOrConqueror(variety)
            || variety.Id == Yugul.Image || SolarisLunaris.IsCelestial(variety) || variety.Id == EssenceKaruiSpirit
            || variety.GrantedEffects?.Contains(CarrionQueenSpawnEffect) == true)
            && Effects(catalog, variety).Count > 1;

    /// <summary>Whether the campaign places this monster as a boss: an area with a town to return to names it in
    /// WorldAreas <c>Bosses_MonsterVarietiesKeys</c> (which index MonsterVarieties). That is every named monster of the
    /// ten acts, big and small, whether or not it has a life bar.</summary>
    public static bool IsCampaignBoss(MonsterCatalog.Variety? variety) =>
        variety is not null && CampaignBosses.Contains(variety.Id);

    /// <summary>Whether the ordinary AI treats this actor as a boss for movement and engagement rules: a unique, a
    /// monster with its own life bar, or a campaign boss without one.</summary>
    internal static bool IsBossLike(SpawnedMonster monster) =>
        monster.Rarity == MonsterRarity.Unique || monster.Variety is { BossHealthBar: true } || IsCampaignBoss(monster.Variety);

    static HashSet<string> CampaignBosses = default!;

    static HashSet<string> LoadCampaignBosses()
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        if (!ClientTables.Has("WorldAreas") || !ClientTables.Has("MonsterVarieties")) return ids;
        List<string> varieties = [];
        foreach (var v in ClientTables.Table("MonsterVarieties")) varieties.Add(v.Text("Id") ?? "");
        foreach (var area in ClientTables.Table("WorldAreas"))
        {
            // A town is what tells a campaign area from a league's or a test's: every act's areas return to one.
            if (area.IsNull("ParentTown_WorldAreasKey")) continue;
            foreach (int row in area.Ints("Bosses_MonsterVarietiesKeys"))
                if (row >= 0 && row < varieties.Count && varieties[row].Length > 0) ids.Add(varieties[row]);
        }
        return ids;
    }

    /// <summary>The variety's granted effects the client can play as an action: an attack, a spell or a projectile, and
    /// not a movement, teleport, daemon, memory-game, bond, mark or soul skill. A bond or a mark links the monster to a
    /// second object the server does not create (Dominus' ChillingBond crashed the client at 0x1401297ca, live
    /// 2026-11-05); a movement skill is the walk, not a swing (MavenNucleus.CombatEffect).
    /// </summary>
    public static IReadOnlyList<int> Effects(SkillCatalog catalog, MonsterCatalog.Variety variety, bool forSummon = false)
    {
        if (variety.GrantedEffects is not { Count: > 0 } effects) return [];
        List<int> usable = [];
        foreach (int effect in effects)
            if (IsUsable(catalog, variety, effect, forSummon) && !usable.Contains(effect)) usable.Add(effect);
        return usable;
    }

    /// <summary>The effect a mercenary leaves by (the first granted effect of most mercenary varieties): it is no attack and no
    /// kit entry, whatever its type says.</summary>
    public const string MercenaryPortalOut = "EASMercenaryPortalOut";
    const int MercenaryTemporalAnomaly = 11160;

    /// <summary>Whether the effect is <see cref="MercenaryPortalOut"/>.</summary>
    public static bool IsLeavePortal(SkillCatalog catalog, int effect) => effect >= 0 && catalog.EffectId(effect) == MercenaryPortalOut;

    // Entity-marker-only ([15]) and ally-only ([3]) actions require a real targetObjectId; MaligaroVanish (ActionType
    // 636, tgt=[4]) dereferences targetEntity->Positioned unchecked in OnStart. Generic AI passes targetObjectId=0.
    internal static bool IsUnsafeGenericTarget(int effect) =>
        EntityOrAllyOnlyTargets.Contains(effect) || SkillCatalog.ActionTypeId(effect) == "MaligaroVanish";

    /// <summary>True when a standalone skill carries <c>distribute_projectiles_over_contact_points</c> (stat 8480)
    /// and its <c>GrantedEffects.Animation</c> pool is absent from the variety's extracted <c>monster_contact_clips</c>.
    /// In 3.29.3c/d, <c>ProjectileAction::StartAnimation</c> (+0x1BA5E6A) dereferences the active animation clip
    /// unchecked after <c>Actor::PlayAnimation</c> leaves it NULL, crashing the client in Lockstep (e.g. Vruun's
    /// triggered child <c>MPWWildBreachBossFingerProjectile</c> whose <c>SpellProjectile</c> pool is absent from
    /// <c>wildbreachboss.ao</c>).</summary>
    internal static bool IsMissingContactAnimationPool(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect)
    {
        if (!catalog.DistributesProjectilesOverContactPoints(effect) || !catalog.HasMonsterContacts(variety.Id))
            return false;
        string? animKey = SkillCatalog.EffectAnimationName(effect) ?? catalog.MonsterProjectile(effect)?.AnimationKey;
        return !string.IsNullOrEmpty(animKey) && catalog.MonsterContactPool(variety.Id, animKey) is null;
    }

    /// <summary>True when a skill's client handler dereferences the caster's <c>Transitionable</c> component unchecked
    /// and this variety lacks one. In 3.29.3c, <c>AbberathsFury</c> (ActionType 700) calls <c>0x19e8ed0</c>, which
    /// looks up <c>Transitionable</c> and reads <c>+0x120</c> without a null check (crash RVA <c>0x19E9172</c>);
    /// <c>HellionBestiaryClone</c> (row 6541) has <c>BestiaryModAbberathsFury</c> without
    /// <c>Transitionable</c>.</summary>
    internal static bool IsMissingTransitionable(MonsterCatalog.Variety variety, int effect) =>
        SkillCatalog.ActionTypeId(effect) == "AbberathsFury"
        && !variety.ComponentsOrBase.Contains("Transitionable", StringComparer.Ordinal);

    /// <summary>Whether one granted effect is something the ordinary AI can play as an action (the test <see cref="Effects"/>
    /// applies to each of a variety's effects), for a caller whose effects do not come from the variety's own list: a
    /// mercenary's build skills.</summary>
    /// <param name="auraAttacks">Keeps an attack that is also an aura (Smite, whose hits grant one): a Mercenary's kit,
    /// where it is the build's main attack.</param>
    public static bool IsUsable(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, bool forSummon = false,
        bool auraAttacks = false)
    {
        // Overseer Krow (The Slave Pens 1_5_1): SlaverTaunt is a taunt rather than an attack/spell, but it is part of
        // the MV 5199 kit [5585, 602, 603, 6786, 6884] and must be played alongside the attacks and storm skills.
        if (variety.Id == KrowVariety && effect is KrowSlaverTaunt or KrowMainHandAttack or KrowOffHandAttack or KrowStormBurst or KrowStormWhip)
            return true;
        if (IsStagedCast(variety, effect) || variety.Row == 9262 && effect == ExpeditionIceQuake)
            return !MonsterKitHooks.HasEffectFilters || MonsterKitHooks.AllowEffect(variety, effect, catalog.EffectId(effect));
        if (effect == MapVaultMechanism.DelayedBlastEffect && MapVaultMechanism.HasHidePair(variety)) return false;
        if (InnocenceEncounter.HandlesSummon(variety.Id, effect)) return false;
        if (ThornmaulWall(variety, effect) || ErsiVolatileRing.Handles(variety, effect)
            || variety.Row == 9413 && effect is (BeidatProjectiles.AxeThrow or BeidatProjectiles.Snipe)) return true;
        if (SareshPhase.Continuation(variety, effect)) return true;
        if (SolarisLunaris.IsBody(variety) && effect is 6739 or 6740) return false;
        if (BetrayalVines.Handles(variety, effect)) return true;
        if (NamharimAttacks.IsNamharim(variety) && effect == NamharimAttacks.VineTrap
            || NamharimAttacks.IsAmbush(variety, effect) || NamharimAttacks.IsProwl(variety, effect)) return true;
        if (JanaarAttacks.IsDash(variety, effect) || JanaarAttacks.IsScreech(variety, effect)) return true;
        if (variety.Row == 6688 && effect == SiloEnrageEffect) return true;
        // Blink Arrow supports ground targeting as well as allies. Jeinei aims it at a walkable cell.
        if (effect is 4308 or 4316) return true;
        if (variety.Row == 6207 && effect == 5940) return true;
        if (variety.Row == 8697 && effect is 10193 or 1863) return effect == 10193;
        if (variety.Row == 8720 && (effect is >= 8628 and <= 8637 or 7239 or 9720)) return effect != 7239;
        if (variety.Row == 8700 && effect is 9866 or 7234 or 11773) return effect == 9866;
        if (IsTravelSpin(variety, effect)) return true;
        if (variety.Row == 4557 && effect == 4256) return true;
        if (effect is MercenaryChargedDash or MercenarySmokeMine or MercenarySummonSkitterbots)
            return !MonsterKitHooks.HasEffectFilters || MonsterKitHooks.AllowEffect(variety, effect, catalog.EffectId(effect));
        if (effect == ExileFrostWallEffect) return true;
        if (effect == MonsterSkills.MonsterSmokeMineEffect) return true;
        bool groundBlink = JeineiCloneArrows.Handles(variety, effect) && effect == JeineiCloneArrows.Blink;
        // TowerPair supplies the actual living ally as the beam target before starting the action.
        bool allyBeam = TowerPair.EmpowerSkill(variety, effect);
        bool hydraTeleport = variety.Row == 5176 && effect == MonsterSkills.HydraTeleportShot;
        if (effect < 0 || Game.IsAttackHitSpell(catalog, effect) || Game.IsCycloneSpell(catalog, effect) || catalog.CastsOnDeath(effect) || IsDamageTakenTrigger(catalog, effect)
            || MonsterSkills.WaitsForCorpseConsume(catalog, effect)
            || MonsterCandidateCues.IsInternalPayload(variety, effect)
            || (!groundBlink && !allyBeam && IsUnsafeGenericTarget(effect) && !MonsterSkills.TargetsMonsterAlly(effect))
            || IsMissingContactAnimationPool(catalog, variety, effect)
            || IsMissingTransitionable(variety, effect)
            // Suicide explosions self-detonate at melee reach (EssenceDeathEffects / MonsterKits.BuildDeathSkills) and
            // must never be admitted as repeatable ranged spells in a summon or boss kit.
            || SkillCatalog.ActionTypeId(effect) is "SuicideExplosion" or "SuicideExplosionSelf"
            // A summon's movement attack is how it reaches the player (Doubt's spider MonsterFlickerStrike); a boss
            // keeps only its non-movement skills unless it has a scripted travel action.
            || (catalog.IsMovement(effect) && effect != MercenaryLightningWarpTrap && !IsMercenaryArrowClone(effect) && !hydraTeleport && !JeineiCloneArrows.Handles(variety, effect)
                && !TowerLevitation(variety, effect) && !(forSummon && catalog.IsAttack(effect)))
            // An aura is no move: it stands on the monster from its spawn (MonsterSkills.Auras).
            || catalog.IsAura(effect) && effect != MercenarySmite && effect != MonsterRejuvenationTotemEffect
                && !(auraAttacks && catalog.IsAttack(effect))) return false;
        if (DistantMemory.IsQuicksandEffect(variety, effect)
            || SyntheteMark.Handles(variety, effect) || SyntheteVolatiles.Handles(variety, effect)
            || DistantMemory.IsPhaseEffect(variety, effect))
            return !MonsterKitHooks.HasEffectFilters || MonsterKitHooks.AllowEffect(variety, effect, catalog.EffectId(effect));
        string? id = catalog.EffectId(effect);
        if (MonsterKitHooks.HasEffectFilters && !MonsterKitHooks.AllowEffect(variety, effect, id)) return false;
        if (hydraTeleport) return true;
        if (id == MercenaryPortalOut || effect == MonsterSkills.FleshrendRaisePayload) return false;
        if (MonsterSkills.IsFleshrendRaise(effect) || effect == MercenaryTemporalAnomaly || IsMercenaryArrowClone(effect)) return true;
        if (TowerPair.EmpowerSkill(variety, effect) || TowerPair.EmpoweredSkill(variety, effect)
            || TowerProjectiles(variety, effect) || TowerWallHook(variety, effect) || TowerLevitation(variety, effect)
            || AhuatotliBloodMeteors(variety, effect)
            || variety.Row == TowerPair.Bazur && effect == 6710
            || JeineiCloneArrows.Handles(variety, effect) || CellsGhostBrutus(variety, effect) || StrandBladeFlurry(variety, effect))
            return true;
        // Dario's "Daemon" skill is the summon of his storm daemon (MaelstromCellStormDaemon.cs).
        if (effect == MaelstromCellStormSummon) return true;
        if (id is not null && (id.Contains("Teleport", StringComparison.Ordinal)
            || (!forSummon && id.Contains("Daemon", StringComparison.Ordinal))
            || id.Contains("MemoryGame", StringComparison.Ordinal)
            || id.Contains("Bond", StringComparison.Ordinal)
            || id.Contains("Mark", StringComparison.Ordinal)
            || id.Contains("Souls", StringComparison.Ordinal)
            // These actions drive Arakaali's arena objects (ArakaaliTurret_A/B for SpiderGodActivateLaser,
            // live crash at 0x141c7a0e4; TeleportMarkerSerialized1..4 / SilkArakaali for ArakaaliHide, ActionType 724).
            || id.StartsWith("SpiderGodActivateLaser", StringComparison.Ordinal)
            || id.StartsWith("ArakaaliHide", StringComparison.Ordinal)
            || id.Contains("EmptyAction", StringComparison.Ordinal)
            || id.Contains("Emerge", StringComparison.Ordinal)
            || id.Contains("Retreat", StringComparison.Ordinal)
            // GA* GeometryAttack rows (e.g. GANavaliGoatmanLeapDamage, GAGoatmanLeapSlamDamage) and unbound
            // triggered/beam/explosion geometry payloads are secondary pieces paired with another action, not standalone swings.
            || IsLeapDamagePayload(id, effect)
            || (IsUnboundTriggeredPayload(catalog, id, effect)
                && !(variety.Row == 2405 && effect == LitaniusCurseNova)))) return false;
        // A summon row the tables give no attack, spell or projectile type (Piety's eye spawners: their
        // ActiveSkills rows carry no type at all) is still an action when the server can name what it raises;
        // anything else without a type is no action.
        if (!(catalog.IsAttack(effect) || catalog.IsSpell(effect) || catalog.IsProjectile(effect)) && !BossSummons.HasOverride(effect)) return false;
        // A skill on a corpse is no hit of its own: without one the client plays nothing (MonsterSkills.OnCorpse).
        return !MonsterSkills.IsCorpseSkill(effect);
    }

    internal static bool IsLeapDamagePayload(string id, int effect) =>
        id.StartsWith("GA", StringComparison.Ordinal) && id.Contains("Leap", StringComparison.Ordinal)
        // GemFrogLeapSlam pairs with GAGemFrogLeapSlam. Playing the latter alone asks the frog for GroundSlam.
        && (id.EndsWith("Damage", StringComparison.Ordinal) || id == "GAGemFrogLeapSlam")
        && SkillCatalog.ActionTypeId(effect) == "GeometryAttack";

    static bool CellsGhostBrutus(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 6171 && effect == 8514;

    internal static bool IsUnboundTriggeredPayload(SkillCatalog catalog, string id, int effect)
    {
        if (catalog.HasType(effect, "Triggered")) return true;
        string? actionType = SkillCatalog.ActionTypeId(effect);
        if (actionType is "TriggerBeam" or "MultiTriggerBeam" or "ExecuteGEAL") return true;
        if (actionType is not ("GeometryAttack" or "GeometrySpell" or "GeometryTrigger")) return false;
        if (SkillCatalog.EffectAnimationName(effect) is not null) return false;
        return id.Contains("Triggered", StringComparison.Ordinal)
            || id.Contains("GeometryAttack", StringComparison.Ordinal)
            || (actionType == "GeometrySpell" && (id.Contains("Explosion", StringComparison.Ordinal) || id.Contains("Explode", StringComparison.Ordinal)));
    }

    /// <summary>A summoned monster's kit: its whole usable effect list, not only its cooldown spells. A totem casts its
    /// Arc (no cooldown) as well as its shocked ground, a spider its Viper Strike, a summoned daemon its nova / ball
    /// lightning / storm cascade. <see cref="Effects"/> with <c>forSummon</c> keeps a summon's movement attacks; an effect
    /// that hits for nothing, summons nothing and fires nothing is no action. A cooldown spell stays a special (the summon
    /// idles between casts); a zero-cooldown one rotates at its cast time.</summary>
    public static IReadOnlyList<MonsterKitSkill> SummonKit(Player conn, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(conn);
        List<MonsterKitSkill> kit = [];
        foreach (int effect in Effects(catalog, variety, forSummon: true))
        {
            int effectLevel = catalog.MaxLevelAt(effect, level);
            var attack = AttackFor(conn, variety, level, effect, (ushort)(0x4000 + kit.Count));
            if (attack.Damage.IsZero && attack.Summon is null && attack.Projectile is null) continue;
            var (minRange, cdGroup) = KitSkillConstraints(catalog, effect, level, attack.Range);
            double cooldown = catalog.CooldownMs(effect, effectLevel) / 1000d;
            cooldown = Math.Max(cooldown, MonsterStormOrbCooldown(effect, GolemData.Skill(SkillsFor(conn), effect, level).Stats));
            kit.Add(new(effect, attack, cooldown)
            {
                MinRange = minRange,
                CooldownGroup = cdGroup,
            });
        }
        return kit;
    }

    /// <summary>A kit made only of the given effects (a mercenary's build skills), shaped as a unique's kit is (<see cref="Kit"/>):
    /// the effects <see cref="UniqueOrder"/> keeps, each with the cooldown the tables give it, its travel, buff or curse form,
    /// its barrage, teleport and damage-taken trigger marks, and only the ones that do something. The variety's own default
    /// attack is not put in front: for a mercenary variety that attack is the effect it leaves by.</summary>
    public static IReadOnlyList<MonsterKitSkill> KitFromEffects(Player conn, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<int> effects, MonsterModEffects? modifiers = null, bool keepUnshaped = false) =>
        KitFromEffects(conn, variety, level, effects, modifiers, keepUnshaped, null);

    public static IReadOnlyList<MonsterKitSkill> KitFromEffects(Player conn, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<int> effects, MonsterModEffects? modifiers, bool keepUnshaped, AttackWeapon? weapon)
    {
        var kit = BuildKit(conn, variety, level, UniqueOrder(SkillsFor(conn), variety, effects, keepUnshaped), null,
            unique: true, keepFirst: false, modifiers: modifiers, keepUnshaped: keepUnshaped, weapon: weapon);
        if (effects.Contains(MonsterSkills.MercenaryBoilingBlood))
            kit = [.. kit.Select(k => k with { Attack = k.Attack with { LeavesBoilingBlood = true } })];
        if (kit.Count <= 1 || (kit[0].Attack.Use is null && kit[0].TriggerThreshold == 0 && kit[0].CooldownSeconds <= 0))
            return kit;
        // Put a direct attack at slot 0 (preferring zero cooldown): SpawnMonster and walk-up fallbacks treat kit[0] as
        // the actor's default attack, so a build whose Skills1 starts with a hex or buff must not leave a Use skill there.
        int primary = -1;
        for (int i = 0; i < kit.Count; i++)
            if (!kit[i].ContinuationOnly && kit[i].Attack.Use is null && kit[i].TriggerThreshold == 0)
            {
                if (kit[i].CooldownSeconds <= 0) { primary = i; break; }
                if (primary < 0) primary = i;
            }
        if (primary <= 0) return kit;
        List<MonsterKitSkill> ordered = new(kit.Count) { kit[primary] with { Attack = kit[primary].Attack with { SkillId = 0x4000 } } };
        for (int i = 0; i < kit.Count; i++)
        {
            if (i == primary) continue;
            ordered.Add(kit[i] with { Attack = kit[i].Attack with { SkillId = (ushort)(0x4000 + ordered.Count) } });
        }
        return ordered;
    }

    /// <summary>A monster's own kit with a caller's extra specials appended (SpawnMonster's <c>extraKit</c>). An effect the
    /// kit already plays is not a second copy; every appended entry takes the next free kit id (0x4000 + its index), the id
    /// <see cref="SkillsOf"/> sends the actor and <see cref="Consume"/> matches its cooldown by.</summary>
    public static IReadOnlyList<MonsterKitSkill> WithExtra(IReadOnlyList<MonsterKitSkill> kit, IReadOnlyList<MonsterKitSkill>? extra)
    {
        if (extra is not { Count: > 0 }) return kit;
        List<MonsterKitSkill> appended = [];
        foreach (var entry in extra)
        {
            if (kit.Any(e => e.Effect == entry.Effect) || appended.Any(e => e.Effect == entry.Effect)) continue;
            appended.Add(entry with { Attack = entry.Attack with { SkillId = (ushort)(0x4000 + kit.Count + appended.Count) } });
        }
        return appended.Count > 0 ? [.. kit, .. appended] : kit;
    }

    /// <summary>A unique's effects: those <see cref="Effects"/> plays as hits, then those it plays as a travel, a buff on
    /// itself or a curse (MonsterSkills.ShapeOf; a Rogue Exile's Leap Slam, Enduring Cry, Temporal Chains), then its
    /// triggers on damage taken, which only the damage it takes plays (<see cref="DamageTakenThreshold"/>).</summary>
    public static IReadOnlyList<int> UniqueEffects(SkillCatalog catalog, MonsterCatalog.Variety variety) =>
        UniqueOrder(catalog, variety, variety.GrantedEffects ?? []);

    /// <summary>The candidates a unique plays, in the order of <see cref="UniqueEffects"/>: the usable ones, then the shaped ones,
    /// then the triggers on damage taken. Never the effect a mercenary leaves by.</summary>
    public static IReadOnlyList<int> UniqueOrder(SkillCatalog catalog, MonsterCatalog.Variety variety, IReadOnlyList<int> candidates,
        bool includeCompanionExtras = false)
    {
        bool allowCombos = MonsterControllers.For(variety) is null;
        List<int> effects = [];
        foreach (int effect in candidates)
        {
            if (MonsterKitHooks.HasEffectFilters && !MonsterKitHooks.AllowEffect(variety, effect, catalog.EffectId(effect))) continue;
            if ((IsUsable(catalog, variety, effect, auraAttacks: includeCompanionExtras)
                    || variety.Row == 6869 && effect == IncursionSummonPipe
                    || UsesBreachSniperLaser(variety, effect)
                    || UsesMonsterIceCrash(variety, effect)
                    || (allowCombos && MonsterCombos.HasCombo(catalog, variety, effect)))
                && !effects.Contains(effect))
                effects.Add(effect);
        }
        foreach (bool trigger in new[] { false, true })
            foreach (int effect in candidates)
                if (effect >= 0 && !effects.Contains(effect) && !catalog.CastsOnDeath(effect) && !IsLeavePortal(catalog, effect)
                    && !Game.IsAttackHitSpell(catalog, effect) && !Game.IsCycloneSpell(catalog, effect)
                    && !MonsterSkills.WaitsForCorpseConsume(catalog, effect)
                    && !MonsterCandidateCues.IsInternalPayload(variety, effect)
                    && (!IsUnsafeGenericTarget(effect) || MonsterSkills.TargetsMonsterAlly(effect) || (includeCompanionExtras && !trigger && catalog.HasType(effect, "Buff") && !catalog.IsAura(effect)))
                    && !IsMissingContactAnimationPool(catalog, variety, effect)
                    && !IsMissingTransitionable(variety, effect)
                    && !(MonsterKitHooks.HasEffectFilters && !MonsterKitHooks.AllowEffect(variety, effect, catalog.EffectId(effect)))
                    && IsDamageTakenTrigger(catalog, effect) == trigger
                    && (MonsterSkills.ShapeOf(catalog, effect) is not null
                        || (includeCompanionExtras && !trigger && !catalog.IsAura(effect)
                            && catalog.EffectId(effect) != "DoLiterallyNothing"
                            && (catalog.HasType(effect, "Mark") || catalog.HasType(effect, "Trapped")
                                || catalog.HasType(effect, "SummonsTotem")))
                        || trigger && (catalog.IsAttack(effect) || catalog.IsSpell(effect))))
                    effects.Add(effect);
        return effects;
    }

    /// <summary>Whether the effect is cast when its user has taken damage (<c>cast_on_damage_taken_%</c>: a Rogue Exile's
    /// EnfeebleOnDamageTaken, MoltenShellOnDamageTaken, ImmortalCallOnDamageTaken). It is no move the monster picks: the
    /// damage it takes sets it off.</summary>
    public static bool IsDamageTakenTrigger(SkillCatalog catalog, int effect) => DamageTakenThreshold(catalog, effect, 1) > 0;

    /// <summary>How much damage the monster takes before the trigger fires at this level
    /// (<c>cast_on_damage_taken_threshold</c>, at least 1); 0 when the effect is no trigger on damage taken.</summary>
    public static int DamageTakenThreshold(SkillCatalog catalog, int effect, int level)
    {
        if (effect < 0 || !(Stat.CastOnDamageTakenPct is var chance)) return 0;
        var stats = catalog.EffectStats(effect, level);
        if (!stats.Any(stat => stat.Item1 == chance && stat.Item2 > 0)) return 0;
        uint? threshold = Stat.CastOnDamageTakenThreshold;
        return Math.Max(1, stats.FirstOrDefault(stat => stat.Item1 == threshold).Item2);
    }

    /// <summary>The life a kit monster just lost to a hit (the hit funnel, Game.ApplyMonsterHitLocked): it counts toward
    /// each of its triggers on damage taken. In the area's frame.</summary>
    public static void TakeDamage(SpawnedMonster monster, long lost, bool dot = false)
    {
        if (lost <= 0) return;
        foreach (var entry in monster.Kit)
            if (entry.TriggerThreshold > 0 && (!dot || entry.TriggerTracksDot))
                monster.KitDamageTaken[entry.Effect] = monster.KitDamageTaken.GetValueOrDefault(entry.Effect) + lost;
    }

    /// <summary>Its kit: the effect the monster's own default attack uses first (so a boss keeps the attack it had
    /// before the kit), then the variety's other effects in its order. Empty for anything that is not a kit boss.</summary>
    /// <param name="defaultAttack">The attack the monster would have swung without a kit: the kit's first entry is that
    /// same attack under the kit's own id, so a boss fights with the reach, speed and damage it had before.</param>
    /// <param name="unique">A hostile unique monster (a Rogue Exile): it plays its kit like a boss, bar or not.</param>
    public static IReadOnlyList<MonsterKitSkill> Kit(Player player, MonsterCatalog.Variety variety, byte level,
        int defaultEffect = -1, MonsterAttack? defaultAttack = null, bool unique = false) =>
        Kit(player, variety, level, defaultEffect, defaultAttack, unique, null, 1);

    public static IReadOnlyList<MonsterKitSkill> Kit(Player player, MonsterCatalog.Variety variety, byte level,
        int defaultEffect, MonsterAttack? defaultAttack, bool unique, MonsterModEffects? modifiers, double mapDamage)
    {
        var catalog = SkillsFor(player);
        if (!IsKitBoss(catalog, variety) && !(unique && UniqueEffects(catalog, variety).Count > 1)) return [];
        IReadOnlyList<int> effects = unique ? UniqueEffects(catalog, variety) : Effects(catalog, variety);
        // Brutus, Lord Incarcerator: the whole kit the tables give him, with our tuning for the three abilities that
        // needed it. His spiked ground places a delayed strike whose impact art is the boss's own spike effect at the
        // skill's radius, laid out on rings by BossMoves. His chain hook is a ranged skill whose hit BrutusHookPolish
        // resolves. His ground slam casts from range too, so he does not have to walk into the player for it.
        if (variety.Id == BrutusVariety)
            return [.. BuildKit(player, variety, level, effects, defaultAttack: null, unique, keepFirst: true,
                    modifiers, mapDamage)
                .Select(entry => entry.Effect switch
                {
                    3971 => entry with
                    {
                        Attack = entry.Attack with
                        {
                            // The skill's own row carries no area radius, so the tuned base is scaled by the same
                            // area modifiers BuildKit applied to the rest of the kit (map/rarity area scaling).
                            AreaRadius = BrutusSpikeRadius * (modifiers?.AreaScaleFactor ?? 1),
                            Strike = new MonsterDelayedStrike(BrutusSpikeDelay, null, BrutusSpikeArt(),
                                BrutusSpikeImpactSeconds, false),
                        },
                    },
                    2395 => entry with
                    {
                        // BrutusHookPolish owns this contact (MonsterKitHooks.AddContactOwner): the native swing lands
                        // nothing, and the module lands the skill's own scaled attack at the clip's contact.
                        Attack = entry.Attack with { Ranged = true, Range = BrutusHookRange, StationaryAttack = true },
                        MinRange = BrutusHookMinRange,
                    },
                    BrutusGroundSlamEffect => entry with
                    {
                        Attack = entry.Attack with
                        {
                            Ranged = true,
                            Range = BrutusSlamRange,
                            AreaRadius = GroundSlamWave.GenericAreaRadius,
                            StationaryAttack = true,
                        },
                    },
                    BrutusMultiSlamEffect => entry with
                    {
                        // GrantedEffectStatSets row 8081 carries action_attack_or_cast_time_uses_animation_length and
                        // active_skill_attack_speed_+%_final = -25%, so the client plays the 3.5 s multislam clip over
                        // 3.5 / 0.75 = 4.667 s. Match Attack.Seconds so BusyUntil and combo slam timings stay synced.
                        Attack = entry.Attack with
                        {
                            Seconds = entry.Attack.Seconds / 0.75,
                            StationaryAttack = true,
                        },
                        CooldownSeconds = Math.Max(entry.CooldownSeconds, entry.Attack.Seconds / 0.75 + 1.5),
                    },
                    _ => entry,
                })];
        if (defaultEffect >= 0 && effects.Contains(defaultEffect) && !IsDamageTakenTrigger(catalog, defaultEffect)) effects = [defaultEffect, .. effects.Where(e => e != defaultEffect)];
        return BuildKit(player, variety, level, effects, defaultAttack, unique, keepFirst: true, modifiers, mapDamage);
    }

    const string FallbackSpikeArt = "Metadata/Effects/Spells/monsters_effects/act1/brute/spikes/spike.ao";

    /// <summary>The client's own Brutus spike art: the MiscAnimated row <c>BrutusGroundSpike</c>, looked up by Id so a
    /// patch that reorders the table cannot move it; the fallback path when the table has no such row.</summary>
    static string LoadBrutusSpikeArt()
    {
        if (!GameServer.Core.ClientTables.Has("MiscAnimated")) return FallbackSpikeArt;
        foreach (var row in GameServer.Core.ClientTables.TableOrEmpty("MiscAnimated"))
            if (row.TextOrNull("Id") == "BrutusGroundSpike" && row.TextOrNull("AOFile") is { } art) return art;
        return FallbackSpikeArt;
    }

    static string BrutusSpikeArt() => BrutusSpikeArtPath;

    /// <summary>The entries of a kit for these effects, in order. <paramref name="keepFirst"/>: the first entry is kept whatever
    /// it does (it is the monster's own default attack); without it every entry must do something.</summary>
    static IReadOnlyList<MonsterKitSkill> BuildKit(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<int> effects, MonsterAttack? defaultAttack, bool unique, bool keepFirst,
        MonsterModEffects? modifiers = null, double mapDamage = 1, bool keepUnshaped = false,
        AttackWeapon? weapon = null)
    {
        var catalog = SkillsFor(player);
        List<MonsterKitSkill> kit = [];
        var comboChildIds = new Dictionary<int, ushort>();
        // A combo parent fires its children from its clip events, so they leave the list only when it builds.
        var boundChildren = unique ? MonsterCombos.ChildrenOfBuiltParents(player, variety, level, effects) : null;
        foreach (int effect in effects)
        {
            // The first entry stays a monster's own attack whatever it is; the other entries must be something.
            if (variety.Row == 8637 && ErsiVolatileRing.IsChild(effect)) continue;
            if (variety.Row == 9413 && (BeidatProjectiles.IsAxeChild(effect) || effect == BeidatProjectiles.SnipeImpact)) continue;
            // The companion creates its shield on release without a damage payload.
            bool kept = kit.Count == 0 && keepFirst
                || keepUnshaped && catalog.EffectId(effect) == "FrostShieldMercenary";
            if (NamharimAttacks.IsNamharim(variety) && effect is (NamharimAttacks.Entangle or NamharimAttacks.AmbushImpact
                or NamharimAttacks.ProwlTrigger or NamharimAttacks.ProwlSpike)) continue;
            if (JanaarAttacks.IsDashChild(variety, effect) || JanaarAttacks.IsScreechChild(variety, effect)) continue;

            bool saresh = SareshPhase.Continuation(variety, effect);
            if (!kept && !saresh && boundChildren is not null && boundChildren.Contains(effect) && !MonsterSkills.IsFleshrendRaise(effect)) continue;
            int effectLevel = catalog.MaxLevelAt(effect, level);
            double cooldown = catalog.CooldownMs(effect, effectLevel) / 1000d;
            if (variety.Id == KrowVariety && effect == KrowSlaverTaunt)
            {
                var tauntStats = GolemData.Skill(catalog, effect, level).Stats;
                double cast = Math.Max(0.5, catalog.CastTimeMs(effect) / 1000d);
                var taunt = AttackFor(player, variety, level, effect, (ushort)(0x4000 + kit.Count)) with
                {
                    Effect = effect, Damage = DamagePacket.Empty, Projectile = null, Spell = true, Ranged = true,
                    Range = 55, Seconds = cast,
                    Use = new(MonsterSkillShape.TargetDebuff, 0, cast, tauntStats),
                };
                kit.Add(new(effect, taunt, Math.Max(cooldown, 6.0)));
                continue;
            }
            if (DistantMemory.IsPhaseEffect(variety, effect))
            {
                if (!DistantMemory.IsGuardianArea(player.Layout.Id, variety.Row)) continue;
                ushort phaseId = (ushort)(0x4000 + kit.Count);
                var phaseBase = AttackFor(player, variety, level, effect, phaseId) with { Effect = effect };
                var phaseAttack = DistantMemory.PhaseAttack(player, variety, phaseBase, effect);
                var (phaseMinRange, phaseGroup) = KitSkillConstraints(catalog, effect, level, phaseAttack.Range);
                kit.Add(new(effect, phaseAttack, Math.Max(cooldown, 8)) { MinRange = phaseMinRange, CooldownGroup = phaseGroup });
                continue;
            }
            if (SyntheteVolatiles.Handles(variety, effect))
            {
                if (player.Layout.Id == SyntheteMark.Area)
                    kit.Add(SyntheteVolatiles.Skill(catalog, variety, effect, (ushort)(0x4000 + kit.Count)));
                continue;
            }
            bool memoryQuicksand = DistantMemory.IsQuicksandEffect(variety, effect);
            if (memoryQuicksand && !DistantMemory.IsGuardianArea(player.Layout.Id, variety.Row)) continue;
            if (SyntheteMark.Handles(variety, effect))
            {
                if (player.Layout.Id != SyntheteMark.Area) continue;
                ushort markId = (ushort)(0x4000 + kit.Count);
                var mark = AttackFor(player, variety, level, effect, markId) with { Effect = effect };
                var markUse = SyntheteMark.Use(catalog, level);
                var markStats = GolemData.Skill(catalog, effect, level).Stats;
                double range = catalog.IsSpell(effect)
                    ? Math.Max(mark.Range, Math.Min(variety.AggroRange, ActionClasses.SpellActionDistance(effect, key => markStats.GetValueOrDefault(key))))
                    : Math.Max(variety.AggroRange, mark.Range);
                var (minimum, group) = KitSkillConstraints(catalog, effect, level, range);
                kit.Add(new(effect, ScaleNewNativeAction(mark with { Use = markUse, Range = range }), Math.Max(cooldown, markUse.Seconds + 2))
                    { MinRange = minimum, CooldownGroup = group });
                continue;
            }
            if (memoryQuicksand)
            {
                var sand = DistantMemory.QuicksandAttack(player, variety, level, AttackFor(player, variety, level, effect, (ushort)(0x4000 + kit.Count)) with { Effect = effect }, effect);
                var (sandMinRange, sandGroup) = KitSkillConstraints(catalog, effect, level, sand.Range);
                kit.Add(new(effect, ScaleNewNativeAction(sand), cooldown) { MinRange = sandMinRange, CooldownGroup = sandGroup });
                continue;
            }
            bool isBarrage = BossMoves.IsBarrage(catalog, effect, level);
            if (TowerPair.EmpowerSkill(variety, effect) || TowerProjectiles(variety, effect)
                || TowerLevitation(variety, effect) || TowerWallHook(variety, effect)
                || AhuatotliBloodMeteors(variety, effect)
                || variety.Row == TowerPair.Bazur && effect is 6710 or 6712
                || StrandBladeFlurry(variety, effect) || CellsGhostBrutus(variety, effect) || JeineiCloneArrows.Handles(variety, effect))
            {
                var actionStats = GolemData.Skill(catalog, effect, level).Stats;
                var nativeAttack = AttackFor(player, variety, level, effect, (ushort)(0x4000 + kit.Count)) with { Effect = effect };
                if (TowerPair.EmpowerSkill(variety, effect))
                {
                    double duration = actionStats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                    if (duration <= 0) continue;
                    kit.Add(new(effect, nativeAttack with
                    {
                        Effect = effect, Damage = DamagePacket.Empty, Projectile = null, Spell = true,
                        Seconds = 2, Ranged = true, Range = 85,
                        Use = new(MonsterSkillShape.TargetDebuff, 0, duration, actionStats),
                    }, duration + 2));
                    continue;
                }
                if (TowerProjectiles(variety, effect))
                {
                    bool levitating = effect == 6673;
                    string path = "Metadata/Projectiles/" + (levitating ? "ShavronneLevitatingProjectile" : "ShavronneProjectile");
                    if (catalog.Projectile(path) is not { } art) continue;
                    double radius = SkillArea.Radius(10, key => actionStats.GetValueOrDefault(key), spell: true);
                    var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, true, 2)
                    {
                        AreaRadius = radius,
                        LandingArt = "Metadata/Effects/Spells/monsters_effects/act4/shavronne/projectile_explode.ao",
                    };
                    var (min, max) = Monsters.BaseDamage(variety, level) ?? (8, 12);
                    var damage = nativeAttack.Damage.IsZero
                        ? DamagePacket.Of(DamageType.Lightning, min * .9, max * .9) : nativeAttack.Damage;
                    double cast = catalog.CastTimeMs(effect) / 1000d;
                    kit.Add(new(effect, ScaleNewNativeAction(nativeAttack with
                    {
                        Damage = damage, Effect = effect, Spell = true, Seconds = cast, Range = 70,
                        Ranged = true, AreaRadius = radius, Projectile = shot,
                        Use = new(MonsterSkillShape.TargetDebuff, 0, cast, actionStats),
                    }), Math.Max(cooldown, cast + 5)) { CooldownGroup = 6715 });
                    continue;
                }
                if (AhuatotliBloodMeteors(variety, effect))
                {
                    if (catalog.Projectile(DelveBloodMeteorPath) is not { } art) continue;
                    // 9948 and 9949 carry no radius stat: the landing radius of 10 is our own value (scaled by any
                    // area stat); the collision radius is the Projectiles row's.
                    double radius = SkillArea.Radius(10, key => actionStats.GetValueOrDefault(key), spell: true);
                    var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, true,
                        catalog.ProjectileContactCells(art.Id) ?? 2)
                    {
                        AreaRadius = radius,
                    };
                    double cast = catalog.CastTimeMs(effect) / 1000d;
                    kit.Add(new(effect, ScaleNewNativeAction(nativeAttack with
                    {
                        Effect = effect, Spell = true, Seconds = cast, Ranged = true,
                        AreaRadius = radius, Range = 70, Projectile = shot,
                        Use = new(MonsterSkillShape.TargetDebuff, 0, cast, actionStats),
                    }), cooldown));
                    continue;
                }
                if (TowerLevitation(variety, effect))
                {
                    double radius = AreaRadius(catalog, effect, level)
                        ?? SkillArea.Radius(18, key => actionStats.GetValueOrDefault(key), spell: false);
                    kit.Add(new(effect, ScaleNewNativeAction(nativeAttack with
                    {
                        Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d,
                        AreaRadius = radius, Range = 52, Ranged = true, Projectile = null,
                        AreaHitsAllPlayers = true,
                        Use = new(MonsterSkillShape.TargetDebuff, 0, 0, actionStats),
                    }), Math.Max(cooldown, 11)));
                    continue;
                }
                if (TowerWallHook(variety, effect))
                {
                    kit.Add(new(effect, ScaleNewNativeAction(nativeAttack with
                    {
                        Effect = effect, Projectile = null, Range = 60, Ranged = true, StationaryAttack = true,
                        Use = new(MonsterSkillShape.TargetDebuff, 0, 0, new Dictionary<uint, int>()),
                    }), Math.Max(cooldown, 7)) { MinRange = 14, CooldownGroup = 6367 });
                    continue;
                }
                if (variety.Row == TowerPair.Bazur && effect is 6710 or 6712)
                {
                    var slam = Shaped(player, variety, level, effect, nativeAttack) ?? (nativeAttack with
                    {
                        AreaRadius = AreaRadius(catalog, effect, level) ?? 14,
                        Range = Math.Max(nativeAttack.Range, 28), Ranged = true,
                    });
                    kit.Add(new(effect, ScaleNewNativeAction(slam), Math.Max(cooldown, 6.5)) { CooldownGroup = 6710 });
                    continue;
                }
                if (StrandBladeFlurry(variety, effect))
                {
                    double range = 2 * SkillArea.Radius(22, key => actionStats.GetValueOrDefault(key), spell: false);
                    kit.Add(new(effect, ScaleNewNativeAction(nativeAttack with
                    {
                        Effect = effect, Projectile = null, Range = range, Ranged = true,
                        StationaryAttack = true, AreaHitsAllPlayers = true,
                        Use = new(MonsterSkillShape.TargetDebuff, 0, 0, actionStats),
                    }), Math.Max(cooldown, 7)));
                    continue;
                }
                if (CellsGhostBrutus(variety, effect))
                {
                    double delay = actionStats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                    if (delay <= 0) continue;
                    double radius = AreaRadius(catalog, effect, level) ?? 16;
                    kit.Add(new(effect, ScaleNewNativeAction(nativeAttack with
                    {
                        Effect = effect, Projectile = null, AreaRadius = radius, AreaAtSelf = false,
                        Range = Math.Max(nativeAttack.Range, 55), Ranged = true,
                        Strike = new(delay, RottingCoreSoulsEncounter.ShavBrutusPrepArt,
                            RottingCoreSoulsEncounter.ShavBrutusBigArt, 1.3, StrikesTogether: false),
                    }), Math.Max(cooldown, 10.5)));
                    continue;
                }
                if (JeineiCloneArrows.Handles(variety, effect))
                {
                    var cloneArrow = nativeAttack with
                    {
                        Effect = effect, Ranged = true, Range = Math.Max(nativeAttack.Range, 50),
                        Damage = DamagePacket.Empty, Projectile = null, Release = null, ReleaseEffect = null,
                    };
                    cloneArrow = effect == JeineiCloneArrows.Trap
                        ? cloneArrow with { Trap = cloneArrow }
                        : cloneArrow with { Use = new(MonsterSkillShape.TargetDebuff, 50, 0, new Dictionary<uint, int>()) };
                    kit.Add(new(effect, cloneArrow, Math.Max(cooldown, 5)));
                    continue;
                }
            }
            bool isTeleport = BossMoves.IsTeleport(catalog, effect);
            int trigger = DamageTakenThreshold(catalog, effect, effectLevel);
            ushort id = (ushort)(0x4000 + kit.Count);
            if (NapuatziSpectralVipers.Handles(variety, effect)
                && NapuatziSpectralVipers.Build(player, variety, level, id) is { } summonVipers)
            {
                kit.Add(new(effect, ScaleNewNativeAction(summonVipers), cooldown));
                continue;
            }
            if (KaruiDashSlam.Handles(variety, effect))
            {
                kit.Add(new(effect, ScaleNewNativeAction(KaruiDashSlam.Build(player, variety, level, id)), cooldown));
                continue;
            }
            if (ScorpionBackstab.Handles(variety, effect))
            {
                var backstab = ScorpionBackstab.Build(player, variety, level, effect, id);
                kit.Add(new(effect, ScaleNewNativeAction(backstab), cooldown)
                {
                    ContinuationOnly = effect == ScorpionBackstab.Strike,
                });
                continue;
            }
            if (SinPurgerGroundBeams.Handles(variety, effect))
            {
                kit.Add(new(effect, ScaleNewNativeAction(SinPurgerGroundBeams.Build(player, variety, level, id)), cooldown));
                continue;
            }
            if (DropBearAmbush.Handles(variety, effect))
            {
                var fall = AttackFor(player, variety, level, effect, id) with { Effect = effect };
                kit.Add(new(effect, ScaleNewNativeAction(fall), 0) { ContinuationOnly = true });
                continue;
            }
            if (effect == MonsterSkills.BirdmanConsumeCorpse)
            {
                kit.Add(MonsterSkills.BirdmanCorpseSkill(player, variety, level, id));
                continue;
            }
            if (NamharimAttacks.IsNamharim(variety) && effect == NamharimAttacks.VineTrap)
            {
                var trap = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = .5, Range = 43, Ranged = true, Use = null,
                    Projectile = null, Damage = DamagePacket.Empty,
                };
                kit.Add(new(effect, ScaleNewNativeAction(trap), cooldown));
                continue;
            }
            if (NamharimAttacks.IsAmbush(variety, effect))
            {
                var ambush = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = effect == NamharimAttacks.FirstAmbush ? 3 : 2, Range = 50,
                    Ranged = true, Use = null, Damage = DamagePacket.Empty,
                };
                kit.Add(new(effect, ScaleNewNativeAction(ambush), Math.Max(cooldown, 8)));
                if (kit.All(entry => entry.Effect != NamharimAttacks.AmbushImpact))
                {
                    var hit = AttackFor(player, variety, level, NamharimAttacks.AmbushImpact, (ushort)(id + 1)) with
                    {
                        Effect = NamharimAttacks.AmbushImpact, AreaRadius = 18, AreaHitsAllPlayers = true,
                    };
                    kit.Add(new(NamharimAttacks.AmbushImpact, ScaleNewNativeAction(hit), 0)
                        { ContinuationOnly = true });
                }
                continue;
            }
            if (NamharimAttacks.IsProwl(variety, effect))
            {
                var prowl = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = 1.5, Range = 70, Ranged = true,
                    Use = null, Damage = DamagePacket.Empty,
                };
                var spike = AttackFor(player, variety, level, NamharimAttacks.ProwlSpike, (ushort)(id + 1)) with
                {
                    Effect = NamharimAttacks.ProwlSpike, AreaRadius = 14, AreaHitsAllPlayers = true,
                };
                kit.Add(new(effect, ScaleNewNativeAction(prowl), cooldown));
                kit.Add(new(NamharimAttacks.ProwlSpike, ScaleNewNativeAction(spike), 0)
                    { ContinuationOnly = true });
                continue;
            }
            if (JanaarAttacks.IsDash(variety, effect))
            {
                var dash = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Range = 60, Ranged = true,
                    Use = null, Damage = DamagePacket.Empty,
                };
                var bolt = AttackFor(player, variety, level, JanaarAttacks.DashBolt, (ushort)(id + 1)) with
                {
                    Effect = JanaarAttacks.DashBolt, Ranged = true,
                };
                kit.Add(new(effect, ScaleNewNativeAction(dash), cooldown));
                kit.Add(new(JanaarAttacks.DashBolt, ScaleNewNativeAction(bolt), 0) { ContinuationOnly = true });
                continue;
            }
            if (JanaarAttacks.IsScreech(variety, effect))
            {
                var scream = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Range = 85, Ranged = true,
                    Use = null, Damage = DamagePacket.Empty,
                };
                kit.Add(new(effect, ScaleNewNativeAction(scream), cooldown));
                kit.Add(new(JanaarAttacks.ScreechWave,
                    AttackFor(player, variety, level, JanaarAttacks.ScreechWave, (ushort)(id + 1)) with
                    { Effect = JanaarAttacks.ScreechWave, Damage = DamagePacket.Empty }, 0)
                    { ContinuationOnly = true });
                continue;
            }
            if (LioneyeDelayedBarrage.Handles(variety, effect))
            {
                var barrage = LioneyeDelayedBarrage.Build(player, variety, level, id);
                kit.Add(new(effect, ScaleNewNativeAction(barrage), cooldown));
                continue;
            }
            if (LioneyeRetractArrows.Handles(variety, effect))
            {
                var retract = LioneyeRetractArrows.Build(player, variety, level, id);
                kit.Add(new(effect, ScaleNewNativeAction(retract), cooldown));
                continue;
            }
            if (BreachMassFlicker.Handles(variety, effect))
            {
                kit.Add(new(effect, ScaleNewNativeAction(BreachMassFlicker.Build(player, variety, level, id)),
                    cooldown));
                continue;
            }
            if (AukunaFlickerThrust.Handles(variety, effect))
            {
                var thrust = AukunaFlickerThrust.Build(player, variety, level, id);
                kit.Add(new(effect, ScaleNewNativeAction(thrust), cooldown));
                continue;
            }
            if (ThornmaulWall(variety, effect))
            {
                var wall = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Damage = DamagePacket.Empty,
                    Range = 55, Spell = true, Projectile = null, Use = null,
                };
                kit.Add(new(effect, ScaleNewNativeAction(wall), Math.Max(cooldown, 12)));
                continue;
            }
            if (BetrayalVines.Handles(variety, effect))
            {
                var cast = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Range = 38, Spell = true, Ranged = true,
                    Projectile = null, Use = null, Damage = DamagePacket.Empty,
                };
                kit.Add(new(effect, cast, Math.Max(cooldown, 6)));
                continue;
            }
            if (ErsiVolatileRing.Handles(variety, effect))
            {
                var cast = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = 3.166, Range = 38, Ranged = true, Damage = DamagePacket.Empty,
                    Projectile = null, Use = null,
                };
                var impact = AttackFor(player, variety, level, ErsiVolatileRing.Impact, (ushort)(id + 1)) with
                {
                    Effect = ErsiVolatileRing.Impact, AreaRadius = 28, AreaHitsAllPlayers = true,
                };
                kit.Add(new(effect, ScaleNewNativeAction(cast), Math.Max(cooldown, 6)));
                kit.Add(new(ErsiVolatileRing.Impact, ScaleNewNativeAction(impact), 0)
                    { ContinuationOnly = true });
                continue;
            }
            if (variety.Row == 9413 && effect == BeidatProjectiles.Snipe)
            {
                if (BeidatProjectiles.SnipeAttacks(player, variety, level, id) is not { } snipe) continue;
                kit.Add(new(effect, ScaleNewNativeAction(snipe.Shot), Math.Max(cooldown, 6)));
                kit.Add(new(BeidatProjectiles.SnipeImpact, ScaleNewNativeAction(snipe.Impact), 0)
                    { ContinuationOnly = true });
                continue;
            }
            if (variety.Row == 5176 && effect == MonsterSkills.HydraTeleportShot)
            {
                if (player.Layout.Id != "MapWorldsHydra") continue;
                var teleport = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect,
                    Seconds = catalog.CastTimeMs(effect) / 1000d,
                    Damage = DamagePacket.Empty,
                    Range = MonsterSkills.TravelReach,
                    Projectile = null,
                    Use = new(MonsterSkillShape.Travel, 0, 0, new Dictionary<uint, int>(), MonsterSkills.TravelMinRange),
                };
                kit.Add(new(effect, teleport, cooldown > 0 ? cooldown : BossMoves.TeleportCooldown)
                {
                    IsTeleport = true,
                    MinRange = MonsterSkills.TravelMinRange,
                });
                continue;
            }
            if (HydraDoomArrowSkill(variety, effect))
            {
                var arrow = AttackFor(player, variety, level, effect, id);
                double radius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(5,
                    stat => ArenaHazards.Stat(player, effect, level, stat), spell: false);
                var doom = arrow with
                {
                    Effect = effect, Projectile = null, Strike = null, AreaRadius = radius,
                    Ranged = true, StationaryAttack = true,
                };
                kit.Add(new(effect, modifiers is null ? ApplyNativeConversion(doom, level) : ScaleAttack(doom), cooldown));
                continue;
            }
            if (variety.Row == 9413 && effect == BeidatProjectiles.AxeThrow)
            {
                var children = BeidatProjectiles.AxeChildren(player, variety, level, (ushort)(id + 1)).ToArray();
                if (children.Length != 3) continue;
                var cast = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Damage = DamagePacket.Empty, Projectile = null, Ranged = true, Range = 55,
                };
                kit.Add(new(effect, ScaleNewNativeAction(cast), Math.Max(cooldown, 5)));
                foreach (var child in children)
                    kit.Add(new(child.Effect!.Value, ScaleNewNativeAction(child), 0) { ContinuationOnly = true });
                continue;
            }

            if (variety.Row == 9262 && effect == ExpeditionIceQuake)
            {
                var quake = BuildExpeditionIceQuake(player, variety, level, id);
                var scaledQuake = MonsterCombos.ScaleComboAttack(quake, modifiers ?? MonsterModEffects.None,
                    c => modifiers is null ? ApplyNativeConversion(c, level) : ScaleAttack(c));
                kit.Add(new(effect, scaledQuake, Math.Max(cooldown, scaledQuake.Seconds)));
                continue;
            }
            // These casts can have no direct damage. Their contact handlers own the payload,
            // even when a generic animation binding also matches the parent.
            if (IsEncounterCast(variety, effect))
            {
                var cast = AttackFor(player, variety, level, effect, id) with { Effect = effect };
                if (Shaped(player, variety, level, effect, cast) is { } shapedCast)
                {
                    var (minimum, group) = KitSkillConstraints(catalog, effect, level, shapedCast.Range);
                    kit.Add(new(effect, ScaleNewNativeAction(shapedCast), cooldown) { MinRange = minimum, CooldownGroup = group });
                }
                continue;
            }
            if (unique && !MonsterSkills.IsFleshrendRaise(effect)
                && MonsterCombos.HasCombo(catalog, variety, effect))
            {
                if (MonsterCombos.BuildParentAttack(player, variety, level, effect, id, comboChildIds) is { } combo)
                {
                    double comboCd = effect == MonsterCandidateCues.SewerCascade || MonsterCandidateCues.IsSentinelCascade(effect) ? cooldown
                        : Math.Max(cooldown, Math.Max(combo.Seconds + 1.5, 4.0));
                    var scaledCombo = MonsterCombos.ScaleComboAttack(combo, modifiers ?? MonsterModEffects.None,
                        c => modifiers is null ? ApplyNativeConversion(c, level) : ScaleAttack(c));
                    var (comboMin, comboGroup) = KitSkillConstraints(catalog, effect, level, scaledCombo.Range);
                    kit.Add(new(effect, scaledCombo, comboCd) { MinRange = comboMin, CooldownGroup = comboGroup });
                    continue;
                }
            }
            if (variety.Row == 6688 && effect == SiloEnrageEffect)
            {
                if (player.Layout.Id != "MapWorldsSilo") continue;
                var stance = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect,
                    Seconds = catalog.CastTimeMs(effect) / 1000d,
                    Damage = DamagePacket.Empty,
                    Ranged = true,
                    Range = variety.AggroRange,
                    Use = new(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>()),
                };
                kit.Add(new(effect, stance, .1));
                continue;
            }
            var built = AttackFor(player, variety, level, effect, id, weapon);
            // Clone arrows spawn their archer at impact, after the projectile chooses the landing cell.
            // The Necromancers' Revive reads as a summon by its name too (MonsterKits).
            if (IsMercenaryArrowClone(effect) || MonsterSkills.IsNecromancerRevive(effect))
                built = built with { Summon = null };
            // A unique's default skill that places a totem or a minion is that summon, not the plain hit its default
            // attack makes of it (Vickas Giantbone's Ethereal Knives totem).
            bool keepsDefault = kit.Count == 0 && defaultAttack is not null && !(unique && built.Summon is not null);
            var attack = (keepsDefault
                ? defaultAttack! with { SkillId = id } : built) with { Effect = effect };
            // Monster Bladefall: shaped here so every kit path (kit boss, unique-only, effects-only) takes it.
            if (IsMonsterBladefall(effect) && attack.Summon is null && attack.Storm is null
                && Shaped(player, variety, level, effect, attack) is { } bladefall)
                attack = bladefall;
            var resolvedUse = unique && !IsStagedCast(variety, effect) ? MonsterSkills.UseOf(catalog, effect, level) : null;
            if (resolvedUse is null && unique && keepUnshaped && catalog.HasType(effect, "Mark"))
            {
                var markStats = GolemData.Skill(catalog, effect, level).Stats;
                resolvedUse = new MonsterSkillUse(MonsterSkillShape.Curse, 0, 10.0, markStats);
            }
            // The cast creates the field. Its timed children, not the parent, deal the damage.
            if ((variety.Row, effect) is (8697, 10193) or (8700, 9866) or (8720, >= 8628 and <= 8637 or 9720))
            {
                kit.Add(new(effect, Scaled(attack with
                {
                    Ranged = true, Range = Math.Min(variety.Row == 8720 ? 65 : 55, variety.AggroRange),
                    Projectile = null, Damage = DamagePacket.Empty,
                }), cooldown));
                continue;
            }
            if (IsTravelSpin(variety, effect))
            {
                int durationMs = GolemData.Skill(catalog, effect, level).Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
                kit.Add(new(effect, Scaled(attack with
                {
                    Use = new(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>()),
                    Seconds = durationMs > 0 ? durationMs / 1000d : 2,
                    Range = Math.Min(45, variety.AggroRange), AreaHitsAllPlayers = true,
                    AreaRadius = AreaRadius(catalog, effect, level) ?? 12,
                }), cooldown > 0 ? cooldown : 6));
                continue;
            }
            if (SareshPhase.Continuation(variety, effect))
            {
                var continuation = AttackFor(player, variety, level, effect, id) with { Effect = effect };
                kit.Add(new(effect, continuation, 0) { ContinuationOnly = true });
                continue;
            }
            if (resolvedUse is { } use)
            {
                // A travel reaches as far as it carries the monster; a buff on itself is used from where it sees the
                // player; a spell on the player or a corpse (a curse, Volatile Dead) from as far as its action reaches.
                var useStats = GolemData.Skill(catalog, effect, level).Stats;
                int UseStat(uint key) => useStats.GetValueOrDefault(key);
                double reach = use.Shape == MonsterSkillShape.Travel ? MonsterSkills.TravelReach
                    : use.Shape != MonsterSkillShape.Self && catalog.IsSpell(effect)
                        ? Math.Max(attack.Range, Math.Min(variety.AggroRange, ActionClasses.SpellActionDistance(effect, UseStat)))
                        : Math.Max(variety.AggroRange, attack.Range);
                attack = attack with { Use = use, Range = reach };
                cooldown = MonsterSkills.UseNativeCooldown(effect) ? cooldown
                    : isTeleport ? (cooldown > 0 ? cooldown : BossMoves.TeleportCooldown)
                    : MonsterSkills.IsCyclone(effect) ? Math.Max(cooldown, 5.0)
                    : BossMoves.IsMove(catalog, effect) ? (cooldown > 0 ? Math.Max(cooldown, 3) : BossMoves.MoveCooldown)
                    : use.Shape == MonsterSkillShape.Travel ? Math.Max(cooldown, 3)
                    : use.Shape == MonsterSkillShape.Corpse || !double.IsFinite(use.Seconds)
                        ? Math.Max(cooldown, 2) : Math.Max(cooldown, use.Seconds + 2);
                var (useMin, useGroup) = KitSkillConstraints(catalog, effect, level, reach);
                kit.Add(new(effect, Scaled(attack), cooldown)
                {
                    TriggerThreshold = trigger, IsTeleport = isTeleport, IsBarrage = isBarrage,
                    MinRange = useMin, CooldownGroup = useGroup,
                });
                continue;
            }
            // An effect that hits for nothing, summons nothing and fires nothing is no action: a flame breath's own
            // segments, a trigger that waits for the geometry it points at, a shape the client plays and the server
            // never answers. The boss stands through it and the player sees a swing that does nothing. The monster's own
            // default attack is kept whatever it is: it is the attack it had before the kit.
            // A unique's ranged skill flies the projectile the client's art resolver picks for it, as an object of the
            // server's (a monster's action draws none of its own but a mortar's: Game.MonsterProjectileUse). One that
            // resolves to none is left out: its hit would land with nothing in flight.
            // Every skill of a unique is shaped, its default one too: a default that does not shape stays the attack it
            // had before the kit.
            // A delayed spark's cast leaves its daemon's nova (DelayedSparks.cs), so one with no hit of its own (the
            // Atlas uber's 7810) stays too, in the area shape MonsterKits gives it.
            bool sparkOnly = unique && attack.Damage.IsZero && Game.SparkSummonOf(variety, effect) is not null;
            if (sparkOnly) attack = attack with { AreaRadius = 16, Range = Math.Min(variety.AggroRange, 28) };
            else if (unique)
            {
                // A totem's skill is its body's to use: the summon is kept only when that body has something to do.
                if (attack.Summon is { Effect: >= 0 } totem)
                {
                    if (BodyAttack(player, Monsters.Find(totem.Variety.ToString()), level, totem.Effect, 0x4000) is null
                        && !kept && !(keepUnshaped && (!attack.Damage.IsZero || catalog.HasType(effect, "SummonsTotem"))))
                        continue;
                }
                else if (attack.Summon is null)
                {
                    // A hazard raised under the player that strikes a moment later (Merveil's geysers).
                    if (BossMoves.StrikeOf(catalog, effect, level) is { } hazard)
                    {
                        attack = attack with { Strike = hazard.Strike, AreaRadius = hazard.Radius, Projectile = null, Release = null, ReleaseEffect = null };
                        cooldown = Math.Max(cooldown, hazard.Cooldown);
                    }
                    else if (Shaped(player, variety, level, effect, attack) is { } shaped) attack = shaped;
                    else if (keepUnshaped && Acts(attack) && KeepsCompanionUnshaped(catalog, effect))
                    {
                        if ((catalog.HasType(effect, "Area") || catalog.HasType(effect, "AreaSpell")
                                || catalog.HasType(effect, "Rain") || catalog.HasType(effect, "Slam"))
                            && attack.AreaRadius <= 0)
                            attack = attack with { AreaRadius = AreaRadius(catalog, effect, level) ?? 16, AreaAtSelf = catalog.HasType(effect, "Nova") };
                        if (catalog.IsRangedAttack(effect) || catalog.HasType(effect, "Projectile") || catalog.HasType(effect, "WandAttack"))
                            attack = attack with { Ranged = true, Range = Math.Max(attack.Range, 45) };
                    }
                    // A monster's own skill the shaping has no form for stays the action it was: the client plays its
                    // clip and what that draws (Merveil, the Twisted's geysers, screech and cascade), and it hits as a
                    // plain hit.
                    else if (!kept && !(Acts(attack) && KeepsUnshaped(catalog, variety, effect))) continue;
                }
            }
            if (keepUnshaped && attack.Ranged && attack.Range < 45)
                attack = attack with { Range = 45 };
            if (!Acts(attack) && !kept && !sparkOnly) continue;
            // A storm (Fire Fury's Firestorm) is not cast again while its last one still falls: its falls already run
            // the skill's whole duration, and back-to-back casts stacked three storms on the player at once.
            if (attack.Storm is { DurationMs: > 0 } storm) cooldown = Math.Max(cooldown, storm.DurationMs / 1000d);
            var scaled = Scaled(attack);
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            // Nor is an Orb of Storms while the caster has all it may keep: a new one takes the oldest away, and an orb
            // replaced sooner than its first bolt never strikes.
            cooldown = Math.Max(cooldown, MonsterStormOrbCooldown(effect, stats));
            var (minRange, cdGroup) = KitSkillConstraints(catalog, effect, level, scaled.Range, stats);
            bool chargedBlast = SkillCatalog.ActionTypeId(effect) == "ChargedBlast";
            // Only hostile direct spells use ordinary engagement distance. The sweep, orb and charged blast
            // have their own delivery in Monsters even though they have no projectile or delayed strike here.
            if (unique && !keepUnshaped && !chargedBlast
                && scaled is { Spell: true, Ranged: true, AreaAtSelf: false, Projectile: null,
                    Summon: null, Storm: null, Strike: null, Trap: null }
                && (scaled.Ground is null || effect == ArchitectBloodExplosion)
                && !scaled.Damage.IsZero && !MonsterDirectedAttacks.Handles(effect)
                && effect != PietyBeamEffect && !MonsterStormOrb(effect))
            {
                int distancePct = stats.GetValueOrDefault(Stat.SpellMaximumActionDistancePlusPct);
                double reach = MonsterSpellReach(catalog, variety, effect, distancePct);
                // Keep the native cast window if the cap would erase its minimum.
                if (minRange < reach && reach < scaled.Range) scaled = scaled with { Range = reach };
            }
            if (scaled.Summon is not null && cooldown <= 0)
                cooldown = 3.0;
            else if (chargedBlast && cooldown <= 0)
                cooldown = 3.0;
            kit.Add(new(effect, scaled, Math.Max(0, cooldown))
            {
                TriggerThreshold = trigger, IsTeleport = isTeleport, IsBarrage = isBarrage,
                MinRange = minRange, CooldownGroup = cdGroup,
                ContinuationOnly = effect == SanctuaryMap.SmallBlast && variety.Row == SanctuaryMap.Lycia
                    && player.Layout.Id == SanctuaryMap.Area && effects.Contains(SanctuaryMap.Blast),
            });

            MonsterAttack ScaleNewNativeAction(MonsterAttack action) =>
                modifiers is null ? ApplyNativeConversion(action, level) : ScaleAttack(action);

            MonsterAttack Scaled(MonsterAttack action)
            {
                // Spawn's default attack already carries the map, rarity and species modifiers. Every other kit
                // entry is built from native skill data and needs the same scaling before its actor record is sent.
                if (keepsDefault) return action;
                if (modifiers is null) return ApplyNativeConversion(action, level);
                return ScaleAttack(action);
            }
            MonsterAttack ScaleAttack(MonsterAttack action, bool placed = false) =>
                ScaleWithMods(action, modifiers!, level, mapDamage, placed);
        }
        return kit;
    }

    // One kit entry scaled by a monster's live modifiers: permanent hit scaling (and the skill's own
    // physical conversion) once, attack/cast time, and the area/projectile parts the kit carries.
    static MonsterAttack ScaleWithMods(MonsterAttack action, MonsterModEffects modifiers, byte level,
        double mapDamage, bool placed = false) => action with
    {
        Damage = modifiers.Hit(action.Damage.Scale(mapDamage), level,
            action.SkillPhysicalToFire, action.SkillPhysicalToCold, action.SkillPhysicalToLightning),
        SkillPhysicalToFire = 0, SkillPhysicalToCold = 0, SkillPhysicalToLightning = 0,
        Seconds = modifiers.AttackSeconds(action.Seconds, action.Spell),
        AreaRadius = action.AreaRadius * (action.Strike is not null || placed ? modifiers.AreaScaleFactor : 1),
        Range = action.AreaAtSelf && action.AreaRadius > 0 && action.Effect != ThrusterEffect
            ? action.Range * modifiers.AreaScaleFactor : action.Range,
        Projectile = action.Projectile is { } shot ? shot with
        {
            Count = Math.Max(1, shot.Count + modifiers.AdditionalProjectiles),
            SpreadRadians = shot.Count + modifiers.AdditionalProjectiles > 1 && shot.SpreadRadians == 0 ? .45 : shot.SpreadRadians,
            AreaRadius = shot.AreaRadius * modifiers.AreaScaleFactor,
        } : null,
        Trap = action.Trap is { } trap ? ScaleWithMods(trap, modifiers, level, mapDamage, placed: true) : null,
    };

    /// <summary>Scales a kit built from native skill data by a monster's filled-out modifier set once (a wild or
    /// restored mercenary's owned kit, which is not passed through <see cref="Kit"/>). Use
    /// <see cref="ApplyNativeConversion(MonsterAttack, int)"/> first when the kit has not yet had its own conversion.</summary>
    public static IReadOnlyList<MonsterKitSkill> ScaleOwnedKit(IReadOnlyList<MonsterKitSkill> kit,
        MonsterModEffects modifiers, byte level, double mapDamage = 1)
    {
        if (kit.Count == 0) return kit;
        var result = new MonsterKitSkill[kit.Count];
        for (int i = 0; i < kit.Count; i++)
        {
            var entry = kit[i];
            var atk = entry.Attack;
            result[i] = entry with
            {
                Attack = atk.ComboSteps is { Count: > 0 }
                    ? MonsterCombos.ScaleComboAttack(atk, modifiers,
                        c => ScaleWithMods(c, modifiers, level, mapDamage))
                    : ScaleWithMods(atk, modifiers, level, mapDamage),
            };
        }
        return result;
    }

    static bool KeepsCompanionUnshaped(SkillCatalog catalog, int effect)
    {
        string id = catalog.EffectId(effect) ?? "";
        if (id.Length == 0 || id == "DoLiterallyNothing" || catalog.HasType(effect, "Triggered")
            || id.StartsWith("GS", StringComparison.Ordinal)
            || SkillCatalog.ActionTypeId(effect) == "CastGroundEffect"
            || SetOffWords.Any(w => id.Contains(w, StringComparison.Ordinal)))
            return false;
        return true;
    }

    static bool IsEncounterCast(MonsterCatalog.Variety variety, int effect) =>
        IsLioneyeFlare(variety, effect) || IsHarvestCrabFissures(variety, effect)
        || IsHarvestChimeralSpikes(variety, effect) || IsSprigganPod(variety, effect)
        || IsWickerRighteousFire(variety, effect) || ErebixCurtain.Handles(variety, effect)
        || variety.Row == 1092 && effect == PoporoLightningOrbs;

    internal static bool IsStagedCast(MonsterCatalog.Variety variety, int effect) =>
        effect is MonsterDirectedAttacks.ArchitectSawblades or IncursionWaterVortex
            or MonsterDirectedAttacks.ArchitectBloodBeam or HayoxiGrenade
        || (variety.Row, effect) is (9290, ExpeditionOrb or ExpeditionEgg)
            or (9276, ExpeditionSnipe or ExpeditionRain) or (9299, ExpeditionScytheDash) or (7709, 1543)
        || IsEncounterCast(variety, effect)
        || IsExpeditionReap(variety, effect) || IsExpeditionBalls(variety, effect)
        || IsExpeditionLaser(variety, effect) || IsLegionDeceleratingShield(variety, effect);

    // A scripted secondary hit bypasses kit construction. Apply permanent modifiers once here.
    // MonsterTemporaryHit adds the current auras and encounter bonuses at contact.
    internal static MonsterAttack TriggeredHit(Player player, SpawnedMonster source, MonsterCatalog.Variety variety, int effect, ushort skillId = 0)
    {
        var raw = AttackFor(player, variety, source.Level, effect, skillId);
        return raw with
        {
            Effect = effect,
            Damage = source.Mods.Effects.Hit(raw.Damage, source.Level, raw.SkillPhysicalToFire,
                raw.SkillPhysicalToCold, raw.SkillPhysicalToLightning),
        };
    }

    // Raw AttackFor payloads used by scripted encounters bypass the normal kit conversion. Converts the skill's
    // physical-to-element once through the same monster hit pipeline (including the level conversion factor).
    public static MonsterAttack ApplyNativeConversion(MonsterAttack action) => ApplyNativeConversion(action, 0);

    public static MonsterAttack ApplyNativeConversion(MonsterAttack action, int level)
    {
        if (action.SkillPhysicalToFire == 0 && action.SkillPhysicalToCold == 0 && action.SkillPhysicalToLightning == 0)
            return action;
        return action with
        {
            Damage = MonsterModEffects.None.Hit(action.Damage, level, action.SkillPhysicalToFire,
                action.SkillPhysicalToCold, action.SkillPhysicalToLightning),
            SkillPhysicalToFire = 0, SkillPhysicalToCold = 0, SkillPhysicalToLightning = 0,
        };
    }

    // Words of an id that mark a piece another skill sets off (an impact, an explosion, a death effect, a ground), not
    // an action the monster starts itself.
    static readonly string[] SetOffWords = ["Impact", "Explode", "Explosion", "Death", "GroundEffect", "Trigger", "Daemon", "NoEffects"];

    /// <summary>Whether a unique keeps a skill the shaping has no form for, as the plain action it was before the shaping
    /// (<see cref="Kit"/>). Bosses and uniques keep a monster's own skill, but not a piece another skill sets off (a
    /// triggered skill, a geometry spell's hit "GS…", an id with a word of SetOffWords) and not a player skill used by a
    /// Rogue Exile, a shade or a mercenary: those need their form (a Flameblast's channel, a mine), and a plain hit would
    /// land with nothing drawn.</summary>
    public static bool KeepsUnshaped(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect)
    {
        if (!KeepUnshapedForUniques && !IsKitBoss(catalog, variety)) return false;
        string id = catalog.EffectId(effect) ?? "";
        if (id.Length == 0 || catalog.HasType(effect, "Triggered") || id.StartsWith("GS", StringComparison.Ordinal)
            || SkillCatalog.ActionTypeId(effect) == "CastGroundEffect"
            || SetOffWords.Any(w => id.Contains(w, StringComparison.Ordinal))) return false;
        return !(variety.Id.Contains("/Exiles/", StringComparison.Ordinal) || variety.Id.Contains("Mercenar", StringComparison.Ordinal)
            || id.Contains("Exile", StringComparison.Ordinal) || id.Contains("Mercenary", StringComparison.Ordinal)
            || id.Contains("MasterAlly", StringComparison.Ordinal));
    }

    /// <summary>The switch for uniques that are no boss keeping their unshaped skills.</summary>
    public static bool KeepUnshapedForUniques = true;

    /// <summary>Whether an attack does anything: it hits for damage, summons, flies a projectile, throws a trap, puts a
    /// debuff on the player, leaves a ground, or drives S3 combo child triggers.</summary>
    public static bool Acts(MonsterAttack a) => !a.Damage.IsZero || a.Summon is not null || a.Projectile is not null
        || a.Storm is not null || a.Trap is not null || a.Debuffs.Count > 0 || a.Ground is not null
        || a.Effect is ExileFrostWallEffect or BreachSniperLaser or ExpeditionRain or ExpeditionBallCast or ExpeditionScytheDash || a.ComboSteps is { Count: > 0 }
 || a.Effect is MercenaryFlameWallEffect or MercenaryBaneEffect or MercenaryBlightEffect
            or MercenaryScorchingRayTotemEffect or MercenaryWitherTotemEffect or MercenarySmokeMine or MercenaryDesecrate
            or MercenaryFrostWall or MercenaryPhysicalBeaconEffect;

    /// <summary>A unique's skill as it plays, by what the skill is (its ActiveSkillTypes) and what its client action
    /// class does (<see cref="ActionClasses"/>), in this order:
    /// <list type="number">
    /// <item>a trap (Trapped) is thrown at the aim and, set off, plays the rest of this list from where it lies
    /// (MonsterTraps);</item>
    /// <item>a summon (a totem whose body has its skill, a minion the server can name) is the caller's and is kept as it
    /// is; a totem or minion skill without one is left out;</item>
    /// <item>a projectile skill (ProjectilesFromUser, or a ranged skill with no area) flies the projectile its class
    /// creates, else the one the client's art resolver picks (SkillCatalog.SkillArtProjectile), else the one its action
    /// creates for the player's skill on the same ActiveSkills row, as an object of the server's
    /// (Game.MonsterProjectileUse), and leaves its class's ground where it ends;</item>
    /// <item>an area skill (Area, AreaSpell, Rain: Rain of Arrows' arrows fall on the aim) lands within its radius
    /// (<see cref="AreaRadius"/>) of the aim (of its user for a Nova, of the trap for a trap's) and leaves its class's
    /// ground there; one with no radius of its own is as wide as that ground (Desecrate); Storm Call sets a marker that
    /// strikes later (Game.StormCallStrikeOf, MonsterMarkers);</item>
    /// <item>a chaining spell (Chains: Arc) hits its target at its contact;</item>
    /// <item>a melee skill swings as it is.</item>
    /// </list>
    /// Each puts its class's debuffs on the player it hits. Null for a skill the server cannot play: a ranged skill whose
    /// projectile cannot be named (its hit would land with nothing in flight), an area skill without a radius, a trap
    /// whose set-off skill does nothing.</summary>
    /// <param name="setOff">Shape what a trap of the skill plays once set off, rather than the throw.</param>
    /// <param name="body">Shape it as the body summoned for it uses it (a totem's: <see cref="BodyAttack"/>), not as a
    /// summon.</param>
    public static MonsterAttack? Shaped(Player player, MonsterCatalog.Variety variety, byte level, int effect, MonsterAttack attack,
        bool setOff = false, bool body = false)
    {
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (effect == MercenaryColdElementalHit)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0 };
        if (IsMercenaryBarrage(effect))
        {
            var shot = catalog.MonsterProjectile(effect, includeWeaponAttacks: true) ?? ArtShot(catalog, effect, level);
            if (shot is null && catalog.Projectile(OrdinaryRangedAttack.Wand) is { } wand)
                shot = new(wand.Id, wand.Speed, false, catalog.ProjectileContactCells(wand.Id) ?? 2);
            if (shot is null) return null;
            shot = shot with
            {
                Count = SkillProjectileCount(stats),
                SpreadRadians = Get(Stat.NoBarrageProjectileSpread) == 0 ? Math.PI / 6 : 0,
            };
            return attack with { Ranged = true, Range = Math.Max(45, attack.Range), Projectile = shot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, shot) };
        }
        if (effect == MercenaryVaalWarchiefEffect && body)
            return attack with { StationaryAttack = true, Projectile = null, AreaHitsAllPlayers = true,
                AreaRadius = SkillArea.Radius(SkillArea.BaseRadius(catalog.EffectId(effect), Get), Get, spell: false) };
        if (effect == MercenaryAbsolutionEffect)
            return attack with
            {
                Ranged = true, AreaHitsAllPlayers = true,
                AreaRadius = SkillArea.Radius(SkillArea.BaseRadius("Absolution", Get), Get, spell: true),
            };
        if (effect == MercenaryFireLightningStrike && ArtShot(catalog, effect, level) is { } fireBolt)
            return attack with
            {
                Range = variety.AttackRange + Get(Stat.MeleeWeaponRangePlus), Ranged = false, Projectile = null,
                Release = MonsterReleaseFor(player, variety, effect, level, fireBolt),
            };
        var names = stats.Where(p => p.Value != 0).Select(p => Stats.Name(p.Key)).OfType<string>().ToList();
        var kind = ActionClasses.OfEffect(effect);
        if (effect == MercenaryTemporalAnomaly)
        {
            var spec = new ActionClasses.GroundSpec("TemporalAnomaly", Stat.GroundTemporalAnomalyArtVariation,
                ActionClasses.GroundAt.Landing);
            if (SkillGround(kind, spec, ActionClasses.GroundAt.Landing, Get, names, null, spell: true) is not { } ground)
                return null;
            // The mercenary set supplies duration, art and initial slow.
            int slow = Get(Stat.ActionSpeedMinusPct);
            if (slow <= 0) slow = 25;
            return attack with
            {
                Ranged = true, StationaryAttack = true, Projectile = null, AreaAtSelf = true,
                Range = ground.Radius, AreaRadius = ground.Radius, Damage = DamagePacket.Empty,
                Ground = ground with { Stats = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = slow } },
            };
        }
        if (effect == MercenaryDesecrate)
        {
            double radius = SkillArea.Radius(DesecrateBaseRadius, Get, spell: true);
            return attack with
            {
                Ranged = true, StationaryAttack = true, Projectile = null, AreaRadius = radius,
                Damage = DamagePacket.Empty,
                Ground = new("Desecration", 0, new Dictionary<uint, int>
                {
                    [Stat.BaseChaosDamageTakenPerMinute] = Get(Stat.BaseChaosDamageToDealPerMinute),
                }, radius, Get(Stat.BaseSkillEffectDuration) / 1000d),
            };
        }
        if (effect == MercenarySmokeMine)
            return attack with { Ranged = true, StationaryAttack = true, Range = PlacedThrowMaxRange,
                Projectile = null, Damage = DamagePacket.Empty };
        if (effect == MercenaryFrostWall)
            return attack with { Ranged = true, StationaryAttack = true, Projectile = null };
        if (effect == MercenaryChargedDash)
        {
            int reach = Math.Max(0, 60 + 60 * Get(Stat.SkillTravelDistancePlusPct) / 100);
            return attack with
            {
                Ranged = true, StationaryAttack = true, Range = reach, Projectile = null,
            };
        }
        if (effect == MercenaryWitherTotemEffect && body)
            return attack with { Summon = null, Projectile = null, Damage = DamagePacket.Empty, Ranged = true, StationaryAttack = true };
        if (effect == MercenaryHolyFlameTotem && body)
        {
            if (catalog.Projectile(HolyFlameTotemProjectile) is not { } spray) return null;
            var sprayShot = new SkillCatalog.MonsterProjectileInfo(spray.Id, spray.Speed, false,
                catalog.ProjectileContactCells(spray.Id) ?? 2)
            {
                Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles)),
                SpreadRadians = Math.PI / 6,
            };
            return attack with
            {
                Summon = null, Projectile = sprayShot, ReleaseEffect = effect, StationaryAttack = true, Ranged = true,
                Release = MonsterReleaseFor(player, variety, effect, level, sprayShot),
            };
        }
        if (effect == MercenaryChaoticShot && catalog.Projectile("Metadata/Projectiles/MercDeceleratingArrow") is { } arrowRow)
        {
            var missile = new SkillCatalog.MonsterProjectileInfo(arrowRow.Id, arrowRow.Speed, false,
                catalog.ProjectileContactCells(arrowRow.Id) ?? 2);
            return attack with
            {
                Ranged = true, Projectile = missile, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, missile),
                Damage = ChaoticShotDamage(attack.Damage, Get),
                PoisonChance = Get(Stat.GlobalPoisonOnHit) != 0 ? 100 : attack.PoisonChance,
            };
        }
        if (effect == MercenaryMeteorUpheavalEffect)
            return attack with
            {
                Ranged = true, Projectile = null,
                AreaRadius = SkillArea.Radius(AbberathEncounter.UpheavalBaseRadius, Get, spell: true),
                Damage = MonsterModEffects.ConvertHit(attack.Damage, new DamageConversion()
                    .AddSkill(DamageType.Physical, DamageType.Fire, Get(Stat.SkillPhysicalDamagePctToConvertToFire))),
            };
        if (effect == MercenaryArtilleryBallista && body)
            return ApplyNativeConversion(attack with
            {
                Summon = null, Projectile = null, AreaAtSelf = false, StationaryAttack = true, Ranged = true,
                AreaRadius = SkillArea.Radius(10, Get, spell: false),
            }, level);
        if (effect == MercenaryStormRain)
            return attack with { Ranged = true, Projectile = null, AreaAtSelf = false,
                AreaRadius = SkillArea.Radius(10, Get, spell: false) };
        if (effect == MercenaryToxicRain)
            return attack with { Ranged = true, Projectile = null, AreaAtSelf = false,
                AreaRadius = SkillArea.Radius(ToxicRainPodRadius, Get, spell: false),
                Damage = MonsterModEffects.ConvertHit(attack.Damage,
                    new DamageConversion().AddSkill(DamageType.Physical,
                    DamageType.Chaos,
                    Get(Stat.SkillPhysicalDamagePctToConvertToChaos))) };
        if (IsMercenaryMoltenStrike(effect))
            return attack with
            {
                Ranged = false, Projectile = null, AreaRadius = 0,
                Damage = MonsterModEffects.ConvertHit(attack.Damage, new DamageConversion()
                    .AddSkill(DamageType.Physical, DamageType.Fire, Get(Stat.SkillPhysicalDamagePctToConvertToFire))
                    .AddSkill(DamageType.Physical, DamageType.Lightning, Get(Stat.SkillPhysicalDamagePctToConvertToLightning))
                    .AddSkill(DamageType.Physical, DamageType.Chaos, Get(Stat.SkillPhysicalDamagePctToConvertToChaos))),
            };
        if (effect is Game.MercenaryConvictionWave or Game.MercenaryReturningConvictionWave)
            return attack with
            {
                Projectile = null,
                AreaRadius = SkillArea.BaseRadius(null, Get),
                AreaAtSelf = effect == Game.MercenaryReturningConvictionWave,
            };
        if (effect == MercenaryHolySweep)
            return attack with
            {
                AreaAtSelf = true, AreaHitsAllPlayers = true,
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false),
            };
        if (variety.Row == 2445 && effect == 925
            && catalog.Projectile("Metadata/Projectiles/SkeletonSpark") is { } skeletonSpark)
        {
            var nativeShot = new SkillCatalog.MonsterProjectileInfo(skeletonSpark.Id, skeletonSpark.Speed, false,
                catalog.ProjectileContactCells(skeletonSpark.Id) ?? 2)
            {
                AnimationKey = "SpellProjectileLightning", FallbackAnimationKey = "SpellProjectile",
                Count = 1 + Math.Max(0, Get(Stat.NumberOfAdditionalProjectiles)), SpreadRadians = Math.PI / 5,
            };
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 40), Projectile = nativeShot,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, nativeShot) };
        }
        if (variety.Row == 5993 && effect == 6004)
        {
            const string orbArt = "Metadata/Effects/Spells/monsters_effects/essence/necrobolt/heightoffset/necrobolt.ao";
            return attack with
            {
                Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = null, AreaAtSelf = false,
                Strike = new(5, orbArt, null, 0, false)
                    { PulseSeconds = .5, PulseRadius = 3, StationaryPulses = true },
            };
        }
        if (SkillCatalog.ActionTypeId(effect) == "Arc"
            && Get(Stat.ArcToMinionMonsterVarietyHash) is > 0 and <= ushort.MaxValue and var minion
            && Get(Stat.ArcChainDistance) is > 0 and var chainRange)
            return attack with { Ranged = true, Range = 45, Projectile = null, AreaRadius = 0,
                ArcMinionVarietyHash = (ushort)minion, ArcMinionChainRange = chainRange };
        if (UsesMonsterIceCrash(variety, effect))
            return attack with { StationaryAttack = true, Range = Math.Max(attack.Range, 18) };
        if (variety.Row == 10665 && effect == FungoidArtillery
            && catalog.Projectile("Metadata/Projectiles/FungalArtilleryProjectile") is { } shell)
            return attack with
            {
                Damage = DamagePacket.Empty, Ranged = true, Range = Math.Max(40, attack.Range),
                Projectile = new(shell.Id, shell.Speed, true, catalog.ProjectileContactCells(shell.Id) ?? 2)
                {
                    LandingArt = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/FungalArtillery/ao/abysslightning_projectile_impact.ao",
                },
                Release = new("attack_01", .470752507 / 1.333,
                    new ContactPoint(-1.929189f, 12.707891f, -77.187797f).Scaled(variety.ModelScale), false),
            };
        if (BuildIncursionPipeSkill(player, variety, level, effect, attack) is { } pipe) return pipe;
        if (variety.Row == TempleQueen.Row && TempleQueen.Shape(player, variety, effect, level, attack, Get) is { } queen)
            return queen;
        if (Game.DefiledExtractorSawblade.Handles(variety, effect))
            return Game.DefiledExtractorSawblade.Build(player, variety, level, attack);
        if (((variety.Row is 5312 or 5313 && effect == 6655) || (variety.Row == 5318 && effect == 6660))
            && catalog.Projectile("Metadata/Projectiles/MatriarchFireMortar1") is { } fireMortar)
        {
            int radius = catalog.ProjectileContactCells(fireMortar.Id) ?? 1;
            var matriarchMortar = new SkillCatalog.MonsterProjectileInfo(fireMortar.Id, fireMortar.Speed, true, radius)
            {
                AnimationKey = "SpellProjectile",
                AreaRadius = SkillArea.Radius(12, Get, spell: true),
            };
            return attack with { Projectile = matriarchMortar, Ranged = true, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, matriarchMortar) };
        }
        if (effect == MercenaryForbiddenRiteTotem && body)
        {
            if (catalog.Projectile(ForbiddenRitePrimary) is not { } riteMortar) return null;
            int radius = Get(Stat.ActiveSkillBaseAreaOfEffectRadius);
            var shot = new SkillCatalog.MonsterProjectileInfo(riteMortar.Id, riteMortar.Speed, true, catalog.ProjectileContactCells(riteMortar.Id) ?? 2)
                { AreaRadius = SkillArea.Radius(radius > 0 ? radius : 8, Get, spell: true) };
            return attack with
            {
                Summon = null, Projectile = shot, ReleaseEffect = effect, StationaryAttack = true, Ranged = true,
                Release = MonsterReleaseFor(player, variety, effect, level, shot),
            };
        }
        if (effect == MercenaryPhysicalBeaconEffect)
            return attack with
            {
                Ranged = true, Projectile = null, AreaAtSelf = false, AreaHitsAllPlayers = true,
                AreaRadius = SkillArea.Radius(IzaroChronos.CircleRadius, Get, spell: true),
            };
        if (effect is MercenaryReapEffect or MercenaryVaalReapEffect)
            return attack with { Ranged = true, Projectile = null, AreaHitsAllPlayers = true,
                AreaRadius = SkillArea.Radius(SkillArea.BaseRadius(effect == MercenaryVaalReapEffect ? VaalReapEffect : null, Get),
                    Get, spell: true) };
        if (effect == MercenaryBaneEffect)
            return attack with { Ranged = true, Damage = DamagePacket.Empty, Projectile = null,
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true) };
        if (effect == MercenaryVaalMoltenStrikeEffect)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0 };
        if (effect == MercenaryRingBallista && body)
        {
            if (ArtShot(catalog, effect, level) is not { } ballistaBolt) return null;
            ballistaBolt = ballistaBolt with { Count = 1, SpreadRadians = 0 };
            return attack with
            {
                Summon = null, Ranged = true, StationaryAttack = true, Projectile = ballistaBolt, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, ballistaBolt),
            };
        }
        if (effect == MercenaryScorchingRayTotemEffect && body)
            return attack with { Summon = null, Projectile = null, Damage = DamagePacket.Empty, Ranged = true,
                StationaryAttack = true };
        if (effect == MonsterSkills.MercenaryLeapSlam)
            return attack with
            {
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false),
                AreaHitsAllPlayers = true,
            };
        if (IsMercenaryTectonicSlam(effect))
            return attack with { AreaRadius = SkillArea.BaseRadius("TectonicSlam", Get) };
        if (effect == MercenaryConsecratedPathEffect)
            return attack with
            {
                AreaRadius = SkillArea.Radius(SkillArea.BaseRadius("ConsecratedPathMercenary", Get), Get, spell: false),
                AreaHitsAllPlayers = true,
            };
        if (effect == MercenaryHolyStrike)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0 };
        if (effect == MercenaryDivineRetribution)
            return attack with
            {
                Ranged = true, Projectile = null, StationaryAttack = true,
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true),
            };
        if (effect == MercenaryHolyHammers)
            return attack with
            {
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false),
            };
        if (effect == MercenaryKineticRain)
            return attack with
            {
                Ranged = true, Projectile = null,
                Range = Math.Max(attack.Range, Get(Stat.ActiveSkillBaseAreaOfEffectRadius)),
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius), Get, spell: false),
            };
        if (effect == MercenaryBladefallEffect)
            return attack with { AreaRadius = MercenaryBladefallRadius(Get), Projectile = null };
        if (effect == MercenaryPurifyingFlameEffect)
            return attack with { Ranged = true, Projectile = null,
                AreaRadius = SkillArea.Radius(PurifyingFlameImpactRadius, Get, spell: true) };
        if (effect == MercenaryBurrow)
            return attack with
            {
                Ranged = true, Range = Math.Max(attack.Range, Math.Min(variety.AggroRange, 45)),
                AreaRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(16, Get, spell: false),
                AreaAtSelf = false, AreaHitsAllPlayers = true, Projectile = null,
            };
        if (effect == MercenaryCobraLash)
        {
            var cobra = ArtShot(catalog, effect, level);
            if (cobra is null && catalog.Projectile("Metadata/Projectiles/CobraLash") is { } native)
                cobra = new(native.Id, native.Speed, false, catalog.ProjectileContactCells(native.Id) ?? 1);
            if (cobra is null) return null;
            return attack with
            {
                Ranged = true, Projectile = cobra, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, cobra),
                Damage = MonsterModEffects.ConvertHit(attack.Damage,
                    new DamageConversion().AddSkill(DamageType.Physical,
                    DamageType.Chaos,
                    Get(Stat.SkillPhysicalDamagePctToConvertToChaos))),
            };
        }
        if (effect == MercenaryAshenFissure)
            return attack;
        if (effect is MercenaryTunnelslam or UtulaRemoteSlam)
            return attack with
            {
                Range = TunnelslamReach,
                AreaRadius = SkillArea.Radius(TunnelslamRadius, Get, spell: false),
                Stationary = true,
                Projectile = null,
                IntimidateOnHitPct = Get(Stat.ChanceToIntimidateOnHitPct),
            };
        if (effect == MercenaryChainHook)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0, Range = Get(Stat.ChainHookAttachmentRange) };
        if (effect == MercenaryLacerate)
        {
            double radius = SkillArea.Radius(LacerateWaves.BaseRadius, Get, spell: false);
            return attack with { AreaRadius = radius, Range = radius, Projectile = null };
        }
        if (effect == MercenaryBladestorm)
        {
            double reach = SkillArea.Radius(SkillArea.BaseRadius("Bladestorm", Get), Get, spell: false);
            double radius = SkillArea.Radius(BladestormRadius, Get, spell: false);
            int limit = Get(Stat.BladestormMaximumNumberOfStormsAllowed);
            double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), _ => 0, Get);
            return attack with
            {
                AreaAtSelf = true, AreaHitsAllPlayers = true, Projectile = null, AreaRadius = reach, Range = reach,
                Aftershock = limit > 0 && duration > 0
                    ? new(duration, BloodBladestormArt, null, 0, StrikesTogether: false)
                    {
                        StationaryPulses = true, PulseSeconds = attack.Seconds, PulseRadius = radius, PerOwnerLimit = limit,
                    }
                    : null,
                AftershockDamageFactor = Math.Max(0, 1 + Get(Stat.BladestormStormDamagePlusPctFinal) / 100d),
            };
        }
        if (effect == MercenaryWildStrikeEffect)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0 };
        if (effect == MercenaryFrostBladesEffect)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0,
                Range = variety.AttackRange + Get(Stat.MeleeWeaponRangePlus) };
        string? steelProjectile = effect switch
        {
            MercenaryShatteringSteel => "Metadata/Projectiles/ShatteringSteelProjectile",
            MercenarySplittingSteel => "Metadata/Projectiles/ImpactingSteelProjectile",
            MercenaryLancingSteel => "Metadata/Projectiles/LancingSteelNewProjectile",
            _ => null,
        };
        if (steelProjectile is not null && catalog.Projectile(steelProjectile) is { } steel)
            return attack with
            {
                Ranged = true, Range = Math.Max(45, attack.Range), AreaRadius = 0,
                Projectile = new(steel.Id, steel.Speed, Lobbed: false, catalog.ProjectileContactCells(steel.Id) ?? 2)
                {
                    Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles)),
                },
            };
        if (effect == MercenaryStationaryShield
            && catalog.Projectile("Metadata/Projectiles/TrarthanShieldThrow") is { } shield)
            return attack with
            {
                Ranged = true, Range = Math.Max(45, attack.Range), AreaRadius = 0,
                Projectile = new(shield.Id, shield.Speed, Lobbed: false, catalog.ProjectileContactCells(shield.Id) ?? 2),
            };
        if (effect == MercenaryScourgeMenace && catalog.Projectile(ScourgeMenaceProjectile) is { } virulentArrow)
        {
            var virulentShot = new SkillCatalog.MonsterProjectileInfo(virulentArrow.Id, virulentArrow.Speed, false,
                catalog.ProjectileContactCells(virulentArrow.Id) ?? 1);
            var damage = MonsterModEffects.ConvertHit(attack.Damage,
                new DamageConversion().AddSkill(DamageType.Physical,
                DamageType.Chaos,
                Get(Stat.SkillPhysicalDamagePctToConvertToChaos)));
            return attack with { Ranged = true, Damage = damage, Projectile = virulentShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, virulentShot) };
        }
        if (effect == MercenarySmite)
            return attack with { Ranged = false, Projectile = null, AreaRadius = 0,
                Range = variety.AttackRange + Get(Stat.MeleeWeaponRangePlus) };
        if (effect == MercenaryTrarthusBlastRain)
            return attack with { Ranged = true, Projectile = null, AreaAtSelf = false,
                AreaRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false) };
        if (effect == MercenaryStaticBallEffect)
            return attack with { Ranged = true, Projectile = null, AreaAtSelf = false, CannotStun = Get(Stat.CannotStun) != 0,
                AreaRadius = SkillArea.Radius(SkillArea.BaseRadius("BallLightningAltY", Get), Get, spell: true) };
        if (effect == MercenaryBladeVortexEffect)
        {
            double radius = SkillArea.Radius(MercenaryBladeVortexBaseRadius, Get, spell: true);
            return attack with { Projectile = null, AreaAtSelf = true, AreaRadius = radius, Range = radius };
        }
        if (effect == MercenaryBlightEffect)
        {
            double radius = SkillArea.Radius(BlightBaseRadius, Get, spell: true);
            return attack with { Damage = DamagePacket.Empty, Ranged = true, Range = radius, AreaRadius = radius,
                Projectile = null, Seconds = catalog.CastTimeMs(effect) / 1000d };
        }
        if (effect == MercenaryFlameblastEffect)
        {
            int stages = Math.Max(1, Get(Stat.FlameblastMaximumStages));
            double stageSeconds = catalog.CastTimeMs(effect) / 1000d
                / Math.Max(.01, 1 + ((double)Get(Stat.CastSpeedPlusPct) + Get(Stat.BaseCastSpeedPlusPct)) / 100)
                / Math.Max(.01, 1 + Get(Stat.ActiveSkillCastSpeedPlusPctFinal) / 100d);
            return attack with { Seconds = Math.Max(.01, stageSeconds), Projectile = null, AreaHitsAllPlayers = true,
                AreaRadius = SkillArea.Radius(FlameblastRelease(stats, stages).BaseRadius, Get, spell: true) };
        }
        if (effect == Game.MercenaryShockNovaEffect)
        {
            double radius = SkillArea.Radius(Game.ShockNovaRadius, Get, spell: true);
            return attack with { AreaAtSelf = true, AreaRadius = radius, Range = radius, Projectile = null };
        }
        if (effect == Game.MercenaryStaticStrikeEffect)
            return attack with { AreaRadius = 0, Projectile = null, Ranged = false };
        if (effect == Game.MercenaryImmolationEffect)
            return attack with { AreaRadius = 0, Projectile = null, Ranged = false };
        if (effect == Game.MercenaryFlameWallEffect)
            return attack with { Ranged = true, Projectile = null, Damage = DamagePacket.Empty,
                AreaRadius = Game.FlameWallHalfWidth };

        if (effect == Game.MercenaryDivineIreEffect)
            return attack with { AreaRadius = SkillArea.Radius(Game.DivineIreBaseRadius, Get, spell: true) };
        if (effect == Game.MercenaryElementalTornado)
            return attack with { Ranged = true, Projectile = null, AreaAtSelf = false, AreaRadius = Game.TornadoRadius };
        if (effect == Game.MercenaryConflagrationEffect)
            return attack with { Ranged = true, AreaRadius = SkillArea.Radius(
                Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: false) };
        if (Game.IsVaganSwordTornado(variety.Row, effect))
            return attack with
            {
                AreaAtSelf = true,
                AreaRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(14, Get, spell: true),
                CannotStun = Get(Stat.CannotStun) != 0,
            };
        if (BestiaryFireSpray.Handles(variety, effect) && ArtShot(catalog, effect, level) is { } fireSpray)
            return attack with { Projectile = fireSpray, Ranged = true, ReleaseEffect = null, Release = BestiaryFireSpray.Contact };
        if (effect == MercenaryMoltenWell)
        {
            var ground = SkillGround(kind, new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.Landing),
                ActionClasses.GroundAt.Landing, Get, names, radius: null, spell: false);
            if (ground is null || ground.Stats.GetValueOrDefault(Stat.BaseFireDamageTakenPerMinute) <= 0) return null;
            return attack with
            {
                Ranged = true, Damage = DamagePacket.Empty, Projectile = null, Ground = ground,
                AreaRadius = ground.Radius, Release = null, ReleaseEffect = null,
            };
        }
        if (effect == 1530 && catalog.MonsterProjectile(effect) is { } dragonFireball)
            return attack with
            {
                Ranged = true,
                Range = Math.Max(attack.Range, 45),
                Projectile = dragonFireball,
                ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, dragonFireball),
            };
        if (effect == ExileLightningStrikeEffect)
            return attack with { Ranged = false, Projectile = null, Range = variety.AttackRange };
        if (effect == ExileFrostWallEffect)
            return attack with { Damage = DamagePacket.Empty, Projectile = null, Use = null, Ranged = true,
                Range = ActionClasses.SpellActionDistance(effect, Get) };
        if (MonsterPulse.Applies(effect))
            return MonsterPulse.Attack(catalog, variety, effect, attack);
        // The bow's Frenzy contact applies a GeometryAttack sector.
        if (MonsterCombos.GuardConeArrow(effect))
        {
            int reach = MonsterCombos.GuardSector(catalog, effect).Int("__col6");
            var clip = catalog.MonsterContact(variety.Id, "Frenzy", 0);
            return attack with
            {
                Ranged = true, Range = reach, AreaRadius = reach, AreaHitsAllPlayers = true,
                AreaAtSelf = false, Projectile = null,
                Release = clip is { ContactFraction: double at } ? new(clip.Animation, at, clip.Point, false) : null,
            };
        }
        // Blast Rain fires in place. A melee chase bypasses the volley and hits only its target.
        if (MonsterBlastRain(effect) && kind?.BaseRadius is int blastRainRadius && blastRainRadius > 0)
            return attack with
            {
                Ranged = true,
                AreaRadius = SkillArea.Radius(blastRainRadius + Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false),
                AreaAtSelf = false,
                Projectile = null,
            };
        // DoubleSlash: the first contact marks the aim, the second bursts there (141b04800/141b04850).
        // GroundEffects 126 leaves Boiling Blood (BuffDefinitions 1146) at the same spot.
        if (effect == ArchitectBloodExplosion
            && catalog.MonsterContact(variety.Id, "DoubleSlash", 0) is { LengthMs: > 0, Contacts: [_, var burst] } bloodClip)
        {
            int cells = BloodExplosionRadius(catalog, level, null);
            return attack with
            {
                Ranged = true, AreaRadius = cells, AreaAtSelf = false, AreaHitsAllPlayers = true, Projectile = null,
                Release = new(bloodClip.Animation, (double)burst.Ms / bloodClip.LengthMs, burst.Point, false),
                Ground = new("Blood", Get(Stat.GroundBloodArtVariation),
                    new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = Get(Stat.BasePhysicalDamageToDealPerMinute) },
                    cells, Get(Stat.BaseSkillEffectDuration) / 1000d),
            };
        }
        if (effect == 12126 && BuffRows.Find("hellscape_blood_drain_debuff") is > 0 and var drain
            && Get(Stat.BasePhysicalDamageToDealPerMinute) is > 0 and var drainDamage
            && Get(Stat.BaseSkillEffectDuration) is > 0 and var drainDuration)
        {
            var debuff = new Dictionary<uint, int>
            {
                [Stat.BasePhysicalDamageTakenPerMinute] = drainDamage,
                // The debuff names the slow, but the skill tables give no magnitude.
                [Stat.BaseMovementVelocityPlusPct] = -30,
            };
            return attack with
            {
                Ranged = true,
                Range = variety.AttackRange,
                AreaRadius = variety.AttackRange,
                AreaAtSelf = true,
                Damage = DamagePacket.Empty,
                Release = new("blood_siphon_01", .59104 / 2.5, null, false),
                Debuffs = [new(drain, debuff, drainDuration / 1000d)],
            };
        }
        if (IsLioneyeFlare(variety, effect)) return BuildLioneyeFlare(catalog, attack);
        if (IsSprigganPod(variety, effect))
            return attack with { Ranged = true, Range = 40, Projectile = null, StationaryAttack = true };
        if (IsWickerRighteousFire(variety, effect))
        {
            double auraRadius = AreaRadius(catalog, effect, level) ?? 18;
            return attack with { Range = auraRadius, AreaRadius = auraRadius, AreaAtSelf = true,
                StationaryAttack = true, Ranged = false, Projectile = null, Damage = DamagePacket.Empty };
        }
        if (ErebixCurtain.Handles(variety, effect) && catalog.Projectile(ErebixCurtain.Projectile) is { } orb)
        {
            var payload = AttackFor(player, variety, level, ErebixCurtain.Payload, attack.SkillId);
            var projectile = new SkillCatalog.MonsterProjectileInfo(orb.Id, orb.Speed, false,
                catalog.ProjectileContactCells(orb.Id) ?? 2);
            return payload with { Effect = effect, Ranged = true, Spell = true, Range = 85,
                Seconds = catalog.CastTimeMs(effect) / 1000d, Projectile = projectile, AreaRadius = 0 };
        }
        if (IsHarvestCrabFissures(variety, effect))
            return BuildHarvestCrabFissures(catalog, attack);
        if (IsHarvestChimeralSpikes(variety, effect))
            return BuildHarvestChimeralSpikes(catalog, attack);
        if (IsOrdinaryRollingMagma(variety, effect) && MavenNucleus.Shot(catalog, effect) is { } magma)
        {
            magma = magma with { AreaRadius = SkillArea.Radius(SkillArea.BaseRadius("RollingMagma", Get), Get, spell: true) };
            return attack with { Projectile = magma, Ranged = true, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, magma) };
        }
        if (variety.Row == 1092 && effect == PoporoLightningOrbs
            && catalog.Projectile("Metadata/Projectiles/BallLightning") is { } lightningOrb)
        {
            var orbShot = new SkillCatalog.MonsterProjectileInfo(lightningOrb.Id, lightningOrb.Speed, false,
                catalog.ProjectileContactCells(lightningOrb.Id) ?? 2)
            {
                AnimationKey = "SpellProjectile",
                Count = 1 + Math.Max(0, Get(Stat.NumberOfAdditionalProjectiles)),
                SpreadRadians = Math.Tau,
            };
            return attack with { Ranged = true, Spell = true, Range = 45, AreaRadius = 0, Projectile = orbShot,
                Damage = DamagePacket.Empty, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, orbShot) };
        }
        string? thrownWeapon = (variety.Row, effect) switch
        {
            (4316, 4800) => "Metadata/Projectiles/GladiatorSword",
            (4184, 4802 or 4803) => "Metadata/Projectiles/HandfingerHammer",
            _ => null,
        };
        if (thrownWeapon is not null && catalog.Projectile(thrownWeapon) is { } weapon)
        {
            int count = 1 + Math.Max(0, Get(Stat.NumberOfAdditionalProjectiles));
            var weaponShot = new SkillCatalog.MonsterProjectileInfo(weapon.Id, weapon.Speed, false,
                catalog.ProjectileContactCells(weapon.Id) ?? 2)
            {
                AnimationKey = "Throw",
                Count = count,
                SpreadRadians = count > 1 ? Math.PI / 6 : 0,
                MinimumRange = Get(Stat.ProjectileMinimumRange),
            };
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = weaponShot,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, weaponShot) };
        }
        if (IsToruulSpectralThrow(effect) && catalog.Projectile("Metadata/Projectiles/HandfingerHammer") is { } hammer)
        {
            var projectile = new SkillCatalog.MonsterProjectileInfo(hammer.Id, hammer.Speed, false, 2)
                { AnimationKey = "SpectralThrow", FallbackAnimationKey = "Melee", SpreadRadians = Math.PI / 6 };
            double speed = ProjectileSpeed.CellsPerSecond(hammer.Speed, _ => 0, Get);
            double reach = SpectralThrowLegs.Leash(speed, ToruulDeceleration(Get(Stat.SpectralThrowDecelerationOverride)));
            return attack with
            {
                Ranged = true,
                Range = Math.Max(variety.AttackRange, reach),
                Projectile = projectile,
                ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, projectile),
            };
        }
        if ((effect != MercenaryOrbitingBallTrap || setOff)
            && MonsterBallLightningArt(effect) is { } ballArt && catalog.Projectile(ballArt) is { } ball)
        {
            var projectile = new SkillCatalog.MonsterProjectileInfo(ball.Id, ball.Speed, false, 2)
                { AnimationKey = "SpellProjectileLightning" };
            return attack with
            {
                Projectile = projectile,
                ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, projectile),
            };
        }
        if (effect == MercenarySlicingWind)
        {
            int radius = SkillArea.Radius(22, Get, spell: false);
            return attack with { AreaRadius = radius, AreaHitsAllPlayers = true, StationaryAttack = true };
        }
        if (effect == BoarBanditReaveEffect)
        {
            int radius = SkillArea.Radius(22, Get, spell: false);
            return attack with { AreaRadius = radius, StationaryAttack = true };
        }
        if (effect is MercenaryGroundSlamEffect or MercenaryVaalGroundSlamEffect)
        {
            bool vaal = effect == MercenaryVaalGroundSlamEffect;
            int radius = SkillArea.Radius(vaal ? GroundSlamWave.VaalBaseRadius : GroundSlamWave.GenericAreaRadius, Get, spell: false);
            return attack with
            {
                Range = vaal ? radius : GroundSlamWave.Length(radius, Get(Stat.ActiveSkillBaseRadiusPlus)),
                StationaryAttack = true, AreaAtSelf = vaal, AreaHitsAllPlayers = true, AreaRadius = radius, Projectile = null,
            };
        }
        if (effect == DwellerGroundSlamEffect)
        {
            int radius = SkillArea.Radius(SkillArea.BaseRadius("GroundSlam", Get), Get, spell: false);
            return attack with { AreaRadius = radius, StationaryAttack = true };
        }
        if (effect == BossMoves.ForemanGroundSlamEffect
            && Get(Stat.BaseColdDamageToDealPerMinute) is > 0 and var cold
            && Get(Stat.BaseSkillEffectDuration) is > 0 and var foremanGroundMs
            && GroundKindOf("VaalColdSnap") is { ArtCells: > 0 } coldGround)
        {
            double radius = AreaRadius(catalog, effect, level)
                ?? SkillArea.Radius((int)Math.Round(coldGround.ArtCells), Get, spell: false);
            if (radius > 0)
                return attack with
                {
                    AreaRadius = radius,
                    StationaryAttack = true,
                    Ground = new(coldGround.Type, 0,
                        new Dictionary<uint, int> { [Stat.BaseColdDamageTakenPerMinute] = cold },
                        radius, foremanGroundMs / 1000d),
                };
        }
        if (effect == IgnaVaalFireball && catalog.Projectile("Metadata/Projectiles/Fireball") is { } fireball)
        {
            var spiralShot = new SkillCatalog.MonsterProjectileInfo(fireball.Id, fireball.Speed, false,
                catalog.ProjectileContactCells(fireball.Id) ?? 2);
            return attack with { Ranged = true, Projectile = spiralShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, spiralShot) };
        }
        if (effect == 3045 && Game.ExileVaalStormCallStrikeOf(Get) is { } vaalStormCall)
            return attack with { AreaRadius = SkillArea.Radius(32, Get, spell: true), Strike = vaalStormCall };
        if (effect == ExileVaalColdSnap && GroundKindOf("Ice") is { } ice && Get(Stat.BaseSkillEffectDuration) > 0)
        {
            double radius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(60, Get, spell: true);
            double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), _ => 0, Get);
            return attack with
            {
                AreaAtSelf = true, AreaRadius = radius, Range = radius,
                Ground = new(ice.Type, 0, new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 },
                    radius * 0.42, duration),
            };
        }
        if (effect == AurelioFrostbolt && catalog.Projectile("Metadata/Projectiles/FrostBolt") is { } frostbolt)
        {
            var missile = new SkillCatalog.MonsterProjectileInfo(frostbolt.Id, frostbolt.Speed, false,
                catalog.ProjectileContactCells(frostbolt.Id) ?? 2)
            {
                Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles) + Get(Stat.NumberOfAdditionalProjectiles)),
                SpreadRadians = Math.PI / 9,
            };
            return attack with { Ranged = true, Projectile = missile, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, missile) };
        }
        if (effect == AurelioVortex || effect == MercenaryVortexTrapEffect && setOff)
        {
            int Radius(uint stat) => SkillArea.Radius(Get(stat),
                key => Get(key) + (key == SkillArea.BaseIncreased ? Get(Stat.FrostBoltNovaRadiusPlusPct) : 0), spell: true);
            double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), _ => 0,
                key => Get(key) + (key == Stat.SkillEffectDurationPlusPct ? Get(Stat.FrostBoltNovaDurationPlusPct) : 0));
            int radius = Radius(Stat.ActiveSkillBaseAreaOfEffectRadius);
            var groundStats = new Dictionary<uint, int>
            {
                [Stat.BaseColdDamageTakenPerMinute] = Get(Stat.BaseColdDamageToDealPerMinute),
                [Stat.ActionSpeedMinusPctFromChill] = 10,
            };
            // The mercenary's trap ground is recomputed from the caster's effects when it detonates (HostileGrounds).
            if (effect == MercenaryVortexTrapEffect) groundStats[Stat.BaseColdDamageToDealPerMinute] = Get(Stat.BaseColdDamageToDealPerMinute);
            var ground = new MonsterGroundSpec("Maelstorm", Get(Stat.GroundMaelstromArtVariation), groundStats,
                Radius(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), duration, ClientDrawn: setOff);
            System.Diagnostics.Debug.Assert(effect != MercenaryVortexTrapEffect || ground.Radius > 0 && ground.Seconds > 0);
            return attack with { AreaRadius = radius, AreaAtSelf = true, Ground = ground };
        }
        if (IsHostilePerforate(effect))
            return attack with { AreaRadius = PerforateBloodBaseRadius, AreaHitsAllPlayers = effect == MercenaryPerforate };
        if (effect == TempleScholarIncinerate && catalog.Projectile("Metadata/Projectiles/Flamethrower1") is { } firstFlame)
        {
            var flame = new SkillCatalog.MonsterProjectileInfo(firstFlame.Id, firstFlame.Speed, false, 1);
            return attack with
            {
                Projectile = flame, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, flame),
                Seconds = TempleIncinerateStageCount * catalog.CastTimeMs(effect) / 1000d,
                Range = variety.AttackRange,
            };
        }
        if (IsMercenaryLightningArrow(effect)
            && catalog.Projectile(effect == MercenaryVaalLightningArrow ? "Metadata/Projectiles/VaalLightningArrow"
                : "Metadata/Projectiles/LightningArrow") is { } lightningArrow)
        {
            var encounterShot = new SkillCatalog.MonsterProjectileInfo(lightningArrow.Id, lightningArrow.Speed, false,
                catalog.ProjectileContactCells(lightningArrow.Id) ?? 1)
            {
                Count = Math.Max(1, Get(Stat.BaseNumberOfArrows)) + Get(Stat.NumberOfAdditionalProjectiles),
                SpreadRadians = Math.PI / 6,
            };
            return attack with { Ranged = true, Projectile = encounterShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, encounterShot) };
        }
        if (effect is AntalieVaalBurningArrow or MercenaryVaalBurningArrow
            && catalog.Projectile("Metadata/Projectiles/VaalBurningArrow") is { } arrow)
        {
            var burningArrow = new SkillCatalog.MonsterProjectileInfo(arrow.Id, arrow.Speed, false,
                catalog.ProjectileContactCells(arrow.Id) ?? 1);
            return attack with { Ranged = true, Projectile = burningArrow, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, burningArrow) };
        }
        if ((effect == MercenaryKineticBolt || IsMercenaryKineticBlast(effect))
            && catalog.Projectile(effect == MercenaryKineticBolt ? "Metadata/Projectiles/ZigZagWandProjectile"
                : "Metadata/Projectiles/WandProjectile") is { } bolt)
        {
            var encounterShot = new SkillCatalog.MonsterProjectileInfo(bolt.Id, bolt.Speed, false, catalog.ProjectileContactCells(bolt.Id) ?? 1)
            {
                Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles),
                SpreadRadians = Math.PI / 6,
            };
            return attack with { Ranged = true, Projectile = encounterShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, encounterShot) };
        }
        if (effect == MercenaryExplosiveArrow && catalog.Projectile(FuseArrowProjectile) is { } encounterFuse)
        {
            var encounterShot = new SkillCatalog.MonsterProjectileInfo(encounterFuse.Id, encounterFuse.Speed, false,
                catalog.ProjectileContactCells(encounterFuse.Id) ?? 1)
            {
                Count = Math.Max(1, Get(Stat.BaseNumberOfArrows)) + Get(Stat.NumberOfAdditionalProjectiles),
            };
            return attack with { Ranged = true, Projectile = encounterShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, encounterShot) };
        }
        if (effect == MercenaryCausticArrow)
            attack = attack with
            {
                Damage = MonsterModEffects.ConvertHit(attack.Damage,
                    new DamageConversion().AddSkill(DamageType.Physical,
                    DamageType.Chaos,
                    Get(Stat.SkillPhysicalDamagePctToConvertToChaos))),
            };
        if (effect == MercenaryVaalCausticArrow && catalog.Projectile(VaalCausticArrowProjectile) is { } causticArrow)
        {
            var vaalShot = new SkillCatalog.MonsterProjectileInfo(causticArrow.Id, causticArrow.Speed, false,
                catalog.ProjectileContactCells(causticArrow.Id) ?? 1);
            var damage = MonsterModEffects.ConvertHit(attack.Damage,
                new DamageConversion().AddSkill(DamageType.Physical,
                DamageType.Chaos,
                Get(Stat.SkillPhysicalDamagePctToConvertToChaos)));
            return attack with { Ranged = true, Damage = damage, Projectile = vaalShot, Ground = null,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, vaalShot) };
        }
        if (IsMercenaryArrowClone(effect) && catalog.Projectile(OrdinaryRangedAttack.Arrow) is { } cloneArrow)
            return attack with
            {
                Ranged = true, Damage = DamagePacket.Empty, Range = Math.Max(45, attack.Range),
                Projectile = new(cloneArrow.Id, cloneArrow.Speed, Lobbed: true, 1),
            };
        if (IsHostileIceShot(effect) && catalog.Projectile("Metadata/Projectiles/IceArrow") is { } iceArrow)
        {
            var iceShot = new SkillCatalog.MonsterProjectileInfo(iceArrow.Id, iceArrow.Speed, false,
                catalog.ProjectileContactCells(iceArrow.Id) ?? 1)
            {
                Count = SkillProjectileCount(stats),
                SpreadRadians = Math.PI / 6,
            };
            return attack with
            {
                Ranged = true, Projectile = iceShot, ReleaseEffect = effect,
                Range = effect == AntalieIceShot ? attack.Range : Math.Max(45, attack.Range),
                // Keep the mercenary's physical packet intact for the flight's distinct hit and cone conversions.
                SkillPhysicalToCold = effect == AntalieIceShot ? attack.SkillPhysicalToCold : 0,
                Release = MonsterReleaseFor(player, variety, effect, level, iceShot),
            };
        }
        if (variety.Row == 7709 && effect == 1543)
            return attack with { Projectile = null, Range = 50, Ranged = true, StationaryAttack = true };
        if (variety.Row == 9290 && effect == ExpeditionOrb)
            return BuildExpeditionOrb(player, variety, level, attack);
        if (variety.Row == 9290 && effect == ExpeditionEgg)
            return BuildExpeditionEgg(player, variety, level, attack);
        if (variety.Row == 9276 && effect == ExpeditionSnipe)
            return BuildExpeditionSnipe(player, attack);
        if (variety.Row == 9276 && effect == ExpeditionRain)
            return BuildExpeditionRain(catalog, attack);
        if (IsLegionDeceleratingShield(variety, effect))
            return BuildLegionDeceleratingShield(player, variety, level, attack, effect);
        if (IsExpeditionLaser(variety, effect))
            return BuildExpeditionLaser(catalog, attack);
        if (IsExpeditionBalls(variety, effect))
            return BuildExpeditionBalls(catalog, attack);
        if (IsExpeditionReap(variety, effect))
            return BuildExpeditionReap(catalog, attack, effect);
        if (variety.Row == 9299 && effect == ExpeditionScytheDash)
            return BuildExpeditionScytheDash(catalog, attack);
        if (effect == BossMoves.GreustSpearBarrageEffect && ArtShot(catalog, effect, level) is { } spear)
            return attack with
            {
                Ranged = true,
                Range = Math.Max(45, attack.Range),
                Projectile = spear with { Count = 1, SpreadRadians = 0 },
                ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, spear),
            };
        if (variety.Row == 7969 && effect == 1856
            && ClientTables.TableOrNull("GeometryProjectiles")?.Row(23) is { } wyvernGeometry
            && wyvernGeometry.Int("Id") == 25
            && ClientTables.TableOrNull("Projectiles")?.Row(wyvernGeometry.Int("Projectile")) is { } wyvernIce
            && wyvernIce.TextOrNull("Id") is { } wyvernIceArt)
        {
            var volley = new SkillCatalog.MonsterProjectileInfo(wyvernIceArt, wyvernIce.Int("ProjectileSpeed"), false,
                wyvernIce.Int("CollisionRadius"))
            {
                Count = Math.Max(1, wyvernGeometry.Int("__col3")),
                SpreadRadians = wyvernGeometry.Int("__col13") * Math.PI / 180,
            };
            // Wyvern.act maps SpellProjectileCold to projectile_large_01, with its contact in Wyvern.ao.
            var wyvernContact = new MonsterRelease("projectile_large_01", 1.91813 / 2.5, new(0, -43.1591f, -231.655f), false);
            return attack with { Seconds = 2.5, Range = Math.Max(attack.Range, 32), Ranged = true, Projectile = volley,
                ReleaseEffect = effect, Release = wyvernContact };
        }
        if (UsesBreachSpikerBarrage(variety, effect))
            return attack with { Seconds = BreachSpikerChannelSeconds, Range = 32, Ranged = true, StationaryAttack = true };
        if (UsesBreachDemonFireballs(variety, effect))
            return ShapeBreachDemonFireballs(catalog, attack);
        if (UsesBreachDemonFlame(variety, effect))
            return attack with { Seconds = 1.5, Range = 22, StationaryAttack = true,
                FireExposureChance = Get(Stat.BaseInflictFireExposureOnHitPctChance) };
        if (UsesBreachSniperLaser(variety, effect))
            return attack with { Seconds = 3.733, Range = 45, Ranged = true, StationaryAttack = true };
        if (UsesBreachBatSpines(variety, effect) && catalog.MonsterProjectile(effect, includeWeaponAttacks: true) is { } spine)
            return attack with { Ranged = true, Damage = DamagePacket.Empty, Projectile = spine with { Lobbed = true },
                ReleaseEffect = effect };
        if (variety.Row == 6588 && effect == 1688 && ArtShot(catalog, effect, level) is { } platedShot)
        {
            var conversion = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos,
                Get(Stat.SkillPhysicalDamagePctToConvertToChaos));
            return attack with { Ranged = true, Projectile = platedShot,
                Damage = MonsterModEffects.ConvertHit(attack.Damage, conversion), ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, platedShot) };
        }
        if (effect == 5215 && catalog.MonsterProjectile(effect) is { } mortar)
        {
            var causticVolley = mortar with { SpreadRadians = Math.PI / 6 };
            var groundAction = new ActionClasses.ActionClass("MortarWithGroundEffects")
                { Ground = new("CausticCloud", Stat.GroundCausticArtVariation, ActionClasses.GroundAt.ProjectileEnd) };
            int GroundStat(uint key) => key == Stat.BaseChaosDamageTakenPerMinute
                ? Get(Stat.BaseProjectileGroundCausticCloudDamagePerMinute) : Get(key);
            return attack with { Ranged = true, Projectile = causticVolley,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, causticVolley),
                Ground = SkillGround(groundAction, groundAction.Ground, ActionClasses.GroundAt.ProjectileEnd, GroundStat, names, null, spell: true) };
        }
        int aftershock = Get(Stat.QuakeSlamFullyChargedExplosionDamagePlusPctFinal);
        bool mercenaryQuake = IsMercenaryEarthquake(effect);
        if ((aftershock != 0 || mercenaryQuake) && SkillCatalog.ActionTypeId(effect) == "QuakeSlam"
            && Get(Stat.BaseSkillEffectDuration) is > 0 and var quakeMs)
        {
            double quakeRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(mercenaryQuake ? 18 : 16, Get, spell: false);
            int steps = quakeMs / 100;
            double More(uint key) => Math.Max(0, 1 + (aftershock + Get(key) * (double)steps) / 100);
            double hitFactor = More(Stat.EarthquakeSkillAftershockHitDamagePlusPctFinalPer100msDuration);
            double ailmentFactor = More(Stat.EarthquakeSkillAftershockAilmentDamagePlusPctFinalPer100msDuration);
            double areaFactor = Math.Max(0, 1 + Get(Stat.EarthquakeSkillAftershockAreaOfEffectPlusPctFinalPer100msDuration) * steps / 100d);
            return attack with
            {
                AreaRadius = quakeRadius,
                AreaAtSelf = true,
                AreaHitsAllPlayers = mercenaryQuake,
                StationaryAttack = true,
                Range = quakeRadius,
                Aftershock = new(quakeMs / 1000d, "Metadata/Effects/Spells/quake_slam/marker_animations.ao",
                    "Metadata/Effects/Spells/quake_slam/quakeslam_second.ao", .5, StrikesTogether: false),
                AftershockDamageFactor = hitFactor,
                AftershockAilmentFactor = hitFactor > 0 ? ailmentFactor / hitFactor : 1,
                AftershockRadius = mercenaryQuake ? SkillArea.Radius(28, Get, spell: false, areaFactor) : 0,
            };
        }
        bool nativeTrap = Get(Stat.IsTrap) != 0;
        string? effectId = catalog.EffectId(effect);
        var groundSpec = ActionGround(effectId, kind) ?? (Get(Stat.IceNovaPlacesGroundIce) != 0
            ? new("Ice", Stat.GroundIceArtVariation, ActionClasses.GroundAt.Landing)
            // A spit that leaves chilled ground where it ends (the Primal Viper's), for the projectile's own duration.
            : Get(Stat.ProjectilesDropGroundIce) != 0
                ? new("Ice", Stat.GroundIceArtVariation, ActionClasses.GroundAt.ProjectileEnd,
                    Stat.BaseProjectileGroundEffectDuration)
                : null);
        if (variety.Row == 4557 && effect == 4256)
        {
            int radius = SkillArea.Radius(SkillArea.BaseRadius(catalog.EffectId(effect), Get), Get, spell: true);
            return attack with { Range = radius, AreaRadius = radius, Ranged = true, Projectile = null,
                Hits = 1 + Math.Max(0, Get(Stat.BaseSkillNumberOfAdditionalHits)) };
        }
        if (variety.Row == 6207 && effect == 5940)
            return attack with { Range = Math.Max(attack.Range, 14), Projectile = null, Hits = 2 };
        if (variety.Row == 2018 && effect == 6404 && Get(Stat.BaseSkillEffectDuration) is > 0 and var orbMs)
        {
            const string orbArt = "Metadata/Effects/Spells/monsters_effects/Breach/Lightning/ball_lightning/rig.ao";
            const double orbRadius = 3; // Positioned.object_size in breach_lightning_orb.ot.
            return attack with
            {
                Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = null, AreaAtSelf = false,
                Strike = new(orbMs / 1000d, orbArt, null, 0, false)
                    { PulseSeconds = .5, PulseRadius = orbRadius, StationaryPulses = true },
            };
        }
        if (variety.Row == 1572 && effect == 2297
            && catalog.Projectile("Metadata/Projectiles/FlameBreathFlying") is { } croakerShot)
        {
            var nativeShot = new SkillCatalog.MonsterProjectileInfo(croakerShot.Id, croakerShot.Speed, false,
                catalog.ProjectileContactCells(croakerShot.Id) ?? 2) { AnimationKey = "SpellProjectileFire" };
            double impactRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true);
            double groundRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: true);
            return attack with
            {
                Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = nativeShot, AreaRadius = impactRadius,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, nativeShot),
                Ground = SkillGround(kind, groundSpec, ActionClasses.GroundAt.ProjectileEnd, Get, names, groundRadius, spell: true),
            };
        }
        if (IsMonsterFuseArrow(variety, effect) && catalog.Projectile(FuseArrowProjectile) is { } fuseArrow)
        {
            var nativeShot = new SkillCatalog.MonsterProjectileInfo(fuseArrow.Id, fuseArrow.Speed, false,
                catalog.ProjectileContactCells(fuseArrow.Id) ?? 2) { AnimationKey = "Bow" };
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = nativeShot,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, nativeShot) };
        }
        bool trapped = nativeTrap || catalog.HasType(effect, "Trapped") || Get(Stat.BaseSkillIsTrapped) != 0;
        if (trapped && !setOff)
        {
            // A trap is thrown at the aim; what it plays when set off is the skill as any other use of it plays.
            if (Shaped(player, variety, level, effect, attack, setOff: true, body) is not { } payload || !Acts(payload)) return null;
            double throwSeconds = PlacedThrowSeconds(Get, mine: false);
            return attack with
            {
                Seconds = Math.Max(0.25, throwSeconds),
                Ranged = true,
                Range = Math.Max(attack.Range, 45),
                Trap = payload,
                Projectile = null,
                Release = null,
                ReleaseEffect = null,
                AreaRadius = 0,
                Ground = null,
            };
        }
        var nativeDebuffs = NativeHitDebuffs(catalog, effect, Get);
        attack = attack with
        {
            Debuffs = nativeDebuffs.Count > 0 ? nativeDebuffs : SkillDebuffs(catalog, effect, kind, Get, names),
            AlwaysBleedsOnHit = attack.AlwaysBleedsOnHit || Get(Stat.GlobalBleedOnHit) != 0
                || !attack.Spell && Get(Stat.MainHandBleedOnHit) != 0,
        };
        // Burtok's Bone Roil: a hit of the skill adds one stack of BuffDefinitions talisman_degen
        // for the skill's duration.
        if (Get(Stat.BasePhysicalDamageTakenPerMinutePerTalismanDegenStack) is > 0 and var boneRoil
            && Get(Stat.BaseSkillEffectDuration) is > 0 and var boneRoilMs)
            attack = attack with
            {
                HitDebuffs = [.. attack.HitDebuffs, new(BoneRoilBuffRow,
                    new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = boneRoil },
                    boneRoilMs / 1000d)],
            };

        string? namedProjectile = effectId switch
        {
            "CreepingFrostTrapMercenaryEncounter" => "Metadata/Projectiles/ArcticBreath",
            "HydraForkArrow" or "HydraForkArrowMercenary" => "Metadata/Projectiles/HydraSnipeArrow",
            "LegionKaruiSergeantIceSpear" => KaruiFireArrow,
            "BloodwingThrownShieldProjectile" or "BloodwingThrownShieldProjectileMap" => "Metadata/Projectiles/BloodwingShieldThrow",
            "ChattersThrowShieldProjectile" => "Metadata/Projectiles/ChattersShieldThrow",
            "SpectralShieldThrowAltMercenary" => "Metadata/Projectiles/TrarthanShieldThrow",
            "SpectralShieldThrow" => "Metadata/Projectiles/ShieldThrow",
            _ => null,
        };
        if (namedProjectile is not null && catalog.Projectile(namedProjectile) is { } named)
        {
            var shotInfo = new SkillCatalog.MonsterProjectileInfo(named.Id, named.Speed, false, 2);
            if (effect == BloodwingShieldThrow)
                shotInfo = shotInfo with { AnimationKey = "ThrowOff" };
            if (named.Id == KaruiFireArrow)
                shotInfo = shotInfo with { AnimationKey = SkillCatalog.EffectAnimationName(effect) };
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = shotInfo,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, shotInfo) };
        }
        if (variety.Id is "Metadata/Monsters/BlacksmithGolem/BlacksmithGolem"
                or "Metadata/Monsters/BlacksmithGolem/BlacksmithGolemStandalone"
                or "Metadata/Monsters/BlacksmithGolem/BlacksmithGolemMap"
            && effectId is ("AnimatedThrownWeapon" or "MassAnimatedThrownWeapon")
            && catalog.Projectile("Metadata/Projectiles/SpectralThrowUtula") is { } thrownHammer)
        {
            var volley = new SkillCatalog.MonsterProjectileInfo(thrownHammer.Id, thrownHammer.Speed, false, 2)
            {
                Count = 1 + Math.Max(0, Get(Stat.NumberOfAdditionalProjectiles)),
                SpreadRadians = Get(Stat.ProjectilesNova) != 0 ? Math.Tau : Math.PI / 6,
            };
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = volley,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, volley) };
        }
        const int UtulaBossMortarBarrage = 6333;
        if (effect == UtulaBossMortarBarrage
            && variety.Id is "Metadata/Monsters/BlacksmithGolem/BlacksmithGolem"
                or "Metadata/Monsters/BlacksmithGolem/BlacksmithGolemStandalone"
                or "Metadata/Monsters/BlacksmithGolem/BlacksmithGolemMap"
            && catalog.Projectile("Metadata/Projectiles/UtulaFireball") is { } utulaMortar)
        {
            int count = Math.Max(1, Get(Stat.NumberOfProjectilesOverride));
            int spread = (int)Math.Round(Math.Max(0, Get(Stat.ProjectileSpreadRadius)) / WorldUnits.PerCell);
            // ProjectileHostile divides projectile.MinimumRange by WorldUnits.PerCell; pass raw world units here.
            // Keep SpreadRadians = 0 so ProjectileHostile uses SpreadRadius scatter (mortar_cone_angle is not a fixed fan).
            var barrage = new SkillCatalog.MonsterProjectileInfo(utulaMortar.Id, utulaMortar.Speed, true,
                catalog.ProjectileContactCells(utulaMortar.Id) ?? 1)
            {
                Count = count,
                SpreadRadius = spread > 0 ? Math.Clamp(spread, 1, 40) : 12,
                SpreadRadians = 0,
                MinimumRange = Math.Max(0, Get(Stat.ProjectileMinimumRange)),
                AreaRadius = SkillArea.Radius(10, Get, spell: true),
            };
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 50), Projectile = barrage,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, barrage) };
        }
        if (groundSpec is { Type: "FireOfferingOfJudgement" or "ChaosOfferingOfJudgement" }
            && catalog.Projectile("Metadata/Projectiles/OfferingOfJudgementProjectile"
                + (groundSpec.Type == "FireOfferingOfJudgement" ? "Fire" : "Chaos")) is { } offering)
        {
            var offeringShot = new SkillCatalog.MonsterProjectileInfo(offering.Id, offering.Speed, true, 2);
            return attack with { Ranged = true, Projectile = offeringShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, offeringShot),
                Ground = SkillGround(kind, groundSpec, ActionClasses.GroundAt.ProjectileEnd, Get, names, null, true) };
        }
        if (effect == MonsterDirectedAttacks.DoubleSlashBloodwing)
        {
            // DoubleSlash stops three cells short of the wave tip (ActionClasses.AttackDistance).
            int radius = SkillArea.Radius(LacerateWaves.BaseRadius, Get, spell: false);
            return attack with { Projectile = null, Stationary = true, Range = radius - 3, AreaRadius = radius };
        }
        if (effect == HayoxiGrenade)
            return BuildHayoxiGrenade(player, variety, level, attack);
        if (effect == IncursionWaterVortex
            && catalog.Projectile("Metadata/Projectiles/IncursionMapDeviceWaterVortex") is { } vortex)
        {
            var vortexShot = new SkillCatalog.MonsterProjectileInfo(vortex.Id, vortex.Speed, false,
                catalog.ProjectileContactCells(vortex.Id) ?? 2);
            return attack with
            {
                Projectile = vortexShot, Spell = true, Ranged = true, Range = 46,
                AreaRadius = SkillArea.Radius(12, Get, spell: true),
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, vortexShot),
            };
        }
        if (effect == MonsterDirectedAttacks.ArchitectBloodBeam)
        {
            return attack with
            {
                Seconds = MonsterDirectedAttacks.ArchitectBloodBeamWindup + Get(Stat.BaseSkillEffectDuration) / 1000d,
                Range = 55, AreaRadius = 55, Spell = true, Ranged = true, StationaryAttack = true, Projectile = null,
                CannotBeStunnedDuringAction = Get(Stat.SkillCannotBeStunned) != 0,
                CannotBeKnockedBackDuringAction = Get(Stat.SkillCannotBeKnockedBack) != 0,
                CannotDieDuringAction = Get(Stat.LeapSlamCannotDieDuringAction) != 0,
            };
        }
        if (effect == MonsterDirectedAttacks.ArchitectSawblades)
            return attack with { Seconds = catalog.CastTimeMs(effect) / 1000d, Range = 50, Ranged = true,
                Projectile = null, StationaryAttack = true };
        if (MonsterDirectedAttacks.Handles(effect))
            return attack with { Projectile = null, Stationary = true,
                Range = effect == MonsterDirectedAttacks.BeastCleave ? 15 : attack.Range };
        if (attack.Storm is { CascadeCount: > 0 })
            return attack with { Projectile = null, Stationary = true };
        // Lycia's two EffectDrivenSpell variants share SkillID 63. The client animates
        // MiscAnimated 6828 at contact. Its EffectDrivenEvent is a circle of length 37
        // at 2 s with SetGlobalAnimationSpeed(1.4). Only schedule the hit here.
        if (effect is 10459 or 10460
            && catalog.MonsterContact(variety.Id, "SpellAreaOfEffectChaos", 0) is { ContactFraction: double contact } blast)
            return attack with
            {
                AreaRadius = SkillArea.Radius(37, Get, spell: true),
                Strike = new(2.0 / 1.4, null, null, 0, false),
                Release = new(blast.Animation, contact, null, false),
                Projectile = null,
            };
        if (IsDelayedBlast(effectId))
        {
            return attack with
            {
                AreaRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(14, Get, spell: true),
                Strike = DelayedBlastStrike,
                Projectile = null,
            };
        }
        if (effect == MercenaryScourstorm || effectId == "SandstormChaosElementalMapBoss")
        {
            bool attached = effect == MercenaryScourstorm;
            int duration = Get(Stat.BaseSkillEffectDuration);
            int damage = Get(Stat.BaseChaosDamageToDealPerMinute);
            if (duration <= 0 || damage <= 0) return null;
            double sandstormRadius = SkillArea.Radius(SkillArea.BaseRadius(effectId, Get), Get, spell: true);
            return attack with
            {
                AreaRadius = sandstormRadius,
                AreaAtSelf = attached || attack.AreaAtSelf,
                StationaryAttack = attached || attack.StationaryAttack,
                Damage = DamagePacket.Empty,
                Projectile = null,
                Ground = new("ChaosSandstorm", 0,
                    new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = damage }, sandstormRadius, duration / 1000d),
            };
        }
        if (effect == MinotaurSlamEffect)
        {
            double radius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(25, Get, spell: false);
            return attack with { AreaRadius = radius, AreaHitsAllPlayers = true, Projectile = null, Stationary = true };
        }
        if (effectId == "PhoenixFirebomb" || (effectId == "ExileDarkPact" || effect == 5954)
            && Get(Stat.SkeletalChainsNoMinionsTargetsSelf) != 0)
        {
            int fallback = effect == 5954 ? SkillArea.BaseRadius("DarkPact", Get)
                : 14 + (effectId == "ExileDarkPact" ? Get(Stat.SkeletalChainsNoMinionsRadiusPlus) : 0);
            double selfRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(fallback, Get, spell: true);
            return attack with
            {
                AreaAtSelf = true, AreaHitsAllPlayers = true, AreaRadius = selfRadius, Range = selfRadius, Projectile = null,
            };
        }
        string? actionType = SkillCatalog.ActionTypeId(effect);
        // GeometryThruster reads GeometryAttack 38. Its fixed circle (shape 1) follows the
        // caster (centre 2), so the Omnitect has to approach before it can hit anyone.
        if (effect == ThrusterEffect && actionType == "GeometryThruster"
            && ClientTables.TableOrNull("GeometryAttack")?.By("Id")[catalog.BehaviourVariation(effect)]
                .Where(static r => r.IntOrNull("__col4") == 1 && r.IntOrNull("__col5") == 2)
                .Select(static r => r.IntOrNull("__col6")).FirstOrDefault() is > 0 and int reachCells)
        {
            const uint key = Stat.SkillGrantedOmnitectThrusterDamagePlusPctFinal;
            var bonus = new Dictionary<uint, int> { [key] = Get(key) };
            return attack with
            {
                AreaAtSelf = true, AreaHitsAllPlayers = true, AreaRadius = reachCells, Range = reachCells, Projectile = null,
                HitDebuffs = [.. attack.HitDebuffs, new(ThrusterDebuff, bonus, Get(Stat.BaseSkillEffectDuration) / 1000d)],
            };
        }
        if (actionType == "IceCrash_")
        {
            double stage0 = SkillArea.Radius(IceCrashUse.BaseRadius(0, stats), Get, spell: false);
            return attack with { AreaRadius = Math.Max(1, stage0), Projectile = null };
        }
        if (actionType == "VaalGroundSlam")
        {
            double slamRadius = SkillArea.Radius(GroundSlamWave.VaalBaseRadius, Get, spell: false);
            return attack with { AreaAtSelf = true, AreaHitsAllPlayers = true, AreaRadius = Math.Max(1, slamRadius), Projectile = null };
        }
        if (body) attack = attack with { Summon = null };
        else if (attack.Summon is not null) return attack;
        else if (Get(Stat.IsTotem) != 0 || Get(Stat.BaseSkillIsTotemified) != 0
            || (catalog.HasType(effect, "SummonsTotem") && Get(Stat.BaseTotemDuration) > 0)
            || catalog.HasType(effect, "Minion")) return null;
        if (actionType == "ChargedBlast")
        {
            // Repeating monster Flameblasts (GladiatorBossFlameblast 1..4, ExileFlameblast 1..4, WbFlameblast 1..5,
            // FlameblastBossSideArea, etc.) specify a per-stage cast time (~160-200 ms) plus skill_repeat_count (2..9),
            // whereas single-cast boss variants (2000-4500 ms) carry no repeats. Placed after totem handling so
            // totem-summoned variants (DarkExileFlameblast) summon their totem first and shape on the totem body.
            int repeats = Math.Max(0, Get(Stat.SkillRepeatCount));
            int castMs = catalog.CastTimeMs(effect);
            double stageSeconds = (castMs > 0 ? castMs / 1000d : 0.2)
                / Math.Max(.01, 1 + (Get(Stat.CastSpeedPlusPct) + Get(Stat.BaseCastSpeedPlusPct)) / 100d)
                / Math.Max(.01, 1 + Get(Stat.ActiveSkillCastSpeedPlusPctFinal) / 100d);
            int stages = repeats > 0 ? Math.Clamp(1 + repeats, 1, 10)
                : Math.Clamp((int)Math.Round(stageSeconds / 0.3), 1, 10);
            double chargeSeconds = Math.Clamp(repeats > 0 ? stageSeconds * stages : stageSeconds, 0.4, 6.0);
            double blastRadius;
            if (repeats > 0)
            {
                int baseRadius = Get(Stat.FlameblastBaseRadiusOverride) is > 0 and var ov ? ov : 2;
                int perStage = Get(Stat.VaalFlameblastRadiusPlusPerStage) is > 0 and var ps ? ps : 3;
                blastRadius = SkillArea.Radius(baseRadius + (stages - 1) * perStage, Get, spell: true);
            }
            else
            {
                blastRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(20, Get, spell: true);
            }
            int perStack = Math.Max(0, Get(Stat.ChargedBlastSpellDamagePlusPctFinalPerStack));
            double hitMore = Math.Max(1.0, 1.0 + stages * perStack / 100d);
            bool selfBlast = setOff || (effectId?.Contains("Self", StringComparison.Ordinal) ?? false);
            return attack with
            {
                Seconds = chargeSeconds,
                Damage = attack.Damage.Scale(hitMore),
                AreaRadius = Math.Max(1, blastRadius),
                AreaAtSelf = selfBlast,
                AreaHitsAllPlayers = true,
                Range = selfBlast && !setOff ? Math.Max(1, blastRadius) : attack.Range,
                Projectile = null,
                Release = null,
                ReleaseEffect = null,
            };
        }
        // The release builds each volley's rectangle (MonsterBladefallShape); the attack keeps half the first's width.
        if (IsMonsterBladefall(effect))
            return attack with
            {
                AreaRadius = Math.Max(1, MonsterBladefallShape(Get, 1, (0, 0), (1, 0), 0).Width / 2),
                Projectile = null,
            };
        bool spell = catalog.IsSpell(effect);
        // A skill that is melee too (Frenzy, Puncture, Elemental Hit) swings when its user's attack does.
        bool melee = catalog.IsMelee(effect) && !attack.Ranged;
        bool fromUser = catalog.HasType(effect, "ProjectilesFromUser") && !melee;
        bool area = groundSpec?.At == ActionClasses.GroundAt.Landing
            || !melee && (catalog.HasType(effect, "Area") || catalog.HasType(effect, "AreaSpell") || catalog.HasType(effect, "Rain"));
        // Exile Desecrate carries the trap flag on the granted effect, but its ground is still the landing effect
        // of Desecrate. Here the landing point is the trap's position at detonation.
        var groundAt = setOff && !(nativeTrap && groundSpec?.At == ActionClasses.GroundAt.Landing)
            ? ActionClasses.GroundAt.Trap : ActionClasses.GroundAt.Landing;
        // An area of its own (a radius, or its class's ground where it lands) is the skill's hit; one without flies its
        // projectile when its art names one (Molten Shell's).
        double? skillRadius = area ? AreaRadius(catalog, effect, level) : null;
        bool ownArea = groundSpec?.At != ActionClasses.GroundAt.ProjectileEnd
            && (skillRadius > 0 || groundSpec?.At == groundAt);
        if (attack.Projectile is null && (groundSpec?.At == ActionClasses.GroundAt.ProjectileEnd || fromUser || attack.Ranged && !ownArea)
            && ArtShot(catalog, effect, level) is { } artShot)
            attack = attack with { Projectile = artShot, ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, artShot) };
        if (attack.Projectile is not null)
            return attack with { Ground = SkillGround(kind, groundSpec, ActionClasses.GroundAt.ProjectileEnd, Get, names, null, spell) };
        if (fromUser)
        {
            // Preserve ranged attacks without skill art so ordinary kits can resolve their weapon fallback.
            if (!spell && catalog.IsRangedAttack(effect) && !attack.Damage.IsZero)
                return attack with { Ground = SkillGround(kind, groundSpec, ActionClasses.GroundAt.ProjectileEnd, Get, names, null, spell) };
            return null;
        }
        if (area)
        {
            var ground = SkillGround(kind, groundSpec, groundAt, Get, names, skillRadius, spell);
            // CastGroundEffect has no client ground visuals of its own (0x141298280 installs the base action vtable)
            // and relies on a server-spawned ground effect; without a ground spec it would fire invisible ranged hits.
            if (ground is null && SkillCatalog.ActionTypeId(effect) == "CastGroundEffect") return null;
            double reach = skillRadius ?? ground?.Radius ?? 0;
            // Damaging area spells without an explicit radius stat (e.g. DelayedBlast, SeaWitchScreech) use a safe
            // 14-cell default radius rather than failing to shape.
            if (reach <= 0 && !attack.Damage.IsZero && catalog.HasType(effect, "AreaSpell"))
                reach = SkillArea.Radius(14, Get, spell);
            // A trap's skill without a radius hits whoever set it off (MonsterTraps).
            if (reach <= 0) return setOff ? attack with { AreaAtSelf = true } : null;
            bool selfNova = catalog.IsNova(effect) && (!spell || Get(Stat.NovaSpellsCastAtTargetLocation) == 0);
            bool selfArea = setOff || selfNova
                || groundSpec?.Type == "Tar" && effectId != "ParasiticSquidGroundEffectTar"
                || SkillCatalog.ActionTypeId(effect) is "RighteousFire" or "InvisibleFire";
            attack = attack with
            {
                AreaRadius = reach,
                AreaAtSelf = selfArea,
                Range = selfArea && !setOff ? reach : attack.Range,
                Damage = effectId == "CGEOilGroundSlowMercenary" ? DamagePacket.Empty : attack.Damage,
                Ground = ground,
            };
            if (effect == Game.MercenaryBloodStormCallEffect
                || catalog.EffectId(effect) == "StormCallAltMercenary"
                || catalog.SameActionEffects(effect).Any(e => catalog.EffectId(e) == "StormCall"))
            {
                if (Game.StormCallStrikeOf(catalog, effect, level) is not { } strike) return null;
                if (effect == Game.MercenaryBloodStormCallEffect
                    && Get(Stat.BasePhysicalDamageToDealPerMinute) is > 0 and var blood
                    && Get(Stat.BaseSecondarySkillEffectDuration) is > 0 and var duration)
                {
                    ground = new MonsterGroundSpec("Blood", Game.TrarthusBloodArt,
                        new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = blood }, reach,
                        SkillDurationModifiers.Seconds(duration, _ => 0, Get, SkillDurationModifiers.Kinds.Secondary));
                }
                return attack with { Strike = strike, Ground = ground };
            }
            return attack;
        }
        // A trap's skill with neither a projectile nor an area hits whoever set it off (MonsterTraps: Bear Trap).
        if (setOff) return attack with { AreaAtSelf = true };
        return catalog.HasType(effect, "Chains") || !attack.Ranged || (body && !attack.Damage.IsZero) ? attack : null;
    }

    internal static readonly MonsterDelayedStrike DelayedBlastStrike = new(1,
        "Metadata/Effects/Spells/monsters_effects/act3/citystalker_richmens/delayblast.ao", null, 0, false);

    internal static bool IsDelayedBlast(string? effectId) => effectId is "DelayedBlastSpectre" or "BellyTotemDelayedBlast";

    /// <summary>The ground a skill's class leaves where <paramref name="at"/> says (ActionClasses.GroundSpec), its kind's
    /// buff holding the skill's stats (ActionClasses.BuffStats) for the class's duration stat: as wide as
    /// <paramref name="radius"/> (its area's), else its class's radius stat, else the kind's art as drawn (GroundEffects
    /// __col4), scaled by the skill's area modifiers. Null for a class that leaves none there.</summary>
    internal static ActionClasses.GroundSpec? ActionGround(string? effectId, ActionClasses.ActionClass? kind) => effectId switch
    {
        "AtlasFrostboltVortex" => new("Maelstorm", Stat.GroundMaelstromArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "MinerThrowFireSpectre" => new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "ChimeralFlameBreath" => new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "ChromeArcticBreath" => new("Ice", Stat.GroundIceArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "CGEOilGroundSlowMercenary" => new("Oil", Stat.GroundOilArtVariation, ActionClasses.GroundAt.Landing),
        "CastGroundEffectGoldenTar" => new("Tar", Stat.GroundTarArtVariation, ActionClasses.GroundAt.Landing),
        "ParasiticSquidGroundEffectTar" => new("Tar", Stat.GroundTarArtVariation, ActionClasses.GroundAt.Landing),
        // The slavers' net: no hit damage, each of its three shots leaves slowing tar where it ends (its stats:
        // ground_tar_art_variation, base_movement_velocity_+% -80, base_skill_effect_duration 2000).
        "SlaveCatcherNetThrow" => new("Tar", Stat.GroundTarArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "FireElementalMeteor" => new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.Landing),
        "KaruiElderDropArrow" or "KaruiElderDropArrowBlink" => new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.Landing),
        "OfferingOfJudgement" => new("FireOfferingOfJudgement", null, ActionClasses.GroundAt.ProjectileEnd),
        "OfferingOfJudgementChaos" or "OfferingOfJudgementChaosMercenary" =>
            new("ChaosOfferingOfJudgement", null, ActionClasses.GroundAt.ProjectileEnd),
        "CGEThaumaturgistDesecratedGround" => new("CausticCloud", Stat.GroundCausticArtVariation, ActionClasses.GroundAt.Landing),
        "CGEDoomFodder2CausticGround" => new("CausticCloud", Stat.GroundCausticArtVariation, ActionClasses.GroundAt.Landing),
        "CGEConsumePhantasmShockGround" => new("LightningVortex", Stat.GroundVortexLightningArtVariation,
            ActionClasses.GroundAt.Landing),
        _ => kind?.Ground,
    };

    internal static MonsterGroundSpec? SkillGround(ActionClasses.ActionClass? kind, ActionClasses.GroundSpec? spec,
        ActionClasses.GroundAt at, Func<uint, int> get,
        IReadOnlyList<string> names, double? radius, bool spell)
    {
        if (spec is null || spec.At != at) return null;
        int variation = spec.VariationStat is { } stat ? get(stat) : 0;
        if (GroundKindOf(spec.Type, variation) is not { } ground) return null;
        double seconds = get(spec.DurationStat) / 1000.0;
        int basis = kind?.RadiusStat is { } own && get(own) > 0 ? get(own)
            : get(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var nativeRadius ? nativeRadius
            : (int)Math.Round(ground.ArtCells);
        double cells = radius ?? (basis > 0 ? SkillArea.Radius(basis, get, spell) : 0);
        if (seconds <= 0 || cells <= 0) return null;
        var stats = ActionClasses.BuffStats(ground.BuffRow, get, names);
        if (spec.Type == "Ice")
            stats.TryAdd(Stat.ActionSpeedMinusPctFromChill, get(Stat.ChilledGroundBaseMagnitudeOverride) is > 0 and var chill ? chill : 10);
        return new(spec.Type, variation, stats, cells, seconds,
            ClientDrawn: at == ActionClasses.GroundAt.Trap);
    }

    // The GrantedEffects rows a gem grants (GemEffects GrantedEffect, GrantedEffect2): the player's skills.
    static HashSet<int> GemGranted = default!;

    /// <summary>The debuffs a skill's class puts on what it hits (ActionClasses.DebuffSpec), each with the stats the
    /// skill gives it (ActionClasses.BuffStats), for its duration stat: the skill's own, else that of the first other
    /// player gem's effect on its ActiveSkills row that names one (SkillCatalog.SameActionEffects: the exiles' Bear
    /// Trap names none, the gem's 3 s). A debuff whose time no effect names is left out.</summary>
    internal static IReadOnlyList<MonsterDebuffSpec> SkillDebuffs(SkillCatalog catalog, int effect, ActionClasses.ActionClass? kind,
        Func<uint, int> get, IReadOnlyList<string>? names = null)
    {
        if (kind is null || kind.Debuffs.Count == 0) return [];
        List<MonsterDebuffSpec> debuffs = [];
        foreach (var spec in kind.Debuffs)
        {
            ushort row = BuffRows.Find(spec.Buff);
            if (row == 0) continue;
            int ms = get(spec.DurationStat);
            if (ms <= 0 && spec.DurationStat is var key)
                foreach (int other in catalog.SameActionEffects(effect).Skip(1).Where(GemGranted.Contains))
                    if (GolemData.Skill(catalog, other, 1).Stats.GetValueOrDefault(key) is > 0 and var found) { ms = found; break; }
            if (ms > 0) debuffs.Add(new(row, ActionClasses.BuffStats(row, get, names), ms / 1000.0));
        }
        return debuffs;
    }

    internal static IReadOnlyList<MonsterDebuffSpec> NativeHitDebuffs(SkillCatalog catalog, int effect, Func<uint, int> get)
    {
        // A skill's own curse_on_hit_level_temporal_chains (BansheeScreechMapBoss): its hits apply that hex.
        if (get(Stat.CurseOnHitLevelTemporalChains) is > 0 and var chains)
        {
            List<MonsterDebuffSpec> hex = [];
            AddMonsterLevelHex(hex, catalog, "TemporalChains", chains);
            return hex;
        }
        if (get(Stat.RainOfArrowsPin) != 0 && get(Stat.BaseSkillEffectDuration) is > 0 and var time
            && BuffRows.Find("pinned") is > 0 and var pinRow)
            return [new(pinRow, new Dictionary<uint, int> { [Stat.NoMovementSpeed] = 1 }, time / 1000.0)];
        if (catalog.EffectId(effect) == "PhoenixFirebomb" && get(Stat.BaseSkillEffectDuration) is > 0 and var duration
            && BuffRows.Find("phoenix_firebomb") is > 0 and var bombRow)
            return [new(bombRow, new Dictionary<uint, int>
                { [Stat.BaseFireDamageResistancePct] = get(Stat.BaseFireDamageResistancePct) }, duration / 1000.0)];
        return SkillCatalog.ActionTypeId(effect) is "Siphon" or "SeawitchScreech"
            ? SkillDebuffs(catalog, effect, ActionClasses.OfEffect(effect), get) : [];
    }

    /// <summary>What a summoned body (a monster's totem) does with the skill it was summoned for: that skill at the
    /// summoner's level, as a unique plays it (<see cref="Shaped"/>), from as far as base_totem_range reaches when the
    /// skill names one (cells, as the player's totems target: Game.TotemTargetRange). Null when it would do nothing.</summary>
    public static MonsterAttack? BodyAttack(Player player, MonsterCatalog.Variety? body, byte level, int effect, ushort id)
    {
        if (body is null) return null;
        var catalog = SkillsFor(player);
        // The skill's own summon is this body: the body uses the skill itself.
        var attack = AttackFor(player, body, level, effect, id) with { Effect = effect, Proxy = true };
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        if (effect is MercenaryDecoyTotemEffect or MonsterRejuvenationTotemEffect)
            return attack with
            {
                Damage = DamagePacket.Empty, Summon = null, StationaryAttack = true,
                Range = stats.GetValueOrDefault(Stat.BaseTotemRange),
                Seconds = catalog.CastTimeMs(effect) / 1000d,
            };
        if (Shaped(player, body, level, effect, attack, body: true) is not { } shaped) return null;
        shaped = ApplyNativeConversion(shaped, level);
        if (Stat.BaseTotemRange is var key && stats.GetValueOrDefault(key) is > 0 and var range)
            shaped = shaped with { Range = range };
        return Acts(shaped) ? shaped : null;
    }

    /// <summary>An area skill's radius (cells) from its own stats at the level (SkillArea: its base radius scaled by its
    /// area modifiers); null for a skill that is no area skill or names no radius.</summary>
    public static double? AreaRadius(SkillCatalog catalog, int effect, byte level)
    {
        if (!catalog.HasType(effect, "Area")) return null;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        // The action class may add its own radius to the stat's (ActionClasses: Cold Snap's 15, Rain of Arrows' 24);
        // a skill with neither has no area the server can name.
        int radius = Get(Stat.ActiveSkillBaseAreaOfEffectRadius) + (ActionClasses.OfEffect(effect)?.BaseRadius ?? 0);
        // Voll's campaign slam has no radius stat. Its client action uses 35 for the circular entity query at the aim.
        if (radius <= 0 && catalog.EffectId(effect) == "VollSlam") radius = 35;
        if (radius <= 0) return null;
        return SkillArea.Radius(radius, Get, catalog.IsSpell(effect));
    }

    public const int MonsterSplitArrow = 400;

    // The skill owns the base volley. Spawn and kit scaling add monster modifiers, never skill stats.
    internal static int SkillProjectileCount(IReadOnlyDictionary<uint, int>? stats)
    {
        int Get(uint key) => stats?.GetValueOrDefault(key) ?? 0;
        return Get(Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount ? Math.Min(fixedCount, 256)
            : (int)Math.Clamp((long)Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles)
                + Get(Stat.NumberOfAdditionalArrows), 1, 256);
    }

    /// <summary>A skill's projectile as the client resolves its art (SkillCatalog.SkillArtProjectile), else the row its
    /// action class creates for the player's skill on the same ActiveSkills row (SkillCatalog.SharedProjectile), with the count its
    /// stats give one release (number_of_projectiles_override, else base_number_of_projectiles plus
    /// additional projectiles and arrows); null when the art names none.</summary>
    public static SkillCatalog.MonsterProjectileInfo? ArtShot(SkillCatalog catalog, int effect, byte level)
    {
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = SkillProjectileCount(stats);
        // A nova (projectiles_nova: Lightning Trap's) fires its projectiles around the full turn.
        bool nova = Stat.ProjectilesNova is var novaKey && stats.GetValueOrDefault(novaKey) != 0;
        if (effect == MercenaryVenomGyre && catalog.Projectile(VenomGyreProjectile) is { } venom)
            return new(venom.Id, venom.Speed, false, catalog.ProjectileContactCells(venom.Id) ?? 2)
                { Count = Math.Max(1, count), SpreadRadians = Math.PI / 6 };
        if (ClassProjectile(catalog, effect, Get) is { } cls)
            return new(cls.Id, cls.Speed, false, cls.CollisionRadius) { Count = Math.Max(1, count), SpreadRadians = nova ? Math.Tau : Math.PI / 6 };
        if (catalog.VariationProjectileInfo(effect) is { } variation)
            return variation with { Count = Math.Max(1, count), SpreadRadians = nova ? Math.Tau : (variation.SpreadRadians > 0 ? variation.SpreadRadians : Math.PI / 6) };
        // Ordinary bow attacks use arrow_projectile_variation on default_ranged
        // even when the effect has no skill_art_variation (e.g. MeleeTora).
        var arrowArt = Get(Stat.ArrowProjectileVariation) is > 0 and var variant
            ? catalog.SkillArtProjectile(effect, variant: variant) : null;
        if ((arrowArt ?? catalog.SkillArtProjectile(effect) ?? catalog.SharedProjectile(effect)) is not { } art)
        {
            if (effect != MonsterSplitArrow || catalog.Projectile("Metadata/Projectiles/SplitArrowDefault") is not { } arrow)
                return null;
            return new(arrow.Id, arrow.Speed, false, catalog.ProjectileContactCells(arrow.Id) ?? 2)
                { Count = Math.Max(1, count), SpreadRadians = Math.PI / 6 };
        }
        return new(art.Id, art.Speed, false, art.CollisionRadius) { Count = Math.Max(1, count), SpreadRadians = nova ? Math.Tau : Math.PI / 6 };
    }

    /// <summary>The Projectiles row a skill's action class creates by its own code (ActionClasses.ActionClass.Projectile:
    /// Ensnaring Arrow's TetheringArrow, Siege Ballista's CrossbowSnipeProjectile, Incinerate's Flamethrower1), with its
    /// speed and collision radius; null for a class that names none.</summary>
    static (string Id, int Speed, int CollisionRadius)? ClassProjectile(SkillCatalog catalog, int effect, Func<uint, int> get)
    {
        // Geometry actions select their projectile by SkillID. Sharing by action class
        // can otherwise give a shield throw an unrelated spike.
        if (SkillCatalog.ActionTypeId(effect) is "GeometryProjectiles" or "GeometryProjectilesAttack"
            && ClientTables.TableOrNull("GeometryProjectiles") is { } shapes)
            foreach (var shape in shapes.By("Id")[catalog.BehaviourVariation(effect)])
                if (shape.IntOrNull("Projectile") is int index
                    && ClientTables.TableOrNull("Projectiles")?.Row(index) is { } projectile
                    && projectile.TextOrNull("Id") is { } id && catalog.Projectile(id) is { } typed)
                    return (typed.Id, typed.Speed, projectile.IntOrNull("CollisionRadius") ?? 1);

        // skill_art_variation is the effect's own column (SkillCatalog.ArtVariation), not one of its stats.
        int Art(uint key) => key == Stat.SkillArtVariation && get(key) == 0 ? catalog.ArtVariation(effect) : get(key);
        if (ActionClasses.OfEffect(effect)?.Projectile is not { } pick || catalog.Projectile(pick(Art)) is not { } row) return null;
        int radius = ClientTables.TableOrEmpty("Projectiles").FirstOrDefault(p => p.Text("Id") == row.Id).IntOrNull("CollisionRadius") ?? 1;
        return (row.Id, row.Speed, radius);
    }

    /// <summary>The kit as the actor's skill list: 0x4000 + the kit index names the action, as the campaign's own kits do
    /// (DepravedTrinity.Skill).</summary>
    public static IReadOnlyList<GrantedSkill> SkillsOf(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<MonsterKitSkill> kit) => SkillsOf(player, variety, level, kit, null);

    internal static IReadOnlyList<GrantedSkill> SkillsOf(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<MonsterKitSkill> kit, MonsterModEffects? effects)
    {
        var catalog = SkillsFor(player);
        List<GrantedSkill> skills = [];
        for (int i = 0; i < kit.Count; i++)
        {
            var entry = kit[i];
            int effectLevel = catalog.MaxLevelAt(entry.Effect, level);
            var stats = MonsterActionSkillStats(player, entry.Effect, effectLevel, entry.Attack,
                MonsterKits.UsesActorModifiers(entry.Effect) ? effects : null);
            if (catalog.FindByRow((ushort)(0x4000 + i), entry.Effect, effectLevel, stats) is { } granted) skills.Add(granted);
        }
        return skills;
    }

    /// <summary>Piety, the Abomination's sweeping 360-degree beam (<c>PietyCorruptedLightningBeam</c>, ActionType 354):
    /// rotates −900° (2.5 turns) over the active portion of its 11.2 s cast, 120-cell length, 0.33 s per-target hit
    /// cooldown (3.29.3c client RE: 0x141b49320, 0x141b4960d, 0x141b4974d).</summary>
    public const int PietyBeamEffect = 5003;

    /// <summary>Avarius and Innocence (<c>transitionable_num_states = 3</c>) must start in state 1, not their final state 3:
    /// the client's <c>AvariusSuperProjectile</c> admission check (0x141a3775a) refuses to run when Transitionable is 3.
    /// Amarissa and Ambrosia (<c>SeaWitchBossDaughter.ot</c>) have <c>Targetable = false</c> until state 2, and Merveil
    /// Form 1 starts in state 1 so stepping 1 → 2 on aggro triggers her native <c>MerveilStartFight</c> dialogue.</summary>
    public static byte StartState(MonsterCatalog.Variety variety, byte otherwise) =>
        variety.Id is "Metadata/Monsters/AvariusCasticus/AvariusCasticus"
            or "Metadata/Monsters/AvariusCasticus/AvariusCasticusDivine"
            or "Metadata/Monsters/AvariusCasticus/AvariusCasticusMap"
            or "Metadata/Monsters/AvariusCasticus/AvariusCasticusDivineMap"
            or "Metadata/Monsters/seawitchillusion/BossMerveil"
            ? (byte)1
        : variety.Id is "Metadata/Monsters/Seawitch/SeaWitchBossSpark"
            or "Metadata/Monsters/Seawitch/SeaWitchBossFirestorm"
            ? (byte)2
        : variety.Id is "Metadata/Monsters/Axis/PietyBeastBoss"
            or "Metadata/Monsters/Doedre/Doedre"
            or "Metadata/Monsters/Maligaro/Maligaro"
            or "Metadata/Monsters/Shavronne/Shavronne"
            or "Metadata/Monsters/Malachai/MalachaiBoss"
            or "Metadata/Monsters/Malachai/MalachaiBossGauntlet"
            or "Metadata/Monsters/Malachai/MalachaiBoss2"
            or "Metadata/Monsters/Malachai/MalachaiBoss2Gauntlet"
            or "Metadata/Monsters/Axis/PietyMalachaiAlly"
            or "Metadata/Monsters/Malachai/BeastHeartSubArea"
            or "Metadata/Monsters/Malachai/BeastHeart1"
            or "Metadata/Monsters/Malachai/BeastHeart2"
            or "Metadata/Monsters/Malachai/BeastHeart3"
            ? (byte)1
        : otherwise;

    /// <summary>Shared StateMachine overrides for kit bosses at spawn: Brutus's <c>brute.ot</c> gates his chain-hook
    /// dialogue (<c>BrutusChainRandom</c>) behind <c>dialogue_lines == 1</c>.</summary>
    public static StateMachineData? StartStates(MonsterCatalog.Variety variety) =>
        variety.Id == "Metadata/Monsters/Brute/BossBrute"
            ? variety.StateMachine?.Set("dialogue_lines", 1) : null;

    /// <summary>The granted effect row a boss's kit entry came from for <paramref name="attack"/>, or −1.</summary>
    public static int EffectOf(SpawnedMonster monster, MonsterAttack attack)
    {
        for (int i = 0; i < monster.Kit.Count; i++)
            if (monster.Kit[i].Attack.SkillId == attack.SkillId) return monster.Kit[i].Effect;
        return -1;
    }

    /// <summary>Whether <paramref name="attack"/> is off cooldown for this boss's kit (always true for non-kit monsters
    /// and zero-cooldown skills).</summary>
    public static bool Ready(SpawnedMonster monster, MonsterAttack attack, double now)
    {
        if (!MercenaryRetaliationReady(monster, attack.Effect, now)) return false;
        for (int i = 0; i < monster.Kit.Count; i++)
        {
            var entry = monster.Kit[i];
            if (entry.Attack.SkillId == attack.SkillId)
            {
                // A stance change can retire the selected slot during a walk-up.
                if (entry.ContinuationOnly) return false;
                if (entry.CooldownSeconds <= 0) return true;
                if (monster.KitReadyAt.GetValueOrDefault(entry.Effect) > now) return false;
                if (entry.CooldownGroup > 0 && monster.KitCooldownGroupReadyAt is { } grp
                    && grp.GetValueOrDefault(entry.CooldownGroup) > now)
                    return false;
                return true;
            }
        }
        return true;
    }

    /// <summary>One action of a kit, built the way a monster's default attack is (DepravedTrinity.Attack): the skill's
    /// own damage and cast time at the actor's level, the reach it reaches the player from, and the projectile whose flight
    /// carries the hit. Its id is the kit slot (0x4000 + the kit index), which is the one the actor's skill list names.</summary>
    public static MonsterAttack AttackFor(Player player, MonsterCatalog.Variety variety, byte actorLevel, int effect, ushort skillId) =>
        AttackFor(player, variety, actorLevel, effect, skillId, null);

    public static MonsterAttack AttackFor(Player player, MonsterCatalog.Variety variety, byte actorLevel, int effect,
        ushort skillId, AttackWeapon? weapon)
    {
        var catalog = SkillsFor(player);
        var native = GolemData.Skill(catalog, effect, actorLevel);
        int Raw(uint key) => native.Stats.GetValueOrDefault(key);
        bool spell = catalog.IsSpell(effect) || Raw(Stat.CastingSpell) != 0;
        var attackWeapon = !spell && catalog.IsAttack(effect) ? weapon : null;
        bool isDischarge = SkillCatalog.ActionTypeId(effect) == "Discharge";
        // A ranged skill reaches its variety's MaximumAttackDistance (AttackRange); a spell keeps the aggro range it is
        // given, as the default attack of a ranged spell does (Monsters.Spawn). Weapon-polymorphic attacks like Puncture
        // stay ranged on bow/wand monsters, and trapped skills are thrown at range rather than walked up in melee.
        bool ranged = spell && !catalog.IsMelee(effect) || catalog.IsRangedAttack(effect)
            || (variety.RangedWeapon && catalog.IsAttack(effect) && catalog.IsProjectile(effect))
            || Raw(Stat.BaseSkillIsTrapped) != 0 || Raw(Stat.IsTrap) != 0;
        var damage = DamagePacket.Empty;
        // A spell's damage is its spell_*_base_{type}_damage; one with none deals its secondary_*_base_{type}_damage
        // (Bear Trap's), the damage its action deals when it is not cast as a spell hit.
        if (spell || ranged)
            foreach (string prefix in new[] { "spell", "secondary" })
            {
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    string slug = type.ToString().ToLowerInvariant();
                    int min = Raw(Stat.Of($"{prefix}_minimum_base_{slug}_damage")), max = Raw(Stat.Of($"{prefix}_maximum_base_{slug}_damage"));
                    if (max > 0) damage = damage.Add(type, new(min, max));
                }
                if (!damage.IsZero) break;
            }
        if (isDischarge && damage.IsZero)
        {
            // Placeholder per-charge base damage so Acts(attack) succeeds; live Discharge contact replaces this with
            // exact damage scaled by MonsterChargesOf(m) and consumes the charges.
            int lMin = Raw(Stat.SpellMinimumBaseLightningDamagePerRemovablePowerCharge),
                lMax = Raw(Stat.SpellMaximumBaseLightningDamagePerRemovablePowerCharge);
            int fMin = Raw(Stat.SpellMinimumBaseFireDamagePerRemovableEnduranceCharge),
                fMax = Raw(Stat.SpellMaximumBaseFireDamagePerRemovableEnduranceCharge);
            int cMin = Raw(Stat.SpellMinimumBaseColdDamagePerRemovableFrenzyCharge),
                cMax = Raw(Stat.SpellMaximumBaseColdDamagePerRemovableFrenzyCharge);
            if (lMax > 0) damage = damage.Add(DamageType.Lightning, new(lMin, Math.Max(lMin, lMax)));
            else if (fMax > 0) damage = damage.Add(DamageType.Fire, new(fMin, Math.Max(fMin, fMax)));
            else if (cMax > 0) damage = damage.Add(DamageType.Cold, new(cMin, Math.Max(cMin, cMax)));
        }
        if (spell && damage.IsZero)
        {
            int coneMin = Raw(Stat.Of("malachai_elemental_cone_spell_minimum_damage")),
                coneMax = Raw(Stat.Of("malachai_elemental_cone_spell_maximum_damage"));
            if (coneMax > 0)
            {
                double minThird = coneMin / 3d, maxThird = coneMax / 3d;
                damage = damage.Add(DamageType.Fire, new(minThird, maxThird))
                    .Add(DamageType.Cold, new(minThird, maxThird))
                    .Add(DamageType.Lightning, new(minThird, maxThird));
            }
        }
        double baseSeconds = MonsterNativeCombatCues.UsesBoulder(variety, effect) ? MonsterNativeCombatCues.WheelClipSeconds
            : (spell || effect == BossMoves.HydraBarrageEffect || MonsterDirectedAttacks.UsesCastTime(effect)
            || Raw(Stat.CastTimeOverridesAttackDuration) != 0) && catalog.CastTimeMs(effect) > 0
            ? catalog.CastTimeMs(effect) / 1000d : (attackWeapon?.AttackMs ?? variety.AttackMs) / 1000d;
        double seconds = baseSeconds
            / Math.Max(.01, 1 + Raw(spell ? Stat.CastSpeedPlusPct : Stat.AttackSpeedPlusPct) / 100d)
            / Math.Max(.01, 1 + Raw(spell ? Stat.ActiveSkillCastSpeedPlusPctFinal : Stat.ActiveSkillAttackSpeedPlusPctFinal) / 100d);
        if (spell && damage.IsZero)
        {
            // Damage-over-time beam/aura spells (e.g. Tukohama's Vanguard Scorching Ray totem, Wicker Man RF,
            // Kosis's beam and death zone) carry *_damage_to_deal_per_minute rather than hit spell damage: approximate one tick.
            void AddDotPerMin(uint stat, DamageType type)
            {
                int perMin = Raw(stat);
                if (perMin <= 0) return;
                double tick = Math.Max(1.0, perMin / 60.0 * Math.Clamp(seconds, 0.25, 1.5));
                damage = damage.Add(type, new(tick * 0.9, tick * 1.1));
            }
            AddDotPerMin(Stat.BaseFireDamageToDealPerMinute, DamageType.Fire);
            AddDotPerMin(Stat.BaseColdDamageToDealPerMinute, DamageType.Cold);
            AddDotPerMin(Stat.BaseLightningDamageToDealPerMinute, DamageType.Lightning);
            AddDotPerMin(Stat.BasePhysicalDamageToDealPerMinute, DamageType.Physical);
        }
        // Movement attacks marked Spell+Movement (GoatmanLeapSlam: dash_to_target) carry their damage on a paired
        // geometry row; use the monster's base melee damage so the landing slam deals physical damage.
        bool movementSlam = spell && damage.IsZero && catalog.IsMovement(effect) && !BossMoves.IsTeleport(catalog, effect)
            && catalog.EffectId(effect) is { } eid && (eid.Contains("LeapSlam", StringComparison.Ordinal) || eid.Contains("Slam", StringComparison.Ordinal));
        if (attackWeapon is not null || (!spell || movementSlam || effect == MercenaryChaoticShot) && damage.IsZero)
        {
            var (min, max) = Monsters.BaseDamage(variety, actorLevel) ?? (1, 1);
            int more = Raw(Stat.ActiveSkillDamagePlusPctFinal);
            var basis = attackWeapon?.LocalDamage ?? DamagePacket.Of(DamageType.Physical, min, max);
            damage = basis.Scale(native.Multiplier * Math.Max(0, 1 + more / 100d));
        }
        if (effect is MonsterCandidateCues.SewerNova or MonsterCandidateCues.SewerBurst or 6443
            && Raw(Stat.SkillColdDamagePctToConvertToChaos) is > 0 and var coldToChaos)
            damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Cold, DamageType.Chaos, coldToChaos));
        int physicalToChaos = effect switch
        {
            MonsterPulse.Viper => Raw(Stat.SkillPhysicalDamagePctToConvertToChaos),
            SprigganPodHit => Raw(Stat.BasePhysicalDamagePctToConvertToChaos),
            RottingCoreSoulsEncounter.MaligaroBladefall or RottingCoreSoulsEncounter.MaligaroBladefallClone
                or MapBossBladefallEffect => Raw(Stat.SkillPhysicalDamagePctToConvertToChaos),
            _ => 0,
        };
        if (physicalToChaos > 0)
            damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos, physicalToChaos));
        if (Raw(Stat.SkillLightningDamagePctToConvertToChaos) is > 0 and var lightningToChaos)
            damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Lightning, DamageType.Chaos, lightningToChaos));
        if (Raw(Stat.DaressoAttackComboPhysicalDamagePctToAddAsCold) is > 0 and var comboCold)
            damage = damage.Convert(new DamageConversion().AddGain(DamageType.Physical, DamageType.Cold, comboCold));
        // A ranged spell casts from as far as it sees the player, up to the farthest its action reaches (ActionClasses).
        double reach = ranged && spell
            ? Math.Max(variety.AttackRange, Math.Min(variety.AggroRange, ActionClasses.SpellActionDistance(effect, Raw)))
            : ranged && Raw(Stat.SpellMaximumActionDistancePlusPct) is > 0 and var distPct
                ? Math.Min(Math.Max(variety.AttackRange, variety.AggroRange), variety.AttackRange * (1 + distPct / 100d))
                : !ranged && attackWeapon is { IsMelee: true } ? attackWeapon.Range : variety.AttackRange;
        if (IsOrdinaryMoltenStrike(variety, effect)) ranged = false;
        if (Game.IsSandwornFrostBlades(variety, effect))
        {
            ranged = false;
            reach = variety.AttackRange + Math.Max(0, Raw(Stat.MeleeWeaponRangePlus));
        }
        var projectile = ranged ? MavenNucleus.Shot(catalog, effect) : null;
        if (effect == BossMoves.HydraBarrageEffect && projectile is { } hydraArrow)
            projectile = (ArtShot(catalog, effect, actorLevel) ?? hydraArrow) with
            {
                Count = SkillProjectileCount(native.Stats),
            };
        if (projectile is not null && !spell && reach < 45)
            reach = 45;
        // A zeroed geometry range does not disable the AI cast reach of native beams.
        if (Raw(Stat.SkillRangePlusPct) is int rangePct and > -100 and not 0)
        {
            if (rangePct < 0 && spell && ranged && reach > 45 && !IsKitBoss(catalog, variety))
                reach = projectile is not null || catalog.IsProjectile(effect) ? 45 : 32;
            reach *= Math.Max(0, 1 + rangePct / 100d);
        }
        var summon = MonsterSummonOf(catalog, effect, actorLevel) 
            // A boss's own summon the tables name no monster for; a player minion skill's monster version stays as it is.
            ?? (SummonData.ForActiveSkill(effect) is null ? BossSummons.For(catalog, variety, effect) : null);
        if (effect == 5572 && summon is not null
            && catalog.Projectile("Metadata/Projectiles/MortarSummonSilverOrb") is { } orbMortar)
            projectile = new(orbMortar.Id, orbMortar.Speed, true, 2) { MinimumRange = Raw(Stat.ProjectileMinimumRange) };
        int hits = 1 + Math.Max(0, Raw(Stat.BaseSkillNumberOfAdditionalHits))
            + (Raw(Stat.SkillDoubleHitsWhenDualWielding) != 0 && DualWields(variety) ? 1 : 0);
        bool stationarySummon = summon is not null
            && effect is BossSummons.DwellerSummonEffect or CarrionQueenSpawnEffect or TriskeriakiTailEffect
                or ParasiteTreeSummonEffect or MassSummonBloodRavensEffect or MercenarySummonSkitterbots;
        if (effect == ParasiteTreeSummonEffect && summon is not null) reach = Math.Min(variety.AggroRange, 45);
        if (stationarySummon) damage = DamagePacket.Empty;
        if (effect == CarrionQueenSpawnEffect && summon is not null) reach = Math.Max(reach, variety.AggroRange);
        if (effect == MercenarySummonSkitterbots && summon is not null) reach = variety.AggroRange;
        var attack = new MonsterAttack(skillId, summon is { CastSeconds: > 0, KeepsAttack: false } ? summon.CastSeconds : Math.Max(.25, seconds), reach, damage)
        {
            Spell = spell,
            Ailments = IncomingAilmentSettings(Raw),
            VulnerabilityOnHitPct = Raw(Stat.CurseOnHitPctVulnerability),
            WeaponBaseCriticalChance = attackWeapon?.BaseCritPermyriad,
            Debuffs = NativeHitDebuffs(catalog, effect, Raw),
            SkillPhysicalToFire = Raw(Stat.SkillPhysicalDamagePctToConvertToFire),
            SkillPhysicalToCold = Raw(Stat.SkillPhysicalDamagePctToConvertToCold),
            SkillPhysicalToLightning = Raw(Stat.SkillPhysicalDamagePctToConvertToLightning),
            DamageMoreVsBurning = Raw(Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies),
            DamageMoreAtAreaCentre = Raw(Stat.VollSlamDamagePlusPctFinalAtCentre),
            FortifyOnMeleeHitPct = Raw(Stat.ChanceToFortifyOnMeleeHitPlusPct),
            FortifyOnMeleeHitMilliseconds = Raw(Stat.GainFortifyOnMeleeHitMs),
            BleedChanceOnHitPct = effect == MercenaryDoubleStrike ? Raw(Stat.BleedOnHitWithAttacksPct) : 0,
            TraumaDurationMs = effect == MercenaryBoneshatter ? Raw(Stat.BoneshatterTraumaBaseDurationMs) : 0,
            TraumaSelfDamagePerStack = effect == MercenaryBoneshatter ? Raw(Stat.TraumaStrikeSelfDamagePerTrauma) : 0,
            TraumaDamagePerStackPct = effect == MercenaryBoneshatter ? Raw(Stat.TraumaStrikeDamagePlusPctFinalPerTrauma) : 0,
            GrantsFrenzyOnHit = SkillCatalog.ActionTypeId(effect) == "Frenzy",
            FrenzyPhysicalDamagePerCharge = effect == VaultHunterFrenzyEffect ? Raw(Stat.PhysicalDamagePlusPctPerFrenzyCharge) : 0,
            FrenzyAttackSpeedPerCharge = effect == VaultHunterFrenzyEffect ? Raw(Stat.BaseAttackSpeedPlusPctPerFrenzyCharge) : 0,
            FrenzyMoreAttackDamagePerCharge = Raw(Stat.FrenzySkillAttackDamagePlusPctFinalPerFrenzyCharge),
            FrenzyMoreAttackSpeedPerCharge = Raw(Stat.FrenzySkillAttackSpeedPlusPctFinalPerFrenzyCharge),
            AlwaysStuns = Raw(Stat.AlwaysStun) != 0,
            CannotStun = Raw(Stat.CannotStun) != 0,
            CannotBeStunnedDuringAction = Raw(Stat.SkillCannotBeStunned) != 0 || Raw(Stat.BaseCannotBeStunned) != 0,
            CannotDieDuringAction = Raw(Stat.LeapSlamCannotDieDuringAction) != 0,
            GuaranteedAccuracy = Raw(Stat.GlobalAlwaysHit) != 0,
            CannotBeBlockedDodgedOrSuppressed = Raw(Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0,
            StationaryAttack = stationarySummon,
            IsDischarge = isDischarge,
            DualWielding = HasOffHandWeapon(variety),
            CorruptedBlood = CorruptedBloodFor(Raw),
            HitDebuffs = MonsterSkillHitDebuffs(Raw),
            UnnerveOnHitPct = Raw(Stat.ChanceToUnnerveOnHitPct),
            PoisonChance = (int)Math.Clamp((long)Raw(Stat.BaseChanceToPoisonOnHitPct)
                + Raw(spell ? Stat.SpellsChanceToPoisonOnHitPct : Stat.ChanceToPoisonOnHitWithAttacksPct), 0, 100),
            PoisonSeconds = Raw(Stat.PoisonDurationIsSkillDuration) != 0
                ? Math.Max(0, Raw(Stat.BaseSkillEffectDuration)) / 1000d
                : Raw(Stat.ActiveSkillPoisonDurationPlusPctFinal) is > 0 and var poisonDuration
                    ? Ailments.PoisonDurationSeconds * (1 + poisonDuration / 100d) : 0,
            Ranged = ranged,
            Projectile = projectile,
            Summon = summon,
            Storm = MonsterStormOf(catalog, effect, actorLevel),
            LaunchFrames = catalog.LaunchFrames(catalog.EffectId(effect)),
            ReleaseEffect = projectile is null ? null : effect,
            Release = projectile is null ? null : MonsterReleaseFor(player, variety, effect, actorLevel, projectile),
            Hits = catalog.IsMelee(effect) && !catalog.IsChannelled(effect) ? hits : 1,
        };
        return MonsterNativeCombatCues.ConfigureAttack(variety, effect, attack);
    }

    /// <summary>The attack this boss acts with now: a ready skill of its kit that reaches the player, else a non-cooldown
    /// chase attack (preferring melee walk-up so an out-of-reach boss closes in instead of re-casting an on-cooldown
    /// ranged special). Null only when it has no attack at all.
    /// <para>A skill with a cooldown the tables give it is the boss's special: ready, it takes the turn, which is what
    /// the cooldown is for. Between specials (and for the skills without one, the default swing included) the skill used
    /// longest ago takes it, so the whole list is played rather than one move repeated; on a tie the default swing does,
    /// which is what a boss does with nothing to prove.</para></summary>
    public static MonsterAttack? Choose(SpawnedMonster monster, double now, double distance, Func<MonsterAttack, bool>? usable = null) =>
        ChooseCore(monster, now, distance, player: null, monsterId: 0, usable, cachedAreaLists: false);

    /// <summary>Zero-allocation hot-path overload called by <c>PlanMonsterAi</c>: evaluates <see cref="MonsterSkills.Usable"/>
    /// directly without allocating a closure per tick, and reuses the area's per-step living-summon/corpse snapshots.</summary>
    public static MonsterAttack? Choose(Player player, uint monsterId, SpawnedMonster monster, double now, double distance,
        bool cachedAreaLists = true) =>
        ChooseCore(monster, now, distance, player, monsterId, usable: null, cachedAreaLists);

    internal static MonsterAttack? Choose(Player player, uint monsterId, SpawnedMonster monster, double now, double distance,
        bool cachedAreaLists, bool rangedBlocked) =>
        ChooseCore(monster, now, distance, player, monsterId, usable: null, cachedAreaLists, rangedBlocked);

    static bool IsBlockedRanged(MonsterAttack atk, bool rangedBlocked) =>
        rangedBlocked && atk is { Ranged: true, NoSightRequired: false, Summon: null }
            && atk.Projectile?.Lobbed != true;

    internal static bool IsArakaaliPhase(SpawnedMonster monster) => Arakaali.IsBoss(monster.Variety) && monster.LifePhases is not null;

    internal static bool SkillUsable(in MonsterAbilityContext context, MonsterAttack attack) =>
        IsSkillUsable(context.Player, context.MonsterId, context.Monster, attack, context.Now,
            context.Usable, context.CachedAreaLists);

    internal static bool BlocksRanged(MonsterAttack attack, bool rangedBlocked) =>
        IsBlockedRanged(attack, rangedBlocked);

    /// <summary>The teleport opener of a form that has just taken shape, or null when there is none or it is not in
    /// reach. Shared by the legacy selector and the utility selector so its kit state is spent exactly once.</summary>
    internal static MonsterAttack? Opener(in MonsterAbilityContext context)
    {
        var monster = context.Monster;
        var kit = monster.Kit;
        int count = kit.Count;
        if (count == 0) return null;
        KitState? state = monster.HasKitState && States.TryGetValue(monster, out var existingState) ? existingState : null;
        if (state is not { OpenWithTeleport: true }) return null;
        bool isArakaali = IsArakaaliPhase(monster);

        // A form that has just taken shape teleports first (OpenWithTeleport), when it has a teleport and the player is
        // in its reach (respecting MinRange so it is not consumed while out of range or point-blank).
        MonsterKitSkill? opener = null;
        for (int i = 0; i < count; i++)
            if (kit[i] is { IsTeleport: true, ContinuationOnly: false }) { opener = kit[i]; break; }
        if (opener is null)
        {
            state.OpenWithTeleport = false;
            return null;
        }
        if (opener.Attack.Range >= context.Distance
            && context.Distance >= Math.Max(opener.MinRange, opener.Attack.Use?.MinRange ?? 0)
            && (!isArakaali || Arakaali.Allowed(monster, opener.Effect))
            && IsSkillUsable(context.Player, context.MonsterId, monster, opener.Attack, context.Now,
                context.Usable, context.CachedAreaLists))
        {
            state.OpenWithTeleport = false;
            return opener.Attack;
        }
        return null;
    }

    /// <summary>The next shot of a ranged default burst, or null when no burst is in progress or it cannot continue.</summary>
    internal static MonsterAttack? Burst(in MonsterAbilityContext context)
    {
        var monster = context.Monster;
        var kit = monster.Kit;
        int count = kit.Count;
        if (count == 0) return null;
        KitState? state = monster.HasKitState && States.TryGetValue(monster, out var existingState) ? existingState : null;
        if (state is not { StreakCount: > 0 } || state.StreakCount >= DefaultBurst) return null;
        bool isArakaali = IsArakaaliPhase(monster);

        // A ranged default attack comes in a burst (Merveil, the Siren's Ice Spears follow one another): once begun it
        // is used again until the burst is full, then the list takes its turns.
        if (kit[0] is { ContinuationOnly: false, CooldownSeconds: 0, IsBarrage: false, Attack: { Ranged: true, Use: null, Summon: null } first }
            && !IsBlockedRanged(first, context.RangedBlocked)
            && first.Range >= context.Distance
            && context.Distance >= kit[0].MinRange
            && (!isArakaali || Arakaali.Allowed(monster, kit[0].Effect))
            && IsSkillUsable(context.Player, context.MonsterId, monster, first, context.Now,
                context.Usable, context.CachedAreaLists))
            return first;
        return null;
    }

    internal static MonsterAttack? WalkUp(SpawnedMonster monster, double now, double distance,
        Func<MonsterAttack, bool>? usable = null) =>
        WalkUpFor(monster, now, distance, usable);

    internal static MonsterAttack? SelectFallback(in MonsterAbilityContext context) =>
        FallbackCore(context.Monster, context.Now, context.Distance, context.Player, context.MonsterId,
            context.Usable, context.CachedAreaLists, IsArakaaliPhase(context.Monster), context.RangedBlocked);

    static MonsterAttack? ChooseCore(SpawnedMonster monster, double now, double distance,
        Player? player, uint monsterId, Func<MonsterAttack, bool>? usable, bool cachedAreaLists, bool rangedBlocked = false)
    {
        if (StagedAttack.HeldGeneral(monster)) return null;
        var kit = monster.Kit;
        int count = kit.Count;
        if (count == 0)
            return MonsterCandidateCues.IsPayloadOnly(monster.Variety, monster.Attack?.Effect) ? null : monster.Attack;

        bool isArakaali = IsArakaaliPhase(monster);
        var context = new MonsterAbilityContext(player, monsterId, monster, now, distance, usable, cachedAreaLists,
            rangedBlocked);
        if (Opener(context) is { } opener) return opener;
        if (Burst(context) is { } burst) return burst;
        // A boss whose other skills all reach across the room (Merveil's Ice Spear: her whole aggro range) would never
        // walk again: its melee swing is only a candidate in reach, and the spell always is. When the swing has waited
        // its turn, the boss walks up for it (the ordinary chase does, with the swing as its attack).
        if (WalkUpFor(monster, now, distance, usable) is { } walk
            && IsSkillUsable(player, monsterId, monster, walk, now, usable, cachedAreaLists)) return walk;
        // Specials take a ready turn, but not every one: with several cooldowns between them (Merveil, the Twisted, has
        // five) they would take every turn and the skills without one would never come. So after a special, a skill
        // without a cooldown goes next when one can, and after one of those a ready special does.
        double lastSpecial = monster.LastSpecialAt, lastPlain = monster.LastPlainAt;
        if (lastSpecial == 0 && lastPlain == 0 && monster.KitReadyAt.Count > 0)
        {
            for (int i = 0; i < count; i++)
            {
                var entry = kit[i];
                if (!monster.KitReadyAt.TryGetValue(entry.Effect, out double at)) continue;
                if (entry.CooldownSeconds > 0) lastSpecial = Math.Max(lastSpecial, Math.Min(now, at - entry.CooldownSeconds));
                else if (at <= now) lastPlain = Math.Max(lastPlain, at);
            }
        }
        bool plainFirst = lastSpecial > 0 && lastSpecial >= lastPlain;
        var slots = monster.KitReadyAtSlot;
        bool useSlots = slots is not null && slots.Length == count;
        var cdGroups = monster.KitCooldownGroupReadyAt;
        int firstEffect = kit[0].Effect;
        MonsterKitSkill? best = null;
        int bestTier = -1;
        double bestUsed = 0;
        for (int i = 0; i < count; i++)
        {
            var entry = kit[i];
            if (entry.ContinuationOnly) continue;
            var atk = entry.Attack;
            // Cheap geometric & cooldown filters first before touching usability/corpse/summon queries.
            if (atk.Range < distance) continue;
            if (IsBlockedRanged(atk, rangedBlocked)) continue;
            double minRange = atk.Use is { MinRange: > 0 } u
                ? (entry.MinRange > u.MinRange ? entry.MinRange : u.MinRange)
                : entry.MinRange;
            if (minRange > 0 && distance < minRange) continue;
            double used = useSlots ? slots![i] : monster.KitReadyAt.GetValueOrDefault(entry.Effect);
            bool special = entry.CooldownSeconds > 0;
            if (special && used > now) continue;
            if (special && entry.CooldownGroup > 0 && cdGroups is not null && cdGroups.GetValueOrDefault(entry.CooldownGroup) > now) continue;
            // A trigger on damage taken is played only by the damage: once enough has been taken, before anything else.
            int tier = entry.TriggerThreshold > 0 ? 2 : special ? 1 : 0;
            if (tier == 2 && monster.KitDamageTaken.GetValueOrDefault(entry.Effect) < entry.TriggerThreshold) continue;
            if (isArakaali && !Arakaali.Allowed(monster, entry.Effect)) continue;
            // A skill that needs what is not there (a corpse, charges, summon capacity) waits.
            if (!IsSkillUsable(player, monsterId, monster, atk, now, usable, cachedAreaLists)) continue;
            if (entry.Effect == MercenaryDivineRetribution) return atk;
            bool better;
            if (best is null) better = true;
            else if (tier != bestTier) better = plainFirst && tier < 2 && bestTier < 2 ? tier < bestTier : tier > bestTier;
            else if (used != bestUsed) better = used < bestUsed;
            else better = entry.Effect == firstEffect;
            if (!better) continue;
            best = entry;
            bestTier = tier;
            bestUsed = used;
        }
        return best?.Attack ?? FallbackCore(monster, now, distance, player, monsterId, usable, cachedAreaLists, isArakaali, rangedBlocked);
    }

    static bool IsSkillUsable(Player? player, uint monsterId, SpawnedMonster monster, MonsterAttack attack, double now,
        Func<MonsterAttack, bool>? usable, bool cachedAreaLists) =>
        MercenaryRetaliationReady(monster, attack.Effect, now)
        && !MonsterCandidateCues.IsPayloadOnly(monster.Variety, attack.Effect)
        && (usable is null || usable(attack)) && (player is not null
            ? (!UsesPitStriderBlades(monster.Variety, attack.Effect)
                    || (attack.Effect == PitStriderDetonate) == PitStriderHasBlades(player, monster, now))
                    && (!UsesPitSerpentCrystals(monster.Variety, attack.Effect)
                        || PitSerpentCanUse(player, monster, attack.Effect, now))
                && MonsterSkills.Usable(player, monsterId, monster, attack, now, cachedAreaLists)
            : MonsterSkills.BramblebackSkillReady(monster, attack.Effect, now)
                && (!LioneyeRetractArrows.Handles(monster.Variety, attack.Effect)
                    || LioneyeRetractArrows.HasArrows(monster, now)));

    // Per-monster kit state: walk-up/fight timers (NaN when unset), default-attack burst count, and pending teleport opener.
    sealed class KitState
    {
        public double WalkingSince = double.NaN;
        public double FightSince = double.NaN;
        public int StreakCount;
        public double StreakAt = double.NegativeInfinity;
        public bool OpenWithTeleport;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, KitState> States = new();

    /// <summary>Makes the monster's first kit action its teleport, if its kit has one (a boss's later form).</summary>
    public static void OpenWithTeleport(SpawnedMonster monster)
    {
        monster.HasKitState = true;
        States.GetOrCreateValue(monster).OpenWithTeleport = true;
    }

    /// <summary>How many times in a row a boss uses a ranged default attack once it begins (ours: the official AI's
    /// weights are not in the client).</summary>
    public static int DefaultBurst = 3;

    /// <summary>How long a melee swing waits before the boss walks up for it, how long it tries, and the farthest player
    /// it walks to (seconds, seconds, cells; ours).</summary>
    public static double MeleeTurnSeconds = 10, WalkUpSeconds = 5, WalkUpFarthest = 60;

    static MonsterAttack? WalkUpFor(SpawnedMonster monster, double now, double distance, Func<MonsterAttack,
        bool>? usable)
    {
        // Only bosses/uniques periodically walk into melee between ranged casts; ordinary casters stay at spell range.
        if (monster.Variety is { } v && monster.Rarity != MonsterRarity.Unique && !v.BossHealthBar && !IsCampaignBoss(v))
            return null;
        // Its melee swing: a damaging attack with no cooldown that is neither a spell, ranged nor a move.
        MonsterKitSkill? melee = null;
        int meleeIndex = -1;
        for (int i = 0; i < monster.Kit.Count; i++)
        {
            var k = monster.Kit[i];
            if (!k.ContinuationOnly && !k.Attack.Ranged && !k.Attack.Spell && k.CooldownSeconds == 0 && !k.Attack.Damage.IsZero
                && k.Attack.Use is null && k.Attack.Summon is null
                    && !MonsterCandidateCues.IsPayloadOnly(monster.Variety, k.Effect)
                && (usable is null || usable(k.Attack)))
            {
                melee = k;
                meleeIndex = i;
                break;
            }
        }
        if (melee is null) return null;
        if (monster.Variety is { MovementSpeed: 0 } or { Immobile: true }) return null;
        // Only a boss with something else to do from here: one that has nothing but the swing walks up for it anyway.
        bool hasOtherInReach = false;
        for (int i = 0; i < monster.Kit.Count; i++)
        {
            var k = monster.Kit[i];
            if (!k.ContinuationOnly && !ReferenceEquals(k, melee) && k.Attack.Range >= distance && k.Attack.Use is null
                && !MonsterCandidateCues.IsPayloadOnly(monster.Variety, k.Effect)
                && (usable is null || usable(k.Attack)))
            {
                hasOtherInReach = true;
                break;
            }
        }
        if (!hasOtherInReach) return null;
        monster.HasKitState = true;
        var state = States.GetOrCreateValue(monster);
        if (distance <= melee.Attack.Range) { state.WalkingSince = double.NaN; return null; }
        // A swing not used yet has waited since the fight began, not for ever: the boss opens with its spells.
        if (double.IsNaN(state.FightSince)) state.FightSince = now;
        double used = Math.Max(state.FightSince, monster.KitReadyAt.GetValueOrDefault(melee.Effect));
        if (now - used < MeleeTurnSeconds || distance > WalkUpFarthest) { state.WalkingSince = double.NaN; return null; }
        if (double.IsNaN(state.WalkingSince)) state.WalkingSince = now;
        if (now - state.WalkingSince > WalkUpSeconds)
        {
            // It could not get there: the turn is spent, as if it had swung.
            monster.KitReadyAt[melee.Effect] = now;
            if (monster.KitReadyAtSlot is { } slots && meleeIndex >= 0 && meleeIndex < slots.Length)
                slots[meleeIndex] = now;
            monster.LastPlainAt = Math.Max(monster.LastPlainAt, now);
            state.WalkingSince = double.NaN;
            return null;
        }
        return melee.Attack;
    }

    // When no kit skill is both in reach and off cooldown, never return the last-used special in monster.Attack (which
    // would be an InPlace ranged skill on cooldown and immediately re-fire, bypassing its cooldown). Only skills that
    // pass SkillUsable, the ranged block and the minimum range are candidates; a max-range failure keeps a pathing
    // melee (which walks into reach) or an InPlace skill (approached by PlanMonsterMeleeChase or surround), and
    // ready-now skills outrank specials still on cooldown.
    static MonsterAttack? FallbackCore(SpawnedMonster monster, double now, double distance, Player? player, uint monsterId,
        Func<MonsterAttack, bool>? usable, bool cachedAreaLists, bool isArakaali, bool rangedBlocked)
    {
        MonsterAttack? inRangeNoCooldown = null, pathingMeleeReady = null, approachReady = null,
            inRangeSoonest = null, pathingMeleeSoonest = null, approachSoonest = null;
        double inRangeReadyAt = double.PositiveInfinity, pathingMeleeReadyAt = double.PositiveInfinity,
            approachReadyAt = double.PositiveInfinity;
        var kit = monster.Kit;
        var slots = monster.KitReadyAtSlot;
        bool useSlots = slots is not null && slots.Length == kit.Count;
        var cdGroups = monster.KitCooldownGroupReadyAt;
        for (int i = 0; i < kit.Count; i++)
        {
            var entry = kit[i];
            if (entry.ContinuationOnly || entry.TriggerThreshold != 0
                || MonsterCandidateCues.IsPayloadOnly(monster.Variety, entry.Effect)
                || (isArakaali && !Arakaali.Allowed(monster, entry.Effect))) continue;
            var atk = entry.Attack;
            if (!IsSkillUsable(player, monsterId, monster, atk, now, usable, cachedAreaLists)) continue;
            if (IsBlockedRanged(atk, rangedBlocked)) continue;
            double minRange = atk.Use is { MinRange: > 0 } u
                ? (entry.MinRange > u.MinRange ? entry.MinRange : u.MinRange)
                : entry.MinRange;
            if (minRange > 0 && distance < minRange) continue;
            bool noCooldown = entry.CooldownSeconds <= 0;
            bool pathing = !atk.InPlace;
            if (pathing && noCooldown) return atk;
            double readyAt = noCooldown ? 0 : (useSlots ? slots![i] : monster.KitReadyAt.GetValueOrDefault(entry.Effect));
            if (!noCooldown && entry.CooldownGroup > 0 && cdGroups is not null)
                readyAt = Math.Max(readyAt, cdGroups.GetValueOrDefault(entry.CooldownGroup));
            bool readyNow = noCooldown || readyAt <= now;
            if (pathing)
            {
                if (readyNow) pathingMeleeReady ??= atk;
                else if (readyAt < pathingMeleeReadyAt) { pathingMeleeReadyAt = readyAt; pathingMeleeSoonest = atk; }
            }
            if (atk.Range >= distance)
            {
                if (noCooldown) inRangeNoCooldown ??= atk;
                else if (readyAt < inRangeReadyAt) { inRangeReadyAt = readyAt; inRangeSoonest = atk; }
            }
            else if (atk.InPlace)
            {
                if (readyNow) approachReady ??= atk;
                else if (readyAt < approachReadyAt) { approachReadyAt = readyAt; approachSoonest = atk; }
            }
        }
        return inRangeNoCooldown ?? pathingMeleeReady ?? approachReady
            ?? inRangeSoonest ?? pathingMeleeSoonest ?? approachSoonest;
    }

    /// <summary>Records the swing just ordered: the skill it used goes on cooldown, and even one without a cooldown
    /// records when it was used, which is what <see cref="Choose"/> rotates by. Called with the attack the order names,
    /// in the area's frame.</summary>
    public static void Consume(SpawnedMonster monster, MonsterAttack attack, double now)
    {
        var kit = monster.Kit;
        int count = kit.Count;
        if (count == 0) return;
        for (int i = 0; i < count; i++)
        {
            var entry = kit[i];
            if (entry.Attack.SkillId != attack.SkillId) continue;
            // The burst of the default attack (Choose): only allocate KitState when slot 0 is a ranged default burst
            // candidate (or the monster already owns a KitState).
            if (monster.HasKitState || kit[0] is { CooldownSeconds: 0, IsBarrage: false, Attack: { Ranged: true, Use: null, Summon: null } })
            {
                monster.HasKitState = true;
                var state = States.GetOrCreateValue(monster);
                if (i != 0) state.StreakCount = 0;
                else if (now - state.StreakAt > .2)
                    (state.StreakCount, state.StreakAt) = (state.StreakCount >= DefaultBurst ? 1 : state.StreakCount + 1, now);
            }
            double cooldown = entry.CooldownSeconds;
            if (cooldown > 0 && monster.Effects[Stat.BaseCooldownSpeedPlusPct] is int cdr and not 0)
                cooldown /= Math.Max(0.01, 1 + cdr / 100.0);
            double readyAt = now + cooldown;
            monster.KitReadyAt[entry.Effect] = readyAt;
            var slots = monster.KitReadyAtSlot;
            if (slots is null || slots.Length != count)
            {
                slots = new double[count];
                if (monster.KitReadyAt.Count > 1)
                    for (int k = 0; k < count; k++)
                        slots[k] = monster.KitReadyAt.GetValueOrDefault(kit[k].Effect);
                monster.KitReadyAtSlot = slots;
            }
            slots[i] = readyAt;
            if (entry.CooldownSeconds > 0)
            {
                monster.LastSpecialAt = Math.Max(monster.LastSpecialAt, now);
                if (entry.CooldownGroup > 0)
                {
                    // A shorter member never cuts short the lock a longer one set.
                    var groups = monster.KitCooldownGroupReadyAt ??= [];
                    groups[entry.CooldownGroup] = Math.Max(groups.GetValueOrDefault(entry.CooldownGroup), readyAt);
                }
            }
            else
            {
                monster.LastPlainAt = Math.Max(monster.LastPlainAt, now);
            }
            if (entry.TriggerThreshold > 0) monster.KitDamageTaken[entry.Effect] = 0;
            return;
        }
    }
}
