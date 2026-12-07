using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class EffectRulesEngineTests
{
    static void EnsureLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
    }

    static int ScalarInt(string sql)
    {
        using var conn = new SqliteConnection($"Data Source={TestEnvironment.ScratchWorld};Mode=ReadOnly");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public void UnifiedEngineLoadsAllRulesAndSupportsJsonAndCSharpModHooks()
    {
        EnsureLoaded();

        // Single-engine invariants: no effect_rules table, no engine column, all 400+ rules validate cleanly.
        Assert.Equal(0, ScalarInt("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='effect_rules'"));
        Assert.Equal(0, ScalarInt("SELECT COUNT(*) FROM pragma_table_info('fx_rules') WHERE name='engine'"));
        Assert.True(ScalarInt("SELECT COUNT(*) FROM fx_rules WHERE enabled = 1 AND status = 'built'") >= 390);
        Assert.True(ScalarInt("SELECT COUNT(*) FROM fx_modifiers") >= 2800);
        Assert.True(ScalarInt("SELECT COUNT(*) FROM fx_quantities WHERE formula = 'table'") >= 700);
        Assert.True(ScalarInt("SELECT COUNT(*) FROM fx_stats WHERE handled <> 'none'") >= 11000);
        Assert.True(GameData.FxRules.Count >= 390);
        Assert.True(GameData.FxSkillStats.Count >= 300);
        EffectRules.Validate(GameData.Current);

        Assert.NotNull(EffectRules.GetRule("has_ghost_furnace"));
        Assert.Equal(3, Game.PlayerSelfCurseLimit(k => k == Stat.NumberOfAdditionalCursesAllowedOnSelf ? 2 : 0));

        // JSON ModFxData + disable_rules + expanded table overlays + clean dispose cleanup.
        const string modId = "effect-rules-engine-test-mod";
        const string testRuleStat = "fishing_abyssal_fish";
        const string testQuantityId = "effect_rules_test_formula";
        Assert.Null(EffectRules.GetRule(testRuleStat));

        int baseRev = EffectRules.Revision;
        int baseSkillStatsCount = GameData.FxSkillStats.Count;
        string json = """
        {
          "disable_rules": ["phasing_on_kill"],
          "rules": [
            {
              "id": "custom_test_onslaught_on_kill",
              "title": "Test Mod Onslaught on Kill",
              "sources": [{ "kind": "stat", "key": "fishing_abyssal_fish" }],
              "when": [{ "trigger": "kill", "args": {} }],
              "if": [],
              "do": [{ "action": "buff", "args": { "buff": "phasing" }, "target": "self", "timers": [{ "timer": "duration", "seconds": { "fixed": 4 } }] }]
            }
          ],
          "quantities": { "effect_rules_test_formula": "x * 3 + 5" },
          "skill_stats": [{ "stat": "test_mod_fireball_damage_pct", "skill": "fireball", "gives": "damage_+%", "scale": 1.0 }],
          "lines": { "TestUnscalableLineMod": true }
        }
        """;

        using (var _ = ModFxData.LoadJson(modId, json, ownHandle: true))
        {
            Assert.NotEqual(baseRev, EffectRules.Revision);
            Assert.NotNull(EffectRules.GetRule(testRuleStat));
            Assert.Null(EffectRules.GetRule("phasing_for_4_seconds_on_kill_%"));
            Assert.Equal(baseSkillStatsCount + 1, GameData.FxSkillStats.Count);

            var formula = Quantities.For(testQuantityId, ["x"], inDoubles: true);
            Assert.NotNull(formula);
            Assert.Equal(35.0, Quantities.RunDouble(formula!, 0, [10.0]), 6);
        }

        Assert.Null(EffectRules.GetRule(testRuleStat));
        Assert.NotNull(EffectRules.GetRule("phasing_for_4_seconds_on_kill_%"));
        Assert.Equal(baseSkillStatsCount, GameData.FxSkillStats.Count);

        // Programmatic C# mod hooks: RegisterCondition + RegisterValue + RegisterAction + Add + FireCustomTrigger.
        double observedValue = 0;
        var player = new Player(new(99, "mod-hooks-test", 100, 100, 100, 100, null, []), 1, 1);
        using (var cond = EffectRules.RegisterCondition(modId, "test_mod_ready", (_, _, _) => true))
        using (var val = EffectRules.RegisterValue(modId, "test_mod_stacks", (_, _, _) => 7))
        using (var act = EffectRules.RegisterAction(modId, new EffectRules.Kind(
            "test_mod_record", ["amount"], [], fire => observedValue = fire.Number("amount"))))
        using (var rule = EffectRules.Add(modId, [new EffectRules.NewRule(
            "test_mod_custom_rule",
            "Custom Trigger Test",
            [("always", "")],
            [("custom", """{"event":"test_custom_ping"}""")],
            [(0, "test_mod_ready", false, "{}")],
            [("test_mod_record", "{}", "self", "{}", """{"count":"test_mod_stacks","scale":2}""", "[]")])]))
        {
            EffectRules.Configure(player, _ => 0);
            Assert.True(EffectRules.Listens(player, EffectRules.What.Custom));
            EffectRules.FireCustomTrigger(player, "test_custom_ping");
            Assert.Equal(14, observedValue);
        }
        EffectRules.Configure(player, _ => 0);
        Assert.False(EffectRules.Listens(player, EffectRules.What.Custom));
    }

    [Fact]
    public void CompiledTableFormulasMatchReferenceBehavior()
    {
        EnsureLoaded();

        var fLog10 = Formula.Compile("log10(x)", ["x"], inDoubles: true);
        var fLn = Formula.Compile("ln(x)", ["x"], inDoubles: true);
        Assert.Equal(3.0, fLog10.RunDouble([1000.0]), 9);
        Assert.Equal(0.0, fLog10.RunDouble([0.0]), 9);
        Assert.Equal(Math.Log(100.0), fLn.RunDouble([100.0]), 9);

        var rng = new Random(18552026);
        for (int i = 0; i < 40; i++)
        {
            int armour = rng.Next(0, 2_000_000);
            int evasion = rng.Next(0, 2_000_000);
            int maxEs = rng.Next(0, 120_000);
            double rawDmg = rng.Next(1, 50_000);
            int inc = rng.Next(-60, 400);
            int lvl = rng.Next(1, 101);
            int areaLvl = rng.Next(1, 86);
            int baseCost = rng.Next(10, 5000);
            int acc = rng.Next(100, 15000);
            int delveDepth = rng.Next(1, 2000);

            int curseAdded = i % 4;
            Assert.Equal(1 + Math.Max(0, curseAdded), QuantityFormulaBridge.ComputeCurseLimit(curseAdded));
            Assert.Equal(Math.Max(1, 15 + inc), QuantityFormulaBridge.ComputeMaxTraps(15, inc));
            Assert.Equal(Math.Max(1, (int)((long)100 * Math.Max(100, 100 + inc) / 100L * (100 + Math.Max(0, 50) / 4) / 100L)), LeagueFormulaBridge.ComputeSettlersGoldDrop(100, inc, 50));
            Assert.True(LeagueFormulaBridge.ComputeStrongboxModCount(3, i % 3) >= 3);
            Assert.Equal(Math.Clamp(100.0 * armour / (armour + 5.0 * rawDmg), 0, 100), CombatFormulaBridge.ComputeMonsterArmourPdr(armour, rawDmg), 6);
            Assert.InRange(CombatFormulaBridge.ComputeEvasionHitChancePct(acc, evasion), 5, 100);
            Assert.InRange(CombatFormulaBridge.ComputeXpLevelPenaltyFactor(lvl, areaLvl), 0.01, 1.0);
            Assert.True(ContentFormulaBridge.ComputeSanctumArmourMitPct(armour, 15) >= 0);
            Assert.True(ContentFormulaBridge.ComputeSanctumEvasionAvoidPct(evasion) >= 0);
            Assert.Equal(
                maxEs <= 0 ? 0 : Math.Max(1, (int)Math.Round(65d * Math.Log10(1d + maxEs / 80d) / Math.Log10(1d + 160_000d / 80d))),
                ContentFormulaBridge.ComputeSanctumEsResolveAegis(maxEs));
            Assert.Equal(
                Math.Max(0, (int)(baseCost * (1.0 + Math.Max(-100, inc) * 0.01))),
                ContentFormulaBridge.ComputeRitualRerollCostLive(baseCost, inc));
            Assert.True(ContentFormulaBridge.ComputeHarvestLifeforceScaled(45.5, i % 2, inc, inc) >= 0);
            Assert.True(ContentFormulaBridge.ComputeBlightTowerCostLive(baseCost, inc, i % 2) >= 1);
            Assert.True(ContentFormulaBridge.ComputeDelvePackMultiplierLive(delveDepth) >= 1.0);
            Assert.True(ContentFormulaBridge.ComputeDeliriumSplinterGainLive(3, inc) >= 0);
        }
    }
}
