using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>A signed contract or blueprint. Signing takes the item from Adiyah's slot and the Markers at once (retail:
/// the contract leaves the slot when the portal opens). The signature is kept in the character's save until the owner
/// first arrives in the Heist (<see cref="Redeem"/>), so its portal stands in the Rogue Harbour across visits, relogs and
/// restarts (rebuilt from <see cref="Kept"/>). Only a signature that can never be entered gives both back
/// (<see cref="Refund"/>): a layout that could not be built, or a refused first arrival. A newer signature replaces the
/// record, so the earlier contract is spent, as retail closes the old Heist when a new one is signed.</summary>
static class HeistSignature
{
    const string Key = "Heist.signature";

    sealed record Record(string Token, CharacterSaves.SavedItem Item, int Markers, byte Row = 0, string? Crew = null,
        bool HardMode = false);

    /// <summary>The kept signature, enough to plan its Heist again.</summary>
    public sealed record Signature(string Token, Item Item, byte Row, byte[] Crew, bool HardMode);

    static Record? Read(Player p)
    {
        if (CharacterSaves.ModuleData(CharacterName(p), Key) is not { Length: > 0 } text) return null;
        try { return JsonSerializer.Deserialize<Record>(text, CharacterSaves.Opts); }
        catch (JsonException) { return null; }
    }

    // The kept token by player, so the harbour's per-second checks do not read and parse the save. Every write here
    // forgets it (also on a rolled-back save); the next check reads the save again.
    sealed class Cached(string? token)
    {
        public readonly string? Token = token;
    }
    static readonly ConditionalWeakTable<Player, Cached> tokens = new();

    static void Forget(Player p) => tokens.Remove(p);

    public static bool Pending(Player p, string? token)
    {
        if (token is null) return false;
        if (!tokens.TryGetValue(p, out var cached))
        {
            cached = new(Read(p)?.Token);
            tokens.AddOrUpdate(p, cached);
        }
        return cached.Token == token;
    }

    public static Signature? Kept(Player p)
    {
        if (Read(p) is not { } record) return null;
        try
        {
            return new(record.Token, CharacterSaves.FromSaved(record.Item, ItemsFor(p)), record.Row,
                Convert.FromHexString(record.Crew ?? ""), record.HardMode);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Takes the slot's item and <paramref name="cost"/> Markers (main inventory first, then the Heist Locker) in
    /// one save and keeps them as the signature. Null (nothing taken) when the slot or the Markers changed.</summary>
    public static async Task<string?> Take(Player p, byte row, InventoryItem entry, int cost, byte[] crew, bool hardMode)
    {
        var items = ItemsOf(p);
        uint coin = InstanceEntities.ObjectTypeHash(HeistTables.HeistCoinPath);
        var token = Guid.NewGuid().ToString("N");
        PlayerInventories.Payment? main = null, locker = null;
        bool taken = false;
        Saves.Atomically(() =>
        {
            if (items.Items(row).FirstOrDefault() is not { } held || held.Id != entry.Id
                || Convert.ToHexString(held.Item.Payload()) != Convert.ToHexString(entry.Item.Payload())
                || cost < 0 || items.Count(PlayerInventories.MainInventory, coin) + (long)items.Count(HeistTables.HeistLockerRow, coin) < cost) return;
            int fromMain = Math.Min(items.Count(PlayerInventories.MainInventory, coin), cost), fromLocker = cost - fromMain;
            if (fromMain > 0) main = items.Pay(PlayerInventories.MainInventory, coin, fromMain)
                ?? throw new InvalidOperationException("Rogue's Markers disappeared from inventory");
            if (fromLocker > 0) locker = items.Pay(HeistTables.HeistLockerRow, coin, fromLocker)
                ?? throw new InvalidOperationException("Rogue's Markers disappeared from locker");
            if (items.Remove(row, held.Id) is null) throw new InvalidOperationException("Contract disappeared during signing");
            var record = new Record(token, CharacterSaves.ToSaved(held.Item, ItemsFor(p).Mods), cost, row, Convert.ToHexString(crew), hardMode);
            if (!CharacterSaves.ChangeModuleData(CharacterName(p), Key, _ => JsonSerializer.Serialize(record, CharacterSaves.Opts)))
                throw new InvalidOperationException("Heist signature could not be saved");
            Forget(p);
            Saves.Db.OnRollback(() => Forget(p));
            taken = true;
        });
        if (!taken) return null;
        await SendPayment(p, items, PlayerInventories.MainInventory, main, "0x00bf pay Rogue's Markers from main inventory");
        await SendPayment(p, items, HeistTables.HeistLockerRow, locker, "0x00bf pay Rogue's Markers from Heist Locker");
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [entry.Id], []),
            $"0x00bf signed Heist item {entry.Id} for {cost} Markers");
        return token;
    }

    /// <summary>Spends the signature as the owner first arrives, inside the caller's save.</summary>
    public static bool Redeem(Player p, string? token)
    {
        if (token is null || Read(p)?.Token != token || !CharacterSaves.RemoveModuleData(CharacterName(p), Key)) return false;
        Forget(p);
        Saves.Db.OnRollback(() => Forget(p));
        return true;
    }

    /// <summary>Gives the kept item and Markers back to the main inventory; <paramref name="token"/> null for any kept
    /// signature. A full inventory keeps the record for the next try.</summary>
    public static async Task Refund(Player p, string? token, string why)
    {
        if (Read(p) is not { } record || token is not null && record.Token != token) return;
        var items = ItemsOf(p);
        var catalog = ItemsFor(p);
        PlayerInventories.Stacking? change = null;
        var back = new List<Item> { CharacterSaves.FromSaved(record.Item, catalog) };
        if (record.Markers > 0 && catalog.Find(HeistTables.HeistCoinPath) is { } coin)
            for (int left = record.Markers, max = Math.Clamp((int)coin.MaxStack, 1, ushort.MaxValue); left > 0; left -= max)
                back.Add(ItemCatalog.Create(coin) with { StackSize = (ushort)Math.Min(left, max) });
        var backLimits = back.Select(item => PlayerInventories.ResolveStackLimits(item, ShapeOf)).ToArray();
        Saves.Atomically(() =>
        {
            if (Read(p)?.Token != record.Token) return;
            if (items.TryReceive(back, ShapeOf, backLimits) is not { } received) return;
            if (!CharacterSaves.RemoveModuleData(CharacterName(p), Key))
                throw new InvalidOperationException("Heist signature could not be cleared");
            Forget(p);
            Saves.Db.OnRollback(() => Forget(p));
            change = received;
        });
        if (change is null)
        {
            await PlayerOf(p).Tell("Make room in your inventory to get your unused Heist contract and Markers back.");
            return;
        }
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
            items.NextRevision(PlayerInventories.MainInventory), change.RemovedIds, change.AddedItems), $"0x00bf Heist signature refunded ({why})");
        await PlayerOf(p).Tell($"{why} Your contract and {record.Markers} Rogue's Markers were returned.");
    }

    static Task SendPayment(Player p, PlayerInventories items, byte row, PlayerInventories.Payment? payment, string what) =>
        payment is null ? Task.CompletedTask : PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
            items.NextRevision(row), [.. payment.Removed, .. payment.Changed.Select(c => c.Id)], payment.Changed), what);
}
