using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Breach;

/// <summary>
/// Breach ("Keepers of the Flame" / Brequel) as a LocalExile module: map Unstable Breaches (<see cref="BreachEncounter"/>),
/// Monastery of the Keepers hub &amp; quests (<see cref="BreachHub"/>), Hiveblood resource (<see cref="BreachHiveblood"/>),
/// Wombgift Locker (<see cref="BreachLocker"/>), and the Genesis Tree (<see cref="BreachGenesisTree"/>).
/// Listing this module in a league's <c>modules.json</c> enables it.
/// </summary>
public sealed class BreachModule : IModule
{
    readonly BreachWorldHost _world = new();

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    /// <summary>This module's game data, built when it loads (before the Gateway listens). Tests that use the module call
    /// it once.</summary>
    public static void LoadData()
    {
        BreachTables.LoadGameData();
        BreachHiveblood.LoadGameData();
        BreachLocker.LoadGameData();
        BreachHub.LoadGameData();
        BreachGenesisTree.LoadGameData();
        BreachFlesh.LoadGameData();
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;

        // Wire framework item fields & cross-subsystem delegates cleanly for hot-reload.
        BreachGenesisTree.AttachFruitComponent = static (item, level) => item with { BrequelFruitLevel = level };
        BreachGenesisTree.ReadFruitLevel = static item => item.BrequelFruitLevel is uint l ? (int)l : null;
        BreachGenesisTree.MarkFoulbornItem = static item => item with { Foulborn = true };
        BreachTables.AwardHiveblood = static (player, amount) => BreachHiveblood.AwardAsync(player, amount);
        BreachTables.CreateWombgift = BreachGenesisTree.CreateWombgift;
        GameEvents.VendorRecipe.Add(id, BreachGenesisTree.VendorWombgifts);

        module.Lifetime.Own(new Cleanup(() =>
        {
            BreachHub.Clear();
            BreachGenesisTree.Clear();
            BreachGenesisTree.AttachFruitComponent = null;
            BreachGenesisTree.ReadFruitLevel = null;
            BreachGenesisTree.MarkFoulbornItem = null;
            BreachTables.AwardHiveblood = null;
            BreachTables.CreateWombgift = null;
        }));

        // Map Unstable Breaches, Established Hives, Hive Fortresses, Wild/Pinnacle Bosses, Atlas & Scarabs.
        _world.Register(module);

        // Guarantee the first Established Hive in Act 6 Mud Flats (2_6_4) until ChayulaCompletedTutorialEncounter (LQF 694).
        GameHooks.AreaStatsComposed.Add(id, BreachHub.PlanTerrainStats);

        // Flesh of Xesht: a Breach unique into its alternate form.
        BreachFlesh.Register(id);

        // Hiveblood & Genesis Tree state MUST be sent BEFORE 0x0021 EnterArea so the client's
        // BrequelSkillTreeCanvas::OnInstanceChanged finds BrequelTreePassives* already allocated.
        GameEvents.BeforeEnterMessages.Add(id, player =>
        [
            BreachHiveblood.EnterMessage(player),
            BreachGenesisTree.EnterMessage(player),
        ]);
        GameEvents.PlayerEntered.Add(id, player => BreachHub.OnPlayerEnteredAsync(module, player));
        // "Fertilising the Genesis Tree"'s counter (0x02d4) from the start of every area, not only after a Wombgift.
        GameEvents.PlayerEntered.Add(id, player => BreachHiveblood.SyncTreeFedAsync(player));
        module.Lifetime.Own(GameEvents.PlayerLeaving.Add(id, BreachHub.OnPlayerLeavingAsync));
        module.Lifetime.Own(GameEvents.TransferResolved.Add(id, BreachHub.OnTransferResolvedAsync));
        GameEvents.AreaTick.Add(id, _ => (player, _) => BreachHub.TickAsync(player));

        // Monastery of the Keepers World panel pin (0x0182) and /monastery (command 69).
        GameEvents.Packet(InstanceWaypoints.VisitChayulaHubId).Add(id, async (player, _) =>
        {
            await BreachHub.VisitMonasteryAsync(player, "World panel Monastery of the Keepers pin");
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToBrequelHubCommand) return false;
            await BreachHub.VisitMonasteryAsync(player, "/monastery");
            return true;
        });

        // Monastery of the Keepers, Hideout Wombgift Locker, Ailith / Dreamer dialogue & quests.
        GameEvents.AreaQuestFlags.Add(id, BreachHub.AreaQuestFlags);
        GameEvents.HideoutReady.Add(id, player => BreachHub.OnHideoutReadyAsync(module, player));
        GameEvents.ObjectUse.Add(id, (player, use, at) => BreachHub.OnObjectUseAsync(module, player, use, at));
        GameEvents.NpcUsesLeagueFlags.Add(id, BreachHub.UsesLeagueFlags);
        GameEvents.NpcOptionPicked.Add(id, (player, talk) => BreachHub.OnNpcOptionPickedAsync(module, player, talk));
        GameEvents.NpcTalkScript.Add(id, BreachHub.OnNpcTalkScriptAsync);
        GameEvents.MessagesHandled.Add(id, async (player, ids) =>
        {
            if (ids.Contains(InstanceItems.PlaceItemId) || ids.Contains(InstanceItems.PickUpItemId))
                await BreachHub.SyncBodyPartQuestFlagsAsync(player);
        });

        // Wombgift Locker (BrequelStorage1, row 101): account+league shared migration, 0x00c0 items, drag/drop, stash affinity & 0x010d Ctrl+click.
        GameEvents.InventoryItems.Add(id, (player, row) =>
            row == BreachLocker.LockerRow ? BreachLocker.Items(player) : null);
        GameEvents.InventoryPick.Add(id, BreachLocker.HandlePickUpAsync);
        GameEvents.InventoryPlace.Add(id, BreachLocker.HandlePlaceAsync);
        GameEvents.InventoryItemAction.Add(id, BreachLocker.HandleItemActionAsync);
        GameEvents.InventoryRefusal.Add(id, BreachLocker.Refusal);
        GameEvents.LockerAffinityStore.Add(id, BreachLocker.StoreFromAffinityAsync);
        GameEvents.Packet(InstanceBrequel.LockerMoveId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceBrequel.LockerMoveLength) return false;
            return await BreachLocker.QuickMoveAsync(module, player, InstanceBrequel.ReadLockerMove(bytes));
        });

        // Genesis Tree C→S packets: allocate (0x02d0), refund (0x02d1), fertilise Wombgift (0x02d3).
        // The Genesis Tree's Wombgift picker requests the selected Breach-affinity stash tab (and its hidden pages)
        // through the normal 0x00c7 request while the tree window is open (the stash panel itself is closed then).
        GameEvents.Packet(InstanceStash.RequestTabId).Add(id, async (player, bytes) =>
        {
            if (player.ModuleWindow != BreachHub.TreeWindow) return false;
            var (tab, kind) = InstanceStash.ReadRequestTab(bytes);
            if (kind != InstanceStash.Personal || !BreachGenesisTree.IsTreeStashTab(player, tab)) return false;
            await SendStashTab(player, tab, kind, allowWhenPanelClosed: true, rememberTab: false);
            return true;
        });

        GameEvents.Packet(InstanceBrequel.AllocateNodeId).Add(id, (player, bytes) =>
            BreachGenesisTree.HandleAllocatePacketAsync(module, player, bytes));
        GameEvents.Packet(InstanceBrequel.RefundNodeId).Add(id, (player, bytes) =>
            BreachGenesisTree.HandleRefundPacketAsync(module, player, bytes));
        GameEvents.Packet(InstanceBrequel.FertiliseWombgiftId).Add(id, (player, bytes) =>
            BreachGenesisTree.HandleFertilisePacketAsync(module, player, bytes));
    }
}
