using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Deepwater;

internal static class DeepwaterAltars
{
    const string ObjectPath = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    const string CurrencyPath = "Metadata/Items/Currency/";
    public const string Empowered = ObjectPath + "DeepwaterSacrificeAltarUpgrade";
    public static readonly string[] Types =
    [
        ObjectPath + "DeepwaterAltarFish", ObjectPath + "DeepwaterAltarOctopus",
        ObjectPath + "DeepwaterAltarPufferfish", ObjectPath + "DeepwaterAltarCrab",
        ObjectPath + "DeepwaterAltarCoral", Empowered,
    ];

    sealed record Conversion(uint Stat, string From, string To);
    static readonly Conversion[] Conversions =
    [
        new(Stat.DeepwaterTransmuteToChaosPct, "CurrencyUpgradeToMagic", "CurrencyRerollRare"),
        new(Stat.DeepwaterChanceToAncientPct, "CurrencyUpgradeRandomly", "CurrencyRerollUnique"),
        new(Stat.DeepwaterJewellerToChromaticPct, "CurrencyRerollSocketNumbers", "CurrencyRerollSocketColours"),
        new(Stat.DeepwaterChaosToDivinePct, "CurrencyRerollRare", "CurrencyModValues"),
        new(Stat.DeepwaterScourToAnnulmentPct, "CurrencyConvertToNormal", "CurrencyRemoveMod"),
    ];

    public sealed record Blessing(int Family, bool Empowered, ushort Row, int[] Values, (uint Key, int Value)[] Stats);
    static Dictionary<string, Blessing> _blessings = new(StringComparer.Ordinal);

    public static void LoadGameData()
    {
        var definitions = ClientTables.TableOrEmpty("BuffDefinitions").ToDictionary(row => row.Index);
        var templates = ClientTables.TableOrEmpty("BuffTemplates").ToDictionary(row => row.Index);
        var blessings = new Dictionary<string, Blessing>(StringComparer.Ordinal);
        for (int family = 0; family < Conversions.Length; family++)
        {
            for (int form = 0; form < 4; form++)
            {
                int templateRow = 755 + family + form * 5;
                if (!templates.TryGetValue(templateRow, out var template)
                    || template.Text("Id") is not { } id || !id.StartsWith("DeepwaterAltar", StringComparison.Ordinal))
                    continue;
                int row = template.Int("BuffDefinitionsKey");
                if (!definitions.TryGetValue(row, out var definition)) continue;
                int[] values = template.Ints("Buff_StatValues").ToArray();
                var stats = definition.Ints("StatsKeys").Select(key => (uint)key + 1).Zip(values, (key, value) => (Key: key, Value: value)).ToArray();
                if (stats.Length != values.Length) continue;
                blessings[id] = new(family, form % 2 == 1, (ushort)row, values, stats);
            }
        }
        _blessings = blessings;
    }

    public static Blessing? For(string type, bool hardMode, Random? random = null)
    {
        if (!Types.Contains(type)) return null;
        bool empowered = type == Empowered;
        if (empowered && random is null) return null;
        string variant = empowered ? Types[random!.Next(Conversions.Length)] : type;
        string name = variant[ObjectPath.Length..];
        if (name == "DeepwaterAltarPufferfish") name = "DeepwaterAltarPufferFish";
        return _blessings.GetValueOrDefault(name + (empowered ? "Empowered" : "") + (hardMode ? "Hardmode" : ""));
    }

    public static ItemDrops.Drop Convert(ItemCatalog catalog, Blessing blessing, ItemDrops.Drop drop, Random random)
    {
        var conversion = Conversions[blessing.Family];
        if (drop.Type.Id != CurrencyPath + conversion.From) return drop;
        int chance = Array.Find(blessing.Stats, stat => stat.Key == conversion.Stat).Value;
        if (chance <= 0 || random.Next(100) >= chance || catalog.Find(CurrencyPath + conversion.To) is not { Supported: true } type)
            return drop;
        return new(ItemCatalog.Create(type) with { ItemLevel = drop.Item.ItemLevel, StackSize = drop.Item.StackSize }, type);
    }
}
