using GameServer.Core;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>
/// Heist module: hideout Heist Locker, Rogue Harbour native screens (<c>0x34</c>–<c>0x37</c>),
/// blueprint reveal/crew/confirm &amp; contract signing handlers (<c>0x279</c>, <c>0x27d</c>–<c>0x27f</c>), S→C <c>0x27c</c>
/// rogue state, and alert/lockdown mission controller (<c>0x164</c>, <c>0x163</c> type 8).
/// </summary>
public sealed partial class HeistModule : IModule
{
    const string LockerType = "Metadata/MiscellaneousObjects/Heist/HeistStash_Hideout";
    const string TableType = "Metadata/Terrain/Leagues/Heist/Objects/HeistBlueprint";
    static readonly uint TableHash = InstanceEntities.ObjectTypeHash(TableType);
    const string HubLockerType = "Metadata/MiscellaneousObjects/Heist/HeistStash";
    const string HubLockerModel = "Metadata/Terrain/Doodads/Leagues/Heist/HeistStash.ao";
    static readonly (int X, int Y, float Rotation) HubLockerFallback = (275, 354, 0f);
    static readonly uint HubLockerTypeHash = InstanceEntities.ObjectTypeHash(HubLockerType);
    const string HeistCoinId = "Metadata/Items/Heist/HeistCoin";
    const string NpcPrefix = "Metadata/NPC/League/Heist/";
    internal static byte HubRules { get; private set; }
    static byte Rule(string name) => checked((byte)ClientTables.Table("Rulesets").Single(r => r.Text("Id") == name).Index);

    // Mirror the three-visitor fallback in 0x14168ff70. A shared Harbour keeps
    // the same visitors across reconnects. Recruitment uses league flags.
    static byte[] Visitors(uint seed)
    {
        var rows = ClientTables.Table("HeistDoodadNPCs").Select(r => r.IntOrNull("BetrayalTargetsKey"))
            .OfType<int>().Where(row => row > 0).Distinct().Select(row => checked((byte)row)).ToArray();
        new Random(unchecked((int)seed)).Shuffle(rows);
        return [.. rows.Take(3).Order()];
    }

    // The scripts of the Rogue Harbour's dialogue rows (client.db NPCTalk):
    //   Adiyah, "Prepare Heist":        FinishNPCChat(); SendOpenScreen( HeistMission )
    //   Adiyah, "Prepare Grand Heist":  SendOpenScreen( HeistBlueprint, 3, -1 )
    //   each rogue, "Show Inventory":   FinishNPCChat(); SendOpenScreen( HeistNPCInventory, n ), n = 0..8
    // The arguments are the message's first two u32 (a negative one as the client writes it).
    [GeneratedRegex(@"SendOpenScreen\(\s*(\w+)\s*(?:,\s*(-?\d+)\s*)?(?:,\s*(-?\d+)\s*)?\)")]
    private static partial Regex OpenScreen();

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Locker;
        public uint Table;
        public (int X, int Y) TableAt;
        public (int X, int Y)? LockerAt;
        public int LockerReach;
    }
    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    // Key by GameArea (plus HideoutEditor / Rogue Harbour object fallback) so re-entering, guest visits, and module reloads resolve the locker.
    readonly ConditionalWeakTable<GameArea, State> _states = new();
    readonly HeistMissionController _missions = new();

    uint? LockerOf(Player player)
    {
        if (_states.TryGetValue(player.Area, out var state) && state.Locker != 0)
            return state.Locker;
        if (HeistTables.IsRogueHarbour(player.Layout.Id))
        {
            var existing = player.Area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == HubLockerTypeHash);
            if (existing.Id != 0)
            {
                var (x, y, _, _, _) = HubLockerPlacement(player);
                var s = _states.GetOrCreateValue(player.Area);
                s.Locker = existing.Id;
                s.LockerAt = (x, y);
                s.LockerReach = (QuestObjectTypes.Find(HubLockerType)?.Size ?? 4) + 2;
                return existing.Id;
            }
            return null;
        }
        foreach (var (id, entry) in player.HideoutEditor.All())
        {
            if (entry.Key == "heist-locker")
            {
                _states.GetOrCreateValue(player.Area).Locker = id;
                return id;
            }
        }
        return null;
    }

    static (int X, int Y, float Rotation, float? Z, string Model) HubLockerPlacement(Player player)
    {
        var obj = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == HubLockerType);
        return obj is not null
            ? (obj.X, obj.Y, obj.Rotation, obj.Z, string.IsNullOrEmpty(obj.Model) ? HubLockerModel : obj.Model)
            : (HubLockerFallback.X, HubLockerFallback.Y, HubLockerFallback.Rotation, null, HubLockerModel);
    }

    // The planning table is a server-only tile object, distinct from the surrounding room NPCs.
    static async Task SpawnTable(Player player, State state)
    {
        if (state.Table != 0 && player.Area.Objects.Has(state.Table)) return;
        var placement = player.Layout.Level?.TileQuestObjects.FirstOrDefault(o => o.Type == TableType);
        if (placement is null) return;
        state.TableAt = (placement.X, placement.Y);
        var existing = player.Area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == TableHash);
        if (existing.Id != 0)
        {
            state.Table = existing.Id;
            return;
        }
        var (x, y) = state.TableAt;
        var table = new QuestObject(x, y, ["Positioned", "BaseEvents", "Animated", "StateMachine", "InteractionAction"],
            placement.Rotation, placement.Z, string.IsNullOrEmpty(placement.Model) ? null : placement.Model)
        {
            StateMachine = new StateMachineData([1], 0, ["world_description_button"]),
            InteractionFlags = 1,
        };
        uint id = player.TakeObjectId();
        if (await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, TableHash, table.Blob()),
            $"0x02bb Heist planning table 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false))
            state.Table = id;
    }

    async Task SpawnRogueHarbourLocker(Player player)
    {
        var state = _states.GetOrCreateValue(player.Area);
        await state.Gate.WaitAsync();
        try
        {
            await SpawnTable(player, state);
            if (state.Locker != 0 && player.Area.Objects.Has(state.Locker)) return;
            var (x, y, rot, z, model) = HubLockerPlacement(player);
            var info = QuestObjectTypes.Find(HubLockerType);
            int reach = Math.Max(1, info?.Size ?? 4) + 2;
            var existing = player.Area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == HubLockerTypeHash);
            if (existing.Id != 0)
            {
                state.Locker = existing.Id;
                state.LockerAt = (x, y);
                state.LockerReach = reach;
                if (info?.Blocking == true) player.SetObjectBlocker(existing.Id, x, y, Math.Max(1, info.Size), info.ActorOrChest);
                return;
            }
            var typeRow = ObjectTypes.All().FirstOrDefault(t => t.Type == HubLockerType);
            if (info is null || typeRow.Type is null || !QuestObject.CanSerialize(info.Components, true)) return;
            var states = ObjectTypes.StateMachine(typeRow.Row, ObjectTypes.SharedStates());
            if (states is null) return;
            uint lockerId = player.TakeObjectId();
            var obj = new QuestObject(x, y, info.Components, rot, z, model == info.AnimatedModel ? null : model)
            {
                // HeistStash.ot: interactable = 0 enables targetable; interactable = 1 disables targetable.
                StateMachine = states.Set("interactable", 0),
            };
            byte[] packet = InstanceEntities.CreateObject(lockerId, HubLockerTypeHash, obj.Blob());
            if (!await SendWorldCreate(player, lockerId, () => packet,
                $"0x02bb Rogue Harbour Heist Locker 0x{lockerId:x} at ({x}, {y})", wake: true, awaitBirth: false))
                return;
            if (info.Blocking) player.SetObjectBlocker(lockerId, x, y, Math.Max(1, info.Size), info.ActorOrChest);
            state.Locker = lockerId;
            state.LockerAt = (x, y);
            state.LockerReach = reach;
        }
        finally { state.Gate.Release(); }
    }

    sealed class HarbourRogues : Quests.Act
    {
        public override int Number => 6;
        public override IReadOnlyList<Quests.Quest> Table { get; } = Rooms();

        static Quests.Quest[] Rooms()
        {
            var quest = new Quests.Quest("heist");
            var npcs = ClientTables.TableOrEmpty("NPCs");
            foreach (var rogue in HeistTables.Rogues)
                if (rogue.UnlockLeagueFlag is int flag && npcs.Row(rogue.NpcRow)?.Text("Id") is { } npc)
                    quest.Add(Quests.On.Npc("HeistHub", npc, null, shownByLeagueFlag: flag));
            return [quest];
        }
    }

    public static void LoadData() => HeistTables.LoadGameData();

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(Quests.Register(id, [new HarbourRogues()]));
        // The planning table's crew picker looks up the Harbour ruleset before
        // sending 0x027f. Without its NPC list the client crashes on selection.
        HubRules = Rule("HeistHubRules");
        byte contractRules = Rule("HeistContractRules");
        GameEvents.AreaRuleset.Add(id, p => HeistTables.IsRogueHarbour(p.Layout.Id)
            ? (HubRules, null)
            : HeistTables.IsMissionArea(p.Layout.Id, p.Layout.Hash) && HeistTrip.Plan(MapRunOf(p)) is not null
                ? (contractRules, null) : null);
        GameEvents.ItemCurrencyEffect.Add(id, HeistEnchantments.Effect);
        VendorStock.Provide(id, HeistStock.Whakano, HeistStock.Open);
        VendorStock.Provide(id, HeistStock.Adiyah, HeistStock.Open);
        module.Lifetime.Own(new Cleanup(() =>
        {
            _states.Clear();
            _missions.Clear();
            HeistJobs.Clear();
        }));

        GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) => npc.Id.StartsWith(NpcPrefix, StringComparison.Ordinal));
        // Kurai in Act 6 Lioneye's Watch (part2_beach_town.arm L157).
        GameEvents.ExtraTownNpcs.Add(id, player => player.Layout.Hash == StashCatalog.LioneyesWatchAct6
            ? TownNpcs.PlacementsFor(player, new TownNpcs.Line("Metadata/NPC/League/Heist/TheBossLioneyes", 240, 378, -0.853181f, Z: -310.462f))
            : []);

        GameEvents.Packet(InstanceWaypoints.VisitHeistHubId).Add(id, async (player, _) =>
        {
            await VisitRogueHarbour(player, "World panel Rogue Harbour pin");
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToHeistHubCommand) return false;
            await VisitRogueHarbour(player, "/heist");
            return true;
        });
        GameEvents.ItemUse.Add(id, (player, row, item, type) => UseHeistCoin(module, player, row, item, type));

        GameEvents.HideoutReady.Add(id, async player =>
        {
            if (!player.Character.LeagueQuestFlags.Contains(Quests.League.HeistFoundCoin)
                && !player.Character.LeagueQuestFlags.Contains(Quests.League.HeistVisitedHub))
                return;
            if (await WorldOf(PlayerOf(player)).SpawnHideoutStation(HideoutSlot.Small, LockerType, "heist-locker", "Heist Locker") is { } lockerId)
                _states.GetOrCreateValue(player.Area).Locker = lockerId;
        });

        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            // A hot reload leaves the world objects alive but replaces this module's lookup.
            if (HeistTables.IsRogueHarbour(player.Layout.Id) && (!_states.TryGetValue(player.Area, out var existing) || existing.Table == 0))
                await SpawnRogueHarbourLocker(player);
            if (_states.TryGetValue(player.Area, out var hub) && hub.Table != 0 && hub.Table == use.TargetId)
            {
                if (await WorldOf(player).WalkUpTo(hub.TableAt.X, hub.TableAt.Y, 10, at))
                {
                    await HeistProgress.SendState(player, reason: "planning table");
                    await HeistPlanning.Open(player, HeistPlanning.BlueprintUi, 1, uint.MaxValue,
                        "0x007b open Heist planning table");
                }
                return true;
            }
            bool isLocker = LockerOf(player) is uint locker && use.TargetId == locker;
            if (!isLocker)
            {
                lock (player.HideoutDoodads)
                    isLocker = player.HideoutDoodads.TryGetValue(use.TargetId, out var doodad)
                        && (doodad.Type == LockerType || doodad.Type == "Metadata/MiscellaneousObjects/Heist/HeistStash");
            }
            if (!isLocker) return false;
            var world = WorldOf(player);
            bool reached = _states.TryGetValue(player.Area, out var state) && state.LockerAt is { } pos
                ? await world.WalkUpTo(pos.X, pos.Y, state.LockerReach, at)
                : await world.WalkUpToStation(use.TargetId, at);
            if (reached)
                await world.OpenWindow(HeistLocker.LockerWindow, InstanceWaypoints.HeistLockerUi, "0x007b open native Heist Locker (HeistStashOpen)");
            return true;
        });

        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (HeistTables.IsRogueHarbour(player.Layout.Id))
            {
                await SpawnRogueHarbourLocker(player);
                await HeistProgress.EnsureRogueUnlocks(player);
                await HeistProgress.SendState(player, reason: "entered Rogue Harbour");
                await PlayerOf(player).Send(InstanceHeist.HubVisitors(HubRules, Visitors(player.Seed)), "Heist Harbour visitors");
            }
        });

        HeistQuest.Register(module, _missions);
        HeistQuest.RegisterArenas(module);
        GameEvents.Drops.Add(id, HeistRewards.MonsterLoot);
        HeistTrinket.Register(id);
        HeistAlertModifiers.Register(id);
        GameEvents.MonsterKilled.Add(id, _missions.OnMonsterKilled);
        HeistTrip.Register(module, _missions);
        HeistWingEncounter.Register(module, _missions, contractRules);
        GameEvents.AreaTick.Add(id, start =>
            HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash) ? _missions.OnTick : null);

        GameEvents.InventoryRefusal.Add(id, HeistPlanning.Refusal);
        GameEvents.InventoryPick.Add(id, (player, pick) => Task.FromResult(
            HeistPlanning.RefusedSlotPick(player, pick) || HeistLocker.RefusedPick(module, player, pick)));
        GameEvents.InventoryPlace.Add(id, (player, place) => Task.FromResult(
            HeistPlanning.RefusedSlotPlace(player, place) || HeistLocker.RefusedPlace(module, player, place)));
        GameEvents.InventoryItemAction.Add(id, (player, action) => Task.FromResult(
            HeistPlanning.RefusedSlotItemAction(player, action) || HeistLocker.RefusedItemAction(module, player, action)));
        GameEvents.LockerAffinityStore.Add(id, HeistLocker.StoreFromAffinityAsync);

        GameEvents.MessagesHandled.Add(id, async (player, ids) =>
        {
            if (!HeistTables.IsRogueHarbour(player.Layout.Id)) return;
            if (ids.Contains(InstanceItems.PlaceItemId) || ids.Contains(InstanceItems.PickUpItemId)
                || ids.Contains(InstanceItems.MissionSlotMoveId) || ids.Contains(InstanceHeist.LockerMoveId))
                await HeistProgress.SendState(player, reason: "inventory updated in Rogue Harbour");
        });

        GameEvents.NpcOption.Add(id, async talk =>
        {
            if (talk.Category == "OpenHeistNPCBlueprint")
            {
                SpawnedNpc? npc;
                lock (talk.Player.Npcs) npc = talk.Player.Npcs.GetValueOrDefault(talk.Player.TalkingTo);
                if (npc is null) return false;
                // HeistNPCBlueprintTypes selects planning (1), reveal (2) or departure (3).
                // The second argument is an NPCs row, not a HeistRevealingNPCs index.
                var mode = ClientTables.Table("HeistNPCBlueprintTypes").By("NPCsKey")[npc.Npc.Row]
                    .Select(r => r.Int("__col1")).FirstOrDefault();
                if (mode == 0) return false;
                await WorldOf(talk.Player).NpcClose("0x0084 close NPC dialogue for Heist screen");
                await HeistProgress.SendState(talk.Player, reason: "open blueprint screen");
                await HeistPlanning.Open(talk.Player, HeistPlanning.BlueprintUi, (uint)mode, (uint)npc.Npc.Row,
                    $"0x007b open HeistBlueprint ({talk.Npc}: mode {mode}, NPCTalk {talk.Row})");
                return true;
            }

            if (OpenScreen().Match(talk.Script) is not { Success: true } call) return false;
            string screen = call.Groups[1].Value;
            byte ui = screen switch
            {
                "HeistMission" => HeistPlanning.MissionUi,
                "HeistBlueprint" => HeistPlanning.BlueprintUi,
                "HeistNPCInventory" => HeistPlanning.NpcInventoryUi,
                _ => 0,
            };
            if (ui == 0) return false;
            await WorldOf(talk.Player).NpcClose("0x0084 close NPC dialogue for Heist screen");
            await HeistProgress.SendState(talk.Player, reason: $"open {screen}");
            await HeistPlanning.Open(talk.Player, ui, Argument(call.Groups[2]), Argument(call.Groups[3]),
                $"0x007b open {screen} ({talk.Npc}: \"{talk.Option}\", NPCTalk {talk.Row})");
            return true;
        });

        GameEvents.Packet(InstanceHeist.ContractMoveId).Add(id, HeistPlanning.QuickMove);
        GameEvents.Packet(InstanceHeist.BlueprintMoveId).Add(id, HeistPlanning.QuickMove);
        GameEvents.Packet(InstanceHeist.LockerMoveId).Add(id, (player, bytes) =>
            HeistLocker.HandleLockerMove(module, player, bytes));
        GameEvents.Packet(InstanceHeist.SignContractId).Add(id, (player, bytes) =>
            HeistPlanning.HandleSignContract(module, player, bytes));
        GameEvents.Packet(InstanceHeist.RevealBlueprintId).Add(id, (player, bytes) =>
            HeistPlanning.HandleRevealBlueprint(module, player, bytes));
        GameEvents.Packet(InstanceHeist.ConfirmBlueprintId).Add(id, (player, _) =>
            HeistPlanning.HandleConfirmBlueprint(module, player));
        GameEvents.Packet(InstanceHeist.SetBlueprintCrewId).Add(id, (player, bytes) =>
            HeistPlanning.HandleSetBlueprintCrew(module, player, bytes));
    }

    static uint Argument(Group g) => g.Success && int.TryParse(g.Value, out int v) ? unchecked((uint)v) : 0;

    static async Task VisitRogueHarbour(Player player, string why)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        if (HeistTrip.Current(player) is not null)
        {
            await PlayerOf(player).Tell("Use the portal at the entrance to leave this Heist.");
            return;
        }
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.HeistVisitedHub))
        {
            await PlayerOf(player).Tell("Use a Rogue's Marker in a town or hideout (Act 6+) to unlock the Rogue Harbour.");
            return;
        }
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } harbour && player.Layout.Hash != harbour)
            await ChangeArea(player, new PendingTransfer(harbour, 0, false, AtSpawn: true)
            {
                TransitionType = InstanceTransfer.TransitionWaypoint,
            }, why);
    }

    static async Task<bool> UseHeistCoin(IModuleContext module, Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (!type.Id.Equals(HeistCoinId, StringComparison.Ordinal)) return false;
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0) return true;
        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return true;

        bool inTownOrHideout = WaypointCatalog.Areas.IsTown(player.Layout.Hash)
            || HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        if (!inTownOrHideout)
        {
            await PlayerOf(player).Tell("Rogue's Markers can only be used in a town or hideout.");
            return true;
        }
        if (!ClientHasQuestFlag(player, "Visited-6_town")
            && !player.Character.LeagueQuestFlags.Contains(Quests.League.HeistVisitedHub))
        {
            await PlayerOf(player).Tell("You must reach Act 6 before travelling to the Rogue Harbour.");
            return true;
        }

        var items = ItemsOf(player);
        PlayerInventories.Consumption? consumed = null;
        Saves.Atomically(() => consumed = items.ConsumeOne(row, item.Id));
        if (consumed is null) return true;

        uint invId = PlayerInventories.InventoryId(row);
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(invId, items.NextRevision(row), [item.Id],
                consumed.Left is { } left ? [left] : []),
            "0x0013 consumed 1 Rogue's Marker");

        if (!ClientHasQuestFlag(player, Quests.UsedHeistCoin))
            await SetQuestFlags(player, [Quests.UsedHeistCoin]);
        var missing = new List<int>();
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.HeistFoundCoin))
            missing.Add(Quests.League.HeistFoundCoin);
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.HeistVisitedHub))
            missing.Add(Quests.League.HeistVisitedHub);
        if (missing.Count > 0)
            await SetLeagueQuestFlags(player, missing);

        if (AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } harbour && player.Layout.Hash != harbour)
        {
            module.Log($"{PlayerOf(player).Character} used Rogue's Marker -> Rogue Harbour");
            await ChangeArea(player, new PendingTransfer(harbour, 0, false, AtSpawn: true)
            {
                TransitionType = InstanceTransfer.TransitionTownPortal,
            }, "Rogue's Marker to Rogue Harbour");
        }
        return true;
    }
}
