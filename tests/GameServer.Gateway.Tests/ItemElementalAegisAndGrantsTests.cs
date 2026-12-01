using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public class ItemElementalAegisAndGrantsTests
{
    static Item MakeItemWithMod(string baseId, string modId)
    {
        var baseType = Program.Items.Find(baseId) ?? throw new InvalidOperationException($"Missing base {baseId}");
        var mod = Program.Items.Mods.ById(modId) ?? throw new InvalidOperationException($"Missing mod {modId}");
        var values = mod.Stats.Select(s => s.Min).ToArray();
        return ItemCatalog.Create(baseType) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = [new ItemMod(ModSection.Explicit, mod.Hash, values)],
        };
    }

    [Fact]
    public async Task Item_granted_elemental_aegis_shields_absorb_matching_hits_recharge_and_retire_on_unequip()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);

        // Fire Aegis (Invictus Solaris): 1000 max Fire absorption, 10s recharge.
        var fireShield = MakeItemWithMod("Metadata/Items/Armours/Shields/ShieldStrInt13", "TriggeredFireAegisSkillUnique__1_");
        items.Add(PlayerInventories.Offhand1, 0, 0, fireShield);

        var fireSlot = Game.ElementalAegisStatus(player, Game.FireAegisEffect, now: 10);
        Assert.True(fireSlot.Active);
        Assert.Equal(1000, fireSlot.Maximum);
        Assert.Equal(1000, fireSlot.Current);
        await Game.SendElementalAegis(player);
        var fireBuff = player.Area.Buffs.Get(player.Id, Game.FireAegisBuffRow, player.Id);
        Assert.NotNull(fireBuff);
        Assert.Equal([1u], fireBuff.Values); // 1-based AegisVariations index (Fire = 0 -> wire 1)

        // Pure Cold hit bypasses Fire Aegis completely.
        var coldPacket = DamagePacket.Of(DamageType.Cold, 300, 300);
        Assert.Equal(300, Game.ElementalItemAegisDamage(player, 300, coldPacket, now: 10));
        Assert.Equal(1000, fireSlot.Current);

        // Mixed Fire (600) + Cold (400) hit: Fire Aegis absorbs the 600 Fire portion only.
        var mixedPacket = DamagePacket.Of(DamageType.Fire, 600, 600).Add(DamageType.Cold, new(400, 400));
        Assert.Equal(400, Game.ElementalItemAegisDamage(player, 1000, mixedPacket, now: 10));
        Assert.Equal(400, fireSlot.Current);

        // Second Fire hit (500) depletes remaining 400 and overflows 100; recharge timer starts at t=12 (12 + 10 = 22).
        var firePacket = DamagePacket.Of(DamageType.Fire, 500, 500);
        Assert.Equal(100, Game.ElementalItemAegisDamage(player, 500, firePacket, now: 12));
        Assert.True(fireSlot.Depleted);
        Assert.Equal(22, fireSlot.RestoresAt);

        // Further hits while depleted do not delay restoration.
        Assert.Equal(200, Game.ElementalItemAegisDamage(player, 200, DamagePacket.Of(DamageType.Fire, 200, 200), now: 15));
        Assert.Equal(22, fireSlot.RestoresAt);
        Assert.False(fireSlot.Advance(21.5));
        Assert.True(fireSlot.Advance(22));
        Assert.Equal(1000, fireSlot.Current);

        // Swap to Elemental Aegis (Magna Eclipsis): retires Fire Aegis and absorbs all elemental components.
        items.Remove(PlayerInventories.Offhand1, items.Items(PlayerInventories.Offhand1).Single().Id);
        var elemShield = MakeItemWithMod("Metadata/Items/Armours/Shields/ShieldStr17", "TriggeredElementalAegisSkillUnique__1_");
        items.Add(PlayerInventories.Offhand1, 0, 0, elemShield);

        Assert.False(Game.ElementalAegisStatus(player, Game.FireAegisEffect, now: 25).Exists);
        var elemSlot = Game.ElementalAegisStatus(player, Game.ElementalAegisEffect, now: 25);
        Assert.True(elemSlot.Active);
        Assert.Equal(1000, elemSlot.Maximum);
        var triPacket = DamagePacket.Of(DamageType.Fire, 250, 250)
            .Add(DamageType.Cold, new(250, 250))
            .Add(DamageType.Lightning, new(250, 250));
        Assert.Equal(0, Game.ElementalItemAegisDamage(player, 750, triPacket, now: 25));
        Assert.Equal(250, elemSlot.Current);
    }

    [Fact]
    public void Batch23_item_granted_skills_admit_and_apply_void_gaze_and_darktongue_kiss()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);

        // 1. S-401: Ruthless Arborix Dash admission.
        Assert.True(Game.IsDashEffect("DashArborixHardMode"));

        // 2. S-390, S-391, S-392, S-394, S-397: worn skill admission across item grants.
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMod(
            "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/Sceptre18", "ScorchingRaySkillUnique__1"));
        items.Add(PlayerInventories.Offhand1, 0, 0, MakeItemWithMod(
            "Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMace1", "TriggeredAbyssalCryUnique__1"));
        items.Add(PlayerInventories.Helmet, 0, 0, MakeItemWithMod(
            "Metadata/Items/Armours/Helmets/HelmetInt11", "GrantsVoidGazeUnique__1"));
        items.Add(PlayerInventories.BodyArmour, 0, 0, MakeItemWithMod(
            "Metadata/Items/Armours/BodyArmours/BodyDexInt17", "LocalDisplayGrantLevelXShadeFormUnique__1"));
        items.Add(PlayerInventories.Ring1, 0, 0, MakeItemWithMod(
            "Metadata/Items/Rings/Ring1", "GrantsDarktongueKissUnique__1"));

        var wornIds = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains("ScorchingRayDivineUnique", wornIds);
        Assert.Contains(Game.VoidGazeEffect, wornIds);
        Assert.Contains(Game.ShadeFormEffect, wornIds);
        Assert.Contains(Game.DarktongueKissEffect, wornIds);
        Assert.Contains(Game.TriggeredIntimidatingCryEffect, wornIds);

        // 3. S-392 Void Gaze reduces Chaos Resistance and expires after its duration.
        var monster = new SpawnedMonster("Target", new(50, 50, 0), 0, 0, 5000)
        {
            Hostile = true,
            Life = 5000,
            MaxLife = 5000,
            ObjectId = 0x8000010,
        };
        player.Area.Monsters[monster.ObjectId] = monster;

        int baseChaosRes = Game.MonsterHitResistance(monster, DamageType.Chaos, default, now: 10).Value;
        Assert.Equal(1, Game.ApplyVoidGazeLocked(player, 0x1001, (50, 50), radius: 25, chaosResistanceDelta: -20, duration: 10, now: 10));
        Assert.Equal(baseChaosRes - 20, Game.MonsterHitResistance(monster, DamageType.Chaos, default, now: 15).Value);
        Assert.Equal(baseChaosRes, Game.MonsterHitResistance(monster, DamageType.Chaos, default, now: 21).Value);

        // 4. S-391 Darktongue's Kiss applies chaos DoT and debuff row 915.
        var cast = new MonsterContagion.Cast(800, 5, 25, 1, 0x1002, Caster: player);
        Assert.Equal(1, Game.ApplyDarktongueKissLocked(player, (50, 50), cast, now: 10));
        Assert.True(player.Area.Buffs.HasRow(monster.ObjectId, Game.DarktongueKissBuffRow));
    }
}
