using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

/// <summary>
/// An account's stash (Agents/docs/protocol/18-stash.md): its tabs and their items, shared by every character of the
/// account, the tab the stash was last on, and the account's gold (S→C 0x2aa, also shared by every character). One row
/// per account in the save database (<see cref="Saves"/>), written in a transaction after every change. A new account
/// gets <see cref="StarterTabs"/>.
/// <para>Item ids: characters number their items from 1, each on its own, so an item put into the stash gets a stash id
/// (from <see cref="FirstItemId"/>, never reused: the next id is saved) and keeps it when a character takes it out.
/// PlayerInventories does not count stash ids when it picks its next id.</para>
/// </summary>
public sealed partial class AccountStash
{
    /// <summary>Stash item ids start here (PlayerInventories counts from 1, ground items from 0x100000).</summary>
    public const uint FirstItemId = 0x40000000;

    /// <summary>Tab i's inventory id in the player's inventory manager (the player's own are 1..117, shops 0x400…).</summary>
    public const uint FirstInventoryId = 0x800;

    public static uint InventoryId(int tab) => FirstInventoryId + (uint)tab;

    /// <summary>The guild stash's tabs and items (S→C 0x7b kind 2, 0x136 kind 1) take disjoint ranges of their own so they
    /// never collide with personal (0x800..0x3fff, 14,336 tabs) or trade (0x8000..0xffff) tabs: inventory ids from 0x4000,
    /// item ids from 0x50000000.</summary>
    public const uint GuildFirstInventoryId = 0x4000, GuildFirstItemId = 0x50000000;

    /// <summary>The async-trade merchant stash's tabs and items (S→C 0x7b kind 0x63, 0x136 kind 2) take a disjoint range in
    /// manager 0 (well clear of personal 0x800..0x3fff and guild 0x4000..0x7fff): inventory ids from 0x8000, item ids from
    /// 0x60000000.</summary>
    public const uint TradeFirstInventoryId = 0x8000, TradeFirstItemId = 0x60000000;

    /// <summary>The size of each stash's item id range (personal 0x40000000…, guild 0x50000000…, trade 0x60000000…).</summary>
    const uint ItemIdRange = 0x10000000;

    /// <summary>This stash's tab i inventory id.</summary>
    public uint InventoryOf(int tab) => _firstInventoryId + (uint)tab;

    /// <summary>Whether this is the guild stash.</summary>
    public bool IsGuild => _firstInventoryId == GuildFirstInventoryId;

    /// <summary>Whether this is the async-trade merchant stash.</summary>
    public bool IsTrade => _firstInventoryId == TradeFirstInventoryId;

    /// <summary>The S→C 0x136 / C→S 0xc7 / S→C 0xc8 stash kind byte for this stash.</summary>
    public byte StashKind => IsGuild ? InstanceStash.Guild : IsTrade ? InstanceStash.Trade : InstanceStash.Personal;

    /// <summary>A tab: name, StashType row, colour, items, and its affinities (a bitset of StashTabAffinityId rows, set in the
    /// tab settings, C→S 0xd3).</summary>
    /// <summary>A tab as saved. <paramref name="Position"/>: its button's place in the panel (C→S 0xcc), null for its index.
    /// <paramref name="Parent"/>: a unique category page's Unique tab, else the folder the tab is in (0xffff none).
    /// <paramref name="Hidden"/>: left out of the panel; a deleted folder, kept so later tabs keep their places.</summary>
    public sealed record SavedTab(string Name, byte Type, byte R, byte G, byte B, List<CharacterSaves.SavedPlacement> Items, uint Affinities = 0,
        ushort? Position = null, uint Colour = 0, ulong UniqueCategory = 0, ushort Parent = ushort.MaxValue, bool Hidden = false,
        bool Public = false);

    /// <summary>LeagueQuestFlags: the league quest flags (client ids, Quests.League) the account's characters set in this
    /// stash's league, such as a Trial of Ascendancy's: every character of the league has them.</summary>
    public sealed record Save(List<SavedTab> Tabs, int LastTab = 0, uint NextItemId = FirstItemId, uint Gold = 0, System.Text.Json.JsonElement? Delve = null, Dictionary<string, string>? ModuleData = null,
        List<int>? LeagueQuestFlags = null)
    {
        /// <summary>Fields this build doesn't know (a newer build wrote them): kept as they are by the next write.</summary>
        [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    /// <summary>A StashType row's grid: StorageSlots × column 4 (NormalStash 12 × 12, QuadStash 24 × 24; the special tabs'
    /// slots are cells x = slot index of a StorageSlots-wide grid, as their layouts' FirstSlotIndex).</summary>
    public static readonly Dictionary<byte, (string Name, byte Width, byte Height)> Types = new()
    {
        [0] = ("NormalStash", 12, 12), [1] = ("PremiumStash", 12, 12), [2] = ("TradeStash", 12, 12), [3] = ("CurrencyStash", 142, 4), [4] = ("UniqueStash", 254, 4),
        [5] = ("MapStash", 12, 6), [7] = ("QuadStash", 24, 24), [8] = ("EssenceStash", 110, 4), [9] = ("FragmentStash", 255, 9),
        [6] = ("DivinationCardStash", 255, 2), [12] = ("DelveStash", 41, 4), [13] = ("BlightStash", 83, 4),
        [14] = ("UltimatumStash", 62, 5), [15] = ("DeliriumStash", 88, 1),
        [17] = ("FlaskStash", 250, 4), [18] = ("GemStash", 250, 2), [22] = ("BreachStash", 1, 1),
    };

    /// <summary>The hidden sub-stash key of a page (Map, Unique or Breach child) the client binds to its inventory
    /// (S→C 0xc0 flag bit 3, raw u64 LE); 0 for an ordinary tab.</summary>
    public ulong SubTabKey(int tab)
    {
        lock (_lock) return tab >= 0 && tab < _tabs.Count ? _tabs[tab].Saved.UniqueCategory : 0;
    }

    /// <summary>The tabs every account starts with: two normal tabs, two premium tabs, a quad tab and the special tabs
    /// whose StashType the client supports (StashAvailabilities lists Divination, Delve, Blight and Ultimatum as not).</summary>
    static readonly SavedTab[] StarterTabs =
    [
        new("1", 0, 0x7c, 0x54, 0x36, []), new("2", 0, 0x7c, 0x54, 0x36, []), new("3", 0, 0x7c, 0x54, 0x36, []), new("4", 0, 0x7c, 0x54, 0x36, []),
        new("Premium", 1, 0x2c, 0x6e, 0xc8, []), new("Loot", 1, 0xc8, 0x8c, 0x1e, []),
        new("Quad", 7, 0x8a, 0x2b, 0xe2, []),
        new("Currency", 3, 0xd2, 0xb4, 0x28, []), new("Essence", 8, 0x3c, 0xb4, 0x50, []),
        new("Fragment", 9, 0xa0, 0x3c, 0x3c, []), new("Map", 5, 0x50, 0x82, 0xb4, []),
        new("Flask", 17, 0xb4, 0x28, 0x28, []), new("Gem", 18, 0x28, 0xa0, 0x78, []),
        new("Delve", 12, 0x8c, 0x64, 0x3c, []), new("Blight", 13, 0x5a, 0xa0, 0x3c, []),
        new("Unique", 4, 0xaf, 0x60, 0x25, []), new("Delirium", 15, 0x78, 0x78, 0x78, []), new("Breach", 22, 0x8c, 0x3c, 0xb4, []),
        new("Divination", 6, 0x3c, 0x78, 0xc8, []), new("Ultimatum", 14, 0xb4, 0x8c, 0x3c, []),
    ];

    sealed class TabState(SavedTab saved)
    {
        public SavedTab Saved = saved;
        public readonly List<InventoryItem> Items = [];
        public uint Revision;
        // A Breach page (AccountStash.Breach): its grid is not in the client data; 12 × 8 fills the panel's frame (run
        // 20261208-142814: a 12 × 12 grid ran four rows past it), ESTIMATED.
        public (byte W, byte H) Grid => Saved is { Type: StashRules.Breach, UniqueCategory: not 0 } ? ((byte)12, (byte)8)
            : GridOf(Saved.Type);
    }

    /// <summary>A tab type's grid: its <see cref="Types"/> size, as <see cref="GameEvents.StashTabGrid"/>'s subscribers
    /// change it (kept until a subscriber is added or removed: the grid is read for every cell a search tries).</summary>
    public static (byte Width, byte Height) GridOf(byte type)
    {
        var grid = Types.TryGetValue(type, out var t) ? (t.Width, t.Height) : ((byte)12, (byte)12);
        if (!GameEvents.StashTabGrid.Any) return grid;
        long revision = GameEvents.StashTabGrid.Revision;
        var cache = Volatile.Read(ref _grids);
        while (cache.Revision < revision)
        {
            var next = new GridCache(revision, new());
            var prior = Interlocked.CompareExchange(ref _grids, next, cache);
            if (ReferenceEquals(prior, cache)) { cache = next; break; }
            cache = prior;
        }
        if (cache.Revision == revision && cache.Sizes.TryGetValue(type, out var cached)) return cached;
        var resolved = GameEvents.WithStashTabGrid(type, grid);
        if (cache.Revision == revision && GameEvents.StashTabGrid.Revision == revision)
            cache.Sizes.TryAdd(type, resolved);
        return resolved;
    }

    sealed record GridCache(long Revision, ConcurrentDictionary<byte, (byte Width, byte Height)> Sizes);
    static GridCache _grids = new(-1, new());

    static readonly ConcurrentDictionary<string, AccountStash> ByAccount = new(Saves.SaveNames);
    static readonly JsonSerializerOptions Opts = CharacterSaves.Opts;

    readonly string _account;
    readonly List<TabState> _tabs = [];
    readonly Lock _lock = new();
    int _lastTab;
    uint _nextItemId = FirstItemId;
    uint _firstItemId = FirstItemId, _firstInventoryId = FirstInventoryId;
    bool OwnId(uint id) => id >= _firstItemId && id < _firstItemId + ItemIdRange;
    uint _gold;
    Dictionary<string, string> _moduleData = [];
    SortedSet<int> _leagueQuestFlags = [];
    ModCatalog? _mods;  // to save mods by their Mods.dat Id
    Dictionary<string, JsonElement>? _unknown;  // fields of a newer build's save, written back as they are
    bool _stale;  // dropped after a failed save: the database has the stash as it is
    bool _itemsInHeader;  // loaded from a stash saved before tabs had rows: the next save writes every tab
    bool _publicTabsDirty;  // set only when a tab's Public flag changes
    bool _itemNotesDirty;   // set only when an item's Note is changed or a noted item moves/leaves
    StashRules _rules = new();  // what each tab type holds (the catalog's)
    const string PublicTabsModuleKey = "stash.public-tabs.v1";
    const string ItemNotesModuleKey = "stash.item-notes.v1";

    AccountStash(string account) => _account = account;

    /// <summary>The stash key of an account in a league: every league has its own stash and gold. Standard (and a
    /// character without a league) keeps the account's own key, so the stash it had before leagues counted stays there.</summary>
    public static string Key(string account, string? league) => GameServer.Core.Accounts.LeagueCatalog.StashKey(account, league);

    /// <summary>The account's stash, loaded from the save database or made with the starter tabs. A saved item the game
    /// data doesn't know stops the load (<see cref="UnknownSavedItemException"/>) and the save stays as it is.</summary>
    public static AccountStash For(string account, ItemCatalog catalog) => Create(account, catalog, FirstInventoryId, FirstItemId, StarterTabs);

    /// <summary>Shared league-wide storage key for <see cref="IPlayerWorld.LeagueData"/> (across all accounts in the league).</summary>
    public static string LeagueKey(string? league)
    {
        string normalized = string.IsNullOrWhiteSpace(league) ? GameServer.Core.Accounts.LeagueCatalog.Standard : league.Trim();
        return "league:" + normalized;
    }

    /// <summary>Shared league-wide module data container persisted in <c>characters.db</c>, shared across all accounts
    /// and characters playing in <paramref name="league"/>.</summary>
    public static AccountStash ForLeague(string? league, ItemCatalog catalog) =>
        Create(LeagueKey(league), catalog, FirstInventoryId, FirstItemId, []);

    /// <summary>Shared module-data container for a guild hideout, persisted in <c>characters.db</c> under a canonical
    /// key without double-prefixing <c>guild:</c> or allocating unused guild stash starter tabs.</summary>
    public static AccountStash ForGuildData(string guildOwner, ItemCatalog catalog)
    {
        string normalized = guildOwner.StartsWith("guild:", StringComparison.OrdinalIgnoreCase)
            ? guildOwner[6..]
            : guildOwner;
        return Create("guild-hideout:" + normalized, catalog, GuildFirstInventoryId, GuildFirstItemId, []);
    }

    /// <summary>The guild stash of the account (no guilds yet: each account is its own guild), scoped to the full league.
    /// Standard retains the legacy "guild:&lt;account&gt;" key. SSF never opens or creates a guild stash.</summary>
    public static AccountStash ForGuild(string account, ItemCatalog catalog, string? league = null, bool solo = false) =>
        solo ? throw new InvalidOperationException("Guild storage is unavailable in Solo Self-Found.")
            : Create("guild:" + Key(account, league), catalog, GuildFirstInventoryId, GuildFirstItemId, GuildStarterTabs);

    /// <summary>The tabs a guild stash starts with.</summary>
    static readonly SavedTab[] GuildStarterTabs =
    [
        new("Guild 1", 1, 0x1e, 0x8c, 0x3c, []), new("Guild 2", 1, 0x1e, 0x8c, 0x3c, []), new("Guild Quad", 7, 0x8a, 0x2b, 0xe2, []),
    ];

    /// <summary>The async-trade merchant stash of the account, scoped to the league. Refused in SSF.</summary>
    public static AccountStash ForTrade(string account, ItemCatalog catalog, string? league = null, bool solo = false) =>
        solo ? throw new InvalidOperationException("Async-trade storage is unavailable in Solo Self-Found.")
            : Create("trade:" + Key(account, league), catalog, TradeFirstInventoryId, TradeFirstItemId, TradeStarterTabs);

    /// <summary>The starter tabs for an async-trade merchant stash (StashType row 2 TradeStash, 12 × 12).</summary>
    static readonly SavedTab[] TradeStarterTabs =
    [
        new("Merchant Tab 1", StashRules.Trade, 0x2c, 0x6e, 0xc8, [], Public: true),
        new("Merchant Tab 2", StashRules.Trade, 0xc8, 0x8c, 0x1e, [], Public: true),
    ];

    const string TradeEarningsModuleKey = "async-trade.earnings.v1";
    const string TradeHistoryModuleKey = "async-trade.history.v1";

    /// <summary>One persisted async-trade sale history record.</summary>
    public sealed record SavedTradeSale(ulong Timestamp, uint CurrencyTypeHash, uint CurrencyAmount, bool Sold, CharacterSaves.SavedItem Item);

    /// <summary>Current async-trade earnings currency balances saved in this stash.</summary>
    public IReadOnlyList<InstanceAsyncTrade.EarningBalance> TradeEarnings()
    {
        lock (_lock)
        {
            var map = ReadTradeEarningsLocked();
            return [.. map.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).Select(kv => new InstanceAsyncTrade.EarningBalance(kv.Key, kv.Value))];
        }
    }

    /// <summary>Credits async-trade earnings currency atomically and persists.</summary>
    public uint AddTradeEarnings(uint currencyTypeHash, uint amount)
    {
        if (currencyTypeHash == 0 || amount == 0) return 0;
        uint next;
        lock (_lock)
        {
            var map = ReadTradeEarningsLocked();
            ulong sum = (ulong)map.GetValueOrDefault(currencyTypeHash) + amount;
            next = (uint)Math.Min(sum, uint.MaxValue);
            map[currencyTypeHash] = next;
            WriteTradeEarningsLocked(map);
        }
        Persist();
        return next;
    }

    /// <summary>Debits up to <paramref name="amount"/> of <paramref name="currencyTypeHash"/> from saved async-trade
    /// earnings if available. Returns false without mutation if insufficient balance.</summary>
    public bool TryDebitTradeEarnings(uint currencyTypeHash, uint amount, out uint remaining)
    {
        remaining = 0;
        if (currencyTypeHash == 0 || amount == 0) return false;
        lock (_lock)
        {
            var map = ReadTradeEarningsLocked();
            uint held = map.GetValueOrDefault(currencyTypeHash);
            if (held < amount) { remaining = held; return false; }
            remaining = held - amount;
            if (remaining == 0) map.Remove(currencyTypeHash);
            else map[currencyTypeHash] = remaining;
            WriteTradeEarningsLocked(map);
        }
        Persist();
        return true;
    }

    /// <summary>Persisted async-trade sale history entries (oldest or insertion order, capped at 200).</summary>
    public IReadOnlyList<SavedTradeSale> TradeSaleHistory()
    {
        lock (_lock) return ReadTradeHistoryLocked();
    }

    /// <summary>Appends an async-trade sale history record and persists.</summary>
    public void RecordTradeSale(ulong timestamp, uint currencyTypeHash, uint currencyAmount, bool sold, Item item)
    {
        lock (_lock)
        {
            var list = ReadTradeHistoryLocked();
            list.Add(new SavedTradeSale(timestamp, currencyTypeHash, currencyAmount, sold, CharacterSaves.ToSaved(item, _mods)));
            if (list.Count > 200) list.RemoveRange(0, list.Count - 200);
            _moduleData[TradeHistoryModuleKey] = JsonSerializer.Serialize(list, Opts);
        }
        Persist();
    }

    Dictionary<uint, uint> ReadTradeEarningsLocked()
    {
        if (!_moduleData.TryGetValue(TradeEarningsModuleKey, out var json) || string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<uint, uint>>(json, Opts) ?? []; }
        catch (JsonException) { return []; }
    }

    void WriteTradeEarningsLocked(Dictionary<uint, uint> map)
    {
        if (map.Count > 0) _moduleData[TradeEarningsModuleKey] = JsonSerializer.Serialize(map, Opts);
        else _moduleData.Remove(TradeEarningsModuleKey);
    }

    List<SavedTradeSale> ReadTradeHistoryLocked()
    {
        if (!_moduleData.TryGetValue(TradeHistoryModuleKey, out var json) || string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<SavedTradeSale>>(json, Opts) ?? []; }
        catch (JsonException) { return []; }
    }

    static AccountStash Create(string account, ItemCatalog catalog, uint firstInventoryId, uint firstItemId, SavedTab[] starter) =>
        ByAccount.GetOrAdd(account, name =>
        {
            var stash = new AccountStash(name) { _mods = catalog.Mods, _rules = catalog.Stash, _firstInventoryId = firstInventoryId, _firstItemId = firstItemId };
            var save = Load(name);
            stash._moduleData = save?.ModuleData is { } saved ? new(saved) : [];
            var publicTabs = stash._moduleData.TryGetValue(PublicTabsModuleKey, out var pubJson)
                ? JsonSerializer.Deserialize<HashSet<int>>(pubJson) ?? [] : new HashSet<int>();
            var itemNotes = stash._moduleData.TryGetValue(ItemNotesModuleKey, out var notesJson)
                ? JsonSerializer.Deserialize<Dictionary<uint, string>>(notesJson) ?? [] : new Dictionary<uint, string>();
            var headers = save?.Tabs ?? [.. starter];
            // A stash saved before a starter tab existed gets it at the end: a special tab type it has none of (Delve,
            // Blight, Unique …: 2026-10-22), or a normal tab "3" / "4" (the real game starts with four).
            var added = save is null ? [] : starter.Where(s => s.Type is not (0 or 1 or 2 or 7) ? headers.All(h => h.Type != s.Type)
                : s.Type == 0 && headers.All(h => h.Type != 0 || h.Name != s.Name)).ToList();
            if (added.Count > 0) headers = [.. headers, .. added];
            using (save is not null && Saves.IsOpen ? SaveRows.PrefetchStashTabs(Saves.Db, name, headers.Count) : null)
            for (int i = 0; i < headers.Count; i++)
            {
                // A merchant tab is always Public (retail); one saved before that rule gets the flag here.
                bool isPublic = headers[i].Public || publicTabs.Contains(i) || headers[i] is { Type: StashRules.Trade, Hidden: false };
                if (isPublic && !publicTabs.Contains(i)) stash._publicTabsDirty = true;
                var header = headers[i] with { Items = [], Public = isPublic };
                var tab = new TabState(header);
                // Each tab's items are a row of their own; a stash saved before that (imported) keeps them in its header,
                // and its first save gives every tab its row.
                var items = Saves.LoadStashTab(name, i);
                if (items is null && headers[i].Items.Count > 0) stash._itemsInHeader = true;
                foreach (var p in items ?? headers[i].Items)
                {
                    var loadedItem = CharacterSaves.FromSaved(p.Item, catalog);
                    if (loadedItem.Note is null && itemNotes.TryGetValue(p.Id, out var note))
                        loadedItem = loadedItem with { Note = note };
                    tab.Items.Add(new InventoryItem(p.Id, p.X, p.Y, loadedItem));
                }
                stash._tabs.Add(tab);
            }
            stash._lastTab = Math.Clamp(save?.LastTab ?? 0, 0, Math.Max(0, stash._tabs.Count - 1));
            // Never below an id handed out before (an item that left for a character keeps its stash id).
            uint used = stash._tabs.SelectMany(t => t.Items).Select(i => i.Id).Where(stash.OwnId).DefaultIfEmpty(firstItemId - 1).Max();
            stash._nextItemId = Math.Max(save?.NextItemId is uint next && stash.OwnId(next) ? next : firstItemId, used + 1);
            stash._gold = save?.Gold ?? 0;
            stash._leagueQuestFlags = [.. save?.LeagueQuestFlags ?? []];
            // A save from before Delve was a module: its equipment becomes that module's text.
            if (save?.Delve is { } legacy) stash._moduleData.TryAdd("delve", legacy.GetRawText());
            stash._unknown = save?.Unknown;
            if (save is null) stash.Persist([.. Enumerable.Range(0, stash._tabs.Count)]);
            else if (added.Count > 0) stash.Persist([.. Enumerable.Range(stash._tabs.Count - added.Count, added.Count)]);
            else if (stash.Repair(i => catalog.ByHash(i.TypeHash) is { } t ? new PlayerInventories.Shape(t.Width, t.Height, t.Class) : null) is { Count: > 0 } repaired)
                stash.Persist([.. repaired]);
            // A map tab gets a page per tier (#477): the client shows a map only on a page of its own.
            stash.EnsureMapChildren();
            stash.EnsureBreachChildren();
            stash.EnsureUniqueChildren();
            return stash;
        });

    // A stash that can't be read throws UnreadableSaveException and stays as it is, instead of becoming the starter tabs,
    // which For would write over it.
    static Save? Load(string account) => Saves.LoadStash(account);

    /// <summary>Saves the stash's header (tabs, last tab, next item id, gold: small) and the items of the tabs that
    /// changed, in one transaction: a click in one tab writes that tab, not the whole stash.</summary>
    void Persist(params int[] changedTabs) => Persist(false, changedTabs);

    void Persist(bool onlyGold, params int[] changedTabs) => Saves.Atomically(() =>
    {
        if (_stale) throw new InvalidOperationException($"stash of {_account}: changed on a copy dropped after a failed save");
        // A failed save leaves this copy ahead of the database: drop it, the next use loads the stash as saved.
        Saves.Db.OnRollback(() =>
        {
            _stale = true;
            ByAccount.TryRemove(new KeyValuePair<string, AccountStash>(_account, this));
        });
        // Copied under the stash's lock, inside the transaction: an older copy never lands after a newer one.
        Save header;
        List<(int Tab, List<CharacterSaves.SavedPlacement> Items)> tabs;
        lock (_lock)
        {
            if (onlyGold && !_itemsInHeader && !_publicTabsDirty && !_itemNotesDirty &&
                Saves.TryPutPinnedStashGold(_account, this, _gold, _nextItemId)) return;
            if (_publicTabsDirty)
            {
                var publicTabs = Enumerable.Range(0, _tabs.Count).Where(i => _tabs[i].Saved.Public).ToList();
                if (publicTabs.Count > 0) _moduleData[PublicTabsModuleKey] = JsonSerializer.Serialize(publicTabs);
                else _moduleData.Remove(PublicTabsModuleKey);
                _publicTabsDirty = false;
            }
            if (_itemNotesDirty)
            {
                var itemNotes = new Dictionary<uint, string>();
                foreach (var tab in _tabs)
                    foreach (var it in tab.Items)
                        if (it.Item.Note is { Length: > 0 } note) itemNotes[it.Id] = note;
                if (itemNotes.Count > 0) _moduleData[ItemNotesModuleKey] = JsonSerializer.Serialize(itemNotes);
                else _moduleData.Remove(ItemNotesModuleKey);
                _itemNotesDirty = false;
            }
            header = new Save([.. _tabs.Select(t => t.Saved with { Items = [] })], _lastTab, _nextItemId, _gold, null, new(_moduleData),
                [.. _leagueQuestFlags]) { Unknown = _unknown };
            var write = _itemsInHeader ? Enumerable.Range(0, _tabs.Count) : changedTabs.Distinct();
            tabs = [.. write.Select(i => (i,
                _tabs[i].Items.Select(it => new CharacterSaves.SavedPlacement(it.Id, it.X, it.Y, CharacterSaves.ToSaved(it.Item, _mods))).ToList()))];
            _itemsInHeader = false;   // a rollback drops this whole copy
        }
        Saves.PutStash(_account, header, this);
        foreach (var (tab, items) in tabs) Saves.PutStashTab(_account, tab, items);
    });

    public int Count { get { lock (_lock) return _tabs.Count; } }

    public bool AnyOwnedItem(Func<Item, bool> match)
    {
        lock (_lock) return _tabs.Any(tab => tab.Items.Any(item => match(item.Item)));
    }

    /// <summary>The tabs the player sees, in folders or not. A map tab's 191 hidden pages are children with a unique
    /// category, so counting <see cref="Count"/> would inflate a 20-tab stash to 211 and refuse every new tab.</summary>
    public int VisibleCount
    {
        get { lock (_lock) return _tabs.Count(t => t.Saved.UniqueCategory == 0 && !t.Saved.Hidden); }
    }

    /// <summary>Whether the tab is one the panel shows as a tab of its own (in a folder or not): not a page of a Map or
    /// Unique tab, and not removed.</summary>
    public bool IsShownTab(int tab)
    {
        lock (_lock) return tab >= 0 && tab < _tabs.Count && _tabs[tab].Saved is { UniqueCategory: 0, Hidden: false };
    }

    /// <summary>Appends <paramref name="count"/> tabs of one type and saves the header (the new tabs have no items, so no
    /// tab row is written). What a tab is called and its colour are the caller's: the stash appends what it is given and
    /// makes the names unique. The client's tab list (0x21, sent on entering an area) shows them next time.</summary>
    public IReadOnlyList<int> AddTabs(byte type, int count, string namePrefix, byte r, byte g, byte b)
    {
        if (!Types.ContainsKey(type)) throw new ArgumentOutOfRangeException(nameof(type), $"no stash type {type}");
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), "at least one tab");
        if (string.IsNullOrWhiteSpace(namePrefix)) throw new ArgumentException("a tab name prefix", nameof(namePrefix));
        List<int> added;
        lock (_lock)
        {
            if (_stale) throw new InvalidOperationException($"stash of {_account}: changed on a copy dropped after a failed save");
            if (_tabs.Count + count > ushort.MaxValue) throw new InvalidOperationException("the tab list is full");
            string prefix = namePrefix.Trim();
            var names = _tabs.Select(t => t.Saved.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            added = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                int n = 1;
                string name;
                do name = $"{prefix} {n++}"; while (!names.Add(name));
                _tabs.Add(new TabState(new SavedTab(name, type, r, g, b, [], Public: type == StashRules.Trade)));
                if (type == StashRules.Trade) _publicTabsDirty = true;
                added.Add(_tabs.Count - 1);
            }
        }
        Persist();
        return added;
    }

    /// <summary>The account's gold (S→C 0x2aa).</summary>
    public uint Gold { get { lock (_lock) return _gold; } }


    static bool IsInternalModuleKey(string key) =>
        key is PublicTabsModuleKey or ItemNotesModuleKey or TradeEarningsModuleKey or TradeHistoryModuleKey;

    /// <summary>A module's saved text (IPlayerWorld.AccountData / IPlayerWorld.LeagueData).</summary>
    public string? ModuleData(string key) { lock (_lock) return IsInternalModuleKey(key) ? null : _moduleData.GetValueOrDefault(key); }

    /// <summary>Changes a module's saved text; a null result changes nothing.</summary>
    public bool ChangeModuleData(string key, Func<string?, string?> change) =>
        !IsInternalModuleKey(key) && Saves.Atomically(() =>
        {
            bool hadPrevious;
            string? previous;
            lock (_lock)
            {
                hadPrevious = _moduleData.TryGetValue(key, out previous);
                if (change(previous) is not { } next) return false;
                _moduleData[key] = next;
            }
            Saves.Db.OnRollback(() =>
            {
                lock (_lock)
                {
                    if (hadPrevious) _moduleData[key] = previous!;
                    else _moduleData.Remove(key);
                }
            });
            Persist();
            return true;
        });

    /// <summary>Removes a module's saved key atomically; true when the key existed and was removed.</summary>
    public bool RemoveModuleData(string key) =>
        !IsInternalModuleKey(key) && Saves.Atomically(() =>
        {
            string? previous;
            lock (_lock)
                if (!_moduleData.Remove(key, out previous)) return false;
            Saves.Db.OnRollback(() =>
            {
                lock (_lock) _moduleData[key] = previous;
            });
            Persist();
            return true;
        });

    /// <summary>Lists saved module data keys (optionally filtered by ordinal <paramref name="prefix"/>), sorted ordinally.</summary>
    public IReadOnlyList<string> ModuleDataKeys(string? prefix = null)
    {
        lock (_lock)
        {
            IEnumerable<string> keys = _moduleData.Keys.Where(k => !IsInternalModuleKey(k));
            if (!string.IsNullOrEmpty(prefix))
                keys = keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal));
            return [.. keys.OrderBy(k => k, StringComparer.Ordinal)];
        }
    }

    /// <summary>Result of an atomic league quest flag update on <see cref="AccountStash"/>.</summary>
    public readonly record struct LeagueQuestFlagTransition(bool Changed, IReadOnlyList<int> NewlySet);

    /// <summary>The league quest flags saved for the account's characters in this stash's league.</summary>
    public IReadOnlyList<int> LeagueQuestFlags { get { lock (_lock) return [.. _leagueQuestFlags]; } }

    /// <summary>Atomically sets (or clears) league quest flags and returns whether any changed plus the newly set flags.</summary>
    public LeagueQuestFlagTransition ApplyLeagueQuestFlags(IReadOnlyList<int> flags, bool on = true)
    {
        List<int>? changedFlags = null;
        lock (_lock)
        {
            for (int i = 0; i < flags.Count; i++)
            {
                int flag = flags[i];
                if (on)
                {
                    if (_leagueQuestFlags.Add(flag))
                        (changedFlags ??= []).Add(flag);
                }
                else if (_leagueQuestFlags.Remove(flag))
                {
                    (changedFlags ??= []).Add(flag);
                }
            }
            if (changedFlags is null)
                return new LeagueQuestFlagTransition(false, []);
        }
        Persist();
        return new LeagueQuestFlagTransition(true, on ? changedFlags : []);
    }

    /// <summary>Sets (or clears) league quest flags; whether any changed (only then is the stash saved).</summary>
    public bool ChangeLeagueQuestFlags(IEnumerable<int> flags, bool on = true) =>
        ApplyLeagueQuestFlags(flags as IReadOnlyList<int> ?? [.. flags], on).Changed;

    /// <summary>Adds gold (or takes it, with a negative amount, down to 0); the account's gold after.</summary>
    public uint AddGold(long delta)
    {
        uint gold;
        lock (_lock) gold = _gold = (uint)Math.Clamp(_gold + delta, 0, uint.MaxValue);
        Persist(onlyGold: true);
        return gold;
    }

    /// <summary>Takes <paramref name="cost"/> gold if the account has that much; the account's gold after, or null when
    /// it has less (nothing is taken).</summary>
    public uint? TrySpendGold(long cost)
    {
        uint gold;
        lock (_lock)
        {
            if (cost < 0 || cost > _gold) return null;
            gold = _gold -= (uint)cost;
        }
        if (cost > 0) Persist(onlyGold: true);
        return gold;
    }

    /// <summary>The tab the stash opens on: the last one the client showed (C→S 0xc7).</summary>
    public int LastTab { get { lock (_lock) return _lastTab; } }

    public void SetLastTab(int tab)
    {
        tab = UniqueParent(tab);
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || tab == _lastTab) return;
            _lastTab = tab;
        }
        Persist();
    }

    /// <summary>The <c>StashTabAffinityId</c> bitmask configured on <paramref name="tab"/>, or 0 if out of range.</summary>
    public uint AffinitiesOfTab(int tab)
    {
        lock (_lock) return tab >= 0 && tab < _tabs.Count ? _tabs[tab].Saved.Affinities : 0u;
    }

    /// <summary>Finds the first visible non-public tab in panel order whose configured affinities match <paramref name="item"/>
    /// (including Unique/Map parent tabs), or null when no affinity tab matches.</summary>
    public int? FindAffinityTab(Item item, Func<Item, PlayerInventories.Shape?>? shapeOf = null)
    {
        lock (_lock)
        {
            if (_rules.IsQuestItem(item.TypeHash)) return null;
            uint itemMask = 0;
            foreach (int affinity in _rules.AffinitiesOf(item.TypeHash))
                if (affinity is > 0 and < 32) itemMask |= 1u << affinity;
            if (itemMask == 0) return null;

            int best = -1;
            int bestPosition = int.MaxValue;
            for (int i = 0; i < _tabs.Count; i++)
            {
                var saved = _tabs[i].Saved;
                if (saved.Hidden || saved.Public || saved.UniqueCategory != 0 || saved.Type == StashRules.Folder) continue;
                if ((saved.Affinities & itemMask) == 0) continue;

                // Validate that the tab (or its Unique/Map/Breach destination child) can actually hold this item.
                int dest = i;
                if (saved.Type == StashRules.Unique)
                {
                    dest = UniqueDestination(i, item);
                    if (dest < 0) continue;
                }
                else if (saved.Type is StashRules.Map or StashRules.Breach)
                {
                    if (shapeOf is not null)
                    {
                        dest = MapDestination(i, item, shapeOf);
                        if (dest == i || !Holds(dest, item)) continue;
                    }
                    else if (saved.Type == StashRules.Map ? MapIdentity(item).Group < 0 : !WombgiftGroups.ContainsKey(item.TypeHash)) continue;
                }
                else if (!Holds(i, item)) continue;

                int pos = saved.Position ?? i;
                if (pos < bestPosition || (pos == bestPosition && i < best))
                {
                    best = i;
                    bestPosition = pos;
                }
            }
            return best >= 0 ? best : null;
        }
    }

    const string LockerAffinitiesKey = "stash.locker-affinities";
    const string LegacyChartLockerAffinitiesKey = "qol.chart-locker-affinities";
    const string InvitedHideoutNpcsKey = "hideout.invited-npcs";

    /// <summary>Saved bitmask of enabled league locker affinities (bits 22..28, matching S→C 0x0021 and C→S 0x00d3).</summary>
    public uint LockerAffinities
    {
        get
        {
            if (ModuleData(LockerAffinitiesKey) is string raw && uint.TryParse(raw, out uint saved))
                return saved & InstanceStash.AllLockerAffinitiesMask;
            if (uint.TryParse(ModuleData(LegacyChartLockerAffinitiesKey), out uint legacy))
                return legacy & InstanceStash.AllLockerAffinitiesMask;
            return 0;
        }
    }

    /// <summary>Updates the saved league locker affinity bitmask (C→S 0x00d3 with tab 0xffff).</summary>
    public uint SetLockerAffinities(IEnumerable<(byte Affinity, bool On)> changes)
    {
        uint now = LockerAffinities;
        foreach (var (affinity, on) in changes)
            if (InstanceStash.IsLockerAffinity(affinity))
                now = on ? now | (1u << affinity) : now & ~(1u << affinity);
        ChangeModuleData(LockerAffinitiesKey, _ => now.ToString());
        return now;
    }

    /// <summary>Snapshot of all hideout NPC metadata ids invited for this account &amp; league.</summary>
    public HashSet<string> InvitedHideoutNpcs()
    {
        lock (_lock) return InvitedHideoutNpcsLocked();
    }

    HashSet<string> InvitedHideoutNpcsLocked()
    {
        if (!_moduleData.TryGetValue(InvitedHideoutNpcsKey, out var raw) || string.IsNullOrEmpty(raw))
            return new(StringComparer.OrdinalIgnoreCase);
        return raw.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether the given hideout NPC metadata id has been invited to this league's Hideout.</summary>
    public bool IsHideoutNpcInvited(string hideoutNpcId)
    {
        if (string.IsNullOrWhiteSpace(hideoutNpcId)) return false;
        var raw = ModuleData(InvitedHideoutNpcsKey);
        if (string.IsNullOrEmpty(raw)) return false;
        foreach (var part in raw.Split('|', StringSplitOptions.RemoveEmptyEntries))
            if (part.Equals(hideoutNpcId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Persists a hideout NPC invitation for this account &amp; league. Returns true when newly added.</summary>
    public bool InviteHideoutNpc(string hideoutNpcId)
    {
        if (string.IsNullOrWhiteSpace(hideoutNpcId)) return false;
        bool added = false;
        ChangeModuleData(InvitedHideoutNpcsKey, old =>
        {
            var set = new HashSet<string>(
                (old ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries),
                StringComparer.OrdinalIgnoreCase);
            added = set.Add(hideoutNpcId);
            return string.Join('|', set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        });
        return added;
    }

    /// <summary>Turns tab affinities on or off (the tab settings' check mark, C→S 0xd3; rows of StashTabAffinityId, up to
    /// 31). Returns the tab's affinities after, or null when there is no such tab.</summary>
    public uint? SetAffinities(int tab, IEnumerable<(byte Affinity, bool On)> changes)
    {
        uint now;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            now = _tabs[tab].Saved.Affinities;
            foreach (var (affinity, on) in changes.Where(c => c.Affinity is > 0 and < 32))
                now = on ? now | 1u << affinity : now & ~(1u << affinity);
            if (now == _tabs[tab].Saved.Affinities) return now;
            _tabs[tab].Saved = _tabs[tab].Saved with { Affinities = now };
        }
        Persist();
        return now;
    }

    /// <summary>Keeps the tab buttons' order the panel sends (C→S 0xcc: tab index → position). Returns how many tabs moved.</summary>
    public int SetPositions(IEnumerable<(ushort Index, ushort Position)> order)
    {
        int moved = 0;
        lock (_lock)
            foreach (var (index, position) in order)
            {
                if (index >= _tabs.Count || (_tabs[index].Saved.Position ?? index) == position) continue;
                _tabs[index].Saved = _tabs[index].Saved with { Position = position };
                moved++;
            }
        if (moved > 0) Persist();
        return moved;
    }

    /// <summary>Every tab but the free normal ones (StashType 0) and folders (16) is premium, as bought tabs are in the real
    /// game: the tab settings then offer the name and colour (record flag 0x02).</summary>
    static bool IsPremium(byte type) => type is not (0 or 16);

    /// <summary>Renames a premium tab or a folder (C→S 0xcd; the settings send it for either, 0x14025b9b0). False for no
    /// such tab, another tab that is not premium or an empty name.</summary>
    public bool Rename(int tab, string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 64) return false;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || !IsPremium(_tabs[tab].Saved.Type) && _tabs[tab].Saved.Type != StashRules.Folder) return false;
            if (_tabs[tab].Saved.Name == name) return true;
            _tabs[tab].Saved = _tabs[tab].Saved with { Name = name };
        }
        Persist();
        return true;
    }

    /// <summary>
    /// A tab into a folder or out of one (C→S 0xd1, from the tab settings' Folder box or a drag in the tab list):
    /// <paramref name="folder"/> 0xffff takes it out, the tab's own index makes a new folder that holds it (the client's
    /// "Create New Folder": its sender 0x14216dd20 leaves its own record alone only then), and a folder's index puts it
    /// there. A new folder reuses a deleted one, so the tabs after it keep their places, and stands where the tab stood.
    /// Folders do not go into folders, nor do the pages of a Map or Unique tab. The new folder's index, the folder's, or
    /// 0xffff out; null when refused.
    /// </summary>
    public int? MoveToFolder(int tab, int folder)
    {
        int result;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || _tabs[tab].Saved is { Hidden: true } or { UniqueCategory: not 0 }
                || _tabs[tab].Saved.Type == StashRules.Folder) return null;
            var saved = _tabs[tab].Saved;
            // A page of a Map or Unique tab stays with that tab.
            if (saved.Parent != ushort.MaxValue && (saved.Parent >= _tabs.Count || _tabs[saved.Parent].Saved.Type != StashRules.Folder)) return null;
            if (folder == ushort.MaxValue)
            {
                if (saved.Parent == ushort.MaxValue) return folder;
                _tabs[tab].Saved = saved with { Parent = ushort.MaxValue };
                result = folder;
            }
            else if (folder == tab)
            {
                int reused = _tabs.FindIndex(t => t.Saved is { Type: StashRules.Folder, Hidden: true });
                if (reused < 0 && _tabs.Count >= ushort.MaxValue) return null;
                // As retail's (3.30 capture): every new folder is "New Folder", colourless.
                var made = new SavedTab("New Folder", StashRules.Folder, 0, 0, 0, [], Position: saved.Position ?? (ushort)tab);
                if (reused >= 0) _tabs[reused].Saved = made;
                else _tabs.Add(new TabState(made));
                result = reused >= 0 ? reused : _tabs.Count - 1;
                _tabs[tab].Saved = saved with { Parent = (ushort)result };
            }
            else
            {
                if (folder < 0 || folder >= _tabs.Count || _tabs[folder].Saved is not { Type: StashRules.Folder, Hidden: false }) return null;
                if (saved.Parent == folder) return folder;
                _tabs[tab].Saved = saved with { Parent = (ushort)folder };
                result = folder;
            }
        }
        Persist();
        return result;
    }

    /// <summary>
    /// Removes a tab with what is in it: the record stays, hidden from the panel, so the tabs after it keep their places
    /// and inventory ids. A Map or Unique tab's pages go with it, a folder's tabs move out of it. The items removed, or
    /// null for no such tab (a page, or one already removed).
    /// </summary>
    public int? RemoveTab(int tab)
    {
        int removed = 0;
        var changed = new List<int>();
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || _tabs[tab].Saved is not { UniqueCategory: 0, Hidden: false }) return null;
            for (int i = 0; i < _tabs.Count; i++)
            {
                var t = _tabs[i];
                if (i == tab || t.Saved.UniqueCategory != 0 && t.Saved.Parent == tab)
                {
                    removed += t.Items.Count;
                    if (t.Items.Count > 0)
                    {
                        if (t.Items.Any(it => it.Item.Note is { Length: > 0 })) _itemNotesDirty = true;
                        t.Items.Clear();
                        t.Revision++;
                        changed.Add(i);
                    }
                    if (t.Saved.Public) _publicTabsDirty = true;
                    t.Saved = t.Saved with { Hidden = true, Public = false, Affinities = 0, Parent = i == tab ? ushort.MaxValue : t.Saved.Parent };
                }
                else if (t.Saved.UniqueCategory == 0 && t.Saved.Parent == tab) t.Saved = t.Saved with { Parent = ushort.MaxValue };
            }
            if (_tabs[_lastTab].Saved is { Hidden: true } or { UniqueCategory: not 0 })
                _lastTab = Math.Max(0, _tabs.FindIndex(t => t.Saved is { UniqueCategory: 0, Hidden: false } && t.Saved.Type != StashRules.Folder));
        }
        Persist([.. changed]);
        return removed;
    }

    /// <summary>Deletes a folder (C→S 0xd2, "Delete Folder" in its settings): the tabs in it move out, and it stays as
    /// a hidden record, which the next new folder reuses. False when it is not a folder.</summary>
    public bool DeleteFolder(int folder)
    {
        lock (_lock)
        {
            if (folder < 0 || folder >= _tabs.Count || _tabs[folder].Saved is not { Type: StashRules.Folder, Hidden: false }) return false;
            foreach (var t in _tabs.Where(t => t.Saved.UniqueCategory == 0 && t.Saved.Parent == folder))
                t.Saved = t.Saved with { Parent = ushort.MaxValue };
            _tabs[folder].Saved = _tabs[folder].Saved with { Hidden = true, Parent = ushort.MaxValue, Name = "" };
        }
        Persist();
        return true;
    }

    /// <summary>Sets a premium tab's colour (C→S 0xce, the u32 the client keeps at the tab record's +0x2c). False for no
    /// such tab or a tab that is not premium.</summary>
    public bool SetColour(int tab, uint colour)
    {
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || !IsPremium(_tabs[tab].Saved.Type)) return false;
            if (_tabs[tab].Saved.Colour == colour) return true;
            _tabs[tab].Saved = _tabs[tab].Saved with { Colour = colour };
        }
        Persist();
        return true;
    }

    /// <summary>Sets or clears a premium tab's Public flag (C→S 0xcf, bit 3 = 0x08 in S→C 0x136) and propagates it to
    /// any hidden child pages owned by that tab (matching 0x14216e103). False for no such tab, hidden/deleted tabs,
    /// child pages, non-premium tabs, or clearing a merchant tab's flag.</summary>
    public bool SetPublic(int tab, bool isPublic)
    {
        bool changed = false;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return false;
            var saved = _tabs[tab].Saved;
            if (saved.Hidden || saved.UniqueCategory != 0 || !IsPremium(saved.Type)) return false;
            // A merchant tab stays Public: its items are listed by their price notes, which Place keeps only there.
            if (saved.Type == StashRules.Trade && !isPublic) return false;
            if (saved.Public != isPublic)
            {
                _tabs[tab].Saved = saved with { Public = isPublic };
                changed = true;
            }
            for (int i = 0; i < _tabs.Count; i++)
                if (_tabs[i].Saved.UniqueCategory != 0 && _tabs[i].Saved.Parent == tab && _tabs[i].Saved.Public != isPublic)
                {
                    _tabs[i].Saved = _tabs[i].Saved with { Public = isPublic };
                    changed = true;
                }
            if (changed) _publicTabsDirty = true;
        }
        if (changed) Persist();
        return true;
    }

    /// <summary>Whether <paramref name="tab"/> is marked Public (trade-listed; currency cannot be used out of it).</summary>
    public bool IsPublic(int tab) { lock (_lock) return tab >= 0 && tab < _tabs.Count && _tabs[tab].Saved.Public; }

    /// <summary>Sets or clears an item's price note (C→S 0x1a1) inside an open, visible, public premium tab or async-trade tab.</summary>
    public InventoryItem? SetItemNote(int tab, uint itemId, string? note)
    {
        string? normalized = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalized is { Length: > 250 }) normalized = normalized[..250];
        InventoryItem result;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (t.Saved.Hidden || (!IsTrade && t.Saved.Type != StashRules.Trade && (!t.Saved.Public || !IsPremium(t.Saved.Type)))) return null;
            int at = t.Items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            result = t.Items[at] = t.Items[at] with { Item = t.Items[at].Item with { Note = normalized } };
            _itemNotesDirty = true;
        }
        Persist(tab);
        return result;
    }

    /// <summary>The tab of a stash inventory id, or null.</summary>
    public int? TabOf(uint inventoryId)
    {
        lock (_lock)
            return inventoryId >= _firstInventoryId && inventoryId < _firstInventoryId + _tabs.Count ? (int)(inventoryId - _firstInventoryId) : null;
    }

    /// <summary>Resolves a specialty sub-tab (Map page or Unique category) owned by <paramref name="parentTab"/> matching
    /// <paramref name="subTabKey"/>, or <paramref name="parentTab"/> itself when <paramref name="subTabKey"/> is 0 or already matches it.</summary>
    public int? FindSubTab(int parentTab, ulong subTabKey)
    {
        lock (_lock)
        {
            if (parentTab < 0 || parentTab >= _tabs.Count || _tabs[parentTab].Saved.Hidden) return null;
            if (subTabKey == 0 || _tabs[parentTab].Saved.UniqueCategory == subTabKey) return parentTab;
            for (int i = 0; i < _tabs.Count; i++)
                if (_tabs[i].Saved.Parent == parentTab && _tabs[i].Saved.UniqueCategory == subTabKey && !_tabs[i].Saved.Hidden)
                    return i;
            return null;
        }
    }

    /// <summary>The tab list for S→C 0x21 / 0x136. The last tab carries affinity bit <paramref name="selectBit"/> (if
    /// any): S→C 0x7b kind 1 with that affinity makes the panel select it. Loaded tabs are the ones this connection
    /// already has the inventory of.</summary>
    public List<InstanceStash.Tab> Records(int? selectBit, ISet<int>? loaded = null) => Records(selectBit, loaded, null);

    public List<InstanceStash.Tab> Records(int? selectBit, ISet<int>? loaded, ItemCatalog? openingWith)
    {
        lock (_lock)
        {
            List<InstanceStash.Tab> records = new(_tabs.Count);
            for (int i = 0; i < _tabs.Count; i++)
            {
                var t = _tabs[i];
                bool registered = loaded?.Contains(i) == true;
                // Keep the inventory registered for deltas and manual drops. Detach ordinary panel pages on reopen
                // so the native client builds only the visible page; collection children and vendor prices retain bindings.
                // Only the loaded bit goes: the client rebuilds a page by that bit alone, and Ctrl+click out of the kept
                // page (0x140312da0) is ignored unless the record still has the page's inventory id.
                bool detached = openingWith is not null && registered && !t.Saved.Hidden && t.Saved.UniqueCategory == 0
                    && t.Saved.Type is not (StashRules.Unique or StashRules.Map or StashRules.Breach) && !StashRules.PreloadsForPrices(t.Saved.Type, t.Items, openingWith);
                records.Add(new InstanceStash.Tab((ushort)i, t.Saved.Name,
                    t.Saved.UniqueCategory != 0 && !registered || t.Saved.Type == StashRules.Folder ? 0 : InventoryOf(i),
                    t.Saved.Type, t.Saved.R, t.Saved.G, t.Saved.B,
                    // Retail sends folders with the premium flag and no inventory (3.30 capture), though they have no colour.
                    Flags: (IsPremium(t.Saved.Type) || t.Saved.Type == StashRules.Folder ? InstanceStash.TabFlags.Premium : InstanceStash.TabFlags.None)
                        | (t.Saved.Public ? InstanceStash.TabFlags.Public : InstanceStash.TabFlags.None),
                    Position: t.Saved.UniqueCategory == 0 ? t.Saved.Position ?? (ushort)i : (ushort)t.Items.Count,
                    Parent: t.Saved.Parent, Affinities: t.Saved.Affinities | (selectBit is int b && i == _lastTab ? 1u << b : 0),
                    Loaded: registered && !detached, Id: $"{i + 1:x8}", U2c: t.Saved.Colour, HiddenKey: t.Saved.UniqueCategory,
                    Hidden: t.Saved.Hidden));
            }
            return records;
        }
    }

    public string NameOf(int tab) { lock (_lock) return tab >= 0 && tab < _tabs.Count ? _tabs[tab].Saved.Name : "?"; }

    public string TypeOf(int tab) { lock (_lock) return tab >= 0 && tab < _tabs.Count && Types.TryGetValue(_tabs[tab].Saved.Type, out var t) ? t.Name : "?"; }

    /// <summary>The tab's inventory (S→C 0xc0, manager 0) and items.</summary>
    public (InstanceInventories.Slot Slot, IReadOnlyList<InventoryItem> Items) Inventory(int tab)
    {
        lock (_lock)
        {
            var t = _tabs[tab];
            var slot = InstanceStash.TabSlot(t.Grid.W, t.Grid.H);
            // Hidden Map/Unique/Breach pages use their own InventoryType so the client accepts a manually dropped item
            // against the page key (0x1424819e0). StashType.__col5: other special tabs use their kind for stacks/display.
            slot = slot with { Kind = (byte)(t.Saved.UniqueCategory != 0
                ? t.Saved.Type switch
                {
                    StashRules.Map => InstanceStash.MapSubStashKind,
                    StashRules.Unique => InstanceStash.UniqueSubStashKind,
                    StashRules.Breach => InstanceStash.BreachSubStashKind,
                    _ => slot.Kind,
                }
                : t.Saved.Type switch
                {
                    StashRules.Fragment => 0x16, StashRules.Delirium => 0x1e, StashRules.Divination => 0x14, StashRules.Ultimatum => 0x21, _ => slot.Kind,
                }) };
            return (slot, [.. t.Items]);
        }
    }

    public uint NextRevision(int tab) { lock (_lock) return ++_tabs[tab].Revision; }

    /// <summary>Takes an item out of a tab (onto the cursor); null when it is not there.</summary>
    public InventoryItem? Take(int tab, uint itemId)
    {
        InventoryItem it;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var items = _tabs[tab].Items;
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            it = items[at];
            items.RemoveAt(at);
            if (it.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
        }
        Persist(tab);
        return it;
    }

    /// <summary>Atomically validates and takes <paramref name="itemId"/> from <paramref name="tab"/>: the tab state and
    /// item are checked before the caller predicate and rechecked under a second lock after it, returning null without
    /// mutation if the tab is hidden/missing, not public when <paramref name="requirePublic"/> is set, renamed,
    /// <paramref name="match"/> rejects the captured name and item, or the item changed.</summary>
    public InventoryItem? TakeMatching(int tab, uint itemId, Func<string, InventoryItem, bool> match, bool requirePublic = false)
    {
        string name;
        InventoryItem candidate;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (t.Saved.Hidden || t.Saved.UniqueCategory != 0) return null;
            if (requirePublic && !t.Saved.Public) return null;
            int at = t.Items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            candidate = t.Items[at];
            name = t.Saved.Name;
        }
        // Never call a caller predicate while holding an index into a mutable tab: it may reenter the stash.
        if (!match(name, candidate)) return null;
        InventoryItem? taken = null;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (t.Saved.Hidden || t.Saved.UniqueCategory != 0) return null;
            if (requirePublic && !t.Saved.Public) return null;
            if (!string.Equals(t.Saved.Name, name, StringComparison.Ordinal)) return null;
            int at = t.Items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            var current = t.Items[at];
            if (!ReferenceEquals(current.Item, candidate.Item) || current.X != candidate.X || current.Y != candidate.Y) return null;
            taken = current;
            t.Items.RemoveAt(at);
            if (taken.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
        }
        Persist(tab);
        return taken;
    }

    /// <summary>Puts an exact inventory item back into a tab when a paired debit fails; no-op when its id already exists.</summary>
    public bool RestoreItem(int tab, InventoryItem item)
    {
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || item is null) return false;
            var t = _tabs[tab];
            if (t.Items.Any(i => i.Id == item.Id)) return false;
            t.Items.Add(item);
            if (item.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
        }
        Persist(tab);
        return true;
    }

    /// <summary>The free input cell beside the blight tab's anoint cell that Ctrl + click on <paramref name="oilId"/>
    /// fills while the anoint cell holds an item (retail, 2026-11-24): the first empty one of
    /// <see cref="StashRules.AnointInputs"/>, as (slot, 0). Null when the anoint cell is empty, the oil already sits in an
    /// input or anoint cell, or isn't an oil the inputs take; <paramref name="full"/> says the inputs it takes are all taken.</summary>
    public (int X, int Y)? AnointInputFor(int tab, uint oilId, out bool full)
    {
        full = false;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (t.Saved.Type != StashRules.Blight || t.Items.Find(i => i.Id == oilId) is not { } oil) return null;
            if (_rules.IsInputSlot(t.Saved.Type, oil.X, oil.Y) || _rules.TakesAnything(t.Saved.Type, oil.X, oil.Y)) return null;
            if (!t.Items.Any(i => _rules.TakesAnything(t.Saved.Type, i.X, i.Y))) return null;
            var inputs = _rules.AnointInputs(t.Saved.Type, oil.Item.TypeHash);
            if (inputs.Count == 0) return null;
            foreach (int slot in inputs)
                if (!t.Items.Any(i => i.X == slot && i.Y == 0)) return (slot, 0);
            full = true;
            return null;
        }
    }

    static bool IsTradePriceLine(string line)
    {
        var trimmed = line.AsSpan().TrimStart();
        return HasTradeDirective(trimmed, "~price")
            || HasTradeDirective(trimmed, "~b/o")
            || HasTradeDirective(trimmed, "~exact")
            || HasTradeDirective(trimmed, "~skip");

        static bool HasTradeDirective(ReadOnlySpan<char> span, string directive) =>
            span.StartsWith(directive, StringComparison.OrdinalIgnoreCase)
            && (span.Length == directive.Length || char.IsWhiteSpace(span[directive.Length]));
    }

    /// <summary>Keeps non-trade item notes (e.g. legacy unique patch notes, mod notes, custom notes) when an item lands in a
    /// private stash tab, stripping only trade-listing price directives (<c>~price</c>, <c>~b/o</c>, <c>~exact</c>, <c>~skip</c>).</summary>
    static string? PrivateTabNote(string? note)
    {
        if (string.IsNullOrEmpty(note)) return null;
        string kept = string.Join('\n', note.Split('\n').Where(line => !IsTradePriceLine(line)));
        return kept.Length > 0 ? kept : null;
    }

    /// <summary>Atomically moves one oil from <paramref name="oilId"/> in a blight tab into the first free input cell
    /// beside the anoint cell (with a fresh stash id). Null when inputs do not apply; <paramref name="full"/> when
    /// inputs apply but are all taken.</summary>
    public (InventoryItem Placed, InventoryItem? LeftInTab)? MoveToAnointInput(int tab, uint oilId,
        Func<Item, PlayerInventories.Shape?> shapeOf, out bool full)
    {
        full = false;
        (InventoryItem Placed, InventoryItem? LeftInTab) result;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (t.Saved.Type != StashRules.Blight) return null;
            int at = t.Items.FindIndex(i => i.Id == oilId);
            if (at < 0) return null;
            var oil = t.Items[at];
            if (_rules.IsInputSlot(t.Saved.Type, oil.X, oil.Y) || _rules.TakesAnything(t.Saved.Type, oil.X, oil.Y)) return null;
            if (!t.Items.Any(i => _rules.TakesAnything(t.Saved.Type, i.X, i.Y))) return null;
            var inputs = _rules.AnointInputs(t.Saved.Type, oil.Item.TypeHash);
            if (inputs.Count == 0) return null;
            int targetSlot = -1;
            foreach (int slot in inputs)
                if (!t.Items.Any(i => i.X == slot && i.Y == 0)) { targetSlot = slot; break; }
            if (targetSlot < 0) { full = true; return null; }
            if (shapeOf(oil.Item) is not { } shape) return null;
            if (CellIn(t, oil.Item, targetSlot, 0, out _) is not var (cx, cy)) return null;
            if (InTheWay(t, cx, cy, shape, shapeOf).Count > 0) { full = true; return null; }
            var oneItem = oil.Item with { StackSize = 1 };
            if (!t.Saved.Public && oneItem.Note is not null) oneItem = oneItem with { Note = PrivateTabNote(oneItem.Note) };
            var placed = new InventoryItem(_nextItemId++, (byte)cx, (byte)cy, oneItem);
            InventoryItem? left = null;
            if (oil.Item.StackSize > 1)
            {
                left = oil with { Item = oil.Item with { StackSize = (ushort)(oil.Item.StackSize - 1) } };
                t.Items[at] = left;
            }
            else
            {
                t.Items.RemoveAt(at);
                if (oil.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
            }
            if (placed.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
            t.Items.Add(placed);
            result = (placed, left);
        }
        Persist(tab);
        return result;
    }

    /// <summary>Whether a tab holds items of this type (<see cref="StashRules"/>: a special tab only its own kind).</summary>
    public bool Holds(int tab, uint itemType)
    {
        lock (_lock) return tab >= 0 && tab < _tabs.Count && _rules.Holds(_tabs[tab].Saved.Type, itemType);
    }

    // Where an item goes in a tab: (x, y) itself in a grid tab, its own slot (slot, 0) in a slotted one (dropped anywhere
    // on the tab, it goes there); null when the tab doesn't hold it or has no slot for it.
    (int X, int Y)? CellIn(TabState t, Item item, int x, int y, out string why)
    {
        why = "";
        if (item.Components.Contains("Quest") || _rules.IsQuestItem(item.TypeHash))
        { why = "quest items cannot be stored in the stash"; return null; }
        if (t.Saved.UniqueCategory != 0)
        {
            // A map tab's page (AccountStash.Map) takes a map at the first free cell, a Breach tab's page
            // (AccountStash.Breach) its own Wombgift; every other hidden child is a unique collection category with one
            // cell per unique.
            if (t.Saved.Type == StashRules.Map)
            {
                if (!MapPageTakes(t.Saved.UniqueCategory, item)) { why = "the map page takes maps only"; return null; }
                return (x, y);
            }
            if (t.Saved.Type == StashRules.Breach)
            {
                if (!BreachPageTakes(t.Saved.UniqueCategory, item)) { why = "the Breach page takes its own Wombgift only"; return null; }
                return (x, y);
            }
            if (_rules.Uniques.Find(item) is not { } unique || unique.Category != t.Saved.UniqueCategory)
            { why = "this unique does not belong to the collection category"; return null; }
            return (unique.X, unique.Y);
        }
        if (_rules.TakesAnything(t.Saved.Type, x, y)) return (x, y);   // a crafting slot (currency, delve, blight's anoint cell): any item
        if (_rules.IsMapSlot(t.Saved.Type, x, y))
        {
            if (!_rules.MapRowTakes(t.Saved.Type, item))
            { why = $"the {TypeName(t)} tab's map cells take {StashRules.MapRowItems(t.Saved.Type)} only"; return null; }
            return (x, y);
        }
        if (_rules.AreaTypes(t.Saved.Type, x, y) is { } areaTypes)
        {
            if (!areaTypes.Contains(item.TypeHash)) { why = $"those cells of the {TypeName(t)} tab don't take that item"; return null; }
            return (x, y);
        }
        if (_rules.IsTrialSlot(t.Saved.Type, x, y))
        {
            if (!_rules.TakesInTrialSlot(t.Saved.Type, item.TypeHash))
            { why = $"the {TypeName(t)} tab's trial cells take Inscribed Ultimatums only"; return null; }
            return (x, y);
        }
        if (!_rules.Holds(t.Saved.Type, item.TypeHash)) { why = $"the {TypeName(t)} tab doesn't hold that item"; return null; }
        if (!_rules.Slotted(t.Saved.Type)) return (x, y);
        if (PlayerInventories.HasSocketedGem(item))
        { why = $"a {TypeName(t)} tab's item slots do not hold socketed items"; return null; }
        if (_rules.IsOverflowSlot(t.Saved.Type, x, y)) return (x, y);   // a spare cell under the crafting slot: where dropped
        if (_rules.IsInputSlot(t.Saved.Type, x, y)) return (x, y);      // a crafting input beside the anoint cell: where dropped
        if (_rules.TakesInTrialSlot(t.Saved.Type, item.TypeHash))
            return _rules.TrialCells(t.Saved.Type)
                .Where(c => !t.Items.Any(i => i.X == c.X && i.Y == c.Y))
                .Select(c => ((int, int)?)c)
                .FirstOrDefault() ?? _rules.TrialCells(t.Saved.Type).Select(c => ((int, int)?)c).First();
        if (_rules.AreaCells(t.Saved.Type, item.TypeHash) is { Count: > 0 } area)   // the first free cell of its run of cells
            return area.Where(c => !t.Items.Any(i => i.X == c.X && i.Y == c.Y)).Select(c => ((int, int)?)c).FirstOrDefault() ?? area[0];
        if (_rules.SlotOf(t.Saved.Type, item.TypeHash) is not int slot) { why = $"the {TypeName(t)} tab has no slot for that item"; return null; }
        return SlotCell(t, slot);
    }

    // The blight or delirium tab's map row for a Ctrl + click (0xe1 affinity 13, or 0xe0): a Blighted or Blight-ravaged map,
    // or a delirious one, the same test CellIn makes on a map cell; an ordinary map has no Blight or Delirium affinity.
    bool TakesInMapRow(TabState t, Item item) =>
        t.Saved.UniqueCategory == 0 && _rules.MapRowTakes(t.Saved.Type, item)
        && Enumerable.Range(0, t.Grid.W).Any(x => _rules.IsMapSlot(t.Saved.Type, x, 0));

    // Slot n is cell (n mod width, n / width): divination cards span two rows, and fragments use their Subtab row.
    static (int X, int Y) SlotCell(TabState t, int slot) => (slot % t.Grid.W, slot / t.Grid.W);

    static string TypeName(TabState t) => Types.TryGetValue(t.Saved.Type, out var n) ? n.Name : $"type {t.Saved.Type}";

    // The items covering an item of this shape at (x, y): in a slotted tab, the item in that slot.
    List<InventoryItem> InTheWay(TabState t, int x, int y, PlayerInventories.Shape shape, Func<Item, PlayerInventories.Shape?> shapeOf) =>
        _rules.Slotted(t.Saved.Type)
            ? [.. t.Items.Where(i => i.X == x && i.Y == y)]
            : [.. t.Items.Where(i => shapeOf(i.Item) is { } s && i.X < x + shape.Width && x < i.X + s.Width && i.Y < y + shape.Height && y < i.Y + s.Height)];

    /// <summary>Whether (<paramref name="x"/>, <paramref name="y"/>) in <paramref name="tab"/> is a dedicated slotted
    /// stack cell (e.g. a Delve Resonator slot) rather than a grid tab or generic/crafting slot.</summary>
    public bool IsSlottedItemSlot(int tab, int x, int y)
    {
        lock (_lock)
            return tab >= 0 && tab < _tabs.Count && _tabs[tab].Saved.UniqueCategory == 0
                && _rules.Slotted(_tabs[tab].Saved.Type)
                && !_rules.TakesAnything(_tabs[tab].Saved.Type, x, y);
    }

    // How many of an item one cell of the tab holds: a normal grid tab uses the mod-adjusted inventory limit; a
    // currency/special tab's slot uses StashStackLimit; crafting/map/trial cells and special storage keep the catalogue
    // stack. Items holding a socketed gem/jewel/fossil never stack. gridLimit/slottedMax are resolved before the lock.
    int MaxStack(TabState t, Item item, PlayerInventories.Shape shape, int x, int y, int gridLimit = 0, ushort? slottedMax = null) =>
        !item.Components.Contains("Stack") || PlayerInventories.HasSocketedGem(item) ? 1 :
        StashRules.IsGrid(t.Saved.Type)
            ? Math.Clamp(gridLimit > 0 ? gridLimit : (int)shape.MaxStack, 1, ushort.MaxValue)
            : _rules.TakesAnything(t.Saved.Type, x, y) || _rules.IsInputSlot(t.Saved.Type, x, y) || _rules.IsMapSlot(t.Saved.Type, x, y)
                || _rules.AreaTypes(t.Saved.Type, x, y) is not null
                ? Math.Max((int)shape.MaxStack, 1)
                : Math.Max((int)(slottedMax ?? _rules.MaxStack(t.Saved.Type, item.TypeHash) ?? shape.MaxStack), 1);

    /// <summary>The per-cell stack limit for <paramref name="item"/> in <paramref name="tab"/>: the hooked inventory
    /// limit for a normal grid tab, otherwise the catalogue stack size. Plain-click pickup and splits use this limit
    /// so cursor stacks never exceed standard inventory caps even when a tab overrides storage via
    /// <see cref="GameEvents.StashTabStackLimit"/>. Must be called outside the stash lock when the item hook may
    /// run.</summary>
    public int StackLimit(int tab, Item item, PlayerInventories.Shape shape) =>
        TabType(tab) is byte type && StashRules.IsGrid(type)
            ? PlayerInventories.EffectiveMaxStack(item, shape)
            : Math.Max((int)shape.MaxStack, 1);

    /// <summary>Pre-resolved cursor stack limit for the single item expected to be displaced by
    /// <c>Place(..., enforceCursorLimit: true, displacedLimit)</c> when <see cref="GameEvents.ItemStackLimit"/> is
    /// active on a grid tab.</summary>
    public readonly record struct DisplacedStackLimit(byte TabType, uint TypeHash, bool HasSocketedGem, bool HasStack,
        int Limit);

    /// <summary>Peeks the single item that <c>Place</c> would displace at (<paramref name="x"/>, <paramref name="y"/>)
    /// in <paramref name="tab"/> and, when <see cref="GameEvents.ItemStackLimit"/> is active on a grid tab, resolves
    /// its cursor stack limit outside the stash lock and any transaction.</summary>
    public DisplacedStackLimit? ResolveDisplacedStackLimit(int tab, int x, int y, Item held,
        Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        if (!GameEvents.ItemStackLimit.Any) return null;
        byte tabType;
        Item targetItem;
        PlayerInventories.Shape targetShape;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var t = _tabs[tab];
            if (!StashRules.IsGrid(t.Saved.Type)) return null;
            if (shapeOf(held) is not { } heldShape) return null;
            if (CellIn(t, held, x, y, out _) is not var (cx, cy)) return null;
            if (cx < 0 || cy < 0 || cx > t.Grid.W - heldShape.Width || cy > t.Grid.H - heldShape.Height) return null;
            var inTheWay = InTheWay(t, cx, cy, heldShape, shapeOf);
            if (inTheWay.Count != 1 || inTheWay[0].Item.StackSize <= 1) return null;
            targetItem = inTheWay[0].Item;
            if (shapeOf(targetItem) is not { } ts) return null;
            int catalogue = Math.Max((int)ts.MaxStack, 1);
            if (catalogue <= 1 || PlayerInventories.HasSocketedGem(targetItem)
                || !targetItem.Components.Contains("Stack")) return null;
            tabType = t.Saved.Type;
            targetShape = ts;
        }
        int limit = PlayerInventories.EffectiveMaxStack(targetItem, targetShape);
        return new(tabType, targetItem.TypeHash, HasSocketedGem: false, HasStack: true, limit);
    }

    /// <summary>The item put into a tab at (x, y) (in a slotted tab, its own slot), and the one item it was dropped on
    /// (taken out, for the cursor), or null with the reason: the tab doesn't hold it, outside the grid or more than one
    /// item in the way.</summary>
    public (InventoryItem Placed, InventoryItem? Displaced)? Place(int tab, int x, int y, InventoryItem held,
        Func<Item, PlayerInventories.Shape?> shapeOf, out string why) =>
        Place(tab, x, y, held, shapeOf, out why, enforceCursorLimit: false);

    /// <summary>As <see cref="Place(int, int, int, InventoryItem, Func{Item, PlayerInventories.Shape?}, out string)"/>;
    /// when <paramref name="enforceCursorLimit"/> is true, refuses to displace a single stack larger than the cursor
    /// can hold (catalogue max, or fails closed when <c>GameEvents.ItemStackLimit</c> is active on a grid tab without
    /// a pre-resolved <c>DisplacedStackLimit</c>).</summary>
    public (InventoryItem Placed, InventoryItem? Displaced)? Place(int tab, int x, int y, InventoryItem held,
        Func<Item, PlayerInventories.Shape?> shapeOf, out string why, bool enforceCursorLimit) =>
        Place(tab, x, y, held, shapeOf, out why, enforceCursorLimit, displacedLimit: null);

    /// <summary>As <see cref="Place(int, int, int, InventoryItem, Func{Item, PlayerInventories.Shape?}, out string)"/>;
    /// when <paramref name="enforceCursorLimit"/> is true, refuses to displace a single stack larger than the cursor
    /// can hold (using <paramref name="displacedLimit"/> when <see cref="GameEvents.ItemStackLimit"/> is active on a
    /// grid tab, or the catalogue max otherwise).</summary>
    public (InventoryItem Placed, InventoryItem? Displaced)? Place(int tab, int x, int y, InventoryItem held,
        Func<Item, PlayerInventories.Shape?> shapeOf, out string why, bool enforceCursorLimit,
        DisplacedStackLimit? displacedLimit)
    {
        (InventoryItem, InventoryItem?) result;
        lock (_lock)
        {
            why = "";
            if (tab < 0 || tab >= _tabs.Count) { why = "no such tab"; return null; }
            var t = _tabs[tab];
            if (shapeOf(held.Item) is not { } shape) { why = "unknown item type"; return null; }
            if (CellIn(t, held.Item, x, y, out why) is not var (cx, cy)) return null;
            (x, y) = (cx, cy);
            if (x < 0 || y < 0
                || (!_rules.Slotted(t.Saved.Type) && (x > t.Grid.W - shape.Width || y > t.Grid.H - shape.Height)))
            { why = "outside the grid"; return null; }
            var inTheWay = InTheWay(t, x, y, shape, shapeOf);
            if (inTheWay.Count > 1) { why = $"{inTheWay.Count} items in the way"; return null; }
            if (enforceCursorLimit && inTheWay.Count == 1 && inTheWay[0].Item.StackSize > 1
                && shapeOf(inTheWay[0].Item) is { } targetShape)
            {
                var targetItem = inTheWay[0].Item;
                int catalogue = Math.Max((int)targetShape.MaxStack, 1);
                if (StashRules.IsGrid(t.Saved.Type) && GameEvents.ItemStackLimit.Any && catalogue > 1
                    && !PlayerInventories.HasSocketedGem(targetItem) && targetItem.Components.Contains("Stack"))
                {
                    if (displacedLimit is not { } dl || dl.TabType != t.Saved.Type
                        || dl.TypeHash != targetItem.TypeHash || dl.HasSocketedGem || !dl.HasStack)
                    {
                        why = "the item or stash changed";
                        return null;
                    }
                    if (targetItem.StackSize > dl.Limit)
                    {
                        why = "that stack is larger than the cursor can hold";
                        return null;
                    }
                }
                else if (targetItem.StackSize > catalogue)
                {
                    why = "that stack is larger than the cursor can hold";
                    return null;
                }
            }
            InventoryItem? displaced = null;
            if (inTheWay.Count == 1)
            {
                t.Items.Remove(inTheWay[0]);
                displaced = inTheWay[0] with { X = 0, Y = 0 };
            }
            // A character's id (counted from 1 per character) becomes a stash id: two characters' items never share one.
            // An item keeps the id this stash gave it; one from a character or the other stash gets one of this stash's.
            var placed = held with { Id = OwnId(held.Id) ? held.Id : _nextItemId++, X = (byte)x, Y = (byte)y };
            // Trade price lines (~price / ~b/o) live only in a public tab; all other item notes (legacy unique notes,
            // mod notes, custom notes) stay on the item in every private/Unique/special tab.
            if (!t.Saved.Public && placed.Item.Note is not null) placed = placed with { Item = placed.Item with { Note = PrivateTabNote(placed.Item.Note) } };
            if (placed.Item.Note is { Length: > 0 } || displaced?.Item.Note is { Length: > 0 } || held.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
            t.Items.Add(placed);
            result = (placed, displaced);
        }
        Persist(tab);
        return result;
    }

    /// <summary>Stack-limit values resolved before a transaction or the stash lock, with the tab type they belong to.</summary>
    public readonly record struct StackLimits(byte TabType, int GridLimit, ushort? SlottedMax)
    {
        /// <summary>Tab name captured when <see cref="GameEvents.StashTabStackLimit"/> was evaluated; revalidated
        /// inside the stash lock to prevent TOCTOU across concurrent tab renames.</summary>
        public string? TabName { get; init; }
    }

    (byte Type, string Name)? TabHeader(int tab)
    {
        lock (_lock) return tab >= 0 && tab < _tabs.Count ? (_tabs[tab].Saved.Type, _tabs[tab].Saved.Name) : null;
    }

    // Subscribers apply only to normal grid stash tabs; slotted/special tabs keep catalogue limits.
    // Check GameEvents.StashTabStackLimit.Any first so unhooked servers skip socket/component scans.
    // Match PlayerInventories.EffectiveMaxStack invariants: non-stackable, socketed, and FullStack items never exceed
    // catalogue limits so Completed(...) cannot silently discard excess shards or cards.
    StackLimits ResolveStackLimits(int tab, byte tabType, string tabName, Item item, PlayerInventories.Shape shape)
    {
        int gridLimit = 0;
        string? capturedName = null;
        if (StashRules.IsGrid(tabType))
        {
            gridLimit = PlayerInventories.EffectiveMaxStack(item, shape);
            if (GameEvents.StashTabStackLimit.Any)
            {
                int catalogue = Math.Max((int)shape.MaxStack, 1);
                if (catalogue > 1 && !PlayerInventories.HasSocketedGem(item) && item.Components.Contains("Stack"))
                {
                    capturedName = tabName;
                    int overrideLimit = GameEvents.WithStashTabStackLimit(
                        this, tab, item, (ushort)Math.Clamp(gridLimit, 1, ushort.MaxValue));
                    gridLimit = shape.FullStack is not null ? Math.Min(overrideLimit, catalogue) : overrideLimit;
                }
            }
        }
        return new(tabType, gridLimit, _rules.MaxStack(tabType, item.TypeHash)) { TabName = capturedName };
    }

    /// <summary>Resolves stack-limit subscribers and the tab's slot limit outside any transaction or stash lock. Pass the
    /// result to the matching <see cref="AddStacked(int, Item, Func{Item, PlayerInventories.Shape?}, out string, StackLimits)"/>
    /// or <see cref="Merge(int, int, int, InventoryItem, Func{Item, PlayerInventories.Shape?}, int, StackLimits)"/> overload;
    /// revalidates the tab type inside the lock.</summary>
    public StackLimits? ResolveStackLimits(int tab, Item item, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        if (TabHeader(tab) is not var (tabType, tabName) || shapeOf(item) is not { } shape) return null;
        return ResolveStackLimits(tab, tabType, tabName, item, shape);
    }

    /// <summary>
    /// The held stack put on a stack of its type with room at (x, y) in a tab (in a slotted tab, its own slot): that stack
    /// grows by what fits (up to the tab's max for the type; at most <paramref name="most"/>) and is returned with how many
    /// moved; null (nothing changes) when there is no such stack. In a grid tab a full stack becomes its full-stack item
    /// (<see cref="PlayerInventories.Completed"/>).
    /// </summary>
    public (InventoryItem Stack, int Moved)? Merge(int tab, int x, int y, InventoryItem held, Func<Item, PlayerInventories.Shape?> shapeOf,
        int most = int.MaxValue)
    {
        if (TabHeader(tab) is not var (tabType, tabName) || shapeOf(held.Item) is not { } shape) return null;
        return Merge(tab, x, y, held, shapeOf, most, ResolveStackLimits(tab, tabType, tabName, held.Item, shape));
    }

    /// <summary>As <see cref="Merge(int, int, int, InventoryItem, Func{Item, PlayerInventories.Shape?}, int)"/> with stack
    /// limits resolved before any transaction or the stash lock.</summary>
    public (InventoryItem Stack, int Moved)? Merge(int tab, int x, int y, InventoryItem held, Func<Item, PlayerInventories.Shape?> shapeOf,
        int most, StackLimits resolved) =>
        Merge(tab, x, y, held, shapeOf, most, resolved, out _);

    /// <summary>As the 7-argument <c>Merge</c> overload, setting <paramref name="tabChanged"/> when the tab disappeared
    /// or its type/name changed since <paramref name="resolved"/> was captured.</summary>
    public (InventoryItem Stack, int Moved)? Merge(int tab, int x, int y, InventoryItem held,
        Func<Item, PlayerInventories.Shape?> shapeOf, int most, StackLimits resolved, out bool tabChanged)
    {
        tabChanged = false;
        if (shapeOf(held.Item) is not { } shape) return null;
        (InventoryItem, int) result;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) { tabChanged = true; return null; }
            var t = _tabs[tab];
            if (t.Saved.Type != resolved.TabType) { tabChanged = true; return null; }
            if (resolved.TabName is not null
                && !string.Equals(t.Saved.Name, resolved.TabName, StringComparison.Ordinal))
            {
                tabChanged = true;
                return null;
            }
            if (CellIn(t, held.Item, x, y, out _) is not var (cx, cy)) return null;
            int max = MaxStack(t, held.Item, shape, cx, cy, resolved.GridLimit, resolved.SlottedMax);
            if (max <= 1 || held.Item.MercenaryContract is not null || held.Item.ContentData is { Count: > 0 }) return null;
            bool slotted = _rules.Slotted(t.Saved.Type);
            string? incomingNote = !t.Saved.Public && held.Item.Note is not null ? PrivateTabNote(held.Item.Note) : held.Item.Note;
            if (InTheWay(t, cx, cy, shape, shapeOf) is not [var under] || under.Item.TypeHash != held.Item.TypeHash
                || under.Item.MercenaryContract is not null || under.Item.ContentData is { Count: > 0 }
                || PlayerInventories.HasSocketedGem(under.Item)
                || under.Item.StackSize >= max
                || (!slotted && !PlayerInventories.CanMergeNotes(under.Item.Note, incomingNote)))
                return null;
            int moved = Math.Min(Math.Min(held.Item.StackSize, most), max - under.Item.StackSize);
            var bigger = under with
            {
                Item = under.Item with
                {
                    StackSize = (ushort)(under.Item.StackSize + moved),
                    Note = PlayerInventories.MergeNotes(under.Item.Note, incomingNote),
                },
            };
            var grown = slotted ? bigger : PlayerInventories.Completed(bigger, shape);
            if (!string.Equals(under.Item.Note, grown.Item.Note, StringComparison.Ordinal)) _itemNotesDirty = true;
            t.Items[t.Items.IndexOf(under)] = grown;
            result = (grown, moved);
        }
        Persist(tab);
        return result;
    }

    /// <summary>What <see cref="AddStacked"/> did in a tab: stacks that grew (same ids), new items, and how many did not fit.</summary>
    public sealed record Stacking(IReadOnlyList<InventoryItem> Changed, IReadOnlyList<InventoryItem> Added, int Left)
    {
        public bool Any => Changed.Count + Added.Count > 0;
    }

    /// <summary>
    /// Puts <paramref name="item"/> (a stack of <see cref="Item.StackSize"/>, or any one item) into a tab the way Ctrl +
    /// click does: a stack first onto the tab's stacks of its type with room (fullest first), then into free cells (in a
    /// slotted tab: its own slot, then the spare slots in screen order, <see cref="StashRules.OverflowSlots"/>), in one
    /// save. What does not fit is <see cref="Stacking.Left"/>; null (nothing changes) with the reason when the tab doesn't
    /// hold the item. New items get stash ids.
    /// </summary>
    public Stacking? AddStacked(int tab, Item item, Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        if (TabHeader(tab) is not var (prefetchType, prefetchName)) { why = "no such tab"; return null; }
        if (shapeOf(item) is not { } shape) { why = "unknown item type"; return null; }
        // Resolve stack-limit subscribers before taking the stash lock: one may read the character's inventory.
        return AddStacked(tab, item, shapeOf, out why,
            ResolveStackLimits(tab, prefetchType, prefetchName, item, shape));
    }

    /// <summary>As <see cref="AddStacked(int, Item, Func{Item, PlayerInventories.Shape?}, out string)"/> with stack limits
    /// resolved before any transaction or the stash lock.</summary>
    public Stacking? AddStacked(int tab, Item item, Func<Item, PlayerInventories.Shape?> shapeOf, out string why, StackLimits resolved)
    {
        if (shapeOf(item) is not { } shape) { why = "unknown item type"; return null; }
        var changed = new List<InventoryItem>();
        var added = new List<InventoryItem>();
        int left;
        lock (_lock)
        {
            why = "";
            if (tab < 0 || tab >= _tabs.Count) { why = "no such tab"; return null; }
            var t = _tabs[tab];
            if (t.Saved.Type != resolved.TabType) { why = "the tab changed"; return null; }
            if (resolved.TabName is not null
                && !string.Equals(t.Saved.Name, resolved.TabName, StringComparison.Ordinal))
            {
                why = "the tab changed";
                return null;
            }
            bool slotted = _rules.Slotted(t.Saved.Type);
            List<(int X, int Y)> spots;
            if (CellIn(t, item, 0, 0, out why) is var (slotX, slotY))
                spots = slotted ? [(slotX, slotY), .. _rules.OverflowSlots(t.Saved.Type).Select(s => (s, 0))] : [];
            else if (slotted && _rules.Holds(t.Saved.Type, item.TypeHash) && _rules.OverflowFallbackSlots(t.Saved.Type) is { Count: > 0 } overflow)
            {
                why = "";
                spots = [.. overflow.Select(s => (s, 0))];
            }
            else return null;
            if (!t.Saved.Public && item.Note is not null) item = item with { Note = PrivateTabNote(item.Note) };   // as in Place
            int SlotMax(int sx, int sy) => Math.Max(1, MaxStack(t, item, shape, sx, sy, resolved.GridLimit, resolved.SlottedMax));
            left = item.StackSize;
            foreach (var s in t.Items.Where(i => item.MercenaryContract is null && i.Item.MercenaryContract is null
                         && item.ContentData is not { Count: > 0 } && i.Item.ContentData is not { Count: > 0 }
                         && !PlayerInventories.HasSocketedGem(i.Item)
                         && i.Item.TypeHash == item.TypeHash && SlotMax(i.X, i.Y) is int max && max > 1 && i.Item.StackSize < max
                         && (slotted ? spots.Contains((i.X, i.Y)) : PlayerInventories.CanMergeNotes(i.Item.Note, item.Note)))
                         .OrderBy(i => slotted ? spots.IndexOf((i.X, i.Y)) : string.Equals(i.Item.Note, item.Note, StringComparison.Ordinal) ? 0 : 1)
                         .ThenByDescending(i => i.Item.StackSize).ToList())
            {
                if (left == 0) break;
                int take = Math.Min(left, SlotMax(s.X, s.Y) - s.Item.StackSize);
                left -= take;
                var bigger = s with
                {
                    Item = s.Item with
                    {
                        StackSize = (ushort)(s.Item.StackSize + take),
                        Note = PlayerInventories.MergeNotes(s.Item.Note, item.Note),
                    },
                };
                var grown = slotted ? bigger : PlayerInventories.Completed(bigger, shape);
                if (!string.Equals(s.Item.Note, grown.Item.Note, StringComparison.Ordinal)) _itemNotesDirty = true;
                t.Items[t.Items.IndexOf(s)] = grown;
                changed.Add(grown);
            }
            while (left > 0 && (slotted
                       ? spots.Where(p => !t.Items.Any(i => i.X == p.X && i.Y == p.Y)).Select(p => ((byte, byte)?)((byte)p.X, (byte)p.Y)).FirstOrDefault()
                       : FreeCellIn(t, shape.Width, shape.Height, shapeOf)) is { } cell)
            {
                int take = Math.Min(left, SlotMax(cell.Item1, cell.Item2));
                left -= take;
                var placed = new InventoryItem(_nextItemId++, cell.Item1, cell.Item2, item with { StackSize = (ushort)take });
                if (!slotted) placed = PlayerInventories.Completed(placed, shape);
                if (placed.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
                t.Items.Add(placed);
                added.Add(placed);
            }
        }
        if (changed.Count + added.Count > 0) Persist(tab);
        return new(changed, added, left);
    }

    /// <summary>What <see cref="FillSlots"/> did: grown and new stacks, how many item types had no room left in their slot
    /// and how many the server could not create.</summary>
    public sealed record SlotFill(IReadOnlyList<InventoryItem> Changed, IReadOnlyList<InventoryItem> Added, int Full, int Skipped);

    /// <summary>
    /// The /item_tab command: up to <paramref name="amount"/> more of every item type that has a slot of its own in a
    /// slotted tab (currency, essence, fragment, delve, blight, delirium, divination), each into that slot only and as far
    /// as the slot holds (<see cref="StashRules.MaxStack"/>; requires a Stack component), in one save.
    /// <paramref name="create"/> makes an item of a type, or null when the server can't write it. Null with the reason
    /// when the tab has no slots of its own.
    /// </summary>
    public SlotFill? FillSlots(int tab, int amount, Func<uint, Item?> create, Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        var changed = new List<InventoryItem>();
        var added = new List<InventoryItem>();
        int full = 0, skipped = 0;
        lock (_lock)
        {
            why = "";
            if (tab < 0 || tab >= _tabs.Count) { why = "no such tab"; return null; }
            var t = _tabs[tab];
            if (StashRules.NotShown(t.Saved.Type)) { why = $"the server doesn't show items on the {TypeName(t)} tab yet"; return null; }
            if (!_rules.Slotted(t.Saved.Type))
            {
                why = $"the {TypeName(t)} tab has no slot for each item type (a currency, essence, fragment, delve, blight, delirium or divination tab has)";
                return null;
            }
            foreach (var (type, slot) in _rules.Slots(t.Saved.Type).OrderBy(s => s.Value))
            {
                // A slot past the tab's published cells would draw over the tab.
                if (slot >= t.Grid.W * t.Grid.H || create(type) is not { } item || shapeOf(item) is not { } shape) { skipped++; continue; }
                var (x, y) = SlotCell(t, slot);
                int at = t.Items.FindIndex(i => i.X == x && i.Y == y);
                // Another type or a socketed item in the slot (two layout rows naming one slot): leave it.
                if (at >= 0 && (t.Items[at].Item.TypeHash != type || PlayerInventories.HasSocketedGem(t.Items[at].Item))) { skipped++; continue; }
                // A divination card is filled to its complete set.
                int max = t.Saved.Type == StashRules.Divination ? Math.Max(1, (int)shape.MaxStack) : MaxStack(t, item, shape, -1, -1);
                int room = max - (at >= 0 ? t.Items[at].Item.StackSize : 0);
                if (room <= 0) { full++; continue; }
                int take = Math.Min(amount, room);
                if (at >= 0)
                {
                    var grown = t.Items[at] with { Item = t.Items[at].Item with { StackSize = (ushort)(t.Items[at].Item.StackSize + take) } };
                    t.Items[at] = grown;
                    changed.Add(grown);
                }
                else
                {
                    var placed = new InventoryItem(_nextItemId++, (byte)x, (byte)y, item with { StackSize = (ushort)take });
                    t.Items.Add(placed);
                    added.Add(placed);
                }
            }
        }
        if (changed.Count + added.Count > 0) Persist(tab);
        return new(changed, added, full, skipped);
    }

    /// <summary>
    /// The /item_tab command on a tab without a slot per type (the gem tab): each of <paramref name="items"/> the tab
    /// holds and doesn't have yet (by <paramref name="key"/>) into the first free cell, in order, in one save.
    /// <see cref="SlotFill.Full"/> counts the ones already there, <see cref="SlotFill.Skipped"/> the ones that found no
    /// room or that the tab doesn't hold.
    /// </summary>
    public SlotFill? FillCells(int tab, IEnumerable<Item> items, Func<Item, string> key, Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        var added = new List<InventoryItem>();
        int present = 0, skipped = 0;
        lock (_lock)
        {
            why = "";
            if (tab < 0 || tab >= _tabs.Count) { why = "no such tab"; return null; }
            var t = _tabs[tab];
            var have = t.Items.Select(i => key(i.Item)).ToHashSet();
            foreach (var item in items)
            {
                if (!have.Add(key(item))) { present++; continue; }
                if (!_rules.Holds(t.Saved.Type, item.TypeHash) || shapeOf(item) is not { } shape
                    || FreeCellIn(t, shape.Width, shape.Height, shapeOf) is not { } cell) { skipped++; continue; }
                var placed = PlayerInventories.Completed(new InventoryItem(_nextItemId++, cell.X, cell.Y, item), shape);
                t.Items.Add(placed);
                added.Add(placed);
            }
        }
        if (added.Count > 0) Persist(tab);
        return new([], added, present, skipped);
    }

    /// <summary>One missing standard flask/tincture base and each creatable unique flask/tincture identity.</summary>
    public SlotFill? FillFlasks(int tab, ItemCatalog catalog, Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        if (TabType(tab) != StashRules.Flask) { why = "select a Flask stash tab"; return null; }
        static int Kind(ItemCatalog.BaseType t) => t.Class switch
        { "LifeFlask" => 0, "ManaFlask" => 1, "HybridFlask" => 2, "UtilityFlask" => 3, "Tincture" => 4, _ => -1 };
        var flasks = catalog.All.Where(t => t.Supported && Kind(t) >= 0 && !t.Id.EndsWith("Royale", StringComparison.Ordinal))
            .OrderBy(Kind).ThenBy(t => t.DropLevel).ThenBy(t => t.Name, StringComparer.Ordinal).Select(t => ItemCatalog.Create(t));
        var uniques = new UniqueCatalog(catalog);
        var uniqueEntries = uniques.All.Where(d => catalog.Find(d.BaseTypeId) is { } t && Kind(t) >= 0)
            .Select(d => uniques.Create(d.Name, Random.Shared)).ToArray();
        string Key(Item i) => i.Rarity == ItemRarity.Unique
            ? $"unique:{i.TypeHash:x8}:{i.VisualIdentity:x4}:{string.Join(",", i.NameWords)}" : $"base:{i.TypeHash:x8}";
        var fill = FillCells(tab, flasks.Concat(uniqueEntries.OfType<Item>()).DistinctBy(Key), Key, shapeOf, out why);
        return fill is null ? null : fill with { Skipped = fill.Skipped + uniqueEntries.Count(i => i is null) };
    }

    /// <summary>Exchange unchanged single-cell inputs in one grid tab without exposing partial removals.</summary>
    public InventoryItem? CombineCells(int tab, InventoryItem[] inputs, Item result, Func<Item, PlayerInventories.Shape?> shapeOf) =>
        CombineCells(tab, inputs, result, shapeOf, allowMultiCellInputs: false);

    /// <summary>The result occupies one cell at the first input’s origin, even for larger inputs.</summary>
    public InventoryItem? CombineCells(int tab, InventoryItem[] inputs, Item result, Func<Item, PlayerInventories.Shape?> shapeOf,
        bool allowMultiCellInputs)
    {
        if (!PlayerInventories.CanCombineCells(inputs, result, shapeOf, allowMultiCellInputs)) return null;
        InventoryItem? added;
        lock (_lock)
        {
            if (!IsShownTab(tab) || !StashRules.IsGrid(_tabs[tab].Saved.Type)) return null;
            added = PlayerInventories.CombineCells(_tabs[tab].Items, inputs, result, ref _nextItemId);
            if (added is null) return null;
            if (inputs.Any(i => i.Item.Note is { Length: > 0 }) || result.Note is { Length: > 0 }) _itemNotesDirty = true;
        }
        Persist(tab);
        return added;
    }

    /// <summary>The tab's StashType row, or null for no such tab.</summary>
    public byte? TabType(int tab) { lock (_lock) return tab >= 0 && tab < _tabs.Count ? _tabs[tab].Saved.Type : null; }

    /// <summary>The tab's player-visible name, or null for no such tab.</summary>
    public string? TabName(int tab)
    {
        lock (_lock) return tab >= 0 && tab < _tabs.Count ? _tabs[tab].Saved.Name : null;
    }

    /// <summary>Replaces an item in a tab with a changed copy (same id and cell), saved; null when it is not there (currency
    /// used on an item in the stash, e.g. the currency tab's crafting slot).</summary>
    public InventoryItem? Change(int tab, uint itemId, Func<Item, Item> change) => Change(tab, itemId, change, freshId: false);

    /// <summary><see cref="Change(int, uint, Func{Item, Item})"/>; when <paramref name="freshId"/> is true the changed item
    /// gets a fresh stash item id in the same cell, so a client that waits for a new id there sees the change.</summary>
    public InventoryItem? Change(int tab, uint itemId, Func<Item, Item> change, bool freshId)
    {
        InventoryItem result;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var items = _tabs[tab].Items;
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            string? priorNote = items[at].Item.Note;
            result = items[at] = items[at] with { Id = freshId ? _nextItemId++ : items[at].Id, Item = change(items[at].Item) };
            // Notes are saved by item id.
            if (!string.Equals(priorNote, result.Item.Note, StringComparison.Ordinal) || freshId && result.Item.Note is { Length: > 0 })
                _itemNotesDirty = true;
        }
        Persist(tab);
        return result;
    }

    /// <summary>Takes <paramref name="amount"/> off a stack in a tab (a split: less than the whole stack). Returns the
    /// stack as it is now, or null (nothing changes).</summary>
    public InventoryItem? Shrink(int tab, uint itemId, int amount) => Shrink(tab, itemId, amount, freshId: false);

    /// <summary>Takes <paramref name="amount"/> off a stack in a tab (a split: less than the whole stack). When
    /// <paramref name="freshId"/> is true, the remaining stack receives a fresh stash item id (as retail PoE emits for
    /// continuously usable stacks so the client's <c>AutoRepeatApplyHandler</c> sees a new item id and continues firing
    /// while held). Returns the stack as it is now, or null (nothing changes).</summary>
    public InventoryItem? Shrink(int tab, uint itemId, int amount, bool freshId)
    {
        InventoryItem result;
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            var items = _tabs[tab].Items;
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0 || amount < 1 || amount >= items[at].Item.StackSize) return null;
            uint nextId = freshId ? _nextItemId++ : items[at].Id;
            result = items[at] = items[at] with { Id = nextId, Item = items[at].Item with { StackSize = (ushort)(items[at].Item.StackSize - amount) } };
            if (freshId && result.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
        }
        Persist(tab);
        return result;
    }

    /// <summary>The first free cell of a tab for an item of this size (column by column), or null.</summary>
    public (byte X, byte Y)? FreeCell(int tab, byte width, byte height, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        lock (_lock) return FreeCellIn(_tabs[tab], width, height, shapeOf);
    }

    static (byte X, byte Y)? FreeCellIn(TabState t, byte width, byte height, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        for (int x = 0; x + width <= t.Grid.W; x++)
            for (int y = 0; y + height <= t.Grid.H; y++)
                if (!t.Items.Any(i => shapeOf(i.Item) is { } s && i.X < x + width && x < i.X + s.Width && i.Y < y + height && y < i.Y + s.Height))
                    return ((byte)x, (byte)y);
        return null;
    }

    /// <summary>First empty crafting/any-item slot (e.g. Currency/Essence <c>CraftingSlot</c>, Blight <c>CraftingItem</c>,
    /// Delve/Ultimatum <c>GenericSlot*</c>) in <paramref name="tab"/> for a direct Ctrl-click of a non-quest item that the
    /// tab does not otherwise hold, or null when the tab has no empty crafting slot.</summary>
    public (byte X, byte Y)? FreeAnySlot(int tab, Item item)
    {
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count) return null;
            if (item.Components.Contains("Quest") || _rules.IsQuestItem(item.TypeHash)) return null;
            var t = _tabs[tab];
            if (t.Saved.UniqueCategory != 0) return null;
            foreach (int slot in _rules.AnySlots(t.Saved.Type))
                if (!t.Items.Any(i => i.X == slot && i.Y == 0))
                    return ((byte)slot, (byte)0);
            return null;
        }
    }

    /// <summary>Where Ctrl + click puts an item that doesn't stack: its slot in a slotted tab when the slot is empty, else
    /// the first free cell; null when there is none or the tab doesn't hold it.</summary>
    public (byte X, byte Y)? CellFor(int tab, Item item, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        lock (_lock)
        {
            if (tab < 0 || tab >= _tabs.Count || shapeOf(item) is not { } shape) return null;
            var t = _tabs[tab];
            if (TakesInMapRow(t, item))   // the first free map cell; null when the row is full
                return Enumerable.Range(0, t.Grid.W).Where(x => _rules.IsMapSlot(t.Saved.Type, x, 0) && !t.Items.Any(i => i.X == x && i.Y == 0))
                    .Select(x => ((byte, byte)?)((byte)x, (byte)0)).FirstOrDefault();
            if (t.Saved.UniqueCategory == 0 && _rules.TakesInTrialSlot(t.Saved.Type, item.TypeHash))
                return _rules.TrialCells(t.Saved.Type).Where(c => !t.Items.Any(i => i.X == c.X && i.Y == c.Y))
                    .Select(c => ((byte, byte)?)c).FirstOrDefault();
            if (t.Saved.UniqueCategory == 0 && _rules.AreaCells(t.Saved.Type, item.TypeHash) is { Count: > 0 } area)
                return area.Where(c => !t.Items.Any(i => i.X == c.X && i.Y == c.Y)).Select(c => ((byte, byte)?)c).FirstOrDefault();
            if (CellIn(t, item, 0, 0, out _) is not var (sx, sy)) return null;
            if (t.Saved.UniqueCategory != 0)
                return t.Saved.Type is StashRules.Map or StashRules.Breach
                    ? FreeCellIn(t, shape.Width, shape.Height, shapeOf)
                    : t.Items.Any(i => i.X == sx && i.Y == sy) ? null : ((byte)sx, (byte)sy);
            if (!_rules.Slotted(t.Saved.Type)) return FreeCellIn(t, shape.Width, shape.Height, shapeOf);
            return t.Items.Any(i => i.X == sx && i.Y == sy) ? null : ((byte)sx, (byte)sy);
        }
    }

    /// <summary>How many of an item type the stash holds, in every tab.</summary>
    public int CountOf(uint itemType)
    {
        lock (_lock) return _tabs.SelectMany(t => t.Items).Where(i => i.Item.TypeHash == itemType).Sum(i => (int)i.Item.StackSize);
    }

    /// <summary>What <see cref="Pay"/> took, per tab: the stacks it emptied (ids) and the ones it left smaller.</summary>
    public sealed record Payment(IReadOnlyDictionary<int, (List<uint> Removed, List<InventoryItem> Changed)> Tabs);

    /// <summary>Spends one unit from the named stack, using its current size when multiple players share a stash.</summary>
    public Payment? PayOne(int tab, InventoryItem selected) => PayOne(tab, selected, allowPublic: false);

    /// <summary>Spends one unit from the named stack, optionally allowing an explicitly clicked public stash tab.</summary>
    public Payment? PayOne(int tab, InventoryItem selected, bool allowPublic)
    {
        Payment payment;
        lock (_lock)
        {
            if (IsTrade || tab < 0 || tab >= _tabs.Count || _tabs[tab].Saved.Hidden
                || _tabs[tab].Saved.Type == StashRules.Trade
                || (!allowPublic && _tabs[tab].Saved.Public)) return null;
            var items = _tabs[tab].Items;
            int at = items.FindIndex(i => i.Id == selected.Id && i.Item.TypeHash == selected.Item.TypeHash);
            if (at < 0) return null;
            var current = items[at];
            var tabs = new Dictionary<int, (List<uint> Removed, List<InventoryItem> Changed)>();
            if (current.Item.StackSize > 1)
            {
                var left = current with { Item = current.Item with { StackSize = (ushort)(current.Item.StackSize - 1) } };
                items[at] = left;
                tabs[tab] = ([], [left]);
            }
            else
            {
                items.RemoveAt(at);
                if (current.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
                tabs[tab] = ([current.Id], []);
            }
            payment = new(tabs);
        }
        Persist(tab);
        return payment;
    }

    /// <summary>
    /// Takes <paramref name="amount"/> of an item type from the stash's stacks, in any visible non-folder tab, leftmost
    /// tab first as the tab buttons show them (resolving folder parent Position, else index) and within a tab in slot
    /// order (column, then row), in one save (a vendor takes its price from the stash too; callers pay from the inventory
    /// before they call this). Null (nothing changes) when the stash holds fewer.
    /// </summary>
    public Payment? Pay(uint itemType, int amount)
    {
        var tabs = new Dictionary<int, (List<uint> Removed, List<InventoryItem> Changed)>();
        lock (_lock)
        {
            bool SkipTab(int tab)
            {
                var saved = _tabs[tab].Saved;
                if (saved.Hidden || saved.Type == StashRules.Folder) return true;
                int parent = saved.Parent;
                for (int hops = 0; hops < 4 && parent != ushort.MaxValue && parent < _tabs.Count; hops++)
                {
                    if (_tabs[parent].Saved.Hidden) return true;
                    parent = _tabs[parent].Saved.Parent;
                }
                return false;
            }
            (int Outer, int Inner, int Tab) TabOrder(int tab)
            {
                var saved = _tabs[tab].Saved;
                int pos = saved.Position ?? tab;
                if (saved.Parent != ushort.MaxValue && saved.Parent < _tabs.Count)
                {
                    int parentIdx = saved.Parent;
                    var parent = _tabs[parentIdx].Saved;
                    int outer = parent.Position ?? parentIdx;
                    if (parent.Parent != ushort.MaxValue && parent.Parent < _tabs.Count)
                        outer = _tabs[parent.Parent].Saved.Position ?? parent.Parent;
                    return (outer, pos, tab);
                }
                return (pos, -1, tab);
            }
            var stacks = _tabs.SelectMany((t, tab) => SkipTab(tab) ? []
                    : t.Items.Where(i => i.Item.TypeHash == itemType).Select(i => (Tab: tab, Item: i)))
                .OrderBy(s => TabOrder(s.Tab)).ThenBy(s => s.Item.X).ThenBy(s => s.Item.Y).ToList();
            if (stacks.Sum(s => (int)s.Item.Item.StackSize) < amount) return null;
            foreach (var (tab, s) in stacks)
            {
                if (amount <= 0) break;
                int take = Math.Min(amount, s.Item.StackSize);
                amount -= take;
                var items = _tabs[tab].Items;
                var paid = tabs.TryGetValue(tab, out var p) ? p : tabs[tab] = ([], []);
                if (take == s.Item.StackSize)
                {
                    items.Remove(s);
                    paid.Removed.Add(s.Id);
                    if (s.Item.Note is { Length: > 0 }) _itemNotesDirty = true;
                }
                else paid.Changed.Add(items[items.IndexOf(s)] = s with { Item = s.Item with { StackSize = (ushort)(s.Item.StackSize - take) } });
            }
        }
        if (tabs.Count > 0) Persist([.. tabs.Keys]);
        return new Payment(tabs);
    }

    /// <summary>Whether an item dropped at (x, y) (in a slotted tab: into its slot) would land in an empty place.</summary>
    public bool IsFree(int tab, int x, int y, Item item, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        lock (_lock)
            return tab >= 0 && tab < _tabs.Count && shapeOf(item) is { } shape && CellIn(_tabs[tab], item, x, y, out _) is var (cx, cy)
                && InTheWay(_tabs[tab], cx, cy, shape, shapeOf).Count == 0;
    }

    /// <summary>The tab and the item, for an item id anywhere in the stash, or null.</summary>
    public (int Tab, InventoryItem Item)? Find(uint itemId)
    {
        lock (_lock)
            for (int tab = 0; tab < _tabs.Count; tab++)
                if (_tabs[tab].Items.FirstOrDefault(i => i.Id == itemId) is { } it) return (tab, it);
        return null;
    }

    // Items a special tab can't hold (or a slotted tab holds outside their slot) can't be seen or taken there: the client
    // only draws a special tab's own items. At load they go into their slot, else into the first normal tab with room.
    // Returns the tabs that changed.
    List<int> Repair(Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        var changed = new List<int>();
        for (int tab = 0; tab < _tabs.Count; tab++)
        {
            var t = _tabs[tab];
            // Without the tables there is nothing to check a special tab against, except a tab that shows nothing.
            if (StashRules.IsGrid(t.Saved.Type) || (!_rules.Loaded && !StashRules.NotShown(t.Saved.Type))) continue;
            foreach (var it in t.Items.ToList())
            {
                if (CellIn(t, it.Item, it.X, it.Y, out _) is var (sx, sy) && (sx, sy) == (it.X, it.Y)) continue;
                t.Items.Remove(it);
                if (CellIn(t, it.Item, 0, 0, out _) is var (cx, cy) && !t.Items.Any(i => i.X == cx && i.Y == cy))
                {
                    t.Items.Add(it with { X = (byte)cx, Y = (byte)cy });
                    Console.WriteLine($"[gateway] stash of {_account}: item {it.Id} moved into its slot {cx} of tab {tab}");
                    changed.Add(tab);
                    continue;
                }
                var shape = shapeOf(it.Item) ?? new(1, 1, "");
                var home = Enumerable.Range(0, _tabs.Count).Where(i => StashRules.IsGrid(_tabs[i].Saved.Type) && !_tabs[i].Saved.Hidden)
                    .Select(i => (Tab: i, Cell: FreeCellIn(_tabs[i], shape.Width, shape.Height, shapeOf))).FirstOrDefault(h => h.Cell is not null);
                if (home.Cell is not { } cell)
                {
                    t.Items.Add(it);   // nowhere to put it: it stays saved where it is
                    Console.WriteLine($"[gateway] stash of {_account}: item {it.Id} can't be shown in tab {tab} and no normal tab has room for it; it stays there");
                    continue;
                }
                _tabs[home.Tab].Items.Add(it with { X = cell.X, Y = cell.Y });
                Console.WriteLine($"[gateway] stash of {_account}: item {it.Id} can't be shown in the {TypeName(t)} tab {tab}; moved to tab {home.Tab} at ({cell.X}, {cell.Y})");
                changed.Add(tab);
                changed.Add(home.Tab);
            }
        }
        return [.. changed.Distinct()];
    }
    /// <summary>A fresh stash item id.</summary>
    public uint NewItemId() { lock (_lock) return _nextItemId++; }

    /// <summary>Forgets the account's loaded stash: the next use loads it from the database (tests: a restart).</summary>
    public static void Forget(string account) => ByAccount.TryRemove(account, out _);
}
