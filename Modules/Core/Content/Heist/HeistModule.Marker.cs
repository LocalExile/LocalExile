using GameServer.Core;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

// Rogue's Marker: the currency that opens a portal from a town or hideout to the Rogue Harbour.
public sealed partial class HeistModule
{
    const string HeistCoinId = "Metadata/Items/Heist/HeistCoin";

    // The portal a Rogue's Marker opened (one per character, as a Portal Scroll's): retail's own Heist/Objects/CoinPortal
    // (AdiyahPortal/rig.ao). Unlike a map portal it does not face the camera: it keeps its unturned facing, like the
    // harbour's mission portal, and its Render lifts the "The Rogue Harbour" label (display_text_area HeistHub) to
    // selection_height_override 300. Shared state open = 0 plays its opening (animation 2) into the idle loop, 1 stands
    // open at once, 2 closes it (CoinPortal.ot). It stands in its town or hideout until it is used or the next marker is
    // used, wherever that is. The object is the owner's own view (ViewOf): nothing of it is left in the area's records to
    // come back for anyone.
    //
    // The record lives in the town or hideout instance's ContentState ("x,y,harbour,viewer,id"), keyed by character, so
    // a module reload keeps a standing portal working. A logout forgets it, and a server restart drops the instance with
    // it: after a relog or a restart there is no portal (the marker that opened it stays spent).
    const string MarkerType = "Metadata/Terrain/Leagues/Heist/Objects/CoinPortal";
    static readonly uint MarkerTypeHash = InstanceEntities.ObjectTypeHash(MarkerType);
    // The closing (townportalclose) runs 1433 ms in AdiyahPortal/rig.amd, as the harbour's mission portal's does.
    const double MarkerCloseSeconds = 1.433;

    sealed record MarkerData(IReadOnlyList<string> Components, byte Machine, StateMachineData States);
    // Null when the client data lacks the type: no marker is then used up.
    static readonly Lazy<MarkerData?> MarkerTypeData = new(() =>
    {
        var info = QuestObjectTypes.Find(MarkerType);
        var typeRow = ObjectTypes.All().FirstOrDefault(t => t.Type == MarkerType);
        if (info is null || typeRow.Type is null || !QuestObject.CanSerialize(info.Components, true)
            || ObjectTypes.StateMachine(typeRow.Row, ObjectTypes.SharedStates()) is not { } states
            || info.Components.ToList().IndexOf("StateMachine") is not (>= 0 and var machine)) return null;
        return new MarkerData(info.Components, (byte)machine, states);
    });

    sealed record Marker(InstanceState Instance, int X, int Y, ushort Harbour, uint Viewer, uint Id);

    static string MarkerKey(Player player) => $"Heist.marker.{Saves.SaveNames.Key(CharacterName(player))}";

    static Marker? MarkerIn(InstanceState instance, string key) =>
        instance.ContentState.TryGetValue(key, out var value) && value.Split(',') is [var x, var y, var h, var v, var i]
        && int.TryParse(x, out int px) && int.TryParse(y, out int py) && ushort.TryParse(h, out var harbour)
        && uint.TryParse(v, out var viewer) && uint.TryParse(i, out var id)
            ? new Marker(instance, px, py, harbour, viewer, id) : null;

    static void Remember(Marker m, string key) =>
        m.Instance.ContentState[key] = $"{m.X},{m.Y},{m.Harbour},{m.Viewer},{m.Id}";

    // The owner's marker portal in the instance they stand in, as this connection shows it.
    static Marker? MarkerHere(Player player) =>
        MarkerIn(player.Instance, MarkerKey(player)) is { } m && m.Viewer == player.Id ? m : null;

    static async Task<uint?> ShowMarkerPortal(Player player, MarkerData data, int x, int y, bool opening)
    {
        uint id = player.Instance.World.TakeObjectId();
        var obj = new QuestObject(x, y, data.Components) { StateMachine = data.States.Set("open", opening ? 0 : 1), InteractionFlags = 1 };
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            return await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, MarkerTypeHash, obj.Blob()),
                $"0x02bb Rogue's Marker portal 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false) ? id : null;
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // Opens the character's new marker portal here, closing the last one wherever it stands. False when nothing opened.
    static async Task<bool> OpenMarkerPortal(Player player, int x, int y, ushort harbour)
    {
        if (MarkerTypeData.Value is not { } data) return false;
        await CloseMarkerPortal(player);
        if (player.Layout.Walkable?.Invoke(x, y) == false) (x, y) = player.Layout.Near((x, y));
        if (await ShowMarkerPortal(player, data, x, y, opening: true) is not { } id) return false;
        Remember(new Marker(player.Instance, x, y, harbour, player.Id, id), MarkerKey(player));
        return true;
    }

    // In front of the player it plays its closing; elsewhere only the record goes (nobody else was shown it, and the
    // owner's view of that area went with the owner).
    static async Task CloseMarkerPortal(Player player)
    {
        string key = MarkerKey(player);
        foreach (var instance in Program.Instances.Snapshot())
            if (instance != player.Instance) instance.ContentState.TryRemove(key, out _);
        var here = MarkerHere(player);
        player.Instance.ContentState.TryRemove(key, out _);
        if (here is null || MarkerTypeData.Value is not { } data || player.Closed || player.LeavingArea) return;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await SendWorldRecord(player, here.Id, InstanceEntities.StateMachineUpdate(here.Id, data.Machine, data.States.Set("open", 2)),
                $"0x02bc Rogue's Marker portal 0x{here.Id:x} closed");
            RemoveAfterDelay(player, here.Id, MarkerCloseSeconds, $"0x02bd remove Rogue's Marker portal 0x{here.Id:x}");
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // Back in the town or hideout instance it was opened in, the owner finds an unused portal standing.
    static async Task ShowStandingMarkerPortal(Player player)
    {
        string key = MarkerKey(player);
        if (MarkerIn(player.Instance, key) is not { } m || MarkerTypeData.Value is not { } data) return;
        if (await ShowMarkerPortal(player, data, m.X, m.Y, opening: false) is { } id)
            Remember(m with { Viewer = player.Id, Id = id }, key);
    }

    static Task ForgetMarkerPortal(Player player)
    {
        string key = MarkerKey(player);
        foreach (var instance in Program.Instances.Snapshot()) instance.ContentState.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    static async Task<bool> UseMarkerPortal(Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (MarkerHere(player) is not { } marker || marker.Id != use.TargetId) return false;
        if (player.PlayerLife == 0 || player.LeavingArea || player.PendingTransfer is not null) return true;
        if (!await WorldOf(player).WalkUpTo(marker.X, marker.Y, 10, at)) return true;
        if (MarkerHere(player) != marker || player.PendingTransfer is not null) return true;
        // Going through closes it (like a Portal Scroll's way back being used): it plays its closing and is forgotten.
        await CloseMarkerPortal(player);
        await ChangeArea(player, new PendingTransfer(marker.Harbour, 0, false, AtSpawn: true)
        {
            TransitionType = InstanceTransfer.TransitionMapPortal,
        }, "Rogue's Marker portal");
        return true;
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

        // CurrencyItems: "Creates a portal to the Rogue Harbour from a Town or Hideout". It opens beside the player, as a
        // Portal Scroll's, and replaces the one an earlier marker opened. The marker is spent only once its portal stands.
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } harbour || player.Layout.Hash == harbour) return true;
        var (px, py) = player.Walk.Position(AreaTime(player));
        var (x, y) = player.Layout.Walkable is { } walkable && walkable(px + 3, py) ? (px + 3, py) : (px, py);
        if (!await OpenMarkerPortal(player, x, y, harbour))
        {
            module.Log($"{PlayerOf(player).Character}: Rogue's Marker portal could not be created; the marker is kept");
            return true;
        }

        var items = ItemsOf(player);
        PlayerInventories.Consumption? consumed = null;
        Saves.Atomically(() => consumed = items.ConsumeOne(row, item.Id));
        if (consumed is null)
        {
            await CloseMarkerPortal(player);
            return true;
        }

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

        await PlayerOf(player).Send(InstanceItems.ItemUsed(item.Item.TypeHash, invId, item.Id), "0x0263 Rogue's Marker used");
        module.Log($"{PlayerOf(player).Character} used Rogue's Marker: portal to the Rogue Harbour");
        return true;
    }
}
