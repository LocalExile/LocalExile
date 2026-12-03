using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Rolls the HeistContract component of a new contract: its area level, objective, and the one job it requires.
/// [data] the job comes from its HeistAreas row's HeistJobsKeys (the row whose Contract_BaseItemTypesKey is the base),
/// the objective from HeistObjectives, the level is capped at the Heist maximum 83 and floored at the base's DropLevel.
/// [estimate] the job level band per area level and the objective weights by ValueMulti; retail publishes neither.
/// </summary>
public static class HeistContracts
{
    /// <summary>The highest area level of a Heist contract or blueprint.</summary>
    public const int MaxAreaLevel = 83;

    /// <summary>Whether <paramref name="type"/> is an ordinary (non-quest) contract.</summary>
    public static bool IsRandomContract(ItemCatalog.BaseType type) =>
        type.Class == "HeistContract" && !type.Id.Contains("/QuestContracts/", StringComparison.Ordinal);

    /// <summary>A new contract of <paramref name="type"/> for <paramref name="areaLevel"/>, with its component rolled.</summary>
    public static Item Create(ItemCatalog.BaseType type, int areaLevel, Random rng) =>
        Fill(ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100) }, type, rng);

    /// <summary><paramref name="item"/> with a rolled contract when it is a contract that has none; else unchanged.</summary>
    public static Item Fill(Item item, ItemCatalog.BaseType type, Random rng)
    {
        if (type.Class != "HeistContract" || item.HeistContract is not null) return item;
        var contract = Roll(type, item.ItemLevel, rng);
        var data = new Dictionary<string, string>(item.ContentData ?? new Dictionary<string, string>(), StringComparer.Ordinal)
        {
            [Item.HeistContractContentKey] = contract.ToHex(),
        };
        return item with { ItemLevel = contract.AreaLevel, ContentData = data };
    }

    /// <summary>Fills every contract in <paramref name="drops"/> that has no component yet.</summary>
    public static void FillAll(List<ItemDrops.Drop> drops, Random rng)
    {
        for (int i = 0; i < drops.Count; i++)
            if (drops[i].Type.Class == "HeistContract")
                drops[i] = drops[i] with { Item = Fill(drops[i].Item, drops[i].Type, rng) };
    }

    public static HeistContractState Roll(ItemCatalog.BaseType type, int areaLevel, Random rng)
    {
        byte level = (byte)Math.Clamp(areaLevel, Math.Max(1, type.DropLevel), MaxAreaLevel);
        var jobs = new List<HeistJob>(1);
        int[] areaJobs = [.. ClientTables.TableOrEmpty("HeistAreas").Where(r => r.IntOrNull("Contract_BaseItemTypesKey") == type.Row)
            .Take(1).SelectMany(r => r.Ints("HeistJobsKeys")).Where(j => j is >= 0 and < 255)];
        if (areaJobs.Length > 0 && IsRandomContract(type))
        {
            int max = level < 55 ? 2 : level < 63 ? 3 : level < 73 ? 4 : 5;
            jobs.Add(new((byte)areaJobs[rng.Next(areaJobs.Length)], (byte)rng.Next(Math.Max(1, max - 1), max + 1)));
        }
        return new((uint)rng.NextInt64(1, (long)uint.MaxValue + 1), level, Objective(rng), jobs, []);
    }

    static byte Objective(Random rng)
    {
        var rows = ClientTables.TableOrEmpty("HeistObjectives")
            .Select(r => (Row: r.Index, Weight: Weight(r.RealOrNull("ValueMulti") ?? 1)))
            .Where(r => r.Row < byte.MaxValue).ToArray();
        int total = rows.Sum(r => r.Weight);
        if (total <= 0) return byte.MaxValue;
        int draw = rng.Next(total);
        foreach (var (row, weight) in rows)
            if ((draw -= weight) < 0) return (byte)row;
        return (byte)rows[^1].Row;
    }

    // The more valuable the target, the rarer it is.
    static int Weight(double valueMulti) => valueMulti switch { <= 1.0 => 100, <= 1.25 => 40, <= 1.6 => 15, _ => 3 };
}
