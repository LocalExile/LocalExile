using ClientPathfinder = GameServer.Core.World.ClientPathfinder;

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
    public void Picks_random_repeat_targets_varied_landings_and_detours_around_pillars_only()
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
            var pick = FlickerStrike.PickRandom(monsters, (100, 100), 40, rng);
            Assert.NotNull(pick);
            seen.Add(pick.Value.Id);
        }
        Assert.Equal([1u, 2u, 3u], seen);
        Assert.Equal(1u, FlickerStrike.PickRandom([monsters[0]], (100, 100), 40, rng)?.Id);
        Assert.Null(FlickerStrike.PickRandom([monsters[3], monsters[4]], (100, 100), 40, rng));

        var landingRng = new Random(42);
        (int X, int Y) boss = (100, 100);
        int size = 3; // minDist = 4, maxDist = 6
        (int X, int Y) pos = (105, 100);
        var visited = new HashSet<(int X, int Y)>();
        for (int i = 0; i < 20; i++)
        {
            var next = FlickerStrike.PickLanding(pos, boss, size, boss, (_, _) => true, landingRng);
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
        var walled = FlickerStrike.PickLanding((95, 100), boss, size, boss, (x, _) => x < 100, landingRng);
        Assert.True(walled.X < 100);
        Assert.NotEqual((95, 100), walled);

        var corridor = FlickerStrike.PickLanding((101, 100), boss, size, boss,
            (x, y) => (x, y) is (99, 100) or (101, 100), landingRng);
        Assert.Equal((99, 100), corridor);

        var boxed = FlickerStrike.PickLanding((100, 100), boss, size, boss, (_, _) => false, landingRng);
        Assert.Equal(boss, boxed);

        // Detour pathfinding wraps around small pillars while rejecting sealed 1-cell solid walls even inside maxRange.
        const int w = 120, h = 120;
        static bool InBounds(int x, int y) => (uint)x < w && (uint)y < h;

        bool PillarOpen(int x, int y) => InBounds(x, y) && !(x is >= 59 and <= 61 && y is >= 56 and <= 64);
        var detour = ClientPathfinder.FindPath((50, 60), (70, 60), PillarOpen, w, h,
            blockers: null, moverSize: 1, minRange: 0, maxRange: 14, tolerance: -1,
            limit: ClientPathfinder.SearchLimit.Expansions1000,
            sight: (x, y) => PillarOpen(x, y) ? 1 : 0, precision: 1, out bool pillarReached);
        Assert.True(pillarReached);
        double detourLen = 0;
        for (int i = 1; i < detour.Count; i++)
            detourLen += double.Hypot(detour[i].X - detour[i - 1].X, detour[i].Y - detour[i - 1].Y);
        Assert.True(detourLen <= Math.Max(80, 40 * 2.5), $"Expected short pillar detour, got {detourLen:F1}");

        bool WallOpen(int x, int y) => InBounds(x, y) && x != 58;
        ClientPathfinder.FindPath((55, 60), (60, 60), WallOpen, w, h,
            blockers: null, moverSize: 1, minRange: 0, maxRange: 14, tolerance: -1,
            limit: ClientPathfinder.SearchLimit.Expansions1000,
            sight: (x, y) => WallOpen(x, y) ? 1 : 0, precision: 1, out bool wallReached);
        Assert.False(wallReached);
    }

    [Fact]
    public void High_attack_speed_contact_delay_and_repeat_guard_prevent_slowdown_and_self_cancel()
    {
        // At 0.06 s (~16.6 APS), AttackTiming.ContactDelay is 0 (no forced 50 ms floor).
        Assert.Equal(0, AttackTiming.ContactDelay(0.06, 0.25, 0));
        Assert.True(AttackTiming.ContactDelay(0.50, 0.25, 0) > 0.05);

        // Extending NextAttackAt by EarlyAllowance while repeats remain blocks premature held-key cancellation.
        const double now = 10.0, interval = 0.06;
        const int remaining = 2;
        double holdUntil = now + (1 + remaining) * interval + interval * AttackTiming.EarlyAllowance;
        Assert.False(AttackTiming.Ready(now + (1 + remaining) * interval - 0.001, holdUntil, interval));
        Assert.True(AttackTiming.Ready(now + (1 + remaining) * interval, holdUntil, interval));

        // On a 33 ms frame grid, repeat 1/2 rounding extends NextAttackAt past baseEnd (0.24 s); releasing the
        // temporary guard back to baseEnd once repeat 3 starts within one tick lets the next held cast queue at 0.231 s.
        const double baseEnd = 0.240;
        const double roundedRep2Guard = 0.132 + 2 * interval + interval * AttackTiming.EarlyAllowance; // 0.267 s
        Assert.False(AttackTiming.Ready(0.240, roundedRep2Guard, interval));
        Assert.True(AttackTiming.Ready(0.231, baseEnd, interval));

        // After the 4th swing finishes landing, releasing its post-contact backswing (3.5 * interval) admits a held
        // predictive cast arriving on the 0.198 s / 0.231 s tick instead of dropping it into a phantom air-swing cycle.
        const double postHitCancelEnd = 3.5 * interval; // 0.210 s
        Assert.True(AttackTiming.Ready(0.198, postHitCancelEnd, interval));
        Assert.False(AttackTiming.Ready(0.165, postHitCancelEnd, interval));
    }
}
