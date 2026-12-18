using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// The Atlas pinnacle and memory bosses: Shaper, Elder, Sirus, Eldritch minibosses &amp; pinnacles (Infinite Hunger,
/// Black Star, Eater of Worlds, Searing Exarch), Maven &amp; Nucleus, and Secrets of the Atlas Originator/Memory
/// pinnacles &amp; minibosses (Incarnations of Neglect/Fear/Dread and their three Fragment minibosses).
/// <para>Skill ids: disjoint 0x4000+ ranges per boss family (never the player's gem range 0x0103..0x0142) so
/// multi-boss arenas (Uber Elder, Maven + Nucleus) never collide on skill ids.</para>
/// <para>Art: every .ao path below was verified against the client's metadata (data/game-files.zip).</para>
/// </summary>
static class AtlasBosses
{
    internal const string Shaper = "Metadata/Monsters/AtlasBosses/TheShaperBoss";
    // The Shaper as the Uber Elder encounter brings him (MapWorldsElderArenaUber): standing beside TheElderUber.
    internal const string ShaperUberElder = "Metadata/Monsters/AtlasBosses/TheShaperBossUberElder";
    internal const string Elder = "Metadata/Monsters/AtlasBosses/TheElder/TheElder";
    internal const string ElderUber = "Metadata/Monsters/AtlasBosses/TheElder/TheElderUber";
    internal const string Sirus = "Metadata/Monsters/AtlasExiles/AtlasExile5";
    internal const string SirusThrone = "Metadata/Monsters/AtlasExiles/AtlasExile5Throne";
    internal const string SirusGauntlet = "Metadata/Monsters/AtlasExiles/AtlasExile5Gauntlet";
    internal const string SirusStandalone = "Metadata/Monsters/AtlasExiles/AtlasExile5Standalone";
    internal const string SirusStandaloneMirage = "Metadata/Monsters/AtlasExiles/AtlasExile5StandaloneMirage";

    // Eldritch minibosses & pinnacles (MapWorldsPrimordialBoss1..4).
    internal const string InfiniteHunger = "Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_";
    internal const string BlackStar = "Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss";
    internal const string BlackStarCasterClone = "Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBossCasterClone";
    internal const string BlackStarMeleeClone = "Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBossMeleeClone";
    internal const string EaterOfWorlds = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss";
    internal const string EaterOfWorldsGauntlet = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossGauntlet";
    internal const string SearingExarch = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss";
    internal const string SearingExarchGauntlet = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBossGauntlet";

    // The Maven & Nucleus (MavenBoss).
    internal const string Maven = "Metadata/Monsters/MavenBoss/TheMaven";
    internal const string MavenEnraged = "Metadata/Monsters/MavenBoss/TheMavenEnraged_";
    internal const string MavenEnragedGauntlet = "Metadata/Monsters/MavenBoss/TheMavenEnragedGauntlet";
    internal const string MavenBrain = "Metadata/Monsters/MavenBoss/MavenBrainBoss";
    internal const string MavenBrainGauntlet = "Metadata/Monsters/MavenBoss/MavenBrainBossGauntlet_";

    // Originator / Memory Pinnacles & Memory Thread Minibosses (Secrets of the Atlas 3.26-3.29).
    internal const string NeglectBoss = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss";
    internal const string NeglectBossUber = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER";
    internal const string NeglectBossGauntlet = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossGAUNTLET_";
    internal const string NeglectBossUberGauntlet = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBERGAUNTLET";
    internal const string FearBoss = "Metadata/Monsters/AtlasMemory/AngerBoss";
    internal const string FearBossUber = "Metadata/Monsters/AtlasMemory/AngerBossUBER";
    internal const string FearBossGauntlet = "Metadata/Monsters/AtlasMemory/AngerBossGAUNTLET";
    internal const string FearBossUberGauntlet = "Metadata/Monsters/AtlasMemory/AngerBossUBERGAUNTLET_";
    internal const string DreadBoss = "Metadata/Monsters/AtlasMemory/BenevolenceBoss";
    internal const string DreadBossUber = "Metadata/Monsters/AtlasMemory/BenevolenceBossUBER";
    internal const string DreadBossGauntlet = "Metadata/Monsters/AtlasMemory/BenevolenceBossGAUNTLET";
    internal const string DreadBossUberGauntlet = "Metadata/Monsters/AtlasMemory/BenevolenceBossGAUNTLETUBER";
    internal const string FragmentOfNeglect = "Metadata/Monsters/AtlasMemory/FragmentOfIgnorance/FragmentOfIgnorance__";
    internal const string FragmentOfNeglectStandalone = "Metadata/Monsters/AtlasMemory/FragmentOfIgnorance/FragmentOfIgnoranceSTANDALONE";
    internal const string FragmentOfFear = "Metadata/Monsters/AtlasMemory/FragmentOfAnger";
    internal const string FragmentOfFearStandalone = "Metadata/Monsters/AtlasMemory/FragmentOfAngerSTANDALONE";
    internal const string FragmentOfDread = "Metadata/Monsters/AtlasMemory/FragmentOfBenevolence";
    internal const string FragmentOfDreadStandalone = "Metadata/Monsters/AtlasMemory/FragmentOfBenevolenceSTANDALONE_";

    // Zana arena ally varieties (Shaper / Elder / Uber Elder).
    internal const string ZanaShaperVariety = "Metadata/Monsters/AtlasBosses/Zana";
    internal const string ZanaElderVariety = "Metadata/Monsters/AtlasBosses/ZanaElder";
    internal const string ZanaUberElderVariety = "Metadata/Monsters/AtlasBosses/ZanaUberElder";

    // GrantedEffects rows (verified against MonsterVarieties.GrantedEffectsKeys in data/client.db).
    internal const int ShaperMeleeEffect = 481;
    internal const int CelestialBeamEffect = 6093;
    internal const int AcceleratingProjectilesEffect = 6106;
    internal const int FlickerSlamEffect = 6091;
    internal const int RetreatEffect = 6089;
    internal const int BulletHellEffect = 6111;
    // The Shaper's scripted encounter steps and its Uber phases (GrantedEffects).
    internal const int PortalWarpEffect = 6090;
    internal const int BanishPlayerEffect = 6092;
    internal const int ShaperSummonFragmentEffect = 3429;
    internal const int BulletHellUberPhase1Effect = 6112;
    internal const int BulletHellUberPhase2Effect = 6113;
    internal const int BulletHellUberPhase3Effect = 6114;
    internal const int BulletHellUberElderEffect = 6115;
    internal const int TeleportShaperUberEffect = 6802;
    internal const int ElderMeleeEffect = 406;
    internal const int SiphonEffect = 9058;
    internal const int SuperSiphonEffect = 9061;
    internal const int SlammingTentaclesEffect = 9062;
    internal const int ExpandingNovaEffect = 9066;
    internal const int DoomProjectileEffect = 9351;
    internal const int ProjectileSpellcastEffect = 9330;
    internal const int SirusBeamBlastEffect = 7008;
    internal const int SirusCorridorBlastEffect = 10948;
    internal const int SirusCircleMazeEffect = 10949;
    internal const int SirusCircleMaze2Effect = 10950;
    internal const int SirusCircleMaze3Effect = 10951;
    internal const int SirusCircleMaze4Effect = 10952;
    internal const int SirusCircleMaze5Effect = 10953;
    internal const int SirusMultiBeamEffect = 8098;
    internal const int SirusMultiBeam2Effect = 8099;
    internal const int SirusCloneBeamEffect = 7031;
    internal const int SirusMeteorEffect = 10141;
    internal const int SirusMeteorGroundEffect = 10945;
    internal const int SirusBeamBombEffect = 10973;

    // Eldritch GrantedEffects.
    internal const int UniqueMeleeEffect = 420;
    internal const int FireUniqueMeleeEffect = 422;
    internal const int BossMeleeEffect = 419;

    internal const int HungerSlamCastEffect = 8252;
    internal const int HungerSlamEffect = 7373;
    internal const int HungerVomitChannelEffect = 7374;
    internal const int HungerVomitMortarEffect = 4564;
    internal const int HungerDrillChargeEffect = 4353;
    internal const int HungerStompEffect = 7386;
    internal const int HungerSumoSlamEffect = 7388;
    internal const int HungerGooEruptionEffect = 7393;

    internal const int BlackStarSpawnCasterEffect = 8248;
    internal const int BlackStarSpawnMeleeEffect = 8249;
    internal const int BlackStarFireLeapEffect = 10549;
    internal const int BlackStarFireLeapImpactEffect = 7364;
    internal const int BlackStarColdCascadeEffect = 7365;
    internal const int BlackStarCometBarrageEffect = 12185;
    internal const int BlackStarCometImpactEffect = 7379;
    internal const int BlackStarLaserSpearsEffect = 12186;

    internal const int EaterDashEffect = 10554;
    internal const int EaterDashSlamCastEffect = 10555;
    internal const int EaterDisintegrateBeamEffect = 7381;
    internal const int EaterOmegaTentaclesEffect = 8269;
    internal const int EaterTentacleCrossEffect = 10259;
    internal const int EaterTentacleCrossAlternateEffect = 10260;
    internal const int EaterTentacleArcEffect = 10262;
    internal const int EaterTentacleArcAlternateEffect = 10263;
    internal const int EaterTentacleUberEffect = 10264;
    internal const int EaterBonkedEffect = 8257;
    internal const int EaterDashSlamEffect = 7383;
    internal const int EaterSlamEffect = 7392;
    internal const int EaterDoomLaserEffect = 12193;
    internal const int EaterTentacleSlamEffect = 7400;
    internal const int EaterUltimateNukeEffect = 7402;

    internal const int ExarchBugBarrageCastEffect = 8250;
    internal const int ExarchMurderLanternCastEffect = 8251;
    internal const int ExarchDashSlashCastEffect = 10553;
    internal const int ExarchFireWallEffect = 12177;
    internal const int ExarchSummonFlameWallEffect = 12182;
    internal const int ExarchPushFlameWallEffect = 12183;
    internal const int ExarchBugMortarEffect = 4563;
    internal const int ExarchLanternExplosionEffect = 7396;
    internal const int ExarchLanternExplosionUberEffect = 7397;
    internal const int ExarchDashSlashEffect = 7372;

    // Maven & Nucleus GrantedEffects (MavenMemoryGame 11736 intentionally omitted: client ActionTypes 1100 dereferences null ArenaMiddle).
    internal const int MavenProjectileEffect = 11748;
    internal const int MavenLaserBarrageEffect = 11739;
    internal const int MavenCannonCastEffect = 11740;
    internal const int MavenCircleSlamCastEffect = 11741;
    internal const int MavenCircleSlamEffect = 11725;
    internal const int MavenColdCannonEffect = 11749;
    internal const int MavenSuperFireEffect = 11750;
    internal const int MavenSuperFireImpactEffect = 11751;
    internal const int MavenCollapseVolatilesEffect = 11761;

    internal const int BrainChargeBeamEffect = 11723;
    internal const int BrainIonCannonEffect = 11724;
    internal const int BrainBeamBlastEffect = 11726;
    internal const int BrainProjBlastCastEffect = 11727;
    internal const int BrainLargeBarrageCastEffect = 11728;
    internal const int BrainProjBlastEffect = 11730;
    internal const int BrainLargeBarrageEffect = 11731;
    internal const int BrainSmallBarrageEffect = 11732;
    internal const int BrainDecelProjEffect = 11752;

    internal const string ShaperPortalArt = ShaperArt + "shaper_portal/rig.ao";
    // stands about as wide as he is tall, so a few cells round it is walking into it.
    internal const double ReturnPortalRadius = 4;
    // MonsterVarieties 2108 / 2109 (client.db); the passage tileset is random, its phase boss is not.
    internal const string ShaperUncreated = "Metadata/Monsters/Undying/CityStalkerFemaleShaperBoss1";
    internal const string ShaperUnshaped = "Metadata/Monsters/Undying/CityStalkerFemaleShaperBoss2";
    /// <summary>The dome over the middle of the arena the barrage leaves a safe spot in: Zana's super shield, 215.986 units out (immunityshield.sm), in cells.</summary>
    internal const double SafeBubbleRadius = 215.986 / (250.0 / 23.0);
    internal static readonly string[] BanishAreas =
    [
        "MapEndlessLedge2_21_", // EndGameAtlasShaperPrison: Penitentiary Incarcerator
        "MapEndlessLedge2_22", //  EndGameAtlasShaperPits: Olof, Son of the Headsman
        "MapEndlessLedge2_19", //  EndGameAtlasShaperForest: Queen of the Great Tangle
        "MapEndlessLedge2_29", //  the same
        "MapEndlessLedge2_27", //  EndGameAtlasShaperBelly: Nightmare Manifest
        "MapEndlessLedge2_25", //  EndGameAtlasShaperHouse: Tyrant
        "MapEndlessLedge2_18", //  EndGameAtlasShaperHouse: Merveil, the Reflection and the Returned
        "MapEndlessLedge2_28", //  the same
        "MapEndlessLedge2_23", //  EndGameAtlasShaperDungeon: Piety the Empyrean
        "MapEndlessLedge2_26_", // EndGameAtlasShaperDungeon: Shadow of the Vaal
        "MapEndlessLedge2_20", //  EndGameAtlasShaperSceptre: Planus, Hollow Soul
        "MapEndlessLedge2_30", //  EndGameAtlasShaperSceptre: The High Templar
    ];
    // When the way back opens at the latest, should the memory's boss not be placeable at all: a player is never left in
    // there with nothing to do.
    internal const double BanishTimeoutSeconds = 240;

    // Originator / Memory Pinnacles & Minibosses GrantedEffects.
    internal const int NeglectSpawnLasersEffect = 8349;
    internal const int NeglectAccelProjEffect = 12572;
    internal const int NeglectIceNovaSlamEffect = 7635;
    internal const int NeglectBigBlastEffect = 10469;
    internal const int NeglectBeamDamageEffect = 7634;
    internal const int NeglectLaserBeamEffect = 7636;
    internal const int NeglectLaserBeam2Effect = 7637;

    internal const int FearGroundSlamEffect = 7628;
    internal const int FearBurningSlamEffect = 7629;
    internal const int FearStompEffect = 7630;
    internal const int FearSolarNovaEffect = 7631;
    internal const int FearFissureProjEffect = 12647;
    internal const int FearFissureSlamEffect = 12648;
    internal const int FearLeapEffect = 10577;
    internal const int FearLeapAttackEffect = 7644;
    internal const int FearAimBeamEffect = 8354;
    internal const int FearGigaBeamEffect = 12663;
    internal const int FearBeamBarrageEffect = 4587;
    internal const int FearOrbShatterEffect = 7662;
    internal const int FearBigStompEffect = 7663;
    // The clips the client owns for Fear (GrantedEffects.Animation through PrisonerBoss.act); the effects above are the
    // hits those clips trigger.
    internal const int FearSpearThrowEffect = 3908;          // MPWZAngerBossSpearThrowOrb: charged_spear_throw_01
    internal const int FearSpearThrowLowLifeEffect = 3915;   // MPWZAngerBossSpearThrowOrbLowLife
    internal const int FearSpearThrowUberEffect = 3932;      // MPWZAngerBossSpearThrowOrbUBER: the uber's own rows
    internal const int FearSpearThrowLowLifeUberEffect = 3933;
    internal const int FearFissureCastEffect = 8647;         // MDAngerFissureSlam: ice_groundpound_01
    internal const int FearBigStompCastEffect = 8361;        // EAAAngerBigStomp: stomp_heavy_01
    internal const int FearSolarOrbsEffect = 10365;          // GTZAngerSolarOrbNova: regen_03
    internal const int FearSolarOrbsFewEffect = 10376;       // GTZAngerSolarOrbNovaFewOrb
    internal const int FearSolarOrbsManyEffect = 10375;      // GTZAngerSolarOrbNovaManyOrb
    internal const int FearBurningGroundEffect = 5775;       // CGEAngerSlamBurningGround (fire per second)
    internal const int FearStompWaveEffect = 7652;           // GAStompDetonateWaveEG

    internal const int DreadCascadeSlamEffect = 7627;
    internal const int DreadBulletHellStartEffect = 8348;
    internal const int DreadFusionBlastEffect = 7632;
    internal const int DreadCentipedeEffect = 3909;
    internal const int DreadDoubleFrontSlamEffect = 7638;
    internal const int DreadEyebeamEffect = 7640;
    internal const int DreadLightningProjEffect = 3904;
    internal const int DreadCelestialBeamEffect = 12649;
    internal const int DreadTentacleWaveEffect = 7643;
    internal const int DreadFireProjEffect = 3916;
    internal const int DreadColdProjEffect = 3918;
    internal const int DreadChaosProjEffect = 3920;
    internal const int DreadShrinkingNovaEffect = 7649;
    internal const int DreadEyebeamIceEffect = 7650;
    internal const int DreadTeleSlamEffect = 7661;
    // The casts that own the clips (GrantedEffects.Animation through SpectacularDemonBoss.act); the effects above with no
    // Animation are the sub-skills they land.
    internal const int DreadAltMeleeEffect = 12695;        // BenevolenceAltMelee: OffMelee attack_01, cascadeslam at 1.91 s
    internal const int DreadEyebeamCastEffect = 3912;      // MPSBenevolenceBossEyebeamBlast: eyebeam_blast_01, blast at 3.55 s
    internal const int DreadHarnessMemoryEffect = 3906;    // EASBenevolenceBossHarnessMemory: tentacle_wing_beat_02
    internal const int DreadTeleSlamCastEffect = 8360;     // EAABenevolenceTeleSlam: teleport_slam_01
    // The portal phases' starts: SpellProjectileCold portal_open_epic_start_01b (stance5) and SpellProjectileFire
    // portal_open_epic_start_01c (stance6); DreadBulletHellStartEffect (8348) is SpellAreaOfEffect, 01a (stance3).
    internal const int DreadBulletHellStartColdEffect = 8355;   // EASBenevolenceBossBulletHellStartB
    internal const int DreadBulletHellStartFireEffect = 8356;   // EASBenevolenceBossBulletHellStartC
    // Volatile Orbs: SSMBenevolenceBossChaosProjectile summons BenevolenceBossChaosBall (SummonedSpecificMonsters 666) at
    // each of portal_open_01's four contacts; the ball's BenevolenceBossChaosBallSpawnSuicideExplosion (chaos_orb_explosion.ao)
    // and CGEBenevolenceBossChaosBallChaosGround (ground_caustic_art_variation 22) are its own skills.
    internal const int DreadChaosOrbSummonEffect = 3902;
    internal const int DreadChaosOrbExplosionEffect = 12574;
    internal const int DreadChaosOrbGroundEffect = 5774;
    // GSBenevolenceBossEyebeamBlastBulletHellVariant (chaos_blast.ao, Hinder): the chaos portals' blast.
    internal const int DreadChaosBlastEffect = 7641;
    // GSBenevolenceBossEmberTendrilTrigger (always_ignite, chance_to_scorch_% 20): the fire portals' beams.
    internal const int DreadEmberTendrilEffect = 7633;
    // MPSBenevolenceBossChaosProjectileTargeted (variation 260): the chaos portals' shots.
    internal const int DreadChaosShotEffect = 3921;
    // TBBenevolenceBossCentipedeBarage (always_shock, chance_to_inflict_sapped_% 100): Centipede Barrage's tendrils.
    internal const int DreadCentipedeTendrilEffect = 9543;

    internal const int FragNeglectBeamBlastEffect = 12591;
    internal const int FragNeglectCorridorEffect = 12593;
    internal const int FragNeglectCircleMazeEffect = 12594;
    internal const int FragNeglectCloneBeamEffect = 12610;
    internal const int FragNeglectBeamBombEffect = 12618;
    internal const int FragNeglectMeteorEffect = 12620;
    internal const int FragNeglectRainOfStarsEffect = 12625;
    internal const int FragNeglectDeathProjEffect = 3911;

    internal const int FragFearShieldShardsEffect = 12627;
    internal const int FragFearHolyBeamEffect = 12629;
    internal const int FragFearShatterBeamEffect = 12630;
    internal const int FragFearDecelProjEffect = 12633;
    internal const int FragFearMassBeamEffect = 12634;
    internal const int FragFearDashEffect = 12636;
    internal const int FragFearSlamEffect = 12637;
    internal const int FragFearNetMortarEffect = 12642;
    internal const int FragFearUltimateEffect = 7659;
    internal const int FragFearExplosiveArrowEffect = 12694;

    internal const int FragDreadSuperProjEffect = 6296;
    internal const int FragDreadGreaterBlastEffect = 12590;
    internal const int FragDreadDelayedBlastEffect = 12579;
    internal const int FragDreadDivineChargeEffect = 12584;
    internal const int FragDreadBallLightningEffect = 12585;
    internal const int FragDreadOffsetProjEffect = 12586;
    internal const int FragDreadDivineCallEffect = 12589;
    internal const int FragDreadDivineBeamEffect = 12626;
    internal const int FragDreadKillZoneEffect = 7639;

    // ActionTypes HASH16 & 0x3fff: the basic Move.
    internal const ushort MoveSkill = 0x2909;

    // Verified BuffDefinitions rows (data/client.db).
    // Two different rows, two different arenas: the Uber Elder arena (5281) puts uber_shaper_immune_buff on the
    // Shaper, the solo fight (5276) puts shaper_immune on him (BuffVisuals 649 -> immune_buff2.epk).
    internal const ushort ShaperImmunityRow = 1028, ElderImmunityRow = 1027;
    internal const ushort ShaperSoloImmunityRow = 764;
    internal const ushort SirusImmunityRow = 1464;
    internal const ushort ZanaBubbleBuffRow = 1219; // zana_player_bubble ("Zana's Protection")
    internal const ushort MavenStasisBuffRow = 1696; // maven_boss_stasis
    internal const ushort MavenMemoryGameDegenRow = 1784; // maven_memory_game_degen
    internal const ushort MavenPunishmentRow = 1785; // maven_rotating_beam_debuff ("Maven's Punishment")
    internal const ushort BlackStarSunlightRow = 1989; // blackstar_sunlight ("Annihilating Light")
    internal const ushort BlackStarMoonlightRow = 1990; // blackstar_moonlight ("Crushing Darkness")
    internal const ushort HungerDrowningRow = 2028; // infinite_hunger_drowning_debuff ("Drowning")
    internal const ushort EaterLivewireRow = 2037; // tangle_tentacle_orb_zapped ("Livewire")
    internal const ushort EaterDrowningRow = 2043; // tangle_drowning ("Drowning")
    internal const ushort ExarchSearingRuneRow = 2056; // cleansing_fire_snake_debuff ("Searing Rune")
    internal const ushort ExarchCauterisedRow = 2063; // cleansing_fire_snake_secondary_debuff ("Cauterised Flesh")
    internal const ushort EaterLaserRow = 2067; // eater_of_worlds_laser ("Inescapable Doom")
    internal const ushort DreadTraumaRow = 2555; // benevolenceboss_collectable1_debuff
    internal const ushort NeglectBeamDebuffRow = 2615; // ignorance_beam_debuff
    internal const ushort FearBeamDebuffRow = 2620; // anger_boss_beam ("Anger's Intensity")
    internal const ushort FearOrbFireRow = 2558; // zangerboss_orb_degen ("Orb Fire")

    const string ShaperArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/";
    const string ElderArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/elder/";
    internal const string CelestialBeamArt = ShaperArt + "celestialbeam/rig.ao";
    internal const string ShaperShieldArt = ShaperArt + "immune_shield/immune_shield.ao";
    internal const string ShaperShieldOffArt = ShaperArt + "immune_shield/immune_shield_off.ao";
    internal const string FlickerSlamAppearArt = ShaperArt + "teleport_slam/teleport_appear.ao";
    internal const string FlickerSlamDisappearArt = ShaperArt + "teleport_slam/teleport_disappear.ao";
    internal const string FlickerSlamArt = ShaperArt + "teleport_slam/teleport_slam.ao";
    internal const string ShaperTeleportArt = ShaperArt + "instant_teleport/instant_teleport.ao";
    internal const string BulletHellCastArt = ShaperArt + "bullet_hell/cast/bullet_hell_cast.ao";
    // The Shaper's death: his death effect, the escape effect he leaves behind, and the five portals.
    internal const string ShaperDeathEffectType = "Metadata/Monsters/AtlasBosses/TheShaper/TheShaperDeathEffect";
    internal const string ShaperDeathEscapeEffectType = "Metadata/Monsters/AtlasBosses/TheShaper/TheShaperDeathEscapeEffect";
    internal static readonly string[] ShaperPortalTypes =
    [
        "Metadata/MiscellaneousObjects/TheShaperPortal1",
        "Metadata/MiscellaneousObjects/TheShaperPortal2",
        "Metadata/MiscellaneousObjects/TheShaperPortal3",
        "Metadata/MiscellaneousObjects/TheShaperPortal4",
        "Metadata/MiscellaneousObjects/TheShaperPortal5",
    ];
    // Candidate portal minion varieties (MonsterVarieties 5295-5309, all Shaped* with MonsterNoDropsOrExperience).
    // Evidence level: inferred-from-caller (no client.db table edge connects TheShaperPortal1..5 to a monster roster).
    // The paths are the client's own row Ids, verified against data/client.db MonsterVarieties.
    internal static readonly string[] ShaperPortalMinions =
    [
        "Metadata/Monsters/KaomWarrior/KaomWarrior2ShaperMinion",
        "Metadata/Monsters/KaomWarrior/KaomWarrior3ShaperMinion",
        "Metadata/Monsters/KaomWarrior/KaomArcherShaperMinion",
        "Metadata/Monsters/Cockerel/CockerelShaperMinion",
        "Metadata/Monsters/Cockerel/CockerelBowShaperMinion",
        "Metadata/Monsters/Pitbull/PitbullShaperMinion",
        "Metadata/Monsters/Undying/CityStalkerMaleWorkerColdShaperMinion",
        "Metadata/Monsters/Undying/CityStalkerMaleFreezingPulse2ShaperMinion",
        "Metadata/Monsters/Grappler/GrapplerShaperMinion",
        "Metadata/Monsters/Spiders/SpiderThornShaperMinion",
        "Metadata/Monsters/Spiders/SpiderThornViperStrikeShaperMinion",
        "Metadata/Monsters/Spiders/SpiderThornFlickerStrikeShaperMinion",
        "Metadata/Monsters/Bandits/BanditMeleeMaulShaperMinion",
        "Metadata/Monsters/Bandits/BanditMeleePunctureShaperMinion",
        "Metadata/Monsters/Bandits/BanditMeleeSwordShaperMinion",
    ];
    internal const string ElderShieldArt = ElderArt + "immune_shield/immune_shield.ao";
    internal const string ElderShieldOffArt = ElderArt + "immune_shield/immune_shield_off.ao";
    internal const string ElderSiphonArt = ElderArt + "siphon/siphon_cone.ao";
    internal const string ElderNovaArt = ElderArt + "nova/nova.ao";
    internal const string ElderDoomArt = ElderArt + "doom/on_act/on_act.ao";
    internal const string ElderDoomHitArt = ElderArt + "doom/doom_hit/doomhit.ao";
    internal const string ElderTentaclePortalArt = ElderArt + "tentacle_portal/tentacle_portal.ao";
    internal const string ElderTentacleSlamArt = ElderArt + "tentacle_portal/slam_impact.ao";
    internal const string ElderTeleportPlayerArt = ElderArt + "teleport/player/warpslam.ao";
    internal const string ZanaBubbleArt = "Metadata/Effects/Spells/masters/strdexint/zanasupershield.ao";
    internal const string ZanaElderChannelArt = "Metadata/Effects/Environment/AOW/Elder/ZanaChannel/rig.ao";

    const string SirusArt = "Metadata/Effects/Spells/monsters_effects/atlasexiles/orion/";
    internal const string SirusBeamBlastArt = SirusArt + "spam_beam.ao";
    internal const string SirusCorridorArt = SirusArt + "corridor_nuke.ao";
    internal const string SirusNukeBeamArt = SirusArt + "nuke_beam_blast.ao";
    internal const string SirusCarpetArt = SirusArt + "death_carpeting.ao";
    // `MiscAnimated` 3702-3713: four elements, three thicknesses. The client's own path is `TripleBeam`
    // (capital T and B); the GGPK lookup is exact, so the old lower-case `triplebeam/` never resolved.
    internal const string SirusTripleBeamArt = SirusArt + "TripleBeam/triple_beam_01.ao";
    internal const string SirusTripleBeam2Art = SirusArt + "TripleBeam/triple_beam_02.ao";
    internal const string SirusTripleBeam3Art = SirusArt + "TripleBeam/triple_beam_03.ao";
    internal const string SirusCloneTrapBeamArt = SirusArt + "clone_trap_beam.ao";
    internal const string SirusSpamBeamFinalArt = SirusArt + "spam_beam_final.ao";
    internal const string SirusMeteorArt = SirusArt + "meteor/meteor_150.ao";
    internal const string SirusMeteorImpactArt = SirusArt + "destruction_assets/meteors/impact_medium.ao";
    internal const string SirusMeteorGroundArt = SirusArt + "destruction_assets/meteors/meteor_ground.ao";
    internal const string SirusShieldArt = SirusArt + "immunity_shield.ao";    internal const string SirusShieldOffArt = SirusArt + "warp_down.ao";
    /// <summary>The arena band (`Orion_Arena.ao`, an infinite point emitter of `arenaedge.fmt` on the `line` bone group at
    /// scale 1214.29): the fight's safe zone, drawn round him in every phase but the last.</summary>
    internal const string SirusArenaArt = SirusArt + "orion_arena.ao";
    /// <summary>The maze's exit flare (`MiscAnimated` 3733 `AtlasExileOrionCircleMazeGateway`, `ExitHere.ao`).</summary>
    internal const string SirusMazeExitArt = SirusArt + "exithere.ao";
    internal const string SirusTeleportArt = SirusArt + "teleporting/orion_teleport.ao";
    internal const string SirusDoomGeyserArt = SirusArt + "doom_geyser.ao";

    // Projectiles.dat row 223: the normal Shaper action is a twelve-projectile nova. Its native ShaperBulletHell
    // action does not carry the spiral/barrage stats, so there is no sequential timer to reproduce here. The server's
    // collision flights are scheduled at the body clip's contact; the client owns the visible nova objects.
    internal static SkillCatalog.MonsterProjectileInfo BulletHellShot { get; } =
        new("Metadata/Projectiles/ShaperBulletHellProjectile", 375, false, 3)
        {
            Count = 12,
            SpreadRadians = Math.Tau,
        };
    // ShaperProjectile (0x143310e50): constructor 0x1419f5f70 initializes +0x524 = 50.0f cells/s², 0x1419f6030 writes
    // initial speed +0x53c = 5 * 0.092 = 0.46 cells/s from Projectiles.dat row 220 (Speed=5), and slot 35 (0x1419f6180)
    // advances d(t) = v0*t + 0.5*50.0*t² every frame on the client's native orb spawned at each spellcast2 contact.
    internal static SkillCatalog.MonsterProjectileInfo ShaperAcceleratingShot { get; } =
        new("Metadata/Projectiles/ShaperProjectile", 5, false, 4)
        {
            AccelerationCellsPerSecondSquared = 50.0,
            Pierce = -1,
            AnimationKey = "SpellProjectileCold",
        };
    internal static SkillCatalog.MonsterProjectileInfo DoomShot { get; } =
        new("Metadata/Projectiles/ElderProjectileDoom", 600, false, 2);
    internal static SkillCatalog.MonsterProjectileInfo BlackStarCometShot { get; } =
        new("Metadata/Projectiles/BlackStarBossComet", 650, false, 4) { Count = 3, SpreadRadians = 0.55 };
    internal static SkillCatalog.MonsterProjectileInfo ExarchFireWallShot { get; } =
        new("Metadata/Projectiles/CleansingFireWall", 400, false, 4) { Count = 5, SpreadRadians = 0.7 };
    internal static SkillCatalog.MonsterProjectileInfo MavenBasicShot { get; } =
        new("Metadata/Projectiles/MavenProjectile", 2250, false, 3) { Count = 3, SpreadRadians = 0.35 };
    internal static SkillCatalog.MonsterProjectileInfo MavenColdShot { get; } =
        new("Metadata/Projectiles/MavenCannonColdProjectile", 1500, false, 4);
    internal static SkillCatalog.MonsterProjectileInfo MavenSuperFireShot { get; } =
        new("Metadata/Projectiles/MavenSuperFireProjectile", 750, false, 4);
    internal static SkillCatalog.MonsterProjectileInfo BrainBlastShot { get; } =
        new("Metadata/Projectiles/MavenBrainProjectileBlast", 750, false, 2) { Count = 5, SpreadRadians = 0.7 };
    internal static SkillCatalog.MonsterProjectileInfo BrainLargeShot { get; } =
        new("Metadata/Projectiles/MavenBrainLargeProjectileBarrage", 300, false, 3) { Count = 8, SpreadRadians = Math.Tau };
    internal static SkillCatalog.MonsterProjectileInfo BrainSmallShot { get; } =
        new("Metadata/Projectiles/MavenBrainSmallProjectileBarrage", 750, false, 3) { Count = 6, SpreadRadians = 1.1 };
    internal static SkillCatalog.MonsterProjectileInfo BrainDecelShot { get; } =
        new("Metadata/Projectiles/MavenBrainDeceleratingProjectile", 750, false, 3) { Count = 4, SpreadRadians = 0.8 };
    internal static SkillCatalog.MonsterProjectileInfo NeglectReflectedShot { get; } =
        new("Metadata/Projectiles/IgnoranceUberReflectedLaserProjectileCold", 2000, false, 2) { Count = 5, SpreadRadians = 0.65 };
    internal static SkillCatalog.MonsterProjectileInfo FearSpearShot { get; } =
        new("Metadata/Projectiles/ZAngerOrbSpear", 1800, false, 4) { Count = 3, SpreadRadians = 0.45 };
    /// <summary>The charged spear (<c>MPWZAngerBossSpearThrowOrb</c>, ballistic): one spear down the aim line.</summary>
    internal static SkillCatalog.MonsterProjectileInfo FearChargedSpearShot { get; } =
        new("Metadata/Projectiles/ZAngerOrbSpear", 2400, false, 4);
    internal static SkillCatalog.MonsterProjectileInfo DreadCentipedeShot { get; } =
        new("Metadata/Projectiles/BenevolenceBossCentipedeProjectile", 750, false, 2) { Count = 6, SpreadRadians = 1.0 };
    // The portals' MPSBenevolenceBoss*Projectile skills (3904/3916/3918/3920): projectiles_nova, 1 + 14 additional
    // (chaos 1 + 15), their monster_projectile_variation (251/258/259/260, MonsterProjectileSpell) the slow
    // BenevolenceBoss*Bullet orbs (Projectiles 1334-1337: speed and collision radius).
    internal static SkillCatalog.MonsterProjectileInfo DreadLightningShot { get; } =
        new("Metadata/Projectiles/BenevolenceBossLightningBullet", 220, false, 2) { Count = 15, SpreadRadians = Math.Tau };
    internal static SkillCatalog.MonsterProjectileInfo DreadFireShot { get; } =
        new("Metadata/Projectiles/BenevolenceBossFireBullet", 210, false, 2) { Count = 15, SpreadRadians = Math.Tau };
    internal static SkillCatalog.MonsterProjectileInfo DreadColdShot { get; } =
        new("Metadata/Projectiles/BenevolenceBossColdBullet", 200, false, 2) { Count = 15, SpreadRadians = Math.Tau };
    internal static SkillCatalog.MonsterProjectileInfo DreadChaosShot { get; } =
        new("Metadata/Projectiles/BenevolenceBossChaosBullet", 200, false, 2) { Count = 16, SpreadRadians = Math.Tau };
    internal static SkillCatalog.MonsterProjectileInfo FragNeglectDeathShot { get; } =
        new("Metadata/Projectiles/FragmentOfIgnoranceDeathProjectile", 800, false, 2) { Count = 5, SpreadRadians = 0.75 };
    internal static SkillCatalog.MonsterProjectileInfo FragFearShardsShot { get; } =
        new("Metadata/Projectiles/FragmentOfAngerShards", 800, false, 2) { Count = 5, SpreadRadians = 0.7 };
    internal static SkillCatalog.MonsterProjectileInfo FragFearArrowShot { get; } =
        new("Metadata/Projectiles/FragmentOfAngerExplosiveArrow", 1000, false, 2) { Count = 3, SpreadRadians = 0.4 };
    internal static SkillCatalog.MonsterProjectileInfo FragDreadProjShot { get; } =
        new("Metadata/Projectiles/FragmentOfBenevolenceProj", 800, false, 2) { Count = 6, SpreadRadians = 0.9 };
    internal static SkillCatalog.MonsterProjectileInfo FragDreadSuperShot { get; } =
        new("Metadata/Projectiles/BenevolenceSuperProjectile", 180, false, 2) { Count = 10, SpreadRadians = Math.Tau };

    internal static bool IsShaper(MonsterCatalog.Variety? variety) => variety?.Id is Shaper or ShaperUberElder;
    /// <summary>The solo Shaper encounter (5276): his own kit, his own immunity row, his own phases.</summary>
    internal static bool IsShaperSolo(MonsterCatalog.Variety? variety) => variety?.Id == Shaper;
    /// <summary>The Shaper as the Uber Elder arena (5281) spawns him: a different kit and a different immunity row.</summary>
    internal static bool IsShaperUberElder(MonsterCatalog.Variety? variety) => variety?.Id == ShaperUberElder;
    internal static bool IsElder(MonsterCatalog.Variety? variety) => variety?.Id is Elder or ElderUber;
    internal static bool IsSirus(MonsterCatalog.Variety? variety) => variety?.Id is Sirus or SirusThrone or SirusGauntlet
        or SirusStandalone or SirusStandaloneMirage;
    internal static bool IsSirusSeated(MonsterCatalog.Variety? variety) => variety?.Id is SirusThrone;
    internal static bool IsInfiniteHunger(MonsterCatalog.Variety? variety) => variety?.Id is InfiniteHunger;
    internal static bool IsBlackStar(MonsterCatalog.Variety? variety) => variety?.Id is BlackStar;
    internal static bool IsEaterOfWorlds(MonsterCatalog.Variety? variety) => variety?.Id is EaterOfWorlds or EaterOfWorldsGauntlet;
    internal static bool IsSearingExarch(MonsterCatalog.Variety? variety) => variety?.Id is SearingExarch or SearingExarchGauntlet;
    internal static bool IsMaven(MonsterCatalog.Variety? variety) => variety?.Id is Maven or MavenEnraged or MavenEnragedGauntlet;
    internal static bool IsMavenBrain(MonsterCatalog.Variety? variety) => variety?.Id is MavenBrain or MavenBrainGauntlet;
    internal static bool IsNeglect(MonsterCatalog.Variety? variety) => variety?.Id is NeglectBoss or NeglectBossUber or NeglectBossGauntlet or NeglectBossUberGauntlet;
    internal static bool IsFear(MonsterCatalog.Variety? variety) => variety?.Id is FearBoss or FearBossUber or FearBossGauntlet or FearBossUberGauntlet;
    internal static bool IsDread(MonsterCatalog.Variety? variety) => variety?.Id is DreadBoss or DreadBossUber or DreadBossGauntlet or DreadBossUberGauntlet;
    internal static bool IsDreadUber(MonsterCatalog.Variety? variety) => variety?.Id is DreadBossUber or DreadBossUberGauntlet;
    internal static bool IsFragmentOfNeglect(MonsterCatalog.Variety? variety) => variety?.Id is FragmentOfNeglect or FragmentOfNeglectStandalone;
    internal static bool IsFragmentOfFear(MonsterCatalog.Variety? variety) => variety?.Id is FragmentOfFear or FragmentOfFearStandalone;
    internal static bool IsFragmentOfDread(MonsterCatalog.Variety? variety) => variety?.Id is FragmentOfDread or FragmentOfDreadStandalone;

    internal static bool IsBoss(MonsterCatalog.Variety? variety) =>
        IsShaper(variety) || IsElder(variety) || IsSirus(variety)
        || IsInfiniteHunger(variety) || IsBlackStar(variety) || IsEaterOfWorlds(variety) || IsSearingExarch(variety)
        || IsMaven(variety) || IsMavenBrain(variety)
        || IsNeglect(variety) || IsFear(variety) || IsDread(variety)
        || IsFragmentOfNeglect(variety) || IsFragmentOfFear(variety) || IsFragmentOfDread(variety);

    /// <summary>
    /// Start states of the Originator's memory bosses. Fear (<c>PrisonerBoss.ot</c>) keeps its hidden <c>render = 1</c>:
    /// <see cref="FearFight"/> shows it when Valdo transforms. The others spawn with the
    /// <see cref="MonsterStates.DefaultVisibleStates"/> overrides. Null for every other variety.
    /// </summary>
    internal static StateMachineData? StartStates(MonsterCatalog.Variety variety) =>
        IsFear(variety) ? variety.StateMachine
        : IsNeglect(variety) || IsDread(variety)
        || IsFragmentOfNeglect(variety) || IsFragmentOfFear(variety) || IsFragmentOfDread(variety)
            ? MonsterStates.DefaultVisibleStates(variety, variety.StateMachine)
            : null;

    internal static LifePhaseGate? Phases(MonsterCatalog.Variety variety) =>
        // The Incarnation of Fear fights without a shielded phase (poewiki's moves; two live videos): a 75/50/25 gate kept
        // it standing at the arena centre for most of a fast kill.
        // Dread: its rose phases at 75/50/25% life, the uber's at 90/60/30% (poewiki); DreadFight runs them.
        IsFear(variety) ? null
        : IsDread(variety) ? new(IsDreadUber(variety) ? [90, 60, 30] : [75, 50, 25])
        : IsInfiniteHunger(variety) || IsBlackStar(variety) ? new([66, 33])
        : IsMavenBrain(variety) || IsFragmentOfNeglect(variety) || IsFragmentOfFear(variety) || IsFragmentOfDread(variety) ? new([50])
        // The Shaper's fight turns at 50% and 25% (his two bullet-hell phases), not the default 75/50/25 trio.
        : IsShaper(variety) ? new([50, 25])
        : new([75, 50, 25]);

    internal static int BasicEffect(MonsterCatalog.Variety variety) =>
        IsSirus(variety) ? SirusBeamBlastEffect
        : IsElder(variety) ? ElderMeleeEffect
        : IsShaper(variety) ? ShaperMeleeEffect
        : IsSearingExarch(variety) || IsFragmentOfFear(variety) ? FireUniqueMeleeEffect
        : IsMaven(variety) ? MavenProjectileEffect
        : IsMavenBrain(variety) ? BrainProjBlastEffect
        : IsNeglect(variety) || IsFragmentOfNeglect(variety) ? BossMeleeEffect
        : UniqueMeleeEffect;

    internal static bool MeleeLike(MonsterCatalog.Variety variety) =>
        !(IsSirus(variety) || IsMaven(variety) || IsMavenBrain(variety));

    // Disjoint 0x4000+ skill ID ranges per boss family.
    // The solo Shaper (5276) and his Uber Elder appearance (5281) do not share a kit: the solo fight keeps the
    // retreat, the banishing and the three uber-phase bullet hells; the Uber Elder arena keeps the Uber teleport and
    // its own bullet hell, and drops the retreat and the banishing.
    internal static readonly int[] ShaperEffects = [ShaperMeleeEffect, CelestialBeamEffect, AcceleratingProjectilesEffect,
        RetreatEffect, BanishPlayerEffect, FlickerSlamEffect, PortalWarpEffect, BulletHellEffect,
        ShaperSummonFragmentEffect, BulletHellUberPhase1Effect, BulletHellUberPhase2Effect, BulletHellUberPhase3Effect];
    internal static readonly int[] ShaperUberElderEffects = [ShaperMeleeEffect, CelestialBeamEffect, AcceleratingProjectilesEffect,
        FlickerSlamEffect, PortalWarpEffect, BulletHellEffect, TeleportShaperUberEffect, BulletHellUberElderEffect];
    internal static readonly int[] ElderEffects = [ElderMeleeEffect, SiphonEffect, SuperSiphonEffect, SlammingTentaclesEffect,
        ExpandingNovaEffect, DoomProjectileEffect, ProjectileSpellcastEffect];
    /// <summary>The client's `MonsterVarieties` 8376 `GrantedEffectsKeys`, in order. The wire skill id is
    /// `0x4000 + index` and the client resolves an action's skill by that id, so this list has to be the client's
    /// list exactly: one missing entry shifts every later skill onto the wrong one and the client plays a
    /// different `.act` entry (or none) than the controller meant. `Sirus.Native.BodyEffects` holds the same
    /// order and produces the cast id; keep the two identical.</summary>
    internal static readonly int[] SirusEffects = [7008, 7012, 10948, 10949, 6809, 8098, 7019, 7020, 7021, 7022,
        7023, 7024, 7025, 7026, 7027, 7028, 7029, 7030, 7031, 9851, 10147, 8100, 10950, 10951, 10952, 10953,
        10973, 9690, 10141, 10945, 8099, 10991, 8101, 10974, 7013, 7014];
    internal static readonly int[] HungerEffects = [UniqueMeleeEffect, HungerSlamCastEffect, HungerSlamEffect,
        HungerVomitChannelEffect, HungerVomitMortarEffect, HungerDrillChargeEffect, HungerStompEffect, HungerSumoSlamEffect, HungerGooEruptionEffect];
    internal static readonly int[] BlackStarEffects = [UniqueMeleeEffect, BlackStarSpawnCasterEffect, BlackStarSpawnMeleeEffect,
        BlackStarFireLeapEffect, BlackStarFireLeapImpactEffect, BlackStarColdCascadeEffect, BlackStarCometBarrageEffect,
        BlackStarCometImpactEffect, BlackStarLaserSpearsEffect];
    internal static readonly int[] EaterEffects = [UniqueMeleeEffect, EaterDashEffect, EaterDashSlamCastEffect,
        EaterDisintegrateBeamEffect, EaterOmegaTentaclesEffect, EaterTentacleCrossEffect, EaterTentacleArcEffect, EaterBonkedEffect, EaterDashSlamEffect, EaterSlamEffect,
        EaterDoomLaserEffect, EaterTentacleSlamEffect, EaterUltimateNukeEffect,
        EaterTentacleCrossAlternateEffect, EaterTentacleArcAlternateEffect, EaterTentacleUberEffect];
    internal static readonly int[] ExarchEffects = [FireUniqueMeleeEffect, ExarchBugBarrageCastEffect, ExarchMurderLanternCastEffect,
        ExarchDashSlashCastEffect, ExarchFireWallEffect, ExarchSummonFlameWallEffect, ExarchPushFlameWallEffect,
        ExarchBugMortarEffect, ExarchLanternExplosionEffect, ExarchDashSlashEffect, ExarchLanternExplosionUberEffect];
    internal static readonly int[] MavenEffects = [MavenProjectileEffect, MavenLaserBarrageEffect,
        MavenCannonCastEffect, MavenCircleSlamCastEffect, MavenCircleSlamEffect, MavenColdCannonEffect,
        MavenSuperFireEffect, MavenSuperFireImpactEffect, MavenCollapseVolatilesEffect];
    internal static readonly int[] MavenBrainEffects = [BrainChargeBeamEffect, BrainIonCannonEffect, BrainBeamBlastEffect,
        BrainProjBlastCastEffect, BrainLargeBarrageCastEffect, BrainProjBlastEffect, BrainLargeBarrageEffect,
        BrainSmallBarrageEffect, BrainDecelProjEffect];
    internal static readonly int[] NeglectEffects = [BossMeleeEffect, NeglectSpawnLasersEffect, NeglectAccelProjEffect,
        NeglectIceNovaSlamEffect, NeglectBigBlastEffect, NeglectBeamDamageEffect, NeglectLaserBeamEffect, NeglectLaserBeam2Effect];
    internal static readonly int[] FearEffects = [UniqueMeleeEffect, FearGroundSlamEffect, FearBurningSlamEffect,
        FearStompEffect, FearSolarNovaEffect, FearFissureProjEffect, FearFissureSlamEffect, FearLeapEffect,
        FearLeapAttackEffect, FearGigaBeamEffect, FearBeamBarrageEffect, FearOrbShatterEffect, FearBigStompEffect,
        FearSpearThrowEffect, FearSpearThrowLowLifeEffect, FearFissureCastEffect, FearBigStompCastEffect, FearSolarOrbsEffect,
        FearSolarOrbsFewEffect, FearSolarOrbsManyEffect, FearBurningGroundEffect, FearStompWaveEffect, FearAimBeamEffect];
    /// <summary>The uber's kit: its spear throws are the UBER rows (AngerBossUBER grants no 3908/3915), in the same
    /// slots so every other skill keeps its id.</summary>
    internal static readonly int[] FearUberEffects = [.. FearEffects.Select(e => e switch
    {
        FearSpearThrowEffect => FearSpearThrowUberEffect,
        FearSpearThrowLowLifeEffect => FearSpearThrowLowLifeUberEffect,
        _ => e,
    })];

    internal static bool IsFearUber(MonsterCatalog.Variety? variety) => variety?.Id is FearBossUber or FearBossUberGauntlet;

    /// <summary>The spear throw the variety owns: the uber's UBER rows, the others' own.</summary>
    internal static int FearSpearThrow(MonsterCatalog.Variety variety, bool lowLife) => IsFearUber(variety)
        ? lowLife ? FearSpearThrowLowLifeUberEffect : FearSpearThrowUberEffect
        : lowLife ? FearSpearThrowLowLifeEffect : FearSpearThrowEffect;
    internal static readonly int[] DreadEffects = [UniqueMeleeEffect, DreadCascadeSlamEffect, DreadBulletHellStartEffect,
        DreadFusionBlastEffect, DreadCentipedeEffect, DreadDoubleFrontSlamEffect, DreadEyebeamEffect, DreadLightningProjEffect,
        DreadCelestialBeamEffect, DreadTentacleWaveEffect, DreadFireProjEffect, DreadColdProjEffect, DreadChaosProjEffect,
        DreadShrinkingNovaEffect, DreadEyebeamIceEffect, DreadTeleSlamEffect, DreadAltMeleeEffect, DreadEyebeamCastEffect,
        DreadHarnessMemoryEffect, DreadTeleSlamCastEffect, DreadBulletHellStartColdEffect, DreadBulletHellStartFireEffect,
        DreadChaosOrbSummonEffect, DreadChaosOrbExplosionEffect, DreadChaosBlastEffect, DreadEmberTendrilEffect,
        DreadChaosShotEffect, DreadCentipedeTendrilEffect];
    /// <summary>Kit effects the boss's actor plays that its own GrantedEffects do not list: they belong to what it makes
    /// (the volatile orb's BenevolenceBossChaosBallSpawnSuicideExplosion; GSBenevolenceBossEmberTendrilTrigger, which its
    /// SOBenevolenceBossEmberTendrils 9905 triggers) and the server draws them from the boss.</summary>
    internal static readonly int[] DreadTriggeredEffects = [DreadChaosOrbExplosionEffect, DreadEmberTendrilEffect];
    internal static bool TriggeredEffect(MonsterCatalog.Variety variety, int effect) =>
        IsDread(variety) && DreadTriggeredEffects.Contains(effect);
    internal static readonly int[] FragNeglectEffects = [BossMeleeEffect, FragNeglectBeamBlastEffect, FragNeglectCorridorEffect,
        FragNeglectCircleMazeEffect, FragNeglectCloneBeamEffect, FragNeglectBeamBombEffect, FragNeglectMeteorEffect,
        FragNeglectRainOfStarsEffect, FragNeglectDeathProjEffect];
    internal static readonly int[] FragFearEffects = [FireUniqueMeleeEffect, FragFearShieldShardsEffect, FragFearHolyBeamEffect,
        FragFearShatterBeamEffect, FragFearDecelProjEffect, FragFearMassBeamEffect, FragFearDashEffect,
        FragFearSlamEffect, FragFearNetMortarEffect, FragFearUltimateEffect, FragFearExplosiveArrowEffect];
    internal static readonly int[] FragDreadEffects = [UniqueMeleeEffect, FragDreadSuperProjEffect, FragDreadGreaterBlastEffect,
        FragDreadDelayedBlastEffect, FragDreadDivineChargeEffect, FragDreadBallLightningEffect, FragDreadOffsetProjEffect,
        FragDreadDivineCallEffect, FragDreadDivineBeamEffect, FragDreadKillZoneEffect];

    /// <summary>The kit one Sirus row plays. The body and the Gauntlet twin grant the whole list; the two standalone rows
    /// grant it minus the base meteor maze (they carry the 2/3-circle rows only) and append two effects of their own, so
    /// the kit has to be the row's own granted effects in the list's order rather than the list itself. The throne grants
    /// nothing and plays the controller's kit, which is why it keeps the whole list instead of an empty one.</summary>
    static int[] SirusKit(MonsterCatalog.Variety variety) =>
        IsSirusSeated(variety) ? SirusEffects
        : [.. SirusEffects.Where(effect => variety.GrantedEffects?.Contains(effect) == true)];

    internal static int[] EffectsFor(MonsterCatalog.Variety variety) =>
        IsSirus(variety) ? SirusKit(variety)
        : IsElder(variety) ? ElderEffects
        : IsShaperUberElder(variety) ? ShaperUberElderEffects
        : IsShaper(variety) ? ShaperEffects
        : IsInfiniteHunger(variety) ? HungerEffects
        : IsBlackStar(variety) ? BlackStarEffects
        : IsEaterOfWorlds(variety) ? EaterEffects
        : IsSearingExarch(variety) ? ExarchEffects
        : IsMaven(variety) ? MavenEffects
        : IsMavenBrain(variety) ? MavenBrainEffects
        : IsNeglect(variety) ? NeglectEffects
        : IsFearUber(variety) ? FearUberEffects
        : IsFear(variety) ? FearEffects
        : IsDread(variety) ? DreadEffects
        : IsFragmentOfNeglect(variety) ? FragNeglectEffects
        : IsFragmentOfFear(variety) ? FragFearEffects
        : IsFragmentOfDread(variety) ? FragDreadEffects
        : ShaperEffects;

    /// <summary>Sirus needs a band of his own: the client registers every variety's granted effects at `0x4000 + index`
    /// itself, and his list is 36 long, so `0x4020..0x4043` would run into the client's own `0x4020..0x4023` (its
    /// entries 32-35) and into Infinite Hunger's band. `0x4200` is free: above the bands, above the blight towers'
    /// `0x4100+`, below the combo children's `0x4400+`. The controller itself casts through `Sirus.Native` at
    /// `0x4000 + index`, which is the client's own registration; this band only serves the throne and the kit table.</summary>
    internal static ushort SkillBaseFor(MonsterCatalog.Variety variety) =>
        IsShaper(variety) ? (ushort)0x4000
        : IsElder(variety) ? (ushort)0x4010
        : IsSirus(variety) ? (ushort)0x4200
        : IsInfiniteHunger(variety) ? (ushort)0x4040
        : IsBlackStar(variety) ? (ushort)0x4050
        : IsEaterOfWorlds(variety) ? (ushort)0x4060
        : IsSearingExarch(variety) ? (ushort)0x4070
        : IsMaven(variety) ? (ushort)0x4080
        : IsMavenBrain(variety) ? (ushort)0x4090
        : IsNeglect(variety) ? (ushort)0x40A0
        : IsFear(variety) ? (ushort)0x4100   // 23 effects: past the sixteen of the 0x40B0 slot
        : IsDread(variety) ? (ushort)0x4120   // 28 effects: past the sixteen of the 0x40C0 slot and Fear's 0x4100..0x4116
        : IsFragmentOfNeglect(variety) ? (ushort)0x40D0
        : IsFragmentOfFear(variety) ? (ushort)0x40E0
        : IsFragmentOfDread(variety) ? (ushort)0x40F0
        : (ushort)0x4000;

    /// <summary>The skill id the client's actor uses for one of the boss's effects.</summary>
    internal static ushort Skill(MonsterCatalog.Variety variety, int effect)
    {
        var effects = EffectsFor(variety);
        int index = Array.IndexOf(effects, effect);
        return (ushort)(SkillBaseFor(variety) + (index >= 0 ? index : effects.Length + 1));
    }

    /// <summary>The actor's skill list: every effect the controller can play, so that the client owns the clip a 0x1ab
    /// action names.</summary>
    internal static IReadOnlyList<GrantedSkill>? SkillsFor(Player player, MonsterCatalog.Variety variety, int level,
        MonsterAttack attack)
    {
        if (!IsBoss(variety)) return null;
        var catalog = Game.SkillsFor(player);
        var effects = EffectsFor(variety);
        return [.. effects.Select(effect =>
        {
            var use = Attack(player, variety, level, effect, attack);
            int effectLevel = effect is BulletHellEffect or BulletHellUberPhase1Effect or BulletHellUberPhase2Effect
            or BulletHellUberPhase3Effect or BulletHellUberElderEffect or AcceleratingProjectilesEffect
            ? catalog.MonsterEffectLevel(effect, level) : level;
            return catalog.FindByRow(Skill(variety, effect), effect, effectLevel,
                SkillStatsFor(player, variety, level, effect, use));
        }).OfType<GrantedSkill>()];
    }

    internal static IReadOnlyList<(uint, int)> SkillStatsFor(Player player, MonsterCatalog.Variety variety, int level,
        int effect, MonsterAttack use)
    {
        var catalog = Game.SkillsFor(player);
        var own = WithBehaviourVariation(player, effect, use.SkillStats()).ToList();
        int effectLevel = effect is BulletHellEffect or BulletHellUberPhase1Effect or BulletHellUberPhase2Effect
            or BulletHellUberPhase3Effect or BulletHellUberElderEffect or AcceleratingProjectilesEffect
            ? catalog.MonsterEffectLevel(effect, level) : level;
        var raw = catalog.EffectStats(effect, effectLevel);
        int Get(uint key) => raw.FirstOrDefault(s => s.Item1 == key).Item2;
        if (Get(Stat.BaseSkillEffectDuration) is > 0 and int dur && own.All(s => s.Item1 != Stat.SkillEffectDuration))
            own.Add((Stat.SkillEffectDuration, dur));
        if (Get(Stat.BaseSecondarySkillEffectDuration) is > 0 and int secDur
            && own.All(s => s.Item1 != Stat.SecondarySkillEffectDuration))
            own.Add((Stat.SecondarySkillEffectDuration, secDur));
        if (effect is BulletHellEffect or BulletHellUberPhase1Effect or BulletHellUberPhase2Effect
            or BulletHellUberPhase3Effect or BulletHellUberElderEffect)
        {
            int count = Math.Max(1, use.Projectile?.Count ?? BulletHellCount(player, effect, level));
            own.RemoveAll(s => s.Item1 is Stat.TotalNumberOfProjectilesToFire or Stat.VirtualTotalNumberOfProjectiles);
            own.Add((Stat.TotalNumberOfProjectilesToFire, count));
            own.Add((Stat.VirtualTotalNumberOfProjectiles, count));
        }
        // ShaperProjectile (0x143310e50) spawns its three native orbs on spellcast2 contacts (0x1419f16a0 -> 0x141ba73c0
        // -> 0x141ba7c30 -> vt+0x5f0 0x141ba8b00) only when virtual_total_number_of_projectiles (19275) is non-zero.
        if (effect == AcceleratingProjectilesEffect)
        {
            int count = Get(Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount ? fixedCount
                : Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles)
                    + Get(Stat.NumberOfAdditionalArrows);
            count = Math.Max(1, count);
            own.Add((Stat.TotalNumberOfProjectilesToFire, count));
            own.Add((Stat.VirtualTotalNumberOfProjectiles, count));
            own.Add((Stat.TotalNumberOfArrowsToFire, count));
            own.Add((Stat.VirtualTotalNumberOfArrows, count));
        }
        var taken = own.Select(s => s.Item1).Concat(MonsterSkillStatsNotSent).ToHashSet();
        foreach (var s in raw)
            if (!taken.Contains(s.Item1)) own.Add(s);
        return own;
    }

    static readonly Dictionary<int, (double Min, double Max)> SirusFractions = new()
    {
        [SirusBeamBlastEffect] = (0.8, 1.2),
        [SirusCorridorBlastEffect] = (1.6, 2.4),
        [SirusCircleMazeEffect] = (1.2, 1.8),
        [SirusCircleMaze2Effect] = (1.2, 1.8),
        [SirusCircleMaze3Effect] = (1.2, 1.8),
        [SirusCircleMaze4Effect] = (1.2, 1.8),
        [SirusCircleMaze5Effect] = (1.2, 1.8),
        [SirusCloneBeamEffect] = (1.6, 2.4),
        [SirusMultiBeamEffect] = (1.6, 2.4),
        [SirusMultiBeam2Effect] = (1.6, 2.4),
        [SirusMeteorEffect] = (1.6, 2.4),
        [SirusMeteorGroundEffect] = (0.4, 0.6),
        [SirusBeamBombEffect] = (0.8, 1.2),
    };

    internal static DamagePacket SirusDamage(int effect, int min, int max)
    {
        var (low, high) = SirusFractions.GetValueOrDefault(effect, (1.0, 1.0));
        return DamagePacket.Of(DamageType.Physical,
            new DamageRange((int)Math.Floor(min * low), (int)Math.Ceiling(max * high)));
    }

    internal static MonsterAttack Attack(Player player, MonsterCatalog.Variety variety, int level, int effect,
        MonsterAttack? swing = null)
    {
        var catalog = Game.SkillsFor(player);
        var (min, max) = Monsters.BaseDamage(variety, (byte)Math.Clamp(level, 1, 100)) ?? (1, 1);
        bool melee = effect == BasicEffect(variety) && MeleeLike(variety);
        // The skill's own stats: its physical-to-fire conversion (GAZAngerBurningGroundSlam 60%), its ailments
        // (chance_to_scorch_%, always_ignite) and Crush (GAZAngerStomp's chance_to_crush_on_hit_% 100), as BossKits.AttackFor
        // hands a kit skill's to the incoming-hit path. Read before the damage so the skill's own
        // active_skill_damage_+%_final can scale the fallback hit.
        int effectLevel = effect is BulletHellEffect or BulletHellUberPhase1Effect or BulletHellUberPhase2Effect
            or BulletHellUberPhase3Effect or BulletHellUberElderEffect or AcceleratingProjectilesEffect
            ? catalog.MonsterEffectLevel(effect, level) : level;
        var stats = catalog.EffectStats(effect, effectLevel);
        int Get(uint name)
        {
            foreach (var (key, value) in stats) if (key == name) return value;
            return 0;
        }
        var damage = catalog.HitDamage(effect, effectLevel);
        if (IsSirus(variety)) damage = SirusDamage(effect, min, max);
        else if (damage.MaxTotal <= 0 && effect is not (CelestialBeamEffect or SiphonEffect or SuperSiphonEffect or FearGigaBeamEffect))
        {
            // A skill the tables give no damage still carries its own multiplier: AtlasBossFlickerSlam (6091) has
            // active_skill_damage_+%_final 200 on its GrantedEffectStatSetsPerLevel row GemLevel 1 and 400 from
            // GemLevel 2 on. PickLevel takes the highest row at or below the boss's level, so every real boss level
            // (2..100) resolves to 400 and its fallback physical hit is ×5 of the variety's base; only a level-1 boss
            // lands on 200 and ×3.
            damage = DamagePacket.Of(DamageType.Physical, min, max);
            int morePct = Get(Stat.ActiveSkillDamagePlusPctFinal);
            if (morePct != 0) damage = damage.Scale(Math.Max(0, 1 + morePct / 100.0));
        }
        double seconds = melee ? Math.Max(0.3, variety.AttackMs / 1000.0) : Math.Max(0.3, catalog.CastTimeMs(effect) / 1000.0);
        double reach = melee ? variety.AttackRange : 45;
        if (melee && swing is not null) return swing with { SkillId = Skill(variety, effect), Scripted = true };
        var projectile = ProjectileFor(player, effect, effectLevel);
        // action_attack_or_cast_time_uses_animation_length: the client plays the clip at its own length, not the
        // GrantedEffects cast time, and takes the actor's next order only once it has ended: an order sent sooner (the
        // orb summon 3.56 s into Fear's 3.93 s ice_groundpound_01) was dropped and the boss stood in its pose while the
        // server played on (live 2026-12-02, 16:48). The swing's busy time and its contact (Seconds × the clip's contact
        // fraction) follow the clip.
        // The memory bosses' clips hold the actor to their end whatever the stat says (AngerBossGigaBeam lacks it and
        // its 7.87 s tendril_attack_02 dropped the orders sent at 4.2 s).
        if ((Get(Stat.ActionAttackOrCastTimeUsesAnimationLength) != 0 || IsFear(variety) || IsDread(variety)
                || effect is CelestialBeamEffect or AcceleratingProjectilesEffect)
            && SkillCatalog.EffectAnimationName(effect) is { Length: > 0 } animation
            && catalog.MonsterContactPool(variety.Id, animation) is { Length: > 0 } pool)
            seconds = pool.Max(clip => clip.LengthMs) / 1000.0;
        if (Get(Stat.BasePhysicalDamagePctToConvertToFire) is > 0 and var toFire)
            damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, toFire));
        return new MonsterAttack(Skill(variety, effect), seconds, reach, damage)
        {
            Spell = catalog.IsSpell(effect),
            Scripted = true,
            Ranged = projectile is not null,
            Projectile = projectile,
            // The granted effect this attack is, and the effect whose rig contact a projectile release selects.
            Effect = effect,
            ReleaseEffect = projectile is null ? null : effect,
            Ailments = IncomingAilmentSettings(Get),
            // voll_slam_damage_+%_final_at_centre (GABenevolenceTeleSlam 100): more damage in the area's inner third.
            DamageMoreAtAreaCentre = Get(Stat.VollSlamDamagePlusPctFinalAtCentre),
            // Only a certain Crush or Hinder: the hit-debuff list has no chance roll.
            HitDebuffs = [.. Get(Stat.ChanceToCrushOnHitPct) >= 100
                ? [new MonsterDebuffSpec(CrushedBuffRow, new Dictionary<uint, int> { [Stat.BaseAdditionalPhysicalDamageReductionPct] = -CrushReductionPct },
                    CrushSeconds)]
                : Array.Empty<MonsterDebuffSpec>(),
                .. Get(Stat.SpellsChanceToHinderOnHitPct) >= 100 ? [HinderOnHit] : Array.Empty<MonsterDebuffSpec>()],
        };
    }

    /// <summary>Hinder on the player (ReminderTextHinder: 4 seconds, 30% reduced Movement Speed; BuffDefinitions 505).</summary>
    internal static MonsterDebuffSpec HinderOnHit { get; } =
        new(HinderedBuffRow, new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -30 }, HinderSeconds);

    /// <summary>The length of the clip the variety plays for <paramref name="effect"/> (the longest of its
    /// GrantedEffects.Animation pool in monster_contact_clips), or null without data.</summary>
    internal static double? ClipSeconds(Player player, MonsterCatalog.Variety variety, int effect) =>
        SkillCatalog.EffectAnimationName(effect) is { Length: > 0 } animation
        && Game.SkillsFor(player).MonsterContactPool(variety.Id, animation) is { Length: > 0 } pool
            ? pool.Max(clip => clip.LengthMs) / 1000.0 : null;

    /// <summary>When the clip the variety plays for <paramref name="effect"/> lands its contact, as a fraction of the
    /// action (its GrantedEffects.Animation pool's first clip in monster_contact_clips), or null without one.</summary>
    internal static double? ContactFraction(Player player, MonsterCatalog.Variety variety, int effect) =>
        SkillCatalog.EffectAnimationName(effect) is { Length: > 0 } animation
        && Game.SkillsFor(player).MonsterContactPool(variety.Id, animation) is [{ ContactFraction: double fraction }, ..]
            ? fraction : null;

    /// <summary>How many projectiles one Bullet Hell nova creates: the skill's own count stats at the monster's level
    /// (the normal 6111 yields 12; the Uber rows 6112-6115 carry their own).</summary>
    static int BulletHellCount(Player player, int effect, int level)
    {
        var catalog = Game.SkillsFor(player);
        var stats = catalog.EffectStats(effect, catalog.MonsterEffectLevel(effect, level));
        int Get(uint key) => stats.FirstOrDefault(s => s.Item1 == key).Item2;
        int count = Get(Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount
            ? fixedCount
            : Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles)
                + Get(Stat.NumberOfAdditionalArrows);
        return Math.Max(1, count);
    }

    internal static SkillCatalog.MonsterProjectileInfo? ProjectileFor(Player player, int effect, int level = 1) => effect switch
    {
        BulletHellEffect or BulletHellUberPhase1Effect or BulletHellUberPhase2Effect
            or BulletHellUberPhase3Effect or BulletHellUberElderEffect
            => BulletHellShot with { Count = BulletHellCount(player, effect, level) },
        AcceleratingProjectilesEffect => ShaperAcceleratingShot,
        DoomProjectileEffect => DoomShot,
        BlackStarCometBarrageEffect => BlackStarCometShot,
        ExarchFireWallEffect => ExarchFireWallShot,
        MavenProjectileEffect => MavenBasicShot,
        MavenColdCannonEffect => MavenColdShot,
        MavenSuperFireEffect => MavenSuperFireShot,
        BrainProjBlastEffect => BrainBlastShot,
        BrainLargeBarrageEffect => BrainLargeShot,
        BrainSmallBarrageEffect => BrainSmallShot,
        BrainDecelProjEffect => BrainDecelShot,
        NeglectAccelProjEffect => NeglectReflectedShot,
        FearFissureProjEffect => FearSpearShot,
        FearSpearThrowEffect or FearSpearThrowLowLifeEffect or FearSpearThrowUberEffect or FearSpearThrowLowLifeUberEffect
            => FearChargedSpearShot,
        DreadCentipedeEffect => DreadCentipedeShot,
        DreadLightningProjEffect => DreadLightningShot,
        DreadFireProjEffect => DreadFireShot,
        DreadColdProjEffect => DreadColdShot,
        DreadChaosProjEffect => DreadChaosShot,
        FragNeglectDeathProjEffect => FragNeglectDeathShot,
        FragFearShieldShardsEffect => FragFearShardsShot,
        FragFearExplosiveArrowEffect => FragFearArrowShot,
        FragDreadOffsetProjEffect => FragDreadProjShot,
        FragDreadSuperProjEffect => FragDreadSuperShot,
        _ => Game.SkillsFor(player).MonsterProjectile(effect),
    };

    internal static DamagePacket DamageOverTime(Player player, int effect, int level)
    {
        var stats = Game.SkillsFor(player).EffectStats(effect, level);
        int Get(uint name)
        {
            foreach (var (id, value) in stats) if (id == name) return value;
            return 0;
        }
        var packet = DamagePacket.Empty;
        foreach (var (type, name) in new[]
        {
            (DamageType.Physical, Stat.BasePhysicalDamageToDealPerMinute),
            (DamageType.Fire, Stat.BaseFireDamageToDealPerMinute),
            (DamageType.Cold, Stat.BaseColdDamageToDealPerMinute),
            (DamageType.Lightning, Stat.BaseLightningDamageToDealPerMinute),
            (DamageType.Chaos, Stat.BaseChaosDamageToDealPerMinute),
        })
        {
            double perSecond = Get(name) / 60.0;
            if (perSecond < 1) continue;
            packet = packet.Add(type, new DamageRange(Math.Floor(perSecond), Math.Ceiling(perSecond)));
        }
        return packet;
    }

    // Per-player active pinnacle boss debuffs and Zana protection bubble (O(1) on PlayerStats hot path).
    internal sealed class PlayerEffectState
    {
        public bool ZanaBubble;
        public int HungerDrowningStacks;
        public int SolarFlareStacks;
        public int AstralAvalancheStacks;
        public bool MavenNoRegenActive;
        public double MavenNoRegenUntil;
        public bool OnSearingRune;
        public double SearingRuneUntil;
        public bool EaterDrowning;
        /// <summary>In an Incarnation of Fear's orb: zangerboss_orb_degen's cannot_recover_life and no_energy_shield_recovery.</summary>
        public bool FearOrbFire;
        public int InescapableDoomStacks;
    }

    static readonly Store<Player, PlayerEffectState> PlayerEffects = new();

    internal static PlayerEffectState EffectsOf(Player player) => PlayerEffects.GetValue(player, _ => new());

    internal static Dictionary<uint, int> PlayerStats(Player player, Dictionary<uint, int> sources)
    {
        if (!PlayerEffects.TryGetValue(player, out var state)) return sources;
        double now = AreaTime(player);
        if (state.ZanaBubble)
            sources[Stat.BaseCannotBeDamaged] = sources.GetValueOrDefault(Stat.BaseCannotBeDamaged) + 1;
        if (state.HungerDrowningStacks > 0)
        {
            int stacks = Math.Min(state.HungerDrowningStacks, 20);
            sources[Stat.ActionSpeedMinusPct] = sources.GetValueOrDefault(Stat.ActionSpeedMinusPct) + stacks * 2;
            sources[Stat.MovementVelocityPlusPct] = sources.GetValueOrDefault(Stat.MovementVelocityPlusPct) - stacks * 2;
        }
        if (state.SolarFlareStacks > 0)
            sources[Stat.BaseFireDamageResistancePct] = sources.GetValueOrDefault(Stat.BaseFireDamageResistancePct) - Math.Min(state.SolarFlareStacks, 15) * 3;
        if (state.AstralAvalancheStacks > 0)
            sources[Stat.BaseColdDamageResistancePct] = sources.GetValueOrDefault(Stat.BaseColdDamageResistancePct) - Math.Min(state.AstralAvalancheStacks, 15) * 3;
        if (state.MavenNoRegenUntil > now)
        {
            sources[Stat.LifeRegenerationRatePlusPct] = sources.GetValueOrDefault(Stat.LifeRegenerationRatePlusPct) - 100;
            sources[Stat.EnergyShieldRegenerationRatePlusPct] = sources.GetValueOrDefault(Stat.EnergyShieldRegenerationRatePlusPct) - 100;
        }
        if (state.OnSearingRune)
        {
            sources[Stat.CannotRecoverLife] = sources.GetValueOrDefault(Stat.CannotRecoverLife) + 1;
            sources[Stat.NoEnergyShieldRecovery] = sources.GetValueOrDefault(Stat.NoEnergyShieldRecovery) + 1;
        }
        if (state.SearingRuneUntil > now)
        {
            sources[Stat.BaseMaximumFireDamageResistancePct] = sources.GetValueOrDefault(Stat.BaseMaximumFireDamageResistancePct) - 5;
            sources[Stat.TravelSkillCooldownSpeedPlusPctFinalFromFireRune] = -50;
        }
        if (state.InescapableDoomStacks > 0)
            sources[Stat.BaseDamageTakenPlusPct] = sources.GetValueOrDefault(Stat.BaseDamageTakenPlusPct)
                + 5 * state.InescapableDoomStacks;
        if (state.EaterDrowning)
            sources[Stat.MovementVelocityPlusPct] = sources.GetValueOrDefault(Stat.MovementVelocityPlusPct) - 35;
        if (state.FearOrbFire)
        {
            sources[Stat.CannotRecoverLife] = sources.GetValueOrDefault(Stat.CannotRecoverLife) + 1;
            sources[Stat.NoEnergyShieldRecovery] = sources.GetValueOrDefault(Stat.NoEnergyShieldRecovery) + 1;
        }
        return sources;
    }

    /// <summary>The Incarnations' uniques (world.db <c>drop_boss_items</c>): the rows noted "guaranteed unique" are the
    /// shares of the one unique a kill drops (poewiki: Fear's Servant of Decay 50%, The Unseen Hue 37%, ...; Dread's
    /// Bonemeld 55%, The Dark Monarch 35%, ...); any other unique row with a chance rolls by itself (Bound By Destiny
    /// 10%). ItemDrops.BossDrops leaves rows with a chance to such handlers and rolls the boss's currency, gem and
    /// Astrolabe rows.</summary>
    sealed record IncarnationDropTable(DropDataProvider.Snapshot Source, string BossId, (string Item, double Weight)[] Guaranteed,
        (string Item, double Chance)[] Extra);
    static IncarnationDropTable? _fearDrops, _uberFearDrops, _dreadDrops, _uberDreadDrops;

    static IncarnationDropTable IncarnationDrops(DropDataProvider.Snapshot snapshot, string bossId, ref IncarnationDropTable? cache)
    {
        if (Volatile.Read(ref cache) is { } cached && ReferenceEquals(cached.Source, snapshot) && cached.BossId == bossId) return cached;
        List<(string, double)> guaranteed = [], extra = [];
        if (!snapshot.Bosses.TryGetValue(bossId, out var boss) || boss.Enabled)
            foreach (var row in snapshot.BossItems.Values)
            {
                if (row.BossId != bossId || row.ItemKind != "unique" || (row.OverrideChance ?? row.Chance) is not (> 0 and var chance))
                    continue;
                if (row.Notes?.StartsWith("guaranteed unique", StringComparison.Ordinal) == true) guaranteed.Add((row.ItemId, chance));
                else extra.Add((row.ItemId, Math.Min(1, chance)));
            }
        var table = new IncarnationDropTable(snapshot, bossId, [.. guaranteed], [.. extra]);
        Volatile.Write(ref cache, table);
        return table;
    }

    static void AddIncarnationUnique(DropRoll drop, UniqueCatalog? uniques, string name, Random random)
    {
        if (uniques?.Find(name) is not { } def || def.Name != name) return;
        int bonus = def.EncounterItemLevelBonus ?? ItemDrops.ItemLevelBonus(MonsterRarity.Unique);
        byte itemLevel = (byte)Math.Clamp(drop.Monster.Level + (long)bonus, 1, 100);
        if (uniques.Create(def with { ItemLevel = itemLevel }, random) is { } item)
            drop.Made.Add(item with { Identified = false });
    }

    /// <summary>GameEvents.Drops: the Incarnations of Fear's and Dread's uniques on their kills (the gauntlet's ones
    /// drop their own Incarnation's), and Dread's Memory Strand equipment.</summary>
    internal static void Drops(DropRoll drop)
    {
        var current = DropDataProvider.Default.Current;
        bool dread = drop.Monster.VarietyId is DreadBoss or DreadBossGauntlet or DreadBossUber or DreadBossUberGauntlet;
        var table = drop.Monster.VarietyId switch
        {
            FearBoss or FearBossGauntlet => IncarnationDrops(current, FearBoss, ref _fearDrops),
            FearBossUber or FearBossUberGauntlet => IncarnationDrops(current, FearBossUber, ref _uberFearDrops),
            DreadBoss or DreadBossGauntlet => IncarnationDrops(current, DreadBoss, ref _dreadDrops),
            DreadBossUber or DreadBossUberGauntlet => IncarnationDrops(current, DreadBossUber, ref _uberDreadDrops),
            _ => null,
        };
        if (table is null) return;
        var uniques = UniquesFor(drop.Player);
        var random = AreaRng(drop.Player);
        double total = table.Guaranteed.Sum(u => u.Weight);
        if (total > 0)
        {
            double pick = random.NextDouble() * total;
            string chosen = table.Guaranteed[^1].Item;
            foreach (var (item, weight) in table.Guaranteed)
            {
                if (pick < weight) { chosen = item; break; }
                pick -= weight;
            }
            AddIncarnationUnique(drop, uniques, chosen, random);
        }
        foreach (var (item, chance) in table.Extra)
            if (random.NextDouble() < chance) AddIncarnationUnique(drop, uniques, item, random);
        if (!dread) return;
        // poewiki lists "Memory Strand items" among Dread's drops (no odds): the kill's own equipment, not unique or
        // corrupted, carries 1-3 strands (every piece: chosen), as Voidstone rewards' equipment does.
        drop.Changes.Add((d, rng) =>
        {
            var type = d.Type;
            bool equipment = type.Components.Contains("Weapon") || type.Components.Contains("Armour")
                || type.Class is "Amulet" or "Ring" or "Belt" or "Quiver";
            return equipment && d.Item.Rarity != ItemRarity.Unique && !d.Item.Corrupted && d.Item.MemoryStrands == 0
                ? [d with { Item = d.Item with { MemoryStrands = (byte)rng.Next(1, 4) } }]
                : [d];
        });
    }

    internal static void ClearPlayerEffects(Player player)
    {
        if (!PlayerEffects.TryGetValue(player, out var state)) return;
        state.ZanaBubble = false;
        state.HungerDrowningStacks = 0;
        state.SolarFlareStacks = 0;
        state.AstralAvalancheStacks = 0;
        state.MavenNoRegenActive = false;
        state.MavenNoRegenUntil = 0;
        state.OnSearingRune = false;
        state.SearingRuneUntil = 0;
        state.EaterDrowning = false;
        state.FearOrbFire = false;
        state.InescapableDoomStacks = 0;
        if (player.Closed) return;
        foreach (ushort row in new[] { ZanaBubbleBuffRow, HungerDrowningRow, BlackStarSunlightRow, BlackStarMoonlightRow,
            MavenPunishmentRow, MavenMemoryGameDegenRow, ExarchSearingRuneRow, ExarchCauterisedRow, EaterDrowningRow,
            EaterLivewireRow, EaterLaserRow, DreadTraumaRow, NeglectBeamDebuffRow, FearBeamDebuffRow, FearOrbFireRow })
            player.Area.Buffs.ClearRow(player.Id, row);
    }

    /// <summary>Clears Atlas effect state only for players currently in <paramref name="area"/>, so stopping one area's
    /// encounter never strips debuffs or shields from unrelated active areas.</summary>
    internal static void ClearAreaPlayerEffects(GameArea area)
    {
        foreach (var pair in PlayerEffects)
            if (ReferenceEquals(pair.Key.Area, area)) ClearPlayerEffects(pair.Key);
    }

    /// <summary>Clears every player's Atlas effect state on module unload; the per-player store itself is emptied by
    /// <see cref="RuleTables.Empty"/> afterwards.</summary>
    internal static void ClearAllPlayerEffects()
    {
        foreach (var pair in PlayerEffects) ClearPlayerEffects(pair.Key);
    }

    internal static IDisposable CleanupOnUnload() => new UnloadCleanup();

    sealed class UnloadCleanup : IDisposable
    {
        public void Dispose() => ClearAllPlayerEffects();
    }

    internal static AtlasBossFight CreateFight(uint id, SpawnedMonster monster, Player player, MonsterCatalog.Variety variety) =>
        IsSirus(variety) ? new SirusFight(id, monster, player)
        : IsShaper(variety) ? new ShaperFight(id, monster, player)
        : IsElder(variety) ? new ElderFight(id, monster, player)
        : IsInfiniteHunger(variety) ? new InfiniteHungerFight(id, monster, player)
        : IsBlackStar(variety) ? new BlackStarFight(id, monster, player)
        : IsEaterOfWorlds(variety) ? new EaterOfWorldsFight(id, monster, player)
        : IsSearingExarch(variety) ? new SearingExarchFight(id, monster, player)
        : IsMaven(variety) ? new MavenFight(id, monster, player)
        : IsMavenBrain(variety) ? new MavenBrainFight(id, monster, player)
        : IsNeglect(variety) ? new NeglectFight(id, monster, player)
        : IsFear(variety) ? new FearFight(id, monster, player)
        : IsDread(variety) ? new DreadFight(id, monster, player)
        : IsFragmentOfNeglect(variety) ? new FragmentOfNeglectFight(id, monster, player)
        : IsFragmentOfFear(variety) ? new FragmentOfFearFight(id, monster, player)
        : new FragmentOfDreadFight(id, monster, player);

    internal static string? EffectName(int effect)
    {
        lock (EffectNames)
            if (EffectNames.TryGetValue(effect, out string? known)) return known;
        var table = GameServer.Core.ClientTables.TableOrNull("GrantedEffects");
        if (table is null) return null;
        string? name = table.Row(effect)?.TextOrNull("Id");
        lock (EffectNames) EffectNames[effect] = name;
        return name;
    }

    static readonly Dictionary<int, string?> EffectNames = [];

    internal static IReadOnlyList<string> ActorSkillNames(Player player, uint id) =>
        player.Area.Monsters.TryGetValue(id, out var monster)
            ? [.. monster.SkillIds.Select(s => EffectName(s.Effect)).OfType<string>()]
            : [];

    internal static int EffectByName(SpawnedMonster monster, string action)
    {
        foreach (var (effect, _) in monster.SkillIds)
            if (string.Equals(EffectName(effect), action, StringComparison.OrdinalIgnoreCase)) return effect;
        if (int.TryParse(action, out int row) && monster.SkillIds.Any(s => s.Effect == row)) return row;
        return -1;
    }

    internal static async Task<bool> ActorAction(Player player, uint id, string action)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var monster)) return false;
        if (monster.Dead || monster.Life == 0 || !CurrentGameWork || InGracePeriod(player)) return false;
        int effect = EffectByName(monster, action);
        if (effect < 0) return false;
        ushort skillId = 0;
        foreach (var (e, s) in monster.SkillIds)
            if (e == effect) { skillId = s; break; }
        if (skillId == 0) return false;
        var attack = new MonsterAttack(skillId, 1, Math.Max(20, monster.Attack?.Range ?? 20), DamagePacket.Empty)
            { Spell = Game.SkillsFor(player).IsSpell(effect), Scripted = true, NoContact = true };
        int generation = Interlocked.Increment(ref monster.ActionGeneration);
        bool played = await MonsterSwingCore(player, id, monster, generation, attack);
        if (played)
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({monster.Label}) plays {action} (skill 0x{skillId:x4})");
        return played;
    }
}

/// <summary>The area's Atlas fights as the host's encounter object: the scan, one bind pass over the viewers and one
/// step per fight. The authored <see cref="AtlasBossFight"/> subclasses are unchanged; the fight dictionary lives here
/// instead of a per-instance static store.</summary>
internal sealed class AtlasEncounters : IEncounter
{
    readonly EncounterContext context;
    readonly Dictionary<uint, AtlasBossFight> fights = [];

    public AtlasEncounters(EncounterContext context) => this.context = context;

    public bool NeedsBind => false;

    public Task Bind(Player viewer) => Task.CompletedTask;

    public async Task Step(Player runner, double now)
    {
        if (!runner.Connection.PlayerSent || runner.Closed || runner.LeavingArea) return;
        // AtlasBossController is exactly IsBoss && !Sirus.IsActor; the old second branch added every other
        // IsBoss except the seated Sirus in his home arena. One IsBoss check is equivalent and skips the
        // per-monster RuleTable lookup. The list and viewers are allocated only when a boss is found.
        List<(uint Id, SpawnedMonster Monster)>? found = null;
        foreach (var (id, monster) in runner.Area.Monsters)
        {
            var variety = monster.Variety;
            if (!AtlasBosses.IsBoss(variety)) continue;
            if (global::Sirus.IsActor(variety) && runner.Layout.Id == global::Sirus.Area
                && variety?.Id is global::Sirus.Body or global::Sirus.Throne) continue;
            (found ??= []).Add((id, monster));
        }
        if (found is null && fights.Count == 0) return;
        var viewers = found is null ? null : CampaignBossHelpers.ActivePlayers(runner);
        if (found is not null)
            foreach (var (id, monster) in found)
                await TickFight(runner, id, monster, now, viewers);
    }

    public Task Leaving(Player player)
    {
        AtlasBosses.ClearPlayerEffects(player);
        // A later re-entry is a new stay: Bind must send its own bar again.
        foreach (var fight in fights.Values.ToArray()) fight.Unbind(player);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        foreach (var fight in fights.Values) fight.Stop();
        fights.Clear();
        AtlasBosses.ClearAreaPlayerEffects(context.Area);
    }

    async Task TickFight(Player player, uint id, SpawnedMonster monster, double now, Player[]? viewers = null)
    {
        if (!fights.TryGetValue(id, out var fight))
        {
            var variety = monster.Variety!;
            fight = AtlasBosses.CreateFight(id, monster, player, variety);
            fights[id] = fight;
            Console.WriteLine($"[gateway] {player.Connection.Remote} 0x{id:x} {variety.Name ?? variety.Id} "
                + $"({variety.Id}, level {monster.Level}, life {monster.MaxLife}): fight started, "
                + $"{(Game.IsMonsterRunner(player) ? "its steps run here" : "another connection runs its steps")}");
        }
        try
        {
            foreach (var viewer in viewers ?? CampaignBossHelpers.ActivePlayers(player))
                await fight.Bind(viewer);
            if (Game.IsMonsterRunner(player)) await fight.Step(player, now);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {monster.Variety!.Id} 0x{id:x} step failed: {ServerLog.Describe(ex)}");
        }
    }
}
