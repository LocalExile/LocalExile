using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

/// <summary>A strongbox or essence click names an exact stack (0x74) or repeats a currency type (0x79).
/// Resolve and spend under the encounter gate, without awaiting between the two.</summary>
internal readonly record struct WorldObjectCurrency(uint TargetId, InstanceItems.UseItemOnObject? Click, uint TypeHash)
{
    internal WorldObjectCurrency(InstanceItems.UseItemOnObject use) : this(use.TargetObjectId, use, 0) { }
    internal WorldObjectCurrency(InstanceItems.UseItemTypeOnObject use) : this(use.TargetObjectId, null, use.TypeHash) { }

    public override string ToString() => Click is { } click
        ? $"0x0074 item {click.ItemId} (inventory {click.InventoryId})" : $"0x0079 type 0x{TypeHash:x8}";

    static readonly byte[] Rows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor];

    // Price preloads and a tab's visibility are not permission to spend from a closed stash.
    static AccountStash? UsableStash(Player player) =>
        OpenStashOrNull(player) is { IsTrade: false } stash && (!stash.IsGuild || GameEvents.CanManageGuildStash(player))
            ? stash : null;

    internal sealed record Stack(InventoryItem Used, byte Row, AccountStash? Stash = null, int Tab = -1,
        WorldObjectCurrencySource? Source = null)
    {
        public uint InventoryId => Source?.InventoryId ?? Stash?.InventoryOf(Tab) ?? PlayerInventories.InventoryId(Row);
    }

    internal Stack? Find(Player player, bool includeExternalSources = true)
    {
        var items = ItemsOf(player);
        var click = Click;
        uint hash = TypeHash;
        foreach (byte row in Rows)
        {
            if (click is null ? row == PlayerInventories.Cursor : PlayerInventories.InventoryId(row) != click.InventoryId) continue;
            if (items.Items(row).LastOrDefault(i => (click is null ? i.Item.TypeHash == hash : i.Id == click.ItemId)
                && !i.Item.Stolen && !items.IsOffered(i.Id)) is { } stack) return new(stack, row);
        }
        if (UsableStash(player) is { } stash)
        {
            int first = click is null ? 0 : stash.TabOf(click.InventoryId) ?? -1;
            if (first >= 0)
            {
                int end = click is null ? stash.Count : first + 1;
                for (int tab = first; tab < end; tab++)
                {
                    if (!stash.IsShownTab(tab) || stash.TabType(tab) == StashRules.Trade || click is null && stash.IsPublic(tab)) continue;
                    if (stash.Inventory(tab).Items.FirstOrDefault(i => click is null ? i.Item.TypeHash == hash : i.Id == click.ItemId)
                        is { } stack) return new(stack, 0, stash, tab);
                }
            }
        }
        if (includeExternalSources && GameEvents.WorldObjectCurrencySources.Any
            && GameEvents.FindWorldObjectCurrencySource(new(player, TargetId, click?.InventoryId ?? 0, click?.ItemId ?? 0, hash)) is { } source)
            return new(source.Stack, 0, Source: source);
        return null;
    }

    // PayOne validates the exact stack and its tab again under the stash lock. Publish the debit and ItemUsed only
    // after the caller has committed the changed object, including its retained state for other players.
    internal Func<Task>? Pay(Player player, Stack stack, string description, bool includeExternalSources = true)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0) return null;
        var used = stack.Used;
        uint inventory = stack.InventoryId;
        Func<Task> notify;
        if (stack.Source is { } source)
        {
            if (!includeExternalSources) return null;
            if (source.Consume(description) is not { } paid) return null;
            notify = paid;
        }
        else if (stack.Stash is { } stash)
        {
            if (!ReferenceEquals(UsableStash(player), stash)
                || stash.PayOne(stack.Tab, used, allowPublic: Click is not null) is not { } paid) return null;
            notify = () => SendStashPayment(player, stash, paid);
        }
        else
        {
            var items = ItemsOf(player);
            if (items.ConsumeOne(stack.Row, used.Id) is not { } taken) return null;
            notify = () => Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(stack.Row),
                [used.Id], taken.Left is { } left ? [left] : []), $"0x00bf inventory {inventory}: {description}");
        }
        return async () =>
        {
            await notify();
            await Send(player, InstanceItems.ItemUsed(used.Item.TypeHash, inventory, used.Id), $"0x0263 {description}");
        };
    }

    internal async Task<bool> Refuse(Player player, string reason)
    {
        if (CurrentGameWork && !player.Closed && !player.LeavingArea)
            await Send(player, InstanceChat.ChatLine($"Failed to apply item: {reason}"),
                $"0x0017 {this} on object 0x{TargetId:x}: {reason}");
        return true;
    }
}
