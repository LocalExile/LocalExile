using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

static class DivinationFeature
{
    const string Owner = "Vendors.Divination";
    const byte Row = InstanceDivination.InventoryRow;
    static readonly Store<Player, Session> Sessions = new();
    sealed record Session(NpcDialogue Dialogue, SpawnedNpc Npc);

    internal static void Load(IModuleContext module)
    {
        GameEventOwners.Own(module.Manifest.Id, new Cleanup(() =>
        {
            foreach (var (player, _) in Sessions) Close(player);
            Sessions.Clear();
        }));
        GameEvents.NpcOption.Add(module.Manifest.Id, async talk =>
        {
            if (talk.Category != "TradeDivinationCards") return false;
            await Open(talk.Player);
            return true;
        });
        GameEvents.NpcTalk.Add(module.Manifest.Id, (player, _, _) =>
        {
            Close(player);
            return Task.FromResult(false);
        });
        GameEvents.NpcDialogueClosing.Add(module.Manifest.Id, player =>
        {
            Close(player);
            return Task.CompletedTask;
        });
        module.Lifetime.Own(GameEvents.RowHoldsItems.Add(module.Manifest.Id, (player, row) => row == Row && !Current(player)));
        GameEvents.InventoryPick.Add(module.Manifest.Id, (player, pick) =>
            Task.FromResult(pick.InventoryId == PlayerInventories.InventoryId(Row) && !Current(player)));
        GameEvents.InventoryPlace.Add(module.Manifest.Id, (player, place) =>
            Task.FromResult(place.InventoryId == PlayerInventories.InventoryId(Row) && !CanDeposit(player)));
        GameEvents.Packet(InstanceItems.ItemActionId).Add(module.Manifest.Id, (player, bytes) =>
        {
            var move = InstanceItems.ReadItemAction(bytes);
            return Task.FromResult(move.InventoryId == PlayerInventories.InventoryId(Row) && !CanDeposit(player));
        });
        GameEvents.Packet(InstanceDivination.TurnInId).Add(module.Manifest.Id, async (player, _) =>
        {
            if (TurnInWithCard(player) is var (changed, cardTypeHash))
            {
                await Send(player, InstanceDivination.TurnInEffect(cardTypeHash),
                    $"0x015c divination card turn-in effect 0x{cardTypeHash:x8}");
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(Row),
                    ItemsOf(player).NextRevision(Row), [changed.Id], [changed]), "divination card set exchanged");
                await AwardAchievementItem(player, "HandInFullSetDivinationCards");
            }
            return true;
        });
        GameEvents.Packet(InstanceDivination.MoveId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            foreach (var change in Move(player, InstanceDivination.ReadMove(bytes)))
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(change.Row),
                    ItemsOf(player).NextRevision(change.Row), change.Removed, change.Added), "NPC divination Ctrl click");
            return true;
        });
    }

    internal static bool Current(Player player)
    {
        lock (player.Npcs) return CurrentLocked(player);
    }

    // Move and turn-in hold the NPC lock across the save transaction, including this session check.
    static bool CurrentLocked(Player player) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0
        && player.Sale is null && player.Shop is null && player.Trade is null
        && player.ModuleWindow == Owner && Sessions.TryGetValue(player, out var session)
        && session.Dialogue.Current() && player.Npcs.TryGetValue(session.Dialogue.Id, out var npc)
        && ReferenceEquals(npc, session.Npc);

    static bool CanDeposit(Player player) => Current(player)
        && ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault() is { } held
        && ItemsFor(player).ByHash(held.Item.TypeHash)?.Class == "DivinationCard";

    static void Close(Player player)
    {
        lock (player.Npcs)
        {
            Sessions.Remove(player);
            if (player.ModuleWindow != Owner) return;
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
    }

    static uint VisualForNpc(int npcRow)
    {
        foreach (var row in GameServer.Core.ClientTables.TableOrEmpty("NPCDivinationWindowVisuals"))
            if (row.IntOrNull("NPC") == npcRow && row.IntOrNull("DivinationWindowVisual") is int visual and >= 0)
                return (uint)visual;
        return 0;
    }

    internal static async Task Open(Player player)
    {
        var dialogue = NpcDialogue.ForOption(player);
        SpawnedNpc? npc;
        NpcSale? sale;
        OpenShop? shop;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            npc = player.Npcs.GetValueOrDefault(dialogue.Id);
            (sale, shop) = (player.Sale, player.Shop);
        }
        if (npc is null || !Game.Npcs.TalksOf(npc.Npc).Any(t => t.Category == "TradeDivinationCards")) return;
        if (sale is not null)
            await VendorsFeature.CloseSale(player, accepted: false, expected: sale, continuing: dialogue);
        var session = new Session(dialogue, npc);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || player.Sale is not null || player.Trade is not null || player.Shop != shop
                || !ReferenceEquals(npc, player.Npcs.GetValueOrDefault(dialogue.Id))) return;
            player.Shop = null;
            global::Game.CloseBenchState(player);
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
            player.ModuleWindow = Owner;
            player.ModuleWindowAnchor = (Owner, npc.X, npc.Y);
            Sessions.AddOrUpdate(player, session);
        }
        uint visual = VisualForNpc(npc.Npc.Row);
        await Program.Send(player, InstanceDivination.Open(visual), $"open NPC divination window (visual {visual})",
            still: () =>
            {
                lock (player.Npcs)
                    return Sessions.TryGetValue(player, out var current) && ReferenceEquals(current, session) && CurrentLocked(player);
            });
    }

    static Task Send(Player player, byte[] packet, string label) =>
        Program.Send(player, packet, label);

    sealed class Cleanup(Action run) : IDisposable { public void Dispose() => run(); }

    internal sealed record Change(byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added);

    internal static IReadOnlyList<Change> Move(Player player, InstanceDivination.Move request)
    {
        // Worked out before the transaction: the check builds the character's stats under conn.Monsters, and that lock
        // comes before the save lock (Saves.cs), never inside it.
        bool expandedAllowed = !request.Expanded || request.IntoWindow && Game.ExpandedInventoryGranted(player);
        var items = ItemsOf(player);
        byte main = PlayerInventories.MainInventory;
        byte source = request.IntoWindow ? (request.Expanded ? PlayerInventories.ExpandedInventory : main) : Row;
        var prefClicked = items.Items(source).FirstOrDefault(i => i.Id == request.ItemId);
        var prefSlot = items.Items(Row).FirstOrDefault();
        (int Limit, int FullLimit)? clickedLimits = prefClicked is null ? null : PlayerInventories.ResolveStackLimits(prefClicked.Item, ShapeOf);
        (int Limit, int FullLimit)? slotLimits = prefSlot is null ? null : PlayerInventories.ResolveStackLimits(prefSlot.Item, ShapeOf);
        lock (player.Npcs)
            return Saves.Atomically(() => MoveLocked(player, request, expandedAllowed, prefClicked, clickedLimits, prefSlot, slotLimits));
    }

    static IReadOnlyList<Change> MoveLocked(Player player, InstanceDivination.Move request, bool expandedAllowed,
        InventoryItem? prefClicked, (int Limit, int FullLimit)? clickedLimits, InventoryItem? prefSlot, (int Limit, int FullLimit)? slotLimits)
    {
        if (!CurrentLocked(player) || !expandedAllowed) return [];
        var items = ItemsOf(player);
        byte main = PlayerInventories.MainInventory;
        byte source = request.IntoWindow ? (request.Expanded ? PlayerInventories.ExpandedInventory : main) : Row;
        // An item offered in a sale or trade cannot move: the inventory refuses to remove it, so a move that went on would
        // copy it. That holds for the clicked card and for whatever lies in the window's slot.
        var offered = items.Offered().Select(i => i.Id).ToHashSet();
        if (items.Items(PlayerInventories.Cursor).Count != 0 || offered.Contains(request.ItemId)
            || items.Items(Row).Any(i => offered.Contains(i.Id))
            || items.Items(source).FirstOrDefault(i => i.Id == request.ItemId) is not { } clicked) return [];
        if (prefClicked is null || clickedLimits is not { } clickedLimit
            || clicked.Item.TypeHash != prefClicked.Item.TypeHash
            || clicked.Item.Components.Contains("Stack") != prefClicked.Item.Components.Contains("Stack")) return [];
        byte[] rows = [main, Row, PlayerInventories.ExpandedInventory];
        var before = rows.ToDictionary(r => r, items.Items);
        if (request.IntoWindow)
        {
            if (ItemsFor(player).ByHash(clicked.Item.TypeHash) is not { Class: "DivinationCard" } type
                || clicked.Item.StackSize < 1 || clicked.Item.StackSize > type.MaxStack) return [];
            var existing = items.Items(Row);
            if (existing.Count > 1) return [];
            if (existing.FirstOrDefault() is { } slot)
            {
                if (ItemsFor(player).ByHash(slot.Item.TypeHash)?.Class == "DivinationCard")
                {
                    if (slot.Item.TypeHash != clicked.Item.TypeHash || slot.Item.StackSize >= type.MaxStack) return [];
                    int take = Math.Min(clicked.Item.StackSize, type.MaxStack - slot.Item.StackSize);
                    items.SetStackSize(Row, slot.Id, slot.Item.StackSize + take);
                    if (take == clicked.Item.StackSize) items.Remove(source, clicked.Id);
                    else items.SetStackSize(source, clicked.Id, clicked.Item.StackSize - take);
                    return Changes();
                }
                // Returning the previous reward may use the cell freed by this card. Preview before either mutation.
                if (prefSlot is null || slotLimits is not { } slotLimit
                    || slot.Item.TypeHash != prefSlot.Item.TypeHash
                    || slot.Item.Components.Contains("Stack") != prefSlot.Item.Components.Contains("Stack")) return [];
                var preview = new PlayerInventories();
                foreach (var inMain in items.Items(main).Where(i => source != main || i.Id != clicked.Id)) preview.Put(main, inMain);
                if (Game.ShapeOf(slot.Item) is null || !preview.Fits(main, slot.Item, Game.ShapeOf, slotLimit)) return [];
                if (items.Remove(source, clicked.Id) is null || items.Remove(Row, slot.Id) is null)
                    throw new InvalidOperationException("Divination window item could not be removed");
                if (items.AddStacked(main, slot.Item, Game.ShapeOf, slotLimit).Left != 0)
                    throw new InvalidOperationException("Divination reward no longer fits after preview");
            }
            else if (items.Remove(source, clicked.Id) is null)
                throw new InvalidOperationException("Divination card could not be removed");
            items.Put(Row, clicked with { X = 0, Y = 0 });
            // The native slot listener submits 0x19a for a complete Ctrl-clicked set; moving alone never redeems it.
        }
        else
        {
            if (Game.ShapeOf(clicked.Item) is null) return [];
            var stacked = items.AddStacked(main, clicked.Item, Game.ShapeOf, clickedLimit);
            if (!stacked.Any) return [];
            if (stacked.Left == 0) items.Remove(Row, clicked.Id);
            else items.SetStackSize(Row, clicked.Id, stacked.Left);
        }
        return Changes();

        IReadOnlyList<Change> Changes() => rows.Select(row =>
        {
            var after = items.Items(row);
            return new Change(row, before[row].Where(i => !after.Contains(i)).Select(i => i.Id).ToArray(),
                after.Where(i => !before[row].Contains(i)).ToArray());
        }).Where(c => c.Removed.Count + c.Added.Count > 0).ToArray();
    }

    internal static InventoryItem? TurnIn(Player player, Random? random = null) =>
        TurnInWithCard(player, random)?.Changed;

    internal static (InventoryItem Changed, uint CardTypeHash)? TurnInWithCard(Player player, Random? random = null)
    {
        lock (player.Npcs)
            return Saves.Atomically(() => TurnInLocked(player, random));
    }

    static (InventoryItem Changed, uint CardTypeHash)? TurnInLocked(Player player, Random? random)
    {
        if (!CurrentLocked(player)) return null;
        var items = ItemsOf(player);
        var slot = items.Items(Row);
        if (slot.Count != 1 || items.Offered().Any(i => i.Id == slot[0].Id)
            || ItemsFor(player).ByHash(slot[0].Item.TypeHash) is not { Class: "DivinationCard" } card
            || DivinationRewards.Find(card.Id) is not { Enabled: true } reward
            || card.MaxStack != reward.Stack || slot[0].Item.StackSize != reward.Stack) return null;
        uint cardTypeHash = slot[0].Item.TypeHash;
        // Every refusal precedes the only persistent mutation. A reward with missing data never consumes the cards.
        var result = DivinationRewards.Create(reward, ItemsFor(player), UniquesFor(player), RollsFor(player),
            random ?? AreaRng(player), player.Pools.Level, LeagueFor(player).HardMode);
        return result is null ? null : items.Change(Row, slot[0].Id, _ => result) is { } changed ? (changed, cardTypeHash) : null;
    }
}
