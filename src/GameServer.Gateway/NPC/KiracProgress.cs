using System.Text.Json;

/// <summary>The account's record of completed Atlas areas that vendors read their progress from (storage only: the rules that
/// turn it into stock are the vendors module's).</summary>
public static class KiracProgress
{
    public static HashSet<string> Completed(AccountStash? account) =>
        JsonSerializer.Deserialize<HashSet<string>>(account?.ModuleData("vendors.completedMaps") ?? "[]")!;
    public static bool Complete(AccountStash account, string area, int tier) => Saves.Atomically(() =>
    {
        if (tier is < 1 or > 16) return false;
        account.ChangeModuleData("vendors.highestTier",old =>
        {
            int.TryParse(old,out int highest);
            return tier > highest ? tier.ToString() : null;
        });
        var completed = Completed(account);
        if (!completed.Add(area)) return false;
        account.ChangeModuleData("vendors.completedMaps",_ => JsonSerializer.Serialize(completed.Order()));
        return true;
    });
}
