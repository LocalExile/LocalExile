using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>The Atlas invitation is an already plotted Blueprint Wing. Use the cache roll for
/// its jobs and rewards, with one fully revealed wing and a matching, distinct crew.</summary>
public static class HeistBlueprintRolls
{
    public const string AnomalyId = "RandomContentBlueprintWing";

    // Only the active Heist module can offer a playable, pre-planned wing for an Atlas recipe.
    public static readonly GameEvent<Func<Player, int, int, Dictionary<string, string>?>> PlanAnomaly = new();

    public static Item? Drop(ItemCatalog.BaseType type, int areaLevel, bool hardMode, Random rng, bool fullyRevealed)
    {
        if (!ClientTables.Has("HeistAreas") || !ClientTables.Has("HeistChestRewardTypes")) return null;
        foreach (var area in ClientTables.Table("HeistAreas").By("Blueprint_BaseItemTypesKey")[type.Row])
            if (Roll(area, areaLevel, hardMode, rng, fullyRevealed, invited: false) is { } blueprint)
                return ItemCatalog.CreateWithoutContract(type) with { ItemLevel = blueprint.AreaLevel, HeistBlueprint = blueprint };
        return null;
    }

    /// <summary>A fresh unrevealed Blueprint for a bare base (<c>GameEvents.NewItemCompleted</c>, e.g. a dev command or a
    /// vendor row), rolled as a drop at the base's drop level: the client asserts "Heist: No wings" on one without wings.</summary>
    public static Item? Fresh(ItemCatalog.BaseType type, Item item, Random random)
    {
        if (!ClientTables.Has("HeistAreas") || !ClientTables.Has("HeistChestRewardTypes")) return null;
        foreach (var area in ClientTables.Table("HeistAreas").By("Blueprint_BaseItemTypesKey")[type.Row])
            if (Roll(area, type.DropLevel, hardMode: false, random, fullyRevealed: false, invited: false) is { } blueprint)
                return item with { ItemLevel = Math.Max(item.ItemLevel, blueprint.AreaLevel), HeistBlueprint = blueprint };
        return null;
    }

    // 0x141f430c0 excludes the other game mode at HeistChestRewardTypes +0x50
    // before considering job matches and Weight. EscapeRoom is shared.
    internal static bool MatchesMode(ClientRow room, bool hardMode) =>
        room.Int("__col11") != (hardMode ? 1 : 2);

    public static HeistBlueprintState? Roll(ClientRow area, int areaLevel, bool hardMode, Random rng, bool fullyRevealed, bool invited)
    {
        var jobs = area.Ints("HeistJobsKeys").Where(j => j is >= 0 and < 255).ToArray();
        if (jobs.Length == 0) return null;
        var rewards = ClientTables.Table("HeistChestRewardTypes");
        int escape = -1;
        var rooms = new List<(int Row, int Min, int Max, int Weight, HashSet<int> Jobs)>();
        for (int row = 0; row < rewards.Count; row++)
        {
            var r = rewards[row];
            string rid = r.Text("Id") ?? "";
            if (rid == "EscapeRoom") { escape = row; continue; }
            if (!MatchesMode(r, hardMode)) continue;
            int weight = r.IntOrNull("Weight") ?? 0;
            if (weight <= 0 || row >= 128) continue;
            rooms.Add((row, r.IntOrNull("MinLevel") ?? 0, r.IntOrNull("MaxLevel") ?? 100, weight, r.Ints("HeistJobsKey").ToHashSet()));
        }
        if (escape < 0 || escape >= 128) return null;

        byte bpLevel = (byte)Math.Clamp(areaLevel, 50, 83);
        var tiers = HeistJobTiers.At(bpLevel);
        jobs = jobs.Where(tiers.ContainsKey).ToArray();
        if (jobs.Length == 0) return null;
        int wingCount = invited ? 1 : rng.Next(3, 5);
        var wings = new List<HeistWing>(wingCount);
        for (int w = 0; w < wingCount; w++)
        {
            bool revealed = fullyRevealed || w == 0;
            int jobCount = Math.Min(jobs.Length, rng.Next(2, 4));
            var pickedJobs = jobs.OrderBy(_ => rng.Next()).Take(jobCount).ToArray();
            var crew = invited ? new byte[jobCount] : null;
            var requirements = HeistJobTiers.RollWing(pickedJobs, tiers, rng, crew);
            if (requirements is null) return null;
            var allowed = rooms.Where(r => r.Min <= bpLevel && r.Max >= bpLevel && r.Jobs.Overlaps(pickedJobs)).ToArray();
            if (allowed.Length == 0) allowed = rooms.Where(r => r.Min <= bpLevel && r.Max >= bpLevel).ToArray();
            if (allowed.Length == 0) return null;

            int totalWeight = allowed.Sum(r => r.Weight);
            int roomCount = rng.Next(3, 7);
            var wingRooms = new List<HeistRoom>(roomCount + 2);
            for (int r = 0; r < roomCount; r++)
            {
                int draw = rng.Next(totalWeight);
                var selected = allowed[^1];
                foreach (var candidate in allowed)
                    if ((draw -= candidate.Weight) < 0) { selected = candidate; break; }
                wingRooms.Add(new((byte)selected.Row, fullyRevealed || revealed && r < 2));
            }
            wingRooms.Add(new((byte)escape, revealed));
            wingRooms.Add(new((byte)escape, fullyRevealed));

            wings.Add(new(
                revealed,
                requirements,
                crew ?? [.. Enumerable.Repeat((byte)0xff, jobCount)],
                wingRooms));
        }

        uint seed = (uint)rng.NextInt64(1, (long)uint.MaxValue + 1);
        return new(seed, bpLevel, 1, invited, wings);
    }
}
