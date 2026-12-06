using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class StatuesAspectsAndGloveEnchantsTests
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
    public async Task Batch25_petrification_statue_and_crafted_aspects_apply_gaze_petrify_reservation_and_buffs()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);

        // Equip Gorgon's Gaze (Helmet) and all four crafted Aspects across jewellery/armour slots.
        items.Add(PlayerInventories.Helmet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Helmets/HelmetStrInt6",
            "PetrificationStatueUnique__1"));
        items.Add(PlayerInventories.Ring1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Rings/Ring1",
            "GrantsBrineKingAspectCrafted"));
        items.Add(PlayerInventories.Ring2, 0, 0, MakeItemWithMods(
            "Metadata/Items/Rings/Ring1",
            "GrantsLunarisAspectCrafted"));
        items.Add(PlayerInventories.Amulet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Amulets/Amulet1",
            "GrantsSolarisAspectCrafted"));
        items.Add(PlayerInventories.Belt, 0, 0, MakeItemWithMods(
            "Metadata/Items/Belts/Belt1",
            "GrantsArakaaliAspectCrafted"));

        var wornIds = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.PetrificationStatueEffect, wornIds);
        Assert.Contains(Game.AspectOfTheBrineKingEffect, wornIds);
        Assert.Contains(Game.AspectOfLunarisEffect, wornIds);
        Assert.Contains(Game.AspectOfSolarisEffect, wornIds);
        Assert.Contains(Game.AspectOfArakaaliEffect, wornIds);

        // 1. S-395: Summon Petrification Statue slows enemies in its forward cone and petrifies on the 3rd pulse.
        var origin = player.Walk.Position(Game.AreaTime(player));
        var frontEnemy = new SpawnedMonster("Front", new(origin.X + 15, origin.Y, 0), 0, 0, 50000)
        {
            Hostile = true,
            Life = 50000,
            MaxLife = 50000,
            ObjectId = 0x8000101,
        };
        var behindEnemy = new SpawnedMonster("Behind", new(origin.X - 15, origin.Y, 0), 0, 0, 5000)
        {
            Hostile = true,
            Life = 5000,
            MaxLife = 5000,
            ObjectId = 0x8000102,
        };
        player.Area.Monsters[frontEnemy.ObjectId] = frontEnemy;
        player.Area.Monsters[behindEnemy.ObjectId] = behindEnemy;

        var statueSkill = Game.GemSkillEffects(player)
            .Single(g => Game.SkillsFor(player).EffectId(g.Effect) == Game.PetrificationStatueEffect);
        double t0 = Game.AreaTime(player);
        Game.SummonPetrificationStatueLocked(player, statueSkill.Id, origin, (1, 0), gazeSlowPct: 30,
            petrifySeconds: 5, duration: 10, now: t0);
        Assert.Equal(30, Game.PetrificationStatueGazeSlowPct(frontEnemy, t0 + 0.1));
        Assert.Equal(0, Game.PetrificationStatueGazeSlowPct(behindEnemy, t0 + 0.1));
        Assert.False(Game.MonsterPetrifiedByStatue(frontEnemy, t0 + 0.1));

        Assert.True(Game.PulseActivePetrificationStatue(player, t0 + 0.5));
        Assert.False(Game.MonsterPetrifiedByStatue(frontEnemy, t0 + 0.55));
        Assert.True(Game.PulseActivePetrificationStatue(player, t0 + 1.0));
        Assert.True(Game.MonsterPetrifiedByStatue(frontEnemy, t0 + 1.05));
        Assert.Equal(0d, Game.MonsterActionFactor(frontEnemy, t0 + 1.05));
        Assert.True(player.Area.Buffs.HasRow(frontEnemy.ObjectId, Game.PetrificationStatuePetrifiedBuffRow));

        // 2. S-398: Toggle Brine King, Solaris, and Arakaali Aspects, verifying reservation, stats, and Solaris exposure.
        var brine = Game.GemSkillEffects(player)
            .Single(g => Game.SkillsFor(player).EffectId(g.Effect) == Game.AspectOfTheBrineKingEffect);
        var solaris = Game.GemSkillEffects(player)
            .Single(g => Game.SkillsFor(player).EffectId(g.Effect) == Game.AspectOfSolarisEffect);
        var arakaali = Game.GemSkillEffects(player)
            .Single(g => Game.SkillsFor(player).EffectId(g.Effect) == Game.AspectOfArakaaliEffect);

        int reservedBefore = Game.ReservedMana(player);
        Assert.True(await Game.ToggleCraftedAspect(player, brine.Id, brine.Effect, brine.Name,
            Game.SupportedReservationCost(player, brine.Id)!.Value));
        Assert.True(Game.CraftedAspectActive(player, Game.AspectOfTheBrineKingEffect));
        Assert.True(Game.ReservedMana(player) > reservedBefore);
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.BrineKingAspectBuffRow));

        Assert.True(await Game.ToggleCraftedAspect(player, solaris.Id, solaris.Effect, solaris.Name,
            Game.SupportedReservationCost(player, solaris.Id)!.Value));
        Assert.True(Game.CraftedAspectActive(player, Game.AspectOfSolarisEffect));
        Assert.True(Game.SolarisAspectFireExposurePct(frontEnemy, Game.AreaTime(player)) < 0);
        Assert.True(player.Area.Buffs.HasRow(frontEnemy.ObjectId, Game.SolarisAspectExposureBuffRow));

        Assert.True(await Game.ToggleCraftedAspect(player, arakaali.Id, arakaali.Effect, arakaali.Name,
            Game.SupportedReservationCost(player, arakaali.Id)!.Value));
        var stats = Game.CharacterPlayerStats(player);
        Assert.True(stats.GetValueOrDefault(Stat.ChillEffectPlusPct) >= 50);
        Assert.True(stats.GetValueOrDefault(Stat.ColdPenetrationPctVsChilledEnemies) >= 10);
        Assert.True(stats.GetValueOrDefault(Stat.WitheredOnHitFor2SecondsPctChance) >= 100);
        Assert.True(stats.GetValueOrDefault(Stat.LifeRecoveryRatePlusPctPerWitherOnSelf) >= 3);

        // Toggle all three off and confirm reservation returns to baseline.
        Assert.True(await Game.ToggleCraftedAspect(player, brine.Id, brine.Effect, brine.Name,
            Game.SupportedReservationCost(player, brine.Id)!.Value));
        Assert.True(await Game.ToggleCraftedAspect(player, solaris.Id, solaris.Effect, solaris.Name,
            Game.SupportedReservationCost(player, solaris.Id)!.Value));
        Assert.True(await Game.ToggleCraftedAspect(player, arakaali.Id, arakaali.Effect, arakaali.Name,
            Game.SupportedReservationCost(player, arakaali.Id)!.Value));
        Assert.Equal(reservedBefore, Game.ReservedMana(player));

        // 3. Wave 3: ViolentPace, DeathWalk, ArcaneWake (200-mana Slipstream), UnseenStrike, and ShieldShatter.
        items.Remove(PlayerInventories.Belt, items.Items(PlayerInventories.Belt).Single().Id);
        items.Add(PlayerInventories.Boots, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Boots/BootsStr1",
            "DeathWalk",
            "ViolentPaceUnique__1"));
        items.Add(PlayerInventories.Belt, 0, 0, MakeItemWithMods(
            "Metadata/Items/Belts/Belt1",
            "TriggerArcaneWakeSkillUnique__1"));
        items.Add(PlayerInventories.Offhand1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Shields/ShieldStr1",
            "StrUniqueShieldTriggerShieldShatterOnBlock") with { Quality = 20 });
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/OneHandWeapons/Daggers/Dagger1",
            "UniqueSecretBladeGrantHiddenBlade"));

        var walkWorn = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.DeathWalkEffect, walkWorn);
        Assert.Contains(Game.ViolentPaceEffect, walkWorn);
        Assert.Contains(Game.ArcaneWakeEffect, walkWorn);
        Assert.Contains(Game.ShieldShatterEffect, walkWorn);
        Assert.Contains(Game.UnseenStrikeEffect, walkWorn);

        // DeathWalk + ViolentPace footstep consumes a corpse and damages nearby enemy.
        var dwVariety = Game.Monsters.All.First(v => v.LifeData.IsUsableAsCorpse(0));
        var dwCorpse = new SpawnedMonster(dwVariety.Id, new(origin.X + 4, origin.Y, 0), 0, 0, 2000)
        {
            Variety = dwVariety,
            Hostile = true,
            Dead = true,
            Life = 0,
            MaxLife = 2000,
            ObjectId = 0x8000105,
        };
        player.Area.Monsters[dwCorpse.ObjectId] = dwCorpse;
        double tw = Game.AreaTime(player) + 2.0;
        Assert.Equal(2, Game.StepItemWalkTriggersLocked(player, tw));
        Assert.True(dwCorpse.CorpseConsumed);

        // ArcaneWake triggers Slipstream (+10% action speed) once 200 mana is spent.
        Assert.False(Game.RecordArcaneWakeManaSpentLocked(player, 100, tw));
        Assert.Equal(0, Game.ArcaneWakeActionSpeedPct(player, tw));
        Assert.True(Game.RecordArcaneWakeManaSpentLocked(player, 100, tw + 0.1));
        Assert.Equal(10, Game.ArcaneWakeActionSpeedPct(player, tw + 0.2));
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.ArcaneWakeBuffRow));

        // ShieldShatter triggers on block, strips shield defences & block on pools, grants quality-scaled spell phys + buff values,
        // and prevents immediate re-trigger.
        player.Pools = Game.PoolsFor(player, player.Pools.Level);
        int armourBeforeShatter = player.Pools.Armour;
        int blockBeforeShatter = player.Pools.BlockChance;
        Assert.True(armourBeforeShatter > 0);
        Assert.True(blockBeforeShatter > 0);
        Assert.False(Game.ShieldShatteredActive(player, tw + 0.2));
        Assert.True(Game.TriggerShieldShatterOnBlockLocked(player, tw + 0.2));
        Assert.True(Game.ShieldShatteredActive(player, tw + 0.3));
        Assert.False(Game.TriggerShieldShatterOnBlockLocked(player, tw + 0.3));
        Assert.Equal(0, player.Pools.BlockChance);
        Assert.Equal(0, player.Pools.SpellBlockChance);
        Assert.False(player.Pools.AttackBlockAtMaximum);
        Assert.False(player.Pools.SpellBlockAtMaximum);
        Assert.True(player.Pools.Armour < armourBeforeShatter);
        var shatterStats = Game.CharacterPlayerStats(player);
        Assert.True(shatterStats.GetValueOrDefault(Stat.SpellMaximumAddedPhysicalDamage) >= 20 * 23);
        Game.ClearItemWalkTriggers(player);
        Assert.False(Game.ShieldShatteredActive(player, tw + 0.3));
        Assert.Equal(armourBeforeShatter, player.Pools.Armour);
        Assert.Equal(blockBeforeShatter, player.Pools.BlockChance);

        // UnseenStrike requires Phasing (returns 0 while not phasing).
        Assert.Equal(0, Game.TriggerUnseenStrikeWhilePhasingLocked(player, tw + 0.4));

        // 4. Wave 4: S-414 (Settlers SRS/Phantasm), S-417 (crafted Wolf), S-436 (Cinders/Tears of Rot), S-440 (Blazing Glare/Caustic Retribution).
        foreach (var it in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, it.Id);
        foreach (var it in items.Items(PlayerInventories.Offhand1).ToArray()) items.Remove(PlayerInventories.Offhand1, it.Id);
        foreach (var it in items.Items(PlayerInventories.Belt).ToArray()) items.Remove(PlayerInventories.Belt, it.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1",
            "ResentmentFireDegenSkillUnique__1",
            "AnimosityPhysDegenSkillUnique__1",
            "VillageSummonRagingSpiritOnKill",
            "VillageSummonPhantasmOnCorpseConsume",
            "JunMaster2WolfOnKill1"));
        items.Add(PlayerInventories.Belt, 0, 0, MakeItemWithMods(
            "Metadata/Items/Belts/Belt1",
            "SolartwineUniqueBelt55",
            "BitingBraidUniqueBelt52"));

        var w4Worn = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains("AshwakerSummonRagingSpiritOnKill", w4Worn);
        Assert.Contains("TriggeredSummonGhostOnKill", w4Worn);
        Assert.Contains("SummonSpectralWolf", w4Worn);
        Assert.Contains(Game.ResentmentCindersEffect, w4Worn);
        Assert.Contains(Game.AnimosityTearsEffect, w4Worn);
        Assert.Contains(Game.SolartwineBlindingNovaEffect, w4Worn);
        Assert.Contains(Game.BitingBraidNovaEffect, w4Worn);

        // Bow attack hit applies both Cinders (Fire DoT) and Tears of Rot (Physical DoT) to frontEnemy.
        Assert.Equal(2, Game.TriggerItemElementalOnHitLocked(player, frontEnemy, attack: true, critical: false, tw + 1.0));
        Assert.Equal(2, Game.ActiveItemBowDotCount(frontEnemy, tw + 1.1));

        // When-hit triggers both Blazing Glare and Caustic Retribution, damaging nearby frontEnemy.
        uint frontBefore = frontEnemy.Life;
        Assert.Equal(2, Game.TriggerItemElementalWhenHitLocked(player, tw + 1.2, frontEnemy.ObjectId));
        Assert.True(frontEnemy.Life < frontBefore);

        // 5. Wave 5: S-365-worm-spawn (Squirming Terror), S-435 (Taunting Contraption), S-437 (Arbalists), S-441 (Ceaseless Flesh).
        foreach (var it in items.Items(PlayerInventories.Ring1).ToArray()) items.Remove(PlayerInventories.Ring1, it.Id);
        foreach (var it in items.Items(PlayerInventories.Ring2).ToArray()) items.Remove(PlayerInventories.Ring2, it.Id);
        foreach (var it in items.Items(PlayerInventories.Belt).ToArray()) items.Remove(PlayerInventories.Belt, it.Id);
        items.Add(PlayerInventories.Ring1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Rings/Ring1",
            "SummonWrithingWormEveryXMsUnique__1"));
        items.Add(PlayerInventories.Ring2, 0, 0, MakeItemWithMods(
            "Metadata/Items/Rings/Ring1",
            "SummonWrithingWormEveryXMsUnique__1"));
        Assert.Equal(2, Game.SquirmingTerrorWormCount(player));

        items.Add(PlayerInventories.Belt, 0, 0, MakeItemWithMods(
            "Metadata/Items/Belts/Belt1",
            "SummonTauntingContraptionOnFlaskUseImplicitE1",
            "GrantsSummonArbalistsSkillUnique__1_",
            "CeaselessFleshGrantedSkillUnique__1"));
        var w5Worn = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains("SummonTauntingContraption", w5Worn);
        Assert.Contains("SummonArbalists", w5Worn);
        Assert.Contains("CeaselessFleshUnique", w5Worn);
        Assert.Equal(1, Game.TriggerTauntingContraptionOnFlaskUseLocked(player, tw + 2.0));
        // Cooldown prevents immediate second trigger on the next flask use.
        Assert.Equal(0, Game.TriggerTauntingContraptionOnFlaskUseLocked(player, tw + 2.1));

        // 6. Wave 6: S-411 (MartyrExplosion), S-412 (Deadhand Talisman), S-438 (GhostCannons),
        //    S-442 (BarnacleSnap), S-431 (The Saviour Reflections), S-415 (Dancing Dervish).
        var martyrMod = Game.ItemsFor(player).Mods.ById(Game.MartyrTouchModId)!;
        var talismanMod = Game.ItemsFor(player).Mods.ById(Game.DeadhandTalismanModId)!;
        var martyrMob = new SpawnedMonster("MartyrMob", new(origin.X + 4, origin.Y, 0), 0, 0, 1000)
        {
            Hostile = true, Dead = true, Life = 0, MaxLife = 1000, Level = 60, ObjectId = 0x8000301,
            Mods = new([new(ModSection.Explicit, martyrMod.Hash, [1, 55])], [], MonsterModEffects.None),
        };
        Assert.True(Game.HasMartyrTouch(martyrMob));
        Assert.True(Game.QueueMartyrExplosionLocked(player, martyrMob.ObjectId, martyrMob, origin));
        Assert.False(Game.QueueMartyrExplosionLocked(player, martyrMob.ObjectId, martyrMob, origin));

        var talismanMob = new SpawnedMonster("TalismanMob", new(origin.X + 8, origin.Y, 0), 0, 0, 5000)
        {
            Hostile = true, Dead = false, Life = 5000, MaxLife = 5000, Level = 60, ObjectId = 0x8000302,
            Rarity = MonsterRarity.Rare,
            Mods = new([new(ModSection.Explicit, talismanMod.Hash, [30, 1])], [], MonsterModEffects.None),
        };
        player.Area.Monsters[talismanMob.ObjectId] = talismanMob;
        Assert.True(Game.HasDeadhandTalisman(talismanMob));
        bool queuedWorms = false;
        for (int attempt = 0; attempt < 20 && !queuedWorms; attempt++)
            queuedWorms = Game.QueueTalismanBloodWormsOnHitLocked(player, talismanMob.ObjectId, talismanMob, tw + 3.0, new Random(attempt));
        Assert.True(queuedWorms);

        foreach (var it in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, it.Id);
        foreach (var it in items.Items(PlayerInventories.Offhand1).ToArray()) items.Remove(PlayerInventories.Offhand1, it.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1",
            "DeepwaterSwordGrantedSkillGhostCannons",
            "SummonDoubleOnCritUnique__1"));
        items.Add(PlayerInventories.Offhand1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Shields/ShieldStrDex11",
            "GrantsCreateBarnacleSkillUnique"));

        var w6Worn = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.GhostCannonsEffect, w6Worn);
        Assert.Contains(Game.BarnacleSnapEffect, w6Worn);
        Assert.Contains(Game.UniqueMirageWarriorsEffect, w6Worn);

        var cannonWeapon = Game.WeaponFor(player);
        int cannonsFired = Game.TriggerGhostCannonsOnAttackLocked(player, AttackHand.Main,
            cannonWeapon, null, (origin.X + 20, origin.Y), tw + 4.0);
        Assert.True(cannonsFired >= 6);
        Assert.Equal(0, Game.TriggerGhostCannonsOnAttackLocked(player, AttackHand.Main,
            cannonWeapon, null, (origin.X + 20, origin.Y), tw + 4.05));

        bool barnacleCreated = false;
        for (int attempt = 0; attempt < 30 && !barnacleCreated; attempt++)
            barnacleCreated = Game.TryCreateBarnacleOnOffhandEventLocked(player, talismanMob,
                sourceEffect: -1, offhandAttack: true, killingBlow: false, tw + 4.2, new Random(attempt));
        Assert.True(barnacleCreated);
        uint beforeSnap = talismanMob.Life;
        Assert.Equal(1, Game.TickDeepwaterBarnaclesLocked(player, tw + 4.25));
        Assert.True(talismanMob.Life < beforeSnap);

        // S-415: The Dancing Dervish admits ManifestDancingDervishes and tracks manifested count/weapon lock.
        foreach (var it in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, it.Id);
        foreach (var it in items.Items(PlayerInventories.Offhand1).ToArray()) items.Remove(PlayerInventories.Offhand1, it.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword15",
            "DisplayManifestWeaponUnique__1",
            "SimulatedRampageUnique__1"));
        Assert.Contains(Game.ManifestDancingDervishesEffect, Game.WornGrantedSkillsOf(player).Select(g => g.EffectId));
        Assert.False(Game.DancingDervishManifested(player));
    }

    [Fact]
    public async Task Batch25_glove_enchants_and_unyielding_flame_enforce_attack_crit_and_when_crit_gates()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);

        // Equip Unyielding Flame (Offhand1), Force+Flames OnHit (Gloves), Light WhenCrit (Boots), Winter WhenHit (Body),
        // and Frost OnKill (Helmet) to exercise all four glove-enchant trigger families.
        items.Add(PlayerInventories.Offhand1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Shields/ShieldStrInt4",
            "CommandmentOfInfernoOnCritUnique__1"));
        items.Add(PlayerInventories.Gloves, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Gloves/GlovesStr1",
            "EnchantmentOfForceOnHit4",
            "EnchantmentOfFlamesOnHit4"));
        items.Add(PlayerInventories.Boots, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Boots/BootsStr1",
            "EnchantmentOfLightWhenCrit4"));
        items.Add(PlayerInventories.BodyArmour, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/BodyArmours/BodyStr1",
            "EnchantmentOfWinterWhenHit4"));
        items.Add(PlayerInventories.Helmet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Helmets/HelmetStr1",
            "EnchantmentOfFrostOnKill4"));

        var wornIds = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.UniqueInfernoOnCritEffect, wornIds);
        Assert.Contains("EnchantmentOfForceOnHit4", wornIds);
        Assert.Contains("EnchantmentOfFlamesOnHit4", wornIds);
        Assert.Contains("EnchantmentOfLightWhenCrit4", wornIds);
        Assert.Contains("EnchantmentOfWinterWhenHit4", wornIds);
        Assert.Contains("EnchantmentOfFrostOnKill4", wornIds);

        var origin = player.Walk.Position(Game.AreaTime(player));
        var target = new SpawnedMonster("Target", new(origin.X + 8, origin.Y, 0), 0, 0, 20000)
        {
            Hostile = true,
            Life = 20000,
            MaxLife = 20000,
            ObjectId = 0x8000201,
        };
        player.Area.Monsters[target.ObjectId] = target;

        double now = Game.AreaTime(player);
        // Spell non-crit: only EnchantmentOfFlamesOnHit4 fires (Force requires attack; Unyielding Flame requires crit).
        Assert.Equal(1, Game.TriggerGloveEnchantsOnHitLocked(player, target, attack: false, critical: false, now));

        // Attack critical hit immediately after: Force + Unyielding Flame both fire (Flames is on cooldown).
        Assert.Equal(2, Game.TriggerGloveEnchantsOnHitLocked(player, target, attack: true, critical: true, now + 0.05));
        Assert.True(target.Life < 20000);

        // When-hit non-crit: only Winter fires (LightWhenCrit requires incoming critical strike).
        Assert.Equal(1, Game.TriggerGloveEnchantsWhenHitLocked(player, now + 0.1, target.ObjectId, incomingCritical: false));

        // When-hit critical: LightWhenCrit fires (Winter is on cooldown).
        Assert.Equal(1, Game.TriggerGloveEnchantsWhenHitLocked(player, now + 0.15, target.ObjectId, incomingCritical: true));

        // Exercise S-416..S-427 item-granted elemental/nova/shocked-ground/FeastOfFlesh triggers on fresh slots.
        items.Remove(PlayerInventories.Gloves, items.Items(PlayerInventories.Gloves).Single().Id);
        items.Remove(PlayerInventories.Boots, items.Items(PlayerInventories.Boots).Single().Id);
        items.Remove(PlayerInventories.BodyArmour, items.Items(PlayerInventories.BodyArmour).Single().Id);
        items.Remove(PlayerInventories.Helmet, items.Items(PlayerInventories.Helmet).Single().Id);
        items.Remove(PlayerInventories.Offhand1, items.Items(PlayerInventories.Offhand1).Single().Id);

        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxe1",
            "GrantsLevel20BoneNovaTriggerUnique__1",
            "GrantsLevel20IcicleNovaTriggerUnique__1",
            "FireBurstOnHitEssence1"));
        items.Add(PlayerInventories.Amulet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Amulets/Amulet1",
            "LightningStrikesOnCritUnique__2",
            "TriggerIgnitionBlastOnIgnitedEnemyDeathUnique__1",
            "FireDamageToNearbyEnemiesOnKillUnique__1"));
        items.Add(PlayerInventories.Boots, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Boots/BootsStr1",
            "ShockedGroundWhenHitUnique__1",
            "VillageShockedGroundOnHit"));
        items.Add(PlayerInventories.Helmet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Helmets/HelmetDexInt8",
            "TriggerFeastOfFleshSkillUnique__1_"));

        var elemWorn = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        Assert.Contains(Game.FireBurstOnHitEffect, elemWorn);
        Assert.Contains(Game.TriggeredExplosionEffect, elemWorn);
        Assert.Contains(Game.IgnitionBlastEffect, elemWorn);
        Assert.Contains(Game.BoneNovaEffect, elemWorn);
        Assert.Contains(Game.IcicleBurstEffect, elemWorn);
        Assert.Contains(Game.LightningBoltEffect, elemWorn);
        Assert.Contains(Game.TriggeredShockedGroundEffect, elemWorn);
        Assert.Contains(Game.TriggeredShockedGroundOnHitEffect, elemWorn);
        Assert.Contains(Game.FeastOfFleshEffect, elemWorn);

        // Place a bystander along the 0-degree ray from target for BoneNova / IcicleBurst verification.
        var bystander = new SpawnedMonster("Bystander", new(origin.X + 22, origin.Y, 0), 0, 0, 20000)
        {
            Hostile = true,
            Life = 20000,
            MaxLife = 20000,
            ObjectId = 0x8000202,
        };
        player.Area.Monsters[bystander.ObjectId] = bystander;

        // Non-crit hit on healthy (not bleeding, not frozen) target: FireBurstOnHit + TriggeredShockedGroundOnHit fire (2).
        double t1 = now + 1.0;
        Assert.Equal(2, Game.TriggerItemElementalOnHitLocked(player, target, attack: true, critical: false, t1));
        Assert.Equal(1, Game.ActiveItemShockedGroundCount(player, t1 + 0.1));

        // Apply bleed + freeze, then critical attack hit: BoneNova + IcicleBurst + LightningBolt fire (3).
        target.Bleeds.Add(t1 + 0.05, 50, 5, aggravated: false);
        Assert.NotNull(target.Ailments.Freeze(2.0, t1 + 0.05, _ => 0, _ => 0));
        uint bystanderBefore = bystander.Life;
        Assert.Equal(3, Game.TriggerItemElementalOnHitLocked(player, target, attack: true, critical: true, t1 + 0.1));
        Assert.True(bystander.Life < bystanderBefore);

        // When-hit TriggeredShockedGround spawns a second shocked ground patch.
        Assert.Equal(1, Game.TriggerItemElementalWhenHitLocked(player, t1 + 0.2, target.ObjectId));
        Assert.Equal(2, Game.ActiveItemShockedGroundCount(player, t1 + 0.25));

        // Feast of Flesh consumes nearby corpse and recovers Life + Mana.
        var corpseVariety = Game.Monsters.All.First(v => v.LifeData.IsUsableAsCorpse(0));
        var corpse = new SpawnedMonster(corpseVariety.Id, new(origin.X + 5, origin.Y, 0), 0, 0, 500)
        {
            Variety = corpseVariety,
            Hostile = true,
            Dead = true,
            Life = 0,
            MaxLife = 500,
            ObjectId = 0x8000203,
        };
        player.Area.Monsters[corpse.ObjectId] = corpse;
        player.PlayerLife = 100;
        player.PlayerMana = 10;
        int eaten = await Game.ExecuteFeastOfFleshPulse(player);
        Assert.Equal(1, eaten);
        Assert.True(corpse.CorpseConsumed);
        Assert.True(player.PlayerLife > 100);
        Assert.True(player.PlayerMana > 10);

        // Wave 7 (S-457, S-455, S-456, S-406): trap ground classes, monster corpse-life Detonate Dead, Crucible triggers.
        Assert.Equal("CausticCloud", ActionClasses.Of("TrapGroundCausticCloud")?.Ground?.Type);
        Assert.Equal("Ice", ActionClasses.Of("TrapGroundIce")?.Ground?.Type);
        Assert.Equal("Smoke", ActionClasses.Of("TrapGroundSmoke")?.Ground?.Type);

        var skills = Game.SkillsFor(player);
        int ddEffect = skills.EffectRow("MonsterDetonateDeadAreaAlira");
        Assert.True(ddEffect >= 0);
        Assert.True(MonsterSkills.HasCorpseExplosionLifeDamage(skills, ddEffect, 68));
        var ddSmall = MonsterSkills.CorpseExplosionDamage(skills, ddEffect, 68, MonsterModEffects.None, 1000, DamagePacket.Empty);
        var ddLarge = MonsterSkills.CorpseExplosionDamage(skills, ddEffect, 68, MonsterModEffects.None, 5000, DamagePacket.Empty);
        Assert.False(ddSmall.IsZero);
        Assert.True(ddLarge[DamageType.Fire].Max > ddSmall[DamageType.Fire].Max * 4);

        foreach (var old in items.Items(PlayerInventories.Weapon1).ToArray())
            items.Remove(PlayerInventories.Weapon1, old.Id);
        foreach (var old in items.Items(PlayerInventories.Amulet).ToArray())
            items.Remove(PlayerInventories.Amulet, old.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxe1",
            "WeaponTreeSkillGlacialCascadeIceNova",
            "WeaponTreeSkillMirrorArrowBlinkArrow",
            "WeaponTreeSkillBodySwapDetonateDead"));
        items.Add(PlayerInventories.Amulet, 0, 0, MakeItemWithMods(
            "Metadata/Items/Amulets/Amulet1",
            "WeaponTreeSkillStormBurstDivineIre",
            "WeaponTreeSkillLaceratePerforate",
            "WeaponTreeSkillHeavyStrikeBoneshatter"));

        var crucibleWorn = Game.WornGrantedSkillsOf(player).Select(g => g.EffectId).ToHashSet();
        foreach (string cid in new[]
        {
            "IceNovaTriggered", "MirrorArrowTriggered", "BlinkArrowTriggered", "BodyswapTriggered",
            "GravitySphereTriggered", "BloodSandTriggered", "BoneCorpsesTriggered",
        })
        {
            Assert.Contains(cid, crucibleWorn);
            var cSkill = Game.GemSkillEffects(player).First(s => skills.EffectId(s.Effect) == cid);
            Assert.True(Game.TriggerPayloadAvailable(player, Game.SupportedSkill(player, cSkill.Id)));
        }

        // Wave 8 (S-012, S-059, S-751): Katabasis ground, Chain Hook of Angling, Frostblink max-range blocker slide.
        int katabasis = skills.EffectRow("FrostBladesAltX");
        Assert.True(Game.IsFrostBladesOfKatabasis(katabasis));
        var kataStats = new Dictionary<uint, int>
        {
            [Stat.BaseSkillEffectDuration] = 3000,
            [Stat.BaseColdDamageToDealPerMinute] = 6000,
        };
        Game.PlaceFrostBladesKatabasisGroundLocked(player, katabasis, kataStats, new Dictionary<uint, int>(), (origin.X + 8, origin.Y));

        player.Use(new(1, "blink-blocker", 200, 200, 100, 100, (x, y) => x >= 0 && y >= 0 && x < 200 && y < 200, []));
        const uint blinkBlockerId = 0x8000209u;
        player.Area.Monsters[blinkBlockerId] = new("blink-blocker", new(140, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            Variety = corpseVariety with { ObjectSize = 4 },
            ObjectId = blinkBlockerId,
        };
        Assert.True(InstantLocationSkill.TryResolveLanding(player, (100, 100), (190, 100), 0, false, out var blinkTo));
        long bdx = (long)blinkTo.X - 100, bdy = (long)blinkTo.Y - 100;
        Assert.True(bdx * bdx + bdy * bdy <= 42L * 42L);

        // Wave 9 (S-738, S-311): linear Journey Tattoo stacking and Hallowing Flame non-inflictor consumption.
        var journeyStats = Game.TattooCountingStats(
            new Dictionary<ushort, string> { [1] = "Journey Tattoo of the Body", [2] = "Journey Tattoo of the Body" },
            new HashSet<ushort> { 1, 2 });
        Assert.Equal(50, journeyStats[Stat.BaseMaximumLife]);

        var hallowMob = new SpawnedMonster("HallowTarget", new(108, 100, 0), 0, 0, 5000)
        {
            Hostile = true,
            Life = 5000,
            MaxLife = 5000,
            ObjectId = 0x8000210,
        };
        player.Area.Monsters[hallowMob.ObjectId] = hallowMob;
        double hNow = Game.AreaTime(player);
        Game.HallowOnMeleeHit(player, hallowMob, new Dictionary<uint, int>
        {
            [Stat.SupportHallowInflictHallowingFlameOnMeleeHit] = 1,
            [Stat.HallowingFlameDurationMs] = 6000,
        }, hNow);
        var selfRoll = DamagePacket.Of(DamageType.Physical, 100, 100);
        Assert.False(Game.TryConsumeHallowingFlameLocked(player, hallowMob, ref selfRoll, hNow + 0.1));
        Assert.True(hallowMob.HallowingFlameUntil > hNow);

        using var fAlly = new TriggeredSummonTests.Fixture();
        var ally = fAlly.Player;
        var allyRoll = DamagePacket.Of(DamageType.Physical, 100, 100);
        Assert.True(Game.TryConsumeHallowingFlameLocked(ally, hallowMob, ref allyRoll, hNow + 0.2));
        Assert.Equal(25, allyRoll[DamageType.Fire].Min, 6);
        Assert.True(hallowMob.HallowingFlameUntil <= hNow + 0.2);

        // Wave 10 (S-053): Rage Vortex requires >=10 Rage, sacrifices 20%, and spawns a vortex storm.
        int rvEffect = skills.EffectRow("RageVortex");
        Assert.True(Game.IsRageVortex(skills.EffectId(rvEffect)));
        var rvStats = new Dictionary<uint, int>
        {
            [Stat.Of("rage_slash_sacrifice_rage_%")] = 20,
            [Stat.Of("rage_slash_radius_+_per_amount_of_rage_sacrificed")] = 1,
            [Stat.Of("rage_slash_rage_sacrifice_per_radius_bonus")] = 2,
            [Stat.Of("rage_slash_damage_+%_final_per_amount_of_rage_sacrificed")] = 10,
            [Stat.Of("rage_slash_rage_sacrifice_per_damage_bonus")] = 1,
            [Stat.Of("rage_slash_maximum_vortices")] = 1,
            [Stat.Of("rage_slash_vortex_attack_speed_+%_final")] = 250,
            [Stat.BaseSkillEffectDuration] = 3000,
            [Stat.ActiveSkillBaseAreaOfEffectRadius] = 18,
        };
        var rvGem = new Game.SupportedGem(rvEffect, 20, 0, [], rvStats);
        var rvWeapon = Game.WeaponFor(player);
        double rvNow = Game.AreaTime(player);
        var rvInputs = RageStats.Inputs(player, Game.CharacterPlayerStats(player).GetValueOrDefault);
        player.Rage.Clear();
        Assert.False(Game.TryCreateRageVortexLocked(player, (0x4100, rvEffect, "Rage Vortex", 20, 0, 0),
            rvGem, AttackHand.Main, rvWeapon, null, (100, 100), (120, 100), 0.7, 1, rvNow, 1, 1, default,
            false, null, 0, new SkillCriticalRoll(0)));
        player.Rage.Gain(25, rvNow, rvInputs, false);
        Assert.True(Game.TryCreateRageVortexLocked(player, (0x4100, rvEffect, "Rage Vortex", 20, 0, 0),
            rvGem, AttackHand.Main, rvWeapon, null, (100, 100), (120, 100), 0.7, 2, rvNow, 1, 1, default,
            false, null, 0, new SkillCriticalRoll(0)));
        Assert.Equal(20, player.Rage.Read(rvNow, rvInputs).Current);
        Assert.Equal(1, Game.ActiveRageVortexCount(player));

        // Wave 11 (S-124): Animate Weapon and Animate Weapon of Ranged Arms discover Lingering Blades.
        var bladeState = new BladefallTrarthusState(0, 0, 0);
        bladeState.Blades.Add(new(0x8000220u, (105, 100), 0, rvNow + 30));
        player.LingeringBladeSources.Add(bladeState);
        var meleeAw = Game.SummonData.Find("AnimateWeapon");
        var rangedAw = Game.SummonData.Find("AnimateWeaponAltY");
        Assert.NotNull(meleeAw);
        Assert.NotNull(rangedAw);
        var meleeBlade = Game.LingeringBladeForAnimate(player, (105, 100), 15, ranged: false);
        var rangedBlade = Game.LingeringBladeForAnimate(player, (105, 100), 15, ranged: true);
        Assert.NotNull(meleeBlade);
        Assert.NotNull(rangedBlade);
        Assert.Equal("Dagger", Game.ItemsFor(player).ByHash(meleeBlade!.Equipment[PlayerInventories.Weapon1].TypeHash)?.Class);
        Assert.Equal("Bow", Game.ItemsFor(player).ByHash(rangedBlade!.Equipment[PlayerInventories.Weapon1].TypeHash)?.Class);
        player.LingeringBladeSources.Remove(bladeState);

        // Wave 12 (S-755): Chromatic Orb refuses items with fixed white sockets (local_all_sockets_are_white).
        var whiteSocketRing = MakeItemWithMods("Metadata/Items/Rings/Ring1", "AllSocketsAreWhiteUniqueRing25") with
        {
            Sockets = [new(SocketColour.White)],
        };
        uint chromaticHash = Game.ItemsFor(player).ById(CurrencyEffects.ChromaticOrb)!.Hash;
        Assert.Null(Game.CurrencyResult(player, whiteSocketRing, chromaticHash, new Random(1)));
    }
}
