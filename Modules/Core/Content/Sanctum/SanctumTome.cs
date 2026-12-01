using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// A run lives on its tome (retail 3.29): starting a run turns the Forbidden Tome in the Relic Altar's tome slot
/// (<c>CurrentSanctumRun1</c>) into "Sanctum Archives Research" (<c>Metadata/Items/Sanctum/SanctumFloor1</c>; Vaults,
/// Cathedral and Necropolis Research on later floors), which carries the run. Its tooltip shows the run
/// (ItemFunctionItemisedSanctum, "Sanctum Floor", Resolve, Inspiration, Aureus, Boons, Afflictions, Pacts, rewards)
/// from the SanctumKey item component (<see cref="SanctumWire.TomeKeyBytes"/>). The run is saved in the item's
/// ContentData, so each tome keeps its own run: a fresh Forbidden Tome starts a new one, and putting a Research tome
/// back in the altar continues its run. The Research tome is used up when its run ends.
/// </summary>
public static class SanctumTome
{
    const string RunKey = "SanctumRun";
    const string ResearchPrefix = "Metadata/Items/Sanctum/SanctumFloor";
    /// <summary>Item.SanctumKeyContentKey: the ContentData key the item writer sends as the SanctumKey component.</summary>
    const string SanctumKeyContentKey = "SanctumKey";

    public static string ResearchBaseId(int floor) => $"{ResearchPrefix}{Math.Clamp(floor, 0, 3) + 1}";

    static string? BaseId(Item item) => Items.ByHash(item.TypeHash)?.Id;

    public static bool IsResearch(Item item) =>
        BaseId(item) is { } id && id.StartsWith(ResearchPrefix, StringComparison.Ordinal) && id != ResearchPrefix + "Base";

    public static bool IsTome(Item item) => BaseId(item) == SanctumTables.ForbiddenTomeBaseId;

    /// <summary>The Forbidden Tome or Research tome in the altar's tome slot.</summary>
    public static InventoryItem? InAltar(Player player) =>
        ItemsOf(player).Items(SanctumRelics.CurrentRunInventoryId).FirstOrDefault(e => IsTome(e.Item) || IsResearch(e.Item));

    /// <summary>A tome that carries a run: a Research tome, or a Forbidden Tome kept as it was when the server could not
    /// make the Research item (a Gateway older than the SanctumKey item component).</summary>
    public static bool HoldsRun(Item item) =>
        (IsResearch(item) || IsTome(item)) && item.ContentData?.ContainsKey(RunKey) == true;

    public static SanctumRun? RunOf(Item item) =>
        HoldsRun(item) && item.ContentData?.GetValueOrDefault(RunKey) is { Length: > 0 } json ? SanctumRun.Deserialize(json) : null;

    /// <summary>The Research tome for <paramref name="run"/>: <paramref name="from"/>'s own when its floor still matches,
    /// else a new one of the run's floor; with the run and its SanctumKey component in its data.</summary>
    public static Item? Carrying(Item from, SanctumRun run)
    {
        string baseId = ResearchBaseId(run.CurrentFloor);
        Item item = from;
        if (BaseId(from) != baseId)
        {
            if (Items.Find(baseId) is { Supported: true } bt)
                item = ItemCatalog.Create(bt) with { ItemLevel = (byte)Math.Clamp(run.AreaLevel, 1, 100) };
            else
                Console.WriteLine($"[sanctum] {baseId} cannot be written by this Gateway (restart it for the SanctumKey component): the run stays on the tome as it is");
        }
        var data = item.ContentData is null ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(item.ContentData, StringComparer.Ordinal);
        data[RunKey] = run.Serialize();
        data[SanctumKeyContentKey] = Convert.ToHexString(SanctumWire.TomeKeyBytes(run));
        return item with { ContentData = data };
    }

    /// <summary>Replaces the altar tome with <paramref name="item"/> in the same cell (none: the tome is used up);
    /// a same-type item keeps its id. One save: when the new tome cannot be placed the old one stays.</summary>
    public static InventoryItem? Replace(Player player, InventoryItem old, Item? item)
    {
        try { return Saves.Atomically(() => ReplaceInSave(player, old, item)); }
        catch (AbortSave) { return null; }
    }

    /// <summary><see cref="Replace"/>'s work, inside the caller's <see cref="Saves.Atomically{T}"/>: throws
    /// <see cref="AbortSave"/> (undoing the transaction) when the tome is gone.</summary>
    public static InventoryItem? ReplaceInSave(Player player, InventoryItem old, Item? item)
    {
        byte row = SanctumRelics.CurrentRunInventoryId;
        var inv = ItemsOf(player);
        if (inv.Remove(row, old.Id) is null) throw new AbortSave();
        if (item is null) return null;
        return item.TypeHash == old.Item.TypeHash ? inv.Put(row, old with { Item = item }) : inv.Add(row, old.X, old.Y, item);
    }

    /// <summary>Thrown inside <see cref="Saves.Atomically{T}"/> to undo a Sanctum item change.</summary>
    public sealed class AbortSave : Exception;

    /// <summary>Tells the client the altar tome changed (its tooltip reads the new SanctumKey component).</summary>
    public static Task Notify(Player player, uint oldId, InventoryItem? placed)
    {
        byte row = SanctumRelics.CurrentRunInventoryId;
        var inv = ItemsOf(player);
        string to = placed is null ? "used up" : $"0x{placed.Id:x}";
        return Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), [oldId],
            placed is null ? [] : [placed]), $"0x00bf Sanctum tome 0x{oldId:x} -> {to}");
    }
}
