using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class EffectActionTests
{
    static readonly string[] AllNineteenActions =
    [
        "quantity", "buff", "charge", "skill", "damage", "recover", "ground",
        "projectile", "summon", "item", "area", "drop", "count", "raise", "remove",
        "debuff", "curse", "ailment", "grant",
    ];

    static readonly string[] NewSql89Rules =
    [
        "nearby_allies_have_onslaught",
        "nearby_enemies_onslaught_on_kill",
        "nearby_enemies_unholy_might_on_kill",
        "flask_remove_curses_on_use",
    ];

    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x, int y, InstanceState? instance = null)
    {
        var resolvedInstance = instance ?? new InstanceState();
        var layout = new AreaLayout(1, "action-test", 400, 400, x, y, null, []);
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
    public void All_nineteen_fx_actions_are_marked_built_and_sql89_rules_compile_cleanly()
    {
        OpenWorld();

        var actions = new Dictionary<string, int>(StringComparer.Ordinal);
        int counterValBuilt = 0;
        using (var conn = new SqliteConnection($"Data Source={TestEnvironment.ScratchWorld};Mode=ReadOnly"))
        {
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, built FROM fx_actions";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) actions[reader.GetString(0)] = reader.GetInt32(1);
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT built FROM fx_values WHERE id = 'counter'";
                counterValBuilt = Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        Assert.True(actions.Count >= AllNineteenActions.Length, $"Expected at least {AllNineteenActions.Length} fx_actions, found {actions.Count}");
        foreach (var (id, built) in actions)
            Assert.Equal(1, built);
        foreach (string id in AllNineteenActions)
        {
            Assert.True(actions.TryGetValue(id, out int built), $"Missing fx_actions row '{id}'");
            Assert.Equal(1, built);
        }
        Assert.Equal(1, counterValBuilt);

        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);
        var compiledIds = compiled.Select(c => c.Rule).ToHashSet(StringComparer.Ordinal);
        foreach (string ruleId in NewSql89Rules)
        {
            Assert.False(refused.TryGetValue(ruleId, out string? why), $"Rule '{ruleId}' was refused: {why}");
            Assert.Contains(ruleId, compiledIds);
            var row = Assert.Single(GameData.FxRules, r => r.Id == ruleId);
            Assert.Equal("effects", row.Engine);
        }
    }

    [Fact]
    public void Count_action_tracks_caps_expires_and_feeds_counter_values()
    {
        OpenWorld();
        var player = MakePlayer(200, 100, 100);
        player.PlayerLife = 500;

        using (EffectRules.Add([
            new("test_count_add_and_heal", "Stack counter and heal per stack",
                [("stat", "dummy_stat_display_nothing")],
                [("block", "{}")],
                [],
                [
                    ("count", "{\"name\":\"focus_stacks\",\"change\":\"add\",\"max\":3}", "self", "{}", "1", "[{\"timer\":\"duration\",\"seconds\":5}]"),
                    ("recover", "{\"pool\":\"life\"}", "self", "{}", "{\"fixed\":10,\"per\":\"counter:focus_stacks\"}", "[]"),
                ])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);

            EffectRules.Run(player, new ChargeEvent.Block(Spell: false));
            Assert.Equal(1, Game.RuleCounterValue(player, "focus_stacks"));
            Assert.Equal(510u, player.PlayerLife); // +10 * 1

            EffectRules.Run(player, new ChargeEvent.Block(Spell: false));
            Assert.Equal(2, Game.RuleCounterValue(player, "focus_stacks"));
            Assert.Equal(530u, player.PlayerLife); // +10 * 2

            EffectRules.Run(player, new ChargeEvent.Block(Spell: false));
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false)); // capped at max=3
            Assert.Equal(3, Game.RuleCounterValue(player, "focus_stacks"));
            Assert.Equal(590u, player.PlayerLife); // +30 + 30

            // Expires after duration.
            Assert.Equal(0, Game.RuleCounterValue(player, "focus_stacks", now: Game.ProjectileWorldTime(player) + 10.0));
        }
    }

    [Fact]
    public void Summon_action_spawns_minions_and_enforces_limit()
    {
        OpenWorld();
        var player = MakePlayer(210, 100, 100);

        using (EffectRules.Add([
            new("test_summon_spiders", "Summon spider minions with limit 3",
                [("stat", "dummy_stat_display_nothing")],
                [("kill", "{}")],
                [],
                [("summon", "{\"which\":\"SpiderMinion\",\"count\":2,\"limit\":3}", "self", "{}", "{}", "[{\"timer\":\"duration\",\"seconds\":10}]")])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);

            EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal));
            Assert.Equal(2, player.Minions.All.Count(m => m.Skill == "SpiderMinion"));

            // Second kill would add 2 more (total 4), so limit=3 retires 1 oldest -> exactly 3 alive.
            EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal));
            Assert.Equal(3, player.Minions.All.Count(m => m.Skill == "SpiderMinion" && !m.Monster.Dead));
        }
    }

    [Fact]
    public void Drop_action_places_items_on_ground()
    {
        OpenWorld();
        var instance = new InstanceState();
        var player = MakePlayer(220, 100, 100, instance);

        using (EffectRules.Add([
            new("test_drop_chaos", "Drop Chaos Orb on kill",
                [("stat", "dummy_stat_display_nothing")],
                [("kill", "{}")],
                [],
                [("drop", "{\"what\":\"Chaos Orb\",\"count\":2,\"stack\":3}", "self", "{}", "{}", "[]")])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Rare));

            var droppedIds = player.Minions.OutputQueue
                .Where(o => o.Kind == PlayerMinions.OutputKind.GroundItem && o.TargetId is not null)
                .Select(o => o.TargetId!.Value)
                .ToList();
            Assert.Equal(2, droppedIds.Count);
            foreach (uint id in droppedIds)
            {
                var worldItem = instance.Ground.Get(id);
                Assert.NotNull(worldItem);
                Assert.Equal((ushort)3, worldItem!.Item.StackSize);
            }
        }
    }

    [Fact]
    public void Projectile_action_fires_patterns_and_damages_enemies()
    {
        OpenWorld();
        var player = MakePlayer(230, 100, 100);
        var enemy = AddEnemy(player, 950, 120, 100, life: 1000);

        using (EffectRules.Add([
            new("test_projectile_nova", "Fire 4 nova projectiles on block",
                [("stat", "dummy_stat_display_nothing")],
                [("block", "{}")],
                [],
                [("projectile", "{\"which\":\"Spark\",\"pattern\":\"nova\",\"count\":4,\"range\":50,\"damage_type\":\"lightning\",\"damage\":100}",
                    "self", "{}", "{}", "[]")])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false) { Monster = enemy, MonsterId = 950 });

            var fired = Game.RuleProjectilesOf(player);
            Assert.Equal(4, fired.Count);
            Assert.True(enemy.Life < 1000u, $"Expected nova projectile to damage enemy at (120,100), life still {enemy.Life}");
        }
    }

    [Fact]
    public void Item_action_modifies_sockets_quality_rarity_corrupt_and_use_up()
    {
        OpenWorld();
        var player = MakePlayer(240, 100, 100);
        var targetItem = new Item(0x5555u, ["Mods", "Sockets", "Quality"], 0)
        {
            Rarity = ItemRarity.Normal,
            Quality = 5,
            Sockets = [new(SocketColour.Red, null), new(SocketColour.Green, null)],
        };
        var currencyItem = new Item(0x6666u, ["Stack"], 0) { StackSize = 5 };

        using (EffectRules.Add([
            new("test_item_craft", "Test item crafting actions",
                [("currency", "Vaal Test Orb")],
                [("item_use", "{}")],
                [],
                [
                    ("item", "{\"what\":\"set_sockets\"}", "item_target", "{}", "0", "[]"),
                    ("item", "{\"what\":\"add_quality\"}", "item_target", "{}", "10", "[]"),
                    ("item", "{\"what\":\"set_rarity\",\"rarity\":\"rare\"}", "item_target", "{}", "{}", "[]"),
                    ("item", "{\"what\":\"corrupt\"}", "item_target", "{}", "{}", "[]"),
                    ("item", "{\"what\":\"use_up\"}", "item_self", "{}", "1", "[]"),
                ])
        ]))
        {
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            EffectRules.Run(player, new ItemUseEvent(targetItem, 0x5555u, currencyItem, 0x6666u, usedCurrency: "Vaal Test Orb"));

            var modified = Game.ModifiedItemOf(targetItem);
            Assert.Empty(modified.Sockets);
            Assert.Equal((byte)15, modified.Quality);
            Assert.Equal(ItemRarity.Rare, modified.Rarity);
            Assert.True(modified.Corrupted);
            Assert.Equal((ushort)4, Game.ModifiedItemOf(currencyItem).StackSize);
        }
    }

    [Fact]
    public void Area_action_adds_stats_patches_and_packs()
    {
        OpenWorld();
        var player = MakePlayer(250, 100, 100);

        using (EffectRules.Add([
            new("test_area_actions", "Test area action changes",
                [("stat", "dummy_stat_display_nothing")],
                [("block", "{}")],
                [],
                [
                    ("area", "{\"what\":\"change_drops\",\"param\":\"quantity\"}", "area", "{}", "35", "[{\"timer\":\"duration\",\"seconds\":6}]"),
                    ("area", "{\"what\":\"add_patches\",\"kind\":\"chilled_ground\",\"count\":2,\"radius\":25}", "area", "{}", "{}", "[{\"timer\":\"duration\",\"seconds\":6}]"),
                    ("area", "{\"what\":\"add_packs\",\"count\":3,\"radius\":30}", "area", "{}", "{}", "[]"),
                ])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false));

            Assert.Equal(35, Game.AreaRuleStat(player, Stat.MapItemDropQuantityPlusPct));
            Assert.Equal(2, player.FlaskGrounds.Grounds.Count(g => g.Kind == FlaskGrounds.Kind.ChilledGround));
            Assert.Equal(3, player.Area.Monsters.Count);
        }
    }

    [Fact]
    public void Buff_in_bundle_and_expanded_remove_work_end_to_end()
    {
        OpenWorld();
        var instance = new InstanceState();
        var player = MakePlayer(260, 100, 100, instance);
        var ally = MakePlayer(261, 120, 100, instance);
        var enemy = AddEnemy(player, 960, 115, 100);

        // 1. Real SQL 89 rule: nearby_allies_have_onslaught uses {"bundle":{"buff":"onslaught"}}.
        EffectRules.Configure(player, stat => stat == Stat.NearbyAlliesHaveOnslaught ? 1 : 0);
        Game.StepGrantsLocked(player, 1.0);
        Assert.Equal(20, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.AttackSpeedPlusPct));
        Assert.Equal(20, Game.CharacterStatSources(ally).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        EffectRules.Configure(player, _ => 0);
        Game.ForgetGrants(player);

        // 2. Real SQL 89 rule: nearby_enemies_unholy_might_on_kill uses {"bundle":{"buff":"unholy_might"}}.
        EffectRules.Configure(player, stat => stat == Stat.ChanceToGrantNearbyEnemiesUnholyMightOnKillPct ? 100 : 0);
        EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal));
        Assert.Contains(enemy.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsChaos) == 30);

        // 3. Expanded remove: clears enemy charges, enemy curses, and player onslaught buff.
        Game.GrantMonsterChargeLocked(player.Area, 960, enemy, ChargeType.Frenzy, 1.0, 2);
        Assert.Equal(2, Game.MonsterChargesOf(enemy).Frenzy);
        double now = Game.AreaTime(player);
        Game.KillOnslaughtOf(player).Extend(now, 5.0);
        Assert.True(Game.KillOnslaughtOf(player).Until > now);

        using (EffectRules.Add([
            new("test_remove_all_kinds", "Test expanded remove",
                [("stat", "dummy_stat_display_nothing")],
                [("block", "{}")],
                [],
                [
                    ("remove", "{\"what\":\"charges\"}", "enemy", "{}", "{}", "[]"),
                    ("remove", "{\"what\":\"onslaught\"}", "self", "{}", "{}", "[]"),
                ])
        ]))
        {
            EffectRules.Configure(player, stat => stat == Stat.DummyStatDisplayNothing ? 1 : 0);
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false) { Monster = enemy, MonsterId = 960 });

            Assert.Equal(0, Game.MonsterChargesOf(enemy).Frenzy);
            Assert.False(Game.KillOnslaughtOf(player).Until > Game.AreaTime(player));
        }
    }
}
