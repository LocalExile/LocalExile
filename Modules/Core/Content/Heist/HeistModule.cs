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
    const string HeistCoinId = "Metadata/Items/Heist/HeistCoin";
    const string NpcPrefix = "Metadata/NPC/League/Heist/";

    // The scripts of the Rogue Harbour's dialogue rows (client.db NPCTalk):
    //   Adiyah, "Prepare Heist":        FinishNPCChat(); SendOpenScreen( HeistMission )
    //   Adiyah, "Prepare Grand Heist":  SendOpenScreen( HeistBlueprint, 3, -1 )
    //   each rogue, "Show Inventory":   FinishNPCChat(); SendOpenScreen( HeistNPCInventory, n ), n = 0..8
    // The arguments are the message's first two u32 (a negative one as the client writes it).
    [GeneratedRegex(@"SendOpenScreen\(\s*(\w+)\s*(?:,\s*(-?\d+)\s*)?(?:,\s*(-?\d+)\s*)?\)")]
    private static partial Regex OpenScreen();

    sealed class State { public uint Locker; }
    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    // Key by GameArea (plus HideoutEditor fallback) so re-entering, guest visits, and module reloads resolve the locker.
    readonly ConditionalWeakTable<GameArea, State> _states = new();
    readonly HeistMissionController _missions = new();

    uint? LockerOf(Player player)
    {
        if (_states.TryGetValue(player.Area, out var state) && state.Locker != 0)
            return state.Locker;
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

    public static void LoadData() => HeistTables.LoadGameData();

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(() =>
        {
            _states.Clear();
            _missions.Clear();
        }));

        GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) => npc.Id.StartsWith(NpcPrefix, StringComparison.Ordinal));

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
            bool isLocker = LockerOf(player) is uint locker && use.TargetId == locker;
            if (!isLocker)
            {
                lock (player.HideoutDoodads)
                    isLocker = player.HideoutDoodads.TryGetValue(use.TargetId, out var doodad)
                        && (doodad.Type == LockerType || doodad.Type == "Metadata/MiscellaneousObjects/Heist/HeistStash");
            }
            if (!isLocker) return false;
            var world = WorldOf(player);
            if (await world.WalkUpToStation(use.TargetId, at))
                await world.OpenWindow("heist", InstanceWaypoints.HeistLockerUi, "0x007b open native Heist Locker (HeistStashOpen)");
            return true;
        });

        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (HeistTables.IsRogueHarbour(player.Layout.Id))
            {
                await HeistProgress.EnsureRogueUnlocks(player);
                await HeistProgress.SendState(player, reason: "entered Rogue Harbour");
            }
            else if (HeistTables.IsMissionArea(player.Layout.Id, player.Layout.Hash))
            {
                await _missions.OnPlayerEntered(player);
            }
        });

        GameEvents.AreaTick.Add(id, start =>
            HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash) ? _missions.OnTick : null);

        GameEvents.InventoryRefusal.Add(id, HeistPlanning.Refusal);
        GameEvents.InventoryPlace.Add(id, (player, place) => Task.FromResult(HeistLocker.RefusedPlace(module, player, place)));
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
            if (talk.Category == "EndlessHeistContracts")
            {
                WorldOf(talk.Player).NpcEndTalk();
                await talk.ModPlayer.Tell("Adiyah's contract shop requires HeistContract item support and the unported HeistPlugin terrain generator.");
                return true;
            }

            if (talk.Category == "OpenHeistNPCBlueprint")
            {
                SpawnedNpc? npc;
                lock (talk.Player.Npcs) npc = talk.Player.Npcs.GetValueOrDefault(talk.Player.TalkingTo);
                byte revealerRow = npc is not null && HeistTables.RevealerByNpcRow.TryGetValue(npc.Npc.Row, out byte rev) ? rev : (byte)0;
                WorldOf(talk.Player).NpcEndTalk();
                await HeistProgress.SendState(talk.Player, reason: "open reveal blueprint screen");
                await talk.ModPlayer.Send(
                    InstanceWaypoints.OpenUi(HeistPlanning.BlueprintUi, revealerRow, unchecked((uint)-1)),
                    $"0x007b open HeistBlueprint reveal ({talk.Npc}: revealer {revealerRow}, NPCTalk {talk.Row})");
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
            WorldOf(talk.Player).NpcEndTalk();
            await HeistProgress.SendState(talk.Player, reason: $"open {screen}");
            await talk.ModPlayer.Send(InstanceWaypoints.OpenUi(ui, Argument(call.Groups[2]), Argument(call.Groups[3])),
                $"0x007b open {screen} ({talk.Npc}: \"{talk.Option}\", NPCTalk {talk.Row})");
            return true;
        });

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
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null) return;
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.HeistVisitedHub))
        {
            await PlayerOf(player).Tell("Use a Rogue's Marker in a town or hideout (Act 6+) to unlock the Rogue Harbour.");
            return;
        }
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } harbour && player.Layout.Hash != harbour)
            await ChangeArea(player, new PendingTransfer(harbour, 0, false, AtSpawn: true), why);
    }

    static async Task<bool> UseHeistCoin(IModuleContext module, Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (!type.Id.Equals(HeistCoinId, StringComparison.Ordinal)) return false;
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0) return true;
        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return true;

        bool inTownOrHideout = WaypointCatalog.Areas.Find(player.Layout.Hash) is { IsTown: true }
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
            await ChangeArea(player, new PendingTransfer(harbour, 0, false, AtSpawn: true), "Rogue's Marker to Rogue Harbour");
        }
        return true;
    }
}
