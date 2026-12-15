using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;
using static Program;

/// <summary>
/// Account-wide statistic counters for the cosmetic tracking records
/// (<c>StatisticTrackingMicrotransactions</c> / <c>StatisticTrackingMicrotransactionsStatistics</c>) and per-run
/// map-device kill counters served in S→C 0x91. Account counters live in memory and are persisted lazily on the area
/// tick when dirty (at most once per few seconds, and always flushed on leave/map completion/reset/unload) in the
/// account stash's module data. Map-device kill counters live per active map run/instance in memory so co-op party
/// members share live per-character rows and characters/leagues never bleed into each other.
/// </summary>
public static class MtxStatisticTracking
{
    const string SaveKey = "game.mtx-statistics.v1";
    const long PersistIntervalMs = 5000;
    const long MapDevicePushIntervalMs = 250;
    const int MaxSlots = 20;
    const int MaxTrackedRuns = 256;
    const int MaxCountedMonstersPerRun = 16384;
    const int CounterUniqueKills = 36;
    const int CounterKills = 52;
    const int CounterDeaths = 53;
    const int CounterGoldLooted = 54;

    sealed class SavedStats
    {
        public Dictionary<uint, ulong>? Global { get; set; }
        public Dictionary<string, Dictionary<uint, ulong>>? Leagues { get; set; }
    }

    sealed class AccountStats(string account)
    {
        public readonly string Account = account;
        public readonly object Lock = new();
        public readonly Dictionary<uint, ulong> Global = [];
        public readonly Dictionary<string, Dictionary<uint, ulong>> Leagues = new(StringComparer.OrdinalIgnoreCase);
        public bool Dirty;
        public long LastPersistMs;
        public readonly object PersistLock = new();
    }

    readonly record struct RunKey(Guid Run, ushort Area, ulong Instance)
    {
        public bool IsEmpty => Run == Guid.Empty && Area == 0 && Instance == 0;
        public static RunKey ForRun(Guid run) => new(run, 0, 0);
        public static RunKey ForInstance(ushort area, ulong instance) => new(Guid.Empty, area, instance);
    }

    sealed class RunKillTracker
    {
        public readonly object Lock = new();
        public readonly Dictionary<string, ulong[]> ByCharacter = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<uint> CountedMonsters = [];
        public long Version;
        public long LastTouchedMs = Environment.TickCount64;
    }

    sealed class PlayerPushState
    {
        public RunKey LastRun;
        public long LastVersion = -1;
        public long LastPushMs;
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
        public readonly Dictionary<uint, TrackerDef> ByHash = [];
        public readonly List<TrackerDef> All = [];
        public readonly Dictionary<uint, uint[]> CounterRecords = [];
        public readonly Dictionary<ushort, uint> PickupVisualToCounter = [];
        public uint[] KillRecords = [];
        public uint[] UniqueKillRecords = [];
    }

    static readonly ConcurrentDictionary<string, AccountStats> Accounts = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<RunKey, RunKillTracker> Runs = new();
    static readonly ConcurrentDictionary<ushort, bool> MapAreaCache = new();
    static readonly Store<Player, PlayerPushState> PlayerPushes = new();
    static TrackerCatalog _catalog = new();

    static TrackerCatalog Definitions => Volatile.Read(ref _catalog);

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
            catalog.ByHash[def.Hash] = def;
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

    static bool IsMapArea(ushort areaHash) =>
        MapAreaCache.GetOrAdd(areaHash, static hash => MapDevices.IsMapArea(hash));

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
        if (Definitions.CounterRecords.TryGetValue(counter, out var records))
            GameEvents.RunTrackerStatsChanged(player, records);
    }

    static void MaybePersist(Player player, AccountStats state, bool force = false)
    {
        if (!force && (!Volatile.Read(ref state.Dirty) || Environment.TickCount64 - Volatile.Read(ref state.LastPersistMs) < PersistIntervalMs))
            return;
        bool taken = false;
        try
        {
            if (force) Monitor.Enter(state.PersistLock, ref taken);
            else Monitor.TryEnter(state.PersistLock, ref taken);
            if (!taken) return;
            if (!Volatile.Read(ref state.Dirty)) return;
            long now = Environment.TickCount64;
            if (!force && now - Volatile.Read(ref state.LastPersistMs) < PersistIntervalMs) return;
            string json;
            lock (state.Lock)
            {
                if (!state.Dirty) return;
                state.Dirty = false;
                Volatile.Write(ref state.LastPersistMs, now);
                json = JsonSerializer.Serialize(new SavedStats
                {
                    Global = state.Global.Count == 0 ? null : new Dictionary<uint, ulong>(state.Global),
                    Leagues = state.Leagues.Count == 0 ? null : state.Leagues.ToDictionary(p => p.Key, p => new Dictionary<uint, ulong>(p.Value)),
                }, JsonOpts);
            }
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
            if (taken) Monitor.Exit(state.PersistLock);
        }
    }

    static void Flush(Player player)
    {
        string account = AccountOf(player);
        if (Accounts.TryGetValue(account, out var state)) MaybePersist(player, state, force: true);
    }

    /// <summary>The active map run key for <paramref name="player"/> (their current map instance, or the live device
    /// run with remaining portals in their current hideout/endgame town), or empty when none is active.</summary>
    static RunKey ActiveRunKey(Player player)
    {
        if (IsMapArea(player.Layout.Hash))
        {
            if (MapDevice.ForInstance(player) is { } map) return RunKey.ForRun(map.Run);
            return player.InstanceNumber != 0 ? RunKey.ForInstance(player.Layout.Hash, player.InstanceNumber) : default;
        }
        // In a hideout (owner or visiting party member): the shared map device run at this entrance.
        if (MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber) is { PortalsLeft: > 0 } shared)
            return RunKey.ForRun(shared.Run);
        // Personal endgame-town map device (Karui Shores): the character's own open run at this entrance.
        if (MapDevice.OpenOf(CharacterName(player)) is { PortalsLeft: > 0 } own
            && (own.Entrance ?? own.ReturnTo) is { } at
            && at.Area == player.Layout.Hash && at.Instance == player.InstanceNumber)
            return RunKey.ForRun(own.Run);
        return default;
    }

    static RunKillTracker GetOrAddRun(RunKey key)
    {
        if (Runs.TryGetValue(key, out var existing)) return existing;
        if (Runs.Count >= MaxTrackedRuns) PruneOldRuns();
        return Runs.GetOrAdd(key, static _ => new RunKillTracker());
    }

    static void PruneOldRuns()
    {
        foreach (var pair in Runs.OrderBy(p => Volatile.Read(ref p.Value.LastTouchedMs)).Take(Runs.Count / 2))
            Runs.TryRemove(pair.Key, out _);
    }

    /// <summary>Preload the account's counters when a client starts an area and push the map-device tracker HUD
    /// values once the area is ready.</summary>
    static async Task Prepare(Player player)
    {
        _ = StateFor(player);
        if (player.Closed || player.LeavingArea) return;
        var key = ActiveRunKey(player);
        long version = !key.IsEmpty && Runs.TryGetValue(key, out var run) ? Volatile.Read(ref run.Version) : 0;
        var push = PlayerPushes.GetValue(player, static _ => new PlayerPushState());
        push.LastRun = key;
        push.LastVersion = version;
        push.LastPushMs = Environment.TickCount64;
        var entries = MapDeviceEntries(player);
        await Send(player, InstanceEntities.MapDeviceStatsReply(entries),
            $"0x0091 map device tracker on entry: {entries.Count} row(s)");
    }

    static Task Tick(Player player, double _)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        string account = AccountOf(player);
        if (Accounts.TryGetValue(account, out var state) && Volatile.Read(ref state.Dirty))
            MaybePersist(player, state);

        var key = ActiveRunKey(player);
        if (key.IsEmpty || !Runs.TryGetValue(key, out var run)) return Task.CompletedTask;
        long version = Volatile.Read(ref run.Version);
        var push = PlayerPushes.GetValue(player, static _ => new PlayerPushState());
        if (push.LastRun == key && push.LastVersion == version) return Task.CompletedTask;
        long now = Environment.TickCount64;
        if (now - push.LastPushMs < MapDevicePushIntervalMs) return Task.CompletedTask;
        push.LastRun = key;
        push.LastVersion = version;
        push.LastPushMs = now;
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
        var state = StateFor(player);
        string league = LeagueOf(player);
        lock (state.Lock)
        {
            AddCounter(state, league, CounterKills, 1);
            if (unique) AddCounter(state, league, CounterUniqueKills, 1);
            state.Dirty = true;
        }
        int rarity = (int)kill.Monster.Rarity;
        if ((uint)rarity < 4 && IsMapArea(player.Layout.Hash))
        {
            var key = ActiveRunKey(player);
            if (!key.IsEmpty)
            {
                var run = GetOrAddRun(key);
                string character = CharacterName(player);
                long now = Environment.TickCount64;
                lock (run.Lock)
                {
                    // Deduplicate Gravebind party kill-shares by monster object id so one death counts once on the device HUD.
                    if (kill.Monster.ObjectId == 0
                        || run.CountedMonsters.Count >= MaxCountedMonstersPerRun
                        || run.CountedMonsters.Add(kill.Monster.ObjectId))
                    {
                        if (!run.ByCharacter.TryGetValue(character, out var counts))
                            run.ByCharacter[character] = counts = new ulong[4];
                        counts[rarity] = AddSaturated(counts[rarity], 1);
                        Volatile.Write(ref run.Version, run.Version + 1);
                        Volatile.Write(ref run.LastTouchedMs, now);
                    }
                }
            }
        }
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
        Volatile.Write(ref _catalog, BuildCatalog());
        GameEvents.ClientReady.Add(owner, Prepare);
        GameEvents.AreaTick.Add(owner, GameEvents.Always(Tick));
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
                try
                {
                    lock (state.PersistLock)
                    {
                        if (!Volatile.Read(ref state.Dirty)) continue;
                        string? json;
                        lock (state.Lock)
                        {
                            if (!state.Dirty) continue;
                            state.Dirty = false;
                            json = JsonSerializer.Serialize(new SavedStats
                            {
                                Global = state.Global.Count == 0 ? null : new Dictionary<uint, ulong>(state.Global),
                                Leagues = state.Leagues.Count == 0 ? null : state.Leagues.ToDictionary(p => p.Key, p => new Dictionary<uint, ulong>(p.Value)),
                            }, JsonOpts);
                        }
                        if (json is not null) AccountStash.For(state.Account, items).ChangeModuleData(SaveKey, _ => json);
                    }
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException)
                {
                    Console.WriteLine($"[gateway] mtx statistics of {state.Account}: not saved on unload: {e.Message}");
                }
            }
        }
        Accounts.Clear();
        Runs.Clear();
        MapAreaCache.Clear();
        Volatile.Write(ref _catalog, new TrackerCatalog());
    }

    static TrackerDef? FindTracker(TrackerCatalog catalog, uint recordId, uint mtxTypeHash) =>
        catalog.ByRecordId.TryGetValue(recordId, out var def) ? def
        : mtxTypeHash != 0 && catalog.ByHash.TryGetValue(mtxTypeHash, out def) ? def
        : null;

    static uint[] BuildSlotsLocked(TrackerDef def, AccountStats state, Dictionary<uint, ulong>? leagueMap)
    {
        var slots = new uint[MaxSlots];
        foreach (var slot in def.Slots)
        {
            ulong value = slot.Scope == 1
                ? leagueMap?.GetValueOrDefault(slot.CounterId) ?? 0
                : state.Global.GetValueOrDefault(slot.CounterId);
            slots[slot.Slot] = (uint)Math.Min(value, uint.MaxValue);
        }
        return slots;
    }

    /// <summary>The tracker's <c>MtxTypeGameSpecific</c> HASH32 for a catalog tracker record id, or 0.</summary>
    public static uint TrackerHash(uint recordId) =>
        Definitions.ByRecordId.TryGetValue(recordId, out var def) ? def.Hash : 0;

    /// <summary>Attach the account's current tracker slot values to the owned MTX records the client will list.</summary>
    public static IReadOnlyList<InstanceMicrotransactions.Record> AttachRecordStats(Player player, IReadOnlyList<InstanceMicrotransactions.Record> records)
    {
        var catalog = Definitions;
        if (records.Count == 0 || catalog.All.Count == 0) return records;
        var state = StateFor(player);
        string league = LeagueOf(player);
        Dictionary<uint, uint[]>? byHash = null;
        var result = new List<InstanceMicrotransactions.Record>(records.Count);
        lock (state.Lock)
        {
            state.Leagues.TryGetValue(league, out var leagueMap);
            foreach (var record in records)
            {
                if (FindTracker(catalog, record.Id, record.MtxTypeHash) is not { } def)
                {
                    result.Add(record);
                    continue;
                }
                byHash ??= [];
                if (!byHash.TryGetValue(def.Hash, out var slots))
                    byHash[def.Hash] = slots = BuildSlotsLocked(def, state, leagueMap);
                result.Add(record with { TrackerStats = slots });
            }
        }
        return result;
    }

    /// <summary>One MTX record's tracker slots for S→C 0x204, or null when the record has no statistics.</summary>
    public static uint[]? RecordStats(Player player, uint recordId) =>
        RecordStats(player, recordId, 0);

    /// <summary>One MTX record's tracker slots by record id or <c>MtxTypeGameSpecific</c> hash (supporting both catalog
    /// and locally granted/mod-owned records), or null when the record has no statistics.</summary>
    public static uint[]? RecordStats(Player player, uint recordId, uint mtxTypeHash)
    {
        var catalog = Definitions;
        if (FindTracker(catalog, recordId, mtxTypeHash) is not { } def) return null;
        var state = StateFor(player);
        string league = LeagueOf(player);
        lock (state.Lock)
        {
            state.Leagues.TryGetValue(league, out var leagueMap);
            return BuildSlotsLocked(def, state, leagueMap);
        }
    }

    /// <summary>Clears every stat counter of one tracker record and returns the catalog record ids that share a counter.</summary>
    public static IReadOnlyList<uint> ResetRecord(Player player, uint recordId) =>
        ResetRecord(player, recordId, 0, ScopeAll);

    /// <summary>Clears every stat counter of one tracker record (matching catalog or locally granted records via
    /// <paramref name="mtxTypeHash"/>) and returns the catalog record ids that share a counter.</summary>
    public static IReadOnlyList<uint> ResetRecord(Player player, uint recordId, uint mtxTypeHash) =>
        ResetRecord(player, recordId, mtxTypeHash, ScopeAll);

    /// <summary>Counter scope row from <c>StatisticTrackingMicrotransactionCounterType.dat</c> (0 = Global,
    /// 1 = CurrentLeagueCategoryOnly, 0xff = All scopes).</summary>
    public const byte ScopeGlobal = 0, ScopeLeague = 1, ScopeAll = 0xff;

    /// <summary>Clears stat counters of one tracker record for <paramref name="scope"/> (0 = Global only,
    /// 1 = current league only, 0xff = both Global and all leagues) and returns the affected record ids.</summary>
    public static IReadOnlyList<uint> ResetRecord(Player player, uint recordId, uint mtxTypeHash, byte scope)
    {
        if (scope is not (ScopeGlobal or ScopeLeague or ScopeAll)) return [];
        var catalog = Definitions;
        if (FindTracker(catalog, recordId, mtxTypeHash) is not { } def) return [];
        var counters = (scope == ScopeAll ? def.Slots : def.Slots.Where(s => s.Scope == scope))
            .Select(s => s.CounterId).Distinct().ToArray();
        var state = StateFor(player);
        string league = LeagueOf(player);
        bool changed = false;
        lock (state.Lock)
        {
            foreach (uint counter in counters)
            {
                if (scope is ScopeGlobal or ScopeAll && state.Global.Remove(counter)) changed = true;
                if (scope == ScopeLeague)
                {
                    if (state.Leagues.TryGetValue(league, out var leagueMap) && leagueMap.Remove(counter))
                        changed = true;
                }
                else if (scope == ScopeAll)
                {
                    foreach (var map in state.Leagues.Values)
                        if (map.Remove(counter)) changed = true;
                }
            }
            if (changed) state.Dirty = true;
        }
        if (changed) MaybePersist(player, state, force: true);
        var affected = new HashSet<uint> { def.RecordId };
        if (recordId != 0) affected.Add(recordId);
        foreach (uint counter in counters)
            if (catalog.CounterRecords.TryGetValue(counter, out var records)) affected.UnionWith(records);
        return [.. affected.Order()];
    }

    /// <summary>Clears every tracker counter and the active map run's kills, returning every catalog tracker record id.</summary>
    public static IReadOnlyList<uint> ResetAll(Player player)
    {
        var state = StateFor(player);
        bool changed;
        lock (state.Lock)
        {
            changed = state.Global.Count > 0 || state.Leagues.Count > 0;
            state.Global.Clear();
            state.Leagues.Clear();
            if (changed) state.Dirty = true;
        }
        if (changed) MaybePersist(player, state, force: true);
        ClearActiveRun(player);
        return [.. Definitions.All.Select(t => t.RecordId)];
    }

    static void ClearActiveRun(Player player)
    {
        var key = ActiveRunKey(player);
        if (key.IsEmpty || !Runs.TryGetValue(key, out var run)) return;
        lock (run.Lock)
        {
            run.ByCharacter.Clear();
            run.CountedMonsters.Clear();
            Volatile.Write(ref run.Version, run.Version + 1);
            Volatile.Write(ref run.LastTouchedMs, Environment.TickCount64);
        }
    }

    /// <summary>Resets the map-device kills when a new map is opened at the device and sends the cleared values to the
    /// opener (and any party members standing in the same hideout instance).</summary>
    public static async Task ResetMapForOpen(Player player)
    {
        ClearActiveRun(player);
        if (player.Closed || player.LeavingArea) return;
        var key = ActiveRunKey(player);
        long now = Environment.TickCount64;
        var entries = MapDeviceEntries(player);
        var packet = InstanceEntities.MapDeviceStatsReply(entries);
        void MarkSent(Player target)
        {
            var push = PlayerPushes.GetValue(target, static _ => new PlayerPushState());
            push.LastRun = key;
            push.LastVersion = !key.IsEmpty && Runs.TryGetValue(key, out var r) ? Volatile.Read(ref r.Version) : 0;
            push.LastPushMs = now;
        }
        MarkSent(player);
        await Send(player, packet, $"0x0091 map device tracker after opening map: {entries.Count} row(s)");
        if (player.Instance is { } instance
            && !key.IsEmpty
            && MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber) is { } shared
            && shared.Run == key.Run)
        {
            foreach (var peer in instance.Presence.PlayersExcept(player.Id))
            {
                if (peer is not { Closed: false, LeavingArea: false, Connection.PlayerSent: true }) continue;
                if (ActiveRunKey(peer) != key) continue;
                var peerEntries = MapDeviceEntries(peer);
                MarkSent(peer);
                await Send(peer, InstanceEntities.MapDeviceStatsReply(peerEntries),
                    $"0x0091 map device tracker after opening map: {peerEntries.Count} row(s)");
            }
        }
    }

    /// <summary>The S→C 0x91 map-device tracker entries: one row per killer in the active map run carrying the four
    /// rarity kill totals (split across rows when a total exceeds the wire's u16 column), or one zero row when there
    /// are no kills yet or no map is open on the device.</summary>
    public static IReadOnlyList<InstanceEntities.MapDeviceStatEntry> MapDeviceEntries(Player player)
    {
        string viewer = CharacterName(player);
        var key = ActiveRunKey(player);
        if (key.IsEmpty || !Runs.TryGetValue(key, out var run))
            return [new(viewer, 0, 0, 0, 0)];

        List<(string Name, ulong Normal, ulong Magic, ulong Rare, ulong Unique)> rows = [];
        lock (run.Lock)
        {
            foreach (var (name, counts) in run.ByCharacter)
            {
                if (counts[0] == 0 && counts[1] == 0 && counts[2] == 0 && counts[3] == 0) continue;
                rows.Add((name, counts[0], counts[1], counts[2], counts[3]));
            }
        }
        if (rows.Count == 0)
            return [new(viewer, 0, 0, 0, 0)];

        rows.Sort((a, b) =>
        {
            bool aViewer = string.Equals(a.Name, viewer, StringComparison.OrdinalIgnoreCase);
            bool bViewer = string.Equals(b.Name, viewer, StringComparison.OrdinalIgnoreCase);
            if (aViewer != bViewer) return aViewer ? -1 : 1;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });

        var entries = new List<InstanceEntities.MapDeviceStatEntry>(rows.Count);
        foreach (var (name, n0, m0, r0, u0) in rows)
        {
            ulong normal = n0, magic = m0, rare = r0, unique = u0;
            while (normal != 0 || magic != 0 || rare != 0 || unique != 0)
            {
                ushort n = (ushort)Math.Min(normal, ushort.MaxValue);
                ushort m = (ushort)Math.Min(magic, ushort.MaxValue);
                ushort r = (ushort)Math.Min(rare, ushort.MaxValue);
                ushort u = (ushort)Math.Min(unique, ushort.MaxValue);
                entries.Add(new(name, n, m, r, u));
                normal -= n; magic -= m; rare -= r; unique -= u;
            }
        }
        return entries;
    }
}
