using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>ClientStrings 313, 5318: generated loot is contraband until its carrier takes an extraction point.
/// HeistExtraction releases the reserved target with the owner's mission progress.</summary>
static class HeistContraband
{
    static readonly byte[] Bags = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor];

    public static void Register(string id, HeistMissionController missions)
    {
        // InstanceGround prepares only new drops, never an item a player carried in and put down.
        GameEvents.GroundItemPreparing.Add(id, (p, item) =>
            !item.Stolen && HeistTables.MissionAreaHashes.Contains(p.Layout.Hash) && HeistTrip.Current(p) is not null
            && ItemsFor(p).ByHash(item.TypeHash) is { Quest: null, Class: not ItemDrops.GoldClass }
                ? item.WithStolen(true) : item);
        GameEvents.InventoryRefusal.Add(id, (_, row, item) =>
            item.Stolen && !Bags.Contains(row) ? "Contraband must remain in your inventory." : null);

        // An escape route and the main staircase both lead out of the wing. A boss gate stays in it.
        GameEvents.LocalGateUsed.Add(id, p =>
        {
            if (p.PlayerLife == 0 || p.Closed || p.LeavingArea || HeistTrip.Current(p) is not { } run
                || HeistTrip.WingAt(p) is not null) return Task.CompletedTask;
            HeistExtraction.SecureTargets(p, run);
            return Settle(p, escape: true);
        });
        // Retail: the owner's death in a wing in lockdown loses the contraband; before lockdown, or outside a wing,
        // it drops and can be taken again.
        GameEvents.PlayerDied.Add(id, (p, _) => Lose(p, HeistExtraction.LockedDownAtDeath(p, missions)));
        GameEvents.PlayerLeaving.Add(id, (p, why) => why == "disconnected" ? Lose(p) : Task.CompletedTask);
        GameEvents.TransferResolved.Add(id, (p, _, result) =>
            result.Ok || p.Closed || Volatile.Read(ref p.PendingCharacterSelectExit) ? Lose(p) : Task.CompletedTask);

        // An unclean shutdown skips the departure events. Never restore a saved mark as secure loot
        // or drop it into the next area. A local wing gate does not raise PlayerEntered.
        GameEvents.PlayerEntered.Add(id, p => Settle(p, escape: false, recovery: true));
    }

    static Task Lose(Player p, IReadOnlyList<HeistContractPlan>? lockedDown = null) =>
        p.Instance is not null && HeistTrip.Current(p) is not null
            ? Settle(p, escape: false, lockedDown: lockedDown) : Task.CompletedTask;

    // `lockedDown`: the wings this death loses (HeistExtraction.Forfeit marks the same wings lost). Their claimed
    // targets and the unclaimed contraband vanish; another wing's target falls with its claim.
    static async Task Settle(Player p, bool escape, bool recovery = false,
        IReadOnlyList<HeistContractPlan>? lockedDown = null)
    {
        var items = ItemsOf(p);
        if (!items.AnyOwnedItem(static item => item.Stolen)) return;
        IReadOnlyList<(byte Row, InventoryItem Item)> changed = [];
        Saves.Atomically(() =>
        {
            var carrying = from row in Bags
                           from it in items.Items(row)
                           where it.Item.Stolen && (!escape || it.Item.Reservation is null)
                           select (row, it.Id);
            if (!escape)
            {
                changed = items.RemoveMany([.. carrying], includeReserved: true);
                return;
            }
            List<(byte, InventoryItem)> secured = [];
            foreach (var (row, id) in carrying)
                if (items.ChangeUnsaved(row, id, item => item.WithStolen(false)) is { } it)
                    secured.Add((row, it));
            if (secured.Count > 0) items.SaveUnsaved();
            changed = secured;
        });

        // Publish only after the inventory save commits, and on the area rather than the departing
        // connection. The party sees one shared drop even when the carrier has already disconnected.
        if (!escape && !recovery)
        {
            var (x, y) = p.Walk.Position(AreaTime(p));
            foreach (var (_, it) in changed)
            {
                // Unless this death loses its wing, a target not yet secured falls with the rest and keeps its
                // claim, so picking it up again still counts for extraction. A quest target is its owner's alone, so
                // it is not dropped for the area.
                if (it.Item.Reservation is { } claim
                    && (HeistExtraction.RestoreSecuredChoice(p, claim) || QuestFlagsOf(p, it.Item) is not null)) continue;
                if (lockedDown is { Count: > 0 } && (it.Item.Reservation is not { } owned
                    || lockedDown.Any(w => HeistExtraction.Claims(p, w, owned)))) continue;
                var ground = new WorldItemObject(x, y, it.Item) { PlayerDropped = true };
                uint id = p.Instance.Ground.Redrop(ground, p, shared: true, allocation: null);
                var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
                    GroundBlob(p, id, ground, justDropped: true), headerU32: uint.MaxValue);
                p.Area.Delta.Add(id, create, $"Heist contraband dropped 0x{id:x}", AreaDelta.Kind.Create);
                p.Area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id));
            }
        }
        if (p.Closed || p.LeavingArea) return;
        foreach (var row in changed.GroupBy(c => c.Row))
            await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                [.. row.Select(c => c.Item.Id)], escape ? [.. row.Select(c => c.Item)] : []),
                $"Heist contraband {(escape ? "secured" : "lost")} {row.Count()} items in row {row.Key}");
    }
}
