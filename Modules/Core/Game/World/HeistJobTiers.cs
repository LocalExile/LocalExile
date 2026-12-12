using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Job and required tier combinations that can roll at a Heist's area level.</summary>
public static class HeistJobTiers
{
    public static Dictionary<int, int[]> At(int areaLevel) =>
        ClientTables.TableOrEmpty("HeistJobsExperiencePerLevel")
            .Where(r => r.Int("MinLevel") <= areaLevel && r.Int("Tier") is > 0 and <= byte.MaxValue)
            .GroupBy(r => r.Int("HeistJobsKey"))
            .ToDictionary(group => group.Key, group => group.Select(r => r.Int("Tier")).ToArray());

    // A rogue can cover several jobs but can only be assigned once per wing.
    // Roll eligible tiers in random order and backtrack when they would force
    // two jobs onto one rogue (notably Demolition 5 and Trap Disarmament 5).
    public static HeistJob[]? RollWing(int[] jobs, IReadOnlyDictionary<int, int[]> tiers, Random random,
        bool firstAtMaximum = false)
    {
        if (jobs.Length is < 1 or > 3) return null;
        var result = new HeistJob[jobs.Length];
        var masks = new int[jobs.Length][];
        for (int i = 0; i < jobs.Length; i++)
        {
            if (!tiers.TryGetValue(jobs[i], out var available) || available.Length == 0) return null;
            masks[i] = new int[available.Max() + 1];
            foreach (var npc in ClientTables.Table("HeistNPCs").Take(InstanceHeist.RogueCount))
            {
                int pos = Array.IndexOf(npc.Ints("SkillLevel_HeistJobsKeys"), jobs[i]);
                if (pos < 0) continue;
                int max = npc.Ints("SkillLevel_Values")[pos];
                foreach (int tier in available)
                    if (tier <= max) masks[i][tier] |= 1 << npc.Index;
            }
        }
        bool Assign(int i, int hired)
        {
            if (i == jobs.Length) return true;
            int[] choices = i == 0 && firstAtMaximum ? [tiers[jobs[i]].Max()] : [.. tiers[jobs[i]]];
            random.Shuffle(choices);
            foreach (int tier in choices)
            {
                result[i] = new((byte)jobs[i], (byte)tier);
                for (int left = masks[i][tier] & ~hired; left != 0; left &= left - 1)
                    if (Assign(i + 1, hired | (left & -left))) return true;
            }
            return false;
        }
        return Assign(0, 0) ? result : null;
    }
}
