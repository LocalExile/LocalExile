namespace GameServer.Core.Accounts;

/// <summary>Character and account names as the save tables compare them: SQLite NOCASE folds only ASCII A-Z. What is kept
/// by name and decides which save is read or written uses it: OrdinalIgnoreCase would take two rows ("Éva", "éva") for
/// one.</summary>
public sealed class SaveNameComparer : IEqualityComparer<string>
{
    public static readonly SaveNameComparer Instance = new();

    private static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;

    public bool Equals(string? x, string? y)
    {
        if (string.Equals(x, y)) return true;
        if (x is null || y is null || x.Length != y.Length) return false;
        for (int i = 0; i < x.Length; i++)
            if (Fold(x[i]) != Fold(y[i])) return false;
        return true;
    }

    // Names equal under NOCASE also have equal OrdinalIgnoreCase hashes; exact equality separates other Unicode folds.
    public int GetHashCode(string name) => StringComparer.OrdinalIgnoreCase.GetHashCode(name);
}
