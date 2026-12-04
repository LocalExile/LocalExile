using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class EffectTargetTests
{
    static readonly string[] AllElevenTargets =
    [
        "self", "enemy", "enemies_near", "enemies_area", "players_area",
        "allies_near", "minions", "item_self", "item_target", "area", "ground",
    ];

    static readonly string[] NewSql87Rules =
    [
        "nearby_allies_movement_speed",
        "nearby_allies_item_rarity",
        "nearby_allies_mana_regeneration",
        "nearby_allies_action_speed_floor",
        "nearby_allies_lucky_damage",
        "nearby_enemies_curse_effect",
        "nearby_enemies_chilled_on_block",
    ];

    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x, int y, InstanceState? instance = null, Func<int, int, bool>? walkable = null)
    {
        var layout = new AreaLayout(1, "target-test", 400, 400, x, y, walkable, []);
        var resolvedInstance = instance ?? new InstanceState();
        var player = new Player(layout, id, 1)
        {
            Pools = new(1, 1000, 200, 2, 0),
            PlayerLife = 1000,
            PlayerMana = 200,
            Instance = resolvedInstance,
        };
        player.Connection.PlayerSent = true;
        resolvedInstance.Presence.AddPlayer(player);
        return player;
    }

    static SpawnedMonster AddEnemy(Player player, uint id, int x, int y, uint life = 1000)
    {
        var m = new SpawnedMonster($"enemy-{id}", new(x, y, 0), 0, 0, life) { ObjectId = id, Hostile = true };
        player.Area.Monsters[id] = m;
        return m;
    }

    static PlayerMinions.Minion AddMinion(Player player, uint id, string kind, string skill, int x, int y, uint life = 1000)
    {
        var body = new SpawnedMonster($"minion-{id}", new(x, y, 0), 0, 0, life) { ObjectId = id, Hostile = false };
        var minion = new PlayerMinions.Minion(id, body, skill, kind);
        player.Minions.Add(minion);
        return minion;
    }

    [Fact]
    public void All_eleven_fx_targets_are_marked_built_and_sql87_rules_compile_cleanly()
    {
        OpenWorld();

        var targets = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var conn = new SqliteConnection($"Data Source={TestEnvironment.ScratchWorld};Mode=ReadOnly"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, built FROM fx_targets";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                targets[reader.GetString(0)] = reader.GetInt32(1);
        }

        Assert.Equal(AllElevenTargets.Length, targets.Count);
        foreach (string id in AllElevenTargets)
        {
            Assert.True(targets.TryGetValue(id, out int built), $"Missing fx_targets row '{id}'");
            Assert.Equal(1, built);
        }

        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);
        var compiledIds = compiled.Select(c => c.Rule).ToHashSet(StringComparer.Ordinal);
        foreach (string ruleId in NewSql87Rules)
        {
            Assert.False(refused.TryGetValue(ruleId, out string? why), $"Rule '{ruleId}' was refused: {why}");
            Assert.Contains(ruleId, compiledIds);
            var row = Assert.Single(GameData.FxRules, r => r.Id == ruleId);
            Assert.Equal("effects", row.Engine);
        }
    }

    [Fact]
    public void Allies_near_standing_and_event_actions_track_range_flags_and_minions()
    {
        OpenWorld();
        var instance = new InstanceState();
        var giver = MakePlayer(10, 100, 100, instance);
        var ally = MakePlayer(11, 130, 100, instance); // distance 30
        var nearMinion = AddMinion(giver, 501, "Zombie", "RaiseZombie", 120, 100); // distance 20
        var farMinion = AddMinion(giver, 502, "Zombie", "RaiseZombie", 200, 100); // distance 100

        // Rule 1: real SQL 87 rule nearby_allies_movement_speed (radius 60, exclude_self: true) -> ally + nearMinion get +15% MS, giver & farMinion do not.
        EffectRules.Configure(giver, stat => stat == Stat.LocalDisplayMovementSpeedPlusPctForYouAndNearbyAllies ? 15 : 0);
        Game.StepGrantsLocked(giver, 1.0);

        Assert.Equal(0, Game.CharacterStatSources(giver).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        Assert.Equal(15, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        Assert.Contains(nearMinion.Monster.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) == 15);
        Assert.Empty(farMinion.Monster.TemporaryStats);

        // Ally walks out of radius (distance 100 > 60): loses standing grant cleanly.
        ally.Walk.Teleport(200, 100, 1.5);
        Game.StepGrantsLocked(giver, 1.5);
        Assert.Equal(0, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

        // Ally walks back inside radius (distance 10 <= 60): regains standing grant.
        ally.Walk.Teleport(110, 100, 2.0);
        Game.StepGrantsLocked(giver, 2.0);
        Assert.Equal(15, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

        EffectRules.Configure(giver, _ => 0);
        Game.ForgetGrants(giver);
        Assert.Equal(0, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        Assert.Empty(nearMinion.Monster.TemporaryStats);

        // Rule 2: players_only skips minions; self included when exclude_self is omitted.
        using (EffectRules.Add([
            new("test_allies_near_players_only", "Test allies_near players_only",
                [("stat", "dummy_stat_display_nothing")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"test_players_only_life\",\"stats\":{\"base_maximum_life\":42}}}",
                    "allies_near", "{\"radius\":50,\"players_only\":true}", "{}", "[{\"timer\":\"source\"}]")])
        ]))
        {
            EffectRules.Configure(giver, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            Game.StepGrantsLocked(giver, 2.5);
            Assert.Equal(42, Game.CharacterStatSources(giver).Stats.GetValueOrDefault(Stat.BaseMaximumLife));
            Assert.Equal(42, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.BaseMaximumLife));
            Assert.Empty(nearMinion.Monster.TemporaryStats);
            EffectRules.Configure(giver, _ => 0);
            Game.ForgetGrants(giver);
        }

        // Rule 3: event recover heals nearby ally + nearby minion (not far minion) when players_only is false.
        ally.PlayerLife = 600;
        nearMinion.Monster.Life = 500;
        farMinion.Monster.Life = 500;
        using (EffectRules.Add([
            new("test_allies_near_recover", "Test allies_near recover",
                [("stat", "dummy_stat_display_nothing")],
                [("block", "{}")],
                [],
                [("recover", "{\"pool\":\"life\"}", "allies_near", "{\"radius\":50,\"exclude_self\":true}", "150", "[]")])
        ]))
        {
            EffectRules.Configure(giver, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            EffectRules.Run(giver, new ChargeEvent.Block(Spell: false));
            Assert.Equal(750u, ally.PlayerLife);
            Assert.Equal(650u, nearMinion.Monster.Life);
            Assert.Equal(500u, farMinion.Monster.Life);
        }
    }

    [Fact]
    public void Minions_target_supports_kinds_radius_standing_timed_recover_and_charges()
    {
        OpenWorld();
        var player = MakePlayer(20, 100, 100);
        var nearZombie = AddMinion(player, 601, "Zombie", "RaiseZombie", 110, 100); // dist 10
        var nearSkeleton = AddMinion(player, 602, "Skeleton", "SummonSkeletons", 115, 100); // dist 15
        var farZombie = AddMinion(player, 603, "Zombie", "RaiseZombie", 190, 100); // dist 90

        // Standing grant filtered by kinds=["Zombie"] and radius=50.
        using (EffectRules.Add([
            new("test_minions_stand", "Test minions standing grant",
                [("stat", "dummy_stat_display_nothing")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"zombie_life\",\"stats\":{\"base_maximum_life\":250}}}",
                    "minions", "{\"kinds\":[\"Zombie\"],\"radius\":50}", "{}", "[{\"timer\":\"source\"}]")])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            Game.StepGrantsLocked(player, 1.0);

            Assert.Contains(nearZombie.Monster.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.BaseMaximumLife) == 250);
            Assert.Empty(nearSkeleton.Monster.TemporaryStats);
            Assert.Empty(farZombie.Monster.TemporaryStats);

            // Rule ends -> grant removed cleanly.
            EffectRules.Configure(player, _ => 0);
            Game.StepGrantsLocked(player, 1.5);
            Assert.Empty(nearZombie.Monster.TemporaryStats);
        }

        // Event recover (25% max life), charge (frenzy), and timed grant (3s expiry).
        nearZombie.Monster.Life = 500;
        nearSkeleton.Monster.Life = 500;
        using (EffectRules.Add([
            new("test_minions_events", "Test minions event actions",
                [("stat", "dummy_stat_display_nothing")],
                [("block", "{}")],
                [],
                [
                    ("recover", "{\"pool\":\"life\",\"of\":\"maximum\"}", "minions", "{\"kinds\":\"Zombie\"}", "25", "[]"),
                    ("charge", "{\"type\":\"frenzy\"}", "minions", "{\"kinds\":\"Skeleton\"}", "1", "[]"),
                    ("grant", "{\"bundle\":{\"name\":\"timed_minion_ms\",\"stats\":{\"base_movement_velocity_+%\":20}}}",
                        "minions", "{\"kinds\":\"Zombie\",\"radius\":50}", "{}", "[{\"timer\":\"duration\",\"seconds\":3}]"),
                ])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false) { HitAt = 10.0 });

            Assert.Equal(750u, nearZombie.Monster.Life);
            Assert.Equal(500u, nearSkeleton.Monster.Life);
            Assert.Equal(1, Game.MonsterChargesOf(nearSkeleton.Monster).Frenzy);
            Assert.Contains(nearZombie.Monster.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) == 20);

            Game.StepGrantsLocked(player, 14.0);
            Assert.Empty(nearZombie.Monster.TemporaryStats);
        }
    }

    [Fact]
    public void Enemies_near_and_enemies_area_support_events_origin_of_enemy_and_nearest_count()
    {
        OpenWorld();
        var player = MakePlayer(30, 100, 100);
        var m1 = AddEnemy(player, 701, 110, 100); // dist 10 from self
        var m2 = AddEnemy(player, 702, 125, 100); // dist 25 from self
        var m3 = AddEnemy(player, 703, 140, 100); // dist 40 from self
        var m4 = AddEnemy(player, 704, 220, 100); // dist 120 from self

        // Standing enemies_near with count=2 hits only the 2 nearest (m1, m2).
        using (EffectRules.Add([
            new("test_enemies_near_count", "Test enemies_near count cap",
                [("stat", "local_display_nearby_allies_extra_damage_rolls")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"two_nearest\",\"stats\":{\"fire_damage_taken_+%\":12}}}",
                    "enemies_near", "{\"radius\":60,\"count\":2}", "{}", "[{\"timer\":\"source\"}]")])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.LocalDisplayNearbyAlliesExtraDamageRolls ? 1 : 0);
            Game.StepGrantsLocked(player, 1.0);

            Assert.Contains(m1.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.FireDamageTakenPlusPct) == 12);
            Assert.Contains(m2.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.FireDamageTakenPlusPct) == 12);
            Assert.Empty(m3.TemporaryStats);
            Assert.Empty(m4.TemporaryStats);

            Game.ForgetGrants(player);
        }

        // Real SQL 87 rule nearby_enemies_chilled_on_block: chills m1, m2, m3 within 60 cells, not m4.
        EffectRules.Configure(player, stat => stat == Stat.NearbyEnemiesChilledOnBlock ? 1 : 0);
        EffectRules.Run(player, new ChargeEvent.Block(Spell: false) { Monster = m1, MonsterId = 701, HitAt = 5.0 });
        Assert.True(m1.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 5.0) > 0);
        Assert.True(m2.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 5.0) > 0);
        Assert.True(m3.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 5.0) > 0);
        Assert.Equal(0, m4.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 5.0));

        // Event debuff with of:"enemy" anchored on m3 (radius 20 -> m3 and m2, NOT m1 at dist 30 or m4) + enemies_area debuff hits all 4.
        using (EffectRules.Add([
            new("test_enemies_near_of_enemy", "Test enemies_near around enemy",
                [("stat", "local_display_nearby_allies_extra_damage_rolls")],
                [("hit", "{}")],
                [],
                [
                    ("debuff", "{\"debuff\":\"intimidated\"}", "enemies_near", "{\"radius\":20,\"of\":\"enemy\",\"count\":2}", "{}", "[{\"timer\":\"duration\",\"seconds\":4}]"),
                    ("debuff", "{\"debuff\":\"unnerved\"}", "enemies_area", "{}", "{}", "[{\"timer\":\"duration\",\"seconds\":4}]"),
                ])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.LocalDisplayNearbyAlliesExtraDamageRolls ? 1 : 0);
            EffectRules.Run(player, new HitLanded(Critical: false, Spell: false, Killed: false, SkillStats: null) { Monster = m3, MonsterId = 703, At = 20.0 });

            Assert.True(m3.IntimidatedUntil >= 24.0);
            Assert.True(m2.IntimidatedUntil >= 24.0);
            Assert.True(m1.IntimidatedUntil < 20.0);
            Assert.True(m4.IntimidatedUntil < 20.0);

            Assert.True(m1.UnnervedUntil >= 24.0);
            Assert.True(m2.UnnervedUntil >= 24.0);
            Assert.True(m3.UnnervedUntil >= 24.0);
            Assert.True(m4.UnnervedUntil >= 24.0);
        }
    }

    [Fact]
    public void Players_area_event_actions_reach_all_players_in_area()
    {
        OpenWorld();
        var instance = new InstanceState();
        var p1 = MakePlayer(40, 100, 100, instance);
        var p2 = MakePlayer(41, 350, 350, instance); // far away, same area
        p1.PlayerLife = 700;
        p2.PlayerLife = 700;

        using (EffectRules.Add([
            new("test_players_area_event", "Test players_area event recover",
                [("stat", "nearby_enemies_chilled_on_block")],
                [("block", "{}")],
                [],
                [("recover", "{\"pool\":\"life\"}", "players_area", "{}", "120", "[]")])
        ]))
        {
            EffectRules.Configure(p1, stat => stat == Stat.NearbyEnemiesChilledOnBlock ? 1 : 0);
            EffectRules.Run(p1, new ChargeEvent.Block(Spell: false));

            Assert.Equal(820u, p1.PlayerLife);
            Assert.Equal(820u, p2.PlayerLife);
        }
    }

    [Fact]
    public void Item_self_and_item_target_grants_attach_and_expire_cleanly()
    {
        OpenWorld();
        var player = MakePlayer(50, 100, 100);
        var sourceItem = new Item(0x1111u, ["Mods"], 0);
        var targetItem = new Item(0x2222u, ["Mods"], 0);

        using (EffectRules.Add([
            new("test_item_self_stand", "Test item_self standing grant",
                [("item", "local_display_aura_curse_effect_on_self_+%")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"item_self_bonus\",\"stats\":{\"base_maximum_life\":75}}}",
                    "item_self", "{}", "{}", "[{\"timer\":\"source\"}]")]),
            new("test_item_target_use", "Test item_target event grant",
                [("stat", "nearby_enemies_chilled_on_block")],
                [("item_use", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"item_target_bonus\",\"stats\":{\"base_maximum_life\":90}}}",
                    "item_target", "{}", "{}", "[{\"timer\":\"duration\",\"seconds\":5}]")]),
        ]))
        {
            var carrier = new EffectRules.Source(Game.ItemCarrier, (0x1111u, 1),
                stat => stat == Stat.LocalDisplayAuraCurseEffectOnSelfPlusPct ? 10 : 0,
                new Dictionary<string, double>(), sourceItem, "source item") { ItemId = 0x1111u };

            EffectRules.Configure(player, stat => stat == Stat.NearbyEnemiesChilledOnBlock ? 1 : 0, [carrier]);
            Assert.Equal(75, Game.ItemRuleStat(sourceItem, Stat.BaseMaximumLife));

            // Fire item_use on targetItem.
            EffectRules.Run(player, new ItemUseEvent(targetItem, 0x2222u, sourceItem, 0x1111u));
            Assert.Equal(90, Game.ItemRuleStat(targetItem, Stat.BaseMaximumLife));

            // Removing carrier ends standing item_self grant.
            EffectRules.Configure(player, _ => 0, []);
            Assert.Equal(0, Game.ItemRuleStat(sourceItem, Stat.BaseMaximumLife));

            // Advancing time past 5s expires timed item_target grant.
            Game.StepGrantsLocked(player, Game.ProjectileWorldTime(player) + 10.0);
            Assert.Equal(0, Game.ItemRuleStat(targetItem, Stat.BaseMaximumLife));
        }
    }

    [Fact]
    public void Area_target_supports_area_source_standing_and_timed_grants()
    {
        OpenWorld();
        var player = MakePlayer(60, 100, 100);

        // Area-source rule targeting "area" compiles via FxRules.AreaGrants with 0 refusals.
        var refused = new List<(string, string)>();
        var areaRow = new GameDataStore.FxRuleRow("test_area_source_to_area", "test", "Area self grant", null, "built",
            [("area", "map_item_drop_quantity_+%")],
            [("active", "{}")],
            [],
            [("grant", "{\"bundle\":{\"name\":\"area_iiq\",\"stats\":{\"map_item_drop_quantity_+%\":25}}}", "area", "{}", "{}", "[{\"timer\":\"source\"}]")])
            { Engine = "effects" };
        var grants = FxRules.AreaGrants([areaRow], (r, w) => refused.Add((r, w)));
        Assert.Empty(refused);
        var areaGrant = Assert.Single(grants);
        Assert.Equal("area", areaGrant.Target);

        // Player standing & timed grants targeting "area".
        using (EffectRules.Add([
            new("test_area_stand", "Test area standing grant",
                [("stat", "local_display_nearby_allies_extra_damage_rolls")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"area_stand_iiq\",\"stats\":{\"map_item_drop_quantity_+%\":40}}}",
                    "area", "{}", "{}", "[{\"timer\":\"source\"}]")]),
            new("test_area_timed", "Test area timed grant",
                [("stat", "nearby_enemies_chilled_on_block")],
                [("block", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"area_timed_iir\",\"stats\":{\"map_item_drop_rarity_+%\":55}}}",
                    "area", "{}", "{}", "[{\"timer\":\"duration\",\"seconds\":4}]")]),
        ]))
        {
            EffectRules.Configure(player, stat => stat is Stat.LocalDisplayNearbyAlliesExtraDamageRolls or Stat.NearbyEnemiesChilledOnBlock ? 1 : 0);
            Assert.Equal(40, Game.AreaRuleStat(player, Stat.MapItemDropQuantityPlusPct));

            EffectRules.Run(player, new ChargeEvent.Block(Spell: false) { HitAt = 10.0 });
            Assert.Equal(55, Game.AreaRuleStat(player, Stat.MapItemDropRarityPlusPct, now: 11.0));

            Game.StepGrantsLocked(player, 15.0);
            Assert.Equal(0, Game.AreaRuleStat(player, Stat.MapItemDropRarityPlusPct, now: 15.0));

            Game.ForgetGrants(player);
            Assert.Equal(0, Game.AreaRuleStat(player, Stat.MapItemDropQuantityPlusPct));
        }
    }

    [Fact]
    public void Ground_target_resolves_walkable_points_and_places_ground_patches()
    {
        OpenWorld();
        // Wall blocks all x > 115; walkable everywhere x <= 115.
        var player = MakePlayer(70, 100, 100, walkable: (x, _) => x <= 115);
        var enemy = AddEnemy(player, 801, 110, 100);
        var ev = new HitLanded(Critical: true, Spell: true, Killed: false, SkillStats: null) { Monster = enemy, MonsterId = 801, At = 5.0 };

        Assert.Equal([(100, 100)], Game.GroundPointsLocked(player, ev, "self", "self", 1, 0, 5.0));
        Assert.Equal([(110, 100)], Game.GroundPointsLocked(player, ev, "enemy", "self", 1, 0, 5.0));

        var randomPoints = Game.GroundPointsLocked(player, ev, "random", "self", 5, 30, 5.0);
        Assert.Equal(5, randomPoints.Length);
        foreach (var (x, _) in randomPoints) Assert.True(x <= 115, $"Expected walkable x <= 115, got {x}");

        // End-to-end rule placing 3 consecrated ground patches on walkable ground points.
        using (EffectRules.Add([
            new("test_ground_patch", "Test ground target patch",
                [("stat", "nearby_enemies_chilled_on_block")],
                [("block", "{}")],
                [],
                [("ground", "{\"kind\":\"consecrated_ground\",\"radius\":14}", "ground",
                    "{\"at\":\"random\",\"count\":3,\"radius\":20}", "{}", "[{\"timer\":\"duration\",\"seconds\":5}]")])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.NearbyEnemiesChilledOnBlock ? 1 : 0);
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false) { Monster = enemy, MonsterId = 801, HitAt = 5.0 });

            var patches = player.FlaskGrounds.Grounds;
            Assert.Equal(3, patches.Length);
            foreach (var patch in patches)
            {
                Assert.Equal(FlaskGrounds.Kind.ConsecratedGround, patch.Kind);
                Assert.True(patch.X <= 115, $"Expected walkable ground patch x <= 115, got {patch.X}");
            }
        }
    }
}
