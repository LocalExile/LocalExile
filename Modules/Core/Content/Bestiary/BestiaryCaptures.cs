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
    sealed record Store(ulong NextId, List<Beast> Beasts);

    static Store Read(string? text) => string.IsNullOrWhiteSpace(text) ? new(1, []) : JsonSerializer.Deserialize<Store>(text) ?? new(1, []);

    public static IReadOnlyList<Beast> Load(ISavedData account) => Read(account.Get(StorageKey)).Beasts;

    static AccountStash SpeciesStore(Player player) =>
        AccountStash.For(player.Character.Account ?? CharacterName(player), Program.Items);

    static HashSet<int> ReadSpecies(string? raw) =>
        raw is null ? [] : JsonSerializer.Deserialize<HashSet<int>>(raw) ?? [];

    internal static IReadOnlyCollection<int> Species(Player player) =>
        ReadSpecies(SpeciesStore(player).ModuleData(SpeciesKey));

    internal static bool RememberSpecies(Player player, IEnumerable<Beast> beasts)
    {
        var rows = beasts.Where(b => !b.Capture.Contains("/restored/", StringComparison.Ordinal)
            && b.CapturableRow is >= 0 and < InstanceBestiary.MaxCapturableRows).Select(b => b.CapturableRow).ToArray();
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
            added = beast with { Id = next++, Capture = $"{beast.Capture}/restored/{next}" };
            store.Beasts.Add(added);
            if (store.Beasts.Count > Capacity)
            {
                int drop = store.Beasts.Count - Capacity;
                removed.AddRange(store.Beasts.GetRange(0, drop));
                store.Beasts.RemoveRange(0, drop);
            }
            return JsonSerializer.Serialize(new Store(next, store.Beasts));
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
                var beast = new Beast(next++, capture, definition.Row, definition.Variety, monster.Level, red,
                    monster.Rarity, [.. monster.Mods.Mods], [.. monster.Mods.NameWords]);
                added.Add(beast);
                store.Beasts.Add(beast);
            }
            if (store.Beasts.Count > Capacity)
            {
                int drop = store.Beasts.Count - Capacity;
                removed.AddRange(store.Beasts.GetRange(0, drop));
                store.Beasts.RemoveRange(0, drop);
            }
            return JsonSerializer.Serialize(new Store(next, store.Beasts));
        });
        evicted = removed;
        return added;
    }
}
