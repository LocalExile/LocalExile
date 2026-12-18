using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

/// <summary>The account/league's captured beasts, independent of the connection and the map that supplied them.</summary>
public static class BestiaryCaptures
{
    public const string StorageKey = "Bestiary/CapturedBeasts";
    public const int Capacity = 1000;
    const string SpeciesKey = "Bestiary/CapturedSpecies";

    public sealed record Beast(ulong Id, string Capture, int CapturableRow, ushort Variety, byte Level,
        bool Red, MonsterRarity Rarity, IReadOnlyList<ItemMod> Mods, IReadOnlyList<uint> NameWords);
    public sealed record Reservation(Guid RitualId, IReadOnlyList<Beast> Beasts);
    sealed record Store(ulong NextId, List<Beast> Beasts, List<Reservation>? Reservations = null);

    static Store Read(string? text) => string.IsNullOrWhiteSpace(text) ? new(1, []) : JsonSerializer.Deserialize<Store>(text) ?? new(1, []);

    static int ReservedCount(Store store) =>
        store.Reservations is { Count: > 0 } reservations ? reservations.Sum(r => r.Beasts.Count) : 0;

    static void TrimToCapacity(Store store, List<Beast> removed)
    {
        int total = store.Beasts.Count + ReservedCount(store);
        if (total <= Capacity) return;
        int drop = Math.Min(total - Capacity, store.Beasts.Count);
        if (drop <= 0) return;
        removed.AddRange(store.Beasts.GetRange(0, drop));
        store.Beasts.RemoveRange(0, drop);
    }

    public static IReadOnlyList<Beast> Load(ISavedData account) => Read(account.Get(StorageKey)).Beasts;

    static AccountStash SpeciesStore(Player player) =>
        AccountStash.For(player.Character.Account ?? CharacterName(player), Program.Items);

    static HashSet<int> ReadSpecies(string? raw) =>
        raw is null ? [] : JsonSerializer.Deserialize<HashSet<int>>(raw) ?? [];

    internal static IReadOnlyCollection<int> Species(Player player) =>
        ReadSpecies(SpeciesStore(player).ModuleData(SpeciesKey));

    internal static bool RememberSpecies(Player player, IEnumerable<Beast> beasts)
    {
        var rows = beasts.Where(b => b.CapturableRow is >= 0 and < InstanceBestiary.MaxCapturableRows)
            .Select(b => b.CapturableRow).ToArray();
        if (rows.Length == 0) return false;
        return SpeciesStore(player).ChangeModuleData(SpeciesKey, raw =>
        {
            var history = ReadSpecies(raw);
            int before = history.Count;
            history.UnionWith(rows);
            return history.Count == before ? null : JsonSerializer.Serialize(history.Order());
        });
    }

    /// <summary>The beast's id in the client's list (u16, 0xffff meaning none there): stable for as long as the beast is kept.</summary>
    public static ushort WireId(ulong id) => (ushort)(1 + (id - 1) % 0xfffe);

    // A long-kept beast can still own a wire ID when the counter wraps. Selection, release
    // and removal packets contain only that ID, so two visible beasts must never share one.
    static ulong TakeId(Store store, ref ulong next)
    {
        if (next == 0) next = 1;
        if (next > 0xfffe)
        {
            var occupied = store.Beasts.Select(b => WireId(b.Id)).ToHashSet();
            while (occupied.Contains(WireId(next))) next = checked(next + 1);
        }
        return next++;
    }

    /// <summary>Puts a beast back (from an Imprinted Bestiary Orb) under a new id; the oldest goes when the store is full.</summary>
    public static IReadOnlyList<Beast> Restore(ISavedData account, Beast beast) => Restore(account, beast, out _);

    /// <summary>Puts a beast back (from an Imprinted Bestiary Orb) under a new id, reporting any oldest beasts evicted at capacity.</summary>
    public static IReadOnlyList<Beast> Restore(ISavedData account, Beast beast, out IReadOnlyList<Beast> evicted)
    {
        Beast? added = null;
        List<Beast> removed = [];
        account.Change(StorageKey, text =>
        {
            var store = Read(text);
            ulong next = store.NextId;
            added = beast with { Id = TakeId(store, ref next), Capture = $"{beast.Capture}/restored/{next}" };
            store.Beasts.Add(added);
            TrimToCapacity(store, removed);
            return JsonSerializer.Serialize(store with { NextId = next });
        });
        evicted = removed;
        return added is null ? [] : [added];
    }

    /// <summary>Removes these beasts together: false, removing none, when any of them is no longer stored.</summary>
    public static bool Consume(ISavedData account, IReadOnlyCollection<ulong> ids, IReadOnlySet<ulong>? spared = null) => account.Change(StorageKey, text =>
    {
        var store = Read(text);
        if (!ids.All(id => store.Beasts.Any(b => b.Id == id))) return null;
        store.Beasts.RemoveAll(b => ids.Contains(b.Id) && spared?.Contains(b.Id) != true);
        return JsonSerializer.Serialize(store);
    });

    /// <summary>Atomically debits the non-spared beasts and records a durable per-account/league reservation keyed by
    /// <paramref name="ritualId"/> so failed spawns, disconnects, or reloads can refund only the paying owner. Even when
    /// every beast is spared, an empty reservation is recorded so final settlement still verifies the ritual was not
    /// already settled or aborted.</summary>
    public static bool ReserveConsume(ISavedData account, Guid ritualId, IReadOnlyCollection<ulong> ids,
        IReadOnlySet<ulong>? spared = null) => account.Change(StorageKey, text =>
    {
        var store = Read(text);
        if (ids.Count == 0 || ids.Distinct().Count() != ids.Count
            || store.Reservations?.Any(r => r.RitualId == ritualId) == true
            || !ids.All(id => store.Beasts.Any(b => b.Id == id))) return null;
        var spent = store.Beasts.Where(b => ids.Contains(b.Id) && spared?.Contains(b.Id) != true).ToList();
        store.Beasts.RemoveAll(b => ids.Contains(b.Id) && spared?.Contains(b.Id) != true);
        var reservations = store.Reservations is { Count: > 0 } existing ? new List<Reservation>(existing) : [];
        reservations.Add(new(ritualId, spent));
        return JsonSerializer.Serialize(store with { Reservations = reservations });
    });

    /// <summary>Clears a committed ritual reservation without refunding its beasts; returns false when the reservation
    /// was already settled or refunded.</summary>
    public static bool ClearReservation(ISavedData account, Guid ritualId) => account.Change(StorageKey, text =>
    {
        var store = Read(text);
        if (store.Reservations is not { Count: > 0 } existing) return null;
        var remaining = existing.Where(r => r.RitualId != ritualId).ToList();
        if (remaining.Count == existing.Count) return null;
        return JsonSerializer.Serialize(store with { Reservations = remaining.Count > 0 ? remaining : null });
    });

    /// <summary>Returns whether a pending reservation for <paramref name="ritualId"/> is still present.</summary>
    public static bool HasReservation(ISavedData account, Guid ritualId) =>
        Read(account.Get(StorageKey)).Reservations?.Any(r => r.RitualId == ritualId) == true;

    /// <summary>Idempotently refunds one ritual reservation to the paying owner without evicting existing captures.</summary>
    public static IReadOnlyList<Beast> RefundReservation(ISavedData account, Guid ritualId)
    {
        List<Beast> restored = [];
        account.Change(StorageKey, text =>
        {
            var store = Read(text);
            if (store.Reservations is not { Count: > 0 } existing) return null;
            int idx = existing.FindIndex(r => r.RitualId == ritualId);
            if (idx < 0) return null;
            ulong next = store.NextId;
            foreach (var beast in existing[idx].Beasts)
            {
                var copy = beast with { Id = TakeId(store, ref next), Capture = $"{beast.Capture}/refund/{next}" };
                restored.Add(copy);
                store.Beasts.Add(copy);
            }
            var remaining = new List<Reservation>(existing);
            remaining.RemoveAt(idx);
            return JsonSerializer.Serialize(store with { NextId = next, Reservations = remaining.Count > 0 ? remaining : null });
        });
        return restored;
    }

    /// <summary>Idempotently refunds all orphaned ritual reservations belonging to this account/league without evicting
    /// existing captures.</summary>
    public static IReadOnlyList<Beast> RefundAllReservations(ISavedData account)
    {
        List<Beast> restored = [];
        account.Change(StorageKey, text =>
        {
            var store = Read(text);
            if (store.Reservations is not { Count: > 0 } existing) return null;
            ulong next = store.NextId;
            foreach (var reservation in existing)
            {
                foreach (var beast in reservation.Beasts)
                {
                    var copy = beast with { Id = TakeId(store, ref next), Capture = $"{beast.Capture}/refund/{next}" };
                    restored.Add(copy);
                    store.Beasts.Add(copy);
                }
            }
            return JsonSerializer.Serialize(store with { NextId = next, Reservations = null });
        });
        return restored;
    }

    public static IReadOnlyList<Beast> Credit(ISavedData account, string capture, BestiaryTables.CaptureDefinition definition,
        SpawnedMonster monster, bool red, int copies) =>
        Credit(account, capture, definition, monster, red, copies, out _);

    public static IReadOnlyList<Beast> Credit(ISavedData account, string capture, BestiaryTables.CaptureDefinition definition,
        SpawnedMonster monster, bool red, int copies, out IReadOnlyList<Beast> evicted)
    {
        List<Beast> added = [];
        List<Beast> removed = [];
        account.Change(StorageKey, text =>
        {
            var store = Read(text);
            if (store.Beasts.Any(b => b.Capture == capture)) return null;
            ulong next = store.NextId;
            for (int i = 0; i < Math.Clamp(copies, 1, 2); i++)
            {
                var beast = new Beast(TakeId(store, ref next), capture, definition.Row, definition.Variety, monster.Level, red,
                    monster.Rarity, [.. monster.Mods.Mods], [.. monster.Mods.NameWords]);
                added.Add(beast);
                store.Beasts.Add(beast);
            }
            TrimToCapacity(store, removed);
            return JsonSerializer.Serialize(store with { NextId = next });
        });
        evicted = removed;
        return added;
    }
}
