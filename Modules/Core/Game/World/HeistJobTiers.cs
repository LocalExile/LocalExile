using GameServer.Core;

/// <summary>Job and required tier combinations that can roll at a Heist's area level.</summary>
public static class HeistJobTiers
{
    public static Dictionary<int, int[]> At(int areaLevel) =>
        ClientTables.TableOrEmpty("HeistJobsExperiencePerLevel")
            .Where(r => r.Int("MinLevel") <= areaLevel && r.Int("Tier") is > 0 and <= byte.MaxValue)
            .GroupBy(r => r.Int("HeistJobsKey"))
            .ToDictionary(group => group.Key, group => group.Select(r => r.Int("Tier")).ToArray());
}
