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

    static Dictionary<uint, long> Read(string saved) =>
        JsonSerializer.Deserialize<Dictionary<uint, long>>(saved) ?? throw new JsonException("Missing Expedition artifact balances.");
}
