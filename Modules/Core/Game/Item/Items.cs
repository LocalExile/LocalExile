using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    sealed class AtlasJewelPickupAbortedException(string message, Exception? innerException = null) : Exception(message, innerException);

    // A committed change may wait behind another packet (even the other player's trade close).
    // Keep independent changes, but never replay a replaced, moved or newly reserved item.
    internal static Task SendInventoryDelta(Player player, byte row, IReadOnlyList<uint> removed,
        IReadOnlyList<InventoryItem> added, string log)
    {
        var items = ItemsOf(player);
        return SendPrivateImmediate(player, () =>
        {
            var current = items.Items(row);
            var keep = added.Where(i => current.Contains(i) && !items.IsOffered(i.Id)).ToList();
            if (keep.Count != added.Count)
            {
                var stale = added.Except(keep).Select(i => i.Id).ToHashSet();
                removed = [.. removed.Where(id => !stale.Contains(id))];
            }
            if (removed.Count == 0 && keep.Count == 0) return null;
            return InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), removed, keep);
        }, log);
    }

    // Keep the cells reserved until their restore reaches the wire. Otherwise a pickup can
    // remove an item before the delayed restore adds it back with a newer revision.
    internal static async Task RestoreOfferView(Player player, IReadOnlySet<uint>? hidden = null)
    {
        var items = ItemsOf(player);
        var restore = items.OfferedInPlace().Where(i => hidden is null || hidden.Contains(i.Item.Id));
        foreach (var group in restore.GroupBy(i => i.Row))
        {
            // A vendor leaves a locked imprint that the client must remove before re-adding the id.
            var back = group.Select(i => i.Item).ToList();
            await SendImmediate(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(group.Key),
                items.NextRevision(group.Key), hidden is null ? [.. back.Select(i => i.Id)] : [], back),
                $"0x00bf trade cancelled: restore {back.Count} item(s)");
        }
    }

    internal static async Task ReleaseOffers(Player player)
    {
        foreach (var (row, item) in ItemsOf(player).CancelOffers())
            if (PromoteReturnedOffhand(player, row, item) is { } promoted)
                await SendOffhandPromotion(player, row, promoted);
    }

    // Picking up the main hand leaves a reserved offhand in place. Revisit that exact
    // weapon after cancellation or take-back, using the ordinary pickup rules.
    internal static InventoryItem? PromoteReturnedOffhand(Player player, byte row, InventoryItem item)
    {
        if (row is not (PlayerInventories.Offhand1 or PlayerInventories.Offhand2)) return null;
        var items = ItemsOf(player);
        byte main = (byte)(row - 1);
        bool equipped = ItemModStats.EquipmentRows.Contains(main);
        using (ProjectileMutation(player, advance: false, phase: "offhand returned from offer"))
        {
            if (items.Items(main).Count != 0 || !items.Items(row).Contains(item)) return null;
            var sources = equipped ? PlayerSkillSourcesLocked(player) : [];
            if (items.PromoteOffhand(main, ShapeOf) is not { } moved) return null;
            if (equipped) ReconcileEquipmentChangeLocked(player, sources);
            return moved;
        }
    }

    // Private inventory changes can follow the trade close during departure. The world no longer
    // accepts equipment updates then. A refused transfer needs a fresh snapshot in the retained area.
    internal static Task RefreshReturnedWeapon(Player player) =>
        Interlocked.Exchange(ref player.PendingEquipmentRefresh, 0) != 0 && !player.Closed
            ? SendEquipment(player, ItemsOf(player)) : Task.CompletedTask;

    internal static async Task SendOffhandPromotion(Player player, byte row, InventoryItem promoted, bool hidden = false)
    {
        if (player.Closed) return;
        byte main = (byte)(row - 1);
        if (!hidden)
            await SendInventoryDelta(player, row, [promoted.Id], [], $"0x00bf returned item {promoted.Id} leaves the off hand");
        await SendInventoryDelta(player, main, [], [promoted], $"0x00bf returned item {promoted.Id} moves to the main hand");
        if (ItemModStats.EquipmentRows.Contains(main))
        {
            if (player.LeavingArea)
            {
                Interlocked.Exchange(ref player.PendingEquipmentRefresh, 1);
                // Cancellation may have resumed the player while the refresh was being registered.
                if (!player.LeavingArea) await RefreshReturnedWeapon(player);
            }
            else await SendEquipment(player, ItemsOf(player));
        }
        await GameEvents.RunInventoryChanged(player, row);
        await GameEvents.RunInventoryChanged(player, main);
    }

    // C→S 0x28: a click on an item. It moves to the cursor inventory (row 12) in one save (PlayerInventories.PickUp): one 0xbf
    // removes it from its inventory, another adds it to the cursor at (0, 0). Refused (logged) when the cursor already holds an
    // item or the item is not there.
    public static async Task PickUpItem(Player player, InstanceItems.PickUpItem pick)
    {
        if (await GameEvents.AnyInventoryPick(player, pick)) return;
        if (OpenStashOrNull(player) is { } openStash && openStash.TabOf(pick.InventoryId) is int tab) { await PickUpFromStash(player, tab, pick); return; }
        var items = ItemsOf(player);
        if (PlayerInventories.Row(pick.InventoryId) is not byte row)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0028 pick up {pick}: refused (unknown inventory)");
            return;
        }
        InventoryItem? picked = null;
        InventoryItem? promoted = null;
        List<(byte[] Packet, string Label)> equipmentOutputs = [];
        bool equipped = ItemModStats.EquipmentRows.Contains(row);
        bool promotesOffhand = row is PlayerInventories.Weapon1 or PlayerInventories.Weapon2;
        string? passiveRefusal = null;
        bool refundedSubtree = false;
        bool isAtlasJewel = false;
        int[] changedAtlasPresets = [];
        if (equipped || promotesOffhand)
        {
            // The pickup, offhand promotion and (for an equipment row) source reconciliation are complete before either
            // inventory output can suspend. Allocate revisions only after that mutation, in their actual wire order.
            using (ProjectileMutation(player, advance: false, phase: "equipment pickup"))
            {
                var sourcesBefore = equipped ? PlayerSkillSourcesLocked(player) : [];
                picked = items.PickUp(row, pick.ItemId);
                if (picked is not null && promotesOffhand) promoted = items.PromoteOffhand(row, ShapeOf);
                if (picked is not null && equipped) ReconcileEquipmentChangeLocked(player, sourcesBefore);
                if (picked is { } taken)
                {
                    equipmentOutputs.Add((InstanceItems.InventoryChange(pick.InventoryId, items.NextRevision(row),
                        [taken.Id], []),
                        $"0x00bf inventory {pick.InventoryId}: remove item {taken.Id} (picked up {pick})"));
                    equipmentOutputs.Add((InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(PlayerInventories.Cursor),
                        items.NextRevision(PlayerInventories.Cursor), [], [taken]),
                        $"0x00bf cursor: add item {taken.Id}"));
                    if (promoted is { } up)
                    {
                        byte off = (byte)(row + 1);
                        equipmentOutputs.Add((InstanceItems.InventoryChange(PlayerInventories.InventoryId(off),
                            items.NextRevision(off), [up.Id], []),
                            $"0x00bf inventory {PlayerInventories.InventoryId(off)}: remove item {up.Id} (to the main hand)"));
                        equipmentOutputs.Add((InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                            items.NextRevision(row), [], [up]),
                            $"0x00bf inventory {PlayerInventories.InventoryId(row)}: add item {up.Id} (from the off hand)"));
                    }
                }
            }
        }
        else if (row == PlayerInventories.PassiveJewels)
        {
            using (ProjectileMutation(player, advance: false, phase: "passive jewel pickup"))
            {
                var leaving = items.Items(row).FirstOrDefault(i => i.Id == pick.ItemId);
                isAtlasJewel = leaving is not null && Passives.IsAtlasJewelSlot(leaving.X);
                int atlasActivePreset = isAtlasJewel ? AtlasActivePreset(player) : -1;
                if (items.Items(PlayerInventories.Cursor).Count > 0) passiveRefusal = "something is held";
                else if (leaving is null) passiveRefusal = "no such item";
                else passiveRefusal = ClusterRemovalRefusal(player, leaving, refundSubtree: true, atlasActivePreset)
                    ?? AllocationBypassRemovalRefusal(player, leaving);
                if (passiveRefusal is null)
                {
                    // Taken before the jewel leaves its cell: the layout that names its own nodes needs the cell.
                    var subtree = ClusterSubtree(player, leaving!, atlasActivePreset) ?? ([], 0);
                    var sourcesBefore = CaptureGemSourceRowsLocked(player);
                    // The refund is saved with the pick-up and reaches the character only once both committed.
                    ClusterSubtreeRefund? refund = null;
                    AtlasClusterSubtreeRefund? atlasRefund = null;
                    try
                    {
                        picked = Saves.Atomically(() =>
                        {
                            // Save the Atlas refund before PickUp removes the jewel: SaveAccountAtlasPassives checks whether
                            // the previous preset's cluster nodes are still backed by a socketed jewel.
                            if (isAtlasJewel)
                                atlasRefund = SaveAtlasClusterSubtreeRefund(player, atlasActivePreset, leaving!);
                            var up = items.PickUp(row, pick.ItemId);
                            if (up is null && isAtlasJewel && atlasRefund is not null)
                                throw new AtlasJewelPickupAbortedException("Atlas cluster jewel disappeared during pick-up.");
                            if (up is not null && !isAtlasJewel && subtree.Ids.Length > 0)
                                refund = SaveClusterSubtreeRefund(player, subtree.Ids, subtree.RefundCost);
                            return up;
                        });
                    }
                    catch (AtlasJewelPickupAbortedException ex)
                    {
                        atlasRefund = null;
                        passiveRefusal = ex.Message;
                        picked = null;
                    }
                    if (picked is not null)
                    {
                        if (atlasRefund is { } refundedAtlas && refundedAtlas.Nodes > 0)
                        {
                            ApplyAtlasClusterSubtreeRefund(player, refundedAtlas);
                            changedAtlasPresets = refundedAtlas.ChangedPresets;
                        }
                        else if (refund is { } refunded) ApplyClusterSubtreeRefund(player, refunded);
                        refundedSubtree = atlasRefund is { } a ? a.Nodes > 0 : subtree.Ids.Length > 0;
                        CompletePassiveJewelMutationLocked(player, sourcesBefore);
                    }
                }
            }
        }
        else
        {
            picked = items.PickUp(row, pick.ItemId);
        }
        if (picked is not { } held)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0028 pick up {pick}: refused" +
                (passiveRefusal is null ? "" : $" ({passiveRefusal})"));
            if (isAtlasJewel)
                await SendAtlasSlots(player, "Atlas cluster subtree refund refused");
            return;
        }
        if (equipmentOutputs.Count == 0)
        {
            // The non-visible branch keeps its historic immediate write/read outputs.
            equipmentOutputs.Add((InstanceItems.InventoryChange(pick.InventoryId, items.NextRevision(row), [held.Id], []),
                $"0x00bf inventory {pick.InventoryId}: remove item {held.Id} (picked up {pick})"));
            equipmentOutputs.Add((InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [held]), $"0x00bf cursor: add item {held.Id}"));
        }
        // The tree without the refunded subtree goes first: once the 0xbf takes the jewel, the client drops its cluster
        // graph and can no longer clear those ids (its 0x33 diff skips ids of a slot without a graph), which leaves them
        // allocated for a jewel it does not have.
        if (refundedSubtree)
        {
            if (isAtlasJewel)
            {
                await SendAtlasSlots(player, "Atlas cluster subtree refunded");
                foreach (int preset in changedAtlasPresets)
                    GameEvents.RunAtlasPresetChanged(player, preset);
            }
            else await SendPassives(player);
        }
        foreach (var (packet, label) in equipmentOutputs) await Send(player, packet, label);
        if (ItemModStats.EquipmentRows.Contains(row)) await SendEquipment(player, items);
        if (row == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        if (row == PlayerInventories.PassiveJewels && !isAtlasJewel) await SendPassiveJewelStats(player);
        await GameEvents.RunInventoryChanged(player, row);
        if (promoted is not null) await GameEvents.RunInventoryChanged(player, (byte)(row + 1));
    }

    // C→S 0x30: the held gem goes into a socket. The cursor loses it (and holds the gem that was in the socket, if any); the
    // item is replaced in its inventory (0xbf removing and adding the same id). Gems in equipment grant skills.
    public static async Task SocketGem(Player player, InstanceItems.SocketGem s)
    {
        var items = ItemsOf(player);
        (InventoryItem Item, InventoryItem HeldBefore, InventoryItem? HeldNow)? done = null;
        Item? displacedBefore = null;
        IReadOnlyList<PlayerSkillSource> displacedSources = [];
        string why = "unknown inventory";
        string? missing = null;
        byte row = default;
        (AccountStash Stash, int Tab)? at = null;
        using (ProjectileMutation(player, advance: false, phase: "gem socket"))
        {
            if (PlayerInventories.Row(s.InventoryId) is byte currentRow)
            {
                row = currentRow;
                if (GameEvents.HoldsItems(player, row))
                    why = $"row {row} keeps its items";
                else
                {
                    InventoryItem? host = items.Items(row).FirstOrDefault(i => i.Id == s.ItemId);
                    if (host is not null && s.Socket < host.Item.Sockets.Count)
                    {
                        displacedBefore = host.Item.Sockets[(int)s.Socket].Gem;
                        if (displacedBefore is not null)
                            displacedSources = GemSourceRowsLocked(player, host.Id, (int)s.Socket, displacedBefore);
                    }
                    // The client checks the gem's own requirements only when the host is worn: a target inventory without the
                    // character's equipment flag (+0x149) takes any gem, so a gem going into an item in the backpack or in
                    // the other weapon set is never refused (0x141d6a850). Worn(…) is that flag's rows.
                    if (items.Items(PlayerInventories.Cursor) is [var held, ..]
                        && Worn(new ItemMoves.Spot(null, row, s.ItemId))
                        && GemRequirementsUnmetAt(player, held.Item, null, targetItemId: s.ItemId,
                            targetSocket: GemTargetSocket(host, s.Socket)) is { } unmet)
                        missing = unmet;
                    else if (items.Items(PlayerInventories.Cursor) is [var heldJewel, ..]
                        && ItemModStats.EquipmentRows.Contains(row)
                        && host is not null && s.Socket < host.Item.Sockets.Count
                        && host.Item.Sockets[(int)s.Socket].Colour == SocketColour.Abyss
                        && HistoricSocketRefusal(player, heldJewel.Item, host.Id, (int)s.Socket) is { } historicUnmet)
                        missing = historicUnmet;
                    else
                    {
                        var sourcesBefore = ItemModStats.EquipmentRows.Contains(row) ? PlayerSkillSourcesLocked(player) : [];
                        done = items.Socket(row, s.ItemId, (int)s.Socket, ShapeOf, items.NewItemId, out why,
                            (host, jewel, socket) => SubsumeAbyssJewel(player, host, jewel, socket));
                        if (done is not null && ItemModStats.EquipmentRows.Contains(row))
                        {
                            if (done.Value.HeldNow is { } displaced)
                            {
                                RetireDirectMinionSourcesLocked(player, displacedSources);
                                ForgetGemActivation(player, displaced.Item);
                            }
                            RecomputePoolsAndSpeed(player);
                            ReconcileBeastCompanionsLocked(player);
                            ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                        }
                    }
                }
            }
            else if (StashOf(player) is var open && GemStashTab(player, open, s.InventoryId) is int t)
            {
                at = (open, t);
                done = InStashTab(open, t, s.ItemId, (host, store) =>
                {
                    if (open.IsSlottedItemSlot(t, host.X, host.Y))
                    {
                        why = "move the item out of its dedicated stash slot before socketing";
                        return null;
                    }
                    return items.SocketInto(host, (int)s.Socket, ShapeOf, items.NewItemId, store, out why,
                        (item, jewel, socket) => SubsumeAbyssJewel(player, item, jewel, socket));
                }, out var lost);
                why = lost ?? why;
            }
        }
        if (missing is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0030 socket {s}: refused ({missing})");
            return;
        }
        if (done is not { } result)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0030 socket {s}: refused ({why})");
            return;
        }
        var (item, before, now) = result;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [before.Id], now is null ? [] : [now]),
            $"0x00bf cursor: remove gem {before.Id}" + (now is null ? "" : $", hold gem {now.Id} from the socket"));
        if (at is (var stash, var inTab))
        {
            // An item in a stash tab is not worn: no equipment or skills change.
            await SendTabChange(player, stash, inTab, [item.Id], [item], $"0x00bf stash tab {inTab}: item {item.Id} with a gem in socket {s.Socket}");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(s.InventoryId, items.NextRevision(row), [item.Id],
            [EnergyBladeItem(player, row, item)]),
            $"0x00bf inventory {s.InventoryId}: updated item {item.Id} after socketing at {s.Socket}");
        if (ItemModStats.EquipmentRows.Contains(row)) await SendEquipment(player, items);
        await GameEvents.RunInventoryChanged(player, row);
    }

    static Item? SubsumeAbyssJewel(Player player, Item host, Item jewel, int socket)
    {
        if (host.Rarity != ItemRarity.Unique || jewel.Rarity != ItemRarity.Rare
            || host.Sockets[socket].Colour != SocketColour.Abyss
            || !HasModStat(player, host, Stat.ConsumeAbyssalJewelWhenSocketedDisplayStat))
            return null;
        var catalog = ItemsFor(player).Mods;
        var candidates = jewel.Mods.Where(mod => mod.Section == ModSection.Explicit && catalog.ByHash(mod.Hash) is not null).ToArray();
        if (candidates.Length == 0) return null;

        var sockets = host.Sockets.ToList();
        sockets.RemoveAt(socket);
        var retained = candidates[AreaRng(player).Next(candidates.Length)];
        return host with { Sockets = sockets, Links = null, Mods = [.. host.Mods, retained] };
    }

    // The stash tab whose items take and give gems (0x30, 0x2f; retail captures: a normal tab, a tab in a folder): the open
    // stash (StashItemsUsable), a tab the client shows, not a trade or folder tab (our rule). A public tab's items are
    // the player's to change, as with currency used on them (0x71).
    static int? GemStashTab(Player player, AccountStash stash, uint inventoryId) =>
        StashItemsUsable(player) && stash.TabOf(inventoryId) is int tab && stash.IsShownTab(tab)
        && stash.TabType(tab) is not (StashRules.Trade or StashRules.Folder) ? tab : null;

    // A socket change on item itemId in stash tab `tab`: change gets the item and the store that saves its new copy in
    // the tab (before the cursor changes); both are saved together. Null with lost set when the item is not (or no
    // longer) there.
    static T? InStashTab<T>(AccountStash stash, int tab, uint itemId, Func<InventoryItem, Action<InventoryItem>, T?> change,
        out string? lost) where T : struct
    {
        string? gone = "no such item";
        T? done = null;
        try
        {
            done = Saves.Atomically(() =>
            {
                if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId) is not { } host) return null;
                gone = null;
                InventoryItem? stored = null;
                T? changed;
                try
                {
                    changed = change(host, c =>
                    {
                        stored = stash.Change(tab, c.Id,
                                current => ReferenceEquals(current, host.Item) ? c.Item : throw new StashItemGone())
                            ?? throw new StashItemGone();
                    });
                }
                catch
                {
                    if (stored is not null)
                        stash.Change(tab, stored.Id, current => ReferenceEquals(current, stored.Item) ? host.Item : current);
                    throw;
                }
                if (changed is null && stored is not null)
                {
                    stash.Change(tab, stored.Id, current => ReferenceEquals(current, stored.Item) ? host.Item : current);
                    throw new StashCursorChanged();
                }
                return changed;
            });
        }
        catch (StashItemGone) { gone = "the item left the tab"; }
        catch (StashCursorChanged) { gone = "cursor changed"; }
        lost = gone;
        return done;
    }

    sealed class StashItemGone : Exception;
    sealed class StashCursorChanged : Exception;

    // The gem one level up, or null with the reason it cannot level: the "+" (0x31) answers with the reason and Level Up All
    // (0x32) skips that gem without affecting the others. A locked gem, one at its highest level, and one whose next level's
    // requirements the character does not meet stay as they are.
    public static Item? NextGemLevel(Player player, Item gem, out string? why)
    {
        why = null;
        if (ItemsFor(player).ByHash(gem.TypeHash) is not { } baseType || ItemsFor(player).Gem(baseType) is not { } type) return null;
        if ((gem.GemFlags & 4) != 0) { why = $"{ItemsFor(player).GemName(gem)}'s level is locked"; return null; }
        int level = ItemsFor(player).GemLevel(gem);
        // The character's level can fall below the next level's requirement after the experience was gained (/set_level, or a
        // save from before the stall): the "+" is still there, so say what is missing rather than that the gem is at its last
        // level. The next level is only computed while the gem is under its type's cap (ExperienceFor clamps).
        if (level < type.MaxLevel && GemRequirementsUnmetAt(player, gem with { GemExperience = type.ExperienceFor(level + 1) },
            null, targetItemId: null, targetSocket: GemRequirementHost(player, gem, null)) is { } missing)
        {
            why = missing;
            return null;
        }
        int max = Math.Min(SkillsFor(player).MaxLevelAt(type.Variant(gem.GemVariant).Effect,
            GameEvents.ResolveRequirementLevel(player, player.Pools.Level)), type.MaxLevel);
        if (level >= max) { why = $"{ItemsFor(player).GemName(gem)} is at its highest level ({max})"; return null; }
        return gem with { GemExperience = type.ExperienceFor(level + 1) };
    }

    // Whether the client draws this gem's level-up "+": its experience has reached the point GainGemExperience stops it at,
    // one below the next level's threshold (the client's check 0x142479880 draws the "+" for a full bar). The single "+"
    // needs no such check because the client sends 0x31 only for a gem it draws the "+" for; the button names no gem, so the
    // server uses this to leave gems that are not ready untouched.
    public static bool GemLevelUpReady(Player player, Item gem)
    {
        if (ItemsFor(player).ByHash(gem.TypeHash) is not { } baseType || ItemsFor(player).Gem(baseType) is not { } type) return false;
        int level = ItemsFor(player).GemLevel(gem);
        return level < type.MaxLevel && gem.GemExperience >= type.ExperienceFor(level + 1) - 1;
    }

    // Every ready socketed gem one level up, applied in one step: the rows that changed with each gem before and after. One
    // pass is what makes a click level each eligible gem exactly once; a second click finds nothing ready, because each
    // changed gem's experience is now its new level's threshold, not the next level's stall point.
    public static IReadOnlyList<(byte Row, InventoryItem Item, IReadOnlyList<(Item Before, Item After)> Gems)> LevelUpReadyGems(Player player)
    {
        var items = ItemsOf(player);
        using (ProjectileMutation(player, advance: false, phase: "level up all gems"))
        {
            var sourcesBefore = CaptureGemSourceRowsLocked(player);
            var changed = items.ChangeSocketedGems((_, _, socket) =>
                GemLevelUpReady(player, socket.Gem!) ? NextGemLevel(player, socket.Gem!, out _) : null,
                (before, after) => ConsumeLeveledSupports(player, before, after));
            if (changed.Count != 0) ReconcileEquipmentChangeLocked(player, sourcesBefore);
            return changed;
        }
    }

    // C→S 0x31: the "+" on a socketed gem. The client derives the level from the gem's experience on read (0x1424763d0), so
    // the server writes the next level's threshold and replaces the item; the client then derives the level and its skill.
    public static async Task LevelUpGem(Player player, InstanceItems.SocketGem s)
    {
        var items = ItemsOf(player);
        if (PlayerInventories.Row(s.InventoryId) is not byte row || GameEvents.HoldsItems(player, row)) return;
        InventoryItem? after = null;
        Item? next = null;
        string? why = null;
        int level = 0;
        int unreservedManaBefore = 0, reservedLifeBefore = 0;
        uint manaBefore = 0, lifeBefore = 0;
        using (ProjectileMutation(player, advance: false, phase: "gem level up"))
        {
            if (items.Items(row).FirstOrDefault(i => i.Id == s.ItemId) is not { Item: { } worn } ||
                s.Socket >= worn.Sockets.Count || worn.Sockets[(int)s.Socket].Gem is not { } gem) return;
            if (NextGemLevel(player, gem, out why) is { } upgraded)
            {
                unreservedManaBefore = UnreservedMana(player);
                reservedLifeBefore = ReservedLife(player);
                manaBefore = player.PlayerMana;
                lifeBefore = player.PlayerLife;
                var sourcesBefore = CaptureGemSourceRowsLocked(player);
                level = ItemsFor(player).GemLevel(gem);
                next = PlayerInventories.PreserveGemIdentity(gem, upgraded);
                after = items.Change(row, s.ItemId, it =>
                {
                    var sockets = it.Sockets.ToArray();
                    sockets[(int)s.Socket] = sockets[(int)s.Socket] with { Gem = next };
                    return ConsumeLeveledSupports(player, it, it with { Sockets = sockets });
                });
                if (after is not null) ReconcileEquipmentChangeLocked(player, sourcesBefore);
            }
        }
        if (after is null || next is null)
        {
            if (why is not null) await player.Commands!.Reply(why);
            return;
        }
        await Send(player, InstanceItems.InventoryChange(s.InventoryId, items.NextRevision(row), [after.Id],
            [EnergyBladeItem(player, row, after)]),
            $"0x00bf inventory {s.InventoryId}: item {after.Id} socket {s.Socket} gem to level {level + 1}");
        await SendSkills(player);
        if (player.AuraStatsDirty || UnreservedMana(player) != unreservedManaBefore
            || ReservedLife(player) != reservedLifeBefore
            || player.PlayerMana != manaBefore || player.PlayerLife != lifeBefore)
        {
            await SendOwnAuraChanges(player);
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (gem level up)",
                lifeToo: player.PlayerLife != lifeBefore || ReservedLife(player) != reservedLifeBefore);
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}'s {ItemsFor(player).GemName(next)} levels to {level + 1}");
        await CheckGemLevelAchievements(player, next, level + 1);
    }

    static void ReconcileEquipmentChangeLocked(Player player, IReadOnlyList<PlayerSkillSource> sourcesBefore)
    {
        using var scope = new PlayerStatScope(player, fresh: true);
        RecomputePoolsAndSpeed(player);
        ReconcileBeastCompanionsLocked(player);
        ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
    }

    static Item ConsumeLeveledSupports(Player player, Item before, Item after)
    {
        if (before.Rarity != ItemRarity.Unique) return after;
        var catalog = ItemsFor(player);
        // The ring grants capacity and each consumed-support modifier subtracts one from it.
        int remaining = ItemModStats.LocalValue(before, catalog.Mods, Stat.LocalUniqueHungryLoopNumberOfGemsToConsume);
        ItemSocket[]? sockets = null;
        for (int i = 0; remaining > 0 && i < after.Sockets.Count; i++)
        {
            if (before.Sockets[i].Gem is not { Corrupted: false } original || after.Sockets[i].Gem is not { } upgraded
                || ReferenceEquals(original, upgraded) || HungryLoopSupport(catalog, after, original, upgraded) is not { } consumed)
                continue;
            sockets ??= after.Sockets.ToArray();
            sockets[i] = sockets[i] with { Gem = null };
            after = after with { Mods = [.. after.Mods, new(ModSection.Explicit, consumed.Hash, consumed.MaxValues())] };
            remaining--;
        }
        return sockets is null ? after : after with { Sockets = sockets };
    }

    static ModCatalog.Mod? HungryLoopSupport(ItemCatalog catalog, Item host, Item original, Item upgraded)
    {
        if (catalog.ByHash(upgraded.TypeHash) is not { } gem
            || catalog.Gem(gem) is not { IsSupport: true } type
            || upgraded.GemExperience != type.ExperienceFor(type.MaxLevel)
            || original.GemExperience != upgraded.GemExperience - 1
            || type.Variant(upgraded.GemVariant).ConsumedModRow is not int row
            || catalog.Mods.Row(row) is not { } mod
            || !mod.Stats.Any(stat => stat.Id == Stat.LocalUniqueHungryLoopHasConsumedGem)
            || host.Mods.Any(existing => existing.Hash == mod.Hash))
            return null;
        return mod;
    }

    // C→S 0x32 (2 bytes, id only): the gem level-up panel's "Click to level up ALL". Only this message levels the batch
    // (experience gains, logins, area changes and opening the inventory never do); one click levels every ready socketed gem
    // by one level in the same step, and a gem that is locked, at its highest level or missing the next level's requirements
    // is skipped without affecting the others. The client derives each new level from the experience, so the server replaces
    // every changed item (the remove and add idiom, one per row) and re-sends the skills once, so the prompts and XP bars
    // follow.
    public static async Task LevelUpAllGems(Player player)
    {
        int unreservedManaBefore = UnreservedMana(player), reservedLifeBefore = ReservedLife(player);
        uint manaBefore = player.PlayerMana, lifeBefore = player.PlayerLife;
        var changed = LevelUpReadyGems(player);
        if (changed.Count == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0032 level up all gems: no socketed gem is ready");
            return;
        }
        var items = ItemsOf(player);
        items.SaveUnsaved();
        foreach (var row in changed.GroupBy(c => c.Row))
        {
            uint[] ids = [.. row.Select(c => c.Item.Id)];
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                ids, [.. row.Select(c => EnergyBladeItem(player, row.Key, c.Item))]),
                $"0x00bf inventory {PlayerInventories.InventoryId(row.Key)}: {ids.Length} item(s) with ready gems levelled at once");
        }
        foreach (var (before, after) in changed.SelectMany(c => c.Gems))
            Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}'s {ItemsFor(player).GemName(after)} levels to " +
                $"{ItemsFor(player).GemLevel(after)} (from {ItemsFor(player).GemLevel(before)})");
        await SendSkills(player);
        if (player.AuraStatsDirty || UnreservedMana(player) != unreservedManaBefore
            || ReservedLife(player) != reservedLifeBefore
            || player.PlayerMana != manaBefore || player.PlayerLife != lifeBefore)
        {
            await SendOwnAuraChanges(player);
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (level up all gems)",
                lifeToo: player.PlayerLife != lifeBefore || ReservedLife(player) != reservedLifeBefore);
        }
        foreach (var (_, after) in changed.SelectMany(c => c.Gems))
            await CheckGemLevelAchievements(player, after, ItemsFor(player).GemLevel(after));
    }

    // C→S 0xd7: a right-click on a socketed gem toggles its level lock (SkillGem +0x10 bit 2); the item is replaced with the
    // new flag so the client shows the lock again after a login.
    public static async Task LockGem(Player player, InstanceItems.LockGem s)
    {
        var items = ItemsOf(player);
        if (PlayerInventories.Row(s.InventoryId) is not byte row || GameEvents.HoldsItems(player, row)) return;
        if (items.Items(row).FirstOrDefault(i => i.Id == s.ItemId) is not { Item: { } worn } ||
            s.Socket >= worn.Sockets.Count || worn.Sockets[(int)s.Socket].Gem is not { } gem) return;
        byte flags = (byte)((gem.GemFlags & ~4) | (s.Locked ? 4 : 0));
        var after = items.Change(row, s.ItemId, it =>
        {
            var sockets = it.Sockets.ToList();
            sockets[(int)s.Socket] = sockets[(int)s.Socket] with { Gem = PlayerInventories.PreserveGemIdentity(gem, gem with { GemFlags = flags }) };
            return it with { Sockets = sockets };
        });
        if (after is null) return;
        await Send(player, InstanceItems.InventoryChange(s.InventoryId, items.NextRevision(row), [after.Id],
            [EnergyBladeItem(player, row, after)]),
            $"0x00bf inventory {s.InventoryId}: item {after.Id} socket {s.Socket} gem {(s.Locked ? "locked" : "unlocked")}");
        Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}'s {ItemsFor(player).GemName(gem)} in item {after.Id} socket {s.Socket}: {(s.Locked ? "level locked" : "level unlocked")}");
    }

    // C→S 0x2f: a socketed gem goes onto the cursor; the item is replaced in its inventory.
    public static async Task UnsocketGem(Player player, InstanceItems.SocketGem s)
    {
        var items = ItemsOf(player);
        (InventoryItem Item, InventoryItem Held)? done = null;
        Item? removedBefore = null;
        IReadOnlyList<PlayerSkillSource> removedSources = [];
        List<(MonsterCatalog.Variety Variety, (int X, int Y) At, byte Level)> releasedSpectres = [];
        var instance = player.Instance;
        int epoch = player.ProjectileEpoch;
        string why = "unknown inventory";
        byte row = default;
        (AccountStash Stash, int Tab)? at = null;
        using (ProjectileMutation(player, advance: false, phase: "gem unsocket"))
        {
            if (PlayerInventories.Row(s.InventoryId) is byte currentRow)
            {
                row = currentRow;
                if (GameEvents.HoldsItems(player, row))
                    why = $"row {row} keeps its items";
                else
                {
                    if (items.Items(row).FirstOrDefault(i => i.Id == s.ItemId) is { } host
                        && s.Socket < host.Item.Sockets.Count)
                    {
                        removedBefore = host.Item.Sockets[(int)s.Socket].Gem;
                        if (removedBefore is not null)
                            removedSources = GemSourceRowsLocked(player, host.Id, (int)s.Socket, removedBefore);
                    }
                    done = items.Unsocket(row, s.ItemId, (int)s.Socket, items.NewItemId, out why);
                    if (done is not null && ItemModStats.EquipmentRows.Contains(row))
                    {
                        if (HideoutCatalog.ByArea(player.Layout.Hash) is not null)
                        {
                            double now = AreaTime(player);
                            foreach (var fighter in player.Summons.Fighters.Values)
                                if (fighter.Definition.Id == "RaiseSpectre" && removedSources.Any(source => source.Id == fighter.Source)
                                    && fighter.Monster is { Dead: false, Life: > 0, Variety: { } variety } && IsItemisedCorpseBody(variety))
                                    releasedSpectres.Add((variety, fighter.Monster.Walk.Position(now), fighter.Monster.Level));
                        }
                        RetireDirectMinionSourcesLocked(player, removedSources);
                        ForgetGemActivation(player, done.Value.Held.Item);
                        RecomputePoolsAndSpeed(player);
                        ReconcileBeastCompanionsLocked(player);
                    }
                }
            }
            else if (StashOf(player) is var open && GemStashTab(player, open, s.InventoryId) is int t)
            {
                at = (open, t);
                done = InStashTab(open, t, s.ItemId, (host, store) => items.UnsocketFrom(host, (int)s.Socket, items.NewItemId, store, out why), out var lost);
                why = lost ?? why;
            }
        }
        if (done is not { } result)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002f unsocket {s}: refused ({why})");
            return;
        }
        var (item, held) = result;
        if (at is (var stash, var inTab))
        {
            // Retail answers an item in a stash tab with the cursor first, then the tab.
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [held]), $"0x00bf cursor: hold gem {held.Id}");
            await SendTabChange(player, stash, inTab, [item.Id], [item], $"0x00bf stash tab {inTab}: item {item.Id} without the gem in socket {s.Socket}");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(s.InventoryId, items.NextRevision(row), [item.Id],
            [EnergyBladeItem(player, row, item)]),
            $"0x00bf inventory {s.InventoryId}: item {item.Id} without the gem in socket {s.Socket}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [], [held]), $"0x00bf cursor: hold gem {held.Id}");
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Instance, instance) && player.ProjectileEpoch == epoch;
        foreach (var (variety, corpseAt, level) in releasedSpectres)
            await PlaceSpectralCorpse(player, variety, corpseAt, level, Current);
        if (ItemModStats.EquipmentRows.Contains(row)) await SendEquipment(player, items);
        await GameEvents.RunInventoryChanged(player, row);
    }

    // Removing a physical source is an explicit deactivation, unlike town travel or a temporary actor restriction.
    public static void ForgetGemActivation(Player player, Item gem)
    {
        var effects = ItemsFor(player).GemEffects(gem).Select(e => SkillsFor(player).EffectId(e)).OfType<string>().ToArray();
        foreach (string effect in effects)
        {
            if (!player.Auras.Values.Any(a => a.EffectId == effect))
                CharacterSaves.SetAuraActive(CharacterName(player), effect, false);
            if (effect == PetrifiedBlood.EffectId)
                CharacterSaves.SetPetrifiedBlood(CharacterName(player), false);
        }
    }

    // A normal (non-cluster) jewel. The PassiveJewels1 pane (Inventories.dat row 23) holds one per allocated passive tree
    // socket; cluster jewels use the expansion cells (see IsLargeClusterJewel).
    public static bool IsNormalJewel(Item item) => Items.ByHash(item.TypeHash) is { Class: "Jewel" or "AbyssJewel" } type
        && !type.Id.StartsWith("Metadata/Items/Jewels/JewelPassiveTreeExpansion", StringComparison.Ordinal);

    /// <summary>A Wildwood charm (ItemClasses AnimalCharm): a single-modifier magic item that goes in one of the
    /// Primalist's three charm sockets, not in an ordinary jewel socket.</summary>
    public static bool IsCharm(Item item) => Items.ByHash(item.TypeHash) is { Class: "AnimalCharm" };

    /// <summary>The Large Cluster Jewel base type: the only cluster jewel the tree sockets take so far (Voices).</summary>
    public const string LargeClusterJewelId = "Metadata/Items/Jewels/JewelPassiveTreeExpansionLarge";

    /// <summary>The cluster jewel size of an item: 2 large, 1 medium, 0 small, null for a normal jewel.</summary>
    public static int? ClusterSize(Item item) => Items.ByHash(item.TypeHash)?.Id switch
    {
        "Metadata/Items/Jewels/JewelPassiveTreeExpansionLarge" => 2,
        "Metadata/Items/Jewels/JewelPassiveTreeExpansionMedium" => 1,
        "Metadata/Items/Jewels/JewelPassiveTreeExpansionSmall" => 0,
        _ => null,
    };

    public static bool IsLargeClusterJewel(Item item) => ClusterSize(item) == 2;

    /// <summary>Whether a jewel fits a pane cell: a normal jewel anywhere, a cluster jewel only in a socket of its own
    /// size (a large tree socket takes a large jewel, a large jewel's cells medium ones, a medium one's cell small
    /// ones). The client builds the layout from the cell's size and pads a jewel that cannot fill it with the empty
    /// <c>affliction_empty_node_</c> ("Nothingness"), so a smaller jewel would offer nodes that grant nothing.</summary>
    public static bool JewelFitsCell(int cell, Item item) => JewelFitsCell(cell, item, atlasCatalog: null, itemCatalog: null);

    public static bool JewelFitsCell(int cell, Item item, AtlasPassives? atlasCatalog) =>
        JewelFitsCell(cell, item, atlasCatalog, itemCatalog: null);

    public static bool JewelFitsCell(int cell, Item item, AtlasPassives? atlasCatalog, ItemCatalog? itemCatalog)
    {
        if (Passives.IsAtlasJewelSlot(cell)) return AtlasClusterPassives.LayoutFor(cell, item, atlasCatalog, itemCatalog) is not null;
        if (IsNormalJewel(item)) return true;
        if ((itemCatalog ?? Items).ByHash(item.TypeHash) is { Cluster: not null } type
            && AtlasClusterPassives.IsAtlasTheme(ClusterJewels.ThemeOf(type, item), item, itemCatalog))
            return false;
        // A cluster jewel of a smaller size also fits a larger socket: the client pads the cell with empty nodes, so
        // the jewel's own passives are the only ones that give stats.
        return ClusterSize(item) is int size && size <= Passives.ClusterCellSize(cell);
    }

    // The signature compiled mods call, from before refundSubtree.
    public static string? ClusterRemovalRefusal(Player player, InventoryItem leaving) => ClusterRemovalRefusal(player, leaving, false);

    /// <summary>Spends one refund point, as a cluster jewel's removal did before Refund Subtree. The game no longer
    /// calls it; kept for compiled mods that do.</summary>
    public static void SpendClusterRemoval(Player player)
    {
        if (player.Character.RefundPoints == 0) return;
        player.Character.RefundPoints--;
        CharacterSaves.SetRefundPoints(CharacterName(player), player.Character.RefundPoints);
        player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy,
            player.Character.Passives, player.Character.MasteryEffects, player.Character.RefundPoints);
    }

    /// <summary>Why this cluster jewel cannot leave its socket, or null: jewels socketed inside it (in its own sockets,
    /// at any depth) must come out first. With its own passives allocated it leaves only by the client's Refund Subtree
    /// (<paramref name="refundSubtree"/>: a right-click pick-up the player confirmed), which needs the refund points
    /// <see cref="ClusterSubtree"/> names; a swap has no such dialog and is refused. Another jewel's passives never block it.</summary>
    public static string? ClusterRemovalRefusal(Player player, InventoryItem leaving, bool refundSubtree = false) =>
        ClusterRemovalRefusal(player, leaving, refundSubtree, atlasActivePreset: null);

    static string? ClusterRemovalRefusal(Player player, InventoryItem leaving, bool refundSubtree, int? atlasActivePreset)
    {
        if (ClusterSize(leaving.Item) is null) return null;
        var items = ItemsOf(player);
        foreach (int cell in ClusterCells(leaving.X))
            if (items.Items(PlayerInventories.PassiveJewels).Any(i => i.X == cell))
                return "take the jewels out of the cluster first";
        if (ClusterOwnPassives(player, leaving) == 0) return null;
        // The tree must not keep listing nodes of a jewel the client no longer has (PassiveAllocation::IsAllocatedLeaf).
        if (!refundSubtree || ClusterSubtree(player, leaving, atlasActivePreset) is not { } subtree)
            return "refund the cluster jewel's passives first";
        if (Passives.IsAtlasJewelSlot(leaving.X))
        {
            // Intentional: an unloaded inactive preset may still hold cluster nodes in this jewel's block.
            if (AtlasPresetsNeedingReload(player).Length > 0)
                return "Atlas passives need reload before removing cluster jewel";
            var catalog = Program.LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
            if (AtlasClusterPassives.LayoutFor(leaving.X, leaving.Item, catalog, ItemsFor(player)) is { } atlasLayout)
            {
                int active = atlasActivePreset ?? AtlasActivePreset(player);
                bool inBlock(ushort id) => id >= atlasLayout.Base && id < atlasLayout.Base + atlasLayout.Total && catalog.Find(id) is null;
                for (int i = 0; i < player.Character.AtlasPassives.Length; i++)
                    if (i != active && player.Character.AtlasPassives[i].Any(inBlock))
                        return "refund the cluster jewel's passives on other Atlas presets first";
            }
        }
        int held = Passives.IsAtlasJewelSlot(leaving.X) ? AtlasRespecPoints(player) : player.Character.RefundPoints;
        return subtree.RefundCost <= held ? null
            : $"refunding the subtree costs {subtree.RefundCost} refund point(s), {held} held";
    }

    /// <summary>The allocated nodes of that one cluster jewel and what refunding them all costs, as the client's Refund
    /// Subtree dialog counts it (0x141f034e0 sums each node's PassiveSkills cost, +0xb2): one refund point for each
    /// allocated jewel socket or keystone, none for a small or a notable. A stale id in the jewel's block (no position of
    /// its layout) goes with it for free: the blocks of two cells never overlap. Null when the jewel's layout is not known,
    /// so its own ids cannot be told from another jewel's.</summary>
    public static (ushort[] Ids, int RefundCost)? ClusterSubtree(Player player, InventoryItem item) =>
        ClusterSubtree(player, item, atlasActivePreset: null);

    static (ushort[] Ids, int RefundCost)? ClusterSubtree(Player player, InventoryItem item, int? atlasActivePreset)
    {
        if (ClusterSize(item.Item) is null) return ([], 0);
        if (Passives.IsAtlasJewelSlot(item.X))
        {
            var catalog = Program.LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
            if (AtlasClusterPassives.LayoutFor(item.X, item.Item, catalog, ItemsFor(player)) is not { } atlasLayout)
                return ClusterOwnPassives(player, item) == 0 ? ([], 0) : null;
            bool inBlock(ushort id) => id >= atlasLayout.Base && id < atlasLayout.Base + atlasLayout.Total && catalog.Find(id) is null;
            int active = atlasActivePreset ?? AtlasActivePreset(player);
            if (active < 0 || active >= player.Character.AtlasPassives.Length)
                return ClusterOwnPassives(player, item) == 0 ? ([], 0) : null;
            ushort[] atlasIds = [.. player.Character.AtlasPassives[active].Where(inBlock).Distinct().Order()];
            // Match stock cluster jewel Refund Subtree (0x141f034e0): 1 refund point for each allocated jewel socket
            // or keystone, 0 for small passives and notables (and stale ids with no layout position).
            int atlasCost = atlasIds.Count(id => atlasLayout.ByOffset.GetValueOrDefault(id - atlasLayout.Base)
                is ClusterJewelLayout.Kind.Socket or ClusterJewelLayout.Kind.Keystone);
            return (atlasIds, atlasCost);
        }
        if (ClusterJewelLayout.For(item.X, item.Item) is not { } layout)
            return ClusterOwnPassives(player, item) == 0 ? ([], 0) : null;
        ushort[] ids = [.. player.Character.ClusterPassives.Where(id => id >= layout.Base && id < layout.Base + layout.Total).Order()];
        int cost = ids.Count(id => layout.ByOffset.GetValueOrDefault(id - layout.Base)
            is ClusterJewelLayout.Kind.Socket or ClusterJewelLayout.Kind.Keystone);
        return (ids, cost);
    }

    /// <summary>What refunding one allocated cluster node costs, as the client prices it (0x141f01860, the row's +0xb2 as in
    /// <see cref="ClusterSubtree"/>): one refund point (or one passive's gold) for a jewel socket or keystone, none for a
    /// small or a notable, nor for a node of a jewel whose layout is not known.</summary>
    public static int ClusterNodeRefundCost(Player player, ushort node)
    {
        foreach (var jewel in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
            if (!Passives.IsAtlasJewelSlot(jewel.X) && ClusterSize(jewel.Item) is not null && ClusterJewelLayout.For(jewel.X, jewel.Item) is { } layout
                && node >= layout.Base && node < layout.Base + layout.Total)
                return layout.ByOffset.GetValueOrDefault(node - layout.Base)
                    is ClusterJewelLayout.Kind.Socket or ClusterJewelLayout.Kind.Keystone ? 1 : 0;
        return 0;
    }

    /// <summary>Whether this cluster node is a jewel socket that holds a jewel: like an ordinary socket
    /// (<see cref="PassiveJewelRemovalRefusal"/>) it cannot be refunded until that jewel is taken out.</summary>
    public static bool ClusterSocketHoldsJewel(Player player, ushort node)
    {
        var jewels = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
        foreach (var jewel in jewels)
            if (!Passives.IsAtlasJewelSlot(jewel.X) && ClusterSize(jewel.Item) is not null && ClusterJewelLayout.For(jewel.X, jewel.Item) is { } layout)
                foreach (var (cell, offset) in layout.ChildSockets)
                    if (layout.Base + offset == node && jewels.Any(i => i.X == cell)) return true;
        return false;
    }

    /// <summary>A leaving cluster jewel's subtree refund: the cluster passives that stay and the refund points left.</summary>
    sealed record ClusterSubtreeRefund(HashSet<ushort> Kept, ushort RefundPoints, int Nodes, int Cost);

    /// <summary>Saves a leaving cluster jewel's subtree refund: its allocated nodes go (each returns its passive point)
    /// and the refund points the dialog named are spent. The caller holds the transaction and applies the result to the
    /// character only after it committed (<see cref="ApplyClusterSubtreeRefund"/>), so a rollback leaves both as they were.</summary>
    static ClusterSubtreeRefund SaveClusterSubtreeRefund(Player player, ushort[] ids, int cost)
    {
        HashSet<ushort> kept = [.. player.Character.ClusterPassives.Where(id => Array.IndexOf(ids, id) < 0)];
        ushort refunds = (ushort)Math.Max(0, player.Character.RefundPoints - cost);
        CharacterSaves.SetClusterPassives(CharacterName(player), kept);
        if (cost > 0) CharacterSaves.SetRefundPoints(CharacterName(player), refunds);
        return new(kept, refunds, ids.Length, cost);
    }

    static void ApplyClusterSubtreeRefund(Player player, ClusterSubtreeRefund refund)
    {
        player.Character.SetClusterPassives(refund.Kept);
        player.Character.RefundPoints = refund.RefundPoints;
        player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy,
            player.Character.Passives, player.Character.MasteryEffects, refund.RefundPoints);
        Console.WriteLine($"[gateway] {CharacterName(player)}: cluster subtree refunded ({refund.Nodes} node(s), {refund.Cost} refund point(s))");
    }

    /// <summary>A leaving Atlas cluster jewel's subtree refund: the presets that stay and which presets changed.</summary>
    sealed record AtlasClusterSubtreeRefund(List<ushort>[] Presets, int[] ChangedPresets, int Nodes, int Cost);

    static AtlasClusterSubtreeRefund SaveAtlasClusterSubtreeRefund(Player player, int active, InventoryItem leaving)
    {
        var catalog = Program.LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        var atlasLayout = AtlasClusterPassives.LayoutFor(leaving.X, leaving.Item, catalog, ItemsFor(player));
        var saved = LoadAccountAtlasPassives(PersonalStashOf(player));
        int presetCount = saved?.Presets.Count ?? player.Character.AtlasPassives.Length;
        if (active < 0 || active >= presetCount)
            throw new AtlasJewelPickupAbortedException($"Atlas active preset {active} is out of range.");
        var nextPresets = new List<ushort>[presetCount];
        if (atlasLayout is null)
        {
            int? fallbackBlock = Passives.ClusterBlockBase(leaving.X);
            if (fallbackBlock is null && ClusterSize(leaving.Item) is not null)
                throw new AtlasJewelPickupAbortedException("Atlas cluster jewel layout is unavailable; refusing to remove.");
            bool InFallbackBlock(ushort id) => fallbackBlock is int b
                && id >= b && id < b + PassiveTree.ClusterBlockSize && catalog.Find(id) is null;
            for (int i = 0; i < presetCount; i++)
            {
                IReadOnlyList<ushort> source = saved is not null ? saved.Presets[i] : player.Character.AtlasPassives[i];
                if (source.Any(InFallbackBlock))
                    throw new AtlasJewelPickupAbortedException(ClusterSize(leaving.Item) is null
                        ? "Atlas socket still has allocated cluster passive nodes in its fallback block; refusing to remove."
                        : "Atlas cluster jewel layout is unavailable; refusing to remove.");
                nextPresets[i] = [.. source];
            }
            return new(nextPresets, [], 0, 0);
        }
        bool InBlock(ushort id) => id >= atlasLayout.Base && id < atlasLayout.Base + atlasLayout.Total && catalog.Find(id) is null;
        var changed = new List<int>();
        ushort[] effectiveIds = [];
        int effectiveCost = 0;
        for (int i = 0; i < presetCount; i++)
        {
            IReadOnlyList<ushort> source = saved is not null ? saved.Presets[i] : player.Character.AtlasPassives[i];
            if (i != active)
            {
                if (source.Any(InBlock))
                    throw new AtlasJewelPickupAbortedException("refund the cluster jewel's passives on other Atlas presets first");
                nextPresets[i] = [.. source];
                continue;
            }
            effectiveIds = [.. source.Where(InBlock).Distinct().Order()];
            effectiveCost = effectiveIds.Count(id => atlasLayout.ByOffset.GetValueOrDefault(id - atlasLayout.Base)
                is ClusterJewelLayout.Kind.Socket or ClusterJewelLayout.Kind.Keystone);
            var kept = source.Where(id => Array.IndexOf(effectiveIds, id) < 0).ToList();
            nextPresets[i] = kept;
            if (kept.Count != source.Count) changed.Add(i);
        }
        if (effectiveIds.Length == 0)
            return new(nextPresets, [], 0, 0);
        // SaveAccountAtlasPassives preserves any preset needing reload, so refuse rather than leave orphaned nodes.
        if (AtlasPresetsNeedingReload(player).Length > 0)
            throw new AtlasJewelPickupAbortedException("Atlas passives need reload before removing cluster jewel");
        ushort held = AtlasRespecPoints(player);
        if (held < effectiveCost)
            throw new AtlasJewelPickupAbortedException($"refunding the subtree costs {effectiveCost} refund point(s), {held} held");
        ushort refunds = (ushort)(held - effectiveCost);
        try
        {
            SaveAccountAtlasPassives(player, nextPresets, saved?.Points ?? player.Character.AtlasPassivePoints);
        }
        catch (AtlasPassivesCasExhaustedException ex)
        {
            throw new AtlasJewelPickupAbortedException(ex.Message, ex);
        }
        if (effectiveCost > 0) SetAtlasRespecPoints(player, refunds);
        return new(nextPresets, [.. changed], effectiveIds.Length, effectiveCost);
    }

    static void ApplyAtlasClusterSubtreeRefund(Player player, AtlasClusterSubtreeRefund refund)
    {
        for (int i = 0; i < refund.Presets.Length && i < player.Character.AtlasPassives.Length; i++)
        {
            if (ReferenceEquals(player.Character.AtlasPassives[i], refund.Presets[i])) continue;
            player.Character.AtlasPassives[i].Clear();
            player.Character.AtlasPassives[i].AddRange(refund.Presets[i]);
        }
        Console.WriteLine($"[gateway] {CharacterName(player)}: Atlas cluster subtree refunded ({refund.Nodes} node(s), {refund.Cost} refund point(s))");
    }

    /// <summary>Every expansion cell a cluster jewel in this pane cell creates, its own sockets' included.</summary>
    public static IEnumerable<int> ClusterCells(int cell)
    {
        foreach (int child in Passives.ClusterSlots(cell))
        {
            yield return child;
            foreach (int nested in ClusterCells(child)) yield return nested;
        }
    }

    /// <summary>The allocated passives of that one cluster jewel: the ids in a tree socket's block (its sockets
    /// excluded), or an expansion cell's share of the ids outside every tree socket block, in pane order.</summary>
    public static int ClusterOwnPassives(Player player, InventoryItem item)
    {
        if (ClusterSize(item.Item) is null) return 0;
        if (Passives.IsAtlasJewelSlot(item.X))
            return AtlasClusterPassives.AllocatedClusterNodesForCell(player, item.X, item.Item);
        var allocated = player.Character.ClusterPassives;
        // A mapped jewel (a tree socket or a measured expansion cell) owns exactly the ids its layout puts on a small or
        // notable position: an id outside that block, such as a stale one the client no longer builds, must not block
        // the jewel's removal.
        if (ClusterJewelLayout.For(item.X, item.Item) is { } layout)
            return allocated.Count(id => id >= layout.Base && id < layout.Base + layout.Total
                && layout.ByOffset.GetValueOrDefault(id - layout.Base) != ClusterJewelLayout.Kind.None);
        if (Passives.ClusterBlockBase(item.X) is int block)
            return allocated.Count(id => id >= block && id < block + 12);
        var items = ItemsOf(player);
        int known = 0;
        foreach (var other in items.Items(PlayerInventories.PassiveJewels)
                     .Where(i => !Passives.IsAtlasJewelSlot(i.X) && ClusterSize(i.Item) is not null))
            if (Passives.ClusterBlockBase(other.X) is int otherBlock)
                known += allocated.Count(id => id >= otherBlock && id < otherBlock + 12);
        int left = allocated.Count - known;
        foreach (var other in items.Items(PlayerInventories.PassiveJewels)
                     .Where(i => !Passives.IsAtlasJewelSlot(i.X) && ClusterSize(i.Item) is not null).OrderBy(i => i.X))
        {
            if (Passives.ClusterBlockBase(other.X) is not null) continue;
            int share = Math.Min(left, ClusterNodeBudget(other.Item));
            if (other.Id == item.Id) return share;
            left -= share;
        }
        return 0;
    }

    /// <summary>The Adorned's modifier: increased effect of jewel socket passives containing corrupted magic jewels.</summary>
    public static ushort? AdornedModHash => Items.Mods.ById("CorruptedMagicJewelModEffectUnique__1")?.Hash;

    /// <summary>The total increased effect The Adorned gives to corrupted magic jewels in passive tree sockets.</summary>
    public static int AdornedPercent(IEnumerable<InventoryItem> treeJewels) =>
        AdornedPercent(treeJewels, Items.Mods);

    /// <summary>The total increased effect The Adorned gives to corrupted magic jewels in passive tree sockets.</summary>
    public static int AdornedPercent(IEnumerable<InventoryItem> treeJewels, ModCatalog mods)
    {
        const uint modEffectStat = Stat.LocalUniqueJewelPassiveJewelSocketModEffectPlusPctWithCorruptedMagicJewelSocketed;
        ushort? adorned = mods.ById("CorruptedMagicJewelModEffectUnique__1")?.Hash;
        long total = 0;
        foreach (var jewel in treeJewels)
        {
            if (jewel.Item.Rarity != ItemRarity.Unique) continue;
            foreach (var mod in ItemModStats.AllMods(jewel.Item))
            {
                if (mods.ByHash(mod.Hash) is { } row)
                {
                    int count = Math.Min(row.Stats.Count, mod.Values.Count);
                    for (int s = 0; s < count; s++)
                        if (row.Stats[s].Id == modEffectStat)
                            total += mod.Values[s];
                }
                else if (adorned is ushort hash && mod.Hash == hash && mod.Values.Count > 0)
                {
                    total += mod.Values[0];
                }
            }
        }
        return (int)Math.Clamp(total, int.MinValue, int.MaxValue);
    }

    static bool IsClusterJewelType(ItemCatalog.BaseType type) =>
        type.Id.StartsWith("Metadata/Items/Jewels/JewelPassiveTreeExpansion", StringComparison.Ordinal);

    /// <summary>A corrupted magic jewel's mods scaled by The Adorned's increased effect. Non-magic, uncorrupted and
    /// non-jewel items are unchanged; ordinary and Abyss jewels scale implicit and explicit modifiers, while cluster
    /// jewels scale implicit modifiers only. Each integer value is multiplied and truncated toward zero.</summary>
    public static Item AdornedJewel(Item item, int percent) =>
        AdornedJewel(item, percent, Items);

    /// <summary>A corrupted magic jewel's mods scaled by The Adorned's increased effect using <paramref name="catalog"/>.</summary>
    public static Item AdornedJewel(Item item, int percent, ItemCatalog? catalog)
    {
        if (percent == 0 || item.Rarity != ItemRarity.Magic || !item.Corrupted || item.Mods.Count == 0) return item;
        bool scaleExplicit;
        if (catalog is not null && catalog.ByHash(item.TypeHash) is { } type)
        {
            if (type.Class is not ("Jewel" or "AbyssJewel")) return item;
            scaleExplicit = !IsClusterJewelType(type);
        }
        else
        {
            scaleExplicit = true;
        }
        // One scaled copy per jewel and percentage: the stat sources' cache compares worn items by reference (and then
        // their mod lists), so a new copy at every build missed it each time.
        if (AdornedJewels.TryGetValue(item, out var kept) && kept.Percent == percent) return kept.Item;
        bool Scales(ModSection section) => section == ModSection.Implicit || (scaleExplicit && section == ModSection.Explicit);
        bool anyScalable = false;
        for (int i = 0; i < item.Mods.Count; i++)
            if (Scales(item.Mods[i].Section) && item.Mods[i].Values.Count > 0) { anyScalable = true; break; }
        if (!anyScalable) return item;
        var mods = new ItemMod[item.Mods.Count];
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var mod = item.Mods[i];
            if (!Scales(mod.Section) || mod.Values.Count == 0) { mods[i] = mod; continue; }
            var values = new int[mod.Values.Count];
            for (int v = 0; v < mod.Values.Count; v++)
                values[v] = (int)Math.Clamp((long)mod.Values[v] * Math.Max(0, 100 + percent) / 100, int.MinValue, int.MaxValue);
            mods[i] = mod with { Values = values };
        }
        var scaled = item with { Mods = mods };
        AdornedJewels.AddOrUpdate(item, new(percent, scaled));
        return scaled;
    }

    static readonly RuleTable<Item, Item> ClusterImplicitViews = new();

    /// <summary>Whether <paramref name="item"/> carries any <see cref="ModSection.Implicit"/> modifier.</summary>
    public static bool HasImplicitMods(Item item)
    {
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Implicit) return true;
        return false;
    }

    /// <summary>Implicit-only item view of a socketed cluster jewel (with corrupted-magic implicits scaled by The Adorned),
    /// keeping cluster explicit modifiers out of <see cref="ItemModStats.Global"/> so they stay unscaled in
    /// <see cref="ClusterJewelStats"/>. Reference-cached for <c>StatSourcesKey</c> reuse.</summary>
    public static Item AdornedClusterImplicitJewel(Item item, int percent, ItemCatalog? catalog)
    {
        var source = AdornedJewel(item, percent, catalog);
        if (ClusterImplicitViews.TryGetValue(source, out var cached)) return cached;
        var implicits = new List<ItemMod>(source.Mods.Count);
        for (int i = 0; i < source.Mods.Count; i++)
            if (source.Mods[i].Section == ModSection.Implicit)
                implicits.Add(source.Mods[i]);
        var view = source with { Mods = [.. implicits], OriginalItem = item };
        ClusterImplicitViews.AddOrUpdate(source, view);
        return view;
    }

    /// <summary>Every modifier of one item raised by an increased-modifier-effect percentage, in every list (implicit,
    /// explicit, enchant …): the game's increased-effect multiplication on each integer value, truncated toward zero
    /// as The Adorned's jewel effect and <c>ItemModStats</c>' own explicit-effect stats are.</summary>
    public static Item ScaledModifiers(Item item, int percent) => percent == 0 ? item : item with
    {
        Mods = [.. item.Mods.Select(mod => mod with
        {
            Values = [.. mod.Values.Select(value =>
                (int)Math.Clamp((long)value * Math.Max(0, 100 + percent) / 100, int.MinValue, int.MaxValue))],
        })],
    };

    static Item CachedScaledQuiver(Item item, int percent)
    {
        if (percent == 0) return item;
        if (ScaledQuivers.TryGetValue(item, out var kept) && kept.Percent == percent) return kept.Item;
        var scaled = ScaledModifiers(item, percent);
        ScaledQuivers.AddOrUpdate(item, new(percent, scaled));
        return scaled;
    }

    /// <summary>The equipped quiver's modifiers raised by <c>quiver_mod_effect_+%</c> (the Bow Mastery's Bow5, "20%
    /// increased bonuses gained from your Equipped Quiver"; Widowhail and Crucible weapon-tree mods also grant it).
    /// Scales every modifier on the quiver, implicit and explicit alike, on a cached copy (preserving reference
    /// equality for stat-source caches) and leaves the item in inventory unchanged. The percentage comes from the
    /// allocated passives and from the other equipped items, never from the quiver's own scaled values.</summary>
    public static IReadOnlyList<Item> WithQuiverModifierEffect(IReadOnlyList<Item> active, ItemCatalog catalog,
        IReadOnlyDictionary<uint, int> passives)
    {
        bool IsQuiver(Item i) => catalog.ByHash(i.TypeHash)?.Class == "Quiver";
        int first = 0;
        while (first < active.Count && !IsQuiver(active[first])) first++;
        if (first == active.Count) return active;
        int percent = passives.GetValueOrDefault(Stat.QuiverModEffectPlusPct);
        foreach (var item in active)
            if (!IsQuiver(item))
                foreach (var (id, value) in ItemModStats.Values(item, catalog.Mods))
                    if (id == Stat.QuiverModEffectPlusPct) percent += value;
        if (percent == 0) return active;
        var scaled = active.ToArray();
        for (int i = first; i < scaled.Length; i++)
            if (IsQuiver(scaled[i])) scaled[i] = CachedScaledQuiver(scaled[i], percent);
        return scaled;
    }

    static readonly RuleTable<Item, ScaledJewel> BoundArmour = new();

    static Item WithBoundModifierEffect(Item item, string? itemClass, int glovesEffect, int bootsEffect)
    {
        int percent = itemClass switch { "Gloves" => glovesEffect, "Boots" => bootsEffect, _ => 0 };
        if (percent == 0) return item;
        if (BoundArmour.TryGetValue(item, out var kept) && kept.Percent == percent) return kept.Item;
        var scaled = ScaledModifiers(item, percent);
        BoundArmour.AddOrUpdate(item, new(percent, scaled));
        return scaled;
    }

    static IReadOnlyList<Item> WithWornModifierEffects(IReadOnlyList<Item> active, ItemCatalog catalog,
        IReadOnlyDictionary<uint, int> passives)
    {
        active = WithQuiverModifierEffect(active, catalog, passives);
        int gloves = passives.GetValueOrDefault(Stat.GlovesModEffectPlusPct);
        int boots = passives.GetValueOrDefault(Stat.BootsModEffectPlusPct);
        if (gloves == 0 && boots == 0) return active;
        Item[]? scaled = null;
        for (int i = 0; i < active.Count; i++)
        {
            var item = active[i];
            var adjusted = WithBoundModifierEffect(item, catalog.ByHash(item.TypeHash)?.Class, gloves, boots);
            if (!ReferenceEquals(item, adjusted)) (scaled ??= active.ToArray())[i] = adjusted;
        }
        return scaled ?? active;
    }

    sealed record ScaledJewel(int Percent, Item Item);
    static readonly RuleTable<Item, ScaledJewel> AdornedJewels = new();
    static readonly RuleTable<Item, ScaledJewel> ScaledQuivers = new();

    /// <summary>Why this jewel exceeds a unique-jewel quantity limit given the other jewels already socketed in
    /// passive-tree/cluster sockets, or null. Shared by socket placement, save normalization and imported builds so a
    /// loaded or imported duplicate cannot keep contributing stats.</summary>
    internal static string? SocketedJewelLimitRefusal(ItemCatalog catalog, UniqueCatalog uniques,
        IReadOnlyList<InventoryItem> otherPlaced, Item item)
    {
        var jewelMods = catalog.Mods;
        var limits = catalog.Limits;
        bool spectrum = GrandSpectrum.IsSpectrum(item, jewelMods);
        if (spectrum)
        {
            int limit = limits.Get("grand_spectrum", 3);
            if (limit > 0 && otherPlaced.Count(placed => GrandSpectrum.IsSpectrum(placed.Item, jewelMods)) >= limit)
                return $"only {limit} Grand Spectrum jewels can be socketed";
        }
        if (TimelessJewelCatalog.IsHistoric(item, catalog))
        {
            int limit = limits.Get("timeless_jewel", SystemSettings.Default.TimelessJewelLimit);
            int existing = otherPlaced.Count(placed => TimelessJewelCatalog.IsHistoric(placed.Item, catalog));
            if (limit > 0 && existing + 1 > limit)
                return limit == 1 ? "only one Historic jewel can be socketed" : $"only {limit} Historic jewels can be socketed";
        }
        var radius = RadiusJewelCatalogue.ReadConversion(item, jewelMods);
        var radiusEntry = RadiusJewelCatalogue.EntryOf(item, jewelMods);
        bool impossibleEscape = ImpossibleEscapeCatalogue.Read(item, jewelMods) is not null;
        if (!spectrum && radius is not { TattooEffectPct: > 0 } && radiusEntry is null && !impossibleEscape
            && item.Rarity == ItemRarity.Unique && item.NameWords is [var nameWord])
        {
            var limitedJewel = uniques.All.FirstOrDefault(d => d.JewelLimit > 0 && uniques.NameWord(d) == nameWord);
            if (limitedJewel is not null && otherPlaced.Count(j =>
                j.Item.Rarity == ItemRarity.Unique && j.Item.NameWords.Contains(nameWord)) >= limitedJewel.JewelLimit)
                return $"only {limitedJewel.JewelLimit} {limitedJewel.Name} can be socketed";
        }
        if (impossibleEscape)
        {
            int limit = limits.Get("impossible_escape", SystemSettings.Default.ImpossibleEscapeLimit);
            if (limit > 0)
            {
                int held = otherPlaced.Count(i => ImpossibleEscapeCatalogue.Read(i.Item, jewelMods) is not null);
                if (held >= limit) return limit == 1
                    ? "only 1 Impossible Escape can be socketed"
                    : $"only {limit} Impossible Escape can be socketed";
            }
        }
        if (radius is { TattooEffectPct: > 0 })
        {
            int limit = limits.Get("radius:Warrior's Tale", 1);
            if (limit > 0 && otherPlaced.Count(placed =>
                RadiusJewelCatalogue.ReadConversion(placed.Item, jewelMods) is { TattooEffectPct: > 0 }) >= limit)
                return $"only {limit} Warrior's Tale can be socketed";
        }
        if (radiusEntry is { } limited)
        {
            int baseLimit = limited.Limit > 0 ? limited.Limit : SystemSettings.Default.RadiusJewelDefaultLimit;
            int limit = limits.Get($"radius:{limited.Name}", baseLimit);
            if (limit > 0 && otherPlaced.Count(i => RadiusJewelCatalogue.IsSameEntry(i.Item, item, jewelMods)) >= limit)
                return $"only {limit} {limited.Name} can be socketed";
        }
        if (IsSurvivalJewel(item, jewelMods) && otherPlaced.Any(i => IsSurvivalJewel(i.Item, jewelMods)))
            return "only 1 Survival jewel can be socketed";
        return null;
    }

    // Stats.dat marks local_is_survival_jewel with IsLocal = 0, so ItemModStats.Local omits it; scan the mods directly.
    static bool IsSurvivalJewel(Item item, ModCatalog mods)
    {
        if (item.Rarity != ItemRarity.Unique) return false;
        foreach (var mod in item.Mods)
        {
            if (mods.ByHash(mod.Hash) is not { } row) continue;
            for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                if (row.Stats[i].Id == Stat.LocalIsSurvivalJewel && mod.Values[i] != 0)
                    return true;
        }
        return false;
    }

    /// <summary>Why a held item cannot go into PassiveJewels1 at (x, y), or null: the slot must be an ordinary large
    /// jewel socket whose passive node is allocated, or a cluster jewel's expansion socket whose jewel is socketed,
    /// and the item a normal jewel (a large cluster jewel goes into a tree socket only).</summary>
    public static string? PassiveJewelRefusal(Player player, int x, int y, Item? item)
    {
        if (y != 0) return "a passive jewel socket is one cell";
        if (Passives.CharmNodeForSlot(x) is { } charmNode)
        {
            if (item is null) return "no held item";
            if (ItemsFor(player).ByHash(item.TypeHash) is not { } charmType) return "unknown item type";
            if (charmType.Class != "AnimalCharm") return "only a Wildwood charm goes in a charm socket";
            if (!player.Character.Passives.Contains(charmNode) && !player.Character.DescendancyNodes.Contains(charmNode))
                return "the charm socket is not allocated";
            int charmNeeds = SentLevelRequirement(item, charmType.DropLevel, ItemsFor(player).Mods);
            return RequirementLevelRefusal(player, charmType.Name, charmNeeds);
        }
        if (Passives.IsAtlasJewelSlot(x))
        {
            int preset = AtlasActivePreset(player);
            if (preset < 0 || preset >= player.Character.AtlasPassives.Length)
                return "no active Atlas preset";
            var atlasCatalog = LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
            var atlasItems = ItemsFor(player);
            var atlasJewels = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
            if (Passives.AtlasJewelNodeForSlot(x) is ushort atlasSocket)
            {
                if (!player.Character.AtlasPassives[preset].Contains(atlasSocket))
                    return "the Atlas jewel socket is not allocated";
            }
            else if (!AtlasClusterSlotOpen(atlasJewels, player.Character.AtlasPassives[preset], x, atlasCatalog, atlasItems))
            {
                return "that cluster jewel socket is not open";
            }
            if (AtlasPresetsNeedingReload(player).Contains(preset))
                return $"Atlas preset {preset + 1} has saved passives that could not be loaded";
            if (item is null) return "no held item";
            if (!item.Identified) return "identify the jewel before socketing it";
            if (atlasItems.ByHash(item.TypeHash) is not { } atlasJewelType) return "unknown item type";
            if (Passives.ClusterNodeForSlot(x) is not null
                && ClusterSize(item) is int nestedSize
                && TryClusterHost(Passives, atlasJewels, x, out var atlasParentHolder, out _, atlasCatalog, atlasItems)
                && ClusterSize(atlasParentHolder.Item) is int atlasParentSize
                && nestedSize >= atlasParentSize)
                return $"{atlasJewelType.Name} does not fit inside this cluster socket";
            if (!JewelFitsCell(x, item, atlasCatalog, atlasItems)) return "this socket requires a compatible Atlas cluster jewel";
            if (TimelessJewelCatalog.IsHistoric(item, atlasItems)
                && HistoricLimitRefusal(player, ActiveHistoricJewelCount(player, skipPassiveCell: x, atlas: true), 1) is { } atlasHistoricRefusal)
                return atlasHistoricRefusal;
            var atlasOtherPlaced = atlasJewels
                .Where(placed => Passives.IsAtlasJewelSlot(placed.X) && placed.X != x).ToArray();
            if (SocketedJewelLimitRefusal(atlasItems, UniquesFor(player), atlasOtherPlaced, item) is { } atlasLimitRefusal)
                return atlasLimitRefusal;
            int atlasNeeds = SentLevelRequirement(item, atlasJewelType.DropLevel, atlasItems.Mods);
            return RequirementLevelRefusal(player, atlasJewelType.Name, atlasNeeds);
        }
        bool expansion = Passives.ClusterNodeForSlot(x) is not null;
        if (!expansion && Passives.JewelNodeForSlot(x) is not { } node) return "not a passive jewel socket";
        if (expansion)
        {
            if (!ClusterSlotOpen(player, x)) return "that cluster jewel socket is not open";
        }
        else
        {
            if (!player.Character.Passives.Contains(Passives.JewelNodeForSlot(x)!.Value)) return "the passive jewel socket is not allocated";
        }
        if (item is null) return "no held item";
        if (!item.Identified) return "identify the jewel before socketing it";
        if (ItemsFor(player).ByHash(item.TypeHash) is not { } type) return "unknown item type";
        if (type.Class is not ("Jewel" or "AbyssJewel")) return $"{type.Class} does not go in a passive jewel socket";
        var charItems = ItemsFor(player);
        if (!IsNormalJewel(item))
        {
            if (ClusterSize(item) is not int clusterSize) return "that cluster jewel size is not supported yet";
            if (ClusterNodeBudget(item, atlasCatalog: null, charItems) <= 0) return "this cluster jewel has no passive skills to expand";
            if (expansion && TryClusterHost(Passives, ItemsOf(player).Items(PlayerInventories.PassiveJewels), x, out var parentHolder, out _, atlasCatalog: null, charItems)
                && ClusterSize(parentHolder.Item) is int parentSize && clusterSize >= parentSize)
                return $"{type.Name} does not fit inside this cluster socket";
        }
        var jewelMods = ItemsFor(player).Mods;
        bool spectrum = GrandSpectrum.IsSpectrum(item, jewelMods);
        if (TimelessJewelCatalog.IsHistoric(item, ItemsFor(player)))
        {
            if (expansion && TimelessJewelCatalog.IsTimeless(item, ItemsFor(player)))
                return "timeless jewels go in an ordinary passive tree socket";
            if (HistoricLimitRefusal(player, ActiveHistoricJewelCount(player, skipPassiveCell: x), 1) is { } historicRefusal)
                return historicRefusal;
        }
        var otherPlaced = ItemsOf(player).Items(PlayerInventories.PassiveJewels)
            .Where(placed => !Passives.IsAtlasJewelSlot(placed.X) && placed.X != x).ToArray();
        if (SocketedJewelLimitRefusal(ItemsFor(player), UniquesFor(player), otherPlaced, item) is { } limitRefusal)
            return limitRefusal;
        if (!JewelFitsCell(x, item, atlasCatalog: null, ItemsFor(player))) return $"{type.Name} does not fit this socket";
        int needs = SentLevelRequirement(item, type.DropLevel, ItemsFor(player).Mods);
        return RequirementLevelRefusal(player, type.Name, needs);
    }

    /// <summary>The passive nodes a cluster jewel adds, its sockets excluded. "Adds N Passive Skills" counts the sockets
    /// as passive skills too, so a large jewel with 8 passives and 2 sockets has 6 small/notable passives and 2 sockets
    /// (Voices is the exception: its empty passives come on top of its sockets).</summary>
    public static int ClusterPassiveCount(Item item) =>
        Math.Max(0, ClusterNodeBudget(item) - ClusterSocketCount(item));

    /// <summary>The allocatable nodes of one cluster jewel: the "Adds N Passive Skills" count (sockets included), or
    /// Voices' empty passives plus its sockets.</summary>
    public static int ClusterNodeBudget(Item item) => ClusterNodeBudget(item, atlasCatalog: null, itemCatalog: null);

    public static int ClusterNodeBudget(Item item, AtlasPassives? atlasCatalog, ItemCatalog? itemCatalog = null)
    {
        if (ClusterSize(item) is null) return 0;
        var items = itemCatalog ?? Items;
        var local = ItemModStats.Local(item, items.Mods);
        int empty = local.GetValueOrDefault(Stat.LocalUniqueJewelGrantsXEmptyPassives);
        if (empty > 0) return empty + ClusterSocketCount(item, items);
        if (ClusterSize(item) == 0)
        {
            if (atlasCatalog is not null)
            {
                if (ClusterJewelStats.KeystoneStats(item, items).Any(s =>
                    ClusterJewelStats.SpecialSkillId(s) is { } id && atlasCatalog.FindById(id) is { IsKeystone: true }))
                    return 1;
            }
            else if (items.ByHash(item.TypeHash) is { } type && AtlasClusterPassives.IsAtlasTheme(ClusterJewels.ThemeOf(type, item), item, items))
            {
                bool checkHardMode = HardModeAtlasPassives.Loaded;
                if (AtlasPassiveNodes.Loaded && ClusterJewelStats.KeystoneStats(item, items).Any(s =>
                    ClusterJewelStats.SpecialSkillId(s) is { } id
                    && AtlasPassiveNodes.FindById(id) is { IsKeystone: true }
                    && (!checkHardMode || HardModeAtlasPassives.FindById(id) is { IsKeystone: true })))
                    return 1;
            }
            else if (ClusterJewelStats.Keystone(item, tree: null, items) is not null)
                return 1;
        }
        return Math.Max(0, local.GetValueOrDefault(Stat.LocalJewelExpansionPassiveNodeCount));
    }

    /// <summary>The cluster jewel nodes a character can have allocated: the allocatable nodes of every socketed cluster
    /// jewel.</summary>
    public static int ClusterNodeBudget(Player player)
    {
        var itemCatalog = ItemsFor(player);
        return ItemsOf(player).Items(PlayerInventories.PassiveJewels)
            .Where(i => ClusterSize(i.Item) is not null
                && (Passives.JewelNodeForSlot(i.X) is not null || ClusterSlotOpen(player, i.X)))
            .Sum(i => ClusterNodeBudget(i.Item, atlasCatalog: null, itemCatalog));
    }

    /// <summary>The jewel sockets a cluster jewel creates: its own override (Voices adds three), else its socket
    /// enchantment (two on a large jewel since 3.11.1, one on a legacy large or a medium), else the base size's two for
    /// large, one for medium, none for small.</summary>
    public static int ClusterSocketCount(Item item) => ClusterSocketCount(item, itemCatalog: null);

    public static int ClusterSocketCount(Item item, ItemCatalog? itemCatalog)
    {
        int size = ClusterSize(item) ?? -1;
        if (size < 0) return 0;
        var items = itemCatalog ?? Items;
        var local = ItemModStats.Local(item, items.Mods);
        int over = local.GetValueOrDefault(Stat.LocalJewelExpansionJewelsCountOverride);
        if (over > 0) return over;
        if (size == 1 && ClusterJewelStats.Entries(item, items).Any(e => e.Stat == Stat.LocalAfflictionJewelDisplaySmallNodesGrantNothing && e.Value != 0))
            return 0; // Megalomaniac: one empty small and three notables.
        // A jewel made before the server wrote the socket enchantment has none and keeps its size's count.
        int sizeSockets = size switch { 2 => 2, 1 => 1, _ => 0 };
        int enchanted = local.GetValueOrDefault(Stat.LocalJewelExpansionJewelsCount);
        if (enchanted > 0) return Math.Min(enchanted, sizeSockets);
        // Atlas rings without a socket enchantment have only small passives. Legacy character jewels keep their defaults.
        return items.ByHash(item.TypeHash) is { } type && AtlasClusterPassives.IsAtlasTheme(ClusterJewels.ThemeOf(type, item), item, items) ? 0 : sizeSockets;
    }

    /// <summary>Finds the socketed cluster jewel that opens expansion <paramref name="cell"/>. Normally it sits in
    /// <see cref="PassiveTree.ClusterParent"/>, except when a medium cluster jewel is socketed directly in an outer
    /// large tree socket: the client (0x141f16a00) opens the middle child's grandchild cell (11-&gt;25, 12-&gt;31,
    /// 13-&gt;37, 15-&gt;43, 17-&gt;49, 20-&gt;55) while the intermediate medium cell stays empty.</summary>
    internal static bool TryClusterHost(PassiveTree tree, IReadOnlyList<InventoryItem> jewels, int cell,
        out InventoryItem host, out ClusterJewelLayout.Layout? layout,
        AtlasPassives? atlasCatalog = null, ItemCatalog? itemCatalog = null)
    {
        if (tree.ClusterParent(cell) is not int parent)
        {
            host = null!;
            layout = null;
            return false;
        }
        for (int i = 0; i < jewels.Count; i++)
        {
            var candidate = jewels[i];
            if (candidate.X != parent) continue;
            host = candidate;
            layout = ClusterJewelLayout.For(parent, candidate.Item, atlasCatalog, itemCatalog);
            return true;
        }
        if (tree.ClusterParent(parent) is int grandparent)
        {
            for (int i = 0; i < jewels.Count; i++)
            {
                var candidate = jewels[i];
                if (candidate.X != grandparent) continue;
                if (ClusterJewelLayout.For(grandparent, candidate.Item, atlasCatalog, itemCatalog) is { } grandLayout
                    && grandLayout.ChildSockets.ContainsKey(cell))
                {
                    host = candidate;
                    layout = grandLayout;
                    return true;
                }
                break;
            }
        }
        host = null!;
        layout = null;
        return false;
    }

    /// <summary>Whether the pane cell's cluster jewel socket exists: it is an expansion cell whose host cell holds a
    /// cluster jewel one size larger (a large one opens its medium cells, a medium one its small cell — including a
    /// medium placed directly in an outer large tree socket) and the cell is one of the sockets that jewel has. The
    /// tree socket must be allocated for the jewel to be there at all, which the socketing path already checks.
    /// Strictly for character passive tree cells; Atlas cluster cells use <see cref="AtlasClusterSlotOpen"/>.</summary>
    public static bool ClusterSlotOpen(Player player, int cell)
    {
        if (Passives.IsAtlasJewelSlot(cell) || Passives.ClusterNodeForSlot(cell) is null) return false;
        var jewels = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
        var itemCatalog = ItemsFor(player);
        if (!TryClusterHost(Passives, jewels, cell, out var holder, out var layout, atlasCatalog: null, itemCatalog)) return false;
        int hostCell = holder.X;
        if (Passives.IsAtlasJewelSlot(hostCell)) return false;
        if (Passives.JewelNodeForSlot(hostCell) is ushort treeNode)
        {
            if (!player.Character.Passives.Contains(treeNode)) return false;
        }
        else if (!ClusterSlotOpen(player, hostCell))
        {
            return false;
        }
        if (ClusterSize(holder.Item) is not int size || size <= 0) return false;
        if (ClusterSocketCount(holder.Item, itemCatalog) <= 0) return false;
        if (layout is not null)
        {
            if (!layout.ChildSockets.TryGetValue(cell, out int offset)) return false;
            return player.Character.ClusterPassives.Contains((ushort)(layout.Base + offset));
        }
        return Passives.ClusterSlots(hostCell).Contains(cell) && size > Passives.ClusterCellSize(cell);
    }

    /// <summary>Whether an Atlas cluster jewel expansion cell is open in the player's active Atlas preset.</summary>
    public static bool AtlasClusterSlotOpen(Player player, int cell)
    {
        int preset = AtlasActivePreset(player);
        if (preset < 0 || preset >= player.Character.AtlasPassives.Length) return false;
        var atlasCatalog = LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        return AtlasClusterSlotOpen(ItemsOf(player).Items(PlayerInventories.PassiveJewels),
            player.Character.AtlasPassives[preset], cell, atlasCatalog, ItemsFor(player));
    }

    static bool AtlasClusterSlotOpenInAnyPreset(Player player, int cell)
    {
        var jewels = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
        var atlasCatalog = LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        var itemCatalog = ItemsFor(player);
        foreach (var preset in player.Character.AtlasPassives)
            if (AtlasClusterSlotOpen(jewels, preset, cell, atlasCatalog, itemCatalog))
                return true;
        return false;
    }

    static bool AtlasClusterSlotOpen(IReadOnlyList<InventoryItem> jewels, IReadOnlyCollection<ushort> allocated, int cell,
        AtlasPassives? atlasCatalog = null, ItemCatalog? itemCatalog = null)
    {
        if (!Passives.IsAtlasJewelSlot(cell) || Passives.ClusterNodeForSlot(cell) is null) return false;
        if (!TryClusterHost(Passives, jewels, cell, out var holder, out var layout, atlasCatalog, itemCatalog)) return false;
        int hostCell = holder.X;
        if (Passives.AtlasJewelNodeForSlot(hostCell) is ushort atlasParent)
        {
            if (!allocated.Contains(atlasParent)) return false;
        }
        else if (!AtlasClusterSlotOpen(jewels, allocated, hostCell, atlasCatalog, itemCatalog))
        {
            return false;
        }
        if (ClusterSize(holder.Item) is not int size || size <= 0) return false;
        if (ClusterSocketCount(holder.Item, itemCatalog) <= 0) return false;
        if (layout is not null)
        {
            if (!layout.ChildSockets.TryGetValue(cell, out int offset)) return false;
            return allocated.Contains((ushort)(layout.Base + offset));
        }
        return Passives.ClusterSlots(hostCell).Contains(cell) && size > Passives.ClusterCellSize(cell);
    }

    /// <summary>Whether a cluster jewel is socketed: in a tree socket (any size the socket takes, so a medium cluster
    /// jewel in a large socket included) or in another cluster jewel's socket. Such a jewel gives the client expansion
    /// nodes, which is what the tree message carries in its cluster list.</summary>
    public static bool ClusterJewelSocketed(Player player)
    {
        var items = ItemsOf(player);
        return items.Items(PlayerInventories.PassiveJewels).Any(i => ClusterSize(i.Item) is not null
            && (Passives.JewelNodeForSlot(i.X) is not null || ClusterSlotOpen(player, i.X)));
    }

    /// <summary>Recomputes and sends the stats after a jewel entered or left a passive tree socket. The pane's own 0xbf
    /// is sent by the item move; this is the 0x1b3/0x2bc half.</summary>
    public static async Task SendPassiveJewelStats(Player player)
    {
        RecomputePoolsAndSpeed(player);
        player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
        player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
        await SendCharacterStats(player, PlayerStatChange.Build);
        // 0x1b3 carries the new maximum; the current life needs its own 0x1b1, or the client keeps it above a maximum
        // that a refund lowered (a "5000 of 4997" overfill).
        var timeless = ItemsOf(player).Items(PlayerInventories.PassiveJewels)
            .Where(i => !Passives.IsAtlasJewelSlot(i.X))
            .Select(i => TimelessJewelCatalog.Read(i.Item, ItemsFor(player).Mods)).FirstOrDefault(s => s is not null);
        Console.WriteLine($"[gateway] {player.Connection.Remote} passive jewel stats: life {player.Pools.Life}, mana {player.Pools.Mana}, " +
            $"melee {player.Pools.MeleePhysicalDamagePct}, " +
            $"{player.Character.ClusterPassives.Count}/{ClusterNodeBudget(player)} cluster node(s)" +
            (timeless is null ? "" : $", timeless {timeless.Name} {timeless.DisplayedSeed} {timeless.ConquerorName}"));
        Note($"0x01b1 player life {player.PlayerLife} (passive jewels)");
        await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (passive jewels)");
        // A Forbidden pair coming or going changes which notable's self buffs show (their stats are already in).
        await Send(player, [], "0x01c1/0x01c2 passive buffs (passive jewels)", atGate: () => ForbiddenPassives.PassiveBuffPresentation(player));
        // ... and which notable the tree draws allocated (0x33's second list).
        if (ForbiddenPassives.DrawnStale(player)) await SendPassives(player);
    }

    /// <summary>Why these ordinary nodes cannot be refunded, or null: a jewel socket that still holds a jewel must be
    /// emptied first (the client has no automatic return of a passive tree jewel).</summary>
    public static string? PassiveJewelRemovalRefusal(Player player, IEnumerable<ushort> removed)
    {
        var items = ItemsOf(player);
        foreach (var node in removed)
        {
            if (Passives.JewelSlotForNode(node) is not int slot) continue;
            if (items.Items(PlayerInventories.PassiveJewels).Any(i => i.X == slot))
                return $"{Passives.Find(node)?.Name ?? "the jewel socket"} has a jewel; take it out first";
        }
        return null;
    }

    // Taking an Intuitive Leap/Thread of Hope out while a passive still depends on its bypass would leave an
    // unconnected node granting stats. Refuse the move until those passives are refunded; the tree validation then
    // proves the remaining allocation.
    public static string? AllocationBypassRemovalRefusal(Player player, InventoryItem leaving)
    {
        if (Passives.ClusterNodeForSlot(leaving.X) is not null) return null;
        bool bypassJewel = RadiusJewelCatalogue.ReadConversion(leaving.Item, ItemsFor(player).Mods)
                is { AllocateDisconnected: true }
            || ImpossibleEscapeCatalogue.Read(leaving.Item, ItemsFor(player).Mods) is not null;
        if (!bypassJewel) return null;
        var bypass = AllocationBypassNodes(player, player.Character.Passives, leaving.Id);
        try
        {
            ValidateOrdinaryPassives(player, player.Character.Passives, player.Character.MainAscendancy, bypass);
            return null;
        }
        catch (AscendancyRuleException)
        {
            return "refund the passives allocated through this jewel first";
        }
    }

    /// <summary>Moves jewels of sockets that are no longer allocated (an old save, a level trim or a refund by another
    /// path) into the main inventory. A jewel in an unknown slot, a cluster jewel in a socket that does not take it and
    /// an unsupported cluster size are moved the same way; when the inventory is full it stays in the pane but its stats
    /// are not counted.</summary>
    public static void NormalizePassiveJewels(Player player)
    {
        var items = ItemsOf(player);
        HashSet<ushort> allocated;
        allocated = [.. player.Character.Passives, .. player.Character.DescendancyNodes];
        static int SocketDepth(int cell) =>
            Passives.JewelNodeForSlot(cell) is not null || Passives.CharmNodeForSlot(cell) is not null || Passives.AtlasJewelNodeForSlot(cell) is not null ? 0
            : Passives.ClusterParent(cell) is int p && (Passives.JewelNodeForSlot(p) is not null || Passives.AtlasJewelNodeForSlot(p) is not null) ? 1 : 2;
        var catalog = ItemsFor(player);
        var uniques = UniquesFor(player);
        var pane = items.Items(PlayerInventories.PassiveJewels).ToList();
        int charWornHistoric = ActiveHistoricJewelCount(player)
            - pane.Count(i => !Passives.IsAtlasJewelSlot(i.X) && TimelessJewelCatalog.IsHistoric(i.Item, catalog));
        int charHistoricKept = 0;
        int atlasHistoricKept = 0;
        var charAccepted = new List<InventoryItem>(pane.Count);
        var atlasAccepted = new List<InventoryItem>();
        var atlasCatalog = LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        var rejectedAtlasCells = new HashSet<int>();
        static bool HasRejectedAtlasAncestor(int cell, HashSet<int> rejected)
        {
            int cur = cell;
            for (int depth = 0; depth < 8; depth++)
            {
                if (Passives.ClusterParent(cur) is not int parent || parent == cur) return false;
                if (rejected.Contains(parent)) return true;
                cur = parent;
            }
            return false;
        }
        foreach (var item in pane.OrderBy(i => SocketDepth(i.X)).ThenBy(i => i.X).ToArray())
        {
            bool isAtlas = Passives.IsAtlasJewelSlot(item.X);
            bool parentRejected = isAtlas && HasRejectedAtlasAncestor(item.X, rejectedAtlasCells);
            bool valid = !parentRejected && item.Item.Identified && (Passives.CharmNodeForSlot(item.X) is { } charmNode
                ? IsCharm(item.Item) && allocated.Contains(charmNode)
                : Passives.AtlasJewelNodeForSlot(item.X) is { } atlasSocket
                    ? player.Character.AtlasPassives.Any(p => p.Contains(atlasSocket)) && JewelFitsCell(item.X, item.Item, atlasCatalog, catalog)
                : isAtlas
                    ? AtlasClusterSlotOpenInAnyPreset(player, item.X) && JewelFitsCell(item.X, item.Item, atlasCatalog, catalog)
                : Passives.ClusterNodeForSlot(item.X) is not null
                    ? ClusterSlotOpen(player, item.X) && JewelFitsCell(item.X, item.Item, atlasCatalog: null, catalog)
                        && !TimelessJewelCatalog.IsTimeless(item.Item, catalog)
                    : Passives.JewelNodeForSlot(item.X) is { } node && allocated.Contains(node) && JewelFitsCell(item.X, item.Item, atlasCatalog: null, catalog));
            bool historic = valid && TimelessJewelCatalog.IsHistoric(item.Item, catalog);
            if (historic && HistoricLimitRefusal(player, isAtlas ? atlasHistoricKept : charWornHistoric + charHistoricKept, 1) is not null)
                valid = false;
            var accepted = isAtlas ? atlasAccepted : charAccepted;
            if (valid && SocketedJewelLimitRefusal(catalog, uniques, accepted, item.Item) is not null)
                valid = false;
            if (valid)
            {
                accepted.Add(item);
                if (historic)
                {
                    if (isAtlas) atlasHistoricKept++;
                    else charHistoricKept++;
                }
                continue;
            }
            if (isAtlas) rejectedAtlasCells.Add(item.X);
            if (ShapeOf(item.Item) is not { } shape
                || items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf) is not { } cell)
            {
                Console.WriteLine($"[gateway] passive jewel {item.Id} at slot {item.X} retained in the pane without stats; no inventory space");
                continue;
            }
            Saves.Atomically(() =>
            {
                if (items.Remove(PlayerInventories.PassiveJewels, item.Id) is not { } removed) return;
                items.Put(PlayerInventories.MainInventory, removed with { X = cell.X, Y = cell.Y });
                Console.WriteLine($"[gateway] passive jewel {item.Id} at unallocated slot {item.X} moved to the inventory");
            });
        }
    }

    // C→S 0x16 /destroy (the town popup's Destroy): the held item is gone.
    public static async Task DestroyHeldItem(Player player)
    {
        if (await TakeHeld(player, ItemsOf(player), "destroyed") is null)
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0016 /destroy: nothing held");
    }

    // The instance's items on the ground, where they were left (InstanceStore): dropped or looted on an earlier connection.
    public static Task SendGroundItems(Player player, bool generated)
    {
        SyncGround(player, generated);
        return Task.CompletedTask;
    }

    // C→S 0x70: a flask key. The flask in that cell of the flask bar spends its charges (S→C 0xbf with the changed item) and
    // its life or mana comes back, instantly or over its recovery time, under the flask_effect_life / _mana buff
    // (13-items.md §8): its quality, its mods and the character's flask stats count (FlaskCharges, FlaskRecovery). Without
    // enough charges, while dead, or when its recovery pools are full, nothing happens. A utility flask goes to UseUtilityFlask.
    public static async Task UseFlask(Player player, uint slot)
    {
        if (!CurrentGameWork) return;
        var items = ItemsOf(player);
        var flask = items.Items(PlayerInventories.Flask).FirstOrDefault(i => i.X == slot);
        if (flask is not null && ItemsFor(player).ByHash(flask.Item.TypeHash) is { } tinctureType && ItemsFor(player).TinctureOf(tinctureType) is { } tincture)
        {
            await UseTincture(player, slot, flask, tinctureType, tincture);
            return;
        }
        if (flask is not null && ItemsFor(player).ByHash(flask.Item.TypeHash) is { } utilityType && ItemsFor(player).UtilityFlaskOf(utilityType) is { } utility)
        {
            await UseUtilityFlask(player, slot, flask, utilityType, utility);
            return;
        }
        if (flask is null || ItemsFor(player).ByHash(flask.Item.TypeHash) is not { } type || ItemsFor(player).FlaskOf(type) is not { } use)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot}: {(flask is null ? "no flask there" : "not a flask (not handled)")}");
            return;
        }
        Dictionary<uint, int> character;
        int playerLevel;
        // Keep level and coefficient sources in one use snapshot, including across the asynchronous charge spend.
        playerLevel = player.Pools.Level;
        character = new Dictionary<uint, int>(CharacterPlayerStats(player));
        int Get(uint key) => character.GetValueOrDefault(key);
        var local = ItemModStats.Local(flask.Item, ItemsFor(player).Mods);
        var charges = FlaskCharges.Of(use, local, Get);
        if (player.PlayerLife == 0 || Flasks.Spend(flask.Item, charges) is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): {(player.PlayerLife == 0 ? "dead" : $"{flask.Item.Charges}/{charges.MaxCharges} charges, a use needs {charges.ChargesPerUse}")}");
            return;
        }
        bool canRecover, copyLife;
        FlaskRecovery.Use r;
        ResourceEffectsState recoveryOwner;
        var flaskCharacter = WithFlaskSlotEffect(player, (byte)slot, flask.Item, Get);
        double finalMultiplier = MapFlaskEffectMultiplier(player);
        recoveryOwner = ResourceEffectsOf(player);
        bool countsAsLowLife = Get(Stat.YouCountAsLowLifeWhileNotOnFullLife) != 0
                && !CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, character)
            || Get(Stat.YouCountAsLowLifeWhileAffectedByVulnerability) != 0
                && (Get(Stat.CursedByVulnerability) != 0 || Get(Stat.YouAreCursedWithVulnerability) != 0);
        r = FlaskRecovery.For(use, flask.Item, local,
            stat => flaskCharacter(stat) + (stat == Stat.FlaskLifeToRecoverPlusPct ? Lifetap.FlaskRecovery(player) : 0),
            player.PlayerLife, player.PlayerMaxLife, playerLevel, finalMultiplier,
            lifeAmountMultiplier: Get(Stat.KeystoneEmperorsHeart) != 0 ? .7 : 1,
            mana: player.PlayerMana, maxMana: (uint)Math.Max(0, player.Pools.Mana), countsAsLowLife: countsAsLowLife);
        copyLife = ManaFlaskCopiesLife(r, character);
        string? RecoveryUseRestriction(Func<uint, int> read)
        {
            if (use.LifePerUse > 0 && read(Stat.CannotUseLifeFlasks) != 0) return "life flask use disabled";
            if (use.ManaPerUse > 0 && read(Stat.CannotUseManaFlasks) != 0) return "mana flask use disabled";
            return null;
        }
        string? blockedReason = RecoveryUseRestriction(Get);
        bool RecoveryTargetAvailable(Func<uint, int> read)
        {
            uint lifeCap = LifeCap(player);
            bool lifeStaysAtFull = read(Stat.LifeFlaskEffectsAreNotRemovedAtFullLife) > 0;
            bool manaStaysAtFull = local.GetValueOrDefault(Stat.LocalFlaskEffectNotRemovedAtFullMana) > 0
                || read(Stat.ManaFlaskEffectsAreNotRemovedAtFullMana) > 0;
            bool sharesLife = use.LifePerUse > 0 || copyLife
                || use.ManaPerUse > 0 && read(Stat.RecoverPctMaximumLifeOnManaFlaskUse) > 0;
            bool manaAvailable = use.ManaPerUse <= 0 || player.PlayerMana < (uint)UnreservedMana(player);
            return read(Stat.CannotBeAffectedByFlasks) == 0
                && (Flasks.CanRecover(use, player.PlayerLife, lifeCap, player.PlayerMana, (uint)UnreservedMana(player),
                        lifeStaysAtFull, manaStaysAtFull)
                    || copyLife && player.PlayerLife < lifeCap || use.LifePerUse > 0 && CanRecoverFlaskEnergyShield(player, read)
                    || ConditionalFlaskAilmentProtectionTriggered(player, local, AreaTime(player)))
                || CanRecoverRaisedMinionsWithFlask(player, use, local, read)
                || sharesLife && AllyFlaskShare(read) > 0 && (use.LifePerUse > 0 || manaAvailable);
        }
        canRecover = blockedReason is null && RecoveryTargetAvailable(Get);
        bool CurrentRecovery()
        {
            if (!ResourceEffectsCurrent(player, recoveryOwner) || !CurrentGameWork || player.LeavingArea || player.PlayerLife == 0
                || !items.Items(PlayerInventories.Flask).Any(i => i.Id == flask.Id && i.X == slot)) return false;
            var current = CharacterPlayerStats(player);
            return RecoveryUseRestriction(current.GetValueOrDefault) is null && RecoveryTargetAvailable(current.GetValueOrDefault);
        }
        if (!canRecover)
        {
            string reason = blockedReason ?? "recovery pools full";
            await Send(player, InstanceItems.ItemUsed(flask.Item.TypeHash,
                PlayerInventories.InventoryId(PlayerInventories.Flask), flask.Id, result: 0x4e2),
                $"0x0263 flask {slot} ({type.Name}) refused: {reason} (0x4e2), charges unchanged");
            // The client can hold a lower pool than the server (a use it started but the server did not pay for): the
            // refusal carries the authoritative value, so the orb and the next press agree.
            if (use.LifePerUse > 0)
            {
                uint life;
                life = player.PlayerLife;
                Note($"0x01b1 player life {life} (full pool, flask refused)");
            }
            if (use.ManaPerUse > 0)
                await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (full pool, flask refused)");
            return;
        }
        if (!CurrentRecovery()) return;
        // The flask's "during effect" mods (Divination Distillate), scaled by its increased effect.
        var during = UtilityFlasks.DuringEffectSources(local,
            FlaskEffectScaling.Multiplier(flaskCharacter, playerLevel, local.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct),
                finalMultiplier: finalMultiplier));
        // This flag stays with its paid recovery rather than entering the reusable character stat snapshot.
        uint freeMana = Stat.LocalUniqueFlaskNoManaCostWhileHealing;
        if (local.GetValueOrDefault(freeMana) != 0)
            during.Add(new("recovery mana cost waiver", freeMana, 1));
        int? deathEpoch = null;
        await SpendFlask(player, flask, charges, slot, CurrentRecovery, spent =>
        {
            var current = CharacterPlayerStats(player);
            deathEpoch = AcceptRecoveryFlaskLocked(player, slot, spent, type, use, r, copyLife, local, current.GetValueOrDefault,
                current.GetValueOrDefault(Stat.CannotBeAffectedByFlasks) == 0, during);
        });
        if (deathEpoch is int epoch)
            await RunOnAreaFrame(player, () => PlayerDiedAtEpoch(player, $"death from {type.Name}", epoch));
        else if (local.GetValueOrDefault(Stat.LocalFlaskRemoveCursesOnUse) != 0 && CurrentRecovery())
        {
            await MapHarbinger.ClearHarbingerPlayerCursesAsync(player);
            await PublishFlaskChanges(player);
        }
    }

    // Gives each life, mana and utility flask in the flask bar up to `charges` charges (int.MaxValue: full) and saves them (or, for
    // the refills of kills and the like, lets them wait for the next save: PlayerInventories.ChangeUnsaved): the
    // flasks that changed.
    public static List<InventoryItem> FillFlasks(PlayerInventories items, int charges, bool saveNow = true, ItemCatalog? catalog = null) =>
        Flasks.Fill(items, catalog ?? Items, charges, saveNow);

    // FillFlasks, and the changed flasks to the client (one S→C 0xbf).
    public static Task GainFlaskCharges(Player player, int charges, string why)
    {
        if (charges != int.MaxValue) return GainFlaskCharges(player, (_, _) => charges, why);
        return ChangeFlaskBar(player, items =>
        {
            var catalog = ItemsFor(player);
            var stats = PlayerStatValues(player);
            var changed = Flasks.Fill(items, catalog, charges, saveNow: false,
                canGain: flask => CanGainFlaskCharges(player, flask, null, stats));
            List<(InventoryItem Flask, IReadOnlyDictionary<uint, int> Local)>? fullCandidates = null;
            var flasks = Flasks.OrderedBar(items);
            for (int i = 0; i < flasks.Count; i++)
            {
                var flask = flasks[i];
                bool wasChanged = false;
                for (int j = 0; j < changed.Count; j++)
                    if (changed[j].Id == flask.Id) { wasChanged = true; break; }
                if (wasChanged) continue;
                if (catalog.ByHash(flask.Item.TypeHash) is not { } type
                    || catalog.FlaskChargesOf(type) is not { } baseCharges) continue;
                var local = FlaskLocalStats(player, flask.Item);
                if (flask.Item.Charges >= FlaskCharges.Of(baseCharges, local).MaxCharges
                    && FlaskEnchantments.Matches(local, FlaskEnchantments.Trigger.Full, flask.X, flask.X,
                        active: false)
                    && CanGainFlaskCharges(player, flask, local, stats))
                    (fullCandidates ??= []).Add((flask, local));
            }
            return changed.Count == 0 && fullCandidates is null
                ? null
                : new FlaskBarChange(changed.Count == 0 ? [] : [.. changed.Select(c => c.Id)],
                    changed, fullCandidates, stats);
        }, changed =>
            $"0x00c6 flasks: {string.Join(", ", changed.Select(c => $"{c.X}: {c.Item.Charges}"))} charges ({why})",
            retainOutput: false);
    }

    // A new character's class weapon lies on the ground a few cells from where it appears, as on the real game's Twilight
    // Strand, until it is picked up (PlayerInventories.StartWeapon): put once into each instance it enters outside towns.
    public static async Task PlaceStartWeapon(Player player)
    {
        if (!GameEvents.AllowsLoot(player)) return;
        if (ItemsOf(player).StartWeapon is not { } weapon || WaypointCatalog.Areas.IsTown(player.Layout.Hash)) return;
        // PoE's isometric screen-up axis is (+1, +1). Place the starter weapon ~100 px forward/up on screen from the
        // player's spawn (~(+10, +10) grid cells) rather than Layout.Near's (-6, -6) behind the player toward the water.
        var (x, y) = PlaceForwardOfSpawn(player.Layout);
        var ground = new WorldItemObject(x, y, weapon);
        // Put here on an earlier connection: SendGroundItems has sent it already, if it still lies here.
        if (player.Instance.PlaceStartWeapon(CharacterName(player), ground, player) is not { } id) return;
        await SendGroundItem(player, id, ground,
            $"0x02bb create world item 0x{id:x} start weapon {ItemsFor(player).ByHash(weapon.TypeHash)?.Name} at ({x}, {y}), spawn ({player.Layout.SpawnX}, {player.Layout.SpawnY})");
    }

    static (int X, int Y) PlaceForwardOfSpawn(AreaLayout layout)
    {
        int tx = layout.SpawnX + 10, ty = layout.SpawnY + 10;
        if (layout.Walkable is not { } walkable) return (tx, ty);
        if (walkable(tx, ty)) return (tx, ty);
        for (int r = 1; r <= 12; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && walkable(tx + dx, ty + dy))
                        return (tx + dx, ty + dy);
        return layout.Near((layout.SpawnX, layout.SpawnY));
    }

    // C→S 0x29: drop the held item where the player stands, as a WorldItem object (0x2bb + wake zone 0x1a9).
    public static async Task DropItem(Player player)
    {
        if (await TakeHeld(player, ItemsOf(player), "dropped") is not { } held)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0029 drop: nothing held");
            return;
        }
        var (x, y) = player.Walk.Position(AreaTime(player));
        var ground = new WorldItemObject(x, y, held.Item) { PlayerDropped = true };
        // A quest item stays its own player's: the others neither see it nor may claim its flags, as with the quest items
        // monsters and chests drop (QuestEngine.CommitQuestItem, shared: false).
        uint id = player.Instance.Ground.Add(ground, player, shared: QuestFlagsOf(player, held.Item) is null);
        await SendGroundItem(player, id, ground,
            $"0x02bb create world item 0x{id:x} at ({x}, {y})", justDropped: true);
    }

    // C→S 0x24 / 0x018f on a world item: walk there, then auto-equip into an empty compatible slot (when AutoEquipFlag
    // is set and the inventory panel is closed) or put it in the cursor / main inventory, and remove the object (0x2bd).
    public static Task PickUpGroundItem(Player player, uint id, WorldItemObject ground,
        InstanceTransfer.UseSkillOnObject use, double requestedAt) =>
        PickUpGroundItem(player, id, ground, use, requestedAt, true, 0);

    public static async Task PickUpGroundItem(Player player, uint id, WorldItemObject ground,
        InstanceTransfer.UseSkillOnObject use, double requestedAt, bool allowAutoEquip, ushort pickupHeaderFlags)
    {
        // Another player's private drop (a quest item, the start weapon) is not theirs to take or to remove, whatever
        // the client knows of it: only its owner sees it (SharedGround).
        if (player.Instance.Ground.Origin(id) is (var by, false) && !ReferenceEquals(by, player)) return;
        // A quest item done with (its remove_flag set: a glyph after the placement, a Medicine Chest after Nessa has one, a
        // copy left in another instance) is not needed any more: it goes, unpicked.
        var questFlags = QuestFlagsOf(player, ground.Item);
        if (questFlags is not null && QuestItems.Removed(questFlags, f => ClientHasQuestFlag(player, f)))
        {
            bool removed;
            if (HardcoreProgressBlocked(player)) return;
            removed = player.Instance.Ground.Take(id) is not null;
            if (removed)
                await Game.SendWorldRemoval(player, id, $"0x02bd remove quest item 0x{id:x}: {questFlags.Remove} is set");
            return;
        }
        // Held for another party member (party loot allocation): refused without a word; the held button asks again.
        if (player.Instance.Ground.AllocatedToOther(id, player)) return;
        int tolerance = PickupToleranceOf(player, ground.Item);
        if (!TryBeginObjectWalk(player, requestedAt, ground.GridX, ground.GridY, PickupReach, out var objectWalk, centreRange: true, tolerance: tolerance)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        if (!player.Walk.InReachOf(stop, (ground.GridX, ground.GridY), (int)PickupReach, tolerance))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 pick up world item 0x{id:x} at ({ground.GridX}, {ground.GridY}) from ({here.X}, {here.Y}): out of reach (stopped at ({stop.X}, {stop.Y}))");
            return;
        }
        bool inReachAtStart = player.Walk.InReachOf(here, (ground.GridX, ground.GridY), (int)PickupReach, tolerance);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 pick up world item 0x{id:x} at ({ground.GridX}, {ground.GridY}) {use} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        // Echo the interaction at once, from where the player is now (as a move's echo does): the client then walks to its
        // own pickup range itself. An echo sent on arrival carried the server's estimated stop, and the client snapped to it.
        // A lockstep client got its start from the frame pass already (use.Started).
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, ground.GridX, ground.GridY, use.SkillId, use.Sequence, use.Flags, targetObjectId: id),
                $"0x01ab player picks up world item 0x{id:x}", still: () => PlayerActionCurrent(player, action));
        if (player.Connection.LockstepClient && use.Started)
        {
            // When already in reach at the action's frame start, the client's Interaction starts its 0.1 s completion in
            // this frame while MoveTo finishes any deferred stop step; do not delay another frame. When walking up,
            // step frame-by-frame instead of AreaDelay(arrive - now), which rounds/overshoots and misses blocker stops.
            if (!inReachAtStart)
            {
                double previousStep = double.NegativeInfinity;
                while (PlayerActionCurrent(player, action) && !player.Closed && !player.LeavingArea)
                {
                    double stepAt = player.Connection.LockstepFrame?.Start ?? AreaTime(player);
                    if (player.Walk.InReachOf(player.Walk.Position(stepAt), (ground.GridX, ground.GridY), (int)PickupReach, tolerance)
                        || !player.Walk.Moving(stepAt)) break;
                    if (stepAt <= previousStep) break;
                    previousStep = stepAt;
                    await AreaDelay(player, FrameMs / 1000d);
                }
            }
        }
        else if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        double arrivalAt = player.Connection.LockstepClient ? player.Connection.LockstepFrame?.Start ?? AreaTime(player) : AreaTime(player);
        if (!player.Walk.InReachOf(player.Walk.Position(arrivalAt), (ground.GridX, ground.GridY), (int)PickupReach, tolerance)) return;
        // Interaction's default completion lasts 0.1 s (3.29.3c, 0x1419478b0). A Move queued before it ends
        // starts in Actor's completion callback, then its path is discarded by 0x141e9b860. Keep the request
        // pending on the server until that completion has passed; the walk-up itself remains interruptible.
        if (player.Connection.LockstepClient && use.Started)
            player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, arrivalAt + .1);
        if (IsGold(ground))
        {
            await PickUpGold(player, id, ground, "picked up");
            return;
        }
        var picked = pickupHeaderFlags == 0 ? ground.Item : ground.Item with { HeaderFlags = (ushort)(ground.Item.HeaderFlags | pickupHeaderFlags) };
        var items = ItemsOf(player);
        var shape = ShapeOf(picked) ?? new(1, 1, "");
        // With the inventory panel open the item goes to the cursor (when it is free), otherwise to the first free cell.
        bool toCursor = (use.Flags & InstanceTransfer.InventoryOpenFlag) != 0 && items.Items(PlayerInventories.Cursor).Count == 0;
        byte row = toCursor ? PlayerInventories.Cursor : PlayerInventories.MainInventory;
        if (!toCursor && shape.MaxStack > 1)
        {
            if (HardcoreProgressBlocked(player)) return;
            if (TakeGroundStack(player, id, ground, picked, out bool stackFull) is not { } pickup)
            {
                if (stackFull) await RedropFullInventory(player, id, ground);
                return;
            }
            await SendPickup(player, id, pickup);
            if (!ground.PlayerDropped && pickup.Quantity > 0)
                await GameEvents.RunGroundItemPicked(player, picked, pickup.Quantity);
            return;
        }
        InventoryItem? placed = null;
        byte[]? inventoryPacket = null;
        List<string> pickupFlags = [];
        (byte X, byte Y) cell = (0, 0);
        bool inventoryFull = false;
        if (HardcoreProgressBlocked(player)) return;
        using (ProjectileMutation(player, advance: false, phase: "ground item pickup"))
        {
            if (!toCursor)
            {
                if (allowAutoEquip && (use.Flags & InstanceTransfer.InventoryOpenFlag) == 0 && use.AutoEquip
                    && AutoEquipSlotLocked(player, items, picked, shape) is var (equipRow, equipCell))
                {
                    row = equipRow;
                    cell = equipCell;
                }
                else if (items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf) is { } free)
                {
                    cell = free;
                }
                else if (ExpandedInventoryGranted(player)
                    && items.FreeCell(PlayerInventories.ExpandedInventory, shape.Width, shape.Height, ShapeOf) is { } expandedFree)
                {
                    row = PlayerInventories.ExpandedInventory;
                    cell = expandedFree;
                }
                else
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} world item 0x{id:x}: no room in the inventory");
                    inventoryFull = true;
                }
            }
            // A failed save puts the item back as it was: its owner, privacy and party allocation.
            var origin = player.Instance.Ground.Origin(id);
            var held = player.Instance.Ground.AllocationOf(id);
            if (!inventoryFull && player.Instance.Ground.Take(id) is not null)
            {
                // The start weapon stops waiting; the Put below saves both changes at once.
                if (player.Instance.IsStartWeapon(CharacterName(player), id) && items.ClaimStartWeapon())
                    Console.WriteLine($"[gateway] {player.Connection.Remote} start weapon picked up");

                bool isEquipment = ItemModStats.EquipmentRows.Contains(row);
                var sourcesBefore = isEquipment ? PlayerSkillSourcesLocked(player) : [];
                var itemToPut = row == PlayerInventories.Flask
                    ? FlaskWhenEquipped(player, picked)
                    : picked;

                // A quest item sets its flags (grant_flag, extra_flag) with the pickup, in the same save.
                bool HasLeague(int flag) => player.Character.LeagueQuestFlags.Contains(flag);
                pickupFlags = questFlags is null ? [] : QuestItems.PickupFlags(questFlags, f => ClientHasQuestFlag(player, f), HasLeague);
                placed = KeepOnGroundIfNotSaved(player, ground, () =>
                {
                    InventoryItem Put() => items.Put(row, new InventoryItem(items.NewItemId(), cell.X, cell.Y, itemToPut));
                    if (CharacterSaves.Load(CharacterName(player))?.Tutorial is { } tutorial)
                        foreach (bool support in new[] { false, true })
                            if (player.Instance.IsStartWeapon(TutorialObjects.DropKey(CharacterName(player), tutorial, support), id))
                                return TutorialObjects.Claim(CharacterName(player), support, ground.Item, Put);
                    InventoryItem? Claim() => questFlags is not null ? QuestItems.Claim(CharacterName(player), questFlags, Put, HasLeague) : Put();
                    if (shape.Class != "AtlasUpgradeItem" || ItemsFor(player).ByHash(itemToPut.TypeHash) is not { } type
                        || MapBossFights.Current?.StoneByItem(type.Id) is null)
                        return Claim();
                    return Saves.Atomically(() =>
                    {
                        var acquired = Claim();
                        if (acquired is not null) RecordVoidstoneAcquired(player);
                        return acquired;
                    });
                }, id, origin, held);
                if (placed is not null)
                {
                    if (isEquipment)
                    {
                        using (new PlayerStatScope(player, fresh: true))
                        {
                            RecomputePoolsAndSpeed(player);
                            ReconcileBeastCompanionsLocked(player);
                            ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                        }
                    }
                    inventoryPacket = InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], [placed]);
                }
            }
            else if (!inventoryFull) return;   // already picked up
        }
        if (inventoryFull)
        {
            await RedropFullInventory(player, id, ground);
            return;
        }
        await Game.SendWorldRemoval(player, id, $"0x02bd remove world item 0x{id:x} (picked up from ({stop.X}, {stop.Y}))");
        if (placed is null || inventoryPacket is null) return;
        uint inventoryId = PlayerInventories.InventoryId(row);
        await Send(player, inventoryPacket,
            toCursor ? $"0x00bf cursor: hold item {placed.Id}"
            : row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory
                ? $"0x00bf inventory {inventoryId}: add item {placed.Id} at ({cell.X}, {cell.Y})"
            : $"0x00bf inventory {inventoryId}: auto-equip item {placed.Id} at ({cell.X}, {cell.Y})");
        if (!ground.PlayerDropped)
            await GameEvents.RunGroundItemPicked(player, picked, Math.Max(1, (int)placed.Item.StackSize));
        if (ItemModStats.EquipmentRows.Contains(row)) await SendEquipment(player, items);
        if (row == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        if (pickupFlags.Count > 0) await SetQuestFlags(player, pickupFlags);
        if (questFlags is not null) await SyncQuestItems(player, removeItems: false);
    }

    static readonly byte[] AutoEquipRows =
    [
        PlayerInventories.Weapon1, PlayerInventories.Offhand1,
        PlayerInventories.BodyArmour, PlayerInventories.Helmet, PlayerInventories.Gloves,
        PlayerInventories.Boots, PlayerInventories.Belt, PlayerInventories.Amulet,
        PlayerInventories.Ring1, PlayerInventories.Ring2, PlayerInventories.Flask,
    ];

    // Finds an empty compatible equipment or flask slot for a ground item when the client's auto_equip flag (0x0008) is
    // set, checking identification, level/attribute/gem requirements and inventory-refusal hooks. Weapon1/Offhand1 always
    // hold the active weapon set (SwapWeaponSets trades them with rows 14/15). Call under ProjectileMutation.
    static (byte Row, (byte X, byte Y) Cell)? AutoEquipSlotLocked(Player player, PlayerInventories items, Item item,
        PlayerInventories.Shape shape)
    {
        if (!item.Identified || string.IsNullOrEmpty(shape.Class)) return null;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { } type) return null;
        List<byte>? candidates = null;
        foreach (byte candidate in AutoEquipRows)
        {
            if (!PlayerInventories.Accepts(candidate, shape.Class)) continue;
            if (GameEvents.FirstInventoryRefusal(player, candidate, item) is not null) continue;
            (candidates ??= []).Add(candidate);
        }
        var target = candidates is null ? null : items.FindEmptySlot(candidates, shape, ShapeOf);
        if (target is null && shape.Class == "Ring"
            && GameEvents.FirstInventoryRefusal(player, PlayerInventories.Ring3, item) is null
            && CharacterPlayerStats(player).GetValueOrDefault(Stat.EnableRingSlot3) != 0)
            target = items.FindEmptySlot([PlayerInventories.Ring3], shape, ShapeOf);
        if (target is null) return null;
        return AutoEquipRequirementsMetLocked(player, catalog, item, type) ? target : null;
    }

    /// <summary>The level requirement the client was sent with the item: its recorded one, else
    /// <see cref="Item.LevelRequirementOf"/> (which a mod may wrap to waive it), so server-side checks stay in step with
    /// the byte sent to the client.</summary>
    internal static int SentLevelRequirement(Item item, int dropLevel, ModCatalog mods) =>
        item.RequiredLevel ?? (Item.LevelRequirementOf is { } sent ? sent(item) : ItemModStats.LevelRequirement(item, dropLevel, mods));

    static bool AutoEquipRequirementsMetLocked(Player player, ItemCatalog catalog, Item item, ItemCatalog.BaseType type)
    {
        if (IncompatibleWithChaosInoculation(item, catalog.Mods) && PlayerStat(player, Stat.KeystoneChaosInoculation) != 0)
            return false;
        int reqLevel = SentLevelRequirement(item, type.DropLevel, catalog.Mods);
        var (rawStr, rawDex, rawInt) = ItemModStats.AttributeRequirements(catalog, item, type);
        int reqPct = AttributeRequirementsPct(player);
        int reqStr = ScaledRequirement(rawStr, reqPct);
        int reqDex = ScaledRequirement(rawDex, reqPct);
        int reqInt = ScaledRequirement(rawInt, reqPct);
        bool ignoreAttributes = player.Pools.IgnoreAttributeRequirements;

        foreach (var socket in item.Sockets)
        {
            if (socket is { Colour: SocketColour.Abyss, Gem: { } jewel } && catalog.ByHash(jewel.TypeHash) is { Class: "AbyssJewel" } eye)
                reqLevel = Math.Max(reqLevel, SentLevelRequirement(jewel, eye.DropLevel, catalog.Mods));
            else if (socket.Gem is { } gem)
            {
                if (catalog.ByHash(gem.TypeHash) is { } gemBase && !LeagueFor(player).Rules.AllowsGemBase(gemBase.Id))
                    return false;
                bool ignoreGemAttributes = ignoreAttributes || SocketedGemAttributeRequirementsIgnored(catalog, item, socket.Colour);
                var g = SocketedGemRequirements(player, gem, reqPct, ignoreGemAttributes);
                reqLevel = Math.Max(reqLevel, g.Level);
                reqStr = Math.Max(reqStr, g.Str);
                reqDex = Math.Max(reqDex, g.Dex);
                reqInt = Math.Max(reqInt, g.Int);
            }
        }
        if (GameEvents.ResolveRequirementLevel(player, player.Pools.Level) < reqLevel) return false;
        if (ignoreAttributes) return true;
        if (reqStr > 0 && RequirementAttribute(player, Stat.Strength, player.Pools.Strength) < reqStr) return false;
        if (reqDex > 0 && RequirementAttribute(player, Stat.Dexterity, player.Pools.Dexterity) < reqDex) return false;
        if (reqInt > 0 && RequirementAttribute(player, Stat.Intelligence, player.Pools.Intelligence) < reqInt) return false;
        return true;
    }

    public static bool IsGold(WorldItemObject ground) => Items.ByHash(ground.Item.TypeHash)?.Class == ItemDrops.GoldClass;

    // The longest step between two gold checks that counts as a path walked (a dash, a late tick): a longer one is a
    // teleport (a gate, a portal), whose line crosses ground the player never stood near.
    const double GoldPathLimit = 80;

    /// <summary>Picks up the gold within the auto-loot radius of the way the player went since the last check
    /// (<paramref name="from"/>, as a straight line), not only of where it stands now: at a walk's 37 cells/s a 250 ms
    /// tick moves 9 cells, a movement skill or a late tick many more, and gold passed between two checks stayed there.
    /// Returns where the player stood, for the next check.</summary>
    internal static async Task<(int X, int Y)> PickUpNearbyGold(Player player,
        (int X, int Y)? from = null)
    {
        var at = player.Walk.Position(AreaTime(player));
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
            || !GameEvents.AllowsLoot(player)) return at;
        var start = from is { } f && Dist(f, at) <= GoldPathLimit ? f : at;
        double radius = GameHooks.ResolveGoldAutoLootRadius(player);
        var middle = ((start.X + at.X) / 2, (start.Y + at.Y) / 2);
        List<(uint Id, WorldItemObject Gold)>? batch = null;
        (uint Id, WorldItemObject Gold) first = default;
        int found = 0;
        foreach (var (id, gold) in player.Instance.Ground.Within(middle.Item1, middle.Item2, radius + Dist(start, at) / 2 + 1, IsGold))
        {
            if (DistanceToPath((gold.GridX, gold.GridY), start, at) > radius) continue;
            if (found == 0) first = (id, gold);
            else
            {
                if (batch is null) { batch = [first]; }
                batch.Add((id, gold));
            }
            found++;
        }
        if (found == 0) return at;
        if (found == 1)
        {
            await PickUpGold(player, first.Id, first.Gold!, "auto-looted", start);
            return at;
        }
        await PickUpGoldBatch(player, batch!, start);
        return at;
    }

    // Auto-loots multiple gold piles in one send gate and one stash Persist() instead of N sequential SQLite writes.
    static async Task PickUpGoldBatch(Player player, List<(uint Id, WorldItemObject Gold)> piles, (int X, int Y) pathFrom)
    {
        if (player.Connection.LockstepClient || InAreaFrame(player))
        {
            var ready = new List<(uint Id, WorldItemObject Gold, WorldObject Target)>(piles.Count);
            bool inFrame = InAreaFrame(player);
            for (int i = 0; i < piles.Count; i++)
            {
                var (id, gold) = piles[i];
                if (!inFrame && !player.Connection.WorldOutput.Has(id)) continue;
                var target = player.Connection.WorldOutput.PublishedObject(id);
                if (target.IsReady) ready.Add((id, gold, target));
                else
                {
                    await PickUpGold(player, id, gold, "auto-looted", pathFrom);
                    if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
                }
            }
            if (ready.Count == 0) return;
            WorldObject[] targets = new WorldObject[ready.Count];
            for (int i = 0; i < ready.Count; i++) targets[i] = ready[i].Target;
            byte[]? goldUpdate = null;
            await SendWorldBatch(player, targets, _ =>
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused
                    || HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player)) return null;
                var here = player.Walk.Position(AreaTime(player));
                double radius = GameHooks.ResolveGoldAutoLootRadius(player);
                List<(uint Id, WorldItemObject Gold, WorldObject Target, (object? By, bool Shared) Origin, GroundAllocation? Held)>? taken = null;
                long added = 0;
                for (int i = 0; i < ready.Count; i++)
                {
                    var (id, gold, target) = ready[i];
                    if (!IsGold(gold) || DistanceToPath((gold.GridX, gold.GridY), pathFrom, here) > radius) continue;
                    var origin = player.Instance.Ground.Origin(id);
                    if (!origin.Shared && !ReferenceEquals(origin.By, player)) continue;
                    if (player.Instance.Ground.AllocatedToOther(id, player)) continue;
                    var held = player.Instance.Ground.AllocationOf(id);
                    if (player.Instance.Ground.Take(id, gold) is null) continue;
                    (taken ??= new(ready.Count)).Add((id, gold, target, origin, held));
                    added += gold.Item.StackSize;
                }
                if (taken is null) return null;
                uint total;
                try { total = PersonalStashOf(player).AddGold(added); }
                catch
                {
                    for (int i = 0; i < taken.Count; i++)
                        player.Instance.Ground.Restore(taken[i].Id, taken[i].Gold, taken[i].Origin.By, taken[i].Origin.Shared, taken[i].Held);
                    throw;
                }
                // One popup per pile, anchored to the pile's cell: retail sends entityId 0 on every ground gold pickup (3.30
                // capture: 603/603), as the client (0x140dc6b30) follows the entity and drops the cell for a non-zero id.
                var update = new List<byte>(InstanceEntities.Gold(total));
                for (int i = 0; i < taken.Count; i++)
                    update.AddRange(InstanceEntities.WorldPopupIcon(taken[i].Gold.GridX, taken[i].Gold.GridY, 0,
                        WorldPopupGoldCoin, taken[i].Gold.Item.StackSize));
                goldUpdate = [.. update];
                var records = new OutputRecord[taken.Count * 2];
                for (int i = 0; i < taken.Count; i++)
                {
                    records[i * 2] = PresentedRecord(taken[i].Target,
                        InstanceEntities.UpdateTask(taken[i].Id, AutoPickupWorldItemTask, []), null);
                    var removeBytes = InstanceProtocol.RemoveObject(taken[i].Id);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(removeBytes.AsSpan(6), uint.MaxValue);
                    records[i * 2 + 1] = OutputRecord.Remove(taken[i].Target, WorldOrder.Last, removeBytes,
                        i == 0 ? $"gold auto-looted x{taken.Count} (+{added})" : null);
                }
                return new OutputBatch(records);
            });
            if (goldUpdate is { Length: > 0 }) await Send(player, goldUpdate, null);
            return;
        }
        foreach (var (id, gold) in piles)
        {
            await PickUpGold(player, id, gold, "auto-looted", pathFrom);
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        }
    }

    // How far a cell is from the straight way between two others.
    static double DistanceToPath((int X, int Y) at, (int X, int Y) from, (int X, int Y) to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = dx * dx + dy * dy;
        double t = length <= 0 ? 0 : Math.Clamp(((at.X - from.X) * dx + (at.Y - from.Y) * dy) / length, 0, 1);
        double x = from.X + t * dx - at.X, y = from.Y + t * dy - at.Y;
        return Math.Sqrt(x * x + y * y);
    }

    // Gold goes to the stash's gold of the character's league (S→C 0x2aa), not into the inventory. Auto-loot takes it
    // within the radius of the way from pathFrom to where the player is when the pickup is sent.
    public static async Task PickUpGold(Player player, uint id, WorldItemObject ground, string how,
        (int X, int Y)? pathFrom = null)
    {
        // The removal goes as a world record, after the pile's create: on a lockstep client the create applies only at
        // its frame's end, and a removal sent at once beside it (gold dropped at the player's feet) came first, was
        // ignored, and left a pile on the ground that was already taken.
        byte[]? update = null;
        int takenQuantity = 0;
        string log = $"gold 0x{id:x} {how} (+{ground.Item.StackSize})";
        if (player.Connection.LockstepClient || InAreaFrame(player))
        {
            // Only a pile whose create was admitted (SeenGround is set at that gate): asking for the removal of one not yet
            // sent marked its id as published, and its create, still to come in the kill's output, then failed and closed
            // the connection (live 2026-11-16). The next tick takes it.
            // SeenGround alone is not that: the ground sync marks a pile the player's own kill put down as seen before
            // the kill's output creates it (a projectile kill's drops wait in its session), so the world output must also
            // hold the pile's create (live 2026-11-17: Fireball kills, auto-looted gold, the create failed).
            if (!InAreaFrame(player) && !player.Connection.WorldOutput.Has(id)) return;
            await SendWorldRecordsEndingInRemoval(player, id, () =>
            {
                if (Take() is not { } pickupUpdate) return null;
                update = pickupUpdate;
                return [InstanceEntities.UpdateTask(id, AutoPickupWorldItemTask, []), InstanceProtocol.RemoveObject(id)];
            }, log);
            if (update is { Length: > 0 }) await Send(player, update, null);
            if (takenQuantity > 0) await GameEvents.RunGroundItemPicked(player, ground.Item, takenQuantity);
            return;
        }
        await Send(player, [], log, atGate: () =>
        {
            if (Take() is not { } pickupUpdate) return null;
            return [.. InstanceEntities.UpdateTask(id, AutoPickupWorldItemTask, []), .. InstanceProtocol.RemoveObject(id), .. pickupUpdate];
        });
        if (takenQuantity > 0) await GameEvents.RunGroundItemPicked(player, ground.Item, takenQuantity);

        byte[]? Take()
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused
                || HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player) || !IsGold(ground)) return null;
            if (how == "auto-looted")
            {
                var here = player.Walk.Position(AreaTime(player));
                if (DistanceToPath((ground.GridX, ground.GridY), pathFrom ?? here, here) > GameHooks.ResolveGoldAutoLootRadius(player)) return null;
            }
            var (by, shared) = player.Instance.Ground.Origin(id);
            if (!shared && !ReferenceEquals(by, player)) return null;
            if (player.Instance.Ground.AllocatedToOther(id, player)) return null;
            if (TakeGroundStack(player, id, ground) is not { } pickup) return null;
            takenQuantity = pickup.Quantity;
            return [.. pickup.Update, .. InstanceEntities.WorldPopupIcon(ground.GridX, ground.GridY, 0, WorldPopupGoldCoin, ground.Item.StackSize)];
        }
    }

    static bool IsTrackedGroundDrop(Player player, uint id)
    {
        string name = CharacterName(player);
        if (player.Instance.IsStartWeapon(name, id)) return true;
        if (CharacterSaves.Load(name)?.Tutorial is { } tutorial)
            foreach (bool support in new[] { false, true })
                if (player.Instance.IsStartWeapon(TutorialObjects.DropKey(name, tutorial, support), id))
                    return true;
        return false;
    }

    // Clicking a ground item with no room plays the character's InvFull voice line (S→C 0x0117) and re-drops the item
    // on the ground (remove old id + create a fresh id with WorldItem +0x50 = 1 so the client replays its bounce and
    // drop/filter sound). Tracked tutorial/start-weapon ids keep their id intact so claim tracking stays valid.
    static async Task RedropFullInventory(Player player, uint id, WorldItemObject ground)
    {
        await Send(player, InstanceItems.InventoryFull(), $"0x0117 inventory full (world item 0x{id:x})");
        if (IsTrackedGroundDrop(player, id)) return;
        var origin = player.Instance.Ground.Origin(id);
        if (!origin.Shared && !ReferenceEquals(origin.By, player)) return;
        var held = player.Instance.Ground.AllocationOf(id); // a re-drop keeps the owner and the time left
        if (player.Instance.Ground.Take(id, ground) is null) return;
        uint redroppedId = player.Instance.Ground.Redrop(ground, origin.By, origin.Shared, held);
        await SendWorldRemoval(player, id, $"0x02bd remove world item 0x{id:x} (inventory full re-drop)");
        await SendGroundItem(player, redroppedId, ground,
            $"0x02bb re-drop world item 0x{redroppedId:x} at ({ground.GridX}, {ground.GridY}) (inventory full)", justDropped: true);
    }

    public sealed record GroundPickup(byte[] Update, string Log, uint RestId = 0, WorldItemObject? Rest = null)
    {
        public int Quantity { get; init; }
    }

    public static async Task SendPickup(Player player,
        uint id, GroundPickup pickup)
    {
        if (pickup.Rest is { } rest)
            await SendWorldCreate(player, pickup.RestId,
                InstanceEntities.CreateObject(pickup.RestId, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), GroundBlob(player, pickup.RestId, rest, justDropped: false)),
                $"0x02bb create remainder 0x{pickup.RestId:x} from 0x{id:x}");
        await SendWorldRemoval(player, id, $"0x02bd remove world item 0x{id:x} (pickup)");
        await Send(player, pickup.Update, pickup.Log);
    }

    // Commits the visible gold or stack once. The caller checks reach and sends the captured update after the lock.
    public static GroundPickup? TakeGroundStack(Player player, uint id, WorldItemObject ground) =>
        TakeGroundStack(player, id, ground, out _);

    public static GroundPickup? TakeGroundStack(Player player, uint id, WorldItemObject ground, out bool inventoryFull) =>
        TakeGroundStack(player, id, ground, ground.Item, out inventoryFull);

    static GroundPickup? TakeGroundStack(Player player, uint id, WorldItemObject ground, Item picked, out bool inventoryFull)
    {
        inventoryFull = false;
        var origin = player.Instance.Ground.Origin(id);
        if ((!origin.Shared && !ReferenceEquals(origin.By, player)) || HardcoreProgressBlocked(player)) return null;
        if (player.Instance.Ground.AllocatedToOther(id, player)) return null;
        if (!IsGold(ground) && ShapeOf(picked) is not { MaxStack: > 1 }) return null;
        if (IsGold(ground))
        {
            var heldGold = player.Instance.Ground.AllocationOf(id);
            if (player.Instance.Ground.Take(id, ground) is null) return null;
            uint total = KeepOnGroundIfNotSaved(player, ground,
                () => PersonalStashOf(player).AddGold(ground.Item.StackSize), id, origin, heldGold);
            return new(InstanceEntities.Gold(total), $"0x02aa gold: {total} (+{ground.Item.StackSize})")
            {
                Quantity = Math.Max(1, (int)ground.Item.StackSize),
            };
        }
        var items = ItemsOf(player);
        byte[] rows = ExpandedInventoryGranted(player)
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory] : [PlayerInventories.MainInventory];
        var preview = items.StackAcross(rows, picked, ShapeOf, preview: true);
        if (!preview.Values.Any(s => s.Any))
        {
            inventoryFull = ReferenceEquals(player.Instance.Ground.Get(id), ground);
            return null;
        }
        var held = player.Instance.Ground.AllocationOf(id);
        if (player.Instance.Ground.Take(id, ground) is null) return null;
        var stacked = KeepOnGroundIfNotSaved(player, ground,
            () => items.StackAcross(rows, picked, ShapeOf), id, origin, held);
        WorldItemObject? rest = null;
        uint restId = 0;
        int left = stacked.Values.First().Left;
        int moved = Math.Max(0, (int)ground.Item.StackSize - left);
        if (left > 0)
        {
            rest = ground with { Item = ground.Item with { StackSize = (ushort)left } };
            restId = player.Instance.Ground.Add(rest, origin.By, shared: origin.Shared, justDropped: false);
            player.Instance.Ground.Allocate(restId, held); // the remainder stays the owner's until the time is up
        }
        return new([.. stacked.Where(p => p.Value.Any).SelectMany(p =>
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(p.Key),
                items.NextRevision(p.Key), p.Value.RemovedIds, p.Value.AddedItems))],
            "pickup inventory", restId, rest)
        {
            Quantity = moved,
        };
    }

    /// <summary>Whether <paramref name="player"/> may claim ground item <paramref name="id"/> (alive, exists, visible by
    /// origin, not allocated to another party member, and permitted by hardcore and loot rules).</summary>
    public static bool CanClaimGroundItem(Player player, uint id)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife <= 0
            || HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player)) return false;
        if (player.Instance.Ground.Get(id) is null) return false;
        var origin = player.Instance.Ground.Origin(id);
        if (!origin.Shared && !ReferenceEquals(origin.By, player)) return false;
        if (player.Instance.Ground.AllocatedToOther(id, player)) return false;
        return true;
    }

    /// <summary>Whether ground item <paramref name="id"/> is currently published and visible to <paramref name="player"/>
    /// (covering both direct per-connection output and per-connection shared-area creates, excluding uncreated reservations,
    /// placeholders, removals, and items hidden from this viewer).</summary>
    public static bool IsGroundItemPublishedTo(Player player, uint id)
    {
        if (player.Closed || player.LeavingArea || !GameEvents.AllowsLoot(player)) return false;
        var origin = player.Instance.Ground.Origin(id);
        if (!origin.Shared && !ReferenceEquals(origin.By, player)) return false;
        if (!player.Connection.WorldOutput.Started) return false;
        return player.Connection.WorldOutput.IsPublished(id) || player.Connection.IsAreaObjectPublished(id);
    }

    // A pickup whose save fails puts the item back on the ground before the error closes the connection: it left the ground
    // first, and the items are loaded again as saved (Saves).
    public static T KeepOnGroundIfNotSaved<T>(Player player, WorldItemObject ground, Func<T> pickUp, uint? originalId = null)
        => KeepOnGroundIfNotSaved(player, ground, pickUp, originalId, (null, true));

    public static T KeepOnGroundIfNotSaved<T>(Player player, WorldItemObject ground, Func<T> pickUp, uint? originalId,
        (object? By, bool Shared) origin, GroundAllocation? held = null)
    {
        try { return pickUp(); }
        catch
        {
            if (originalId is uint id) player.Instance.Ground.Restore(id, ground, origin.By, origin.Shared, held);
            else player.Instance.Ground.Add(ground, player, shared: true, justDropped: false);
            throw;
        }
    }

    // C→S 0x7c: Shift + click on a stack, then the split window's amount. The stack shrinks in place (0xbf removing and adding
    // its id), the split-off part is held as a new item (0xbf cursor).
    public static async Task SplitStack(Player player, InstanceItems.SplitStack split, string hex)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split}: refused (closed or dead): {hex}");
            return;
        }
        var items = ItemsOf(player);
        int amount = (int)Math.Min(split.Amount, ushort.MaxValue);
        if (OpenStashOrNull(player) is { } stash && stash.TabOf(split.InventoryId) is int tab)
        {
            // From a stash tab: the tab's stack shrinks and the split-off part is held with a character id, in one transaction.
            if (ItemMoves.SplitFromStash(stash, items, tab, split.ItemId, amount, ShapeOf) is not var (left, part))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split} in stash tab {tab}: refused: {hex}");
                return;
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split} in stash tab {tab}" + (left is null ? " (the whole stack: picked up)" : ""));
            await SendTabChange(player, stash, tab, [left?.Id ?? part.Id], left is null ? [] : [left],
                left is null ? $"0x00bf stash tab {tab}: remove item {part.Id}" : $"0x00bf stash tab {tab}: stack {left.Id} now {left.Item.StackSize}");
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [part]), $"0x00bf cursor: hold {part.Item.StackSize} as item {part.Id}");
            return;
        }
        string why = "unknown inventory";
        if (PlayerInventories.Row(split.InventoryId) is byte heldRow && GameEvents.HoldsItems(player, heldRow))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split}: refused (row {heldRow} keeps its items): {hex}");
            return;
        }
        // Some panels' click (the divination card trade slot) asks for min(stack size, max stack) with 0x7c instead of a
        // 0x28 pick-up; all of a stack is the pick-up, with its guards (sub_1402EFCA0 and its siblings in the client).
        if (PlayerInventories.Row(split.InventoryId) is byte wholeRow && items.WholeStack(wholeRow, split.ItemId, amount) is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split}: the whole stack, as a pick-up");
            await PickUpItem(player, new(split.InventoryId, split.ItemId, 0, 0, 0));
            return;
        }
        var done = PlayerInventories.Row(split.InventoryId) is byte row ? items.Split(row, split.ItemId, amount, out why) : null;
        if (done is not var (stack, held) || PlayerInventories.Row(split.InventoryId) is not byte r)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split}: refused ({why}): {hex}");
            return;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007c split {split}");
        await Send(player, InstanceItems.InventoryChange(split.InventoryId, items.NextRevision(r), [stack.Id], [stack]),
            $"0x00bf inventory {split.InventoryId}: stack {stack.Id} now {stack.Item.StackSize}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [], [held]), $"0x00bf cursor: hold {held.Item.StackSize} as item {held.Id}");
    }

    // C→S 0x57 / 0x58: use an item that needs no target (a right-click), such as Stacked Deck or an Orb of Regret.
    // C→S 0x57 (sendResult: true) receives a companion S→C 0x0174 ItemUseResult slot flash for a surviving item.
    public static async Task UseItem(Player player,
        InstanceItems.UseItemRequest use, string hex, bool sendResult = false)
    {
        var (ok, resultInvId, flashItemId) = await UseItemCore(player, use, hex);
        // S→C 0x0174 (0x1402dfad0 -> 0x1402d4d10) looks up the item widget in the panel by itemId and leaves
        // missing IDs queued indefinitely. Only emit when a live item widget exists in resultInvId.
        if (sendResult && !player.Closed && !player.LeavingArea && flashItemId is uint targetId)
            await Send(player, InstanceItems.ItemUseResult(resultInvId, targetId, ok ? (byte)1 : (byte)0),
                $"0x0174 item use result inv=0x{resultInvId:x} item=0x{targetId:x} ok={(ok ? 1 : 0)}");
    }

    /// <summary>Whether this connection may use an item that lies in a stash tab: the panel it belongs to is open and, for
    /// the guild stash, the character may take from it (SSF never may).</summary>
    public static bool StashItemsUsable(Player player) =>
        player.StashOpen || (player.GuildStashOpen && !player.Character.Ssf && GameEvents.CanManageGuildStash(player));

    static async Task<(bool Ok, uint InventoryId, uint? FlashItemId)> UseItemCore(Player player,
        InstanceItems.UseItemRequest use, string hex)
    {
        (bool Ok, uint InventoryId, uint? FlashItemId) Fail() => (false, use.InventoryId, null);
        (bool Ok, uint InventoryId, uint? FlashItemId) Refuse(uint invId) => (false, invId, use.ItemId);
        (bool Ok, uint InventoryId, uint? FlashItemId) Result(bool ok, uint invId, uint? flashId) =>
            (ok, invId, ok ? flashId : use.ItemId);

        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || HardcoreProgressBlocked(player)) return Fail();
        const string Regret = "Metadata/Items/Currency/CurrencyPassiveRefund";
        var items = ItemsOf(player);
        bool stashAllowed = StashItemsUsable(player);
        if (stashAllowed && StashOf(player) is { IsTrade: false } stash && stash.TabOf(use.InventoryId) is int stashTab)
        {
            uint stashInvId = stash.InventoryOf(stashTab);
            if (stash.Inventory(stashTab).Items.FirstOrDefault(i => i.Id == use.ItemId) is not { } stashItem
                || ItemsFor(player).ByHash(stashItem.Item.TypeHash) is not { } stashType)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= use item {use}: no such item in stash tab {stashTab}: {hex}");
                return Fail();
            }
            if (stash.IsPublic(stashTab))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= use item {use}: refused, item is in public stash tab {stashTab}");
                return Refuse(stashInvId);
            }
            if (IsStackedOpen(stashType))
            {
                var (ok, leftId) = await UseStackedDecksFromStash(player, items, stash, stashTab, stashItem, stashType, use.Flag);
                return Result(ok, stashInvId, leftId);
            }
            if (stashType.Id == Regret)
            {
                var (ok, leftId) = await UseOrbOfRegretFromStash(player, stash, stashTab, stashItem, stashType);
                return Result(ok, stashInvId, leftId);
            }
            if (stashType.Id == CurrencyEffects.OrbOfUnmaking)
            {
                var (ok, leftId) = await UseOrbOfUnmakingFromStash(player, stash, stashTab, stashItem, stashType);
                return Result(ok, stashInvId, leftId);
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= use item {use}: {stashType.Name} from stash tab {stashTab} is not handled: {hex}");
            return Refuse(stashInvId);
        }
        byte? row = null;
        foreach (uint inventory in new[] { use.InventoryId, use.InventoryId + 1 })
            if (PlayerInventories.Row(inventory) is byte candidate && items.Items(candidate).Any(i => i.Id == use.ItemId))
            {
                row = candidate;
                break;
            }
        if (row is not byte r || items.Items(r).FirstOrDefault(i => i.Id == use.ItemId) is not { } item)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use item {use}: no such item: {hex}");
            return Fail();
        }
        uint rowInvId = PlayerInventories.InventoryId(r);
        if (item.Item.Stolen) return Refuse(rowInvId);
        if (item.Item.MercenaryLocked || r == PlayerInventories.MercenaryTemporary)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use item {use}: refused, locked mercenary gear");
            return Refuse(rowInvId);
        }
        if (GameEvents.HoldsItems(player, r))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use item {use}: refused, row {r} keeps its items");
            return Refuse(rowInvId);
        }
        if (ItemsFor(player).ByHash(item.Item.TypeHash) is not { } type)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use item {use}: unknown type 0x{item.Item.TypeHash:x8}: {hex}");
            return Refuse(rowInvId);
        }
        if (await GameEvents.AnyItemUse(player, r, item, type)) return Result(true, rowInvId, use.ItemId);
        if (await TryUseItemisedCorpse(player, items, r, item, type)) return Result(true, rowInvId, use.ItemId);
        if (BanditChoices.IsBookOfReform(type.Id))
            return Result(await BanditChoices.UseBookOfReform(player, items, r, item, type), rowInvId, use.ItemId);
        // A quest item with a use_flag (the quest books, Book of Regrets included): its flag, and QuestStaticRewards' points.
        if (type.Quest?.Use is not null)
            return Result(await UseQuestItem(player, items, r, item, type), rowInvId, use.ItemId);
        if (type.Name == SkillBook)
            return Result(await UseSkillBook(player, items, r, item, type), rowInvId, use.ItemId);
        if (type.Id == CurrencyEffects.OrbOfUnmaking)
        {
            var (ok, leftId) = await UseOrbOfUnmakingWithLeftId(player, items, r, item, type);
            return Result(ok, rowInvId, leftId);
        }
        if (IsStackedOpen(type))
        {
            var (ok, leftId) = await UseStackedDecks(player, items, r, item, type, use.Flag);
            return Result(ok, rowInvId, leftId);
        }
        if (type.Id != Regret && type.Name != RegretBook)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use item {use}: {type.Name} is not handled: {hex}");
            return Refuse(rowInvId);
        }
        bool unlocked = false;
        // Read the current balance inside the same transaction as consumption. An older area must not restore
        // refund points another connection has already spent.
        var result = Saves.Atomically(() =>
        {
            ushort held = CharacterSaves.Load(CharacterName(player))?.RefundPoints ?? 0;
            if (held == ushort.MaxValue) return (Points: held, Added: 0, Taken: (PlayerInventories.Consumption?)null);
            // An Orb of Regret gives one refund point; a Book of Regrets two (ClientStrings ItemFunction2RespecPoints).
            ushort points = (ushort)Math.Min(ushort.MaxValue, held + (type.Name == RegretBook ? 2 : 1));
            var used = ItemMoves.UseForRefundPoint(items, CharacterName(player), r, use.ItemId, points, freshId: type.Id == Regret);
            if (used is not null) unlocked = RecordCurrencyUse(player, item.Item.TypeHash);
            return (Points: points, Added: points - held, Taken: used);
        });
        if (result.Taken is not { } taken)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name}: refund cap reached or item {use.ItemId} disappeared: {hex}");
            return Fail();
        }
        ushort refunds = result.Points;
        player.Character.RefundPoints = refunds;
        player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy, player.Character.Passives, player.Character.MasteryEffects, refunds);
        uint inventoryId = PlayerInventories.InventoryId(r);
        // Every change removes the id first: the client keeps an item by id, so a stack that only shrinks needs the remove
        // and the add of the same id with its new Stack component (as SendMerged does).
        await Send(player,
            InstanceItems.InventoryChange(inventoryId, items.NextRevision(r), [item.Id],
                taken.Left is { } left ? [left] : []),
            $"0x00bf inventory {inventoryId}: {type.Name} used" + (taken.Left is { } now ? $", {now.Item.StackSize} left" : ", stack empty"));
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id), $"0x0263 {type.Name} used");
        if (unlocked) await SendUsedCurrencies(player);
        if (type.Name == RegretBook) await SendSkillBookUseEffect(player);
        await SendPassives(player);
        if (type.Id == Regret)
            await SendRespecNotice(player, InstanceProtocol.BackendErrorId.ReceivedRespecPoint1, type.Name);
        else if (type.Name == RegretBook && result.Added > 0)
        {
            await Send(player, InstanceProtocol.GameMessage(
                    InstanceProtocol.GameMessageSource.BackendError,
                    result.Added == 1 ? InstanceProtocol.BackendErrorId.ReceivedRespecPoint1 : InstanceProtocol.BackendErrorId.ReceivedRespecPointN,
                    numericArgs: result.Added == 1 ? null : [(0, result.Added)]),
                $"0x0018 {type.Name}: +{result.Added} respec point(s)");
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name} ({use.ItemId}): {refunds} refund point(s)");
        return Result(true, inventoryId, taken.Left?.Id);
    }

    // Orb of Unmaking (C→S 0x58, right-click; CurrencyItems Action atlas_skill_point_respec, "Grants an atlas passive
    // skill refund point"): one Atlas passive respec point, which a refund (C→S 0x3f) spends; the orb is consumed.
    // Orbs of Regret and Unmaking repeat like a Stacked Deck while Ctrl + right-click is held: the client allows it for
    // CurrencyItems rows with CurrencyUseType 1 and __col21 set (0x1402de7c0), and fires each repeat once the remaining
    // stack has a new id, so every use gives the leftover stack a fresh id and the 0x0174 flash names that id.
    static async Task<(bool Ok, uint? LeftId)> UseOrbOfUnmakingWithLeftId(Player player,
        PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        var consumed = Saves.Atomically<(PlayerInventories.Consumption? Taken, ushort Respec, bool AtCap)>(() =>
        {
            ushort respec = AtlasRespecPoints(player);
            if (respec == ushort.MaxValue) return (null, respec, true);
            if (items.ConsumeOne(row, item.Id, freshId: true) is not { } taken) return (null, respec, false);
            SetAtlasRespecPoints(player, ++respec);
            return (taken, respec, false);
        });
        if (consumed.Taken is not { } taken)
        {
            if (consumed.AtCap)
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name}: Atlas respec points are already at the maximum");
            return (false, null);
        }
        uint inventoryId = PlayerInventories.InventoryId(row);
        await Send(player,
            InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [item.Id],
                taken.Left is { } left ? [left] : []),
            $"0x00bf inventory {inventoryId}: {type.Name} used");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id), $"0x0263 {type.Name} used");
        await SendAtlasSlots(player, "Orb of Unmaking");
        await SendRespecNotice(player, InstanceProtocol.BackendErrorId.ReceivedAtlasRespecPoint1, type.Name);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name} ({item.Id}): {consumed.Respec} Atlas respec point(s)");
        return (true, taken.Left?.Id);
    }

    // Kept with its earlier signature for compiled mods.
    public static async Task<bool> UseOrbOfUnmaking(Player player,
        PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type) =>
        (await UseOrbOfUnmakingWithLeftId(player, items, row, item, type)).Ok;

    static async Task<(bool Ok, uint? LeftId)> UseOrbOfRegretFromStash(Player player, AccountStash stash, int tab, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (HardcoreProgressBlocked(player)) return (false, null);
        bool unlocked = false;
        var consumed = Saves.Atomically<(ushort Points, InventoryItem? Left, bool Consumed)>(() =>
        {
            if (stash.IsPublic(tab)) return (0, null, false);
            if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == item.Id) is not { } current) return (0, null, false);
            ushort held = CharacterSaves.Load(CharacterName(player))?.RefundPoints ?? 0;
            if (held == ushort.MaxValue) return (held, null, false);
            InventoryItem? left = null;
            if (current.Item.StackSize <= 1)
            {
                if (stash.Take(tab, item.Id) is null) return (held, null, false);
            }
            else
            {
                if (stash.Shrink(tab, item.Id, 1, freshId: true) is not { } shrunk) return (held, null, false);
                left = shrunk;
            }
            ushort next = (ushort)Math.Min(ushort.MaxValue, held + 1);
            CharacterSaves.SetRefundPoints(CharacterName(player), next);
            unlocked = RecordCurrencyUse(player, current.Item.TypeHash);
            return (next, left, true);
        });
        if (!consumed.Consumed) return (false, null);
        player.Character.RefundPoints = consumed.Points;
        player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy, player.Character.Passives, player.Character.MasteryEffects, consumed.Points);
        await SendTabChange(player, stash, tab, [item.Id],
            consumed.Left is { } remaining ? [remaining] : [],
            consumed.Left is null ? $"0x00bf stash tab {tab}: {type.Name} emptied" : $"0x00bf stash tab {tab}: {type.Name} now {consumed.Left.Item.StackSize}");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, stash.InventoryOf(tab), item.Id), $"0x0263 {type.Name} used");
        if (unlocked) await SendUsedCurrencies(player);
        await SendPassives(player);
        await SendRespecNotice(player, InstanceProtocol.BackendErrorId.ReceivedRespecPoint1, type.Name);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= use {type.Name} ({item.Id}) from stash tab {tab}: {consumed.Points} refund point(s)");
        return (true, consumed.Left?.Id);
    }

    static async Task<(bool Ok, uint? LeftId)> UseOrbOfUnmakingFromStash(Player player, AccountStash stash, int tab, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (HardcoreProgressBlocked(player)) return (false, null);
        var consumed = Saves.Atomically<(ushort Respec, InventoryItem? Left, bool Consumed)>(() =>
        {
            if (stash.IsPublic(tab)) return (0, null, false);
            if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == item.Id) is not { } current) return (0, null, false);
            ushort respec = AtlasRespecPoints(player);
            if (respec == ushort.MaxValue) return (respec, null, false);
            InventoryItem? left = null;
            if (current.Item.StackSize <= 1)
            {
                if (stash.Take(tab, item.Id) is null) return (respec, null, false);
            }
            else
            {
                if (stash.Shrink(tab, item.Id, 1, freshId: true) is not { } shrunk) return (respec, null, false);
                left = shrunk;
            }
            ushort next = (ushort)(respec + 1);
            SetAtlasRespecPoints(player, next);
            return (next, left, true);
        });
        if (!consumed.Consumed) return (false, null);
        await SendTabChange(player, stash, tab, [item.Id],
            consumed.Left is { } remaining ? [remaining] : [],
            consumed.Left is null ? $"0x00bf stash tab {tab}: {type.Name} emptied" : $"0x00bf stash tab {tab}: {type.Name} now {consumed.Left.Item.StackSize}");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, stash.InventoryOf(tab), item.Id), $"0x0263 {type.Name} used");
        await SendAtlasSlots(player, "Orb of Unmaking");
        await SendRespecNotice(player, InstanceProtocol.BackendErrorId.ReceivedAtlasRespecPoint1, type.Name);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= use {type.Name} ({item.Id}) from stash tab {tab}: {consumed.Respec} Atlas respec point(s)");
        return (true, consumed.Left?.Id);
    }

    // S→C 0x0018 BackendErrors ReceivedRespecPoint1 / ReceivedAtlasRespecPoint1: the localized chat line for every Orb
    // of Regret or Unmaking used, single or held repeat.
    static Task SendRespecNotice(Player player, ushort notice, string name) =>
        Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError, notice),
            $"0x0018 {name} respec point received");

    public const string StackedDeck = "Metadata/Items/DivinationCards/DivinationCardDeck";
    // Veiled Scarab (CurrencyItems action create_random_scarab, "Right Click to reveal a random Scarab"): opened like a
    // Stacked Deck. shortcut: reveal weights are not published, so it uses the scarab drop weights; upgrade if they surface.
    public const string VeiledScarab = "Metadata/Items/Currency/CurrencyStackedScarab";

    static bool IsStackedOpen(ItemCatalog.BaseType type) => type.Id is StackedDeck or VeiledScarab;

    // Default-data leagues share Drops, so only the roll context can match a league-specific scarab overlay.
    // Each reveal pays one scarab, including when the corresponding monster drop would be a stack.
    internal readonly record struct ScarabPool(ItemDrops Drops, string? LeagueId)
    {
        public Item? Draw(Random rng, DropWeights? excluded = null) =>
            Drops.Scarab(rng, level: 0, mods: null, factors: excluded, context: new DropContext(LeagueId: LeagueId))
                is { Item: var scarab } ? scarab with { StackSize = 1 } : null;
    }

    static Item? DrawStackedCard(Player player, ItemCatalog.BaseType type) =>
        DrawStacked(DropsFor(player), AreaRng(player), ItemsFor(player), type.Id, LeagueFor(player).Id);

    internal static Item? DrawStacked(ItemDrops drops, Random rng, ItemCatalog items, string typeId, string? leagueId = null)
    {
        if (typeId == VeiledScarab) return new ScarabPool(drops, leagueId).Draw(rng);
        if (drops.Card(rng, 0)?.Item is { } card) return card;
        var fallback = items.Find("The Gambler")
            ?? items.All.FirstOrDefault(b => b.Class == "DivinationCard");
        return fallback is null ? null : ItemCatalog.Create(fallback) with { StackSize = 1 };
    }

    // 3.27 Stacked Deck modifiers, by the C→S 0x57 flag byte (client 0x140312a40):
    // 0 = plain right-click (cursor first, else main inventory);
    // 1 = Ctrl + right-click (or Ctrl + Shift + right-click in a no-drop area): main inventory + chat name;
    // 2 = Shift + right-click or Ctrl + Shift + right-click outside no-drop areas: drop on ground + chat name.
    // While Ctrl + right-click (or Ctrl + Shift + right-click) is held on a Stacked Deck in inventory or personal
    // stash, the client's AutoRepeatApplyHandler (0x141587a10 -> 0x141588000) fires at 0.3 s, 1.0 s, then every
    // 0.15 s whenever the remaining stack receives a fresh item id (0x141588110 compares lastSentItemId != cellId).
    public const byte DeckOpenToGround = 2, DeckOpenToInventory = 1;

    static bool DeckIsGroundFlag(byte flag) => (flag & DeckOpenToGround) != 0;

    // Client 0x1400f26a0 no-drop area exclusions: WorldAreas IsTown, IsLabyrinthAirlock (0xfe2f), PvP arenas
    // (PVPType != null && PVPType != 3), and Rogue Harbour (HeistHub 0xb5be, HeistHubEndless 0x3064). Hideouts are
    // intentionally allowed so players can drop cards on their hideout floor as on retail.
    static volatile HashSet<ushort>? _noGroundDropAreaHashes;

    static HashSet<ushort> NoGroundDropAreaHashes()
    {
        if (_noGroundDropAreaHashes is { } cached) return cached;
        HashSet<ushort> excluded = [StashCatalog.HeistHub, 0x3064, 0xfe2f];
        if (GameServer.Core.ClientTables.TableOrNull("WorldAreas") is { } areas)
        {
            foreach (var r in areas)
            {
                if (r.IntOrNull("HASH16") is not (int h and > 0 and <= ushort.MaxValue)) continue;
                bool noDrop = r.BoolOrNull("IsTown") == true
                    || r.BoolOrNull("IsLabyrinthAirlock") == true
                    || r.IntOrNull("PVPType") is int pvp && pvp != 3;
                if (noDrop) excluded.Add((ushort)h);
            }
            _noGroundDropAreaHashes = excluded;
        }
        return excluded;
    }

    static bool CannotDropStackedCard(Player player) =>
        InTown(player) || !GameEvents.AllowsLoot(player) || NoGroundDropAreaHashes().Contains(player.Layout.Hash);

    // ClientStrings row 8009 SpecificDivinationCardHasBeenDrawnFromDeck: "Card drawn from the deck: <divination>{{{0}}}";
    // 0x0018 takes the row + 1 (8009 alone showed row 8008 "Foulborn {0}").
    const ushort CardDrawnFromDeckString = 8009 + 1;

    static async Task SendCardDrawn(Player player, Item card)
    {
        // The message names a divination card only; a Veiled Scarab's scarab gets none.
        if (ItemsFor(player).ByHash(card.TypeHash) is not { Class: "DivinationCard" } drawn) return;
        string name = drawn.Name;
        await Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.ClientString,
            CardDrawnFromDeckString, stringArgs: [name]), $"0x0018 card drawn from the deck: {name}");
    }

    static async Task DropDrawnCard(Player player, Item card)
    {
        var (x, y) = player.Walk.Position(AreaTime(player));
        var rng = AreaRng(player);
        var cell = player.Layout.Near((x + rng.Next(-2, 3), y + rng.Next(-2, 3)));
        var ground = new WorldItemObject(cell.X, cell.Y, card) { PlayerDropped = true };
        uint id = player.Instance.Ground.Add(ground, player);
        string name = ItemsFor(player).ByHash(card.TypeHash)?.Name ?? $"0x{card.TypeHash:x8}";
        await SendGroundItem(player, id, ground, $"0x02bb stacked open drew {name} onto the ground at ({cell.X}, {cell.Y})", justDropped: true);
    }

    static async Task<(bool Ok, uint? LeftId)> UseStackedDecks(Player player,
        PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type, byte flag)
    {
        if (flag == DeckOpenToInventory)
            return await UseStackedDeckCore(player, items, row, item, type, allowCursor: false, announce: true);
        if (!DeckIsGroundFlag(flag))
            return await UseStackedDeckCore(player, items, row, item, type, allowCursor: true, announce: false);
        if (CannotDropStackedCard(player)) return (false, null);
        if (DrawStackedCard(player, type) is not { } card) return (false, null);
        bool freshId = type.Id == StackedDeck;
        if (Saves.Atomically(() => items.ConsumeOne(row, item.Id, freshId)) is not { } taken) return (false, null);
        uint inventoryId = PlayerInventories.InventoryId(row);
        await Send(player, InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [item.Id],
            taken.Left is { } left ? [left] : []), $"0x00bf inventory {inventoryId}: {type.Name} consumed");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id), $"0x0263 {type.Name} used");
        await DropDrawnCard(player, card);
        await SendCardDrawn(player, card);
        return (true, taken.Left?.Id);
    }

    static async Task<(bool Ok, uint? LeftId)> UseStackedDecksFromStash(Player player,
        PlayerInventories items, AccountStash stash, int tab, InventoryItem item, ItemCatalog.BaseType type, byte flag)
    {
        if (flag == DeckOpenToInventory)
            return await UseStackedDeckFromStashCore(player, items, stash, tab, item, type, allowCursor: false, announce: true);
        if (!DeckIsGroundFlag(flag))
            return await UseStackedDeckFromStashCore(player, items, stash, tab, item, type, allowCursor: true, announce: false);
        if (CannotDropStackedCard(player)) return (false, null);
        if (DrawStackedCard(player, type) is not { } card) return (false, null);
        bool freshId = type.Id == StackedDeck;
        var taken = Saves.Atomically<(bool Ok, InventoryItem? Left)>(() =>
        {
            if (stash.IsTrade || stash.IsPublic(tab)) return (false, null);
            if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == item.Id) is not { } now) return (false, null);
            if (now.Item.StackSize <= 1) return (stash.Take(tab, item.Id) is not null, null);
            return stash.Shrink(tab, item.Id, 1, freshId) is { } shrunk ? (true, shrunk) : (false, null);
        });
        if (!taken.Ok) return (false, null);
        await SendTabChange(player, stash, tab, [item.Id], taken.Left is { } remaining ? [remaining] : [],
            taken.Left is null ? $"0x00bf stash tab {tab}: {type.Name} emptied" : $"0x00bf stash tab {tab}: {type.Name} now {taken.Left.Item.StackSize}");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, stash.InventoryOf(tab), item.Id), $"0x0263 {type.Name} used");
        await DropDrawnCard(player, card);
        await SendCardDrawn(player, card);
        return (true, taken.Left?.Id);
    }

    static async Task<(bool Ok, uint? LeftId)> UseStackedDeckFromStashCore(Player player,
        PlayerInventories items, AccountStash stash, int tab, InventoryItem item, ItemCatalog.BaseType type, bool allowCursor = true, bool announce = false)
    {
        if (DrawStackedCard(player, type) is not { } card) return (false, null);
        bool freshId = type.Id == StackedDeck;
        var cardLimits = PlayerInventories.ResolveStackLimits(card, ShapeOf);
        var drawn = Saves.Atomically<
            (InventoryItem? Left, byte DestRow, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)?>
            (() =>
        {
            if (stash.IsTrade || stash.IsPublic(tab)) return null;
            if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == item.Id) is not { } current) return null;
            bool toCursor = allowCursor && items.Items(PlayerInventories.Cursor).Count == 0;
            if (!toCursor && !items.Fits(PlayerInventories.MainInventory, card, ShapeOf, cardLimits)) return null;
            InventoryItem? left = null;
            if (current.Item.StackSize <= 1)
            {
                if (stash.Take(tab, item.Id) is null) return null;
            }
            else
            {
                if (stash.Shrink(tab, item.Id, 1, freshId) is not { } shrunk) return null;
                left = shrunk;
            }
            if (toCursor)
            {
                var onCursor = items.Add(PlayerInventories.Cursor, 0, 0, card);
                return (left, PlayerInventories.Cursor, [], [onCursor]);
            }
            var stacked = items.AddStacked(PlayerInventories.MainInventory, card, ShapeOf, cardLimits);
            return (left, PlayerInventories.MainInventory, stacked.RemovedIds, stacked.AddedItems);
        });
        if (drawn is not { } result)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= use {type.Name} from stash tab {tab}: no room for drawn card or item {item.Id} disappeared");
            return (false, null);
        }
        await SendTabChange(player, stash, tab, [item.Id],
            result.Left is { } remaining ? [remaining] : [],
            result.Left is null ? $"0x00bf stash tab {tab}: {type.Name} emptied" : $"0x00bf stash tab {tab}: {type.Name} now {result.Left.Item.StackSize}");
        uint destInvId = PlayerInventories.InventoryId(result.DestRow);
        await Send(player,
            InstanceItems.InventoryChange(destInvId, items.NextRevision(result.DestRow), result.Removed, result.Added),
            $"0x00bf inventory {destInvId}: {type.Name} drew one");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, stash.InventoryOf(tab), item.Id), $"0x0263 {type.Name} used");
        string cardName = ItemsFor(player).ByHash(card.TypeHash)?.Name ?? $"0x{card.TypeHash:x8}";
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= use {type.Name} ({item.Id}) from stash tab {tab}: drew {cardName} -> row {result.DestRow}");
        if (announce) await SendCardDrawn(player, card);
        return (true, result.Left?.Id);
    }

    // Stacked Deck (C->S 0x57 / 0x58, right-click; Metadata/Items/DivinationCards/DivinationCardDeck): consumes one Stacked Deck
    // and draws a random weighted Divination Card onto the cursor (if empty) or into the main inventory.
    // A Veiled Scarab opens the same way and draws a scarab (DrawStacked).
    public static Task<bool> UseStackedDeck(Player player,
        PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type) =>
        UseStackedDeck(player, items, row, item, type, allowCursor: true, announce: false);

    public static async Task<bool> UseStackedDeck(Player player,
        PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type, bool allowCursor, bool announce) =>
        (await UseStackedDeckCore(player, items, row, item, type, allowCursor, announce)).Ok;

    static async Task<(bool Ok, uint? LeftId)> UseStackedDeckCore(Player player,
        PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type, bool allowCursor, bool announce)
    {
        if (DrawStackedCard(player, type) is not { } card) return (false, null);
        bool freshId = type.Id == StackedDeck;
        var cardLimits = PlayerInventories.ResolveStackLimits(card, ShapeOf);
        var drawn = Saves.Atomically<
            (PlayerInventories.Consumption Taken, byte DestRow, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)?>
            (() =>
        {
            bool toCursor = allowCursor && row != PlayerInventories.Cursor && items.Items(PlayerInventories.Cursor).Count == 0;
            if (!toCursor && !items.Fits(PlayerInventories.MainInventory, card, ShapeOf, cardLimits)) return null;
            if (items.ConsumeOne(row, item.Id, freshId) is not { } consumed) return null;
            if (toCursor)
            {
                var onCursor = items.Add(PlayerInventories.Cursor, 0, 0, card);
                return (consumed, PlayerInventories.Cursor, [], [onCursor]);
            }
            var stacked = items.AddStacked(PlayerInventories.MainInventory, card, ShapeOf, cardLimits);
            return (consumed, PlayerInventories.MainInventory, stacked.RemovedIds, stacked.AddedItems);
        });
        if (drawn is not { } result)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name}: no room for drawn card or item {item.Id} disappeared");
            return (false, null);
        }
        uint sourceInvId = PlayerInventories.InventoryId(row);
        if (result.DestRow == row)
        {
            var removed = new List<uint> { item.Id };
            foreach (uint cid in result.Removed) if (!removed.Contains(cid)) removed.Add(cid);
            var added = new List<InventoryItem>();
            if (result.Taken.Left is { } left) added.Add(left);
            added.AddRange(result.Added);
            await Send(player,
                InstanceItems.InventoryChange(sourceInvId, items.NextRevision(row), removed, added),
                $"0x00bf inventory {sourceInvId}: {type.Name} opened into same inventory");
        }
        else
        {
            await Send(player,
                InstanceItems.InventoryChange(sourceInvId, items.NextRevision(row), [item.Id],
                    result.Taken.Left is { } left ? [left] : []),
                $"0x00bf inventory {sourceInvId}: {type.Name} consumed");
            uint destInvId = PlayerInventories.InventoryId(result.DestRow);
            await Send(player,
                InstanceItems.InventoryChange(destInvId, items.NextRevision(result.DestRow), result.Removed, result.Added),
                $"0x00bf inventory {destInvId}: {type.Name} drew one");
        }
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, sourceInvId, item.Id), $"0x0263 {type.Name} used");
        string cardName = ItemsFor(player).ByHash(card.TypeHash)?.Name ?? $"0x{card.TypeHash:x8}";
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name} ({item.Id}): drew {cardName} -> row {result.DestRow}");
        if (announce) await SendCardDrawn(player, card);
        return (true, result.Taken.Left?.Id);
    }

    // MiscAnimated.dat row for SkillBookUseEffect (Metadata/Effects/misc/quest_hand_in/gold.ao, 3.29.3c row 984).
    const ushort FallbackSkillBookUseEffectRow = 984;
    static ushort? _skillBookUseEffectRow;

    static ushort SkillBookUseEffectRow()
    {
        if (_skillBookUseEffectRow is { } cached) return cached;
        ushort row = FallbackSkillBookUseEffectRow;
        if (GameServer.Core.ClientTables.Has("MiscAnimated"))
        {
            foreach (var r in GameServer.Core.ClientTables.Table("MiscAnimated"))
                if (string.Equals(r.Text("Id"), "SkillBookUseEffect", StringComparison.Ordinal))
                {
                    row = (ushort)r.Index;
                    break;
                }
        }
        _skillBookUseEffectRow = row;
        return row;
    }

    /// <summary>Plays the golden <c>SkillBookUseEffect</c> (<c>MiscAnimated</c> <c>quest_hand_in/gold.ao</c>)
    /// on <paramref name="player"/> for the player and all other viewers in the same area via S→C 0x01ca.</summary>
    public static async Task SendSkillBookUseEffect(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        byte[] packet = InstanceEntities.MiscObjectSpawn(SkillBookUseEffectRow(), miscAnimated: true, entityId: player.Id);
        await Send(player, packet, $"0x01ca SkillBookUseEffect on player 0x{player.Id:x}");
        if (player.Instance is { } instance)
        {
            foreach (var peer in instance.PlayersExcept(player.Id))
                if (peer.Connection.PlayerSent && !peer.LeavingArea && !peer.Closed && ReferenceEquals(peer.Instance, instance))
                    await Send(peer, (byte[])packet.Clone(), null);
        }
    }

    // A Book of Skill used (C→S 0x58, right-click; any of the quest books named so, Metadata/Items/QuestItems/SkillBooks/…):
    // the book is used up and the character gets one more passive skill point, as /add_passive_points 1 (S→C 0x33).
    public static async Task<bool> UseSkillBook(Player player, PlayerInventories items,
        byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        ushort extra;
        if (player.Character.ExtraPassivePoints == ushort.MaxValue)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name}: extra passive points are already at the maximum");
            return false;
        }
        int points = QuestStaticRewards.BookPoints(1);
        extra = (ushort)Math.Min(ushort.MaxValue, player.Character.ExtraPassivePoints + points);
        // The book and the point are saved together.
        if (ItemMoves.UseForPassivePoint(items, CharacterName(player), row, item.Id, extra) is not { } taken) return false;
        player.Character.ExtraPassivePoints = extra;
        uint inventoryId = PlayerInventories.InventoryId(row);
        await Send(player, InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [item.Id], taken.Left is { } left ? [left] : []),
            $"0x00bf inventory {inventoryId}: {type.Name} used");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id), $"0x0263 {type.Name} used");
        await SendSkillBookUseEffect(player);
        await SendPassives(player);
        await Send(player, InstanceProtocol.GameMessage(
                InstanceProtocol.GameMessageSource.BackendError,
                points == 1 ? InstanceProtocol.BackendErrorId.ReceivedPassivePoint1 : InstanceProtocol.BackendErrorId.ReceivedPassivePointN,
                numericArgs: points == 1 ? null : [(0, points)]),
            $"0x0018 {type.Name}: +{points} passive skill point(s)");
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name} ({item.Id}, {type.Id}): +{points} passive point(s), {extra} extra in all");
        return true;
    }

    static bool HasFixedWhiteSockets(Item item, ModCatalog mods)
    {
        uint whiteStat = Stat.Of("local_all_sockets_are_white");
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var mod = item.Mods[i];
            if (mods.ByHash(mod.Hash) is not { } def) continue;
            for (int s = 0; s < def.Stats.Count; s++)
                if (def.Stats[s].Id == whiteStat && (s < mod.Values.Count ? mod.Values[s] : def.Stats[s].Min) != 0)
                    return true;
        }
        return false;
    }

    /// <summary>The result of applying a currency item (preserving per-item socket state such as Delve Resonators) to
    /// a target, or null when the currency refuses the target.</summary>
    internal static Item? CurrencyResult(Player player, Item target, Item currency, Random random)
    {
        var catalog = ItemsFor(player);
        if (catalog.ByHash(currency.TypeHash) is { } type
            && CurrencyEffects.IsResonatorAction(catalog.CurrencyAction(type)))
            return CurrencyEffects.Resonator(currency, target, catalog, RollsFor(player), random);
        return CurrencyResult(player, target, currency.TypeHash, random);
    }

    /// <summary>The result of applying a currency to an item, or null when the currency refuses the target. The random is
    /// AreaRng(player) normally and <see cref="ItemRolls.ForeseeRandom"/> for a Hinekora preview/commit. On an item with
    /// Memory Strands, a currency that adds random explicit mods rolls them at the item's modifier tier rating and then
    /// spends strands.</summary>
    public static Item? CurrencyResult(Player player, Item target, uint currencyTypeHash, Random random)
    {
        string? action = target.MemoryStrands > 0 && ItemsFor(player).ByHash(currencyTypeHash) is { } type
            ? ItemsFor(player).CurrencyAction(type) : null;
        if (action is null) return CurrencyEffect(player, target, currencyTypeHash, random);
        return MemoryStrands.Craft(target, action, random, () => CurrencyEffect(player, target, currencyTypeHash, random));
    }

    public const string OrbOfIntentionId = "Metadata/Items/Currency/CurrencyMoreZanaInfluencedItems";

    static Item? CurrencyEffect(Player player, Item target, uint currencyTypeHash, Random random)
    {
        const string Wisdom = "Metadata/Items/Currency/CurrencyIdentification";
        var type = ItemsFor(player).ByHash(currencyTypeHash);
        bool isEssence = type is not null && EssencesFor(player).Contains(type.Hash);
        return type?.Id switch
        {
            Wisdom => target.Identified || !target.Components.Contains("Mods") ? null : target with { Identified = true },
            CurrencyEffects.ChromaticOrb => ItemsFor(player).ByHash(target.TypeHash) is { } targetType
                && !HasFixedWhiteSockets(target, ItemsFor(player).Mods)
                ? CurrencyEffects.Chromatic(target, ItemsFor(player).Requirements(targetType), random) : null,
            CurrencyEffects.JewellersOrb => ItemsFor(player).ByHash(target.TypeHash) is { } socketType
                ? CurrencyEffects.Jewellers(target, socketType, random) : null,
            CurrencyEffects.OrbOfFusing => ItemsFor(player).ByHash(target.TypeHash) is { } linkType
                ? CurrencyEffects.Fusing(target, linkType, random) : null,
            CurrencyEffects.OrbOfAlchemy => CurrencyEffects.Alchemy(target, RollsFor(player), random),
            CurrencyEffects.ChaosOrb => CurrencyEffects.Chaos(target, RollsFor(player), random),
            CurrencyEffects.DivineOrb => RollsFor(player).Reforge(target, random, UniquesFor(player).RollsOf(target)),
            CurrencyEffects.BlessedOrb => RollsFor(player).Bless(target, random, UniquesFor(player).RollsOf(target)),
            CurrencyEffects.OrbOfScouring => CurrencyEffects.Scouring(target, RollsFor(player)),
            CurrencyEffects.OrbOfTransmutation => CurrencyEffects.Transmutation(target, RollsFor(player), random),
            CurrencyEffects.OrbOfAlteration => CurrencyEffects.Alteration(target, RollsFor(player), random),
            CurrencyEffects.OrbOfAugmentation => CurrencyEffects.Augmentation(target, RollsFor(player), random),
            CurrencyEffects.RegalOrb => CurrencyEffects.Regal(target, RollsFor(player), random),
            CurrencyEffects.ExaltedOrb => CurrencyEffects.Exalted(target, RollsFor(player), random),
            CurrencyEffects.OrbOfAnnulment => CurrencyEffects.Annulment(target, RollsFor(player), random),
            CurrencyEffects.LesserEldritchIchor or CurrencyEffects.GreaterEldritchIchor or
                CurrencyEffects.GrandEldritchIchor or CurrencyEffects.ExceptionalEldritchIchor =>
                ItemsFor(player).ByHash(target.TypeHash) is { } eldritchType &&
                CurrencyEffects.EldritchIchorTier(type!.Id) is int ichorTier
                    ? CurrencyEffects.EldritchIchor(target, eldritchType, ichorTier, RollsFor(player), random)
                    : null,
            CurrencyEffects.LesserEldritchEmber or CurrencyEffects.GreaterEldritchEmber or
                CurrencyEffects.GrandEldritchEmber or CurrencyEffects.ExceptionalEldritchEmber =>
                ItemsFor(player).ByHash(target.TypeHash) is { } emberType &&
                CurrencyEffects.EldritchEmberTier(type!.Id) is int emberTier
                    ? CurrencyEffects.EldritchEmber(target, emberType, emberTier, RollsFor(player), random)
                    : null,
            CurrencyEffects.ArmourersScrap => CurrencyEffects.ArmourerScrap(target, random, ItemsFor(player).Mods),
            CurrencyEffects.SacredOrb => ItemsFor(player).ByHash(target.TypeHash) is { } defenceType
                ? CurrencyEffects.Sacred(target, ItemsFor(player).Defences(defenceType), random, ItemsFor(player).Mods) : null,
            CurrencyEffects.BlacksmithsWhetstone => CurrencyEffects.Whetstone(target, random, ItemsFor(player).Mods),
            CurrencyEffects.OrbOfChance => OrbOfChanceUnique.Apply(ItemsFor(player), RollsFor(player),
                UniquesFor(player), DropsFor(player), target, random),
            CurrencyEffects.AncientOrb => UniquesFor(player).Reforge(target, DropsFor(player).UniqueWeight, random),
            FlaskEnchantments.Enkindling or FlaskEnchantments.Instilling => ItemsFor(player).ByHash(target.TypeHash) is { } flaskType
                ? FlaskEnchantments.Apply(target, flaskType, ItemsFor(player).Mods, type.Id == FlaskEnchantments.Instilling, random) : null,
            CurrencyEffects.GlassblowersBauble => CurrencyEffects.Glassblower(target, random, ItemsFor(player).Mods),
            CurrencyEffects.GemcuttersPrism => CurrencyEffects.Gemcutter(target),
            CurrencyEffects.FracturingOrb => CurrencyEffects.Fracture(target, RollsFor(player), random),
            CurrencyEffects.VaalOrb or VaalCorruption.AltarCorrupt => VaalCorruption.Apply(ItemsFor(player), RollsFor(player), UniquesFor(player),
                MapDevices, DropsFor(player).UniqueWeight, target, random),
            VaalCorruption.DjinnOrb => VaalCorruption.DjinnCorrupt(ItemsFor(player), RollsFor(player), target, random),
            VaalCorruption.VolatileOrb => VaalCorruption.VolatileCorrupt(ItemsFor(player), RollsFor(player),
                UniquesFor(player).RollsOf(target), target, random),
            VaalCorruption.TempleCorrupt => VaalCorruption.DoubleCorrupt(ItemsFor(player), RollsFor(player), UniquesFor(player), target, random),
            VaalCorruption.TempleGemCorrupt => VaalCorruption.TempleCorruptGem(ItemsFor(player), target, random),
            CurrencyEffects.EldritchChaosOrb => CurrencyEffects.EldritchChaos(target, RollsFor(player), random),
            CurrencyEffects.EldritchExaltedOrb => CurrencyEffects.EldritchExalted(target, RollsFor(player), random),
            CurrencyEffects.EldritchAnnulmentOrb => CurrencyEffects.EldritchAnnulment(target, RollsFor(player), random),
            CurrencyEffects.OrbOfConflict => CurrencyEffects.Conflict(target, RollsFor(player), random),
            CurrencyEffects.OrbOfDominance => OrbOfDominance.Apply(ItemsFor(player), target, random),
            MemoryStrands.OrbOfUnravelling => MemoryStrands.Unravel(ItemsFor(player), RollsFor(player), target, random),
            OrbOfIntentionId => OrbOfIntention.Apply(ItemsFor(player), target, random),
            CurrencyEffects.OrbOfBinding => ItemsFor(player).ByHash(target.TypeHash) is { } bindingType
                ? CurrencyEffects.Binding(target, bindingType, RollsFor(player), ItemsFor(player).Requirements(bindingType), random, ItemsFor(player).Mods)
                : null,
            _ when type is not null && InfluencedItems.ExaltedOrbs.TryGetValue(type.Id, out var exaltInfluence) =>
                InfluencedItems.Exalt(ItemsFor(player), RollsFor(player), target, exaltInfluence, random),
            CurrencyEffects.TaintedMythicOrb => RollTaintedMythic(player, target, random),
            CurrencyEffects.TaintedJewellersOrb => ItemsFor(player).ByHash(target.TypeHash) is { } taintedSocketType
                && CurrencyEffects.MaximumSockets(target, taintedSocketType) is var taintedMax
                && (taintedMax == 0 || target.Sockets.Count < taintedMax)
                ? CurrencyEffects.Tainted(type.Id, target, taintedSocketType, RollsFor(player), random)
                : null,
            _ when CurrencyEffects.TaintedIds.Contains(type!.Id) => ItemsFor(player).ByHash(target.TypeHash) is { } taintedType
                ? CurrencyEffects.Tainted(type.Id, target, taintedType, RollsFor(player), random)
                : null,
            _ when isEssence => EssencesFor(player).Apply(type!.Hash, target, random),
            _ when type is not null && GameEvents.ResolveItemCurrencyEffect(player, type) is { } effect => effect(target, random),
            // Rows the Id list above does not name, by their CurrencyItems.Action (CurrencyEffects.TryAction): the map
            // chisels (add_map_alt_quality, Cartographer's and the Maven's ones) and any future row with that action.
            _ => type is not null && CurrencyEffects.TryAction(ItemsFor(player), RollsFor(player), target, type, random,
                    out var byAction, UniquesFor(player).RollsOf(target), LeagueFor(player).Rules) ? byAction : null,
        };
    }

    // C→S 0x71: an item used on another one. A Scroll of Wisdom identifies an unidentified item (its explicit mods and rare
    // name are sent from now on) and loses one from its stack. Socket currency uses the same update path, including Shift.
    public static async Task UseItemOn(Player player, InstanceItems.UseItemOn use, string hex)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        const string Wisdom = "Metadata/Items/Currency/CurrencyIdentification";
        var items = ItemsOf(player);
        var stash = StashOf(player);
        // The currency and the target can each be in a stash tab (right-click the currency in the open stash; the target in
        // the currency tab's crafting slot, live 2026-10-23, or any tab): the message names the tab's inventory.
        var (usedSpot, used) = Locate(items, stash, use.InventoryId, use.ItemId);
        var (targetSpot, target) = Locate(items, stash, use.TargetInventoryId, use.TargetId);
        int? targetTab = targetSpot.Tab;
        byte targetRow = targetSpot.Row;
        string where = (usedSpot.Tab is int t ? $" (currency in stash tab {t})" : "") + (targetTab is int tt ? $" (target in stash tab {tt})" : "");
        if (used is null || target is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use item on item {use}: no such item{where}: {hex}");
            return;
        }
        // A stash tab's items are reachable only while its panel is open and, for the guild stash, by a member who may
        // take from it: the tab inventory ids are the same on every connection, so a crafted message would otherwise
        // spend stash currency with the panel closed (the condition 0x57/0x58 already use).
        if ((usedSpot.Tab is not null || targetSpot.Tab is not null) && !StashItemsUsable(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use item on item {use}: refused, the stash is closed or the guild stash may not be used{where}");
            return;
        }
        if ((usedSpot.Tab is int ut && !HasTabSent(player, stash, ut))
            || (targetSpot.Tab is int tt2 && !HasTabSent(player, stash, tt2)))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use item on item {use}: refused, stash tab not loaded{where}");
            return;
        }
        if (usedSpot.Tab is int pubTab && stash.IsPublic(pubTab))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use item on item {use}: refused, currency is in public stash tab {pubTab}");
            return;
        }
        if (target.Item.Stolen || used.Item.Stolen) return;
        if (target.Item.MercenaryLocked || (targetTab is null && targetRow == PlayerInventories.MercenaryTemporary))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use item on item {use}: refused, target is locked mercenary gear");
            return;
        }
        var type = ItemsFor(player).ByHash(used.Item.TypeHash);
        // Held/sealed crafting slots cannot be modified or spent from (except a window's own button currency).
        if (targetTab is null && GameEvents.HoldsItems(player, targetRow))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? "item"} on item {use.TargetId}: refused, target row {targetRow} keeps its items{where}");
            return;
        }
        Func<Task>? spent = null;
        if (type?.Id is VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt)
        {
            spent = GameHooks.AuthorizeHeldCurrency(player, usedSpot, used);
            if (spent is null) return;
        }
        else if (usedSpot.Tab is null && GameEvents.HoldsItems(player, usedSpot.Row) && type?.Id != VaalCorruption.AltarCorrupt)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? "item"} on item {use.TargetId}: refused, currency row {usedSpot.Row} keeps its items{where}");
            return;
        }
        // A worn item (equipment, the flask bar, jewels in the passive tree) takes only quality and flask enchant
        // currency: the others' client validators refuse it with ItemErrorItemEquipped, and the client still sends 0x71
        // for one, so the server refuses it too, before anything is spent.
        if (RefusedOnWorn(player, used.Item, targetSpot))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? "item"} on item {use.TargetId}: refused, item is equipped (row {targetRow})");
            await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, InstanceItems.ItemErrorItemEquipped);
            return;
        }
        // The client's own validator for the currency's CurrencyItems.Action refuses an unidentified target with
        // ItemErrorTargetNotIdentified, so nothing is spent here either.
        if (!target.Item.Identified && type is not null
            && ItemsFor(player).CurrencyAction(type) is { } currencyAction && RefusesUnidentifiedTarget.Contains(currencyAction))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type.Name} on item {use.TargetId}: refused, the target is not identified{where}");
            await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorTargetNotIdentified);
            return;
        }
        bool foreseeing = target.Item.Foreseeing;
        var random = foreseeing ? ItemRolls.ForeseeRandom(target.Item, used.Item.TypeHash) : AreaRng(player);
        Item? result = null;
        GameEvents.PaidCurrencyCraft? paidCraft = null;
        bool handledByCurrencyUse = false;
        var currencyEvent = target.Item.Mirrored ? GameEvents.MirroredCurrencyUse : GameEvents.CurrencyUse;
        if (type?.Id is not (CurrencyEffects.HinekorasLock or CurrencyEffects.MirrorOfKalandra)
            && currencyEvent.Any
            && GameEvents.FirstCurrencyRefusal(player, target.Item, used.Item.TypeHash) is null)
        {
            var currencyContext = new CurrencyUseContext(player, used.Item, target.Item, random, preview: false);
            bool claimed = target.Item.Mirrored
                ? await GameEvents.RunMirroredCurrencyUse(currencyContext)
                : await GameEvents.RunCurrencyUse(currencyContext);
            if (claimed)
            {
                if (currencyContext.Refusal is { } modRefusal)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? "item"} on item {use.TargetId}: refused, {modRefusal}{where}");
                    if (currencyContext.ErrorCode is ushort errorCode) await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, errorCode);
                    return;
                }
                result = currencyContext.Result;
                handledByCurrencyUse = true;
            }
        }
        bool isEssence = type is not null && EssencesFor(player).Contains(type.Hash);
        if (!handledByCurrencyUse)
        {
            if (RefusedByState(player, used.Item, target.Item) is ushort stateError)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? "item"} on item {use.TargetId}: refused, target is {(stateError == InstanceItems.ItemErrorItemMirrored ? "mirrored" : stateError == ItemErrorCannotApplyToVestigialItem ? "vestigial" : "corrupted")}{where}");
                await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, stateError);
                return;
            }
            if (GameEvents.FirstCurrencyRefusal(player, target.Item, used.Item.TypeHash) is { } refusal)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? "item"} on item {use.TargetId}: refused, {refusal}{where}");
                return;
            }
            // Mirror of Kalandra: a mirrored copy of the target goes onto the (empty) cursor, as if picked up, for the player to
            // place; the target stays as it was and its place gets no message.
            if (type?.Id == CurrencyEffects.MirrorOfKalandra)
            {
                if (CurrencyEffects.Mirror(target.Item, RollsFor(player)) is not { } copy || items.Items(PlayerInventories.Cursor).Count > 0)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 Mirror of Kalandra on item {target.Id}: refused (unidentified / corrupted / mirrored / unique / unsupported class or map tier / unmodifiable / no mods / cursor not empty){where}");
                    return;
                }
                if (await CommitUse(player, items, stash, usedSpot, targetSpot, used.Item.TypeHash, type.Name, null, copy) is not { Held: { } held }) return;
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 Mirror of Kalandra ({used.Id}) on item {target.Id}: copy {held.Id} on the cursor{where}");
                return;
            }
            // Reflecting Mist: the target turns into one of the two reflected copies in place and the other one goes onto the
            // cursor (refused while something is held, as the Mirror), sent in retail's order (CommitUse heldAfterUse).
            if (type?.Id == CurrencyEffects.ReflectingMist)
            {
                if (RollsFor(player).ReflectRefusal(target.Item) is ushort mistError)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 Reflecting Mist on item {target.Id}: refused, error 0x{mistError:X4}{where}");
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, mistError);
                    return;
                }
                // Under Hinekora's Lock the seeded roll is the previewed one (Messages.ComputeForesightPreview); Reflect clears
                // the Lock's state on both copies.
                if (items.Items(PlayerInventories.Cursor).Count > 0)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 Reflecting Mist on item {target.Id}: refused, cursor not empty{where}");
                    return;
                }
                var (kept, reflected) = RollsFor(player).Reflect(target.Item, random);
                if (await CommitUse(player, items, stash, usedSpot, targetSpot, used.Item.TypeHash, type.Name, kept, reflected,
                        heldAfterUse: true) is not { Held: { } mistCopy }) return;
                // A refused use keeps Hinekora's Lock's previewed state, as the other currency does.
                if (foreseeing) player.ForesightRequest = null;
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 Reflecting Mist ({used.Id}) on item {target.Id}: reflected, copy {mistCopy.Id} on the cursor{where}; from: "
                    + string.Join("; ", target.Item.Mods.Select(ItemsFor(player).Mods.Describe)) + " | kept: "
                    + string.Join("; ", kept.Mods.Select(ItemsFor(player).Mods.Describe)) + " | copy: " + string.Join("; ", reflected.Mods.Select(ItemsFor(player).Mods.Describe)));
                return;
            }
            // What the currency makes of the target, or null (nothing happens, nothing is spent).
            // A corrupted item takes no currency but a Scroll of Wisdom and Tainted currency (which needs one). A mirrored item
            // can still be identified with a Scroll of Wisdom (e.g. mirrored drops from strongboxes), and refuses all modifying
            // currency (a Reflective Oil is not modelled).
            result = type?.Id == CurrencyEffects.HinekorasLock
                ? RollsFor(player).ApplyLock(target.Item, random)
                : target.Item.Mirrored && type?.Id != Wisdom ? null
                : target.Item.Vestigial && type is not null && RefusesVestigial(ItemsFor(player), used.Item, type) ? null
                : ItemModStats.IsLockedByCorruption(target.Item, ItemsFor(player).Mods) && type?.Id != Wisdom
                    && type?.Id != VaalCorruption.DjinnOrb && !CurrencyEffects.TaintedIds.Contains(type?.Id ?? "") ? null
                : type?.Id == CurrencyEffects.FacetorsLens
                    ? (ItemsFor(player).ByHash(target.Item.TypeHash) is { } lensGemType
                        ? CurrencyEffects.ApplyFacetorsLens(target.Item, ItemsFor(player).Gem(lensGemType), used.Item.GemExperience)
                        : null)
                : await RollCurrency();

            async Task<Item?> RollCurrency()
            {
                paidCraft = PreparePaidCraft(player, target.Item, used.Item.TypeHash, random);
                if (foreseeing && paidCraft is null) return CurrencyResult(player, target.Item, used.Item, random);
                var crafted = paidCraft?.Result ?? await GameEvents.ResolveCurrencyCrafting(player, target.Item, used.Item.TypeHash, random);
                if (crafted is null) return CurrencyResult(player, target.Item, used.Item, random);
                // A guaranteed unique from an Omen of Fortune bypasses the ordinary Chance roll.
                return target.Item.MemoryStrands > 0 && type?.Id == CurrencyEffects.OrbOfChance
                    ? MemoryStrands.Craft(target.Item, ItemsFor(player).CurrencyAction(type), random, () => crafted)
                    : crafted;
            }
        }
        // A double corruption can destroy its target: the currency and the item leave together. Under Hinekora's Lock there
        // is no preview of a destruction, so the foreseen use is refused (nothing is spent).
        if (ReferenceEquals(result, VaalCorruption.Destroyed))
        {
            if (foreseeing)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 {type!.Name} on item {target.Id}: refused, a foreseen destruction{where}");
                return;
            }
            if (await CommitDestroy(player, items, stash, usedSpot, targetSpot, used.Item.TypeHash, type!.Name, target, spent))
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 {type.Name} ({used.Id}) on item {target.Id}: the item was destroyed{where}");
            return;
        }
        bool hasCachedForesight = foreseeing && type?.Id != CurrencyEffects.HinekorasLock
            && type?.Id is not (CurrencyEffects.OrbOfChance or CurrencyEffects.JewellersOrb or CurrencyEffects.OrbOfFusing or CurrencyEffects.ChromaticOrb)
            && player.ForesightRequest is { } foresightReq && foresightReq.TargetId == target.Id
            && foresightReq.TargetInventoryId == use.TargetInventoryId && foresightReq.InventoryId == use.InventoryId
            && foresightReq.CurrencyId == used.Id && foresightReq.Seed == target.Item.ForeseeSeed;
        if (!hasCachedForesight && result is not null && type?.Id != CurrencyEffects.HinekorasLock)
            result = GameEvents.ResolveCurrencyCrafted(player, target.Item, result, used.Item.TypeHash, random, used.Item, preview: false);
        // Hinekora's Lock: the next currency commits exactly the previewed result (from 0x29d/0x2a0) and clears the
        // state; without a stored preview the seeded result is the same item. A refused currency keeps the state.
        if (foreseeing && type?.Id != CurrencyEffects.HinekorasLock)
        {
            Item? preview = hasCachedForesight ? player.ForesightRequest!.Value.Preview : result;
            player.ForesightRequest = null;
            result = preview is null ? null : ItemRolls.ClearForesee(preview);
        }
        if (result is null)
        {
            if (type?.Id == CurrencyEffects.JewellersOrb && ItemsFor(player).ByHash(target.Item.TypeHash) is { } refusedType)
                Console.WriteLine($"[gateway] Jeweller target {target.Id}: {refusedType.Id}, class {refusedType.Class}, ilvl {target.Item.ItemLevel}, " +
                    $"sockets {target.Item.Sockets.Count}, roll cap {CurrencyEffects.MaximumSockets(target.Item, refusedType)}, " +
                    $"base cap {CurrencyEffects.SocketCapacity(target.Item, refusedType)}, gems {target.Item.Sockets.Count(s => s.Gem is not null)}");
            string? refusedAction = type is not null ? ItemsFor(player).CurrencyAction(type) : null;
            if (type?.Id == VaalCorruption.VolatileOrb && target.Item.Rarity != ItemRarity.Unique)
                await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorTargetNotUnique);
            else if (type?.Id == OrbOfIntentionId
                && OrbOfIntention.Check(ItemsFor(player), target.Item) is var intention and not OrbOfIntention.Refusal.None)
                await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, intention switch
                {
                    OrbOfIntention.Refusal.Mirrored => InstanceItems.ItemErrorItemMirrored,
                    OrbOfIntention.Refusal.Corrupted => InstanceItems.ItemErrorTargetCorrupted,
                    OrbOfIntention.Refusal.Maximum => ItemErrorTooManyZanaInfluenceEnchants,
                    _ => ItemErrorWrongBaseType,
                });
            else if (type?.Id == CurrencyEffects.OrbOfRemembrance || refusedAction == "apply_zana_influence")
            {
                if (target.Item.Mirrored)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, InstanceItems.ItemErrorItemMirrored);
                else if (ItemModStats.IsLockedByCorruption(target.Item, ItemsFor(player).Mods))
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, InstanceItems.ItemErrorTargetCorrupted);
                else if (!target.Item.Identified)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorTargetNotIdentified);
                else if (ItemsFor(player).ByHash(target.Item.TypeHash) is not { } remType
                    || !(remType.Components.Contains("Weapon") || remType.Components.Contains("Armour")
                        || remType.Class is "Amulet" or "Ring" or "Belt" or "Quiver")
                    || !target.Item.Components.Contains("Mods"))
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorWrongBaseType);
                else if (remType.Unmodifiable)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorTargetUnmodifiable);
                else if (target.Item.Rarity != ItemRarity.Normal)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorTargetNotNormal);
            }
            else if (type?.Id == MemoryStrands.OrbOfUnravelling || refusedAction == "consume_zana_influence_upgrade_mods")
            {
                if (target.Item.Mirrored)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, InstanceItems.ItemErrorItemMirrored);
                else if (ItemModStats.IsLockedByCorruption(target.Item, ItemsFor(player).Mods))
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, InstanceItems.ItemErrorTargetCorrupted);
                else if (target.Item.MemoryStrands == 0)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorNoMemoryStrands);
            }
            else if (type?.Id is CurrencyEffects.OrbOfAugmentation or CurrencyEffects.FoulbornOrbOfAugmentation
                or CurrencyEffects.ExaltedOrb or CurrencyEffects.FoulbornExaltedOrb
                or CurrencyEffects.RegalOrb or CurrencyEffects.FoulbornRegalOrb
                || refusedAction is "add_mod_to_magic" or "mutated_add_mod_to_magic"
                    or "add_mod_to_rare" or "mutated_add_mod_to_rare"
                    or "upgrade_magic_to_rare" or "mutated_upgrade_magic_to_rare")
            {
                if (AffixCurrencyRefusalError(player, target.Item, type?.Id, refusedAction) is ushort affixError)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, affixError);
            }
            else if (!handledByCurrencyUse
                && (type?.Id == CurrencyEffects.FracturingOrb || refusedAction == "fracture_random_mod"))
            {
                if (FractureRefusalError(player, target.Item) is ushort fractureError)
                    await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, fractureError);
            }
            else if (type?.Id is CurrencyEffects.OrbOfFusing or CurrencyEffects.JewellersOrb
                    or CurrencyEffects.TaintedJewellersOrb
                || refusedAction is "reroll_socket_links" or "reroll_socket_numbers"
                    or "heist_weapon_enchant" or "heist_armour_enchant")
            {
                bool tainted = type?.Id == CurrencyEffects.TaintedJewellersOrb;
                bool socketEligible = !target.Item.Mirrored
                    && (tainted ? target.Item.Corrupted : !ItemModStats.IsLockedByCorruption(target.Item, ItemsFor(player).Mods));
                if (socketEligible)
                {
                    if (target.Item.Sockets.Any(s => s.Gem is not null))
                        await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorSocketsNotEmpty);
                    else if (type?.Id == CurrencyEffects.OrbOfFusing || refusedAction == "reroll_socket_links")
                    {
                        int count = target.Item.Sockets.Count;
                        int abyssCount = target.Item.Sockets.Count(s => s.Colour == SocketColour.Abyss);
                        int groupCount = target.Item.Links?.Count ?? count;
                        if (groupCount - abyssCount < 2 && (count >= 5 || count == 1))
                            await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorItemAlreadyFullyLinked);
                    }
                    else if ((type?.Id == CurrencyEffects.JewellersOrb || refusedAction == "reroll_socket_numbers" || tainted)
                        && ItemsFor(player).ByHash(target.Item.TypeHash) is { } socketType
                        && CurrencyEffects.MaximumSockets(target.Item, socketType) is var max
                        && max > 0 && target.Item.Sockets.Count >= max)
                        await SendItemError(player, used.Item.TypeHash, use.InventoryId, use.ItemId, ItemErrorItemAlreadyFullSockets);
                }
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 use {type?.Name ?? $"0x{used.Item.TypeHash:x8}"} on item {use.TargetId}: " +
                (type is not null && RecognizedItemCurrency(player, type, isEssence)
                    ? "target refused (corrupted / mirrored / identified / wrong rarity / no explicit mods / unsupported sockets / maximum sockets / socketed gems / protected links / fixed defence bases)" : $"not handled: {hex}"));
            return;
        }
        // The currency and the changed item are saved together, with the quest flags the use sets (GameEvents.CurrencyQuestFlags).
        var useFlags = GameEvents.QuestFlagsOfCurrencyUse(player, used.Item);
        var expected = paidCraft is not null || type?.Id is CurrencyEffects.TaintedDivineTeardrop or CurrencyEffects.TaintedMythicOrb
            ? target.Item : null;
        bool uniqueReveal = target.Item.Rarity != ItemRarity.Unique && result.Rarity == ItemRarity.Unique;
        if (await CommitUse(player, items, stash, usedSpot, targetSpot, used.Item.TypeHash, type!.Name, result, null, useFlags, uniqueReveal,
            useEffect: type.Id != VaalCorruption.VolatileOrb, expected: expected, paidCraft: paidCraft, onSpent: spent,
            freshTargetId: RepeatsOnTarget(player, type.Id, targetSpot, result))
            is not { Changed: { } identified }) return;
        if (targetTab is null && targetRow == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        await CheckCraftingAchievements(player, type!.Id, target.Item, identified.Item);
        if (type.Id == CurrencyEffects.ChromaticOrb)
            await AdvanceAchievementCounter(player, "DeepwaterCraftingChromatic1_1");
        if (type.Id == CurrencyEffects.FacetorsLens)
            await CheckGemLevelAchievements(player, identified.Item, ItemsFor(player).GemLevel(identified.Item));
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 {type!.Name} ({used.Id}) on item {target.Id}: " + (type.Id == CurrencyEffects.SacredOrb ? $"defence base roll {target.Item.DefenceBaseRoll} -> {identified.Item.DefenceBaseRoll}"
            : type.Id == CurrencyEffects.OrbOfRemembrance ? $"memory strands {target.Item.MemoryStrands} -> {identified.Item.MemoryStrands}"
            : isEssence || type.Id is Wisdom or FlaskEnchantments.Enkindling or FlaskEnchantments.Instilling or CurrencyEffects.OrbOfAlchemy or CurrencyEffects.ChaosOrb or CurrencyEffects.DivineOrb or CurrencyEffects.BlessedOrb or CurrencyEffects.OrbOfScouring or CurrencyEffects.OrbOfTransmutation or CurrencyEffects.OrbOfAlteration or CurrencyEffects.OrbOfAugmentation or CurrencyEffects.RegalOrb or CurrencyEffects.ExaltedOrb or CurrencyEffects.OrbOfAnnulment or CurrencyEffects.AncientOrb or CurrencyEffects.ArmourersScrap or CurrencyEffects.BlacksmithsWhetstone or CurrencyEffects.OrbOfChance or CurrencyEffects.VaalOrb or VaalCorruption.AltarCorrupt or VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt or VaalCorruption.DjinnOrb or VaalCorruption.VolatileOrb or CurrencyEffects.GlassblowersBauble or CurrencyEffects.GemcuttersPrism or CurrencyEffects.FracturingOrb or CurrencyEffects.LesserEldritchIchor or CurrencyEffects.GreaterEldritchIchor or CurrencyEffects.GrandEldritchIchor or CurrencyEffects.ExceptionalEldritchIchor or CurrencyEffects.LesserEldritchEmber or CurrencyEffects.GreaterEldritchEmber or CurrencyEffects.GrandEldritchEmber or CurrencyEffects.ExceptionalEldritchEmber
                || InfluencedItems.ExaltedOrbs.ContainsKey(type.Id) || type.Id == MemoryStrands.OrbOfUnravelling
            ? string.Join("; ", identified.Item.Mods.Select(ItemsFor(player).Mods.Describe))
            : $"sockets {string.Join(" ", identified.Item.Sockets.Select(k => k.Colour))}; link groups {string.Join(",", identified.Item.Links ?? [])}")
            + (type.Id != CurrencyEffects.OrbOfRemembrance && target.Item.MemoryStrands != identified.Item.MemoryStrands
                ? $"; memory strands {target.Item.MemoryStrands} -> {identified.Item.MemoryStrands}" : ""));
    }

    static Item? RollTaintedMythic(Player player, Item target, Random rng)
    {
        if (!target.Corrupted || target.Mirrored || target.Vestigial || target.Rarity == ItemRarity.Unique
            || target.StackSize > 1 || target.Sockets.Any(socket => socket.Gem is not null)) return null;
        var items = ItemsFor(player);
        if (items.ByHash(target.TypeHash) is not { Supported: true, Unmodifiable: false } type
            || CurrencyEffects.IsMap(target, type)) return null;
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var candidates = uniques.All.Where(unique => unique.BaseTypeId == type.Id
            && !unique.EncounterOnly && !unique.Corrupted && !unique.Mirrored
            && !unique.Name.StartsWith("Replica ", StringComparison.Ordinal) && drops.UniqueWeight(unique.Name) > 0).ToArray();
        if (candidates.Length == 0) return null;
        // The drop catalog's absolute weights leave a failed roll for rare uniques. The extra destruction
        // gate is a local estimate and gives a destruction outcome even for a base with total weight >= 1.
        var chosen = rng.Next(2) == 0 ? drops.PickUnique(candidates, rng) : null;
        if (chosen is null) return VaalCorruption.Destroyed;
        if (OrbOfChanceUnique.TryBuildChancedUnique(items, uniques, type, target, chosen, rng) is not { } item) return null;
        if (chosen.Implicits is null) return item;
        var implicits = target.Mods.Where(mod => mod.Section == ModSection.Implicit
            && items.Mods.ByHash(mod.Hash)?.GenerationType == ItemRolls.CorruptedImplicit).ToArray();
        return implicits.Length == 0 ? item
            : item with { Mods = [.. implicits, .. item.Mods.Where(mod => mod.Section != ModSection.Implicit)] };
    }

    // Where an item named by (inventory id, item id) is: a stash tab when the inventory is one (decided by the inventory, not
    // the item id: stash and character ids can be equal), otherwise the character inventory row named by inventoryId.
    public static (ItemMoves.Spot Spot, InventoryItem? Item) Locate(PlayerInventories items, AccountStash stash, uint inventoryId, uint itemId)
    {
        if (stash.TabOf(inventoryId) is int tab)
            return (new(tab, 0, itemId), stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId));
        if (inventoryId != 0)
            return PlayerInventories.Row(inventoryId) is byte expectedRow
                ? (new(null, expectedRow, itemId), items.Items(expectedRow).FirstOrDefault(i => i.Id == itemId))
                : (new(null, 0, itemId), null);
        return items.RowOf(itemId) is byte row ? (new(null, row, itemId), items.Items(row).FirstOrDefault(i => i.Id == itemId)) : (new(null, 0, itemId), null);
    }

    // A worn item: one of the character's own slots (Inventories column 4, sent as flag bit 1: equipment and the flask bar)
    // or the passive tree's jewels (row 23). The client's currency validators (0x141f86f70, 0x141f89920) refuse these with
    // ItemErrorItemEquipped; the second weapon set's rows are not among them.
    public static bool Worn(ItemMoves.Spot spot) => spot.Tab is null
        && (spot.Row == PlayerInventories.PassiveJewels
            || spot.Row < InstanceInventories.PlayerDefaults.Length && InstanceInventories.PlayerDefaults[spot.Row] is { Equipment: true } slot && slot.Row == spot.Row);

    // Whether a currency is refused on its target because the target is worn. Quality currency (armour, weapon, flask and
    // jewellery quality, Tainted ones included) and the flask enchant orbs (Enkindling, Instilling) work on worn items in
    // the official game (live 2026-11-23); every other currency checked there (transmutation to scouring, Divine,
    // Blessed, Eldritch) is refused. Decided by the client's CurrencyItems action.
    public static bool RefusedOnWorn(Player player, Item currency, ItemMoves.Spot target) =>
        Worn(target) && !TakesWorn(ItemsFor(player).ByHash(currency.TypeHash) is { } t ? ItemsFor(player).CurrencyAction(t) : null);

    static bool TakesWorn(string? action) => action is not null
        && (action.StartsWith("add_", StringComparison.Ordinal) && action.Contains("_quality", StringComparison.Ordinal)
            && action != "add_gem_quality" && action != "add_map_alt_quality"
            || action is "add_flask_seal" or "add_flask_injector");

    // The item error a handled currency gets from its target's state, or null: a mirrored item takes only a Scroll of Wisdom
    // (a Reflective Oil is not modelled); a vestigial item refuses only retail's 0x11D1 transform currencies (3.29 client:
    // Tainted Mythic Orb 0x141f8cca0, Orb of Chance 0x141f88400, Conqueror/Shaper/Elder Exalted Orbs 0x141f88c00, Eldritch
    // Ichors/Embers 0x141f8ea90, Ukatoa's Ducat 0x141f8ed20, Fracturing Orb / Fractured Fossil, Enshrouding Crystals, Flesh
    // of Xesht); and a corrupted item takes only a Scroll of Wisdom, Djinn-Touched Vaal Orb and Tainted currency unless a
    // local modifier permits modification while corrupted (0x141f84a30 / 0x1421f0350).
    static bool RefusesVestigial(ItemCatalog catalog, Item currency, ItemCatalog.BaseType type)
    {
        if (type.Id is CurrencyEffects.TaintedMythicOrb or CurrencyEffects.OrbOfChance or CurrencyEffects.FracturingOrb
            or CurrencyEffects.LesserEldritchIchor or CurrencyEffects.GreaterEldritchIchor
            or CurrencyEffects.GrandEldritchIchor or CurrencyEffects.ExceptionalEldritchIchor
            or CurrencyEffects.LesserEldritchEmber or CurrencyEffects.GreaterEldritchEmber
            or CurrencyEffects.GrandEldritchEmber or CurrencyEffects.ExceptionalEldritchEmber
            or "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueGeneral"
            || InfluencedItems.ExaltedOrbs.ContainsKey(type.Id))
            return true;
        if (catalog.CurrencyAction(type) is "upgrade_to_unique_hellscape" or "transmute_to_random"
            or "add_influence_mod_to_rare" or "add_eldritch_implicit_amulet" or "fracture_random_mod"
            or "legion_cocoon_unique")
            return true;
        return CurrencyEffects.ResonatorFractures(currency, catalog);
    }

    static bool RecognizedItemCurrency(Player player, ItemCatalog.BaseType type, bool essence) =>
        CurrencyEffects.Recognizes(ItemsFor(player), type, essence) || InfluencedItems.ExaltedOrbs.ContainsKey(type.Id)
        || type.Id is OrbOfIntentionId or MemoryStrands.OrbOfUnravelling
        || type.Id == VaalCorruption.VolatileOrb
        || type.Id is VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt
        || GameEvents.ResolveItemCurrencyEffect(player, type) is not null;

    public static ushort? RefusedByState(Player player, Item currency, Item target)
    {
        var catalog = ItemsFor(player);
        if (!target.Mirrored && !target.Corrupted && !target.Vestigial || catalog.ByHash(currency.TypeHash) is not { } type
            || type.Id is not (CurrencyEffects.MirrorOfKalandra or CurrencyEffects.HinekorasLock)
                && !RecognizedItemCurrency(player, type, EssencesFor(player).Contains(type.Hash)))
            return null;
        if (target.Mirrored) return type.Id == "Metadata/Items/Currency/CurrencyIdentification"
            ? null : InstanceItems.ItemErrorItemMirrored;
        if (target.Vestigial && RefusesVestigial(catalog, currency, type))
            return ItemErrorCannotApplyToVestigialItem;
        if (!ItemModStats.IsLockedByCorruption(target, catalog.Mods))
            return null;
        return type.Id is "Metadata/Items/Currency/CurrencyIdentification" or VaalCorruption.DjinnOrb || CurrencyEffects.TaintedIds.Contains(type.Id)
            ? null : InstanceItems.ItemErrorTargetCorrupted;
    }

    // ClientStrings row 1211 ItemErrorTargetNotIdentified ("Target is not identified."), row 1229 ItemErrorSocketsNotEmpty
    // ("Item's Sockets are not empty."), row 1230 ItemErrorItemAlreadyFullyLinked, row 1231 ItemErrorItemAlreadyFullSockets
    // ("Item already has the maximum number of Sockets."), row 1232 ItemErrorItemCannotIncreaseRarity,
    // row 1233 ItemErrorTargetNotNormal, row 1234 ItemErrorTargetNotMagic, row 1235 ItemErrorTargetNotRare,
    // row 1247 ItemErrorFailedToGenerateMod ("Could not generate Mod."), row 1264 ItemErrorItemTooManyMods,
    // row 1265 ItemErrorWrongBaseType, and row 6401 ItemErrorTargetUnmodifiable (the error code is row + 1).
    const ushort ItemErrorTargetNotIdentified = 0x04BC;
    const ushort ItemErrorSocketsNotEmpty = 0x04CE;
    const ushort ItemErrorItemAlreadyFullyLinked = 0x04CF;
    const ushort ItemErrorItemAlreadyFullSockets = 0x04D0;
    const ushort ItemErrorItemCannotIncreaseRarity = 0x04D1;
    const ushort ItemErrorTargetNotNormal = 0x04D2;
    const ushort ItemErrorTargetNotMagic = 0x04D3;
    const ushort ItemErrorTargetNotRare = 0x04D4;
    const ushort ItemErrorFailedToGenerateMod = 0x04E0;
    const ushort ItemErrorItemTooManyMods = 0x04F1;
    const ushort ItemErrorWrongBaseType = 0x04F2;
    const ushort ItemErrorTargetUnmodifiable = 0x1902;

    static ushort? AffixCurrencyRefusalError(Player player, Item target, string? currencyId, string? action)
    {
        var catalog = ItemsFor(player);
        if (target.Mirrored) return InstanceItems.ItemErrorItemMirrored;
        if (ItemModStats.IsLockedByCorruption(target, catalog.Mods)) return InstanceItems.ItemErrorTargetCorrupted;
        if (!target.Identified) return ItemErrorTargetNotIdentified;
        var baseType = catalog.ByHash(target.TypeHash);
        if (baseType is null || !baseType.Supported || !target.Components.Contains("Mods") || !baseType.Components.Contains("Mods"))
            return ItemErrorWrongBaseType;
        if (baseType.Unmodifiable)
            return ItemErrorTargetUnmodifiable;
        bool isAugment = currencyId is CurrencyEffects.OrbOfAugmentation or CurrencyEffects.FoulbornOrbOfAugmentation
            || action is "add_mod_to_magic" or "mutated_add_mod_to_magic";
        bool isRegal = currencyId is CurrencyEffects.RegalOrb or CurrencyEffects.FoulbornRegalOrb
            || action is "upgrade_magic_to_rare" or "mutated_upgrade_magic_to_rare";
        if (isAugment || isRegal)
        {
            if (target.Rarity != ItemRarity.Magic) return ItemErrorTargetNotMagic;
            if (isRegal && (target.Components.Contains("Flask") || target.Components.Contains("Tincture")))
                return ItemErrorItemCannotIncreaseRarity;
        }
        else if (target.Rarity != ItemRarity.Rare)
            return ItemErrorTargetNotRare;
        var (maxPrefix, maxSuffix) = isAugment ? (1, 1) : RollsFor(player).RareMaxAffixes(target);
        int prefixes = 0, suffixes = 0;
        foreach (var mod in target.Mods)
        {
            if (mod.Section != ModSection.Explicit) continue;
            int? gen = catalog.Mods.ByHash(mod.Hash)?.GenerationType;
            if (gen == ItemRolls.Prefix) prefixes++;
            else if (gen == ItemRolls.Suffix) suffixes++;
        }
        return prefixes >= maxPrefix && suffixes >= maxSuffix
            ? ItemErrorItemTooManyMods
            : ItemErrorFailedToGenerateMod;
    }

    // Matches AffixCurrencyRefusalError state order; UseItemOn's RefusesUnidentifiedTarget pre-check emits 0x04BC
    // before state checks.
    public static ushort? FractureRefusalError(Player player, Item target)
    {
        var catalog = ItemsFor(player);
        if (target.Mirrored) return InstanceItems.ItemErrorItemMirrored;
        if (target.Vestigial) return ItemErrorCannotApplyToVestigialItem;
        if (ItemModStats.IsLockedByCorruption(target, catalog.Mods)) return InstanceItems.ItemErrorTargetCorrupted;
        if (!target.Identified) return ItemErrorTargetNotIdentified;
        var baseType = catalog.ByHash(target.TypeHash);
        if (baseType is null || !baseType.Supported || !target.Components.Contains("Mods")
            || !baseType.Components.Contains("Mods"))
            return ItemErrorWrongBaseType;
        if (baseType.Unmodifiable) return ItemErrorTargetUnmodifiable;
        if (!baseType.CanBeFractured) return ItemErrorWrongBaseType;
        if (target.Synthesised) return ItemErrorCannotApplyToSyntheticItem;
        if (target.Influences != ItemInfluence.None || target.FracturedCount > 0)
            return ItemErrorCannotFractureSpecialItems;
        if (target.Rarity != ItemRarity.Rare) return ItemErrorTargetNotRare;
        if (target.Mods.Count(m => m.Section == ModSection.Explicit) < 4)
            return ItemErrorNotEnoughMods;
        return null;
    }
    // ClientStrings row 2426 ItemErrorTargetNotUnique ("Target is not Unique."), row 4559
    // ItemErrorCannotApplyToSyntheticItem, row 4560 ItemErrorCannotApplyToVestigialItem,
    // row 4564 ItemErrorCannotFractureSpecialItems, row 5206 ItemErrorNotEnoughMods.
    const ushort ItemErrorTargetNotUnique = 0x097B;
    const ushort ItemErrorCannotApplyToSyntheticItem = 0x11D0;
    const ushort ItemErrorCannotApplyToVestigialItem = 0x11D1;
    const ushort ItemErrorCannotFractureSpecialItems = 0x11D5;
    const ushort ItemErrorNotEnoughMods = 0x1457;
    // ClientStrings row 7811 ItemErrorNoZanaInfluence ("Item does not have any Memory Strands"), row 7812
    // ItemErrorTooManyZanaInfluenceEnchants ("Maximum number of Orbs of Intention applied to this Map").
    const ushort ItemErrorNoMemoryStrands = 0x1E84;
    const ushort ItemErrorTooManyZanaInfluenceEnchants = 0x1E85;

    // The CurrencyItems.Action values whose client validator (3.29.3c: the one registered for the action, e.g. 0x141f86f70
    // for "reroll", 0x141f893c0 for "reroll_socket_numbers", 0x141f8f310 for the Eldritch orbs) refuses an unidentified
    // target with 0x4bc. The actions that do take one are identify, the quality orbs (the Hellscape ones included),
    // transmute_to_* (Transmutation, Alchemy, Chance), reroll_implicit_mod (Blessed), reroll_variable_defences (Sacred),
    // the flask enchant orbs, Eldritch Ichors/Embers, and the map chisels. duplicate (Mirror) checks Identified in its
    // own validator 0x1421f3080.
    static readonly HashSet<string> RefusesUnidentifiedTarget =
    [
        "add_deepwater_hazard_belt_mod", "add_deepwater_tattoo_enchant", "add_eldritch_implicit_amulet",
        "add_influence_mod_to_rare", "add_mod_and_corrupt_rare_abyss_jewel", "add_mod_to_magic", "add_mod_to_rare",
        "add_mod_to_rare_eldritch", "add_mod_to_rare_hellscape", "add_pantheon_aspect", "conflict_orb",
        "consume_zana_influence_upgrade_mods", "convert_to_normal", "corrupt_item", "delve_currency_reroll",
        "duplicate", "fracture_random_mod", "hinekoras_lock", "incursion_corrupt", "inital_imprint",
        "legion_cocoon_unique", "mutated_add_mod_to_magic", "mutated_add_mod_to_rare", "mutated_upgrade_magic_to_rare",
        "remove_random_mod", "remove_random_mod_eldritch", "replace_rare_mod_veiled", "reroll",
        "reroll_cluster_type_enchant_mod_action", "reroll_deepwater_chart", "reroll_magic", "reroll_map_type",
        "reroll_mod_values", "reroll_mod_values_outside_ranges_hellscape", "reroll_rare_eldritch",
        "reroll_rare_hellscape", "reroll_rare_infamous", "reroll_rare_veiled", "reroll_single_attribute_modifier",
        "reroll_socket_colours", "reroll_socket_colours_hellscape", "reroll_socket_links",
        "reroll_socket_links_hellscape", "reroll_socket_numbers", "reroll_socket_numbers_hellscape", "reroll_unique",
        "special_corrupt_item", "split_to_single_explicit", "transfer_item_influence", "upgrade_influence_mod",
        "upgrade_magic_to_rare", "upgrade_map_tier", "upgrade_mod_tier_hellscape", "upgrade_to_unique_hellscape",
        "use_essence", "use_high_essence",
    ];

    // A refused currency use, as retail sends it (3.30 capture, 2026-12-10): S→C 0x18 BackendErrors FailedToApplyCurrency
    // ("Failed to apply item: {0}", the item error in slot 9, flags 0x0002), then S→C 0x263 for the currency stack with the
    // same error as its result (GenericFail.ogg and the floating error, 0x140dda620). The error is the ClientStrings row + 1.
    static async Task SendItemError(Player player, uint currencyTypeHash, uint inventoryId, uint itemId, ushort error)
    {
        string reason = GameServer.Core.ClientTables.TableOrNull("ClientStrings")?.Row(error - 1)?.TextOrNull("Text") is { Length: > 0 } known
            ? known : $"error 0x{error:x4}";
        await Send(player, InstanceProtocol.FailedToApplyCurrencyMessage(error), $"0x0018 Failed to apply item: {reason}");
        await Send(player, InstanceItems.ItemUsed(currencyTypeHash, inventoryId, itemId, result: error),
            $"0x0263 item {itemId} refused (0x{error:x4})");
    }

    // A currency that destroys its target: one leaves its stack and the target is gone, saved together; the client gets
    // both places' changes and the currency's use. False when either item is gone (nothing changes).
    static async Task<bool> CommitDestroy(Player player, PlayerInventories items, AccountStash stash,
        ItemMoves.Spot used, ItemMoves.Spot target, uint currencyTypeHash, string name, InventoryItem? destroyed = null, Func<Task>? onSpent = null)
    {
        bool unlocked = false;
        var result = Saves.Atomically(() =>
        {
            var moved = ItemMoves.UseAndDestroy(items, stash, used, target, destroyed?.Item);
            if (moved is not null) unlocked = RecordCurrencyUse(player, currencyTypeHash);
            return moved;
        });
        if (result is not var (left, _))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 {name} on item {target.Id}: refused (the currency or the target is gone, or offered in a trade)");
            return false;
        }
        if (onSpent is not null) await onSpent();
        List<InventoryItem> usedNow = left is { } l ? [l] : [];
        string spent = $"{name} used" + (left is null ? ", stack gone" : $", {left.Item.StackSize} left");
        if (used.Tab == target.Tab && (used.Tab is not null || used.Row == target.Row))
            await SendItemPlace(player, items, stash, target, [used.Id, target.Id], usedNow, $"item {target.Id} destroyed, {spent}");
        else
        {
            await SendItemPlace(player, items, stash, used, [used.Id], usedNow, spent);
            await SendItemPlace(player, items, stash, target, [target.Id], [], $"item {target.Id} destroyed");
            if (target.Tab is null && PlayerInventories.ShowsOnModel(target.Row)) await SendEquipment(player, items);
        }
        // The currency's use effect (CurrencyUseEffects) plays where the destroyed item was. The Volatile Vaal Orb plays
        // it only here, not on an item it keeps (UseItemOn).
        await SendCurrencyUsed(player, stash, used, target, destroyed, currencyTypeHash, name);
        if (unlocked) await SendUsedCurrencies(player);
        return true;
    }

    // The regular quality currencies repeat while the player holds Ctrl and the left button on an item, the currency on the
    // cursor: the client sends the use again each time the item in that cell comes back with a new id (its repeat for
    // currency used on an item), so the changed item gets a fresh id. At maximum quality the use is refused and the repeat
    // stops. Worn items keep their id (skills and the flask bar refer to it).
    static bool RepeatsOnTarget(Player player, string currency, ItemMoves.Spot target, Item result)
    {
        if (target.Tab is null && target.Row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory))
            return false;
        if (currency is CurrencyEffects.ArmourersScrap or CurrencyEffects.BlacksmithsWhetstone or CurrencyEffects.GlassblowersBauble
            or CurrencyEffects.GemcuttersPrism or CurrencyEffects.CartographersChisel)
            return true;
        if (currency is not (CurrencyEffects.JewellersOrb or CurrencyEffects.OrbOfFusing)
            || ItemsFor(player).ByHash(result.TypeHash) is not { } type)
            return false;
        int max = CurrencyEffects.MaximumSockets(result, type);
        // Jeweller's Orb: the held repeat stops once the item has as many sockets as it can roll.
        if (currency == CurrencyEffects.JewellersOrb) return result.Sockets.Count < max;
        // Orb of Fusing: it stops only at a full five- or six-link on a body armour or weapon; anything
        // else is relinked for as long as the button is held. Keeping the item id ends the client's repeat
        // without refusing a single use.
        int abyss = result.Sockets.Count(s => s.Colour == SocketColour.Abyss);
        bool fullyLinked = (result.Links?.Count ?? result.Sockets.Count) - abyss < 2;
        return !(fullyLinked && result.Sockets.Count >= 5 && (type.Class == "Body Armour" || type.Tags.Contains("weapon")));
    }

    // A currency use (C→S 0x71 / Shift 0x72) committed for any inventory and stash combination (ItemMoves.Use): one 0xbf per
    // place changed, one for both when the currency and the target share it, removing and adding the same ids as the client
    // needs; then the cursor when a new item is held. A tab the panel shows again after a tab switch unloaded it is loaded
    // again first (SendTabChange, #710). Quest flags the use sets are saved in its transaction and set and sent after the
    // items. Null when nothing changed.
    static async Task<(InventoryItem? Changed, InventoryItem? Held)?> CommitUse(Player player, PlayerInventories items, AccountStash stash,
        ItemMoves.Spot used, ItemMoves.Spot target, uint currencyTypeHash, string name, Item? change, Item? held,
        IReadOnlyCollection<string>? questFlags = null, bool revealFlash = false, bool useEffect = true,
        bool heldAfterUse = false, Item? expected = null, GameEvents.PaidCurrencyCraft? paidCraft = null, Func<Task>? onSpent = null,
        bool freshTargetId = false)
    {
        PlayerInventories.Consumption? payment = null;
        bool unlocked = false;
        bool flagged = questFlags is { Count: > 0 };
        (InventoryItem? Left, InventoryItem? Changed, InventoryItem? Held)? applied;
        try
        {
            applied = Saves.Atomically(() =>
            {
                var moved = ItemMoves.UseInTransaction(items, stash, used, target, change, held, expected, freshTargetId);
                if (moved is null) return null;
                if (paidCraft is { } craft)
                {
                    if (!items.Items(craft.Row).Contains(craft.Cost)) throw new ItemMoves.CurrencyTargetChanged();
                    if (craft.InstanceKey is { } key)
                    {
                        var state = player.Instance.ContentState;
                        if (!state.TryAdd(key, "1")) throw new ItemMoves.CurrencyTargetChanged();
                        Saves.Db.OnRollback(() => state.TryRemove(key, out _));
                    }
                    payment = items.ConsumeOne(craft.Row, craft.Cost.Id) ?? throw new ItemMoves.CurrencyTargetChanged();
                }
                if (flagged) CharacterSaves.ChangeQuestFlags(CharacterName(player), questFlags!, true);
                unlocked = RecordCurrencyUse(player, currencyTypeHash);
                return moved;
            });
        }
        catch (ItemMoves.CurrencyTargetChanged) { applied = null; }
        if (applied is not var (left, changed, heldItem))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0071 {name} on item {target.Id}: refused (the currency or the target is gone, or something is held)");
            return null;
        }
        Task SendPlace(ItemMoves.Spot spot, List<uint> gone, List<InventoryItem> now, string what) =>
            SendItemPlace(player, items, stash, spot, gone, now, what);
        if (onSpent is not null) await onSpent();
        if (paidCraft is not null && payment is not null)
        {
            await SendPlace(new(null, paidCraft.Row, paidCraft.Cost.Id), [paidCraft.Cost.Id],
                payment.Left is { } rest ? [rest] : [], "additional crafting cost");
            await paidCraft.AfterCommit();
        }
        List<InventoryItem> usedNow = left is { } l ? [l] : [];
        string spent = $"{name} used" + (left is null ? ", stack gone" : $", {left.Item.StackSize} left");
        // Retail order for a held copy that comes with a change (a current retail client's Reflecting Mist capture): the
        // effect, the currency used, the inventory change, then the cursor in the next server frame. A frame of real time on
        // the frame's context, not an area timer: this runs in the connection's own message handling, and a pause stops the
        // area's timers while the handling must end for the resume (C→S 0x1d4) to be read (AreaFrames.Input).
        if (heldAfterUse) await SendCurrencyUsed(player, stash, used, target, changed, currencyTypeHash, name, revealFlash, useEffect, effectFirst: true);
        if (changed is null)
            await SendPlace(used, [used.Id], usedNow, spent);
        else if (used.Tab == target.Tab && (used.Tab is not null || used.Row == target.Row))
            await SendPlace(target, [used.Id, target.Id], [.. usedNow, changed], $"item {target.Id} changed, {spent}");
        else
        {
            await SendPlace(used, [used.Id], usedNow, spent);
            await SendPlace(target, [target.Id], [changed], $"item {target.Id} changed");
            if (target.Tab is null && ItemModStats.EquipmentRows.Contains(target.Row)) await SendEquipment(player, items);
        }
        if (heldItem is not null)
        {
            if (heldAfterUse) await Task.Delay(FrameMs);
            // A connection that closed or left the area meanwhile gets the saved cursor with its next inventory instead.
            if (!heldAfterUse || (!player.Closed && !player.LeavingArea))
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor), items.NextRevision(PlayerInventories.Cursor), [], [heldItem]),
                    $"0x00bf cursor: {name} made item {heldItem.Id}");
        }
        if (!heldAfterUse) await SendCurrencyUsed(player, stash, used, target, changed, currencyTypeHash, name, revealFlash, useEffect);
        if (unlocked) await SendUsedCurrencies(player);
        if (flagged) await SetQuestFlags(player, questFlags!);
        return (changed, heldItem);
    }

    // One 0xbf for a place a currency use changed: a stash tab (loaded again first when the panel shows it after a tab
    // switch unloaded it, SendTabChange) or a character inventory row.
    static async Task SendItemPlace(Player player, PlayerInventories items, AccountStash stash, ItemMoves.Spot spot,
        List<uint> gone, List<InventoryItem> now, string what)
    {
        if (spot.Tab is int t) await SendTabChange(player, stash, t, gone, now, $"0x00bf stash tab {t}: {what}");
        else await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(spot.Row), items.NextRevision(spot.Row), gone, now),
            $"0x00bf inventory {PlayerInventories.InventoryId(spot.Row)}: {what}");
    }

    // After a currency use's places: 0x263 the currency used and, when an item changed, 0x225 the currency's effect on it
    // (before 0x263 with effectFirst) and, for a reveal (revealFlash), 0x174 its slot flash.
    static async Task SendCurrencyUsed(Player player, AccountStash stash, ItemMoves.Spot used, ItemMoves.Spot target,
        InventoryItem? changed, uint currencyTypeHash, string name, bool revealFlash = false, bool useEffect = true, bool effectFirst = false)
    {
        uint srcInvId = used.Tab is int st ? stash.InventoryOf(st) : PlayerInventories.InventoryId(used.Row);
        uint targetInvId = target.Tab is int tt ? stash.InventoryOf(tt) : PlayerInventories.InventoryId(target.Row);
        Task SendEffect()
        {
            var shape = ShapeOf(changed!.Item);
            uint w = (uint)Math.Max(1, (int)(shape?.Width ?? 1));
            uint h = (uint)Math.Max(1, (int)(shape?.Height ?? 1));
            return Send(player, InstanceItems.CurrencyUseEffect(changed.X, changed.Y, changed.X + w, changed.Y + h,
                currencyTypeHash, targetInvId), $"0x0225 {name} effect on item {changed.Id}");
        }
        bool effect = changed is not null && useEffect;
        if (effect && effectFirst) await SendEffect();
        await Send(player, InstanceItems.ItemUsed(currencyTypeHash, srcInvId, used.Id), $"0x0263 {name} used");
        if (changed is null) return;
        if (effect && !effectFirst) await SendEffect();
        // S→C 0x0174 (0x1402dfad0 -> 0x1416d92e0) plays the ItemRevealFlash* slot shimmer; retail only triggers
        // it for reveal/upgrade moments (e.g. chancing a Unique), not on every ordinary currency craft.
        if (revealFlash)
            await Send(player, InstanceItems.ItemUseResult(targetInvId, changed.Id, 0),
                $"0x0174 item {changed.Id} slot flash");
    }

    // C→S 0x4a: the held item clicked on an item. A stack of the same type with room takes what fits (PlayerInventories.MergeOnto,
    // AccountStash.Merge); anything else (currency on an item …) is not handled yet.
    public static async Task HeldOntoItem(Player player, InstanceItems.ItemAction a, string hex)
    {
        if (await GameEvents.AnyInventoryItemAction(player, a)) return;
        var items = ItemsOf(player);
        if (OpenStashOrNull(player) is { } openStash && openStash.TabOf(a.InventoryId) is int tab)
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004a held item onto {a} in stash tab {tab}: refused (closed or dead): {hex}");
                return;
            }
            // On a stash tab: as 0x2a on the clicked item's cell (merge, one with Shift, or a swap).
            if (openStash.Inventory(tab).Items.FirstOrDefault(i => i.Id == a.ItemId) is not { } onto)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004a held item onto {a} in stash tab {tab}: no such item: {hex}");
                return;
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004a held item onto {a} in stash tab {tab}: {hex}");
            await PlaceInStash(player, tab, new InstanceItems.PlaceItem(a.InventoryId, onto.X, onto.Y, (byte)(OneOf(a) ? 1 : 0), a.B, 0, 0));
            return;
        }
        Item? held = items.Items(PlayerInventories.Cursor).FirstOrDefault()?.Item;
        string why = "unknown inventory";
        PlayerInventories.Placement? done = null;
        uint[] consumed = [];
        if (PlayerInventories.Row(a.InventoryId) is not byte row) why = "unknown inventory";
        else if (row == PlayerInventories.PassiveJewels)
        {
            using (ProjectileMutation(player, advance: false, phase: "passive jewel held placement"))
            {
                held = items.Items(PlayerInventories.Cursor).FirstOrDefault()?.Item;
                var targetItem = items.Items(row).FirstOrDefault(i => i.Id == a.ItemId);
                if (targetItem is null) why = "no such item";
                else if (LevelTooLow(player, row, held) is { } low) why = low;
                else if (held is not null && GameEvents.FirstInventoryRefusal(player, row, held, items.DisplacedByMerge(row, a.ItemId, ShapeOf, OneOf(a)), (byte)targetItem.X, (byte)targetItem.Y) is { } objection) why = objection;
                else if (PassiveJewelRefusal(player, targetItem.X, targetItem.Y, held) is { } refusal) why = refusal;
                else if (ClusterRemovalRefusal(player, targetItem) is { } clusterRefusal) why = clusterRefusal;
                else if (AllocationBypassRemovalRefusal(player, targetItem) is { } bypassRefusal) why = bypassRefusal;
                else
                {
                    var sourcesBefore = CaptureGemSourceRowsLocked(player);
                    done = items.MergeOnto(row, a.ItemId, ShapeOf, out why, OneOf(a));
                    if (done is not null)
                    {
                        CompletePassiveJewelMutationLocked(player, sourcesBefore);
                    }
                }
            }
        }
        else if (ItemModStats.EquipmentRows.Contains(row))
        {
            // An active equipment row (including Ring3): cursor validation, the write, replacement, qualification and
            // source retirement all happen in the same mutation, as 0x2a on such a row, so the first inventory output
            // cannot overtake an old actor removal and a source that ended here is reconciled.
            using (ProjectileMutation(player, advance: false, phase: "equipment held placement"))
            {
                using (new PlayerStatScope(player, fresh: true))
                {
                    held = items.Items(PlayerInventories.Cursor).FirstOrDefault()?.Item;
                    if (LevelTooLow(player, row, held) is { } low) why = low;
                    else if (held is not null && items.Items(row).FirstOrDefault(i => i.Id == a.ItemId) is { } mergeTarget
                        && GameEvents.FirstInventoryRefusal(player, row, held, items.DisplacedByMerge(row, a.ItemId, ShapeOf, OneOf(a)), (byte)mergeTarget.X, (byte)mergeTarget.Y) is { } objection) why = objection;
                    else if (held is not null && items.Items(row).FirstOrDefault(i => i.Id == a.ItemId) is null
                        && GameEvents.FirstInventoryRefusal(player, row, held, items.DisplacedByMerge(row, a.ItemId, ShapeOf, OneOf(a))) is { } fallbackObjection) why = fallbackObjection;
                    else
                    {
                        var sourcesBefore = PlayerSkillSourcesLocked(player);
                        done = items.MergeOnto(row, a.ItemId, ShapeOf, out why, OneOf(a));
                        if (done is not null)
                        {
                            RecomputePoolsAndSpeed(player);
                            ReconcileBeastCompanionsLocked(player);
                            ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                        }
                    }
                }
            }
        }
        else if (LevelTooLow(player, row, held) is { } low) why = low;
        else if (held is not null && items.Items(row).FirstOrDefault(i => i.Id == a.ItemId) is { } mergeTarget
            && GameEvents.FirstInventoryRefusal(player, row, held, items.DisplacedByMerge(row, a.ItemId, ShapeOf, OneOf(a)), (byte)mergeTarget.X, (byte)mergeTarget.Y) is { } objection) why = objection;
        else if (held is not null && items.Items(row).FirstOrDefault(i => i.Id == a.ItemId) is null
            && GameEvents.FirstInventoryRefusal(player, row, held, items.DisplacedByMerge(row, a.ItemId, ShapeOf, OneOf(a))) is { } fallbackObjection) why = fallbackObjection;
        else if (PlacingFragment(player, row, held))
            done = PlaceFragment(player, items, row, held, 0, 0, a.ItemId, OneOf(a), out why, out consumed);
        else done = items.MergeOnto(row, a.ItemId, ShapeOf, out why, OneOf(a),
            expandedAllowed: row == PlayerInventories.ExpandedInventory && ExpandedInventoryGranted(player), player: player);
        if (done is null && PlayerInventories.Row(a.InventoryId) is byte lr && LevelTooLow(player, lr, held) is { } tooLow) why = tooLow;
        if (done is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004a held item onto {a}: refused ({why}): {hex}");
            return;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004a held item onto {a}: {hex}");
        if (done.Merged || done.Rest is not null)
        {
            await SendMerged(player, items, done);
            await GameEvents.RunInventoryChanged(player, done.Row);
            return;
        }
        // Not a stack with room: swapped, as 0x2a on that cell.
        if (done.Row == PlayerInventories.Flask && done.FromRow != PlayerInventories.Flask)
            done = done with { Placed = EmptyIfEquippedInHostileArea(player, items, done.Placed) };
        var d = done.Displaced;
        uint[] removedIds = d is not null ? [d.Id] : done.DestroyedId is uint gone ? [gone] : [];
        uint target = PlayerInventories.InventoryId(done.Row);
        await SendPlacementDelta(player, items, done, target, removedIds, consumed);
        if (ItemModStats.EquipmentRows.Contains(done.Row)) await SendEquipment(player, items);
        if (done.Row == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        if (done.Row == PlayerInventories.PassiveJewels && !Passives.IsAtlasJewelSlot(done.Placed.X))
        {
            await SendPassiveJewelStats(player);
            await CheckRadiusJewelAchievement(player, done.Placed.Item);
        }
        await GameEvents.RunInventoryChanged(player, done.Row);
    }

    static async Task SendPlacementDelta(Player player, PlayerInventories items, PlayerInventories.Placement done,
        uint target, uint[] removedIds, uint[] consumed)
    {
        var d = done.Displaced;
        if (consumed.Length != 0) removedIds = [.. removedIds, .. consumed];
        var added = done.Placed;
        await Send(player, InstanceItems.InventoryChange(target, items.NextRevision(done.Row), removedIds, [added]),
            $"0x00bf inventory {target}: add item {added.Id} at ({added.X}, {added.Y})"
                + (removedIds.Length == 0 ? "" : $", remove {string.Join(", ", removedIds)}"));
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [done.Held.Id], d is null ? [] : [d]),
            $"0x00bf cursor: remove item {done.Held.Id}" + (d is null ? "" : $", hold item {d.Id}"));
    }

    // Shift held on a 0x4a: flag bit 2 (the sender's param 7; live 2026-10-19, Flags = 4 with Shift, 0 without).
    public static bool OneOf(InstanceItems.ItemAction a) => (a.Flags & 0x04) != 0;

    // A held stack went onto a stack of its type: that one grows in place (same id), the held one shrinks (same id) or is gone.
    public static async Task SendMerged(Player player, PlayerInventories items, PlayerInventories.Placement done)
    {
        uint target = PlayerInventories.InventoryId(done.Row);
        await Send(player, InstanceItems.InventoryChange(target, items.NextRevision(done.Row), done.Merged ? [done.Placed.Id] : [], [done.Placed]),
            $"0x00bf inventory {target}: " + (done.Merged ? $"stack {done.Placed.Id} now {done.Placed.Item.StackSize}" : $"add one as item {done.Placed.Id} at ({done.Placed.X}, {done.Placed.Y})")
            + (Items.ByHash(done.Placed.Item.TypeHash) is { } now && now.Hash != done.Held.Item.TypeHash ? $", became {now.Name}" : ""));
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [done.Held.Id], done.Rest is { } rest ? [rest] : []),
            $"0x00bf cursor: " + (done.Rest is { } r ? $"stack {r.Id} now {r.Item.StackSize}" : $"remove item {done.Held.Id} (merged)"));
    }

    // C→S 0x2a: put the held item into an inventory cell (PlayerInventories.Place). The target inventory gets one 0xbf (the
    // item it displaced removed, the held item added), the cursor another (the held item removed, the displaced one added).
    public static async Task PlaceItem(Player player, InstanceItems.PlaceItem place)
    {
        if (await GameEvents.AnyInventoryPlace(player, place)) return;
        if (OpenStashOrNull(player) is { } openStash && openStash.TabOf(place.InventoryId) is int tab) { await PlaceInStash(player, tab, place); return; }
        var items = ItemsOf(player);
        if (place.A != 0) Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002a place {place}: one of the held stack (Shift)");
        PlayerInventories.Placement? done = null;
        uint[] consumed = [];
        string why = "unknown inventory";
        Item? placement;
        if (PlayerInventories.Row(place.InventoryId) is not byte row) why = "unknown inventory";
        else if (ItemModStats.EquipmentRows.Contains(row))
        {
            // Cursor validation, the visible write, replacement, qualification and source retirement all happen in the
            // same mutation. The first inventory output cannot overtake a replacement create or old actor removal.
            using (ProjectileMutation(player, advance: false, phase: "equipment placement"))
            {
                using (new PlayerStatScope(player, fresh: true))
                {
                    placement = items.Items(PlayerInventories.Cursor).FirstOrDefault()?.Item;
                    if (LevelTooLow(player, row, placement) is { } low) why = low;
                    else if (placement is not null && GameEvents.FirstInventoryRefusal(player, row, placement, items.DisplacedByPlace(row, (int)place.X, (int)place.Y, ShapeOf, place.A != 0), (byte)place.X, (byte)place.Y) is { } objection) why = objection;
                    else
                    {
                        var sourcesBefore = PlayerSkillSourcesLocked(player);
                        done = items.Place(row, (int)place.X, (int)place.Y, ShapeOf, out why, one: place.A != 0);
                        if (done is not null)
                        {
                            RecomputePoolsAndSpeed(player);
                            ReconcileBeastCompanionsLocked(player);
                            ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                        }
                    }
                }
            }
        }
        else if (row == PlayerInventories.PassiveJewels)
        {
            using (ProjectileMutation(player, advance: false, phase: "passive jewel placement"))
            {
                placement = items.Items(PlayerInventories.Cursor).FirstOrDefault()?.Item;
                var leaving = items.Items(row).FirstOrDefault(i => i.X == place.X && i.Y == place.Y);
                if (LevelTooLow(player, row, placement) is { } low) why = low;
                else if (placement is not null && GameEvents.FirstInventoryRefusal(player, row, placement, items.DisplacedByPlace(row, (int)place.X, (int)place.Y, ShapeOf, place.A != 0), (byte)place.X, (byte)place.Y) is { } objection) why = objection;
                else if (leaving is not null && ClusterRemovalRefusal(player, leaving) is { } clusterRefusal)
                    why = clusterRefusal;
                else if (leaving is not null && AllocationBypassRemovalRefusal(player, leaving) is { } bypassRefusal)
                    why = bypassRefusal;
                else if (PassiveJewelRefusal(player, (int)place.X, (int)place.Y, placement) is { } refusal) why = refusal;
                else
                {
                    var sourcesBefore = CaptureGemSourceRowsLocked(player);
                    done = items.Place(row, (int)place.X, (int)place.Y, ShapeOf, out why, one: place.A != 0);
                    if (done is not null)
                    {
                        CompletePassiveJewelMutationLocked(player, sourcesBefore);
                    }
                }
            }
        }
        else
        {
            placement = items.Items(PlayerInventories.Cursor).FirstOrDefault()?.Item;
            if (LevelTooLow(player, row, placement) is { } low) why = low;
            else if (placement is not null && GameEvents.FirstInventoryRefusal(player, row, placement, items.DisplacedByPlace(row, (int)place.X, (int)place.Y, ShapeOf, place.A != 0), (byte)place.X, (byte)place.Y) is { } objection) why = objection;
            else if (PlacingFragment(player, row, placement))
                done = PlaceFragment(player, items, row, placement, (int)place.X, (int)place.Y, null, place.A != 0, out why, out consumed);
            else done = items.Place(row, (int)place.X, (int)place.Y, ShapeOf, out why, one: place.A != 0,
                expandedAllowed: row == PlayerInventories.ExpandedInventory && ExpandedInventoryGranted(player), player: player);
        }
        if (done is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002a place {place}: refused ({why})");
            return;
        }
        if (done.Row == PlayerInventories.Flask && done.FromRow != PlayerInventories.Flask)
            done = done with { Placed = EmptyIfEquippedInHostileArea(player, items, done.Placed) };
        var d = done.Displaced;
        uint[] removedIds = d is not null ? [d.Id] : done.DestroyedId is uint gone ? [gone] : [];
        uint target = PlayerInventories.InventoryId(done.Row);   // may differ from the clicked one (off hand → main hand)
        if (done.Merged || done.Rest is not null)
        {
            await SendMerged(player, items, done);
            await GameEvents.RunInventoryChanged(player, done.Row);
            return;
        }
        await SendPlacementDelta(player, items, done, target, removedIds, consumed);
        if (ItemModStats.EquipmentRows.Contains(done.Row)) await SendEquipment(player, items);
        if (done.Row == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        if (done.Row == PlayerInventories.PassiveJewels && !Passives.IsAtlasJewelSlot(done.Placed.X))
        {
            await SendPassiveJewelStats(player);
            await CheckRadiusJewelAchievement(player, done.Placed.Item);
        }
        await GameEvents.RunInventoryChanged(player, done.Row);
    }

    static int HistoricJewelsInSockets(Item? item, ItemCatalog catalog, int? skipSocket = null)
    {
        if (item is null) return 0;
        int count = 0;
        for (int i = 0; i < item.Sockets.Count; i++)
        {
            if (skipSocket == i) continue;
            if (item.Sockets[i] is { Colour: SocketColour.Abyss, Gem: { } jewel }
                && TimelessJewelCatalog.IsHistoric(jewel, catalog))
                count++;
        }
        return count;
    }

    static int ActiveHistoricJewelCount(Player player, int? skipPassiveCell = null, uint? skipEquipItemId = null,
        (uint ItemId, int Socket)? skipEquipSocket = null, bool skipActiveWeaponSet = false, bool atlas = false)
    {
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        int count = 0;
        foreach (var placed in items.Items(PlayerInventories.PassiveJewels))
            if (Passives.IsAtlasJewelSlot(placed.X) == atlas && skipPassiveCell != placed.X
                && TimelessJewelCatalog.IsHistoric(placed.Item, catalog))
                count++;
        if (atlas) return count;
        foreach (byte eqRow in ItemModStats.EquipmentRows)
        {
            if (skipActiveWeaponSet && eqRow is PlayerInventories.Weapon1 or PlayerInventories.Offhand1) continue;
            foreach (var worn in items.Items(eqRow))
            {
                if (skipEquipItemId == worn.Id) continue;
                int? skipSock = skipEquipSocket is { } s && s.ItemId == worn.Id ? s.Socket : null;
                count += HistoricJewelsInSockets(worn.Item, catalog, skipSock);
            }
        }
        return count;
    }

    static string? HistoricLimitRefusal(Player player, int existing, int added)
    {
        if (added <= 0) return null;
        int limit = ItemsFor(player).Limits.Get("timeless_jewel", SystemSettings.Default.TimelessJewelLimit);
        if (limit <= 0 || existing + added <= limit) return null;
        return limit == 1
            ? "only one Historic jewel can be socketed"
            : $"only {limit} Historic jewels can be socketed";
    }

    static string? HistoricSocketRefusal(Player player, Item jewel, uint hostItemId, int socket) =>
        TimelessJewelCatalog.IsHistoric(jewel, ItemsFor(player))
            ? HistoricLimitRefusal(player, ActiveHistoricJewelCount(player, skipEquipSocket: (hostItemId, socket)), 1)
            : null;

    public static string? HistoricEquipmentPlacementRefusal(InventoryPlacement placement)
    {
        if (!ItemModStats.EquipmentRows.Contains(placement.Row)) return null;
        int added = HistoricJewelsInSockets(placement.Item, ItemsFor(placement.Player));
        if (added <= 0) return null;
        return HistoricLimitRefusal(placement.Player,
            ActiveHistoricJewelCount(placement.Player, skipEquipItemId: placement.Replaced?.Id), added);
    }

    static string? WeaponSwapHistoricRefusal(Player player)
    {
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        int added = 0;
        foreach (var entry in items.Items(PlayerInventories.Weapon2)) added += HistoricJewelsInSockets(entry.Item, catalog);
        foreach (var entry in items.Items(PlayerInventories.Offhand2)) added += HistoricJewelsInSockets(entry.Item, catalog);
        if (added <= 0) return null;
        return HistoricLimitRefusal(player, ActiveHistoricJewelCount(player, skipActiveWeaponSet: true), added);
    }

    static void CompletePassiveJewelMutationLocked(Player player, IReadOnlyList<PlayerSkillSource> sourcesBefore)
    {
        using (new PlayerStatScope(player, fresh: true))
        {
            RecomputePoolsAndSpeed(player);
            ReconcileBeastCompanionsLocked(player);
        }
        ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
        using (new PlayerStatScope(player, fresh: true))
        {
            player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
            player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
        }
    }
}
