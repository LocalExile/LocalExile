using System.Text.Json.Serialization;
using GameServer.Core;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Whether an area has Jun's mission, and where its pieces stand: the roll over the map's master-mission stats and the
/// mission's formation, both pure in their inputs so the tests and the instance agree.
/// </summary>
public static class BetrayalPlan
{
    const string MarkerFort = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalTargetMarkerFort";
    const string MarkerRaid = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalTargetMarkerRaid";
    const string JunRaid = "Metadata/NPC/League/Betrayal/BetrayalNinjaCopRaid";
    internal const string InteriorGuard = "Metadata/Monsters/LeagueBetrayal/BetrayalSkeletonMeleeSiegeGuard";
    public const string GuardMelee1 = "Metadata/Monsters/LeagueBetrayal/BetrayalOriathBlackguardMelee1CartGuard";
    public const string GuardMelee2 = "Metadata/Monsters/LeagueBetrayal/BetrayalOriathBlackguardMelee2CartGuard";
    public const string GuardRanged = "Metadata/Monsters/LeagueBetrayal/BetrayalOriathBlackguardRangedCartGuard";

    /// <summary>The Transportation's three carts, in the frame of the first: along the line to the third, and across it
    /// (cells) [capture 1/1].</summary>
    public static readonly (double Along, double Across)[] CartOffsets = [(0.0, 0.0), (20.1, 0.5), (40.3, 0.0)];

    /// <summary>The Transportation's 11 cart guards in the same frame [capture 1/1: 4 Melee1, 4 Melee2, 3 Ranged].</summary>
    public static readonly (string Variety, double Along, double Across)[] GuardOffsets =
    [
        (GuardRanged, -39.7, -21.1), (GuardRanged, -30.6, 19.3), (GuardMelee2, -26.7, -20.5), (GuardMelee2, -20.6, 19.6),
        (GuardMelee1, -19.6, -20.6), (GuardMelee1, -10.5, 19.8), (GuardMelee1, -8.4, -21.2), (GuardRanged, 2.2, 22.5),
        (GuardMelee2, -0.9, -17.2), (GuardMelee2, 12.4, 21.7), (GuardMelee1, 9.3, -18.0),
    ];

    /// <summary>Where Jun stands in that frame (cells) [capture 1/1].</summary>
    public static readonly (double Along, double Across) JunAt = (-21.8, 45.6);

    /// <summary>The Intervention's six assassination portals by tier, in the order they were created [capture 6/6].</summary>
    public static readonly int[] SpawnerTiers = [1, 1, 2, 1, 2, 1];

    /// <summary>How far the assassination portals stand from the member, in cells [capture 6/6: 41 to 73].</summary>
    public const double SpawnerNear = 41, SpawnerFar = 73;

    /// <summary>The fewest guards that must find ground for a Transportation to stand there.</summary>
    public const int GuardsNeeded = 8;

    /// <summary>The instance's mission: the member, where it starts, Jun, and the Transportation's carts and guards or the
    /// Intervention's portals.</summary>
    public sealed record Plan(Member Member, (int X, int Y) Spot, double Angle, (int X, int Y) Jun, double JunRotation,
        double MemberRotation, IReadOnlyList<(int X, int Y)> Carts, IReadOnlyList<(string Variety, (int X, int Y) Cell)> Guards,
        IReadOnlyList<(int Tier, (int X, int Y) Cell)> Spawners)
    {
        public Job Job => Member.Job;
        public (int X, int Y)? RewardCell { get; init; }
        public int MastermindStage { get; init; }
        [JsonInclude] internal Safehouses.Raid? Raid { get; init; }
        public (int X, int Y)? ActivationCell { get; init; }
        public (int X, int Y)? CartOffset { get; init; }
        /// <summary>Where the member comes out: the first cart, or the spot.</summary>
        public (int X, int Y) MemberCell => Carts.Count > 0 ? Carts[0] : Spot;
    }

    // ---- the roll ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether the area has Jun's mission, as the other master missions roll (MapSulphite's Niko). CoreLeagues Betrayal is a
    /// row the league chances never roll (+0xa0 set, so <see cref="LeagueChances.Count"/> gives none); its row names the
    /// stats instead [data: DisableStat map_disable_missions, LeagueChanceStat map_master_mission_jun_%_chance,
    /// BaseLeagueChanceStat map_master_mission_jun_chance_+%, ForcedSpawnStat map_betrayal_league], and the area's
    /// WorldAreaLeagueChances row its base chance (2% on the Atlas maps, 0 on Ruthless's and on boss and unique maps). An area
    /// with no normal base chance is never eligible. <c>Game_LEAGUE_CHANCES=Betrayal=N</c> is a test's chance on eligible areas.
    /// </summary>
    public static bool Rolled(string areaId, IReadOnlyDictionary<uint, int> stats, bool isMap, Random rng, bool hardMode = false, int? forced = null)
    {
        int S(uint stat) => stats.GetValueOrDefault(stat);
        if (LeagueRow < 0
            || S(Stat.MapDisableMissions) != 0
            || LeagueRow < 31 && (S(Stat.MapDisableLeagues) & (1 << LeagueRow)) != 0
            || S(Stat.AtlasKeystoneNoExtraContent) != 0
            || S(Stat.MapNukeEverything) != 0
            || S(Stat.MapAreaUnderlevelled) != 0)
            return false;
        int normalChance = LeagueChances.Current.ChanceOf(areaId, LeagueRow, alternate: false).Chance;
        if (normalChance <= 0) return false;
        long chance;
        if (forced is int test) chance = test;
        else if (isMap)
        {
            // MapBetrayalLeague and MapBetrayalLeagueCrafted use map_spawn_betrayals.
            // MemoryLinesMapContainsBetrayal sets that and the CoreLeagues force stat.
            if (S(Stat.MapBetrayalLeague) > 0 || S(Stat.MapSpawnBetrayals) > 0) return true;
            int baseChance = S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0
                ? 0
                : (hardMode ? LeagueChances.Current.ChanceOf(areaId, LeagueRow, alternate: true).Chance : normalChance);
            chance = baseChance * Math.Max(0L, 100L + S(Stat.MapLeagueBaseChancePlusPctFinal)) / 100
                + S(Stat.MapLeagueContentAdditionalChancePct)
                + S(Stat.MapMasterMissionJunPctChance);
            chance = Math.Max(0L, chance) * Math.Max(0L, 100L + S(Stat.MapMasterMissionJunChancePlusPct)) / 100;
        }
        else
        {
            // Leaving after Jun explains the board sets 592 without completing the quest.
            // A guest can also finish the encounter before hearing the explanation (588 only).
            if (areaId is "2_9_3" or "2_9_5"
                && Program.ActingPlayer.Value is { } actor
                && (!actor.Character.LeagueQuestFlags.Contains(BetrayalEncounter.CampaignCompleteLeagueFlag)
                    || !actor.Character.LeagueQuestFlags.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag)))
                return true;
            chance = hardMode ? LeagueChances.Current.ChanceOf(areaId, LeagueRow, alternate: true).Chance : normalChance;
        }
        chance = Math.Clamp(chance, 0L, 100L);
        return chance >= 1 && (chance >= 100 || rng.Next(100) < chance);
    }

    /// <summary>The test chance <c>Game_LEAGUE_CHANCES</c> gives the Betrayal row, as <see cref="LeagueChances"/> reads it for
    /// the rows it rolls.</summary>
    public static int? ForcedChance(string? setting)
    {
        foreach (var entry in (setting ?? "").Split(',', StringSplitOptions.TrimEntries))
            if (entry.Split('=') is [var id, var value] && id.Equals("Betrayal", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int c))
                return c;
        return null;
    }

    public static int JobBit(Job job) => job is >= Job.Fortification and <= Job.Research ? 1 << ((int)job - 1) : 0;

    internal static Member? Pick(BetrayalBoard board, Random rng, Job? planned = null, HashSet<int>? reserved = null)
    {
        // Division leaders join field encounters as reinforcements. Only filter
        // primary targets here, so leaders still defend their own safehouses.
        var available = board.Available().Where(m => reserved?.Contains(m.Row) != true && !board.Leaders.ContainsValue(m.Row)
            && Monsters.Find(m.Variety) is { Supported: true }).ToArray();
        var eligible = available.Where(m => planned is { } job ? m.Job == job || m.Job == Job.Unassigned
            : m.Job is Job.Unassigned or Job.Transportation or Job.Intervention).ToArray();
        // With every available member in Research or Fortification, an area without a native
        // feature must still advance prison terms. Borrow an attacker as for a reinforcement.
        // Propose uses their actual division. This does not reassign them on the board.
        if (eligible.Length == 0)
            return planned == null && available.Length > 0
                ? available[rng.Next(available.Length)] with { Job = Job.Intervention } : null;
        var member = eligible[rng.Next(eligible.Length)];
        var job = planned ?? (member.Job == Job.Unassigned
            ? rng.Next(2) == 0 ? Job.Transportation : Job.Intervention
            : member.Job);
        return member with { Job = job };
    }

    internal static Plan? PlaceTerrain(Member member, ServerLevels.Level? level, Func<int, int, bool> floor)
    {
        if (level is null || member.Job is not (Job.Fortification or Job.Research)) return null;
        string marker = member.Job == Job.Fortification ? MarkerFort : MarkerRaid;
        foreach (var target in level.RoomObjects.Where(o => o.Type.Equals(marker, StringComparison.OrdinalIgnoreCase)))
        {
            if (Snap(floor, (target.X, target.Y), 5) is not { } cell) continue;
            if (member.Job == Job.Fortification)
            {
                if (Snap(floor, (target.X + 11, target.Y - 11), 10) is not { } fortJun) continue;
                // Fort rooms mark both interior and exterior siege spawns. Place the first
                // defenders at those placements without treating a marker as a monster.
                const string spawn = "Metadata/Monsters/LeagueBetrayal/FortSpawners/FortEncounterSpawnerPlacement";
                var guards = new List<(string, (int, int))>();
                foreach (var point in level.RoomObjects)
                {
                    if (!ReferenceEquals(point.SourceRoom, target.SourceRoom) || point.Type is not (spawn or spawn + "Interior")
                        || Snap(floor, (point.X, point.Y), 5) is not { } at) continue;
                    guards.Add((point.Type == spawn ? "Metadata/Monsters/LeagueBetrayal/BetrayalSkeletonRangedSiegeGuard"
                        : InteriorGuard, at));
                }
                return new(member, cell, target.Rotation, fortJun, 0, target.Rotation, [], guards, []);
            }

            var entry = level.Exits.FirstOrDefault(e => e.Feature == LaboratoryFeature && e.FeatureWorldArea >= 0 && e.Enabled && e.Target is not null);
            if (entry?.Target is not { } arrival) return null;
            var jun = level.RoomObjects.FirstOrDefault(o => o.Type.Equals(JunRaid, StringComparison.OrdinalIgnoreCase)
                && ReferenceEquals(o.SourceRoom, entry.Object.SourceRoom));
            if (Snap(floor, jun is null ? (entry.Object.X, entry.Object.Y) : (jun.X, jun.Y), 6) is not { } labJun) return null;
            return new Plan(member, cell, target.Rotation, labJun, jun?.Rotation ?? 0, target.Rotation, [], [], [])
                { ActivationCell = arrival };
        }
        return null;
    }

    // ---- the formation -------------------------------------------------------------------------------------------

    /// <summary>origin + along · u + across · v, with u = (cos a, sin a) and v = u turned a quarter.</summary>
    static (int X, int Y) Frame((int X, int Y) origin, double angle, double along, double across) =>
        ((int)Math.Round(origin.X + along * Math.Cos(angle) - across * Math.Sin(angle)),
         (int)Math.Round(origin.Y + along * Math.Sin(angle) + across * Math.Cos(angle)));

    internal static (int X, int Y)? FindCartRoute(IReadOnlyList<(int X, int Y)> carts, double angle, Func<int, int, bool> floor)
    {
        if (carts.Count == 0) return null;
        bool Clear(int dx, int dy)
        {
            for (int i = 0; i < carts.Count; i++)
                if (!floor(carts[i].X + dx, carts[i].Y + dy)) return false;
            return true;
        }

        int clear = 0;
        for (int distance = 1; distance <= 100; distance++)
        {
            var delta = Frame((0, 0), angle, distance, 0);
            if (!Clear(delta.X, delta.Y)) break;
            clear = distance;
        }
        // MoveTo follows the integer endpoint, which can cross different cells from the original angle.
        for (; clear >= 30; clear--)
        {
            var delta = Frame((0, 0), angle, clear, 0);
            int steps = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
            int step = 1;
            for (; step < steps; step++)
                if (!Clear((int)Math.Round((double)delta.X * step / steps), (int)Math.Round((double)delta.Y * step / steps)))
                    break;
            if (step == steps) return delta;
        }
        return null;
    }

    /// <summary>A cart faces down the line, away from the first cart.</summary>
    public static double CartRotation(double angle) => Math.Atan2(-Math.Cos(angle), Math.Sin(angle)) % Math.Tau;

    /// <summary>The nearest floor cell to <paramref name="cell"/> within a square of <paramref name="r"/>, or null.</summary>
    internal static (int X, int Y)? Snap(Func<int, int, bool> floor, (int X, int Y) cell, int r)
    {
        if (floor(cell.X, cell.Y)) return cell;
        (int X, int Y)? best = null;
        int bestDistance = int.MaxValue;
        for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
            {
                int d = dx * dx + dy * dy;
                if (d < bestDistance && floor(cell.X + dx, cell.Y + dy)) (best, bestDistance) = ((cell.X + dx, cell.Y + dy), d);
            }
        return best;
    }

    /// <summary>
    /// The mission of <paramref name="member"/> at <paramref name="spot"/>, or null when it does not fit there: Jun needs
    /// ground within 6 cells of his place; a Transportation needs its three carts on ground and at least
    /// <see cref="GuardsNeeded"/> of its guards within 4 cells of theirs; an Intervention's portals stand on ground around
    /// the member. <paramref name="floor"/> is the area's walk map (false outside it). The draws are <paramref name="rng"/>'s,
    /// a few angles before giving up.
    /// </summary>
    public static Plan? Place(Member member, (int X, int Y) spot, Func<int, int, bool> floor, Random rng) =>
        Place(member, spot, floor, rng, 0, requireStraight: true);

    internal static Plan? Place(Member member, (int X, int Y) spot, Func<int, int, bool> floor, Random rng, int level,
        bool requireStraight = false)
    {
        if (member.Job is Job.Fortification or Job.Research) return null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            if (Snap(floor, Frame(spot, angle, JunAt.Along, JunAt.Across), 6) is not { } jun) continue;
            List<(int X, int Y)> carts = [];
            List<(string Variety, (int X, int Y) Cell)> guards = [];
            List<(int Tier, (int X, int Y) Cell)> spawners = [];
            (int X, int Y)? route = null;
            if (member.Job == Job.Transportation)
            {
                carts = [.. CartOffsets.Select(o => Frame(spot, angle, o.Along, o.Across))];
                if (!carts.All(c => floor(c.X, c.Y))) continue;
                // A bent path may still work when the straight fallback does not.
                route = FindCartRoute(carts, angle, floor);
                if (route == null && requireStraight) continue;
                foreach (var (variety, along, across) in GuardOffsets)
                    if (Snap(floor, Frame(spot, angle, along, across), 4) is { } cell) guards.Add((variety, cell));
                if (guards.Count < GuardsNeeded) continue;
            }
            else if (member.Job == Job.Intervention)
                foreach (int tier in SpawnerTiers)
                {
                    var group = BetrayalSpawners.Placement(tier == 1 ? BetrayalWire.SpawnerTier1 : BetrayalWire.SpawnerTier2, level);
                    if (group != null && spawners.Count(p => p.Tier == tier) >= group.Count) continue;
                    for (int tries = 0; tries < 24; tries++)
                    {
                        double a = rng.NextDouble() * Math.Tau, r = SpawnerNear + rng.NextDouble() * (SpawnerFar - SpawnerNear);
                        var cell = ((int)Math.Round(spot.X + r * Math.Cos(a)), (int)Math.Round(spot.Y + r * Math.Sin(a)));
                        if (!floor(cell.Item1, cell.Item2)) continue;
                        spawners.Add((tier, cell));
                        break;
                    }
                }
            double junRotation = rng.NextDouble() * Math.Tau;
            double memberRotation = member.Job == Job.Transportation ? CartRotation(angle) : rng.NextDouble() * Math.Tau;
            return new Plan(member, spot, angle, jun, junRotation, memberRotation, carts, guards, spawners) { CartOffset = route };
        }
        return null;
    }
}
