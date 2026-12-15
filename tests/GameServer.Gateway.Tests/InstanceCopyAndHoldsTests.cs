using System.Collections;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Verifies instance holds (Auth registry and Gateway store) and instance area copying.</summary>
public sealed class InstanceCopyAndHoldsTests
{
    const ushort Town = 0x235c, Coast = 0x7ad2;

    sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    sealed class ThrowingStatsDictionary : IReadOnlyDictionary<uint, int>
    {
        public int Count => 1;
        public IEnumerable<uint> Keys => [1u];
        public IEnumerable<int> Values => [1];
        public int this[uint key] => throw new InvalidOperationException("extra stats mutated");
        public bool ContainsKey(uint key) => key == 1u;
        public bool TryGetValue(uint key, out int value) { value = 0; return false; }
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() => throw new InvalidOperationException("extra stats mutated");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void InstanceRegistryAndStore_HoldChainsAndConcurrentPrepareKeepSourceAlive()
    {
        var clock = new FakeClock();
        var lifetime = TimeSpan.FromMinutes(6);
        var reg = new InstanceRegistry(clock) { Lifetime = lifetime };

        // Original 6-argument EnterNew signature stays callable for compiled consumers.
        var plain = reg.EnterNew(Coast, "A", seed: 7);
        Assert.Equal(0ul, plain.Holds);
        Assert.Equal(7u, plain.Seed);

        var town = reg.EnterNew(Town, "A");
        // Towns are never held and never hold another instance; cross-league holds are refused.
        Assert.Equal(0ul, reg.EnterNew(Coast, "A", league: null, solo: false, soloIdentity: null, seed: 0, holds: town.Id).Holds);
        Assert.Equal(0ul, reg.EnterNew(Town, "A", league: null, solo: false, soloIdentity: null, seed: 0, holds: plain.Id).Holds);
        Assert.Equal(0ul, reg.EnterNew(Coast, "B", league: "Hardcore", solo: false, soloIdentity: null, seed: 0, holds: plain.Id).Holds);

        // Chain: plain <- mid <- leaf (singlePlayer + holds).
        var mid = reg.EnterNew(Coast, "A", league: null, solo: false, soloIdentity: null, seed: 7, holds: plain.Id);
        var leaf = reg.EnterNew(Coast, "A", league: null, solo: false, soloIdentity: null, seed: 7, singlePlayer: true, holds: mid.Id);
        Assert.Equal(plain.Id, mid.Holds);
        Assert.Equal(mid.Id, leaf.Holds);
        Assert.True(leaf.SinglePlayer);
        Assert.Null(reg.EnterExisting(leaf.Id, "Guest", league: null, solo: false, expectedArea: Coast, soloIdentity: null, party: null, checkVisibility: false, out bool atCapacity));
        Assert.True(atCapacity);

        // After 10 minutes (> lifetime), plain and mid survive because occupied leaf transitively holds them.
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.True(reg.Exists(plain.Id, Coast));
        Assert.True(reg.Exists(mid.Id, Coast));
        Assert.Equal(lifetime, reg.TimeLeft(plain));
        Assert.Equal(lifetime, reg.TimeLeft(mid));

        // Once leaf empties, all three share leaf's remaining lifetime and expire together after 6 minutes.
        reg.Leave(leaf.Id, "A");
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.Equal(TimeSpan.FromMinutes(1), reg.TimeLeft(plain));
        Assert.Equal(TimeSpan.FromMinutes(1), reg.TimeLeft(mid));
        Assert.Equal(TimeSpan.FromMinutes(1), reg.TimeLeft(leaf));
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.False(reg.Exists(plain.Id, Coast));
        Assert.False(reg.Exists(mid.Id, Coast));
        Assert.False(reg.Exists(leaf.Id, Coast));

        // Gateway InstanceStore: concurrent Prepare without holds followed by holding Prepare attaches the hold,
        // refuses cycles, preserves the held source past its own expiry, and evicts both once the holder expires.
        var store = new InstanceStore(clock, lifetime);
        long created = clock.Now.ToUnixTimeMilliseconds();
        var source = store.Enter(1, created);
        store.Leave(source);

        var holder = store.Prepare(2, created, soloOwner: null);
        Assert.Null(holder.Holds);
        var sameHolder = store.Prepare(2, created, soloOwner: null, holds: source);
        Assert.Same(holder, sameHolder);
        Assert.Same(source, holder.Holds);

        // Cycle attempt (source holding holder) must be ignored.
        Assert.Same(source, store.Prepare(1, created, soloOwner: null, holds: holder));
        Assert.Null(source.Holds);

        Assert.Same(holder, store.Enter(2, created));
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.Equal(0, store.Prune());
        Assert.Same(source, store.Find(1, created));

        store.Leave(holder);
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.Equal(0, store.Prune());
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(2, store.Prune());
        Assert.Null(store.Find(1, created));
        Assert.Null(store.Find(2, created));
    }

    [Fact]
    public void InstanceCopy_CopyAreaFromIsolatesLevelStatsAndRejectsThrowingExtrasCleanly()
    {
        var clock = new FakeClock();
        var store = new InstanceStore(clock, TimeSpan.FromMinutes(6));
        long created = clock.Now.ToUnixTimeMilliseconds();
        var source = store.Prepare(1, created);
        var uncomposedTarget = store.Prepare(2, created);

        // Uncomposed source and self-copy both fail cleanly.
        Assert.False(uncomposedTarget.CopyAreaFrom(source));
        Assert.False(source.CopyAreaFrom(source));

        IReadOnlyDictionary<uint, int> baseStats = new Dictionary<uint, int> { [10u] = 50, [20u] = 5 };
        IReadOnlyDictionary<uint, int> displayStats = new Dictionary<uint, int> { [10u] = 50 };
        IReadOnlyList<(ushort Plugin, byte[] State)> plugins = [(3, [1, 2])];
        source.AreaStats(() => baseStats);
        source.AreaDisplayStats(() => displayStats);
        source.LeagueCategory(() => 7);
        source.TerrainPluginStates(() => plugins);

        // A throwing ExtraStats enumerator must not leave destination fields partially initialized.
        Assert.Throws<InvalidOperationException>(() => uncomposedTarget.CopyAreaFrom(source, new ThrowingStatsDictionary()));
        Assert.Null(uncomposedTarget.KeptAreaStats);
        var fallback = new Dictionary<uint, int> { [1u] = 1 };
        Assert.Same(fallback, uncomposedTarget.LevelStats(fallback));

        // Subsequent valid copy succeeds: area stats include extras, LevelStats excludes them, and composed values reuse source.
        Assert.True(uncomposedTarget.CopyAreaFrom(source, new Dictionary<uint, int> { [20u] = 3, [99u] = 1 }));
        Assert.Equal(50, uncomposedTarget.KeptAreaStats![10u]);
        Assert.Equal(8, uncomposedTarget.KeptAreaStats[20u]);
        Assert.Equal(1, uncomposedTarget.KeptAreaStats[99u]);
        var levelStats = uncomposedTarget.LevelStats(uncomposedTarget.KeptAreaStats);
        Assert.Equal(50, levelStats[10u]);
        Assert.Equal(5, levelStats[20u]);
        Assert.False(levelStats.ContainsKey(99u));
        Assert.Equal(50, uncomposedTarget.AreaDisplayStats(() => new Dictionary<uint, int>())[10u]);
        Assert.Equal(7, uncomposedTarget.LeagueCategory(() => 99));
        Assert.Single(uncomposedTarget.TerrainPluginStates(() => []));

        // Already-composed destination refuses a second copy; a copy-of-copy starts from source's base level stats.
        Assert.False(uncomposedTarget.CopyAreaFrom(source));
        var copyOfCopy = store.Prepare(3, created);
        Assert.True(copyOfCopy.CopyAreaFrom(uncomposedTarget, new Dictionary<uint, int> { [100u] = 4 }));
        Assert.Equal(5, copyOfCopy.KeptAreaStats![20u]);
        Assert.False(copyOfCopy.KeptAreaStats.ContainsKey(99u));
        Assert.Equal(4, copyOfCopy.KeptAreaStats[100u]);
        Assert.False(copyOfCopy.LevelStats(copyOfCopy.KeptAreaStats).ContainsKey(100u));
    }
}
