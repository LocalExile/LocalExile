using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GameServer.Core.Accounts;

/// <summary>The digest of the mod areas' WorldAreas rows that a LECE client sends in its handshake (<c>areaRowsDigest</c>,
/// LECE <c>AreaRowsDigest</c>): SHA-256 over each area's row index, Id, HASH16, the area it copies and its sorted overrides.
/// It differs exactly when the client's new areas differ from the server's, whatever else its mods change.</summary>
public static class ModAreaDigest
{
    /// <summary>Lower-case hex SHA-256 of <see cref="CanonicalText"/>, or null when there are no mod areas.</summary>
    public static string? Compute(IReadOnlyList<ModArea> areas, IReadOnlyDictionary<string, long> rows)
    {
        string text = CanonicalText(areas, rows);
        return text.Length == 0 ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>One line per area in row order: <c>row \t Id \t HASH16 \t copyOf \t overrides \n</c>; copyOf is
    /// lower-cased (DatAppend finds it in any case, LECE writes the stock row's spelling); overrides are
    /// <c>name=value</c> joined by <c>;</c>, names lower-cased and sorted ordinally, each value as it is stored in the
    /// row: strings JSON-quoted, integers in decimal, other numbers as the f32 written (shortest round-trip form),
    /// bools <c>true</c>/<c>false</c>. Must stay byte for byte the same as LECE's <c>AreaRowsDigest.CanonicalText</c>
    /// (both test the same vector). <paramref name="rows"/> is each area's <c>_row</c> (<c>ModAreaRows.RowsOf</c>); an
    /// area without one throws.</summary>
    public static string CanonicalText(IReadOnlyList<ModArea> areas, IReadOnlyDictionary<string, long> rows)
    {
        var text = new StringBuilder();
        foreach (var (area, row) in areas.Select(a => (a, rows.TryGetValue(a.Id, out long r) ? r
                     : throw new InvalidDataException($"mod area {a.Id} has no WorldAreas row"))).OrderBy(x => x.Item2))
        {
            string overrides = string.Join(';', area.Overrides
                .Select(o => (Name: o.Key.ToLowerInvariant(), o.Value))
                .OrderBy(o => o.Name, StringComparer.Ordinal)
                .Select(o => $"{o.Name}={Value(o.Value)}"));
            text.Append(CultureInfo.InvariantCulture, $"{row}\t{area.Id}\t{area.Hash16}\t{area.CopyOf.ToLowerInvariant()}\t{overrides}\n");
        }
        return text.ToString();
    }

    static string Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => JsonSerializer.Serialize(value.GetString()),
        // WorldAreas has no floating-point or 64-bit integer column a mod area can set; integers are written in decimal.
        JsonValueKind.Number when value.TryGetInt64(out long n) => n.ToString(CultureInfo.InvariantCulture),
        JsonValueKind.Number => value.GetSingle().ToString("R", CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };
}
