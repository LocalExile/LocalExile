using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Rog the Dealer (Faction 2 — Order of the Chalice): loads all 82 <c>ExpeditionDeals.dat</c> rows and implements all
/// 16 Rog crafting functions, managing the active item in inventory row 42 (<c>ExpeditionDeal1</c>, manager 0),
/// persisting active deal state in <c>CharacterSaves.ModuleData</c> across Gateway restarts &amp; hot-reload, presenting
/// offers via S→C <c>0x0172</c> (<c>RogDealOffer</c>), and processing C→S <c>0x00da</c> (<c>RogDealDecision</c>:
/// Take / Upgrade / Skip).
/// </summary>
public static class ExpeditionRog
{
    const string DealSaveKey = "expedition.rog.deal.v1";

    static readonly ItemInfluence[] AllInfluences =
    [
        ItemInfluence.Shaper,
        ItemInfluence.Elder,
        ItemInfluence.Crusader,
        ItemInfluence.Redeemer,
        ItemInfluence.Hunter,
        ItemInfluence.Warlord,
    ];

    /// <summary>One row from <c>ExpeditionDeals.dat</c>.</summary>
    public sealed record DealSpec(
        byte Row,
        string Function,
        string Arguments,
        string Description,
        int DealFamily,
        int NpcShop);

    /// <summary>Persisted per-character Rog deal progress matching the item currently sitting in row 42 (<c>ExpeditionDeal1</c>).</summary>
    public sealed record DealState(
        uint ItemId,
        uint CurrencyHash,
        ushort BaseCost,
        ushort CurrentCost,
        byte DealRow,
        int StepsRemaining,
        int TotalSteps,
        bool CanSkip,
        bool SkippedLast,
        int LastFamily)
    {
        public bool IsFinalCraft => StepsRemaining <= 1;
    }

    static readonly ConditionalWeakTable<Player, SemaphoreSlim> PlayerGates = new();
    static readonly Lock DataLock = new();
    static IReadOnlyList<DealSpec> _deals = [];
    static ushort[] _anointGraphIds = [];
    static bool _loaded;

    /// <summary>All loaded rows of <c>ExpeditionDeals.dat</c> (82 rows in 3.29).</summary>
    public static IReadOnlyList<DealSpec> AllDeals
    {
        get
        {
            EnsureLoaded();
            return _deals;
        }
    }

    public static void Clear(Player player) => PlayerGates.Remove(player);
    public static void ClearAll() => PlayerGates.Clear();

    /// <summary>Loads <c>ExpeditionDeals</c> (82 rows) and Blight amulet anointment passives from <c>client.db</c>.</summary>
    public static void LoadGameData()
    {
        var deals = new List<DealSpec>();
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionDeals"))
        {
            if (r.Index < 0 || r.Index > byte.MaxValue) continue;
            string fn = r.TextOrNull("Function") ?? "";
            if (fn.Length == 0) continue;
            deals.Add(new(
                Row: (byte)r.Index,
                Function: fn,
                Arguments: r.TextOrNull("Arguments") ?? "",
                Description: r.TextOrNull("Description") ?? "",
                DealFamily: r.IntOrNull("DealFamily") ?? 0,
                NpcShop: r.IntOrNull("NPCShop") ?? 0));
        }

        // Cache amulet-anointable PassiveSkillGraphId values from BlightCraftingRecipes + BlightCraftingResults + PassiveSkills.
        var anoints = new HashSet<ushort>();
        var results = ClientTables.TableOrEmpty("BlightCraftingResults");
        var passives = ClientTables.TableOrEmpty("PassiveSkills");
        int amuletType = 0;
        foreach (var t in ClientTables.TableOrEmpty("BlightCraftingTypes"))
        {
            if (t.TextOrNull("Id") == "UniqueOrAmulet")
            {
                amuletType = t.Index;
                break;
            }
        }
        foreach (var rec in ClientTables.TableOrEmpty("BlightCraftingRecipes"))
        {
            if ((rec.IntOrNull("BlightCraftingTypesKey") ?? -1) != amuletType) continue;
            if (rec.IntOrNull("BlightCraftingResultsKey") is not int resRow || resRow < 0 || resRow >= results.Count) continue;
            if (results[resRow].IntOrNull("PassiveSkill") is not int psRow || psRow < 0 || psRow >= passives.Count) continue;
            if (passives[psRow].IntOrNull("PassiveSkillGraphId") is int graphId && graphId is > 0 and <= ushort.MaxValue)
                anoints.Add((ushort)graphId);
        }

        lock (DataLock)
        {
            _deals = deals;
            _anointGraphIds = [.. anoints.Order()];
            _loaded = deals.Count > 0;
        }
    }

    static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (DataLock)
        {
            if (!_loaded) LoadGameData();
        }
    }

    static SemaphoreSlim GateOf(Player player) => PlayerGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));

    static DealState? LoadDealState(Player player)
    {
        string character = CharacterName(player);
        if (string.IsNullOrEmpty(character)) return null;
        string? raw = CharacterSaves.ModuleData(character, DealSaveKey);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<DealState>(raw); }
        catch { return null; }
    }

    static void SaveDealState(Player player, DealState state)
    {
        string character = CharacterName(player);
        if (string.IsNullOrEmpty(character)) return;
        string json = JsonSerializer.Serialize(state);
        CharacterSaves.ChangeModuleData(character, DealSaveKey, _ => json);
    }

    static void ClearDealState(Player player)
    {
        string character = CharacterName(player);
        if (string.IsNullOrEmpty(character)) return;
        CharacterSaves.RemoveModuleData(character, DealSaveKey);
    }

    static byte BuildOfferFlags(DealState state, bool isNewOffer)
    {
        byte flags = 0;
        if (state.IsFinalCraft) flags |= InstanceExpedition.RogFlagFinalCraft;
        if (isNewOffer) flags |= InstanceExpedition.RogFlagNewOffer;
        if (state.CanSkip && !state.IsFinalCraft) flags |= InstanceExpedition.RogFlagCanSkip;
        return flags;
    }

    static async Task SendOfferAsync(Player player, DealState state, bool isNewOffer, Func<bool>? still = null)
    {
        if (player.Closed || player.LeavingArea) return;
        byte flags = BuildOfferFlags(state, isNewOffer);
        await Send(player,
            InstanceExpedition.RogDealOffer(state.CurrencyHash, state.CurrentCost, state.DealRow, flags),
            $"0x0172 Rog deal offer row={state.DealRow} cost={state.CurrentCost} flags=0x{flags:x2} (steps left={state.StepsRemaining})", still: still);
    }

    /// <summary>Called when Rog's shop window opens: if an unfinished item is already sitting in row 42
    /// (<c>ExpeditionDeal1</c>), re-presents the persisted <c>0x0172</c> offer with <c>isNewOffer = false</c>
    /// (client plays <c>RogReopenDealRandom</c>).</summary>
    public static Task OnRogShopOpenedAsync(Player player) => OnRogShopOpenedAsync(player, null);

    internal static async Task OnRogShopOpenedAsync(Player player, Func<bool>? still)
    {
        EnsureLoaded();
        var gate = GateOf(player);
        await gate.WaitAsync();
        try
        {
            if (still is not null && !still()) return;
            var items = ItemsOf(player);
            var existing = items.Items(ExpeditionLocker.DealRow).FirstOrDefault();
            if (existing is null)
            {
                ClearDealState(player);
                return;
            }
            var state = LoadDealState(player);
            if (state is null || state.ItemId != existing.Id || FindDeal(state.DealRow) is null)
            {
                state = SynthesizeOfferFor(player, existing, stepsRemaining: 4, totalSteps: 4, skippedLast: false, lastFamily: 0, Random.Shared);
                if (state is null) return;
                SaveDealState(player, state);
            }
            await SendOfferAsync(player, state, isNewOffer: false, still: still);
        }
        finally { gate.Release(); }
    }

    /// <summary>Starts a Rog crafting sequence when the player clicks/buys an item in Rog's shop (<c>C→S 0x008a</c>).</summary>
    public static async Task<bool> StartDealAsync(Player player, uint offerId)
    {
        EnsureLoaded();
        var active = ExpeditionVendor.GetActiveShop(player);
        if (active is null || active.Kind != ExpeditionVendor.VendorKind.Rog) return false;

        var rogGate = GateOf(player);
        await active.Gate.WaitAsync();
        bool rogHeld = false;
        try
        {
            await rogGate.WaitAsync();
            rogHeld = true;
            if (!ExpeditionVendor.CanTransact(player) || !ReferenceEquals(ExpeditionVendor.GetActiveShop(player), active)) return true;
            var items = ItemsOf(player);
            var catalog = ItemsFor(player);

            // If inv 42 already holds an unfinished craft, resume/re-present it instead of overwriting it!
            if (items.Items(ExpeditionLocker.DealRow).FirstOrDefault() is { } inProgress)
            {
                var resumed = LoadDealState(player);
                if (resumed is null || resumed.ItemId != inProgress.Id || FindDeal(resumed.DealRow) is null)
                {
                    resumed = SynthesizeOfferFor(player, inProgress, stepsRemaining: 4, totalSteps: 4, skippedLast: false, lastFamily: 0, Random.Shared);
                    if (resumed is not null) SaveDealState(player, resumed);
                }
                await Send(player,
                    InstanceChat.ChatLine("Finish or take your current Rog craft before starting another."),
                    "0x0017 Rog deal already in progress");
                if (resumed is not null)
                    await SendOfferAsync(player, resumed, isNewOffer: false);
                return true;
            }

            if (!active.Offers.TryGetValue(offerId, out var slot)) return true;
            var bought = slot.InvItem.Item;

            // Verify Order Artifact affordability before mutating anything.
            if (bought.Price is { Count: > 0 } prices)
            {
                foreach (var (currencyHash, cost) in prices)
                {
                    if (ExpeditionLocker.AvailableCurrency(player, currencyHash) < cost)
                    {
                        string name = catalog.ByHash(currencyHash)?.Name ?? "Order Artifacts";
                        await Send(player,
                            InstanceChat.ChatLine($"Not enough {name} (need {cost})."),
                            "0x0017 Rog start deal insufficient artifacts");
                        return true;
                    }
                }
            }

            Item dealItem = bought with { Price = [] };
            var receipt = new ExpeditionLocker.SpendReceipt();
            if (bought.Price is { Count: > 0 } toMigrate && toMigrate.Any(p => ExpeditionLocker.IsArtifact(p.TypeHash)))
                ExpeditionLocker.ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

            InventoryItem? placed = null;
            DealState? firstOffer = null;
            bool insufficient = false, alreadySold = false;
            int totalSteps = Random.Shared.Next(5, 11);

            Saves.Atomically(() =>
            {
                if (items.Items(ExpeditionLocker.DealRow).Count > 0) return;
                if (!ExpeditionVendor.PersistHasOffer(player, ExpeditionVendor.VendorKind.Rog, slot.Offer.Token))
                {
                    alreadySold = true;
                    return;
                }
                if (bought.Price is { Count: > 0 } toPay && !ExpeditionLocker.TrySpendInTransaction(player, toPay, receipt))
                {
                    insufficient = true;
                    return;
                }
                placed = items.Add(ExpeditionLocker.DealRow, 0, 0, dealItem)
                    ?? throw new InvalidOperationException("Rog deal could not place item into ExpeditionDeal1 (row 42).");
                if (!ExpeditionVendor.PersistRemoveOffer(player, ExpeditionVendor.VendorKind.Rog, slot.Offer.Token))
                    throw new InvalidOperationException($"Rog deal could not remove persisted offer {slot.Offer.Token}.");
                firstOffer = SynthesizeOfferFor(player, placed, totalSteps, totalSteps, skippedLast: false, lastFamily: 0, Random.Shared);
                if (firstOffer is not null)
                    SaveDealState(player, firstOffer);
            });

            if (alreadySold)
            {
                active.Offers.Remove(offerId);
                await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                await ExpeditionVendor.SafeSendAsync(player,
                    InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                    $"0x00bf Rog shop remove stale offer {offerId}");
                return true;
            }
            if (insufficient || placed is null)
            {
                await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                await Send(player,
                    InstanceChat.ChatLine("Unable to start Rog craft: insufficient Order Artifacts."),
                    "0x0017 Rog start deal payment failed");
                return true;
            }

            active.Offers.Remove(offerId);

            try
            {
                await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
                await Send(player,
                    InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                    $"0x00bf Rog shop remove started deal offer {offerId}");
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(ExpeditionLocker.DealRow),
                        items.NextRevision(ExpeditionLocker.DealRow), [], [placed]),
                    $"0x00bf ExpeditionDeal1 (row 42): place Rog craft item {placed.Id}");

                if (firstOffer is not null)
                    await SendOfferAsync(player, firstOffer, isNewOffer: true);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            return true;
        }
        finally
        {
            if (rogHeld) rogGate.Release();
            active.Gate.Release();
        }
    }

    /// <summary>Handles C→S <c>0x00da</c> (<c>RogDealDecision</c>: action 0 = Take, 1 = Upgrade / Upgrade &amp; Take,
    /// 2 = Skip).</summary>
    public static async Task<bool> HandleDealDecisionAsync(Player player, byte[] bytes)
    {
        EnsureLoaded();
        if (!ExpeditionVendor.CanTransact(player) || ExpeditionVendor.GetActiveShop(player)?.Kind != ExpeditionVendor.VendorKind.Rog)
            return false;
        if (!InstanceExpedition.TryReadRogDealDecision(bytes, out byte action, out _)) return false;

        var gate = GateOf(player);
        await gate.WaitAsync();
        try
        {
            if (!ExpeditionVendor.CanTransact(player) || ExpeditionVendor.GetActiveShop(player)?.Kind != ExpeditionVendor.VendorKind.Rog)
                return false;
            var items = ItemsOf(player);
            var catalog = ItemsFor(player);
            var rolls = RollsFor(player);
            var uniques = UniquesFor(player);
            var live = items.Items(ExpeditionLocker.DealRow).FirstOrDefault();
            if (live is null)
            {
                ClearDealState(player);
                return false;
            }

            var state = LoadDealState(player);
            bool synthesized = false;
            if (state is null || state.ItemId != live.Id || FindDeal(state.DealRow) is null)
            {
                state = SynthesizeOfferFor(player, live, stepsRemaining: 1, totalSteps: 1, skippedLast: false, lastFamily: 0, Random.Shared);
                if (state is not null) SaveDealState(player, state);
                synthesized = true;
            }
            // Never silently charge/apply an unseen freshly synthesized offer; present it first (still allow Take).
            if (synthesized && action != InstanceExpedition.RogActionTake)
            {
                if (state is not null)
                    await SendOfferAsync(player, state, isNewOffer: false);
                return true;
            }

            switch (action)
            {
                case InstanceExpedition.RogActionTake:
                {
                    InventoryItem? moved = null;
                    byte destRow = PlayerInventories.MainInventory;
                    bool noRoom = false;

                    Saves.Atomically(() =>
                    {
                        var current = items.Items(ExpeditionLocker.DealRow).FirstOrDefault(i => i.Id == live.Id);
                        if (current is null) return;
                        var destCell = ExpeditionVendor.FindInventoryCell(player, current.Item);
                        if (destCell is not { } dest)
                        {
                            noRoom = true;
                            return;
                        }
                        destRow = dest.Row;
                        if (items.Remove(ExpeditionLocker.DealRow, current.Id) is not { } taken) return;
                        moved = items.Put(destRow, taken with { X = dest.X, Y = dest.Y });
                        ClearDealState(player);
                    });

                    if (noRoom)
                    {
                        await Send(player, InstanceItems.InventoryFull(), "0x0117 Rog take item inventory full");
                        await Send(player,
                            InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                            "0x0017 Rog take item inventory full");
                        if (state is not null)
                            await SendOfferAsync(player, state, isNewOffer: false);
                        return true;
                    }
                    if (moved is null) return true;

                    await Send(player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(ExpeditionLocker.DealRow),
                            items.NextRevision(ExpeditionLocker.DealRow), [live.Id], []),
                        $"0x00bf ExpeditionDeal1 (row 42): remove taken item {live.Id}");
                    await Send(player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(destRow),
                            items.NextRevision(destRow), [], [moved]),
                        $"0x00bf inventory {PlayerInventories.InventoryId(destRow)}: receive Rog item {moved.Id}");
                    return true;
                }

                case InstanceExpedition.RogActionUpgrade:
                {
                    if (state is null || FindDeal(state.DealRow) is not { } deal) return true;
                    if (catalog.ByHash(live.Item.TypeHash) is not { Supported: true } baseType) return true;

                    if (state.CurrentCost > 0 && ExpeditionLocker.AvailableCurrency(player, state.CurrencyHash) < state.CurrentCost)
                    {
                        string currencyName = catalog.ByHash(state.CurrencyHash)?.Name ?? "Order Artifacts";
                        await Send(player,
                            InstanceChat.ChatLine($"Not enough {currencyName} (need {state.CurrentCost})."),
                            "0x0017 Rog upgrade insufficient artifacts");
                        await SendOfferAsync(player, state, isNewOffer: false);
                        return true;
                    }

                    Item upgraded = ApplyDeal(live.Item, baseType, deal, catalog, rolls, uniques, Random.Shared);
                    var receipt = new ExpeditionLocker.SpendReceipt();
                    if (state.CurrentCost > 0 && ExpeditionLocker.IsArtifact(state.CurrencyHash))
                        ExpeditionLocker.ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

                    if (state.IsFinalCraft || upgraded.Corrupted)
                    {
                        // Final craft ("Upgrade & Take") or corruption locks further crafting -> move directly to player inventory!
                        InventoryItem? delivered = null;
                        byte destRow = PlayerInventories.MainInventory;
                        bool noRoom = false, insufficient = false;

                        Saves.Atomically(() =>
                        {
                            var current = items.Items(ExpeditionLocker.DealRow).FirstOrDefault(i => i.Id == live.Id);
                            if (current is null) return;
                            var destCell = ExpeditionVendor.FindInventoryCell(player, upgraded);
                            if (destCell is not { } dest)
                            {
                                noRoom = true;
                                return;
                            }
                            destRow = dest.Row;
                            if (state.CurrentCost > 0 && !ExpeditionLocker.TrySpendInTransaction(player, [(state.CurrencyHash, state.CurrentCost)], receipt))
                            {
                                insufficient = true;
                                return;
                            }
                            if (items.Remove(ExpeditionLocker.DealRow, current.Id) is null)
                                throw new InvalidOperationException($"Rog final craft lost item {current.Id} in ExpeditionDeal1 (row 42).");
                            delivered = items.Add(destRow, dest.X, dest.Y, upgraded)
                                ?? throw new InvalidOperationException($"Rog final craft could not place item into row {destRow}.");
                            ClearDealState(player);
                        });

                        if (noRoom)
                        {
                            await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                            await Send(player, InstanceItems.InventoryFull(), "0x0117 Rog final upgrade inventory full");
                            await Send(player,
                                InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                                "0x0017 Rog final upgrade inventory full");
                            await SendOfferAsync(player, state, isNewOffer: false);
                            return true;
                        }
                        if (insufficient || delivered is null)
                        {
                            await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                            await Send(player,
                                InstanceChat.ChatLine("Unable to apply Rog craft: insufficient Order Artifacts."),
                                "0x0017 Rog final upgrade payment failed");
                            await SendOfferAsync(player, state, isNewOffer: false);
                            return true;
                        }

                        await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
                        await Send(player,
                            InstanceItems.InventoryChange(PlayerInventories.InventoryId(ExpeditionLocker.DealRow),
                                items.NextRevision(ExpeditionLocker.DealRow), [live.Id], []),
                            $"0x00bf ExpeditionDeal1 (row 42): final craft removed item {live.Id}");
                        await Send(player,
                            InstanceItems.InventoryChange(PlayerInventories.InventoryId(destRow),
                                items.NextRevision(destRow), [], [delivered]),
                            $"0x00bf inventory {PlayerInventories.InventoryId(destRow)}: receive final Rog item {delivered.Id}");
                        return true;
                    }
                    else
                    {
                        InventoryItem? replaced = null;
                        DealState? nextState = null;
                        bool insufficient = false;
                        int nextSteps = Math.Max(1, state.StepsRemaining - 1);

                        Saves.Atomically(() =>
                        {
                            var current = items.Items(ExpeditionLocker.DealRow).FirstOrDefault(i => i.Id == live.Id);
                            if (current is null) return;
                            if (state.CurrentCost > 0 && !ExpeditionLocker.TrySpendInTransaction(player, [(state.CurrencyHash, state.CurrentCost)], receipt))
                            {
                                insufficient = true;
                                return;
                            }
                            if (items.Remove(ExpeditionLocker.DealRow, current.Id) is null)
                                throw new InvalidOperationException($"Rog upgrade lost item {current.Id} in ExpeditionDeal1 (row 42).");
                            replaced = items.Add(ExpeditionLocker.DealRow, 0, 0, upgraded)
                                ?? throw new InvalidOperationException("Rog upgrade could not update item in ExpeditionDeal1 (row 42).");
                            nextState = SynthesizeOfferFor(player, replaced, nextSteps, state.TotalSteps,
                                skippedLast: false, lastFamily: deal.DealFamily, Random.Shared);
                            if (nextState is not null)
                                SaveDealState(player, nextState);
                            else
                                ClearDealState(player);
                        });

                        if (insufficient || replaced is null)
                        {
                            await ExpeditionVendor.FlushMigratedAsync(player, receipt);
                            await Send(player,
                                InstanceChat.ChatLine("Unable to apply Rog craft: insufficient Order Artifacts."),
                                "0x0017 Rog upgrade payment failed");
                            await SendOfferAsync(player, state, isNewOffer: false);
                            return true;
                        }

                        await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
                        await Send(player,
                            InstanceItems.InventoryChange(PlayerInventories.InventoryId(ExpeditionLocker.DealRow),
                                items.NextRevision(ExpeditionLocker.DealRow), [live.Id], [replaced]),
                            $"0x00bf ExpeditionDeal1 (row 42): upgraded {live.Id} -> {replaced.Id} via {deal.Function}");
                        if (nextState is not null)
                            await SendOfferAsync(player, nextState, isNewOffer: true);
                        return true;
                    }
                }

                case InstanceExpedition.RogActionSkip:
                {
                    if (state is null) return true;
                    if (state.IsFinalCraft)
                    {
                        await Send(player,
                            InstanceChat.ChatLine("You can't skip the last craft."),
                            "0x0017 Rog skip refused (last craft)");
                        await SendOfferAsync(player, state, isNewOffer: false);
                        return true;
                    }
                    if (!state.CanSkip || state.SkippedLast)
                    {
                        await Send(player,
                            InstanceChat.ChatLine("You can't skip two consecutive crafts."),
                            "0x0017 Rog skip refused (consecutive skip)");
                        await SendOfferAsync(player, state, isNewOffer: false);
                        return true;
                    }

                    int nextSteps = Math.Max(1, state.StepsRemaining - 1);
                    int skippedFamily = FindDeal(state.DealRow)?.DealFamily ?? state.LastFamily;
                    var nextState = SynthesizeOfferFor(player, live, nextSteps, state.TotalSteps,
                        skippedLast: true, lastFamily: skippedFamily, Random.Shared);
                    if (nextState is null)
                    {
                        await SendOfferAsync(player, state, isNewOffer: false);
                        return true;
                    }
                    SaveDealState(player, nextState);
                    await SendOfferAsync(player, nextState, isNewOffer: true);
                    return true;
                }

                default:
                    return true;
            }
        }
        finally { gate.Release(); }
    }

    static DealSpec? FindDeal(byte row)
    {
        EnsureLoaded();
        for (int i = 0; i < _deals.Count; i++)
            if (_deals[i].Row == row) return _deals[i];
        return null;
    }

    static DealState? SynthesizeOfferFor(Player player, InventoryItem invItem, int stepsRemaining, int totalSteps,
        bool skippedLast, int lastFamily, Random rng)
    {
        EnsureLoaded();
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var orderArtifacts = pools.Artifacts[(int)ExpeditionVendor.VendorKind.Rog];
        if (catalog.ByHash(invItem.Item.TypeHash) is not { Supported: true } baseType) return null;

        bool isFinal = stepsRemaining <= 1;
        var picked = PickNextDeal(invItem.Item, baseType, catalog, rolls, isFinal, lastFamily, rng);
        if (picked is null) return null;

        var (tier, baseCost) = PriceDealOffer(picked, invItem.Item, rng);
        var art = orderArtifacts[Math.Clamp(tier, 0, orderArtifacts.Length - 1)]
            ?? orderArtifacts.FirstOrDefault(a => a is not null);
        uint currencyHash = art?.Hash ?? 0;
        ushort cost = skippedLast
            ? (ushort)Math.Min(ushort.MaxValue, (baseCost * 3 + 1) / 2)
            : baseCost;
        bool canSkip = !isFinal && !skippedLast;

        return new DealState(
            ItemId: invItem.Id,
            CurrencyHash: currencyHash,
            BaseCost: baseCost,
            CurrentCost: cost,
            DealRow: picked.Row,
            StepsRemaining: Math.Max(1, stepsRemaining),
            TotalSteps: Math.Max(1, totalSteps),
            CanSkip: canSkip,
            SkippedLast: skippedLast,
            LastFamily: picked.DealFamily);
    }

    static DealSpec? PickNextDeal(Item item, ItemCatalog.BaseType type, ItemCatalog catalog, ItemRolls rolls,
        bool isFinalStep, int lastFamily, Random rng)
    {
        EnsureLoaded();
        if (_deals.Count == 0) return null;

        // If the item is still Magic, always offer "Add a Modifier and make Rare" (row 81) first so the rest of the
        // Rog crafting chain operates on a Rare item.
        if (item.Rarity == ItemRarity.Magic)
        {
            var magicUpgrade = _deals.FirstOrDefault(d => d.Function == "add_mod_to_magic_making_rare");
            if (magicUpgrade is not null && CanOfferDeal(item, type, magicUpgrade, catalog, rolls, isFinalStep))
                return magicUpgrade;
        }

        // Occasional Vaal corruption offer on the final step (~12% chance when eligible).
        if (isFinalStep && rng.Next(100) < 12)
        {
            var vaal = _deals.FirstOrDefault(d => d.Function == "use_x_vaal");
            if (vaal is not null && CanOfferDeal(item, type, vaal, catalog, rolls, isFinalStep: true))
                return vaal;
        }

        var eligible = new List<DealSpec>();
        bool? hasUpgradable = null;
        var deals = _deals;
        for (int i = 0; i < deals.Count; i++)
        {
            var d = deals[i];
            if (d.Function == "use_x_vaal") continue; // Handled above with low final-step rate.
            if (d.Function == "upgrade_X_mods_to_max_tier")
            {
                hasUpgradable ??= CanOfferDeal(item, type, d, catalog, rolls, isFinalStep);
                if (hasUpgradable.Value) eligible.Add(d);
                continue;
            }
            if (CanOfferDeal(item, type, d, catalog, rolls, isFinalStep))
                eligible.Add(d);
        }
        if (eligible.Count == 0)
            return null;

        // Prefer a different DealFamily than the immediately preceding step.
        var varied = eligible.Where(d => d.DealFamily != lastFamily).ToList();
        var source = varied.Count > 0 ? varied : eligible;

        // Deduplicate by (Function, Arguments) so duplicate rows in ExpeditionDeals.dat don't skew selection heavily.
        var byFamily = source.GroupBy(d => d.DealFamily).ToArray();
        var chosenGroup = byFamily[rng.Next(byFamily.Length)].ToArray();
        return chosenGroup[rng.Next(chosenGroup.Length)];
    }

    static (int Tier, ushort BaseCost) PriceDealOffer(DealSpec deal, Item item, Random rng)
    {
        int ilvl = Math.Clamp((int)item.ItemLevel, 1, 86);
        double levelScale = ilvl < 50 ? 0.65 : ilvl < 75 ? 0.85 : 1.0;

        (int tier, int min, int max) = deal.Function switch
        {
            "add_mod_to_magic_making_rare" => (0, 12, 26),
            "remove_X_lowest_level_mods" => (0, 18, 42),
            "remove_affixes_of_type" => (1, 20, 45),
            "set_quality" => (0, 16, 35),
            "add_random_quality_type" => (1, 22, 48),
            "apply_random_anointment" => (2, 24, 52),
            "reroll_mods_lucky" => ParseIntAfter(deal.Arguments, "count", 1) >= 5 ? (2, 22, 48)
                : ParseIntAfter(deal.Arguments, "count", 1) >= 3 ? (1, 18, 40) : (0, 12, 28),
            "reroll_affixes_highest_of_X" => ParseIntAfter(deal.Arguments, "count", 1) >= 10 ? (2, 34, 72)
                : ParseIntAfter(deal.Arguments, "count", 1) >= 6 ? (1, 26, 56) : (1, 16, 38),
            "add_mod_to_rare_highest_of_X" => ParseTrailingInt(deal.Arguments, 1) >= 5 ? (2, 28, 60)
                : ParseTrailingInt(deal.Arguments, 1) >= 3 ? (1, 20, 46) : (0, 15, 34),
            "fill_mods_on_rare" => (2, 26, 58),
            "upgrade_X_mods_to_max_tier" => deal.Arguments.Contains("only_one_tier", StringComparison.Ordinal)
                ? (ParseLeadingInt(deal.Arguments, 1) >= 4 ? (2, 32, 68) : (1, 20, 48))
                : (ParseLeadingInt(deal.Arguments, 1) >= 6 ? (3, 45, 95) : (2, 35, 78)),
            "use_x_jeweller" => ParseLeadingInt(deal.Arguments, 10) >= 100 ? (3, 35, 75)
                : ParseLeadingInt(deal.Arguments, 10) >= 30 ? (2, 24, 55) : (1, 16, 38),
            "use_x_fuse" => ParseLeadingInt(deal.Arguments, 10) >= 100 ? (3, 45, 95)
                : ParseLeadingInt(deal.Arguments, 10) >= 30 ? (2, 30, 68) : (1, 20, 46),
            "add_random_influence_to_type" => (3, 45, 95),
            "use_x_vaal" => (3, 35, 80),
            _ => (1, 18, 40),
        };

        int raw = (int)Math.Round(rng.Next(min, max + 1) * levelScale);
        return (tier, (ushort)Math.Clamp(raw, 5, ushort.MaxValue));
    }

    /// <summary>Determines whether <paramref name="deal"/> can validly be offered for <paramref name="item"/>.</summary>
    public static bool CanOfferDeal(Item item, ItemCatalog.BaseType type, DealSpec deal,
        ItemCatalog catalog, ItemRolls rolls, bool isFinalStep)
    {
        if (type.Unmodifiable || item.Corrupted || item.Mirrored || item.Vestigial || item.Rarity == ItemRarity.Unique)
            return false;

        var mods = catalog.Mods;
        var max = rolls.RareMaxAffixes(item);
        int prefixes = CountExplicits(item, mods, ItemRolls.Prefix);
        int suffixes = CountExplicits(item, mods, ItemRolls.Suffix);
        int totalExplicits = prefixes + suffixes;

        switch (deal.Function)
        {
            case "apply_random_incubator":
                // Incubators are retired in 3.29 (PR #1949 parity) and have no wire component; never offer randomly.
                return false;

            case "add_mod_to_magic_making_rare":
                return item.Rarity == ItemRarity.Magic;

            case "reroll_affixes_highest_of_X":
            {
                if (item.Rarity != ItemRarity.Rare) return false;
                bool wantPrefix = deal.Arguments.Contains("prefix", StringComparison.Ordinal);
                bool restrict = deal.Arguments.Contains("restrict", StringComparison.Ordinal);
                int genType = wantPrefix ? ItemRolls.Prefix : ItemRolls.Suffix;
                int openSide = CountUnprotectedExplicits(item, mods, genType);
                if (restrict && openSide == 0) return false;
                return rolls.Pool(type, item).Any(p => p.Mod.GenerationType == genType && p.Weight > 0);
            }

            case "reroll_mods_lucky":
            {
                if (deal.Arguments.Contains("implicit", StringComparison.Ordinal))
                    return item.Mods.Any(m => m.Section == ModSection.Implicit && HasRollableRange(m, mods));
                bool wantPrefix = deal.Arguments.Contains("prefix", StringComparison.Ordinal);
                bool wantSuffix = deal.Arguments.Contains("suffix", StringComparison.Ordinal);
                return item.Mods.Any(m => m.Section == ModSection.Explicit
                    && mods.ByHash(m.Hash) is { } row
                    && ((wantPrefix && row.GenerationType == ItemRolls.Prefix) || (wantSuffix && row.GenerationType == ItemRolls.Suffix))
                    && HasRollableRange(m, mods));
            }

            case "upgrade_X_mods_to_max_tier":
            {
                if (item.Rarity != ItemRarity.Rare || totalExplicits == 0) return false;
                return FindUpgradableExplicits(item, mods, rolls.Pool(type, item)).Count > 0;
            }

            case "remove_X_lowest_level_mods":
            {
                if (item.Rarity != ItemRarity.Rare) return false;
                int removeCount = ParseLeadingInt(deal.Arguments, 1);
                return UnprotectedExplicitIndices(item).Count >= removeCount + 1;
            }

            case "add_mod_to_rare_highest_of_X":
            {
                if (item.Rarity != ItemRarity.Rare) return false;
                bool wantPrefix = deal.Arguments.Contains("prefix", StringComparison.Ordinal);
                if (wantPrefix ? prefixes >= max.Prefix : suffixes >= max.Suffix) return false;
                int genType = wantPrefix ? ItemRolls.Prefix : ItemRolls.Suffix;
                return rolls.AffixesToAdd(item, max, respectMetamods: false).Any(p => p.Mod.GenerationType == genType);
            }

            case "fill_mods_on_rare":
                return item.Rarity == ItemRarity.Rare && totalExplicits < max.Prefix + max.Suffix
                    && rolls.AffixesToAdd(item, max, respectMetamods: false).Count > 0;

            case "remove_affixes_of_type":
            {
                if (item.Rarity != ItemRarity.Rare) return false;
                bool wantPrefix = deal.Arguments.Contains("prefix", StringComparison.Ordinal);
                int side = CountUnprotectedExplicits(item, mods, wantPrefix ? ItemRolls.Prefix : ItemRolls.Suffix);
                int other = wantPrefix ? suffixes : prefixes;
                return side > 0 && other > 0;
            }

            case "use_x_jeweller":
            {
                int maxSockets = CurrencyEffects.MaximumSockets(item, type);
                return maxSockets >= 2 && item.Sockets.Count < maxSockets && item.Sockets.All(s => s.Gem is null);
            }

            case "use_x_fuse":
            {
                if (item.Sockets.Count < 2 || item.Sockets.Any(s => s.Gem is not null)) return false;
                int ordinary = item.Sockets.Count(s => s.Colour != SocketColour.Abyss);
                if (ordinary < 2) return false;
                int largest = item.Links is { Count: > 0 } ? item.Links.Max() : 1;
                return largest < ordinary;
            }

            case "set_quality":
            {
                int target = ParseLeadingInt(deal.Arguments, 20);
                bool canQuality = item.Components.Contains("Quality") || CurrencyEffects.IsJewellery(type);
                return canQuality && item.Quality < target;
            }

            case "add_random_quality_type":
                return CurrencyEffects.IsJewellery(type) && catalog.JewelleryCatalystTypes.Count > 0;

            case "apply_random_anointment":
            {
                EnsureLoaded();
                if (_anointGraphIds.Length == 0 || mods.ById(ItemAnoints.GrantedPassiveModIds[0]) is null) return false;
                // Talismans cannot be anointed (client BlightCraftingUIInfo), matching BlightAnointing.IsUniqueOrAmulet.
                // Also reject any legacy item still carrying a TalismanEnchant so the deal never leaves both enchants.
                if (IsTalismanAmulet(type) || HasTalismanEnchant(item, mods)) return false;
                // Unlike Cassia's window, Rog's deal does not require the item to be identified; existing anoint enchant
                // mods are still read by ItemAnoints.Read, and an older Random Anointment mod is replaced on apply.
                bool canAnoint = type.Class == "Amulet" || ItemAnoints.HasCanBeAnointed(item, mods);
                return canAnoint && ItemAnoints.Read(item, mods).Count == 0;
            }

            case "add_random_influence_to_type":
                return item.Influences == ItemInfluence.None && !item.Synthesised && MatchesInfluenceClassList(type.Class, deal.Arguments);

            case "use_x_vaal":
                return isFinalStep && type.CanBeCorrupted && !item.Corrupted;

            default:
                return false;
        }
    }

    /// <summary>Executes any of the 16 <c>ExpeditionDeals.dat</c> crafting functions on <paramref name="item"/> and
    /// returns the updated item.</summary>
    public static Item ApplyDeal(Item item, ItemCatalog.BaseType type, DealSpec deal,
        ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques, Random rng)
    {
        EnsureLoaded();
        return deal.Function switch
        {
            "reroll_affixes_highest_of_X" => ApplyRerollAffixesHighestOfX(item, type, deal.Arguments, catalog, rolls, rng),
            "reroll_mods_lucky" => ApplyRerollModsLucky(item, deal.Arguments, catalog.Mods, rng),
            "upgrade_X_mods_to_max_tier" => ApplyUpgradeModTiers(item, type, deal.Arguments, catalog, rolls, rng),
            "remove_X_lowest_level_mods" => ApplyRemoveLowestLevelMods(item, deal.Arguments, catalog.Mods, rng),
            "add_mod_to_rare_highest_of_X" => ApplyAddModHighestOfX(item, deal.Arguments, catalog, rolls, rng),
            "fill_mods_on_rare" => ApplyFillModsOnRare(item, rolls, rng),
            "remove_affixes_of_type" => ApplyRemoveAffixesOfType(item, deal.Arguments, catalog.Mods),
            "use_x_jeweller" => ApplyUseXJeweller(item, type, deal.Arguments, catalog, rng),
            "use_x_fuse" => ApplyUseXFuse(item, type, deal.Arguments, rng),
            "set_quality" => ApplySetQuality(item, type, deal.Arguments, catalog, rng),
            "add_random_quality_type" => ApplyRandomQualityType(item, type, catalog, rng),
            "apply_random_anointment" => ApplyRandomAnointment(item, type, catalog.Mods, rng),
            "add_random_influence_to_type" => ApplyRandomInfluence(item, type, deal.Arguments, rng),
            "use_x_vaal" => ApplyUseXVaal(item, type, catalog, rolls, uniques, rng),
            "add_mod_to_magic_making_rare" => ApplyMagicToRare(item, type, rolls, rng),
            "apply_random_incubator" => ApplyRandomIncubator(item, catalog, rng),
            _ => item,
        };
    }

    // --- All 16 ExpeditionDeals crafting function implementations ---

    static Item ApplyRerollAffixesHighestOfX(Item item, ItemCatalog.BaseType type, string args,
        ItemCatalog catalog, ItemRolls rolls, Random rng)
    {
        var mods = catalog.Mods;
        bool wantPrefix = args.Contains("prefix", StringComparison.Ordinal);
        bool restrict = args.Contains("restrict", StringComparison.Ordinal);
        int trials = Math.Max(1, ParseIntAfter(args, "count", 1));
        int targetGen = wantPrefix ? ItemRolls.Prefix : ItemRolls.Suffix;
        var max = rolls.RareMaxAffixes(item);
        int sideCap = wantPrefix ? max.Prefix : max.Suffix;

        var fractured = item.FracturedIndexes();
        int existingUnprotectedSide = 0;
        var kept = new List<ItemMod>(item.Mods.Count);
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var m = item.Mods[i];
            bool drop = m.Section == ModSection.Explicit
                && !fractured.Contains(i)
                && mods.ByHash(m.Hash) is { } row
                && row.GenerationType == targetGen;
            if (drop) existingUnprotectedSide++;
            else kept.Add(m);
        }

        int fixedFracturedOnSide = 0;
        for (int i = 0; i < kept.Count; i++)
        {
            if (kept[i].Section == ModSection.Explicit && mods.ByHash(kept[i].Hash) is { } km && km.GenerationType == targetGen)
                fixedFracturedOnSide++;
        }
        int slotsAvailable = Math.Max(0, sideCap - fixedFracturedOnSide);
        if (slotsAvailable == 0) return item;

        Item stripped = item with { Mods = kept };
        var retained = kept.Where(m => m.Section == ModSection.Explicit)
            .Select(m => mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        var basePool = rolls.Pool(type, stripped)
            .Where(p => p.Mod.GenerationType == targetGen && p.Weight > 0 && p.Mod.CanGenerateWith(type.Tags, retained))
            .ToList();
        if (basePool.Count == 0) return item;

        var keptFamilies = retained.SelectMany(m => m.Families).ToHashSet();

        List<ModCatalog.Mod>? bestSet = null;
        double bestScore = double.NegativeInfinity;

        for (int t = 0; t < trials; t++)
        {
            // Retail Rog roll count for one side: 1..slotsAvailable (with restrict: keep same count when >0).
            int wantCount = restrict && existingUnprotectedSide > 0
                ? Math.Clamp(existingUnprotectedSide, 1, slotsAvailable)
                : RollSideAffixCount(slotsAvailable, rng);
            var usedFamilies = new HashSet<int>(keptFamilies);
            var usedHashes = new HashSet<ushort>();
            var candidate = new List<ModCatalog.Mod>(wantCount);

            for (int c = 0; c < wantCount; c++)
            {
                var avail = basePool.Where(p => !usedHashes.Contains(p.Mod.Hash)
                    && !p.Mod.Families.Any(usedFamilies.Contains) && p.Mod.CanGenerateWith(type.Tags, candidate)).ToList();
                if (avail.Count == 0) break;
                var picked = PickWeightedMod(avail, rng);
                candidate.Add(picked);
                usedHashes.Add(picked.Hash);
                foreach (int f in picked.Families) usedFamilies.Add(f);
            }

            if (candidate.Count == 0) continue;
            // Score by total required mod level (highest tier sum wins) with slight preference for higher affix count.
            double score = candidate.Sum(m => m.Level) + candidate.Count * 10.0;
            if (score > bestScore)
            {
                bestScore = score;
                bestSet = candidate;
            }
        }

        if (bestSet is null || bestSet.Count == 0) return item;
        Item result = stripped;
        foreach (var mod in bestSet)
            result = rolls.AddExplicit(result, mod, rng);
        if (result.Rarity == ItemRarity.Rare && result.NameWords.Count == 0)
            result = result with { NameWords = rolls.RareName(type, rng) };
        return result;
    }

    static Item ApplyRerollModsLucky(Item item, string args, ModCatalog mods, Random rng)
    {
        bool implicitMode = args.Contains("implicit", StringComparison.Ordinal);
        bool wantPrefix = args.Contains("prefix", StringComparison.Ordinal);
        bool wantSuffix = args.Contains("suffix", StringComparison.Ordinal);
        bool single = args.Contains("single", StringComparison.Ordinal);
        int trials = Math.Max(1, ParseIntAfter(args, "count", 1));

        var indices = new List<int>();
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var m = item.Mods[i];
            if (mods.ByHash(m.Hash) is not { } row) continue;
            if (implicitMode)
            {
                if (m.Section == ModSection.Implicit) indices.Add(i);
            }
            else if (m.Section == ModSection.Explicit)
            {
                if ((wantPrefix && row.GenerationType == ItemRolls.Prefix)
                    || (wantSuffix && row.GenerationType == ItemRolls.Suffix))
                    indices.Add(i);
            }
        }
        if (indices.Count == 0) return item;

        if (single)
        {
            var rollable = indices.Where(i => HasRollableRange(item.Mods[i], mods)).ToList();
            var pickFrom = rollable.Count > 0 ? rollable : indices;
            indices = [pickFrom[rng.Next(pickFrom.Count)]];
        }

        var updated = item.Mods.ToList();
        foreach (int idx in indices)
        {
            var cur = updated[idx];
            if (mods.ByHash(cur.Hash) is not { } row) continue;
            ItemMod best = row.Roll(cur.Section, rng);
            double bestScore = RollQualityScore(best, row);
            for (int t = 1; t < trials; t++)
            {
                var next = row.Roll(cur.Section, rng);
                double score = RollQualityScore(next, row);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = next;
                }
            }
            updated[idx] = best;
        }
        return item with { Mods = updated };
    }

    static Item ApplyUpgradeModTiers(Item item, ItemCatalog.BaseType type, string args,
        ItemCatalog catalog, ItemRolls rolls, Random rng)
    {
        int count = Math.Max(1, ParseLeadingInt(args, 1));
        bool onlyOneTier = args.Contains("only_one_tier", StringComparison.Ordinal);
        var mods = catalog.Mods;
        var upgradable = FindUpgradableExplicits(item, mods, rolls.Pool(type, item));
        if (upgradable.Count == 0) return item;

        // Shuffle candidates and upgrade up to `count` distinct explicit mods.
        for (int i = upgradable.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (upgradable[i], upgradable[j]) = (upgradable[j], upgradable[i]);
        }

        var updated = item.Mods.ToList();
        int applied = 0;
        foreach (var (index, higherTiers) in upgradable)
        {
            if (applied >= count) break;
            var targetTier = onlyOneTier ? higherTiers[0] : higherTiers[^1];
            updated[index] = targetTier.Roll(ModSection.Explicit, rng);
            applied++;
        }
        return item with { Mods = updated };
    }

    static Item ApplyRemoveLowestLevelMods(Item item, string args, ModCatalog mods, Random rng)
    {
        int count = Math.Max(1, ParseLeadingInt(args, 1));
        var candidates = UnprotectedExplicitIndices(item)
            .Select(i => (Index: i, Level: mods.ByHash(item.Mods[i].Hash)?.Level ?? 0, Tie: rng.Next()))
            .OrderBy(c => c.Level)
            .ThenBy(c => c.Tie)
            .Take(count)
            .Select(c => c.Index)
            .ToHashSet();
        if (candidates.Count == 0) return item;
        return item with { Mods = [.. item.Mods.Where((_, i) => !candidates.Contains(i))] };
    }

    static Item ApplyAddModHighestOfX(Item item, string args, ItemCatalog catalog, ItemRolls rolls, Random rng)
    {
        bool wantPrefix = args.Contains("prefix", StringComparison.Ordinal);
        int trials = Math.Max(1, ParseTrailingInt(args, 1));
        int targetGen = wantPrefix ? ItemRolls.Prefix : ItemRolls.Suffix;
        var max = rolls.RareMaxAffixes(item);

        var pool = rolls.AffixesToAdd(item, max, respectMetamods: false)
            .Where(p => p.Mod.GenerationType == targetGen && p.Weight > 0)
            .ToList();
        if (pool.Count == 0) return item;

        ModCatalog.Mod best = PickWeightedMod(pool, rng);
        for (int t = 1; t < trials; t++)
        {
            var next = PickWeightedMod(pool, rng);
            if (next.Level > best.Level)
                best = next;
        }
        return rolls.AddExplicit(item, best, rng);
    }

    static Item ApplyFillModsOnRare(Item item, ItemRolls rolls, Random rng)
    {
        var max = rolls.RareMaxAffixes(item);
        Item current = item;
        int safety = max.Prefix + max.Suffix + 2;
        while (safety-- > 0 && rolls.AddAffix(current, max, rng, respectMetamods: false) is { } next)
            current = next;
        return current;
    }

    static Item ApplyRemoveAffixesOfType(Item item, string args, ModCatalog mods)
    {
        bool removePrefix = args.Contains("prefix", StringComparison.Ordinal);
        int targetGen = removePrefix ? ItemRolls.Prefix : ItemRolls.Suffix;
        var fractured = item.FracturedIndexes();
        var kept = new List<ItemMod>(item.Mods.Count);
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var m = item.Mods[i];
            bool drop = m.Section == ModSection.Explicit
                && !fractured.Contains(i)
                && mods.ByHash(m.Hash) is { } row
                && row.GenerationType == targetGen;
            if (!drop) kept.Add(m);
        }
        return item with { Mods = kept };
    }

    static Item ApplyUseXJeweller(Item item, ItemCatalog.BaseType type, string args, ItemCatalog catalog, Random rng)
    {
        int trials = Math.Max(1, ParseLeadingInt(args, 10));
        int max = CurrencyEffects.MaximumSockets(item, type);
        if (max == 0 || item.Sockets.Any(s => s.Gem is not null)) return item;

        var abyss = item.Sockets.Where(s => s.Colour == SocketColour.Abyss).ToArray();
        if (abyss.Length > 0 && ItemModStats.Local(item, catalog.Mods).ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets))
            return item;
        var ordinary = item.Sockets.Where(s => s.Colour != SocketColour.Abyss).ToArray();

        double qualityBonus = 1.0 + item.Quality / 100.0;
        int boostedMin = Math.Min(max, 5);
        (int Count, double Weight)[] choices =
        [
            .. new[] { (1, 50.0), (2, 120.0), (3, 100.0), (4, 30.0), (5, 5.0), (6, 1.0) }
                .Where(c => c.Item1 >= Math.Max(1, abyss.Length) && c.Item1 <= max)
                .Select(c => (c.Item1, c.Item1 >= boostedMin ? c.Item2 * qualityBonus : c.Item2)),
        ];
        if (choices.Length == 0) return item;
        double totalWeight = choices.Sum(c => c.Weight);

        int bestCount = 0;
        for (int t = 0; t < trials; t++)
        {
            double draw = rng.NextDouble() * totalWeight;
            int rolled = choices[^1].Count;
            foreach (var c in choices)
            {
                if (draw < c.Weight) { rolled = c.Count; break; }
                draw -= c.Weight;
            }
            if (rolled > bestCount) bestCount = rolled;
        }
        bestCount = Math.Max(bestCount, item.Sockets.Count);
        if (bestCount <= item.Sockets.Count && item.Sockets.Count > 0) return item;

        int ordinaryCount = Math.Max(0, bestCount - abyss.Length);
        var req = catalog.Requirements(type);
        var sockets = new List<ItemSocket>(bestCount);
        for (int i = 0; i < bestCount; i++)
        {
            bool isAbyss = i >= ordinaryCount;
            if (isAbyss) sockets.Add(abyss[i - ordinaryCount]);
            else if (i < ordinary.Length) sockets.Add(ordinary[i]);
            else sockets.Add(new(SocketColours.Roll(req, item.ItemLevel, item.Quality, rng)));
        }
        var links = new List<byte>(ItemCatalog.RollSocketLinks(ordinaryCount, rng));
        for (int i = 0; i < abyss.Length; i++) links.Add(1);
        return item with { Sockets = sockets, Links = links };
    }

    static Item ApplyUseXFuse(Item item, ItemCatalog.BaseType type, string args, Random rng)
    {
        int trials = Math.Max(1, ParseLeadingInt(args, 10));
        int count = item.Sockets.Count;
        if (count < 2 || count > 6 || count > CurrencyEffects.SocketCapacity(item, type)) return item;
        if (item.Sockets.Any(s => s.Gem is not null)) return item;

        double[] weights = [0, 500, 3500, 4500, 1400, 90, 10];
        int blockedEdges = 0;
        for (int edge = 0; edge < count - 1; edge++)
            if (item.Sockets[edge].Colour == SocketColour.Abyss || item.Sockets[edge + 1].Colour == SocketColour.Abyss)
                blockedEdges |= 1 << edge;

        var layouts = new List<byte[]>();
        int[] sizes = new int[7];
        for (int mask = 0; mask < (1 << (count - 1)); mask++)
        {
            if ((mask & blockedEdges) != 0) continue;
            var groups = new List<byte> { 1 };
            for (int edge = 0; edge < count - 1; edge++)
                if ((mask & (1 << edge)) != 0) groups[^1]++;
                else groups.Add(1);
            var layout = groups.ToArray();
            layouts.Add(layout);
            sizes[layout.Max()]++;
        }
        if (layouts.Count == 0) return item;

        double qualityBonus = 1.0 + item.Quality / 100.0;
        int boostedMinLink = Math.Min(count, 5);
        var weighted = layouts.Select(g =>
        {
            byte largest = g.Max();
            double w = weights[largest] / Math.Max(1, sizes[largest]);
            if (largest >= boostedMinLink) w *= qualityBonus;
            return (Links: g, Weight: w);
        }).ToArray();
        double totalWeight = weighted.Sum(c => c.Weight);

        byte[] best = item.Links is { Count: > 0 } existing ? [.. existing] : [.. Enumerable.Repeat((byte)1, count)];
        int bestScore = LinkLayoutScore(best);

        for (int t = 0; t < trials; t++)
        {
            double draw = rng.NextDouble() * totalWeight;
            byte[] picked = weighted[^1].Links;
            foreach (var c in weighted)
            {
                if (draw < c.Weight) { picked = c.Links; break; }
                draw -= c.Weight;
            }
            int score = LinkLayoutScore(picked);
            if (score > bestScore)
            {
                bestScore = score;
                best = picked;
            }
        }
        return item with { Links = best };
    }

    static Item ApplySetQuality(Item item, ItemCatalog.BaseType type, string args, ItemCatalog catalog, Random rng)
    {
        byte target = (byte)Math.Clamp(ParseLeadingInt(args, 20), 0, 30);
        if (CurrencyEffects.IsJewellery(type))
        {
            byte? altType = item.AlternateQualityType;
            if (altType is null && catalog.JewelleryCatalystTypes.Count > 0)
                altType = catalog.JewelleryCatalystTypes[rng.Next(catalog.JewelleryCatalystTypes.Count)];
            return item with
            {
                Quality = Math.Max(item.Quality, target),
                AlternateQualityType = altType,
            };
        }
        if (!item.Components.Contains("Quality")) return item;
        return item with { Quality = Math.Max(item.Quality, target) };
    }

    static Item ApplyRandomQualityType(Item item, ItemCatalog.BaseType type, ItemCatalog catalog, Random rng)
    {
        if (!CurrencyEffects.IsJewellery(type) || catalog.JewelleryCatalystTypes.Count == 0) return item;
        var choices = catalog.JewelleryCatalystTypes.Where(q => q != item.AlternateQualityType).ToArray();
        if (choices.Length == 0) choices = [.. catalog.JewelleryCatalystTypes];
        byte chosen = choices[rng.Next(choices.Length)];
        byte quality = Math.Max(item.Quality, (byte)rng.Next(10, 21));
        return item with { AlternateQualityType = chosen, Quality = quality };
    }

    static Item ApplyRandomAnointment(Item item, ItemCatalog.BaseType type, ModCatalog mods, Random rng)
    {
        EnsureLoaded();
        // Same class rule as BlightAnointing.IsUniqueOrAmulet (the Blight module is a separate assembly): Talismans
        // cannot be anointed, and an existing TalismanEnchant is never combined with a granted passive.
        if (IsTalismanAmulet(type) || HasTalismanEnchant(item, mods)) return item;
        if (_anointGraphIds.Length == 0) return item;
        if (mods.ById(ItemAnoints.GrantedPassiveModIds[0]) is not { } grantedMod) return item;
        ushort graphId = _anointGraphIds[rng.Next(_anointGraphIds.Length)];
        var kept = item.Mods.Where(m => !(m.Section == ModSection.Enchant && m.Hash == grantedMod.Hash)).ToList();
        kept.Add(new ItemMod(ModSection.Enchant, grantedMod.Hash, [graphId]));
        return item with { Mods = kept };
    }

    const string TalismanAmuletPrefix = "Metadata/Items/Amulets/Talismans/";

    static bool IsTalismanAmulet(ItemCatalog.BaseType type) =>
        type.Class == "Amulet" && type.Id.StartsWith(TalismanAmuletPrefix, StringComparison.Ordinal);

    static bool HasTalismanEnchant(Item item, ModCatalog mods) =>
        item.Mods.Any(m => m.Section == ModSection.Enchant && mods.ByHash(m.Hash) is { } mod
            && mod.Id.StartsWith("TalismanEnchant", StringComparison.Ordinal));

    static Item ApplyRandomInfluence(Item item, ItemCatalog.BaseType type, string args, Random rng)
    {
        if (item.Influences != ItemInfluence.None || item.Synthesised) return item;
        if (!string.IsNullOrWhiteSpace(args) && !MatchesInfluenceClassList(type.Class, args)) return item;
        var picked = AllInfluences[rng.Next(AllInfluences.Length)];
        return item with { Influences = picked };
    }

    static Item ApplyUseXVaal(Item item, ItemCatalog.BaseType type, ItemCatalog catalog,
        ItemRolls rolls, UniqueCatalog uniques, Random rng)
    {
        if (item.Corrupted || item.Mirrored) return item;
        // "Corrupt the item, with a high chance of receiving a Corrupted Implicit" (10 trials favoring implicit).
        var implicitPool = rolls.CorruptedImplicitPool(type, item.ItemLevel, null, item);
        if (implicitPool.Count > 0 && rng.Next(100) < 88)
        {
            if (rolls.RollCorruptedImplicit(type, item.ItemLevel, rng, null, item) is { } corruptedImp)
            {
                var kept = item.Mods.Where(m => m.Section != ModSection.Implicit).ToList();
                kept.Insert(0, corruptedImp);
                return item with { Corrupted = true, Identified = true, Mods = kept };
            }
        }
        if (VaalCorruption.Apply(catalog, rolls, uniques, maps: null, uniqueWeight: null, item, rng) is { } vaaled
            && !ReferenceEquals(vaaled, VaalCorruption.Destroyed))
            return vaaled with { Corrupted = true, Identified = true };
        return item with { Corrupted = true, Identified = true };
    }

    static Item ApplyMagicToRare(Item item, ItemCatalog.BaseType type, ItemRolls rolls, Random rng)
    {
        if (item.Rarity != ItemRarity.Magic) return item;
        var rare = item with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            NameWords = item.NameWords.Count > 0 ? item.NameWords : rolls.RareName(type, rng),
        };
        var max = rolls.RareMaxAffixes(rare);
        return rolls.AddAffix(rare, max, rng, respectMetamods: false) ?? rare;
    }

    static Item ApplyRandomIncubator(Item item, ItemCatalog catalog, Random rng) =>
        // 3.29 parity: Incubators are retired from drops and have no wire component; keep item valid & unchanged.
        item;

    // --- Rog stock generation ---

    /// <summary>Generates Rog's Order of the Chalice stock (13–16 items normal, 6–8 Ruthless, matching
    /// <c>ExpeditionNPCs</c> row 2): Rare (~75%) and Magic (~25%) weapons, armours (including Ward Armour bases!),
    /// shields, quivers, rings, amulets, and belts at character-appropriate item level.</summary>
    internal static List<Item> RollStock(Player player, int level, bool hardMode, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var vendorPools = ExpeditionVendor.PoolsFor(catalog);
        var artifacts = pools.Artifacts[(int)ExpeditionVendor.VendorKind.Rog];

        // ExpeditionNPCs row 2 (Dealer): 13..16 normal, 6..8 HardMode.
        int count = hardMode ? rng.Next(6, 9) : rng.Next(13, 17);
        int maxBaseLevel = Math.Clamp(level + 2, 1, 86);
        var eq = vendorPools.EquipmentWithWard.Where(t => t.DropLevel <= maxBaseLevel).ToArray();
        if (eq.Length == 0) eq = vendorPools.EquipmentWithWard;
        var ward = vendorPools.WardArmour.Where(t => t.DropLevel <= maxBaseLevel).ToArray();
        var result = new List<Item>(count);

        for (int i = 0; i < count && eq.Length > 0; i++)
        {
            // Give Ward Armour bases a healthy ~14% slot rate once level >= 24 so players reliably see Runic bases at Rog.
            var type = ward.Length > 0 && rng.Next(100) < 14
                ? ward[rng.Next(ward.Length)]
                : eq[rng.Next(eq.Length)];
            int itemLevel = Math.Clamp(level + rng.Next(0, 3), 1, 86);
            var (sockets, links) = catalog.DropSockets(type, itemLevel, rng);
            var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)itemLevel };
            var rarity = rng.Next(100) < 25 ? ItemRarity.Magic : ItemRarity.Rare;
            item = rolls.Roll(item, rarity, rng) with { Identified = true };

            int tier = type.DropLevel >= 68 ? 2 : type.DropLevel >= 45 ? 1 : 0;
            int cost = tier switch
            {
                0 => rng.Next(24, 65),
                1 => rng.Next(22, 58),
                _ => rng.Next(20, 52),
            };
            result.Add(ExpeditionVendor.Priced(artifacts, item, tier, cost));
        }

        return result;
    }

    // --- Shared crafting helpers ---

    static int CountExplicits(Item item, ModCatalog mods, int genType)
    {
        int count = 0;
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Explicit && mods.ByHash(item.Mods[i].Hash) is { } row && row.GenerationType == genType)
                count++;
        return count;
    }

    static List<int> UnprotectedExplicitIndices(Item item)
    {
        var fractured = item.FracturedIndexes();
        var list = new List<int>();
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Explicit && !fractured.Contains(i))
                list.Add(i);
        return list;
    }

    static int CountUnprotectedExplicits(Item item, ModCatalog mods, int genType)
    {
        var fractured = item.FracturedIndexes();
        int count = 0;
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Explicit && !fractured.Contains(i)
                && mods.ByHash(item.Mods[i].Hash) is { } row && row.GenerationType == genType)
                count++;
        return count;
    }

    static List<(int Index, List<ModCatalog.Mod> HigherTiers)> FindUpgradableExplicits(
        Item item, ModCatalog mods, IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool)
    {
        var fractured = item.FracturedIndexes();
        var result = new List<(int, List<ModCatalog.Mod>)>();
        for (int i = 0; i < item.Mods.Count; i++)
        {
            if (item.Mods[i].Section != ModSection.Explicit || fractured.Contains(i)) continue;
            if (mods.ByHash(item.Mods[i].Hash) is not { } cur) continue;
            if (cur.Families.Count == 0) continue;

            var higher = new List<ModCatalog.Mod>();
            for (int p = 0; p < pool.Count; p++)
            {
                var (cand, weight) = pool[p];
                if (weight <= 0 || cand.Domain != cur.Domain || cand.GenerationType != cur.GenerationType || cand.EssenceOnly)
                    continue;
                if (cand.Level <= cur.Level || cand.Level > item.ItemLevel || cand.MaxLevel < item.ItemLevel)
                    continue;
                if (!string.Equals(cand.ModType, cur.ModType, StringComparison.Ordinal))
                    continue;
                if (!SameFamilies(cand.Families, cur.Families))
                    continue;
                higher.Add(cand);
            }
            if (higher.Count > 0)
            {
                higher.Sort((a, b) => a.Level.CompareTo(b.Level));
                result.Add((i, higher));
            }
        }
        return result;
    }

    static bool SameFamilies(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    static bool HasRollableRange(ItemMod mod, ModCatalog mods)
    {
        if (mods.ByHash(mod.Hash) is not { } row) return false;
        for (int i = 0; i < row.Stats.Count; i++)
            if (row.Stats[i].Min != row.Stats[i].Max) return true;
        return false;
    }

    static double RollQualityScore(ItemMod rolled, ModCatalog.Mod row)
    {
        if (row.Stats.Count == 0) return 0;
        double sum = 0;
        int n = Math.Min(row.Stats.Count, rolled.Values.Count);
        for (int i = 0; i < n; i++)
        {
            int min = Math.Min(row.Stats[i].Min, row.Stats[i].Max);
            int max = Math.Max(row.Stats[i].Min, row.Stats[i].Max);
            sum += max == min ? 1.0 : (rolled.Values[i] - min) / (double)(max - min);
        }
        return sum / Math.Max(1, n);
    }

    static int RollSideAffixCount(int cap, Random rng)
    {
        if (cap <= 1) return 1;
        if (cap == 2) return rng.Next(100) < 55 ? 2 : 1;
        int r = rng.Next(100);
        return r < 20 ? 1 : r < 70 ? 2 : Math.Min(3, cap);
    }

    static ModCatalog.Mod PickWeightedMod(IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool, Random rng)
    {
        long total = 0;
        for (int i = 0; i < pool.Count; i++)
            if (pool[i].Weight > 0) total += pool[i].Weight;
        if (total <= 0) return pool[0].Mod;
        long pick = rng.NextInt64(total);
        for (int i = 0; i < pool.Count; i++)
        {
            int w = pool[i].Weight;
            if (w <= 0) continue;
            if (pick < w) return pool[i].Mod;
            pick -= w;
        }
        return pool[^1].Mod;
    }

    static int LinkLayoutScore(byte[] groups)
    {
        if (groups.Length == 0) return 0;
        byte max = groups.Max();
        int second = groups.Length > 1 ? groups.OrderDescending().Skip(1).First() : 0;
        return max * 100 + second * 10 - groups.Length;
    }

    static bool MatchesInfluenceClassList(string itemClass, string arguments)
    {
        string normalized = itemClass.Replace(' ', '_');
        foreach (var token in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (string.Equals(token, normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static int ParseLeadingInt(string args, int fallback)
    {
        var first = args.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(first, out int n) ? n : fallback;
    }

    static int ParseTrailingInt(string args, int fallback)
    {
        var last = args.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return int.TryParse(last, out int n) ? n : fallback;
    }

    static int ParseIntAfter(string args, string keyword, int fallback)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < parts.Length; i++)
            if (string.Equals(parts[i], keyword, StringComparison.OrdinalIgnoreCase) && int.TryParse(parts[i + 1], out int n))
                return n;
        return fallback;
    }
}
