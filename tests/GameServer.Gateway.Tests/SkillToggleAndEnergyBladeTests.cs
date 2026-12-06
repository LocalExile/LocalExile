using GameServer.Modules.Atlas;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public class SkillToggleAndEnergyBladeTests
{
    [Fact]
    public void Blasphemy_and_herald_buffs_carry_active_skill_for_skill_bar_indicator()
    {
        var skills = new SkillCatalog();
        foreach (string effectId in new[] { "TemporalChains", "Enfeeble", "Despair", "Vulnerability" })
        {
            int effect = skills.EffectRow(effectId);
            Assert.True(effect >= 0);
            ushort? action = skills.ActionHash(effect);
            Assert.NotNull(action);

            var aura = new AuraCatalog.Aura(0x4100, effect, effectId, effectId, 10, AuraCatalog.BuffRow(effectId),
                0, 3500, Level: 20, SourceBuff: 11, AffectsSelf: false);
            var single = Assert.Single(AuraCatalog.Buffs(aura, player: 1, action, receivedDisplayState: 0));
            Assert.True(single.AuraSource);
            Assert.Equal((byte?)0, single.DisplayState);
            Assert.Equal((aura.SkillId, action.Value), single.ActiveSkill);
        }

        foreach (string effectId in new[]
            { "HeraldOfAsh", "HeraldOfIce", "HeraldOfThunder", "HeraldOfPurity", "HeraldOfAgony", "HeraldOfTheBreach" })
        {
            int effect = skills.EffectRow(effectId);
            Assert.True(effect >= 0);
            ushort? action = skills.ActionHash(effect);
            Assert.NotNull(action);

            var aura = new AuraCatalog.Aura(0x4200, effect, effectId, effectId, 20, AuraCatalog.BuffRow(effectId),
                0, 2500, Level: 20, SourceBuff: null, AffectsSelf: true, IsHerald: true);
            var single = Assert.Single(AuraCatalog.Buffs(aura, player: 1, action, receivedDisplayState: null));
            Assert.False(single.AuraSource);
            Assert.Null(single.DisplayState);
            Assert.Equal((aura.SkillId, action.Value), single.ActiveSkill);
        }
    }

    [Fact]
    public void Energy_blade_persistence_and_reliquary_vaults_world_data()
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

        TestEnvironment.OpenOwnSaves("reliquary-vaults-check");
        try
        {
            VoidbornReliquary.LoadData();
            Assert.Equal(14, VoidbornReliquary.LoadedVaults.Count);
            var player = new Player(new(1, "reliquary", 100, 100, 100, 100, null, []), 1, 1);
            var rng = new Random(17);
            var missing = new List<string>();
            foreach (var vault in VoidbornReliquary.LoadedVaults.Values)
            {
                if (vault.UseVoidbornTable)
                {
                    Assert.Empty(vault.Pool);
                    continue;
                }
                Assert.NotEmpty(vault.Pool);
                foreach (string reward in vault.Pool)
                {
                    if (FoilRewards.Create(player, reward, rng) is null)
                        missing.Add($"{vault.AreaId}:{reward}");
                }
            }
            Assert.Empty(missing);
        }
        finally
        {
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}
