using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using Rules = global::Game;

namespace GameServer.Modules.Game;

/// <summary>The game's rules: gives the framework its <see cref="IGameLogic"/>.</summary>
public sealed class GameModule : IModule, IDisposable
{
    /// <summary>
    /// Builds, when the module loads, the catalogues every first login and first arrival reads (the stash rules, gems,
    /// monster contacts, life tables, golem scaling, the room index, the hideouts). Each is built on first use otherwise,
    /// which was while the first player after a start waited: about 3 s of server time on the first login (2026-11-17).
    /// A catalogue that cannot be built here is left for its first use, which reports why as it always did.
    /// </summary>
    static void WarmCatalogues()
    {
        try
        {
            Program.Items.Warm();
            Program.Skills.Warm();
            Rules.Monsters.Warm();
            Rules.GolemData.Warm();
            AreaPopulation.Warm();
            _ = HideoutCatalog.Hideouts;
            _ = CharacterAudioCatalog.Default;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or KeyNotFoundException or InvalidOperationException)
        {
            Console.WriteLine($"[gateway] catalogues not built at startup, left for their first use: {e.Message}");
        }
    }

    internal static void RegisterRadiantFaithAndCosmeticEvents(string id)
    {
        GameEvents.PoolSources.Add(id, Rules.RadiantFaithPoolSources);
        // The arena barriers a fight gave a player go when the player leaves (ArenaBarriers); the Moment of Reverence's
        // standing walls are given to every player there, the fight over or not.
        GameEvents.PlayerLeaving.Add(id, ArenaBarriers.Leaving);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { global::Game.ClearMercenaryPestilentMark(player); return Task.CompletedTask; });
        GameEvents.AreaTick.Add(id, GameEvents.InArea(MemoryScene.Reverence.Area, ArenaBarriers.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(MemoryScene.Reverence.UberArea, ArenaBarriers.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => { Rules.RadiantFaithTick(player, Rules.AreaTime(player)); return Task.CompletedTask; }));
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.RadiantFaithLeaving(player); return Task.CompletedTask; });
        GameEvents.GroundItemAllocating.Add(id, Rules.AllocateDrop);
        GameEvents.AllocatedGroundItemReplay.Add(id, Rules.ReplayAllocatedCreate);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => Rules.ReleaseEndedAllocations(player)));
        GameEvents.CosmeticChanged.Add(id, change => change.IsSkillCosmetic ? Rules.RefreshSummonCosmetics(change.Player, change.GemHash) : Task.CompletedTask);
    }

    /// <summary>The end of an unload: the host disposes a module's entry after it stopped the module's lifetime, so the
    /// clean-ups that lifetime owns (the fights' CleanupOnUnload) have read the rule tables by now.</summary>
    public void Dispose()
    {
        Rules.ClearInstancePackCache();
        Rules.ForgetClaimedCharacters();
        Rules.ResetAchievementCache();
        Rules.RetirePactConditions();
        Rules.ClearReaveCounters();
        Rules.RemoveMonsterMarkersOnUnload();
        Rules.RemoveSeveredPartPropsOnUnload();
        Rules.RemoveMonsterAurasOnUnload();
        Rules.RemoveMonsterAegisOnUnload();
        Rules.RemoveMonsterArcticArmoursOnUnload();
        MonsterSkills.RemoveMonsterSelfBuffsOnUnload();
        MonsterSkills.RemoveMonsterTravelOnUnload();
        Rules.RemoveSharedMonsterTrapsOnUnload();
        Rules.RemoveTowerWarningsOnUnload();
        Rules.RemoveTentaclePortalsOnUnload();
        global::HunterCitadel.CleanupOnUnload();
        global::MavenArena.CleanupOnUnload();
        global::TowerPair.CleanupOnUnload();
        global::DistantMemory.CleanupOnUnload();
        Rules.RemoveHostileGroundsOnUnload();
        Rules.RemoveHostileVoidSphereHindersOnUnload();
        global::SyntheteMark.CleanupOnUnload();
        global::SyntheteVolatiles.CleanupOnUnload();
        global::ErsiVolatileRing.CleanupOnUnload();
        global::StagedAttack.CleanupOnUnload();
        global::TrialmasterTether.CleanupOnUnload();
        global::ErebixDarkness.CleanupOnUnload();
        Rules.RetireSpectreSpecialAuras();
        global::MonsterKitHooks.Clear();
        global::Game.ClearCorpseCleanupGuards();
        global::MtxStatisticTracking.Unload();
        global::Game.ClearAllLockstepPreFramesOnUnload();
        global::Game.FlushEnergyBladeIntentsOnUnload();
        global::MapStrongboxes.RetireWaves();
        global::MapEssences.RetireGroundZones();
        global::Game.RemoveArcaneNovaEffectsOnUnload();
        Rules.ReleaseUnshownSwingsOnUnload();
        global::Game.BugReports.RegisterHandlers(null, null);
        Rules.ClearAllHostileGroundsOnUnload();
        RuleTables.Empty();
    }

    /// <summary>This module's game data, built in a fixed order when it loads: before the Gateway listens, as the
    /// Gateway's own (WorldLoader). Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        global::Game.ResetLockstepPreFramesOnLoad();
        global::Game.ResetEnergyBladeIntentsOnLoad();
        Rules.ResetMonsterPartsOnLoad();
        // The catalogs the others read first. The HardMode data set waits for its first player (Rules.LoadHardModeData).
        Rules.LoadSettingsData();
        ModScaling.LoadClientTable();
        global::Game.LoadLeagueAreaIds();
        FxRules.LoadLocalStats();
        Rules.LoadGiversData();
        Rules.LoadEffectArtData();
        EffectRules.Validate(GameData.Current);
        // The catalogs the rules share (Settings.cs and the systems' own files), each after the ones it reads.
        Rules.Monsters = new();
        Rules.Packs = new();
        Rules.Cosmetics = new();
        Rules.Mtx = new();
        Rules.MtxEffects = new();
        Rules.Art = new();
        Rules.Uniques = new(Program.Items, implicitRolls: Program.Rolls);
        Rules.Essences = new(Program.Items, Program.Rolls);
        Rules.Drops = new(Program.Items, Program.Rolls, maps: Rules.MapDevices.Atlas, uniques: Rules.Uniques);
        Rules.AtlasPassiveNodes = new();
        Rules.TimelessJewels = new();
        Rules.OrdinaryPassives = new();
        Rules.Ascendancies = new();
        Rules.Descendancies = new();
        Rules.AscendancyRules = new(Rules.Ascendancies);
        Rules.Animations = new();
        Rules.Emerges = new();
        Rules.GolemData = new();
        Rules.SummonData = new();
        Rules.LoadSummonsData();
        Rules.LoadOwnedSummonsData();
        Rules.RampageData = new();
        Rules.Supports = new();
        Rules.LoadMinionSupportsData();
        Rules.LoadWornGrantedSkillsData();
        Rules.LoadPhasingData();
        Rules.LoadAlchemistsGeniusData();
        Rules.LoadUniqueFlaskBuffData();
        // The Heist rogue allies carry SectorEvents, which the client's create reads nothing for; the other types that
        // carry it (Kirac, the Sanctum NPC, Expedition, pirates, Delve) stay uncreatable.
        MonsterObject.AllowExtraFor("SectorEvents", "Metadata/Monsters/LeagueHeist/NPCAllies/NPCAlliesBase");
        Rules.LoadBuffCancelData();
        Rules.LoadDeathPenaltyData();
        Rules.LoadModuleWorldData();
        LeagueLockers.LoadGameData();
        global::MissionTrackers.LoadGameData();
        Rules.LoadMonsterModsData();
        Rules.LoadPassiveGrantedSkillsRulesData();
        // Combat, skills and projectiles.
        Rules.LoadOwnAurasData();
        global::SkillPoisonStats.LoadData();
        global::StationaryCollision.LoadStationaryCollisionData();
        Rules.LoadProjectilesData();
        Rules.LoadPlacedSkillsData();
        Rules.LoadTotemsRulesData();
        // Flasks.
        global::WardBreakEffects.LoadWardBreakEffectsData();
        Rules.LoadFlaskGroundsData();
        // Monsters.
        global::BossKits.LoadBossKitsData();
        global::BossMods.LoadBossModsData();
        global::IzaroSkills.LoadIzaroSkillsData();
        Rules.LoadMonsterContagionsData();
        Rules.LoadMonsterMinionsData();
        Rules.LoadInextricableFateData();
        Rules.LoadHostileGroundsData();
        global::MonsterSkills.LoadMonsterSkillsData();
        global::MonsterCombos.LoadMonsterCombosData();
        // Passives and the player.
        global::ClusterJewelLayout.LoadClusterJewelLayoutData();
        global::ClusterJewelStats.LoadClusterJewelStatsData();
        global::JewelPathEffects.LoadJewelPathEffectsData();
        global::ForbiddenTattoo.LoadForbiddenTattooData();
        global::JourneyMakanuiCatalogue.LoadJourneyMakanuiCatalogueData();
        global::TattooCatalogue.LoadTattooCatalogueData();
        // The world.
        global::MapSulphite.LoadMapSulphiteData();
        Rules.LoadQuestEngineData();
        Rules.LoadLocalCheckpointData();
        global::TourRecords.LoadTourRecordsData();
        global::MapEssenceCatalog.LoadGameData();
        global::MapEssences.LoadGameData();
        global::MapScarabBosses.LoadGameData();
        global::MapScarabContent.LoadGameData();
        global::MapScarabPacks.LoadGameData();
        global::MapTempests.LoadGameData();
        global::MapAmbushes.LoadGameData();
        global::MapWisps.LoadGameData();
        global::MapAllflame.LoadGameData();
        global::MapStatMonsters.LoadGameData();
        global::MapInfluence.LoadGameData();
        global::StrongboxCatalog.LoadGameData();
        global::StrongboxMods.LoadGameData();
        global::MapStrongboxes.LoadGameData();
        Rules.LoadCampaignCombatAreas();
        global::CampaignDoors.LoadGameData();
        global::PromenadeGarden.LoadGameData();
        global::CampaignChests.LoadGameData();
        global::VaalSideAreas.LoadGameData();
        global::MapVaultMechanism.LoadGameData();
        global::MalachaiEncounter.LoadGameData();
        global::WeaponIdentity.LoadGameData();
        global::GroundArt.LoadGameData();
        global::BeyondCatalog.LoadGameData();
        global::TormentCatalog.LoadGameData();
        global::HarbingerCatalog.LoadGameData();
        Rules.LoadEssenceAurasData();
        Rules.LoadEssenceSummonsData();
        Rules.LoadEssenceProjectiles();
        global::DominusEncounter.LoadProjectileOverrides();
        Rules.LoadRemnantAuraData();
        Rules.LoadSelfBuffSkillsData();
        Rules.LoadPactConditionData();
        Rules.LoadMapAreaStats();
        global::Game.LoadSynthesisPool();
        AtlasKeystoneMechanics.LoadGameData();
        Rules.LoadPauseData();
        global::Game.LoadSkillSpecificStatsData();
        Rules.LoadAchievementsData();
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        GameData.Validating.Add(module.Manifest.Id, EffectRules.Validate);
        LoadData();
        global::Game.BugReports.RegisterHandlers(
            static (player, request, ct) => BugReportService.Default.CaptureAsync(player, request, ct),
            static (player, id, ct) => BugReportService.Default.SubmitAsync(player, id, ct));
        global::MtxStatisticTracking.Register(module.Manifest.Id);
        module.Lifetime.Own(ModFxData.Install(module.Manifest.Id));
        module.Lifetime.Own(Rules.CleanupGrantsOnUnload());
        module.Lifetime.Own(Rules.CleanupRuleActionsOnUnload());
        module.Lifetime.Own(global::Game.CleanupIntervalRulesOnUnload());
        module.Lifetime.Own(MonsterModCatalog.HandOverHeld(global::Game.BerserkingModId));
        module.Lifetime.Own(ArenaBarriers.CleanupOnUnload());
        module.Lifetime.Own(Rules.CleanupMonsterRulesOnUnload());
        module.Lifetime.Own(Rules.CleanupGrantedSkillAurasOnUnload());
        module.Lifetime.Own(Rules.CleanupTimedBuffsOnUnload());
        module.Lifetime.Own(Rules.RegisterBuffRoutine("BloodRage", Rules.StartBloodRage));
        GameHooks.AreaPackDensity.Add(module.Manifest.Id, CapturedPackDensity.Apply);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, global::Game.ReportPassiveRecovery);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, global::Game.RaiseAreaEnterRules);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, global::Game.RestoreEnergyBlade);
        GameEvents.TransferFailed.Add(module.Manifest.Id, Rules.RefreshReturnedWeapon);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(global::Game.StepIntervalRulesTick));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(Rules.TrimAreaCorpses));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { global::Game.ForgetIntervalRules(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { global::Game.ClearLockstepPreFrames(player); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(module.Manifest.Id, global::Game.ForgetIntervalRules);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, global::Game.RaiseAreaMadeRules);
        Rules.CombatLifetime = module.Lifetime;
        module.Lifetime.Own(Rules.InstallCampaignTransitionHooks(module.Manifest.Id));
        // Read once, before any area system starts: areas created from now on take this mode, and running areas keep
        // the snapshot they started with (AiTimingOptions).
        Rules.SetAiTimingMode(module.Settings<Rules.AiTimingSettings>().AiTimingMode);
        // The game's systems in each area's own world (GameArea).
        AreaSetup.Load(module);
        module.Lifetime.Own(Rules.InstallLifeReservationWire());
        Rules.RegisterPauseEvents(module.Manifest.Id);
        module.Lifetime.Own(Rules.CleanupEncounters());
        module.Lifetime.Own(global::CampaignBossHelpers.CleanupOnUnload());
        module.Lifetime.Own(global::AtlasBosses.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => Rules.EncounterLeaving(player));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { global::MonsterAiTrace.Clear(player); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(module.Manifest.Id, global::MonsterAiTrace.Clear);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { global::Game.ForgetUniqueFlaskEffects(player); global::Game.ClearRuleProjectiles(player); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(module.Manifest.Id, player => { global::Game.ForgetUniqueFlaskEffects(player); global::Game.ClearRuleProjectiles(player); });
        GameEvents.ItemVolatileCorruptionAccepted.Add(module.Manifest.Id, global::VaalCorruption.CanVolatileCorrupt);
        global::Game.LoadStats(module);
        module.Lifetime.Own(Rules.CleanupTemporaryAuras());
        module.Lifetime.Own(Rules.CleanupMapHexes());
        module.Lifetime.Own(Rules.CleanupEssenceAuras());
        module.Lifetime.Own(Rules.CleanupNearbyChills());
        module.Lifetime.Own(Rules.CleanupMalignantMadness());
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { Rules.ClearUniqueCombatEffects(player); return Task.CompletedTask; });
        module.Lifetime.Own(Rules.Mania.Cleanup());
        module.Lifetime.Own(Rules.Barnacles.Cleanup());
        module.Lifetime.Own(Rules.CleanupBrineRot());
        module.Lifetime.Own(Rules.CleanupMonsterSummons());
        module.Lifetime.Own(Rules.CleanupExtractorBuffs());
        module.Lifetime.Own(Rules.CleanupRemnantAuras());
        module.Lifetime.Own(new Rules.EverlastingSacrificeCleanup());
        module.Lifetime.Own(Rules.InstallKeystoneMechanics());
        GameEvents.PlayerHitMonster.Add(module.Manifest.Id, global::Game.MonsterHitWakes);
        module.Lifetime.Own(Rules.InstallAscendancyEventRules());
        GameEvents.DerivedStats.Add(module.Manifest.Id, Rules.WithAddedDamageTypeReplacement);
        module.Lifetime.Own(Rules.InstallAddedDamageReplacement());
        GameEvents.AreaRuleset.Add(module.Manifest.Id, global::Sirus.Header);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea(global::Sirus.Area, global::Sirus.Tick));
        GameEvents.AreaTick.Add(module.Manifest.Id, global::Sirus.MapStormWork);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => Rules.CloseInteractionsIfMovingAway(player, null, Rules.AreaTime(player))));
        // A map device's portal labels read "<area> (Completed)" once that run's boss is dead (World/Portals.cs).
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => Rules.TickMapRunBoss(player)));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => Rules.TickSporeguardFungalGround(player, Rules.AreaTime(player))));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(global::ErebixDarkness.Tick));
        GameEvents.MonsterKilled.Add(module.Manifest.Id, global::ErebixDarkness.OnMonsterKilled);
        GameEvents.Kill.Add(module.Manifest.Id, kill =>
        {
            if (kill.PlayerKill || kill.Monster.Variety?.Row != global::ErebixDarkness.VarietyRow) return;
            var instance = kill.Player.Instance;
            var payload = new MonsterKill(kill.Player, Rules.ModMonster(kill.Monster, kill.At));
            kill.Later(() => ReferenceEquals(kill.Player.Instance, instance)
                ? global::ErebixDarkness.OnMonsterKilled(payload) : Task.CompletedTask);
        });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => global::ErebixDarkness.Leaving(player));
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::ErebixDarkness.PlayerStats);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.MapBossDeath);
        // A dead monster's debuffs come off: each player's step for it.
        GameEvents.MonsterKilled.Add(module.Manifest.Id, kill =>
        {
            // A Misery proximity shield dies with its monster: the counter is a hot-path guard, not a state that
            // outlives the monster (nothing would ever decrement it for a monster that leaves the area).
            MapEssences.ClearProximityShield(kill.Player, kill.Monster.ObjectId);
            if (kill.Player.Area.Monsters.TryGetValue(kill.Monster.ObjectId, out var killedMonster))
                Rules.CleanupDeadMonsterLocked(kill.Player.Area, kill.Monster.ObjectId, killedMonster);
            foreach (var p in kill.Player.Frames.Players()) global::Game.MonsterDebuffsChanged(p, kill.Monster.ObjectId);
            return Task.CompletedTask;
        });
        GameEvents.MonsterKilled.Add(module.Manifest.Id, global::Game.DeathsOathKilled);
        GameEvents.Kill.Add(module.Manifest.Id, global::KingInMists.CommitKill);
        // The Brute bursts into gore where he dies (Monster/BruteDeath.cs).
        GameEvents.Kill.Add(module.Manifest.Id, global::BruteDeath.Killed);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea("AzmeriLeagueBoss", global::KingInMists.TickRitualHex));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea("AzmeriLeagueBoss", global::KingInMists.TickMazeRecovery));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => global::KingInMists.Leaving(player));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea("AzmeriLeagueBoss", global::KingInMists.TickTreantEffigies));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea("AzmeriLeagueBoss", global::KingInMists.TickShadowEffigies));
        GameEvents.ObjectUse.Add(module.Manifest.Id, global::KingInMists.UseAltar);
        module.Lifetime.Own(global::KingInMists.CleanupOnUnload());
        GameEvents.ObjectUse.Add(module.Manifest.Id, global::KingInMists.UseMazeExit);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => Rules.ClearPlayerMonsterAurasAsync(player));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => global::Sirus.Leaving(player));
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::Sirus.PlayerStats);
        GameEvents.AttackHit.Add(module.Manifest.Id, PhreciaNodeStats.MaximumAttackDamageUnlessMod);
        GameEvents.PoolSources.Add(module.Manifest.Id, PhreciaNodeStats.ManaPerDexterityUnlessMod);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::Game.MapPlayerStatSources);
        GameEvents.AreaTick.Add(module.Manifest.Id, Rules.MapLethalityTick);
        GameEvents.AreaTick.Add(module.Manifest.Id, Rules.MapGlitteringTick);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, AtlasKeystoneMechanics.ApplyPackedWithEnergyPlayerStats);
        InstanceEvents.AreaStats.Add(module.Manifest.Id, Rules.MapAreaStats);
        InstanceEvents.AreaDisplayStats.Add(module.Manifest.Id, Rules.MapAreaDisplayStats);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapScarabContent.Describe);
        GameEvents.GroundItemClaiming.Add(module.Manifest.Id, MapPilfering.Claim);
        MapPilfering.SeedOpenAreas();
        GameEvents.MapOpening.Add(module.Manifest.Id, MapScarabPacks.Opening);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapTempests.Opening);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapWisps.Opening);
        GameEvents.Drops.Add(module.Manifest.Id, MapWisps.Drops);
        GameEvents.AreaTick.Add(module.Manifest.Id, MapTempests.ForArea);
        GameEvents.AreaTick.Add(module.Manifest.Id, MapEnemyAuras.ForArea);
        GameEvents.AreaTick.Add(module.Manifest.Id, MapAmbushes.ForArea);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => MapAmbushes.Leaving(player));
        module.Lifetime.Own(MapAmbushes.CleanupOnUnload());
        module.Lifetime.Own(MapEnemyAuras.CleanupOnUnload());
        GameEvents.AreaRuleset.Add(module.Manifest.Id, HunterCitadel.Header);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, HunterCitadel.Enter);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, HunterCitadel.Leaving);
        GameEvents.AreaTick.Add(module.Manifest.Id, HunterCitadel.ForArea);
        GameEvents.Kill.Add(module.Manifest.Id, HunterCitadel.Kill);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.ElderMapKill);
        GameEvents.AreaTick.Add(module.Manifest.Id, Rules.ElderMapTick);
        GameEvents.AreaTick.Add(module.Manifest.Id, Rules.ElderArenaTick);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, Rules.ElderArenaEntered);
        GameEvents.Resurrected.Add(module.Manifest.Id, Rules.ElderArenaResurrected);
        module.Lifetime.Own(new global::Game.ElderMapCleanup());
        GameEvents.AreaTick.Add(module.Manifest.Id, MapFinalGasp.ForArea);
        Rules.ValdoInstability.Register(module.Manifest.Id);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, Rules.ResumeAstralDaemons);
        GameEvents.AreaStarted.Add(module.Manifest.Id, Rules.RestartAstralDaemons);
        GameEvents.AreaStarted.Add(module.Manifest.Id, Rules.RestartHybridWidows);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(Rules.TickHybridWidows));
        GameEvents.AreaTick.Add(module.Manifest.Id, MapLabyrinthTotems.ForArea);
        GameEvents.AreaTick.Add(module.Manifest.Id, Rules.MapMavenFollower.ForArea);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => Rules.MapMavenFollower.Leaving(player));
        module.Lifetime.Own(Rules.MapMavenFollower.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => MapFinalGasp.Leaving(player));
        module.Lifetime.Own(MapFinalGasp.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => MapTempests.Leaving(player));
        module.Lifetime.Own(MapTempests.CleanupOnUnload());
        GameEvents.MapOpening.Add(module.Manifest.Id, MapAllflame.Opening);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapInfluence.Opening);
        GameEvents.Drops.Add(module.Manifest.Id, MapInfluence.Drops);
        GameEvents.AreaTick.Add(module.Manifest.Id, MapInfluence.BossTick);
        module.Lifetime.Own(MapInfluence.CleanupOnUnload());
        GameEvents.Drops.Add(module.Manifest.Id, FracturedDrops.Drops);
        GameEvents.Drops.Add(module.Manifest.Id, MapScarabPacks.Drops);
        GameEvents.Drops.Add(module.Manifest.Id, AtlasKeystoneMechanics.OnDrops);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapStrongboxes.Opening);
        module.Lifetime.Own(Rules.RegisterDeliriumPauseSource(MapStrongboxes.DeliriumPaused));
        module.Lifetime.Own(Rules.RegisterDeliriumPauseSource(MapEssences.DeliriumPaused));
        GameEvents.PlayerEntered.Add(module.Manifest.Id, MapStrongboxes.Enter);
        GameEvents.MapRewardRequirement.Add(module.Manifest.Id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteStrongboxes && MapStrongboxes.AllOpened(player));
        GameEvents.ObjectUse.Add(module.Manifest.Id, MapStrongboxes.Use);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => MapStrongboxes.Tick(player)));
        GameEvents.ChestsOpened.Add(module.Manifest.Id, MapStrongboxes.OpenNear);
        GameEvents.Packet(GameServer.Core.Protocol.Instance.InstanceItems.UseItemOnObjectId).Add(module.Manifest.Id, MapStrongboxes.UseItemOn);
        GameEvents.Packet(GameServer.Core.Protocol.Instance.InstanceItems.UseItemTypeOnObjectId).Add(module.Manifest.Id, MapStrongboxes.UseItemTypeOn);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { MapStrongboxes.Leave(player); return Task.CompletedTask; });
        GameEvents.StateBuilding.Add(module.Manifest.Id, MapStrongboxes.Describe);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, CampaignDoors.OnAreaGenerated);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, CampaignDoors.OnPlayerEntered);
        GameEvents.NpcUsesLeagueFlags.Add(module.Manifest.Id, (_, npc) => global::Game.Npcs.UsesLeagueFlags(npc));
        GameEvents.AreaTick.Add(module.Manifest.Id, PromenadeGarden.ForArea);
        GameEvents.ObjectUse.Add(module.Manifest.Id, CampaignDoors.Use);
        GameEvents.SkillCast.Add(module.Manifest.Id, (player, _, _, from, _) => { _ = CampaignDoors.BreakSmashablesNear(player, from); return null; });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { CampaignDoors.Leave(player); return Task.CompletedTask; });
        GameEvents.AreaGenerated.Add(module.Manifest.Id, CampaignChests.OnAreaGenerated);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, CampaignChests.OnPlayerEntered);
        GameEvents.ObjectUse.Add(module.Manifest.Id, CampaignChests.Use);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, global::VaalSideAreas.Entered);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => global::VaalSideAreas.Tick(player)));
        GameEvents.MonsterKilled.Add(module.Manifest.Id, global::VaalSideAreas.OnMonsterKilled);
        GameEvents.Kill.Add(module.Manifest.Id, global::VaalSideAreas.OnKill);
        GameEvents.Drops.Add(module.Manifest.Id, Rules.VaalAspectBossDrops);
        GameEvents.Drops.Add(module.Manifest.Id, global::VaalSideAreas.BossDrops);
        GameEvents.ObjectUse.Add(module.Manifest.Id, global::VaalSideAreas.Use);
        GameEvents.Packet(InstanceItems.UseItemOnObjectId).Add(module.Manifest.Id, global::VaalSideAreas.UseOrb);
        GameEvents.Packet(InstanceItems.UseItemTypeOnObjectId).Add(module.Manifest.Id, global::VaalSideAreas.RepeatOrb);
        GameEvents.ChestsOpened.Add(module.Manifest.Id, CampaignChests.OpenNear);
        GameEvents.BreakablesHit.Add(module.Manifest.Id, CampaignChests.BreakablesHit);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { CampaignChests.Leave(player); return Task.CompletedTask; });
        GameEvents.CharacterAtRest.Add(module.Manifest.Id, player => { global::Game.ForgetRememberedCraftedAspects(player); return Task.CompletedTask; });
        LeagueLockers.Register(module);
        Rules.MapSentinels.Register(module.Manifest.Id);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapEssences.Opening);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapScarabBosses.Opening);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, MapEssences.Enter);
        GameEvents.ObjectUse.Add(module.Manifest.Id, MapEssences.Use);
        GameEvents.Packet(GameServer.Core.Protocol.Instance.InstanceItems.UseItemOnObjectId).Add(module.Manifest.Id, MapEssences.UseItemOn);
        GameEvents.Packet(GameServer.Core.Protocol.Instance.InstanceItems.UseItemTypeOnObjectId).Add(module.Manifest.Id, MapEssences.UseItemTypeOn);
        GameEvents.Packet(global::Game.EssenceStashUpgradeId).Add(module.Manifest.Id, global::Game.UpgradeEssenceInStash);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(MapEssences.Tick));
        GameEvents.Drops.Add(module.Manifest.Id, MapEssences.Drops);
        GameEvents.Kill.Add(module.Manifest.Id, MapEssences.Kill);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, Rules.RemnantAuraStats);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, MapEssences.EssenceDebuffStats);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { MapEssences.Leave(player); return Task.CompletedTask; });
        GameEvents.StateBuilding.Add(module.Manifest.Id, MapEssences.Describe);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapTorment.Opening);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, MapTorment.Enter);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(MapTorment.Tick));
        GameEvents.Drops.Add(module.Manifest.Id, MapTorment.Drops);
        GameEvents.Kill.Add(module.Manifest.Id, MapTorment.Kill);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.QueueSoulConduit);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => Rules.TickSoulConduit(player)));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => Rules.UpdatePartyDownscaledLevel(player)));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (conn, _) => { MapTorment.Leave(conn); return Task.CompletedTask; });
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, MapTorment.PlayerStats);
        GameEvents.BuffCancel.Add(module.Manifest.Id, MapTorment.CancelBuff);
        GameEvents.BuffCancel.Add(module.Manifest.Id, Rules.CancelRemovableBuff);
        GameEvents.StateBuilding.Add(module.Manifest.Id, MapTorment.Describe);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapHarbinger.Opening);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, MapHarbinger.Enter);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(MapHarbinger.Tick));
        GameEvents.Kill.Add(module.Manifest.Id, MapHarbinger.Kill);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (conn, _) => { MapHarbinger.Leave(conn); return Task.CompletedTask; });
        GameEvents.StateBuilding.Add(module.Manifest.Id, MapHarbinger.Describe);
        GameEvents.MapOpening.Add(module.Manifest.Id, MapBeyond.Opening);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, MapBeyond.Enter);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(MapBeyond.Tick));
        GameEvents.Kill.Add(module.Manifest.Id, MapBeyond.Kill);
        GameEvents.Drops.Add(module.Manifest.Id, MapBeyond.Drops);
        GameEvents.Experience.Add(module.Manifest.Id, MapBeyond.Experience);
        GameEvents.Experience.Add(module.Manifest.Id, global::Game.MapExperience);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (conn, _) => { MapBeyond.Leave(conn); return Task.CompletedTask; });
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, MapBeyond.PlayerStats);
        GameEvents.StateBuilding.Add(module.Manifest.Id, MapBeyond.Describe);
        GameEvents.AreaTick.Add(module.Manifest.Id, global::Game.MapHexfieldBinding);
        GameEvents.AreaTick.Add(module.Manifest.Id, global::Game.CreepingAgonyBinding);
        GameEvents.PlayerHitMonster.Add(module.Manifest.Id, global::Game.ApplyPlayerPunishmentOnHit);
        module.Lifetime.Own(IncomingResourceDefences.HandOverFinalTaken([MapBeyond.BossLessDamageStat, Stat.SoulLinkGrantsDamageTakenPlusPctFinal,
            Stat.DamageTakenPlusPctIfNotHitRecentlyFinal, Stat.DamageTakenPlusPctFinalIfYouHaveAnActiveTotemFromAbyssBloodline,
            RageStats.PainshedTakenFinal]));
        module.Lifetime.Own(IncomingResourceDefences.HandOverOverTimeMoreStat(Stat.PassiveMasteryDamageTakenOverTimePlusPctFinal));
        module.Lifetime.Own(IncomingResourceDefences.HandOverOverTimeMoreStat(Stat.DamageTakenOverTimePlusPctFinal));
        module.Lifetime.Own(EnergyShield.HandOverRechargeMoreStat(Stat.UniqueSoullessEleganceEnergyShieldRechargeRatePlusPctFinal));
        module.Lifetime.Own(MonsterModEffects.HandOverMore(Rules.AtlasMoreLife, Rules.AtlasMoreDamage));
        module.Lifetime.Own(MonsterModEffects.HandOverMore([Stat.VaalSideAreaBossMaximumLifePlusPctFinal],
            [Stat.VaalSideAreaBossDamagePlusPctFinal, Stat.UpgradedVaalSideAreaMonsterDamagePlusPctFinal]));
        module.Lifetime.Own(MonsterModEffects.HandOverMore(
            [MapTorment.LifeStat, MapBeyond.LifeStat, Stat.ActiveSkillNonReaperMinionMaximumLifePlusPctFinal], [], [MapTorment.TaperStat]));
        // Secrets of Suffering's "Cannot Ignite, Chill, Freeze or Shock" and Stormblood's Sap and Brittle
        // (MonsterAlternateAilments).
        module.Lifetime.Own(MonsterElementalAilments.HandOverInflictProhibitions(Rules.SecretsOfSufferingProhibitions));
        module.Lifetime.Own(UtilityFlasks.HandOverDuringEffectFlags(
            Rules.AlternateAilmentFlaskFlags));
        module.Lifetime.Own(global::Sirus.CleanupOnUnload());
        Rules.InitializeAccountHideouts(module.Settings<Rules.HideoutMigrationSettings>().LegacySourceCharacter);
        // Build the optional melee clock tables before combat can admit an action, rather than inside its send gate.
        Program.Skills.WarmMonsterMeleeClocks();
        WarmCatalogues();
        Program.SetGameLogic(new GameLogic(module.Lifetime));
        module.Lifetime.Own(Rules.InstallJoining());
        string id = module.Manifest.Id;
        GameEvents.PlayerLeaving.Add(id, Rules.EndOutgoingPlayerLinksOnLeave);
        GameEvents.AreaTick.Add(id, GameEvents.Always(Rules.TickInextricableFate));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) =>
        {
            if (player.PlayerLife > 0 && Rules.IncomingHitTriggersPending(player))
                Rules.ReleaseDamageTakenTriggers(player, Rules.ProjectilesFor(player));
            return Task.CompletedTask;
        }));
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.LeaveArea(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(id, (player, _) => { global::Game.ClearPendingTalk534(player, reconcile: false); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(id, player => global::Game.ClearPendingTalk534(player, reconcile: false));
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.ClearInstantBuffSkills(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.EndAreaTotems(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.EndAreaPlacedSkills(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.EndAreaSporeguard(player); Rules.EndAreaVoltaxicBurst(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.EndRejuvenationTotemAura(player); return Task.CompletedTask; });
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.ClearOwnerAttacks(player); return Task.CompletedTask; });
        GameEvents.ObjectUse.Add(id, Rules.TryUseCustomPortal);
        GameEvents.PlayerEntered.Add(id, Rules.SpawnCustomReturnPortal);
        InstanceEvents.InstanceClosing.Add(id, Rules.ReleaseCustomReturnOrigin);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DoedreSewers.Area, global::DoedreSewers.Tick));
        GameEvents.ObjectUse.Add(module.Manifest.Id, global::DoedreSewers.Use);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::DoedreSewers.PlayerStats);
        module.Lifetime.Own(global::DoedreSewers.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::DoedreSewers.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::DoedreCurseZones.Tick(player)));
        module.Lifetime.Own(global::DoedreCurseZones.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::DoedreCurseZones.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::BrineKing.Area, global::BrineKing.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::UniqueMapFloors.CowardsTrial, global::UniqueMapFloors.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::UniqueMapFloors.ObasTrove, global::UniqueMapFloors.Tick));
        GameEvents.MapObjectiveCompleted.Add(id, (player, _) => global::Game.CompleteMapRun(player));
        global::Machinarium.Register(id);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::Machinarium.Area, global::Machinarium.Tick));
        GameEvents.ObjectUse.Add(id, global::Machinarium.Use);
        GameEvents.Kill.Add(id, global::Machinarium.OnKill);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::Game.MapModExtrasTick(player)));
        GameEvents.Kill.Add(id, global::Game.MapRestlessDead);
        GameEvents.MonsterHitTaken.Add(id, global::Game.MapRandomCurseOnHit);
        GameEvents.Kill.Add(id, global::Game.MapSynthesisKill);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::SareshPhase.Area, global::SareshPhase.Tick));
        GameEvents.Kill.Add(id, global::SareshAltar.Killed);
        GameEvents.PlayerEntered.Add(id, global::SareshAltar.OnPlayerEntered);
        GameEvents.ObjectUse.Add(id, global::SareshAltar.Use);
        foreach (string area in new[] { global::VaalOversoul.Area, "MapAtziri1", "MapAtziri2" })
            GameEvents.AreaTick.Add(id, GameEvents.InArea(area, global::VaalOversoul.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DepravedTrinity.Area, global::DepravedTrinity.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::Arakaali.Area, global::Arakaali.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::Arakaali.Area, global::ArakaaliLasers.Tick));
        module.Lifetime.Own(global::ArakaaliLasers.CleanupOnUnload());
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::Yugul.Area, global::Yugul.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::SolarisLunaris.Area, global::SolarisLunaris.Tick));
        module.Lifetime.Own(global::SolarisLunaris.CleanupOnUnload());
        module.Lifetime.Own(global::Yugul.CleanupOnUnload());
        module.Lifetime.Own(global::Arakaali.CleanupOnUnload());
        module.Lifetime.Own(global::DepravedTrinity.CleanupOnUnload());
        GameEvents.MonsterKilled.Add(id, global::DepravedTrinity.OnMonsterKilled);
        GameEvents.Kill.Add(id, global::DepravedTrinity.OnKill);
        GameEvents.ObjectUse.Add(module.Manifest.Id, global::DepravedTrinity.Use);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::DepravedTrinity.PlayerStats);
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::DepravedTrinity.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::KitavaActFive.Area, global::KitavaActFive.Tick));
        module.Lifetime.Own(global::KitavaActFive.CleanupOnUnload());
        GameEvents.AreaTick.Add(id, GameEvents.InArea(TowerPair.Area, TowerPair.Tick));
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::KitavaActFive.Leaving(player));
        // Act 1-5 signature campaign boss encounter controllers.
        foreach (string malachaiArea in global::MalachaiEncounter.Areas)
            GameEvents.AreaTick.Add(id, GameEvents.InArea(malachaiArea, global::MalachaiEncounter.Tick));
        GameEvents.PlayerEntered.Add(id, global::MalachaiEncounter.OnPlayerEntered);
        GameEvents.MonsterKilled.Add(id, global::MalachaiEncounter.OnMonsterKilled);
        GameEvents.Kill.Add(id, global::MalachaiEncounter.OnKill);
        GameEvents.ObjectUse.Add(id, global::MalachaiEncounter.Use);
        module.Lifetime.Own(global::MalachaiEncounter.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::MalachaiEncounter.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::CaerBlaidd.Area, global::CaerBlaidd.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::VinktarSquare.Area, global::VinktarSquare.Tick));
        GameEvents.ObjectUse.Add(id, global::VinktarSquare.Use);
        GameEvents.MonsterKilled.Add(id, global::VinktarSquare.Kill);
        foreach (var memory in new[] { global::DistantMemory.Area, global::SyntheteMark.Area, "Synthesis_MapGuardian3", "Synthesis_MapGuardian4" })
            GameEvents.AreaTick.Add(id, GameEvents.InArea(memory, global::DistantMemory.Tick));
        GameEvents.PlayerLeaving.Add(id, (player, _) => { global::SyntheteMark.Leaving(player); return Task.CompletedTask; });
        GameEvents.AreaGenerated.Add(id, global::MapVaultMechanism.OnAreaGenerated);
        GameEvents.PlayerEntered.Add(id, global::MapVaultMechanism.OnPlayerEntered);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::MapVaultMechanism.MapWorldsVault, global::MapVaultMechanism.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::MapVaultMechanism.MapAtlasVault, global::MapVaultMechanism.Tick));
        GameEvents.ObjectUse.Add(id, global::MapVaultMechanism.Use);
        GameEvents.ChestsOpened.Add(id, global::MapVaultMechanism.OpenNear);
        GameEvents.MonsterKilled.Add(id, global::MapVaultMechanism.OnMonsterKilled);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { global::MapVaultMechanism.Leave(player); return Task.CompletedTask; });
        module.Lifetime.Own(global::MapVaultMechanism.CleanupOnUnload());
        GameEvents.PlayerEntered.Add(id, global::DominusEncounter.OnPlayerEntered);
        GameEvents.ObjectUse.Add(id, global::DominusEncounter.Use);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DominusEncounter.Area, global::DominusEncounter.Tick));
        module.Lifetime.Own(global::DominusEncounter.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::DominusEncounter.Leaving(player));
        module.Lifetime.Own(MonsterKitHooks.AddEffectFilter((variety, effect, _) => !Rules.UsesPalaceChillingBond(variety, effect)));
        module.Lifetime.Own(MonsterKitHooks.AddEffectFilter(Act6To8SideBossPolish.AllowKitEffect));
        GameEvents.AreaTick.Add(id, Rules.GuardianAreaTick("MapWorldsPalace", Rules.TickPalaceChillingBond));
        GameEvents.AreaTick.Add(id, Rules.GuardianAreaTick("MapAtlasPalace", Rules.TickPalaceChillingBond));
        GameEvents.PlayerLeaving.Add(id, (player, _) => Rules.LeavePalaceBond(player));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::PietyLunarisEncounter.Area, global::PietyLunarisEncounter.Tick));
        module.Lifetime.Own(global::PietyLunarisEncounter.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::PietyLunarisEncounter.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::InnocenceEncounter.Area, global::InnocenceEncounter.Tick));
        module.Lifetime.Own(global::InnocenceEncounter.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::InnocenceEncounter.Leaving(player));
        foreach (string ambushArea in global::Act5Ambush.SpawnerAreas)
            GameEvents.AreaTick.Add(id, GameEvents.InArea(ambushArea, global::Act5Ambush.Tick));
        GameEvents.PlayerEntered.Add(id, global::Act5Ambush.OnPlayerEntered);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { global::Act5Ambush.Leave(player); return Task.CompletedTask; });
        module.Lifetime.Own(global::Act5Ambush.CleanupOnUnload());
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DaressoKaomEncounters.KaomsStronghold, global::DaressoKaomEncounters.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DaressoKaomEncounters.DaressosDream, global::DaressoKaomEncounters.Tick));
        GameEvents.ObjectUse.Add(id, global::DaressoKaomEncounters.Use);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DaressoKaomEncounters.GrandArena, global::DaressoKaomEncounters.Tick));
        GameEvents.Kill.Add(id, global::DaressoKaomEncounters.OnKill);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::BellyPiety.Area, global::BellyPiety.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::BellyPiety.Belly1, global::BellyPiety.TickBelly1));
        module.Lifetime.Own(global::BellyPiety.CleanupOnUnload());
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DaressoKaomEncounters.Colosseum, global::DaressoKaomEncounters.TickColosseum));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DaressoKaomEncounters.AtlasColosseum, global::DaressoKaomEncounters.TickColosseum));
        module.Lifetime.Own(global::DaressoKaomEncounters.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::DaressoKaomEncounters.Leaving(player));
        foreach (string sculptorArea in global::AncientSculptorStatues.Areas)
            GameEvents.AreaTick.Add(id, GameEvents.InArea(sculptorArea, global::AncientSculptorStatues.Tick));
        GameHooks.MonsterSpawned.Add(id, global::AncientSculptorStatues.Spawned);
        foreach (string earlyArea in global::EarlyActBossPolish.Areas)
            GameEvents.AreaTick.Add(id, GameEvents.InArea(earlyArea, global::EarlyActBossPolish.Tick));
        GameEvents.MonsterKilled.Add(id, global::EarlyActBossPolish.OnMonsterKilled);
        GameEvents.Kill.Add(id, kill =>
        {
            if (kill.Player.Layout.Id == global::EarlyActBossPolish.BrokenBridge
                && kill.VarietyId == BanditChoices.Kraityn.Variety && kill.CommittedOutput is null)
            {
                var instance = kill.Player.Instance;
                kill.Later(() => ReferenceEquals(kill.Player.Instance, instance)
                    ? global::EarlyActBossPolish.OpenKraitynGate(kill.Player) : Task.CompletedTask);
                return;
            }
            if (kill.PlayerKill || kill.Player.Layout.Id != global::EarlyActBossPolish.Strand
                || kill.VarietyId is not (global::EarlyActBossPolish.HillockNormal or global::EarlyActBossPolish.HillockUber))
                return;
            var payload = new MonsterKill(kill.Player, Rules.ModMonster(kill.Monster, kill.At));
            kill.Later(() => global::EarlyActBossPolish.OnMonsterKilled(payload));
        });
        module.Lifetime.Own(global::EarlyActBossPolish.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::EarlyActBossPolish.Leaving(player));
        module.Lifetime.Own(global::BrutusHookPolish.Register());
        GameEvents.AreaTick.Add(id, global::Game.GuardianAreaTick(global::Game.HydraTurretArea, global::Game.TickHydraTurrets));
        GameEvents.AreaTick.Add(id, global::Game.GuardianAreaTick(global::Game.MinotaurArea, global::Game.TickMinotaurArcTraps));
        GameEvents.AreaTick.Add(id, global::Game.GuardianAreaTick(global::Game.MinotaurArea, global::Game.TickMinotaurRockfalls));
        GameEvents.AreaTick.Add(id, global::Game.GuardianAreaTick(global::Game.PhoenixArea, global::Game.TickPhoenixSpawners));
        module.Lifetime.Own(new global::Game.GuardianArenaCleanup());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::Game.LeaveMinotaurArcTraps(player));
        GameEvents.AreaTick.Add(id, global::Game.GuardianAreaTick(global::Game.ChimeraArea, global::Game.TickChimeraSmoke));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::KitavaActTen.Area, global::KitavaActTen.Tick));
        module.Lifetime.Own(global::KitavaActTen.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::KitavaActTen.Leaving(player));
        global::DeathAndTaxes.Register(id);
        GameEvents.PlayerEntered.Add(id, global::HallOfGrandmasters.Enter);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::HallOfGrandmasters.Area, global::HallOfGrandmasters.Tick));
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::HallOfGrandmasters.Leaving(player));
        GameEvents.PlayerEntered.Add(id, global::DeathAndTaxes.Enter);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::DeathAndTaxes.Area, global::DeathAndTaxes.Tick));
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::DeathAndTaxes.Leaving(player));
        GameEvents.PlayerEntered.Add(id, global::MaoKun.Enter);
        GameEvents.ObjectUse.Add(id, global::MaoKun.Use);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::MaoKun.Area, global::MaoKun.Tick));
        GameEvents.PlayerEntered.Add(id, global::WhakawairuaTuahu.Enter);
        GameEvents.ObjectUse.Add(id, global::WhakawairuaTuahu.Use);
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::WhakawairuaTuahu.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::TwilightTemple.Area, global::TwilightTemple.Tick));
        // Act 6-10 dedicated campaign boss encounter controllers.
        global::Act6To8Encounters.Register(module);
        global::Act9To10Encounters.Register(module);
        module.Lifetime.Own(global::VaalOversoul.CleanupOnUnload());
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::VaalOversoul.Leaving(player));
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::BrineKing.PlayerStats);
        // Curses, Withered, grounds and the other debuffs monsters put on the player (Game.PlayerDebuffs).
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, Rules.PlayerDebuffStats);
        module.Lifetime.Own(global::BrineKing.CleanupOnUnload());
        module.Lifetime.Own(MonsterKitHooks.AddComboBindings(KorellFireWalls.Bindings));
        Rules.RegisterEncounter(Rules.VaganSwordTornadoRegistration);
        Rules.RegisterEncounter(new(EncounterRegistration.AllAreas, nameof(AtlasEncounters),
            ctx => new AtlasEncounters(ctx), CanRun: static area => area.Monsters.Count > 0));
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::AtlasBosses.PlayerStats);
        GameEvents.Drops.Add(module.Manifest.Id, global::AtlasBosses.Drops);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.ReservationKill);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.ClusterNotableOnKill);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.GrantRetributionConflux);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.GrantShapersPresence);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.GrantLinkedMinionRareModifiers);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.ItemMinionsOnKill);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.HonouredAllianceOnKill);
        GameEvents.Kill.Add(module.Manifest.Id, kill => { if (kill.PlayerKill) Rules.OnUniqueHitKillLocked(kill.Player, kill.Monster, Rules.AreaTime(kill.Player)); });
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, Rules.ItemMinionStatSources);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, Rules.ItemHarbingerStatSources);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::Slayer.Tick(player)));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => Rules.TickCorpsewalker(player)));
        GameEvents.Kill.Add(module.Manifest.Id, global::Slayer.Kill);
        GameEvents.Kill.Add(module.Manifest.Id, Rules.SpreadPoisonOnKill);
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::Slayer.PlayerStats);
        GameEvents.OutgoingDamage.Add(module.Manifest.Id, global::Slayer.OutgoingDamage);
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::Slayer.Leaving(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::Game.VaalImmortalCallTick(player)));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::TrialmasterTether.Tick(player)));
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::TrialmasterTether.Leave(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::Game.VaalArcticArmourTick(player)));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::Game.TickWildSavagery(player)));
        GameEvents.TransientClosing.Add(id, global::Game.EndTimedSkillBuffs);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::OlmecsSanctum.Area, global::OlmecsSanctum.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::ShaperNexus.Area, global::ShaperNexus.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(global::ShaperNexus.AtlasArea, global::ShaperNexus.Tick));
        GameEvents.MonsterKilled.Add(id, global::OlmecsSanctum.OnMonsterKilled);
        GameEvents.Kill.Add(id, global::OlmecsSanctum.OnIndirectKilled);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { global::Game.EndTimedSkillBuffs(player); return Task.CompletedTask; });
        module.Lifetime.Own(new global::Game.TimedSkillBuffCleanup());
        GameEvents.SkillCastAt.Add(id, Rules.CastZoneSpell);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => Rules.TickZoneSpells(player)));
        GameEvents.PlayerStatSources.Add(id, Rules.ZoneSpellPlayerStats);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.EndZoneSpells(player); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(id, Rules.EndZoneSpells);
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::Game.LeavingVaalImmortalCall(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => global::Hierophant.Tick(player)));
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, global::Hierophant.PlayerStats);
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::Hierophant.Leaving(player));
        RegisterRadiantFaithAndCosmeticEvents(id);
        GameEvents.Packet(InstanceEntities.ResetAllPassivesId).Add(module.Manifest.Id, async (player, _) =>
        {
            await Rules.ResetPassivesFree(player);
            return true;
        });
        GameEvents.PlayerLeaving.Add(id, (player, _) => global::BrineKing.Leaving(player));
        GameEvents.CompanionTick.Add(id, Rules.TickBrands);
        GameEvents.PlayerStatSources.Add(id, Rules.BrandPlayerStats);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Rules.ClearBrands(player); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(id, Rules.ClearBrands);
        GameEvents.GrantedSkillExecutable.Add(id, (_, effectId) => Rules.IsBrandsurgeEffect(effectId));
        GameEvents.Kill.Add(id, Rules.BrandOnMonsterKill);
        module.Lifetime.Own(Rules.CleanupBrandsOnUnload());
        GameEvents.AreaGenerated.Add(id, CharacterVoiceLines.OnAreaGenerated);
        GameEvents.Kill.Add(id, CharacterVoiceLines.OnKill);
        GameEvents.AreaHeader.Add(id, player => new AreaHeader(null, Rules.ActiveAchievementSets(player)));
        // A Labyrinth run opened with a bonus offering is played at its own level (0x1d; LabyrinthDay.Entry.Level).
        GameEvents.AreaHeader.Add(id, player => LabyrinthDay.LevelOf(player.Layout.Id, player.Seed) is > 0 and var level
            ? new AreaHeader(null, null) { Level = (byte)Math.Clamp(level, 1, 100) } : null);
        GameEvents.EnterMessages.Add(id, Rules.AchievementEnterMessages);
        GameEvents.PlayerEntered.Add(id, Rules.CheckAreaEntryAchievements);
        GameEvents.Kill.Add(id, Rules.OnMonsterKillAchievements);
    }
}

public sealed class GameLogic : IGameLogic, IWorldAdmissionRules
{
    public GameLogic(IModuleLifetime? lifetime = null)
    {
        Lifetime = lifetime ?? Rules.CombatLifetime;
        Lifetime?.Own(GameEvents.InventoryRefusal.Add("Game", Rules.EquipmentPlacementRefusal));
        Lifetime?.Own(GameEvents.InventoryPlacementRefusal.Add("Game", Rules.HistoricEquipmentPlacementRefusal));
    }

    public IModuleLifetime? Lifetime { get; }
    public void BeforeMonsterPathChange(SpawnedMonster monster, double at)
    {
        Rules.RecordDotMovement(monster, at);
        // Allied actors have a separate damage pass with their own mitigation.
        if (!monster.Bleeds.Burning && !monster.Ignites.Burning || monster.NonTargetable || monster.Binding is not { } binding) return;
        if (monster.Bleeds.Burning && monster.Bleeds.AccruedThrough < at && binding.Area.ActiveBleedMonsters.Contains(binding.Id))
            Rules.SettleBleeding(monster, at);
        if (monster.Ignites.Burning && monster.Ignites.AccruedThrough < at && binding.Area.ActiveIgniteMonsters.Contains(binding.Id))
            Rules.SettleMovingIgnite(monster, at);
    }

    public void BeforeMonsterForgetsSource(SpawnedMonster monster, uint source, double at) =>
        Rules.ForgetAilmentSource(monster, source, at);

    public void MonsterAilmentChanged(SpawnedMonster monster, MonsterElementalAilments.Kind kind, double at,
        MonsterElementalAilments.Effect? refreshed) => Rules.UpdateAilmentMarks(monster, kind, at, refreshed);

    public int AilmentLimit(PlayerElementalAilments.Kind kind, int limit, Func<uint, int> get) =>
        kind == PlayerElementalAilments.Kind.Shock
            ? (int)Math.Clamp((long)limit + get(Stat.ShockMaximumMagnitudePlusPctOnSelf), 0, int.MaxValue)
            : limit;

    public bool WorldAdmissionActive => Lifetime is { IsActive: true } && ReferenceEquals(Lifetime, Rules.CombatLifetime);
    public void AddGeneratedObjects(string area, TerrainCache files, GenerationResult layout,
        List<PlacedExit> exits, List<PlacedTileObject> questObjects)
    {
        if (area != VinktarSquare.Area) return;
        VinktarSquare.AddTelepads(files, layout, exits);
        questObjects.AddRange(AreaObjects.TileObjects(files, layout,
            type => type.Equals(VinktarSquare.StaffHolder, StringComparison.OrdinalIgnoreCase)));
    }
    public ItemModStats.ModifierValueRule? ItemModifierValues(Item item, ModCatalog mods) =>
        HeistModifierMagnitudes.For(item, mods);
    public bool IgnoreItemImplicits(Item item, ModCatalog mods) =>
        Rules.IgnoresOwnImplicits(item);
    public ItemModStats.DerivedValue[]? ItemDerivedValues(Item item, ModCatalog mods) =>
        QualityReplacement.For(item, mods);
    static readonly uint CaptainCutlassType = InstanceEntities.ObjectTypeHash("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSwordD1");

    public string? ItemAffixTag(Item item, ModCatalog mods)
    {
        const string swordTag = "deepwater_sword";
        if (item.TypeHash != CaptainCutlassType || item.Rarity != ItemRarity.Rare) return null;
        foreach (var implicitMod in item.Mods)
            if (implicitMod.Section == ModSection.Implicit
                && mods.ByHash(implicitMod.Hash) is { Id: "CanBeGhostflameCraftedAsThoughRare" } row
                && row.Tags.Contains(swordTag)) return swordTag;
        return null;
    }
    public void ValidateImportedBuild(GameServer.Core.Accounts.Character character, CharacterSaves.Save save) =>
        Rules.ValidateImportedBuild(character, save);
    public void ResumePlayerUpdates(Player player)
    {
        if (ReferenceEquals(Program.GameLogicOrNull, this) && ReferenceEquals(Lifetime, Rules.CombatLifetime))
            Rules.EnsurePlayerUpdates(player);
    }
    public Task WorldFrameEnded(Player player, double nextFrameStart) =>
        Rules.LockstepFrameEnded(player, nextFrameStart);
    public void WritingWorldDelta(Player player, IReadOnlyList<AreaDelta.Record> delta) =>
        Rules.CorpseDeathsWritten(player, delta);
    public Task OnClientMessages(IReadOnlyList<(ushort Id, byte[] Bytes)> messages, byte[] unknown, Player player, long readAt) =>
        Rules.OnClientMessages(messages, unknown, player, readAt);

    public void Admitting(Player player) => Rules.RegisterVitalsAdmission(player);

    /// <summary>GGG's login rule: one connection holds a character at a time. The newer login takes it and the older client
    /// is told and dropped, and this one's character is loaded only after that connection saved what it held, so the two
    /// never write the same character (or its items) from two states.</summary>
    public async Task<bool> AdmittingAsync(Player player)
    {
        // A Ruthless league's data set is built for its first character, before that character is loaded.
        if (Program.LeagueFor(player) is { HardMode: true } league) await Task.Run(() => Rules.LoadHardModeData(league));
        foreach (var previous in Rules.ClaimCharacter(player))
        {
            // An area change: the old connection handed the character over (Travel.Transfer) and the client drops it once
            // this one is up (09 §6). It is not another login, and main's transfer path already orders its saves.
            if (previous.TransferAccepted) continue;
            Console.WriteLine($"[gateway] {Program.CharacterName(player)}: another login took the character; ending the older connection");
            try
            {
                await Program.EndAsync(previous, "another login took this character",
                    "This character was entered from another client: you have been disconnected.");
            }
            catch (TimeoutException)
            {
                Console.WriteLine($"[gateway] {Program.CharacterName(player)}: the older connection did not finish ending within "
                    + $"{Program.EndingTimeout.TotalSeconds:0} s; this login is refused");
                return false;
            }
        }
        return true;
    }

    public int PrepareCharacter(Player player, int level)
    {
        Rules.RefuseInterruptedHardcoreDeath(player);
        level = Rules.PrepareCharacterForArea(player, level);
        global::KitavaActTen.ConfigurePortal(player);
        // Restore mode vitals before any admitted-area send can fail and enter save cleanup.
        Rules.InitializeCharacterVitals(player);
        return level;
    }

    public IReadOnlyDictionary<uint, int>? AreaLeagueStats(Player player) => Rules.LeagueStatsFor(player);

    public async Task Entered(Player player, int level, int ticketLevel)
    {
        // The client generates the area from here (S→C 0x1d) until its 0x7d: the packs are planned meanwhile.
        Rules.PlanPopulationAhead(player);
        if (level != ticketLevel)
        {
            // The saved experience is the character's level: Auth's (the ticket's) was not updated at the last level-up.
            var fixedLevel = await Rules.SynchronizeAccountLevel(player);
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Program.CharacterName(player)}: level {level} from the saved experience (the account had {ticketLevel})" +
                (fixedLevel.Ok ? "" : $"; not saved to the account: {fixedLevel.Error}"));
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Program.CharacterName(player)}: {Rules.SkillsFor(player).ClassFor(player.Character.ClassRow).ObjectType} (Characters row {player.Character.ClassRow}), level {player.Pools.Level} (experience {player.Character.Experience}, {player.Character.Passives.Count} passive(s), life {player.Pools.Life}, mana {player.Pools.Mana}, attack speed +{player.Pools.AttackSpeedPct}%), league {player.Character.League ?? "?"}");
    }

    public void Closing(Player player)
    {
        foreach (var close in GameEvents.TransientClosing.For(player)) close(player);
        Rules.EndEscapePause(player);
        lock (Rules.LevelUpdatesFor(player).Gate)
        {
            Rules.RetireFlameblastLocked(player, player.ChannelGeneration);
            Rules.StartPaidChannelRecovery(player, player.PaidChannel, Rules.AreaTime(player));
            if (player.PaidChannel is not null)
            {
                player.PaidChannel = null;
                Rules.SkillDynamic.MarkChanged(player, Rules.SkillDynamicKey.PaidChannel);
            }
        }
        player.NonChaosDotBypassCarry = player.NonChaosDotTakenCarry = player.NonChaosDotManaCarry =
            player.ChaosDotBypassCarry = player.ChaosDotManaCarry = player.LightningGroundDotCarry = 0;
        player.IncomingAilments.Clear();
        Rules.ClearPlayerDecay(player);
        Rules.ClearCorruptedBlood(player);
        DissolutionOfTheFlesh.Reset(player);
        Rules.ClearInstantBuffSkills(player);
        Rules.ClearEssenceAuraExposure(player);
        Rules.ClearReaveStages(player);
        player.RetirePlayerUpdates();
        Rules.FortificationOf(player).Clear();
        Rules.LeechOf(player).Clear(Rules.AreaTime(player));
        player.Rage.Clear();
        player.Rampage.Clear();
        global::Game.ClearLockstepPreFrames(player);
        player.RetireOwnedCombat();
        player.RetireResourceEffects();
        player.VaalPreventionUntil = 0;
    }

    public void Save(Player player, bool prepared)
    {
        // A refused admission must not load/start inventories or flush a previous connection's cached copy.
        if (prepared)
        {
            CharacterSaves.SaveExperience(Program.CharacterName(player));
            Rules.ItemsOf(player).SaveUnsaved();
            Rules.PersistVitals(player);
            Rules.SaveGolems(player);
        }
        Rules.CommitHardcoreDeath(player);
    }

    public void Left(Player player)
    {
        // A connection that died or was refused while it generated the area (0x7d) leaves the latch set with nothing
        // placed: clear it so the next player generates the area instead of entering one without chests, shrines, doors
        // or quest objects for the rest of the instance's life.
        var area = player.Area;
        if (area is not null && ReferenceEquals(area.GeneratedBy, player))
        {
            area.Generated = false;
            area.GeneratedBy = null;
        }
        Rules.ClearItemWalkTriggers(player);
        if (player.Instance?.Presence.IsReplaced(player, area) != true) Rules.DropAllZones(player, player.Id);
        Rules.ReleaseFrameStats(player);
        Rules.ReleaseCharacter(player);
        Rules.ForgetVitalsAdmission(player);
        Rules.ClearEnemyMineAuras(player);
        Rules.ClearCountedCharges(player);
        Rules.EndAreaPlacedSkills(player);
        DissolutionOfTheFlesh.Reset(player);
        Rules.ForgetSourceValues(player);
        Rules.EndAreaSporeguard(player);
        Rules.EndAreaVoltaxicBurst(player);
        Rules.ClearGrantedSkillAuras(player);
        Rules.EndRighteousFireOnLeave(player);
        Rules.ClearTimedBuffsOnDeath(player);
        Rules.ForgetGrants(player);
        // The instance keeps its monsters as they are now, for the next connection (#12); the player's minions go with him.
        Rules.KeepInstanceMonsters(player);
    }

    public IDisposable ProjectileMutation(Player player) => Rules.ProjectileMutation(player, advance: false);
    public IGamePlayer PlayerFor(Player player) => new Rules.ModPlayer(player);
    public IPlayerWorld WorldFor(Player player) => new Rules.ModuleWorld(player);
    public IEnumerable<(string Value, string Detail)>? CompletionValues(string kind) => Rules.CompletionValues(kind);
    public double PlayerActionFactor(Player player) => Rules.PlayerActionFactor(player);
    public double MovementSpeedMultiplier(Player player) => Rules.MovementSpeedMultiplier(player);
}
