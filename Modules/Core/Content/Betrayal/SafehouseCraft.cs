using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    internal const ushort CraftId = 0x0259;
    const byte CraftSlot = PlayerInventories.CraftingBench;
    const string CraftWindow = "Betrayal.craft.";
    // The Spree and BYOI objects use Positioned.object_size 5. Steal uses 3 like MakeChoice.
    const int BenchReach = 5;

    static int RewardReach(BetrayalTables.Member member, bool ruthless) =>
        TimedFor(member, ruthless)?.Spree != null || CraftFor(member, ruthless) != null ? BenchReach : ChoiceReach;

    internal sealed record Recipe(int Row, string Action, int Rolls, string? Kind);

    // BYOCrafting also contains retired crafts. Only enable actions matching this division's current
    // BetrayalTraitorRewards description. E.g. Research Vorici offers Chance in Standard, links in Ruthless.
    internal static Recipe? CraftFor(BetrayalTables.Member member, bool ruthless)
    {
        if ((member.Id, member.Job, ruthless) is not (("Vorici", BetrayalTables.Job.Fortification, _)
            or ("Vorici", BetrayalTables.Job.Transportation or BetrayalTables.Job.Research, true)
            or ("Gravicius" or "Jorgin", BetrayalTables.Job.Research, false))) return null;
        var link = ClientTables.TableOrEmpty("SafehouseBYOCrafting").Where(r =>
            r.IntOrNull("BetrayalTargetsKey") == member.Row && r.IntOrNull("BetrayalJobsKey") == (int)member.Job
            && r.IntOrNull("Rank") == member.Rank).Select(r => r.IntOrNull("Craft")).FirstOrDefault();
        if (link is not int row || ClientTables.TableOrEmpty("BYOCrafting").Row(row)
            ?.TextOrNull(ruthless ? "ActionRuthless" : "Action") is not { } action) return null;
        return action.Split(' ') switch
        {
            ["modify_sockets_N_times", var count, var kind] when int.TryParse(count, out int n) && n is > 0 and <= 100
                => new(row, "sockets", n, kind),
            ["swap_divination_card", _] => new(row, "card", 1, null),
            ["transform_into_talisman", var tier] when int.TryParse(tier, out int t) && t is >= 1 and <= 3
                => new(row, "talisman", t, null),
            _ => null,
        };
    }

    static ItemCatalog.BaseType? BenchType(Player player) => ItemsOf(player).Items(CraftSlot) is [var slot]
        ? ItemsFor(player).ByHash(slot.Item.TypeHash) : null;

    // 0x142169dd0 kind 0x23 -> 0x140391ac0 (object, inventory id, BYOCrafting row).
    // 0x140391eb0 binds the supplied inventory to a 2x4 grid. Use the general bench slot so non-veiled items can be inserted.
    internal static async Task<bool> OpenCraft(Player player, BetrayalRun run)
    {
        if (Timer(player) != null)
        {
            await PlayerOf(player).Tell("Complete the current crafting or stash timer first.");
            return true;
        }
        bool ruthless = LeagueFor(player).HardMode;
        var craft = CraftFor(run.Plan.Member, ruthless);
        var timed = TimedFor(run.Plan.Member, ruthless, BenchType(player));
        if (craft == null && timed == null) return false;
        var area = player.Area;
        var instance = player.Instance;
        bool StillInArea() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance);
        long closeGen = await CloseBenchStateOnSendGate(player);
        if (!StillInArea() || !NoBenchOpenSince(player, closeGen)) return true;
        string window = CraftWindow + run.Cache;
        var here = player.Walk.Position(AreaTime(player));
        lock (player.Npcs)
        {
            if (!StillInArea() || !NoBenchOpenSince(player, closeGen)) return true;
            player.ModuleWindow = window;
            player.ModuleWindowAnchor = (window, here.X, here.Y);
        }
        void ClearWindow()
        {
            lock (player.Npcs)
            {
                if (!ReferenceEquals(player.ModuleWindow, window)) return;
                player.ModuleWindow = null;
                player.ModuleWindowAnchor = null;
            }
        }
        bool opened = false;
        try
        {
            await RefreshBenchBalance(player, clear: true,
                still: () => StillInArea() && NoBenchOpenSince(player, closeGen));
            bool StillCurrent() => StillInArea() && NoBenchOpenSince(player, closeGen)
                && ReferenceEquals(player.ModuleWindow, window);
            if (!StillCurrent()) return true;
            if (timed != null)
            {
                if (!ruthless && timed.Spree != null && CraftInput(run.Plan.Member) is { } input)
                    await PlayerOf(player).Tell($"Place {input} in the crafting window.");
                if (!StillCurrent()) return true;
                await Send(player, timed.Window(run.Cache), $"0x007b timed {run.Plan.Member.Id} reward 0x{run.Cache:x}",
                    still: StillCurrent);
                opened = StillCurrent();
                return true;
            }
            await Send(player,
                InstanceWaypoints.OpenUi(0x23, run.Cache, PlayerInventories.InventoryId(CraftSlot), (uint)craft!.Row),
                $"0x007b BetrayalSafehouseBYOCraftingWindow {craft.Row} object 0x{run.Cache:x}",
                still: StillCurrent);
            opened = StillCurrent();
            return true;
        }
        finally
        {
            if (!opened) ClearWindow();
        }
    }

    internal static Item? Craft(ItemCatalog items, ItemDrops drops, Item item, Recipe craft, int level, Random rng)
    {
        if (item.Mirrored || ItemModStats.IsLockedByCorruption(item, items.Mods) || item.Foreseeing || item.MercenaryLocked
            || item.StackSize != 1 || item.SkinTransferSource != null
            || items.ByHash(item.TypeHash) is not { Unmodifiable: false } type) return null;
        if (craft.Action == "card")
            return type.Class == "DivinationCard" ? drops.Card(rng, level)?.Item : null;
        if (!item.Identified || item.Sockets.Any(s => s.Gem != null) || !item.Components.Contains("Mods")) return null;
        if (craft.Action == "talisman")
        {
            if (item.Vestigial || type.Class != "Amulet" || item.Rarity == ItemRarity.Unique || item.Influences != ItemInfluence.None
                || item.Sockets.Count != 0) return null;
            // The craft's tiers named the bases 3.29 replaced. The new ones have none, are not corrupted and cannot be anointed.
            var pool = items.All.Where(t => t.Supported && t.DropLevel <= level && TalismanBases.Obtainable(t.Id)).ToArray();
            if (pool.Length == 0) return null;
            var basis = ItemCatalog.Create(pool[rng.Next(pool.Length)], random: rng);
            return item with
            {
                TypeHash = basis.TypeHash, VisualIdentity = basis.VisualIdentity, Components = basis.Components,
                Mods = [.. basis.Mods, .. item.Mods.Where(m => m.Section is not (ModSection.Implicit or ModSection.Enchant))],
            };
        }
        if (item.Sockets.Count == 0 || !type.Components.Contains("Sockets")) return null;
        // Vorici shares the crafting bench's fixed-socket restrictions. The raw currency
        // rolls alone can add sockets to Crest of Desire or recolour The Squire.
        var local = ItemModStats.LocalReadOnly(item, items.Mods);
        bool Has(uint stat) => local.GetValueOrDefault(stat) > 0;
        if (Has(Stat.LocalHasNoSockets) || Has(Stat.LocalSixLinkedWhiteSockets) || Has(Stat.LocalSixLinkedRandomSockets)) return null;
        if (craft.Kind switch
        {
            "sockets" => Has(Stat.LocalOneSocketEachColourOnly) || Has(Stat.LocalHasXSockets)
                || Has(Stat.LocalSixLinkedSockets) || Has(Stat.LocalCannotHaveNonAbyssalSockets),
            "links" => Has(Stat.LocalAllSocketsLinked) || Has(Stat.LocalSixLinkedSockets),
            "colours" => Has(Stat.LocalOneSocketEachColourOnly) || Has(Stat.LocalCannotHaveNonAbyssalSockets)
                || Has(Stat.LocalAllSocketsAreWhite) || Has(Stat.LocalAllSocketsAreRed)
                || Has(Stat.LocalAllSocketsAreGreen) || Has(Stat.LocalAllSocketsAreBlue),
            _ => true,
        }) return null;
        Item? best = null;
        int score = -1;
        for (int i = 0; i < craft.Rolls; i++)
        {
            var result = craft.Kind switch
            {
                "sockets" => CurrencyEffects.Jewellers(item, type, rng),
                "links" => CurrencyEffects.Fusing(item, type, rng),
                "colours" => CurrencyEffects.Chromatic(item, items.Requirements(type), rng),
                _ => null,
            };
            if (result == null) break;
            int value = craft.Kind switch
            {
                "links" => result.Links?.Max() ?? 1,
                "colours" => result.Sockets.Count(s => SocketColours.IsColoured(s.Colour)),
                _ => result.Sockets.Count,
            };
            if (value > score) (best, score) = (result, value);
        }
        return best;
    }

    // 0x140390bc0 echoes the object id. Revalidate both the open panel and its live unspent station.
    internal async Task<bool> CraftRequest(Player player, byte[] bytes)
    {
        if (bytes.Length != 6 || player.ModuleWindow?.StartsWith(CraftWindow, StringComparison.Ordinal) != true) return false;
        uint id = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2));
        if (id == 0 || player.ModuleWindow != CraftWindow + id || AllOf(player).FirstOrDefault(l => l.Run.Cache == id) is not { } live)
            return true;
        await live.Gate.WaitAsync();
        try
        {
            var run = live.Run;
            if (run.Cache != id || run.Plan.Raid == null || !AllOf(player).Contains(live) || Owner(player) != player
                || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.ModuleWindow != CraftWindow + id
                || run.Plan.RewardCell is not { } at || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), at,
                    RewardReach(run.Plan.Member, LeagueFor(player).HardMode))
                || !GameEvents.AllowsLoot(player)) return true;
            bool ruthless = LeagueFor(player).HardMode;
            if (TimedFor(run.Plan.Member, ruthless, BenchType(player)) is { } reward)
            {
                await StartTimer(player, live, reward);
                return true;
            }
            if (CraftFor(run.Plan.Member, ruthless) is not { } craft) return true;
            var items = ItemsOf(player);
            if (items.Items(CraftSlot) is not [var slot])
            {
                await CraftError(player, id, 1208); // ItemErrorNoTargetItem
                return true;
            }
            if (Craft(ItemsFor(player), DropsFor(player), slot.Item, craft, run.Level, AreaRng(player)) is not { } result
                || items.Change(CraftSlot, slot.Id, _ => result) is not { } changed)
            {
                int error = slot.Item switch
                {
                    { Corrupted: true } => 1203, // ItemErrorTargetCorrupted
                    { Identified: false } => 1211, // ItemErrorTargetNotIdentified
                    { StackSize: > 1 } when craft.Action == "card" => 4489, // ItemErrorBYOTooManyDivinationCards
                    _ when slot.Item.Sockets.Any(s => s.Gem != null) => 1229, // ItemErrorSocketsNotEmpty
                    _ => 5261, // ItemErrorCraftingGenericFailure
                };
                await CraftError(player, id, error);
                return true;
            }
            run.Cache = 0;
            Persist(player, live);
            await ShowResult(player, changed);
            await UseStation(player, id);
            await PlayerOf(player).Tell("Craft complete. Take your item.");
            return true;
        }
        finally { live.Gate.Release(); }
    }

    // Only BYOI latches its Craft button after 0x0259. Dispatcher case 0xc5 → 0x1403921e0
    // clears +0x2f4 on a matching station and nonzero ClientStrings row + 1. The next
    // inventory insertion can then enable the button (0x140391e10).
    static Task CraftError(Player player, uint id, int row) =>
        Send(player, new LoginWriter().U16(0x025c).U32(id).U16(checked((ushort)(row + 1))).ToArray(),
            $"0x025c safehouse craft rejected 0x{id:x} (ClientStrings {row})");

    static async Task ShowResult(Player player, InventoryItem changed)
    {
        var items = ItemsOf(player);
        uint inventory = PlayerInventories.InventoryId(CraftSlot);
        await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(CraftSlot), [changed.Id], []),
            "0x00bf safehouse craft input");
        await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(CraftSlot), [], [changed]),
            "0x00bf safehouse craft result");
    }

    // The BYOI, Spree and Steal objects all have Transitionable at index 4. State 2 disables their targets.
    static Task UseStation(Player player, uint id) =>
        SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 4, 2), "0x02bc safehouse station used");
}
