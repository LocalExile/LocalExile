using GameServer.Core.Accounts;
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

        const string phasingStat = "phasing_for_4_seconds_on_kill_%";
        var player = Actor("Custom", "Core/Game", modId);
        var standard = Actor("Standard", "Core/Game");
        static bool GrantsPhasing(Player actor)
        {
            actor.PhasingUntil = 0;
            EffectRules.Configure(actor, key => key == Stat.PhasingFor4SecondsOnKillPct ? 100 : 0);
            EffectRules.RunAfterKillRecovery(actor, new ChargeEvent.Kill(MonsterRarity.Normal));
            return actor.PhasingUntil > Game.AreaTime(actor);
        }

        static bool GainsFrenzy(Player actor)
        {
            var session = Game.ChargesOf(actor);
            session.State.Clear();
            session.Admit(1, [new ChargeEvent.Hit(false, false, true, MonsterRarity.Normal)],
                stat => stat == Stat.AddFrenzyChargeOnSkillHitPct ? 100 : 0, static () => default, true, new Random(1));
            return session.Effective(ChargeType.Frenzy) == 1;
        }

        int baseRev = EffectRules.Revision;
        int baseSkillStatsCount = GameData.FxSkillStats.Count;
        string json = """
        {
          "disable_rules": ["phasing_on_kill", "random_charge_each_second_stationary", "frenzy_on_skill_hit"],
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

        Assert.True(GrantsPhasing(player));
        Assert.True(GrantsPhasing(standard));
        using (ModFxData.LoadJson(modId, json))
        {
            Assert.NotEqual(baseRev, EffectRules.Revision);
            Assert.NotNull(EffectRules.GetRule(testRuleStat, player.LeagueModule));
            Assert.Null(EffectRules.GetRule(testRuleStat, standard.LeagueModule));
            Assert.Null(EffectRules.GetRule(phasingStat, player.LeagueModule));
            Assert.NotNull(EffectRules.GetRule(phasingStat, standard.LeagueModule));
            Assert.Equal(!EffectRules.Enabled, GainsFrenzy(player));
            Assert.True(GainsFrenzy(standard));
            Assert.False(GrantsPhasing(player));
            Assert.True(GrantsPhasing(standard));
            Assert.DoesNotContain(EffectRules.PeriodicsFor(player), p => p.Stat == Stat.GainRandomChargePerSecondWhileStationary);
            Assert.Contains(EffectRules.PeriodicsFor(standard), p => p.Stat == Stat.GainRandomChargePerSecondWhileStationary);

            // An independently disposed C# registration can suppress the same rule.
            using (EffectRules.Disable(modId, ["phasing_on_kill"]))
                Assert.Null(EffectRules.GetRule(phasingStat, player.LeagueModule));
            Assert.Null(EffectRules.GetRule(phasingStat, player.LeagueModule));
            Assert.Equal(baseSkillStatsCount + 1, GameData.FxSkillStats.Count);

            var formula = Quantities.For(testQuantityId, ["x"], inDoubles: true);
            Assert.NotNull(formula);
            Assert.Equal(35.0, Quantities.RunDouble(formula!, 0, [10.0]), 6);
        }

        Assert.Null(EffectRules.GetRule(testRuleStat));
        Assert.NotNull(EffectRules.GetRule(phasingStat, player.LeagueModule));
        Assert.Null(EffectRules.GetRule(testRuleStat, player.LeagueModule));
        Assert.True(GainsFrenzy(player));
        Assert.True(GrantsPhasing(player));
        Assert.True(GrantsPhasing(standard));
        Assert.Equal(baseSkillStatsCount, GameData.FxSkillStats.Count);
        Assert.Contains(EffectRules.PeriodicsFor(player), p => p.Stat == Stat.GainRandomChargePerSecondWhileStationary);

        // Programmatic C# mod hooks: RegisterCondition + RegisterValue + RegisterAction + Add + FireCustomTrigger.
        double observedValue = 0;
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
            EffectRules.FireCustomTrigger(standard, "test_custom_ping");
            Assert.Equal(0, observedValue);
            EffectRules.FireCustomTrigger(player, "test_custom_ping");
            Assert.Equal(14, observedValue);
        }
        // Release the owner after disposal too. Existing actors must drop their cached callbacks without a gear change.
        GameEventOwners.Release(modId, GameEventOwners.ModuleRank);
        EffectRules.FireCustomTrigger(player, "test_custom_ping");
        Assert.Equal(14, observedValue);
        Assert.False(EffectRules.Listens(player, EffectRules.What.Custom));

        CheckScopedProviders(releaseNewestFirst: true);
        CheckScopedProviders(releaseNewestFirst: false);
    }

    static Player Actor(string league, params string[] members)
    {
        var definition = new League(league, league, false, false) { Modules = members };
        return new Player(new(99, "mod-hooks-test", 100, 100, 100, 100, null, []), 1, 1)
        {
            Instance = new(), LeagueModule = new(definition, ServerLeagues.ModulesOf(definition)), PlayerLife = 100,
        };
    }

    static void CheckScopedProviders(bool releaseNewestFirst)
    {
        const string a = "effects-provider-a", b = "effects-provider-b";
        const string action = "test_record_provider", condition = "test_ready_provider";
        var standard = Actor("Standard");
        var onlyA = Actor("OnlyA", a);
        var onlyB = Actor("OnlyB", b);
        var both = Actor("Both", a, b);
        string? checkedBy = null, firedBy = null;
        double amount = 0;

        EffectRules.Kind Action(string name) => new(action, ["amount"], [], fire =>
        {
            firedBy = name;
            amount = fire.Number("amount");
        });
        void Register(string name, double value)
        {
            EffectRules.RegisterAction(name, Action(name));
            EffectRules.RegisterCondition(name, condition, (_, _, _) => { checkedBy = name; return true; });
            EffectRules.RegisterValue(name, "life", (_, _, _) => value);
        }
        void AssertProvider(Player actor, string expected, double? value = null)
        {
            checkedBy = firedBy = null;
            amount = -1;
            EffectRules.FireCustomTrigger(actor, "test_provider_probe");
            Assert.Equal((expected, expected, value ?? actor.PlayerLife), (checkedBy, firedBy, amount));
        }
        // The base rule uses the built-in life counter. The same two C# providers replace all three names.
        using var baseAction = EffectRules.RegisterAction("", Action("base"));
        using var baseCheck = EffectRules.RegisterCondition("", condition, (_, _, _) => { checkedBy = "base"; return true; });
        using var rule = EffectRules.Add([new EffectRules.NewRule("test_provider_rule", "Provider scope",
            [("always", "")], [("custom", """{"event":"test_provider_probe"}""")], [(0, condition, false, "{}")],
            [(action, "{}", "self", "{}", """{"count":"life"}""", "[]")])]);
        try
        {
            AssertProvider(both, "base");
            Register(a, 7);
            Register(b, 11);
            AssertProvider(standard, "base");
            AssertProvider(onlyA, a, 7);
            AssertProvider(onlyB, b, 11);
            AssertProvider(both, b, 11);
            GameEventOwners.Release(releaseNewestFirst ? b : a, GameEventOwners.ModuleRank);
            AssertProvider(both, releaseNewestFirst ? a : b, releaseNewestFirst ? 7 : 11);
            AssertProvider(releaseNewestFirst ? onlyB : onlyA, "base");
        }
        finally
        {
            GameEventOwners.Release(a, GameEventOwners.ModuleRank);
            GameEventOwners.Release(b, GameEventOwners.ModuleRank);
        }
        AssertProvider(both, "base");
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
