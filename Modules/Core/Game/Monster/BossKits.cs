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
    internal const int GlaceIceNovaEffect = 75;
    internal const int VaultHunterFrenzyEffect = 371;
    static uint ProjectileMinimumRangeStat;
    static uint LeapSlamMinimumDistanceStat;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadBossKitsData()
    {
        CampaignBosses = LoadCampaignBosses();
        EntityOrAllyOnlyTargets = LoadEntityOrAllyOnlyTargets();
        GemGranted = [.. ClientTables.TableOrEmpty("GemEffects")
            .SelectMany(g => new[] { g.IntOrNull("GrantedEffect"), g.IntOrNull("GrantedEffect2") }).OfType<int>()];
        ProjectileMinimumRangeStat = Stat.Of("projectile_minimum_range");
        LeapSlamMinimumDistanceStat = Stat.Of("leap_slam_minimum_distance");
    }

    const int ChargedBlastSharedCooldownGroup = 100001;

    /// <summary>Extracts data-driven minimum distance (<c>projectile_minimum_range</c>, <c>leap_slam_minimum_distance</c>)
    /// and shared <c>GrantedEffectsPerLevel.CooldownGroup</c> (normalizing the independent sentinel 36 to 0) for a kit skill.</summary>
    internal static (double MinRange, int CooldownGroup) KitSkillConstraints(
        SkillCatalog catalog, int effect, byte level, double reach)
    {
        int effectLevel = catalog.MaxLevelAt(effect, level);
        int rawGroup = catalog.CooldownGroup(effect, effectLevel);
        int group = rawGroup is > 0 and not 36 ? rawGroup : 0;
        if (group == 0 && SkillCatalog.ActionTypeId(effect) == "ChargedBlast")
            group = ChargedBlastSharedCooldownGroup;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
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
            if ((SareshCleaveOrbs.Handles(variety, effect) || IsUsable(catalog, variety, effect, forSummon))
                && !usable.Contains(effect)) usable.Add(effect);
        return usable;
    }

    /// <summary>The effect a mercenary leaves by (the first granted effect of most mercenary varieties): it is no attack and no
    /// kit entry, whatever its type says.</summary>
    public const string MercenaryPortalOut = "EASMercenaryPortalOut";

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

    /// <summary>Whether one granted effect is something the ordinary AI can play as an action (the test <see cref="Effects"/>
    /// applies to each of a variety's effects), for a caller whose effects do not come from the variety's own list: a
    /// mercenary's build skills.</summary>
    /// <param name="auraAttacks">Keeps an attack that is also an aura (Smite, whose hits grant one): a Mercenary's kit,
    /// where it is the build's main attack.</param>
    public static bool IsUsable(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, bool forSummon = false,
        bool auraAttacks = false)
    {
        if (variety.Row == 1402 && effect == MonsterSkills.GraviciusFirePayload
            || variety.Row == 526 && effect == MonsterSkills.BroodLarvaPayload) return false;
        if (SolarisLunaris.IsBody(variety) && effect is 6739 or 6740) return false;
        if (variety.Row == PurunaVariety && effect == PurunaNova) return false;
        if (variety.Row == TituciusCharge.MapVariety && TituciusCharge.IsCharge(effect)) return true;
        if (variety.Row == 5176 && effect == MonsterSkills.HydraTeleportShot) return true;
        if (variety.Row == 9377 && effect is MonsterDirectedAttacks.KtashFissureSlam or MonsterDirectedAttacks.KtashTeeth)
            return true;
        if (GhorrAttacks.Handles(variety, effect) || BeidatLeap.Handles(variety, effect)) return true;
        if (variety.Row == 6688 && effect == SiloEnrageEffect) return true;
        if (variety.Row == 5215 && effect == BloodwingRavenEffect) return true;
        if (effect == SpectralSawblade || SentinelCascade.Handles(variety, effect)) return true;
        if (SentinelCascade.IsChild(variety, effect)) return false;
        if (TowerPair.EmpowerSkill(variety, effect) || TowerPair.EmpoweredSkill(variety, effect) || TowerProjectiles(variety, effect)
            || TowerWallHook(variety, effect) || variety.Row == TowerPair.Bazur && effect == 6710) return true;
        if (JeineiCloneArrows.Handles(variety, effect) || CellsGhostBrutus(variety, effect) || CariusEarthquake(variety, effect) || StrandBladeFlurry(variety, effect) || GorulisSlide(variety, effect)) return true;
        if (CalderaSupport(variety, effect) || ThornmaulWall(variety, effect)) return true;
        if (variety.Row == 4144 && effect == MineBatRain || LithomancerGeyser(variety, effect) && effect == GeyserCast) return true;
        if (IsMapDamageBeam(variety, effect) || variety.Row == 1092 && effect == MonsterSkills.PoporoLightningPulse
            || variety.Row == 2606 && effect == MonsterSkills.HybridWidowWeb
            || variety.Row == 4907 && effect == MonsterSkills.LyciusWolfCast)
            return true;
        if (effect < 0 || effect == GlaceIceNovaEffect || catalog.CastsOnDeath(effect) || IsDamageTakenTrigger(catalog, effect)
            || IsUnsafeGenericTarget(effect) || IsMissingContactAnimationPool(catalog, variety, effect)
            // A summon's movement attack is how it reaches the player (Doubt's spider MonsterFlickerStrike); a boss
            // keeps only its non-movement skills.
            || (catalog.IsMovement(effect) && !ClayborneCyclone.Handles(variety, effect) && !(forSummon && catalog.IsAttack(effect)))
            // An aura is no move: it stands on the monster from its spawn (MonsterSkills.Auras).
            || catalog.IsAura(effect) && !(auraAttacks && catalog.IsAttack(effect))) return false;
        string? id = catalog.EffectId(effect);
        if (MonsterKitHooks.HasEffectFilters && !MonsterKitHooks.AllowEffect(variety, effect, id)) return false;
        if (id == MercenaryPortalOut || effect == MonsterSkills.FleshrendRaisePayload) return false;
        if (variety.Row == 5312 && effect == 6655)
            return catalog.Projectile("Metadata/Projectiles/MatriarchFireMortar1") is not null;
        if (ClayborneCyclone.Handles(variety, effect) || PillarsOfArun.IsTalinBlast(variety, effect)
            || DistantMemory.IsPhaseEffect(variety, effect) || DistantMemory.IsQuicksandEffect(variety, effect)
            || SyntheteMark.Handles(variety, effect) || SyntheteVolatiles.Handles(variety, effect)
            || variety.Row == 1402 && effect == MonsterSkills.GraviciusFireTrigger
            || variety.Row == 526 && effect == MonsterSkills.BroodLarvaTrigger
            || MonsterSkills.IsHostileRaiseZombie(effect) || MonsterSkills.IsActonTwinRevive(variety, effect)) return true;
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
        && id.EndsWith("Damage", StringComparison.Ordinal) && SkillCatalog.ActionTypeId(effect) == "GeometryAttack";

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
            kit.Add(new(effect, attack, catalog.CooldownMs(effect, effectLevel) / 1000d)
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
        IReadOnlyList<int> effects, MonsterModEffects? modifiers = null, bool keepUnshaped = false)
    {
        var kit = BuildKit(conn, variety, level, UniqueOrder(SkillsFor(conn), variety, effects, keepUnshaped), null,
            unique: true, keepFirst: false, modifiers: modifiers, keepUnshaped: keepUnshaped);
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
            if ((BreachContinuation(variety, effect)
                    || variety.Row == 10485 && (effect == TulShield.Throw || effect == TulIceShower.Start)
                    || variety.Row == 10482 && (effect == EshSpiderMines.Dash || effect == EshEnergyEruption.Start)
                    || TituciusCharge.IsOrbFollowup(variety, effect) || IvoryPolearmDash.Handles(variety, effect) || IvoryFlameWall.Handles(variety, effect) || SulphurGorgonGaze(variety, effect) || LithomancerGeyser(variety, effect) || SiloReflectionSkill(variety, effect) || OrmudWaterspoutSkill(variety, effect) || MurgethTree.Skill(variety, effect) || BasilicaStatues.Skill(variety, effect) || ArakaaliLasers.MapActivation(variety, effect) || ReefFloodSkill(variety, effect) || ShrinePietyContinuation(variety, effect) || TerraceMirrors.Continuation(variety, effect) || EstuarySplit.Continuation(variety, effect) || SareshPhase.Continuation(variety, effect) || SareshGroundBeam.Handles(variety, effect) || SareshPillars.Handles(variety, effect)
                    || SareshCleaveOrbs.Handles(variety, effect)
                    || KosisDeathZones.Handles(variety, effect) || KosisSwords.For(variety, effect) is not null
                    || KosisTeleport.Handles(variety, effect) || KosisLightning.Handles(variety, effect)
                    || OmniphobiaMelee.Handles(variety, effect) || OmniphobiaVomit.Handles(variety, effect)
                    || variety.Row == 8658 && effect == BossMoves.OshabiTeleportSlam
                    || TrialmasterTether.Handles(variety, effect)
                    || IsDarkSeawitchMine(variety, effect)
                    || variety.Row == 2832 && effect == WurmSpitImpact
                    || ClayborneCyclone.IsIceSpin(variety, effect)
                    || variety.Row == 4281 && effect == 4746
                    || variety.Row == 518 && effect == MonsterDirectedAttacks.AmbrosiaIncinerate
                    || variety.Row == 520 && effect == MonsterDirectedAttacks.AmarissaLance
                    || MonsterSkills.IsDaressoDodge(variety, effect)
                    || variety.Row == 4692 && effect == GladiatorIceCrash
                    || variety.Row == 4409 && effect is MonsterDirectedAttacks.MalachaiWave or MonsterDirectedAttacks.MalachaiWaveHit
                    || IsUsable(catalog, variety, effect, auraAttacks: includeCompanionExtras)
                    || (allowCombos && MonsterCombos.HasCombo(catalog, variety, effect)))
                && !effects.Contains(effect))
                effects.Add(effect);
        }
        foreach (bool trigger in new[] { false, true })
            foreach (int effect in candidates)
                if (effect >= 0 && !effects.Contains(effect) && !catalog.CastsOnDeath(effect) && !IsLeavePortal(catalog, effect)
                    && !IsUnsafeGenericTarget(effect)
                    && !IsMissingContactAnimationPool(catalog, variety, effect)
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
            if (entry.TriggerThreshold > 0 && entry.CounterattackChance == 0 && (!dot || entry.TriggerTracksDot))
                monster.KitDamageTaken[entry.Effect] = monster.KitDamageTaken.GetValueOrDefault(entry.Effect) + lost;
    }

    internal static void TryCounterattack(Player player, SpawnedMonster monster, (int X, int Y) source, double now)
    {
        if (monster.Variety?.Row != 4281) return;
        double distance = Dist(monster.Walk.Position(now), source);
        foreach (var entry in monster.Kit)
            if (entry.CounterattackChance > 0 && distance <= entry.Attack.Range
                && monster.KitReadyAt.GetValueOrDefault(entry.Effect) <= now
                && monster.KitDamageTaken.GetValueOrDefault(entry.Effect) == 0
                && RandomRolls.Chance(entry.CounterattackChance, 100, AreaRng(player)))
                monster.KitDamageTaken[entry.Effect] = entry.TriggerThreshold;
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
        if (defaultEffect >= 0 && effects.Contains(defaultEffect) && !IsDamageTakenTrigger(catalog, defaultEffect)) effects = [defaultEffect, .. effects.Where(e => e != defaultEffect)];
        return BuildKit(player, variety, level, effects, defaultAttack, unique, keepFirst: true, modifiers, mapDamage);
    }

    internal static IReadOnlyList<MonsterKitSkill> EncounterKit(Player player, MonsterCatalog.Variety variety,
        byte level, IReadOnlyList<int> effects) => BuildKit(player, variety, level, effects, null, unique: true,
            keepFirst: false, keepUnshaped: true);

    /// <summary>The entries of a kit for these effects, in order. <paramref name="keepFirst"/>: the first entry is kept whatever
    /// it does (it is the monster's own default attack); without it every entry must do something.</summary>
    static IReadOnlyList<MonsterKitSkill> BuildKit(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<int> effects, MonsterAttack? defaultAttack, bool unique, bool keepFirst,
        MonsterModEffects? modifiers = null, double mapDamage = 1, bool keepUnshaped = false)
    {
        var catalog = SkillsFor(player);
        List<MonsterKitSkill> kit = [];
        var comboChildIds = new Dictionary<int, ushort>();
        // A combo parent fires its children from its clip events, so they leave the list only when it builds.
        var boundChildren = unique ? MonsterCombos.ChildrenOfBuiltParents(player, variety, level, effects) : null;
        foreach (int effect in effects)
        {
            // The first entry stays a monster's own attack whatever it is; the other entries must be something.
            bool kept = kit.Count == 0 && keepFirst;
            if (MonsterCombos.HyseriaProjectilePayload(variety, effect) && boundChildren?.Contains(effect) == true) continue;
            if (variety.Row == 8446 && effect is 11032 or 11033) continue;
            if (variety.Row == 9413 && BeidatLeap.IsChild(effect)) continue;
            if (variety.Row == 9398 && effect is GhorrAttacks.FieldTrigger or GhorrAttacks.FieldSummon or GhorrAttacks.MortarShot)
                continue;
            if (variety.Row == 9377 && effect is MonsterDirectedAttacks.KtashFissureImpact or MonsterDirectedAttacks.KtashTeethShot
                or 10162 or 10164 or 10166)
                continue;
            if (variety.Row == 8658 && effect is BossMoves.OshabiTeleportImpact or BossMoves.OshabiTeleportBloom)
                continue;
            bool clayborneCyclone = ClayborneCyclone.Handles(variety, effect);
            if (SyntheteVolatiles.Handles(variety, effect))
            {
                if (player.Layout.Id == SyntheteMark.Area)
                    kit.Add(SyntheteVolatiles.Skill(catalog, variety, effect, (ushort)(0x4000 + kit.Count)));
                continue;
            }
            if (!kept && !clayborneCyclone && !BreachContinuation(variety, effect) && !SareshPhase.Continuation(variety, effect)
                && !TituciusCharge.IsOrbFollowup(variety, effect) && !IvoryPolearmDash.Handles(variety, effect) && !IvoryFlameWall.Handles(variety, effect) && !SulphurGorgonGaze(variety, effect) && !SiloReflectionSkill(variety, effect) && !OrmudWaterspoutSkill(variety, effect) && !MurgethTree.Skill(variety, effect) && !BasilicaStatues.Skill(variety, effect) && !ArakaaliLasers.MapActivation(variety, effect) && !ReefFloodSkill(variety, effect) && !ShrinePietyContinuation(variety, effect) && !TerraceMirrors.Continuation(variety, effect) && !EstuarySplit.Continuation(variety, effect) && !LithomancerGeyser(variety, effect)
                && !SareshGroundBeam.Handles(variety, effect) && !SareshPillars.Handles(variety, effect)
                && !SareshCleaveOrbs.Handles(variety, effect) && !KosisDeathZones.Handles(variety, effect)
                && !KosisTeleport.Handles(variety, effect) && !KosisLightning.Handles(variety, effect)
                && !OmniphobiaMelee.Handles(variety, effect) && !OmniphobiaVomit.Handles(variety, effect)
                && !(variety.Row == 2832 && effect == WurmSpitImpact) && boundChildren is not null && boundChildren.Contains(effect)
                && !MonsterSkills.IsHostileRaiseZombie(effect)) continue;
            int effectLevel = catalog.MaxLevelAt(effect, level);
            double cooldown = catalog.CooldownMs(effect, effectLevel) / 1000d;
            bool isBarrage = BossMoves.IsBarrage(catalog, effect);
            bool oshabiSlam = variety.Row == 8658 && effect == BossMoves.OshabiTeleportSlam;
            bool isTeleport = oshabiSlam || variety.Row == 8446 && effect == KosisTeleport.Cast || BossMoves.IsTeleport(catalog, effect);
            int counterattackChance = variety.Row == 4281 && effect == 4746
                ? GolemData.Skill(catalog, effect, level).Stats.GetValueOrDefault(Stat.MeleeCounterattackTriggerOnHitPct)
                : 0;
            int trigger = counterattackChance > 0 ? 1 : DamageTakenThreshold(catalog, effect, effectLevel);
            bool triggerTracksDot = trigger > 0 && GolemData.Skill(catalog, effect, level).Stats
                .GetValueOrDefault(Stat.CastOnDamageTakenAlsoTracksDot) != 0;
            ushort id = (ushort)(0x4000 + kit.Count);
            if (variety.Row == 6688 && effect == SiloEnrageEffect)
            {
                if (player.Layout.Id != SiloReflectionArea) continue;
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
            if (BreachContinuation(variety, effect) || SareshPhase.Continuation(variety, effect)
                || MurgethTree.Skill(variety, effect) && effect == MurgethTree.Trunk
                || ArakaaliLasers.MapActivation(variety, effect) || ReefFloodSkill(variety, effect) || ShrinePietyContinuation(variety, effect) || TerraceMirrors.Continuation(variety, effect) || EstuarySplit.Continuation(variety, effect) || LithomancerGeyser(variety, effect) && effect != GeyserCast
                || variety.Row == 10536 && effect == SareshGroundBeam.Explosion
                || SareshPillars.Handles(variety, effect) && effect != SareshPillars.Start
                || variety.Row == 10536 && effect == SareshCleaveOrbs.Explosion
                || variety.Row == 2832 && effect == WurmSpitImpact
                || variety.Row == 4409 && effect == MonsterDirectedAttacks.MalachaiWaveHit)
            {
                var continuation = AttackFor(player, variety, level, effect, id) with { Effect = effect };
                if (effect == TulShield.Catch)
                {
                    var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(1228);
                    continuation = continuation with { AreaRadius = geometry?.Int("__col6") is > 0 and var radius ? radius : 75 };
                }
                if (effect == WurmSpitImpact)
                {
                    var payload = GolemData.Skill(catalog, effect, level).Stats;
                    var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(924);
                    continuation = continuation with
                    {
                        Damage = continuation.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical,
                            DamageType.Fire, payload.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire))),
                        AreaRadius = geometry?.Int("__col6") ?? 30,
                    };
                    continuation = modifiers is null ? ApplyNativeConversion(continuation) : ScaleAttack(continuation);
                }
                if (ShrinePietyContinuation(variety, effect) && effect == ShrinePietyIceShot)
                    continuation = modifiers is null ? ApplyNativeConversion(continuation) : ScaleAttack(continuation);
                if (effect == MonsterDirectedAttacks.MalachaiWaveHit || LithomancerGeyser(variety, effect) && effect is GeyserBlast or GeyserQuietBlast)
                    continuation = modifiers is null ? ApplyNativeConversion(continuation) : ScaleAttack(continuation);
                kit.Add(new(effect, continuation, 0) { ContinuationOnly = true });
                continue;
            }
            if (TituciusCharge.IsOrbFollowup(variety, effect))
            {
                var native = GolemData.Skill(catalog, effect, level).Stats;
                var orbs = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Spell = true, Projectile = null, AreaHitsAllPlayers = true,
                    AreaRadius = SkillArea.Radius(8, key => native.GetValueOrDefault(key), spell: true),
                };
                kit.Add(new(effect, modifiers is null ? ApplyNativeConversion(orbs) : ScaleAttack(orbs), 0) { ContinuationOnly = true });
                continue;
            }
            if (IvoryPolearmDash.Handles(variety, effect))
            {
                if (effect == IvoryPolearmDash.Cast)
                    kit.Add(new(effect, AttackFor(player, variety, level, effect, id) with
                    {
                        Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d,
                        Spell = true, Range = 54, Damage = DamagePacket.Empty, Projectile = null,
                    }, Math.Max(cooldown, 7)));
                continue;
            }
            if (IvoryFlameWall.Handles(variety, effect))
            {
                if (effect == IvoryFlameWall.Cast)
                    kit.Add(new(effect, AttackFor(player, variety, level, effect, id) with
                    {
                        Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d,
                        Spell = true, Range = 60, Damage = DamagePacket.Empty, Projectile = null,
                        CannotBeStunnedDuringAction = true,
                    }, Math.Max(cooldown, 12)));
                continue;
            }
            if (SulphurGorgonGaze(variety, effect))
            {
                kit.Add(new(effect, AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d,
                    Spell = true, Range = GeneralAdusBasiliskEncounters.StoneGazeRange,
                    Damage = DamagePacket.Empty, Projectile = null,
                }, Math.Max(cooldown, 11.5)));
                continue;
            }
            if (SiloReflectionSkill(variety, effect))
            {
                if (player.Layout.Id == SiloReflectionArea)
                    kit.Add(new(effect, AttackFor(player, variety, level, effect, id) with
                    {
                        Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Spell = true,
                        Range = 85, Damage = DamagePacket.Empty, Projectile = null,
                    }, cooldown));
                continue;
            }
            if (OrmudWaterspoutSkill(variety, effect))
            {
                var spout = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Projectile = null, Spell = true, AreaRadius = SkillArea.Radius(10,
                        stat => ArenaHazards.Stat(player, effect, level, stat), spell: true),
                    Range = 75,
                };
                kit.Add(new(effect, modifiers is null ? spout : ScaleAttack(spout), cooldown));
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
                kit.Add(new(effect, modifiers is null ? ApplyNativeConversion(doom) : ScaleAttack(doom), cooldown));
                continue;
            }
            if (BasilicaStatues.Skill(variety, effect))
            {
                if (player.Layout.Id == BasilicaStatues.Area)
                    kit.Add(new(effect, AttackFor(player, variety, level, effect, id) with
                    {
                        Effect = effect, Damage = DamagePacket.Empty, Projectile = null, Summon = null,
                        Range = 100, Seconds = catalog.CastTimeMs(effect) / 1000d, Spell = true,
                    }, cooldown));
                continue;
            }
            if (MurgethTree.Skill(variety, effect) && effect == MurgethTree.Windup)
            {
                if (player.Layout.Id == MurgethTree.Area)
                    kit.Add(new(effect, AttackFor(player, variety, level, effect, id) with
                    {
                        Effect = effect, Damage = DamagePacket.Empty, Projectile = null,
                        Range = 70, Seconds = catalog.CastTimeMs(effect) / 1000d, Spell = true,
                    }, cooldown));
                continue;
            }
            if (CalderaSupport(variety, effect) || ThornmaulWall(variety, effect))
            {
                var support = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Damage = DamagePacket.Empty,
                    Range = 55, Spell = true,
                };
                kit.Add(new(effect, support, Math.Max(cooldown, 12)));
                continue;
            }
            if (LithomancerGeyser(variety, effect) && effect == GeyserCast)
            {
                var channel = AttackFor(player, variety, level, effect, id) with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d, Damage = DamagePacket.Empty,
                    Range = 46, Spell = true, CannotBeStunnedDuringAction = true,
                };
                kit.Add(new(effect, channel, Math.Max(cooldown, 15)));
                continue;
            }
            if (unique && !clayborneCyclone && !MonsterSkills.IsHostileRaiseZombie(effect) && !KosisDeathZones.Handles(variety, effect)
                && !OmniphobiaMelee.Handles(variety, effect)
                && SkillCatalog.IsEmptyAction(effect) && MonsterCombos.HasCombo(catalog, variety, effect))
            {
                if (MonsterCombos.BuildParentAttack(player, variety, level, effect, id, comboChildIds) is { } combo)
                {
                    double comboCd = Math.Max(cooldown, Math.Max(combo.Seconds + 1.5, 4.0));
                    var scaledCombo = MonsterCombos.ScaleComboAttack(combo, modifiers ?? MonsterModEffects.None,
                        c => modifiers is null ? ApplyNativeConversion(c) : ScaleAttack(c));
                    var (comboMin, comboGroup) = KitSkillConstraints(catalog, effect, level, scaledCombo.Range);
                    kit.Add(new(effect, scaledCombo, comboCd) { MinRange = comboMin, CooldownGroup = comboGroup });
                    continue;
                }
            }
            bool talinBlast = PillarsOfArun.IsTalinBlast(variety, effect);
            bool memoryPhase = DistantMemory.IsPhaseEffect(variety, effect);
            bool memoryQuicksand = DistantMemory.IsQuicksandEffect(variety, effect);
            if ((memoryPhase || memoryQuicksand) && DistantMemory.PhaseFor(player.Layout.Id, variety.Row) is null) continue;
            var built = talinBlast ? PillarsOfArun.BuildBlast(player, variety, level, id)
                : AttackFor(player, variety, level, effect, id);
            if (built is null) continue;
            // A unique's default skill that places a totem or a minion is that summon, not the plain hit its default
            // attack makes of it (Vickas Giantbone's Ethereal Knives totem).
            bool keepsDefault = kit.Count == 0 && defaultAttack is not null && !talinBlast && !memoryPhase && !memoryQuicksand
                && !(unique && built.Summon is not null);
            var attack = (keepsDefault
                ? defaultAttack! with { SkillId = id } : built) with { Effect = effect };
            if (BeidatLeap.Handles(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                var travel = new MonsterSkillUse(MonsterSkillShape.Travel, 0, 0, stats);
                var leap = built with
                {
                    Effect = effect, Use = travel, Damage = DamagePacket.Empty, Projectile = null, Ranged = true,
                    Range = 55, Seconds = catalog.CastTimeMs(effect) / 1000d,
                };
                kit.Add(new(effect, modifiers is null ? leap : ScaleAttack(leap), Math.Max(4, cooldown)));
                foreach (int child in BeidatLeap.Impacts)
                {
                    var impact = BeidatLeap.BuildImpact(player, variety, level, child, (ushort)(0x4000 + kit.Count));
                    kit.Add(new(child, modifiers is null ? impact : ScaleAttack(impact), 0) { ContinuationOnly = true });
                }
                continue;
            }
            if (GhorrAttacks.Handles(variety, effect))
            {
                bool field = effect == GhorrAttacks.Field;
                bool mortarCast = effect == GhorrAttacks.MortarCast;
                var grab = built with
                {
                    Effect = effect, Damage = DamagePacket.Empty, Ranged = true, Projectile = null,
                    Range = field || mortarCast ? 75 : GhorrAttacks.GrabReach,
                    Seconds = field ? GhorrAttacks.FieldSeconds : built.Seconds,
                };
                var mortar = mortarCast ? GhorrAttacks.MortarPayload(player, variety, level, (ushort)(id + 1)) : null;
                if (mortarCast && mortar is null) continue;
                kit.Add(new(effect, modifiers is null ? grab : ScaleAttack(grab), field ? Math.Max(cooldown, 9) : cooldown));
                if (mortar is not null)
                    kit.Add(new(GhorrAttacks.MortarShot, modifiers is null ? mortar : ScaleAttack(mortar), 0)
                        { ContinuationOnly = true });
                continue;
            }
            if (variety.Row == 9377 && effect == MonsterDirectedAttacks.KtashTeeth)
            {
                ushort payloadId = (ushort)(id + 1);
                if (MonsterDirectedAttacks.KtashTeethPayload(player, variety, level, payloadId) is not { } payload)
                    continue;
                var spit = built with
                {
                    Effect = effect, Projectile = null, Ranged = true, Range = payload.Range, Damage = DamagePacket.Empty,
                };
                kit.Add(new(effect, modifiers is null ? spit : ScaleAttack(spit), cooldown));
                kit.Add(new(MonsterDirectedAttacks.KtashTeethShot, modifiers is null ? payload : ScaleAttack(payload), 0)
                    { ContinuationOnly = true });
                continue;
            }
            if (variety.Row == 9377 && MonsterDirectedAttacks.IsKtashVomitMortar(effect))
            {
                if (MonsterDirectedAttacks.KtashVomitMortar(player, variety, level, effect, id) is { } mortar)
                    kit.Add(new(effect, modifiers is null ? ApplyNativeConversion(mortar) : ScaleAttack(mortar), 0)
                        { ContinuationOnly = true });
                continue;
            }
            if (variety.Row == 9377 && effect == MonsterDirectedAttacks.KtashFissureSlam)
            {
                var slam = MonsterDirectedAttacks.KtashSlamAttack(player, level, built with
                {
                    Effect = effect, Projectile = null, Ranged = true, Range = Math.Max(48, built.Range),
                });
                kit.Add(new(effect, modifiers is null ? ApplyNativeConversion(slam) : ScaleAttack(slam), cooldown));
                ushort impactId = (ushort)(0x4000 + kit.Count);
                var impact = AttackFor(player, variety, level, MonsterDirectedAttacks.KtashFissureImpact, impactId) with
                {
                    Effect = MonsterDirectedAttacks.KtashFissureImpact, Projectile = null,
                };
                impact = MonsterDirectedAttacks.KtashSlamAttack(player, level, impact);
                kit.Add(new(MonsterDirectedAttacks.KtashFissureImpact, modifiers is null ? ApplyNativeConversion(impact) : ScaleAttack(impact), 0)
                    { ContinuationOnly = true });
                continue;
            }
            if (variety.Row == 1402 && effect == MonsterSkills.GraviciusFireTrigger
                || variety.Row == 526 && effect == MonsterSkills.BroodLarvaTrigger)
            {
                var geometry = new MonsterSkillUse(MonsterSkillShape.TargetDebuff, 0, 0, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with
                {
                    Use = geometry, Damage = DamagePacket.Empty, Range = 35,
                    Seconds = catalog.CastTimeMs(effect) / 1000d,
                }), Math.Max(cooldown, 7)));
                continue;
            }
            if (IsMapDamageBeam(variety, effect))
            {
                double cast = catalog.CastTimeMs(effect) / 1000d;
                double duration = MapDamageBeamSeconds(catalog, effect, level);
                kit.Add(new(effect, attack with { Damage = DamagePacket.Empty, Spell = true, Ranged = true,
                    Range = Math.Min(variety.AggroRange, MapDamageBeamReach), Seconds = cast + duration,
                    Projectile = null }, Math.Max(cooldown, cast + duration + 4)));
                continue;
            }
            if (variety.Row == 4144 && effect == MineBatRain)
            {
                kit.Add(new(effect, attack with { Damage = DamagePacket.Empty, Ranged = true, Range = 55,
                    Seconds = catalog.CastTimeMs(effect) / 1000d }, Math.Max(cooldown, 14)));
                continue;
            }
            if (TowerPair.EmpowerSkill(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                if (duration <= 0) continue;
                kit.Add(new(effect, attack with
                {
                    Effect = effect, Damage = DamagePacket.Empty, Projectile = null, Spell = true,
                    Seconds = 2, Ranged = true, Range = 85,
                    Use = new(MonsterSkillShape.TargetDebuff, 0, duration, stats),
                }, duration + 2));
                continue;
            }
            if (SentinelCascade.Handles(variety, effect))
            {
                if (SentinelCascade.Build(player, variety, level, effect, id) is { } cascade)
                    kit.Add(new(effect, Scaled(cascade), Math.Max(cooldown, 4.5)) { CooldownGroup = 8476 });
                continue;
            }
            if (SentinelCascade.IsChild(variety, effect)) continue;
            if (GorulisSlide(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                kit.Add(new(effect, Scaled(attack with
                {
                    Effect = effect, Range = 55, Ranged = true, Projectile = null,
                    AreaRadius = AreaRadius(catalog, effect, level) ?? 12,
                    AreaHitsAllPlayers = true,
                    Use = new(MonsterSkillShape.Travel, 0, duration, stats),
                }), Math.Max(cooldown, 9)) { MinRange = 10 });
                continue;
            }
            if (TowerProjectiles(variety, effect))
            {
                bool levitating = effect == 6673;
                string path = "Metadata/Projectiles/" + (levitating ? "ShavronneLevitatingProjectile" : "ShavronneProjectile");
                if (catalog.Projectile(path) is not { } art) continue;
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double radius = SkillArea.Radius(10, key => stats.GetValueOrDefault(key), spell: true);
                var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, true, 2)
                {
                    AreaRadius = radius,
                    LandingArt = "Metadata/Effects/Spells/monsters_effects/act4/shavronne/projectile_explode.ao",
                };
                var (min, max) = Monsters.BaseDamage(variety, level) ?? (8, 12);
                var damage = attack.Damage.IsZero
                    ? DamagePacket.Of(DamageType.Lightning, min * .9, max * .9) : attack.Damage;
                double cast = catalog.CastTimeMs(effect) / 1000d;
                kit.Add(new(effect, Scaled(attack with
                {
                    Damage = damage, Effect = effect, Spell = true, Seconds = cast, Range = 70,
                    Ranged = true, AreaRadius = radius, Projectile = shot,
                    Use = new(MonsterSkillShape.TargetDebuff, 0, cast, stats),
                }), Math.Max(cooldown, cast + 5)) { CooldownGroup = 6715 });
                continue;
            }
            if (TowerLevitation(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double radius = AreaRadius(catalog, effect, level)
                    ?? SkillArea.Radius(18, key => stats.GetValueOrDefault(key), spell: false);
                kit.Add(new(effect, Scaled(attack with
                {
                    Effect = effect, Seconds = catalog.CastTimeMs(effect) / 1000d,
                    AreaRadius = radius, Range = 52, Ranged = true, Projectile = null,
                    AreaHitsAllPlayers = true,
                    Use = new(MonsterSkillShape.TargetDebuff, 0, 0, stats),
                }), Math.Max(cooldown, 11)));
                continue;
            }
            if (TowerWallHook(variety, effect))
            {
                kit.Add(new(effect, Scaled(attack with
                {
                    Effect = effect, Projectile = null, Range = 60, Ranged = true, StationaryAttack = true,
                    Use = new(MonsterSkillShape.TargetDebuff, 0, 0, new Dictionary<uint, int>()),
                }), Math.Max(cooldown, 7)) { MinRange = 14, CooldownGroup = 6367 });
                continue;
            }
            if (variety.Row == TowerPair.Bazur && effect is 6710 or 6712)
            {
                var slam = Shaped(player, variety, level, effect, attack) ?? (attack with
                {
                    AreaRadius = AreaRadius(catalog, effect, level) ?? 14,
                    Range = Math.Max(attack.Range, 28), Ranged = true,
                });
                kit.Add(new(effect, Scaled(slam), Math.Max(cooldown, 6.5)) { CooldownGroup = 6710 });
                continue;
            }
            if (StrandBladeFlurry(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double range = 2 * SkillArea.Radius(22, key => stats.GetValueOrDefault(key), spell: false);
                kit.Add(new(effect, Scaled(attack with
                {
                    Effect = effect, Projectile = null, Range = range, Ranged = true,
                    StationaryAttack = true, AreaHitsAllPlayers = true,
                    Use = new(MonsterSkillShape.TargetDebuff, 0, 0, stats),
                }), Math.Max(cooldown, 7)));
                continue;
            }
            if (CariusEarthquake(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double radius = AreaRadius(catalog, effect, level)
                    ?? SkillArea.Radius(16, stat => stats.GetValueOrDefault(stat), spell: false);
                kit.Add(new(effect, Scaled(attack with
                {
                    Effect = effect, AreaRadius = radius, Range = Math.Max(10, radius * 2),
                    Ranged = true, Projectile = null, AreaHitsAllPlayers = true,
                }), Math.Max(cooldown, 6)));
                continue;
            }
            if (CellsGhostBrutus(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double delay = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                if (delay <= 0) continue;
                double radius = AreaRadius(catalog, effect, level) ?? 16;
                kit.Add(new(effect, Scaled(attack with
                {
                    Effect = effect, Projectile = null, AreaRadius = radius, AreaAtSelf = false,
                    Range = Math.Max(attack.Range, 55), Ranged = true,
                    Strike = new(delay, RottingCoreSoulsEncounter.ShavBrutusPrepArt,
                        RottingCoreSoulsEncounter.ShavBrutusBigArt, 1.3, StrikesTogether: false),
                }), Math.Max(cooldown, 10.5)));
                continue;
            }
            if (JeineiCloneArrows.Handles(variety, effect))
            {
                var cloneArrow = attack with
                {
                    Effect = effect, Ranged = true, Range = Math.Max(attack.Range, 50),
                    Damage = DamagePacket.Empty, Projectile = null, Release = null, ReleaseEffect = null,
                };
                cloneArrow = effect == JeineiCloneArrows.Trap
                    ? cloneArrow with { Trap = cloneArrow }
                    : cloneArrow with { Use = new(MonsterSkillShape.TargetDebuff, 50, 0, new Dictionary<uint, int>()) };
                kit.Add(new(effect, cloneArrow, Math.Max(cooldown, 5)));
                continue;
            }
            if (variety.Row == TituciusCharge.MapVariety && TituciusCharge.IsCharge(effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                var travelUse = new MonsterSkillUse(MonsterSkillShape.Travel, 0, duration, stats);
                kit.Add(new(effect, Scaled(attack with { Use = travelUse, Range = 65, Ranged = true,
                    Seconds = duration, AreaRadius = TituciusCharge.ImpactRadius }), Math.Max(cooldown, 7.5))
                { MinRange = 8, CooldownGroup = TituciusCharge.FirstEffect });
                continue;
            }
            if (OmniphobiaVomit.Handles(variety, effect))
            {
                if (effect == OmniphobiaVomit.Cast)
                {
                    var spray = new MonsterSkillUse(MonsterSkillShape.TargetDebuff, 0, 0, new Dictionary<uint, int>());
                    kit.Add(new(effect, Scaled(attack with { Use = spray, Damage = DamagePacket.Empty, Range = 70,
                        Seconds = catalog.CastTimeMs(effect) / 1000d }), Math.Max(cooldown, 6)));
                }
                else
                {
                    var mortar = Scaled(built with { Effect = effect, Use = null, Range = 70,
                        Projectile = catalog.MonsterProjectile(effect) });
                    int conversion = GolemData.Skill(catalog, effect, level).Stats
                        .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos);
                    kit.Add(new(effect, mortar with { Damage = mortar.Damage.Convert(
                        new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos, conversion)) }, 0)
                    { ContinuationOnly = true });
                }
                continue;
            }
            if (OmniphobiaMelee.Handles(variety, effect))
            {
                var stats = GolemData.Skill(catalog, effect, level).Stats;
                if (OmniphobiaMelee.IsCast(effect))
                {
                    var aim = new MonsterSkillUse(MonsterSkillShape.TargetDebuff, 0, 0, stats);
                    kit.Add(new(effect, Scaled(attack with { Use = aim, Damage = DamagePacket.Empty,
                        Seconds = catalog.CastTimeMs(effect) / 1000d,
                        Range = variety.AttackRange + stats.GetValueOrDefault(Stat.MeleeRangePlus) }), Math.Max(cooldown, 5)));
                }
                else
                {
                    kit.Add(new(effect, Scaled(built with { Effect = effect, Use = null, AreaHitsAllPlayers = true,
                        AlwaysBleedsOnHit = stats.GetValueOrDefault(Stat.GlobalBleedOnHit) != 0 }), 0) { ContinuationOnly = true });
                }
                continue;
            }
            if (KosisLightning.Handles(variety, effect))
            {
                var lightning = new MonsterSkillUse(MonsterSkillShape.TargetDebuff, 0, 0,
                    GolemData.Skill(catalog, effect, level).Stats);
                kit.Add(new(effect, Scaled(attack with { Use = lightning, Damage = DamagePacket.Empty, Range = 110,
                    Seconds = Math.Max(2.6, attack.Seconds) }), Math.Max(cooldown, 7)));
                continue;
            }
            if (variety.Row == 8446 && effect is 11053 or 11054) continue;
            if (KosisTeleport.Handles(variety, effect))
            {
                if (effect == KosisTeleport.Cast)
                {
                    var stats = GolemData.Skill(catalog, effect, level).Stats;
                    var travel = new MonsterSkillUse(MonsterSkillShape.Travel, 0, 0, stats);
                    kit.Add(new(effect, Scaled(attack with { Use = travel, Damage = DamagePacket.Empty,
                        Seconds = catalog.CastTimeMs(effect) / 1000d, Range = MonsterSkills.TravelReach,
                        CannotBeStunnedDuringAction = true }), cooldown > 0 ? cooldown : BossMoves.TeleportCooldown)
                    { IsTeleport = true });
                }
                else
                {
                    int toChaos = GolemData.Skill(catalog, effect, level).Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos);
                    var scaledImpact = Scaled(built with { Effect = effect, Use = null, AreaHitsAllPlayers = true });
                    kit.Add(new(effect, scaledImpact with { Damage = scaledImpact.Damage.Convert(
                        new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos, toChaos)) }, 0)
                    { ContinuationOnly = true });
                }
                continue;
            }
            if (KosisSwords.For(variety, effect) is { } sword && catalog.Projectile(sword.Projectile) is { } missile)
            {
                var shot = ArtShot(catalog, effect, level) ?? new SkillCatalog.MonsterProjectileInfo(
                    missile.Id, missile.Speed, false, catalog.ProjectileContactCells(missile.Id) ?? 3);
                kit.Add(new(effect, Scaled(attack with { Projectile = shot with { Count = 1 },
                    Use = null, Range = 65 }), Math.Max(cooldown, 6)));
                continue;
            }
            if (KosisDeathZones.Handles(variety, effect))
            {
                double duration = KosisDeathZones.CastSeconds(player, effect, level);
                var deathZoneUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, duration, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Range = 65, Seconds = duration, Use = deathZoneUse,
                    Damage = DamagePacket.Empty, CannotBeStunnedDuringAction = effect != KosisDeathZones.Detonate }),
                    cooldown > 0 ? cooldown : 8));
                continue;
            }
            if (variety.Row == 10536 && effect == SareshCleaveOrbs.Cast)
            {
                var orbUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Range = 35, Seconds = 1.3, Use = orbUse }),
                    cooldown > 0 ? cooldown : 7));
                continue;
            }
            if (variety.Row == 10536 && effect == SareshPillars.Start)
            {
                var pillarUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Range = 65, Seconds = 1.4, Use = pillarUse }),
                    cooldown > 0 ? cooldown : 13));
                continue;
            }
            if (SareshGroundBeam.Handles(variety, effect))
            {
                var groundUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Range = 65, Seconds = effect == SareshGroundBeam.Cast ? 2 : 1,
                    Use = groundUse }), cooldown > 0 ? cooldown : 5));
                continue;
            }
            if (variety.Row == 10482 && effect == EshEnergyEruption.Start)
            {
                var phaseUse = new MonsterSkillUse(MonsterSkillShape.Self, 85, EshEnergyEruption.Duration,
                    new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Range = 85, Seconds = EshEnergyEruption.Duration,
                    Use = phaseUse, CannotBeStunnedDuringAction = true }), cooldown > 0 ? cooldown : 16));
                continue;
            }
            if (variety.Row == 10482 && effect == EshSpiderMines.Dash)
            {
                var phaseUse = new MonsterSkillUse(MonsterSkillShape.Travel, 55, EshSpiderMines.ActionSeconds,
                    new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Range = 55, Seconds = EshSpiderMines.ActionSeconds, Use = phaseUse }),
                    cooldown > 0 ? cooldown : 10));
                continue;
            }
            if (variety.Row == 10485 && effect == TulIceShower.Start)
            {
                var ice = TulIceShower.Plan.Read();
                var phaseUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, ice.Duration, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with { Use = phaseUse, Range = ice.Spread, Seconds = ice.Duration,
                    CannotBeStunnedDuringAction = true }), cooldown > 0 ? cooldown : 14));
                continue;
            }
            if (variety.Row == 10485 && effect == TulShield.Throw && ArtShot(catalog, effect, level) is { } shield)
            {
                attack = attack with
                {
                    Projectile = shield with { Variation = 0, Count = 1 },
                    ReleaseEffect = effect,
                    Release = MonsterReleaseFor(player, variety, effect, level, shield),
                    Ranged = true,
                };
                var (shieldMinRange, shieldGroup) = KitSkillConstraints(catalog, effect, level, attack.Range);
                kit.Add(new(effect, Scaled(attack), cooldown) { MinRange = shieldMinRange, CooldownGroup = shieldGroup });
                continue;
            }
            if (talinBlast)
            {
                var (blastMinRange, blastGroup) = KitSkillConstraints(catalog, effect, level, attack.Range);
                kit.Add(new(effect, Scaled(attack), cooldown) { MinRange = blastMinRange, CooldownGroup = blastGroup });
                continue;
            }
            if (memoryPhase)
            {
                var phaseAttack = DistantMemory.PhaseAttack(player, variety, attack, effect);
                var (phaseMinRange, phaseGroup) = KitSkillConstraints(catalog, effect, level, phaseAttack.Range);
                kit.Add(new(effect, phaseAttack, Math.Max(cooldown, 8)) { MinRange = phaseMinRange, CooldownGroup = phaseGroup });
                continue;
            }
            if (memoryQuicksand)
            {
                var sand = DistantMemory.QuicksandAttack(player, variety, level, attack, effect);
                var (sandMinRange, sandGroup) = KitSkillConstraints(catalog, effect, level, sand.Range);
                kit.Add(new(effect, Scaled(sand), cooldown) { MinRange = sandMinRange, CooldownGroup = sandGroup });
                continue;
            }
            if (clayborneCyclone)
            {
                if (effect == ClayborneCyclone.Begin)
                {
                    var cycloneUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>());
                    kit.Add(new(effect, Scaled(attack with { Use = cycloneUse, Range = Math.Min(40, variety.AggroRange) }),
                        cooldown > 0 ? cooldown : 5));
                }
                else
                    kit.Add(new(effect, Scaled(attack with
                    {
                        AreaAtSelf = true, AreaHitsAllPlayers = true,
                        AreaRadius = AreaRadius(catalog, effect, level) ?? 16,
                    }), 0) { ContinuationOnly = true });
                continue;
            }
            if (MonsterSkills.IsDaressoDodge(variety, effect))
            {
                var dodgeUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with
                {
                    Use = dodgeUse,
                    Seconds = Math.Max(.35, catalog.CastTimeMs(effect) / 1000d),
                    Range = Math.Min(40, variety.AggroRange),
                    Damage = DamagePacket.Empty,
                }), cooldown > 0 ? cooldown : 5));
                continue;
            }
            if (ClayborneCyclone.IsIceSpin(variety, effect))
            {
                var iceSpinUse = new MonsterSkillUse(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>());
                kit.Add(new(effect, Scaled(attack with
                {
                    Use = iceSpinUse,
                    Range = Math.Min(40, variety.AggroRange),
                    AreaAtSelf = true,
                    AreaHitsAllPlayers = true,
                    AreaRadius = AreaRadius(catalog, effect, level) ?? 12,
                }), cooldown > 0 ? cooldown : 5));
                continue;
            }
            bool trialmasterTether = TrialmasterTether.Handles(variety, effect);
            bool syntheteMark = SyntheteMark.Handles(variety, effect);
            if (syntheteMark && player.Layout.Id != SyntheteMark.Area) continue;
            var resolvedUse = MonsterSkills.IsActonTwinRevive(variety, effect)
                ? new MonsterSkillUse(MonsterSkillShape.Corpse, 0, 0, new Dictionary<uint, int>(), OnCorpse: true)
                : oshabiSlam ? new MonsterSkillUse(MonsterSkillShape.Travel, 0, 0, new Dictionary<uint, int>())
                : trialmasterTether ? TrialmasterTether.Use(catalog, level)
                : syntheteMark ? SyntheteMark.Use(catalog, level)
                : IsDarkSeawitchMine(variety, effect) ? DarkSeawitchMineUse(catalog, level)
                : unique ? MonsterSkills.UseOf(catalog, effect, level) : null;
            if (resolvedUse is null && unique && keepUnshaped && catalog.HasType(effect, "Mark"))
            {
                var markStats = GolemData.Skill(catalog, effect, level).Stats;
                resolvedUse = new MonsterSkillUse(MonsterSkillShape.Curse, 0, 10.0, markStats);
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
                if (variety.Row == 1092 && effect == MonsterSkills.PoporoLightningPulse)
                    attack = attack with { Seconds = catalog.CastTimeMs(effect) / 1000d, Damage = DamagePacket.Empty };
                if (variety.Row == 2606 && effect == MonsterSkills.HybridWidowWeb
                    || variety.Row == 4907 && effect == MonsterSkills.LyciusWolfCast)
                    attack = attack with { Seconds = catalog.CastTimeMs(effect) / 1000d, Damage = DamagePacket.Empty };
                if (oshabiSlam)
                {
                    var impact = AttackFor(player, variety, level, BossMoves.OshabiTeleportImpact, id);
                    var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(518);
                    attack = attack with
                    {
                        Seconds = Math.Max(.25, catalog.CastTimeMs(effect) / 1000d),
                        Damage = impact.Damage,
                        AreaRadius = geometry?.Int("__col6") is > 0 and var radius ? radius : 24,
                        AreaHitsAllPlayers = true,
                        CannotBeStunnedDuringAction = true,
                    };
                }
                cooldown = variety.Row == 2606 && effect == MonsterSkills.HybridWidowWeb ? Math.Max(cooldown, 9)
                    : trialmasterTether && cooldown > 0 ? cooldown
                    : isTeleport ? (cooldown > 0 ? cooldown : BossMoves.TeleportCooldown)
                    : SkillCatalog.ActionTypeId(effect) == "Cyclone" ? Math.Max(cooldown, 5.0)
                    : BossMoves.IsMove(catalog, effect) ? (cooldown > 0 ? Math.Max(cooldown, 3) : BossMoves.MoveCooldown)
                    : use.Shape == MonsterSkillShape.Travel ? Math.Max(cooldown, 3)
                    : use.Shape == MonsterSkillShape.Corpse ? Math.Max(cooldown, 2) : Math.Max(cooldown, use.Seconds + 2);
                var (useMin, useGroup) = KitSkillConstraints(catalog, effect, level, reach);
                kit.Add(new(effect, Scaled(attack), cooldown)
                {
                    TriggerThreshold = trigger, TriggerTracksDot = triggerTracksDot, IsTeleport = isTeleport, IsBarrage = isBarrage,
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
            if (unique)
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
            if (!Acts(attack) && !kept) continue;
            // A storm (Fire Fury's Firestorm) is not cast again while its last one still falls: its falls already run
            // the skill's whole duration, and back-to-back casts stacked three storms on the player at once.
            if (attack.Storm is { DurationMs: > 0 } storm) cooldown = Math.Max(cooldown, storm.DurationMs / 1000d);
            var scaled = Scaled(attack);
            var (minRange, cdGroup) = KitSkillConstraints(catalog, effect, level, scaled.Range);
            if (scaled.Summon is not null && cooldown <= 0)
                cooldown = 3.0;
            else if (SkillCatalog.ActionTypeId(effect) == "ChargedBlast" && cooldown <= 0)
                cooldown = 3.0;
            kit.Add(new(effect, scaled, Math.Max(0, cooldown))
            {
                TriggerThreshold = trigger, TriggerTracksDot = triggerTracksDot, CounterattackChance = counterattackChance,
                IsTeleport = isTeleport, IsBarrage = isBarrage, MinRange = minRange, CooldownGroup = cdGroup,
            });

            MonsterAttack Scaled(MonsterAttack action)
            {
                // Spawn's default attack already carries the map, rarity and species modifiers. Every other kit
                // entry is built from native skill data and needs the same scaling before its actor record is sent.
                if (keepsDefault) return action;
                if (modifiers is null) return ApplyNativeConversion(action);
                return ScaleAttack(action);
            }
            MonsterAttack ScaleAttack(MonsterAttack action, bool placed = false) => action with
            {
                Damage = modifiers!.Hit(action.Damage.Scale(mapDamage), level, action.SkillPhysicalToCold),
                Seconds = modifiers.AttackSeconds(action.Seconds, action.Spell),
                AreaRadius = action.AreaRadius * (action.Strike is not null || placed ? modifiers.AreaScaleFactor : 1),
                Range = action.AreaAtSelf && action.AreaRadius > 0 ? action.Range * modifiers.AreaScaleFactor : action.Range,
                Projectile = action.Projectile is { } shot ? shot with
                {
                    Count = Math.Max(1, shot.Count + modifiers.AdditionalProjectiles),
                    SpreadRadians = shot.Count + modifiers.AdditionalProjectiles > 1 && shot.SpreadRadians == 0 ? .45 : shot.SpreadRadians,
                    AreaRadius = shot.AreaRadius * modifiers.AreaScaleFactor,
                } : null,
                Trap = action.Trap is { } trap ? ScaleAttack(trap, placed: true) : null,
            };
        }
        return kit;
    }

    static bool CariusEarthquake(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 5193 && effect == 6778;

    static bool CellsGhostBrutus(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 6171 && effect == 8514;

    static bool BreachContinuation(MonsterCatalog.Variety variety, int effect) => variety.Row switch
    {
        10485 => effect is 8366 or 8368 or 8369 or 12795 or TulShield.Catch or TulIceShower.Geometry or TulIceShower.Impact,
        10482 => effect is 8363 or 8364 or 8370 or 8371 or EshSpiderMines.Place or EshSpiderMines.Boom
            or EshSpiderMines.Hit or EshEnergyEruption.Geometry or EshEnergyEruption.Impact,
        _ => false,
    };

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

    static MonsterAttack ApplyNativeConversion(MonsterAttack action) =>
        action.SkillPhysicalToCold == 0 ? action : action with
        {
            Damage = action.Damage.Convert(new DamageConversion()
                .AddSkill(DamageType.Physical, DamageType.Cold, action.SkillPhysicalToCold)).Round(),
        };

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
        || a.ComboSteps is { Count: > 0 };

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
        var names = stats.Where(p => p.Value != 0).Select(p => Stats.Name(p.Key)).OfType<string>().ToList();
        var kind = ActionClasses.OfEffect(effect);
        if (effect == SpectralSawblade && catalog.Projectile("Metadata/Projectiles/SpectralSawbladeProjectile") is { } saw)
            return attack with
            {
                Projectile = new(saw.Id, saw.Speed, false, 2), Use = null, Ranged = true,
                Range = Math.Max(attack.Range, 55),
            };
        if (variety.Row == 5312 && effect == 6655 && catalog.Projectile("Metadata/Projectiles/MatriarchFireMortar1") is { } fireMortar)
        {
            int radius = ClientTables.TableOrEmpty("Projectiles").First("Id", fireMortar.Id)?.IntOrNull("CollisionRadius") ?? 1;
            var mortar = new SkillCatalog.MonsterProjectileInfo(fireMortar.Id, fireMortar.Speed, true, radius)
            {
                AnimationKey = "SpellProjectile",
                AreaRadius = SkillArea.Radius(12, Get, spell: true),
            };
            return attack with { Projectile = mortar, Ranged = true, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, mortar) };
        }
        string? effectId = catalog.EffectId(effect);
        var groundSpec = ActionGround(effectId, kind);
        if (variety.Row == 6087 && effect == BoneHuskConeMortar && catalog.Projectile("Metadata/Projectiles/BoneMortar") is { } bone)
        {
            var mortar = new SkillCatalog.MonsterProjectileInfo(bone.Id, bone.Speed, true, 2)
            {
                AnimationKey = "SpellProjectile",
                Count = 1 + Get(Stat.NumberOfAdditionalProjectiles),
                MinimumRange = Get(Stat.ProjectileMinimumRange),
                SpreadRadius = Get(Stat.ProjectileSpreadRadius),
                AreaRadius = SkillArea.Radius(12, Get, spell: true),
                LandingArt = "Metadata/Effects/Spells/monsters_effects/breach/bone/bone_mortar/bonemortar_impact.ao",
            };
            return attack with { Ranged = true, Projectile = mortar, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, mortar) };
        }
        if (variety.Row == 4692 && effect == GladiatorIceCrash)
            return attack with { StationaryAttack = true, Range = Math.Max(attack.Range, 18) };
        if (variety.Row == 520 && effect == MonsterDirectedAttacks.AmarissaLance)
            return attack with { Ranged = true, Range = ActionClasses.SpellActionDistance(effect, Get) };
        if (variety.Row == 518 && effect == MonsterDirectedAttacks.AmbrosiaIncinerate)
            return attack with { Ranged = true, Range = 25 };
        if (variety.Row == 4281 && effect == 4746)
        {
            double radius = AreaRadius(catalog, effect, level) ?? 16;
            return attack with { Range = radius, AreaRadius = radius, AreaAtSelf = true, AreaHitsAllPlayers = true };
        }
        if (variety.Row == 4409 && effect == MonsterDirectedAttacks.MalachaiWave
            && ClientTables.TableOrNull("GeometryAttack")?.Row(405) is { } wave)
            return attack with { Ranged = true, Range = wave.Int("__col6") };
        if (catalog.EffectId(effect) == "MonsterShockNova")
        {
            int radius = SkillArea.Radius(26, Get, spell: true);
            return attack with
            {
                AreaAtSelf = true,
                AreaHitsAllPlayers = true,
                AreaRadius = radius,
                Range = radius,
                ShockNovaRing = (SkillArea.Radius(13, Get, spell: true), SkillArea.Radius(20, Get, spell: true),
                    Math.Max(0, 1 + Get(Stat.NewshocknovaFirstRingDamagePlusPctFinal) / 100d)),
            };
        }
        // The Sentry's Blast Rain uses the action radius and delayed ground impacts, not a direct weapon contact.
        if (effect == Game.KraitynSentryBlastRain && kind?.BaseRadius is int blastRainRadius && blastRainRadius > 0)
            return attack with
            {
                Ranged = true,
                AreaRadius = SkillArea.Radius(blastRainRadius + Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false),
                AreaAtSelf = false,
                Projectile = null,
            };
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
                Seconds = variety.Row == 9377 ? attack.Seconds * MonsterDirectedAttacks.KtashSiphonClipSeconds / 2.5 : attack.Seconds,
                Release = new("blood_siphon_01", .59104 / (variety.Row == 9377
                    ? MonsterDirectedAttacks.KtashSiphonClipSeconds : 2.5), null, false),
                Debuffs = [new(drain, debuff, drainDuration / 1000d)],
            };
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
        if (MonsterBallLightningArt(effect) is { } ballArt && catalog.Projectile(ballArt) is { } ball)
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
        if (effect == HailrakeGlacialCascade)
            return attack with
            {
                AreaRadius = SkillArea.Radius(SkillArea.BaseRadius("GlacialCascade", Get), Get, spell: true),
                AreaHitsAllPlayers = true,
            };
        if (effect == BoarBanditReaveEffect)
        {
            int radius = SkillArea.Radius(22, Get, spell: false);
            return attack with { AreaRadius = radius, StationaryAttack = true };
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
        if ((effect == AurelioFrostbolt || IsPurunaBolt(effect)) && catalog.Projectile("Metadata/Projectiles/FrostBolt") is { } frostbolt)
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
        if (effect == AurelioVortex)
        {
            int Radius(uint stat) => SkillArea.Radius(Get(stat),
                key => Get(key) + (key == SkillArea.BaseIncreased ? Get(Stat.FrostBoltNovaRadiusPlusPct) : 0), spell: true);
            double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), _ => 0,
                key => Get(key) + (key == Stat.SkillEffectDurationPlusPct ? Get(Stat.FrostBoltNovaDurationPlusPct) : 0));
            int radius = Radius(Stat.ActiveSkillBaseAreaOfEffectRadius);
            var ground = new MonsterGroundSpec("Maelstorm", Get(Stat.GroundMaelstromArtVariation), new Dictionary<uint, int>
            {
                [Stat.BaseColdDamageTakenPerMinute] = Get(Stat.BaseColdDamageToDealPerMinute),
                [Stat.ActionSpeedMinusPctFromChill] = 10,
            }, Radius(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), duration);
            return attack with { AreaRadius = radius, AreaAtSelf = true, Ground = ground };
        }
        if (effect == ExilePerforate)
            return attack with { AreaRadius = PerforateBloodBaseRadius };
        if (IsMonsterFlamethrower(effect) && catalog.Projectile("Metadata/Projectiles/Flamethrower1") is { } firstFlame)
        {
            var flame = new SkillCatalog.MonsterProjectileInfo(firstFlame.Id, firstFlame.Speed, false, 1);
            return attack with
            {
                Projectile = flame, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, flame),
                Seconds = catalog.CastTimeMs(effect) / 1000d
                    * (effect == TempleScholarIncinerate ? TempleIncinerateStageCount : 1),
                Range = variety.AttackRange,
            };
        }
        if (effect == AntalieVaalBurningArrow && catalog.Projectile("Metadata/Projectiles/VaalBurningArrow") is { } arrow)
        {
            var burningArrow = new SkillCatalog.MonsterProjectileInfo(arrow.Id, arrow.Speed, false,
                catalog.ProjectileContactCells(arrow.Id) ?? 1);
            var fireDamage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire,
                Get(Stat.SkillPhysicalDamagePctToConvertToFire)));
            return attack with { Ranged = true, Damage = fireDamage, Projectile = burningArrow, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, burningArrow) };
        }
        if (effect == AntalieIceShot && catalog.Projectile("Metadata/Projectiles/IceArrow") is { } iceArrow)
        {
            var iceShot = new SkillCatalog.MonsterProjectileInfo(iceArrow.Id, iceArrow.Speed, false,
                catalog.ProjectileContactCells(iceArrow.Id) ?? 1)
            {
                Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles),
                SpreadRadians = Math.PI / 6,
            };
            return attack with { Ranged = true, Projectile = iceShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, iceShot) };
        }
        if (effect == BossMoves.GreustSpearBarrageEffect && ArtShot(catalog, effect, level) is { } spear)
            return attack with
            {
                Ranged = true,
                Range = Math.Max(45, attack.Range),
                Projectile = spear with { Count = 1, SpreadRadians = 0 },
                ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, spear),
            };
        if (variety.Row == 2832 && effect == WurmSpitLaunch && ArtShot(catalog, effect, level) is { } spit)
            return attack with
            {
                Damage = DamagePacket.Empty, Ranged = true, Range = Math.Max(40, attack.Range),
                Projectile = spit, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, spit),
            };
        if (effect == 4440 && catalog.MonsterProjectile(effect) is { } web)
        {
            double webRadius = SkillArea.Radius(10, Get, spell: true);
            double webSeconds = Get(Stat.BaseSkillEffectDuration) / 1000d;
            var webStats = new Dictionary<uint, int>
            {
                [Stat.BaseMovementVelocityPlusPct] = Get(Stat.BaseMovementVelocityPlusPct)
            };
            return attack with
            {
                Ranged = true, Projectile = web, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, web),
                Ground = new("WeaverWeb", 0, webStats, webRadius, webSeconds)
            };
        }
        if (effect == 5215 && catalog.MonsterProjectile(effect) is { } causticMortar)
        {
            var causticVolley = causticMortar with { SpreadRadians = Math.PI / 6 };
            var groundAction = new ActionClasses.ActionClass("MortarWithGroundEffects")
                { Ground = new("CausticCloud", Stat.GroundCausticArtVariation, ActionClasses.GroundAt.ProjectileEnd) };
            int GroundStat(uint key) => key == Stat.BaseChaosDamageTakenPerMinute
                ? Get(Stat.BaseProjectileGroundCausticCloudDamagePerMinute) : Get(key);
            return attack with { Ranged = true, Projectile = causticVolley,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, causticVolley),
                Ground = SkillGround(groundAction, groundAction.Ground, ActionClasses.GroundAt.ProjectileEnd, GroundStat, names, null, spell: true) };
        }
        if (SkillCatalog.ActionTypeId(effect) == "QuakeSlam"
            && Get(Stat.BaseSkillEffectDuration) is > 0 and var quakeMs
            && Get(Stat.QuakeSlamFullyChargedExplosionDamagePlusPctFinal) is int aftershock and not 0)
        {
            double quakeRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(16, Get, spell: false);
            return attack with
            {
                AreaRadius = quakeRadius,
                AreaAtSelf = true,
                StationaryAttack = true,
                Range = quakeRadius,
                Aftershock = new(quakeMs / 1000d, "Metadata/Effects/Spells/quake_slam/marker_animations.ao",
                    "Metadata/Effects/Spells/quake_slam/quakeslam_second.ao", .5, StrikesTogether: false),
                AftershockDamageFactor = Math.Max(0, 1 + aftershock / 100d),
            };
        }
        bool nativeTrap = Get(Stat.IsTrap) != 0 || Get(Stat.BaseSkillIsTrapped) != 0;
        bool trapped = nativeTrap || catalog.HasType(effect, "Trapped");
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
        if (setOff && variety.Row == 4688 && effect == FelixCausticTrap
            && catalog.Projectile("Metadata/Projectiles/CausticArrow") is { } causticArrow)
        {
            var ground = SkillGround(kind, groundSpec, ActionClasses.GroundAt.ProjectileEnd, Get, names, null, spell: false);
            return attack with
            {
                Projectile = new(causticArrow.Id, causticArrow.Speed, false, catalog.ProjectileContactCells(causticArrow.Id) ?? 1),
                ReleaseEffect = effect,
                Ground = ground,
                Damage = attack.Damage.Convert(new DamageConversion().AddGain(DamageType.Physical, DamageType.Chaos,
                    Get(Stat.PhysicalDamagePctToAddAsChaos))),
            };
        }
        var nativeDebuffs = NativeHitDebuffs(catalog, effect, Get);
        attack = attack with
        {
            Debuffs = nativeDebuffs.Count > 0 ? nativeDebuffs : SkillDebuffs(catalog, effect, kind, Get, names),
            AlwaysBleedsOnHit = attack.AlwaysBleedsOnHit || Get(Stat.GlobalBleedOnHit) != 0,
        };

        string? namedProjectile = effectId switch
        {
            "HydraForkArrow" => "Metadata/Projectiles/HydraSnipeArrow",
            "BloodwingThrownShieldProjectileMap" => "Metadata/Projectiles/BloodwingShieldThrow",
            "ChattersThrowShieldProjectile" => "Metadata/Projectiles/ChattersShieldThrow",
            _ => null,
        };
        if (namedProjectile is not null && catalog.Projectile(namedProjectile) is { } named)
        {
            var shotInfo = new SkillCatalog.MonsterProjectileInfo(named.Id, named.Speed, false, 2);
            return attack with { Ranged = true, Range = Math.Max(attack.Range, 45), Projectile = shotInfo,
                ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, shotInfo) };
        }
        if (variety.Id == "Metadata/Monsters/BlacksmithGolem/BlacksmithGolemMap"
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
        if (effectId is ("OfferingOfJudgement" or "OfferingOfJudgementChaos")
            && groundSpec is not null
            && catalog.Projectile("Metadata/Projectiles/OfferingOfJudgementProjectile"
                + (effectId == "OfferingOfJudgement" ? "Fire" : "Chaos")) is { } offering)
        {
            var offeringShot = new SkillCatalog.MonsterProjectileInfo(offering.Id, offering.Speed, true, 2);
            return attack with { Ranged = true, Projectile = offeringShot, ReleaseEffect = effect,
                Release = MonsterReleaseFor(player, variety, effect, level, offeringShot),
                Ground = SkillGround(kind, groundSpec, ActionClasses.GroundAt.ProjectileEnd, Get, names, null, true) };
        }
        if (MonsterDirectedAttacks.Handles(effect))
            return attack with { Projectile = null, Stationary = true,
                Range = effect == MonsterDirectedAttacks.BeastCleave ? 15
                    : effect == MonsterDirectedAttacks.BroodWaterWave ? ActionClasses.SpellActionDistance(effect, Get)
                    : attack.Range };
        if (attack.Storm is { CascadeCount: > 0 })
            return attack with { Projectile = null, Stationary = true };
        if (IsDelayedBlast(effectId))
        {
            const string marker = "Metadata/Effects/Spells/monsters_effects/act3/citystalker_richmens/delayblast.ao";
            return attack with
            {
                AreaRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(14, Get, spell: true),
                Strike = new(1.0, marker, null, 0, false),
                Projectile = null,
            };
        }
        if (effectId == "SandstormChaosElementalMapBoss")
        {
            int duration = Get(Stat.BaseSkillEffectDuration);
            int damage = Get(Stat.BaseChaosDamageToDealPerMinute);
            if (duration <= 0 || damage <= 0) return null;
            double sandstormRadius = SkillArea.Radius(SkillArea.BaseRadius(effectId, Get), Get, spell: true);
            return attack with
            {
                AreaRadius = sandstormRadius,
                Damage = DamagePacket.Empty,
                Projectile = null,
                Ground = new("ChaosSandstorm", 0,
                    new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = damage }, sandstormRadius, duration / 1000d),
            };
        }
        if (effect == MinotaurSlamEffect)
        {
            double radius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(23, Get, spell: false);
            return attack with { AreaRadius = radius, AreaHitsAllPlayers = true, Projectile = null, Stationary = true };
        }
        if (effectId == "PhoenixFirebomb" || effectId == "ExileDarkPact" && Get(Stat.SkeletalChainsNoMinionsTargetsSelf) != 0)
        {
            int fallback = 14 + (effectId == "ExileDarkPact" ? Get(Stat.SkeletalChainsNoMinionsRadiusPlus) : 0);
            double selfRadius = AreaRadius(catalog, effect, level) ?? SkillArea.Radius(fallback, Get, spell: true);
            return attack with
            {
                AreaAtSelf = true, AreaHitsAllPlayers = true, AreaRadius = selfRadius, Range = selfRadius, Projectile = null,
            };
        }
        string? actionType = SkillCatalog.ActionTypeId(effect);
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
            // Ranged weapon attacks (MonsterSplitArrow, MonsterBurningArrow, MonsterCausticArrowAtAnimationSpeed)
            // whose art table carries no projectile row still fire as instant ranged weapon attacks (matching default attack).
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
            bool selfArea = setOff || catalog.HasType(effect, "Nova")
                || groundSpec?.Type == "Tar" && effectId != "ParasiticSquidGroundEffectTar"
                || SkillCatalog.ActionTypeId(effect) is "RighteousFire" or "InvisibleFire";
            attack = attack with
            {
                AreaRadius = reach,
                AreaAtSelf = selfArea,
                Range = selfArea && !setOff ? reach : attack.Range,
                Damage = effectId == "ScourgeFleshBossCastGroundEffect" ? DamagePacket.Empty : attack.Damage,
                Ground = ground,
            };
            if (catalog.SameActionEffects(effect).Any(e => catalog.EffectId(e) == "StormCall"))
                return Game.StormCallStrikeOf(catalog, effect, level) is { } strike ? attack with { Strike = strike } : null;
            return attack;
        }
        // A trap's skill with neither a projectile nor an area hits whoever set it off (MonsterTraps: Bear Trap).
        if (setOff) return attack with { AreaAtSelf = true };
        return catalog.HasType(effect, "Chains") || !attack.Ranged || (body && !attack.Damage.IsZero) ? attack : null;
    }

    internal static bool IsDelayedBlast(string? effectId) => effectId is "DelayedBlastSpectre" or "BellyTotemDelayedBlast";

    /// <summary>The ground a skill's class leaves where <paramref name="at"/> says (ActionClasses.GroundSpec), its kind's
    /// buff holding the skill's stats (ActionClasses.BuffStats) for the class's duration stat: as wide as
    /// <paramref name="radius"/> (its area's), else its class's radius stat, else the kind's art as drawn (GroundEffects
    /// __col4), scaled by the skill's area modifiers. Null for a class that leaves none there.</summary>
    internal static ActionClasses.GroundSpec? ActionGround(string? effectId, ActionClasses.ActionClass? kind) => effectId switch
    {
        "AtlasFrostboltVortex" => new("Maelstorm", Stat.GroundMaelstromArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "ChimeralFlameBreath" => new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "ChromeArcticBreath" => new("Ice", Stat.GroundIceArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "ScourgeFleshBossCastGroundEffect" => new("Blood", Stat.GroundBloodArtVariation, ActionClasses.GroundAt.Landing),
        "CastGroundEffectGoldenTar" => new("Tar", Stat.GroundTarArtVariation, ActionClasses.GroundAt.Landing),
        "ParasiticSquidGroundEffectTar" => new("Tar", Stat.GroundTarArtVariation, ActionClasses.GroundAt.Landing),
        // The slavers' net: no hit damage, each of its three shots leaves slowing tar where it ends (its stats:
        // ground_tar_art_variation, base_movement_velocity_+% -80, base_skill_effect_duration 2000).
        "SlaveCatcherNetThrow" => new("Tar", Stat.GroundTarArtVariation, ActionClasses.GroundAt.ProjectileEnd),
        "FireElementalMeteor" => new("Fire", Stat.GroundFireArtVariation, ActionClasses.GroundAt.Landing),
        "OfferingOfJudgement" => new("FireOfferingOfJudgement", null, ActionClasses.GroundAt.ProjectileEnd),
        "OfferingOfJudgementChaos" => new("ChaosOfferingOfJudgement", null, ActionClasses.GroundAt.ProjectileEnd),
        "CGEThaumaturgistDesecratedGround" => new("CausticCloud", Stat.GroundCausticArtVariation, ActionClasses.GroundAt.Landing),
        _ => kind?.Ground,
    };

    static MonsterGroundSpec? SkillGround(ActionClasses.ActionClass? kind, ActionClasses.GroundSpec? spec,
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
        if (Shaped(player, body, level, effect, attack, body: true) is not { } shaped) return null;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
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

    /// <summary>A skill's projectile as the client resolves its art (SkillCatalog.SkillArtProjectile), else the row its
    /// action class creates for the player's skill on the same ActiveSkills row (SkillCatalog.SharedProjectile), with the count its
    /// stats give one release (number_of_projectiles_override, else base_number_of_projectiles plus
    /// number_of_additional_projectiles); null when the art names none.</summary>
    public static SkillCatalog.MonsterProjectileInfo? ArtShot(SkillCatalog catalog, int effect, byte level)
    {
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = Get(Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount ? fixedCount
            : Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles)
                + Get(Stat.NumberOfAdditionalArrows);
        // A nova (projectiles_nova: Lightning Trap's) fires its projectiles around the full turn.
        bool nova = Stat.ProjectilesNova is var novaKey && stats.GetValueOrDefault(novaKey) != 0;
        if (ClassProjectile(catalog, effect, Get) is { } cls)
            return new(cls.Id, cls.Speed, false, cls.CollisionRadius) { Count = Math.Max(1, count), SpreadRadians = nova ? Math.Tau : Math.PI / 6 };
        if (catalog.VariationProjectileInfo(effect) is { } variation)
            return variation with { Count = Math.Max(1, count), SpreadRadians = nova ? Math.Tau : (variation.SpreadRadians > 0 ? variation.SpreadRadians : Math.PI / 6) };
        if ((catalog.SkillArtProjectile(effect) ?? catalog.SharedProjectile(effect)) is not { } art)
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
        // skill_art_variation is the effect's own column (SkillCatalog.ArtVariation), not one of its stats.
        int Art(uint key) => key == Stat.SkillArtVariation && get(key) == 0 ? catalog.ArtVariation(effect) : get(key);
        if (ActionClasses.OfEffect(effect)?.Projectile is not { } pick || catalog.Projectile(pick(Art)) is not { } row) return null;
        int radius = ClientTables.TableOrEmpty("Projectiles").FirstOrDefault(p => p.Text("Id") == row.Id).IntOrNull("CollisionRadius") ?? 1;
        return (row.Id, row.Speed, radius);
    }

    /// <summary>The kit as the actor's skill list: 0x4000 + the kit index names the action, as the campaign's own kits do
    /// (DepravedTrinity.Skill).</summary>
    public static IReadOnlyList<GrantedSkill> SkillsOf(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<MonsterKitSkill> kit)
    {
        var catalog = SkillsFor(player);
        List<GrantedSkill> skills = [];
        for (int i = 0; i < kit.Count; i++)
        {
            var entry = kit[i];
            int effectLevel = catalog.MaxLevelAt(entry.Effect, level);
            var stats = MonsterActionSkillStats(player, entry.Effect, effectLevel, entry.Attack);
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
        for (int i = 0; i < monster.Kit.Count; i++)
        {
            var entry = monster.Kit[i];
            if (entry.Attack.SkillId == attack.SkillId)
            {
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
    public static MonsterAttack AttackFor(Player player, MonsterCatalog.Variety variety, byte actorLevel, int effect, ushort skillId)
    {
        var catalog = SkillsFor(player);
        var native = GolemData.Skill(catalog, effect, actorLevel);
        int Raw(uint key) => native.Stats.GetValueOrDefault(key);
        bool spell = catalog.IsSpell(effect) || Raw(Stat.CastingSpell) != 0;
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
        double seconds = ((spell || effect == BossMoves.HydraBarrageEffect || MonsterDirectedAttacks.Handles(effect)
            || Raw(Stat.CastTimeOverridesAttackDuration) != 0) && catalog.CastTimeMs(effect) > 0
            ? catalog.CastTimeMs(effect) / 1000d : variety.AttackMs / 1000d)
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
        if ((!spell || movementSlam) && damage.IsZero)
        {
            var (min, max) = Monsters.BaseDamage(variety, actorLevel) ?? (1, 1);
            int more = Raw(Stat.ActiveSkillDamagePlusPctFinal);
            damage = DamagePacket.Of(DamageType.Physical, min, max).Scale(native.Multiplier * Math.Max(0, 1 + more / 100d));
        }
        if (Raw(Stat.SkillLightningDamagePctToConvertToChaos) is > 0 and var lightningToChaos)
            damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Lightning, DamageType.Chaos, lightningToChaos));
        if (Raw(Stat.DaressoAttackComboPhysicalDamagePctToAddAsCold) is > 0 and var comboCold)
            damage = damage.Convert(new DamageConversion().AddGain(DamageType.Physical, DamageType.Cold, comboCold));
        // A ranged spell casts from as far as it sees the player, up to the farthest its action reaches (ActionClasses).
        double reach = ranged && spell
            ? Math.Max(variety.AttackRange, Math.Min(variety.AggroRange, ActionClasses.SpellActionDistance(effect, Raw)))
            : ranged && Raw(Stat.SpellMaximumActionDistancePlusPct) is > 0 and var distPct
                ? Math.Min(Math.Max(variety.AttackRange, variety.AggroRange), variety.AttackRange * (1 + distPct / 100d))
                : variety.AttackRange;
        var projectile = ranged ? MavenNucleus.Shot(catalog, effect) : null;
        if (effect == BossMoves.HydraBarrageEffect && projectile is { } hydraArrow)
            projectile = (ArtShot(catalog, effect, actorLevel) ?? hydraArrow) with
            {
                Count = Math.Max(1, Math.Max(1, Raw(Stat.BaseNumberOfProjectiles)) + Raw(Stat.NumberOfAdditionalProjectiles)),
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
            && effect is BossSummons.DwellerSummonEffect or CarrionQueenSpawnEffect or TriskeriakiTailEffect;
        if (stationarySummon) damage = DamagePacket.Empty;
        if (effect == CarrionQueenSpawnEffect && summon is not null) reach = Math.Max(reach, variety.AggroRange);
        return new(skillId, summon is { CastSeconds: > 0, KeepsAttack: false } ? summon.CastSeconds : Math.Max(.25, seconds), reach, damage)
        {
            Spell = spell,
            Ailments = IncomingAilmentSettings(Raw),
            Debuffs = NativeHitDebuffs(catalog, effect, Raw),
            Ground = effect == 841 && Raw(Stat.LeapSlamBaseCausticCloudDamageToDealPerMinute) is > 0 and var caustic
                && Raw(Stat.BaseSkillEffectDuration) is > 0 and var cloudMs
                ? new("CausticCloud", 0, new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = caustic },
                    SkillArea.Radius(15, Raw, spell), cloudMs / 1000d)
                : null,
            SkillPhysicalToCold = Raw(Stat.SkillPhysicalDamagePctToConvertToCold),
            DamageMoreVsBurning = Raw(Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies),
            DamageMoreAtAreaCentre = Raw(Stat.VollSlamDamagePlusPctFinalAtCentre),
            FortifyOnMeleeHitPct = Raw(Stat.ChanceToFortifyOnMeleeHitPlusPct),
            GrantsFrenzyOnHit = SkillCatalog.ActionTypeId(effect) == "Frenzy",
            FrenzyPhysicalDamagePerCharge = effect == VaultHunterFrenzyEffect ? Raw(Stat.PhysicalDamagePlusPctPerFrenzyCharge) : 0,
            FrenzyAttackSpeedPerCharge = effect == VaultHunterFrenzyEffect ? Raw(Stat.BaseAttackSpeedPlusPctPerFrenzyCharge) : 0,
            AlwaysStuns = Raw(Stat.AlwaysStun) != 0,
            CannotBeStunnedDuringAction = Raw(Stat.SkillCannotBeStunned) != 0 || Raw(Stat.BaseCannotBeStunned) != 0,
            CannotBeBlockedDodgedOrSuppressed = Raw(Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0,
            StationaryAttack = stationarySummon,
            IsDischarge = isDischarge,
            DualWielding = HasOffHandWeapon(variety),
            CorruptedBlood = CorruptedBloodFor(Raw),
            HitDebuffs = MonsterSkillHitDebuffs(Raw),
            PoisonChance = (int)Math.Clamp((long)Raw(Stat.BaseChanceToPoisonOnHitPct)
                + Raw(spell ? Stat.SpellsChanceToPoisonOnHitPct : Stat.ChanceToPoisonOnHitWithAttacksPct), 0, 100),
            PoisonSeconds = Raw(Stat.PoisonDurationIsSkillDuration) != 0
                ? Math.Max(0, Raw(Stat.BaseSkillEffectDuration)) / 1000d : 0,
            Ranged = ranged,
            Projectile = projectile,
            Summon = summon,
            Storm = MonsterStormOf(catalog, effect, actorLevel),
            LaunchFrames = catalog.LaunchFrames(catalog.EffectId(effect)),
            ReleaseEffect = projectile is null ? null : effect,
            Release = projectile is null ? null : MonsterReleaseFor(player, variety, effect, actorLevel, projectile),
            Hits = catalog.IsMelee(effect) && !catalog.IsChannelled(effect) ? hits : 1,
        };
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
        rangedBlocked && atk.Ranged && atk.Summon is null && atk.Projectile?.Lobbed != true;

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
            if (kit[i].IsTeleport) { opener = kit[i]; break; }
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
        if (kit[0] is { CooldownSeconds: 0, IsBarrage: false, Attack: { Ranged: true, Use: null, Summon: null } first }
            && !IsBlockedRanged(first, context.RangedBlocked)
            && first.Range >= context.Distance
            && context.Distance >= kit[0].MinRange
            && (!isArakaali || Arakaali.Allowed(monster, kit[0].Effect))
            && IsSkillUsable(context.Player, context.MonsterId, monster, first, context.Now,
                context.Usable, context.CachedAreaLists))
            return first;
        return null;
    }

    internal static MonsterAttack? WalkUp(SpawnedMonster monster, double now, double distance) =>
        WalkUpFor(monster, now, distance);

    internal static MonsterAttack? SelectFallback(in MonsterAbilityContext context) =>
        FallbackCore(context.Monster, context.Now, context.Distance, context.Player, context.MonsterId,
            context.Usable, context.CachedAreaLists, IsArakaaliPhase(context.Monster), context.RangedBlocked);

    static MonsterAttack? ChooseCore(SpawnedMonster monster, double now, double distance,
        Player? player, uint monsterId, Func<MonsterAttack, bool>? usable, bool cachedAreaLists, bool rangedBlocked = false)
    {
        var kit = monster.Kit;
        int count = kit.Count;
        if (count == 0) return monster.Attack;
        if (monster.Variety?.Row == 2597 && ShrinePietyAttack(monster) is { } formAttack) return formAttack;

        bool isArakaali = IsArakaaliPhase(monster);
        var context = new MonsterAbilityContext(player, monsterId, monster, now, distance, usable, cachedAreaLists,
            rangedBlocked);
        if (Opener(context) is { } opener) return opener;
        if (Burst(context) is { } burst) return burst;
        // A boss whose other skills all reach across the room (Merveil's Ice Spear: her whole aggro range) would never
        // walk again: its melee swing is only a candidate in reach, and the spell always is. When the swing has waited
        // its turn, the boss walks up for it (the ordinary chase does, with the swing as its attack).
        if (WalkUpFor(monster, now, distance) is { } walk) return walk;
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
            if (entry.ContinuationOnly || TulShield.Blocked(monster, entry.Effect)) continue;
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
        (monster.Stage is null || monster.StageEffectApplied
            || !BossFights.RequiresDrawnSword(monster.Variety?.Id, attack.Effect))
        && (player is not null
            ? (attack.Effect is int effect && BasilicaStatues.Skill(monster.Variety, effect)
                ? BasilicaStatues.Usable(player, monster, effect)
                : MonsterSkills.Usable(player, monsterId, monster, attack, now, cachedAreaLists))
            : usable is null || usable(attack));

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

    static MonsterAttack? WalkUpFor(SpawnedMonster monster, double now, double distance)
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
            if (!k.Attack.Ranged && !k.Attack.Spell && k.CooldownSeconds == 0 && !k.Attack.Damage.IsZero
                && k.Attack.Use is null && k.Attack.Summon is null)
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
            if (!ReferenceEquals(k, melee) && k.Attack.Range >= distance && k.Attack.Use is null)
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
    // would be an InPlace ranged skill on cooldown and immediately re-fire, bypassing its cooldown). Prefer a
    // zero-cooldown pathing melee swing so the boss walks into melee reach, then any zero-cooldown skill, then any
    // pathing melee skill, then the first allowed entry.
    static MonsterAttack? FallbackCore(SpawnedMonster monster, double now, double distance, Player? player, uint monsterId,
        Func<MonsterAttack, bool>? usable, bool cachedAreaLists, bool isArakaali, bool rangedBlocked)
    {
        MonsterAttack? anyNoCooldown = null, anyBlockedNoCooldown = null, anyMelee = null,
            anyMinRangeOkSoonest = null, anySoonest = null, anyAllowed = null;
        double minRangeOkReadyAt = double.PositiveInfinity, soonestReadyAt = double.PositiveInfinity;
        var kit = monster.Kit;
        var slots = monster.KitReadyAtSlot;
        bool useSlots = slots is not null && slots.Length == kit.Count;
        var cdGroups = monster.KitCooldownGroupReadyAt;
        for (int i = 0; i < kit.Count; i++)
        {
            var entry = kit[i];
            if (entry.ContinuationOnly || entry.TriggerThreshold != 0 || TulShield.Blocked(monster, entry.Effect)
                || (isArakaali && !Arakaali.Allowed(monster, entry.Effect))) continue;
            var atk = entry.Attack;
            bool ok = IsSkillUsable(player, monsterId, monster, atk, now, usable, cachedAreaLists);
            bool noCooldown = entry.CooldownSeconds <= 0;
            bool melee = !atk.InPlace;
            double minRange = atk.Use is { MinRange: > 0 } u
                ? (entry.MinRange > u.MinRange ? entry.MinRange : u.MinRange)
                : entry.MinRange;
            bool minRangeOk = minRange <= 0 || distance >= minRange;
            bool unblocked = !IsBlockedRanged(atk, rangedBlocked);
            if (ok && melee && noCooldown && unblocked && minRangeOk) return atk;
            if (ok)
            {
                if (noCooldown && unblocked)
                {
                    if (minRangeOk) anyNoCooldown ??= atk;
                    else anyBlockedNoCooldown ??= atk;
                }
                if (melee && unblocked && minRangeOk) anyMelee ??= atk;
                double readyAt = noCooldown ? 0 : (useSlots ? slots![i] : monster.KitReadyAt.GetValueOrDefault(entry.Effect));
                if (!noCooldown && entry.CooldownGroup > 0 && cdGroups is not null)
                    readyAt = Math.Max(readyAt, cdGroups.GetValueOrDefault(entry.CooldownGroup));
                if (unblocked && minRangeOk && readyAt < minRangeOkReadyAt)
                {
                    minRangeOkReadyAt = readyAt;
                    anyMinRangeOkSoonest = atk;
                }
                if (readyAt < soonestReadyAt)
                {
                    soonestReadyAt = readyAt;
                    anySoonest = atk;
                }
            }
            anyAllowed ??= atk;
        }
        return anyNoCooldown ?? anyMelee ?? anyBlockedNoCooldown ?? anyMinRangeOkSoonest ?? anySoonest ?? anyAllowed ?? kit[0].Attack;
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
