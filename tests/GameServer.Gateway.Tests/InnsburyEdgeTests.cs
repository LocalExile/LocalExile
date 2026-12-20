using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public class InnsburyEdgeTests
{
    [Theory]
    [InlineData("Innsbury Edge")]
    [InlineData("Replica Innsbury Edge")]
    public void Insanity_uses_the_hidden_modifier_section(string name)
    {
        var sword = new UniqueCatalog.Definition(name, "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword13", []);
        var mod = new ModCatalog.Mod(12811, "DamnedWeaponEffectsUnique__1", 62145, "", 1, 3, 1, []);
        Assert.Equal(ModSection.Hidden, UniqueCatalog.DefaultSectionOf(sword, mod));
    }
}
