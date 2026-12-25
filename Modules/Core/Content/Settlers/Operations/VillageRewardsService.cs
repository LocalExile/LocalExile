using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>
/// Unified Kingsmarch reward stash for both Shipping (<c>sourceKind=0</c>, slots 0..2) and Mapping (<c>sourceKind=1</c>,
/// slots 0..2), backed by <c>village_reward_items</c> exclusively through <see cref="IOperationsHost"/>.
/// <para>
/// Verified from <c>Client/Game.exe</c> (<c>0x140514ae0..0x140514f50</c> &amp; <c>0x1403148b0..0x140314b80</c>):
/// <c>S→C 0x02c9</c> subtags <c>0x09</c> (Shipping) and <c>0x0a</c> (Mapping) send a list of Manager-1 (<see cref="NpcShops.Manager"/>)
/// inventory IDs registered via <c>S→C 0x00c0</c>. Every take/discard claims entries atomically under the session lock
/// BEFORE modifying player inventory so rapid duplicate clicks can never duplicate reward items.
/// </para>
/// </summary>
public sealed class VillageRewardsService(IOperationsHost host)
{
    public const byte SourceShipping = 0;
    public const byte SourceMapping = 1;

    // Distinct Manager-1 inventory ID ranges above NpcShops (0x400..) and QuestRewards (0x600).
    const uint ShippingRewardInvBase = 0x700;
    const uint MappingRewardInvBase = 0x740;
    const int MaxPagesPerSlot = 8;
    const byte PageWidth = 12;
    const byte PageHeight = 11;

    sealed class OpenRewardSession
    {
        public readonly Lock Gate = new();
        public required string Account { get; init; }
        public required string League { get; init; }
        public required byte SourceKind { get; init; }
        public required byte SlotIndex { get; init; }
        public required List<uint> PageInventoryIds { get; init; }
        public required HashSet<VillageStore.RewardItemRow> OpenedRows { get; init; }
        public Dictionary<uint, RewardEntry> ByItemId { get; } = [];
        public Dictionary<uint, uint> PageRevisions { get; } = [];
    }

    sealed record RewardEntry(VillageStore.RewardItemRow Row, uint PageInventoryId, InventoryItem InvItem);
    enum ClaimOutcome { Refused, Granted, Stale }
    sealed record AvailableClaims(List<RewardEntry> Entries, int Granted);

    static bool CanAct(Player player) => player.PlayerLife > 0 && !player.Closed && !player.LeavingArea;

    /// <summary>
    /// Commits the shipping side quest milestone and, when this was the last reward row, returns the ship to Idle.
    /// Both are durable before their own presentation. A disconnected or failing viewer must not leave a returned,
    /// empty ship busy: the state transition runs even when the flag notification's send throws, and a failed idle
    /// notification is retried by the normal ship-state sync rather than blocking later dispatch.
    /// </summary>
    async Task FinishShippingClaimAsync(Player player, OpenRewardSession session)
    {
        if (session.SourceKind != SourceShipping) return;
        try
        {
            await KaruiShoresIntro.OnShippingRewardsClaimedAsync(player);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            Console.WriteLine($"[gateway] {CharacterName(player)}: shipping reward milestone notification failed after persistence: {ex.Message}");
        }
        try
        {
            if (!HasAnyRewards(session.Account, session.League, SourceShipping, session.SlotIndex))
                await OperationsSubsystem.Shipping.OnRewardsEmptiedAsync(player, session.SlotIndex);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            Console.WriteLine($"[gateway] {CharacterName(player)}: shipping idle-state notification failed after persistence: {ex.Message}");
        }
    }

    readonly ConcurrentDictionary<Player, OpenRewardSession> _sessions = new();
    readonly Lock _rowIdGate = new();
    long _lastRowId;
    static readonly IEqualityComparer<VillageStore.RewardItemRow> RowIdentity =
        EqualityComparer<VillageStore.RewardItemRow>.Create((left, right) => left == right, row => row.Id.GetHashCode());

    // Open pages can outlive the last row in their slot. Never issue an ID those pages already observed.
    long ReserveRowIds(long existingMax, int count)
    {
        lock (_rowIdGate)
        {
            long previous = Math.Max(_lastRowId, existingMax);
            _lastRowId = checked(previous + count);
            return previous;
        }
    }

    public void ClearSession(Player player) => _sessions.TryRemove(player, out _);

    /// <summary>Appends newly generated reward items to <c>village_reward_items</c> via <see cref="IOperationsHost"/>.</summary>
    public int AddRewards(string account, string league, byte sourceKind, int sourceIndex, IReadOnlyList<Item> items, ModCatalog? mods)
    {
        if (items.Count == 0) return 0;
        return host.MutateSnapshot(account, league, snap =>
        {
            var existing = snap.RewardItems.ToList();
            long rowId = ReserveRowIds(existing.Count == 0 ? 0 : existing.Max(r => r.Id), items.Count);
            int added = 0;
            foreach (var item in items)
            {
                string json = OperationsData.SerializeItem(item, mods);
                existing.Add(new VillageStore.RewardItemRow(++rowId, sourceKind, sourceIndex, 0, 0, json));
                added++;
            }
            return (snap with { RewardItems = existing }, added);
        }, persistNow: true);
    }

    public bool HasAnyRewards(string account, string league, byte? sourceKind = null, int? sourceIndex = null)
    {
        var snap = host.ReadSnapshot(account, league);
        if (snap is null) return false;
        foreach (var r in snap.RewardItems)
        {
            if (sourceKind is byte sk && r.SourceKind != sk) continue;
            if (sourceIndex is int si && r.SourceIndex != si) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Notifies the client about updated reward availability (<c>0x02c9 0x08</c> + <c>0x001e check_reward_icon_visibility</c>).
    /// In 3.29, <c>ActiveRewardNotice</c> carries the 1-based ship slot (<c>1..3</c>) whose shipping reward stash is currently
    /// opened (locking other ships' REWARDS buttons until collected/discarded), or <c>0</c> when none is locked.
    /// </summary>
    public async Task SyncRewardVisibilityAsync(Player player, byte? activeNoticeValue = null)
    {
        byte notice = activeNoticeValue ?? 0;
        if (activeNoticeValue is null && _sessions.TryGetValue(player, out var open) && open.SourceKind == SourceShipping)
        {
            bool hasLeft;
            lock (open.Gate) hasLeft = open.ByItemId.Count > 0;
            if (hasLeft) notice = (byte)(open.SlotIndex + 1);
        }
        await Send(player, InstanceVillage.ActiveRewardNotice(notice), $"0x02c9 village ActiveRewardNotice({notice})");
        await Send(player, InstanceVillage.RulesetEvent(InstanceVillage.EventCheckRewardIconVisibility),
            "0x001e village check_reward_icon_visibility");
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x12</c>: OpenRewardInventory(sourceKind, slotIdx).</summary>
    public async Task<bool> HandleOpenRewardInventoryAsync(Player player, InstanceVillage.OpenRewardInventoryCommand cmd)
    {
        if (cmd.SourceKind is not (SourceShipping or SourceMapping)) return true;
        if (cmd.SlotIndex >= 3) return true;

        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);

        if (_sessions.TryRemove(player, out var prev))
        {
            foreach (uint oldInv in prev.PageInventoryIds)
                await Send(player, InstanceInventories.RemoveInventory(oldInv, NpcShops.Manager),
                    $"0x00c1 remove previous village reward inventory 0x{oldInv:x}");
        }

        var loaded = new List<(VillageStore.RewardItemRow Row, Item Item)>();
        var openedRows = new HashSet<VillageStore.RewardItemRow>(RowIdentity);
        if (host.ReadSnapshot(account, league) is { } snap)
        {
            foreach (var r in snap.RewardItems)
            {
                if (r.SourceKind != cmd.SourceKind || r.SourceIndex != cmd.SlotIndex) continue;
                openedRows.Add(r);
                if (OperationsData.DeserializeItem(r.ItemJson, catalog) is { } item)
                    loaded.Add((r, item));
            }
        }

        if (openedRows.Count > 0) ReserveRowIds(openedRows.Max(r => r.Id), 0);

        uint invBase = (cmd.SourceKind == SourceShipping ? ShippingRewardInvBase : MappingRewardInvBase)
            + (uint)(cmd.SlotIndex * MaxPagesPerSlot);

        var pages = LayoutIntoPages(loaded, catalog, invBase, out var entriesByItemId);
        if (pages.Count == 0)
            pages.Add((invBase, []));

        var session = new OpenRewardSession
        {
            Account = account,
            League = league,
            SourceKind = cmd.SourceKind,
            SlotIndex = cmd.SlotIndex,
            PageInventoryIds = [.. pages.Select(p => p.InvId)],
            OpenedRows = openedRows,
        };
        foreach (var kv in entriesByItemId) session.ByItemId[kv.Key] = kv.Value;
        foreach (var (invId, _) in pages) session.PageRevisions[invId] = 0;
        _sessions[player] = session;

        foreach (var (invId, pageItems) in pages)
        {
            await Send(player, InstanceInventories.AddInventory(invId, NpcShops.Tab, NpcShops.Manager, pageItems),
                $"0x00c0 village reward tab 0x{invId:x} ({pageItems.Count} items)");
            await Send(player, InstanceInventories.InventoryPermissions(invId, notWritable: true, skipScans: true, manager: NpcShops.Manager),
                $"0x00c2 village reward tab 0x{invId:x} read-only");
        }

        byte[] openPkt = cmd.SourceKind == SourceShipping
            ? InstanceVillage.ShippingRewardItems(cmd.SlotIndex, session.PageInventoryIds)
            : InstanceVillage.MappingRewardItems(cmd.SlotIndex, session.PageInventoryIds);
        await Send(player, openPkt, $"0x02c9 village {(cmd.SourceKind == SourceShipping ? "Shipping" : "Mapping")}RewardItems(slot={cmd.SlotIndex}, tabs={session.PageInventoryIds.Count})");
        if (cmd.SourceKind == SourceShipping && session.ByItemId.Count > 0)
            await Send(player, InstanceVillage.ActiveRewardNotice((byte)(cmd.SlotIndex + 1)),
                $"0x02c9 village ActiveRewardNotice({cmd.SlotIndex + 1})");
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x13</c>: TakeRewardCtrlClick.</summary>
    public async Task<bool> HandleTakeRewardCtrlClickAsync(Player player, InstanceVillage.TakeRewardCtrlClickCommand cmd)
    {
        if (!CanAct(player)) return true;
        if (!_sessions.TryGetValue(player, out var session)) return true;

        // PageIndex addresses the list sent in 09/0a, not a manager-1 inventory ID.
        if (!TryPopRewardEntry(player, session, cmd.PageIndex, cmd.ItemId, out var entry)) return true;

        var items = ItemsOf(player);
        var targetRows = ExpandedInventoryGranted(player)
            ? new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory }
            : new[] { PlayerInventories.MainInventory };

        IReadOnlyDictionary<byte, PlayerInventories.Stacking>? stacked = null;
        var entryLimits = PlayerInventories.ResolveStackLimits(entry.InvItem.Item, ShapeOf);
        var claim = ClaimOne(player, session, entry, () =>
        {
            var preview = items.StackAcross(targetRows, entry.InvItem.Item, ShapeOf, entryLimits, preview: true);
            if (preview.Values.Min(s => s.Left) > 0) return false;
            stacked = items.StackAcross(targetRows, entry.InvItem.Item, ShapeOf, entryLimits, preview: false);
            return true;
        });

        if (claim == ClaimOutcome.Stale)
        {
            await NotifyClaimedEntriesAsync(player, session, [entry]);
            return true;
        }
        if (claim != ClaimOutcome.Granted || stacked is null) return true;
        // Persist the milestone before presenting inventory or page changes: a lost send cannot lose flag 617.
        await FinishShippingClaimAsync(player, session);

        foreach (var (row, st) in stacked)
        {
            if (!st.Any) continue;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                items.NextRevision(row), st.RemovedIds, st.AddedItems),
                $"0x00bf village reward ctrl-take to row {row}");
        }

        await NotifyClaimedEntriesAsync(player, session, [entry]);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x14</c>: TakeRewardToSlot.</summary>
    public async Task<bool> HandleTakeRewardToSlotAsync(Player player, InstanceVillage.TakeRewardToSlotCommand cmd)
    {
        if (!CanAct(player)) return true;
        if (!_sessions.TryGetValue(player, out var session)) return true;

        if (!TryPopRewardEntry(player, session, cmd.U8Param, cmd.ItemId, out var entry)) return true;

        uint maskedInv = cmd.DstInventoryId & 0xc01fffffu;
        if (PlayerInventories.Row(maskedInv) is not byte row)
        {
            RestoreEntry(session, entry);
            return true;
        }

        var items = ItemsOf(player);
        bool expandedAllowed = ExpandedInventoryGranted(player);
        var rewardItem = entry.InvItem.Item;

        if (LevelTooLow(player, row, rewardItem) is { } low)
        {
            RestoreEntry(session, entry);
            if (player.Commands is { } cmds) await cmds.Reply(low);
            return true;
        }

        // Direct placement into passive jewel sockets or account-scoped Kingsmarch rows must go through their own handlers.
        if (row == PlayerInventories.PassiveJewels || VillageSharedInventories.IsSharedRow(row))
        {
            RestoreEntry(session, entry);
            return true;
        }

        bool allowDisplace = row is >= 1 and <= 11 or 14 or 15 or 102;
        bool checkPlacement = row != PlayerInventories.Cursor && GameEvents.InventoryPlacementRefusal.Any;
        var rewardLimits = PlayerInventories.ResolveStackLimits(rewardItem, ShapeOf);
        var preview = !checkPlacement
            ? null
            : items.PreviewPurchase(row, (int)cmd.X, (int)cmd.Y, rewardItem, ShapeOf, rewardLimits, expandedAllowed, allowDisplace);
        if (GameEvents.FirstInventoryRefusal(player, row, rewardItem, preview?.Displaced, (byte)cmd.X, (byte)cmd.Y) is not null)
        {
            RestoreEntry(session, entry);
            return true;
        }

        if (row == PlayerInventories.Cursor)
        {
            InventoryItem? added = null;
            var claim = ClaimOne(player, session, entry, () =>
            {
                if (items.Items(PlayerInventories.Cursor).Count > 0) return false;
                added = items.Add(PlayerInventories.Cursor, 0, 0, rewardItem);
                return true;
            });
            if (claim == ClaimOutcome.Stale)
            {
                await NotifyClaimedEntriesAsync(player, session, [entry]);
                return true;
            }
            if (claim != ClaimOutcome.Granted) return true;
            await FinishShippingClaimAsync(player, session);
            if (added is not null)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                    items.NextRevision(PlayerInventories.Cursor), [], [added]), "0x00bf village reward to cursor");
            await NotifyClaimedEntriesAsync(player, session, [entry]);
            return true;
        }

        PlayerInventories.Placement? placement = null;
        ClaimOutcome placementClaim;
        if (ItemModStats.EquipmentRows.Contains(row))
        {
            using (ProjectileMutation(player, advance: false, phase: "village reward equipment"))
            using (new PlayerStatScope(player, fresh: true))
            {
                var sourcesBefore = CaptureGemSourceRowsLocked(player);
                placementClaim = ClaimOne(player, session, entry, () =>
                {
                    if (checkPlacement && preview is null) return false;
                    placement = items.PlaceIncoming(row, (int)cmd.X, (int)cmd.Y, rewardItem, ShapeOf, out _, rewardLimits, expandedAllowed, allowDisplace);
                    return placement is not null;
                });
                if (placement is not null)
                {
                    RecomputePoolsAndSpeed(player);
                    ReconcileBeastCompanionsLocked(player);
                    ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                }
            }
        }
        else
        {
            placementClaim = ClaimOne(player, session, entry, () =>
            {
                if (checkPlacement && preview is null) return false;
                placement = items.PlaceIncoming(row, (int)cmd.X, (int)cmd.Y, rewardItem, ShapeOf, out _, rewardLimits, expandedAllowed, allowDisplace);
                return placement is not null;
            });
        }
        if (placementClaim == ClaimOutcome.Stale)
        {
            await NotifyClaimedEntriesAsync(player, session, [entry]);
            return true;
        }
        if (placementClaim != ClaimOutcome.Granted || placement is null) return true;
        await FinishShippingClaimAsync(player, session);

        uint[] removedIds = placement.Merged ? [placement.Placed.Id]
            : placement.Displaced is { } old ? [old.Id] : [];
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(placement.Row),
            items.NextRevision(placement.Row), removedIds, [placement.Placed]),
            $"0x00bf village reward to row {placement.Row} ({placement.Placed.X},{placement.Placed.Y})");

        if (placement.Displaced is { } displaced)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [displaced]), "0x00bf village reward displaced to cursor");
        else if (placement.Rest is { } rest)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [rest]), "0x00bf village reward overflow to cursor");

        if (ItemModStats.EquipmentRows.Contains(placement.Row)) await SendEquipment(player, items);
        if (placement.Row == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        await GameEvents.RunInventoryChanged(player, placement.Row);

        await NotifyClaimedEntriesAsync(player, session, [entry]);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x15</c>: TakeRewardAndSocket.</summary>
    public async Task<bool> HandleTakeRewardAndSocketAsync(Player player, InstanceVillage.TakeRewardAndSocketCommand cmd)
    {
        if (!CanAct(player)) return true;
        if (!_sessions.TryGetValue(player, out var session)) return true;

        if (!TryPopRewardEntry(player, session, cmd.Tab, cmd.OfferItemId, out var entry)) return true;

        uint maskedInv = cmd.DstInventoryId & 0xc01fffffu;
        if (PlayerInventories.Row(maskedInv) is not byte targetRow)
        {
            RestoreEntry(session, entry);
            return true;
        }

        var items = ItemsOf(player);
        var rewardItem = entry.InvItem.Item;
        var host = items.Items(targetRow).FirstOrDefault(i => i.Id == cmd.TargetItemId);
        // The client checks a gem's requirements only for a worn host (0x141d6a850); a backpack or weapon-set-II target
        // takes any gem.
        if (Worn(new ItemMoves.Spot(null, targetRow, cmd.TargetItemId))
            && GemRequirementsUnmetAt(player, rewardItem, null, targetItemId: cmd.TargetItemId,
                targetSocket: GemTargetSocket(host, cmd.SocketIndex)) is not null)
        {
            RestoreEntry(session, entry);
            return true;
        }

        (InventoryItem Host, InventoryItem? Displaced)? result = null;
        var claim = ClaimOne(player, session, entry, () =>
        {
            result = items.SocketItem(targetRow, cmd.TargetItemId, (int)cmd.SocketIndex, rewardItem, ShapeOf, items.NewItemId, out _);
            return result is not null;
        });
        if (claim == ClaimOutcome.Stale)
        {
            await NotifyClaimedEntriesAsync(player, session, [entry]);
            return true;
        }
        if (claim != ClaimOutcome.Granted || result is not var (updatedHost, displacedGem)) return true;
        await FinishShippingClaimAsync(player, session);

        if (displacedGem is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [displacedGem]),
                $"0x00bf village reward socket displaced gem {displacedGem.Id}");

        await Send(player, InstanceItems.InventoryChange(maskedInv, items.NextRevision(targetRow),
            [updatedHost.Id], [updatedHost]),
            $"0x00bf village reward socketed into item {updatedHost.Id}");

        if (ItemModStats.EquipmentRows.Contains(targetRow)) await SendEquipment(player, items);
        await GameEvents.RunInventoryChanged(player, targetRow);
        await NotifyClaimedEntriesAsync(player, session, [entry]);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x16</c>: TakeAllRewards (optional <c>baseItemTypeHash32</c> filter, 0 = all).</summary>
    public async Task<bool> HandleTakeAllRewardsAsync(Player player, InstanceVillage.TakeAllRewardsCommand cmd)
    {
        if (!CanAct(player)) return true;
        if (!_sessions.TryGetValue(player, out var session)) return true;

        // Atomically claim all matching entries under session.Gate before touching player inventory.
        List<RewardEntry> candidates;
        lock (session.Gate)
        {
            if (!IsCurrentSessionLocked(player, session)) return true;
            candidates = session.ByItemId.Values
                .Where(e => cmd.BaseItemTypeHash32 == 0 || e.InvItem.Item.TypeHash == cmd.BaseItemTypeHash32)
                .OrderBy(e => e.PageInventoryId).ThenBy(e => e.InvItem.Y).ThenBy(e => e.InvItem.X)
                .ToList();
            foreach (var c in candidates) session.ByItemId.Remove(c.InvItem.Id);
        }
        if (candidates.Count == 0) return true;

        var items = ItemsOf(player);
        var targetRows = ExpandedInventoryGranted(player)
            ? new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory }
            : new[] { PlayerInventories.MainInventory };

        int taken = 0;
        var removedByRow = new Dictionary<byte, List<uint>>();
        var addedByRow = new Dictionary<byte, List<InventoryItem>>();
        // Track pre-existing item IDs per row so newly created stacks merged within this batch are never sent in removedIds.
        var preExistingByRow = targetRows.ToDictionary(r => r, r => items.Items(r).Select(i => i.Id).ToHashSet());
        var candidateLimits = candidates.ToDictionary(c => c.InvItem.Id, c => PlayerInventories.ResolveStackLimits(c.InvItem.Item, ShapeOf));

        var claimed = ClaimAvailable(player, session, candidates, entry =>
        {
            var entryLimits = candidateLimits[entry.InvItem.Id];
            var preview = items.StackAcross(targetRows, entry.InvItem.Item, ShapeOf, entryLimits, preview: true);
            if (preview.Values.Min(s => s.Left) > 0) return false;

            var stacked = items.StackAcross(targetRows, entry.InvItem.Item, ShapeOf, entryLimits, preview: false);
            foreach (var (row, st) in stacked)
            {
                if (!st.Any) continue;
                (removedByRow.TryGetValue(row, out var rl) ? rl : removedByRow[row] = []).AddRange(st.RemovedIds);
                (addedByRow.TryGetValue(row, out var al) ? al : addedByRow[row] = []).AddRange(st.AddedItems);
            }
            taken++;
            return true;
        });

        if (claimed.Granted > 0)
            await FinishShippingClaimAsync(player, session);
        foreach (var (row, added) in addedByRow)
        {
            var latestAdded = new Dictionary<uint, InventoryItem>();
            foreach (var it in added) latestAdded[it.Id] = it;
            var preExisting = preExistingByRow[row];
            var distinctRemoved = removedByRow.TryGetValue(row, out var rl)
                ? rl.Where(id => preExisting.Contains(id)).Distinct().ToArray()
                : [];
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                items.NextRevision(row), distinctRemoved, [.. latestAdded.Values]),
                $"0x00bf village take-all rewards ({taken} items) -> row {row}");
        }

        if (claimed.Entries.Count > 0) await NotifyClaimedEntriesAsync(player, session, claimed.Entries);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x17</c>: DiscardAllRewards (clears all rows for this slot, including overflow/unparseable rows).</summary>
    public async Task<bool> HandleDiscardAllRewardsAsync(Player player)
    {
        if (!CanAct(player)) return true;
        if (!_sessions.TryGetValue(player, out var session)) return true;
        List<RewardEntry> all;
        lock (session.Gate)
        {
            if (!IsCurrentSessionLocked(player, session)) return true;
            all = session.ByItemId.Values.ToList();
            session.ByItemId.Clear();
        }
        try
        {
            host.MutateRewardItems(session.Account, session.League, rows =>
            {
                var remaining = rows.Where(r => !session.OpenedRows.Contains(r)).ToList();
                return remaining.Count == rows.Count ? null : remaining;
            });
        }
        catch
        {
            RestoreEntries(session, all);
            throw;
        }
        await NotifyClaimedEntriesAsync(player, session, all);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x1b</c>: HarbourNpcNotifAck.</summary>
    public async Task<bool> HandleHarbourNotifAckAsync(Player player, InstanceVillage.HarbourNpcNotifAckCommand cmd)
    {
        await SyncRewardVisibilityAsync(player, activeNoticeValue: null);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x1c</c>: MappingNpcNotifAck.</summary>
    public async Task<bool> HandleMappingNotifAckAsync(Player player, InstanceVillage.MappingNpcNotifAckCommand cmd)
    {
        await SyncRewardVisibilityAsync(player, activeNoticeValue: null);
        return true;
    }

    bool IsCurrentSessionLocked(Player player, OpenRewardSession session) =>
        _sessions.TryGetValue(player, out var current) && current == session
        && VillageStore.ScopeOf(player) == (session.Account, session.League);

    bool TryPopRewardEntry(Player player, OpenRewardSession session, uint pageIndex, uint itemId, out RewardEntry entry)
    {
        lock (session.Gate)
        {
            if (pageIndex >= session.PageInventoryIds.Count
                || !session.ByItemId.TryGetValue(itemId, out var found)
                || found.PageInventoryId != session.PageInventoryIds[(int)pageIndex]
                || !IsCurrentSessionLocked(player, session))
            {
                entry = default!;
                return false;
            }
            session.ByItemId.Remove(itemId);
            entry = found;
            return true;
        }
    }

    static void RestoreEntry(OpenRewardSession session, RewardEntry entry)
    {
        lock (session.Gate) session.ByItemId[entry.InvItem.Id] = entry;
    }

    static void RestoreEntries(OpenRewardSession session, IReadOnlyList<RewardEntry> entries)
    {
        lock (session.Gate)
        {
            foreach (var e in entries)
                session.ByItemId[e.InvItem.Id] = e;
        }
    }

    ClaimOutcome ClaimOne(Player player, OpenRewardSession session, RewardEntry entry, Func<bool> tryPlace)
    {
        var outcome = ClaimOutcome.Refused;
        try
        {
            host.MutateRewardItems(session.Account, session.League, rows =>
            {
                int index = 0;
                while (index < rows.Count && rows[index] != entry.Row) index++;
                if (index == rows.Count)
                {
                    outcome = ClaimOutcome.Stale;
                    return null; // Another session already removed it. Drop it from this page without crediting a grant.
                }
                if (!tryPlace())
                {
                    outcome = ClaimOutcome.Refused;
                    return null;
                }
                Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
                var remaining = rows.ToList();
                remaining.RemoveAt(index);
                outcome = ClaimOutcome.Granted;
                return remaining;
            });
        }
        catch
        {
            RestoreEntry(session, entry);
            throw;
        }
        if (outcome == ClaimOutcome.Refused) RestoreEntry(session, entry);
        return outcome;
    }

    AvailableClaims ClaimAvailable(Player player, OpenRewardSession session,
        IReadOnlyList<RewardEntry> candidates, Func<RewardEntry, bool> tryPlace)
    {
        var removed = new List<RewardEntry>(candidates.Count);
        var left = new List<RewardEntry>();
        int granted = 0;
        try
        {
            host.MutateRewardItems(session.Account, session.League, rows =>
            {
                var remaining = new HashSet<VillageStore.RewardItemRow>(rows, RowIdentity);
                foreach (var entry in candidates)
                {
                    if (remaining.Contains(entry.Row))
                    {
                        if (!tryPlace(entry))
                        {
                            left.Add(entry);
                            continue;
                        }
                        remaining.Remove(entry.Row);
                        granted++;
                    }
                    // The item was granted here or previously taken by another session. Remove it from this client's page.
                    removed.Add(entry);
                }
                if (remaining.Count == rows.Count) return null;
                // An active character keeps inventory writes in memory until leaving the area.
                Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
                return rows.Where(remaining.Contains).ToList();
            });
        }
        catch
        {
            RestoreEntries(session, candidates);
            throw;
        }
        if (left.Count > 0) RestoreEntries(session, left);
        return new AvailableClaims(removed, granted);
    }

    async Task NotifyClaimedEntriesAsync(Player player, OpenRewardSession session, IReadOnlyList<RewardEntry> entries)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        var byPage = new Dictionary<uint, List<uint>>();
        foreach (var e in entries)
            (byPage.TryGetValue(e.PageInventoryId, out var list) ? list : byPage[e.PageInventoryId] = []).Add(e.InvItem.Id);

        foreach (var (invId, removedIds) in byPage)
        {
            uint rev;
            lock (session.Gate)
            {
                rev = session.PageRevisions.GetValueOrDefault(invId) + 1;
                session.PageRevisions[invId] = rev;
            }
            await Send(player, InstanceItems.InventoryChange(invId, rev, removedIds, [], NpcShops.Manager),
                $"0x00bf village reward tab 0x{invId:x} removed {removedIds.Count} item(s)");
        }

        bool slotEmpty = !HasAnyRewards(account, league, session.SourceKind, session.SlotIndex);
        if (slotEmpty)
        {
            if (session.SourceKind == SourceShipping)
                await OperationsSubsystem.Shipping.OnRewardsEmptiedAsync(player, session.SlotIndex);
            else if (session.SourceKind == SourceMapping)
                await OperationsSubsystem.Mapping.OnRewardsEmptiedAsync(player, session.SlotIndex);
            await SyncRewardVisibilityAsync(player, activeNoticeValue: 0);
        }
    }

    static List<(uint InvId, List<InventoryItem> Items)> LayoutIntoPages(
        List<(VillageStore.RewardItemRow Row, Item Item)> rewards,
        ItemCatalog catalog,
        uint invBase,
        out Dictionary<uint, RewardEntry> entriesByItemId)
    {
        entriesByItemId = [];
        var pages = new List<(uint InvId, List<InventoryItem> Items)>();
        var grids = new List<bool[,]>();
        uint nextItemId = 1;

        foreach (var (row, item) in rewards)
        {
            var baseType = catalog.ByHash(item.TypeHash);
            byte w = Math.Clamp(baseType?.Width ?? 1, (byte)1, PageWidth);
            byte h = Math.Clamp(baseType?.Height ?? 1, (byte)1, PageHeight);

            bool placed = false;
            for (int p = 0; p < pages.Count; p++)
            {
                if (TryFindCell(grids[p], w, h, out byte x, out byte y))
                {
                    MarkCells(grids[p], x, y, w, h);
                    var invItem = new InventoryItem(nextItemId++, x, y, item);
                    pages[p].Items.Add(invItem);
                    entriesByItemId[invItem.Id] = new RewardEntry(row, pages[p].InvId, invItem);
                    placed = true;
                    break;
                }
            }
            if (!placed && pages.Count < MaxPagesPerSlot)
            {
                uint invId = invBase + (uint)pages.Count;
                var grid = new bool[PageWidth, PageHeight];
                if (TryFindCell(grid, w, h, out byte x, out byte y))
                {
                    MarkCells(grid, x, y, w, h);
                    var invItem = new InventoryItem(nextItemId++, x, y, item);
                    pages.Add((invId, [invItem]));
                    grids.Add(grid);
                    entriesByItemId[invItem.Id] = new RewardEntry(row, invId, invItem);
                }
            }
        }
        return pages;
    }

    static bool TryFindCell(bool[,] grid, byte w, byte h, out byte fx, out byte fy)
    {
        for (int y = 0; y + h <= PageHeight; y++)
            for (int x = 0; x + w <= PageWidth; x++)
            {
                bool free = true;
                for (int dy = 0; dy < h && free; dy++)
                    for (int dx = 0; dx < w && free; dx++)
                        if (grid[x + dx, y + dy]) free = false;
                if (free)
                {
                    fx = (byte)x;
                    fy = (byte)y;
                    return true;
                }
            }
        fx = 0;
        fy = 0;
        return false;
    }

    static void MarkCells(bool[,] grid, byte x, byte y, byte w, byte h)
    {
        for (int dy = 0; dy < h; dy++)
            for (int dx = 0; dx < w; dx++)
                grid[x + dx, y + dy] = true;
    }
}
