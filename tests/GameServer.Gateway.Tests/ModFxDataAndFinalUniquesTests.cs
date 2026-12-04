using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Sanctum;

namespace GameServer.Gateway.Tests;

public sealed class ModFxDataAndFinalUniquesTests
{
    [Fact]
    public void ModFxData_loads_rules_modifiers_quantities_and_fx_tables_and_cleans_up_on_unload()
    {
        const string modId = "test-data-only-fx-mod";
        // Verify world.db's Ghost Furnace rule is already loaded, and use a separate stat for the mod-added rule.
        Assert.True(EffectRules.Handles(Program.Stats.Key("has_ghost_furnace")!.Value));
        const string testRuleStat = "fishing_abyssal_fish";
        const string testModStat = "test_mod_low_life_damage_pct";
        const string testSkillStat = "test_mod_fireball_damage_pct";
        const string testAliasStat = "test_mod_alias_life";
        const string testQuantityId = "test_mod_custom_formula";

        Assert.False(EffectRules.Handles(Program.Stats.Key(testRuleStat)!.Value));
        int baseRulesRev = EffectRules.Revision;
        int baseQuantVersion = Quantities.Version;
        int baseSkillStatsCount = GameData.FxSkillStats.Count;
        int baseAliasesCount = GameData.FxAliases.Count;
        int basePerAttrCount = GameData.FxPerAttribute.Count;
        int baseItemLocalCount = GameData.FxItemLocal.Count;

        string json = """
        {
          "rules": [
            {
              "id": "custom_onslaught_on_kill",
              "title": "Test Mod Onslaught on Kill",
              "sources": [{ "kind": "stat", "key": "fishing_abyssal_fish" }],
              "when": [{ "trigger": "kill", "args": {} }],
              "if": [],
              "do": [{ "action": "buff", "args": { "buff": "onslaught" }, "target": "self", "timers": [{ "timer": "duration", "seconds": 4 }] }]
            }
          ],
          "modifiers": [
            {
              "stat": "test_mod_low_life_damage_pct",
              "ord": 0,
              "scale": 2.0,
              "conditions": [{ "if": "state", "key": "on_low_life" }],
              "counts_as": "damage_+%"
            }
          ],
          "quantities": {
            "test_mod_custom_formula": "x * 3 + 5"
          },
          "skill_stats": [
            { "stat": "test_mod_fireball_damage_pct", "skill": "fireball", "gives": "damage_+%", "scale": 1.0 }
          ],
          "aliases": [
            { "stat": "test_mod_alias_life", "counts_as": "maximum_life", "scale": 1.0 }
          ],
          "per_attribute": [
            { "stat": "test_mod_per_str", "counts_as": "maximum_life", "attribute": "strength", "every": 10, "scale": 1.0 }
          ],
          "item_local": [
            { "stat": "test_mod_local_helm", "slot": "helmet", "counts_as": "maximum_life", "scale": 1.0 }
          ]
        }
        """;

        using var handle = ModFxData.LoadJson(modId, json, ownHandle: true);

        Assert.NotEqual(baseRulesRev, EffectRules.Revision);
        Assert.True(EffectRules.Handles(Program.Stats.Key(testRuleStat)!.Value));
        Assert.NotEqual(baseQuantVersion, Quantities.Version);
        Assert.Equal("x * 3 + 5", Quantities.Text(testQuantityId));
        var formula = Quantities.For(testQuantityId, ["x"], inDoubles: true);
        Assert.NotNull(formula);
        Assert.Equal(35.0, Quantities.RunDouble(formula!, 0, [10.0]), 6);

        Assert.Equal(baseSkillStatsCount + 1, GameData.FxSkillStats.Count);
        Assert.Contains(GameData.FxSkillStats, r => r.Stat == testSkillStat && r.Skill == "fireball");
        Assert.Equal(baseAliasesCount + 1, GameData.FxAliases.Count);
        Assert.Contains(GameData.FxAliases, r => r.Stat == testAliasStat && r.CountsAs == "maximum_life");
        Assert.Equal(basePerAttrCount + 1, GameData.FxPerAttribute.Count);
        Assert.Equal(baseItemLocalCount + 1, GameData.FxItemLocal.Count);

        // Verify StatConditions overlay evaluates the custom modifier stat.
        var lowLifeSubject = new StatConditions.Subject(Flags: new Dictionary<string, bool>(StringComparer.Ordinal) { ["on_low_life"] = true });
        var fullLifeSubject = new StatConditions.Subject(Flags: new Dictionary<string, bool>(StringComparer.Ordinal) { ["on_low_life"] = false });
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of(testModStat, lowLifeSubject));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of(testModStat, fullLifeSubject));

        // Unloading via GameEventOwners.Release cleans up every overlay cleanly (outside ModHost, RankOf defaults to ModuleRank).
        GameEventOwners.Release(modId, GameEventOwners.ModuleRank);

        Assert.False(EffectRules.Handles(Program.Stats.Key(testRuleStat)!.Value));
        Assert.Null(Quantities.Text(testQuantityId));
        Assert.Equal(baseSkillStatsCount, GameData.FxSkillStats.Count);
        Assert.Equal(baseAliasesCount, GameData.FxAliases.Count);
        Assert.Equal(basePerAttrCount, GameData.FxPerAttribute.Count);
        Assert.Equal(baseItemLocalCount, GameData.FxItemLocal.Count);
    }

    [Fact]
    public void Final_uniques_sanctum_relics_and_replica_cortex_work_end_to_end()
    {
        // 1. Replica Cortex extra synthesis mods fold into map IIQ/IIR/Pack Size.
        var cortexMods = new MapMods(
            new Dictionary<uint, int>
            {
                [Stat.MapAddsXExtraSynthesisMods] = 6,
                [Stat.MapAddsXExtraSynthesisSpecialMods] = 4,
            })
        {
            MapRarity = ItemRarity.Unique,
        };
        var display = Game.ComposeMapDisplayStats(cortexMods, new Dictionary<uint, int>());
        Assert.Equal(6 * 10 + 4 * 15, display.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct));
        Assert.Equal(6 * 15 + 4 * 25, display.GetValueOrDefault(Stat.MapItemDropRarityPlusPct));
        Assert.Equal(6 * 5 + 4 * 6, display.GetValueOrDefault(Stat.MapPackSizePlusPct));

        // 2. Sanctum Unique Relics (The Hour of Divinity, The Gilded Chalice, The Night Lamp, The Broken Censer, The First Crest, The Second Sacrament).
        var rng = new Random(42);
        var hourOfDivinity = SanctumRun.CreateNew(83, new SanctumRun.RelicBonuses(), "The Hour of Divinity", rng);
        Assert.True(hourOfDivinity.HasPreventBoons);
        Assert.False(hourOfDivinity.CanGainBoon());
        Assert.True(hourOfDivinity.DuplicateDeferredRewardsCount >= 1);

        var gildedChalice = SanctumRun.CreateNew(83, new SanctumRun.RelicBonuses { StartingInspiration = 100 }, "The Gilded Chalice", rng);
        Assert.True(gildedChalice.HasNoInspiration);
        Assert.True(gildedChalice.HasNoResolveRecovery);
        Assert.Equal(0, gildedChalice.Inspiration);
        Assert.Equal(0, SanctumCombat.GainInspiration(gildedChalice, 50));
        gildedChalice.Resolve = Math.Max(1, gildedChalice.MaxResolve - 50);
        Assert.Equal(0, SanctumCombat.RestoreResolve(gildedChalice, 50));

        var brokenCenser = SanctumRun.CreateNew(83, new SanctumRun.RelicBonuses { AdditionalRoomsRevealed = 3 }, "The Broken Censer", rng);
        Assert.True(brokenCenser.HasHiddenRooms);
        Assert.All(brokenCenser.Floors[0].Stages[0], r => Assert.False(r.Revealed));

        var firstCrest = SanctumRun.CreateNew(83, new SanctumRun.RelicBonuses(), "The First Crest", rng);
        Assert.True(firstCrest.AureusConvertedToExperience);

        var nightLamp = SanctumRun.CreateNew(83, new SanctumRun.RelicBonuses(), "The Night Lamp", rng);
        Assert.True(nightLamp.HasNoResolveDefences);

        var secondSacrament = SanctumRun.CreateNew(83, new SanctumRun.RelicBonuses(), "The Second Sacrament", rng);
        Assert.True(secondSacrament.UniqueRelicMinAreaLevel >= 83);
        Assert.True(secondSacrament.LyciaDamageMorePct != 0 || secondSacrament.LyciaDamageTakenMorePct != 0);
    }
}
