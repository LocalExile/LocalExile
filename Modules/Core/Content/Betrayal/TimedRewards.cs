using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Core.World;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // 3.29.3d 0x14216aa0f / 0x14216ab28: both countdowns take milliseconds. CraftingSpreeType
    // supplies the input prompt. Its currency arrays are empty, so duration and stacks are local tuning.
    internal sealed record TimedReward(int Rank, int? Spree, string[] Currency)
    {
        public uint Duration => (uint)(5000 + Rank * 5000);
        public byte[] Window(uint id) => Spree is int row
            ? InstanceWaypoints.OpenUi(0x24, id, (uint)row + 1, PlayerInventories.InventoryId(CraftSlot), Duration)
            : InstanceWaypoints.OpenUi(0x25, id, Duration);
    }

    internal static TimedReward? TimedFor(Member member, bool ruthless)
    {
        if (ruthless || member.Rank is < 1 or > 3) return null;
        int rank = member.Rank;
        TimedReward? Craft(string id, params string[] currencies) =>
            ClientTables.TableOrEmpty("CraftingSpreeType").First("Id", id + rank) is { } row
                ? new(rank, row.Index, currencies) : null;
        return (member.Job, member.Id) switch
        {
            (Job.Research, "Vorici") => Craft("ChanceScour", CurrencyEffects.OrbOfChance, CurrencyEffects.OrbOfScouring),
            (Job.Research, "Riker") => Craft("Ancient", CurrencyEffects.AncientOrb),
            (Job.Research, "Hillock") => Craft("EldritchImplicits", "Metadata/Items/Currency/CurrencyEldritchEmber" + rank,
                "Metadata/Items/Currency/CurrencyEldritchIchor" + rank),
            (Job.Research, "Vagan") => Craft("Fracture", CurrencyEffects.FracturingOrb),
            (Job.Research, "Aisling") => Craft("VeiledChaos", "Metadata/Items/Currency/CurrencyRerollRareVeiledChaos"),
            (Job.Fortification, "Aisling") => Craft("VeiledExalt", "Metadata/Items/Currency/CurrencyRerollRareVeiled"),
            // Riker's "Protecting Unique Items from Theft (Trapped Chests!)" and the Trapped Stash
            // object use the take-one interaction (ClientStrings 4438 and 4461).
            (Job.Fortification, "Riker") => new(rank, null, []),
            _ => null,
        };
    }

    // A temporary manager-0 view. Never insert these stacks in PlayerInventories, where
    // they could be taken, saved or spent on something other than the submitted item.
    const uint RewardInventory = 0x7b24;
    sealed class TimedWindow(InstanceState instance, uint station, uint input, double end, (int X, int Y) at, InventoryItem[] offers)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly uint Input = input;
        public readonly List<InventoryItem> Stock = [.. offers];
        public uint Revision;
        public bool Active(Player player) => player.Instance == instance && Current(player) && player.PlayerLife > 0
            && player.ModuleWindow == CraftWindow + station && AreaTime(player) < end
            && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), at, ChoiceReach);
    }
    static readonly Store<Player, TimedWindow> Windows = new();

    internal static void RegisterTimedRewards(string id)
    {
        GameEvents.AreaTick.Add(id, p => Safehouses.Current(p) == null ? null : Expire);
        GameEvents.PlayerLeaving.Add(id, (p, _) => CloseReward(p, departing: true));
        GameEvents.PlayerDied.Add(id, (p, _) => CloseReward(p));
        GameEvents.RowHoldsItems.Add(id, (p, row) => row == CraftSlot && Windows.TryGetValue(p, out var active)
            && active.Input != 0 && active.Active(p));
        GameEvents.Packet(InstanceItems.PickUpItemId).Add(id, (p, bytes) =>
        {
            if (!Windows.TryGetValue(p, out _)) return Task.FromResult(false);
            var pick = InstanceItems.ReadPickUpItem(bytes);
            return pick.InventoryId == RewardInventory ? Take(p, pick.ItemId) : Task.FromResult(false);
        });
        GameEvents.Packet(InstanceItems.UseItemOnId).Add(id, (p, bytes) =>
        {
            if (!Windows.TryGetValue(p, out _)) return Task.FromResult(false);
            var use = InstanceItems.ReadUseItemOn(bytes);
            return use.InventoryId == RewardInventory ? Spend(p, use) : Task.FromResult(false);
        });
        GameEvents.Packet(InstanceItems.UseItemTypeOnId).Add(id, (p, bytes) =>
        {
            if (!Windows.TryGetValue(p, out var active)) return Task.FromResult(false);
            var use = InstanceItems.ReadUseItemTypeOn(bytes);
            if (use.TargetInventoryId != PlayerInventories.InventoryId(CraftSlot) || active.Input != use.TargetId)
                return Task.FromResult(false);
            // A repeated use must never fall through to a stack in the player's own bag.
            return Spend(p, new(RewardInventory, 0, use.TargetInventoryId, use.TargetId), use.TypeHash);
        });
    }

    static Task Expire(Player p, double _) => Windows.TryGetValue(p, out var active) && !active.Active(p)
        ? CloseReward(p) : Task.CompletedTask;

    static async Task CloseReward(Player player, bool departing = false)
    {
        if (!Windows.TryGetValue(player, out var active)) return;
        await active.Gate.WaitAsync();
        try
        {
            if (!Windows.TryGetValue(player, out var current) || current != active) return;
            Windows.Remove(player);
            if (!departing && Current(player))
                await Send(player, InstanceInventories.RemoveInventory(RewardInventory), "0x00c1 end safehouse timer");
        }
        finally { active.Gate.Release(); }
    }

    internal static InventoryItem[] Stock(TimedReward reward, ItemCatalog catalog, Func<uint> nextId, Func<Item?> unique)
    {
        var stock = new List<InventoryItem>();
        if (reward.Spree == null)
        {
            // Six 2x4 columns fit even the largest uniques in the 12x5 steal grid.
            for (byte i = 0; i < reward.Rank * 2; i++)
                if (unique() is { } item && catalog.ByHash(item.TypeHash) is { Width: <= 2, Height: <= 4 })
                    stock.Add(new(nextId(), (byte)(2 * i), 0, item with { Identified = true }));
        }
        else
        {
            foreach (string id in reward.Currency)
            {
                if (catalog.ById(id) is not { Supported: true } type) return [];
                int count = id is CurrencyEffects.OrbOfChance or CurrencyEffects.OrbOfScouring ? 5 * reward.Rank : reward.Rank;
                stock.Add(new(nextId(), (byte)stock.Count, 0, ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(type.MaxStack, count) }));
            }
        }
        return [.. stock];
    }

    // 0x0259 identifies the station. 0x025a (0x14215a01a) echoes it and binds the supplies
    // inventory (2x4 at 0x140394dd0) or the steal grid (12x5 at 0x140398110).
    async Task StartTimer(Player player, Live live, TimedReward reward)
    {
        if (!GameEvents.AllowsLoot(player) || Windows.TryGetValue(player, out _)) return;
        var run = live.Run;
        if (run.Plan.RewardCell is not { } at) return;
        var items = ItemsOf(player);
        bool craft = reward.Spree != null;
        var stock = Stock(reward, ItemsFor(player), items.NewItemId, () => DropsFor(player).UniqueDrop(run.Level, AreaRng(player))?.Item);
        if (stock.Length == 0) return;
        uint input = 0;
        if (craft)
        {
            if (items.Items(CraftSlot) is not [var slot] || Roll(player, slot.Item, stock[0].Item, new Random(0)) == null)
            {
                await PlayerOf(player).Tell("Place an eligible item without socketed gems in the bench first.");
                return;
            }
            input = slot.Id;
        }
        else if (items.Items(PlayerInventories.Cursor).Count > 0)
        {
            await PlayerOf(player).Tell("Clear your cursor before opening the trapped stash.");
            return;
        }
        uint id = run.Cache;
        var grid = new InstanceInventories.Slot(26, 0x12, craft ? (byte)2 : (byte)12, craft ? (byte)4 : (byte)5);
        var supply = InstanceInventories.AddInventory(RewardInventory, grid, 0, stock,
            flags: InstanceInventories.FlagNotWritable | InstanceInventories.FlagSkipScans);
        var session = new TimedWindow(player.Instance, id, input, AreaTime(player) + reward.Duration / 1000d, at, stock);
        if (Windows.GetValue(player, _ => session) != session) return;
        run.Cache = 0;
        Persist(player, live);
        await Send(player, supply, $"0x00c0 safehouse {stock.Length} temporary stacks");
        await Send(player, new LoginWriter().U16(0x025a).U32(id).U32(RewardInventory).ToArray(),
            $"0x025a start {run.Plan.Member.Id} reward 0x{id:x}");
        await UseStation(player, id);
        if (!craft) await Safehouses.Trap(player, run, id);
    }

    static Item? Roll(Player player, Item item, Item orb, Random rng)
    {
        if (item.MercenaryLocked || item.Foreseeing || item.SkinTransferSource != null || item.StackSize != 1
            || !item.Identified || item.Sockets.Any(s => s.Gem != null)
            || RefusedByState(player, orb, item) != null || GameEvents.FirstCurrencyRefusal(player, item, orb.TypeHash) != null)
            return null;
        var result = CurrencyResult(player, item, orb.TypeHash, rng);
        return result == null || ReferenceEquals(result, VaalCorruption.Destroyed) || !Item.CanSerialize(result.Components) ? null : result;
    }

    static async Task<bool> Spend(Player player, InstanceItems.UseItemOn use, uint? repeat = null)
    {
        if (!Windows.TryGetValue(player, out var active)) return true;
        await active.Gate.WaitAsync();
        try
        {
            if (!Windows.TryGetValue(player, out var current) || current != active || !active.Active(player)
                || active.Input == 0 || use.TargetInventoryId != PlayerInventories.InventoryId(CraftSlot) || use.TargetId != active.Input
                || Owner(player) != player || !GameEvents.AllowsLoot(player)) return true;
            var items = ItemsOf(player);
            int index = active.Stock.FindIndex(i => repeat != null ? i.Item.TypeHash == repeat : i.Id == use.ItemId);
            if (index < 0 || items.Items(CraftSlot) is not [var slot] || slot.Id != active.Input) return true;
            var orb = active.Stock[index];
            if (Roll(player, slot.Item, orb.Item, AreaRng(player)) is not { } result
                || items.Change(CraftSlot, slot.Id, _ => result) is not { } changed) return true;
            InventoryItem[] update = [];
            if (orb.Item.StackSize == 1) active.Stock.RemoveAt(index);
            else
            {
                active.Stock[index] = orb with { Item = orb.Item with { StackSize = (ushort)(orb.Item.StackSize - 1) } };
                update = [active.Stock[index]];
            }
            await Send(player, InstanceItems.InventoryChange(RewardInventory, ++active.Revision, [orb.Id], update),
                "0x00bf safehouse currency spent");
            await ShowResult(player, changed);
            await Send(player, InstanceItems.CurrencyUseEffect(0, 0, 2, 4, orb.Item.TypeHash, use.TargetInventoryId),
                "0x0225 safehouse currency effect");
        }
        finally { active.Gate.Release(); }
        return true;
    }

    static async Task<bool> Take(Player player, uint itemId)
    {
        if (!Windows.TryGetValue(player, out var active)) return true;
        await active.Gate.WaitAsync();
        try
        {
            if (!Windows.TryGetValue(player, out var current) || current != active || !active.Active(player) || active.Input != 0
                || Owner(player) != player || !GameEvents.AllowsLoot(player)
                || active.Stock.FirstOrDefault(i => i.Id == itemId) is not { } choice) return true;
            const byte cursor = PlayerInventories.Cursor;
            var items = ItemsOf(player);
            if (items.Items(cursor).Count != 0) return true;
            var held = items.Put(cursor, choice with { X = 0, Y = 0 });
            uint[] removed = [.. active.Stock.Select(i => i.Id)];
            active.Stock.Clear();
            await Send(player, InstanceItems.InventoryChange(RewardInventory, ++active.Revision, removed, []),
                "0x00bf trapped stash claimed");
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(cursor), items.NextRevision(cursor), [], [held]),
                "0x00bf take one trapped stash item");
        }
        finally { active.Gate.Release(); }
        return true;
    }
}
