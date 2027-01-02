/// <summary>The Essences a 3.29 player can find as a drop or a reward.</summary>
public static class EssenceBases
{
    /// <summary>One rule for every reward pool. Out: Deafening Essences (only from upgrading three Shrieking ones or a
    /// corrupted monolith), the four that only a corrupted monolith gives, and the retired Essence of Desolation.</summary>
    public static bool Droppable(ItemCatalog.BaseType t) =>
        t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal) && !ItemDrops.IsRetired(t.Id)
        && !t.Name.StartsWith("Deafening ", StringComparison.Ordinal)
        && t.Name is not ("Essence of Hysteria" or "Essence of Insanity" or "Essence of Horror" or "Essence of Delirium");
}
