using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Job and required tier combinations that can roll at a Heist's area level.</summary>
public static class HeistJobTiers
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Dictionary<int, int[]>> ByLevel = new();

    /// <summary>The job tiers open at an area level, by HeistJobs row. One shared table per level: read it, never change it.</summary>
    public static Dictionary<int, int[]> At(int areaLevel) => ByLevel.GetOrAdd(areaLevel, level =>
        ClientTables.TableOrEmpty("HeistJobsExperiencePerLevel")
            .Where(r => r.Int("MinLevel") <= level && r.Int("Tier") is > 0 and <= byte.MaxValue)
            .GroupBy(r => r.Int("HeistJobsKey"))
            .ToDictionary(group => group.Key, group => group.Select(r => r.Int("Tier")).ToArray()));

    // A rogue can cover several jobs but can only be assigned once per wing.
    // Roll eligible tiers in random order and backtrack when they would force
    // two jobs onto one rogue (notably Demolition 5 and Trap Disarmament 5).
    public static HeistJob[]? RollWing(int[] jobs, IReadOnlyDictionary<int, int[]> tiers, Random random,
        bool firstAtMaximum = false) => RollWing(jobs, tiers, random, null, firstAtMaximum);

    internal static HeistJob[]? RollWing(int[] jobs, IReadOnlyDictionary<int, int[]> tiers, Random random,
        byte[]? crew, bool firstAtMaximum = false)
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
                int available = masks[i][tier] & ~hired;
                while (available != 0)
                {
                    int mask = available;
                    if (crew is not null)
                    {
                        // An invitation supplies the actual rogues too. Do not bias it towards the first NPC rows.
                        int skip = random.Next(System.Numerics.BitOperations.PopCount((uint)mask));
                        while (skip-- > 0) mask &= mask - 1;
                        crew[i] = (byte)System.Numerics.BitOperations.TrailingZeroCount((uint)mask);
                    }
                    int bit = mask & -mask;
                    if (Assign(i + 1, hired | bit)) return true;
                    available &= ~bit;
                }
            }
            return false;
        }
        return Assign(0, 0) ? result : null;
    }
}
