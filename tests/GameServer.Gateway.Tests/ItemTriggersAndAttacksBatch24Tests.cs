using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class ItemTriggersAndAttacksBatch24Tests
{
    static Item MakeItemWithMods(string baseId, params string[] modIds)
    {
        var baseType = Program.Items.Find(baseId) ?? throw new InvalidOperationException($"Missing base {baseId}");
        var mods = modIds.Select(id =>
        {
            var mod = Program.Items.Mods.ById(id) ?? throw new InvalidOperationException($"Missing mod {id}");
            return new ItemMod(ModSection.Explicit, mod.Hash, mod.Stats.Select(s => s.Min).ToArray());
        }).ToArray();
        return ItemCatalog.Create(baseType) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = mods,
        };
    }

    [Fact]
    public async Task Batch24_item_triggers_admit_void_arrows_temporal_anomaly_and_elemental_warding()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);

        // Equip Batch 24 items across distinct slots to verify worn admission of all effects.
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMace6",
            "OnHitWhileCursedTriggeredCurseNovaUnique__1"));
        items.Add(PlayerInventories.Ring1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Rings/RingAtlas1",
            "TentacleSmashOnKillUnique__1_"));
        items.Add(PlayerInventories.BodyArmour, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/BodyArmours/BodyDexInt15",
            "GlimpseOfEternityWhenHitUnique__1"));
        items.Add(PlayerInventories.Boots, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Boots/BootsStrDex3",
            "TriggerRainOfArrowsOnBowAttackUnique__1",
            "TriggerToxicRainOnBowAttackUnique__1",
            "StalkingPustuleOnKillUnique__1"));
        items.Add(PlayerInventories.Helmet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Helmets/HelmetAtlas1",
            "GrantsDeathWishUnique__1__"));
        items.Add(PlayerInventories.Ring2, 0, 0, MakeItemWithMods(
            "Metadata/Items/Quivers/Quiver14",
            "VoidShotOnSkillUseUnique__1_",
            "MaximumVoidArrowsUnique__1"));

        var wornIds = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.ElementalWardingEffect, wornIds);
        Assert.Contains(Game.TentacleSmashEffect, wornIds);
        Assert.Contains(Game.GlimpseOfEternityEffect, wornIds);
        Assert.Contains(Game.RainOfArrowsTriggeredEffect, wornIds);
        Assert.Contains(Game.ToxicRainTriggeredEffect, wornIds);
        Assert.Contains(Game.StalkingPustuleEffect, wornIds);
        Assert.Contains(Game.DeathWishEffect, wornIds);
        Assert.Contains(Game.VoidShotEffect, wornIds);

        // 1. S-396 Void Arrows accrue every 1000 ms up to MaximumVoidArrows (5).
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        double t0 = Game.AreaTime(player);
        Assert.Equal(0, Game.CurrentVoidArrowCount(player, now: t0));
        Assert.Equal(2, Game.CurrentVoidArrowCount(player, now: t0 + 2.2));
        Assert.Equal(5, Game.CurrentVoidArrowCount(player, now: t0 + 10.0));

        // 2. S-396 Glimpse of Eternity reduces enemy action speed by 40% and applies TemporalAnomalyBuffRow.
        var enemy = new SpawnedMonster("Target", new(50, 50, 0), 0, 0, 5000)
        {
            Hostile = true,
            Life = 5000,
            MaxLife = 5000,
            ObjectId = 0x8000020,
        };
        player.Area.Monsters[enemy.ObjectId] = enemy;
        double baseAction = Game.MonsterActionFactor(enemy, now: 10.0);
        Game.SpawnGlimpseOfEternityZoneLocked(player, 0x0103, (50, 50), radius: 24, slowPct: 40, duration: 10, now: 10.0);
        Assert.Equal(40, Game.GlimpseOfEternityActionSlowPct(enemy, now: 10.1));
        Assert.True(Game.MonsterActionFactor(enemy, now: 10.1) < baseAction);
        Assert.True(player.Area.Buffs.HasRow(enemy.ObjectId, Game.TemporalAnomalyBuffRow));

        // 3. S-399 Elemental Warding refuses to trigger when player is NOT cursed, then triggers when cursed,
        // removing the curse and granting curse immunity (BuffDefinitions row 1114).
        var wardingSkill = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == Game.ElementalWardingEffect);
        uint wardingHost = Game.SupportedSkill(player, wardingSkill.Id).WornGrant!.Value.Host;
        var session = Game.ProjectilesFor(player);
        Assert.False(Game.PlayerIsCursedAt(player, now: 10.0));
        Assert.False(Game.ReleaseElementalWardingLocked(player, session, wardingSkill.Id, wardingHost, (50, 50), now: 10.0));

        await Game.AddPlayerDebuff(player, 79, enemy.ObjectId, new Dictionary<uint, int> { [Stat.PhysicalDamageTakenPlusPct] = 20 }, 10);
        Assert.True(Game.PlayerIsCursedAt(player, now: 10.0));
        Assert.True(Game.ReleaseElementalWardingLocked(player, session, wardingSkill.Id, wardingHost, (50, 50), now: 10.0));
        Assert.False(Game.PlayerIsCursedAt(player, now: 10.0));
        Assert.True(Game.ElementalWardingImmunityActive(player, now: 10.5));
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.ElementalWardingBuffRow));
    }

    [Fact]
    public async Task Batch24_thirst_for_blood_and_fiery_impact_apply_reservation_beams_and_admission()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);

        // Equip Jack, the Axe (Weapon1) and a Heist Fiery Impact mace (Offhand1).
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/OneHandWeapons/OneHandAxes/OneHandAxe20",
            "GrantsVampiricIconSkillUnique__1"));
        items.Add(PlayerInventories.Offhand1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMace1",
            "TriggeredFieryImpactOnHitWithWeaponImplicitE3"));

        var wornIds = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.ThirstForBloodEffect, wornIds);
        Assert.Contains(Game.FieryImpactEffect, wornIds);

        var thirstSource = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == Game.ThirstForBloodEffect);
        var reservation = Game.SupportedReservationCost(player, thirstSource.Id);
        Assert.NotNull(reservation);
        Assert.True(reservation!.Value.LifePercent > 0);

        int reservedBefore = Game.AdditionalLifeReservation(player);
        Assert.True(await Game.ToggleThirstForBlood(player, thirstSource.Id, thirstSource.Effect, thirstSource.Name, reservation.Value));
        Assert.True(Game.ThirstForBloodActive(player));
        Assert.True(Game.AdditionalLifeReservation(player) > reservedBefore);
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.ThirstForBloodBuffRow));

        // Non-bleeding nearby monster gives 0 bleeding beams; bleeding monster gives 1 beam and +24000/min life regen.
        var origin = player.Walk.Position(Game.AreaTime(player));
        var mob = new SpawnedMonster("Bleeder", new(origin.X + 10, origin.Y, 0), 0, 0, 5000)
        {
            Hostile = true,
            Life = 5000,
            MaxLife = 5000,
            ObjectId = 0x8000030,
        };
        player.Area.Monsters[mob.ObjectId] = mob;
        double now = Game.AreaTime(player);
        Assert.Equal(0, Game.ThirstForBloodTargetCount(player, now));

        mob.Bleeds.Add(now, 100, 5, aggravated: false);
        Assert.Equal(1, Game.ThirstForBloodTargetCount(player, now));
        Game.MarkPlayerStats(player, PlayerStatStep.Auras);
        var stats = Game.CharacterPlayerStats(player);
        Assert.Equal(20, stats.GetValueOrDefault(Stat.VampiricIconBleedingDamagePlusPctFinal));
        Assert.True(stats.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute) >= 24000);

        // Toggling off releases life reservation and clears buffs.
        Assert.True(await Game.ToggleThirstForBlood(player, thirstSource.Id, thirstSource.Effect, thirstSource.Name, reservation.Value));
        Assert.False(Game.ThirstForBloodActive(player));
        Assert.Equal(reservedBefore, Game.AdditionalLifeReservation(player));
        Assert.False(player.Area.Buffs.HasRow(player.Id, Game.ThirstForBloodBuffRow));
    }
}
