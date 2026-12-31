using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition: map/campaign/Logbook encounters (<see cref="ExpeditionEncounter"/>), Logbook activation &amp; portals
/// (<see cref="ExpeditionLogbookRun"/>), subterranean side areas (<see cref="ExpeditionSubareas"/>), Ancient Kalguuran
/// Text lore (<see cref="ExpeditionLore"/>), Medved/Vorana/Uhtred/Olroth bosses &amp; Verisium Altar
/// (<see cref="ExpeditionBosses"/>), Expedition Locker (<c>ExpeditionStorage1</c> row 69,
/// <see cref="ExpeditionLocker"/>), and Expedition vendor shops for Gwennen, Tujen, Rog, and Dannig
/// (<see cref="ExpeditionVendor"/>, <see cref="ExpeditionTujen"/>, <see cref="ExpeditionRog"/>).
/// </summary>
public sealed class ExpeditionModule : IModule
{
    const string NpcPrefix = "Metadata/NPC/League/Expedition/";
    const string TownDoodadGwennenType = NpcPrefix + "TownDoodadGwennen";
    const string TownDoodadHagglerType = NpcPrefix + "TownDoodadHaggler";
    const string TownDoodadDealerType = NpcPrefix + "TownDoodadDealer";
    const string TownDoodadSagaType = NpcPrefix + "TownDoodadSaga";
    const string TownDoodadNoHagglerType = NpcPrefix + "TownDoodadNoHaggler";
    const string TownDoodadNoDealerType = NpcPrefix + "TownDoodadNoDealer";
    const string TownDoodadNoSagaType = NpcPrefix + "TownDoodadNoSaga";
    const string TownStashStateKeyPrefix = "Expedition.TownStash.";
    // TownStash.ot inherits interaction_distance_override = 25 (object_size = 4 -> tolerance 3).
    const int TownStashInteractionRange = 25;
    static StateMachineData? TownStashStates;
    static readonly TownNpcs.Town LioneyesAct6 = TownWith(0xb0fb,
        new(NpcPrefix + "Haggler", 189, 294, 2.55464f),
        new(NpcPrefix + "Gambler", 184, 301, 2.08847f),
        new(NpcPrefix + "Dealer", 172, 300, 3.07647f),
        new(NpcPrefix + "Saga", 163, 296, -2.9516f));
    static readonly TownNpcs.Town BridgeEncampment = TownWith(0x2a6d,
        new(NpcPrefix + "Saga", 81, 465, -1.76105f),
        new(NpcPrefix + "Dealer", 69, 479, 0.375329f),
        new(NpcPrefix + "Gambler", 56, 477, 0.786636f),
        new(NpcPrefix + "Haggler", 54, 464, 1.34406f));
    static readonly TownNpcs.Town SarnAct8 = TownWith(0x0334,
        new(NpcPrefix + "Saga", 299, 337, -0.538213f),
        new(NpcPrefix + "Dealer", 278, 301, -2.09553f),
        new(NpcPrefix + "Haggler", 303, 329, -1.63585f),
        new(NpcPrefix + "Gambler", 287, 306, -2.32274f));
    static readonly TownNpcs.Town HighgateAct9 = TownWith(0x23f3,
        new(NpcPrefix + "Gambler", 151, 289, 1.27707f),
        new(NpcPrefix + "Haggler", 150, 280, 1.78818f),
        new(NpcPrefix + "Dealer", 155, 272, 2.77044f),
        new(NpcPrefix + "Saga", 149, 310, 1.30748f));
    static readonly TownNpcs.Town OriathDocksAct10 = TownWith(0x95b0,
        new(NpcPrefix + "Gambler", 595, 248, -3.03754f),
        new(NpcPrefix + "Haggler", 607, 245, -2.74051f),
        new(NpcPrefix + "Dealer", 612, 257, -1.33195f),
        new(NpcPrefix + "Saga", 581, 250, -3.02933f));
    static readonly TownNpcs.Town Oriath = TownWith(0xf580,
        new(NpcPrefix + "Gambler", 195, 411, 1.00192f),
        new(NpcPrefix + "Haggler", 185, 403, 0.877009f),
        new(NpcPrefix + "Saga", 221, 443, 0.541871f),
        new(NpcPrefix + "Dealer", 199, 426, 1.12193f));
    static readonly TownNpcs.Town KaruiShores = TownWith(0xb4e7,
        new(NpcPrefix + "Dealer", 203, 312, 1.52933f),
        new(NpcPrefix + "Haggler", 207, 298, 2.59443f),
        new(NpcPrefix + "Gambler", 219, 293, -2.47691f),
        new(NpcPrefix + "Saga", 234, 306, -2.20988f));

    static TownNpcs.Town TownWith(ushort area, params TownNpcs.Line[] lines)
    {
        var town = TownNpcs.Of(area)!;
        return new(area, town.AreaId, town.Parts[0].Room, lines);
    }

    static IReadOnlyList<NpcCatalog.Placement> ExtraTownNpcs(Player player)
    {
        var town = player.Layout.Hash switch
        {
            0xb0fb => LioneyesAct6,
            0x2a6d => BridgeEncampment,
            0x0334 => SarnAct8,
            0x23f3 => HighgateAct9,
            0x95b0 => OriathDocksAct10,
            0xf580 => Oriath,
            0xb4e7 => KaruiShores,
            _ => null,
        };
        if (town is null) return [];
        var placements = town.Placements(player.Seed, rooms: player.Layout.Level?.Rooms);
        // Gate campaign town Expedition NPCs on their HideoutNPCs.dat met/unlock LQF (1092..1095) so un-met leaders do not
        // appear prematurely before encountering them in the field. Keep Karui Shores populated for endgame convenience.
        if (player.Layout.Hash == 0xb4e7) return placements;
        var lqfs = player.Character.LeagueQuestFlagsSnapshot();
        return [.. placements.Where(p => HideoutUnlockCatalog.HideoutNpcByRegularId(p.Id)?.LeagueFlag is not int req || lqfs.Contains(req))];
    }

    sealed class HideoutState { public uint Locker; }
    sealed class TownPropState
    {
        public WeakReference<GameArea>? Area;
        public uint StashId;
        public (int X, int Y) StashAt;
        public int StashSize;
    }
    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }
    readonly ConditionalWeakTable<GameArea, HideoutState> _hideouts = new();
    readonly ConditionalWeakTable<Player, TownPropState> _townProps = new();

    static bool IsExpeditionTown(ushort hash) =>
        hash is 0xb0fb or 0x2a6d or 0x0334 or 0x23f3 or 0x95b0 or 0xf580 or 0xb4e7;

    static bool LeaderMet(string npcId, int fallbackLqf, bool karui, IReadOnlySet<int>? lqfs)
    {
        if (karui) return true;
        int req = HideoutUnlockCatalog.HideoutNpcByRegularId(npcId)?.LeagueFlag ?? fallbackLqf;
        return lqfs is not null && lqfs.Contains(req);
    }

    /// <summary>This module's game data, built when it loads.</summary>
    public static void LoadData()
    {
        ExpeditionTables.LoadGameData();
        ExpeditionLogbooks.LoadData();
        ExpeditionLocker.LoadGameData();
        ExpeditionVendor.LoadGameData();
        ExpeditionLogbookRun.LoadData();
        ExpeditionSubareas.LoadData();
        ExpeditionLore.LoadData();
        ExpeditionBosses.LoadData();
        TownStashStates = ClientTables.TableOrNull("object_types") is { Count: > 0 } types
            && types.First("type", ExpeditionLocker.TownLockerType) is { } row
            ? ObjectTypes.StateMachine(row, ObjectTypes.SharedStates())
            : null;
    }

    TownPropState? ResolveTownProp(Player player)
    {
        if (_townProps.TryGetValue(player, out var existing)
            && existing.Area is { } areaRef && areaRef.TryGetTarget(out var area) && ReferenceEquals(area, player.Area))
            return existing;
        if (!IsExpeditionTown(player.Layout.Hash) || player.Instance is not { } instance) return null;
        if (!instance.ContentState.TryGetValue(TownStashStateKeyPrefix + player.Id, out var saved)) return null;
        var f = saved.Split(',');
        if (f.Length != 4 || !uint.TryParse(f[0], out uint id) || !int.TryParse(f[1], out int x)
            || !int.TryParse(f[2], out int y) || !int.TryParse(f[3], out int size))
            return null;
        if (!ReferenceEquals(player.Area.Delta.ViewerOf(id, player), player)) return null;
        var restored = new TownPropState
        {
            Area = new WeakReference<GameArea>(player.Area),
            StashId = id,
            StashAt = (x, y),
            StashSize = size,
        };
        _townProps.AddOrUpdate(player, restored);
        return restored;
    }

    static async Task<bool> WalkUpToTownStashAsync(Player player, (int X, int Y) at, int tolerance, double requestedAt)
    {
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, TownStashInteractionRange, out var walk,
                centreRange: true, tolerance: tolerance))
            return false;
        var startArea = player.Area;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || !ReferenceEquals(player.Area, startArea)
            || !PlayerActionCurrent(player, walk.Action))
            return false;
        var pos = player.Walk.Position(AreaTime(player));
        double dist = double.Hypot(pos.X - at.X, pos.Y - at.Y);
        return Math.Max(dist - tolerance, 0) <= TownStashInteractionRange;
    }

    async Task SpawnTownPropsAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || !IsExpeditionTown(player.Layout.Hash))
            return;
        var startArea = player.Area;
        // PlayerEntered fires once per fresh client area load (private objects are not replayed when returning to the
        // same town GameArea), so create fresh private TownStash and TownDoodad* objects for this visit.
        var state = new TownPropState { Area = new WeakReference<GameArea>(startArea) };
        _townProps.AddOrUpdate(player, state);
        player.Instance?.ContentState.TryRemove(TownStashStateKeyPrefix + player.Id, out _);

        var roomObjects = player.Layout.Level?.RoomObjects;
        if (roomObjects is null || roomObjects.Count == 0) return;

        bool karui = player.Layout.Hash == 0xb4e7;
        var lqfs = karui ? null : player.Character.LeagueQuestFlagsSnapshot();
        bool metGwennen = LeaderMet(NpcPrefix + "Gambler", 1093, karui, lqfs);
        bool metHaggler = LeaderMet(NpcPrefix + "Haggler", 1094, karui, lqfs);
        bool metDealer = LeaderMet(NpcPrefix + "Dealer", 1095, karui, lqfs);
        bool metSaga = LeaderMet(NpcPrefix + "Saga", 1092, karui, lqfs);

        foreach (var o in roomObjects)
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || !ReferenceEquals(player.Area, startArea))
                return;

            if (o.Type == ExpeditionLocker.TownLockerType)
            {
                if (TownStashStates is null
                    || QuestObjectTypes.Find(o.Type) is not { } stashInfo
                    || !QuestObject.CanSerialize(stashInfo.Components, true))
                    continue;

                uint id = player.TakeObjectId();
                string? model = string.IsNullOrEmpty(o.Model) || o.Model == stashInfo.AnimatedModel ? null : o.Model;
                var blob = new QuestObject(o.X, o.Y, stashInfo.Components, o.Rotation,
                    !float.IsFinite(o.Z) ? null : o.Z, model)
                {
                    StateMachine = TownStashStates.Set("interactable", 0),
                    InteractionFlags = 1,
                    Scale = float.IsFinite(o.Scale) && o.Scale > 0f ? o.Scale : 1f,
                    Flipped = o.Mirrored,
                }.Blob();
                bool sent;
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    sent = await SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(o.Type), blob),
                        $"0x02bb Expedition TownStash 0x{id:x} at ({o.X}, {o.Y})",
                        wake: true, awaitBirth: false);
                }
                finally { Program.ViewOf.Value = prevView; }
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, startArea)) return;
                if (sent)
                {
                    int size = Math.Max(0, stashInfo.Size);
                    state.StashId = id;
                    state.StashAt = (o.X, o.Y);
                    state.StashSize = size;
                    if (player.Instance is { } inst)
                        inst.ContentState[TownStashStateKeyPrefix + player.Id] = $"{id},{o.X},{o.Y},{size}";
                }
                continue;
            }

            bool? show = o.Type switch
            {
                TownDoodadGwennenType => metGwennen,
                TownDoodadHagglerType => metHaggler,
                TownDoodadDealerType => metDealer,
                TownDoodadSagaType => metSaga,
                TownDoodadNoHagglerType => !metHaggler,
                TownDoodadNoDealerType => !metDealer,
                TownDoodadNoSagaType => !metSaga,
                _ => null,
            };
            if (show != true || QuestObjectTypes.Find(o.Type) is not { } info
                || !QuestObject.CanSerialize(info.Components, false))
                continue;

            uint doodadId = player.TakeObjectId();
            string? doodadModel = string.IsNullOrEmpty(o.Model) || o.Model == info.AnimatedModel ? null : o.Model;
            var doodadBlob = new QuestObject(o.X, o.Y, info.Components, o.Rotation,
                !float.IsFinite(o.Z) ? null : o.Z, doodadModel)
            {
                Scale = float.IsFinite(o.Scale) && o.Scale > 0f ? o.Scale : 1f,
                Flipped = o.Mirrored,
            }.Blob();
            var prev = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await SendWorldCreate(player, doodadId,
                    () => InstanceEntities.CreateObject(doodadId, InstanceEntities.ObjectTypeHash(o.Type), doodadBlob),
                    $"0x02bb {o.Type.Split('/')[^1]} 0x{doodadId:x} at ({o.X}, {o.Y})",
                    wake: true, awaitBirth: false);
            }
            finally { Program.ViewOf.Value = prev; }
        }
    }

    uint? HideoutLockerOf(Player player)
    {
        if (_hideouts.TryGetValue(player.Area, out var state) && state.Locker != 0)
            return state.Locker;
        foreach (var (id, entry) in player.HideoutEditor.All())
        {
            if (entry.Key == "expedition-locker")
            {
                _hideouts.GetOrCreateValue(player.Area).Locker = id;
                return id;
            }
        }
        return null;
    }

    static bool IsExpeditionLockerDoodad(Player player, uint targetId)
    {
        lock (player.HideoutDoodads)
        {
            if (player.HideoutDoodads.TryGetValue(targetId, out var doodad)
                && (doodad.Type == ExpeditionLocker.HideoutLockerType || doodad.Type == ExpeditionLocker.TownLockerType))
                return true;
        }
        return false;
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        var encounter = new ExpeditionEncounter();
        module.Lifetime.Own(encounter);
        module.Lifetime.Own(MonsterModEffects.HandOverMore([Stat.MapRunicMonsterLifePlusPctFinal],
            [Stat.MapRunicMonsterDamagePlusPctFinal]));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        // Keep death-only Expedition zombie skills (CGEExpeditionZombie 5722, GSExpeditionZombieOnDeath 12055) out of
        // live monster/summon attack kits; their rigs lack SpellAreaOfEffect and death triggers handle them.
        module.Lifetime.Own(MonsterKitHooks.AddEffectFilter((_, effect, _) => effect is not (5722 or 12055)));
        encounter.ObstructedAreaBlasted += async ctx =>
        {
            await ExpeditionSubareas.OnDetonationBlast(ctx.Player, ctx.BlastCell.X, ctx.BlastCell.Y, ctx.BlastRadius);
            await ExpeditionBosses.OnDetonationBlast(ctx.Player, ctx.BlastCell.X, ctx.BlastCell.Y, ctx.BlastRadius);
        };
        encounter.ExplosiveDetonated += async (player, x, y, radius) =>
        {
            await ExpeditionSubareas.OnDetonationBlast(player, x, y, radius);
            await ExpeditionBosses.OnDetonationBlast(player, x, y, radius);
        };
        string id = module.Manifest.Id;
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Expedition/", StringComparison.Ordinal)
            || npc.Id.StartsWith("Metadata/Monsters/LeagueExpedition/NPC/", StringComparison.Ordinal)));
        GameEvents.ExtraTownNpcs.Add(id, ExtraTownNpcs);
        GameEvents.MapOpening.Add(id, Opening);
        InstanceEvents.TerrainPluginStates.Add(id, PlanTerrain);
        GameEvents.AreaRuleset.Add(id, encounter.HeaderRuleset);
        GameEvents.BeforeEnterMessages.Add(id, encounter.EntryRecords);
        GameEvents.AreaQuestFlags.Add(id, encounter.QuestFlags);
        GameEvents.AreaGenerated.Add(id, player => encounter.OnAreaGenerated(module.Log, player));
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            await SpawnTownPropsAsync(player);
            await ExpeditionVendor.OnPlayerEnteredAsync(player);
            await encounter.OnPlayerEntered(module.Log, player);
        });
        GameEvents.AreaTick.Add(id, encounter.TickFor);
        GameEvents.MapRewardRequirement.Add(id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteExpedition && encounter.MeetsMapRewardRequirement(player));
        GameEvents.Kill.Add(id, encounter.OnKill);
        GameEvents.Drops.Add(id, encounter.Drops);
        GameEvents.GroundItemPreparing.Add(id, ExpeditionLogbooks.Prepare);
        GameEvents.ChestsOpened.Add(id, encounter.OpenNear);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, encounter.RulesetAction);

        ExpeditionLogbookRun.Register(module);
        ExpeditionSubareas.Register(module);
        ExpeditionLore.Register(module);
        ExpeditionBosses.Register(module);

        // Hideout Expedition Locker station (Metadata/MiscellaneousObjects/Expedition/ExpeditionStash_Hideout).
        GameEvents.HideoutReady.Add(id, async player =>
        {
            if (await WorldOf(PlayerOf(player)).SpawnHideoutStation(
                    HideoutSlot.Small3, ExpeditionLocker.HideoutLockerType, "expedition-locker", "Expedition Locker") is { } lockerId)
                _hideouts.GetOrCreateValue(player.Area).Locker = lockerId;
        });

        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (ResolveTownProp(player) is { StashId: not 0 } townProp && use.TargetId == townProp.StashId)
            {
                if (await WalkUpToTownStashAsync(player, townProp.StashAt, townProp.StashSize, at))
                {
                    var request = NpcDialogue.ForOption(player) with { Action = player.ActionCount };
                    await ExpeditionLocker.SyncBalancesAsync(player);
                    await ModuleWorld.OpenWindow(player, ExpeditionLocker.LockerWindow,
                        InstanceWaypoints.OpenUi(InstanceWaypoints.ExpeditionLockerUi),
                        "0x007b open native Expedition Locker (0x3c)", request);
                }
                return true;
            }
            if ((HideoutLockerOf(player) is uint locker && use.TargetId == locker) || IsExpeditionLockerDoodad(player, use.TargetId))
            {
                var world = WorldOf(player);
                if (await world.WalkUpToStation(use.TargetId, at))
                {
                    var request = NpcDialogue.ForOption(player) with { Action = player.ActionCount };
                    await ExpeditionLocker.SyncBalancesAsync(player);
                    await ModuleWorld.OpenWindow(player, ExpeditionLocker.LockerWindow,
                        InstanceWaypoints.OpenUi(InstanceWaypoints.ExpeditionLockerUi),
                        "0x007b open native Expedition Locker (0x3c)", request);
                }
                return true;
            }
            return await encounter.OnUse(player, use, at);
        });

        // Expedition Locker (row 69), Map slot (row 41), & Rog Deal slot (row 42) inventory rules, quick-moves, and stash affinity.
        GameEvents.InventoryRefusal.Add(id, ExpeditionLocker.Refusal);
        GameEvents.InventoryPick.Add(id, (player, pick) => Task.FromResult(ExpeditionLocker.RefusedPick(module, player, pick)));
        GameEvents.InventoryPlace.Add(id, (player, place) => ExpeditionLocker.HandlePlaceAsync(module, player, place));
        GameEvents.InventoryItemAction.Add(id, (player, action) => ExpeditionLocker.HandleItemActionAsync(module, player, action));
        GameEvents.RowHoldsItems.Add(id, (player, row) =>
            row == ExpeditionLocker.DealRow
            || (row == ExpeditionLocker.LockerRow && player.ModuleWindow != ExpeditionLocker.LockerWindow)
            || (row == ExpeditionLocker.MapMissionRow && player.ModuleWindow != ExpeditionLocker.MapWindow));
        GameEvents.LockerAffinityStore.Add(id, ExpeditionLocker.StoreFromAffinityAsync);
        GameEvents.Packet(InstanceItems.ExpeditionLockerMoveId).Add(id, (player, bytes) => ExpeditionLocker.HandleLockerMoveAsync(module, player, bytes));
        GameEvents.Packet(InstanceItems.ExpeditionMapMoveId).Add(id, (player, bytes) => ExpeditionLocker.HandleMapMoveAsync(module, player, bytes));
        module.Lifetime.Own(new Cleanup(() =>
        {
            ExpeditionVendor.ClearAll();
            _hideouts.Clear();
            _townProps.Clear();
        }));

        // Expedition NPC services (Tujen, Gwennen, Rog, Dannig).
        GameEvents.NpcOption.Add(id, async talk =>
        {
            var world = WorldOf(talk.Player);
            switch (talk.Category)
            {
                case "OpenExpeditionStorage":
                    await world.NpcClose("0x0084 close NPC dialogue for Expedition Locker");
                    await ExpeditionLocker.SyncBalancesAsync(talk.Player);
                    await world.OpenWindow(ExpeditionLocker.LockerWindow, InstanceWaypoints.ExpeditionLockerUi,
                        $"0x007b open Expedition Locker from {talk.Npc} (0x3c)");
                    return true;
                case "OpenExpeditionMap":
                    await world.NpcClose("0x0084 close NPC dialogue for Expedition Map");
                    await world.OpenWindow(ExpeditionLocker.MapWindow, InstanceWaypoints.ExpeditionMapUi,
                        $"0x007b open Expedition Map from {talk.Npc} (0x3b)");
                    return true;
                case "BuyExpeditionItems":
                {
                    SpawnedNpc? npc;
                    var dialogue = NpcDialogue.ForOption(talk.Player);
                    ExpeditionVendor.ActiveVendorShop? previous;
                    lock (talk.Player.Npcs)
                    {
                        if (!dialogue.Current()) return true;
                        npc = talk.Player.Npcs.GetValueOrDefault(dialogue.Id);
                        previous = ExpeditionVendor.GetActiveShop(talk.Player);
                    }
                    if (npc is null || ExpeditionVendor.KindOf(npc.Npc.Id) is not { } kind) return false;
                    // Duplicate NPCTalk#2635 lacks the LeagueFlagsSet=[1096] column that #2636 has; ensure gambling after
                    // ExpeditionTutorialCongrats (2411) completes expedition_tutorial (LQF 1096).
                    if (kind == ExpeditionVendor.VendorKind.Gwennen
                        && talk.Player.Character.HasQuestFlag("ExpeditionTutorialCongrats")
                        && !talk.Player.Character.HasLeagueQuestFlag(ExpeditionTutorialCompleteLqf))
                        await SetLeagueQuestFlags(talk.Player, [ExpeditionTutorialCompleteLqf]);
                    await ExpeditionVendor.OpenAsync(dialogue, npc, kind, previous);
                    return true;
                }
                default:
                    return false;
            }
        });

        GameEvents.PlayerLeaving.Add(id, async (player, why) =>
        {
            if (player.Closed)
            {
                _townProps.Remove(player);
                player.Instance?.ContentState.TryRemove(TownStashStateKeyPrefix + player.Id, out _);
            }
            await ExpeditionVendor.OnPlayerLeavingAsync(player);
            await encounter.OnPlayerLeaving(module.Log, player, why);
        });
        GameEvents.TransferResolved.Add(id, (player, transfer, result) =>
        {
            _ = transfer;
            if (result.Ok || player.Closed)
            {
                _townProps.Remove(player);
                player.Instance?.ContentState.TryRemove(TownStashStateKeyPrefix + player.Id, out _);
            }
            return Task.CompletedTask;
        });

        GameEvents.NpcDialogueClosing.Add(id, player =>
        {
            ExpeditionVendor.Clear(player);
            return Task.CompletedTask;
        });

        // Expedition vendor purchase, refresh (0x0171), Tujen haggle (0x0177), and Rog crafting deal (0x00da) packets.
        GameEvents.Packet(InstanceNpcs.BuyId).Add(id, ExpeditionVendor.HandleBuyAsync);
        GameEvents.Packet(InstanceNpcs.CtrlBuyId).Add(id, ExpeditionVendor.HandleCtrlBuyAsync);
        GameEvents.Packet(InstanceItems.ExpeditionVendorRefreshId).Add(id, ExpeditionVendor.HandleRefreshPacketAsync);
        GameEvents.Packet(InstanceExpedition.HaggleOfferId).Add(id, ExpeditionTujen.HandleHaggleOfferAsync);
        GameEvents.Packet(InstanceExpedition.RogDealDecisionId).Add(id, ExpeditionRog.HandleDealDecisionAsync);
        GameEvents.Command(id, "expedition_refresh", "/expedition_refresh (refresh the open Expedition vendor's stock using 1 faction refresh currency)",
            async (player, _) =>
            {
                if (!await ExpeditionVendor.RefreshActiveShopAsync(player))
                    await Send(player, InstanceChat.ChatLine("Open Tujen, Gwennen, Rog, or Dannig's shop first."), "0x0017 expedition refresh no shop");
            });
    }

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && request.Opening is { } opening && opening.Area.UsesAtlas
            && MapDevices.IsRandomLeagueMapArea(opening.Area.Hash16)
            && ExpeditionTables.PluginId is not null && ExpeditionTables.RulesetRow is not null && ExpeditionLogbooks.Ready) request.HandledContent.Add("Expedition");
    }

    internal const int ExpeditionTutorialCompleteLqf = 1096;

    static bool NeedsExpeditionIntro(AreaStatsRequest request)
    {
        if (string.IsNullOrEmpty(request.Character)) return false;
        try
        {
            var online = InGame.Keys.FirstOrDefault(p => !p.Closed
                && string.Equals(CharacterName(p), request.Character, StringComparison.OrdinalIgnoreCase));
            if (online is not null)
                return !online.Character.HasLeagueQuestFlag(ExpeditionTutorialCompleteLqf);
            if (CharacterSaves.AccountOf(request.Character) is { } account)
                return !AccountStash.For(AccountStash.Key(account, request.League), request.HardMode ? HardModeItems : Items)
                    .LeagueQuestFlags.Contains(ExpeditionTutorialCompleteLqf);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        // Logbook areas (WA 1810..1824, including RandomContentLogbook) emit their 0x086a Logbook plugin state
        // exclusively via ExpeditionLogbookRun / AtlasAnomalies — never as a regular map encounter.
        if (ExpeditionLogbookRun.IsLogbookAreaHash(request.Area))
            return null;
        if (request.Map?.ContentData is { } cd
            && cd.TryGetValue(ExpeditionLogbookRun.ContentKeyLogbook, out string? flag) && flag == "1")
            return null;
        if (ExpeditionTables.AreaId(request.Area) is not { } area
            || !AllowsRandomLeagueEncounters(request.Area, area, request.Map))
            return null;
        int? introFaction = request.Map is null && area == "2_6_2" && NeedsExpeditionIntro(request)
            ? 0 : null;
        // The plugin state is part of the level cache key, so the roll must repeat for one area seed: derive it from the
        // area's population seed (as Delirium and Incursion do) instead of Random.Shared.
        var rollRng = new Random(AreaPopulation.PopulationSeed(request.Area, request.Seed) ^ 0x45787065);
        return ExpeditionEncounter.PluginStates(area, rollRng, request.AreaStats, request.HardMode, introFaction);
    }
}
