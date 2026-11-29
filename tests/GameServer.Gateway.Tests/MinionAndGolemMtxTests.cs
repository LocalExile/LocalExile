using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class MinionAndGolemMtxTests
{
    static InstanceMicrotransactions.Record FindSkillMtxForGem(ItemCatalog.BaseType gemType, int variation) =>
        Game.Mtx.Owned.First(r =>
        {
            var fx = Game.MtxEffects.Of(r.MtxTypeHash);
            return fx?.Skill is { } skill
                && (skill.Gems.Contains(gemType.Row) || skill.Classes.Contains(gemType.ClassRow))
                && fx.Stats.Any(s => s.Stat == Stat.SkillArtVariation && s.Value == variation);
        });

    [Fact]
    public void Art_monster_variety_resolves_golem_herald_absolution_and_spider_skins()
    {
        // All 6 golem families across negative and positive variations.
        foreach (var (artId, variations) in new (string, int[])[]
        {
            ("flame_golem", [-4, -3, -2, -1, 1]),
            ("ice_golem", [-4, -3, -2, -1, 1]),
            ("lightning_golem", [-4, -3, -2, -1, 1]),
            ("stone_golem", [-4, -3, -2, -1]),
            ("chaos_golem", [-4, -3, -2, -1]),
            ("bone_golem", [1, 2, 3]),
            ("agony_crawler", [10, 11, 15, 20]),
            ("purity_champion", [10, 11, 15, 21]),
            ("absolution_blast", [2]),
            ("vaal_absolution_blast", [2]),
            ("triggered_summon_spider", [1]),
        })
        {
            foreach (int v in variations)
            {
                string? path = Game.Art.MonsterVariety(artId, v);
                Assert.False(string.IsNullOrEmpty(path), $"{artId}@{v}");
                Assert.True(Game.Monsters.Find(path!)?.Supported == true, $"{artId}@{v} -> {path}");
            }
        }
    }

    [Fact]
    public async Task Carrion_golem_and_herald_mtx_apply_on_spawn_and_refresh_live()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var ids = f.Equip(("Summon Carrion Golem", 20), ("Herald of Agony", 20), ("Herald of Purity", 20));
        var gems = Game.GemSkillEffects(player).ToDictionary(g => Program.Skills.EffectId(g.Effect)!, g => g);

        // Equip Stygian (variation 1) on Summon Carrion Golem, then summon and swap to Celestial (variation 3).
        var carrionGemEntry = gems["SummonCarrionGolem"];
        var carrionBase = Program.Items.FindGem("Summon Carrion Golem")!.Value.Type;
        var stygian = FindSkillMtxForGem(carrionBase, 1);
        var celestial = FindSkillMtxForGem(carrionBase, 3);

        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), carrionGemEntry.Gem, 0,
            new CharacterSaves.SavedCosmetic(stygian.Id, 0, stygian.MtxTypeHash));
        uint golemId = await Game.SummonGolem(player, carrionGemEntry.Id,
            Game.GolemData.Find("SummonCarrionGolem")!, (100, 100));
        Assert.NotEqual(0u, golemId);
        Assert.Equal("Metadata/Monsters/StygianBoneGolem/StygianBoneGolem",
            player.Golems.All[golemId].Monster.Variety?.Id);

        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), carrionGemEntry.Gem, 0,
            new CharacterSaves.SavedCosmetic(celestial.Id, 0, celestial.MtxTypeHash));
        await Game.RefreshSummonCosmetics(player, carrionGemEntry.Gem);
        var swapped = Assert.Single(player.Golems.All.Values);
        Assert.Equal("Metadata/Monsters/CelestialCarrionGolem/CelestialBoneGolem", swapped.Monster.Variety?.Id);

        // Verify Herald of Agony & Herald of Purity reservation minion MTX resolution.
        var agonyGem = gems["HeraldOfAgony"];
        var agonyBase = Program.Items.FindGem("Herald of Agony")!.Value.Type;
        var agonyMtx = FindSkillMtxForGem(agonyBase, 10);
        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), agonyGem.Gem, 0,
            new CharacterSaves.SavedCosmetic(agonyMtx.Id, 0, agonyMtx.MtxTypeHash));
        Assert.Equal(Game.Art.MonsterVariety("agony_crawler", 10),
            Game.ResolveReservationMinionCosmeticVariety(player, agonyGem.Id, "Agony"));

        var purityGem = gems["HeraldOfPurity"];
        var purityBase = Program.Items.FindGem("Herald of Purity")!.Value.Type;
        var purityMtx = FindSkillMtxForGem(purityBase, 21);
        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), purityGem.Gem, 0,
            new CharacterSaves.SavedCosmetic(purityMtx.Id, 0, purityMtx.MtxTypeHash));
        Assert.Equal(Game.Art.MonsterVariety("purity_champion", 21),
            Game.ResolveReservationMinionCosmeticVariety(player, purityGem.Id, "Purity"));
    }
}
