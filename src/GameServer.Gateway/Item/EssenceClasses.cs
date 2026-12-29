using GameServer.Core;

/// <summary>Which essence modifiers an item class can get: Essences.dat has one column per class (the mod the essence
/// guarantees on it, <see cref="CurrencyEffects.EssenceClassColumns"/>, the table that applies an essence).</summary>
public static class EssenceClasses
{
    /// <summary>The essence modifiers of an item class: none for a class no essence works on.</summary>
    public static IEnumerable<ModCatalog.Mod> For(ItemCatalog items, string itemClass)
    {
        if (!CurrencyEffects.EssenceClassColumns.TryGetValue(itemClass, out string? column)
            || !ClientTables.Has("Essences"))
            yield break;
        var table = ClientTables.Table("Essences");
        if (!table.Columns.Contains(column)) yield break;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in table)
        {
            long? key = row.Get(column) switch { long l => l, int i => i, _ => null };
            if (key is >= 0 and <= int.MaxValue && items.Mods.Row((int)key.Value) is { } mod && seen.Add(mod.Id))
                yield return mod;
        }
    }
}
