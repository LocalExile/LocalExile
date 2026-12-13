using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

public static partial class Game
{
    public static async Task RefreshBenchBalance(Player player, bool clear = false)
    {
        clear |= !LeagueFor(player).Rules.CraftingBench;
        if (clear && !player.BenchBalanceSent) return;
        IReadOnlyList<InventoryItem> snapshot = clear ? [] : Saves.Atomically(() => BenchBalance.Snapshot(PersonalStashOf(player), Items, Bench));
        byte[] packet;
        bool added = false;
        if (!player.BenchBalanceSent)
        {
            packet = InstanceInventories.AddInventory(InstanceBench.BalanceInventoryId, InstanceBench.BalanceSlot, 0, snapshot);
            player.BenchBalanceSent = true;
            added = true;
        }
        else
            packet = InstanceItems.InventoryChange(InstanceBench.BalanceInventoryId, ++player.BenchBalanceRevision,
                [.. player.BenchBalanceItems.Select(i => i.Id)], snapshot);
        player.BenchBalanceItems = snapshot;
        await Send(player, packet, $"bench stash balance: {snapshot.Count} currency stack(s), {snapshot.Sum(i => (long)i.Item.StackSize)} units");
        if (added)
            await Send(player, InstanceInventories.InventoryPermissions(InstanceBench.BalanceInventoryId, notWritable: true, skipScans: false),
                "0x00c2 bench stash balance read-only");
    }

    // A click on the guild stash (C→S 0x24): walk there, then its tab list (S→C 0x136 kind 1) and its panel (0x7b kind 2).
    // While it is open the stash messages (0xc7, 0x28, 0x2a, Ctrl + click …) act on it (StashOf); the personal stash's open
    // switches back.
    // anchor/walkTo are set when the click was on a hideout Guild Stash Skin doodad: the panel is bound to that chest and
    // the character walks there, as on retail where the skin replaces the default Guild Stash. Null keeps default behaviour.
    public static async Task OpenGuildStash(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt,
        uint? anchor = null, (int X, int Y)? walkTo = null)
    {
        if (player.Character.Ssf) return;
        uint guildObject = anchor ?? player.GuildStashObject;
        if (guildObject == 0) return;
        var at = walkTo ?? player.GuildStashAt;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, Player.StashBlockerSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 guild stash ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        player.Shop = null;
        player.StashOpen = false;
        player.TradeStashOpen = false;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        player.ModuleWindowAnchor = null;
        await RefreshBenchBalance(player, clear: true);
        // A skin click walks to and anchors the panel on the doodad, not the default Guild Stash. InteractionClose checks
        // GuildStashAt on every frame; without this the panel closes as soon as it opens and later tab requests are refused.
        player.GuildStashAt = at;
        player.GuildStashOpen = true;
        var guild = GuildStashOf(player);
        var tabs = guild.Records(null, SnapshotTabsSent(player, guild), ItemsFor(player));
        await Send(player, InstanceStash.TabList(tabs, InstanceStash.Guild), $"0x0136 guild stash tab list: {tabs.Count} tab(s)");
        await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenGuildStashUi, guildObject, InstanceStash.NoAffinity),
            "0x007b open the guild stash", still: () => PlayerActionCurrent(player, action));
    }
}
