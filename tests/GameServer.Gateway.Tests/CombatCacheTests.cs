using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Game;

namespace GameServer.Gateway.Tests;

public sealed class CombatCacheTests
{

    [Fact]
    public void An_adorned_jewel_is_scaled_once_so_the_stat_sources_cache_still_matches()
    {
        // The Adorned scales a corrupted magic jewel at every stat build; a new copy each time made every lookup miss.
        var jewel = new Item(1, [], 0) { Rarity = ItemRarity.Magic, Corrupted = true, Mods = [new(ModSection.Explicit, 1, [10])] };
        var catalog = Program.Items;
        var masteries = new Dictionary<ushort, ushort>();   // the key compares these by reference
        Game.StatSourcesKey Key(Item item) => new([], masteries, [new(1, 0, 0, item)], 0, false, 1,
            null, [], 0, [], new HashSet<string>(), new HashSet<string>(), null, 0, 0, 0, 100, 100, Catalog: catalog);

        var scaled = Game.AdornedJewel(jewel, 100);
        Assert.Equal([20], scaled.Mods[0].Values);
        Assert.Same(scaled, Game.AdornedJewel(jewel, 100));
        Assert.True(Key(scaled).Matches(Key(Game.AdornedJewel(jewel, 100))));
        // Another percentage, or another jewel, is scaled from its own values.
        var half = Game.AdornedJewel(jewel, 50);
        Assert.Equal([15], half.Mods[0].Values);
        Assert.False(Key(half).Matches(Key(scaled)));
        Assert.Equal([20], Game.AdornedJewel(jewel, 100).Mods[0].Values);
        Assert.Equal([60], Game.AdornedJewel(jewel with { Mods = [new(ModSection.Explicit, 1, [30])] }, 100).Mods[0].Values);
        Assert.Same(jewel, Game.AdornedJewel(jewel, 0));
        var uncorrupted = jewel with { Corrupted = false };
        Assert.Same(uncorrupted, Game.AdornedJewel(uncorrupted, 100));
    }

    [Fact]
    public void A_session_lists_its_actors_in_contact_order()
    {
        // The runtime decides contacts by id, then generation, and sorts a list that comes otherwise at every step.
        var player = new Player(new(1, "order", 1000, 1000, 100, 100, null, []), 1, 1) { PlayerLife = 100 };
        foreach (uint id in new[] { 0x3005u, 0x3001u, 0x3003u })
            player.Area.Monsters[id] = new("target", new(110, 100, 0), 0, 0, 100) { Hostile = true };
        player.Totems.Place(new TotemState.Totem(0x3004, 1, (100, 100), 100, 100, null), 2, 0);
        player.Totems.Place(new TotemState.Totem(0x3002, 1, (100, 100), 100, 100, null), 2, 0);
        var session = new Game.ProjectileSession(player);
        Assert.Equal(new[] { player.Id, 0x3001u, 0x3002u, 0x3003u, 0x3004u, 0x3005u }.Order(), session.Actors(0, 0).Select(a => a.Key.Id));
        player.PlayerLife = 0;
        Assert.Equal([0x3001u, 0x3002u, 0x3003u, 0x3004u, 0x3005u], session.Actors(0, 0).Select(a => a.Key.Id));
    }

    [Fact]
    public void A_session_keeps_its_actor_records_and_allocates_only_the_list_at_each_step()
    {
        // The runtime asks for the actors at every simulation step, thousands of times a second in a crowd.
        const int monsters = 400;
        var player = new Player(new(1, "records", 1000, 1000, 100, 100, null, []), 1, 1) { PlayerLife = 100 };
        for (uint i = 0; i < monsters; i++)
            player.Area.Monsters[0x3000 + 2 * i] = new("target", new(110, 100, 0), 0, 0, 100) { Hostile = true };
        player.Totems.Place(new TotemState.Totem(0x3001, 1, (100, 100), 100, 100, null), 2, 0);
        player.Totems.Place(new TotemState.Totem(0x3003, 1, (100, 100), 100, 100, null), 2, 0);
        var session = new Game.ProjectileSession(player);

        var first = session.Actors(0, 0);
        var second = session.Actors(0, 0);
        Assert.Equal(monsters + 3, first.Count);
        Assert.NotSame(first, second);   // the runtime holds one list while a hit changes the next
        for (int i = 0; i < first.Count; i++) Assert.Same(first[i], second[i]);
        // A monster whose walk was replaced gets a new record, and only that one.
        player.Area.Monsters[0x3000].Walk = new(120, 100, 0);
        var third = session.Actors(0, 0);
        Assert.Equal(1, Enumerable.Range(0, first.Count).Count(i => !ReferenceEquals(first[i], third[i])));

        // The list is a reference per actor. A closure per monster at every call was 24 bytes more each (49 KB a step
        // with 1000 monsters, 2026-11-16): allow twice the list, far below that.
        for (int i = 0; i < 50; i++) session.Actors(0, 0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        const int calls = 100;
        for (int i = 0; i < calls; i++) session.Actors(0, 0);
        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / calls;
        Assert.InRange(each, 8 * monsters, 16 * monsters + 1024);
    }

    sealed class Arena : IProjectileWorld
    {
        public readonly List<ProjectileActor> Targets = [];
        public readonly List<ProjectileDamage> Hits = [];
        public int Reads, Snapshots;
        public Action<ProjectileDamage>? AfterHit;
        public IReadOnlyList<ProjectileActor> Actors(long from, long until) { Snapshots++; return Targets.ToArray(); }
        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) => null;
        public ProjectileHitResult Hit(ProjectileDamage hit) { Hits.Add(hit); AfterHit?.Invoke(hit); return ProjectileHitResult.Hit; }
        public void Publish(ProjectileEvent value) { }
        public void Add(uint id, Func<long, ProjectileVector> position) =>
            Targets.Add(new(new(id), 2, t => { Reads++; return position(t); }, 0));
    }

    [Fact]
    public void Projectile_motion_is_shared_within_a_step_and_refreshed_after_contacts_and_callbacks()
    {
        var world = new Arena();
        for (uint id = 10; id < 110; id++) world.Add(id, _ => new(500, 500));
        var runtime = new ProjectileRuntime(world);
        var profile = new ProjectileProfile("cache") { Speed = 30, Range = 100, Radius = .1, Count = 40, SpreadRadians = 0 };
        runtime.Release(new(profile, new(1), new(1), 1, new(0, 0), new(100, 0)));
        runtime.AdvanceTo(ProjectileRuntime.TickQuanta);
        Assert.Empty(world.Hits);
        Assert.InRange(world.Reads, 1, world.Snapshots * world.Targets.Count * 2);

        world.Targets.Clear();
        // Lower ID wins a coincident contact. Its hit removes that actor and moves the other one away;
        // the remaining flights must not use the previous step's positions or retain the dead target.
        world.Add(20, _ => new(2, 0)); world.Add(10, _ => new(2, 0));
        world.AfterHit = _ => { world.Targets.Clear(); world.Add(30, _ => new(500, 500)); };
        runtime.AdvanceTo(ProjectileRuntime.Time(.1));
        Assert.Single(world.Hits);
        Assert.Equal(10u, world.Hits[0].Target.Id);
        world.AfterHit = null;
        runtime.Schedule(ProjectileRuntime.Time(.11), () => { world.Targets.Clear(); world.Add(40, _ => new(4, 0)); });
        runtime.AdvanceTo(ProjectileRuntime.Time(.2));
        Assert.Contains(world.Hits, h => h.Target.Id == 40);
    }

    [Fact]
    public void Player_blockers_reuse_cached_index_until_bodies_move_and_match_unindexed_path_parity()
    {
        // 100x100 grid with an interior wall (x=40, y=10..70) and a sealed box (x=80..90, y=80..90) for detour/unreachable checks.
        static bool GridWalkable(int x, int y)
        {
            if (x < 0 || y < 0 || x >= 100 || y >= 100) return false;
            if (x == 40 && y >= 10 && y <= 70) return false;
            if ((x == 80 || x == 90) && y >= 80 && y <= 90) return false;
            if ((y == 80 || y == 90) && x >= 80 && x <= 90) return false;
            return true;
        }
        var layout = new AreaLayout(1, "blocker-cache", 100, 100, 10, 40, GridWalkable, []);
        var player = new Player(layout, 1, 1) { PlayerLife = 100 };
        player.Connection.PlayerSent = true;
        player.Clock.Stop();
        player.SetBlocker(0x2000, 20, 40, 2);
        for (uint i = 0; i < 40; i++)
        {
            int mx = 24 + (int)(i % 5) * 3;
            int my = 20 + (int)(i / 5) * 6;
            player.Area.Monsters[0x3000 + i] = new($"m{i}", new(mx, my, 20), 1, 1, 100) { Hostile = true };
        }
        player.Area.DormantMonsters[0x3100] = new("dormant", new(55, 55, 20), 1, 1, 100) { Hostile = true };

        var first = player.Blockers;
        var second = player.Blockers;
        Assert.Same(first, second);

        // Moving only the player must reuse the cached BlockerSet (the player is never in player.Blockers).
        player.Walk.Order(18, 40, 0);
        Assert.Same(first, player.Blockers);

        // Indexed BlockerSet + ClientPathfinder open-node fast-path must match a plain unindexed list bit-for-bit.
        var unindexed = new List<GameServer.Core.World.ClientPathfinder.Blocker>(first);
        foreach (var target in new (int X, int Y)[] { (15, 40), (38, 40), (55, 40), (85, 85) })
        {
            var indexedPath = GameServer.Core.World.ClientPathfinder.FindPath(
                (10, 40), target, GridWalkable, 100, 100, first, moverSize: 1, 0, 0, -1,
                GameServer.Core.World.ClientPathfinder.SearchLimit.Player, out bool indexedReached);
            var linearPath = GameServer.Core.World.ClientPathfinder.FindPath(
                (10, 40), target, GridWalkable, 100, 100, unindexed, moverSize: 1, 0, 0, -1,
                GameServer.Core.World.ClientPathfinder.SearchLimit.Player, out bool linearReached);
            Assert.Equal(linearReached, indexedReached);
            Assert.Equal(linearPath, indexedPath);
        }

        // Moving a monster invalidates the cached BlockerSet and reflects its new cell.
        player.Area.Monsters[0x3000].Walk.Teleport(12, 12, 0);
        var afterMonsterMove = player.Blockers;
        Assert.NotSame(first, afterMonsterMove);
        Assert.Contains(afterMonsterMove, b => (b.X, b.Y) == (12, 12));

        // Phasing exposes only stationary blockers; Barrier cells immediately affect walkability.
        player.Phasing = true;
        Assert.Equal([new GameServer.Core.World.ClientPathfinder.Blocker(20, 40, 2)], player.Blockers);
        player.Phasing = false;
        Assert.Same(afterMonsterMove, player.Blockers);
        Assert.True(player.Walk.Floor(15, 40));
        player.Barrier = new HashSet<(int X, int Y)> { (15, 40) };
        Assert.False(player.Walk.Floor(15, 40));
        player.Barrier = new HashSet<(int X, int Y)>();
        Assert.True(player.Walk.Floor(15, 40));

        // Removing and later replacing a blocker slot must restore activeCount and spatial queries.
        var set = new GameServer.Core.World.BlockerSet([new GameServer.Core.World.ClientPathfinder.Blocker(10, 10, 2)]);
        Assert.True(set.OverlapsFootprint(10, 10, 1));
        set.Remove(0);
        Assert.False(set.OverlapsFootprint(10, 10, 1));
        set.Replace(0, new GameServer.Core.World.ClientPathfinder.Blocker(12, 12, 2));
        Assert.True(set.OverlapsFootprint(12, 12, 1));

        // First-tick WardBreakPresentation must not swallow active sustained Adrenaline (PositiveInfinity).
        var antiq = new Player(layout, 2, 2) { PlayerLife = 100 };
        antiq.Clock.Stop();
        antiq.WardBreak.SustainAdrenaline(0);
        Assert.Equal(double.PositiveInfinity, antiq.WardBreak.AdrenalineUntil);
        Assert.NotNull(Game.WardBreakPresentation(antiq));
        Assert.Equal(double.PositiveInfinity, antiq.SentAdrenalineUntil);
        Assert.Null(Game.WardBreakPresentation(antiq));

        // MayExplodeOnKill must recognize every explosion source: HitFireExplosionPercent, captured equipment
        // (cursed corpse, Pride, cursed chaos), and all explosion stats, while returning false when none apply.
        var emptyStats = new Dictionary<uint, int>();
        var corpse = new SpawnedMonster("corpse", new(10, 10, 0), 1, 1, 100) { Hostile = true };
        Assert.False(Game.MayExplodeOnKill(antiq, corpse, default, emptyStats));
        corpse.HitFireExplosionPercent = 10;
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, default, emptyStats));
        corpse.HitFireExplosionPercent = 0;
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, new Game.KillEquipmentSnapshot(10, 0, 0), emptyStats));
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, new Game.KillEquipmentSnapshot(0, 10, 0), emptyStats));
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, new Game.KillEquipmentSnapshot(0, 0, 25), emptyStats));
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, default, new Dictionary<uint, int> { [Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePct] = 10 }));
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, null, new Dictionary<uint, int> { [Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePctWhileUsingPride] = 10 }));
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, null, new Dictionary<uint, int> { [Stat.ExplodeCursedEnemiesFor25PctLifeAsChaosOnKillChancePct] = 25 }));
        Assert.True(Game.MayExplodeOnKill(antiq, corpse, null, new Dictionary<uint, int> { [Stat.EnemiesNearCursedCorpsesAreBlindedAndExplodeOnDeathForPctLifeAsPhysicalDamage] = 10 }));
    }

    [Fact]
    public void Player_stat_steps_reuse_in_scope_stats_for_blind_and_radiant_faith_without_rebuilding_sources()
    {
        // 1. Blind parity (timed blind, KeystoneBlindMonk, YouAreBlind, CannotBeBlinded, UnaffectedByBlind) both
        //    off-frame and in-frame, with zero extra CharacterStatSources rebuilds in ClassAttributes/Blind/Recovery.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var player = f.Player;
            player.Clock.Stop();
            player.Connection.Outbox = (_, _) => Task.CompletedTask;
            Game.ItemsOf(player).Remove(PlayerInventories.Weapon1, 1);

            int testThread = Environment.CurrentManagedThreadId;
            int sourceCalls = 0, inRuleSourceCalls = 0;
            int blindMonk = 0, youAreBlind = 0, cannotBeBlinded = 0, unaffectedByBlind = 0;
            int baseAuraDisabled = 0;
            using var statHook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (!ReferenceEquals(owner, player)) return values;
                if (Environment.CurrentManagedThreadId == testThread)
                {
                    sourceCalls++;
                    if (StatGraph.InRule) inRuleSourceCalls++;
                }
                values[Stat.AdditionalDexterity] = values.GetValueOrDefault(Stat.AdditionalDexterity) + 200;
                values[Stat.BaseEvasionRating] = values.GetValueOrDefault(Stat.BaseEvasionRating) + 1000;
                if (blindMonk != 0) values[Stat.KeystoneBlindMonk] = blindMonk;
                if (youAreBlind != 0) values[Stat.YouAreBlind] = youAreBlind;
                if (cannotBeBlinded != 0) values[Stat.CannotBeBlinded] = cannotBeBlinded;
                if (unaffectedByBlind != 0) values[Stat.UnaffectedByBlind] = unaffectedByBlind;
                if (baseAuraDisabled != 0) values[OwnAuraRestriction.BaseDisabled] = baseAuraDisabled;
                return values;
            });

            player.Pools = Game.PoolsFor(player, 100);
            int baseAcc = player.Pools.Accuracy;
            int baseEva = player.Pools.Evasion;
            Assert.True(baseAcc > 0 && baseEva > 0);
            int blindedAcc = TimedBlind.Apply(baseAcc, 20);
            int blindedEva = TimedBlind.Apply(baseEva, 20);

            sourceCalls = 0;
            var offFrame = Game.CharacterPlayerStats(player);
            Assert.InRange(sourceCalls, 1, 2);
            Assert.Equal(baseAcc, offFrame[Stat.AccuracyRating]);
            Assert.Equal(baseEva, offFrame[Stat.EvasionRating]);
            Assert.Equal(0, offFrame.GetValueOrDefault(973u));

            var updates = new PlayerUpdatesState(f.Lifetime, Game.PlayerUpdatesSchedule);
            player.PlayerUpdatesState = updates;
            try
            {
                Assert.True(player.PlayerUpdatesWorker.TryStart(player, updates.Rules, null, updates, out updates.Generation));
                Game.StepPlayerStats(player);
                Game.StepPlayerStats(player); // settles initial frame.Conditions mark from the first step
                Assert.True(Game.StatsPublishedByFrame(player));
                Assert.Equal(baseAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(baseEva, Game.PlayerStat(player, Stat.EvasionRating));

                // Re-running Recovery alone must not call CharacterStatSources.
                inRuleSourceCalls = 0;
                Game.MarkPlayerStats(player, PlayerStatStep.Recovery);
                Game.StepPlayerStats(player);
                Assert.Equal(0, inRuleSourceCalls);

                // Inflicting timed blind marks ClassAttributes/Blind/Recovery without rebuilding CharacterStatSources inside rules.
                inRuleSourceCalls = 0;
                player.Clock.Start();
                Assert.True(Game.InflictPlayerBlind(player, 60));
                player.Clock.Stop();
                Game.StepPlayerStats(player);
                Assert.Equal(0, inRuleSourceCalls);
                Assert.Equal(blindedAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(blindedEva, Game.PlayerStat(player, Stat.EvasionRating));
                Assert.Equal(1, Game.PlayerStat(player, 973u));
                Assert.Equal(-20, Game.PlayerStat(player, 15023u));
                Assert.Equal(-20, Game.PlayerStat(player, 15024u));

                // CannotBeBlinded clears timed blind and restores full accuracy/evasion via StatGraph tracking.
                cannotBeBlinded = 1;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(1, inRuleSourceCalls);
                Assert.Equal(baseAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(baseEva, Game.PlayerStat(player, Stat.EvasionRating));
                Assert.Equal(0, Game.PlayerStat(player, 973u));

                cannotBeBlinded = 0;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                Game.StepPlayerStats(player);

                // KeystoneBlindMonk self-blinds in-frame and off-frame.
                blindMonk = 1;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(1, inRuleSourceCalls);
                Assert.Equal(blindedAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(blindedEva, Game.PlayerStat(player, Stat.EvasionRating));
                Assert.Equal(1, Game.PlayerStat(player, 973u));
                Assert.Equal(blindedAcc, Game.PlayerAccuracy(player));
                Assert.Equal(blindedEva, Game.PlayerEvasion(player));
                Assert.True(Game.ResourceEffectsOf(player).PlayerBlind.Inflict(Game.ResourceEffectsTime(player), 10, 0, false));
                Assert.Equal((20, double.PositiveInfinity), Game.PlayerBlindInfo(player));

                // UnaffectedByBlind keeps the Blind flag active while removing accuracy/evasion penalties.
                unaffectedByBlind = 1;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(1, inRuleSourceCalls);
                Assert.Equal(baseAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(baseEva, Game.PlayerStat(player, Stat.EvasionRating));
                Assert.Equal(1, Game.PlayerStat(player, 973u));
                Assert.Equal(0, Game.PlayerStat(player, 15023u));
                Assert.Equal(0, Game.PlayerStat(player, 15024u));
                Assert.Equal(baseAcc, Game.PlayerAccuracy(player));
                Assert.Equal(baseEva, Game.PlayerEvasion(player));
                Assert.Equal((0, double.PositiveInfinity), Game.PlayerBlindInfo(player));

                // YouAreBlind self-blinds and respects CannotBeBlinded both in-frame and off-frame.
                unaffectedByBlind = 0;
                blindMonk = 0;
                youAreBlind = 1;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(1, inRuleSourceCalls);
                Assert.Equal(blindedAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(blindedEva, Game.PlayerStat(player, Stat.EvasionRating));
                Assert.Equal(1, Game.PlayerStat(player, 973u));

                sourceCalls = 0;
                var offBlinded = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
                Assert.InRange(sourceCalls, 1, 2);
                Assert.Equal(blindedAcc, offBlinded[Stat.AccuracyRating]);
                Assert.Equal(blindedEva, offBlinded[Stat.EvasionRating]);

                cannotBeBlinded = 1;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(1, inRuleSourceCalls);
                Assert.Equal(baseAcc, Game.PlayerStat(player, Stat.AccuracyRating));
                Assert.Equal(baseEva, Game.PlayerStat(player, Stat.EvasionRating));
                Assert.Equal(0, Game.PlayerStat(player, 973u));
                Assert.Equal((0, 0d), Game.PlayerBlindInfo(player));

                // A panel hook can hide a raw restriction. Changing the source still updates the restriction this frame.
                using var panel = GameEvents.Stats.Add("Game", sheet =>
                {
                    if (ReferenceEquals(sheet.Player, player)) sheet.Add(OwnAuraRestriction.BaseDisabled, 1);
                });
                Game.StepPlayerStats(player);
                Assert.Equal(1, Game.PlayerStat(player, OwnAuraRestriction.BaseDisabled));
                Assert.Equal(0, Game.PlayerStat(player, OwnAuraRestriction.Disabled));
                baseAuraDisabled = -1;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(1, inRuleSourceCalls);
                Assert.Equal(0, Game.PlayerStat(player, OwnAuraRestriction.BaseDisabled));
                Assert.Equal(1, Game.PlayerStat(player, OwnAuraRestriction.Disabled));

                // A restriction-only rerun with a paid flask and ground leaves the Sources step's dictionary untouched.
                var raw = Game.StatSourceValues(player);
                int ward = raw.GetValueOrDefault(Stat.WardDoesNotBreak);
                int regen = raw.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct);
                player.UtilityFlaskEffects.Start(new(1, 0, "test", new(0, 0, "test", [], 10, 1, 10),
                    1, null, [new("ward", Stat.WardDoesNotBreak, 1)], 0, 10));
                player.FlaskGrounds.SetConsecrated(true, () => 1);
                Game.MarkPlayerStats(player, PlayerStatStep.AuraRestriction);
                inRuleSourceCalls = 0;
                Game.StepPlayerStats(player);
                Assert.Equal(0, inRuleSourceCalls);
                Assert.Equal(1, Game.PlayerStat(player, OwnAuraRestriction.Disabled));
                Assert.Equal(ward, raw.GetValueOrDefault(Stat.WardDoesNotBreak));
                Assert.Equal(regen, raw.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct));
            }
            finally
            {
                player.RetirePlayerUpdates();
            }
        }

        // 2. Guardian SyncRadiantFaithPools updates pools on reservation changes without rebuilding CharacterStatSources
        //    inside PlayerStatStep.Auras.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var guardian = f.Player;
            guardian.Clock.Stop();
            guardian.Connection.Outbox = (_, _) => Task.CompletedTask;
            GameModule.RegisterRadiantFaithAndCosmeticEvents("Game");

            ushort claritySkill = Assert.Single(f.Equip(("Clarity", 20)));
            var clarityGem = Game.SupportedSkill(guardian, claritySkill);
            var clarity = new AuraCatalog.Aura(claritySkill, clarityGem.Effect, "Clarity", "Clarity", 1,
                AuraCatalog.BuffRow("Clarity"), 279, 0, Level: clarityGem.Level, Quality: clarityGem.Quality,
                SkillStats: [.. clarityGem.Stats.Select(kv => (kv.Key, kv.Value))]);

            int testThread = Environment.CurrentManagedThreadId;
            int sourceCalls = 0, inRuleSourceCalls = 0;
            using var sources = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (!ReferenceEquals(owner, guardian)) return values;
                if (Environment.CurrentManagedThreadId == testThread)
                {
                    sourceCalls++;
                    if (StatGraph.InRule) inRuleSourceCalls++;
                }
                values[Stat.GuardianReservedManaPctGivenToYouAndNearbyAlliesAsBaseMaximumEnergyShield] = 10;
                values[Stat.GuardianReservedManaGrantedToYouAndAlliesAsArmourPct] = 25;
                values[Stat.VirtualStrengthForRequirements] = 1000;
                values[Stat.VirtualDexterityForRequirements] = 1000;
                values[Stat.VirtualIntelligenceForRequirements] = 1000;
                return values;
            });

            var updates = new PlayerUpdatesState(f.Lifetime, Game.PlayerUpdatesSchedule);
            guardian.PlayerUpdatesState = updates;
            try
            {
                guardian.Pools = Game.PoolsFor(guardian, 100);
                int baseArmour = guardian.Pools.Armour;
                uint baseEs = guardian.Pools.EnergyShield;

                sourceCalls = 0;
                _ = Game.CharacterPlayerStats(guardian);
                Assert.InRange(sourceCalls, 1, 2);

                Assert.True(guardian.PlayerUpdatesWorker.TryStart(guardian, updates.Rules, null, updates, out updates.Generation));
                Game.StepPlayerStats(guardian);
                Game.StepPlayerStats(guardian); // settles initial frame.Conditions mark from the first step
                Assert.True(Game.StatsPublishedByFrame(guardian));

                // Steady-state Auras step with RadiantFaithStates populated must not rebuild CharacterStatSources.
                inRuleSourceCalls = 0;
                Game.MarkPlayerStats(guardian, PlayerStatStep.Auras);
                Game.StepPlayerStats(guardian);
                Assert.Equal(0, inRuleSourceCalls);

                // Adding a reservation aura and stepping Auras updates pools through SyncRadiantFaithPools.
                guardian.Auras[claritySkill] = clarity;
                Game.MarkPlayerStats(guardian, PlayerStatStep.Auras);
                Game.StepPlayerStats(guardian);
                Assert.True(guardian.Pools.Armour > baseArmour);
                Assert.True(guardian.Pools.EnergyShield > baseEs);

                // Settle the resulting Pools input mark, then confirm steady-state Auras and off-frame builds stay cheap.
                Game.StepPlayerStats(guardian);
                inRuleSourceCalls = 0;
                Game.MarkPlayerStats(guardian, PlayerStatStep.Auras);
                Game.StepPlayerStats(guardian);
                Assert.Equal(0, inRuleSourceCalls);

                sourceCalls = 0;
                _ = Game.CharacterPlayerStatsSnapshot(guardian, out _, out _);
                Assert.InRange(sourceCalls, 1, 2);

                // Clearing the reservation aura restores base pools on the next Auras step.
                guardian.Auras.Clear();
                Game.MarkPlayerStats(guardian, PlayerStatStep.Auras);
                Game.StepPlayerStats(guardian);
                Assert.Equal(baseArmour, guardian.Pools.Armour);
                Assert.Equal(baseEs, guardian.Pools.EnergyShield);
            }
            finally
            {
                guardian.RetirePlayerUpdates();
                Game.RadiantFaithLeaving(guardian);
                GameEventOwners.Release("Game", GameEventOwners.ModuleRank);
            }
        }
    }

    [Fact]
    public void Charges_on_hit_and_kill_use_current_equipment_and_skip_source_rebuilds_when_solo_or_cached()
    {
        // PerfBench's off-frame sweep probe hits a monster while the player is alone.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var player = f.Player;
            player.Clock.Stop();
            player.Walk.Teleport(100, 100, 0);
            f.Equip(("Ice Nova", 20));
            var nova = Game.GemSkillEffects(player).Single(g => g.Name.Contains("Ice Nova"));
            var target = new SpawnedMonster("target", new(110, 100, 0), 0, 0, 1_000_000) { Hostile = true };

            int testThread = Environment.CurrentManagedThreadId;
            int sourceCalls = 0;
            bool grantNearby = false;
            using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (!ReferenceEquals(owner, player)) return values;
                if (Environment.CurrentManagedThreadId == testThread) sourceCalls++;
                if (grantNearby)
                {
                    values[Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnHitPct] = 100;
                    values[Stat.ChanceToGrantEnduranceChargeToNearbyAlliesOnHitPct] = 100;
                    values[Stat.ChanceToGrantPowerChargeToNearbyAlliesOnKillPct] = 100;
                    values[Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnKillPct] = 100;
                }
                return values;
            });

            // Area skills already have an actor snapshot for their damage roll. A volatile provider
            // must not incur another build per target while the same cast is being resolved.
            using var cast = new Game.PlayerStatScope(player, fresh: true);
            _ = Game.CharacterPlayerStats(player);
            for (int i = 0; i < 50; i++)
                Game.ChargesOnHit(player, target, false, true, nova.Effect, nova.Level, nova.Quality);
            Game.ChargesOf(player).Die();

            sourceCalls = 0;
            const int calls = 200;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < calls; i++)
                Game.ChargesOnHit(player, target, false, true, nova.Effect, nova.Level, nova.Quality);
            long bytesPerCall = (GC.GetAllocatedBytesForCurrentThread() - before) / calls;
            Game.ChargesOf(player).Die();

            Assert.Equal(0, sourceCalls);
            Assert.InRange(bytesPerCall, 0, 6 * 1024);

            var minionMonster = new SpawnedMonster("minion", new(105, 100, 0), 60, 8, 1000) { Hostile = false };
            var minionDef = new GolemCatalog.Definition(-1, "test", "Zombie", "test", 0, [], false, false, false);
            var minion = new GolemState.Golem(0x4100, minionMonster, minionDef, 0);
            player.Area.Monsters[minion.Id] = minionMonster;
            player.Summons.Fighters[minion.Id] = minion;
            grantNearby = true;
            Game.ChargesOnHit(player, target, false, false);
            Assert.Equal(1, minion.CombatCharges!.Held(ChargeType.Frenzy));
            Assert.Equal(1, minion.CombatCharges.Held(ChargeType.Endurance));
            grantNearby = false;
            minion.CombatCharges = null;

            var ally = new Player(player.Layout, 2, 2)
            {
                Instance = player.Instance,
                Character = { Name = "NearbyChargeAlly_" + Guid.NewGuid().ToString("N"), Experience = player.Character.Experience },
                PlayerLife = 1000,
                Pools = new(100, 1000, 1000, 2, 0),
                LeagueModule = player.LeagueModule,
                Connection = { PlayerSent = true, Outbox = (_, _) => Task.CompletedTask },
            };
            ally.Clock.Stop();
            ally.Walk.Teleport(105, 100, 0);
            player.Instance.Presence.AddPlayer(player);
            player.Instance.Presence.AddPlayer(ally);
            var updates = new PlayerUpdatesState(f.Lifetime, Game.PlayerUpdatesSchedule);
            player.PlayerUpdatesState = updates;
            try
            {
                sourceCalls = 0;
                Game.ChargesOnHit(player, target, false, true, nova.Effect, nova.Level, nova.Quality);
                Assert.Equal(1, sourceCalls);
                Assert.Null(minion.CombatCharges);

                // Both the ally and the minion receive charges from the current frame's cached item stats.
                grantNearby = true;
                cast.Dispose();
                Assert.True(player.PlayerUpdatesWorker.TryStart(player, updates.Rules, null, updates, out updates.Generation));
                Game.StepPlayerStats(player);

                sourceCalls = 0;
                Game.ChargesOnHit(player, target, false, true, nova.Effect, nova.Level, nova.Quality);
                Assert.Equal(0, sourceCalls);
                Assert.Equal(1, minion.CombatCharges!.Held(ChargeType.Frenzy));
                Assert.Equal(1, minion.CombatCharges.Held(ChargeType.Endurance));
                Game.ChargesOf(ally).Step(1, _ => 0, () => default, alive: true, moving: false, inTown: false, new Random(1));
                Assert.Equal(1, ally.PlayerChargeState.Held(ChargeType.Frenzy));
                Assert.Equal(1, ally.PlayerChargeState.Held(ChargeType.Endurance));
                Game.ChargesOf(player).Step(1, _ => 0, () => default, alive: true, moving: false, inTown: false, new Random(1));
                Assert.Equal(0, player.PlayerChargeState.Held(ChargeType.Frenzy));
                Assert.Equal(0, player.PlayerChargeState.Held(ChargeType.Endurance));

                minion.CombatCharges = null;
                Game.ChargesOf(ally).Die();
                sourceCalls = 0;
                Game.ChargesOnKill(player, target);
                Assert.Equal(0, sourceCalls);
                Assert.Equal(1, minion.CombatCharges!.Held(ChargeType.Power));
                Assert.Equal(1, minion.CombatCharges.Held(ChargeType.Frenzy));
                Game.ChargesOf(ally).Step(2, _ => 0, () => default, alive: true, moving: false, inTown: false, new Random(1));
                Assert.Equal(1, ally.PlayerChargeState.Held(ChargeType.Power));
                Assert.Equal(1, ally.PlayerChargeState.Held(ChargeType.Frenzy));

                // A projectile can hit and kill after a weapon swap but before the next stats phase.
                // Use Victario's Charity's two modifiers at 100% so both outcomes are deterministic.
                grantNearby = false;
                var shield = ItemCatalog.Create(Program.Items.Find("Splintered Tower Shield")!) with
                {
                    Mods = [new(ModSection.Explicit, Program.Items.Mods.ById("GrantAlliesFrenzyChargeOnHitUnique__1")!.Hash, [100]),
                        new(ModSection.Explicit, Program.Items.Mods.ById("GrantAlliesPowerChargeOnKillUnique__1")!.Hash, [100])],
                };
                var items = Game.ItemsOf(player);
                items.Put(PlayerInventories.Offhand2, new(2, 0, 0, shield));
                bool inspectContact = false;
                (bool Shield, int Chance)? duringStep = null;
                using var inspect = GameEvents.Stats.Add("Game", sheet =>
                {
                    if (!inspectContact || !StatGraph.InRule || !ReferenceEquals(sheet.Player, player)) return;
                    inspectContact = false;
                    var contact = Game.ChargeInputsAtContact(player);
                    duringStep = (contact.Weapon.Shield, contact.Values.GetValueOrDefault(Stat.ChanceToGrantPowerChargeToNearbyAlliesOnKillPct));
                });
                foreach (bool shieldNowActive in new[] { true, false })
                {
                    Game.StepPlayerStats(player);
                    var previousStats = Game.CharacterPlayerStats(player);
                    Assert.Equal(shieldNowActive ? 0 : 100, previousStats.GetValueOrDefault(Stat.ChanceToGrantPowerChargeToNearbyAlliesOnKillPct));
                    items.SwapWeaponSets();
                    minion.CombatCharges = null;
                    Game.ChargesOnHit(player, target, false, true);
                    Game.ChargesOnKill(player, target);
                    int expected = shieldNowActive ? 1 : 0;
                    Assert.Equal((expected, expected), (minion.CombatCharges?.Held(ChargeType.Frenzy) ?? 0,
                        minion.CombatCharges?.Held(ChargeType.Power) ?? 0));

                    // The frame has accepted the swap, but its stat rules are still running and the
                    // graph still exposes the preceding values. Read both hands and chance at that exact point.
                    inspectContact = true;
                    duringStep = null;
                    Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
                    Game.StepPlayerStats(player);
                    Assert.Equal((shieldNowActive, expected * 100), duringStep);
                }
            }
            finally
            {
                player.RetirePlayerUpdates();
                player.Instance.Presence.RemovePlayer(ally.Id);
                player.Instance.Presence.RemovePlayer(player.Id);
                PlayerInventories.Forget(ally.Character.Name!);
            }
        }
    }
}
