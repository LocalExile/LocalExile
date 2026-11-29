using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

// Whispers of Infinity: "Skills Cost Energy Shield instead of Mana or Life" (base_skills_cost_es_instead_of_mana_life).
// Pearl of Tsoatha: each local_pearl_random_support_gem_N roll supports the skills of one slot (1 Helmet, 2 Gloves,
// 3 Boots, 4 Passive Tree) with an IndexableNonActiveSupportGems support.
public sealed class WhispersAndPearlTests
{
    static Player PlayerOf(string name) => new(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
    {
        Character = { Name = name, Experience = CharacterStats.ExperienceFor(100) },
        PlayerLife = 2000,
        PlayerMana = 1000,
        Instance = new(),
        Pools = new(100, 2000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
        LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"]))
    };

    static Item Gem(string name)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20),
        };
    }

    static void InGame(string name, Action<Player> test)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        Saves.Open(path); Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = PlayerOf(name + Guid.NewGuid().ToString("N"));
        using var waived = TestRequirements.Waive(player);
        try { test(player); }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!); Program.SetGameLogic(previous!); TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public void Whispers_of_Infinity_pays_the_mana_cost_from_energy_shield()
    {
        InGame("Whispers", player =>
        {
            var items = Game.ItemsOf(player);
            var wand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!);
            items.Add(PlayerInventories.Weapon1, 0, 0, wand with { Sockets = [new(SocketColour.White, Gem("Fireball"))], Links = [1] });
            ushort fireball = Game.GemSkillEffects(player).Single().Id;
            Assert.True(Game.PayMana(player, fireball, out uint manaCost, out _));
            Assert.True(manaCost > 0);
            player.PlayerMana = 1000;

            items.Add(PlayerInventories.Amulet, 0, 0, Assert.IsType<Item>(Game.Uniques.Create("Whispers of Infinity", new Random(3))));
            // Energy Shield is still empty: refused, and the Mana is not spent instead.
            Assert.False(Game.PayMana(player, fireball, out _, out _));
            player.EnergyShield.Recover(uint.MaxValue);
            uint full = player.EnergyShield.Current, manaBefore = player.PlayerMana;
            Assert.True(Game.PayMana(player, fireball, out uint mana, out uint life));
            Assert.Equal((0u, 0u, manaBefore, full - manaCost), (mana, life, player.PlayerMana, player.EnergyShield.Current));
            // Not enough Energy Shield: the use is refused, even with Mana to spare.
            player.EnergyShield.Spend(player.EnergyShield.Current - (manaCost - 1));
            Assert.False(Game.CanPaySkillCost(player, fireball));
            Assert.Equal(manaBefore, player.PlayerMana);
        });
    }

    [Fact]
    public void Pearl_of_Tsoatha_supports_skills_in_its_rolled_slot()
    {
        InGame("Pearl", player =>
        {
            var items = Game.ItemsOf(player);
            var gloves = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Armours/Gloves/GlovesStr1")!);
            items.Add(PlayerInventories.Gloves, 0, 0, gloves with { Sockets = [new(SocketColour.White, Gem("Cleave"))], Links = [1] });
            ushort cleave = Game.GemSkillEffects(player).Single().Id;
            string[] Supports() => [.. Game.SupportedSkillAt(player, cleave, null).Supports.Select(s => s.Effect.Id)];
            var pearl = Assert.IsType<Item>(Game.Uniques.Create("Pearl of Tsoatha", new Random(5)));
            // Roll 1: Gloves, IndexableNonActiveSupportGems 96 (Concentrated Effect), level 20; roll 2 goes to the Helmet.
            Item Rolled(int firstSlot) => pearl with
            {
                Mods = [.. pearl.Mods.Select(m => Program.Items.Mods.ByHash(m.Hash)?.Id switch
                {
                    "UniquePearlSupportOne" => m with { Values = [firstSlot, 96, 20] },
                    "UniquePearlSupportTwo" => m with { Values = [1, 96, 20] },
                    _ => m,
                })],
            };
            var ring = items.Add(PlayerInventories.Ring1, 0, 0, Rolled(2));
            Assert.Equal(["SupportConcentratedEffect"], Supports());

            items.Remove(PlayerInventories.Ring1, ring.Id);
            items.Add(PlayerInventories.Ring1, 0, 0, Rolled(3));
            Assert.Empty(Supports());
        });
    }
}
