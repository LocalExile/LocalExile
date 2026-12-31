using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;
using static QuestObjectsFeature;

namespace GameServer.Modules.M_questobjects;

/// <summary>The campaign's quests (Agents/docs/game/campaign-quests.md): the quest engine's tables, one per act (Acts/), which
/// it registers while loaded, the engine's hooks on entering an area, a kill, a click on a quest object and a read of item
/// moves (the engine itself is the Game module's World/Quest/), the opening tutorial, its gems, the Glyph quest and the
/// Trials of Ascendancy.</summary>
public sealed class QuestObjectsModule : IModule
{
    static readonly string[] LegacyClarissaFlags =
    [
        "a3q1-QuestRewardTaken", "a3q1-Congratulated", "a3q2-DeliveredItem", "a3q2-Congratulated",
        "a3q2-QuestRewardSeen", "ClarissaChatTolman", "ClarissaChatTolmanItem",
        "a3q11-HaveSewerKeys", "a3q11-UsedSewerKeys", "a3q3-DiallaIntroduced",
        "a3q5-UsedTalc", "a3q9-KilledPiety", "a3q10-KilledDominus",
    ];
    const string WaypointTutorialFlag = "CompletedWaypointTutorial";

    static async Task SyncWaypointTutorial(Player player, bool usedWaypoint = false)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || ClientHasQuestFlag(player, WaypointTutorialFlag)
            || ClientHasQuestFlag(player, Quests.CompletedAllTutorials)) return;
        bool completed = usedWaypoint || player.ArriveAtWaypoint;
        if (!completed)
        {
            lock (player.Character.Waypoints)
            {
                if (player.Character.Waypoints.Count >= 2) completed = true;
                else
                    foreach (string areaId in player.Character.Waypoints)
                        if (WaypointCatalog.Areas.Entries.Any(e => e.Id == areaId && !e.IsTown))
                        {
                            completed = true;
                            break;
                        }
            }
        }
        if (completed) await SetQuestFlags(player, [WaypointTutorialFlag]);
    }

    static async Task<bool> RunAct9SinAnimation(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        if (npc.Npc.Id == Act9Objects.SinCore && (talk.Row is Act9Objects.SinCoreOpenPortalsTalkRow or Act9Objects.SinCoreDarkEmberTalkRow
            || talk.Script.Contains("ModifyState(open_portals", StringComparison.Ordinal)
            || talk.Script.Contains("ModifyState(dark_ember", StringComparison.Ordinal)))
        {
            if (npc.Npc.StateMachine is not { } baseStates
                || npc.Npc.Components?.ToList().IndexOf("StateMachine") is not (int smIdx and >= 0))
                return false;
            bool openPortals = talk.Row == Act9Objects.SinCoreOpenPortalsTalkRow
                || talk.Script.Contains("ModifyState(open_portals", StringComparison.Ordinal)
                || ClientHasQuestFlag(player, "a9q1-PortalsOpen");
            bool darkEmber = talk.Row == Act9Objects.SinCoreDarkEmberTalkRow
                || talk.Script.Contains("ModifyState(dark_ember", StringComparison.Ordinal);
            var states = baseStates.Set("open_portals", openPortals ? 1 : 0).Set("dark_ember", darkEmber ? 1 : 0);
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await SendWorldRecord(player, npcId, InstanceEntities.StateMachineUpdate(npcId, (byte)smIdx, states),
                    $"0x02bc SinCore 0x{npcId:x} StateMachine (open_portals={(openPortals ? 1 : 0)}, dark_ember={(darkEmber ? 1 : 0)})");
            }
            finally { Program.ViewOf.Value = previousView; }
            return false;
        }
        // sinquarry.ot defines open_animation in client { StateMachine } (object_types 7962, read=6, 0 shared states);
        // only send a wire StateMachineUpdate if a future client type exposes open_animation as a wire shared state.
        if (npc.Npc.Id == Act9Objects.SinQuarry && talk.Row == Act9Objects.SinQuarryOpenTalkRow
            && npc.Npc.StateMachine is { } quarryStates && quarryStates.IndexOf("open_animation") >= 0
            && npc.Npc.Components?.ToList().IndexOf("StateMachine") is int quarrySmIdx and >= 0)
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await SendWorldRecord(player, npcId,
                    InstanceEntities.StateMachineUpdate(npcId, (byte)quarrySmIdx, quarryStates.Set("open_animation", 1)),
                    $"0x02bc SinQuarry 0x{npcId:x} StateMachine (open_animation=1)");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        return false;
    }

    /// <summary>Every act of this assembly (each class deriving <see cref="Quests.Act"/>, one per file in Acts/), in order.</summary>
    internal static IReadOnlyList<Quests.Act> Acts() =>
        [.. typeof(QuestObjectsModule).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Quests.Act)) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (Quests.Act)Activator.CreateInstance(t)!).OrderBy(a => a.Number)];

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        QuestobjectsRules.LoadDivineFontData();
        QuestobjectsRules.RegisterCampaignHazards(module);
        GameEvents.LethalTrinket.Add(module.Manifest.Id, QuestobjectsRules.LethalTrinket);
        QuestobjectsRules.RegisterCorruptionAltar(module.Manifest.Id);
        GameEvents.NpcUsesLeagueFlags.Add(module.Manifest.Id, (_, npc) => npc.Id is
            "Metadata/NPC/Act2/HelenaTown" or "Metadata/NPC/Act7/Helena" or "Metadata/NPC/Missions/HelenaClaim"
            or "Metadata/NPC/Missions/Hideout/Helena" or "Metadata/NPC/Epilogue/Helena" or "Metadata/NPC/Epilogue/HelenaIntro"
            or "Metadata/NPC/Epilogue/Kirac" or "Metadata/NPC/Epilogue/KiracHideout"
            or "Metadata/NPC/Epilogue/Envoy" or "Metadata/NPC/Epilogue/EnvoyRandom" or "Metadata/NPC/Epilogue/EnvoyMaven"
            or "Metadata/NPC/Epilogue/EnvoyTangle" or "Metadata/NPC/Epilogue/EnvoyCleansingFire"
            or "Metadata/NPC/Epilogue/EnvoyTangleBoss1" or "Metadata/NPC/Epilogue/EnvoyTangleBoss2"
            or "Metadata/NPC/Epilogue/EnvoyCleansingFireBoss1" or "Metadata/NPC/Epilogue/EnvoyCleansingFireBoss2"
            or "Metadata/NPC/Epilogue/Eagon" or "Metadata/NPC/Epilogue/EagonHideout" or "Metadata/NPC/Epilogue/EagonWild"
            or "Metadata/NPC/Epilogue/EagonMap" or "Metadata/NPC/Epilogue/EagonMemoryClaim"
            or "Metadata/NPC/Epilogue/EagonConversation" or "Metadata/NPC/Epilogue/EagonFragmentedMemory"
            or "Metadata/NPC/Epilogue/EagonTemplarVault"
            or "Metadata/NPC/Info/ShaperMemoryFragmentBook");
        module.Lifetime.Own(Act11Objects.RegisterCaerBlaiddGate(module.Manifest.Id, Act11Objects.CaerBlaiddColdGate));
        module.Lifetime.Own(Act11Objects.RegisterCaerBlaiddGate(module.Manifest.Id, Act11Objects.CaerBlaiddLightningGate));
        var acts = Acts();
        RegisterExtraOverlays(module);
        // The tables run for the leagues that list this module (Quests.For): they are registered under its id.
        module.Lifetime.Own(Quests.Register(module.Manifest.Id, acts));
        GameEvents.Packet(InstanceNpcs.VoteAnswerId).Add(module.Manifest.Id, async (conn, bytes) =>
        {
            if (bytes.Length >= InstanceNpcs.VoteAnswerLength && bytes[2] <= 1) await BanditChoices.VoteAnswer(conn, bytes[2] == 1);
            return true;
        });
        GameEvents.Packet(InstanceLabyrinth.CraftSelectId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceLabyrinth.CraftSelectLength) return false;
            await QuestobjectsRules.UseDivineFontOption(player, InstanceLabyrinth.ReadCraftSelect(bytes));
            return true;
        });
        GameEvents.Packet(InstanceLabyrinth.CraftApplyId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            // Jun's Unveiling panel sends the same id (InstanceUnveiling.ChooseId): leave it when no font is open.
            if (bytes.Length < InstanceLabyrinth.CraftApplyLength || !QuestobjectsRules.HasDivineFontSession(player)) return false;
            await QuestobjectsRules.UseDivineFontIndex(player, InstanceLabyrinth.ReadCraftApply(bytes));
            return true;
        });
        GameEvents.Packet(InstanceLabyrinth.CraftResultSelectId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceLabyrinth.CraftResultSelectLength) return false;
            await QuestobjectsRules.PickDivineFontResult(player, InstanceLabyrinth.ReadCraftResultSelect(bytes));
            return true;
        });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (conn, why) =>
        {
            QuestobjectsRules.OnCampaignHazardsLeaving(conn);
            ClearTrickChests(conn);
            return BanditChoices.OnPlayerLeaving(conn, why);
        });
        GameEvents.TransferFailed.Add(module.Manifest.Id, QuestobjectsRules.OnCampaignHazardsTransferFailedAsync);
        GameEvents.TransferResolved.Add(module.Manifest.Id, QuestobjectsRules.OnCampaignHazardsTransferResolvedAsync);
        // Izaro's Treasure chests and Argus belong to the instance, not to one player's quest view: placed once as the
        // area is generated, so every party member sees (and is replayed) the same objects.
        GameEvents.AreaGenerated.Add(module.Manifest.Id, QuestobjectsRules.SpawnIzaroChests);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, QuestobjectsRules.SpawnArgus);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, QuestobjectsRules.SpawnMerveilTreasure);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, QuestobjectsRules.SpawnKaruiTattooIsland);
        GameEvents.AreaGenerated.Add(module.Manifest.Id, QuestobjectsRules.PruneQuestExcludedSpawns);
        Console.WriteLine($"[gateway] quest engine: {string.Join(", ", acts)}");
        // The player's quest view: what their quest state shows them (the walls and blockers they have not opened, quest
        // objects and chests as they left them, NPCs, the opening tutorial) is theirs alone to see and to bump into.
        GameEvents.PlayerEntered.Add(module.Manifest.Id, async player =>
        {
            Program.ViewOf.Value = player;
            try
            {
                await SpawnQuestRoomObjects(player);
                await SpawnOpeningTutorial(player);
                await SpawnGlyphQuest(player);
                await SpawnTrialObjects(player);
                await QuestobjectsRules.SpawnCampaignSecretDoorsAsync(player);
                await QuestobjectsRules.SpawnCausewayDartTrapsAsync(player);
                // Existing saves that spoke to HelenaTown before she was gated have HelenaIntroduced without a2q6-HelenaInTown,
                // leaving Greust's reward unavailable after a2q9-PoisonedTree blocked Baleful Gem drops.
                if (player.Layout.Id == Act2Areas.ForestEncampment && ClientHasQuestFlag(player, "HelenaIntroduced")
                    && !ClientHasQuestFlag(player, "a2q6-HelenaInTown"))
                    await SetQuestFlags(player, ["a2q6-HelenaInTown"]);
                // Existing saves that entered Sarn Encampment or progressed past a3q1 before ClarissaTown was gated on
                // a3q1-RescuedGirl still need her present in town so they cannot soft-lock on Sewer Keys or Tolman.
                if (player.Layout.Id == Act3Areas.SarnEncampment && !ClientHasQuestFlag(player, "a3q1-RescuedGirl")
                    && LegacyClarissaFlags.Any(f => ClientHasQuestFlag(player, f)))
                    await SetQuestFlags(player, ["a3q1-RescuedGirl"]);
                // The quest engine: quest items synced, entered flags, quest chests and objects, room NPCs, blockers.
                await StartQuestArea(player);
                await QuestobjectsRules.SpawnHideoutClaim(player);
                await SpawnLoreObjects(player);
                await SpawnTrickChests(player);
                await TickBeacon(player);
                await SyncWaypointTutorial(player);
                if (player.Layout.Id == Act2Areas.VaalRuins)
                    await AreaEnvironments.Sync(player, "0x00df sync Act 2 Ancient Seal darkness");
            }
            finally { Program.ViewOf.Value = null; }
            await OnSlavePensEntered(player);
            QuestobjectsRules.RestoreIzaroChests(player);
            await BanditChoices.OnAreaGenerated(player);
        });
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => QuestobjectsRules.TickHideoutClaim(player)));
        GameEvents.AreaTick.Add(module.Manifest.Id, player => LabyrinthTrials.InLabyrinth(player.Layout.Id)
            ? QuestobjectsRules.TickLabyrinthSequencePlates : null);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea(Act6Areas.Beacon, TickBeacon));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea(TutorialObjects.Strand, SyncTutorialWalls));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea(TutorialObjects.Strand, SyncStrandGate));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.InArea(Act4Areas.SlavePens, OnSlavePensTick));
        GameEvents.AreaTick.Add(module.Manifest.Id, player =>
            player.Layout.Id is QuestobjectsRules.Act8ToxicConduitsAreaId or Act8Areas.DoedresCesspool
                ? QuestobjectsRules.TickPusBubblesAsync : null);
        // The quests after a kill's flags: quest drops (Hailrake's Medicine Chest), second forms (Merveil), NPCs that appear
        // or are freed, a fight of several bosses, a cleared area (a1q8).
        GameEvents.Kill.Add(module.Manifest.Id, kill =>
        {
            QuestobjectsRules.OnHideoutClaimKill(kill);
            QuestobjectsRules.ArgusKilled(kill);
            QuestobjectsRules.OnMerveilPhaseOrKill(kill);
            QuestobjectsRules.OnKaruiTattooBossKilled(kill);
            if (kill.Monster.Variety is not { } variety) return;
            var player = kill.Player;
            if (kill.Player.Layout.Id == Act5Areas.ChamberOfInnocence && variety.Id == Act5Monsters.Innocence
                && kill.Player.Instance.SetState(Act5Objects.ShortcutOpen))
            {
                var instance = kill.Player.Instance;
                foreach (var peer in instance.PlayersExcept(kill.Player.Id).Prepend(kill.Player))
                    peer.KillShares.Enqueue(async _ =>
                    {
                        if (peer.Closed || peer.LeavingArea || peer.Instance != instance) return;
                        UpdateQuestBlockers(peer);
                        await UpdateQuestObjectStates(peer, [Act5Objects.ShortcutOpen]);
                        await UpdateShownTransitions(peer, "Innocence defeated");
                    });
            }
            bool defeatedBoss = variety.Id is Act1Monsters.Hillock
                or "Metadata/Monsters/Viking/Viking"
                or "Metadata/Monsters/Kaom/KaomBoss"
                or "Metadata/Monsters/Doedre/Doedre"
                or "Metadata/Monsters/GladiatorBosses/GladiatorBossSupport"
                or "Metadata/Monsters/GladiatorBosses/GladiatorBossLeader"
                or "Metadata/Monsters/GladiatorBosses/GladiatorBossElite"
                || kill.Monster.Rarity == MonsterRarity.Unique;
            if (kill.CommittedOutput is not null)
            {
                CommitAcceptedQuestKill(kill);
                // DefeatedBoss (QF 2674) is a permanent milestone flag (matches Act1 Hillock & VaalSideAreas).
                if (defeatedBoss && !ClientHasQuestFlag(kill.Player, "DefeatedBoss"))
                    kill.Later(() => SetQuestFlags(kill.Player, ["DefeatedBoss"]));
                return;
            }
            kill.Later(async () =>
            {
                await QuestKillEffects(kill.Player, kill.Monster, variety, kill.At);
                if (defeatedBoss && !ClientHasQuestFlag(kill.Player, "DefeatedBoss"))
                    await SetQuestFlags(kill.Player, ["DefeatedBoss"]);
            });
        });
        // After a read that moved items, the quest items' flags (and the removal of those done with: the Medicine Chest once
        // Nessa has one), on the message path so the inventory revisions stay in order.
        GameEvents.MessagesHandled.Add(module.Manifest.Id, async (player, ids) =>
        {
            if (player.Connection.PlayerSent && ids.Any(QuestItems.MovesItems)) await SyncQuestItems(player, removeItems: true);
            await SyncTutorialWalls(player);
            if (ids.Contains(InstanceWaypoints.TravelId)) await SyncWaypointTutorial(player, usedWaypoint: true);
        });
        GameEvents.Kill.Add(module.Manifest.Id, kill =>
        {
            if (kill.Player.Layout.Id != TutorialObjects.Strand || kill.VarietyId != TutorialObjects.Zombie
                || CharacterSaves.Load(CharacterName(kill.Player))?.Tutorial is not { ZombieKilled: false }) return;
            CharacterSaves.ChangeTutorial(CharacterName(kill.Player), t => t with { ZombieKilled = true });
            var player = kill.Player;
            if (kill.CommittedOutput is not null) kill.Player.Minions.OutputQueue.AddRange(CommitTutorialGem(kill.Player, false, kill.At.X, kill.At.Y));
            else kill.Later(() => DropTutorialGem(kill.Player, false, kill.At.X, kill.At.Y));
        });
        // A trial dart's slow on the player's movement speed.
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, WithDartSlow);
        GameEvents.NpcTalk.Add(module.Manifest.Id, async (player, id, npc) =>
        {
            if (IsLoreType(npc.Npc.Id))
            {
                return await ReadLoreObject(player, id, npc);
            }
            if (npc.Npc.Id != TutorialObjects.Exile) return false;
            await TalkToWoundedExile(player, id, npc);
            return true;
        });
        GameEvents.NpcDialogueClosing.Add(module.Manifest.Id, player =>
        {
            TutorialObjects.SkipDialogue(player);
            return Task.CompletedTask;
        });
        GameEvents.NpcTalkScript.Add(module.Manifest.Id, RunAct9SinAnimation);
        // Deathrattle: a warcry opens the quest chests within its radius.
        GameEvents.ChestsOpened.Add(module.Manifest.Id, async (player, at, radius) =>
        {
            if (player.TutorialChestId != 0 && player.TutorialChest is { } chest && Dist((chest.X, chest.Y), at) <= radius)
                await OpenTutorialChestCore(player, player.TutorialChestId, chest);
            List<(uint Id, GlyphQuest.Nest Nest)> nests;
            lock (player.GlyphNests)
                nests = [.. player.GlyphNests.Where(e => Dist((e.Value.At.X, e.Value.At.Y), at) <= radius).Select(e => (e.Key, e.Value))];
            foreach (var (id, nest) in nests) await OpenRhoaNestCore(player, id, nest);
            await OpenTrickChestsNear(player, at, radius);
        });
        // A cast near a Labyrinth smashable wall breaks it (not this module's cast: it goes on).
        GameEvents.SkillCast.Add(module.Manifest.Id, (player, effect, skillId, from, current) =>
        {
            _ = BreakSmashableWalls(player, from);
            return null;
        });
        GameEvents.ObjectUse.Add(module.Manifest.Id, async (player, use, requestedAt) =>
        {
            if (use.TargetId == WaypointCatalog.ObjectId && InstanceEvents.RunAreaWaypoint(player, player.Layout.Waypoint) is not null)
            {
                bool nonTown = !WaypointCatalog.Areas.IsTown(player.Layout.Hash);
                await SyncWaypointTutorial(player, usedWaypoint: nonTown);
                return false;
            }
            if (await QuestobjectsRules.OpenIzaroChest(player, use, requestedAt)) return true;
            if (player.TutorialChestId == use.TargetId && player.TutorialChest is { } tutorialChest)
            {
                await OpenTutorialChest(player, use, tutorialChest, requestedAt);
                return true;
            }
            (Quests.ChestRule Rule, GlyphQuest.Placement At)? questChest;
            lock (player.QuestChests) questChest = player.QuestChests.TryGetValue(use.TargetId, out var qc) ? qc : null;
            if (questChest is var (chestRule, chestAt))
            {
                await OpenQuestChest(player, use, chestRule, chestAt, requestedAt);
                return true;
            }
            (Quests.ObjectRule Rule, GlyphQuest.Placement At, QuestObjectTypes.Info Info)? questObject;
            lock (player.QuestObjects) questObject = player.QuestObjects.TryGetValue(use.TargetId, out var qo) ? qo : null;
            if (questObject is var (objectRule, objectAt, objectInfo))
            {
                if (!CanUseBeacon(player, objectRule.ObjectType)) return true;
                if (objectRule.ObjectType == Act4Objects.ResonatorLever)
                {
                    await UseResonatorLever(player, use, objectRule, objectAt, objectInfo, requestedAt);
                    return true;
                }
                bool sealWasDark = objectRule.ObjectType == Act2Objects.AncientSeal && ClientHasQuestFlag(player, "a2q8-UnleashedDarkness");
                await UseQuestObject(player, use, objectRule, objectAt, objectInfo, requestedAt,
                    objectRule.ObjectType switch
                    {
                        Act3Objects.LabyrinthPlaque => () => QuestobjectsRules.UseSarnPlaque(player),
                        Act3Objects.LabyrinthSelect => () => QuestobjectsRules.UseLabyrinthSelect(player),
                        Act3Objects.ReturnPortal or Act3Objects.ChamberPortal => () => QuestobjectsRules.UsePlazaReturnPortal(player),
                        Act3Objects.AscendancyFont => () => QuestobjectsRules.UseAscendancyFont(player),
                        Act3Objects.DivineFont => () => QuestobjectsRules.UseDivineFont(player),
                        Act2Objects.CorruptionAltar => () => QuestobjectsRules.UseCorruptionAltar(player),
                        Act7Objects.Orrery => () => Send(player,
                            InstanceWaypoints.OpenUi(InstanceWaypoints.MapDeviceUi, use.TargetId), "0x007b open the Reverie Device"),
                        _ => null,
                    });
                if (!sealWasDark && objectRule.ObjectType == Act2Objects.AncientSeal && ClientHasQuestFlag(player, "a2q8-UnleashedDarkness"))
                    await ActivateAncientSealDarkness(player);
                return true;
            }
            GlyphQuest.Nest? nest;
            lock (player.GlyphNests) nest = player.GlyphNests.GetValueOrDefault(use.TargetId);
            if (nest is not null)
            {
                await OpenRhoaNest(player, use, nest);
                return true;
            }
            if (player.GlyphWallId != 0 && use.TargetId == player.GlyphWallId)
            {
                await UseGlyphWall(player, use);
                return true;
            }
            // A Labyrinth room's stash: the one clicked is the stash the game opens (it knows one per area).
            if (QuestobjectsRules.PickLabyrinthStash(player, use.TargetId)) return false;
            if (await UseTrickChest(player, use, requestedAt)) return true;
            if (await QuestobjectsRules.UseCampaignSecretDoorAsync(player, use, requestedAt)) return true;
            return await UseTrialObject(player, use);
        });
    }
}
