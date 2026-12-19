using System.Text.Json;
using GameServer.Core.Saves;
using GameServer.Storage;

/// <summary>
/// The Gateway's player databases (data/characters.db, <c>Game_CHARACTERS_DB</c>, with data/auth.db; <see cref="SaveDatabase"/>): characters
/// (<see cref="CharacterSaves"/>) and account stashes (<see cref="AccountStash"/>), as rows of the save tables (<see cref="SaveRows"/>).
/// <para>Active sessions buffer character and stash changes in memory. Area changes, disconnects, periodic
/// checkpoints and graceful shutdown flush progress to SQLite. A change spanning several saves or parts of one
/// (a purchase or a stash move) runs in one <see cref="Atomically{T}"/> transaction.</para>
/// <para>Lock order: a connection's own locks (<c>conn.Monsters</c>, <c>conn.Npcs</c>) before the database's, and the
/// database's before an inventory's or a stash's. So the work inside a transaction never takes a connection's lock.</para>
/// </summary>
public static class Saves
{
    static SaveDatabase? _db;

    // The name columns use SQLite NOCASE, which folds only ASCII A-Z.
    sealed class SaveNameComparer : IEqualityComparer<string>
    {
        static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;

        public bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null || x.Length != y.Length) return false;
            for (int i = 0; i < x.Length; i++)
                if (Fold(x[i]) != Fold(y[i])) return false;
            return true;
        }

        // Non-ASCII variants may share a hash; Equals still distinguishes their database rows.
        public int GetHashCode(string name) => StringComparer.OrdinalIgnoreCase.GetHashCode(name);
    }

    static readonly SaveNameComparer SaveNames = new();

    // Active area sessions keep their character save and stash in memory (ref-counted per key, guarded by Db's lock)
    // and flush dirty entries atomically to SQLite when leaving the area, exiting, disconnecting, shutting down, or
    // committing a cross-entity transaction (trade, shared guild stash, cross-account transfer).
    sealed class StashTabKeyComparer : IEqualityComparer<(string Account, int Tab)>
    {
        public static readonly StashTabKeyComparer Instance = new();
        public bool Equals((string Account, int Tab) x, (string Account, int Tab) y) =>
            x.Tab == y.Tab && SaveNames.Equals(x.Account, y.Account);
        public int GetHashCode((string Account, int Tab) obj) =>
            HashCode.Combine(SaveNames.GetHashCode(obj.Account), obj.Tab);
    }

    static readonly Dictionary<string, int> _pinnedCharacters = new(SaveNames);
    static readonly Dictionary<string, string> _characterOwners = new(SaveNames);
    enum CharacterWrite { None, Experience, Inventories, Full }
    readonly record struct CachedCharacter(CharacterSaves.Save? Save, CharacterWrite Write = CharacterWrite.None, uint? UnsavedExperience = null);
    static readonly Dictionary<string, CachedCharacter> _characters = new(SaveNames);
    static readonly Dictionary<string, int> _pinnedStashes = new(SaveNames);
    static readonly Dictionary<string, string> _stashOwners = new(SaveNames);
    enum StashWrite { None, Gold, Full }
    readonly record struct CachedStash(AccountStash.Save? Header, StashWrite Write = StashWrite.None, AccountStash? Source = null);
    static readonly Dictionary<string, CachedStash> _stashes = new(SaveNames);
    static readonly Dictionary<(string Account, int Tab), (List<CharacterSaves.SavedPlacement>? Items, bool Dirty)> _stashTabs = new(StashTabKeyComparer.Instance);
    // Outermost SaveDatabase.Atomically write tracking (guarded by Db's reentrant lock); zero allocations on solo single-session writes.
    static string? _atomicPinnedCharacter;
    static List<string>? _atomicExtraCharacters;
    static string? _atomicPinnedStash;
    static List<string>? _atomicExtraStashes;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _dbInFrameCounts = new(StringComparer.Ordinal);
    static void NoteDbInFrame(string sql)
    {
        string key = sql.Length > 90 ? sql[..90] : sql;
        int n = _dbInFrameCounts.AddOrUpdate(key, 1, static (_, c) => c + 1);
        if (n is 1 or 10 or 100 or 1000)
        {
            string caller = "";
            if (n is 1 or 10)
            {
                var st = new System.Diagnostics.StackTrace(2, false);
                for (int i = 0; i < st.FrameCount; i++)
                {
                    var m = st.GetFrame(i)?.GetMethod();
                    var dt = m?.DeclaringType;
                    if (dt is null) continue;
                    string tn = dt.Name;
                    if (tn is "SaveDatabase" or "Saves" or "SaveRows" or "CharacterSaves" || tn.StartsWith("<>c", StringComparison.Ordinal)) continue;
                    caller = $" @ {tn}.{m!.Name}";
                    break;
                }
            }
            Console.WriteLine($"[db-in-frame] (x{n}){caller} {key}");
        }
    }

    public static bool IsOpen => _db is not null;

    public static SaveDatabase Db => _db ?? throw new InvalidOperationException("the save database is not open (Saves.Open)");

    public static string DefaultPath => SaveDatabase.DefaultPath;

    public static void Open(string path)
    {
        var old = _db;
        if (old is not null) { old.BeforeCommit = null; old.AfterAtomic = null; }
        _pinnedCharacters.Clear();
        _characterOwners.Clear();
        _characters.Clear();
        _pinnedStashes.Clear();
        _stashOwners.Clear();
        _stashes.Clear();
        _stashTabs.Clear();
        ResetAtomicScope();
        var next = new SaveDatabase(path)
        {
            BeforeCommit = FlushCrossEntityLocked,
            AfterAtomic = _ => ResetAtomicScope(),
            OnCommand = static sql =>
            {
                if (World.Current is not null && sql.Length > 0)
                    NoteDbInFrame(sql);
            },
        };
        _db = next;
        old?.Dispose();
    }

    static void ResetAtomicScope()
    {
        _atomicPinnedCharacter = null;
        _atomicExtraCharacters = null;
        _atomicPinnedStash = null;
        _atomicExtraStashes = null;
    }

    static void NoteAtomicPinnedCharacter(string character)
    {
        if (_atomicPinnedCharacter is null) { _atomicPinnedCharacter = character; return; }
        if (SaveNames.Equals(_atomicPinnedCharacter, character)) return;
        _atomicExtraCharacters ??= [];
        if (!_atomicExtraCharacters.Contains(character, SaveNames))
            _atomicExtraCharacters.Add(character);
    }

    static void NoteAtomicPinnedStash(string account)
    {
        if (_atomicPinnedStash is null) { _atomicPinnedStash = account; return; }
        if (SaveNames.Equals(_atomicPinnedStash, account)) return;
        _atomicExtraStashes ??= [];
        if (!_atomicExtraStashes.Contains(account, SaveNames))
            _atomicExtraStashes.Add(account);
    }

    static string OwnerOfCharacter(string character) =>
        _characterOwners.TryGetValue(character, out var owner) ? owner : character;

    static string OwnerOfStash(string account) =>
        _stashOwners.TryGetValue(account, out var owner) ? owner : account;

    static bool IsCrossEntityAtomic(bool hasTransactionWrites)
    {
        if (_atomicPinnedCharacter is null && _atomicPinnedStash is null) return false;
        if (hasTransactionWrites) return true;
        if (_atomicExtraCharacters is { Count: > 0 }) return true;
        if (_atomicPinnedCharacter is not null && _atomicPinnedStash is not null
            && !SaveNames.Equals(OwnerOfCharacter(_atomicPinnedCharacter), OwnerOfStash(_atomicPinnedStash)))
            return true;
        if (_atomicExtraStashes is { Count: > 0 })
        {
            string owner = _atomicPinnedCharacter is not null ? OwnerOfCharacter(_atomicPinnedCharacter) : OwnerOfStash(_atomicPinnedStash!);
            foreach (string extra in _atomicExtraStashes)
                if (!SaveNames.Equals(owner, OwnerOfStash(extra))) return true;
        }
        return false;
    }

    static void FlushCrossEntityLocked(SaveDatabase db, bool hasTransactionWrites)
    {
        if (!IsCrossEntityAtomic(hasTransactionWrites)) return;
        var owners = new HashSet<string>(SaveNames);
        if (_atomicPinnedCharacter is not null) owners.Add(OwnerOfCharacter(_atomicPinnedCharacter));
        if (_atomicExtraCharacters is not null)
            foreach (string extra in _atomicExtraCharacters) owners.Add(OwnerOfCharacter(extra));
        if (_atomicPinnedStash is not null) owners.Add(OwnerOfStash(_atomicPinnedStash));
        if (_atomicExtraStashes is not null)
            foreach (string extra in _atomicExtraStashes) owners.Add(OwnerOfStash(extra));
        foreach (string owner in owners) FlushOwnerLocked(db, owner);
    }

    // Earlier inventory and personal stash moves may still be buffered on either side of this checkpoint.
    static void FlushOwnerLocked(SaveDatabase db, string owner)
    {
        List<string>? characters = null;
        bool sawOwnerCharacter = false;
        foreach (var (character, account) in _characterOwners)
        {
            if (!SaveNames.Equals(account, owner)) continue;
            (characters ??= []).Add(character);
            if (SaveNames.Equals(character, owner)) sawOwnerCharacter = true;
        }
        if (characters is not null)
            foreach (string character in characters) FlushCharacterLocked(db, character);
        if (!sawOwnerCharacter && HasDirtyCharacter(owner))
            FlushCharacterLocked(db, owner);

        List<string>? stashes = null;
        bool sawOwnerStash = false;
        foreach (var (stash, account) in _stashOwners)
        {
            if (!SaveNames.Equals(account, owner)) continue;
            (stashes ??= []).Add(stash);
            if (SaveNames.Equals(stash, owner)) sawOwnerStash = true;
        }
        if (stashes is not null)
            foreach (string stash in stashes) FlushStashLocked(db, stash);
        if (!sawOwnerStash && (HasDirtyStashHeader(owner) || HasDirtyStashTab(owner)))
            FlushStashLocked(db, owner);
    }

    static void ReleaseOwner(SaveDatabase db, Dictionary<string, string> owners, string key)
    {
        if (owners.Remove(key, out string? owner) && db.InAtomic)
            db.OnRollback(() => owners[key] = owner);
    }

    static bool HasDirtyCharacter(string character) =>
        _characters.TryGetValue(character, out var entry) && entry.Write != CharacterWrite.None && entry.Save is not null;

    static bool HasDirtyStashHeader(string account) =>
        _stashes.TryGetValue(account, out var entry) && entry.Write != StashWrite.None && entry.Header is not null;

    static bool HasDirtyStashTab(string account)
    {
        foreach (var (tabKey, tab) in _stashTabs)
            if (tab.Dirty && tab.Items is not null && SaveNames.Equals(tabKey.Account, account))
                return true;
        return false;
    }

    static List<string>? CollectDirtyOwnersLocked()
    {
        HashSet<string>? owners = null;
        foreach (var (character, entry) in _characters)
            if (entry.Write != CharacterWrite.None && entry.Save is not null)
                (owners ??= new(SaveNames)).Add(OwnerOfCharacter(character));
        foreach (var (account, header) in _stashes)
            if (header.Write != StashWrite.None && header.Header is not null)
                (owners ??= new(SaveNames)).Add(OwnerOfStash(account));
        foreach (var (tabKey, tab) in _stashTabs)
            if (tab.Dirty && tab.Items is not null)
                (owners ??= new(SaveNames)).Add(OwnerOfStash(tabKey.Account));
        return owners is null ? null : [.. owners];
    }

    static bool HasDirtyOwnerLocked(string owner)
    {
        bool sawOwnerCharacter = false;
        foreach (var (character, account) in _characterOwners)
        {
            if (!SaveNames.Equals(account, owner)) continue;
            if (SaveNames.Equals(character, owner)) sawOwnerCharacter = true;
            if (HasDirtyCharacter(character)) return true;
        }
        if (!sawOwnerCharacter && HasDirtyCharacter(owner)) return true;

        bool sawOwnerStash = false;
        foreach (var (stash, account) in _stashOwners)
        {
            if (!SaveNames.Equals(account, owner)) continue;
            if (SaveNames.Equals(stash, owner)) sawOwnerStash = true;
            if (HasDirtyStashHeader(stash) || HasDirtyStashTab(stash)) return true;
        }
        if (!sawOwnerStash && (HasDirtyStashHeader(owner) || HasDirtyStashTab(owner))) return true;
        return false;
    }

    static IEnumerable<string> StashKeys(string character, string? account, string? league)
    {
        string baseKey = string.IsNullOrEmpty(account) ? character : account;
        string leagueKey = AccountStash.Key(baseKey, league);
        yield return baseKey;
        if (leagueKey != baseKey) yield return leagueKey;
        // Solo per-account guild stash fallback only; shared guild ("guild:g:*") and public trade ("trade:*") stashes
        // stay unpinned so cross-account listings/transfers commit atomically with the player's pinned inventory.
        yield return "guild:" + leagueKey;
    }

    /// <summary>Keeps <paramref name="character"/> and its account stash in memory while in an area so gameplay makes no
    /// runtime SQLite reads or writes. Paired with <see cref="UnpinAndFlushSession"/> on exit/disconnect.</summary>
    public static void PinSession(string character, string? account, string? league)
    {
        if (string.IsNullOrEmpty(character) || _db is null) return;
        string baseKey = string.IsNullOrEmpty(account) ? character : account;
        var db = Db;
        db.Read(() =>
        {
            // Eagerly warm the character's in-memory save at session/area entry so runtime World.Step frames
            // make zero SQLite reads for CharacterSaves.Load/Look/Experience/ModuleData.
            if (FailWrite is null && !_characters.ContainsKey(character))
            {
                _characterReads++;
                _characters[character] = new(SaveRows.LoadCharacter(db, character));
            }
            // Warm the personal stash header alongside the character. Tabs remain lazy.
            string personal = AccountStash.Key(baseKey, league);
            if (FailWrite is null && !_stashes.ContainsKey(personal))
                _stashes[personal] = new(SaveRows.LoadStash(db, personal));
            _pinnedCharacters[character] = _pinnedCharacters.GetValueOrDefault(character) + 1;
            _characterOwners[character] = baseKey;
            foreach (string key in StashKeys(character, account, league))
            {
                _pinnedStashes[key] = _pinnedStashes.GetValueOrDefault(key) + 1;
                _stashOwners[key] = baseKey;
            }
            return 0;
        });
    }

    /// <summary>Flushes dirty in-memory saves for <paramref name="character"/> and its account stash to SQLite in one
    /// atomic transaction (called when leaving an area, exiting to character select / log in, or disconnecting).</summary>
    public static void FlushSession(string character, string? account, string? league)
    {
        if (string.IsNullOrEmpty(character) || _db is null) return;
        var db = Db;
        db.Atomically(() => FlushOwnerLocked(db, string.IsNullOrEmpty(account) ? OwnerOfCharacter(character) : account));
    }

    /// <summary>Flushes dirty saves for the session and releases its in-memory pin when no other connection holds it.</summary>
    public static void UnpinAndFlushSession(string character, string? account, string? league)
    {
        if (string.IsNullOrEmpty(character) || _db is null) return;
        Db.Read(() =>
        {
            bool flushed = false;
            try
            {
                FlushSession(character, account, league);
                flushed = true;
            }
            finally
            {
                if (_pinnedCharacters.TryGetValue(character, out int c))
                {
                    if (c <= 1)
                    {
                        _pinnedCharacters.Remove(character);
                        if (flushed) ReleaseOwner(Db, _characterOwners, character);
                        if (_characters.TryGetValue(character, out var entry) && entry.Write == CharacterWrite.None) _characters.Remove(character);
                    }
                    else _pinnedCharacters[character] = c - 1;
                }
                foreach (string key in StashKeys(character, account, league))
                {
                    if (!_pinnedStashes.TryGetValue(key, out int s)) continue;
                    if (s <= 1)
                    {
                        _pinnedStashes.Remove(key);
                        if (flushed) ReleaseOwner(Db, _stashOwners, key);
                        if (_stashes.TryGetValue(key, out var st) && st.Write == StashWrite.None) _stashes.Remove(key);
                        foreach (var tabKey in _stashTabs.Keys.Where(k => SaveNames.Equals(k.Account, key)).ToList())
                            if (!_stashTabs[tabKey].Dirty) _stashTabs.Remove(tabKey);
                    }
                    else _pinnedStashes[key] = s - 1;
                }
            }
            return 0;
        });
    }

    /// <summary>Flushes every dirty in-memory character and stash save to SQLite (Gateway shutdown).</summary>
    public static void FlushAll()
    {
        if (_db is null) return;
        var db = Db;
        db.Atomically(() =>
        {
            foreach (string character in _characterOwners.Keys.ToList()) FlushCharacterLocked(db, character);
            foreach (string key in _stashOwners.Keys.ToList()) FlushStashLocked(db, key);
        });
    }

    /// <summary>Flushes dirty in-memory character and stash saves to SQLite, one owner per atomic transaction,
    /// keeping pinned sessions cached in memory. Clean sessions perform no SQLite writes. Returns the number of
    /// owners checkpointed.</summary>
    public static int FlushDirty()
    {
        var db = _db;
        if (db is null) return 0;
        List<string>? dirtyOwners = db.Read(CollectDirtyOwnersLocked);
        if (dirtyOwners is null) return 0;
        int flushed = 0;
        foreach (string owner in dirtyOwners)
        {
            if (!ReferenceEquals(_db, db)) break;
            try
            {
                db.Atomically(() =>
                {
                    if (!ReferenceEquals(_db, db) || !HasDirtyOwnerLocked(owner)) return;
                    FlushOwnerLocked(db, owner);
                    flushed++;
                });
            }
            catch (Exception e)
            {
                Console.WriteLine($"[saves] periodic checkpoint of {owner} failed (kept in memory): {GameServer.Core.Diagnostics.ServerLog.Describe(e)}");
            }
        }
        return flushed;
    }

    static void FlushCharacterLocked(SaveDatabase db, string character)
    {
        bool pinned = _pinnedCharacters.ContainsKey(character);
        if (!pinned) ReleaseOwner(db, _characterOwners, character);
        if (!_characters.TryGetValue(character, out var entry) || entry.Write == CharacterWrite.None || entry.Save is null) return;
        bool updated = entry.Write switch
        {
            CharacterWrite.Inventories when entry.Save.Inventories is { } inventories =>
                SaveRows.WriteCharacterInventories(db, character, inventories, entry.Save.StartWeapon, entry.UnsavedExperience),
            CharacterWrite.Experience when entry.UnsavedExperience is { } xp => SaveRows.WriteCharacterExperience(db, character, xp),
            _ => false,
        };
        // A full change or a missing save row needs the complete cached character.
        if (!updated) SaveRows.WriteCharacter(db, character, entry.Save);
        db.OnRollback(() => _characters[character] = entry);
        if (pinned) _characters[character] = new(entry.Save);
        else _characters.Remove(character);
    }

    static void FlushStashLocked(SaveDatabase db, string account)
    {
        bool pinned = _pinnedStashes.ContainsKey(account);
        if (!pinned) ReleaseOwner(db, _stashOwners, account);
        if (_stashes.TryGetValue(account, out var header) && header.Write != StashWrite.None && header.Header is not null)
        {
            if (header.Write != StashWrite.Gold || !SaveRows.WriteStashGold(db, account, header.Header.Gold))
                SaveRows.WriteStash(db, account, header.Header);
            db.OnRollback(() => _stashes[account] = header);
            if (pinned) _stashes[account] = header with { Write = StashWrite.None };
            else _stashes.Remove(account);
        }
        List<(string Account, int Tab)>? dirtyTabs = null;
        foreach (var (tabKey, cached) in _stashTabs)
            if (cached.Dirty && SaveNames.Equals(tabKey.Account, account)) (dirtyTabs ??= []).Add(tabKey);
        if (dirtyTabs is null) return;
        dirtyTabs.Sort(static (x, y) => x.Tab.CompareTo(y.Tab));
        foreach (var tabKey in dirtyTabs)
        {
            var tab = _stashTabs[tabKey];
            if (!tab.Dirty || tab.Items is null) continue;
            SaveRows.WriteStashTab(db, tabKey.Account, tabKey.Tab, tab.Items);
            db.OnRollback(() => _stashTabs[tabKey] = tab);
            if (pinned) _stashTabs[tabKey] = (tab.Items, false);
            else _stashTabs.Remove(tabKey);
        }
    }

    /// <summary>Returns the pinned in-memory character save without touching SQLite when present.</summary>
    public static bool TryGetCachedCharacter(string character, out CharacterSaves.Save? save)
    {
        if (FailWrite is not null || _db is null) { save = null; return false; }
        var (found, cached) = Db.Read(() =>
            _characters.TryGetValue(character, out var entry) ? (true, entry.Save) : (false, (CharacterSaves.Save?)null));
        save = cached;
        return found;
    }

    public static T Atomically<T>(Func<T> work) => Db.Atomically(work);

    public static void Atomically(Action work) => Db.Atomically(work);

    /// <summary>Tests: a write whose key this says yes to fails, as a full disk would.</summary>
    public static Func<string, bool>? FailWrite;

    /// <summary>A save as JSON (the record the tables hold), or null when there is none: tests compare saves with it.</summary>
    public static string? Get(SaveDatabase.Table table, string key) => table == SaveDatabase.Table.Characters
        ? LoadCharacter(key) is { } save ? JsonSerializer.Serialize(save, CharacterSaves.Opts) : null
        : LoadStash(key) is { } stash ? JsonSerializer.Serialize(stash, CharacterSaves.Opts) : null;

    /// <summary>Writes a save given as JSON (tests).</summary>
    public static void Put(SaveDatabase.Table table, string key, string json)
    {
        if (table == SaveDatabase.Table.Characters) PutCharacter(key, JsonSerializer.Deserialize<CharacterSaves.Save>(json, CharacterSaves.Opts)!);
        else PutStash(key, JsonSerializer.Deserialize<AccountStash.Save>(json, CharacterSaves.Opts)!);
    }

    /// <summary>A character's save, or null when it has none. A save that can't be read throws
    /// <see cref="UnreadableSaveException"/> and is left as it is: starting over would write over it.</summary>
    public static CharacterSaves.Save? LoadCharacter(string character) => Readable(SaveDatabase.Table.Characters, character, () =>
    {
        var db = Db;
        return db.Read(() =>
        {
            if (FailWrite is null && (_pinnedCharacters.ContainsKey(character) || HasDirtyCharacter(character)))
            {
                if (_characters.TryGetValue(character, out var cached)) return cached.Save;
                _characterReads++;
                var loaded = SaveRows.LoadCharacter(db, character);
                _characters[character] = new(loaded);
                return loaded;
            }
            _characterReads++;
            return SaveRows.LoadCharacter(db, character);
        });
    });

    /// <summary>Whether the character has a save and its saved experience, without reading the rest of the save (not
    /// counted in <see cref="CharacterReads"/>).</summary>
    public static (bool Saved, uint? Experience) CharacterExperience(string character)
    {
        try
        {
            var db = Db;
            return db.Read(() =>
            {
                if (FailWrite is null && _characters.TryGetValue(character, out var cached))
                    return (cached.Save is not null, cached.Save?.Experience);
                return SaveRows.CharacterExperience(db, character);
            });
        }
        catch (Exception e) when (e is InvalidDataException or InvalidCastException or OverflowException)
        {
            throw Unreadable(SaveDatabase.Table.Characters, character, e);
        }
    }

    /// <summary>How many times a character's save was read from its tables since the Gateway started (counted under the
    /// database's lock). A whole save is costly to read (its items and their mods), so what runs many times a second must
    /// not add to this: the lag probe prints its rate (ConnectionPerformance.RuntimeSummary), and CharacterSaves.Look
    /// keeps the parts a fight asks for.</summary>
    public static long CharacterReads => Interlocked.Read(ref _characterReads);
    static long _characterReads;

    public static void PutCharacter(string character, CharacterSaves.Save save)
    {
        if (FailWrite?.Invoke(character) == true) throw new IOException($"save of {character} failed (test)");
        var db = Db;
        db.Read(() =>
        {
            if (FailWrite is not null || !_pinnedCharacters.ContainsKey(character))
            {
                db.Atomically(() =>
                {
                    PrepareCharacterWrite(db, character);
                    SaveRows.WriteCharacter(db, character, save);
                });
                return 0;
            }
            bool had = _characters.TryGetValue(character, out var prev);
            if (db.InAtomic)
            {
                db.OnRollback(() => { if (had) _characters[character] = prev; else _characters.Remove(character); });
                NoteAtomicPinnedCharacter(character);
            }
            _characters[character] = new(save, CharacterWrite.Full);
            return 0;
        });
    }

    // A failed unpin leaves the owner's other half of a buffered move available for the next write.
    static void PrepareCharacterWrite(SaveDatabase db, string character)
    {
        if (_characterOwners.TryGetValue(character, out string? owner))
            FlushOwnerLocked(db, owner);
        if (_characters.Remove(character, out var previous))
        {
            db.OnRollback(() => _characters[character] = previous);
        }
    }

    public static bool PutCharacterInventories(string character, Dictionary<byte, List<CharacterSaves.SavedPlacement>> inventories,
        CharacterSaves.SavedItem? startWeapon, uint? unsavedExperience)
    {
        if (FailWrite?.Invoke(character) == true) throw new IOException($"save of {character} failed (test)");
        var db = Db;
        return db.Read(() =>
        {
            if (FailWrite is not null || !_pinnedCharacters.ContainsKey(character))
            {
                return db.Atomically(() =>
                {
                    PrepareCharacterWrite(db, character);
                    return SaveRows.WriteCharacterInventories(db, character, inventories, startWeapon, unsavedExperience);
                });
            }
            bool had = _characters.TryGetValue(character, out var prev);
            var current = had ? prev.Save : LoadPinnedCharacterLocked(db, character);
            if (current is null)
            {
                if (!had) _characters[character] = default;
                return false;
            }
            if (db.InAtomic)
            {
                db.OnRollback(() => { if (had) _characters[character] = prev; else _characters.Remove(character); });
                NoteAtomicPinnedCharacter(character);
            }
            var write = prev.Write == CharacterWrite.Full ? CharacterWrite.Full : CharacterWrite.Inventories;
            _characters[character] = new(current with
            {
                Inventories = inventories,
                StartWeapon = startWeapon,
                Experience = unsavedExperience ?? current.Experience,
            }, write, unsavedExperience ?? prev.UnsavedExperience);
            return true;
        });
    }

    public static bool PutCharacterExperience(string character, uint experience) => Db.Atomically(() =>
    {
        var db = Db;
        if (FailWrite is null && _pinnedCharacters.ContainsKey(character))
        {
            bool had = _characters.TryGetValue(character, out var prev);
            var current = had ? prev.Save : LoadPinnedCharacterLocked(db, character);
            if (current is null)
            {
                if (!had) _characters[character] = default;
                return false;
            }
            db.OnRollback(() => { if (had) _characters[character] = prev; else _characters.Remove(character); });
            var write = prev.Write == CharacterWrite.None ? CharacterWrite.Experience : prev.Write;
            _characters[character] = new(current with { Experience = experience }, write, experience);
            NoteAtomicPinnedCharacter(character);
            return true;
        }
        PrepareCharacterWrite(db, character);
        if (!SaveRows.CharacterExperience(db, character).Saved) return false;
        if (FailWrite?.Invoke(character) == true) throw new IOException($"save of {character} failed (test)");
        return SaveRows.WriteCharacterExperience(db, character, experience);
    });

    static CharacterSaves.Save? LoadPinnedCharacterLocked(SaveDatabase db, string character)
    {
        _characterReads++;
        return SaveRows.LoadCharacter(db, character);
    }

    /// <summary>A stash's header (its tabs without their items), or null when it has none.</summary>
    public static AccountStash.Save? LoadStash(string account) => Readable(SaveDatabase.Table.Stashes, account, () =>
    {
        var db = Db;
        return db.Read(() =>
        {
            if (FailWrite is null && (_pinnedStashes.ContainsKey(account) || HasDirtyStashHeader(account)))
            {
                if (_stashes.TryGetValue(account, out var cached)) return cached.Header;
                var loaded = SaveRows.LoadStash(db, account);
                _stashes[account] = new(loaded);
                return loaded;
            }
            return SaveRows.LoadStash(db, account);
        });
    });

    public static void PutStash(string account, AccountStash.Save header) => PutStash(account, header, null);

    internal static void PutStash(string account, AccountStash.Save header, AccountStash? source)
    {
        if (FailWrite?.Invoke(account) == true) throw new IOException($"save of {account}'s stash failed (test)");
        var db = Db;
        db.Read(() =>
        {
            if (FailWrite is not null || !_pinnedStashes.ContainsKey(account))
            {
                db.Atomically(() =>
                {
                    if (_stashOwners.TryGetValue(account, out string? owner)) FlushOwnerLocked(db, owner);
                    if (_stashes.Remove(account, out var previous))
                        db.OnRollback(() => _stashes[account] = previous);
                    SaveRows.WriteStash(db, account, header);
                });
                return 0;
            }
            bool had = _stashes.TryGetValue(account, out var prev);
            if (db.InAtomic)
            {
                db.OnRollback(() => { if (had) _stashes[account] = prev; else _stashes.Remove(account); });
                NoteAtomicPinnedStash(account);
            }
            _stashes[account] = new(header, StashWrite.Full, source);
            return 0;
        });
    }

    // AccountStash holds the transaction and its own lock. The first write from a new or reloaded
    // stash supplies its complete header, including any repairs it made while loading an older save.
    internal static bool TryPutPinnedStashGold(string account, AccountStash source, uint gold, uint nextItemId)
    {
        if (FailWrite is not null || !_pinnedStashes.ContainsKey(account) ||
            !_stashes.TryGetValue(account, out var prev) || prev.Source != source ||
            prev.Header is null || prev.Header.NextItemId != nextItemId) return false;
        var db = Db;
        db.OnRollback(() => _stashes[account] = prev);
        var write = prev.Write == StashWrite.Full ? StashWrite.Full : StashWrite.Gold;
        _stashes[account] = new(prev.Header with { Gold = gold }, write, source);
        NoteAtomicPinnedStash(account);
        return true;
    }

    /// <summary>One stash tab's items, or null when the stash has none saved.</summary>
    public static List<CharacterSaves.SavedPlacement>? LoadStashTab(string account, int tab) =>
        Readable(SaveDatabase.Table.Stashes, $"{account} tab {tab}", () =>
        {
            var db = Db;
            return db.Read(() =>
            {
                var key = (account, tab);
                if (FailWrite is null && (_pinnedStashes.ContainsKey(account) || (_stashTabs.TryGetValue(key, out var dirty) && dirty.Dirty)))
                {
                    if (_stashTabs.TryGetValue(key, out var cached)) return cached.Items;
                    var loaded = SaveRows.LoadStashTab(db, account, tab);
                    _stashTabs[key] = (loaded, false);
                    return loaded;
                }
                return SaveRows.LoadStashTab(db, account, tab);
            });
        });

    /// <summary>All stash tabs' items in one bulk read (null when the stash has no row).</summary>
    public static Dictionary<int, List<CharacterSaves.SavedPlacement>>? LoadAllStashTabs(string account, int tabCount) =>
        Readable(SaveDatabase.Table.Stashes, $"{account} tabs", () =>
        {
            var db = Db;
            return db.Read(() =>
            {
                var bulk = SaveRows.LoadAllStashTabs(db, account);
                if (bulk is null) return null;
                bool pinned = FailWrite is null && _pinnedStashes.ContainsKey(account);
                var result = new Dictionary<int, List<CharacterSaves.SavedPlacement>>(tabCount);
                for (int i = 0; i < tabCount; i++)
                {
                    var key = (account, i);
                    if (_stashTabs.TryGetValue(key, out var cached) && (pinned || cached.Dirty))
                    {
                        if (cached.Items is not null) result[i] = cached.Items;
                        continue;
                    }
                    var list = bulk.TryGetValue(i, out var found) ? found : [];
                    if (pinned) _stashTabs[key] = (list, false);
                    if (list.Count > 0) result[i] = list;
                }
                return result;
            });
        });

    public static void PutStashTab(string account, int tab, List<CharacterSaves.SavedPlacement> items)
    {
        if (FailWrite?.Invoke(account) == true) throw new IOException($"save of {account}'s stash tab {tab} failed (test)");
        var db = Db;
        db.Read(() =>
        {
            var key = (account, tab);
            if (FailWrite is not null || !_pinnedStashes.ContainsKey(account))
            {
                db.Atomically(() =>
                {
                    if (_stashOwners.TryGetValue(account, out string? owner)) FlushOwnerLocked(db, owner);
                    if (_stashTabs.Remove(key, out var previous))
                        db.OnRollback(() => _stashTabs[key] = previous);
                    SaveRows.WriteStashTab(db, account, tab, items);
                });
                return 0;
            }
            bool had = _stashTabs.TryGetValue(key, out var prev);
            if (db.InAtomic)
            {
                db.OnRollback(() => { if (had) _stashTabs[key] = prev; else _stashTabs.Remove(key); });
                NoteAtomicPinnedStash(account);
            }
            _stashTabs[key] = (items, true);
            return 0;
        });
    }

    static T? Readable<T>(SaveDatabase.Table table, string key, Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidCastException or FormatException or OverflowException)
        {
            throw Unreadable(table, key, e);
        }
    }

    static UnreadableSaveException Unreadable(SaveDatabase.Table table, string key, Exception? e)
    {
        string message = $"the save of {key} ({table} in {Db.Path}) can't be read{(e is null ? "" : $" ({e.Message})")}; it is left as it is: " +
                         "fix it. Don't delete it: that starts it over";
        Console.WriteLine($"[saves] {message}");
        return new UnreadableSaveException(Db.Path, message, e);
    }

    /// <summary>
    /// Saves from before the database (data/saves/*.json, data/stashes/*.json) go into its JSON tables once (the move into
    /// the save tables, <see cref="SaveRows.Migrate"/>, takes them from there), in one transaction, and
    /// the files are renamed to *.json.imported (kept, never read again). A file that can't be read stops the import, and
    /// the Gateway: the character would otherwise start over. Returns how many were imported.
    /// </summary>
    public static int ImportJson(SaveDatabase db, string folder, JsonSerializerOptions options)
    {
        const string Done = "json_imported";
        if (db.GetMeta(Done) is not null) return 0;
        var files = Files(Path.Combine(folder, "saves"), SaveDatabase.Table.Characters)
            .Concat(Files(Path.Combine(folder, "stashes"), SaveDatabase.Table.Stashes)).ToList();
        int imported = db.Atomically(() =>
        {
            int count = 0;
            foreach (var (path, table, key) in files)
            {
                // Read as the save it is, so a broken file stops here (UnreadableSaveException) instead of being imported.
                _ = table == SaveDatabase.Table.Characters
                    ? SaveFiles.Load<CharacterSaves.Save>(path, options) as object
                    : SaveFiles.Load<AccountStash.Save>(path, options);
                if (SaveFiles.Read(path) is not { } json || db.Get(table, key) is not null) continue;
                db.Put(table, key, json);
                count++;
            }
            db.SetMeta(Done, DateTime.UtcNow.ToString("O"));
            return count;
        });
        foreach (var (path, _, _) in files)
            try { File.Move(path, path + ".imported"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"[saves] {path} imported but not renamed: {e.Message}"); }
        if (files.Count > 0) Console.WriteLine($"[saves] {imported} JSON save(s) imported into {db.Path}; the files are kept as *.json.imported");
        return imported;
    }

    static IEnumerable<(string Path, SaveDatabase.Table Table, string Key)> Files(string folder, SaveDatabase.Table table) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json").Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Order()
                .Select(f => (f, table, Path.GetFileNameWithoutExtension(f)))
            : [];
}
