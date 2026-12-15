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

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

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

        string? failure = null;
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
            if (BlueprintReveal.Quote(bp, req.WingIndex, req.RoomTarget, discount) is not { } quote)
            {
                failure = "That blueprint detail is already revealed or invalid.";
                return;
            }

            var progress = HeistProgress.Load(player);
            if (HeistProgress.RevealsFor(progress, req.RevealerRow) < quote.Reveals)
            {
                failure = quote.Reveals == 1 ? "No blueprint reveals remaining with this rogue."
                    : $"Requires {quote.Reveals} blueprint reveals with this rogue.";
                return;
            }

            markerCost = quote.Markers;
            if (!TryComputeMarkerSplit(items, coinHash, markerCost, out int fromMain, out int fromLocker))
            {
                failure = $"Requires {markerCost} Rogue's Markers to reveal this detail.";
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

        if (failure is not null)
        {
            await PlayerOf(player).Tell(failure);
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

        Saves.Atomically(() =>
        {
            var bpEntry = items.Items(HeistTables.BlueprintMissionRow).FirstOrDefault();
            if (bpEntry?.Item.HeistBlueprint is not { Confirmed: false } bp) return;
            if (req.WingIndex >= bp.Wings.Count) return;

            var wing = bp.Wings[req.WingIndex];
            if (!wing.Revealed || req.Crew.Length != wing.Jobs.Count) return;

            var assigned = wing with { Crew = req.Crew };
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

            var revealedWings = bp.Wings.Where(w => w.Revealed).ToArray();
            var progress = HeistProgress.Load(player);
            if (!CrewQualified(player, progress, revealedWings))
            {
                failure = "Assign qualified rogues to every job slot in your revealed wings first.";
                return;
            }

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

        await PlayerOf(player).Tell($"Grand Heist plans confirmed ({revealedWingCount} wing(s)).");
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
            await PlayerOf(player).Tell(grand ? "Place a confirmed Blueprint in Adiyah's blueprint slot first."
                : "Place a Heist Contract into Adiyah's contract slot first.");
            return true;
        }
        var plan = grand ? HeistBlueprintPlan.Build(entry.Item, type.Row)
            : HeistContractPlan.Build(entry.Item, type.Row, rogues, LeagueFor(player).HardMode);
        if (plan is null)
        {
            await PlayerOf(player).Tell(grand ? "Confirm the blueprint at the planning table first."
                : "Select one rogue for every job on an unsigned contract.");
            return true;
        }
        if (!CrewQualified(player, plan))
        {
            await PlayerOf(player).Tell("Assign a different qualified rogue to each job in a wing.");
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
            await PlayerOf(player).Tell($"This Heist requires {cost} Rogue's Markers.");
            return true;
        }
        if (!await HeistTrip.Start(module, player, plan, entry, cost, stats))
            await PlayerOf(player).Tell("That Heist layout is unavailable. Your items were kept.");
        return true;
    }

    // Arrival is the commit point. A rejected transfer, unavailable objective, or changed mission slot
    // must never debit either inventory or expose rewards. Concurrent arrivals share one paid flag.
    internal static async Task<bool> Pay(Player player, HeistContractPlan plan, uint slot, string payload, int cost)
    {
        byte row = plan.Blueprint ? HeistTables.BlueprintMissionRow : HeistTables.ContractMissionRow;
        var items = ItemsOf(player);
        uint coin = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);
        PlayerInventories.Payment? main = null, locker = null;
        bool paid = false;
        Saves.Atomically(() =>
        {
            if (!Current(player) || player.PlayerLife == 0 || HeistTrip.Current(player) is not null
                || items.Items(row).FirstOrDefault() is not { } entry || entry.Id != slot
                || Convert.ToHexString(entry.Item.Payload()) != payload
                || !CrewQualified(player, plan)
                || plan.Quest is not null && HeistQuest.Refusal(player, plan) is not null
                || !TryComputeMarkerSplit(items, coin, cost, out int fromMain, out int fromLocker)) return;
            if (fromMain > 0) main = items.Pay(PlayerInventories.MainInventory, coin, fromMain)
                ?? throw new InvalidOperationException("Rogue's Markers disappeared from inventory");
            if (fromLocker > 0) locker = items.Pay(HeistTables.HeistLockerRow, coin, fromLocker)
                ?? throw new InvalidOperationException("Rogue's Markers disappeared from locker");
            if (items.Remove(row, slot) is null) throw new InvalidOperationException("Contract disappeared during payment");
            HeistTrip.MarkPaid(player);
            paid = true;
        });
        if (!paid) return false;
        if (plan.Quest is not null) await HeistQuest.Start(player, plan);
        await SendMarkerPayments(player, items, main, locker);
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [slot], []),
            $"0x00bf signed Heist item {slot} for {cost} Markers");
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
