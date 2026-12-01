using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition: map encounters (<see cref="ExpeditionEncounter"/>), Expedition Locker (<c>ExpeditionStorage1</c> row 69,
/// <see cref="ExpeditionLocker"/>), Dannig's Expedition Map screen (<c>0x3b</c>), and Expedition vendor shops for Tujen,
/// Gwennen, Rog, and Dannig (<see cref="ExpeditionVendor"/>).
/// </summary>
public sealed class ExpeditionModule : IModule
{
    sealed class HideoutState { public uint Locker; }
    sealed class VendorCleanup : IDisposable { public void Dispose() => ExpeditionVendor.ClearAll(); }
    readonly ConditionalWeakTable<GameArea, HideoutState> _hideouts = new();

    /// <summary>This module's game data, built when it loads.</summary>
    public static void LoadData()
    {
        ExpeditionTables.LoadGameData();
        ExpeditionLogbooks.LoadData();
        ExpeditionLocker.LoadGameData();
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
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        string id = module.Manifest.Id;
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Expedition/", StringComparison.Ordinal)
            || npc.Id.StartsWith("Metadata/Monsters/LeagueExpedition/NPC/", StringComparison.Ordinal)));
        GameEvents.MapOpening.Add(id, Opening);
        InstanceEvents.TerrainPluginStates.Add(id, PlanTerrain);
        GameEvents.AreaRuleset.Add(id, encounter.HeaderRuleset);
        GameEvents.BeforeEnterMessages.Add(id, encounter.EntryRecords);
        GameEvents.AreaQuestFlags.Add(id, encounter.QuestFlags);
        GameEvents.AreaGenerated.Add(id, player => encounter.OnAreaGenerated(module.Log, player));
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            await ExpeditionLocker.SyncBalancesAsync(player);
            await encounter.OnPlayerEntered(module.Log, player);
        });
        GameEvents.PlayerLeaving.Add(id, (player, why) =>
        {
            ExpeditionVendor.Clear(player);
            return encounter.OnPlayerLeaving(module.Log, player, why);
        });
        GameEvents.AreaTick.Add(id, encounter.TickFor);
        GameEvents.Kill.Add(id, encounter.OnKill);
        GameEvents.Drops.Add(id, encounter.Drops);
        GameEvents.GroundItemPreparing.Add(id, ExpeditionLogbooks.Prepare);
        GameEvents.ChestsOpened.Add(id, encounter.OpenNear);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, encounter.RulesetAction);

        // Hideout Expedition Locker station (Metadata/MiscellaneousObjects/Expedition/ExpeditionStash_Hideout).
        GameEvents.HideoutReady.Add(id, async player =>
        {
            if (await WorldOf(PlayerOf(player)).SpawnHideoutStation(
                    HideoutSlot.Small3, ExpeditionLocker.HideoutLockerType, "expedition-locker", "Expedition Locker") is { } lockerId)
                _hideouts.GetOrCreateValue(player.Area).Locker = lockerId;
        });

        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if ((HideoutLockerOf(player) is uint locker && use.TargetId == locker) || IsExpeditionLockerDoodad(player, use.TargetId))
            {
                var world = WorldOf(player);
                if (await world.WalkUpToStation(use.TargetId, at))
                {
                    await ExpeditionLocker.SyncBalancesAsync(player);
                    await world.OpenWindow(ExpeditionLocker.LockerWindow, InstanceWaypoints.ExpeditionLockerUi,
                        "0x007b open native Expedition Locker (0x3c)");
                }
                return true;
            }
            return await encounter.OnUse(player, use, at);
        });

        // Expedition Locker (row 69) & Expedition Map slot (row 41) inventory rules, quick-moves, and stash affinity.
        GameEvents.InventoryRefusal.Add(id, ExpeditionLocker.Refusal);
        GameEvents.InventoryPick.Add(id, (player, pick) => Task.FromResult(ExpeditionLocker.RefusedPick(module, player, pick)));
        GameEvents.InventoryPlace.Add(id, (player, place) => Task.FromResult(ExpeditionLocker.RefusedPlace(module, player, place)));
        GameEvents.LockerAffinityStore.Add(id, ExpeditionLocker.StoreFromAffinityAsync);
        GameEvents.Packet(InstanceItems.ExpeditionLockerMoveId).Add(id, (player, bytes) => ExpeditionLocker.HandleLockerMoveAsync(module, player, bytes));
        GameEvents.Packet(InstanceItems.ExpeditionMapMoveId).Add(id, (player, bytes) => ExpeditionLocker.HandleMapMoveAsync(module, player, bytes));
        module.Lifetime.Own(new VendorCleanup());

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
                    lock (talk.Player.Npcs) npc = talk.Player.Npcs.GetValueOrDefault(talk.Player.TalkingTo);
                    if (npc is null || ExpeditionVendor.KindOf(npc.Npc.Id) is not { } kind) return false;
                    await ExpeditionVendor.OpenAsync(talk.Player, talk.Player.TalkingTo, npc, kind);
                    return true;
                }
                default:
                    return false;
            }
        });

        GameEvents.NpcDialogueClosing.Add(id, player =>
        {
            ExpeditionVendor.Clear(player);
            return Task.CompletedTask;
        });

        // Expedition vendor purchase & refresh packets (handled only when an Expedition vendor window is open).
        GameEvents.Packet(InstanceNpcs.BuyId).Add(id, ExpeditionVendor.HandleBuyAsync);
        GameEvents.Packet(InstanceNpcs.CtrlBuyId).Add(id, ExpeditionVendor.HandleCtrlBuyAsync);
        GameEvents.Packet(InstanceItems.ExpeditionVendorRerollId).Add(id, ExpeditionVendor.HandleRerollPacketAsync);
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

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request) =>
        ExpeditionTables.AreaId(request.Area) is { } area
            && AllowsRandomLeagueEncounters(request.Area, area, request.Map)
            ? ExpeditionEncounter.PluginStates(area, Random.Shared, request.AreaStats, request.HardMode) : null;
}
