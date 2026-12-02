using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class SkillReservationExemptionTests
{
    [Fact]
    public void Mod_granted_crab_exemption_waives_only_mana()
    {
        using var f = new MinionUtilityTests.Fixture();
        const string effect = "AspectOfTheCrab";
        var armour = new UniqueCatalog(Program.Items).Create("Craiceann's Carapace", new Random(504))!;
        Game.ItemsOf(f.Player).Add(PlayerInventories.BodyArmour, 0, 0, armour);
        var skill = Assert.Single(Game.GemSkillEffects(f.Player), g => Program.Skills.EffectId(g.Effect) == effect);
        Assert.Equal(2500, Game.SupportedReservationCost(f.Player, skill.Id)!.Value.ManaPercent);

        uint exemption = AuraCatalog.NoManaReservationStat(effect);
        bool bloodMagic = false;
        using var grant = GameEvents.PlayerStatSources.Add("Game", (p, stats) =>
            ReferenceEquals(p, f.Player)
                ? new Dictionary<uint, int>(stats) { [exemption] = 1, [Stat.KeystoneBloodMagic] = bloodMagic ? 1 : 0 }
                : stats);
        var mana = Game.SupportedReservationCost(f.Player, skill.Id)!.Value;
        bloodMagic = true;
        var life = Game.SupportedReservationCost(f.Player, skill.Id)!.Value;
        Assert.Equal((0, 0, 0, 2500), (mana.ManaPercent, mana.LifePercent, life.ManaPercent, life.LifePercent));
    }

    [Theory]
    [InlineData("Temporal Rift", "Carnal Armour", PlayerInventories.BodyArmour, "ChronomanceReservesNoMana", 1000, 0)]
    [InlineData("Malevolence", "Onyx Amulet", PlayerInventories.Amulet, "MalevolenceNoReservationUnique__1", 5000, 0)]
    [InlineData("Purity of Fire", "Carnal Armour", PlayerInventories.BodyArmour, "ChronomanceReservesNoMana", 3500, 3500)]
    public void Equipped_modifier_exempts_only_its_skill_in_either_resource(
        string gem, string itemBase, byte slot, string modifier, int ordinaryPercent, int equippedPercent)
    {
        using var f = new MinionUtilityTests.Fixture();
        ushort skill = f.Equip((gem, 1)).Single();
        bool bloodMagic = false;
        using var sources = GameEvents.PlayerStatSources.Add("Game", (p, stats) =>
            bloodMagic && ReferenceEquals(p, f.Player)
                ? new Dictionary<uint, int>(stats) { [Stat.KeystoneBloodMagic] = 1 }
                : stats);

        (int Mana, int Life) Cost(bool useBloodMagic)
        {
            bloodMagic = useBloodMagic;
            var cost = Game.SupportedReservationCost(f.Player, skill)!.Value;
            return (cost.ManaPercent, cost.LifePercent);
        }

        Assert.Equal(((ordinaryPercent, 0), (0, ordinaryPercent)), (Cost(false), Cost(true)));
        var item = ItemCatalog.Create(Program.Items.Find(itemBase)!) with
        {
            Rarity = ItemRarity.Unique,
            Mods = [new(ModSection.Explicit, Program.Items.Mods.ById(modifier)!.Hash, [1])],
        };
        Game.ItemsOf(f.Player).Add(slot, 0, 0, item);
        Assert.Equal(((equippedPercent, 0), (0, equippedPercent)), (Cost(false), Cost(true)));
    }
}
