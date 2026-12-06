namespace GameServer.Gateway.Tests;

// Flicker Strike goes to the clicked monster when it is in range, else to the monster in range nearest to the aimed
// point (the client's 0x141a5fa50), hostile ones only; in range is 40 cells × (1 + teleport range %) from the player, less
// the size.
public sealed class FlickerStrikeTests
{
    [Fact]
    public void Picks_the_clicked_monster_in_range_else_the_nearest_to_the_aim()
    {
        Assert.Equal(40, FlickerStrike.Range(0, false));
        Assert.Equal(50, FlickerStrike.Range(25, false));
        Assert.Equal(60, FlickerStrike.Range(0, true));
        (uint, (int, int), int, bool)[] monsters = [(1, (130, 100), 0, true), (2, (120, 100), 0, true), (3, (145, 100), 6, true),
            (4, (150, 100), 0, true), (5, (119, 100), 0, false)];
        Assert.Equal(1u, FlickerStrike.Pick(monsters, (100, 100), (121, 100), 40, clicked: 1)?.Id);
        // 4 is out of range (50 cells); 3 is 45 cells off but its size brings it to 39.
        Assert.Equal(3u, FlickerStrike.Pick(monsters, (100, 100), (150, 100), 40, clicked: 4)?.Id);
        Assert.Equal(2u, FlickerStrike.Pick(monsters, (100, 100), (118, 100), 40)?.Id);
        Assert.Null(FlickerStrike.Pick(monsters, (0, 0), (0, 0), 40));
        // A friendly monster is never a destination, clicked or nearest the aim.
        Assert.Equal(2u, FlickerStrike.Pick(monsters, (100, 100), (119, 100), 40, clicked: 5)?.Id);
        Assert.Null(FlickerStrike.Pick([monsters[4]], (100, 100), (119, 100), 40));
    }

    [Fact]
    public void Picks_random_repeat_targets_varied_landings_and_line_of_sight()
    {
        (uint, (int, int), int, bool)[] monsters =
        [
            (1, (115, 100), 0, true),
            (2, (125, 100), 0, true),
            (3, (145, 100), 6, true),   // in range via size
            (4, (160, 100), 0, true),   // out of range
            (5, (105, 100), 0, false),  // friendly
        ];
        var rng = new Random(12345);
        var seen = new HashSet<uint>();
        for (int i = 0; i < 60; i++)
        {
            var pick = Game.PickRandomFlickerTarget(monsters, (100, 100), 40, rng);
            Assert.NotNull(pick);
            seen.Add(pick.Value.Id);
        }
        Assert.Equal([1u, 2u, 3u], seen);
        Assert.Equal(1u, Game.PickRandomFlickerTarget([monsters[0]], (100, 100), 40, rng)?.Id);
        Assert.Null(Game.PickRandomFlickerTarget([monsters[3], monsters[4]], (100, 100), 40, rng));

        var landingRng = new Random(42);
        (int X, int Y) boss = (100, 100);
        int size = 3; // minDist = 4, maxDist = 6
        Assert.Equal(6, Game.FlickerLandingOuterRadius(size));
        (int X, int Y) pos = (105, 100);
        var visited = new HashSet<(int X, int Y)>();
        for (int i = 0; i < 20; i++)
        {
            var next = Game.PickFlickerLanding(pos, boss, size, boss, (_, _) => true, landingRng);
            Assert.NotEqual(boss, next);
            Assert.NotEqual(pos, next);
            int dSq = (next.X - boss.X) * (next.X - boss.X) + (next.Y - boss.Y) * (next.Y - boss.Y);
            Assert.InRange(dSq, 16, 36);
            int stepSq = (next.X - pos.X) * (next.X - pos.X) + (next.Y - pos.Y) * (next.Y - pos.Y);
            Assert.True(stepSq >= 16, $"Expected repeat landing to jump around boss, got {pos} -> {next}");
            visited.Add(next);
            pos = next;
        }
        Assert.True(visited.Count >= 10, $"Expected varied positions around boss, got {visited.Count}");

        // Wall filter, tight corridor fallback, and completely boxed-in fallback.
        var walled = Game.PickFlickerLanding((95, 100), boss, size, boss, (x, _) => x < 100, landingRng);
        Assert.True(walled.X < 100);
        Assert.NotEqual((95, 100), walled);

        var corridor = Game.PickFlickerLanding((101, 100), boss, size, boss,
            (x, y) => (x, y) is (99, 100) or (101, 100), landingRng);
        Assert.Equal((99, 100), corridor);

        var boxed = Game.PickFlickerLanding((100, 100), boss, size, boss, (_, _) => false, landingRng);
        Assert.Equal(boss, boxed);

        // Allocation-free line-of-sight helper checks intermediate cells and endpoints against threshold 1.
        Assert.True(Game.FlickerHasSight((50, 60), (56, 60), (_, _) => 1));
        Assert.False(Game.FlickerHasSight((50, 60), (56, 60), (x, _) => x == 53 ? 0 : 1));
        Assert.False(Game.FlickerHasSight((50, 60), (56, 60), (x, _) => x == 56 ? 0 : 1));
    }

    [Fact]
    public void Detours_around_pillars_rejects_sealed_walls_and_caps_detour_searches()
    {
        const int w = 120, h = 120;
        static bool InBounds(int x, int y) => (uint)x < w && (uint)y < h;

        bool PillarOpen(int x, int y) => InBounds(x, y) && !(x is >= 59 and <= 61 && y is >= 56 and <= 64);
        Assert.True(Game.TryFlickerDetour((50, 60), (70, 60), PillarOpen, (x, y) => PillarOpen(x, y) ? 1 : 0,
            w, h, maxRange: 14, teleportRange: 40, out var pillarEnd));
        Assert.NotNull(pillarEnd);

        bool WallOpen(int x, int y) => InBounds(x, y) && x != 58;
        Assert.False(Game.TryFlickerDetour((55, 60), (60, 60), WallOpen, (x, y) => WallOpen(x, y) ? 1 : 0,
            w, h, maxRange: 14, teleportRange: 40, out var wallEnd));
        Assert.Null(wallEnd);

        // Initial cast caps failed detour searches at FlickerMaxDetourSearches while still falling through to direct sight.
        static List<(uint Id, (int X, int Y) At, int Size, bool Hostile)> WalledPack(bool includeDirect)
        {
            var list = new List<(uint, (int, int), int, bool)>
            {
                (1, (60, 58), 0, true), (2, (60, 59), 0, true), (3, (60, 60), 0, true),
                (4, (60, 61), 0, true), (5, (60, 62), 0, true),
            };
            if (includeDirect) list.Add((6, (40, 60), 0, true));
            return list;
        }

        int detourCalls = 0;
        (int X, int Y)? ResolveWall(uint id, (int X, int Y) at, ref int budget)
        {
            if (Game.FlickerHasSight((55, 60), at, (x, y) => WallOpen(x, y) ? 1 : 0)) return (at.X + 2, at.Y);
            if (budget <= 0) return null;
            budget--;
            detourCalls++;
            return Game.TryFlickerDetour((55, 60), at, WallOpen, (x, y) => WallOpen(x, y) ? 1 : 0,
                w, h, maxRange: 14, teleportRange: 40, out var end) ? end : null;
        }

        var initial = Game.SelectFlickerCandidate(WalledPack(includeDirect: true), (55, 60), (60, 60), 40,
            clicked: 3, randomTarget: false, new Random(7), ResolveWall, out int initialBlocked);
        Assert.Equal(6u, initial?.Id);
        Assert.Equal(5, initialBlocked);
        Assert.Equal(Game.FlickerMaxDetourSearches, detourCalls);

        // Multistrike repeat prefers direct-sight targets with zero A* calls, and caps deferred detours when all are blocked.
        detourCalls = 0;
        var repeatDirect = Game.SelectFlickerCandidate(WalledPack(includeDirect: true), (55, 60), (60, 60), 40,
            clicked: 0, randomTarget: true, new Random(7), ResolveWall, out _);
        Assert.Equal(6u, repeatDirect?.Id);
        Assert.Equal(0, detourCalls);

        detourCalls = 0;
        var repeatBlocked = Game.SelectFlickerCandidate(WalledPack(includeDirect: false), (55, 60), (60, 60), 40,
            clicked: 0, randomTarget: true, new Random(7), ResolveWall, out int repeatBlockedCount);
        Assert.Null(repeatBlocked);
        Assert.Equal(5, repeatBlockedCount);
        Assert.Equal(Game.FlickerMaxDetourSearches, detourCalls);

        detourCalls = 0;
        var pillarOnly = new List<(uint, (int, int), int, bool)> { (10, (70, 60), 0, true) };
        var repeatPillar = Game.SelectFlickerCandidate(pillarOnly, (50, 60), (70, 60), 40,
            clicked: 0, randomTarget: true, new Random(7), (uint _, (int X, int Y) at, ref int budget) =>
            {
                if (budget <= 0) return null;
                budget--;
                detourCalls++;
                return Game.TryFlickerDetour((50, 60), at, PillarOpen, (x, y) => PillarOpen(x, y) ? 1 : 0,
                    w, h, maxRange: 14, teleportRange: 40, out var end) ? end : null;
            }, out _);
        Assert.Equal(10u, repeatPillar?.Id);
        Assert.Equal(1, detourCalls);
    }
}
