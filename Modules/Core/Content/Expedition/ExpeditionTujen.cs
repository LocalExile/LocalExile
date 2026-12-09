using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Tujen the Haggler (Faction 1 — Black Scythe Mercenaries): rich retail-like stock generation (PR #1949 3.29 parity:
/// no retired Incubators, Timeless Splinters, or Abyss Jewels) and full binary-verified haggle loop using
/// S→C <c>0x0176</c> (<c>TujenMoodBitmask</c>), C→S <c>0x0177</c> (<c>HaggleOffer</c>), and S→C <c>0x0178</c>
/// (<c>TujenHaggleOutcome</c>) paired with <c>0x00bf</c> shop price updates and <c>0x028a</c> artifact balances.
/// </summary>
public static class ExpeditionTujen
{
    public const int MaxSlots = 16;

    /// <summary>Persisted per-offer haggle state for a single item in Tujen's shop.</summary>
    public sealed record HaggleState(
        uint InitialPrice,
        uint CurrentPrice,
        uint TargetPrice,
        byte Patience,
        byte MaxPatience,
        byte Attempts,
        uint HighestRejectedOffer)
    {
        public byte MoodNibble => (byte)(Patience & 0x0f);
    }

    /// <summary>Outcome of evaluating a single player haggle offer against Tujen's hidden reservation price and patience.</summary>
    public readonly record struct HaggleEvaluation(
        byte Status,
        uint AcceptedOrCounterPrice,
        HaggleState NextState);

    /// <summary>Packs up to 16 Tujen haggle patience/mood 4-bit nibbles into the 64-bit <c>0x0176</c> bitmask.</summary>
    public static ulong BuildMoodBitmask(IEnumerable<(int SlotIndex, byte MoodNibble)> slots)
    {
        ulong mask = 0;
        foreach (var (slotIndex, nibble) in slots)
        {
            if (slotIndex is < 0 or >= MaxSlots) continue;
            int shift = slotIndex * 4;
            mask &= ~(0xful << shift);
            mask |= (ulong)(nibble & 0x0f) << shift;
        }
        return mask;
    }

    /// <summary>Creates a fresh hidden reservation price (~60%–75% of initial asking price) and patience budget (3–5).</summary>
    public static HaggleState CreateHaggleState(uint initialPrice, Random rng)
    {
        uint ask = Math.Max(1u, initialPrice);
        int pct = rng.Next(60, 76);
        uint target = Math.Max(1u, (uint)Math.Min(ask, Math.Max(1L, (ask * (long)pct + 50L) / 100L)));
        byte patience = (byte)rng.Next(3, 6);
        return new(ask, ask, target, patience, patience, 0, 0);
    }

    /// <summary>Evaluates a player's offered artifact count against Tujen's current asking price, hidden target, and patience.</summary>
    public static HaggleEvaluation EvaluateOffer(HaggleState state, uint rawOfferAmount, Random rng)
    {
        uint current = Math.Max(1u, state.CurrentPrice);
        uint initial = Math.Max(current, state.InitialPrice);
        uint target = Math.Clamp(state.TargetPrice, 1u, current);
        uint effectiveOffer = Math.Min(rawOfferAmount, current);

        // Immediate acceptance at or above hidden target or current asking price.
        if (effectiveOffer >= target || effectiveOffer >= current)
        {
            var accepted = state with { Attempts = (byte)Math.Min(255, state.Attempts + 1) };
            return new(InstanceExpedition.TujenHaggleAccepted, effectiveOffer, accepted);
        }

        // Small chance to accept when within ~3% of Tujen's hidden reservation price.
        uint grace = Math.Max(1u, (uint)(initial * 3L / 100L));
        if (effectiveOffer > 0 && (long)effectiveOffer + grace >= target && rng.Next(100) < 35)
        {
            var accepted = state with { Attempts = (byte)Math.Min(255, state.Attempts + 1) };
            return new(InstanceExpedition.TujenHaggleAccepted, effectiveOffer, accepted);
        }

        // Insultingly low offers (<20% of initial price on multi-artifact items, zero offers, or lowering below a
        // previously rejected offer) drain extra patience.
        bool insulting = effectiveOffer == 0
            || (initial >= 5 && effectiveOffer * 100L < initial * 20L)
            || (state.Attempts > 0 && effectiveOffer < state.HighestRejectedOffer);
        int loss = insulting ? 2 : 1;
        byte nextPatience = (byte)Math.Max(0, state.Patience - loss);
        byte nextAttempts = (byte)Math.Min(255, state.Attempts + 1);
        uint nextHighest = Math.Max(state.HighestRejectedOffer, effectiveOffer);

        // Patience exhausted -> Tujen refuses and withdraws the item from stock.
        if (nextPatience == 0)
        {
            var walked = state with
            {
                Patience = 0,
                Attempts = nextAttempts,
                HighestRejectedOffer = nextHighest,
            };
            return new(InstanceExpedition.TujenHaggleRefused, 0, walked);
        }

        // Offer too low to move the asking price, or already at Tujen's floor -> Retry / Same Offer (status = 1).
        bool tooLowToCounter = effectiveOffer * 100L < current * 35L
            || effectiveOffer <= state.HighestRejectedOffer
            || (long)current <= (long)target + 1L;
        if (tooLowToCounter)
        {
            var retry = state with
            {
                Patience = nextPatience,
                Attempts = nextAttempts,
                HighestRejectedOffer = nextHighest,
            };
            return new(InstanceExpedition.TujenHaggleRetry, current, retry);
        }

        // Counter-offer (status = 2): lower asking price partway toward max(target, effectiveOffer + 1).
        uint floor = Math.Max(target, effectiveOffer + 1);
        if (floor >= current)
        {
            var retry = state with
            {
                Patience = nextPatience,
                Attempts = nextAttempts,
                HighestRejectedOffer = nextHighest,
            };
            return new(InstanceExpedition.TujenHaggleRetry, current, retry);
        }

        uint gap = current - floor;
        double stepFraction = 0.35 + rng.NextDouble() * 0.25;
        uint drop = Math.Max(1u, (uint)Math.Round(gap * stepFraction));
        uint counterPrice = current > drop ? Math.Max(floor, current - drop) : floor;
        if (counterPrice >= current)
            counterPrice = current - 1;

        var countered = state with
        {
            CurrentPrice = counterPrice,
            Patience = nextPatience,
            Attempts = nextAttempts,
            HighestRejectedOffer = nextHighest,
        };
        return new(InstanceExpedition.TujenHaggleCounter, counterPrice, countered);
    }

    internal static async Task SendMoodBitmaskAsync(Player player, IEnumerable<(int SlotIndex, byte MoodNibble)> slots)
    {
        if (player.Closed || player.LeavingArea) return;
        ulong mask = BuildMoodBitmask(slots);
        await Send(player,
            InstanceExpedition.TujenMoodBitmask(mask),
            $"0x0176 Tujen mood bitmask 0x{mask:x16}");
    }

    /// <summary>Handles C→S <c>0x0177</c> (Tujen haggle offer): evaluates offer against hidden target &amp; patience,
    /// atomically delivers &amp; charges on Accept, sends counter-offer + updated shop price on Counter, resets slider on
    /// Retry, or removes item on Walk-Away.</summary>
    public static async Task<bool> HandleHaggleOfferAsync(Player player, byte[] bytes)
    {
        if (!ExpeditionVendor.CanTransact(player)) return false;
        if (!InstanceExpedition.TryReadHaggleOffer(bytes, out uint itemId, out _, out _, out uint offerAmount))
            return false;

        var active = ExpeditionVendor.GetActiveShop(player);
        if (active is null || active.Kind != ExpeditionVendor.VendorKind.Tujen) return false;

        await active.Gate.WaitAsync();
        try
        {
            if (!ExpeditionVendor.CanTransact(player) || !ReferenceEquals(ExpeditionVendor.GetActiveShop(player), active)) return true;
            if (!active.Offers.TryGetValue(itemId, out var slot)) return true;

            var invItem = slot.InvItem;
            var offer = slot.Offer;
            var bought = invItem.Item;
            var catalog = ItemsFor(player);
            var items = ItemsOf(player);
            ushort bitShift = (ushort)((Math.Clamp(offer.SlotIndex, 0, MaxSlots - 1)) * 4);

            if (bought.Price is not { Count: > 0 } prices)
                return true;

            uint currencyHash = prices[0].TypeHash;
            uint askingPrice = Math.Max(1u, prices[0].Amount);
            var haggle = offer.Haggle ?? CreateHaggleState(askingPrice, Random.Shared);
            if (haggle.CurrentPrice != askingPrice)
                haggle = haggle with { CurrentPrice = askingPrice, TargetPrice = Math.Min(haggle.TargetPrice, askingPrice) };

            uint effectiveOffer = Math.Min(offerAmount, haggle.CurrentPrice);

            // Check artifact affordability before consuming patience or mutating anything.
            if (effectiveOffer > 0 && ExpeditionLocker.AvailableCurrency(player, currencyHash) < effectiveOffer)
            {
                string currencyName = catalog.ByHash(currencyHash)?.Name ?? "Black Scythe Artifacts";
                await Send(player,
                    InstanceChat.ChatLine($"Not enough {currencyName} (need {effectiveOffer})."),
                    "0x0017 Tujen haggle insufficient artifacts");
                await Send(player,
                    InstanceExpedition.TujenHaggleOutcome(
                        InstanceExpedition.TujenHaggleRetry, bitShift, haggle.MoodNibble, invItem.X, invItem.Y),
                    $"0x0178 Tujen haggle retry (insufficient {currencyName})");
                return true;
            }

            // Check inventory space before EvaluateOffer so a full inventory cannot probe TargetPrice for free.
            Item previewDelivered = bought with { Price = [] };
            if (ExpeditionVendor.FindInventoryCell(player, previewDelivered) is null)
            {
                await Send(player, InstanceItems.InventoryFull(), "0x0117 Tujen haggle inventory full");
                await Send(player,
                    InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                    "0x0017 Tujen haggle inventory full");
                await Send(player,
                    InstanceExpedition.TujenHaggleOutcome(
                        InstanceExpedition.TujenHaggleRetry, bitShift, haggle.MoodNibble, invItem.X, invItem.Y),
                    "0x0178 Tujen haggle retry (inventory full)");
                return true;
            }

            var eval = EvaluateOffer(haggle, effectiveOffer, Random.Shared);

            switch (eval.Status)
            {
                case InstanceExpedition.TujenHaggleAccepted:
                {
                    uint payAmount = Math.Max(1u, eval.AcceptedOrCounterPrice);
                    Item delivered = previewDelivered;
                    var receipt = new ExpeditionLocker.SpendReceipt();
                    if (ExpeditionLocker.IsArtifact(currencyHash))
                        ExpeditionLocker.ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

                    byte destRow = PlayerInventories.MainInventory;
                    InventoryItem? placed = null;
                    bool noRoom = false, insufficient = false, alreadySold = false;

                    Saves.Atomically(() =>
                    {
                        if (!ExpeditionVendor.PersistHasOffer(player, ExpeditionVendor.VendorKind.Tujen, offer.Token))
                        {
                            alreadySold = true;
                            return;
                        }
                        var destCell = ExpeditionVendor.FindInventoryCell(player, delivered);
                        if (destCell is not { } dest)
                        {
                            noRoom = true;
                            return;
                        }
                        destRow = dest.Row;
                        if (!ExpeditionLocker.TrySpendInTransaction(player, [(currencyHash, payAmount)], receipt))
                        {
                            insufficient = true;
                            return;
                        }
                        placed = items.Add(destRow, dest.X, dest.Y, delivered)
                            ?? throw new InvalidOperationException($"Tujen haggle could not place item into row {destRow} at ({dest.X}, {dest.Y}).");
                        if (!ExpeditionVendor.PersistRemoveOffer(player, ExpeditionVendor.VendorKind.Tujen, offer.Token))
                            throw new InvalidOperationException($"Tujen haggle could not remove persisted offer {offer.Token}.");
                    });

                    if (alreadySold)
                    {
                        active.Offers.Remove(itemId);
                        await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                        await ExpeditionVendor.SafeSendAsync(player,
                            InstanceItems.InventoryChange(active.TabId, ++active.Revision, [itemId], [], NpcShops.Manager),
                            $"0x00bf Tujen shop remove stale offer {itemId}");
                        return true;
                    }
                    if (noRoom)
                    {
                        await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                        await Send(player, InstanceItems.InventoryFull(), "0x0117 Tujen haggle inventory full");
                        await Send(player,
                            InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                            "0x0017 Tujen haggle inventory full");
                        await Send(player,
                            InstanceExpedition.TujenHaggleOutcome(
                                InstanceExpedition.TujenHaggleRetry, bitShift, haggle.MoodNibble, invItem.X, invItem.Y),
                            "0x0178 Tujen haggle retry (inventory full)");
                        return true;
                    }
                    if (insufficient || placed is null)
                    {
                        await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                        await Send(player,
                            InstanceChat.ChatLine("Unable to complete haggle: insufficient Black Scythe Artifacts."),
                            "0x0017 Tujen haggle payment failed");
                        await Send(player,
                            InstanceExpedition.TujenHaggleOutcome(
                                InstanceExpedition.TujenHaggleRetry, bitShift, haggle.MoodNibble, invItem.X, invItem.Y),
                            "0x0178 Tujen haggle retry (payment failed)");
                        return true;
                    }

                    active.Offers.Remove(itemId);

                    try
                    {
                        await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
                        await Send(player,
                            InstanceItems.InventoryChange(PlayerInventories.InventoryId(destRow), items.NextRevision(destRow), [], [placed]),
                            $"0x00bf Tujen haggle accepted item {placed.Id} into row {destRow} at ({placed.X}, {placed.Y}) for {payAmount}");
                        await Send(player,
                            InstanceItems.InventoryChange(active.TabId, ++active.Revision, [itemId], [], NpcShops.Manager),
                            $"0x00bf Tujen shop remove bought offer {itemId}");
                        await Send(player,
                            InstanceExpedition.TujenHaggleOutcome(
                                InstanceExpedition.TujenHaggleAccepted, bitShift, 0, invItem.X, invItem.Y),
                            $"0x0178 Tujen haggle accepted offer {itemId} for {payAmount}");
                    }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
                    return true;
                }

                case InstanceExpedition.TujenHaggleCounter:
                {
                    uint counterPrice = Math.Max(1u, eval.AcceptedOrCounterPrice);
                    Item updatedItem = bought with { Price = [(currencyHash, counterPrice)] };
                    uint updatedId = items.NewItemId();
                    var updatedInv = new InventoryItem(updatedId, invItem.X, invItem.Y, updatedItem);
                    var updatedOffer = offer with { Item = updatedItem, Haggle = eval.NextState };

                    active.Offers.Remove(itemId);
                    active.Offers[updatedId] = (updatedInv, updatedOffer);
                    ExpeditionVendor.PersistUpdateOffer(player, ExpeditionVendor.VendorKind.Tujen, updatedOffer);

                    // Binary-verified client order (FUN_140741e60 -> FUN_140741290 -> FUN_14074bfc0):
                    // 1) 0x0178 status=2 arms NPCBuyWindow+0x618=1;
                    // 2) 0x00bf replacing the shop item at (X, Y) feeds the new Item.Price into BarterVendorBase!
                    await Send(player,
                        InstanceExpedition.TujenHaggleOutcome(
                            InstanceExpedition.TujenHaggleCounter, bitShift, eval.NextState.MoodNibble,
                            invItem.X, invItem.Y, counterPrice),
                        $"0x0178 Tujen counter-offer {counterPrice} (patience {eval.NextState.Patience})");
                    await Send(player,
                        InstanceItems.InventoryChange(active.TabId, ++active.Revision, [itemId], [updatedInv], NpcShops.Manager),
                        $"0x00bf Tujen shop price update {itemId} -> {updatedId} at ({invItem.X}, {invItem.Y}) = {counterPrice}");
                    return true;
                }

                case InstanceExpedition.TujenHaggleRetry:
                {
                    var updatedOffer = offer with { Haggle = eval.NextState };
                    active.Offers[itemId] = (invItem, updatedOffer);
                    ExpeditionVendor.PersistUpdateOffer(player, ExpeditionVendor.VendorKind.Tujen, updatedOffer);

                    await Send(player,
                        InstanceExpedition.TujenHaggleOutcome(
                            InstanceExpedition.TujenHaggleRetry, bitShift, eval.NextState.MoodNibble, invItem.X, invItem.Y),
                        $"0x0178 Tujen same offer / retry (patience {eval.NextState.Patience})");
                    return true;
                }

                default: // TujenHaggleRefused (walk-away)
                {
                    active.Offers.Remove(itemId);
                    ExpeditionVendor.PersistRemoveOffer(player, ExpeditionVendor.VendorKind.Tujen, offer.Token);

                    await Send(player,
                        InstanceItems.InventoryChange(active.TabId, ++active.Revision, [itemId], [], NpcShops.Manager),
                        $"0x00bf Tujen shop remove walked-away offer {itemId}");
                    await Send(player,
                        InstanceExpedition.TujenHaggleOutcome(
                            InstanceExpedition.TujenHaggleRefused, bitShift, 0, invItem.X, invItem.Y),
                        $"0x0178 Tujen refused / walked away from offer {itemId}");
                    return true;
                }
            }
        }
        finally { active.Gate.Release(); }
    }

    /// <summary>Generates Tujen's Black Scythe stock (13–16 slots normal, 4–6 Ruthless, matching <c>ExpeditionNPCs</c>
    /// row 1): currencies, Stacked Decks, Essences, Fossils, Blight Oils, Catalysts, Scarabs, Vaal Fragments,
    /// Delirium/Breach/Ritual Splinters, Gems, Maps, and standard Jewels (NO retired Incubators, Timeless Splinters,
    /// or Abyss Jewels per PR #1949 3.29 parity).</summary>
    internal static List<Item> RollStock(Player player, int level, bool hardMode, Random rng)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        var league = LeagueFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var vendorPools = ExpeditionVendor.PoolsFor(catalog);
        var artifacts = pools.Artifacts[(int)ExpeditionVendor.VendorKind.Tujen];
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: hardMode);

        // ExpeditionNPCs row 1 (Haggler): 13..16 normal, 4..6 HardMode (max 16 for 64-bit 0x0176 mood bitmask).
        int targetCount = hardMode ? rng.Next(4, 7) : rng.Next(13, MaxSlots + 1);
        var result = new List<Item>(targetCount);

        Item Price(Item item, int tier, int amount) =>
            ExpeditionVendor.Priced(artifacts, item, tier, Math.Max(2, amount));

        static bool IsExcludedCurrency(ItemCatalog.BaseType t) =>
            ExpeditionLocker.IsArtifact(t.Hash)
            || t.Class == "IncubatorStackable"
            || t.Id is "Metadata/Items/Currency/CurrencyDuplicate"
                or "Metadata/Items/Currency/CurrencyHinekorasLock";

        // 1. Core currency stacks (~45% of stock).
        int currencySlots = Math.Max(2, targetCount / 2);
        for (int i = 0; i < currencySlots && result.Count < targetCount; i++)
        {
            if (drops.CurrencyDrop(level, rng, excludeScrolls: true, weights: null, fullStack: false, context: context) is not { } d)
                continue;
            // Exclude Expedition artifacts, retired items, and Mirror/Hinekora's Lock (retail Tujen offers Mirror Shards only).
            if (IsExcludedCurrency(d.Type)) continue;
            var (tier, stack, cost) = PriceCurrencyOffer(d.Type, rng, hardMode);
            result.Add(Price(d.Item with { StackSize = (ushort)stack, ItemLevel = (byte)level }, tier, cost));
        }

        // 2. Specialty category offers (weighted retail-like variety filling up to targetCount).
        int attempts = 0;
        while (result.Count < targetCount && attempts++ < 48)
        {
            int roll = rng.Next(100);
            Item? offer = null;

            if (roll < 16 && pools.StackedDeck is { } sd)
            {
                int stack = hardMode ? rng.Next(1, 3) : rng.Next(1, 6);
                int tier = stack >= 4 ? 2 : 1;
                offer = Price(ItemCatalog.Create(sd) with { StackSize = (ushort)stack, ItemLevel = (byte)level },
                    tier, stack * rng.Next(18, 32));
            }
            else if (roll < 30 && pools.Essences.Length > 0)
            {
                var ess = pools.Essences[rng.Next(pools.Essences.Length)];
                int stack = hardMode ? 1 : rng.Next(1, 4);
                int tier = ess.Name.StartsWith("Shrieking ", StringComparison.Ordinal) ? 2 : 1;
                offer = Price(ItemCatalog.Create(ess) with { StackSize = (ushort)stack, ItemLevel = (byte)level },
                    tier, stack * rng.Next(14, 34));
            }
            else if (roll < 42 && pools.Fossils.Length > 0)
            {
                var fos = pools.Fossils[rng.Next(pools.Fossils.Length)];
                int stack = hardMode ? 1 : rng.Next(1, 3);
                offer = Price(ItemCatalog.Create(fos) with { StackSize = (ushort)stack, ItemLevel = (byte)level },
                    2, stack * rng.Next(16, 42));
            }
            else if (roll < 52 && pools.BlightOils.Length > 0)
            {
                var oil = pools.BlightOils[rng.Next(pools.BlightOils.Length)];
                bool rareOil = oil.Name.Contains("Golden", StringComparison.OrdinalIgnoreCase)
                    || oil.Name.Contains("Silver", StringComparison.OrdinalIgnoreCase)
                    || oil.Name.Contains("Opalescent", StringComparison.OrdinalIgnoreCase);
                int stack = rareOil || hardMode ? 1 : rng.Next(1, 4);
                int tier = rareOil ? 3 : 1;
                int unitCost = rareOil ? rng.Next(55, 130) : rng.Next(14, 34);
                offer = Price(ItemCatalog.Create(oil) with { StackSize = (ushort)stack, ItemLevel = (byte)level },
                    tier, stack * unitCost);
            }
            else if (roll < 62 && pools.Catalysts.Length > 0)
            {
                var cat = pools.Catalysts[rng.Next(pools.Catalysts.Length)];
                int stack = hardMode ? rng.Next(1, 3) : rng.Next(2, 7);
                offer = Price(ItemCatalog.Create(cat) with { StackSize = (ushort)stack, ItemLevel = (byte)level },
                    1, stack * rng.Next(8, 18));
            }
            else if (roll < 72 && level >= 65 && drops.Scarab(rng, level, null, null, context) is { } scarab)
            {
                int tier = scarab.Type.DropLevel >= 75 ? 2 : 1;
                offer = Price(scarab.Item with { ItemLevel = (byte)level }, tier, rng.Next(22, 65));
            }
            else if (roll < 80 && pools.AtziriFragments.Length > 0)
            {
                var frag = pools.AtziriFragments[rng.Next(pools.AtziriFragments.Length)];
                offer = Price(ItemCatalog.Create(frag) with { StackSize = 1, ItemLevel = (byte)level }, 0, rng.Next(18, 42));
            }
            else if (roll < 86)
            {
                // Non-retired splinters: Delirium, Breach, Ritual (NO Legion/Timeless splinters per PR #1949).
                int pick = rng.Next(3);
                ItemCatalog.BaseType? splinter = pick switch
                {
                    0 => pools.DeliriumSplinter,
                    1 => pools.RitualSplinter,
                    _ => pools.BreachSplinters.Length > 0 ? pools.BreachSplinters[rng.Next(pools.BreachSplinters.Length)] : null,
                };
                if (splinter is not null)
                {
                    int maxStack = Math.Max(1, Math.Min((int)splinter.MaxStack, hardMode ? 5 : 20));
                    int stack = rng.Next(Math.Min(3, maxStack), maxStack + 1);
                    offer = Price(ItemCatalog.Create(splinter) with { StackSize = (ushort)stack, ItemLevel = (byte)level },
                        1, stack * rng.Next(4, 10));
                }
            }
            else if (roll < 92 && drops.GemDrop(level, rng, supportsOnly: false, context) is { } gem)
            {
                byte qual = (byte)rng.Next(10, 21);
                offer = Price(gem.Item with { Quality = qual }, qual >= 18 ? 2 : 1, rng.Next(28, 70));
            }
            else if (roll < 96 && level >= 68
                && drops.MapAtTier(Math.Clamp(level - 67, 1, 16), level, MonsterRarity.Rare, rng, increasedRarity: 0, corruptEightMods: false) is { } map)
            {
                var rolledMap = map.Item.Rarity == ItemRarity.Normal && rng.Next(100) < 50
                    ? rolls.Roll(map.Item, ItemRarity.Rare, rng) with { Identified = true }
                    : map.Item with { Identified = true };
                offer = Price(rolledMap, level >= 78 ? 2 : 1, rng.Next(24, 65));
            }
            else if (vendorPools.StandardJewels.Length > 0)
            {
                // Standard Crimson/Viridian/Cobalt Jewels only (NO Abyss Jewels per PR #1949).
                var jType = vendorPools.StandardJewels[rng.Next(vendorPools.StandardJewels.Length)];
                var jewel = ItemCatalog.Create(jType, random: rng) with { ItemLevel = (byte)level };
                jewel = rolls.Roll(jewel, ItemRarity.Rare, rng) with { Identified = true };
                offer = Price(jewel, 2, rng.Next(30, 75));
            }

            if (offer is not null)
                result.Add(offer);
        }

        // Guarantee Tujen never opens empty if pools are sparse in a minimal test catalog.
        int fallbackAttempts = 0;
        while (result.Count < Math.Min(4, targetCount) && fallbackAttempts++ < 24
            && drops.CurrencyDrop(level, rng, excludeScrolls: false, weights: null, fullStack: false, context: context) is { } fallback)
        {
            if (IsExcludedCurrency(fallback.Type)) continue;
            var (tier, stack, cost) = PriceCurrencyOffer(fallback.Type, rng, hardMode);
            result.Add(Price(fallback.Item with { StackSize = (ushort)stack, ItemLevel = (byte)level }, tier, cost));
        }

        return result;
    }

    static (int Tier, int Stack, int Cost) PriceCurrencyOffer(ItemCatalog.BaseType type, Random rng, bool hardMode)
    {
        string id = type.Id;
        int maxStack = Math.Max(1, (int)type.MaxStack);

        // High-value rare currencies: tier 3 (Exceptional) or tier 2 (Grand), small stacks.
        if (id is "Metadata/Items/Currency/CurrencyModValues" // Divine Orb
            or "Metadata/Items/Currency/CurrencyDuplicateShard" // Mirror Shard
            or "Metadata/Items/Currency/CurrencyFractureRare" // Fracturing Orb
            or "Metadata/Items/Currency/CurrencyFractureRareShard")
        {
            return (3, 1, rng.Next(180, 420));
        }
        if (id == "Metadata/Items/DivinationCards/DivinationCardDeck")
        {
            int stack = hardMode ? rng.Next(1, 3) : Math.Min(maxStack, rng.Next(1, 6));
            int tier = stack >= 4 ? 2 : 1;
            return (tier, stack, stack * rng.Next(18, 32));
        }
        if (id is "Metadata/Items/Currency/CurrencyAddModToRare" // Exalted Orb
            or "Metadata/Items/Currency/CurrencyRemoveMod" // Annulment
            or "Metadata/Items/Currency/CurrencyRerollUnique" // Ancient
            or "Metadata/Items/Currency/CurrencyRerollDefences") // Sacred
        {
            int stack = hardMode ? 1 : Math.Min(maxStack, rng.Next(1, 3));
            return (3, stack, stack * rng.Next(55, 130));
        }
        if (id is "Metadata/Items/Currency/CurrencyRerollRare" // Chaos Orb
            or "Metadata/Items/Currency/CurrencyCorrupt" // Vaal Orb
            or "Metadata/Items/Currency/CurrencyGemQuality" // GCP
            or "Metadata/Items/Currency/CurrencyUpgradeMagicToRare" // Regal
            or "Metadata/Items/Currency/CurrencyAtlasPassiveRefund" // Unmaking
            or "Metadata/Items/Currency/CurrencyPassiveRefund") // Regret
        {
            int stack = hardMode ? 1 : Math.Min(maxStack, rng.Next(1, 6));
            int tier = rng.Next(100) < 60 ? 1 : 2;
            return (tier, stack, stack * rng.Next(14, 34));
        }

        // Common crafting currencies: Lesser/Greater Black Scythe Artifacts, stacks of 2..15.
        int commonStack = maxStack <= 1 ? 1 : Math.Min(maxStack, hardMode ? rng.Next(1, 4) : rng.Next(2, 16));
        int commonTier = rng.Next(100) < 65 ? 0 : 1;
        int unit = commonTier == 0 ? rng.Next(4, 12) : rng.Next(3, 9);
        return (commonTier, commonStack, Math.Max(4, commonStack * unit));
    }
}
