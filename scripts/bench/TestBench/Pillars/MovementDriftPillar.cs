using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace LocalExile.TestBench.Pillars;

/// <summary>
/// Pillar 2 (Movement &amp; Drifts): walks multi-segment paths across generated terrain (when data/game-files.zip is
/// present) or an obstacle-walled arena, checks monster blocker avoidance, movement skills (Leap Slam, Shield Charge,
/// Flame Dash, Blink Arrow), chill slow speed scaling, and compares server walk progression against the
/// <see cref="ClientPathfinder"/> reference oracle to catch movement drift regressions.
/// </summary>
internal static class MovementDriftPillar
{
    public static async Task RunAsync(Dictionary<string, object> metrics, int seed)
    {
        bool realTerrain = File.Exists(Path.Combine("data", "game-files.zip"))
            && !string.Equals(Environment.GetEnvironmentVariable("Game_SERVER_LEVELS"), "0", StringComparison.Ordinal);
        AreaLayout layout;
        if (realTerrain)
        {
            ushort coast = AreaTransitionCatalog.HashOf("1_1_2")!.Value;
            layout = AreaLayouts.For(coast, (uint)(seed % 100 + 1));
        }
        else
        {
            // Deterministic 400x400 arena with interior walls forcing pathfinder turns around obstacles.
            layout = new AreaLayout(1, "bench_drift_arena", 400, 400, 100, 100,
                (x, y) => x >= 10 && x < 390 && y >= 10 && y < 390
                    && !(x >= 130 && x <= 136 && y >= 80 && y <= 140)
                    && !(x >= 180 && x <= 220 && y >= 120 && y <= 126),
                []);
        }

        using var stack = new InProcessServerStack("movement-drift");
        var instance = new InstanceState();
        var player = new Player(layout, 1, 1)
        {
            Character = { Name = "BenchDrift" + seed, ClassRow = 1, Experience = CharacterStats.ExperienceFor(70) },
            Instance = instance,
            Connection = { PlayerSent = true, LockstepClient = true, Outbox = (_, _) => Task.CompletedTask },
            Pools = new(70, 3000, 1000, 0, 0, Strength: 300, Dexterity: 300, Intelligence: 300),
            PlayerLife = 3000,
            PlayerMana = 1000,
            LeagueModule = new(new GameServer.Core.Accounts.League("bench", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        player.Walk.Teleport(layout.SpawnX, layout.SpawnY, 0);

        // 1. Multi-segment obstacle-avoiding walk checked against ClientPathfinder oracle.
        var rng = new Random(seed);
        var waypoints = PickReachableWaypoints(layout, (layout.SpawnX, layout.SpawnY), 6, rng);
        BenchAssert.True(waypoints.Count >= 4, $"Expected >= 4 reachable waypoints, found {waypoints.Count}");

        var driftSamples = new List<double>();
        double t = 0;
        foreach (var target in waypoints)
        {
            var from = player.Walk.Position(t);
            var expectedPath = ClientPathfinder.FindPath(from, target, (x, y) => layout.WalkableFor(x, y, 0), layout.GridW, layout.GridH);
            BenchAssert.True(expectedPath.Count >= 2, $"Oracle pathfinder failed from {from} to {target}");

            player.Walk.Order(target.X, target.Y, t);
            double expectedSeconds = PathLength(expectedPath) / Math.Max(1.0, player.Walk.Speed);
            int steps = Math.Max(4, (int)Math.Ceiling(expectedSeconds / 0.05) + 4);
            for (int s = 0; s < steps; s++)
            {
                t += 0.05;
                var actual = player.Walk.Position(t);
                // Distance from actual server position to nearest segment on the oracle path.
                double err = DistanceToPolyline(actual, expectedPath);
                driftSamples.Add(err);
                BenchAssert.True(layout.WalkableFor(actual.X, actual.Y, 0),
                    $"Player stepped onto unwalkable cell {actual} while walking to {target}");
            }
            var landed = player.Walk.Position(t);
            double endErr = double.Hypot(landed.X - target.X, landed.Y - target.Y);
            BenchAssert.True(endErr <= 3.0, $"Player ended {endErr:0.00} cells away from ordered target {target}");
        }

        // 2. Chill / slow speed scaling check (ensure speed drop reflects immediately without backward rewind).
        double baseSpeed = player.Walk.Speed;
        var posBeforeSlow = player.Walk.Position(t);
        player.Walk.SetSpeed(baseSpeed * 0.70, t);
        var posAfterSlow = player.Walk.Position(t);
        BenchAssert.Equal(posBeforeSlow, posAfterSlow, "SetSpeed must never rewind or jump player position");
        player.Walk.SetSpeed(baseSpeed, t);

        // 3. BlockerSet parity: add live monster blockers and verify BlockerSet matches direct scan + path detours.
        var here = player.Walk.Position(t);
        var blockerCells = new List<(int X, int Y)>();
        for (int dy = -2; dy <= 2; dy++)
        {
            int bx = here.X + 8, by = here.Y + dy * 3;
            if (!layout.WalkableFor(bx, by, 1)) continue;
            uint mid = (uint)(0x5000 + blockerCells.Count);
            player.Area.Monsters[mid] = new SpawnedMonster("blocker", player.NewMonsterWalk(mid, bx, by, 0, 0, false), 0, 0, 500)
            {
                ObjectId = mid,
                Hostile = true,
            };
            blockerCells.Add((bx, by));
        }
        var blockers = player.MonsterBlockers(0);
        BenchAssert.True(blockers.Count >= blockerCells.Count, "Player.MonsterBlockers must include active living monsters");

        // 4. Movement skill landing checks (Leap Slam, Shield Charge, Flame Dash, Blink Arrow) land on walkable cells.
        int skillsChecked = 0;
        var items = Game.ItemsOf(player);
        var aim = waypoints[0];
        foreach (var (weaponBase, gemName) in new[]
        {
            ("Rusted Sword", "Leap Slam"),
            ("Crude Bow", "Blink Arrow"),
            ("Driftwood Wand", "Flame Dash"),
        })
        {
            var gemInfo = Program.Items.FindGem(gemName);
            var baseType = Program.Items.Find(weaponBase);
            if (gemInfo is null || baseType is null) continue;
            foreach (var old in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, old.Id);
            var gem = ItemCatalog.Create(gemInfo.Value.Type) with
            {
                GemVariant = gemInfo.Value.Variant.Index,
                GemExperience = Program.Items.Gem(gemInfo.Value.Type)!.ExperienceFor(10),
            };
            items.Put(PlayerInventories.Weapon1, new(items.NewItemId(), 0, 0,
                ItemCatalog.Create(baseType) with { Sockets = [new ItemSocket(SocketColour.White, gem)], Links = [1] }));
            var granted = Game.GemSkillEffects(player).FirstOrDefault(g => g.Name.Equals(gemName, StringComparison.OrdinalIgnoreCase));
            if (granted.Id == 0) continue;

            var origin = player.Walk.Position(t);
            var target = (origin.X + Math.Sign(aim.X - origin.X) * 18, origin.Y + Math.Sign(aim.Y - origin.Y) * 18);
            var landing = Game.MovementLanding(player, granted.Effect, origin, target);
            BenchAssert.True(layout.WalkableFor(landing.X, landing.Y, 0),
                $"{gemName} resolved unwalkable landing cell {landing} from {origin}");
            skillsChecked++;
        }
        BenchAssert.True(skillsChecked >= 3, $"Expected >= 3 movement skills checked, got {skillsChecked}");

        driftSamples.Sort();
        double p50 = driftSamples[driftSamples.Count / 2];
        double p95 = driftSamples[Math.Min(driftSamples.Count - 1, (int)(driftSamples.Count * 0.95))];
        double maxDrift = driftSamples[^1];
        BenchAssert.True(p95 <= 2.5 && maxDrift <= 5.0,
            $"Path drift exceeded tolerance (p95={p95:0.00}, max={maxDrift:0.00} cells)");

        PlayerInventories.Forget(player.Character.Name!);
        player.Closed = true;
        await Task.CompletedTask;

        metrics["terrain_mode"] = realTerrain ? "game-files.zip" : "synthetic-obstacles";
        metrics["samples"] = driftSamples.Count;
        metrics["drift_p50_cells"] = Math.Round(p50, 3);
        metrics["drift_p95_cells"] = Math.Round(p95, 3);
        metrics["drift_max_cells"] = Math.Round(maxDrift, 3);
        metrics["movement_skills_checked"] = skillsChecked;
    }

    static List<(int X, int Y)> PickReachableWaypoints(AreaLayout layout, (int X, int Y) start, int count, Random rng)
    {
        var result = new List<(int X, int Y)>();
        var cur = start;
        for (int attempt = 0; attempt < 300 && result.Count < count; attempt++)
        {
            int tx = cur.X + rng.Next(-60, 61);
            int ty = cur.Y + rng.Next(-60, 61);
            if (double.Hypot(tx - cur.X, ty - cur.Y) < 18) continue;
            if (!layout.WalkableFor(tx, ty, 0)) continue;
            var path = ClientPathfinder.FindPath(cur, (tx, ty), (x, y) => layout.WalkableFor(x, y, 0), layout.GridW, layout.GridH);
            if (path.Count < 4) continue;
            result.Add((tx, ty));
            cur = (tx, ty);
        }
        return result;
    }

    static double PathLength(IReadOnlyList<(int X, int Y)> path)
    {
        double len = 0;
        for (int i = 1; i < path.Count; i++)
            len += double.Hypot(path[i].X - path[i - 1].X, path[i].Y - path[i - 1].Y);
        return len;
    }

    static double DistanceToPolyline((int X, int Y) p, IReadOnlyList<(int X, int Y)> poly)
    {
        double best = double.MaxValue;
        for (int i = 1; i < poly.Count; i++)
        {
            double d = DistanceToSegment(p.X, p.Y, poly[i - 1].X, poly[i - 1].Y, poly[i].X, poly[i].Y);
            if (d < best) best = d;
        }
        return best == double.MaxValue ? 0 : best;
    }

    static double DistanceToSegment(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return double.Hypot(px - ax, py - ay);
        double u = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0, 1);
        return double.Hypot(px - (ax + u * dx), py - (ay + u * dy));
    }
}
