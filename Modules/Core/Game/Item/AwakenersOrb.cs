using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // C→S 0x73: an item used on two others. The Awakener's Orb is the only one (CurrencyUseType 4): the first item clicked
    // gives its influence and is destroyed, the second is reforged (InfluencedItems.Awaken). Refused as 0x71 refuses: the
    // currency in a public stash tab, locked mercenary gear, a worn item (ItemErrorItemEquipped), a mirrored or corrupted
    // one; the orb, the donor and the target are spent and saved together (ItemMoves.UseConsuming).
    public static async Task UseItemOnTwo(Player player, InstanceItems.UseItemOnTwo use, string hex)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var items = ItemsOf(player);
        var stash = StashOf(player);
        var (usedSpot, used) = Locate(items, stash, use.InventoryId, use.ItemId);
        var (donorSpot, donor) = Locate(items, stash, use.FirstInventoryId, use.FirstId);
        var (targetSpot, target) = Locate(items, stash, use.SecondInventoryId, use.SecondId);
        var type = used is null ? null : ItemsFor(player).ByHash(used.Item.TypeHash);
        string what = $"{type?.Name ?? "item"} ({use.ItemId}) from item {use.FirstId} onto item {use.SecondId}";
        void Refused(string why) => Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0073 {what}: refused, {why}");
        if (used is null || donor is null || target is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0073 {what}: no such item: {hex}");
            return;
        }
        if ((usedSpot.Tab is not null || donorSpot.Tab is not null || targetSpot.Tab is not null) && !StashItemsUsable(player))
        {
            Refused("the stash is closed or the guild stash may not be used");
            return;
        }
        if (type is not { Id: InfluencedItems.AwakenersOrb })
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0073 {what}: not handled: {hex}");
            return;
        }
        if (usedSpot.Tab is int publicTab && stash.IsPublic(publicTab))
        {
            Refused($"the currency is in public stash tab {publicTab}");
            return;
        }
        foreach (var (spot, item) in new[] { (usedSpot, used), (donorSpot, donor), (targetSpot, target) })
            if (spot.Tab is null && GameEvents.HoldsItems(player, spot.Row))
            {
                Refused($"row {spot.Row} keeps item {item.Id}");
                return;
            }
        foreach (var (spot, item) in new[] { (donorSpot, donor), (targetSpot, target) })
        {
            if (item.Item.MercenaryLocked || spot.Tab is null && spot.Row == PlayerInventories.MercenaryTemporary)
            {
                Refused($"item {item.Id} is locked mercenary gear");
                return;
            }
            ushort? error = RefusedOnWorn(player, used.Item, spot) ? InstanceItems.ItemErrorItemEquipped
                : item.Item.Mirrored ? InstanceItems.ItemErrorItemMirrored
                : ItemModStats.IsLockedByCorruption(item.Item, ItemsFor(player).Mods) ? InstanceItems.ItemErrorTargetCorrupted : null;
            if (error is ushort code)
            {
                Refused($"item {item.Id} is {(code == InstanceItems.ItemErrorItemEquipped ? "equipped" : item.Item.Mirrored ? "mirrored" : "corrupted")}");
                await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, code);
                return;
            }
        }
        // The donor is destroyed: a gem or jewel in its sockets would go with it, and what the game does with them is not
        // known (neither the client nor Craft of Exile says), so such a donor is refused (a local rule).
        if (donor.Item.Sockets.Any(s => s.Gem is not null))
        {
            Refused($"item {donor.Id} has something socketed");
            return;
        }
        if ((GameEvents.FirstCurrencyRefusal(player, donor.Item, used.Item.TypeHash)
            ?? GameEvents.FirstCurrencyRefusal(player, target.Item, used.Item.TypeHash)) is { } objection)
        {
            Refused(objection);
            return;
        }
        // A Hinekora's Lock on the target: its seed decides the result, and the lock is spent with the orb.
        bool foreseeing = target.Item.Foreseeing;
        var random = foreseeing ? ItemRolls.ForeseeRandom(target.Item, used.Item.TypeHash) : AreaRng(player);
        if (InfluencedItems.Awaken(ItemsFor(player), RollsFor(player), donor.Item, target.Item, random, out string refusal) is not { } result)
        {
            Refused(refusal);
            return;
        }
        result = GameEvents.ResolveCurrencyCrafted(player, target.Item, result, used.Item.TypeHash, random, used.Item, preview: false);
        if (foreseeing)
        {
            player.ForesightRequest = null;
            result = ItemRolls.ClearForesee(result);
        }
        if (ItemMoves.UseConsuming(items, stash, usedSpot, donorSpot, targetSpot, result) is not var (left, _, changed))
        {
            Refused("an item is gone or offered in a trade");
            return;
        }
        // One 0xbf per place, the ids it lost and the items it has now; the client needs the currency removed and added
        // again for its smaller stack.
        var places = new List<(ItemMoves.Spot Spot, List<uint> Gone, List<InventoryItem> Now, List<string> What)>();
        void Change(ItemMoves.Spot spot, uint gone, InventoryItem? now, string change)
        {
            int at = places.FindIndex(p => p.Spot.Tab == spot.Tab && (spot.Tab is not null || p.Spot.Row == spot.Row));
            if (at < 0)
            {
                places.Add((spot, [], [], []));
                at = places.Count - 1;
            }
            var place = places[at];
            place.Gone.Add(gone);
            if (now is not null) place.Now.Add(now);
            place.What.Add(change);
        }
        Change(usedSpot, used.Id, left, $"{type.Name} used" + (left is null ? ", stack gone" : $", {left.Item.StackSize} left"));
        Change(donorSpot, donor.Id, null, $"item {donor.Id} destroyed");
        Change(targetSpot, target.Id, changed, $"item {target.Id} awakened");
        foreach (var place in places)
            await SendItemPlace(player, items, stash, place.Spot, place.Gone, place.Now, string.Join(", ", place.What));
        await SendCurrencyUsed(player, stash, usedSpot, targetSpot, changed, used.Item.TypeHash, type.Name);
        await CheckCraftingAchievements(player, type.Id, target.Item, changed.Item);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0073 {what}: {changed.Item.Influences}; "
            + string.Join("; ", changed.Item.Mods.Select(ItemsFor(player).Mods.Describe)));
    }
}
