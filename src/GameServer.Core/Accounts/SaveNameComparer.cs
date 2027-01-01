namespace GameServer.Core.Accounts;

/// <summary>Character and account names as the save tables compare them: SQLite NOCASE folds only ASCII A-Z. What is
/// kept by name and decides which save is read or written uses it: OrdinalIgnoreCase would take two rows ("Éva",
/// "éva") for one.</summary>
public sealed class SaveNameComparer : IEqualityComparer<string>
{
    public static readonly SaveNameComparer Instance = new();

    private static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;

    public bool Equals(string? x, string? y) =>
        string.Equals(x, y) || x is not null && y is not null && Equals(x.AsSpan(), y.AsSpan());

    public bool Equals(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        if (x.Length != y.Length) return false;
        for (int i = 0; i < x.Length; i++)
            if (Fold(x[i]) != Fold(y[i])) return false;
        return true;
    }

    // Names equal under NOCASE also have equal OrdinalIgnoreCase hashes; exact equality separates other Unicode folds.
    public int GetHashCode(string name) => StringComparer.OrdinalIgnoreCase.GetHashCode(name);

    /// <summary>The name as part of a longer key: the same text for names this comparer takes as equal.</summary>
    public string Key(string name) => string.Create(name.Length, name, static (key, from) =>
    {
        for (int i = 0; i < key.Length; i++) key[i] = Fold(from[i]);
    });
}
