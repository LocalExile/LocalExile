using System.Text.Json;

namespace GameServer.Modules.Expedition;

/// <summary>Expedition artifact balances shared by an account's characters in the same league.</summary>
public static class ExpeditionArtifacts
{
    const string SaveKey = "expedition.artifacts";

    public static long Balance(Player player, uint artifactTypeHash)
    {
        var saved = PersonalStashOf(player).ModuleData(SaveKey);
        return saved is null ? 0 : Read(saved).GetValueOrDefault(artifactTypeHash);
    }

    public static Dictionary<uint, long> AllBalances(Player player)
    {
        var saved = PersonalStashOf(player).ModuleData(SaveKey);
        return saved is null ? [] : Read(saved);
    }

    public static void Credit(Player player, IReadOnlyDictionary<uint, int> amounts)
    {
        if (amounts.Count == 0) return;
        PersonalStashOf(player).ChangeModuleData(SaveKey, saved =>
        {
            var balances = saved is null ? new Dictionary<uint, long>() : Read(saved);
            foreach (var (typeHash, quantity) in amounts)
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
                balances[typeHash] = checked(balances.GetValueOrDefault(typeHash) + quantity);
            }
            return JsonSerializer.Serialize(balances);
        });
    }

    /// <summary>Atomically deducts up to <paramref name="maxAmount"/> units of <paramref name="artifactTypeHash"/>
    /// from the account's league balance and returns the amount actually deducted.</summary>
    public static int SpendUpTo(Player player, uint artifactTypeHash, int maxAmount)
    {
        if (maxAmount <= 0) return 0;
        int spent = 0;
        PersonalStashOf(player).ChangeModuleData(SaveKey, saved =>
        {
            var balances = saved is null ? new Dictionary<uint, long>() : Read(saved);
            long have = balances.GetValueOrDefault(artifactTypeHash);
            spent = (int)Math.Min(maxAmount, Math.Max(0, have));
            if (spent <= 0) return saved ?? "{}";
            long left = have - spent;
            if (left > 0) balances[artifactTypeHash] = left;
            else balances.Remove(artifactTypeHash);
            return JsonSerializer.Serialize(balances);
        });
        return spent;
    }

    static Dictionary<uint, long> Read(string saved) =>
        JsonSerializer.Deserialize<Dictionary<uint, long>>(saved) ?? throw new JsonException("Missing Expedition artifact balances.");
}
