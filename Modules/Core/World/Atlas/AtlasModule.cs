using System.Net.Sockets;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>The Atlas passive tree's choices and the Atlas's completed maps.</summary>
public sealed class AtlasModule : IModule
{
    /// <summary>Maximum passive points from normal map bonus objectives (100), Nightmare/T17 maps (5), and total retail 3.29 cap.</summary>
    internal const int MapCompletionPoints = 100;

    internal static IReadOnlyList<Player>? BossRecipientsAtDeath(Player player, string variety)
    {
        if (!EldritchInfluence.IsPrimordialBoss(variety)
            && !AtlasFeature.IsPinnacleOrAtziriBoss(player.Layout.Id, variety)) return null;
        var peers = new List<Player>();
        bool sawPlayer = false;
        foreach (var peer in player.Instance?.PlayersSnapshot ?? [])
        {
            if (ReferenceEquals(peer, player)) sawPlayer = true;
            if (peer.HasClient && peer.Connection.PlayerSent
                && AtlasFeature.EligibleForBossProgress(peer, player))
                peers.Add(peer);
        }
        if (!sawPlayer && AtlasFeature.EligibleForBossProgress(player, player))
            peers.Insert(0, player);
        return peers;
    }
    internal const int NightmareMapPoints = 5;

    /// <summary>Computes the character's earned Atlas Passive Skill Points from all 3.29 sources:
    /// normal bonus maps (up to 100) + completed unique maps (up to
    /// <c>GameConstants.NumAtlasPointsFromUniqueMaps</c>, 10) + Nightmare T17 maps (up to 5)
    /// + consumed Atlas Books of Skill (6 pinnacle × 1 + 3 memory × 2 = 12)
    /// + completed Maven Invitations (up to 11). Each source goes through <see cref="AtlasPointRules.Points"/>.</summary>
    public static int ExpectedAtlasPassivePoints(Player player, ISavedData data) => ExpectedAtlasPassivePoints(player, data, null);

    /// <summary>The same, with <paramref name="adding"/> (a book being used) counted as consumed.</summary>
    internal static int ExpectedAtlasPassivePoints(Player player, ISavedData data, AtlasFeature.AtlasSkillBook? adding)
    {
        var bonus = AtlasProgress.BonusCompleted(data);
        var completed = AtlasProgress.Completed(data);
        int normal = 0, unique = 0, nightmare = 0;
        foreach (var node in AtlasProgress.Maps)
        {
            // The client does not count a unique map as an Atlas Objective (HasBonusObjective is false): its Unique
            // Maps line counts the completed ones (Agents/docs/protocol/21-hideouts.md section 4), also those the
            // Standard catch-up completed.
            if (node.IsUniqueMap)
            {
                if (completed.Contains(node.Id)) unique++;
            }
            else if (!bonus.Contains(node.Id)) continue;
            else if (node.IsNightmareMap) nightmare++;
            else if (node.HasBonusObjective) normal++;
        }
        int mapPoints = AtlasPointRules.Points(AtlasPointRules.Source.NormalMaps, Math.Min(MapCompletionPoints, normal))
            + AtlasPointRules.Points(AtlasPointRules.Source.UniqueMaps, Math.Min(AtlasFeature.UniqueMapPointsCap, unique))
            + AtlasPointRules.Points(AtlasPointRules.Source.NightmareMaps, Math.Min(NightmareMapPoints, nightmare));
        return mapPoints + AtlasFeature.AtlasQuestPassivePoints(player, adding);
    }

    internal static int ApplyBonusPoints(Player player, ISavedData data)
    {
        int before = player.Character.AtlasPassivePoints;
        int total = Math.Min(ushort.MaxValue, ExpectedAtlasPassivePoints(player, data));
        if (total <= before) return 0;
        player.Character.AtlasPassivePoints = (ushort)total;
        global::Game.SaveAccountAtlasPassives(player, player.Character.AtlasPassives, player.Character.AtlasPassivePoints);
        return total - before;
    }

    /// <summary>Recomputes Atlas passive points from map bonuses, Atlas Books of Skill, and Maven Invitations,
    /// persisting and sending 0x003d + 0x0018 whenever new points are earned.</summary>
    public static async Task<int> SyncAtlasPassivePoints(Player player, string label)
    {
        var modPlayer = PlayerOf(player);
        var data = WorldOf(modPlayer).AccountData;
        int earned = ApplyBonusPoints(player, data);
        await PublishBonusPoints(player, modPlayer, earned, label);
        return earned;
    }

    internal static async Task PublishBonusPoints(Player player, IPlayer modPlayer, int earned, string label)
    {
        await AtlasFeature.SyncTreeFlags(player);
        if (earned == 0) return;
        await global::Game.SendAtlasSlots(player, label);
        await Send(player, InstanceProtocol.GameMessage(
            InstanceProtocol.GameMessageSource.BackendError,
            earned == 1 ? InstanceProtocol.BackendErrorId.ReceivedAtlasPassivePoint1 : InstanceProtocol.BackendErrorId.ReceivedAtlasPassivePointN,
            numericArgs: earned == 1 ? null : [(0, earned)]),
            $"0x0018 Atlas passive point(s) earned: +{earned} (total {player.Character.AtlasPassivePoints})");
    }

    static IEnumerable<Player> InstanceClients(Player player)
    {
        var peers = InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance)
            && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed).ToList();
        return peers.Contains(player) ? peers : [player, .. peers];
    }

    // Deferred kills can run outside the frame. Both active and dormant roster reads can rebuild indexes.
    internal static Task<bool> CheckBossRoster(Player player, Func<GameArea, bool> check)
    {
        var area = player.Area;
        if (area.Owned || (!area.Driven && !player.Frames.Running)) return Task.FromResult(check(area));
        return player.Frames.Run(() => Task.FromResult(area.Owned && ReferenceEquals(player.Area, area)
            && check(area)));
    }

    static async Task CompleteMapOnBossKill(Player player, MonsterInfo monster)
    {
        // A Valdo Map completes Valdo's Oubliette when it is cleared (ValdoMaps), never its layout's own node.
        if (ValdoMaps.InValdoMap(player)) return;
        if (AtlasProgress.OfArea(PlayerOf(player).AreaId) is not { } node
            || !AtlasProgress.CompletesMap(node, monster)
            || !await CheckBossRoster(player, area => AtlasProgress.CompletesMap(node, monster, area))) return;
        await AtlasFeature.DropHigherTierMapOnCompletion(player, monster, node);
        await AtlasFeature.DropScryingOrbOnCompletion(player, monster, node);
        await CompleteMapObjective(player, node, monster.Name, monster);
    }

    // A bossless unique map completes once per instance: by its objective chest or by its own objective (Oba's fifth room).
    const string ObjectiveCompletedFlag = "Atlas/containerCompleted";

    internal static Task CompleteMapOnContainerOpened(Player player, string container) =>
        !ValdoMaps.InValdoMap(player)
        && StrongboxCatalog.IsUniqueMapObjectiveChest(player.Layout.Id, container)
        && AtlasProgress.OfArea(player.Layout.Id) is { IsUniqueMap: true } node
        && (player.Instance is null || player.Instance.SetState(ObjectiveCompletedFlag))
            ? CompleteMapObjective(player, node, StrongboxCatalog.FindUnique(container)?.Name ?? container)
            : Task.CompletedTask;

    static async Task CompleteMapObjective(Player player, AtlasProgress.Node node, string description, MonsterInfo? monster = null)
    {
        var peers = InstanceClients(player).ToList();
        if (monster is { } boss) await EldritchInfluence.OnMapBossKilled(player, boss, peers);
        bool witnessedAny = false;
        foreach (var peer in peers)
        {
            try
            {
                var modPeer = PlayerOf(peer);
                var data = WorldOf(modPeer).AccountData;
                var mapRun = global::Game.MapRunOf(peer);
                if (mapRun is { } completedRun
                    && completedRun.Mods.Get(Stat.MapZanaInfluence) == 1
                    && completedRun.Mods.Get(Stat.AstrolabeEnabledMap) == 1)
                    await global::Game.AwardAchievementItem(peer, "DeepwaterCrossContamination1_3");
                // A saved completion can also unlock its recipe on the next login.
                if (AtlasFeature.UnleashedRequirement(player.Layout.Id) != 0
                    && !AtlasFeature.EligibleForBossProgress(peer, player)) continue;
                bool again = AtlasProgress.Completed(data).Contains(node.Id);
                bool completed = AtlasProgress.Complete(data, [node]);
                bool meetsBonus = mapRun is { Atlas: true } run && AtlasProgress.MeetsBonusObjective(run, node);
                var caughtUp = StandardCatchUp.Apply(peer, data, node, meetsBonus);
                EldritchInfluence.SyncKiracProgress(peer, data, mapRun?.Area.Tier);
                bool bonus = meetsBonus && AtlasProgress.CompleteBonus(data, [node]);
                bool alreadyBonus = bonus || AtlasProgress.BonusCompleted(data).Contains(node.Id);
                bool witnessed = monster is { } witnessBoss && await MavenWitnessing.OnMapBossKilled(player, peer, witnessBoss, node);
                witnessedAny |= witnessed;
                int earned = bonus || completed && node.IsUniqueMap ? ApplyBonusPoints(peer, data) : 0;
                var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
                try
                {
                    if (completed || witnessed)
                    {
                        bool pastMasks = AtlasProgress.IsPastMasks(node);
                        if (pastMasks) await AtlasFeature.Refresh(peer, excludeReplay: node.Id);
                        await Send(peer, AtlasProgress.NodeMessage(node, bonus: completed ? bonus : alreadyBonus,
                            witnessed: witnessed, tangleCount: tangle, cleansingCount: cleansing),
                            $"0x01a4 Atlas map {(completed ? "completed" : "witnessed")}: {node.Name} ({node.Id}) by {description}{(witnessed ? " [Maven witnessed]" : "")}");
                        if (!pastMasks) await AtlasFeature.Refresh(peer);
                        if (completed) await modPeer.Tell($"Atlas: {node.Name} completed.");
                    }
                    // A map completed before: the client announces any 0x1a4 after the area entry as "{0} (Complete)"
                    // (ClientStrings AtlasMapCompleteNotification, Agents/docs/re/013-atlas-progress.md section 3), so the
                    // corner shows every run's completion; the node is already in both sets.
                    else
                    {
                        if (again && !(bonus && AtlasProgress.IsPastMasks(node)))
                            await Send(peer, AtlasProgress.NodeMessage(node, bonus: alreadyBonus, witnessed: false,
                                tangleCount: tangle, cleansingCount: cleansing),
                                $"0x01a4 Atlas map completed again: {node.Name} ({node.Id}) by {description}");
                        // A bonus objective done on a later run still refreshes the Atlas, repeat completion or not.
                        if (bonus) await AtlasFeature.Refresh(peer);
                    }
                    if (bonus || earned > 0)
                        await PublishBonusPoints(peer, modPeer, earned, "Atlas map objective completed");
                    else if (completed) await AtlasFeature.SyncTreeFlags(peer);
                }
                // The catch-up is saved after the run's own node is sent (Apply's doc), and also when a send above failed.
                finally { await StandardCatchUp.Announce(peer, data, caughtUp, mapRun?.Area.Tier); }
                await MemoryTears.OnMapCompleted(peer, node, monster);
                await AstrolabesAndVaults.OnMapCompleted(peer, node);
                await GameEvents.RunMapCompleted(peer);
                if (AtlasFeature.IsKiracMissionRun(mapRun))
                    await AtlasFeature.OnKiracMissionCompleted(peer);
                // The normal Atlas nodes (the 100 maps, the Guardians, the Vaal Temple and the T17 nodes), not the recipe nodes
                // (AtlasNode 140-181: Memory bosses, the Anomalies themselves) and not a Valdo's map.
                if (node.IsNormalMap && !ValdoMaps.InValdoMap(peer))
                    await AtlasAnomalies.TryDiscoverOnMapCompletion(peer, node.Region, mapRun?.Area.Tier ?? 0,
                        mapQuantity: mapRun?.Mods.Quantity ?? 0);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
        if (monster is { } finalBoss) await VoidstoneRewards.FinalBoss(player, finalBoss, node, witnessedAny);
    }

    /// <summary>This module's game data, built in a fixed order when it loads: before the Gateway listens, as the
    /// Gateway's own (WorldLoader). Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        AtlasProgress.LoadAtlasProgressData();
        AtlasFeature.LoadAtlasFeatureData();
        MavenWitnessing.LoadData();
        EldritchInfluence.LoadData();
        EldritchAltars.LoadData();
        MemoryTears.LoadData();
        AstrolabesAndVaults.LoadData();
        AtlasAnomalies.LoadData();
        ValdoMaps.LoadData();
        ReliquaryVaults.LoadData();
    }

    /// <summary>Empties the per-instance tables of the Valdo Maps when this module unloads, so a hot reload of
    /// the Atlas module does not keep the old load's state (and assembly) alive.</summary>
    sealed class FoilRewardTables : IDisposable
    {
        public void Dispose()
        {
            EldritchInfluence.PersistAllActive();
            MavenWitnessing.ClearTables();
            ValdoMaps.ClearTables();
        }
    }

    // Game can outlive Atlas. Give each load distinct delegates so an old cleanup cannot detach a replacement.
    sealed class PlayerRestoreScope : IDisposable
    {
        readonly Func<Player, Task> requirements = new(AtlasFeature.RestoreSavedProgress);
        readonly Func<Player, IEnumerable<(string Log, byte[] Message)>> messages = new(AtlasFeature.Restore);

        public PlayerRestoreScope()
        {
            RestoreAtlasRequirements = requirements;
            ExtraPlayerMessages = messages;
        }

        public void Dispose()
        {
            Interlocked.CompareExchange(ref RestoreAtlasRequirements, null, requirements);
            Interlocked.CompareExchange(ref ExtraPlayerMessages, null, messages);
        }
    }

    sealed class DeferCrucibleScope : IDisposable
    {
        public void Dispose()
        {
            if (MapBossFights.Current is { } fights) fights.DeferMavenHubSpawn = false;
        }
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        if (MapBossFights.Current is { } bossFights)
        {
            bossFights.DeferMavenHubSpawn = true;
            module.Lifetime.Own(new DeferCrucibleScope());
        }
        // First, so the gate sees the area the player's map was meant for, before Twist of Fate swaps it.
        GameEvents.MapOpening.Add(module.Manifest.Id, MapTierGate.Check);
        GameEvents.MapOpening.Add(module.Manifest.Id, AtlasKeystoneMechanics.OnMapOpening);
        MemoryTears.Register(module.Manifest.Id);
        module.Lifetime.Own(MemoryTears.CleanupOnUnload());
        AstrolabesAndVaults.Register(module.Manifest.Id);
        AtlasAnomalies.Register(module.Manifest.Id);
        ValdoMaps.Register(module.Manifest.Id);
        NightmareMaps.Register(module.Manifest.Id);
        module.Lifetime.Own(new FoilRewardTables());
        ReliquaryVaults.Register(module.Manifest.Id);
        module.Lifetime.Own(new PlayerRestoreScope());
        GameEvents.MapOpening.Add(module.Manifest.Id, AtlasProgress.ApplyScry);
        GameEvents.MapOpening.Add(module.Manifest.Id, AtlasProgress.ApplyCompletionQuantity);
        GameEvents.MapOpening.Add(module.Manifest.Id, VoidstoneRewards.DeviceOpening);
        MavenWitnessing.RegisterInvitationSlots(module.Manifest.Id);
        GameEvents.MapOpening.Add(module.Manifest.Id, MavenWitnessing.PlanInvitation);
        GameEvents.MapOpening.Add(module.Manifest.Id,
            request => request.OnActivated.Add(MavenWitnessing.ConsumeInvitationWitnesses));
        GameEvents.PlayerDied.Add(module.Manifest.Id, (player, _) => MavenWitnessing.OnPlayerDied(player));
        GameEvents.AreaPopulated.Add(module.Manifest.Id, VoidstoneRewards.TempleCreated);
        GameEvents.Drops.Add(module.Manifest.Id, VoidstoneRewards.Equipment);
        // After VoidstoneRewards: the Orb of Intention's extra strands go on its strand drops too.
        OriginatorPetalClusters.Register(module.Manifest.Id);
        GameEvents.Drops.Add(module.Manifest.Id, roll =>
        {
            OriginatorStrandDrops.Equipment(roll);
            if (roll.Monster.Rarity == MonsterRarity.Rare) MemoryAltarPetals.Drops(roll);
        });
        GameEvents.Kill.Add(module.Manifest.Id, kill =>
        {
            OriginatorPetals.OnKill(kill);
            if (kill.Monster.Rarity == MonsterRarity.Rare) MemoryAltarPetals.OnKill(kill);
        });
        GameEvents.PlayerEntered.Add(module.Manifest.Id, OriginatorPetals.OnEntered);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, OriginatorPetals.OnLeaving);
        GameEvents.PlayerDeath.Add(module.Manifest.Id, OriginatorPetals.OnDeath);
        module.Lifetime.Own(OriginatorPetals.CleanupOnUnload());
        GameHooks.MapAtlas.Add(module.Manifest.Id, (_, map, _, stats) =>
            AtlasFeature.FilterArenaEncounters(map.Area.Id, stats));
        GameEvents.AreaPopulated.Add(module.Manifest.Id, EldritchInfluence.OnAreaPopulated);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, EldritchInfluence.OnPlayerEntered);
        GameEvents.AreaQuestFlags.Add(module.Manifest.Id, EldritchInfluence.AreaQuestFlags);
        GameEvents.AreaQuestFlags.Add(module.Manifest.Id, AtlasFeature.VoidstoneAreaQuestFlags);
        GameEvents.InventoryItems.Add(module.Manifest.Id, (player, row) =>
            row == PlayerInventories.AtlasUpgrades
                ? MapBossFights.VoidstoneItems(ItemsOf(player), PersonalStashOf(player), ItemsFor(player), CharacterName(player))
                : null);
        GameEvents.BeforeEnterMessages.Add(
            module.Manifest.Id, player => AtlasFeature.PrimordialBeforeEnterMessages(player));
        GameEvents.AreaRuleset.Add(module.Manifest.Id, AtlasFeature.PrimordialAreaRuleset);
        GameEvents.AreaRuleset.Add(module.Manifest.Id, MavenWitnessing.AreaRulesetFor);
        GameEvents.AreaQuestFlags.Add(module.Manifest.Id, MavenWitnessing.TransientAreaFlags);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, async player =>
        {
            await EnvoyEncounters.OnPlayerEntered(player);
            await MavenWitnessing.OnPlayerEntered(player);
            await AtlasFeature.ArmKaruiKiracTalkTimer(player);
            if (AtlasFeature.IsKiracMissionRun(global::Game.MapRunOf(player)))
                await AtlasFeature.OnKiracMissionEntered(player);
        });
        GameEvents.PlayerDeath.Add(module.Manifest.Id, async death =>
        {
            if (global::Game.MapRunOf(death.Player) is { } run && AtlasFeature.IsKiracMissionRun(run))
                await AtlasFeature.OnKiracMissionDeath(death.Player, run);
        });
        GameEvents.AreaTick.Add(module.Manifest.Id, EnvoyEncounters.TickBinding);
        GameEvents.AreaTick.Add(module.Manifest.Id, MavenWitnessing.TickBinding);
        GameEvents.NpcTalk.Add(module.Manifest.Id, EnvoyEncounters.OnNpcTalk);
        GameEvents.ObjectUse.Add(module.Manifest.Id, MavenWitnessing.OnObjectUse);
        GameEvents.MessagesHandled.Add(module.Manifest.Id, MavenWitnessing.OnMessagesHandled);
        GameHooks.MonsterSpawned.Add(module.Manifest.Id, EldritchAltars.ApplyCombatStatsToMonster);
        GameEvents.Stats.Add(module.Manifest.Id, EldritchAltars.ApplyPlayerStats);
        GameEvents.IncomingDamage.Add(module.Manifest.Id, EldritchAltars.AdjustIncomingDamage);
        GameEvents.MonsterHitPlayer.Add(module.Manifest.Id, EldritchAltars.DropGroundOnPlayerHit);
        GameEvents.Drops.Add(module.Manifest.Id, EldritchAltars.ApplyDrops);
        GameEvents.ItemUse.Add(module.Manifest.Id, AtlasFeature.UseAtlasSkillBook);
        GameEvents.MapDeviceOpened.Add(module.Manifest.Id, AtlasFeature.AttachCarriedMapDeviceAlterations);
        GameEvents.MapDeviceOpened.Add(module.Manifest.Id, MavenWitnessing.SyncWritAccess);
        GameEvents.Packet(InstanceMapDevice.SelectEldritchAltarId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceMapDevice.SelectEldritchAltarLength) return false;
            var choice = InstanceMapDevice.ReadSelectEldritchAltar(bytes);
            return await MemoryTears.SelectMemoryAltar(player, choice)
                || await EldritchAltars.HandleSelectAltar(player, choice);
        });
        GameEvents.RulesetEvent.Add(module.Manifest.Id, MavenWitnessing.OnRulesetEvent);
        GameEvents.Command(module.Manifest.Id, "atlas_unlock", "/atlas_unlock (dev: grant Atlas beacons, invitations and primordial keys)", async (player, args) =>
        {
            int n = await AtlasFeature.EnsureUnlocked(player);
            await PlayerOf(player).Tell(n == 0 ? "Atlas: beacons and invitations already unlocked." : $"Atlas: granted {n} beacon/invitation flag(s).");
        });
        GameEvents.KillRecipients.Add(module.Manifest.Id, BossRecipientsAtDeath);
        GameEvents.MonsterKilled.Add(module.Manifest.Id, async kill =>
        {
            await EldritchAltars.OnMonsterKilled(kill.Player, kill.Monster);
            await CompleteMapOnBossKill(kill.Player, kill.Monster);
            await AtlasFeature.RecordPinnacleBossFlags(kill.Player, kill.Monster,
                kill.Monster.RecipientsAtDeath ?? InstanceClients(kill.Player));
            await EnvoyEncounters.OnBossKilled(kill.Player, kill.Monster);
            await MavenWitnessing.OnMonsterKilled(kill.Player, kill.Monster);
        });
        GameEvents.ContainerOpened.Add(module.Manifest.Id, CompleteMapOnContainerOpened);
        // A map's own objective (Oba's fifth room) completes it once per instance, as its objective chest would.
        GameEvents.MapObjectiveCompleted.Add(module.Manifest.Id, (player, objective) =>
            !ValdoMaps.InValdoMap(player)
            && AtlasProgress.OfArea(player.Layout.Id) is { } node && global::Game.MapRunOf(player) is not null
            && (player.Instance is null || player.Instance.SetState(ObjectiveCompletedFlag))
                ? CompleteMapObjective(player, node, objective) : Task.CompletedTask);
        // Minion, party, and non-playerKill deaths emit GameEvents.Kill without MonsterKilled.
        GameEvents.Kill.Add(module.Manifest.Id, kill =>
        {
            if (kill.PlayerKill) return;
            var monster = global::Game.ModMonster(kill.Monster, kill.At);
            if (EldritchInfluence.IsPrimordialBoss(kill.VarietyId))
            {
                var peers = kill.RecipientsAtDeath ?? BossRecipientsAtDeath(kill.Player, kill.VarietyId)!;
                kill.Later(() => EldritchAltars.ProcessMonsterKill(kill.Player, monster, peers));
            }
            else if (EldritchInfluence.ContextOf(kill.Player) is { } eCtx
                && EldritchInfluence.IsEldritchMonster(eCtx, monster.ObjectId, kill.VarietyId))
                kill.Later(() => EldritchAltars.OnMonsterKilled(kill.Player, monster));
            if (AtlasProgress.OfArea(kill.Player.Layout.Id) is { } node
                && node.FinalBosses.Contains(kill.VarietyId))
            {
                kill.Later(() => CompleteMapOnBossKill(kill.Player, monster));
            }
            if (AtlasFeature.IsPinnacleOrAtziriBoss(kill.Player.Layout.Id, kill.VarietyId))
            {
                var peers = kill.RecipientsAtDeath
                    ?? BossRecipientsAtDeath(kill.Player, kill.VarietyId)
                    ?? InstanceClients(kill.Player);
                kill.Later(() => AtlasFeature.RecordPinnacleBossFlags(kill.Player, monster, peers));
            }
            if (EnvoyEncounters.PostBossEnvoyForKill(kill.Player.Layout.Id, kill.VarietyId) is not null)
                kill.Later(() => EnvoyEncounters.OnBossKilled(kill.Player, monster));
            if (kill.Player.Layout.Id is MavenWitnessing.MavenHubAreaId or MavenWitnessing.MavenBossAreaId
                || MavenWitnessing.IsVoidWitnessArea(kill.Player.Layout.Hash)
                || MavenWitnessing.WatchesConqueror(kill.Player, kill.VarietyId))
                kill.Later(() => MavenWitnessing.OnMonsterKilled(kill.Player, monster));
        });
        GameEvents.Command(module.Manifest.Id, "atlas_complete", "/atlas_complete <map name or AtlasNode id | all> (dev: mark Atlas maps completed, saved)",
            async (player, args) =>
            {
                string what = string.Join(' ', args);
                IReadOnlyList<AtlasProgress.Node> nodes = what.Equals("all", StringComparison.OrdinalIgnoreCase) ? AtlasProgress.Maps
                    : AtlasProgress.Find(what) is { } found ? [found] : [];
                if (nodes.Count == 0)
                {
                    await PlayerOf(player).Tell($"No Atlas map '{what}'. Usage: /atlas_complete <map name or AtlasNode id | all>");
                    return;
                }
                var data = WorldOf(player).AccountData;
                AtlasProgress.Complete(data, nodes);
                AtlasProgress.CompleteBonus(data, nodes);
                EldritchInfluence.SyncKiracProgress(player, data);
                int earned = ApplyBonusPoints(player, data);
                if (nodes.Count == 1)
                    await PlayerOf(player).Send(AtlasProgress.NodeMessage(nodes[0]),
                        $"0x01a4 /atlas_complete {nodes[0].Name} ({nodes[0].Id})");
                await PlayerOf(player).Tell(nodes.Count == 1 ? $"Atlas: {nodes[0].Name} completed." : $"Atlas: {nodes.Count} maps completed.");
                await PublishBonusPoints(player, PlayerOf(player), earned, "/atlas_complete");
            });
        GameEvents.Command(module.Manifest.Id, "atlas_reset", "/atlas_reset (dev: clear the Atlas's completed maps)", async (player, args) =>
        {
            var data = WorldOf(player).AccountData;
            AtlasProgress.Reset(data);
            MavenWitnessing.ClearWitnessedAreas(data);
            await AtlasFeature.SyncTreeFlags(player);
            var slots = AtlasFeature.SlotsOf(PlayerOf(player));
            var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
            await PlayerOf(player).Send(AtlasProgress.EmptyMessage(AtlasProgress.VoidstoneMask(slots), tangle, cleansing, clearWitnessed: true),
                "0x01a3 /atlas_reset");
            await PlayerOf(player).Tell("Atlas: progress cleared.");
        });
        GameEvents.Packet(InstanceEntities.AtlasAllocateId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            var (preset, node) = InstanceEntities.ReadAtlasAllocate(bytes);
            await AtlasFeature.ChangeAtlasPassive(player, preset, node, allocate: true);
            return true;
        });
        GameEvents.Packet(InstanceEntities.AtlasRefundId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            var (preset, node, goldFlag) = InstanceEntities.ReadAtlasRefund(bytes);
            await AtlasFeature.ChangeAtlasPassive(player, preset, node, allocate: false, gold: goldFlag != 0);
            return true;
        });
        GameEvents.Packet(InstanceEntities.AtlasRefundAllId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await AtlasFeature.RefundAllAtlasPassives(player, bytes[2]);
            return true;
        });
        GameEvents.Packet(InstanceEntities.AtlasResetAllId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await AtlasFeature.ResetAtlasPassivesFree(player, bytes[2]);
            return true;
        });
        GameEvents.Packet(InstanceEntities.AtlasTreeTabId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await AtlasFeature.SelectPreset(player, bytes[2]);
            return true;
        });
        GameEvents.Packet(InstanceEntities.AtlasTreeRenameId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await AtlasFeature.RenameAtlasPreset(player, InstanceEntities.ReadAtlasTreeRename(bytes));
            return true;
        });
        GameEvents.Packet(InstanceEntities.AtlasWindowRequestId).Add(module.Manifest.Id, async (player, _) =>
        {
            var stats = global::MtxStatisticTracking.MapDeviceEntries(player);
            await Send(player, InstanceEntities.MapDeviceStatsReply(stats),
                $"0x0091 map device tracker reply: {stats.Count} row(s)");
            if (AtlasFeature.VaultPassMessage(player) is { } pass)
                await Send(player, pass, "0x012a Atlas Vault Pass");
            if (global::Game.AtlasPresetsNeedingReload(player) is { Length: > 0 } presets)
                await PlayerOf(player).Tell($"Atlas presets {string.Join(", ", presets.Select(i => i + 1))} have saved passives that could not be loaded. Restore the matching game data and re-enter before editing them.");
            return true;
        });
        GameEvents.Packet(InstanceMapDevice.AtlasScryId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceMapDevice.AtlasScryLength) return false;
            await AtlasFeature.ScrySwap(player, InstanceMapDevice.ReadAtlasScry(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMapDevice.UseItemOnAtlasNodeId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceMapDevice.UseItemOnAtlasNodeLength) return false;
            await AtlasFeature.UseItemOnNode(player, InstanceMapDevice.ReadUseItemOnAtlasNode(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMapDevice.UseItemTypeOnAtlasNodeId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceMapDevice.UseItemTypeOnAtlasNodeLength) return false;
            await AtlasFeature.UseItemTypeOnNode(player, InstanceMapDevice.ReadUseItemTypeOnAtlasNode(bytes));
            return true;
        });
        GameEvents.Command(module.Manifest.Id, "atlas_scry", "/atlas_scry (opens the Atlas in scrying mode)",
            async (player, _) => await AtlasFeature.OpenScrying(player, 0));
        GameEvents.Packet(InstanceMapDevice.SocketId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await AtlasFeature.SocketVoidstone(player,
                InstanceMapDevice.ReadSocket(bytes).ItemId);
            return true;
        });
        // Taking a socketed stone off is C→S 0x28 from inventory 40, not 0xf6. Clicking a Voidstone in the bag
        // (without Ctrl) is also 0x28; the Atlas window does not send 0xf6 unless Ctrl is held, so that click
        // has to socket the stone itself. Dropping onto a socket is C→S 0x2a into inventory 40.
        GameEvents.Packet(InstanceItems.PickUpItemId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            return await AtlasFeature.PickVoidstone(player,
                InstanceItems.ReadPickUpItem(bytes));
        });
        GameEvents.InventoryPlace.Add(module.Manifest.Id, async (player, place) =>
        {
            if (place.InventoryId != PlayerInventories.InventoryId(PlayerInventories.AtlasUpgrades)) return false;
            var held = ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault();
            if (held is not null && ItemsFor(player).ByHash(held.Item.TypeHash) is { } type
                && MapBossFights.Current.StoneByItem(type.Id) is not null)
            {
                await AtlasFeature.SocketVoidstone(player, held.Id);
            }
            return true;
        });
        GameEvents.InventoryItemAction.Add(module.Manifest.Id, async (player, action) =>
        {
            if (action.InventoryId != PlayerInventories.InventoryId(PlayerInventories.AtlasUpgrades)) return false;
            return await AtlasFeature.HandleVoidstoneItemAction(player, action);
        });
        GameEvents.NpcQuestConversation.Add(module.Manifest.Id, AtlasFeature.KiracStarterConversation);
        // Kirac's heard league flags (NPCTalk col 15) and Nameless Seer scrying option.
        // Kirac's DispatchRulesetEvent("open_maven_invitation …") is handled via GameEvents.RulesetEvent above.
        GameEvents.NpcOptionPicked.Add(module.Manifest.Id, async (player, talk) =>
        {
            if (AtlasFeature.KiracHeardFlags(player, talk) is { Count: > 0 } heard)
                await SetLeagueQuestFlags(player, heard);
            await EnvoyEncounters.OnNpcOptionPicked(player, talk);
            if ((talk.Script is not null && talk.Script.Contains("scry", StringComparison.OrdinalIgnoreCase))
                || string.Equals(talk.Option, "Scry a Map", StringComparison.OrdinalIgnoreCase))
                await AtlasFeature.OpenScrying(player, player.TalkingTo);
            return true;
        });
    }
}

public static class AtlasFeature
{
    // Guaranteed Atlas encounters bypass the random league gate in boss arenas.
    // Use destination ids, since tier zero and recipe destinations also include non-boss areas.
    internal static bool IsBossDestination(string id) => id is
        MavenWitnessing.MavenHubAreaId or MavenWitnessing.MavenBossAreaId
        or EldritchInfluence.TangleMiniBossArea or EldritchInfluence.CleansingMiniBossArea
        or EldritchInfluence.CleansingBossArea or EldritchInfluence.TangleBossArea
        or MemoryTears.MomentOfTraumaArea or MemoryTears.MomentOfLonelinessArea or MemoryTears.MomentOfReverenceArea
        or "MapWorldsMemoryBoss1_Uber" or "MapWorldsMemoryBoss2_Uber" or "MapWorldsMemoryBoss3_Uber"
        or "MapWorldsShapersRealm" or "MapAtlasShapersRealm" or "MapWorldsElderArena" or "MapWorldsElderArenaUber"
        or "MapAtziri1" or "MapAtziri2" or "Synthesis_MapBoss" or "AtlasExilesBoss5"
        or "AtlasExilesBoss1" or "AtlasExilesBoss2" or "AtlasExilesBoss3" or "AtlasExilesBoss4"
        or "AtlasExilesBoss1Uber" or "AtlasExilesBoss2Uber" or "AtlasExilesBoss3Uber" or "AtlasExilesBoss4Uber"
        or "MavenAtlasExile1" or "MavenAtlasExile2" or "MavenAtlasExile3" or "MavenAtlasExile4"
        or "MavenElderGuardian1" or "MavenElderGuardian2" or "MavenElderGuardian3" or "MavenElderGuardian4"
        or "AbyssLeagueBoss3" or "AzmeriLeagueBoss" or "BetrayalMastermindFight" or "ChayulaLeagueTowerBoss"
        or "FaridunLeagueBoss" or "HarvestLeagueBoss" or "UltimatumArenaEndgame" or "MapWorldsUltimatumBossArena"
        or "3_ProphecyBoss" or "SettlersBossFallenStar" or "SettlersBossPirateCove" or "SettlersBossAlleyway"
        or "BestiaryLeague_TigerBoss" or "BestiaryLeague_CrabBoss" or "BestiaryLeague_ScorpBoss" or "BestiaryLeague_BirdBoss"
        || id.StartsWith("MapWorldsElder_", StringComparison.Ordinal);

    // Only passive bonuses are present here. Invitation modifiers and scripted rewards are applied separately.
    internal static void FilterArenaEncounters(string areaId, Dictionary<uint, int> atlas)
    {
        // Reliquaries have a relic chest and no monster packs to guard an additional strongbox.
        if (!IsBossDestination(areaId))
        {
            if (ReliquaryVaults.IsVault(areaId)) atlas.Remove(Stat.MapNumExtraStrongboxes);
            return;
        }
        atlas.Remove(Stat.MapNumExtraStrongboxes);
        atlas.Remove(Stat.MapSpawnExtraTormentSpirits);
    }

    /// <summary>Saved QuestFlags only. SessionQuestFlags (PickUpMavenAlteration, HaveTangleMapDeviceAlteration, …)
    /// are never written to the save: granting them on every area re-fires the client's "beacon complete" toast.</summary>
    internal static readonly string[] UnlockFlags =
    [
        "HaveMavenMapDeviceAlteration",
        "HaveMavenMapVoid1", "HaveMavenMapVoid2", "HaveMavenMapVoid3", "HaveMavenMapVoid4", "HaveMavenMapVoid5",
        "HaveMavenMapVoid6",
        "HaveMavenMapAtlas1", "HaveMavenMapAtlas2", "HaveMavenMapAtlas3", "HaveMavenMapAtlas4", "HaveMavenMapAtlas5",
        "MavenFirstMapBossCapture", "MavenFirstInvitation", "MavenFirstVoidBossCapture",
        "SeenMavenBoss", "MavenMapDropped", "Met-EnvoyMaven", "Met-EnvoyEater", "Met-EnvoyExarch",
        "HaveTangleKey1", "HaveTangleKey2",
        "HaveCleansingFireKey1", "HaveCleansingFireKey2",
        "CleansingBossDefeated", "ConsumeBossDefeated", "MavenEnragedDefeated",
        "KiracOnTheMapDeviceSeen", "KiracOnTangleLureSeen", "KiracOnCleansingFireLureSeen",
        "KiracOnCleansingFireKey1Seen", "KiracOnCleansingFireKey2Seen",
        "KiracOnTangleKey1Seen", "KiracOnTangleKey2Seen",
        // ShaperDefeated disambiguates the shared Shaper/Uber Elder node on old saves.
        "ElderDefeated", "SirusDefeated",
    ];

    /// <summary>Map-device beacons and Maven invitation gates (Player +0x1d0, bit = id − 1). Applied onto
    /// <see cref="Player.LeagueQuestFlags"/> before the player object is built so a later 0x02bc does not toast.
    /// AtlasMavenFightComplete1–4 (979–982) make Kirac's "Invitation: The Atlas" the fifth fight; 885 MavenBossComplete
    /// is omitted so the Nucleus still has its later phases.</summary>
    internal static readonly int[] UnlockLeagueFlags =
    [
        6, 7,                         // Unlocked5thMapDeviceSlot, Unlocked6thMapDeviceSlot
        225, 351, 352,                // MapDeviceMavenUnlocked, MapDeviceTangleUnlocked, MapDeviceCleansingFireUnlocked
        219, 220, 221, 222, 708, 709, // PrimordialWatchstoneUnlocked Maven / UberElder / Tangled / CleansingFire + QuestRewards#111 Eldritch / Originator
        290, 607,                     // VoidstoneSocketed, PickedUpVoidstone
        1019,                         // AtlasMavenCollectedEnoughMaps
        1100, 1101, 1102, 1103, 1104, 1161, // VoidMavenCollectedEnoughMaps1–6
        979, 980, 981, 982,           // AtlasMavenFightComplete1–4 → Kirac offers Atlas5
        MavenWitnessing.LqfMavenBossUnlocked, MavenWitnessing.LqfVoidQuestUnlocked,
    ];

    internal static readonly int[] DeviceSlotLeagueFlags = [6, 7];

    // Keep earned boss recipe requirements when the development beacon command runs.
    internal static readonly int[] StripLeagueFlags = [374, 317];

    internal static async Task<bool?> KiracStarterConversation(Player player, uint id, SpawnedNpc npc)
    {
        const int tookStarterMap = 216, enteredMap = 1037;
        const int introductionOption = 3;
        var flags = player.Character.LeagueQuestFlags;
        bool alreadyDone;
        lock (flags) alreadyDone = flags.Contains(tookStarterMap) || flags.Contains(enteredMap);
        if (player.Layout.Id != "2_11_endgame_town" || npc.Npc.Id != "Metadata/NPC/Epilogue/Kirac"
            || !player.Character.HasQuestFlag(Quests.EndGameAvailable)
            || alreadyDone) return null;

        // NPCTalk 2257 has a start flag but is categorized as Gossip. The next rows, 2258 and 2297,
        // have the manual-start sentinel. Leave their choices visible before the pre-granted Atlas
        // flags can advance unrelated automatic Elder and Maven conversations.
        bool notIntroduced = false;
        if (global::Game.Npcs.TalkOf(npc.Npc, introductionOption) is { StartLeagueFlag: int introduced } introduction)
        {
            lock (flags) notIntroduced = !flags.Contains(introduced);
            if (notIntroduced)
            {
                await global::Game.ExecuteQuestConversation(player, id, npc, introduction);
                if (player.InNpcTalk) return true;
            }
        }
        return false;
    }

    // Kirac's rows (NPCs.dat 410, also the hideout Kirac's) mark their conversation heard with league quest flags
    // (NPCTalk column 15), which open his next ones. Reward rows are left to their reward offer.
    internal static List<int> KiracHeardFlags(Player player, NpcCatalog.Talk talk)
    {
        if (talk.Npc != 410 || talk.RewardOffer is not null) return [];
        lock (player.Character.LeagueQuestFlags)
            return [.. talk.HeardLeagueFlags.Where(f => !player.Character.LeagueQuestFlags.Contains(f))];
    }

    // ---- Pinnacle & Atziri LeagueProgressQuestFlags (client.db QuestFlags / LeagueProgressQuestFlags) ----

    const string Atziri1Variety = "Metadata/Monsters/Atziri/Atziri";
    const string Atziri2Variety = "Metadata/Monsters/Atziri/Atziri2";
    const string ShaperVariety = "Metadata/Monsters/AtlasBosses/TheShaperBoss";
    const string ElderVariety = "Metadata/Monsters/AtlasBosses/TheElder/TheElder";
    const string UberElderElderVariety = "Metadata/Monsters/AtlasBosses/TheElder/TheElderUber";
    const string UberElderShaperVariety = "Metadata/Monsters/AtlasBosses/TheShaperBossUberElder";
    const string SirusVariety = "Metadata/Monsters/AtlasExiles/AtlasExile5";
    const string MavenBrainVariety = "Metadata/Monsters/MavenBoss/MavenBrainBoss";
    const string EaterVariety = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss";
    const string ExarchVariety = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss";
    const string VenariusVariety = "Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss";

    internal static bool IsPinnacleOrAtziriBoss(string areaId, string varietyId) => varietyId switch
    {
        Atziri1Variety => areaId == "MapAtziri1",
        Atziri2Variety => areaId == "MapAtziri2",
        ShaperVariety => areaId is "MapWorldsShapersRealm" or "MapAtlasShapersRealm",
        ElderVariety => areaId == "MapWorldsElderArena",
        UberElderElderVariety or UberElderShaperVariety => areaId == "MapWorldsElderArenaUber",
        SirusVariety => areaId == "AtlasExilesBoss5",
        MavenBrainVariety => areaId == MavenWitnessing.MavenBossAreaId,
        EaterVariety => areaId == "MapWorldsPrimordialBoss4",
        ExarchVariety => areaId == "MapWorldsPrimordialBoss3",
        VenariusVariety => areaId == "Synthesis_MapBoss",
        _ => false,
    };

    static bool IsUberBossRun(Player player, MapDevice.Run? run, uint keystoneStat = 0)
    {
        if (run is { Area.Level: >= 85 }) return true;
        if (run is { ItemRow: >= 4179 and <= 4185 }) return true;
        if (run?.Mods.Get(Stat.MapMonsterDamageTakenPlusPctFinalFromAtlasKeystone) < 0) return true;
        if (keystoneStat != 0 && player.Instance.AreaStats(() => global::Game.AreaLeagueStats(player)).GetValueOrDefault(keystoneStat) > 0)
            return true;
        return false;
    }

    // MapDeviceRecipes.__col12 on the four-fragment UberBoss rows is a league flag, independent of
    // the character's LeagueProgressQuestFlags. EldritchInfluence and MemoryTears own their story flags.
    const int ShaperComplete = 318, UberElderComplete = 319, SirusComplete = 347;
    const int CortexComplete = 91, MavenComplete = 885;

    internal static bool EligibleForBossProgress(Player peer, Player source) =>
        !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, source.Instance)
        && peer.PlayerLife > 0 && !HardcoreProgressBlocked(peer);

    internal static int UnleashedRequirement(string area) => area switch
    {
        "MapWorldsShapersRealm" or "MapAtlasShapersRealm" => ShaperComplete,
        "MapWorldsElderArenaUber" => UberElderComplete,
        "AtlasExilesBoss5" => SirusComplete,
        "Synthesis_MapBoss" => CortexComplete,
        MavenWitnessing.MavenBossAreaId => MavenComplete,
        _ => 0,
    };

    // Old saves have account Atlas completions. Shaper and Uber Elder share node 145, so the
    // character that cleared it must also supply the matching kill flag. Never infer both from that node.
    static IEnumerable<int> SavedRequirements(IReadOnlySet<string> completed, Func<string, bool> earned)
    {
        if (completed.Contains("SirusBoss")) yield return SirusComplete;
        if (completed.Contains("MavenBoss")) yield return MavenComplete;
        // The ordinary and Unleashed nodes share the area. OfArea resolves the ordinary node first.
        if (completed.Contains("Synthesis_MapBoss") || completed.Contains("UberCortexBoss"))
            yield return CortexComplete;
        if (completed.Contains("ShaperBoss"))
        {
            if (earned("ShaperDefeated")) yield return ShaperComplete;
            if (earned("UberElderDefeated")) yield return UberElderComplete;
        }
    }

    internal static Task RestoreSavedProgress(Player player)
    {
        if (!Saves.IsOpen) return Task.CompletedTask;
        global::Game.EnsureAccountAtlasMigrated(player);
        return RestoreRequirements(player, AtlasProgress.Completed(WorldOf(PlayerOf(player)).AccountData));
    }

    static async Task RestoreRequirements(Player player, IReadOnlySet<string> completed)
    {
        if (!Saves.IsOpen || HardcoreProgressBlocked(player)) return;
        var character = player.Character;
        List<int>? missing = null;
        if (completed.Count > 0)
        {
            foreach (int id in SavedRequirements(completed, character.EarnedQuestFlag))
                if (!character.HasLeagueQuestFlag(id)) (missing ??= []).Add(id);
        }
        // Party credit can precede a player's first personal map completion.
        missing = EldritchInfluence.AddStoryPrerequisites(player, PrimordialBoss.Tangle, missing);
        missing = EldritchInfluence.AddStoryPrerequisites(player, PrimordialBoss.CleansingFire, missing);
        if (missing is null) return;
        PersonalStashOf(player).ChangeLeagueQuestFlags(missing, true);
        await SyncLeagueQuestFlagsFromStash(player, missing);
    }

    /// <summary>Sets character <c>LeagueProgressQuestFlags</c> (<c>KilledAtziri</c>, <c>KilledAtziri2</c>,
    /// normal and <c>Uber*Defeated</c> pinnacle flags) for every live party member in the boss arena.</summary>
    internal static async Task RecordPinnacleBossFlags(Player player, MonsterInfo monster, IEnumerable<Player> peers)
    {
        string areaId = player.Layout.Id;
        string varietyId = monster.VarietyId;
        if (!IsPinnacleOrAtziriBoss(areaId, varietyId) || ValdoMaps.InValdoMap(player)) return;

        // Uber Elder requires both The Elder and The Shaper dead before crediting defeat.
        if (areaId == "MapWorldsElderArenaUber")
        {
            string other = varietyId == UberElderElderVariety ? UberElderShaperVariety : UberElderElderVariety;
            if (!await AtlasModule.CheckBossRoster(player, area =>
                !area.Monsters.Values.Concat(area.DormantRoster.Values).Any(m =>
                    !m.Dead && m.Life > 0 && m.Variety?.Id == other
                    && (monster.ObjectId == 0 || m.ObjectId != monster.ObjectId)))) return;
        }

        var run = global::Game.MapRunOf(player);
        List<string> flags = [];
        switch (varietyId)
        {
            case Atziri1Variety:
                flags.Add("KilledAtziri");
                break;
            case Atziri2Variety:
                flags.Add("KilledAtziri2");
                break;
            case ShaperVariety:
                flags.Add("ShaperDefeated");
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberShaper)) flags.Add("UberShaperDefeated");
                break;
            case ElderVariety:
                flags.Add("ElderDefeated");
                break;
            case UberElderElderVariety:
            case UberElderShaperVariety:
                flags.Add("UberElderDefeated");
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberShaper)) flags.Add("UberUberElderDefeated");
                break;
            case SirusVariety:
                flags.Add("SirusDefeated");
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberSirus)) flags.Add("UberSirusDefeated");
                break;
            case MavenBrainVariety:
                flags.Add("MavenEnragedDefeated");
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberMaven)) flags.Add("UberMavenDefeated");
                break;
            case EaterVariety:
                flags.Add("ConsumeBossDefeated");
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberEaterOfWorlds)) flags.Add("UberEaterDefeated");
                break;
            case ExarchVariety:
                flags.Add("CleansingBossDefeated");
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberSearingExarch)) flags.Add("UberExarchDefeated");
                break;
            case VenariusVariety:
                if (IsUberBossRun(player, run, Stat.AtlasKeystoneUberCortex)) flags.Add("UberVenariusDefeated");
                break;
        }
        int requirement = UnleashedRequirement(areaId);
        if (flags.Count == 0 && requirement == 0) return;
        foreach (var peer in peers.ToArray())
        {
            if (!EligibleForBossProgress(peer, player)) continue;
            try
            {
                if (requirement > 0 && !peer.Character.HasLeagueQuestFlag(requirement))
                    await SetLeagueQuestFlags(peer, [requirement]);
                if (!EligibleForBossProgress(peer, player)) continue;
                var missing = flags.Where(f => !ClientHasQuestFlag(peer, f)).ToList();
                if (missing.Count > 0) await SetQuestFlags(peer, missing);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        }
    }

    // ---- Karui Shores Kirac idle timer & MapMission-* QuestFlags ----

    const string KiracNpcId = "Metadata/NPC/Epilogue/Kirac";
    // Verified in metadata/npc/epilogue/kirac.ot: min_random_dialogue_time += 180, max_random_dialogue_time += 300.
    const float KiracTalkTimerDefaultSeconds = 180f;

    /// <summary>Arms Kirac's <c>kirac_talktimer</c> on Karui Shores (<c>2_11_endgame_town</c>) entry when declared as a
    /// shared StateMachine timer. In 3.29.3d <c>kirac.ot</c>, <c>kirac_talktimer</c> is client-local (<c>define_timer</c>
    /// under <c>client { StateMachine }</c>, started by <c>ControlZone.on_enter</c> with 180..300s) and
    /// <c>object_types.shared_timers</c> is empty, so guarding with <see cref="StateMachineData.IndexOfTimer"/> avoids
    /// sending a mismatched shared-timer count.</summary>
    internal static async Task ArmKaruiKiracTalkTimer(Player player)
    {
        if (player.Layout.Id != "2_11_endgame_town" || player.Closed || player.LeavingArea) return;
        uint npcId = 0;
        SpawnedNpc? kirac = null;
        lock (player.Npcs)
        {
            foreach (var (id, entry) in player.Npcs)
            {
                if (string.Equals(entry.Npc.Id, KiracNpcId, StringComparison.Ordinal))
                {
                    npcId = id;
                    kirac = entry;
                    break;
                }
            }
        }
        if (npcId == 0 || kirac?.Npc.StateMachine is not { } sm || kirac.Npc.Components is not { } comps) return;
        if (sm.IndexOfTimer("kirac_talktimer") < 0) return;
        int smIdx = comps.ToList().IndexOf("StateMachine");
        if (smIdx < 0) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await global::Game.SendWorldRecord(player, npcId,
                InstanceEntities.StateMachineUpdate(npcId, (byte)smIdx, sm.SetTimer("kirac_talktimer", KiracTalkTimerDefaultSeconds)),
                $"0x02bc Kirac 0x{npcId:x} kirac_talktimer={KiracTalkTimerDefaultSeconds:0}s");
        }
        finally { Program.ViewOf.Value = previous; }
    }

    internal static bool IsKiracMissionRun(MapDevice.Run? run) =>
        run is not null
        && (run.Mods.Get(Stat.MapAtlasMission) > 0
            || run.Mods.Get(Stat.MapMissionId) > 0
            || (run.ContentData?.ContainsKey("atlas.shapedNode") == true)
            || (run.ContentData?.TryGetValue("memory.itemId", out string? mem) == true
                && mem.Contains("Kirac", StringComparison.OrdinalIgnoreCase)));

    internal static async Task OnKiracMissionEntered(Player player)
    {
        if (player.Instance is null) return;
        if (!player.Instance.ContentState.TryAdd($"atlas.missionOpened:{player.Id}", "1")) return;
        var clear = new List<string>(2);
        if (ClientHasQuestFlag(player, "MapMission-Complete")) clear.Add("MapMission-Complete");
        if (ClientHasQuestFlag(player, "MapMission-Failed")) clear.Add("MapMission-Failed");
        if (clear.Count > 0) await SetQuestFlags(player, clear, on: false);
        if (!ClientHasQuestFlag(player, "MapMission-MapOpened"))
            await SetQuestFlags(player, ["MapMission-MapOpened"]);
    }

    internal static async Task OnKiracMissionCompleted(Player player)
    {
        if (ClientHasQuestFlag(player, "MapMission-Failed"))
            await SetQuestFlags(player, ["MapMission-Failed"], on: false);
        if (!ClientHasQuestFlag(player, "MapMission-Complete"))
            await SetQuestFlags(player, ["MapMission-Complete"]);
    }

    internal static async Task OnKiracMissionDeath(Player player, MapDevice.Run run)
    {
        if (ClientHasQuestFlag(player, "MapMission-Complete") || ClientHasQuestFlag(player, "MapMission-Failed"))
            return;
        if (MapDevice.OpenOf(run.Owner) is { PortalsLeft: > 0 }) return;
        await SetQuestFlags(player, ["MapMission-Failed"]);
    }

    internal static async Task<int> EnsureUnlocked(Player player)
    {
        var missing = UnlockFlags.Where(f => !ClientHasQuestFlag(player, f)).ToList();
        List<int> missingLeague, presentStrip;
        lock (player.Character.LeagueQuestFlags)
        {
            missingLeague = UnlockLeagueFlags.Where(id => !player.Character.LeagueQuestFlags.Contains(id)).ToList();
            presentStrip = StripLeagueFlags.Where(id => player.Character.LeagueQuestFlags.Contains(id)).ToList();
        }
        int n = 0;
        if (missing.Count > 0)
        {
            await SetQuestFlags(player, missing);
            n += missing.Count;
        }
        if (missingLeague.Count > 0)
        {
            await SetLeagueQuestFlags(player, missingLeague, on: true);
            n += missingLeague.Count;
        }
        if (presentStrip.Count > 0)
            await SetLeagueQuestFlags(player, presentStrip, on: false);
        return n;
    }

    /// <summary>One 0x01a3 before 0x21 replaces the sets, then 0x01a4 restores completions beyond the masks.
    /// Atlas tree unlock/active flags are put on the connection here, before <c>PlayerForCreation</c> reads them.</summary>
    internal static IEnumerable<(string Log, byte[] Message)> Restore(Player player)
    {
        int activeBefore = AtlasActivePreset(player);
        ApplyTreeFlags(player);
        bool activeReset = AtlasActivePreset(player) != activeBefore;
        var modPlayer = PlayerOf(player);
        MapBossFights.EnsureVoidstonesMigrated(ItemsOf(player), PersonalStashOf(player), ItemsFor(player), CharacterName(player));
        var data = WorldOf(modPlayer).AccountData;
        EldritchInfluence.SyncKiracProgress(player, data);
        var completed = AtlasProgress.Completed(data);
        var bonusCompleted = AtlasProgress.BonusCompleted(data);
        bool pointsChanged = AtlasModule.ApplyBonusPoints(player, data) > 0;
        var slots = SlotsOf(modPlayer);
        byte stones = AtlasProgress.VoidstoneMask(slots);
        var (tangle, cleansing) = PrimordialTrackerCounts(data);
        var witnessed = MavenWitnessing.WitnessedAreaHashes(data);
        var memoryLines = MemoryTears.ActiveLinesWire(data);
        var shapedRegions = AstrolabesAndVaults.ShapedRegionsWire(data);
        yield return ("0x003c Atlas tree names", global::Game.AtlasTreeNamesMessage(player));
        foreach (int slot in slots.Order())
            yield return ($"0x01a5 Atlas voidstone entry: slot {slot} (region bit {AtlasProgress.RegionBit(slot)}) = 1",
                AtlasProgress.VoidstoneDeltaMessage(slot, socketed: true));
        yield return ($"0x01a3 Atlas progress, {completed.Count} map(s) completed, "
                + $"{AtlasProgress.BonusObjectives(data)} bonus objective(s), {witnessed.Count} Maven witnessed, "
                + $"voidstones 0x{stones:X2} ({slots.Count}), tangle {tangle}, cleansing {cleansing}, "
                + $"lines {memoryLines.Count}, shaped {shapedRegions.Count}",
            AtlasProgress.FullMessage(completed, bonusCompleted, stones, tangle, cleansing, AtlasProgress.ScryPairs(data),
                witnessedAreas: witnessed,
                memoryLines: memoryLines.Count > 0 ? memoryLines : null,
                shapedRegions: shapedRegions.Count > 0 ? shapedRegions : null));
        foreach (var replay in ReplayCompletions(completed, bonusCompleted, tangle, cleansing))
            yield return replay;
        // The presets in the player batch were built before the budget above changed or a locked active tree fell back
        // to tree I: send them again so the tree's counter and active tab follow on this login.
        if (pointsChanged || activeReset)
            foreach (var message in global::Game.AtlasPresetMessages(player, (pointsChanged, activeReset) switch
            {
                (true, true) => "after the map points and the tree fell back",
                (true, false) => "after the map points",
                _ => "after the tree fell back",
            }))
                yield return message;
    }

    /// <summary>Completed bonus objectives needed for Atlas trees I, II and III (<c>AtlasTrees.UnlockObjective</c>:
    /// "Unlocked at 50 / 100 bonus Atlas objectives completed"), counted by
    /// <see cref="AtlasProgress.BonusObjectives"/>.</summary>
    internal static readonly int[] TreeUnlockMaps = [0, 50, 100];

    /// <summary>AtlasTrees' flag columns for trees II and III: Unlocked (329, 331) and Active (330, 332).</summary>
    static readonly (int Unlocked, int Active)[] TreeFlags = [(0, 0), (329, 330), (331, 332)];

    /// <summary>LeagueQuestFlags id 295 (wire bit 294): zooms the Atlas out to scale 0.5 once a map is completed (0x1407b2500).</summary>
    internal const int CompletedMapFlag = 295;

    /// <summary>The bonus count unlocks a tree. Existing allocations keep their tree available.</summary>
    public static bool TreeUnlocked(Player player, int tree) =>
        tree == 0 || (tree < TreeUnlockMaps.Length && tree < player.Character.AtlasPassives.Length
            && (player.Character.AtlasPassives[tree].Count > 0
                || AtlasProgress.BonusObjectives(WorldOf(PlayerOf(player)).AccountData) >= TreeUnlockMaps[tree]));

    /// <summary>Sets Atlas UI flags (CompletedMap and trees II/III) on the connection from the account+league Atlas state.
    /// The client shows the tree selector when more than one tree is unlocked and starts on the
    /// last tree with Unlocked and Active.</summary>
    public static bool ApplyTreeFlags(Player player)
    {
        bool changed = false;
        var data = WorldOf(PlayerOf(player)).AccountData;
        var completed = AtlasProgress.Completed(data);
        int completedCount = completed.Count;
        int bonusCount = AtlasProgress.BonusObjectives(data);
        // Snapshot stash flags and active preset before locking LeagueQuestFlags so stash I/O never runs under the character lock.
        var savedLqfs = Saves.IsOpen ? PersonalStashOf(player).LeagueQuestFlags : [];
        int active = AtlasActivePreset(player);
        bool Unlocked(int tree) => tree < TreeUnlockMaps.Length && tree < player.Character.AtlasPassives.Length
            && (player.Character.AtlasPassives[tree].Count > 0 || bonusCount >= TreeUnlockMaps[tree]);
        // A tree that locks again (an old save that counted unique maps, or its last node refunded) cannot stay the
        // active one: allocation there is refused, so fall back to tree I.
        if (active > 0 && !Unlocked(active) && Saves.IsOpen)
        {
            SetAtlasActivePreset(player, 0);
            active = 0;
        }
        lock (player.Character.LeagueQuestFlags)
        {
            changed |= completedCount > 0
                ? player.Character.LeagueQuestFlags.Add(CompletedMapFlag)
                : player.Character.LeagueQuestFlags.Remove(CompletedMapFlag);
            // Retail 3.25-3.29 5th & 6th Map Device slots: 1st milestone unlocks 5th slot (LQF 6), 2nd unlocks 6th (LQF 7).
            // Milestones: (1) complete a non-Valdo T17 Nightmare map, (2) complete Maven's Invitation: The Atlas (10-way, LQF 983).
            bool hasT17 = AtlasProgress.Maps.Any(n => n.IsNightmareMap && completed.Contains(n.Id));
            bool hasMaven10 = player.Character.LeagueQuestFlags.Contains(983);
            int slotMilestones = (hasT17 ? 1 : 0) + (hasMaven10 ? 1 : 0);
            bool slot5 = slotMilestones >= 1 || savedLqfs.Contains(Quests.League.Unlocked5thMapDeviceSlot);
            bool slot6 = slotMilestones >= 2 || savedLqfs.Contains(Quests.League.Unlocked6thMapDeviceSlot);
            changed |= slot5
                ? player.Character.LeagueQuestFlags.Add(Quests.League.Unlocked5thMapDeviceSlot)
                : player.Character.LeagueQuestFlags.Remove(Quests.League.Unlocked5thMapDeviceSlot);
            changed |= slot6
                ? player.Character.LeagueQuestFlags.Add(Quests.League.Unlocked6thMapDeviceSlot)
                : player.Character.LeagueQuestFlags.Remove(Quests.League.Unlocked6thMapDeviceSlot);
            for (int tree = 1; tree < TreeFlags.Length; tree++)
            {
                bool unlocked = Unlocked(tree);
                changed |= unlocked ? player.Character.LeagueQuestFlags.Add(TreeFlags[tree].Unlocked) : player.Character.LeagueQuestFlags.Remove(TreeFlags[tree].Unlocked);
                bool on = unlocked && active == tree;
                changed |= on ? player.Character.LeagueQuestFlags.Add(TreeFlags[tree].Active) : player.Character.LeagueQuestFlags.Remove(TreeFlags[tree].Active);
            }
        }
        return changed;
    }

    /// <summary>Re-evaluates the tree flags and sends the league flags again (S→C 0x2bc) when they changed, persisting
    /// newly unlocked Atlas slots/trees through <see cref="Game.SetLeagueQuestFlags"/> so AccountStash, raw9, siblings,
    /// and AwardDisplay (0x01d5) stay unified.</summary>
    internal static async Task SyncTreeFlags(Player player)
    {
        bool hadSlot5, hadSlot6, hadTree2, hadTree3;
        lock (player.Character.LeagueQuestFlags)
        {
            hadSlot5 = player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked5thMapDeviceSlot);
            hadSlot6 = player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked6thMapDeviceSlot);
            hadTree2 = player.Character.LeagueQuestFlags.Contains(TreeFlags[1].Unlocked);
            hadTree3 = player.Character.LeagueQuestFlags.Contains(TreeFlags[2].Unlocked);
        }
        if (!ApplyTreeFlags(player)) return;
        bool hasSlot5, hasSlot6, hasTree2, hasTree3;
        lock (player.Character.LeagueQuestFlags)
        {
            hasSlot5 = player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked5thMapDeviceSlot);
            hasSlot6 = player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked6thMapDeviceSlot);
            hasTree2 = player.Character.LeagueQuestFlags.Contains(TreeFlags[1].Unlocked);
            hasTree3 = player.Character.LeagueQuestFlags.Contains(TreeFlags[2].Unlocked);
        }
        var newlyUnlocked = new List<int>();
        if (!hadSlot5 && hasSlot5) newlyUnlocked.Add(Quests.League.Unlocked5thMapDeviceSlot);
        if (!hadSlot6 && hasSlot6) newlyUnlocked.Add(Quests.League.Unlocked6thMapDeviceSlot);
        if (!hadTree2 && hasTree2) newlyUnlocked.Add(TreeFlags[1].Unlocked);
        if (!hadTree3 && hasTree3) newlyUnlocked.Add(TreeFlags[2].Unlocked);
        if (newlyUnlocked.Count > 0 && !HardcoreProgressBlocked(player))
            await global::Game.SetLeagueQuestFlags(player, newlyUnlocked);
        else if (player.Connection.PlayerSent)
        {
            int[] bits;
            lock (player.Character.LeagueQuestFlags)
                bits = [.. Quests.League.Bits(player.Character.LeagueQuestFlags)];
            await global::Game.SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerLeagueQuestFlagsUpdate(player.Id, bits), "0x02bc Atlas tree flags");
        }
    }

    public sealed record AtlasSkillBook(string ItemId, int LeagueFlag, string? GrantFlag, int PassivePoints, int RespecPoints);

    /// <summary>Maximum Atlas passive points from Unique maps (GameConstants.NumAtlasPointsFromUniqueMaps = 10).</summary>
    internal static int UniqueMapPointsCap = 10;

    /// <summary>All 9 Atlas Book of Skill rows from QuestItems.dat (6 pinnacle boss books: +1 passive/+2 respec;
    /// 3 memory boss books: +2 passive/+2 respec), indexed by BaseItemTypes.Id.</summary>
    internal static IReadOnlyDictionary<string, AtlasSkillBook> AtlasSkillBooks => _atlasSkillBooks;
    static Dictionary<string, AtlasSkillBook> _atlasSkillBooks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Completion league quest flags for all MavenFights invitations (Void1..6 + Atlas1..5 = 11 points).</summary>
    static int[] _mavenInvitationFlags = [];

    internal static bool HasCompletedInvitation(IReadOnlySet<int> flags) => _mavenInvitationFlags.Any(flags.Contains);

    /// <summary>Atlas Passive Skill Points earned from consumed Atlas Books of Skill and completed Maven Invitations,
    /// each source through <see cref="AtlasPointRules.Points"/>.</summary>
    public static int AtlasQuestPassivePoints(Player player) => AtlasQuestPassivePoints(player, null);

    /// <summary>The same, with <paramref name="adding"/> (a book being used) counted as consumed.</summary>
    internal static int AtlasQuestPassivePoints(Player player, AtlasSkillBook? adding)
    {
        var flags = player.Character.LeagueQuestFlags;
        int pinnacle = 0, memory = 0, maven = 0;
        lock (flags)
        {
            foreach (var book in _atlasSkillBooks.Values)
                if (flags.Contains(book.LeagueFlag) || book == adding)
                {
                    // The 6 pinnacle boss books give one point, the 3 memory boss books two.
                    if (book.PassivePoints >= 2) memory += book.PassivePoints;
                    else pinnacle += book.PassivePoints;
                }
            foreach (int mavenFlag in _mavenInvitationFlags)
                if (flags.Contains(mavenFlag)) maven++;
        }
        return AtlasPointRules.Points(AtlasPointRules.Source.PinnacleBooks, pinnacle)
            + AtlasPointRules.Points(AtlasPointRules.Source.MemoryBooks, memory)
            + AtlasPointRules.Points(AtlasPointRules.Source.MavenInvitations, maven);
    }

    /// <summary>Right-click (C→S 0x0058, GameEvents.ItemUse) handler for all 9 Atlas Book of Skill items:
    /// atomically consumes one book, sets its completion league flag, clears its HaveSkillBook* grant flag,
    /// credits Atlas Passive Points (+1 or +2) and Atlas Respec Points (+2), and sends 0x00bf, 0x02bc, 0x003d, 0x0018.</summary>
    public static async Task<bool> UseAtlasSkillBook(Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (!_atlasSkillBooks.TryGetValue(type.Id, out var book)) return false;
        if (HardcoreProgressBlocked(player)) return false;
        bool alreadyEarned;
        lock (player.Character.LeagueQuestFlags) alreadyEarned = player.Character.LeagueQuestFlags.Contains(book.LeagueFlag);
        if (alreadyEarned)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Id}: league flag {book.LeagueFlag} already earned");
            return false;
        }
        var items = ItemsOf(player);
        string? character = CharacterName(player);
        var data = WorldOf(PlayerOf(player)).AccountData;
        PlayerInventories.Consumption? taken = null;
        ushort nextPoints = player.Character.AtlasPassivePoints;
        ushort nextRespec = 0;
        int earned = 0;
        bool ok = Saves.Atomically(() =>
        {
            if (PersonalStashOf(player).LeagueQuestFlags.Contains(book.LeagueFlag)) return false;
            taken = items.ConsumeOne(row, item.Id);
            if (taken is null) return false;
            PersonalStashOf(player).ChangeLeagueQuestFlags([book.LeagueFlag], true);
            if (character is not null && book.GrantFlag is { Length: > 0 } grant)
                CharacterSaves.ChangeQuestFlags(character, [grant], false);
            ushort respecBefore = AtlasRespecPoints(player);
            nextRespec = (ushort)Math.Min(ushort.MaxValue, respecBefore + book.RespecPoints);
            SetAtlasRespecPoints(player, nextRespec);
            int before = player.Character.AtlasPassivePoints;
            // The book's points as the sources count them (AtlasPointRules): what the total gains with it consumed.
            int gained = Math.Max(0, AtlasQuestPassivePoints(player, book) - AtlasQuestPassivePoints(player));
            int withBook = Math.Max(before + gained, AtlasModule.ExpectedAtlasPassivePoints(player, data, book));
            nextPoints = (ushort)Math.Min(ushort.MaxValue, withBook);
            earned = Math.Max(0, nextPoints - before);
            global::Game.SaveAccountAtlasPassives(player, player.Character.AtlasPassives, nextPoints);
            return true;
        });
        if (!ok || taken is null) return false;
        int[] bits;
        lock (player.Character.LeagueQuestFlags)
        {
            player.Character.LeagueQuestFlags.Add(book.LeagueFlag);
            bits = [.. Quests.League.Bits(player.Character.LeagueQuestFlags)];
        }
        player.Character.AtlasPassivePoints = nextPoints;
        uint invId = PlayerInventories.InventoryId(row);
        await Send(player, InstanceItems.InventoryChange(invId, items.NextRevision(row), [item.Id],
            taken.Left is { } left ? [left] : []),
            $"0x00bf inventory {invId}: {type.Name} ({type.Id}) consumed");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, invId, item.Id),
            $"0x0263 {type.Name} used");
        await global::Game.SendSkillBookUseEffect(player);
        if (player.Connection.PlayerSent)
        {
            await global::Game.SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerLeagueQuestFlagsUpdate(player.Id, bits),
                $"0x02bc Atlas Book of Skill league flag {book.LeagueFlag}");
        }
        if (book.GrantFlag is { Length: > 0 } grantFlag && ClientHasQuestFlag(player, grantFlag))
            await SetQuestFlags(player, [grantFlag], on: false);
        await UpdateQuestNpcs(player, $"Atlas Book of Skill ({type.Id})");
        await SendAtlasSlots(player, $"Atlas Book of Skill ({type.Id})");
        if (earned > 0)
        {
            await Send(player, InstanceProtocol.GameMessage(
                InstanceProtocol.GameMessageSource.BackendError,
                earned == 1 ? InstanceProtocol.BackendErrorId.ReceivedAtlasPassivePoint1 : InstanceProtocol.BackendErrorId.ReceivedAtlasPassivePointN,
                numericArgs: earned == 1 ? null : [(0, earned)]),
                $"0x0018 Atlas Book of Skill: +{earned} Atlas passive point(s), +{book.RespecPoints} respec (total {nextPoints} / {nextRespec} respec)");
        }
        return true;
    }

    // C→S 0x2a8: a tab of the Atlas tree picked. The client switches only on a 0x3d with that preset alone.
    internal static async Task SelectPreset(Player player, byte preset)
    {
        if (preset >= player.Character.AtlasPassives.Length)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas tree tab {preset} refused: no such preset");
            await SendAtlasSlots(player, "Atlas tab refused");
            return;
        }
        if (!TreeUnlocked(player, preset))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas tree tab {preset} refused: locked "
                + $"(needs {TreeUnlockMaps[preset]} bonus objectives)");
            await SendAtlasSlots(player, "Atlas tab locked");
            return;
        }
        SetAtlasActivePreset(player, preset);
        await SyncTreeFlags(player);
        await Send(player, AtlasSlots(player, preset),
            $"0x003d Atlas tree tab: preset {preset} active, {player.Character.AtlasPassives[preset].Count}/{player.Character.AtlasPassivePoints} points");
        GameEvents.RunAtlasPresetChanged(player, preset);
    }

    const int MaxTreeNameLength = 64;

    /// <summary>Gold cost per Atlas passive node refund (GameConstants.AtlasPassiveRespecCost = 2000; 0x141ef5ad0).</summary>
    static uint AtlasGoldRespecCost = 2000u;

    /// <summary>Latest BattlePasses.dat Id for S→C 0x012a (<see cref="InstanceMapDevice.AtlasVaultPass"/>).</summary>
    static string ActiveBattlePassId = "";

    internal static void LoadAtlasFeatureData()
    {
        uint cost = 2000u;
        int uniqueCap = 10;
        if (GameServer.Core.ClientTables.Has("GameConstants"))
            foreach (var row in GameServer.Core.ClientTables.Table("GameConstants"))
            {
                string? id = row.Text("Id");
                if (id == "AtlasPassiveRespecCost" && row.IntOrNull("Value") is > 0 and int found)
                    cost = (uint)found;
                else if (id == "NumAtlasPointsFromUniqueMaps" && row.IntOrNull("Value") is > 0 and int cap)
                    uniqueCap = cap;
            }
        AtlasGoldRespecCost = cost;
        UniqueMapPointsCap = uniqueCap;
        var books = new Dictionary<string, AtlasSkillBook>(StringComparer.OrdinalIgnoreCase);
        if (GameServer.Core.ClientTables.Has("QuestItems") && GameServer.Core.ClientTables.Has("BaseItemTypes"))
        {
            var baseItems = GameServer.Core.ClientTables.Table("BaseItemTypes");
            var questFlags = GameServer.Core.ClientTables.Has("QuestFlags")
                ? GameServer.Core.ClientTables.Table("QuestFlags").Select(f => f.Text("Id") ?? "").ToList()
                : [];
            var clientStrings = GameServer.Core.ClientTables.Has("ClientStrings")
                ? GameServer.Core.ClientTables.Table("ClientStrings")
                : null;
            foreach (var qr in GameServer.Core.ClientTables.Table("QuestItems"))
            {
                if (!string.Equals(qr.TextOrNull("Script"), "skill_book", StringComparison.OrdinalIgnoreCase)) continue;
                if (qr.IntOrNull("Item") is not int itemRow || itemRow < 0 || itemRow >= baseItems.Count) continue;
                string itemId = baseItems[itemRow].Text("Id") ?? "";
                if (!itemId.StartsWith("Metadata/Items/QuestItems/SkillBooks/AtlasSkillBook", StringComparison.OrdinalIgnoreCase)) continue;
                int leagueFlag = qr.IntOrNull("__col3") ?? -1;
                if (leagueFlag is <= 0 or >= 0x777) continue;
                int qfRow = qr.IntOrNull("TriggeredQuestFlag") ?? -1;
                string? grantFlag = qfRow >= 0 && qfRow < questFlags.Count && questFlags[qfRow] is { Length: > 0 } gf && gf != "NEVER_SET" ? gf : null;
                int descRow = qr.IntOrNull("Description") ?? -1;
                string descId = clientStrings is not null && descRow >= 0 && descRow < clientStrings.Count
                    ? clientStrings[descRow].Text("Id") ?? "" : "";
                int passivePoints = descId.Contains("2AtlasPassivePoints", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                books[itemId] = new AtlasSkillBook(itemId, leagueFlag, grantFlag, passivePoints, RespecPoints: 2);
            }
        }
        _atlasSkillBooks = books;
        var mavenFlags = new List<int>();
        if (GameServer.Core.ClientTables.Has("MavenFights"))
            foreach (var row in GameServer.Core.ClientTables.Table("MavenFights"))
                if (row.IntOrNull("__col3") is int flag and > 0 and < 0x777 && !mavenFlags.Contains(flag))
                    mavenFlags.Add(flag);
        _mavenInvitationFlags = [.. mavenFlags];
        string passId = "";
        if (GameServer.Core.ClientTables.Has("BattlePasses"))
            foreach (var row in GameServer.Core.ClientTables.Table("BattlePasses"))
                if (row.Text("Id") is { Length: > 0 } id)
                    passId = id;
        ActiveBattlePassId = passId;
    }

    internal static byte[]? VaultPassMessage(Player player)
    {
        if (ActiveBattlePassId.Length == 0) return null;
        // BattlePasses.MapCompletionCount is 100 since BattlePassTwelve: the regular maps with a bonus objective.
        int bonus = AtlasProgress.BonusObjectives(WorldOf(PlayerOf(player)).AccountData);
        return InstanceMapDevice.AtlasVaultPass((ushort)Math.Clamp(bonus, 0, ushort.MaxValue), ActiveBattlePassId,
            purchased: false, active: true);
    }

    static bool IsPrimordialInfluencedArea(Player player) =>
        global::Game.MapModsOf(player) is { } mods && mods.Get(Stat.MapAtlasPrimordialBossInfluence) > 0;

    /// <summary>Declares <c>Rulesets.dat</c> row 99 (<c>AtlasPrimordialBossInfluenceRules</c>) in the <c>0x001d</c>
    /// area header so the client HUD initializes its Primordial Altar tracking button on area entry.</summary>
    internal static (byte Row, byte? PreloadGroup)? PrimordialAreaRuleset(Player player) =>
        IsPrimordialInfluencedArea(player) ? (InstanceRulesets.PrimordialInfluenceRulesetRow, null) : null;

    /// <summary>Sends the initial S→C 0x2c9 sub-id 0 payload before <c>0x0021</c>
    /// (<see cref="GameEvents.BeforeEnterMessages"/>) when entering an Eldritch-influenced map so the Primordial
    /// Altar HUD tracker initializes with any accumulated altar mods as the client attaches to the area.</summary>
    internal static IReadOnlyList<(string Log, byte[] Message)> PrimordialBeforeEnterMessages(Player player)
    {
        if (!IsPrimordialInfluencedArea(player))
            return [];
        return
        [
            ("0x02c9 AtlasPrimordialBossInfluenceRules sub-id 0 (altar mods)",
                EldritchAltars.CurrentHudMessage(player)),
        ];
    }

    /// <summary>Updates the active Primordial Altar HUD mod lists (S→C 0x2c9 ruleset 99 sub-id 0).</summary>
    public static Task SendPrimordialAltarHud(
        Player player,
        IReadOnlyList<InstanceRulesets.PrimordialAltarMod> playerUpsides,
        IReadOnlyList<InstanceRulesets.PrimordialAltarMod> playerDownsides,
        IReadOnlyList<InstanceRulesets.PrimordialAltarMod> minionUpsides,
        IReadOnlyList<InstanceRulesets.PrimordialAltarMod> minionDownsides,
        IReadOnlyList<InstanceRulesets.PrimordialAltarMod> bossUpsides,
        IReadOnlyList<InstanceRulesets.PrimordialAltarMod> bossDownsides) =>
        Send(player, InstanceRulesets.PrimordialAltarHud(
                playerUpsides, playerDownsides, minionUpsides, minionDownsides, bossUpsides, bossDownsides),
            "0x02c9 AtlasPrimordialBossInfluenceRules sub-id 0 (altar mods update)");

    /// <summary>Opens the Atlas in scrying mode (S→C 0x7b kind 0x13, mode 1, source object id).</summary>
    sealed record ScryOffer(InstanceState Instance, uint ObjectId, string Source);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, ScryOffer> ScryOffers = new();

    public static async Task OpenScrying(Player player, uint sourceObjectId)
    {
        ScryOffers.Remove(player);
        if (sourceObjectId != 0 && player.TalkingTo == sourceObjectId && AtlasProgress.OfArea(player.Layout.Id) is { IsNormalMap: true } source)
            ScryOffers.AddOrUpdate(player, new(player.Instance, sourceObjectId, source.Id));
        if (EndNpcTalk(player))
        {
            await Send(player, InstanceNpcs.Talk(0), "0x0084 close Nameless Seer dialogue before scrying");
        }
        await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.AtlasScryingUi, 1, sourceObjectId),
            $"0x007b open Atlas in scrying mode (source 0x{sourceObjectId:x})");
    }

    // C→S 0x01a7: swap divination card drop pools between two Atlas maps (Atlas Scrying).
    internal static async Task ScrySwap(Player player, InstanceMapDevice.AtlasScryRequest req)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var from = AtlasProgress.FindByAreaHash16(req.FromAreaHash);
        var to = AtlasProgress.FindByAreaHash16(req.ToAreaHash);
        if (from is null || to is null || from.Id == to.Id)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01a7 Atlas scry 0x{req.FromAreaHash:x4} -> 0x{req.ToAreaHash:x4} refused: unknown or identical map");
            return;
        }
        var data = WorldOf(PlayerOf(player)).AccountData;
        if (!ScryOffers.TryGetValue(player, out var offer) || offer.Instance != player.Instance
            || offer.ObjectId != req.ObjectId || offer.Source != from.Id || !to.IsNormalMap || !from.IsNormalMap) return;
        const string usedKey = "Atlas.ScryUsed";
        bool accepted = Saves.Atomically(() =>
        {
            var completed = AtlasProgress.Completed(data);
            if (!completed.Contains(from.Id) || !completed.Contains(to.Id)
                || AtlasProgress.ScryTarget(data, from) == to.Id || player.Instance.ContentState.ContainsKey(usedKey)) return false;
            if (!AtlasProgress.SetScry(data, from, to)) return false;
            player.Instance.ContentState[usedKey] = "1";
            return true;
        });
        if (!accepted) return;
        ScryOffers.Remove(player);
        await global::Game.AwardAchievementItem(player, "DeepwaterDivinationCards1_4");
        await SendScryPairs(player, data);
        if (player.Layout.Id == AtlasAnomalies.NamelessSeerArea)
            await AtlasAnomalies.ConsumeAnomaly(player, 1836);
        if (EndNpcTalk(player))
        {
            await Send(player, InstanceNpcs.Talk(0), "0x0084 close Nameless Seer dialogue after scry");
        }
        await PlayerOf(player).Tell($"Atlas Scrying: {to.Name} now drops the divination cards from {from.Name}.");
    }

    const string ScryingOrb = "Metadata/Items/Currency/CurrencyScryingOrb";
    const string ScouringOrb = "Metadata/Items/Currency/CurrencyConvertToNormal";

    internal static async Task DropHigherTierMapOnCompletion(Player player, MonsterInfo monster, AtlasProgress.Node node)
    {
        if (!node.IsNormalMap || node.RequiresSpecificItem
            || global::Game.MapRunOf(player) is not { Atlas: true, Area.Tier: >= 1 and < 16 } run
            || global::Game.MapModsOf(player) is not { } mods
            || mods.Get(Stat.MapMonsterNoMapDrops) > 0 || mods.Get(Stat.MapMonsterNoDrops) > 0
            || player.Area.Monsters.TryGetValue(monster.ObjectId, out var boss) && global::Game.MonsterGivesNoItems(boss)
            || !GameEvents.AllowsLoot(player)) return;
        // The native stat retains its old "adjacent map" name. Shaping the World now specifies one tier higher.
        int chance = mods.Get(Stat.MapBossAdditionalChanceToDropAdjacentMapPermyriad);
        var random = Random.Shared;
        if (chance <= 0 || !player.Instance.ContentState.TryAdd("Atlas.HigherTierMapRolled", "1")
            || random.Next(10_000) >= chance
            || DropsFor(player).MapAtTier(mods, global::MapInfluence.MapRollFor(player), run.Area.Tier + 1, monster.Level, monster.Rarity, random,
                // A map drop takes the map-drop rarity only (Atlas map_dropped_maps_rarity), never the area's or the player's (as RollMapDropForKill).
                mods.Get(Stat.MapDroppedMapsRarityPlusPct), mods.Get(Stat.MapDroppedMapsAreCorruptedWith8Mods) > 0) is not { } drop) return;
        var at = player.Layout.Near((monster.X, monster.Y));
        var ground = new WorldItemObject(at.X, at.Y, drop.Item);
        uint id = player.Instance.Ground.Add(ground, player);
        await global::Game.SendGroundItem(player, id, ground, "Atlas map completion drops a higher-tier map", justDropped: true);
    }

    internal static async Task DropScryingOrbOnCompletion(Player player, MonsterInfo monster, AtlasProgress.Node node)
    {
        if (!node.IsNormalMap || global::Game.MapRunOf(player) is not { Atlas: true, Area.Tier: >= 14 } run
            || !GameEvents.AllowsLoot(player)) return;
        var stats = player.Instance.AreaStats(() => global::Game.AreaLeagueStats(player));
        int chance = stats.GetValueOrDefault(Stat.MapDropScryingOrbOnCompletionChancePct);
        if (chance <= 0 || !player.Instance.ContentState.TryAdd("Atlas.ScryingOrbRolled", "1")
            || Random.Shared.Next(100) >= chance || ItemsFor(player).Find(ScryingOrb) is not { Supported: true } type) return;
        var at = player.Layout.Near((monster.X, monster.Y));
        var item = ItemCatalog.Create(type) with { ScryingAreaHash = player.Layout.Hash,
            ItemLevel = (byte)Math.Clamp(run.Area.Level > 0 ? run.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100) };
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = player.Instance.Ground.Add(ground, player);
        await global::Game.SendGroundItem(player, id, ground, "Atlas map completion drops Scrying Orb", justDropped: true);
    }

    /// <summary>Map Device Alteration quest items (QuestItems 0..2): auto-attached when interacting with the Map Device.</summary>
    static readonly (string ItemId, string QuestFlag, string PickUpFlag, int LeagueFlag)[] MapDeviceAlterations =
    [
        ("Metadata/Items/QuestItems/Act11/MavenMapDeviceAlteration", "HaveMavenMapDeviceAlteration", "PickUpMavenAlteration", 225),
        ("Metadata/Items/QuestItems/Act11/TangleMapDeviceAlteration", "HaveTangleMapDeviceAlteration", "PickUpTangleMapDeviceAlteration", 351),
        ("Metadata/Items/QuestItems/Act11/CleansingFireMapDeviceAlteration", "HaveCleansingFireMapDeviceAlteration", "PickUpCleansingFireMapDeviceAlteration", 352),
    ];

    /// <summary>Consumes any carried Map Device alteration quest item (Maven's Beacon, Flesh Compass, Luminous Astrolabe)
    /// when opening the Map Device, clearing its quest flag and unlocking LQF 225 / 351 / 352.</summary>
    public static async Task AttachCarriedMapDeviceAlterations(Player player)
    {
        if (HardcoreProgressBlocked(player)) return;
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var toAttach = new List<(byte Row, InventoryItem Item, string ItemId, string QuestFlag, string PickUpFlag, int LeagueFlag)>();
        foreach (var (row, entry) in QuestItems.Carried(items))
        {
            if (catalog.ByHash(entry.Item.TypeHash) is not { } type) continue;
            lock (player.Character.LeagueQuestFlags)
                foreach (var alt in MapDeviceAlterations)
                {
                    if (string.Equals(type.Id, alt.ItemId, StringComparison.OrdinalIgnoreCase)
                        && !player.Character.LeagueQuestFlags.Contains(alt.LeagueFlag)
                        && !toAttach.Any(a => a.LeagueFlag == alt.LeagueFlag))
                    {
                        toAttach.Add((row, entry, alt.ItemId, alt.QuestFlag, alt.PickUpFlag, alt.LeagueFlag));
                    }
                }
        }
        if (toAttach.Count == 0) return;
        string? character = CharacterName(player);
        var removedByRow = new Dictionary<byte, List<uint>>();
        var setLqfs = new List<int>();
        var clearQfs = new List<string>();
        Saves.Atomically(() =>
        {
            foreach (var (row, entry, _, qf, pickUpQf, lqf) in toAttach)
            {
                if (items.Remove(row, entry.Id) is null) continue;
                if (!removedByRow.TryGetValue(row, out var list)) removedByRow[row] = list = [];
                list.Add(entry.Id);
                setLqfs.Add(lqf);
                clearQfs.Add(qf);
                clearQfs.Add(pickUpQf);
            }
            if (setLqfs.Count > 0) PersonalStashOf(player).ChangeLeagueQuestFlags(setLqfs, true);
            if (character is not null && clearQfs.Count > 0) CharacterSaves.ChangeQuestFlags(character, clearQfs, false);
        });
        if (setLqfs.Count == 0) return;
        foreach (var (row, ids) in removedByRow)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), ids, []),
                $"0x00bf inventory {PlayerInventories.InventoryId(row)}: attached Map Device alteration(s)");
        await SetLeagueQuestFlags(player, setLqfs, on: true);
        var heldQfs = clearQfs.Where(f => ClientHasQuestFlag(player, f)).ToList();
        if (heldQfs.Count > 0) await SetQuestFlags(player, heldQfs, on: false);
    }

    /// <summary>Saved Eater of Worlds (Tangle) and Searing Exarch (Cleansing Fire) 28-map tracker counts (0..28)
    /// sent in S→C 0x01a3 bytes 0–1 (inst+0xc408, inst+0xc409).</summary>
    public static (byte Tangle, byte CleansingFire) PrimordialTrackerCounts(ISavedData data)
    {
        byte Parse(string key) => byte.TryParse(data.Get(key), out byte v) ? v : (byte)0;
        return (Parse("atlas.tangleProgress"), Parse("atlas.cleansingProgress"));
    }

    static Task SendScryPairs(Player player, ISavedData data)
    {
        var slots = SlotsOf(PlayerOf(player));
        var (tangle, cleansing) = PrimordialTrackerCounts(data);
        return Send(player, AtlasProgress.AtlasState(tangle, cleansing, AtlasProgress.VoidstoneMask(slots), 0,
            AtlasProgress.ScryPairs(data)).ToArray(), "0x01a3 Atlas scrying connections");
    }

    internal static Task UseItemTypeOnNode(Player player, InstanceMapDevice.UseItemTypeOnAtlasNode req)
    {
        // Stackable Scouring Orbs, Astrolabes, and Memory Threads are interchangeable by type. Scrying Orbs have individual origins.
        string? itemId = ItemsFor(player).ByHash(req.TypeHash)?.Id;
        if (itemId != ScouringOrb && !AstrolabesAndVaults.IsAtlasNodeConsumable(itemId)) return Task.CompletedTask;
        var (inventory, id) = global::Game.LocateCurrencyStackByType(player, req.TypeHash, req.InventoryId);
        return id == 0 ? Task.CompletedTask : UseItemOnNode(player, new(inventory, id, req.NodeHash16), req.TypeHash);
    }

    internal static async Task UseItemOnNode(Player player, InstanceMapDevice.UseItemOnAtlasNode req, uint? requiredType = null)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || AtlasProgress.FindByHash16(req.NodeHash16) is not { } node) return;
        if (!node.IsNormalMap)
        {
            // Scrying and Scouring Orbs only work on normal maps, silently; Astrolabes and Memory Threads say why.
            var (_, held) = global::Game.Locate(ItemsOf(player), global::Game.StashOf(player), req.InventoryId, req.ItemId);
            if (held is not null && (requiredType is null || held.Item.TypeHash == requiredType)
                && AstrolabesAndVaults.RefusalFor(node, ItemsFor(player).ByHash(held.Item.TypeHash)?.Id ?? "") is { } why)
                await PlayerOf(player).Tell($"Failed to apply item: {why}");
            return;
        }
        var items = ItemsOf(player);
        var stash = global::Game.StashOf(player);
        var data = WorldOf(PlayerOf(player)).AccountData;
        AstrolabesAndVaults.NodeApplyOutcome applyOutcome = default;
        var result = Saves.Atomically<(byte[] InventoryUpdate, bool Scried)?>(() =>
        {
            var (spot, used) = global::Game.Locate(items, stash, req.InventoryId, req.ItemId);
            if (used is null || used.Item.StackSize == 0 || (requiredType.HasValue && used.Item.TypeHash != requiredType)) return null;
            if (spot.Tab is int stashTab)
            {
                if (!global::Game.StashItemsUsable(player) || stash.IsPublic(stashTab)) return null;
            }
            else if (req.InventoryId != PlayerInventories.InventoryId(spot.Row)
                || (spot.Row != PlayerInventories.MainInventory
                    && !(spot.Row == PlayerInventories.ExpandedInventory && ExpandedInventoryGranted(player)))) return null;

            var itemType = ItemsFor(player).ByHash(used.Item.TypeHash);
            bool scried = false;
            switch (itemType?.Id)
            {
                case ScryingOrb:
                    if (used.Item.ScryingAreaHash is not ushort origin
                        || AtlasProgress.FindByAreaHash16(origin) is not { IsNormalMap: true } source
                        || !source.AreaHashes.Contains(origin) || source.Id == node.Id) return null;
                    var completed = AtlasProgress.Completed(data);
                    if (!completed.Contains(source.Id) || !completed.Contains(node.Id)) return null;
                    scried = AtlasProgress.ScryTarget(data, source) != node.Id;
                    if (!AtlasProgress.SetScry(data, source, node)) return null;
                    break;
                case ScouringOrb:
                    if (!AtlasProgress.RemoveScry(data, node)) return null;
                    break;
                default:
                    if (itemType is null || !AstrolabesAndVaults.TryApplyInTransaction(data, node, itemType, out applyOutcome))
                        return null;
                    break;
            }

            InventoryItem? remaining = null;
            if (used.Item.StackSize == 1)
            {
                var taken = spot.Tab is int tab ? stash.Take(tab, used.Id) : items.Remove(spot.Row, used.Id);
                if (taken is null) throw new InvalidOperationException("Atlas currency disappeared during its transaction");
            }
            else
            {
                var reduced = used.Item with { StackSize = (ushort)(used.Item.StackSize - 1) };
                remaining = spot.Tab is int tab ? stash.Change(tab, used.Id, _ => reduced) : items.Change(spot.Row, used.Id, _ => reduced);
                if (remaining is null) throw new InvalidOperationException("Atlas currency disappeared during its transaction");
            }
            uint revision = spot.Tab is int t ? stash.NextRevision(t) : items.NextRevision(spot.Row);
            return (InstanceItems.InventoryChange(req.InventoryId, revision, [used.Id], remaining is null ? [] : [remaining]), scried);
        });
        if (result is not { } applied)
        {
            if (applyOutcome.Label is { Length: > 0 }) await PlayerOf(player).Tell($"Failed to apply item: {applyOutcome.Label}");
            return;
        }
        if (applied.Scried) await global::Game.AwardAchievementItem(player, "DeepwaterDivinationCards1_4");
        await Send(player, applied.InventoryUpdate, $"0x00bf consume Atlas currency on {node.Name}");
        if (applyOutcome.Kind != AstrolabesAndVaults.NodeApplyKind.None)
            await AstrolabesAndVaults.NotifyApplied(player, applyOutcome);
        else
            await SendScryPairs(player, data);
    }

    // C→S 0x2a7: rename one Atlas passive tree preset (0..2), persisted in module data and echoed via S→C 0x3c.
    public static async Task RenameAtlasPreset(Player player, (byte Preset, string Name) rename)
    {
        if (rename.Preset >= player.Character.AtlasPassives.Length || !TreeUnlocked(player, rename.Preset))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x02a7 Atlas tree rename preset {rename.Preset} refused: " +
                (rename.Preset >= player.Character.AtlasPassives.Length ? "no such preset" : "locked"));
            return;
        }
        string trimmed = new string(rename.Name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (trimmed.Length > MaxTreeNameLength) trimmed = trimmed[..MaxTreeNameLength];
        SetAtlasTreeName(player, rename.Preset, trimmed);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x02a7 Atlas tree preset {rename.Preset} renamed to \"{trimmed}\"");
        await Send(player, AtlasTreeNamesMessage(player), $"0x003c Atlas tree names (preset {rename.Preset})");
    }

    static bool HasSocketedAtlasJewel(Player player, IReadOnlyCollection<ushort> nodes)
    {
        if (Passives.AtlasJewelSlots.Count == 0) return false;
        foreach (var i in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
        {
            if (!Passives.IsAtlasJewelSlot(i.X)) continue;
            if (Passives.AtlasJewelNodeForSlot(i.X) is ushort socket)
            {
                if (nodes.Contains(socket)) return true;
                continue;
            }
            int cur = i.X;
            for (int depth = 0; depth < 8 && Passives.ClusterParent(cur) is int parent && parent != cur; depth++)
            {
                if (Passives.AtlasJewelNodeForSlot(parent) is ushort rootSocket)
                {
                    if (nodes.Contains(rootSocket)) return true;
                    break;
                }
                cur = parent;
            }
        }
        return false;
    }

    static async Task<bool> RefuseIncompleteAtlasPreset(Player player, byte preset)
    {
        if (!global::Game.AtlasPresetsNeedingReload(player).Contains(preset)) return false;
        await PlayerOf(player).Tell($"Atlas preset {preset + 1} has saved passives that could not be loaded. Restore the matching game data and re-enter before editing it.");
        await SendAtlasSlots(player, "Atlas preset incomplete");
        return true;
    }

    // C→S 0x40: refund every allocated node in one Atlas preset for gold (GameConstants.AtlasPassiveRespecCost each).
    public static async Task RefundAllAtlasPassives(Player player, byte preset)
    {
        if (await RefuseIncompleteAtlasPreset(player, preset)) return;
        if (preset >= player.Character.AtlasPassives.Length || !TreeUnlocked(player, preset))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0040 Atlas refund all preset {preset} refused: " +
                (preset >= player.Character.AtlasPassives.Length ? "no such preset" : "locked"));
            await SendAtlasSlots(player, "Atlas refund all refused");
            return;
        }
        var nodes = player.Character.AtlasPassives[preset];
        if (nodes.Count == 0)
        {
            await SendAtlasSlots(player, "Atlas refund all (empty)");
            return;
        }
        if (HasSocketedAtlasJewel(player, nodes))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0040 Atlas refund all preset {preset} refused: remove socketed jewels first");
            await SendAtlasSlots(player, "Atlas refund all refused: remove socketed jewels first");
            return;
        }
        var links = AtlasPassiveNodes.Links;
        uint perNode = AtlasGoldRespecCost;
        long totalCost = 0;
        foreach (ushort id in nodes)
        {
            var passive = AtlasPassiveNodes.Find(id);
            bool stale = passive is null || links.Count > 0 && (passive.IsJustIcon || !links.ContainsKey(id)
                || !AtlasPassives.IsReached(nodes, id, links, AtlasPassives.StartGraphId));
            if (!stale) totalCost += perNode;
        }
        uint goldLeft = 0;
        // Read before the clear: with no saved active preset, the first preset with nodes is the active one.
        int activeBefore = ActivePresetOr(player, preset);
        var nextPresets = player.Character.AtlasPassives.Select((p, i) => i == preset ? new List<ushort>() : p).ToArray();
        string? error = Saves.Atomically(() =>
        {
            if (totalCost > 0)
            {
                if (PersonalStashOf(player).TrySpendGold(totalCost) is not uint left)
                    return $"not enough gold ({totalCost} needed, {PersonalStashOf(player).Gold} held)";
                goldLeft = left;
            }
            global::Game.SaveAccountAtlasPassives(player, nextPresets, player.Character.AtlasPassivePoints);
            return null;
        });
        if (error is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0040 Atlas refund all preset {preset} refused: {error}");
            await SendAtlasSlots(player, "Atlas refund all refused");
            return;
        }
        int refunded = nodes.Count;
        nodes.Clear();
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0040 Atlas refund all preset {preset}: {refunded} node(s), {totalCost} gold paid");
        await SyncTreeFlags(player);
        if (totalCost > 0)
            await Send(player, InstanceEntities.Gold(goldLeft), $"0x02aa gold: {goldLeft} (Atlas refund all, {totalCost} paid)");
        await SendAtlasSlots(player, "Atlas refund all");
        RunPresetChanged(player, preset, activeBefore);
        await Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
            InstanceProtocol.BackendErrorId.FullAtlasPassiveSkillRefund),
            "0x0018 full Atlas passive skill refund");
    }

    // C→S 0x41: consume an unused one-off free full reset on an Atlas preset.
    public static async Task ResetAtlasPassivesFree(Player player, byte preset)
    {
        if (await RefuseIncompleteAtlasPreset(player, preset)) return;
        if (preset >= player.Character.AtlasPassives.Length || !TreeUnlocked(player, preset) || !HasAtlasFreeReset(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0041 Atlas free reset preset {preset} refused: " +
                (preset >= player.Character.AtlasPassives.Length ? "no such preset" : !TreeUnlocked(player, preset) ? "locked" : "none available"));
            await SendAtlasSlots(player, "Atlas free reset refused");
            return;
        }
        var nodes = player.Character.AtlasPassives[preset];
        if (nodes.Count == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0041 Atlas free reset preset {preset} refused: no nodes allocated");
            await SendAtlasSlots(player, "Atlas free reset (empty)");
            return;
        }
        if (HasSocketedAtlasJewel(player, nodes))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0041 Atlas free reset preset {preset} refused: remove socketed jewels first");
            await SendAtlasSlots(player, "Atlas free reset refused: remove socketed jewels first");
            return;
        }
        // Read before the clear: with no saved active preset, the first preset with nodes is the active one.
        int activeBefore = ActivePresetOr(player, preset);
        var nextPresets = player.Character.AtlasPassives.Select((p, i) => i == preset ? new List<ushort>() : p).ToArray();
        Saves.Atomically(() =>
        {
            global::Game.SaveAccountAtlasPassives(player, nextPresets, player.Character.AtlasPassivePoints);
            SetAtlasFreeReset(player, false);
        });
        int refunded = nodes.Count;
        nodes.Clear();
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0041 Atlas free reset preset {preset}: {refunded} node(s) cleared");
        await SyncTreeFlags(player);
        await SendAtlasSlots(player, "Atlas free reset");
        RunPresetChanged(player, preset, activeBefore);
    }

    // C→S 0x3e/0x3f: a click in the Atlas passive tree. Validate the node, the budget and the respec points (or gold
    // when the gold flag is set), save the preset and send all three presets back so the client and the save agree. The
    // server holds the Atlas graph (client.db) and refuses a node that is off it, an icon-only node, an allocation not
    // touching the start or an allocated node, and a refund that would cut allocated nodes off from the start.
    public static async Task ChangeAtlasPassive(Player player,
        byte preset, uint node, bool allocate, bool gold = false)
    {
        if (await RefuseIncompleteAtlasPreset(player, preset)) return;
        if (preset >= player.Character.AtlasPassives.Length || !TreeUnlocked(player, preset) || node > ushort.MaxValue)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas passive {(allocate ? "allocate" : "refund")} {node} refused: " +
                (preset < player.Character.AtlasPassives.Length && !TreeUnlocked(player, preset) ? $"preset {preset} locked" : "preset or node unknown"));
            await SendAtlasSlots(player, "Atlas refused");
            return;
        }
        var nodes = player.Character.AtlasPassives[preset];
        int activeBefore = ActivePresetOr(player, preset), active = preset;
        var activeClusters = AtlasClusterPassives.ActiveJewels(player, nodes);
        var passive = AtlasPassiveNodes.Find((ushort)node) ?? AtlasClusterPassives.FindClusterNode(activeClusters, (ushort)node, ItemsFor(player), LeagueFor(player));
        if (passive is null || passive.Id == "atlas_start_node")
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas passive {(allocate ? "allocate" : "refund")} {node} refused: preset or node unknown");
            await SendAtlasSlots(player, "Atlas refused");
            return;
        }
        var jewelItems = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
        if (!allocate && (Passives.AtlasSlotForJewelNode((ushort)node) is int jewelSlot
                && jewelItems.Any(i => i.X == jewelSlot)
            || activeClusters.Any(c => c.SocketNode == (ushort)node
                || c.Layout.ChildSockets.Any(child => (ushort)(c.Layout.Base + child.Value) == (ushort)node
                    && jewelItems.Any(i => i.X == child.Key)))))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas refund {passive.Name} ({node}) refused: remove the socketed jewel first");
            await SendAtlasSlots(player, "Atlas jewel socket occupied");
            return;
        }
        var links = AtlasClusterPassives.BuildClusterLinks(AtlasPassiveNodes.Links, activeClusters);
        bool hardMode = LeagueFor(player).HardMode;
        ushort respec = AtlasRespecPoints(player);
        if (links.Count > 0 && (allocate
                ? !nodes.Contains((ushort)node) && (passive.IsJustIcon
                    || !AtlasPassives.CanAllocate(nodes, (ushort)node, links, AtlasPassives.StartGraphId))
                : nodes.Contains((ushort)node) && !AtlasPassives.CanRefund(nodes, (ushort)node, links, AtlasPassives.StartGraphId)))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas passive {(allocate ? "allocate" : "refund")} {passive.Name} ({node}) " +
                "refused: an icon, off the graph or not connected to the start, or it would disconnect the tree");
            await SendAtlasSlots(player, "Atlas refused");
            return;
        }
        int extraSpent = GameEvents.ResolveAtlasExtraPointsSpent(player, preset);
        uint goldCost = 0;
        uint goldLeft = 0;
        if (allocate)
        {
            if (nodes.Contains((ushort)node))
            {
                await SendAtlasSlots(player, "Atlas already allocated");
                return;
            }
            if (nodes.Count + extraSpent >= AtlasPassiveNodes.Budget(player.Character.AtlasPassivePoints, nodes, hardMode))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas allocate {passive.Name} ({node}) refused: no points left");
                await SendAtlasSlots(player, "Atlas no points");
                return;
            }
            var updated = new List<ushort>(nodes) { (ushort)node };
            updated.Sort();
            var nextPresets = player.Character.AtlasPassives.Select((p, i) => i == preset ? updated : p).ToArray();
            Saves.Atomically(() =>
            {
                global::Game.SaveAccountAtlasPassives(player, nextPresets, player.Character.AtlasPassivePoints);
                if (HasAtlasFreeReset(player)) SetAtlasFreeReset(player, false);
            });
            nodes.Add((ushort)node);
            nodes.Sort();
        }
        else
        {
            if (!nodes.Contains((ushort)node))
            {
                await SendAtlasSlots(player, "Atlas not allocated");
                return;
            }
            // A refund spends one respec point (0x141ef3710) or gold (0x141ef5ad0), and may not take away the points
            // that the remaining nodes use (a node granting points, such as Unwavering Vision).
            // A stale node (icon-only, off the graph or cut off from the start) and cluster small/notable nodes are refunded free.
            var rest = nodes.Where(n => n != node).ToList();
            bool stale = links.Count > 0 && (passive.IsJustIcon || !links.ContainsKey((ushort)node)
                || !AtlasPassives.IsReached(nodes, (ushort)node, links, AtlasPassives.StartGraphId));
            bool freeCluster = activeClusters.Any(c =>
                (ushort)node >= c.Layout.Base && (ushort)node < c.Layout.Base + c.Layout.Total
                && c.Layout.ByOffset.GetValueOrDefault((ushort)node - c.Layout.Base)
                    is ClusterJewelLayout.Kind.Small or ClusterJewelLayout.Kind.Notable);
            bool free = stale || freeCluster;
            if ((!gold && respec == 0 && !free) || rest.Count + extraSpent > AtlasPassiveNodes.Budget(player.Character.AtlasPassivePoints, rest, hardMode))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas refund {passive.Name} ({node}) refused: " +
                    (!gold && respec == 0 && !free ? "no respec points" : "the remaining nodes need its points"));
                await SendAtlasSlots(player, "Atlas refund refused");
                return;
            }
            var nextPresets = player.Character.AtlasPassives.Select((p, i) => i == preset ? rest : p).ToArray();
            if (gold && !free)
            {
                goldCost = AtlasGoldRespecCost;
                string? error = Saves.Atomically(() =>
                {
                    if (PersonalStashOf(player).TrySpendGold(goldCost) is not uint left)
                        return $"not enough gold ({goldCost} needed, {PersonalStashOf(player).Gold} held)";
                    goldLeft = left;
                    global::Game.SaveAccountAtlasPassives(player, nextPresets, player.Character.AtlasPassivePoints);
                    return null;
                });
                if (error is not null)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas gold refund {passive.Name} ({node}) refused: {error}");
                    await SendAtlasSlots(player, "Atlas gold refund refused");
                    return;
                }
            }
            else
            {
                ushort nextRespec = free ? respec : (ushort)(respec - 1);
                Saves.Atomically(() =>
                {
                    global::Game.SaveAccountAtlasPassives(player, nextPresets, player.Character.AtlasPassivePoints);
                    if (!free) SetAtlasRespecPoints(player, nextRespec);
                });
                respec = nextRespec;
            }
            nodes.Remove((ushort)node);
            if (nodes.Count == 0)
            {
                await SyncTreeFlags(player);
                // Refunding a locked tree's last node moves the active preset back to tree I.
                active = ActivePresetOr(player, preset);
            }
        }
        player.Character.AtlasPreset = active;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= Atlas preset {preset} {(allocate ? "allocate" : "refund")} " +
            $"{passive.Name} ({node}), {nodes.Count}/{AtlasPassiveNodes.Budget(player.Character.AtlasPassivePoints, nodes, hardMode)} " +
            $"points, {(goldCost > 0 ? $"{goldCost} gold paid" : $"{respec} respec")}");
        if (goldCost > 0)
            await Send(player, InstanceEntities.Gold(goldLeft), $"0x02aa gold: {goldLeft} (Atlas respec, {goldCost} paid)");
        await SendAtlasSlots(player, "Atlas changed");
        RunPresetChanged(player, preset, activeBefore);
    }

    /// <summary>The saved active preset, or <paramref name="fallback"/> with saves closed.</summary>
    static int ActivePresetOr(Player player, int fallback) => Saves.IsOpen ? AtlasActivePreset(player) : fallback;

    /// <summary>Fires <see cref="GameEvents.AtlasPresetChanged"/> for the preset whose allocations changed, then for
    /// the active preset when the change moved it away from <paramref name="activeBefore"/> (a locked tree fell back,
    /// or the cleared preset was the unsaved default).</summary>
    static void RunPresetChanged(Player player, int changed, int activeBefore)
    {
        GameEvents.RunAtlasPresetChanged(player, changed);
        if (ActivePresetOr(player, activeBefore) is var active && active != activeBefore && active != changed)
            GameEvents.RunAtlasPresetChanged(player, active);
    }

    static string VoidstoneScopeKey(Player player) =>
        AccountStash.Key(player.Character.Account ?? CharacterName(player), player.Character.League);

    internal static IReadOnlyList<string> VoidstoneAreaQuestFlags(Player player)
    {
        if (MapBossFights.Current is not { } fights) return [];
        return fights.AreaQuestFlagsForMask(MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), ItemsFor(player)));
    }

    static async Task BroadcastVoidstoneChangeAsync(
        Player actor,
        IReadOnlyList<uint> removedIds,
        IReadOnlyList<InventoryItem> addedItems,
        int slot,
        bool socketed,
        string label,
        IReadOnlyList<int>? grantedLeagueFlags = null)
    {
        uint invId = PlayerInventories.InventoryId(PlayerInventories.AtlasUpgrades);
        string scope = VoidstoneScopeKey(actor);
        var sent = new HashSet<Player>();

        async Task SendToPeer(Player target, bool isPeer)
        {
            if (removedIds.Count > 0 || addedItems.Count > 0)
            {
                await Send(target, InstanceItems.InventoryChange(invId,
                    ItemsOf(target).NextRevision(PlayerInventories.AtlasUpgrades), removedIds, addedItems), label);
            }
            await Send(target, AtlasProgress.VoidstoneDeltaMessage(slot, socketed),
                $"0x01a5 Atlas voidstone delta: slot {slot} (region bit {AtlasProgress.RegionBit(slot)}) = {(socketed ? 1 : 0)}");
            await Refresh(target);
            await SendPlayerQuestFlags(target);
            if (isPeer && grantedLeagueFlags is { Count: > 0 })
                await SetLeagueQuestFlags(target, grantedLeagueFlags);
        }

        if (!actor.Closed && !actor.LeavingArea)
        {
            sent.Add(actor);
            await SendToPeer(actor, isPeer: false);
        }

        foreach (var peer in InGame.Keys)
        {
            if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent || !sent.Add(peer)) continue;
            if (!Saves.SaveNames.Equals(VoidstoneScopeKey(peer), scope)) continue;
            try { await SendToPeer(peer, isPeer: true); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    // C→S 0xf6 / a bag click / a drop onto inventory 40: a Voidstone into account+league shared AtlasUpgrades1.
    internal static async Task<bool> SocketVoidstone(Player player, uint itemId)
    {
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        var catalog = ItemsFor(player);
        string charName = CharacterName(player);
        MapBossFights.EnsureVoidstonesMigrated(items, stash, catalog, charName);

        byte main = PlayerInventories.MainInventory, cursor = PlayerInventories.Cursor;
        byte? localFrom = null;
        InventoryItem? held = items.Items(main).FirstOrDefault(i => i.Id == itemId);
        if (held is not null) localFrom = main;
        else if ((held = items.Items(cursor).FirstOrDefault(i => i.Id == itemId)) is not null) localFrom = cursor;
        else held = MapBossFights.SharedVoidstones.Items(stash, catalog).FirstOrDefault(i => i.Id == itemId);

        var type = held is { } item ? catalog.ByHash(item.Item.TypeHash) : null;
        var stone = type is { } t ? MapBossFights.Current.StoneByItem(t.Id) : null;
        if (held is null || stone is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Voidstone item {itemId}: refused (not there or not a stone)");
            return false;
        }

        bool into = localFrom is not null;
        bool hadFlag = stone.Flag.Length > 0 && player.Character.HasQuestFlag(stone.Flag);
        InventoryItem? placedLocal = null;
        InventoryItem? placedShared = null;
        int socketed = 0;
        uint removedSharedId = 0;
        uint removedLocalId = 0;

        Saves.Atomically(() =>
        {
            if (into)
            {
                byte from = localFrom!.Value;
                var live = items.Items(from).FirstOrDefault(i => i.Id == itemId);
                if (live is null) return;
                bool mutated = MapBossFights.SharedVoidstones.Mutate(stash, catalog, (shared, nextId) =>
                {
                    if (stone.Slot is < 0 or > 3 || shared.Any(i => i.X == stone.Slot)) return (false, false);
                    if (items.Remove(from, live.Id) is not { } taken) return (false, false);
                    removedLocalId = taken.Id;
                    placedShared = new InventoryItem(nextId(), (byte)stone.Slot, 0, taken.Item);
                    shared.Add(placedShared);
                    socketed = shared.Count;
                    MapBossFights.UpdateCachedVoidstoneMask(stash, shared, catalog);
                    return (true, true);
                });
                if (mutated)
                {
                    MapBossFights.Current.SetSocketed(stash, stone.Slot, true, charName);
                    StandardCatchUp.Latch(player);
                }
            }
            else
            {
                if (ShapeOf(held.Item) is not { } shape) return;
                var cell = items.FreeCell(main, shape.Width, shape.Height, ShapeOf);
                if (cell is not { } dest) return;
                bool mutated = MapBossFights.SharedVoidstones.Mutate(stash, catalog, (shared, _) =>
                {
                    int idx = shared.FindIndex(i => i.Id == itemId);
                    if (idx < 0) return (false, false);
                    var taken = shared[idx];
                    shared.RemoveAt(idx);
                    removedSharedId = taken.Id;
                    placedLocal = items.Put(main, taken with { X = dest.X, Y = dest.Y });
                    MapBossFights.UpdateCachedVoidstoneMask(stash, shared, catalog);
                    return (true, true);
                });
                if (mutated) MapBossFights.Current.SetSocketed(stash, stone.Slot, false, charName);
            }
        });

        if ((into && placedShared is null) || (!into && placedLocal is null))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Voidstone item {itemId}: refused (slot taken or no room)");
            return false;
        }

        List<int>? newLeagueFlags = null;
        if (into)
        {
            const int voidstoneSocketedFlag = 290, pickedUpVoidstoneFlag = 607;
            var missing = new List<int>(2);
            lock (player.Character.LeagueQuestFlags)
            {
                if (!player.Character.LeagueQuestFlags.Contains(voidstoneSocketedFlag)) missing.Add(voidstoneSocketedFlag);
                if (!player.Character.LeagueQuestFlags.Contains(pickedUpVoidstoneFlag)) missing.Add(pickedUpVoidstoneFlag);
            }
            if (missing.Count > 0) newLeagueFlags = missing;

            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(localFrom!.Value),
                items.NextRevision(localFrom.Value), [removedLocalId], []),
                $"0x00f6 Voidstone: item {removedLocalId} leaves row {localFrom.Value}");
            await BroadcastVoidstoneChangeAsync(player, [], [placedShared!], stone.Slot, true,
                $"0x00f6 Voidstone: item {placedShared!.Id} into shared row {PlayerInventories.AtlasUpgrades} slot {placedShared.X}",
                newLeagueFlags);
            if (socketed >= 1) await AwardAchievementItem(player, "AllWhiteMaps");
            if (socketed >= 2) await AwardAchievementItem(player, "AllYellowMaps");
            if (socketed >= 3) await AwardAchievementItem(player, "AllRedMaps");
            if (socketed >= 4) await AwardAchievementItem(player, "UpgradeAllCountriesTier5");
        }
        else
        {
            await BroadcastVoidstoneChangeAsync(player, [removedSharedId], [], stone.Slot, false,
                $"0x00f6 Voidstone: item {removedSharedId} leaves shared row {PlayerInventories.AtlasUpgrades}");
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(main),
                items.NextRevision(main), [], [placedLocal!]),
                $"0x00f6 Voidstone: item {placedLocal!.Id} into row {main} slot ({placedLocal.X}, {placedLocal.Y})");
        }

        if (into && stone.Flag.Length > 0 && !hadFlag)
            await SetQuestFlags(player, [stone.Flag]);
        if (newLeagueFlags is { Count: > 0 })
            await SetLeagueQuestFlags(player, newLeagueFlags);
        return true;
    }

    // C→S 0x28: inventory 40 unsockets onto the cursor; a Voidstone in the bag sockets into its Atlas slot (the
    // window only sends 0xf6 on Ctrl + click, so a plain click would otherwise do nothing).
    internal static async Task<bool> PickVoidstone(Player player, InstanceItems.PickUpItem pick)
    {
        uint atlas = PlayerInventories.InventoryId(PlayerInventories.AtlasUpgrades);
        uint main = PlayerInventories.InventoryId(PlayerInventories.MainInventory);
        uint cursor = PlayerInventories.InventoryId(PlayerInventories.Cursor);
        if (pick.InventoryId == atlas)
        {
            var items = ItemsOf(player);
            var stash = PersonalStashOf(player);
            var catalog = ItemsFor(player);
            string charName = CharacterName(player);
            MapBossFights.EnsureVoidstonesMigrated(items, stash, catalog, charName);

            InventoryItem? held = null;
            int? unsocketedSlot = null;
            Saves.Atomically(() =>
            {
                if (items.Items(PlayerInventories.Cursor).Count > 0) return;
                MapBossFights.SharedVoidstones.Mutate(stash, catalog, (shared, _) =>
                {
                    int idx = shared.FindIndex(i => i.Id == pick.ItemId);
                    if (idx < 0) return (false, false);
                    var target = shared[idx];
                    shared.RemoveAt(idx);
                    held = items.Put(PlayerInventories.Cursor, target with { X = 0, Y = 0 });
                    MapBossFights.UpdateCachedVoidstoneMask(stash, shared, catalog);
                    return (true, true);
                });
                if (held is { } taken && catalog.ByHash(taken.Item.TypeHash) is { } type
                    && MapBossFights.Current.StoneByItem(type.Id) is { } stone)
                {
                    unsocketedSlot = stone.Slot;
                    MapBossFights.Current.SetSocketed(stash, stone.Slot, false, charName);
                }
            });

            if (held is not { } picked)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0028 Voidstone pick {pick.ItemId}: refused (not in shared Atlas upgrades or cursor busy)");
                return true;
            }
            if (unsocketedSlot is int slot)
            {
                await BroadcastVoidstoneChangeAsync(player, [picked.Id], [], slot, false,
                    $"0x0028 Voidstone: item {picked.Id} leaves shared Atlas upgrades");
            }
            else
            {
                await Send(player, InstanceItems.InventoryChange(pick.InventoryId,
                    items.NextRevision(PlayerInventories.AtlasUpgrades), [picked.Id], []),
                    $"0x0028 Voidstone: item {picked.Id} leaves Atlas upgrades");
                await Refresh(player);
            }
            await Send(player, InstanceItems.InventoryChange(cursor,
                items.NextRevision(PlayerInventories.Cursor), [], [picked]),
                $"0x00bf cursor: add item {picked.Id} (unsocketed Voidstone)");
            return true;
        }
        if (pick.InventoryId != main) return false;
        var bag = ItemsOf(player).Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Id == pick.ItemId);
        if (bag is null || ItemsFor(player).ByHash(bag.Item.TypeHash) is not { } bagType
            || MapBossFights.Current.StoneByItem(bagType.Id) is null)
            return false;
        return await SocketVoidstone(player, pick.ItemId);
    }

    internal static async Task<bool> HandleVoidstoneItemAction(Player player, InstanceItems.ItemAction action)
    {
        var held = ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault();
        if (held is not null && ItemsFor(player).ByHash(held.Item.TypeHash) is { } type
            && MapBossFights.Current.StoneByItem(type.Id) is not null)
        {
            await SocketVoidstone(player, held.Id);
        }
        return true;
    }

    internal static async Task Refresh(Player player, string? excludeReplay = null)
    {
        var modPlayer = PlayerOf(player);
        var data = WorldOf(modPlayer).AccountData;
        var completed = AtlasProgress.Completed(data);
        var bonusCompleted = AtlasProgress.BonusCompleted(data);
        var slots = SlotsOf(modPlayer);
        byte stones = AtlasProgress.VoidstoneMask(slots);
        var (tangle, cleansing) = PrimordialTrackerCounts(data);
        var witnessed = MavenWitnessing.WitnessedAreaHashes(data);
        var memoryLines = MemoryTears.ActiveLinesWire(data);
        var shapedRegions = AstrolabesAndVaults.ShapedRegionsWire(data);
        await Send(player, AtlasProgress.FullMessage(completed, bonusCompleted, stones, tangle, cleansing, AtlasProgress.ScryPairs(data),
                witnessedAreas: witnessed,
                memoryLines: memoryLines.Count > 0 ? memoryLines : null,
                shapedRegions: shapedRegions.Count > 0 ? shapedRegions : null),
            $"0x01a3 Atlas voidstones 0x{stones:X2} ({slots.Count} socketed), tangle {tangle}, cleansing {cleansing}, "
                + $"{completed.Count} completed, {AtlasProgress.BonusObjectives(data)} bonus objective(s), "
                + $"{witnessed.Count} witnessed, lines {memoryLines.Count}, shaped {shapedRegions.Count}");
        foreach (var (log, message) in ReplayCompletions(completed, bonusCompleted, tangle, cleansing, excludeReplay))
            await Send(player, message, log);
    }

    static IEnumerable<(string Log, byte[] Message)> ReplayCompletions(IReadOnlySet<string> completed,
        IReadOnlySet<string> bonusCompleted, byte tangle, byte cleansing, string? exclude = null)
    {
        // The fixed masks omit these rows. In an active area the client may announce replayed completions again.
        foreach (var node in AtlasProgress.CompletionsPastMasks(completed))
            if (node.Id != exclude)
                yield return ($"0x01a4 Atlas mod node restored: {node.Name} ({node.Id})",
                    AtlasProgress.NodeMessage(node, bonus: bonusCompleted.Contains(node.Id),
                        tangleCount: tangle, cleansingCount: cleansing));
    }

    /// <summary>Stones actually in shared AtlasUpgrades1, not the save (a missing item still left the old 4-slot mask and
    /// the client then refused 0xf6 on the empty socket).</summary>
    internal static HashSet<int> SlotsOf(IPlayer modPlayer)
    {
        var player = PlayerOf(modPlayer);
        var slots = new HashSet<int>();
        foreach (var item in MapBossFights.VoidstoneItems(ItemsOf(player), PersonalStashOf(player), ItemsFor(player), CharacterName(player)))
            if (ItemsFor(player).ByHash(item.Item.TypeHash) is { } type
                && MapBossFights.Current.StoneByItem(type.Id) is { } stone)
                slots.Add(stone.Slot);
        return slots;
    }

    internal static byte MaskOf(IPlayer player) => AtlasProgress.VoidstoneMask(SlotsOf(player));
}
