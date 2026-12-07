using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch26CombatAndSkillsTests
{
    [Fact]
    public void Batch26_mark_on_hit_cooldown_and_overloaded_intensity_scale_and_activate_cleanly()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var skills = Game.SkillsFor(player);

        // S-275: Mark on Hit trigger cooldown uses support cooldown divided by cooldown recovery rate.
        int markEffect = skills.EffectRow("AssassinsMark");
        var markGem = new Game.SupportedGem(markEffect, 20, 0, [], new Dictionary<uint, int>());
        double baseCd = Game.MarkOnHitCooldownSeconds(player, markGem, new Dictionary<uint, int>());
        double fastCd = Game.MarkOnHitCooldownSeconds(player, markGem, new Dictionary<uint, int>
        {
            [Stat.VirtualCooldownSpeedPlusPct] = 100,
        });
        Assert.Equal(4.0, baseCd, 4);
        Assert.Equal(2.0, fastCd, 4);

        // S-278: Overloaded Intensity activates for 10s after losing 6 Intensity stacks and projects spell crit bonuses.
        int spellEffect = skills.EffectRow("Fireball");
        var ovStats = new Dictionary<uint, int>
        {
            [Stat.VirtualSkillGainsIntensity] = 1,
            [Stat.VirtualMaximumIntensity] = 3,
            [Stat.VirtualIntensityLossMsWhileMovingInterval] = 500,
            [Stat.Of("gain_overloaded_intensity_for_x_ms_after_losing_6_intensity")] = 10000,
            [Stat.Of("additional_critical_strike_chance_per_overloaded_intensity")] = 100,
            [Stat.Of("critical_strike_multiplier_+_per_overloaded_intensity")] = 40,
        };
        var ovGem = new Game.SupportedGem(spellEffect, 20, 0, [], ovStats);
        double t = Game.AreaTime(player);
        for (int i = 0; i < 3; i++) Game.GainIntensity(player, ovGem);
        player.Walk.Teleport(105, 100, t + 0.1);
        Assert.False(Game.OverloadedIntensityActive(player, t + 0.1));

        for (int i = 0; i < 3; i++) Game.GainIntensity(player, ovGem);
        player.Walk.Teleport(110, 100, t + 0.2);
        Assert.True(Game.OverloadedIntensityActive(player, t + 0.2));
        Assert.Equal(1, Game.OverloadedIntensityStacks(player, t + 0.2));

        var projected = Game.ApplyCurrentIntensity(player, 0x4100, ovGem);
        Assert.Equal(100, projected.Stats[Stat.SpellAdditionalCriticalStrikeChancePermyriad]);
        Assert.Equal(40, projected.Stats[Stat.BaseCriticalStrikeMultiplierPlus]);

        // Stacks up to 3 (losing 6 more twice -> 3 stacks, 4th trigger caps at 3) and expires cleanly.
        for (int cycle = 0; cycle < 3; cycle++)
        {
            for (int j = 0; j < 2; j++)
            {
                for (int i = 0; i < 3; i++) Game.GainIntensity(player, ovGem);
                player.Walk.Teleport(115 + cycle * 10 + j * 5, 100, t + 0.3 + cycle * 0.2 + j * 0.1);
            }
        }
        Assert.Equal(3, Game.OverloadedIntensityStacks(player, t + 1.0));
        var maxed = Game.ApplyCurrentIntensity(player, 0x4100, ovGem);
        Assert.Equal(300, maxed.Stats[Stat.SpellAdditionalCriticalStrikeChancePermyriad]);
        Assert.Equal(120, maxed.Stats[Stat.BaseCriticalStrikeMultiplierPlus]);
        Assert.Equal(0, Game.OverloadedIntensityStacks(player, t + 20.0));
        VerifySocketedMarkOnHit(f);
    }

    static void VerifySocketedMarkOnHit(TriggeredSummonTests.Fixture fixture)
    {
        var player = fixture.Player;
        ushort mark = fixture.Equip(("Assassin's Mark", 20), ("Mark On Hit Support", 20)).First();
        var gem = Game.SupportedSkill(player, mark);
        Assert.True(gem.Stats.GetValueOrDefault(Stat.TriggerOnAttackHitAgainstRareOrUnique) > 0);
        uint cost = (uint)Game.SupportedStats(player, mark)[Stat.ManaCost];
        Assert.True(cost > 0);
        var stats = new Dictionary<uint, int>();
        var random = new Random(1855);
        SpawnedMonster Target(uint id, MonsterRarity rarity) =>
            player.Area.Monsters[id] = new("mark target", new(100, 100, 0), 0, 0, 2000)
                { ObjectId = id, Hostile = true, Rarity = rarity };
        void Hit(SpawnedMonster target, double now, bool spell = false, bool own = true) =>
            Game.AilmentsOnHitLocked(player, target.ObjectId, target, DamagePacket.Empty, spell, false,
                100, stats, null, now, random, playerHit: own);
        var normal = Target(500, MonsterRarity.Normal);
        var rare = Target(501, MonsterRarity.Rare);
        var unique = Target(502, MonsterRarity.Unique);
        uint mana = player.PlayerMana;
        Hit(normal, 10);
        Hit(unique, 10, spell: true);
        Hit(unique, 10, own: false);
        player.Reservations.Secondary = true;
        Hit(unique, 10);
        player.Reservations.Secondary = false;
        Assert.Equal(mana, player.PlayerMana);
        player.PlayerMana = 0;
        Hit(unique, 10);
        Assert.False(player.SkillReadyAt.ContainsKey(gem.Effect));
        Assert.Empty(unique.Curses.All);

        player.PlayerMana = mana;
        Hit(unique, 10);
        Assert.Equal(mark, Assert.Single(unique.Curses.All).Value.Skill);
        Assert.Empty(normal.Curses.All);
        Assert.Empty(rare.Curses.All);
        Assert.Equal(mana - cost, player.PlayerMana);
        Assert.Equal(14, player.SkillReadyAt[gem.Effect], 6);
        Hit(rare, 13.999);
        Assert.Empty(rare.Curses.All);
        Hit(rare, 14);
        Assert.Empty(unique.Curses.All);
        Assert.Equal(mark, Assert.Single(rare.Curses.All).Value.Skill);
        Assert.Equal(mana - 2 * cost, player.PlayerMana);
    }

    [Fact]
    public void Batch26_bench_expanded_move_portal_refresh_hungry_loop_vendor_and_vaal_cleave_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);

        // S-756: Crafting bench Ctrl+click moves items from ExpandedInventory onto the bench and back.
        var ringType = catalog.Find("Iron Ring")!;
        var placedExpanded = items.Put(PlayerInventories.ExpandedInventory, new InventoryItem(777, 0, 0, ItemCatalog.Create(ringType)));
        var intoBench = ItemMoves.MoveToBench(items, placedExpanded.Id, intoBench: true, Game.ShapeOf,
            fromExpanded: true, expandedAllowed: true);
        Assert.NotNull(intoBench);
        Assert.Equal(PlayerInventories.ExpandedInventory, intoBench!.From);
        Assert.Equal(PlayerInventories.CraftingBench, intoBench.To);
        var outOfBench = ItemMoves.MoveToBench(items, placedExpanded.Id, intoBench: false, Game.ShapeOf,
            fromExpanded: false, expandedAllowed: true);
        Assert.NotNull(outOfBench);
        Assert.Equal(PlayerInventories.CraftingBench, outOfBench!.From);
        // Offered items stay locked against bench quick-move.
        Assert.NotNull(items.Offer(outOfBench.To, placedExpanded.Id, 0, 0, Game.ShapeOf));
        Assert.Null(ItemMoves.MoveToBench(items, placedExpanded.Id, intoBench: true, Game.ShapeOf,
            fromExpanded: false, expandedAllowed: true));
        Assert.NotNull(items.TakeBack(placedExpanded.Id));

        // S-749: Standing portal variation tracks portal cosmetic changes dynamically.
        player.Character.CosmeticPortalVariation = 5;
        Assert.Equal((ushort)5, Game.PortalVariationForOwner(player, player.Character.Name, 0x1001));
        player.Character.CosmeticPortalVariation = 12;
        Assert.Equal((ushort)12, Game.PortalVariationForOwner(player, player.Character.Name, 0x1001));

        // S-375-vendor: Vendoring The Hungry Loop with consumed support mods returns max-level support gems.
        var consumedMod = catalog.All
            .Select(t => (Type: t, Gem: catalog.Gem(t)))
            .Where(x => x.Gem is { IsSupport: true })
            .SelectMany(x => x.Gem!.Variants.Select((v, idx) => (x.Type, Gem: x.Gem!, Variant: idx, v.ConsumedModRow)))
            .First(x => x.ConsumedModRow is int r && catalog.Mods.Row(r) is { } m
                && m.Stats.Any(s => s.Id == Stat.LocalUniqueHungryLoopHasConsumedGem));
        var modDef = catalog.Mods.Row(consumedMod.ConsumedModRow!.Value)!;
        var hungryRing = ItemCatalog.Create(catalog.ById("Metadata/Items/Rings/Ring40") ?? ringType) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = [new ItemMod(ModSection.Explicit, modDef.Hash, [.. modDef.Stats.Select(s => s.Min)])],
        };
        var recipes = new VendorRecipes(catalog);
        var quote = recipes.Evaluate([new InventoryItem(888, 0, 0, hungryRing)], new Random(1), player: player);
        Assert.Contains(quote.Rewards, r => r.TypeHash == consumedMod.Type.Hash
            && r.GemExperience == consumedMod.Gem.ExperienceFor(consumedMod.Gem.MaxLevel)
            && r.Quality == 0);

        // S-783: Vaal Cleave rare kill grants Executioner (2139) and Stolen Modifiers (2138) buffs.
        var skills = Game.SkillsFor(player);
        int vaalCleaveEffect = skills.EffectRow("VaalCleave");
        var vaalStats = skills.EffectStats(vaalCleaveEffect, 20, 0).ToDictionary(s => s.Item1, s => s.Item2);
        var rareMod = catalog.Mods.All.First(m => m.Domain == 3 && m.Stats.Count > 0 && StolenMods.EligibleAffixes(
            new MonsterModSet([new ItemMod(ModSection.Explicit, m.Hash, [.. m.Stats.Select(s => s.Min)])], [], new MonsterModEffects(new Dictionary<uint, int>())), catalog.Mods).Any());
        var rareVictim = new SpawnedMonster("Rare", new PlayerWalk(100, 100, 38), 100, 100, 1000)
        {
            Rarity = MonsterRarity.Rare,
            Hostile = true,
            Life = 0,
            Dead = true,
            Mods = new MonsterModSet([new ItemMod(ModSection.Explicit, rareMod.Hash, [.. rareMod.Stats.Select(s => s.Min)])], [], new MonsterModEffects(new Dictionary<uint, int>())),
        };
        double now = Game.AreaTime(player);
        Game.VaalCleaveOnKillLocked(player, rareVictim, vaalStats, new Dictionary<uint, int>());
        Assert.True(Game.VaalCleaveExecutionerCullingActive(player, now));
        Assert.True(Game.VaalCleaveExecutionerAoeMore(player, now) > 0);
        var lowTarget = new SpawnedMonster("Low", new PlayerWalk(102, 100, 38), 102, 100, 1000)
        {
            Hostile = true,
            Life = 300,
        };
        Assert.True(Game.VaalCleaveExecutionerLowLifeMore(player, lowTarget, now) > 1.0);
    }
}
