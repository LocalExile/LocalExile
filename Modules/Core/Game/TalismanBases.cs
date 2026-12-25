/// <summary>The Talisman bases a 3.29 player can still get.</summary>
public static class TalismanBases
{
    /// <summary>A base a random Talisman can have, the one rule for every source. Out: the numbered bases the 3.29 revamp
    /// replaced, and Greatwolf and Black Maw, which come only from bricking Eyes of the Greatwolf and Night's Hold.</summary>
    public static bool Obtainable(string id) =>
        id.StartsWith("Metadata/Items/Amulets/Talismans/Talisman", StringComparison.Ordinal) && !ItemDrops.IsRetired(id)
        && !id.EndsWith("/TalismanGreatwolf", StringComparison.Ordinal) && !id.EndsWith("/TalismanBlackMaw", StringComparison.Ordinal);
}
