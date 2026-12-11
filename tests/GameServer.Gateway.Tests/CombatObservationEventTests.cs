using GameServer.Core.Accounts;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Framework dispatch invariants for <see cref="GameEvents.MonsterHitDealt"/> and
/// <see cref="GameEvents.MonsterDamageOverTime"/> (fault isolation, league scoping, zero-value suppression, and zero allocation).</summary>
public sealed class CombatObservationEventTests
{
    [Fact]
    public void MonsterDamageObservationEventsIsolateFailuresSuppressEmptyTicksAndAllocateNothing()
    {
        const string badOwner = "test-combat-obs-bad";
        const string goodOwner = "test-combat-obs-good";
        const string otherOwner = "test-combat-obs-other";
        const string counterOwner = "test-combat-obs-counter";
        var league = new LeagueRuntime(
            new League(LeagueCatalog.Standard, LeagueCatalog.Standard, false, false),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { badOwner, goodOwner, counterOwner });
        var player = new Player(new(1, "HookCheck", 1000, 1000, 100, 100, null, []), 1, 1) { LeagueModule = league };
        var target = new SpawnedMonster("zombie@1", new PlayerWalk(100, 100, 1), 40, 10, 500) { ObjectId = 42 };
        var hits = new List<MonsterHitDealt>(4);
        var dots = new List<MonsterDamageOverTime>(4);
        int otherCalls = 0, hitCount = 0, dotCount = 0;

        // Warm up idle fast path, then verify zero allocation with no subscribers.
        var sampleHit = new MonsterHitDealt(player, 42, target, 250, 200, 50, 100, 75, 0, 50, 25,
            Critical: true, DirectPlayerHit: true, KillingBlow: false, Reflected: false, Now: 1.5);
        var sampleDot = new MonsterDamageOverTime(player, 42, target, DamageType.Fire, 80, 60, 20,
            KillingBlow: false, Now: 2.0);
        GameEvents.RunMonsterHitDealt(in sampleHit);
        GameEvents.RunMonsterDamageOverTime(in sampleDot);
        long idleBefore = GC.GetAllocatedBytesForCurrentThread();
        GameEvents.RunMonsterHitDealt(in sampleHit);
        GameEvents.RunMonsterDamageOverTime(in sampleDot);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - idleBefore);

        try
        {
            using (GameEvents.MonsterHitDealt.Add(badOwner, _ => throw new InvalidOperationException("boom")))
            using (GameEvents.MonsterHitDealt.Add(otherOwner, _ => otherCalls++))
            using (GameEvents.MonsterHitDealt.Add(goodOwner, hits.Add))
            using (GameEvents.MonsterDamageOverTime.Add(badOwner, _ => throw new InvalidOperationException("boom")))
            using (GameEvents.MonsterDamageOverTime.Add(otherOwner, _ => otherCalls++))
            using (GameEvents.MonsterDamageOverTime.Add(goodOwner, dots.Add))
            {
                // Completely empty events (no damage and no resource loss) are suppressed.
                var emptyHit = new MonsterHitDealt(player, 42, target, 0, 0, 0, 0, 0, 0, 0, 0,
                    false, true, false, false, 1.0);
                var emptyDot = new MonsterDamageOverTime(player, 42, target, DamageType.Chaos, 0, 0, 0, false, 1.0);
                GameEvents.RunMonsterHitDealt(in emptyHit);
                GameEvents.RunMonsterDamageOverTime(in emptyDot);
                Assert.Empty(hits);
                Assert.Empty(dots);

                // A throwing subscriber does not stop subsequent subscribers; unlisted owners are skipped.
                GameEvents.RunMonsterHitDealt(in sampleHit);
                GameEvents.RunMonsterDamageOverTime(in sampleDot);
                Assert.Single(hits, sampleHit);
                Assert.Single(dots, sampleDot);
                Assert.Equal(0, otherCalls);

                // A 0-damage cull (LifeLost > 0) still fires.
                var cullHit = new MonsterHitDealt(player, 42, target, 0, 45, 0, 0, 0, 0, 0, 0,
                    false, true, KillingBlow: true, false, 2.5);
                GameEvents.RunMonsterHitDealt(in cullHit);
                Assert.Equal(2, hits.Count);
                Assert.True(hits[1].KillingBlow);
            }

            // Active non-throwing subscriber path allocates zero bytes per dispatch.
            using (GameEvents.MonsterHitDealt.Add(counterOwner, _ => hitCount++))
            using (GameEvents.MonsterDamageOverTime.Add(counterOwner, _ => dotCount++))
            {
                GameEvents.RunMonsterHitDealt(in sampleHit);
                GameEvents.RunMonsterDamageOverTime(in sampleDot);
                long activeBefore = GC.GetAllocatedBytesForCurrentThread();
                GameEvents.RunMonsterHitDealt(in sampleHit);
                GameEvents.RunMonsterDamageOverTime(in sampleDot);
                Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - activeBefore);
                Assert.Equal(2, hitCount);
                Assert.Equal(2, dotCount);
            }
        }
        finally
        {
            GameEventOwners.Release(badOwner, GameEventOwners.ModuleRank);
            GameEventOwners.Release(goodOwner, GameEventOwners.ModuleRank);
            GameEventOwners.Release(otherOwner, GameEventOwners.ModuleRank);
            GameEventOwners.Release(counterOwner, GameEventOwners.ModuleRank);
        }

        Assert.False(GameEvents.MonsterHitDealt.Any);
        Assert.False(GameEvents.MonsterDamageOverTime.Any);
    }
}
