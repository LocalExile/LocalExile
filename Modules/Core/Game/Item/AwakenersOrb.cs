using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // A two-item preview must never be visible to a one-item use. IDs can repeat across stash and inventory.
    static readonly RuleTable<Player, AwakenForesight> AwakenPreviews = new();

    internal sealed record AwakenForesight(ItemMoves.Spot CurrencySpot, Item Currency, ItemMoves.Spot DonorSpot,
        Item Donor, ItemMoves.Spot TargetSpot, Item Target, Item Preview)
    {
        public bool Matches(ItemMoves.Spot usedSpot, Item used, ItemMoves.Spot donorSpot, Item donor,
            ItemMoves.Spot targetSpot, Item target) =>
            usedSpot == CurrencySpot && donorSpot == DonorSpot && targetSpot == TargetSpot
            && ReferenceEquals(used, Currency) && ReferenceEquals(donor, Donor) && ReferenceEquals(target, Target);
    }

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
        if (AwakenRefusal(player, stash, usedSpot, used, donorSpot, donor, targetSpot, target) is var (why, code))
        {
            Refused(why);
            if (code is ushort error)
                await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, error);
            return;
        }
        // A Hinekora's Lock on the target: its seed decides the result, and the lock is spent with the orb. The use
        // commits the preview only while the orb, donor and locked target are all unchanged.
        bool foreseeing = target.Item.Foreseeing;
        var random = foreseeing ? ItemRolls.ForeseeRandom(target.Item, used.Item.TypeHash) : AreaRng(player);
        if (InfluencedItems.Awaken(ItemsFor(player), RollsFor(player), donor.Item, target.Item, random, out string refusal) is not { } result)
        {
            Refused(refusal);
            return;
        }
        result = foreseeing && AwakenPreviews.TryGetValue(player, out var preview)
            && preview.Matches(usedSpot, used.Item, donorSpot, donor.Item, targetSpot, target.Item)
            ? preview.Preview
            : GameEvents.ResolveCurrencyCrafted(player, target.Item, result, used.Item.TypeHash, random, used.Item,
                preview: false);
        if (foreseeing) result = ItemRolls.ClearForesee(result);

        // Shared stash contents may have changed during the roll. Recheck before consuming either item.
        bool Current(uint inventoryId, ItemMoves.Spot spot, Item expected) =>
            Locate(items, stash, inventoryId, spot.Id) is var (found, entry)
            && found == spot && ReferenceEquals(entry?.Item, expected);
        if (Saves.Atomically(() =>
                Current(use.InventoryId, usedSpot, used.Item) && Current(use.FirstInventoryId, donorSpot, donor.Item)
                && Current(use.SecondInventoryId, targetSpot, target.Item)
                    ? ItemMoves.UseConsuming(items, stash, usedSpot, donorSpot, targetSpot, result) : null)
            is not var (left, _, changed))
        {
            Refused("an item changed, is gone or is offered in a trade");
            return;
        }
        AwakenPreviews.Remove(player);
        if (foreseeing) player.ForesightRequest = null;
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

    /// <summary>Why an Awakener's Orb may not take this donor and target, and the client's item error if it has one;
    /// null when it may. Shared by the use (0x73) and its Hinekora's Lock preview (0x29e).</summary>
    static (string Why, ushort? Error)? AwakenRefusal(Player player, AccountStash stash, ItemMoves.Spot usedSpot,
        InventoryItem used, ItemMoves.Spot donorSpot, InventoryItem donor, ItemMoves.Spot targetSpot,
        InventoryItem target)
    {
        if (donorSpot == targetSpot || usedSpot == donorSpot || usedSpot == targetSpot)
            return ("the three items must be distinct", null);
        if (usedSpot.Tab is int publicTab && stash.IsPublic(publicTab))
            return ($"the currency is in public stash tab {publicTab}", null);
        foreach (var (spot, item) in new[] { (usedSpot, used), (donorSpot, donor), (targetSpot, target) })
            if (spot.Tab is null && GameEvents.HoldsItems(player, spot.Row))
                return ($"row {spot.Row} keeps item {item.Id}", null);
        foreach (var (spot, item) in new[] { (donorSpot, donor), (targetSpot, target) })
        {
            if (item.Item.MercenaryLocked || spot.Tab is null && spot.Row == PlayerInventories.MercenaryTemporary)
                return ($"item {item.Id} is locked mercenary gear", null);
            if (RefusedOnWorn(player, used.Item, spot))
                return ($"item {item.Id} is equipped", InstanceItems.ItemErrorItemEquipped);
            if (item.Item.Mirrored) return ($"item {item.Id} is mirrored", InstanceItems.ItemErrorItemMirrored);
            if (ItemModStats.IsLockedByCorruption(item.Item, ItemsFor(player).Mods))
                return ($"item {item.Id} is corrupted", InstanceItems.ItemErrorTargetCorrupted);
        }
        // The donor is destroyed: a gem or jewel in its sockets would go with it, and what the game does with them is
        // not known (neither the client nor Craft of Exile says), so such a donor is refused (a local rule).
        if (donor.Item.Sockets.Any(s => s.Gem is not null)) return ($"item {donor.Id} has something socketed", null);
        return (GameEvents.FirstItemUseRefusal(player, used.Item)
            ?? GameEvents.FirstCurrencyRefusal(player, donor.Item, used.Item.TypeHash)
            ?? GameEvents.FirstCurrencyRefusal(player, target.Item, used.Item.TypeHash)) is { } objection
            ? (objection, null) : null;
    }

    /// <summary>The Hinekora's Lock preview of an Awakener's Orb (C→S 0x29e names the donor first, the target second):
    /// the awakened target from its Lock seed, the item the use then commits; null when the use would be
    /// refused.</summary>
    static Item? AwakenPreview(Player player, AccountStash stash, ItemMoves.Spot usedSpot, InventoryItem used,
        ItemMoves.Spot donorSpot, InventoryItem donor, ItemMoves.Spot targetSpot, InventoryItem target)
    {
        if (!target.Item.Foreseeing) return null;
        if ((usedSpot.Tab is not null || donorSpot.Tab is not null || targetSpot.Tab is not null)
            && !StashItemsUsable(player)) return null;
        if (AwakenRefusal(player, stash, usedSpot, used, donorSpot, donor, targetSpot, target) is not null) return null;
        var random = ItemRolls.ForeseeRandom(target.Item, used.Item.TypeHash);
        if (InfluencedItems.Awaken(ItemsFor(player), RollsFor(player), donor.Item, target.Item, random, out _) is not
            { } result) return null;
        result = GameEvents.ResolveCurrencyCrafted(player, target.Item, result, used.Item.TypeHash, random, used.Item,
            preview: true);
        return ItemRolls.ClearForesee(result);
    }
}
