using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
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

    static readonly HashSet<string> HeistEquipmentClasses = new(StringComparer.Ordinal)
    {
        "HeistEquipmentWeapon", "HeistEquipmentTool", "HeistEquipmentUtility", "HeistEquipmentReward",
    };

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    /// <summary>Inventory placement guards for rows 44 (Contract), 45..53 (Rogue Ally Equipment), 55 (Blueprint), and 56 (Heist Locker).</summary>
    public static string? Refusal(Player player, byte row, Item item)
    {
        var baseType = ItemsFor(player).ByHash(item.TypeHash);
        if (row == HeistTables.ContractMissionRow)
            // Rogues' quest contracts are QuestItem class (only the repeatable ones are HeistContract): any contract base.
            return baseType is not null && baseType.Components.Contains("HeistContract") && HeistContractPlan.CanSign(item, baseType.Row)
                ? null : "Place an unsigned regular Heist Contract here.";
        if (row == HeistTables.BlueprintMissionRow)
            return baseType?.Class == "HeistBlueprint" ? null : "Only a Heist Blueprint can be placed here.";
        if (row == HeistTables.HeistLockerRow)
            return HeistLocker.RegionOf(item.TypeHash) is null
                ? "Only Heist Contracts, Blueprints, and Rogue's Markers can be placed in the Heist Locker."
                : null;
        if (row is >= HeistTables.FirstNpcEquipmentRow and <= HeistTables.LastNpcEquipmentRow)
        {
            if (baseType is null || !HeistEquipmentClasses.Contains(baseType.Class))
                return "Only Rogue Equipment can be equipped on a Heist ally.";
            byte rogueRow = (byte)(row - HeistTables.FirstNpcEquipmentRow);
            if (HeistTables.EquipmentByBaseRow.TryGetValue(baseType.Row, out var req) && req.RequiredJob is int reqJob)
            {
                var progress = HeistProgress.Load(player);
                int level = HeistProgress.EffectiveJobLevel(player, progress, rogueRow, (byte)reqJob);
                if (level < req.RequiredLevel)
                    return $"Requires job level {req.RequiredLevel} for this rogue.";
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

        await SendMarkerPayments(player, items, mainPay, lockerPay);
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.BlueprintMissionRow),
                items.NextRevision(HeistTables.BlueprintMissionRow), [removedBpId], [replaced]),
            $"0x00bf update revealed blueprint {replaced.Id} (wing {req.WingIndex}, target 0x{req.RoomTarget:x2})");
        await PlayerOf(player).Send(
            InstanceHeist.RevealResult(req.WingIndex, req.RoomTarget, req.RevealerRow),
            $"0x023b reveal blueprint ack (wing {req.WingIndex}, target 0x{req.RoomTarget:x2}, revealer {req.RevealerRow})");
        await HeistProgress.SendState(player, updatedProgress, "after blueprint reveal");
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
        uint coinHash = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);

        string? failure = null;
        int revealedWingCount = 0;
        int markerCost = 0;
        uint removedBpId = 0;
        PlayerInventories.Payment? mainPay = null, lockerPay = null;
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
            if (!LevelGenerator.PortsPlugin(HeistTables.HeistPluginId))
            {
                failure = "Grand Heist missions are unavailable. Your blueprint and Rogue's Markers were kept.";
                return;
            }
            markerCost = Math.Max(200, revealedWingCount * (250 + bp.AreaLevel * 8));
            if (!TryComputeMarkerSplit(items, coinHash, markerCost, out int fromMain, out int fromLocker))
            {
                failure = $"Requires {markerCost} Rogue's Markers to confirm this Grand Heist.";
                return;
            }

            var confirmedItem = bpEntry.Item with { HeistBlueprint = bp with { Confirmed = true } };
            if (fromMain > 0)
                mainPay = items.Pay(PlayerInventories.MainInventory, coinHash, fromMain)
                    ?? throw new InvalidOperationException("Main inventory Rogue's Markers changed during blueprint confirm");
            if (fromLocker > 0)
                lockerPay = items.Pay(HeistTables.HeistLockerRow, coinHash, fromLocker)
                    ?? throw new InvalidOperationException("Heist Locker Rogue's Markers changed during blueprint confirm");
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

        await SendMarkerPayments(player, items, mainPay, lockerPay);
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.BlueprintMissionRow),
                items.NextRevision(HeistTables.BlueprintMissionRow), [removedBpId], [replaced]),
            $"0x00bf confirm blueprint {replaced.Id}");
        await HeistProgress.SendState(player, reason: "after blueprint confirmed");

        await PlayerOf(player).Tell($"Grand Heist plans confirmed ({revealedWingCount} wing(s)).");
        module.Log($"{PlayerOf(player).Character}: confirmed blueprint {replaced.Id} ({revealedWingCount} wings, {markerCost} Markers)");
        return true;
    }

    static bool CrewQualified(Player player, HeistProgress.ProgressData progress, HeistWing[] revealedWings) =>
        revealedWings.Length > 0 && revealedWings.All(wing => ValidAssignments(player, progress, wing, allowEmpty: false));

    // A quest-only rogue (Adiyah, Kurai) never joins a blueprint crew, only the contract that names them.
    static bool ContractCrewQualified(Player player, HeistProgress.ProgressData progress, HeistContractPlan plan) =>
        HeistTables.IsHiredRogue(plan.Wing.Crew[0])
            ? CrewQualified(player, progress, [plan.Wing])
            : HeistProgress.EffectiveJobLevel(player, progress, plan.Wing.Crew[0], plan.Wing.Jobs[0].Row) >= plan.Wing.Jobs[0].Level;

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
            if (!HeistTables.IsHiredRogue(rogue) || !seen.Add(rogue)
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
        var contractEntry = items.Items(HeistTables.ContractMissionRow).FirstOrDefault();
        if (contractEntry is null || ItemsFor(player).ByHash(contractEntry.Item.TypeHash) is not { } contractType
            || !contractType.Components.Contains("HeistContract"))
        {
            await PlayerOf(player).Tell("Place a Heist Contract into Adiyah's contract slot first.");
            return true;
        }
        if (HeistContractPlan.RequiredRogue(contractEntry.Item, contractType.Row) is int required
            && (rogues is not [var chosen] || chosen != required))
        {
            await PlayerOf(player).Tell($"This contract can only be signed with {ClientTables.Table("HeistNPCs")[required].Text("Name")}.");
            return true;
        }
        if (HeistContractPlan.LeadsToBossArea(contractEntry.Item, contractType.Row))
        {
            await PlayerOf(player).Tell("This contract ends in a boss area that is not available yet. Your contract was kept.");
            return true;
        }
        var plan = HeistContractPlan.Build(contractEntry.Item, contractType.Row, rogues);
        if (plan is null)
        {
            await PlayerOf(player).Tell("Select one rogue for every job on an unsigned contract.");
            return true;
        }
        if (!ContractCrewQualified(player, HeistProgress.Load(player), plan))
        {
            await PlayerOf(player).Tell("Assign a different rogue with the required job level to each slot.");
            return true;
        }

        var stats = ItemModStats.Sum([contractEntry.Item], ItemsFor(player).Mods);
        int cost = plan.Cost(stats);
        uint coin = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);
        if (!TryComputeMarkerSplit(items, coin, cost, out _, out _))
        {
            await PlayerOf(player).Tell($"This contract requires {cost} Rogue's Markers.");
            return true;
        }
        if (!await HeistTrip.Start(module, player, plan, contractEntry, cost, stats))
            await PlayerOf(player).Tell("That contract layout is unavailable. Your contract and Rogue's Markers were kept.");
        return true;
    }

    // Arrival is the commit point. A rejected transfer, unavailable objective, or changed mission slot
    // must never debit either inventory or expose rewards. Concurrent arrivals share one paid flag.
    internal static async Task<bool> Pay(Player player, HeistContractPlan plan, uint slot, string payload, int cost)
    {
        byte row = HeistTables.ContractMissionRow;
        var items = ItemsOf(player);
        uint coin = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);
        PlayerInventories.Payment? main = null, locker = null;
        bool paid = false;
        Saves.Atomically(() =>
        {
            if (!Current(player) || player.PlayerLife == 0 || HeistTrip.Current(player) is not null
                || items.Items(row).FirstOrDefault() is not { } entry || entry.Id != slot
                || Convert.ToHexString(entry.Item.Payload()) != payload
                || !ContractCrewQualified(player, HeistProgress.Load(player), plan)
                || !TryComputeMarkerSplit(items, coin, cost, out int fromMain, out int fromLocker)) return;
            if (fromMain > 0) main = items.Pay(PlayerInventories.MainInventory, coin, fromMain)
                ?? throw new InvalidOperationException("Rogue's Markers disappeared from inventory");
            if (fromLocker > 0) locker = items.Pay(HeistTables.HeistLockerRow, coin, fromLocker)
                ?? throw new InvalidOperationException("Rogue's Markers disappeared from locker");
            if (items.Remove(row, slot) is null) throw new InvalidOperationException("Contract disappeared during payment");
            paid = true;
        });
        if (!paid) return false;
        HeistTrip.MarkPaid(player);
        await SendMarkerPayments(player, items, main, locker);
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [slot], []),
            $"0x00bf signed Heist contract {slot} for {cost} Markers");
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
                    items.NextRevision(PlayerInventories.MainInventory), mainPay.Removed, mainPay.Changed),
                "0x00bf pay Rogue's Markers from main inventory");
        if (lockerPay is not null)
            await PlayerOf(player).Send(
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(HeistTables.HeistLockerRow),
                    items.NextRevision(HeistTables.HeistLockerRow), lockerPay.Removed, lockerPay.Changed),
                "0x00bf pay Rogue's Markers from Heist Locker");
    }
}
