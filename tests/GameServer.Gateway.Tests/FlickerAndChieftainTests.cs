using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class FlickerAndChieftainTests
{
    static SpawnedMonster CreateUniqueBoss(Player player, uint id = 1, bool hostile = true, bool dead = false, uint life = 1000,
        MonsterRarity rarity = MonsterRarity.Unique) =>
        new("Unique Boss", player.NewMonsterWalk(id, 105, 100, 30, 1, false), 0, 0, life)
        {
            Rarity = rarity,
            Hostile = hostile,
            Dead = dead,
        };

    static ushort EquipFlickerStrike(Player player)
    {
        var items = Game.ItemsOf(player);
        foreach (var it in items.Items(PlayerInventories.Weapon1).ToArray())
            items.Remove(PlayerInventories.Weapon1, it.Id);
        var sword = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!) with
        {
            Sockets = [new(SocketColour.White, ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemFlickerStrike")!))],
            Links = [1],
        };
        items.Add(PlayerInventories.Weapon1, 0, 0, sword);
        return Assert.Single(Game.GemSkillEffects(player), g => g.Name == "Flicker Strike").Id;
    }

    static void EquipBuffEffectBody(Player player, int buffEffectPct)
    {
        var items = Game.ItemsOf(player);
        foreach (var it in items.Items(PlayerInventories.BodyArmour).ToArray())
            items.Remove(PlayerInventories.BodyArmour, it.Id);
        var buffMod = Program.Items.Mods.ById("IncreasedBuffEffectivenessBodyInt12")!;
        var body = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!) with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [new(ModSection.Explicit, buffMod.Hash, [buffEffectPct])],
        };
        items.Add(PlayerInventories.BodyArmour, 0, 0, body);
    }

    [Fact]
    public async Task Flicker_strike_buff_scales_movement_speed_by_buff_effect_and_clamps_at_zero()
    {
        using (var f = new MinionUtilityTests.Fixture())
        {
            var player = f.Player;
            ushort flickerId = EquipFlickerStrike(player);

            await Game.GrantFlickerSpeed(player, flickerId);
            Assert.Equal(20, Game.FlickerMovementPct(player));

            EquipBuffEffectBody(player, 30);
            await Game.GrantFlickerSpeed(player, flickerId);
            Assert.Equal(26, Game.FlickerMovementPct(player));

            // Truncation toward zero: 20 * 114 / 100 = 22, 20 * 115 / 100 = 23.
            EquipBuffEffectBody(player, 14);
            await Game.GrantFlickerSpeed(player, flickerId);
            Assert.Equal(22, Game.FlickerMovementPct(player));

            EquipBuffEffectBody(player, 15);
            await Game.GrantFlickerSpeed(player, flickerId);
            Assert.Equal(23, Game.FlickerMovementPct(player));

            // Re-casting at -100% buff effect overwrites the active non-zero buff to 0% rather than leaving it stale.
            EquipBuffEffectBody(player, -100);
            await Game.GrantFlickerSpeed(player, flickerId);
            Assert.Equal(0, Game.FlickerMovementPct(player));
        }

        // Fresh cast at -100% buff effect clamps to 0%.
        using (var f = new MinionUtilityTests.Fixture())
        {
            var player = f.Player;
            ushort flickerId = EquipFlickerStrike(player);
            EquipBuffEffectBody(player, -100);

            await Game.GrantFlickerSpeed(player, flickerId);
            Assert.Equal(0, Game.FlickerMovementPct(player));
        }
    }

    [Fact]
    public void Loyalty_chieftain_triggers_enforce_savage_hit_and_active_mark_guards()
    {
        // 1. Spirit of Utula (SpiritChieftainsWhenHitLocked): 0/0 max-life guard, 15% Savage Hit boundary,
        //    real CharacterPlayerStats instant leech propagation, and shared cooldown.
        using (var f = new MinionUtilityTests.Fixture())
        {
            var player = f.Player;
            player.Clock.Stop();
            player.Character.Passives.Add(21301);
            player.Character.Tattoos = new Dictionary<ushort, string> { [21301] = "Loyalty Tattoo of Utula" };
            var stats = new Dictionary<uint, int> { [Stat.NumKitavaTattoos] = 2 };
            double now = Game.AreaTime(player);

            // Guard against 0 >= 0 when max life or life lost is 0.
            player.Pools = new(85, 0, 100, int.MaxValue, 0);
            player.PlayerLife = 1;
            Assert.False(Game.SpiritChieftainsWhenHitLocked(player, stats, blocked: false, critical: false, lifeLost: 0));
            Assert.Null(player.SpiritChieftains.Active(now));

            player.Pools = new(85, 1000, 100, int.MaxValue, 0);
            player.PlayerLife = 800;
            Assert.False(Game.SpiritChieftainsWhenHitLocked(player, stats, blocked: false, critical: false, lifeLost: 149));
            Assert.Null(player.SpiritChieftains.Active(now));

            Assert.True(Game.SpiritChieftainsWhenHitLocked(player, stats, blocked: false, critical: false, lifeLost: 150));
            var active = player.SpiritChieftains.Active(now);
            Assert.NotNull(active);
            Assert.Equal((ushort)2271, active!.Row);
            Assert.Equal(12.0, active.Until - now, 6);
            Assert.NotNull(player.SpiritChieftains.Pending);
            Assert.Equal(9998, player.SpiritChieftains.Pending!.Variety);
            Assert.Equal(35, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.LeechPctIsInstant));

            Assert.False(Game.SpiritChieftainsWhenHitLocked(player, stats, blocked: false, critical: false, lifeLost: 200));
            Assert.Null(player.SpiritChieftains.Active(now + 12.0));
        }

        // 2. Spirit of Rakiata (LoyaltyCritVsMarkedUniqueLocked): active-mark, owner, rarity, hostility, and life guards.
        using (var f = new MinionUtilityTests.Fixture())
        {
            var player = f.Player;
            player.Pools = new(85, 1000, 100, int.MaxValue, 0);
            player.PlayerLife = 1000;
            player.Clock.Stop();
            player.Character.Passives.Add(21301);
            player.Character.Tattoos = new Dictionary<ushort, string> { [21301] = "Loyalty Tattoo of Rakiata" };
            var stats = new Dictionary<uint, int>();
            double now = Game.AreaTime(player);

            var unique = CreateUniqueBoss(player, id: 10);
            Assert.False(unique.HasCurses);
            Game.LoyaltyCritVsMarkedUniqueLocked(player, unique, stats);
            Assert.False(unique.HasCurses);
            Assert.Null(player.SpiritChieftains.Active(now));

            // Non-mark curse, another caster's mark, and expired mark must not trigger.
            unique.Curses.All[(player.Id, "Vulnerability")] = new MonsterCurses.Curse(
                player.Id, "Vulnerability", 1, 0, 1, now, now + 10, Aura: false, Mark: false, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, unique, stats);
            Assert.Null(player.SpiritChieftains.Active(now));

            unique.Curses.All[(player.Id + 99, "AssassinsMark")] = new MonsterCurses.Curse(
                player.Id + 99, "AssassinsMark", 2, 0, 2, now, now + 30, Aura: false, Mark: true, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, unique, stats);
            Assert.Null(player.SpiritChieftains.Active(now));

            unique.Curses.All[(player.Id, "AssassinsMark")] = new MonsterCurses.Curse(
                player.Id, "AssassinsMark", 2, 0, 3, now - 10, now - 1, Aura: false, Mark: true, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, unique, stats);
            Assert.Null(player.SpiritChieftains.Active(now));

            // Rare and non-hostile enemies with active marks must not trigger.
            var rare = CreateUniqueBoss(player, id: 11, rarity: MonsterRarity.Rare);
            rare.Curses.All[(player.Id, "AssassinsMark")] = new MonsterCurses.Curse(
                player.Id, "AssassinsMark", 2, 0, 4, now, now + 30, Aura: false, Mark: true, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, rare, stats);
            Assert.Null(player.SpiritChieftains.Active(now));

            var friendlyUnique = CreateUniqueBoss(player, id: 13, hostile: false);
            friendlyUnique.Curses.All[(player.Id, "AssassinsMark")] = new MonsterCurses.Curse(
                player.Id, "AssassinsMark", 2, 0, 6, now, now + 30, Aura: false, Mark: true, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, friendlyUnique, stats);
            Assert.Null(player.SpiritChieftains.Active(now));

            // Hostile Unique with the player's active Mark triggers Rakiata's Leadership.
            unique.Curses.All[(player.Id, "AssassinsMark")] = new MonsterCurses.Curse(
                player.Id, "AssassinsMark", 2, 0, 7, now, now + 30, Aura: false, Mark: true, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, unique, stats);

            var active = player.SpiritChieftains.Active(now);
            Assert.NotNull(active);
            Assert.Equal((ushort)2274, active!.Row);
            Assert.Equal(12.0, active.Until - now, 6);
            Assert.NotNull(player.SpiritChieftains.Pending);
            Assert.Equal(9994, player.SpiritChieftains.Pending!.Variety);
            Assert.Equal(1.1, Game.PlayerActionFactor(player), 6);
            Assert.Null(player.SpiritChieftains.Active(now + 12.0));
        }

        // 3. Killing-blow critical strike on a Marked Unique (Dead=true, Life=0 after damage) still triggers Rakiata.
        using (var f = new MinionUtilityTests.Fixture())
        {
            var player = f.Player;
            player.Pools = new(85, 1000, 100, int.MaxValue, 0);
            player.PlayerLife = 1000;
            player.Clock.Stop();
            player.Character.Passives.Add(21301);
            player.Character.Tattoos = new Dictionary<ushort, string> { [21301] = "Loyalty Tattoo of Rakiata" };
            double now = Game.AreaTime(player);

            var lethalUnique = CreateUniqueBoss(player, id: 14, dead: true, life: 0);
            lethalUnique.Curses.All[(player.Id, "AssassinsMark")] = new MonsterCurses.Curse(
                player.Id, "AssassinsMark", 2, 0, 8, now, now + 30, Aura: false, Mark: true, new Dictionary<uint, int>());
            Game.LoyaltyCritVsMarkedUniqueLocked(player, lethalUnique, new Dictionary<uint, int>());

            var active = player.SpiritChieftains.Active(now);
            Assert.NotNull(active);
            Assert.Equal((ushort)2274, active!.Row);
            Assert.Equal(1.1, Game.PlayerActionFactor(player), 6);
        }
    }
}
