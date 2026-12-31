using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using static Program;

static class QuestObjectsFeature
{
    // 3.6.1: arena/pit script objects whose .ot files are referenced by loaded area files but absent from the 3.29
    // client.db object_types extract; register their wire reads for the quest object serializer.
    internal static readonly ObjectTypes.TypeOverlay[] ExtraOverlays =
    [
        new("Metadata/Terrain/Mountain/Arena/Pit/Objects/DaressoPitIntro1", ["Positioned", "BaseEvents", "Transitionable"], TransitionStates: 2, ObjectSize: 2),
        new("Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk1", ["Positioned", "BaseEvents", "Transitionable"], TransitionStates: 2, ObjectSize: 2),
        new("Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk2", ["Positioned", "BaseEvents", "Transitionable"], TransitionStates: 2, ObjectSize: 2),
        new("Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk3", ["Positioned", "BaseEvents", "Transitionable"], TransitionStates: 2, ObjectSize: 2),
        new("Metadata/Terrain/Mountain/Arena/Colosseum/Objects/MerveilsImage", ["Positioned", "BaseEvents", "Transitionable", "Animated", "MinimapIcon"],
            TransitionStates: 2, ObjectSize: 2, Model: "Metadata/NPC/Act4/MerveilYoung.ao"),
        // Act 6 Coral Hideout & Act 8 Sarn Ramparts secret doors/switches (absent from 3.29 client.db object_types).
        new("Metadata/Terrain/Act6/Area13/Objects/Door_Hideout",
            [
                "Positioned", "InteractionAction", "BaseEvents", "Animated",
                "Transitionable", "TriggerableBlockage", "MinimapIcon",
            ],
            TransitionStates: 2, ObjectSize: 4, Blocking: false, Model: "Metadata/Terrain/Cave/Features/coraldoor.ao"),
        new("Metadata/Terrain/Act6/Area13/Objects/Switch_Hideout",
            ["Positioned", "Transitionable", "BaseEvents", "Animated", "NPC", "MinimapIcon", "InteractionAction"],
            TransitionStates: 2, ObjectSize: 4, Blocking: false,
            Model: "Metadata/Terrain/Doodads/IncaDungeon/VaalSwitch_01.ao", Static: true),
        new("Metadata/Terrain/Act8/Area1/Objects/HiddenDoor_Switch",
            ["Positioned", "Transitionable", "BaseEvents", "Animated", "InteractionAction"],
            TransitionStates: 2, ObjectSize: 8, Blocking: false),
        // Act 7 Vaal Causeway dart trap base type (absent from 3.29 client.db object_types; static=true stamps its
        // statueturret_circlevine.ao Hull into the walk grid via BarStaticHull).
        new("Metadata/Terrain/Act7/Area10/Traps/CausewayArrowTrap",
            [
                "Positioned", "Transitionable", "Animated", "Pathfinding",
                "BaseEvents", "Stats", "Buffs", "Life", "Actor",
            ],
            TransitionStates: 2, ObjectSize: 4, Blocking: false,
            Model: "Metadata/Terrain/Labyrinth/Traps/statueturret_circlevine.ao", Static: true),
    ];

    internal static void RegisterExtraOverlays(GameServer.Modding.IModuleContext module)
    {
        foreach (var overlay in ExtraOverlays) module.Lifetime.Own(ObjectTypes.RegisterOverlay(module.Manifest.Id, overlay));
    }

    // The rooms' server objects a quest manages (Quests.RoomObjectRemovedBy), where the room fit places them, while the
    // character lacks the flag that takes them away: The Twilight Strand's force walls (Tutorial_Blocker_1/2/3) block the
    // tutorial segments and the way to the gate until their flags are set (12-quests.md §6). Ids from QuestRoomObjectFirstId.
    internal static async Task SpawnQuestRoomObjects(Player player)
    {
        var notes = new List<string>();
        var quests = QuestsOf(player);
        var loaded = AreaPopulation.LoadObjects(player.Layout.Id, player.Seed, notes)
            .Select(o => (Object: o, Flag: quests.RoomObjectRemovedBy(player.Layout.Id, o.Type)))
            .Where(o => o.Flag is not null).ToList();
        // AreaPopulation.LoadObjects skips tutorial_01.arm's doodads (early return after adding the chest point), so
        // supplement any managed walls from the generated level's RoomObjects (which carry exact rotation and scale).
        if (ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects is { Count: > 0 } roomObjects)
        {
            var seen = loaded.Select(o => (o.Object.Type, o.Object.X, o.Object.Y)).ToHashSet();
            foreach (var r in roomObjects)
                if (quests.RoomObjectRemovedBy(player.Layout.Id, r.Type) is { } flag && seen.Add((r.Type, r.X, r.Y)))
                    loaded.Add((new AreaPopulation.RoomObject(r.Type, r.Model, r.X, r.Y, r.Rotation, r.Scale), flag));
        }
        if (loaded.Count == 0) return;
        var tutorial = player.Layout.Id == TutorialObjects.Strand ? CharacterSaves.Load(CharacterName(player))?.Tutorial : null;
        var spawn = player.Layout.Near((player.Layout.SpawnX, player.Layout.SpawnY));
        // The walls guard either the exits their flag opens (from the boss's side) or the boss's side from the arrival
        // (tutorial blockers 1 & 2 in The Twilight Strand).
        var boss = AreaPopulation.LoadPoints(player.Layout.Id, player.Seed, []).FirstOrDefault(p => AreaPopulation.BossPoint(p.Name) is not null);
        var bossCell = boss is null ? spawn : player.Layout.Near((boss.X, boss.Y));
        uint id = QuestRoomObjectFirstId;
        foreach (var (o, flag) in loaded)
        {
            if (ClientHasQuestFlag(player, flag!)) continue;
            bool isTutorialWall = TutorialObjects.IsTutorialWall(o.Type);
            if (isTutorialWall && !ShouldSpawnTutorialWall(player, o.Type, tutorial)) continue;
            var blocker = new BlockerObject(o.X, o.Y, o.Angle, o.Scale);
            // The server's own wall: the walkable cells across the way (QuestBarriers).
            var guarded = player.Layout.AreaTransitions.Where(t => TransitionFlag(player, t.Transition) == flag)
                .Select(t => player.Layout.Near((t.Transition.GridX, t.Transition.GridY))).ToList();
            (int X, int Y) from;
            if (guarded.Count > 0) from = bossCell;
            else
            {
                from = spawn;
                if (boss is not null) guarded = [bossCell];
                else guarded = [.. player.Layout.AreaTransitions.Select(t => player.Layout.Near((t.Transition.GridX, t.Transition.GridY)))];
            }
            bool isForceWall = o.Model.EndsWith("force_wall.ao", StringComparison.OrdinalIgnoreCase);
            var cells = player.Layout.Walkable is { } walkable
                ? isForceWall
                    ? QuestBarriers.ForceWallCells(walkable, player.Layout.GridW, player.Layout.GridH, (o.X, o.Y), o.Angle, o.Scale, from, guarded)
                    : QuestBarriers.Cells(walkable, player.Layout.GridW, player.Layout.GridH, (o.X, o.Y), o.Angle, from, guarded)
                : [];
            // Install at projection, before the gate can admit a delayed release for the previous
            // wall with this id. Flag and tutorial checks run outside the dictionary lock.
            bool created = await global::Game.SendWorldCreate(player, id, () =>
            {
                var packet = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(o.Type), blocker.Blob());
                lock (player.QuestRoomObjects) player.QuestRoomObjects[id] = (flag!, cells);
                return packet;
            }, $"0x02bb create room object 0x{id:x} {o.Type} at ({o.X}, {o.Y}), angle {o.Angle:0.###}, "
                + $"scale {o.Scale:0.##}, until quest flag {flag}", wake: true, awaitBirth: false);
            bool ineligible = !created || ClientHasQuestFlag(player, flag!)
                || (isTutorialWall && !ShouldSpawnTutorialWall(
                    player, o.Type, CharacterSaves.Load(CharacterName(player))?.Tutorial));
            if (ineligible)
            {
                bool removed;
                lock (player.QuestRoomObjects)
                    removed = player.QuestRoomObjects.TryGetValue(id, out var current)
                        && ReferenceEquals(current.Cells, cells) && player.QuestRoomObjects.Remove(id);
                if (removed)
                {
                    player.UpdateBarrier();
                    if (created) await global::Game.ReleaseQuestRoomObject(player, id, flag);
                }
                id++;
                continue;
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} room object 0x{id:x}: {cells.Count} walkable cell(s) closed on the server between ({from.X}, {from.Y}) " +
                $"and {string.Join(", ", guarded)}" + (cells.Count == 0 ? "" : $", from {cells.Min()} to {cells.Max()}"));
            player.UpdateBarrier();
            id++;
        }
    }

    static bool ShouldSpawnTutorialWall(Player player, string type, CharacterSaves.OpeningTutorial? tutorial)
    {
        if (tutorial is null || ClientHasQuestFlag(player, Quests.CompletedAllTutorials)) return false;
        if (type == TutorialObjects.Blocker2 && !LeagueFor(player).Rules.TutorialGifts) return false;
        if (type == TutorialObjects.Blocker1 && tutorial.ZombieKilled && HasSocketedGem(player, support: false)) return false;
        if (type == TutorialObjects.Blocker2 && tutorial.ChestOpened && HasSocketedGem(player, support: true)) return false;
        return true;
    }

    static bool HasSocketedGem(Player player, bool support)
    {
        var catalog = ItemsFor(player);
        foreach (var gem in ItemsOf(player).SocketedGems())
            if (catalog.ByHash(gem.TypeHash) is { } type && catalog.Gem(type) is { } info && info.IsSupport == support)
                return true;
        return false;
    }

    // Drops Tutorial_Blocker_1/2 live if tutorials are disabled (CompletedAllTutorials set directly) or once the player
    // sockets the corresponding tutorial gem (in case the client's local tutorial state omitted C→S 0x020a).
    internal static async Task SyncTutorialWalls(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Layout.Id != TutorialObjects.Strand) return;
        bool hasB1 = false, hasB2 = false;
        lock (player.QuestRoomObjects)
            foreach (var (_, (flag, _)) in player.QuestRoomObjects)
            {
                if (flag == TutorialObjects.SkillGemTutorialFlag) hasB1 = true;
                else if (flag == TutorialObjects.SupportGemTutorialFlag) hasB2 = true;
            }
        if (!hasB1 && !hasB2) return;
        if (ClientHasQuestFlag(player, Quests.CompletedAllTutorials))
        {
            List<(uint Id, string Flag)> gone;
            lock (player.QuestRoomObjects)
            {
                gone = [.. player.QuestRoomObjects
                    .Where(o => o.Value.Flag is TutorialObjects.SkillGemTutorialFlag
                        or TutorialObjects.SupportGemTutorialFlag)
                    .Select(o => (o.Key, o.Value.Flag))];
                foreach (var (id, _) in gone) player.QuestRoomObjects.Remove(id);
            }
            if (gone.Count > 0) player.UpdateBarrier();
            foreach (var (id, flag) in gone)
                await global::Game.ReleaseQuestRoomObject(player, id, flag);
            return;
        }
        if (CharacterSaves.TutorialWallProgress(CharacterName(player)) is not { } tutorial) return;
        var completed = new List<string>(2);
        if (hasB1 && tutorial.ZombieKilled && HasSocketedGem(player, support: false)) completed.Add(TutorialObjects.SkillGemTutorialFlag);
        if (hasB2 && tutorial.ChestOpened && HasSocketedGem(player, support: true)) completed.Add(TutorialObjects.SupportGemTutorialFlag);
        if (completed.Count > 0) await SetQuestFlags(player, completed);
    }

    internal static async Task SpawnOpeningTutorial(Player player)
    {
        if (player.Layout.Id != TutorialObjects.Strand || CharacterSaves.Load(CharacterName(player))?.Tutorial is not { } tutorial) return;
        var objects = AreaPopulation.LoadObjects(player.Layout.Id, player.Seed, []);
        var exile = objects.FirstOrDefault(o => o.Type == TutorialObjects.Exile);
        player.TutorialZombiePlacement = objects.FirstOrDefault(o => o.Type == TutorialObjects.Spawner);
        if (exile is not null && Npcs.Find(TutorialObjects.Exile) is { Supported: true } npc)
            await SpawnNpc(player, npc with { TransitionState = (byte)(tutorial.Talked ? 2 : 1) }, exile.X, exile.Y, exile.Angle);
        if (player.TutorialZombiePlacement is { } spawn)
        {
            if (tutorial.ZombieKilled)
                await DropTutorialGem(player, false, spawn.X, spawn.Y);
            else if (tutorial.Talked)
                await SpawnTutorialZombie(player);
            else
            {
                // Pre-register ZombieBite@1 so the handoff when the bite starts needs no extra round-trip.
                if (Monsters.Find(TutorialObjects.Zombie) is { Supported: true } zombie)
                {
                    bool registered;
                    lock (player.Area.MonsterTypes) registered = player.Area.MonsterTypes.Contains((zombie.Row, 1));
                    if (!registered)
                        await Send(player, [], $"0x0020 monster type {zombie.Id}@1 (row {zombie.Row})", atGate: () =>
                        {
                            if (player.Closed || player.LeavingArea) return null;
                            bool added;
                            lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((zombie.Row, 1));
                            if (!added) return null;
                            player.Connection.SentMonsterTypes.TryAdd(((ushort)zombie.Row, 1), 0);
                            return InstanceEntities.MonsterTypes([((ushort)zombie.Row, 1)], preload: 0);
                        });
                }
                player.TutorialSceneId = player.TakeObjectId();
                await global::Game.SendWorldCreate(player, player.TutorialSceneId, InstanceEntities.CreateObject(player.TutorialSceneId, InstanceEntities.ObjectTypeHash(TutorialObjects.Spawner),
                    TutorialObjects.SceneBlob(spawn.X,spawn.Y,spawn.Angle)), "0x02bb opening bite zombie scene");
                await global::Game.SendWorldRecord(player, player.TutorialSceneId, InstanceProtocol.EnterWakeZone(player.TutorialSceneId), null);
                await Send(player, TutorialObjects.BiteAnimation(player.TutorialSceneId,0), "0x01b2 opening zombie paused at bite start");
            }
        }
        // The recorder writes tile placements while the client generates the area. Wait briefly for this optional capture.
        _ = TrySpawnTutorialChest(player);
    }

    // a1q4 "Breaking Some Eggs" (GlyphQuest, 12-quests.md §2–4): The Mud Flats' three Rhoa Nests, the Glyph Wall and the
    // waterfall where the recorder captured them, and the client's invisible blockers on the server's walk estimate until
    // PlacedGlyphs. The recorder writes the capture while the client generates the area: wait briefly for it.
    internal static async Task SpawnGlyphQuest(Player player)
    {
        if (player.Layout.Id != GlyphQuest.Area) return;
        // Usually captured on an earlier visit: created at once, with the area. Else wait for the recorder in the background.
        if (LoadGlyphLayout(player) is { } now) { await CreateGlyphObjects(player, now); return; }
        _ = AreaFrames.Start(async () =>
        {
            for (int retry = 0; retry < 20 && !player.Closed; retry++)
            {
                await AreaDelay(player, 1);
                if (LoadGlyphLayout(player) is { } later) { await CreateGlyphObjects(player, later); return; }
            }
            if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} a1q4: no captured Rhoa Nests or Glyph Wall for {player.Layout.Id} seed {player.Seed}; capture with -Walkmaps");
        });
    }

    internal static async Task OpenTutorialChest(Player player,InstanceTransfer.UseSkillOnObject use,TutorialObjects.Placement chest,double requestedAt)
    {
        if (!LeagueFor(player).Rules.TutorialGifts) return;
        if(CharacterSaves.Load(CharacterName(player))?.Tutorial is not { ChestOpened:false }) return;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, TutorialObjects.ChestInteractionSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id,here.X,here.Y,chest.X,chest.Y,use.SkillId,use.Sequence,use.Flags,targetObjectId:use.TargetId),null,still:()=>PlayerActionCurrent(player,action));
        if(arrive>now) await AreaDelay(player, arrive-now);
        if(!PlayerActionCurrent(player,action) || player.Closed) return;
        if(GameServer.Core.World.PlayerWalk.InWalkUpRange(stop,(chest.X,chest.Y),TutorialObjects.ChestInteractionSize))
            await OpenTutorialChestCore(player,use.TargetId,chest);
        await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id),null);
    }

    // The support gem chest opens (walked up to, or a warcry with open_nearby_chests_on_warcry): saved first, once.
    internal static async Task<bool> OpenTutorialChestCore(Player player,uint id,TutorialObjects.Placement chest)
    {
        if(!LeagueFor(player).Rules.TutorialGifts || CharacterSaves.Load(CharacterName(player))?.Tutorial is not { ChestOpened:false }) return false;
        // The walk-up and a warcry can both get here at once: only the first opens it.
        if(Interlocked.Exchange(ref player.TutorialChestOpening,1)==1) return false;
        CharacterSaves.ChangeTutorial(CharacterName(player),t=>t with { ChestOpened=true });
        await ChestAnimations.Open(player, id);
        var outputs = CommitTutorialGem(player, true, chest.X, chest.Y);
        if (outputs.Count > 0)
            await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds, async viewer =>
            {
                foreach (var output in outputs) await SendWorldReceipt(viewer, output);
            }, personal: true);
        return true;
    }

    // C→S 0x24 on a Rhoa Nest: walk up, open it (once per character in the instance) and drop its glyph, unless the character has it already.
    internal static async Task OpenRhoaNest(Player player, InstanceTransfer.UseSkillOnObject use, GlyphQuest.Nest nest)
    {
        var at = nest.At;
        if (player.Instance.ChestOpened(at.X, at.Y, CharacterName(player))) return;
        int action = BumpPlayerAction(player);
        double now = AreaTime(player);
        int nestSize = StationaryCollision.Chest(nest.Type, GlyphQuest.NestSize).Size;
        var (here, stop, arrive) = player.Walk.WalkUpTo(at.X, at.Y, nestSize, now);
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player opens Rhoa Nest 0x{use.TargetId:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (player.ActionCount != action || player.Closed || player.LeavingArea || player.PlayerLife <= 0) return;
        if (GameServer.Core.World.PlayerWalk.InWalkUpRange(
            player.Walk.Position(AreaTime(player)), (at.X, at.Y), nestSize))
            await OpenRhoaNestCore(player, use.TargetId, nest);
        await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
    }

    // A Rhoa Nest opens (walked up to, or a warcry with open_nearby_chests_on_warcry): once per character in the instance.
    internal static async Task<bool> OpenRhoaNestCore(Player player,
        uint id, GlyphQuest.Nest nest)
    {
        var at = nest.At;
        int index = player.Glyphs is { } layout ? layout.Nests.ToList().IndexOf(nest) : -1;
        if (index < 0 || !player.Instance.OpenChest(at.X, at.Y, CharacterName(player))) return false;
        int miIdx = QuestObjectTypes.Find(nest.Type)?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
        if (miIdx >= 0)
            await global::Game.SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx), null);
        await ChestAnimations.Open(player, id);
        var outputs = CommitQuestItem(player, GlyphQuest.Glyphs[nest.Glyph], (nest.At.X, nest.At.Y), $"the Rhoa Nest at ({nest.At.X}, {nest.At.Y})");
        if (outputs.Count > 0)
            await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds, async viewer =>
            {
                foreach (var output in outputs) await SendWorldReceipt(viewer, output);
            }, personal: true);
        return true;
    }

    // C→S 0x24 on the Glyph Wall: walk up; seeing it sets SeenGlyphWall; with all three glyphs it takes them and sets
    // PlacedGlyphs (SetQuestFlags then opens the passage).
    internal static async Task UseGlyphWall(Player player, InstanceTransfer.UseSkillOnObject use)
    {
        if (player.Glyphs?.Wall is not { } wall) return;
        int action = BumpPlayerAction(player);
        double now = AreaTime(player);
        var (here, stop, arrive) = player.Walk.WalkUpTo(wall.X, wall.Y, GlyphQuest.WallSize, now);
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, wall.X, wall.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player uses the Glyph Wall from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (player.ActionCount != action || player.Closed) return;
        if (GameServer.Core.World.PlayerWalk.InWalkUpRange(stop, (wall.X, wall.Y), GlyphQuest.WallSize))
        {
            await SetQuestFlags(player, [GlyphQuest.SeenGlyphWall]);
            if (!ClientHasQuestFlag(player, GlyphQuest.PlacedGlyphs))
                await PlaceGlyphs(player);
        }
        else Console.WriteLine($"[gateway] {player.Connection.Remote} Glyph Wall out of reach from ({stop.X}, {stop.Y})");
        await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
    }


    internal static async Task TalkToWoundedExile(Player player,uint id,SpawnedNpc npc)
    {
        if (CharacterSaves.Load(CharacterName(player))?.Tutorial is not { } tutorial) return;
        if (tutorial.Talked || player.TutorialSceneRunning)
        {
            TutorialObjects.SkipDialogue(player);
            await Send(player,InstanceNpcs.Talk(0),"0x0084 dying exile: opening scene already started");
            return;
        }
        bool armed = WeaponIn(player, ActiveMainHand(player)) is not null
            || WeaponIn(player, ActiveOffHand(player)) is not null;
        var dialogue = TutorialObjects.Dialogue(armed, tutorial.WeaponPromptHeard);
        lock (player.Npcs) player.InNpcTalk = true;
        await Send(player,InstanceNpcs.Talk(id,dialogue.Option),"0x0084 dying exile: class weapon check");
        if (dialogue.BiteAt is not double biteAt)
        {
            CharacterSaves.ChangeTutorial(CharacterName(player),t=>t with { WeaponPromptHeard=true });
            return;
        }
        player.TutorialSceneRunning = true;
        var skipped = player.TutorialDialogueSkipped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CharacterSaves.ChangeTutorial(CharacterName(player),t=>t with { Talked=true });
        await SetQuestFlags(player,["TalkedToWoundedExile"]);
        _ = RunOpeningScene(player,id,npc,biteAt,skipped.Task);
    }

    static ushort _act2DarknessEnvRow;
    static bool _act2DarknessEnvResolved;

    // Act 2 Ancient Seal (a2q8-UnleashedDarkness): Vaal Ruins environment row "2_11_1" (row 47 in 3.29) carries
    // Corrupted_ENVFiles = [corrupted/1_2_11_1.env] gated on QuestFlag2=[88] (a2q8-UnleashedDarkness) / QuestFlag1=[85].
    internal static async Task ActivateAncientSealDarkness(Player player)
    {
        if (!_act2DarknessEnvResolved)
        {
            _act2DarknessEnvResolved = true;
            if (GameServer.Core.ClientTables.TableOrNull("Environments") is { } envs)
            {
                foreach (var row in envs)
                {
                    if (string.Equals(row.TextOrNull("Id"), "2_11_1", StringComparison.OrdinalIgnoreCase))
                    {
                        _act2DarknessEnvRow = (ushort)row.Index;
                        break;
                    }
                }
            }
        }
        if (_act2DarknessEnvRow != 0)
            await AreaEnvironments.Set(player, "act2_darkness", _act2DarknessEnvRow, 2.5f,
                $"0x00df Act 2 Ancient Seal darkness (Environments row {_act2DarknessEnvRow})");
    }

    // The Twilight Strand gate: SouthBeachTownEntrance + Doorman step 1 -> 2 when Hillock dies (quest flag
    // a1q1-KilledHillock: the flag path in Quests/QuestEngine sends that update), then 2 -> 3 once the player comes
    // within ~30 cells, opening the gate, clipping the icon and enabling the transition. Re-entering with the flag
    // present spawns both in state 3 (CampaignTransitions.InitialCampaignTransitionState / ObjectRule fresh state).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, object> PendingDoormen = new();

    internal static async Task SyncStrandGate(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || player.Layout.Id != TutorialObjects.Strand) return;
        if (!ClientHasQuestFlag(player, "a1q1-KilledHillock"))
        {
            PendingDoormen.Remove(player);
            return;
        }
        var entry = player.Layout.AreaTransitions.FirstOrDefault(e =>
            (e.Transition.SourceType ?? e.Transition.Type) == "Metadata/QuestObjects/SouthBeachTownEntrance");
        if (entry.Transition is null) return;
        byte state = CampaignTransitionStateOf(player, entry.Id, entry.Transition);
        if (state >= 3 && !PendingDoormen.TryGetValue(player, out _)) return;
        if (state < 2)
        {
            await SetCampaignTransitionState(player, entry.Id, 2, "a1q1-KilledHillock");
            state = CampaignTransitionStateOf(player, entry.Id, entry.Transition);
            if (state != 2) return;
        }
        uint doorman = 0;
        (int X, int Y)? doormanAt = null;
        lock (player.QuestObjects)
            foreach (var (id, value) in player.QuestObjects)
                if (value.Rule.ObjectType == TutorialObjects.Doorman)
                {
                    doorman = id;
                    doormanAt = (value.At.X, value.At.Y);
                    break;
                }
        if (state < 3)
        {
            var at = player.Walk.Position(AreaTime(player));
            if (Dist(at, (entry.Transition.GridX, entry.Transition.GridY)) > 30
                && (doormanAt is not { } d || Dist(at, d) > 30)) return;
            // A rejected exit update can succeed on Game's retry tick before this module runs again.
            PendingDoormen.GetOrCreateValue(player);
            if (!await SetCampaignTransitionState(player, entry.Id, 3, "player near the Twilight Strand gate")) return;
        }
        if (doorman == 0 || QuestObjectTypes.Find(TutorialObjects.Doorman) is not { } info) return;
        int index = QuestObject.TransitionableIndex(info.Components);
        if (index < 0) return;
        await Private(player, async () =>
        {
            if (await global::Game.SendWorldRecord(player, doorman,
                () => InstanceEntities.TransitionableUpdate(doorman, (byte)index, 3),
                $"0x02bc Doorman 0x{doorman:x} opens at the Twilight Strand gate"))
                PendingDoormen.Remove(player);
        });
    }

}
