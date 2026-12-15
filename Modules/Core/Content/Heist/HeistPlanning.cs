using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>
/// Handles Rogue Harbour planning screens, C→S <c>0x279</c> (sign contract), <c>0x27d</c> (reveal blueprint),
/// <c>0x27e</c> (confirm blueprint plans), <c>0x27f</c> (assign crew), and Heist inventory placement guards.
/// </summary>
public static class HeistPlanning
{
    public const byte MissionUi = 0x34;
    public const byte BlueprintUi = 0x35;
    public const byte NpcInventoryUi = 0x36;
    const string ContractWindow = "heist-contract", BlueprintWindow = "heist-blueprint";

    internal static Task Open(Player p, byte ui, uint first, uint second, string log)
    {
        string window = ui switch
        {
            MissionUi => ContractWindow,
            BlueprintUi => BlueprintWindow,
            _ => "heist-equipment",
        };
        var here = p.Walk.Position(AreaTime(p));
        p.BenchOpen = false;
        p.ModuleWindow = window;
        p.ModuleWindowAnchor = (window, here.X, here.Y);
        return PlayerOf(p).Send(InstanceWaypoints.OpenUi(ui, first, second), log);
    }

    static bool IsPlanningSlot(byte row) => row is HeistTables.ContractMissionRow or HeistTables.BlueprintMissionRow;

    static bool SlotWindowOpen(Player p, byte row) =>
        Current(p) && p.PlayerLife > 0 && p.PendingTransfer is null && HeistTables.IsRogueHarbour(p.Layout.Id)
        && p.ModuleWindow == (row == HeistTables.ContractMissionRow ? ContractWindow : BlueprintWindow)
        && p.ModuleWindowAnchor is { } anchor && anchor.Owner == p.ModuleWindow
        && Dist(p.Walk.Position(AreaTime(p)), (anchor.X, anchor.Y)) <= InteractionCloseRange(0);

    /// <summary>Guards manual <c>0x0028</c> picks from Contract (44) and Blueprint (55) planning slots when the screen is closed or out of range.</summary>
    internal static bool RefusedSlotPick(Player p, InstanceItems.PickUpItem pick) =>
        PlayerInventories.Row(pick.InventoryId) is byte row && IsPlanningSlot(row) && !SlotWindowOpen(p, row);

    /// <summary>Guards manual <c>0x002a</c> placements into Contract (44) and Blueprint (55) planning slots when the screen is closed or out of range.</summary>
    internal static bool RefusedSlotPlace(Player p, InstanceItems.PlaceItem place) =>
        PlayerInventories.Row(place.InventoryId) is byte row && IsPlanningSlot(row) && !SlotWindowOpen(p, row);

    /// <summary>Guards <c>0x004a</c> item actions/swaps on Contract (44) and Blueprint (55) planning slots when the screen is closed or out of range.</summary>
    internal static bool RefusedSlotItemAction(Player p, InstanceItems.ItemAction action) =>
        PlayerInventories.Row(action.InventoryId) is byte row && IsPlanningSlot(row) && !SlotWindowOpen(p, row);

    internal static async Task<bool> QuickMove(Player p, byte[] packet)
    {
        if (!InstanceHeist.TryReadPlanningMove(packet, out ushort id, out var move)) return true;
        bool contract = id == InstanceHeist.ContractMoveId;
        byte slot = contract ? HeistTables.ContractMissionRow : HeistTables.BlueprintMissionRow;
        byte bag = move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory;
        byte from = move.Into ? bag : slot, to = move.Into ? slot : bag;
        var items = ItemsOf(p);
        InventoryItem? placed = null;
        Saves.Atomically(() =>
        {
            if (!Current(p) || p.PlayerLife == 0 || p.PendingTransfer is not null || !HeistTables.IsRogueHarbour(p.Layout.Id)
                || p.ModuleWindow != (contract ? ContractWindow : BlueprintWindow)
                || p.ModuleWindowAnchor is not { } anchor || anchor.Owner != p.ModuleWindow
                || Dist(p.Walk.Position(AreaTime(p)), (anchor.X, anchor.Y)) > InteractionCloseRange(0)
                || GameEvents.HoldsItems(p, from) || items.Items(PlayerInventories.Cursor).Count != 0 || items.IsOffered(move.ItemId)
                || move.FromExpanded && !ExpandedInventoryGranted(p)
                || items.Items(from).FirstOrDefault(i => i.Id == move.ItemId) is not { } source
                || source.Item.Stolen || source.Item.Reservation is not null || ShapeOf(source.Item) is not { } shape
                || move.Into && Refusal(p, slot, source.Item) is not null)
                return;

            // No swap or partial transfer. Reserve a real destination before removing the original id.
            if (move.Into && items.Items(slot).Count != 0) return;
            var cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
            if (cell is null && !move.Into && !move.FromExpanded && ExpandedInventoryGranted(p))
            {
                to = PlayerInventories.ExpandedInventory;
                cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
            }
            if (cell is not { } dest || GameEvents.FirstInventoryRefusal(p, to, source.Item, null, dest.X, dest.Y) is not null
                || items.Remove(from, source.Id) is not { } removed) return;
            placed = items.Put(to, removed with { X = dest.X, Y = dest.Y });
        });
        if (placed is null) return true;
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from),
            [placed.Id], []), $"Heist remove {placed.Id} from row {from}");
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to),
            [], [placed]), $"Heist place {placed.Id} in row {to}");
        await GameEvents.RunInventoryChanged(p, from);
        await GameEvents.RunInventoryChanged(p, to);
        await HeistProgress.SendState(p, reason: "planning slot changed");
        return true;
    }

    static readonly HashSet<string> HeistEquipmentClasses = new(StringComparer.Ordinal)
    {
        "HeistEquipmentWeapon", "HeistEquipmentTool", "HeistEquipmentUtility", "HeistEquipmentReward",
    };

    /// <summary>The column of each gear kind in a rogue's 7 × 2 equipment row (rows 45..53): the slot cells the row's
    /// panel shows and the Ctrl + click quick-move (<c>ItemMoves.MoveHeistNpcEquipment</c>) places into.</summary>
    static readonly Dictionary<string, byte> EquipmentColumns = new(StringComparer.Ordinal)
    {
        ["HeistEquipmentTool"] = 0, ["HeistEquipmentWeapon"] = 2, ["HeistEquipmentUtility"] = 4, ["HeistEquipmentReward"] = 6,
    };

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    // ClientStrings rows (0-based) of the planning table's item errors (5387..5393 ItemErrorNotBlueprint..
    // ItemErrorHeistNPCTooLowLevel). Estimated: no retail capture of a refused reveal or Begin Heist; the rows are sent
    // as their own S→C 0x18 line, since the only BackendErrors row known to carry an item error in slot 9
    // (FailedToApplyCurrency, "Failed to apply item: {0}") names applying an item, which these actions are not.
    const ushort ItemErrorInvalidTeam = 5389, ItemErrorCantAffordReveal = 5391, ItemErrorCantAffordMission = 5392,
        ItemErrorHeistNPCTooLowLevel = 5393;

    static Task SendItemError(Player player, ushort row, string label) =>
        PlayerOf(player).Send(InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.ClientString, row),
            $"0x0018 Heist planning refused: {label}");

    /// <summary>Inventory placement guards for rows 44 (Contract), 45..53 (Rogue Ally Equipment), 54 (Trinket), 55 (Blueprint), and 56 (Heist Locker).</summary>
    public static string? Refusal(Player player, byte row, Item item)
    {
        var baseType = ItemsFor(player).ByHash(item.TypeHash);
        if (row == HeistTables.TrinketRow)
            return !HeistTrinket.Unlocked(player) ? "Touch The Catch in a Grand Heist to unlock this slot."
                : baseType?.Class != "Trinket" ? "Only a Thief's Trinket can be equipped here." : null;
        if (row == HeistTables.ContractMissionRow)
            return baseType is not null && (baseType.Class == "HeistContract" || HeistQuest.IsContract(baseType))
                && HeistContractPlan.CanSign(item, baseType.Row)
                ? null : "Place an unsigned Heist Contract here.";
        if (row == HeistTables.BlueprintMissionRow)
            return baseType?.Class == "HeistBlueprint" && item.HeistBlueprint is { } bp
                && HeistBlueprintPlan.Biome(bp, baseType.Row) is not null ? null : "Only a valid Heist Blueprint can be placed here.";
        if (row == HeistTables.HeistLockerRow)
            return HeistLocker.RegionOf(item.TypeHash) is null
                ? "Only Heist Contracts, Blueprints, and Rogue's Markers can be placed in the Heist Locker."
                : null;
        if (row is >= HeistTables.FirstNpcEquipmentRow and <= HeistTables.LastNpcEquipmentRow)
        {
            if (baseType is null || !HeistEquipmentClasses.Contains(baseType.Class))
                return "Only Rogue Equipment can be equipped on a Heist ally.";
            byte rogueRow = (byte)(row - HeistTables.FirstNpcEquipmentRow);
            if (!HeistProgress.Available(player, rogueRow)) return "You have not met this rogue yet.";
            if (HeistTables.EquipmentByBaseRow.TryGetValue(baseType.Row, out var req) && req.RequiredLevel > 0)
            {
                // ItemDisplayHeistAnyJob: a cloak or brooch still requires a qualifying job.
                var progress = HeistProgress.Load(player);
                bool Qualified(byte job) => HeistProgress.EffectiveJobLevel(player, progress, rogueRow, job) >= req.RequiredLevel;
                bool meetsLevel = req.RequiredJob is int job
                    ? Qualified((byte)job) : HeistTables.Rogues[rogueRow].Jobs.Any(Qualified);
                if (!meetsLevel) return $"Requires job level {req.RequiredLevel} for this rogue.";
            }
            return null;
        }
        return null;
    }

    /// <summary><c>GameEvents.InventoryPlacementRefusal</c> for rows 45..53: each kind of Rogue Equipment goes only into its
    /// own slot, so a placement at another cell (a brooch on the tool slot, or an item across two slots) is refused.
    /// <see cref="Refusal"/> has already checked the class and the rogue's job level.</summary>
    public static string? PlacementRefusal(InventoryPlacement place)
    {
        if (place.Row is < HeistTables.FirstNpcEquipmentRow or > HeistTables.LastNpcEquipmentRow) return null;
        var baseType = ItemsFor(place.Player).ByHash(place.Item.TypeHash);
        if (baseType is null || !EquipmentColumns.TryGetValue(baseType.Class, out byte column)) return null;
        return place.X == column && place.Y == 0 ? null : "That item does not go in this slot.";
    }

    /// <summary>Before the Blueprint screen opens: a wingless Blueprint already in its slot (placed before the slot
    /// refused one) goes back to the inventory, as the screen asserts "Heist: No wings" on it. False when it cannot
    /// move (no free cell): the screen must then stay closed.</summary>
    public static async Task<bool> ClearWinglessBlueprint(Player player)
    {
        var items = ItemsOf(player);
        const byte slot = HeistTables.BlueprintMissionRow;
        byte to = PlayerInventories.MainInventory;
        uint removedId = 0;
        InventoryItem? placed = null;
        bool blocked = false;
        Saves.Atomically(() =>
        {
            var it = items.Items(slot).FirstOrDefault(i => i.Item.HeistBlueprint is not { Wings.Count: > 0 });
            if (it is null) return;
            var shape = ShapeOf(it.Item) ?? new(1, 1, "");
            var free = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
            if (free is null && ExpandedInventoryGranted(player))
            {
                to = PlayerInventories.ExpandedInventory;
                free = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
            }
            if (free is not { } cell || items.Remove(slot, it.Id) is not { } taken) { blocked = true; return; }
            removedId = taken.Id;
            placed = items.Put(to, taken with { X = cell.X, Y = cell.Y });
        });
        if (blocked)
        {
            await PlayerOf(player).Tell("The Blueprint in the planning slot has no wings to plan. Free inventory space to take it back.");
            return false;
        }
        if (placed is null) return true;
        var modPlayer = PlayerOf(player);
        await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(slot), items.NextRevision(slot),
            [removedId], []), $"0x00bf inventory {PlayerInventories.InventoryId(slot)}: remove wingless blueprint {removedId}");
        await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: add item {placed.Id} at ({placed.X}, {placed.Y})");
        await modPlayer.Tell("This Blueprint has no wings to plan, so it was returned to your inventory.");
        return true;
    }

    // ---- C→S 0x00fa: Ctrl + click with Adiyah's contract screen open ------------------------------------------------

    // ---- C→S 0x027d: Reveal Blueprint Details ------------------------------------------------------------------------

    public static async Task<bool> HandleRevealBlueprint(IModuleContext module, Player player, byte[] packet)
    {
        if (!Current(player) || player.PlayerLife == 0 || !HeistTables.IsRogueHarbour(player.Layout.Id)) return false;
        if (!InstanceHeist.TryReadRevealBlueprint(packet, out var req)) return true;
        if (req.RevealerRow >= HeistTables.Revealers.Length) return true;

        var items = ItemsOf(player);
        uint coinHash = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);
        var revealer = HeistTables.Revealers[req.RevealerRow];
        if (HeistTables.Rogues.FirstOrDefault(r => r.NpcRow == revealer.NpcRow) is { } rogue
            && !HeistProgress.Available(player, rogue.Row)) return true;

        bool cantAfford = false;
        int markerCost = 0;
        uint removedBpId = 0;
        PlayerInventories.Payment? mainPay = null, lockerPay = null;
        InventoryItem? replaced = null;
        HeistProgress.ProgressData? updatedProgress = null;

        Saves.Atomically(() =>
        {
            var bpEntry = items.Items(HeistTables.BlueprintMissionRow).FirstOrDefault();
            if (bpEntry?.Item.HeistBlueprint is not { Confirmed: false } bp) return;
            if (req.WingIndex >= bp.Wings.Count) return;

            int discount = BlueprintReveal.Discount(player, revealer);
            // The window offers reveal buttons only for hidden details, so a stale target is dropped silently.
            if (BlueprintReveal.Quote(bp, req.WingIndex, req.RoomTarget, discount) is not { } quote) return;

            // Reveals and Markers can change between drawing the button and the request (the Markers may sit in the
            // Heist Locker), so the server reports a shortfall with ClientStrings ItemErrorCantAffordReveal.
            var progress = HeistProgress.Load(player);
            markerCost = quote.Markers;
            if (HeistProgress.RevealsFor(progress, req.RevealerRow) < quote.Reveals
                || !TryComputeMarkerSplit(items, coinHash, markerCost, out int fromMain, out int fromLocker))
            {
                cantAfford = true;
                return;
            }

            var nextWings = bp.Wings.ToList();
            nextWings[req.WingIndex] = quote.Wing;
            var nextBpItem = bpEntry.Item with { HeistBlueprint = bp with { Wings = nextWings } };

            // All preconditions verified under Saves.Atomically's lock; any mid-transaction failure throws to roll back.
            if (fromMain > 0)
                mainPay = items.Pay(PlayerInventories.MainInventory, coinHash, fromMain)
                    ?? throw new InvalidOperationException("Main inventory Rogue's Markers changed during blueprint reveal");
            if (fromLocker > 0)
                lockerPay = items.Pay(HeistTables.HeistLockerRow, coinHash, fromLocker)
                    ?? throw new InvalidOperationException("Heist Locker Rogue's Markers changed during blueprint reveal");
            if (items.Remove(HeistTables.BlueprintMissionRow, bpEntry.Id) is null)
                throw new InvalidOperationException("Blueprint disappeared during reveal");
            removedBpId = bpEntry.Id;
            replaced = items.Add(HeistTables.BlueprintMissionRow, bpEntry.X, bpEntry.Y, nextBpItem);
            updatedProgress = HeistProgress.Update(player, p =>
            {
                for (int i = 0; i < quote.Reveals; i++)
                    HeistProgress.DecrementReveal(p, req.RevealerRow);
            });
        });

        if (cantAfford)
        {
            await SendItemError(player, ItemErrorCantAffordReveal, "ItemErrorCantAffordReveal");
            return true;
        }
        if (replaced is null || updatedProgress is null) return true;

        await HeistProgress.SendState(player, updatedProgress, "after blueprint reveal");
        await SendMarkerPayments(player, items, mainPay, lockerPay);
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.BlueprintMissionRow),
                items.NextRevision(HeistTables.BlueprintMissionRow), [removedBpId], [replaced]),
            $"0x00bf update revealed blueprint {replaced.Id} (wing {req.WingIndex}, target 0x{req.RoomTarget:x2})");
        await PlayerOf(player).Send(
            InstanceHeist.RevealResult(req.WingIndex, req.RoomTarget, req.RevealerRow),
            $"0x023b reveal blueprint ack (wing {req.WingIndex}, target 0x{req.RoomTarget:x2}, revealer {req.RevealerRow})");
        module.Log($"{PlayerOf(player).Character}: revealed blueprint wing {req.WingIndex} target 0x{req.RoomTarget:x2} for {markerCost} Markers");
        return true;
    }

    // ---- C→S 0x027f: Assign Blueprint Wing Crew ----------------------------------------------------------------------

    public static async Task<bool> HandleSetBlueprintCrew(IModuleContext module, Player player, byte[] packet)
    {
        if (!Current(player) || player.PlayerLife == 0 || !HeistTables.IsRogueHarbour(player.Layout.Id)) return false;
        if (!InstanceHeist.TryReadSetBlueprintCrew(packet, out var req)) return true;

        var items = ItemsOf(player);
        uint removedBpId = 0;
        InventoryItem? replaced = null;
        byte[] added = [];

        Saves.Atomically(() =>
        {
            var bpEntry = items.Items(HeistTables.BlueprintMissionRow).FirstOrDefault();
            if (bpEntry?.Item.HeistBlueprint is not { Confirmed: false } bp) return;
            if (req.WingIndex >= bp.Wings.Count) return;

            var wing = bp.Wings[req.WingIndex];
            if (!wing.Revealed || req.Crew.Length != wing.Jobs.Count) return;

            var assigned = wing with { Crew = req.Crew };
            added = req.Crew.Except(wing.Crew).ToArray();
            if (!ValidAssignments(player, HeistProgress.Load(player), assigned, allowEmpty: true)) return;
            var nextWings = bp.Wings.ToList();
            nextWings[req.WingIndex] = assigned;
            var nextBpItem = bpEntry.Item with { HeistBlueprint = bp with { Wings = nextWings } };

            if (items.Remove(HeistTables.BlueprintMissionRow, bpEntry.Id) is null)
                throw new InvalidOperationException("Blueprint disappeared during crew update");
            removedBpId = bpEntry.Id;
            replaced = items.Add(HeistTables.BlueprintMissionRow, bpEntry.X, bpEntry.Y, nextBpItem);
        });

        if (replaced is null)
        {
            if (items.Items(HeistTables.BlueprintMissionRow).FirstOrDefault() is { } currentBp)
                await PlayerOf(player).Send(
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.BlueprintMissionRow),
                        items.NextRevision(HeistTables.BlueprintMissionRow), [currentBp.Id], [currentBp]),
                    $"0x00bf resync blueprint {currentBp.Id} after wing {req.WingIndex} crew refusal");
            return true;
        }

        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.BlueprintMissionRow),
                items.NextRevision(HeistTables.BlueprintMissionRow), [removedBpId], [replaced]),
            $"0x00bf update blueprint {replaced.Id} wing {req.WingIndex} crew");
        module.Log($"{PlayerOf(player).Character}: set blueprint wing {req.WingIndex} crew [{string.Join(", ", req.Crew)}]");
        // HeistSelectedForContract (31): a rogue newly put on a wing answers,
        // at no entity (the planning screen). Estimated: a contract's crew is
        // picked in the client and only reaches the server when signed, which
        // leaves the harbour at once, so only a Blueprint's crew plays it.
        if (added.Length > 0) await HeistJobs.Speak(player, added[^1], 0, HeistJobs.SelectedLine, loud: false);
        return true;
    }

    // ---- C→S 0x027e: Confirm Blueprint Plans -------------------------------------------------------------------------

    public static async Task<bool> HandleConfirmBlueprint(IModuleContext module, Player player)
    {
        if (!Current(player) || player.PlayerLife == 0 || !HeistTables.IsRogueHarbour(player.Layout.Id)) return false;

        var items = ItemsOf(player);

        string? failure = null;
        int revealedWingCount = 0;
        uint removedBpId = 0;
        InventoryItem? replaced = null;

        Saves.Atomically(() =>
        {
            var bpEntry = items.Items(HeistTables.BlueprintMissionRow).FirstOrDefault();
            if (bpEntry?.Item.HeistBlueprint is not { Confirmed: false } bp) return;

            // The client refuses an unfilled crew itself (HeistBlueprintButtonErrorInvalidTeam) and 0x027f refuses an
            // unqualified one, so an invalid crew here is a stale request.
            var revealedWings = bp.Wings.Where(w => w.Revealed).ToArray();
            if (!CrewQualified(player, HeistProgress.Load(player), revealedWings)) return;

            revealedWingCount = revealedWings.Length;
            // Confirmation fixes the crew. Adiyah collects the quoted fees only on departure.
            var confirmedItem = bpEntry.Item with { HeistBlueprint = bp with { Confirmed = true } };
            if (ItemsFor(player).ByHash(confirmedItem.TypeHash) is not { Class: "HeistBlueprint" } type
                || HeistBlueprintPlan.Build(confirmedItem, type.Row) is null)
            {
                failure = "That blueprint cannot be prepared. Your blueprint and Rogue's Markers were kept.";
                return;
            }
            if (items.Remove(HeistTables.BlueprintMissionRow, bpEntry.Id) is null)
                throw new InvalidOperationException("Blueprint disappeared during confirmation");
            removedBpId = bpEntry.Id;
            replaced = items.Add(HeistTables.BlueprintMissionRow, bpEntry.X, bpEntry.Y, confirmedItem);
        });

        if (failure is not null)
        {
            await PlayerOf(player).Tell(failure);
            return true;
        }
        if (replaced is null) return true;

        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.BlueprintMissionRow),
                items.NextRevision(HeistTables.BlueprintMissionRow), [removedBpId], [replaced]),
            $"0x00bf confirm blueprint {replaced.Id}");
        await HeistProgress.SendState(player, reason: "after blueprint confirmed");
        module.Log($"{PlayerOf(player).Character}: confirmed blueprint {replaced.Id} ({revealedWingCount} wings)");
        return true;
    }

    static bool CrewQualified(Player player, HeistContractPlan plan)
    {
        if (plan.Quest is { } quest && quest.Ints("HeistNPCsKey") is { Length: > 0 } allowed)
        {
            if (plan.Wing.Crew is not [var rogue] || !allowed.Contains(rogue)) return false;
            // Adiyah and Kurai are quest-only companions without equipment or job XP slots.
            if (rogue >= InstanceHeist.RogueCount) return true;
        }
        return CrewQualified(player, HeistProgress.Load(player), plan.Wings.Select(w => w.Wing).ToArray());
    }

    static bool CrewQualified(Player player, HeistProgress.ProgressData progress, HeistWing[] revealedWings) =>
        revealedWings.Length > 0 && revealedWings.All(wing => ValidAssignments(player, progress, wing, allowEmpty: false));

    // A crew refused only because an assigned rogue lacks a job's level (equipment taken off since confirmation).
    static bool CrewTooLowLevel(Player player, HeistContractPlan plan)
    {
        var progress = HeistProgress.Load(player);
        return plan.Wings.Any(w => w.Wing.Jobs.Count == w.Wing.Crew.Count && w.Wing.Jobs.Select((job, i) => (job, rogue: w.Wing.Crew[i]))
            .Any(a => a.rogue < InstanceHeist.RogueCount
                && HeistProgress.EffectiveJobLevel(player, progress, a.rogue, a.job.Row) < a.job.Level));
    }

    static bool ValidAssignments(Player player, HeistProgress.ProgressData progress, HeistWing wing, bool allowEmpty)
    {
        if (!wing.Revealed || wing.Jobs.Count == 0 || wing.Crew.Count != wing.Jobs.Count) return false;
        var seen = new HashSet<byte>();
        for (int i = 0; i < wing.Jobs.Count; i++)
        {
            var job = wing.Jobs[i];
            if (job.Level == 0 || !HeistTables.XpThresholds.ContainsKey((job.Row, job.Level))) return false;
            byte rogue = wing.Crew[i];
            if (allowEmpty && rogue == InstanceHeist.EmptyRogueSlot) continue;
            if (!HeistProgress.Available(player, rogue) || !seen.Add(rogue)
                || HeistProgress.EffectiveJobLevel(player, progress, rogue, job.Row) < job.Level) return false;
        }
        return true;
    }

    // ---- C→S 0x0279: Sign Contract -----------------------------------------------------------------------------------

    public static async Task<bool> HandleSignContract(IModuleContext module, Player player, byte[] packet)
    {
        if (!Current(player) || player.PlayerLife == 0 || !HeistTables.IsRogueHarbour(player.Layout.Id)) return false;
        if (!InstanceHeist.TryReadSignContract(packet, out var rogues)) return true;

        var items = ItemsOf(player);
        bool grand = rogues.Length == 0;
        byte row = grand ? HeistTables.BlueprintMissionRow : HeistTables.ContractMissionRow;
        var entry = items.Items(row).FirstOrDefault();
        if (entry is null || ItemsFor(player).ByHash(entry.Item.TypeHash) is not { } type
            || (grand ? type.Class != "HeistBlueprint" : type.Class != "HeistContract" && !HeistQuest.IsContract(type)))
        {
            // A Grand Heist's Begin button needs a Blueprint in the slot, so only the contract side explains itself.
            if (!grand) await PlayerOf(player).Tell("Place a Heist Contract into Adiyah's contract slot first.");
            return true;
        }
        var plan = grand ? HeistBlueprintPlan.Build(entry.Item, type.Row)
            : HeistContractPlan.Build(entry.Item, type.Row, rogues, LeagueFor(player).HardMode);
        if (plan is null)
        {
            // The client refuses an unconfirmed Blueprint itself (HeistBlueprintButtonErrorRequiresConfirmation).
            if (!grand) await SendItemError(player, ItemErrorInvalidTeam, "ItemErrorInvalidTeam");
            return true;
        }
        if (!CrewQualified(player, plan))
        {
            // Kept for Blueprints too: a rogue confirmed in time can lose a job level after confirmation (equipment
            // taken off), and no client recheck of a confirmed crew is known.
            if (CrewTooLowLevel(player, plan)) await SendItemError(player, ItemErrorHeistNPCTooLowLevel, "ItemErrorHeistNPCTooLowLevel");
            else await SendItemError(player, ItemErrorInvalidTeam, "ItemErrorInvalidTeam");
            return true;
        }

        if (plan.Quest is not null && HeistQuest.Refusal(player, plan) is { } failure)
        {
            await PlayerOf(player).Tell(failure);
            return true;
        }
        var stats = ItemModStats.Sum([entry.Item], ItemsFor(player).Mods);
        HeistQuest.ApplyModifiers(plan, stats);
        int cost = HeistFees.Quote(player, plan, stats).Total;
        uint coin = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);
        if (!TryComputeMarkerSplit(items, coin, cost, out _, out _))
        {
            await SendItemError(player, ItemErrorCantAffordMission, $"ItemErrorCantAffordMission ({cost} Markers)");
            return true;
        }
        if (!await HeistTrip.Start(module, player, plan, entry, cost, stats, rogues))
            await PlayerOf(player).Tell("That Heist layout is unavailable. Your items were kept.");
        return true;
    }

    // The owner's first arrival spends the signature taken at signing (HeistSignature) and marks the instance paid. A
    // changed crew or quest state refuses it; the kept contract and Markers are then returned in the harbour.
    internal static async Task<bool> Begin(Player player, HeistContractPlan plan, string? token)
    {
        bool begun = false;
        Saves.Atomically(() =>
        {
            if (!Current(player) || player.PlayerLife == 0 || HeistTrip.Current(player) is not null
                || !CrewQualified(player, plan)
                || plan.Quest is not null && HeistQuest.Refusal(player, plan) is not null
                || !HeistSignature.Redeem(player, token)) return;
            HeistTrip.MarkPaid(player);
            begun = true;
        });
        if (!begun) return false;
        if (plan.Quest is not null) await HeistQuest.Start(player, plan);
        return true;
    }

    // ---- Rogue's Marker payment helpers ------------------------------------------------------------------------------

    static bool TryComputeMarkerSplit(PlayerInventories items, uint coinHash, int cost, out int fromMain, out int fromLocker)
    {
        int mainHave = items.Count(PlayerInventories.MainInventory, coinHash);
        int lockerHave = items.Count(HeistTables.HeistLockerRow, coinHash);
        if ((long)mainHave + lockerHave < cost)
        {
            fromMain = fromLocker = 0;
            return false;
        }
        fromMain = Math.Min(mainHave, cost);
        fromLocker = cost - fromMain;
        return true;
    }

    static async Task SendMarkerPayments(Player player, PlayerInventories items,
        PlayerInventories.Payment? mainPay, PlayerInventories.Payment? lockerPay)
    {
        if (mainPay is not null)
            await PlayerOf(player).Send(
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    items.NextRevision(PlayerInventories.MainInventory),
                    [.. mainPay.Removed, .. mainPay.Changed.Select(c => c.Id)], mainPay.Changed),
                "0x00bf pay Rogue's Markers from main inventory");
        if (lockerPay is not null)
            await PlayerOf(player).Send(
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.HeistLockerRow),
                    items.NextRevision(HeistTables.HeistLockerRow),
                    [.. lockerPay.Removed, .. lockerPay.Changed.Select(c => c.Id)], lockerPay.Changed),
                "0x00bf pay Rogue's Markers from Heist Locker");
    }
}
