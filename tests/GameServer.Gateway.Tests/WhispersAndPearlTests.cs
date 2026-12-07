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
            // Wire skill stats publish the same ES cost with Mana and Life at 0.
            var wire = Game.PlayerSkills(player).Single(s => s.Id == fireball).Stats!.ToDictionary(s => s.Key, s => s.Value);
            Assert.Equal(((int)manaCost, 0, 0), (wire.GetValueOrDefault(Stat.EsCost), wire.GetValueOrDefault(Stat.ManaCost), wire.GetValueOrDefault(Stat.LifeCost)));

            // Petrified Blood above Low Life does not add 40% to the ES cost (no Mana cost remains, matching wire stats).
            player.PetrifiedBlood.Activate(1, 2, loseOverTimePct: 81, preventPct: 40, lifeCostPct: 40,
                manaPercent: 3500, lowLifeThresholdPct: 50, buff: 7, now: 0);
            player.EnergyShield.Recover(uint.MaxValue);
            full = player.EnergyShield.Current;
            Assert.True(Game.PayMana(player, fireball, out mana, out life));
            Assert.Equal((0u, 0u, full - manaCost), (mana, life, player.EnergyShield.Current));
            player.PetrifiedBlood.Suspend();

            // Focused Channelling scales the ES cost once (200% at 5s), not twice.
            var staff = ItemCatalog.Create(Program.Items.Find("Gnarled Branch")!);
            var existingWand = Assert.Single(items.Items(PlayerInventories.Weapon1));
            items.Remove(PlayerInventories.Weapon1, existingWand.Id);
            items.Add(PlayerInventories.Weapon1, 0, 0, staff with
            {
                Sockets = [new(SocketColour.White, Gem("Blight")), new(SocketColour.White, Gem("Focused Channelling Support"))],
                Links = [2],
            });
            ushort blight = Game.GemSkillEffects(player).Single(g => g.Name == "Blight").Id;
            int blightBase = Game.SupportedStats(player, blight).GetValueOrDefault(Stat.ManaCost);
            Assert.True(blightBase > 0);
            player.EnergyShield.Recover(uint.MaxValue);
            full = player.EnergyShield.Current;
            Assert.True(Game.PayMana(player, blight, out mana, out life, 100, channelSeconds: 5));
            Assert.Equal((0u, 0u, full - (uint)(blightBase * 2)), (mana, life, player.EnergyShield.Current));

            // Not enough Energy Shield: the use is refused, even with Mana to spare.
            player.EnergyShield.Spend(player.EnergyShield.Current - (uint)(blightBase - 1));
            Assert.False(Game.CanPaySkillCost(player, blight));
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
            items.Add(PlayerInventories.Gloves, 0, 0, gloves with
            {
                Sockets = [new(SocketColour.White, Gem("Cleave")), new(SocketColour.White, Gem("Fireball"))],
                Links = [2],
            });
            ushort cleave = Game.GemSkillEffects(player).Single(g => g.Name == "Cleave").Id;
            ushort fireball = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball").Id;
            string[] Supports(ushort skill, Game.GemRequirementSnapshot? req = null) =>
                [.. Game.SupportedSkillAt(player, skill, req).Supports.Select(s => s.Effect.Id)];
            var pearl = Assert.IsType<Item>(Game.Uniques.Create("Pearl of Tsoatha", new Random(5)));
            // Roll 1: Gloves, IndexableNonActiveSupportGems 96 (Concentrated Effect) or 111 (Cast On Critical Strike);
            // roll 2 goes to the Helmet.
            Item Rolled(int firstSlot, int firstIndex = 96) => pearl with
            {
                Mods = [.. pearl.Mods.Select(m => Program.Items.Mods.ByHash(m.Hash)?.Id switch
                {
                    "UniquePearlSupportOne" => m with { Values = [firstSlot, firstIndex, 20] },
                    "UniquePearlSupportTwo" => m with { Values = [1, 96, 20] },
                    _ => m,
                })],
            };
            var ring = items.Add(PlayerInventories.Ring1, 0, 0, Rolled(2));
            Assert.Equal(["SupportConcentratedEffect"], Supports(cleave));

            Assert.Null(Game.Supports.RandomSupportEffect(-1));
            Assert.Null(Game.Supports.NonActiveSupportEffect(-1));
            Assert.Equal(Program.Skills.EffectRow("SupportCastOnCriticalStrike"), Game.Supports.NonActiveSupportEffect(111));

            // Dual-effect supports (Cast On Critical Strike, index 111) emit both GrantedEffect and GrantedEffect2.
            items.Remove(PlayerInventories.Ring1, ring.Id);
            ring = items.Add(PlayerInventories.Ring1, 0, 0, Rolled(2, 111));
            Assert.Equal(["SupportCastOnCriticalStrike"], Supports(cleave));
            Assert.Equal(["SupportCastOnCritTriggered"], Supports(fireball));

            // Inactive ring adds nothing.
            var inactiveRing = new Game.GemRequirementSnapshot(100, 1000, 1000, 1000, items.EquipmentSnapshot(), new HashSet<uint> { ring.Id });
            Assert.Empty(Supports(cleave, inactiveRing));
            Assert.Empty(Supports(fireball, inactiveRing));

            items.Remove(PlayerInventories.Ring1, ring.Id);
            ring = items.Add(PlayerInventories.Ring1, 0, 0, Rolled(3));
            Assert.Empty(Supports(cleave));

            // Slot 4 supports skills granted by the Passive Tree (Tide Caller -> BrineTorrent).
            player.Character.DescendancyNodes.Add(17080);
            ushort brine = Game.GemSkillEffects(player).Single(g => g.Name == "BrineTorrent").Id;
            Assert.Empty(Supports(brine));
            items.Remove(PlayerInventories.Ring1, ring.Id);
            items.Add(PlayerInventories.Ring1, 0, 0, Rolled(4, 96));
            Assert.Equal(["SupportConcentratedEffect"], Supports(brine));
        });
    }
}
