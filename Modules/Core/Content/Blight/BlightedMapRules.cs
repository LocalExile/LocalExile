using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Game;
using static Program;

namespace GameServer.Modules.Blight;

/// <summary>What a Blighted map does not go with: scarabs and other map fragments (poedb, Blighted Map: "Blighted maps
/// cannot be used with map fragments such as Scarabs"), and content that a mod adds to every map.</summary>
static class BlightedMapRules
{
    /// <summary>In the opening's ContentData: the stats of the map device's own items.</summary>
    const string OwnStats = "blight.own_stats";

    /// <summary>How the names of the stats that bring content into a map, or say what it does there, tell it. Any other
    /// stat a mod adds (item quantity, experience, monster damage) keeps counting.</summary>
    static readonly string[] Content =
    [
        "contains_", "num_extra_", "abyss", "affliction", "ambush", "anarchy", "bestiary", "beyond", "breach",
        "delirium", "delve", "essence", "exile", "expedition", "harbinger", "harvest", "heist", "incursion", "invasion",
        "legion", "monolith", "perandus", "ritual", "sentinel", "shrine", "strongbox", "sulphite", "synthesis",
        "talisman", "torment", "ultimatum", "warband",
    ];

    /// <summary>What a client shows for the Blighted map in its map device.</summary>
    sealed class Refusal
    {
        public volatile bool ButtonOff, SlotsRed;
        public string? LastWarning;
    }

    /// <summary>The players with a Blighted map in the map device.</summary>
    static readonly ConditionalWeakTable<Player, Refusal> Shown = new();
    static volatile bool unloading;

    // The area and this runtime type survive a module reload. The new module must wait for the old view to
    // clear before it shows a refusal of its own, even if the restore worker has not started yet.
    static Store<Task> Restores(Player player) => player.Area.Store<Task>("blight.device.restore");

    /// <summary>GameEvents.InventoryPlacementRefusal: a scarab or fragment does not go in beside a Blighted map. One
    /// that is in already does not keep the map out: then the map cannot be opened.</summary>
    public static string? PlacementRefusal(InventoryPlacement placement) =>
        placement.Row == PlayerInventories.MapDevice && Refused(placement.Player, placement.Item) is { } name
            && ItemsOf(placement.Player).Items(PlayerInventories.MapDevice)
                .Any(i => i.Id != placement.Replaced?.Id && BlightChests.IsBlighted(i.Item))
            ? $"{name} cannot be used with a Blighted Map." : null;

    /// <summary>The item's name when it is one a Blighted map refuses.</summary>
    static string? Refused(Player player, Item item) =>
        BlightTables.AllowedBlightedFragments.Count > 0 && ItemsFor(player).ByHash(item.TypeHash) is { } type
            && type.Class is not (MapDevice.MapClass or MapDevice.MapKeyClass)
            && !BlightTables.AllowedBlightedFragments.Contains(type.Row) ? type.Name : null;

    /// <summary>GameEvents.InventoryChanged and MapDeviceOpened: greys out the Activate button while the device holds a
    /// Blighted map and something it refuses. The client leaves the button on, but turns it off by itself for any
    /// fragment beside a map while the Atlas passive that forbids fragments is allocated (0x141d53480 reads
    /// <c>map_device_cannot_augment_maps_with_fragments</c> of the active tree). So that passive is shown as allocated
    /// until one of them is taken out. The server's own tree does not change.</summary>
    public static async Task ShowRefusal(Player player, byte row, bool opened = false)
    {
        if (row != PlayerInventories.MapDevice || unloading || player.Closed || player.LeavingArea) return;
        var stay = player.Registration;
        bool Current() => !unloading && !player.Closed && !player.LeavingArea && player.Registration == stay;
        var restores = Restores(player);
        EntityId id = new(player.Id);
        List<InventoryItem> inside;
        Refusal shown;
        while (true)
        {
            if (restores.Get(id) is { } pending)
            {
                await pending;
                if (!Current()) return;
                continue;
            }
            inside = ItemsOf(player).Items(row).ToList();
            bool blighted = inside.Any(i => BlightChests.IsBlighted(i.Item));
            Func<Task>? restore;
            lock (Shown)
            {
                if (!Current()) return;
                if (restores.Has(id)) continue;
                if (blighted)
                {
                    shown = Shown.GetOrCreateValue(player);
                    break;
                }
                if (!Shown.TryGetValue(player, out var was)) return;
                restore = ReserveRestore(player, was, stay);
                Shown.Remove(player);
            }
            if (restore is not null) await restore();
            return;
        }
        bool Visible() => Current() && Shown.TryGetValue(player, out var view) && view == shown;
        // The client's inventories and tree may be new since the last time: what they show is sent again.
        if (opened && shown.SlotsRed)
        {
            await ShowSlots(player, false, Visible);
            if (!Visible()) return;
            shown.SlotsRed = false;
        }
        string? refused = inside.Select(i => Refused(player, i.Item)).FirstOrDefault(name => name is not null);
        // A player with Unwavering Vision already has the restriction, so no tree update records the refusal.
        if (refused is null) Interlocked.Exchange(ref shown.LastWarning, null);
        if (refused is not null == shown.ButtonOff && !(opened && shown.ButtonOff)) return;
        // Keep a pending reset visible to Clear until it is delivered.
        if (refused is not null) shown.ButtonOff = true;
        bool off = await ShowTree(player, refused, Visible);
        if (!Visible()) return;
        shown.ButtonOff = off;
        if (refused is not null && !opened && player.Commands is { } commands
            && Interlocked.Exchange(ref shown.LastWarning, refused) != refused)
            await commands.Reply($"{refused} cannot be used with a Blighted Map. Take it out to open the map.");
    }

    // Reserve under the Shown lock before removing the view. Both paths run the sends outside the lock.
    static Func<Task>? ReserveRestore(Player player, Refusal was, Player.AreaRegistration stay)
    {
        if (player.Closed || player.LeavingArea || !(was.ButtonOff || was.SlotsRed)) return null;
        var pending = Restores(player);
        EntityId id = new(player.Id);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (pending)
        {
            if (pending.Has(id)) return null;
            pending.Set(id, done.Task);
        }
        // A reserved reset must finish even across unload. Only its original stay and reservation may send.
        bool Here() => !player.Closed && !player.LeavingArea && player.Registration == stay
            && pending.Get(id) == done.Task;
        return async () =>
        {
            try
            {
                if (!Here()) return;
                await Task.WhenAll(was.ButtonOff ? ShowTree(player, null, Here) : Task.CompletedTask,
                    was.SlotsRed ? ShowSlots(player, false, Here) : Task.CompletedTask);
            }
            finally
            {
                lock (pending)
                    if (pending.Get(id) == done.Task) pending.Remove(id);
                done.SetResult();
            }
        };
    }

    /// <summary>The module goes: a reloaded one does not know what the clients show.</summary>
    public static void Clear()
    {
        List<(Player Player, Func<Task> Restore)> restores = [];
        lock (Shown)
        {
            unloading = true;
            foreach (var (player, was) in Shown)
                if (ReserveRestore(player, was, player.Registration) is { } restore) restores.Add((player, restore));
            Shown.Clear();
        }
        foreach (var (player, restore) in restores)
        {
            // Unload runs under the host lock. Neither Atlas callbacks nor sends may run on that stack.
            if (ExecutionContext.IsFlowSuppressed()) _ = Task.Run(Try);
            else using (ExecutionContext.SuppressFlow()) _ = Task.Run(Try);

            async Task Try()
            {
                try { await restore(); }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                    || (player.LeavingArea || Program.OutputEnded(player))
                        && e is OperationCanceledException or InvalidOperationException) { }
            }
        }
    }

    /// <summary>GameEvents.AreaTick: marks the map device's slots red while the player holds something that a Blighted
    /// map in the device refuses. The client does that for an inventory that things can only be taken out of.</summary>
    public static async Task Tick(Player player)
    {
        if (unloading || !Shown.TryGetValue(player, out var shown) || player.Closed || player.LeavingArea) return;
        var stay = player.Registration;
        bool Current() => !unloading && !player.Closed && !player.LeavingArea && player.Registration == stay
            && Shown.TryGetValue(player, out var current) && current == shown;
        bool red = ItemsOf(player).Items(PlayerInventories.Cursor).Any(i => Refused(player, i.Item) is not null)
            && ItemsOf(player).Items(PlayerInventories.MapDevice).Any(i => BlightChests.IsBlighted(i.Item));
        if (red == shown.SlotsRed || !Current()) return;
        if (red) shown.SlotsRed = true;
        await ShowSlots(player, red, Current);
        if (!red && Current()) shown.SlotsRed = false;
    }

    static Task ShowSlots(Player player, bool red, Func<bool> still) =>
        Send(player, InstanceInventories.InventoryPermissions(
            PlayerInventories.InventoryId(PlayerInventories.MapDevice), notWritable: red),
            $"0x00c2 map device slots: {(red ? "red for the held item" : "as usual")}", still);

    static async Task<bool> ShowTree(Player player, string? refused, Func<bool> still)
    {
        int preset = AtlasActivePreset(player);
        if (preset < 0 || preset >= player.Character.AtlasPassives.Length) return false;
        if (refused is null)
        {
            await Send(player, AtlasSlots(player, preset),
                "0x003d the map device's Activate button is free again", still);
            return false;
        }
        if (WithNoFragments(player, player.Character.AtlasPassives[preset]) is not { } nodes) return false;
        int points = player.Character.AtlasPassivePoints + nodes.Count - player.Character.AtlasPassives[preset].Count
            - GameEvents.ResolveAtlasExtraPointsSpent(player, preset);
        await Send(player, InstanceEntities.PassiveSlots(AtlasRespecPoints(player), (ushort)Math.Max(0, points),
            (byte)((1 << (2 + preset)) | (HasAtlasFreeReset(player) ? InstanceEntities.PassiveFreeResetFlag : 0)),
            nodes),
            $"0x003d the map device's Activate button is off: {refused} beside a Blighted map", still);
        return true;
    }

    /// <summary>The allocated nodes with Unwavering Vision, the Atlas passive that lets no fragment go with a map, and
    /// the shortest way to it: the client drops a node that is not reached from the start. Null when there is nothing
    /// to add.</summary>
    static List<ushort>? WithNoFragments(Player player, IReadOnlyCollection<ushort> allocated)
    {
        var tree = LeagueFor(player).HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        if (tree.FindById("atlas_keystone_nofragments_1")?.GraphId is not { } goal) return null;
        var shown = allocated.ToHashSet();
        List<ushort> reached = [AtlasPassives.StartGraphId];
        var seen = reached.ToHashSet();
        for (int i = 0; i < reached.Count; i++)
            foreach (ushort next in tree.Links.GetValueOrDefault(reached[i]) ?? [])
                if (shown.Contains(next) && seen.Add(next)) reached.Add(next);
        if (seen.Contains(goal)) return null;
        var from = new Dictionary<ushort, ushort>();
        var open = new Queue<ushort>(reached);
        while (!from.ContainsKey(goal) && open.TryDequeue(out ushort node))
            foreach (ushort next in tree.Links.GetValueOrDefault(node) ?? [])
                if ((next == goal || tree.Find(next) is { IsKeystone: false }) && seen.Add(next))
                {
                    from[next] = node;
                    open.Enqueue(next);
                }
        if (!from.ContainsKey(goal)) return null;
        for (ushort node = goal; from.TryGetValue(node, out ushort before); node = before) shown.Add(node);
        return [.. shown.Order()];
    }

    /// <summary>The opening's ContentData that <see cref="DropOtherContent"/> reads.</summary>
    public static IReadOnlyDictionary<string, string> Remember(MapMods own) => new Dictionary<string, string>
    {
        [OwnStats] = string.Join(',', own.Stats.Where(s => s.Value != 0).Select(s => $"{s.Key}:{s.Value}")),
    };

    /// <summary>GameHooks.AreaStatsComposed: takes the content out of a Blighted map that did not come with the map
    /// itself, such as the strongboxes an Idol adds to every map. What is Blight's own stays.</summary>
    public static void DropOtherContent(AreaStatsRequest request, Dictionary<uint, int> stats)
    {
        if (request.Map is not { } map || map.ContentData?.GetValueOrDefault(OwnStats) is not { } remembered) return;
        var own = new Dictionary<uint, int>();
        foreach (string entry in remembered.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (entry.Split(':') is [var key, var value] && uint.TryParse(key, out uint k)
                && int.TryParse(value, out int v)) own[k] = v;
        foreach (var (key, value) in map.Mods.Stats)
        {
            int added = value - own.GetValueOrDefault(key);
            if (added == 0 || !stats.TryGetValue(key, out int all) || !IsContent(Stats.Name(key))) continue;
            if (all == added) stats.Remove(key);
            else stats[key] = all - added;
        }

        static bool IsContent(string stat) => !stat.Contains("blight", StringComparison.Ordinal)
            && Content.Any(word => stat.Contains(word, StringComparison.Ordinal));
    }
}
