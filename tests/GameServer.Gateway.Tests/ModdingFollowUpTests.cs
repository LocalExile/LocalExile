using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modules.CosmeticsAndPets;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public sealed class ModdingFollowUpTests
{
    sealed class DeterministicTimerClock(DateTimeOffset start) : TimeProvider
    {
        readonly List<ManualTimer> _timers = [];
        DateTimeOffset _now = start;

        public int ActiveTimerCount => _timers.Count(t => !t.Disposed);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, _now + dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            var target = _now + delta;
            while (true)
            {
                ManualTimer? next = null;
                foreach (var t in _timers)
                {
                    if (t.Disposed || t.NextFire > target) continue;
                    if (next is null || t.NextFire < next.NextFire) next = t;
                }
                if (next is null) break;
                _now = next.NextFire;
                next.Fire();
            }
            _now = target;
        }

        sealed class ManualTimer(DeterministicTimerClock clock, TimerCallback callback, object? state, DateTimeOffset nextFire, TimeSpan period) : ITimer
        {
            public DateTimeOffset NextFire { get; private set; } = nextFire;
            public bool Disposed { get; private set; }

            public void Fire()
            {
                if (Disposed) return;
                NextFire = period > TimeSpan.Zero ? clock._now + period : DateTimeOffset.MaxValue;
                callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan newPeriod)
            {
                if (Disposed) return false;
                NextFire = clock._now + dueTime;
                period = newPeriod;
                return true;
            }

            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    [Fact]
    public void InstanceStore_idle_prune_timer_fires_InstanceClosing_without_new_enter_and_stops_on_cancel()
    {
        const string owner = "test-instance-idle-prune";
        var clock = new DeterministicTimerClock(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
        var store = new InstanceStore(clock, TimeSpan.FromMinutes(6));

        List<InstanceState> closed = [];
        using var sub = InstanceEvents.InstanceClosing.Add(owner, closed.Add);
        using var cts = new CancellationTokenSource();

        try
        {
            var empty = store.Enter(501, 1);
            var active = store.Enter(502, 1);
            store.Leave(empty);

            using var pruner = store.StartIdlePruning(TimeSpan.FromSeconds(15), cts.Token);
            Assert.Equal(1, clock.ActiveTimerCount);

            // Before lifetime expires, idle ticks do not evict either instance.
            clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(45));
            Assert.Empty(closed);
            Assert.Same(empty, store.Find(501, 1));
            Assert.Same(active, store.Find(502, 1));

            // Crossing lifetime fires InstanceClosing on the idle timer tick with zero new Enter() calls.
            clock.Advance(TimeSpan.FromSeconds(15));
            Assert.Single(closed);
            Assert.Same(empty, closed[0]);
            Assert.Null(store.Find(501, 1));
            Assert.Same(active, store.Find(502, 1));

            // Cancelling the shutdown token disposes the timer so later advances do not fire pruning.
            store.Leave(active);
            cts.Cancel();
            Assert.Equal(0, clock.ActiveTimerCount);
            clock.Advance(TimeSpan.FromMinutes(10));
            Assert.Single(closed);
            Assert.Same(active, store.Find(502, 1));
        }
        finally
        {
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
        }
    }

    [Fact]
    public async Task CosmeticChanged_fires_on_slot_tier_extra_cosmetics_and_mannequin_swap_but_not_mannequin_only_edits()
    {
        const string owner = "test-cosmetic-followup";
        TestEnvironment.OpenOwnSaves("cosmetic-followup");
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        LocalShopFeature.LoadData();

        var hideout = HideoutCatalog.Hideouts[0];
        string character = "CosFollow" + Guid.NewGuid().ToString("N")[..8];
        var layout = new AreaLayout(hideout.AreaHash16, hideout.AreaId, 100, 100, 50, 50, (_, _) => true, []);
        var player = new Player(layout, 1, 1)
        {
            Instance = new(),
            Character = { Name = character },
            LeagueModule = new(new League("cosmetic-followup", "Standard", false, false), new HashSet<string>([owner])),
        };
        player.Connection.Session = new("cosmetic-followup-test", wire.Stream, wire.Ciphers);
        player.Connection.PlayerSent = true;
        player.Connection.Outbox = (_, _) => Task.CompletedTask;
        player.Commands = new ChatCommands { Send = (_, _) => Task.CompletedTask, Reply = _ => Task.CompletedTask };

        const uint mannequinId = 0x55001;
        lock (player.HideoutDoodads)
            player.HideoutDoodads[mannequinId] = new HideoutCatalog.Doodad("Mannequin", 1, HideoutCatalog.MannequinMaleType, null, 50, 50, 0, 0);

        List<CosmeticChange> changes = [];
        using var sub = GameEvents.CosmeticChanged.Add(owner, change =>
        {
            changes.Add(change);
            return Task.CompletedTask;
        });

        try
        {
            var records = Game.Mtx.Owned.Where(r => r.MtxTypeHash != 0).Take(3).ToArray();
            Assert.True(records.Length >= 3);
            var recA = records[0];
            var recB = records[1];
            var recC = records[2];

            // 1. SetSlotTier fires CosmeticChanged with updated tier option.
            await CosmeticsFeature.PickCosmetic(player, (1, recA.Id, 1));
            changes.Clear();
            await CosmeticsFeature.SetSlotTier(player, (1, 2));
            Assert.Single(changes);
            Assert.Equal((byte)1, changes[0].Slot);
            Assert.Equal(recA.Id, changes[0].RecordId);
            Assert.Equal(recA.MtxTypeHash, changes[0].MtxTypeHash);
            Assert.Equal(CharacterSaves.Cosmetics(character)[1].Option, changes[0].Option);

            // 2. EquipExtraCosmetic, SetExtraTier, and UnequipExtraCosmetic all fire CosmeticChanged (slot 0).
            changes.Clear();
            await CosmeticsFeature.EquipExtraCosmetic(player, (recB.Id, 1));
            Assert.Single(changes);
            Assert.Equal((byte)0, changes[0].Slot);
            Assert.Equal(recB.Id, changes[0].RecordId);
            Assert.Equal(recB.MtxTypeHash, changes[0].MtxTypeHash);
            Assert.Equal((byte)1, changes[0].Option);

            await CosmeticsFeature.SetExtraTier(player, (1u, 3));
            Assert.Equal(2, changes.Count);
            Assert.Equal((byte)0, changes[1].Slot);
            Assert.Equal(recB.Id, changes[1].RecordId);
            Assert.Equal(recB.MtxTypeHash, changes[1].MtxTypeHash);

            await CosmeticsFeature.UnequipExtraCosmetic(player, 1u);
            Assert.Equal(3, changes.Count);
            Assert.Equal((byte)0, changes[2].Slot);
            Assert.Equal(0u, changes[2].RecordId);
            Assert.Equal(0u, changes[2].MtxTypeHash);

            // 3. Mannequin-only edit (PickTargetCosmetic) does NOT fire player CosmeticChanged.
            changes.Clear();
            await CosmeticsFeature.PickTargetCosmetic(player, (mannequinId, 2, recC.Id, 4));
            Assert.Empty(changes);

            // 4. SwapTargetWithCharacter fires CosmeticChanged for each player slot that changed (slot 1 cleared, slot 2 equipped).
            await CosmeticsFeature.SwapTargetWithCharacter(player, mannequinId);
            Assert.Equal(2, changes.Count);
            Assert.Equal((byte)1, changes[0].Slot);
            Assert.Equal(0u, changes[0].RecordId);
            Assert.Equal(0u, changes[0].MtxTypeHash);
            Assert.False(CharacterSaves.Cosmetics(character).ContainsKey(1));

            Assert.Equal((byte)2, changes[1].Slot);
            Assert.Equal(recC.Id, changes[1].RecordId);
            Assert.Equal(recC.MtxTypeHash, changes[1].MtxTypeHash);
            Assert.Equal((byte)4, changes[1].Option);
            Assert.True(CharacterSaves.Cosmetics(character).ContainsKey(2));
        }
        finally
        {
            player.Closed = true;
            CosmeticsFeature.RemoveDepartedPets(player);
            PlayerInventories.Forget(character);
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    [Fact]
    public async Task Monster_AreaStatBuffs_apply_stats_and_revert_on_expiry_with_zero_alloc_unbuffed_fast_path()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        var layout = new AreaLayout(1, "1_1_2", 200, 200, 50, 50, (_, _) => true, []);
        var instance = new InstanceState();
        var player = new Player(layout, 1, 1)
        {
            Instance = instance,
            Character = { Name = "BuffMon" + Guid.NewGuid().ToString("N")[..8] },
        };
        player.Connection.Session = new("monster-stat-buffs", null!, new ConnectionCiphers(new byte[64], false));
        player.Connection.Outbox = (_, _) => Task.CompletedTask;

        var area = player.Area;
        var source = new object();
        Game.StartMonsterAi(area, player, source);
        Game.StartStats(area, player, source);

        const uint monsterId = 0x0800_0042;
        var baseHit = DamagePacket.Of(DamageType.Physical, 100, 100);
        var monster = new SpawnedMonster("buff-target", new(50, 50, 40), 60, 8, 1000)
        {
            Life = 1000,
            Attack = new(1, 1.0, 8, baseHit),
        };
        area.Monsters[monsterId] = monster;

        var entity = new EntityId(monsterId);
        // Unbuffed fast path: zero stat buffs, original hit returned unchanged, zero allocation.
        Assert.False(area.HasStatBuffs(entity));
        Assert.Null(area.CombinedStatBuffs(entity));
        Assert.Equal(baseHit, Game.MonsterTemporaryHit(monster, baseHit, new Random(1)));
        Assert.Equal(0, monster.Effects.Resistance(DamageType.Fire));
        Assert.Equal(1.0, monster.Effects.DamageTaken(spell: false), 8);
        Assert.Equal(1.0, Game.MonsterSwingSeconds(player, monster, 0), 8);
        Assert.Equal(40.0, monster.Walk.Speed, 8);

        var rng = new Random(1);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++)
        {
            if (area.HasStatBuffs(entity)) throw new InvalidOperationException();
            if (area.CombinedStatBuffs(entity) is not null) throw new InvalidOperationException();
            _ = Game.MonsterTemporaryHit(monster, baseHit, rng);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, allocAfter - allocBefore);

        // ApplyTimedBuffAsync sets AreaStatBuffs on the monster; stepping the area applies them via StatBuffsChanged -> Stats phase.
        var world = Program.WorldOf(player);
        var buffStats = new Dictionary<uint, int>
        {
            [Stat.BaseFireDamageResistancePct] = -50,
            [Stat.BaseDamageTakenPlusPct] = 40,
            [Stat.DamagePlusPct] = 50,
            [Stat.AttackSpeedPlusPct] = 100,
            [Stat.BaseMovementVelocityPlusPct] = 50,
        };
        Assert.True(await world.ApplyTimedBuffAsync(monsterId, 0, buffStats, seconds: 5.0));

        area.Step(1, 0.033);
        Assert.True(area.HasStatBuffs(entity));
        Assert.Equal(-50, monster.Effects.Resistance(DamageType.Fire));
        Assert.Equal(1.4, monster.Effects.DamageTaken(spell: false), 8);
        Assert.Equal(150.0, Game.MonsterTemporaryHit(monster, baseHit, new Random(1)).MinTotal, 8);
        Assert.Equal(0.5, Game.MonsterSwingSeconds(player, monster, 0.033), 8);
        Assert.Equal(60.0, monster.Walk.Speed, 8);

        // A second independent stat buff stacks additively and removes cleanly without clobbering the first.
        var owner2 = new object();
        area.SetStatBuff(entity, owner2, new Dictionary<uint, int> { [Stat.BaseFireDamageResistancePct] = -25 });
        area.Step(2, 0.066);
        Assert.Equal(-75, monster.Effects.Resistance(DamageType.Fire));

        area.RemoveStatBuff(entity, owner2);
        area.Step(3, 0.100);
        Assert.Equal(-50, monster.Effects.Resistance(DamageType.Fire));

        // Removing the remaining buff reverts every stat and walk speed back to baseline and clears the store entry.
        // (Use a direct owner remove on a second monster to deterministically verify full expiry with zero sleeps.)
        const uint monsterId2 = 0x0800_0043;
        var monster2 = new SpawnedMonster("expiry-target", new(52, 50, 40), 60, 8, 1000)
        {
            Life = 1000,
            Attack = new(1, 1.0, 8, baseHit),
        };
        area.Monsters[monsterId2] = monster2;
        var entity2 = new EntityId(monsterId2);
        var timedOwner = new object();
        area.SetStatBuff(entity2, timedOwner, buffStats);
        area.Step(4, 0.133);
        Assert.Equal(-50, monster2.Effects.Resistance(DamageType.Fire));
        Assert.Equal(60.0, monster2.Walk.Speed, 8);
        await Game.SendAttackerSlows(player, monsterId2);
        Assert.Equal(0.5, monster2.SwingSecondsSent);

        area.RemoveStatBuff(entity2, timedOwner);
        area.Step(5, 0.166);
        Assert.False(area.HasStatBuffs(entity2));
        Assert.Null(area.CombinedStatBuffs(entity2));
        Assert.Equal(0, monster2.Effects.Resistance(DamageType.Fire));
        Assert.Equal(1.0, monster2.Effects.DamageTaken(spell: false), 8);
        Assert.Equal(100.0, Game.MonsterTemporaryHit(monster2, baseHit, new Random(1)).MinTotal, 8);
        Assert.Equal(1.0, Game.MonsterSwingSeconds(player, monster2, 0.166), 8);
        Assert.Equal(40.0, monster2.Walk.Speed, 8);
        await Game.SendAttackerSlows(player, monsterId2);
        Assert.Null(monster2.SwingSecondsSent);

        player.Closed = true;
    }
}
