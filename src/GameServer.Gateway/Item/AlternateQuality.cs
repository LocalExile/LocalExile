using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>The quality types of AlternateQualityTypes: what catalysts give jewellery and chisels give maps.</summary>
public static class AlternateQuality
{
    /// <summary>The modifiers a jewellery quality raises, by the native modifier tags and lists in ModEffectStats. It adds
    /// to other increased modifier magnitudes, once even if several tags match.</summary>
    public sealed record Rule(IReadOnlySet<string> Tags, bool Implicit, bool Prefix, bool Suffix, bool OtherExplicit, bool Enchant)
    {
        public bool Matches(ItemMod mod, ModCatalog.Mod row) => (mod.Section switch
        {
            ModSection.Implicit => Implicit,
            ModSection.Explicit => row.GenerationType switch { 1 => Prefix, 2 => Suffix, _ => OtherExplicit },
            ModSection.Enchant => Enchant,
            _ => false,
        }) && (Tags.Count == 0 || row.Tags.Any(Tags.Contains));
    }

    /// <param name="Name">As the item shows it: "Quality (Elemental Damage Modifiers)".</param>
    /// <param name="ItemRow">The BaseItemTypes row of the catalyst or chisel.</param>
    /// <param name="Rule">Null for a map quality.</param>
    public sealed record Kind(byte Row, string Id, string Name, int? ItemRow, Rule? Rule);

    static object? revision;
    static IReadOnlyList<Kind> kinds = [];
    static readonly object gate = new();

    /// <summary>Every type, at its row.</summary>
    public static IReadOnlyList<Kind> All
    {
        get
        {
            lock (gate)
            {
                if (!Equals(revision, ClientTables.CacheKey)) { kinds = Load(); revision = ClientTables.CacheKey; }
                return kinds;
            }
        }
    }

    /// <summary>The types an item of this base can have.</summary>
    public static IEnumerable<Kind> Of(ItemCatalog.BaseType type) =>
        CurrencyEffects.IsJewellery(type) ? All.Where(k => k.Rule is not null)
        : CurrencyEffects.IsMap(type) ? All.Where(k => k.Rule is null) : [];

    public static Rule? RuleOf(Item item) =>
        item.Quality > 0 && item.AlternateQualityType is byte row && row < All.Count ? All[row].Rule : null;

    static Kind[] Load()
    {
        string[] tags = [.. ClientTables.TableOrEmpty("Tags").Select(r => r.Text("Id")!)];
        var effects = ClientTables.TableOrEmpty("ModEffectStats").ToArray();
        return [.. ClientTables.TableOrEmpty("AlternateQualityTypes").Select((row, at) =>
        {
            Rule? rule = null;
            if (row.IntOrNull("ModEffectStat") is int index && index >= 0 && index < effects.Length)
            {
                var effect = effects[index];
                // ApplyToExplicit is set on every row: a row that also names a side is for that side only.
                bool isExplicit = effect.Bool("ApplyToExplicit"), prefix = effect.Bool("ApplyToPrefix"), suffix = effect.Bool("ApplyToSuffix");
                bool all = isExplicit && prefix == suffix;
                rule = new(effect.Ints("TagsKeys").Select(t => tags[t]).ToHashSet(StringComparer.Ordinal),
                    effect.Bool("ApplyToImplicit"), prefix || all, suffix || all, all, effect.Bool("ApplyToEnchant"));
            }
            return new Kind(checked((byte)at), row.Text("Id") ?? "", row.TextOrNull("Description") ?? "", row.IntOrNull("Item"), rule);
        })];
    }
}
