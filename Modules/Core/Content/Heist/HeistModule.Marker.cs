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
    // used, wherever that is. The record is the character's, not the connection's (each area is a connection of its own), and the
    // object is the owner's own view (ViewOf): nothing of it is left in the area's records to come back for anyone.
    const string MarkerType = "Metadata/Terrain/Leagues/Heist/Objects/CoinPortal";
    static readonly uint MarkerTypeHash = InstanceEntities.ObjectTypeHash(MarkerType);
    sealed record Marker(ushort Area, ulong Instance, int X, int Y, ushort Harbour)
    {
        public (Player Player, uint Id, byte Machine, StateMachineData States)? Shown { get; set; }
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Marker> MarkerPortals = new(StringComparer.OrdinalIgnoreCase);

    static bool Here(Marker marker, Player player) =>
        marker.Area == player.Layout.Hash && marker.Instance == player.InstanceNumber;

    static async Task<bool> ShowMarkerPortal(Player player, Marker marker, bool opening)
    {
        var info = QuestObjectTypes.Find(MarkerType);
        var typeRow = ObjectTypes.All().FirstOrDefault(t => t.Type == MarkerType);
        if (info is null || typeRow.Type is null || !QuestObject.CanSerialize(info.Components, true)
            || ObjectTypes.StateMachine(typeRow.Row, ObjectTypes.SharedStates()) is not { } states
            || info.Components.ToList().IndexOf("StateMachine") is not (>= 0 and var machine)) return false;
        var open = states.Set("open", opening ? 0 : 1);
        uint id = player.Instance.World.TakeObjectId();
        var obj = new QuestObject(marker.X, marker.Y, info.Components) { StateMachine = open, InteractionFlags = 1 };
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, MarkerTypeHash, obj.Blob()),
                $"0x02bb Rogue's Marker portal 0x{id:x} at ({marker.X}, {marker.Y})", wake: true, awaitBirth: false)) return false;
        }
        finally { Program.ViewOf.Value = previousView; }
        marker.Shown = (player, id, (byte)machine, open);
        return true;
    }

    static async Task OpenMarkerPortal(Player player, int x, int y, ushort harbour)
    {
        await CloseMarkerPortal(player);
        if (player.Layout.Walkable?.Invoke(x, y) == false) (x, y) = player.Layout.Near((x, y));
        var marker = new Marker(player.Layout.Hash, player.InstanceNumber, x, y, harbour);
        MarkerPortals[CharacterName(player)] = marker;
        await ShowMarkerPortal(player, marker, opening: true);
    }

    // The next marker closes the last one wherever it stands: in front of the player it plays its closing, elsewhere
    // only the record goes (nobody else was shown it, and the owner's view of that area went with the owner).
    static async Task CloseMarkerPortal(Player player)
    {
        if (!MarkerPortals.TryRemove(CharacterName(player), out var marker)
            || marker.Shown is not var (viewer, id, machine, states) || viewer != player
            || player.Closed || player.LeavingArea || !Here(marker, player)) return;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, machine, states.Set("open", 2)),
                $"0x02bc Rogue's Marker portal 0x{id:x} closed");
            RemoveAfterDelay(player, id, 1.5, $"0x02bd remove Rogue's Marker portal 0x{id:x}");
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // Back in the town or hideout instance it was opened in, the owner finds an unused portal standing.
    static async Task ShowStandingMarkerPortal(Player player)
    {
        if (MarkerPortals.TryGetValue(CharacterName(player), out var marker) && Here(marker, player))
            await ShowMarkerPortal(player, marker, opening: false);
    }

    static async Task<bool> UseMarkerPortal(Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (!MarkerPortals.TryGetValue(CharacterName(player), out var marker)
            || marker.Shown is not var (viewer, id, _, _) || viewer != player || id != use.TargetId) return false;
        if (player.PlayerLife == 0 || player.LeavingArea || player.PendingTransfer is not null) return true;
        if (!await WorldOf(player).WalkUpTo(marker.X, marker.Y, 10, at)) return true;
        if (!MarkerPortals.TryGetValue(CharacterName(player), out var still) || !ReferenceEquals(still, marker) || player.PendingTransfer is not null) return true;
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

        await PlayerOf(player).Send(InstanceItems.ItemUsed(item.Item.TypeHash, invId, item.Id), "0x0263 Rogue's Marker used");

        // CurrencyItems: "Creates a portal to the Rogue Harbour from a Town or Hideout". It opens beside the player, as a
        // Portal Scroll's, and replaces the one an earlier marker opened here. It looks like the client's own marker portal
        // (Heist/Objects/CoinPortal.ot).
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } harbour && player.Layout.Hash != harbour)
        {
            var (px, py) = player.Walk.Position(AreaTime(player));
            var (x, y) = player.Layout.Walkable is { } walkable && walkable(px + 3, py) ? (px + 3, py) : (px, py);
            await OpenMarkerPortal(player, x, y, harbour);
            module.Log($"{PlayerOf(player).Character} used Rogue's Marker: portal to the Rogue Harbour");
        }
        return true;
    }
}
