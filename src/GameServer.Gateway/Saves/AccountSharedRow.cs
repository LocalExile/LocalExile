using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Persists a shared account+league inventory row (such as <see cref="PlayerInventories.BrequelStorage"/> or
/// <see cref="PlayerInventories.AtlasUpgrades"/>) inside <see cref="AccountStash.ModuleData"/> using
/// <see cref="CharacterSaves"/>'s lossless item codec and a disjoint shared item-id range.
/// </summary>
public sealed class AccountSharedRow
{
    readonly string _storageKey;
    readonly uint _firstItemId;

    sealed record SavedBlob(uint NextId, List<CharacterSaves.SavedPlacement> Items);

    sealed class CachedSnapshot
    {
        public long Version;
        public string? Raw;
        public IReadOnlyList<InventoryItem> Items = [];
    }

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly ConditionalWeakTable<AccountStash, CachedSnapshot> _cache = new();

    public AccountSharedRow(string storageKey, uint firstItemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);
        _storageKey = storageKey;
        _firstItemId = firstItemId;
    }

    /// <summary>Returns the current shared items in <paramref name="stash"/> (cached by raw JSON reference).</summary>
    public IReadOnlyList<InventoryItem> Items(AccountStash stash, ItemCatalog catalog)
    {
        var entry = _cache.GetOrCreateValue(stash);
        long seenVersion;
        lock (entry)
        {
            seenVersion = entry.Version;
        }
        string? raw = stash.ModuleData(_storageKey);
        if (string.IsNullOrWhiteSpace(raw)) return [];
        lock (entry)
        {
            if (entry.Version != seenVersion) return entry.Items;
            if (ReferenceEquals(entry.Raw, raw)) return entry.Items;
        }
        var (_, list) = Deserialize(raw, catalog);
        var snapshot = list.ToArray();
        lock (entry)
        {
            if (entry.Version != seenVersion) return entry.Items;
            entry.Raw = raw;
            entry.Items = snapshot;
            return snapshot;
        }
    }

    /// <summary>Atomically reads, mutates, and persists the shared row inside <paramref name="stash"/>.</summary>
    public T Mutate<T>(
        AccountStash stash,
        ItemCatalog catalog,
        Func<List<InventoryItem>, Func<uint>, (bool Changed, T Result)> mutate)
    {
        T result = default!;
        Saves.Atomically(() =>
        {
            stash.ChangeModuleData(_storageKey, currentRaw =>
            {
                var (nextId, list) = Deserialize(currentRaw, catalog);
                uint AllocateId()
                {
                    while (true)
                    {
                        uint id = nextId++;
                        bool used = false;
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (list[i].Id == id) { used = true; break; }
                        }
                        if (!used) return id;
                    }
                }
                var (changed, res) = mutate(list, AllocateId);
                result = res;
                if (!changed) return null;
                string nextRaw = Serialize(nextId, list, catalog.Mods);
                var entry = _cache.GetOrCreateValue(stash);
                lock (entry)
                {
                    entry.Version++;
                    entry.Raw = nextRaw;
                    entry.Items = list.ToArray();
                }
                return nextRaw;
            });
        });
        return result;
    }

    /// <summary>
    /// Idempotently migrates legacy per-character items in <paramref name="row"/> from <paramref name="legacy"/>
    /// into <paramref name="stash"/>. Items for which <paramref name="placeCell"/> returns <see langword="null"/>
    /// remain safely in <paramref name="legacy"/>.
    /// </summary>
    public bool MigrateLegacy(
        PlayerInventories legacy,
        byte row,
        AccountStash stash,
        ItemCatalog catalog,
        Func<IReadOnlyList<InventoryItem>, InventoryItem, (byte X, byte Y)?> placeCell)
    {
        if (legacy.Items(row).Count == 0) return false;
        return Mutate(stash, catalog, (shared, nextId) =>
        {
            var pending = legacy.Items(row).OrderBy(i => i.Y).ThenBy(i => i.X).ToList();
            if (pending.Count == 0) return (false, false);
            bool changed = false;
            foreach (var old in pending)
            {
                if (placeCell(shared, old) is not { } dest) continue;
                if (legacy.Remove(row, old.Id) is not { } taken) continue;
                shared.Add(new InventoryItem(nextId(), dest.X, dest.Y, taken.Item));
                changed = true;
            }
            return (changed, changed);
        });
    }

    (uint NextId, List<InventoryItem> Items) Deserialize(string? raw, ItemCatalog catalog)
    {
        uint nextId = _firstItemId;
        var list = new List<InventoryItem>();
        if (string.IsNullOrWhiteSpace(raw)) return (nextId, list);
        var blob = JsonSerializer.Deserialize<SavedBlob>(raw, JsonOpts);
        if (blob?.Items is null) return (nextId, list);
        if (blob.NextId >= _firstItemId) nextId = blob.NextId;
        foreach (var p in blob.Items)
        {
            var item = CharacterSaves.FromSaved(p.Item, catalog);
            list.Add(new InventoryItem(p.Id, p.X, p.Y, item));
            if (p.Id >= nextId) nextId = p.Id + 1;
        }
        return (nextId, list);
    }

    static string Serialize(uint nextId, List<InventoryItem> items, ModCatalog? mods)
    {
        var saved = new List<CharacterSaves.SavedPlacement>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            saved.Add(new CharacterSaves.SavedPlacement(it.Id, it.X, it.Y, CharacterSaves.ToSaved(it.Item, mods)));
        }
        return JsonSerializer.Serialize(new SavedBlob(nextId, saved), JsonOpts);
    }
}
