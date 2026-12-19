using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Breach tab's Wombgift pages. Read from the 3.29 client's <c>StashViewBreachsNS::GenerateExpectedSubStashKeys</c>
/// (0x140b27440): for each of the four Wombgift base types (BaseItemTypes HASH32, matched in code) it expects a sub-stash
/// group 0x01 Provisioning, 0x11 Lavish, 0x21 Ancient or 0x31 Mysterious, and asks 0x142481d00 (stash type 22) for the
/// page count, 6, giving keys <c>(page &lt;&lt; 56) | group</c>: 24 in all (BreachStashTabSubStashGroup holds the four
/// buttons). A page is a hidden child tab of the Breach tab with that key, like a map tab page (AccountStash.Map).
/// The Growing Wombgift (GraftItemFruit) has no group: 3.27.0i removed it with Fleshgraft and the implants (poewiki
/// Growing_Wombgift), so the four groups are all of 3.29's Wombgifts. The page grid is not in the client data: 12 × 8,
/// the panel's frame, is ESTIMATED.
/// </summary>
public sealed partial class AccountStash
{
    /// <summary>Pages the client expects per Wombgift group.</summary>
    public const int BreachPages = 6;

    /// <summary>Wombgift base type HASH32 → its sub-stash group, as the client's key generator switches on them.</summary>
    static readonly Dictionary<uint, ulong> WombgiftGroups = new()
    {
        [0xffa4325e] = 0x01,   // Metadata/Items/Chayula/EquipmentFruit, Provisioning Wombgift
        [0x2061be73] = 0x11,   // Metadata/Items/Chayula/CurrencyFruit, Lavish Wombgift
        [0x06ceca27] = 0x21,   // Metadata/Items/Chayula/UniqueItemFruit, Ancient Wombgift
        [0x071262ba] = 0x31,   // Metadata/Items/Chayula/MiscFruit, Mysterious Wombgift
    };

    public static ulong BreachPageKey(int page, ulong group) => ((ulong)page << 56) | group;

    /// <summary>Whether a Breach page takes the item: a Wombgift of the page's own group.</summary>
    static bool BreachPageTakes(ulong key, Item item) =>
        WombgiftGroups.TryGetValue(item.TypeHash, out var group) && group == (key & 0xff);

    /// <summary>The 24 pages every Breach tab needs. Existing children are left alone; returns how many were added.</summary>
    public int EnsureBreachChildren()
    {
        lock (_lock)
        {
            int added = 0;
            for (int parent = 0, count = _tabs.Count; parent < count; parent++)
            {
                var tab = _tabs[parent].Saved;
                if (tab.Type != StashRules.Breach || tab.UniqueCategory != 0 || tab.Hidden) continue;
                var have = BreachChildren(parent).Select(i => _tabs[i].Saved.UniqueCategory).ToHashSet();
                foreach (ulong group in WombgiftGroups.Values)
                    for (int page = 0; page < BreachPages; page++)
                    {
                        ulong key = BreachPageKey(page, group);
                        if (!have.Add(key)) continue;
                        if (_tabs.Count >= ushort.MaxValue) throw new InvalidOperationException("Too many stash tabs");
                        _tabs.Add(new(new SavedTab($"{page + 1}", StashRules.Breach, tab.R, tab.G, tab.B, [],
                            Position: (ushort)(page + 1), UniqueCategory: key, Parent: (ushort)parent)));
                        added++;
                    }
            }
            if (added > 0) Persist([.. Enumerable.Range(_tabs.Count - added, added)]);
            return added;
        }
    }

    IReadOnlyList<int> BreachChildren(int parent) =>
        Enumerable.Range(0, _tabs.Count)
            .Where(i => _tabs[i].Saved.Type == StashRules.Breach && _tabs[i].Saved.UniqueCategory != 0 && _tabs[i].Saved.Parent == parent)
            .ToArray();

    /// <summary>Where a Wombgift dropped on the Breach tab goes: the first page of its group with room (the client sends
    /// the drop for the tab, as on the map tab). The tab itself for anything else, which it then refuses.</summary>
    int BreachDestination(int tab, Item item, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        if (_tabs[tab].Saved.UniqueCategory != 0 || !WombgiftGroups.TryGetValue(item.TypeHash, out var group)) return tab;
        var pages = BreachChildren(tab).ToDictionary(i => _tabs[i].Saved.UniqueCategory, i => i);
        int first = -1;
        for (int page = 0; page < BreachPages; page++)
        {
            if (!pages.TryGetValue(BreachPageKey(page, group), out int child)) continue;
            if (first < 0) first = child;
            if (CellFor(child, item, shapeOf) is not null) return child;
        }
        return first >= 0 ? first : tab;
    }

    /// <summary>Takes a Wombgift out of one of a Breach tab's hidden pages under one lock (the Genesis Tree consumes
    /// it from the page inventory the client selected). Null when the page is missing, hidden, not a Breach page, or
    /// <paramref name="match"/> rejects the item.</summary>
    public InventoryItem? TakeBreachPageMatching(int tab, uint itemId, Func<string, InventoryItem, bool> match)
    {
        InventoryItem it;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (t.Saved.Hidden || t.Saved.Type != StashRules.Breach || t.Saved.UniqueCategory == 0) return null;
            int at = t.Items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            it = t.Items[at];
            if (!match(t.Saved.Name, it)) return null;
            t.Items.RemoveAt(at);
            if (it.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
        }
        Persist(tab);
        return it;
    }
}
