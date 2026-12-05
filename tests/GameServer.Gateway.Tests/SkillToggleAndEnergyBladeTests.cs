using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public class SkillToggleAndEnergyBladeTests
{
    [Theory]
    [InlineData("TemporalChains")]
    [InlineData("Enfeeble")]
    [InlineData("Despair")]
    [InlineData("Vulnerability")]
    public void Blasphemy_hex_source_buff_carries_active_skill_for_skill_bar_indicator(string effectId)
    {
        var skills = new SkillCatalog();
        int effect = skills.EffectRow(effectId);
        Assert.True(effect >= 0);
        ushort? action = skills.ActionHash(effect);
        Assert.NotNull(action);

        var aura = new AuraCatalog.Aura(0x4100, effect, effectId, effectId, 10, AuraCatalog.BuffRow(effectId),
            0, 3500, Level: 20, SourceBuff: 11, AffectsSelf: false);
        var buffs = AuraCatalog.Buffs(aura, player: 1, action, receivedDisplayState: 0).ToArray();

        var single = Assert.Single(buffs);
        Assert.True(single.AuraSource);
        Assert.Equal((byte?)0, single.DisplayState);
        Assert.Equal((aura.SkillId, action.Value), single.ActiveSkill);
    }

    [Theory]
    [InlineData("HeraldOfAsh")]
    [InlineData("HeraldOfIce")]
    [InlineData("HeraldOfThunder")]
    [InlineData("HeraldOfPurity")]
    [InlineData("HeraldOfAgony")]
    [InlineData("HeraldOfTheBreach")]
    public void Herald_buff_carries_active_skill_for_skill_bar_indicator(string effectId)
    {
        var skills = new SkillCatalog();
        int effect = skills.EffectRow(effectId);
        Assert.True(effect >= 0);
        ushort? action = skills.ActionHash(effect);
        Assert.NotNull(action);

        var aura = new AuraCatalog.Aura(0x4200, effect, effectId, effectId, 20, AuraCatalog.BuffRow(effectId),
            0, 2500, Level: 20, SourceBuff: null, AffectsSelf: true, IsHerald: true);
        var buffs = AuraCatalog.Buffs(aura, player: 1, action, receivedDisplayState: null).ToArray();

        var single = Assert.Single(buffs);
        Assert.False(single.AuraSource);
        Assert.Null(single.DisplayState);
        Assert.Equal((aura.SkillId, action.Value), single.ActiveSkill);
    }

    [Fact]
    public void Energy_blade_action_hash_and_persistence_round_trip()
    {
        var skills = new SkillCatalog();
        int effect = skills.EffectRow("EnergyBlade");
        Assert.True(effect >= 0);
        Assert.NotNull(skills.ActionHash(effect));

        string dir = Path.Combine(Path.GetTempPath(), "localexile-eb-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string dbPath = Path.Combine(dir, "saves.db");
        try
        {
            using var db = new SaveDatabase(dbPath);
            SaveRows.WriteCharacter(db, "BladeTest", new CharacterSaves.Save([]));
            var loaded = SaveRows.LoadCharacter(db, "BladeTest");
            Assert.NotNull(loaded);
            Assert.Null(loaded!.ModuleData);

            SaveRows.WriteCharacter(db, "BladeTest", loaded with
            {
                ModuleData = new Dictionary<string, string> { ["core.energy_blade"] = "1" },
            });
            var reloaded = SaveRows.LoadCharacter(db, "BladeTest");
            Assert.Equal("1", reloaded?.ModuleData?.GetValueOrDefault("core.energy_blade"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
