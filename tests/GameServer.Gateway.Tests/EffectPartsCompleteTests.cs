using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class EffectPartsCompleteTests
{
    static readonly string[] NewSql90Rules =
    [
        "polaric_left_ring_ash_on_ignite",
        "polaric_right_ring_frost_on_freeze",
        "recover_life_on_chill_non_chilled",
    ];

    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x, int y, string areaId = "parts-test", InstanceState? instance = null)
    {
        var resolvedInstance = instance ?? new InstanceState();
        var layout = new AreaLayout(1, areaId, 400, 400, x, y, null, []);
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

    [Fact]
    public void All_seven_fx_part_tables_are_100_percent_built_and_sql90_rules_compile_cleanly()
    {
        OpenWorld();

        var expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["fx_triggers"] = 17,
            ["fx_conditions"] = 34,
            ["fx_values"] = 10,
            ["fx_timers"] = 6,
            ["fx_targets"] = 11,
            ["fx_actions"] = 19,
            ["fx_givers"] = 9,
        };

        using (var conn = new SqliteConnection($"Data Source={TestEnvironment.ScratchWorld};Mode=ReadOnly"))
        {
            conn.Open();
            foreach (var (table, minCount) in expectedCounts)
            {
                using var totalCmd = conn.CreateCommand();
                totalCmd.CommandText = $"SELECT COUNT(*), SUM(CASE WHEN built = 1 THEN 1 ELSE 0 END) FROM {table}";
                using var reader = totalCmd.ExecuteReader();
                Assert.True(reader.Read(), $"{table} query returned no rows");
                int total = reader.GetInt32(0);
                int built = reader.GetInt32(1);
                Assert.True(total >= minCount, $"{table} expected at least {minCount} rows, found {total}");
                Assert.Equal(total, built);
            }
        }

        var refused = new List<(string Rule, string Reason)>();
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused.Add((rule, why)));
        foreach (string id in NewSql90Rules)
        {
            Assert.DoesNotContain(refused, r => r.Rule == id);
            Assert.Contains(compiled, c => c.Rule == id);
        }
    }

    [Fact]
    public void Remaining_triggers_critical_area_enter_area_made_custom_and_death_fire_end_to_end()
    {
        OpenWorld();
        using var rules = EffectRules.Add([
            new("test_critical_trigger", "Count on critical strike",
                [("stat", "dummy_stat_display_nothing")],
                [("critical", "{}")],
                [],
                [("count", "{\"name\":\"crit_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_area_enter_trigger", "Count on entering a map",
                [("stat", "dummy_stat_display_nothing")],
                [("area_enter", "{}")],
                [(0, "area_is", false, "{\"kind\":\"map\"}")],
                [("count", "{\"name\":\"maps_entered\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_area_made_trigger", "Count on area generated",
                [("stat", "dummy_stat_display_nothing")],
                [("area_made", "{}")],
                [(0, "area_is", false, "{\"kind\":\"map\"}")],
                [("count", "{\"name\":\"maps_made\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_raise_chain_source", "Raise custom chain event on hit",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [],
                [("raise", "{\"event\":\"chain_ping\"}", "self", "{}", "{}", "[{\"timer\":\"window\",\"seconds\":6}]")]),
            new("test_custom_chain_target", "Listen for custom chain_ping event",
                [("stat", "dummy_stat_display_nothing")],
                [("custom", "{\"name\":\"chain_ping\"}")],
                [],
                [("count", "{\"name\":\"chain_pongs\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_death_trigger", "Count on self death",
                [("stat", "dummy_stat_display_nothing")],
                [("death", "{\"whose\":\"self\"}")],
                [],
                [("count", "{\"name\":\"self_deaths\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
        ]);

        var player = MakePlayer(1, 100, 100);
        var enemy = AddEnemy(player, 2, 110, 100);
        EffectRules.Configure(player, key => key == Stat.DummyStatDisplayNothing ? 1 : 0);

        // Non-critical hit: triggers raise -> custom chain_ping, NOT critical trigger.
        EffectRules.Run(player, new HitLanded(Critical: false, Spell: false, Killed: false, SkillStats: null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(0, Game.RuleCounterValue(player, "crit_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "chain_pongs"));

        // Critical hit: triggers both critical and chain.
        EffectRules.Run(player, new HitLanded(Critical: true, Spell: false, Killed: false, SkillStats: null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(1, Game.RuleCounterValue(player, "crit_hits"));
        Assert.Equal(2, Game.RuleCounterValue(player, "chain_pongs"));

        // area_enter: town fails area_is=map, map passes.
        EffectRules.Run(player, new AreaEnterEvent("1_1_town", 1, IsTown: true, IsHideout: false, IsMap: false, IsLeagueArea: false));
        Assert.Equal(0, Game.RuleCounterValue(player, "maps_entered"));
        EffectRules.Run(player, new AreaEnterEvent("MapWorldsBeach", 68, IsTown: false, IsHideout: false, IsMap: true, IsLeagueArea: false));
        Assert.Equal(1, Game.RuleCounterValue(player, "maps_entered"));

        // area_made: map passes.
        EffectRules.Run(player, new AreaMadeEvent("MapWorldsBeach", 68, IsMap: true, IsLeagueArea: false));
        Assert.Equal(1, Game.RuleCounterValue(player, "maps_made"));

        // death: minion does not fire "whose: self"; self does.
        Game.RaiseDeathRuleEvent(player, "minion");
        Assert.Equal(0, Game.RuleCounterValue(player, "self_deaths"));
        Game.RaiseDeathRuleEvent(player, "self");
        Assert.Equal(1, Game.RuleCounterValue(player, "self_deaths"));
    }

    [Fact]
    public void Low_life_full_life_during_flask_has_buff_and_recently_conditions_gate_rules_accurately()
    {
        OpenWorld();
        using var rules = EffectRules.Add([
            new("test_low_life_cond", "Count when on low life",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "low_life", false, "{}")],
                [("count", "{\"name\":\"low_life_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_full_life_cond", "Count when on full life",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "full_life", false, "{}")],
                [("count", "{\"name\":\"full_life_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_has_buff_cond", "Count while having Onslaught",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "has_buff", false, "{\"buff\":\"onslaught\"}")],
                [("count", "{\"name\":\"onslaught_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_during_flask_cond", "Count during any flask effect",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "during_flask", false, "{\"which\":\"any\"}")],
                [("count", "{\"name\":\"flask_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_recently_cond", "Count when custom event happened within 10s",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "recently", false, "{\"event\":\"custom_mark_ev\",\"seconds\":10}")],
                [("count", "{\"name\":\"recent_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
        ]);

        var player = MakePlayer(1, 100, 100);
        var enemy = AddEnemy(player, 2, 110, 100);
        EffectRules.Configure(player, key => key == Stat.DummyStatDisplayNothing ? 1 : 0);

        // Full life (1000/1000), no onslaught, no flask, no recent event.
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(0, Game.RuleCounterValue(player, "low_life_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "full_life_hits"));
        Assert.Equal(0, Game.RuleCounterValue(player, "onslaught_hits"));
        Assert.Equal(0, Game.RuleCounterValue(player, "flask_hits"));
        Assert.Equal(0, Game.RuleCounterValue(player, "recent_hits"));

        // Drop to low life (400/1000), grant Onslaught, activate a life flask in slot 0, and record recent event.
        player.PlayerLife = 400;
        Game.KillOnslaughtOf(player).Extend(Game.AreaTime(player), 6);
        var lifeFlask = ItemCatalog.Create(Game.ItemsFor(player).Find("Small Life Flask")!);
        Game.ItemsOf(player).Add(PlayerInventories.Flask, 0, 0, lifeFlask);
        player.FlaskEffects.Start(new(Slot: 0, Buff: 1, BuffRow: 0, LifePerSecond: 100, ManaPerSecond: 0, Started: Game.AreaTime(player), Ends: Game.AreaTime(player) + 5));
        player.RecentEvents.Record("custom_mark_ev", Game.ProjectileWorldTime(player), 10);

        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(1, Game.RuleCounterValue(player, "low_life_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "full_life_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "onslaught_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "flask_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "recent_hits"));
    }

    [Fact]
    public void Item_is_uses_and_worn_slot_polaric_devastation_rules_work_accurately()
    {
        OpenWorld();
        using var rules = EffectRules.Add([
            new("test_item_is_rare_shaper", "Corrupt rare uncorrupted Shaper target item",
                [("stat", "dummy_stat_display_nothing")],
                [("item_use", "{}")],
                [(0, "item_is", false, "{\"rarity\":\"rare\",\"corrupted\":false,\"influenced\":\"shaper\"}")],
                [("count", "{\"name\":\"item_matched\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_finite_uses", "Rule with 2 finite uses",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "uses", false, "{\"count\":2}")],
                [("count", "{\"name\":\"limited_uses\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
        ]);

        var player = MakePlayer(1, 100, 100);
        var enemy = AddEnemy(player, 2, 110, 100);
        EffectRules.Configure(player, key => key == Stat.DummyStatDisplayNothing ? 1 : 0);

        // item_is test
        var ringBase = Game.ItemsFor(player).Find("Ruby Ring")!;
        var rareShaper = ItemCatalog.Create(ringBase) with { Rarity = ItemRarity.Rare, Corrupted = false, Influences = ItemInfluence.Shaper };
        var corruptedShaper = rareShaper with { Corrupted = true };
        var normalItem = ItemCatalog.Create(ringBase) with { Rarity = ItemRarity.Normal };

        EffectRules.Run(player, new ItemUseEvent(normalItem, 10));
        EffectRules.Run(player, new ItemUseEvent(corruptedShaper, 11));
        Assert.Equal(0, Game.RuleCounterValue(player, "item_matched"));
        EffectRules.Run(player, new ItemUseEvent(rareShaper, 12));
        Assert.Equal(1, Game.RuleCounterValue(player, "item_matched"));

        // uses test: fires twice, stops on third
        for (int i = 0; i < 4; i++)
            EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(2, Game.RuleCounterValue(player, "limited_uses"));

        // Real SQL 90 Polaric Devastation rules via worn_slot (Ring1 = left_ring, Ring2 = right_ring)
        var leftRingItem = ItemCatalog.Create(ringBase);
        var rightRingItem = ItemCatalog.Create(ringBase);
        var leftSource = new EffectRules.Source(Game.ItemCarrier, ("ring-left", 1),
            k => k == Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy ? 5 : 0,
            new Dictionary<string, double>(), leftRingItem, "left ring") { ItemId = 101, Slot = PlayerInventories.Ring1 };
        var wrongSlotLeftSource = new EffectRules.Source(Game.ItemCarrier, ("ring-left-wrong", 2),
            k => k == Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy ? 5 : 0,
            new Dictionary<string, double>(), leftRingItem, "right ring") { ItemId = 102, Slot = PlayerInventories.Ring2 };
        var rightSource = new EffectRules.Source(Game.ItemCarrier, ("ring-right", 3),
            k => k == Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy ? 5 : 0,
            new Dictionary<string, double>(), rightRingItem, "right ring") { ItemId = 103, Slot = PlayerInventories.Ring2 };

        // Wrong slot (Ring2) does NOT cover in Ash on ignite.
        EffectRules.Configure(player, _ => 0, [wrongSlotLeftSource]);
        EffectRules.Run(player, new ChargeEvent.Inflict("ignite") { Monster = enemy, MonsterId = 2 });
        Assert.True(enemy.CoveredInAshUntil <= Game.ProjectileWorldTime(player));

        // Left slot (Ring1) covers in Ash for 5s on ignite; Right slot (Ring2) covers in Frost for 5s on freeze.
        EffectRules.Configure(player, _ => 0, [leftSource, rightSource]);
        EffectRules.Run(player, new ChargeEvent.Inflict("ignite") { Monster = enemy, MonsterId = 2 });
        Assert.True(enemy.CoveredInAshUntil > Game.ProjectileWorldTime(player));
        EffectRules.Run(player, new ChargeEvent.Inflict("freeze") { Monster = enemy, MonsterId = 2 });
        Assert.True(enemy.CoveredInFrostUntil > Game.ProjectileWorldTime(player));
    }

    [Fact]
    public void Enemy_state_at_death_immune_avoids_and_was_not_chilled_before_work_accurately()
    {
        OpenWorld();
        using var rules = EffectRules.Add([
            new("test_death_chilled", "Count when killed enemy was chilled at death",
                [("stat", "dummy_stat_display_nothing")],
                [("kill", "{}")],
                [(0, "enemy_state_at_death", false, "{\"is\":\"chilled\"}")],
                [("count", "{\"name\":\"chilled_kills\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_enemy_not_immune_maim", "Count when enemy is not immune to maim",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "enemy_immune", true, "{\"to\":\"maim\"}")],
                [("count", "{\"name\":\"maimable_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
            new("test_enemy_not_avoids_maim", "Count when enemy does not avoid maim",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [(0, "enemy_avoids", true, "{\"to\":\"maim\"}")],
                [("count", "{\"name\":\"unavoided_hits\",\"change\":\"add\"}", "self", "{}", "1", "[]")]),
        ]);

        var player = MakePlayer(1, 100, 100);
        player.PlayerLife = 500;
        var normalEnemy = AddEnemy(player, 2, 110, 100);
        var immuneEnemy = AddEnemy(player, 3, 115, 100);
        immuneEnemy.SetTemporaryStats("test-immune", new Dictionary<uint, int>
        {
            [Stat.ImmuneToMaim] = 1,
            [Stat.AvoidMaimPctChance] = 100,
        });

        EffectRules.Configure(player, key => key switch
        {
            Stat.DummyStatDisplayNothing => 1,
            Stat.RecoverPctLifeWhenYouChillANonChilledEnemy => 10,
            _ => 0,
        });

        // enemy_state_at_death
        EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal) { Chilled = false });
        Assert.Equal(0, Game.RuleCounterValue(player, "chilled_kills"));
        EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal) { Chilled = true });
        Assert.Equal(1, Game.RuleCounterValue(player, "chilled_kills"));

        // enemy_immune + enemy_avoids
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = immuneEnemy, MonsterId = 3 });
        Assert.Equal(0, Game.RuleCounterValue(player, "maimable_hits"));
        Assert.Equal(0, Game.RuleCounterValue(player, "unavoided_hits"));
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = normalEnemy, MonsterId = 2 });
        Assert.Equal(1, Game.RuleCounterValue(player, "maimable_hits"));
        Assert.Equal(1, Game.RuleCounterValue(player, "unavoided_hits"));

        // Real SQL 90 Cold Mastery rule: recover_%_life_when_you_chill_a_non_chilled_enemy
        EffectRules.Run(player, new ChargeEvent.Inflict("chill") { Monster = normalEnemy, MonsterId = 2, WasNotChilledBefore = false });
        Assert.Equal(500u, player.PlayerLife);
        EffectRules.Run(player, new ChargeEvent.Inflict("chill") { Monster = normalEnemy, MonsterId = 2, WasNotChilledBefore = true });
        Assert.Equal(600u, player.PlayerLife);
    }

    [Fact]
    public void Values_area_level_and_quantity_evaluate_accurately()
    {
        OpenWorld();
        using var rules = EffectRules.Add([
            new("test_area_level_value", "Add area_level to counter on hit",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [],
                [("count", "{\"name\":\"area_lvl_sum\",\"change\":\"set\"}", "self", "{}", "{\"from\":\"area_level\",\"scale\":1}", "[]")]),
            new("test_quantity_pool_value", "Add 10% of maximum_life quantity to counter on hit",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [],
                [("count", "{\"name\":\"qty_life_tenth\",\"change\":\"set\"}", "self", "{}", "{\"from\":\"quantity\",\"id\":\"maximum_life\",\"scale\":0.1}", "[]")]),
            new("test_quantity_formula_value", "Read ignite_duration_seconds constant quantity",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [],
                [("count", "{\"name\":\"qty_ignite_dur\",\"change\":\"set\"}", "self", "{}", "{\"from\":\"quantity\",\"id\":\"ignite_duration_seconds\"}", "[]")]),
        ]);

        // "1_1_2" (The Coast, Act 1) has a positive ServerLevels.AreaLevel.
        var player = MakePlayer(1, 100, 100, areaId: "1_1_2");
        int expectedAreaLevel = ServerLevels.AreaLevel("1_1_2");
        Assert.True(expectedAreaLevel > 0);
        var enemy = AddEnemy(player, 2, 110, 100);
        EffectRules.Configure(player, key => key == Stat.DummyStatDisplayNothing ? 1 : 0);

        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(expectedAreaLevel, Game.RuleCounterValue(player, "area_lvl_sum"));
        Assert.Equal(100, Game.RuleCounterValue(player, "qty_life_tenth"));
        Assert.Equal(4, Game.RuleCounterValue(player, "qty_ignite_dur"));
    }

    [Fact]
    public void Timers_delay_and_repeat_execute_on_schedule_for_both_events_and_active_rules()
    {
        OpenWorld();
        using var rules = EffectRules.Add([
            new("test_delay_timer", "Delayed counter increment after 2s",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [],
                [("count", "{\"name\":\"delayed_count\",\"change\":\"add\"}", "self", "{}", "1", "[{\"timer\":\"delay\",\"seconds\":2}]")]),
            new("test_event_repeat_timer", "Repeating counter increment 3 times every 1s",
                [("stat", "dummy_stat_display_nothing")],
                [("hit", "{}")],
                [],
                [("count", "{\"name\":\"repeat_event_count\",\"change\":\"add\"}", "self", "{}", "1", "[{\"timer\":\"repeat\",\"seconds\":1,\"count\":3}]")]),
            new("test_standing_repeat_timer", "Active pulse every 1s while worn",
                [("stat", "dummy_stat_display_nothing")],
                [("active", "{}")],
                [],
                [("count", "{\"name\":\"standing_pulses\",\"change\":\"add\"}", "self", "{}", "1", "[{\"timer\":\"repeat\",\"seconds\":1}]")]),
        ]);

        var player = MakePlayer(1, 100, 100);
        var enemy = AddEnemy(player, 2, 110, 100);
        double t0 = Game.ProjectileWorldTime(player);
        EffectRules.Configure(player, key => key == Stat.DummyStatDisplayNothing ? 1 : 0);

        // Fire hit at t0:
        // - delayed_count: 0 now, 1 at t0 + 2
        // - repeat_event_count: 1 immediately, 2 at t0 + 1, 3 at t0 + 2, stays 3 at t0 + 5
        // - standing_pulses: fires at t0, t0 + 1, t0 + 2 while standing
        EffectRules.Run(player, new HitLanded(false, false, false, null) { Monster = enemy, MonsterId = 2 });
        Assert.Equal(0, Game.RuleCounterValue(player, "delayed_count", t0));
        Assert.Equal(1, Game.RuleCounterValue(player, "repeat_event_count", t0));

        Game.StepGrantsLocked(player, t0 + 1.05);
        Assert.Equal(0, Game.RuleCounterValue(player, "delayed_count", t0 + 1.05));
        Assert.Equal(2, Game.RuleCounterValue(player, "repeat_event_count", t0 + 1.05));
        Assert.Equal(2, Game.RuleCounterValue(player, "standing_pulses", t0 + 1.05));

        Game.StepGrantsLocked(player, t0 + 2.05);
        Assert.Equal(1, Game.RuleCounterValue(player, "delayed_count", t0 + 2.05));
        Assert.Equal(3, Game.RuleCounterValue(player, "repeat_event_count", t0 + 2.05));
        Assert.Equal(3, Game.RuleCounterValue(player, "standing_pulses", t0 + 2.05));

        // Remove the stat: standing pulse stops immediately; event repeat already finished at 3.
        EffectRules.Configure(player, _ => 0);
        Game.StepGrantsLocked(player, t0 + 5.05);
        Assert.Equal(1, Game.RuleCounterValue(player, "delayed_count", t0 + 5.05));
        Assert.Equal(3, Game.RuleCounterValue(player, "repeat_event_count", t0 + 5.05));
        Assert.Equal(3, Game.RuleCounterValue(player, "standing_pulses", t0 + 5.05));
    }
}
