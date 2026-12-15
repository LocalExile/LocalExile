using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;
using static Program;

/// <summary>
/// Account-wide statistic counters for the cosmetic tracking records
/// (<c>StatisticTrackingMicrotransactions</c> / <c>StatisticTrackingMicrotransactionsStatistics</c>) and the old
/// map-device kill counters served in S→C 0x91. Counters live in memory and are persisted lazily (at most once per
/// few seconds on hot paths, always when a player leaves) in the account stash's module data.
/// </summary>
public static class MtxStatisticTracking
{
    const string SaveKey = "game.mtx-statistics.v1";
    const long PersistIntervalMs = 5000;
    const long MapDevicePushIntervalMs = 250;
    const int MaxSlots = 20;
    const int CounterUniqueKills = 36;
    const int CounterKills = 52;
    const int CounterDeaths = 53;
    const int CounterGoldLooted = 54;

    sealed class SavedStats
    {
        public Dictionary<uint, ulong>? Global { get; set; }
        public Dictionary<string, Dictionary<uint, ulong>>? Leagues { get; set; }
        public ulong[]? MapKills { get; set; }
    }

    sealed class AccountStats(string account)
    {
        public readonly string Account = account;
        public readonly object Lock = new();
        public readonly Dictionary<uint, ulong> Global = [];
        public readonly Dictionary<string, Dictionary<uint, ulong>> Leagues = new(StringComparer.OrdinalIgnoreCase);
        public readonly ulong[] MapKills = new ulong[4];
        public bool Dirty;
        public long LastPersistMs;
        public int Saving;
        public int MapDevicePushPending;
        public long MapDeviceLastPushMs;
        public bool HasMapDeviceArea;
        public ushort MapDeviceArea;
        public ulong MapDeviceInstance;
    }

    sealed record SlotDef(byte Slot, uint CounterId, byte Scope);
    sealed class TrackerDef(uint recordId, uint hash)
    {
        public readonly uint RecordId = recordId;
        public readonly uint Hash = hash;
        public SlotDef[] Slots = [];
    }

    sealed class TrackerCatalog
    {
        public readonly Dictionary<uint, TrackerDef> ByRecordId = [];
        public readonly List<TrackerDef> All = [];
        public readonly Dictionary<uint, uint[]> CounterRecords = [];
        public readonly Dictionary<ushort, uint> PickupVisualToCounter = [];
        public uint[] KillRecords = [];
        public uint[] UniqueKillRecords = [];
    }

    static readonly ConcurrentDictionary<string, AccountStats> Accounts = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<ushort, bool> MapAreaCache = new();
    static readonly Lock CatalogLock = new();
    static TrackerCatalog? _catalog;

    static TrackerCatalog Definitions
    {
        get
        {
            var catalog = Volatile.Read(ref _catalog);
            if (catalog is not null) return catalog;
            lock (CatalogLock) return _catalog ??= BuildCatalog();
        }
    }

    static TrackerCatalog BuildCatalog()
    {
        var catalog = new TrackerCatalog();
        var trackerRows = ClientTables.TableOrNull("StatisticTrackingMicrotransactions");
        var statsRows = ClientTables.TableOrNull("StatisticTrackingMicrotransactionsStatistics");
        var gameSpecific = ClientTables.TableOrNull("MtxTypeGameSpecific");
        if (trackerRows is null || statsRows is null || gameSpecific is null) return catalog;

        var gsType = new int?[gameSpecific.Count];
        var gsHash = new uint[gameSpecific.Count];
        for (int row = 0; row < gameSpecific.Count; row++)
        {
            gsType[row] = Int(gameSpecific[row], "Type");
            if (gameSpecific[row].LongOrNull("HASH32") is long hash) gsHash[row] = (uint)hash;
        }

        var trackers = new TrackerDef?[trackerRows.Count];
        var trackerSlots = new List<SlotDef>?[trackerRows.Count];
        for (int row = 0; row < trackerRows.Count; row++)
        {
            if (Int(trackerRows[row], "MtxTypeGameSpecific") is not int gs || gs < 0 || gs >= gameSpecific.Count
                || gsType[gs] is not int mtxRow || gsHash[gs] == 0) continue;
            var def = new TrackerDef((uint)mtxRow + 1, gsHash[gs]);
            trackers[row] = def;
            trackerSlots[row] = [];
            catalog.All.Add(def);
            catalog.ByRecordId[def.RecordId] = def;
        }

        var ivHashes = Hash16s("ItemVisualIdentity");
        var counterRecords = new Dictionary<uint, HashSet<uint>>();
        for (int row = 0; row < statsRows.Count; row++)
        {
            var stat = statsRows[row];
            if (Int(stat, "Id") is not int trackerRow || trackerRow < 0 || trackerRow >= trackers.Length
                || trackers[trackerRow] is not { } tracker) continue;
            if (Int(stat, "__col1") is not int slot || slot < 0 || slot >= MaxSlots) continue;
            if (Int(stat, "__col2") is not int counter || counter < 0) continue;
            byte scope = (byte)(Int(stat, "Type") ?? 0);
            trackerSlots[trackerRow]!.Add(new SlotDef((byte)slot, (uint)counter, scope));
            if (!counterRecords.TryGetValue((uint)counter, out var records))
                counterRecords[(uint)counter] = records = [];
            records.Add(tracker.RecordId);

            // Ground pickups are tracked by the currency/exotic-item visuals of the Pilfering Ring (tracker row 1)
            // and Tracking Scroll of Exotic Items (tracker row 21).
            if (trackerRow is 1 or 21 && ivHashes is not null
                && Int(stat, "ItemVisualIdentity") is int visualRow && visualRow >= 0 && visualRow < ivHashes.Length
                && ivHashes[visualRow] != 0)
                catalog.PickupVisualToCounter.TryAdd(ivHashes[visualRow], (uint)counter);
        }

        for (int trackerRow = 0; trackerRow < trackerSlots.Length; trackerRow++)
            if (trackers[trackerRow] is { } tracker && trackerSlots[trackerRow] is { } list)
                tracker.Slots = [.. list];

        foreach (var (counter, records) in counterRecords)
            catalog.CounterRecords[counter] = [.. records.Order()];

        static uint[] UnionRecords(TrackerCatalog catalog, params uint[] counters)
        {
            var set = new HashSet<uint>();
            foreach (uint counter in counters)
                if (catalog.CounterRecords.TryGetValue(counter, out var records)) set.UnionWith(records);
            return [.. set.Order()];
        }
        catalog.KillRecords = UnionRecords(catalog, (uint)CounterKills);
        catalog.UniqueKillRecords = UnionRecords(catalog, (uint)CounterKills, (uint)CounterUniqueKills);
        return catalog;
    }

    static int? Int(ClientRow row, string name) => row.LongOrNull(name) is long v and >= int.MinValue and <= int.MaxValue ? (int)v : null;

    static ushort[]? Hash16s(string table) => ClientTables.TableOrNull(table) is { } rows
        ? [.. rows.Select(r => Int(r, "HASH16") is int h and >= 0 and <= ushort.MaxValue ? (ushort)h : (ushort)0)]
        : null;

    static string AccountOf(Player player) =>
        player.Character.Account is { Length: > 0 } account ? account : CharacterName(player);

    static string LeagueOf(Player player) =>
        (player.Character.League ?? GameServer.Core.Accounts.LeagueCatalog.Standard).Trim();

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    static AccountStats StateFor(Player player)
    {
        string account = AccountOf(player);
        return Accounts.GetOrAdd(account, name => LoadState(name, player));
    }

    static AccountStats LoadState(string account, Player player)
    {
        var state = new AccountStats(account) { LastPersistMs = Environment.TickCount64 };
        if (!Saves.IsOpen) return state;
        var catalog = Program.Items is { } items ? items : ItemsFor(player);
        string? json;
        try { json = AccountStash.For(account, catalog).ModuleData(SaveKey); }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException)
        {
            Console.WriteLine($"[gateway] mtx statistics of {account}: not loaded: {e.Message}");
            return state;
        }
        if (string.IsNullOrWhiteSpace(json)) return state;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedStats>(json, JsonOpts);
            if (saved is null) return state;
            if (saved.Global is not null)
                foreach (var (counter, value) in saved.Global) state.Global[counter] = value;
            if (saved.Leagues is not null)
                foreach (var (league, values) in saved.Leagues)
                {
                    var map = new Dictionary<uint, ulong>();
                    foreach (var (counter, value) in values) map[counter] = value;
                    state.Leagues[league] = map;
                }
            if (saved.MapKills is { Length: 4 } kills)
                Array.Copy(kills, state.MapKills, 4);
        }
        catch (JsonException e)
        {
            Console.WriteLine($"[gateway] mtx statistics of {account}: bad saved data: {e.Message}");
        }
        return state;
    }

    static Dictionary<uint, ulong> LeagueMap(AccountStats state, string league)
    {
        if (!state.Leagues.TryGetValue(league, out var map)) state.Leagues[league] = map = [];
        return map;
    }

    static ulong AddSaturated(ulong current, ulong amount) =>
        amount > ulong.MaxValue - current ? ulong.MaxValue : current + amount;

    static void AddCounter(AccountStats state, string league, uint counter, ulong amount)
    {
        state.Global[counter] = AddSaturated(state.Global.GetValueOrDefault(counter), amount);
        var map = LeagueMap(state, league);
        map[counter] = AddSaturated(map.GetValueOrDefault(counter), amount);
    }

    static void RecordCounter(Player player, uint counter, ulong amount)
    {
        if (amount == 0 || !CurrentGameWork || player.Closed || player.LeavingArea) return;
        var state = StateFor(player);
        string league = LeagueOf(player);
        lock (state.Lock)
        {
            AddCounter(state, league, counter, amount);
            state.Dirty = true;
        }
        MaybePersist(player, state);
        if (Definitions.CounterRecords.TryGetValue(counter, out var records))
            GameEvents.RunTrackerStatsChanged(player, records);
    }

    static void MaybePersist(Player player, AccountStats state, bool force = false)
    {
        if (!state.Dirty) return;
        long now = Environment.TickCount64;
        if (!force && now - Volatile.Read(ref state.LastPersistMs) < PersistIntervalMs) return;
        if (Interlocked.CompareExchange(ref state.Saving, 1, 0) != 0) return;
        try
        {
            string? json;
            lock (state.Lock)
            {
                if (!state.Dirty) return;
                state.Dirty = false;
                state.LastPersistMs = now;
                json = JsonSerializer.Serialize(new SavedStats
                {
                    Global = state.Global.Count == 0 ? null : new Dictionary<uint, ulong>(state.Global),
                    Leagues = state.Leagues.Count == 0 ? null : state.Leagues.ToDictionary(p => p.Key, p => new Dictionary<uint, ulong>(p.Value)),
                    MapKills = state.MapKills.Any(k => k != 0) ? (ulong[])state.MapKills.Clone() : null,
                }, JsonOpts);
            }
            if (json is null) return;
            if (!Saves.IsOpen)
            {
                lock (state.Lock) state.Dirty = true;
                return;
            }
            var catalog = Program.Items is { } items ? items : ItemsFor(player);
            bool changed = AccountStash.For(state.Account, catalog).ChangeModuleData(SaveKey, _ => json);
            if (!changed) lock (state.Lock) state.Dirty = true;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException)
        {
            lock (state.Lock) state.Dirty = true;
            Console.WriteLine($"[gateway] mtx statistics of {state.Account}: not saved: {e.Message}");
        }
        finally
        {
            Volatile.Write(ref state.Saving, 0);
        }
    }

    static void Flush(Player player)
    {
        string account = AccountOf(player);
        if (Accounts.TryGetValue(account, out var state)) MaybePersist(player, state, force: true);
    }

    /// <summary>Preload the account's counters when a client starts an area and push the map-device tracker HUD
    /// values (reset for a newly entered map) once the area is ready.</summary>
    static async Task Prepare(Player player)
    {
        _ = Definitions;
        var state = StateFor(player);
        bool inMap = MapAreaCache.GetOrAdd(player.Layout.Hash, static hash => MapDevices.IsMapArea(hash));
        bool reset = false;
        if (inMap)
        {
            lock (state.Lock)
            {
                if (!state.HasMapDeviceArea || state.MapDeviceArea != player.Layout.Hash
                    || state.MapDeviceInstance != player.InstanceNumber)
                {
                    Array.Clear(state.MapKills);
                    state.HasMapDeviceArea = true;
                    state.MapDeviceArea = player.Layout.Hash;
                    state.MapDeviceInstance = player.InstanceNumber;
                    state.Dirty = true;
                    reset = true;
                }
                state.MapDevicePushPending = 0;
            }
            if (reset) MaybePersist(player, state, force: true);
        }
        if (player.Closed || player.LeavingArea) return;
        var entries = MapDeviceEntries(player);
        await Send(player, InstanceEntities.MapDeviceStatsReply(entries),
            $"0x0091 map device tracker on entry: {entries.Count} row(s)");
    }

    static Task TickMapDevice(Player player, double _)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        if (!MapAreaCache.GetOrAdd(player.Layout.Hash, static hash => MapDevices.IsMapArea(hash))) return Task.CompletedTask;
        var state = StateFor(player);
        if (Volatile.Read(ref state.MapDevicePushPending) == 0) return Task.CompletedTask;
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref state.MapDeviceLastPushMs) < MapDevicePushIntervalMs) return Task.CompletedTask;
        if (Interlocked.Exchange(ref state.MapDevicePushPending, 0) == 0) return Task.CompletedTask;
        Volatile.Write(ref state.MapDeviceLastPushMs, now);
        var entries = MapDeviceEntries(player);
        return Send(player, InstanceEntities.MapDeviceStatsReply(entries),
            $"0x0091 map device tracker update: {entries.Count} row(s)");
    }

    static Task OnPlayerLeaving(Player player, string _)
    {
        Flush(player);
        return Task.CompletedTask;
    }

    static Task OnMapCompleted(Player player)
    {
        Flush(player);
        return Task.CompletedTask;
    }

    static Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return Task.CompletedTask;
        bool unique = kill.Monster.Rarity == MonsterRarity.Unique;
        bool inMap = MapAreaCache.GetOrAdd(player.Layout.Hash, static hash => MapDevices.IsMapArea(hash));
        var state = StateFor(player);
        string league = LeagueOf(player);
        long now = Environment.TickCount64;
        lock (state.Lock)
        {
            AddCounter(state, league, CounterKills, 1);
            if (unique) AddCounter(state, league, CounterUniqueKills, 1);
            if (inMap)
            {
                state.MapKills[(int)kill.Monster.Rarity] = AddSaturated(state.MapKills[(int)kill.Monster.Rarity], 1);
                Volatile.Write(ref state.MapDevicePushPending, 1);
            }
            state.Dirty = true;
        }
        MaybePersist(player, state);
        var catalog = Definitions;
        var records = unique ? catalog.UniqueKillRecords : catalog.KillRecords;
        if (records.Length != 0) GameEvents.RunTrackerStatsChanged(player, records);
        return Task.CompletedTask;
    }

    static Task OnPlayerDied(Player player, uint _)
    {
        RecordCounter(player, CounterDeaths, 1);
        return Task.CompletedTask;
    }

    static Task OnGroundItemPicked(Player player, Item item, int quantity)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return Task.CompletedTask;
        int units = Math.Max(1, quantity);
        if (!Definitions.PickupVisualToCounter.TryGetValue(item.VisualIdentity, out uint counter))
        {
            if (ItemsFor(player).ByHash(item.TypeHash)?.Class != ItemDrops.GoldClass)
                return Task.CompletedTask;
            counter = CounterGoldLooted;
        }
        RecordCounter(player, counter, (ulong)units);
        return Task.CompletedTask;
    }

    /// <summary>Subscribes the tracker's game events for a loaded module.</summary>
    internal static void Register(string owner)
    {
        _ = Definitions;
        GameEvents.ClientReady.Add(owner, Prepare);
        GameEvents.AreaTick.Add(owner, GameEvents.Always(TickMapDevice));
        GameEvents.PlayerLeaving.Add(owner, OnPlayerLeaving);
        GameEvents.MapCompleted.Add(owner, OnMapCompleted);
        GameEvents.MonsterKilled.Add(owner, OnMonsterKilled);
        GameEvents.GroundItemPicked.Add(owner, OnGroundItemPicked);
        GameEvents.PlayerDied.Add(owner, OnPlayerDied);
    }

    /// <summary>Flush dirty counters and drop the in-memory cache when the module unloads/reloads.</summary>
    internal static void Unload()
    {
        if (Program.Items is { } items && Saves.IsOpen)
        {
            foreach (var state in Accounts.Values)
            {
                if (!state.Dirty) continue;
                try
                {
                    string? json;
                    lock (state.Lock)
                    {
                        if (!state.Dirty) continue;
                        state.Dirty = false;
                        json = JsonSerializer.Serialize(new SavedStats
                        {
                            Global = state.Global.Count == 0 ? null : new Dictionary<uint, ulong>(state.Global),
                            Leagues = state.Leagues.Count == 0 ? null : state.Leagues.ToDictionary(p => p.Key, p => new Dictionary<uint, ulong>(p.Value)),
                            MapKills = state.MapKills.Any(k => k != 0) ? (ulong[])state.MapKills.Clone() : null,
                        }, JsonOpts);
                    }
                    if (json is not null) AccountStash.For(state.Account, items).ChangeModuleData(SaveKey, _ => json);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException)
                {
                    Console.WriteLine($"[gateway] mtx statistics of {state.Account}: not saved on unload: {e.Message}");
                }
            }
        }
        Accounts.Clear();
        MapAreaCache.Clear();
        lock (CatalogLock) _catalog = null;
    }

    /// <summary>Attach the account's current tracker slot values to the owned MTX records the client will list.</summary>
    public static IReadOnlyList<InstanceMicrotransactions.Record> AttachRecordStats(Player player, IReadOnlyList<InstanceMicrotransactions.Record> records)
    {
        var catalog = Definitions;
        if (records.Count == 0 || catalog.All.Count == 0) return records;
        var state = StateFor(player);
        string league = LeagueOf(player);
        Dictionary<uint, uint[]> values;
        lock (state.Lock)
        {
            values = new Dictionary<uint, uint[]>(catalog.All.Count);
            foreach (var def in catalog.All)
            {
                var slots = new uint[MaxSlots];
                state.Leagues.TryGetValue(league, out var leagueMap);
                foreach (var slot in def.Slots)
                {
                    ulong value = slot.Scope == 1
                        ? leagueMap?.GetValueOrDefault(slot.CounterId) ?? 0
                        : state.Global.GetValueOrDefault(slot.CounterId);
                    slots[slot.Slot] = (uint)Math.Min(value, uint.MaxValue);
                }
                values[def.RecordId] = slots;
            }
        }
        var result = new List<InstanceMicrotransactions.Record>(records.Count);
        foreach (var record in records)
            result.Add(values.TryGetValue(record.Id, out var slots) ? record with { TrackerStats = slots } : record);
        return result;
    }

    /// <summary>One MTX record's tracker slots for S→C 0x204, or null when the record has no statistics.</summary>
    public static uint[]? RecordStats(Player player, uint recordId)
    {
        var catalog = Definitions;
        if (!catalog.ByRecordId.TryGetValue(recordId, out var def)) return null;
        var state = StateFor(player);
        string league = LeagueOf(player);
        var slots = new uint[MaxSlots];
        lock (state.Lock)
        {
            state.Leagues.TryGetValue(league, out var leagueMap);
            foreach (var slot in def.Slots)
            {
                ulong value = slot.Scope == 1
                    ? leagueMap?.GetValueOrDefault(slot.CounterId) ?? 0
                    : state.Global.GetValueOrDefault(slot.CounterId);
                slots[slot.Slot] = (uint)Math.Min(value, uint.MaxValue);
            }
        }
        return slots;
    }

    /// <summary>Clears every stat counter of one tracker record and returns the record ids that share a counter.</summary>
    public static IReadOnlyList<uint> ResetRecord(Player player, uint recordId)
    {
        var catalog = Definitions;
        if (!catalog.ByRecordId.TryGetValue(recordId, out var def)) return [];
        var counters = def.Slots.Select(s => s.CounterId).Distinct().ToArray();
        var state = StateFor(player);
        lock (state.Lock)
        {
            foreach (uint counter in counters)
            {
                state.Global.Remove(counter);
                foreach (var map in state.Leagues.Values) map.Remove(counter);
            }
            state.Dirty = true;
        }
        MaybePersist(player, state, force: true);
        var affected = new HashSet<uint> { recordId };
        foreach (uint counter in counters)
            if (catalog.CounterRecords.TryGetValue(counter, out var records)) affected.UnionWith(records);
        return [.. affected.Order()];
    }

    /// <summary>Clears every tracker counter and the map-device kills, returning every tracker record id.</summary>
    public static IReadOnlyList<uint> ResetAll(Player player)
    {
        var state = StateFor(player);
        lock (state.Lock)
        {
            state.Global.Clear();
            state.Leagues.Clear();
            Array.Clear(state.MapKills);
            Volatile.Write(ref state.MapDevicePushPending, 0);
            state.Dirty = true;
        }
        MaybePersist(player, state, force: true);
        return [.. Definitions.All.Select(t => t.RecordId)];
    }

    /// <summary>The S→C 0x91 map-device tracker entries: one named row carrying the four rarity kill totals (split
    /// across rows when a total exceeds the wire's u16 column), or one zero row when there are no kills yet.</summary>
    /// <summary>Reset the map-device kills when a new map is opened at the device and send the cleared values.</summary>
    public static async Task ResetMapForOpen(Player player)
    {
        var state = StateFor(player);
        lock (state.Lock)
        {
            Array.Clear(state.MapKills);
            state.HasMapDeviceArea = false;
            Volatile.Write(ref state.MapDevicePushPending, 0);
            state.Dirty = true;
        }
        MaybePersist(player, state, force: true);
        if (player.Closed || player.LeavingArea) return;
        var entries = MapDeviceEntries(player);
        await Send(player, InstanceEntities.MapDeviceStatsReply(entries),
            $"0x0091 map device tracker after opening map: {entries.Count} row(s)");
    }

    static bool HasActiveMapDevice(Player player)
    {
        if (MapAreaCache.GetOrAdd(player.Layout.Hash, static hash => MapDevices.IsMapArea(hash))) return true;
        var open = MapDevice.OpenOf(CharacterName(player));
        return open is { PortalsLeft: > 0 } && (open.Entrance ?? open.ReturnTo) is { } at
            && at.Area == player.Layout.Hash && at.Instance == player.InstanceNumber;
    }

    /// <summary>The S->C 0x91 map-device tracker entries: one named row carrying the four rarity kill totals (split
    /// across rows when a total exceeds the wire's u16 column), or one zero row when there are no kills yet or no map
    /// is open on the device.</summary>
    public static IReadOnlyList<InstanceEntities.MapDeviceStatEntry> MapDeviceEntries(Player player)
    {
        var state = StateFor(player);
        ulong normal, magic, rare, unique;
        if (!HasActiveMapDevice(player))
            normal = magic = rare = unique = 0;
        else
        {
            lock (state.Lock)
            {
                normal = state.MapKills[0];
                magic = state.MapKills[1];
                rare = state.MapKills[2];
                unique = state.MapKills[3];
            }
        }
        string name = CharacterName(player);
        if (normal == 0 && magic == 0 && rare == 0 && unique == 0)
            return [new(name, 0, 0, 0, 0)];
        var entries = new List<InstanceEntities.MapDeviceStatEntry>();
        while (normal != 0 || magic != 0 || rare != 0 || unique != 0)
        {
            ushort n = (ushort)Math.Min(normal, ushort.MaxValue);
            ushort m = (ushort)Math.Min(magic, ushort.MaxValue);
            ushort r = (ushort)Math.Min(rare, ushort.MaxValue);
            ushort u = (ushort)Math.Min(unique, ushort.MaxValue);
            entries.Add(new(name, n, m, r, u));
            normal -= n; magic -= m; rare -= r; unique -= u;
        }
        return entries;
    }
}

