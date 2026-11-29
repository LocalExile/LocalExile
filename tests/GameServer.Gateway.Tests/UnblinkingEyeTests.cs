using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class UnblinkingEyeTests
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
    public void Unblinking_eye_scales_spell_damage_from_global_evasion_and_zeros_physical_damage_reduction()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);
        player.Walk.Teleport(100, 100, 10);

        // Give global Armour & Evasion, local helmet Evasion, Dexterity, Endurance charges, and base PDR.
        var overrides = new Dictionary<uint, int>
        {
            [Stat.BasePhysicalDamageReductionRating] = 20_000,
            [Stat.BaseEvasionRating] = 1_000,
            [Stat.EvasionRatingPlusPct] = 120,
            [Stat.BaseDexterity] = 100, // 100 total -> +20% inherent evasion
            [Stat.BaseAdditionalPhysicalDamageReductionPct] = 15,
        };
        using var sub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var d = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) d[k] = d.GetValueOrDefault(k) + v;
            return d;
        });

        // Baseline without The Unblinking Eye: global evasion % applies to evasion, NOT spell damage; PDR > 0.
        player.Pools = Game.PoolsFor(player, 80);
        player.PlayerLife = player.PlayerMaxLife;
        int baselineSpellDmg = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.SpellDamagePlusPct);
        var baselinePanel = PanelStats.Defence(k => Game.CharacterPlayerStats(player).GetValueOrDefault(k),
            player.Pools, referenceDamage: 1000, referenceAccuracy: 500)
            .ToDictionary(x => x.Stat, x => x.Value);
        Assert.True(baselinePanel[Stat.DisplayEstimatedPhysicalDamageReducitonPct] > 0);
        int mitigatedBaseline = Game.MitigateTaken(player, DamageType.Physical, 1000, 0, 75);
        Assert.True(mitigatedBaseline < 1000);

        // Equip The Unblinking Eye with local increased Evasion & ES (150% local MUST NOT count as global spell damage!).
        var unblinkingEye = ModItem("Harlequin Mask", ItemRarity.Unique,
            ("LocalIncreasedEvasionAndEnergyShieldUnique__1", [150]),
            ("EvasionModifersApplyToSpellDamageUnique__1", [100]),
            ("NoPhysicalDamageReductionUnique__1", [1]));
        var helmSlot = items.Add(PlayerInventories.Helmet, 0, 0, unblinkingEye);

        player.Pools = Game.PoolsFor(player, 80);
        var eyeStats = Game.CharacterPlayerStats(player);

        // Global evasion % = Pools.EvasionPct (includes global 120% + Dexterity evasion bonus, NOT local 150% on helm).
        int expectedSpell = baselineSpellDmg + player.Pools.EvasionPct;
        Assert.Equal(expectedSpell, eyeStats.GetValueOrDefault(Stat.SpellDamagePlusPct));

        // Iron Reflexes removes inherent Dexterity evasion bonus -> EvasionPct drops accordingly and spell damage tracks it.
        overrides[Stat.KeystoneIronReflexes] = 1;
        player.Pools = Game.PoolsFor(player, 80);
        Assert.Equal(baselineSpellDmg + player.Pools.EvasionPct,
            Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.SpellDamagePlusPct));
        overrides.Remove(Stat.KeystoneIronReflexes);

        // Divergent 50% modifier scales at 50%.
        items.Remove(PlayerInventories.Helmet, helmSlot.Id);
        var halfEye = ModItem("Harlequin Mask", ItemRarity.Unique,
            ("DivergentEvasionModifersApplyToSpellDamageUnique__1", [50]),
            ("NoPhysicalDamageReductionUnique__1", [1]));
        items.Add(PlayerInventories.Helmet, 0, 0, halfEye);
        player.Pools = Game.PoolsFor(player, 80);
        Assert.Equal(baselineSpellDmg + player.Pools.EvasionPct * 50 / 100,
            Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.SpellDamagePlusPct));

        // Physical Damage Reduction is forced to 0 on:
        // (a) Defence panel estimated PDR,
        var eyePanel = PanelStats.Defence(k => Game.CharacterPlayerStats(player).GetValueOrDefault(k),
            player.Pools, referenceDamage: 1000, referenceAccuracy: 500)
            .ToDictionary(x => x.Stat, x => x.Value);
        Assert.Equal(0, eyePanel[Stat.DisplayEstimatedPhysicalDamageReducitonPct]);

        // (b) Incoming physical hits & self-hits (even with 20,000 Armour and +15% base PDR),
        Assert.Equal(0, Game.PlayerDamageReduction(player).Physical);
        Assert.Equal(1000, Game.MitigateTaken(player, DamageType.Physical, 1000, 0, 75));

        // (c) Bleed DoT reduction (ChargeEffects.Reduction.Physical == 0),
        Assert.Equal(0, ChargeEffects.Reduction(k => Game.CharacterPlayerStats(player).GetValueOrDefault(k)).Physical);

        // (d) While Armour rating itself stays intact for Armour-applies-to-Elemental/Chaos!
        Assert.True(player.Pools.Armour >= 20_000);
        overrides[PlayerHitMitigation.ArmourAppliesToChaos] = 1;
        player.Pools = Game.PoolsFor(player, 80);
        int chaosWithArmour = Game.MitigateTaken(player, DamageType.Chaos, 1000, 0, 75);
        Assert.True(chaosWithArmour < 1000);
    }
}
