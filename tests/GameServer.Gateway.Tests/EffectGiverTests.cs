using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class EffectGiverTests
{
    static readonly string[] AllNineGivers =
    [
        "stat", "item", "skill", "area", "passive", "buff", "currency", "always", "monster",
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
        var layout = new AreaLayout(1, "giver-test", 400, 400, x, y, null, []);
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

    static SpawnedMonster AddMonster(Player player, uint id, int x, int y, Dictionary<uint, int>? stats = null, uint life = 1000)
    {
        var m = new SpawnedMonster($"monster-{id}", new(x, y, 0), 0, 0, life)
        {
            ObjectId = id,
            Hostile = true,
            Mods = stats is null ? MonsterModSet.None : new([], [], new(stats)),
        };
        player.Area.Monsters[id] = m;
        return m;
    }

    [Fact]
    public void All_nine_fx_givers_are_marked_built_and_sql88_rules_compile_cleanly()
    {
        OpenWorld();

        var givers = new Dictionary<string, int>(StringComparer.Ordinal);
        var triggers = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var conn = new SqliteConnection($"Data Source={TestEnvironment.ScratchWorld};Mode=ReadOnly"))
        {
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, built FROM fx_givers";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) givers[reader.GetString(0)] = reader.GetInt32(1);
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, built FROM fx_triggers WHERE id IN ('death', 'item_use')";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) triggers[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        Assert.Equal(AllNineGivers.Length, givers.Count);
        foreach (string id in AllNineGivers)
        {
            Assert.True(givers.TryGetValue(id, out int built), $"Missing fx_givers row '{id}'");
            Assert.Equal(1, built);
        }
        Assert.Equal(1, triggers["death"]);
        Assert.Equal(1, triggers["item_use"]);

        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);
        Assert.False(refused.TryGetValue("area_player_onslaught_on_kill", out string? areaWhy), $"area_player_onslaught_on_kill refused: {areaWhy}");
        Assert.Contains(compiled, c => c.Rule == "area_player_onslaught_on_kill");

        var monsterRefused = new Dictionary<string, string>(StringComparer.Ordinal);
        var monsterRules = FxRules.MonsterRules(GameData.FxRules, (rule, why) => monsterRefused[rule] = why);
        Assert.Empty(monsterRefused);
        Assert.Contains(monsterRules, r => r.Rule == "monster_malediction_on_hit" && r.Trigger == "hit");
        Assert.Contains(monsterRules, r => r.Rule == "monster_frenzy_charges_to_allies_on_death" && r.Trigger == "death");
    }

    [Fact]
    public void Area_giver_fires_map_and_scarab_event_rules_on_kill()
    {
        OpenWorld();
        var instance = new InstanceState();
        instance.AreaStats(() => new Dictionary<uint, int>
        {
            [Stat.MapPlayerOnslaughtOnKillPct] = 100,
        });
        var player = MakePlayer(100, 100, 100, instance);

        EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
        Assert.False(Game.KillOnslaughtOf(player).Until > Game.AreaTime(player));

        EffectRules.Run(player, new ChargeEvent.Kill(MonsterRarity.Normal));
        Assert.True(Game.KillOnslaughtOf(player).Until > Game.AreaTime(player));
    }

    [Fact]
    public void Passive_giver_activates_from_allocated_passive_nodes()
    {
        OpenWorld();
        var row = ClientTables.Table("PassiveSkills")
            .First(r => !string.IsNullOrEmpty(r.Text("Id")) && r.Int("PassiveSkillGraphId") is > 0 and <= ushort.MaxValue);
        string passiveId = row.Text("Id")!;
        ushort graphId = (ushort)row.Int("PassiveSkillGraphId");

        var player = MakePlayer(110, 100, 100);
        using (EffectRules.Add([
            new("test_passive_giver", "Test passive giver",
                [("passive", passiveId)],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"passive_giver_life\",\"stats\":{\"base_maximum_life\":77}}}",
                    "self", "{}", "{}", "[{\"timer\":\"source\"}]")])
        ]))
        {
            // Before allocation: rule is inactive.
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            Assert.Equal(0, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.BaseMaximumLife));

            // Allocate passive node: rule activates.
            player.Character.Passives.Add(graphId);
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            Assert.Equal(77, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.BaseMaximumLife));

            // Unallocate passive node: rule deactivates.
            player.Character.Passives.Remove(graphId);
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            Assert.Equal(0, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.BaseMaximumLife));
        }
    }

    [Fact]
    public void Buff_giver_activates_while_buff_is_active_and_clears_when_gone()
    {
        OpenWorld();
        var player = MakePlayer(120, 100, 100);

        using (EffectRules.Add([
            new("test_buff_giver", "Test buff giver",
                [("buff", "onslaught")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"buff_giver_ms\",\"stats\":{\"base_movement_velocity_+%\":33}}}",
                    "self", "{}", "{}", "[{\"timer\":\"source\"}]")])
        ]))
        {
            double now = Game.AreaTime(player);
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            Assert.Equal(0, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

            // Onslaught turns on -> buff giver rule activates.
            Game.KillOnslaughtOf(player).Extend(now, 4.0);
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            Assert.Equal(33, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

            // Onslaught ends -> buff giver rule turns off.
            Game.KillOnslaughtOf(player).Until = now - 1.0;
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));
            Assert.Equal(0, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        }
    }

    [Fact]
    public void Currency_and_always_givers_fire_cleanly()
    {
        OpenWorld();
        var player = MakePlayer(130, 100, 100);
        player.PlayerLife = 600;
        var targetItem = new Item(0x4444u, ["Mods"], 0);

        using (EffectRules.Add([
            new("test_currency_giver", "Test currency giver",
                [("currency", "Chaos Orb")],
                [("item_use", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"chaos_orb_bonus\",\"stats\":{\"base_maximum_life\":88}}}",
                    "item_target", "{}", "{}", "[]")]),
            new("test_always_giver", "Test always giver",
                [("always", "")],
                [("block", "{}")],
                [],
                [("recover", "{\"pool\":\"life\"}", "self", "{}", "45", "[]")]),
        ]))
        {
            EffectRules.Configure(player, _ => 0, Game.RuleSources(player));

            // Wrong currency does not trigger Chaos Orb rule.
            EffectRules.Run(player, new ItemUseEvent(targetItem, 0x4444u, usedCurrency: "Orb of Alchemy"));
            Assert.Equal(0, Game.ItemRuleStat(targetItem, Stat.BaseMaximumLife));

            // Matching currency triggers rule on targetItem.
            EffectRules.Run(player, new ItemUseEvent(targetItem, 0x4444u, usedCurrency: "Chaos Orb"));
            Assert.Equal(88, Game.ItemRuleStat(targetItem, Stat.BaseMaximumLife));

            // Always giver fires on block with zero stats on the player.
            EffectRules.Run(player, new ChargeEvent.Block(Spell: false));
            Assert.Equal(645u, player.PlayerLife);
        }
    }

    [Fact]
    public void Recovery_flask_tracks_active_slot_for_flask_giver_rules()
    {
        OpenWorld();
        var player = MakePlayer(140, 100, 100);

        Assert.False(player.FlaskEffects.ActiveInSlot(0));
        Assert.False(player.FlaskEffects.ActiveInSlot(1));

        player.FlaskEffects.Start(new(Slot: 0, Buff: 1, BuffRow: 0, LifePerSecond: 100, ManaPerSecond: 0, Started: 1.0, Ends: 5.0));
        Assert.True(player.FlaskEffects.ActiveInSlot(0));
        Assert.False(player.FlaskEffects.ActiveInSlot(1));

        player.FlaskEffects.Advance(1.0, 6.0);
        Assert.False(player.FlaskEffects.ActiveInSlot(0));
    }

    [Fact]
    public void Monster_givers_run_active_hit_when_hit_and_death_rules()
    {
        OpenWorld();
        var player = MakePlayer(150, 100, 100);

        // 1. Real SQL 88 hit rule: monster_malediction_on_hit inflicts 4s Malediction (-10% damage, +10% damage taken) on player.
        var maledictor = AddMonster(player, 901, 110, 100, new() { [Stat.MapMonsterMaledictionOnHit] = 1 });
        double now = Game.AreaTime(player);
        Game.MonsterHitRulesLocked(player, 901, maledictor, spell: false, critical: false, blocked: false, melee: true, now);
        var pStats = Game.CharacterStatSources(player).Stats;
        Assert.Equal(-10, pStats.GetValueOrDefault(Stat.DamagePlusPct));
        Assert.Equal(10, pStats.GetValueOrDefault(Stat.BaseDamageTakenPlusPct));

        // 2. Real SQL 88 death rule: monster_frenzy_charges_to_allies_on_death grants Frenzy to nearby ally (dist 20 <= 50), not far ally (dist 100).
        var dying = AddMonster(player, 902, 100, 100, new() { [Stat.MonsterGrantsFrenzyChargesToAlliesWithinDistanceOnDeath] = 50 });
        var nearAlly = AddMonster(player, 903, 120, 100);
        var farAlly = AddMonster(player, 904, 200, 100);
        dying.Dead = true;
        dying.Life = 0;
        Game.MonsterDeathRulesLocked(player.Area, 902, dying, player, now);
        Assert.Equal(1, Game.MonsterChargesOf(nearAlly).Frenzy);
        Assert.Equal(0, Game.MonsterChargesOf(farAlly).Frenzy);

        // 3. Monster when_hit & active (standing aura) rules.
        using (EffectRules.Add([
            new("test_monster_when_hit", "Test monster when_hit",
                [("monster", "dummy_stat_display_nothing")],
                [("when_hit", "{}")],
                [],
                [
                    ("recover", "{\"pool\":\"life\",\"of\":\"maximum\"}", "self", "{}", "20", "[]"),
                    ("charge", "{\"type\":\"power\"}", "self", "{}", "1", "[]"),
                ]),
            new("test_monster_aura", "Test monster active aura",
                [("monster", "dummy_stat_display_nothing")],
                [("active", "{}")],
                [],
                [("grant", "{\"bundle\":{\"name\":\"monster_ms_aura\",\"stats\":{\"base_movement_velocity_+%\":30}}}",
                    "allies_near", "{\"radius\":40,\"exclude_self\":true}", "{}", "[{\"timer\":\"source\"}]")]),
        ]))
        {
            var champ = AddMonster(player, 905, 110, 100, new() { [Stat.DummyStatDisplayNothing] = 1 }, life: 1000);
            champ.Life = 500;

            // Monster when_hit heals 20% max life (500 -> 700) and gains 1 Power Charge.
            Game.MonsterWhenHitRulesLocked(player, 905, champ, spell: true, critical: false, melee: false, now);
            Assert.Equal(700u, champ.Life);
            Assert.Equal(1, Game.MonsterChargesOf(champ).Power);

            // Monster active standing aura reaches nearAlly (dist 10 from champ) but not farAlly (dist 90).
            var living = player.Area.SyncLivingMonsters();
            Game.StepMonsterRulesLocked(player.Area, living, now);
            Assert.Contains(nearAlly.TemporaryStats.Values, d => d.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) == 30);
            Assert.Empty(farAlly.TemporaryStats);

            // When champ dies, next step cleans up its standing aura from nearAlly (keeping its Frenzy charge stats intact).
            champ.Dead = true;
            champ.Life = 0;
            Game.StepMonsterRulesLocked(player.Area, player.Area.SyncLivingMonsters(), now + 1.0);
            Assert.DoesNotContain(nearAlly.TemporaryStats.Keys, k => k.StartsWith("mfx:", StringComparison.Ordinal));
        }
    }
}
