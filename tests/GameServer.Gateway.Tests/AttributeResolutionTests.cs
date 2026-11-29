using System.Collections.Immutable;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public sealed class AttributeResolutionTests
{
    [Fact]
    public void An_item_that_revokes_its_own_requirements_does_not_leave_other_equipment_inactive()
    {
        var previous = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string owner = $"test-attributes-{Guid.NewGuid():N}";
        string name = $"Attr{Guid.NewGuid():N}"[..20];
        TestEnvironment.OpenOwnSaves(name);
        try
        {
            int row = Program.Skills.RowOfClass(1);
            var basis = Program.Skills.ClassFor(row);
            var player = new Player(new(1, "attribute-test", 100, 100, 100, 100, null, []), 1, 1)
            {
                Character = { Name = name, ClassRow = row, Experience = CharacterStats.ExperienceFor(100) },
                Instance = new(),
                Pools = CharacterStats.For(basis, 100),
                LeagueModule = new(new League("Standard", "Standard", false, false), new HashSet<string>(["Game", owner])),
            };
            Program.DriveByServer(player, name);
            var items = Program.Items;
            var inventories = Game.ItemsOf(player);
            var armourType = items.All.First(t => t.Supported && t.Class == "Body Armour"
                && t.DropLevel <= 100 && items.Requirements(t).Dex >= 100);
            var armour = inventories.Add(PlayerInventories.BodyArmour, 0, 0, ItemCatalog.Create(armourType));
            using var rule = GameEvents.AttributeResolution.Add(owner, p => ReferenceEquals(p, player)
                ? new([], input => new(input.ClassAttributes, input.Raw.GetValueOrDefault(Stat.IntelligenceIs0) == 0
                    ? (300, 300, 300) : input.ClassAttributes)) : null);

            player.Pools = Game.PoolsFor(player, 100);
            Assert.False(Game.IsInactive(player, armour.Id));
            var axe = Assert.IsType<Item>(new UniqueCatalog(items).Create("Actum", new Random(42)));
            var suppressor = inventories.Add(PlayerInventories.Weapon1, 0, 0, axe);

            player.Pools = Game.PoolsFor(player, 100);
            Assert.True(Game.IsInactive(player, suppressor.Id));
            Assert.False(Game.IsInactive(player, armour.Id));
            Assert.Equal(300, Game.CurrentGemRequirements(player).Dexterity);
        }
        finally
        {
            TestEnvironment.ReleaseOwnSaves();
            Program.SetGameLogic(previous!);
        }
    }

    [Fact]
    public void Rule_resolves_equipment_pools_and_virtual_requirements_and_expires_on_unload()
    {
        var previous = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string owner = $"test-attributes-{Guid.NewGuid():N}";
        string name = $"Attr{Guid.NewGuid():N}"[..20];
        TestEnvironment.OpenOwnSaves(name);
        try
        {
            int row = Program.Skills.RowOfClass(1);
            var basis = Program.Skills.ClassFor(row);
            var player = new Player(new(1, "attribute-test", 100, 100, 100, 100, null, []), 1, 1)
            {
                Character = { Name = name, ClassRow = row, Experience = CharacterStats.ExperienceFor(100) },
                Instance = new(),
                Pools = CharacterStats.For(basis, 100),
                LeagueModule = new(new League("Standard", "Standard", false, false), new HashSet<string>(["Game", owner])),
            };
            Program.DriveByServer(player, name);
            var items = Program.Items;
            var inventories = Game.ItemsOf(player);
            var armourType = items.All.First(t => t.Supported && t.Class == "Body Armour"
                && t.DropLevel <= 100 && items.Requirements(t).Str >= 100);
            var armour = inventories.Add(PlayerInventories.BodyArmour, 0, 0, ItemCatalog.Create(armourType));
            var ringType = items.Find("Metadata/Items/Rings/Ring2")!;
            const uint marker = Stat.BaseFireDamageResistancePct;
            var mod = items.Mods.All.First(m => m.Level <= 100 && m.Stats.Count == 1
                && m.Stats[0] is { Local: false, Id: marker });
            var ring = inventories.Add(PlayerInventories.Ring1, 0, 0, ItemCatalog.Create(ringType) with
            {
                RequiredLevel = 1,
                Mods = [new(ModSection.Explicit, mod.Hash, [17])],
            });

            var fireballType = items.Find("Metadata/Items/Gems/SkillGemFireball")!;
            var fireball = ItemCatalog.Create(fireballType) with { GemExperience = items.Gem(fireballType)!.ExperienceFor(20) };
            player.Pools = Game.PoolsFor(player, 100);
            Assert.True(Game.IsInactive(player, armour.Id));
            Assert.NotNull(Game.GemRequirementsUnmetAt(player, fireball, null));
            int life = (int)player.Pools.Life;
            using var rule = GameEvents.AttributeResolution.Add(owner, p => ReferenceEquals(p, player)
                ? new(ImmutableHashSet.Create(marker), input =>
                    input.Raw.GetValueOrDefault(marker) < 17 ? null : new(
                        (input.ClassAttributes.Strength + 12, input.ClassAttributes.Dexterity, input.ClassAttributes.Intelligence),
                        (250, 250, 250),
                        ImmutableDictionary<uint, int>.Empty.Add(Stat.BasePenetrateElementalResistancesPct, 7)))
                : null);
            Assert.True(Game.EnsureConditionalItemPools(player));
            Assert.False(Game.IsInactive(player, armour.Id));
            Assert.Equal(basis.Strength + 12, player.Pools.Strength);
            Assert.Equal(life + 6, (int)player.Pools.Life);
            var requirements = Game.CurrentGemRequirements(player);
            Assert.Equal(250, requirements.Strength);
            Assert.Null(Game.GemRequirementsUnmetAt(player, fireball, requirements));
            Assert.Null(Game.GemRequirementsUnmetAt(player, fireball, null));
            Assert.Equal(250, Game.PlayerStat(player, Stat.VirtualStrengthForRequirements));
            Assert.Equal(7, Game.PlayerStat(player, Stat.BasePenetrateElementalResistancesPct));

            inventories.Remove(PlayerInventories.Ring1, ring.Id);
            Assert.True(Game.EnsureConditionalItemPools(player));
            Assert.True(Game.IsInactive(player, armour.Id));
            inventories.Add(PlayerInventories.Ring1, 0, 0, ring.Item);
            Assert.True(Game.EnsureConditionalItemPools(player));
            Assert.False(Game.IsInactive(player, armour.Id));

            rule.Dispose();
            Assert.True(Game.EnsureConditionalItemPools(player));
            Assert.True(Game.IsInactive(player, armour.Id));
            Assert.Equal(basis.Strength, Game.CurrentGemRequirements(player).Strength);
            Assert.NotNull(Game.GemRequirementsUnmetAt(player, fireball, null));
            Assert.Equal(0, Game.PlayerStat(player, Stat.BasePenetrateElementalResistancesPct));
        }
        finally
        {
            TestEnvironment.ReleaseOwnSaves();
            Program.SetGameLogic(previous!);
        }
    }
}
