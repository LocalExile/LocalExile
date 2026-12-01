using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class FaithguardWardTests
{
    static Item ModItem(string baseName, ItemRarity rarity, params (string ModId, int[] Values)[] mods)
    {
        var item = ItemCatalog.Create(Program.Items.Find(baseName)!);
        var built = new List<ItemMod>(item.Mods);
        foreach (var (modId, values) in mods)
        {
            var def = Assert.IsType<ModCatalog.Mod>(Program.Items.Mods.ById(modId));
            built.Add(new(ModSection.Explicit, def.Hash, values));
        }
        return item with { Rarity = rarity, Identified = true, Mods = built };
    }

    [Fact]
    public void Faithguard_redirects_additive_es_modifiers_to_ward_and_preserves_global_defences()
    {
        Energy_shield_additive_modifiers_apply_to_ward_instead_of_es_and_preserve_global_defences();
        Faithguard_helmet_redirects_additive_es_modifiers_on_character_and_leaves_local_and_more_es_untouched();
    }

    static void Energy_shield_additive_modifiers_apply_to_ward_instead_of_es_and_preserve_global_defences()
    {
        var sources = new Dictionary<uint, int>
        {
            [Stat.BaseMaximumEnergyShield] = 100,
            [Stat.BaseWard] = 100,
            [Stat.AdditionalIntelligence] = 68, // Witch base 32 + 68 = 100 Int -> 10% inherent ES
            [Stat.AdditionalStrength] = 86,      // Witch base 14 + 86 = 100 Str -> 20% ES with 2% per 10 Str
            [Stat.EnergyShieldPlusPctPer10Strength] = 2,
            [Stat.MaximumEnergyShieldPlusPct] = 50,
            [Stat.MaximumLifeManaAndEnergyShieldPlusPct] = 10,
            [Stat.GlobalDefencesPlusPct] = 30,
            [Stat.WardPlusPct] = 20,
        };
        var attrs = AttributeModifiers.From(k => sources.GetValueOrDefault(k));
        var without = CharacterStats.For(SkillCatalog.ClassInfo.Witch, 1, Game.PassiveBonus(sources, default, attrs));
        Assert.Equal(120, without.EnergyShieldPct);
        Assert.Equal(220u, without.EnergyShield);
        Assert.Equal(150u, without.Ward);

        sources[Stat.EnergyShieldAdditiveModifiersInsteadApplyToWard] = 1;
        var with = CharacterStats.For(SkillCatalog.ClassInfo.Witch, 1, Game.PassiveBonus(sources, default, attrs));
        // Native 3.29.3c FUN_142531880 & FUN_14273bbb0: Faithguard zeroes combined_energy_shield_+% (including Global Defences)
        // on ES and applies it once to Ward without double-counting Global Defences.
        Assert.Equal(0, with.EnergyShieldPct);
        Assert.Equal(100u, with.EnergyShield);
        Assert.Equal(240u, with.Ward);

        // Additive reductions to Maximum Energy Shield also transfer to Ward rather than reducing Energy Shield.
        var reducedSources = new Dictionary<uint, int>
        {
            [Stat.BaseMaximumEnergyShield] = 100,
            [Stat.BaseWard] = 100,
            [Stat.AdditionalIntelligence] = 68, // 10% inherent ES
            [Stat.MaximumEnergyShieldPlusPct] = -40,
            [Stat.WardPlusPct] = 20,
            [Stat.EnergyShieldAdditiveModifiersInsteadApplyToWard] = 1,
        };
        var reducedAttrs = AttributeModifiers.From(k => reducedSources.GetValueOrDefault(k));
        var reduced = CharacterStats.For(SkillCatalog.ClassInfo.Witch, 1, Game.PassiveBonus(reducedSources, default, reducedAttrs));
        Assert.Equal(0, reduced.EnergyShieldPct);
        Assert.Equal(100u, reduced.EnergyShield);
        Assert.Equal(90u, reduced.Ward);
    }

    static void Faithguard_helmet_redirects_additive_es_modifiers_on_character_and_leaves_local_and_more_es_untouched()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var overrides = new Dictionary<uint, int>
        {
            [Stat.MaximumEnergyShieldPlusPct] = 60,
            [Stat.MaximumLifeManaAndEnergyShieldPlusPct] = 15,
            [Stat.GlobalDefencesPlusPct] = 25,
            [Stat.WardPlusPct] = 10,
            [Stat.EnergyShieldFromHelmetPlusPct] = 100,
            [Stat.MaximumEnergyShieldFromBodyArmourPlusPct] = 50,
            [Stat.StormBladeEnergyShieldPlusPctFinal] = 20,
        };
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        var items = Game.ItemsOf(player);
        var body = ModItem("Vaal Regalia", ItemRarity.Magic, ("LocalIncreasedEnergyShieldPercent5", [70]));
        items.Add(PlayerInventories.BodyArmour, 0, 0, body);
        var faithguard = Assert.IsType<Item>(new UniqueCatalog(Program.Items).Create("Faithguard", new Random(1)));
        var helmSlot = items.Add(PlayerInventories.Helmet, 0, 0, faithguard);
        var gear = Game.EquippedBaseDefences(player);
        Assert.True(gear.EnergyShield > 0);
        Assert.True(gear.Ward > 0);

        Game.RecomputePoolsAndSpeed(player);
        var stats = Game.CharacterPlayerStats(player);
        int intelBonusPct = player.Pools.Intelligence / 10;
        Assert.Equal(1, stats[Stat.EnergyShieldAdditiveModifiersInsteadApplyToWard]);
        Assert.Equal(0, player.Pools.EnergyShieldPct);
        Assert.Equal(0, stats[Stat.MaximumEnergyShieldPlusPct]);

        // Faithguard zeroes Global Defences and slot ES% on ES while preserving local ES% and More ES.
        uint expectedEs = (uint)((uint)gear.EnergyShield * 120L / 100);
        Assert.Equal(expectedEs, player.Pools.EnergyShield);
        Assert.Equal((int)expectedEs, stats[Stat.MaximumEnergyShield]);

        // Faithguard's own Helmet Ward receives both redirected global ES% and Helmet ES% (100% ES from Helmet mastery).
        uint expectedWard = WardState.Max(0, 10 + 25 + 60 + 15 + intelBonusPct + 100, gear.Ward, 0, 0m);
        Assert.Equal(expectedWard, player.Pools.Ward);
        Assert.Equal(expectedWard, player.Ward.Maximum);
        Assert.Equal((int)expectedWard, stats[Stat.Ward]);

        // Vile Bastion still redirects Spell Block% to Ward under NoEnergyShield keystones (e.g. Vorana's Preparation).
        overrides[Stat.KeystoneVoranasAdaption] = 1;
        overrides[Stat.BaseSpellBlockPct] = 40;
        overrides[Stat.MaximumEnergyShieldIncreasedBySpellBlockChance] = 1;
        Game.RecomputePoolsAndSpeed(player);
        Assert.Equal(0u, player.Pools.EnergyShield);
        Assert.Equal(60, player.Pools.SpellBlockChance); // 40 override + 20 from Gnarled Branch implicit
        uint expectedVileBastionWard = WardState.Max(0, 10 + 25 + 60 + 15 + intelBonusPct + 100 + player.Pools.SpellBlockChance, gear.Ward, 0, 0m);
        Assert.Equal(expectedVileBastionWard, player.Pools.Ward);
        Assert.Equal(expectedVileBastionWard, player.Ward.Maximum);

        overrides.Remove(Stat.KeystoneVoranasAdaption);
        overrides.Remove(Stat.BaseSpellBlockPct);
        overrides.Remove(Stat.MaximumEnergyShieldIncreasedBySpellBlockChance);
        items.Remove(PlayerInventories.Helmet, helmSlot.Id);
        Game.RecomputePoolsAndSpeed(player);
        int restoredEsPct = 25 + 60 + 15 + player.Pools.Intelligence / 10;
        uint restoredBaseEs = (uint)Math.Round(gear.EnergyShield * (100m + restoredEsPct + 50m) / 100m, MidpointRounding.AwayFromZero);
        Assert.Equal(restoredEsPct, player.Pools.EnergyShieldPct);
        Assert.Equal((uint)(restoredBaseEs * 120L / 100), player.Pools.EnergyShield);
        Assert.Equal(0u, player.Pools.Ward);
        Assert.Equal(0u, player.Ward.Maximum);
    }
}
