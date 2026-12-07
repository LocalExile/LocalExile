using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatRound2KeystonesAscendancyTests
{
    [Fact]
    public void Round2_keystones_ascendancies_and_bloodlines_work_end_to_end()
    {
        Equipped_hollow_palm_stats_and_default_attack_timing_agree();
        Keystones_HollowPalm_DiscipleOfKitava_NaturesPatience_VeteransAwareness_work_end_to_end();
        NaturesPatiencePublishesAndClearsTheTravelSkillRestriction();
        Ascendancy_and_Bloodline_stats_spellslinger_guardian_warcry_phys_to_fire_auras_chaos_ailments_and_regen_work();
    }

    static void NaturesPatiencePublishesAndClearsTheTravelSkillRestriction()
    {
        using var registration = Game.InstallKeystoneMechanics();
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        double now = Game.AreaTime(player);
        player.Walk.Teleport(100, 100, now);

        var jewel = Game.Uniques.Create("Natural Affinity", new Random(1))!;
        Game.ItemsOf(player).Add(PlayerInventories.PassiveJewels, 20, 0, jewel);
        player.Character.Passives.Add(Game.PassivesFor(player).JewelNodeForSlot(20)!.Value);
        player.Character.ClusterPassives.Add(199);
        player.StatSourcesCache = null;
        Assert.Equal(1, Game.CharacterStatSources(player).Stats.GetValueOrDefault(Stat.KeystoneNaturesPresence));

        Game.StepKeystoneMechanicsLocked(player, now);
        Game.StepKeystoneMechanicsLocked(player, now + 1.1);

        const ushort row = 2033;
        var definition = BuffRows.Of(row);
        Assert.NotNull(definition);
        Assert.Equal("nature_grasping_vines_buff", definition.Id);
        Assert.Equal(Stat.YourTravelSkillsAreDisabled, definition.GrantedStats[3]);
        var buff = player.Area.Buffs.Get(player.Id, row, player.Id);
        Assert.NotNull(buff);
        uint[] values = [unchecked((uint)-16), 0u, 0u, 1u];
        Assert.Equal(InstanceEntities.AddBuff(player.Id, 1, row, player.Id, values: values,
            stacks: 2, u82: BuffRows.WireU82(definition, null)), buff.Add(player.Id, 1));

        player.Walk.Order(150, 100, now + 1.2);
        Game.StepKeystoneMechanicsLocked(player, now + 1.3);
        Assert.Null(player.Area.Buffs.Get(player.Id, row, player.Id));
    }

    static void Equipped_hollow_palm_stats_and_default_attack_timing_agree()
    {
        using var registration = Game.InstallKeystoneMechanics();
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var items = Game.ItemsOf(player);
        items.Remove(PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1).Single().Id);
        var jewel = Game.Uniques.Create("One With Nothing", new Random(1))!;
        Game.ItemsOf(player).Add(PlayerInventories.PassiveJewels, 20, 0, jewel);
        ushort clusterSocket = Game.PassivesFor(player).JewelNodeForSlot(20)!.Value;
        player.Character.Passives.Add(clusterSocket);
        player.Character.ClusterPassives.Add(199);
        player.Pools = Game.PoolsFor(player, player.Pools.Level);
        var character = Game.CharacterPlayerStats(player);
        Assert.Equal(1, character.GetValueOrDefault(Stat.UnarmedCountsAsDualWielding));
        int dexGroups = character.GetValueOrDefault(Stat.Dexterity) / 10;
        Assert.True(dexGroups > 0);
        Assert.Equal(dexGroups * 14, character.GetValueOrDefault(Stat.HollowPalmTechniqueMeleeSkillAttackMinimumAddedPhysicalDamage));
        var attack = Game.PlayerDefaultSkills(player, Game.FinalPlayerStatsCore(player).ToList(), character)
            .Single(skill => skill.Id == SkillCatalog.FirstSkillId);
        int publishedSpeed = attack.Stats!.Single(stat => stat.Key == Stat.MainHandAttackSpeedPlusPct).Value;
        double swingSeconds = Game.WeaponFor(player).AttackMs / 1000d / (1 + publishedSpeed / 100d);
        Assert.Equal(swingSeconds, Game.DefaultAttackSeconds(player, AttackHand.Main, character), 9);
    }

    static void Keystones_HollowPalm_DiscipleOfKitava_NaturesPatience_VeteransAwareness_work_end_to_end()
    {
        using var registration = Game.InstallKeystoneMechanics();
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Clock.Stop();
        player.Walk.Teleport(100, 100, 0);
        player.PlayerLife = 5000;
        player.PlayerMana = 5000;

        // 1. Hollow Palm Technique: weapon equipped -> not unencumbered; unequipped -> DualWield, 40% more AS, +14..20 phys per 10 Dex.
        var baseHollow = new Dictionary<uint, int>
        {
            [Stat.KeystoneHollowPalmTechnique] = 1,
            [Stat.Dexterity] = 100,
        };
        var armedStats = Game.WithKeystoneMechanicStats(player, baseHollow, 0);
        Assert.Equal(0, armedStats.GetValueOrDefault(Stat.UnarmedCountsAsDualWielding));
        Assert.Equal(0, armedStats.GetValueOrDefault(Stat.HollowPalmTechniqueMeleeSkillAttackSpeedPlusPctFinalFromKeystone));

        var weapon = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).Single();
        Game.ItemsOf(player).Remove(PlayerInventories.Weapon1, weapon.Id);
        Assert.True(Game.IsUnencumberedSlots(player));
        var unarmedStats = Game.WithKeystoneMechanicStats(player, baseHollow, 0);
        Assert.Equal(1, unarmedStats.GetValueOrDefault(Stat.UnarmedCountsAsDualWielding));
        Assert.Equal(40, unarmedStats.GetValueOrDefault(Stat.HollowPalmTechniqueMeleeSkillAttackSpeedPlusPctFinalFromKeystone));

        var profile = new WeaponProfile(Shield: false, DualWield: false, Staff: false, Bow: false, DualClaws: false, Unarmed: true, Melee: true)
            .WithHollowPalm(Game.IsUnencumberedSlots(player));
        Assert.True(profile.DualWield);

        var derivedMap = new PlainStatMap(unarmedStats);
        Game.WithKeystoneDerivedStats(player, derivedMap);
        Assert.Equal(140, derivedMap.GetValueOrDefault(Stat.HollowPalmTechniqueMeleeSkillAttackMinimumAddedPhysicalDamage));
        Assert.Equal(200, derivedMap.GetValueOrDefault(Stat.HollowPalmTechniqueMeleeSkillAttackMaximumAddedPhysicalDamage));
        var addedPhys = Game.HollowPalmAddedPhysical(derivedMap.GetValueOrDefault, melee: true, armed: false);
        Assert.Equal(140, addedPhys.Min);
        Assert.Equal(200, addedPhys.Max);
        Assert.Equal(default, Game.HollowPalmAddedPhysical(derivedMap.GetValueOrDefault, melee: false, armed: false));

        // Hollow Palm attack speed: 1.40x alone (1.54x = +54% with UnarmedCountsAsDualWielding 10% more in default
        // attack record), 1.498x (50% final -> +65% with dual-wield 10% more) with 7% Seven Teachings.
        var unarmedWeapon = new SkillCatalog.Unarmed(500, 2, 6, 11) { Melee = true };
        Assert.Equal(1.40, Game.UnarmedMeleeAttackSpeedMultiplier(unarmedStats.GetValueOrDefault), 6);
        Assert.Equal(40, Game.DefaultMainHandAttackSpeed(player.Pools, unarmedWeapon, unarmedStats, 0));
        var defaultAlone = Game.PlayerDefaultSkills(player, [], unarmedStats);
        Assert.Contains(defaultAlone.SelectMany(s => s.Stats ?? []), s => s == (Stat.MainHandAttackSpeedPlusPct, 54));
        var withSevenTeachings = new Dictionary<uint, int>(unarmedStats)
        {
            [Stat.UniqueBodyArmourUnarmedMeleeAttackSpeedPlusPctFinal] = 7,
        };
        Assert.Equal(1.498, Game.UnarmedMeleeAttackSpeedMultiplier(withSevenTeachings.GetValueOrDefault), 6);
        Assert.Equal(50, Game.DefaultMainHandAttackSpeed(player.Pools, unarmedWeapon, withSevenTeachings, 0));
        var defaultCombined = Game.PlayerDefaultSkills(player, [], withSevenTeachings);
        Assert.Contains(defaultCombined.SelectMany(s => s.Stats ?? []), s => s == (Stat.MainHandAttackSpeedPlusPct, 65));

        var gloves = ItemCatalog.Create(Program.Items.Find("Iron Gauntlets")!);
        Game.ItemsOf(player).Put(PlayerInventories.Gloves, new(2, 0, 0, gloves));
        Assert.False(Game.IsUnencumberedSlots(player));
        Assert.Equal(0, Game.WithKeystoneMechanicStats(player, baseHollow, 0).GetValueOrDefault(Stat.UnarmedCountsAsDualWielding));
        Game.ItemsOf(player).Remove(PlayerInventories.Gloves, 2);

        // 2. Disciple of Kitava: 10% more damage taken when no corpse consumed recently; consumes nearby corpse every 1s for 5% life & mana.
        var kitavaPassives = new Dictionary<uint, int> { [Stat.KeystoneDiscipleOfKitava] = 1 };
        var kitavaPenalty = Game.WithKeystoneMechanicStats(player, kitavaPassives, 0);
        Assert.Equal(10, kitavaPenalty.GetValueOrDefault(Game.DiscipleOfKitavaDamageTakenFinalStat));
        Assert.Equal(1100, IncomingResourceDefences.Taken(1000, kitavaPenalty.GetValueOrDefault));
        double carry = 0;
        Assert.Equal(1100, IncomingResourceDefences.TakenOverTime(1000, kitavaPenalty.GetValueOrDefault, ref carry));

        var corpseVariety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
        var corpse = new SpawnedMonster("corpse", new(120, 100, 1), 100, 8, 1000)
        {
            Hostile = true,
            Dead = true,
            Life = 0,
            Variety = corpseVariety,
            Level = 70,
        };
        player.Area.Monsters[901] = corpse;
        const ushort discipleOfKitavaNode = 12953;
        player.Character.Passives.Add(discipleOfKitavaNode);
        player.StatSourcesCache = null;
        Game.CharacterStatSources(player);
        player.Clock.Start();
        try
        {
            Game.StepKeystoneMechanicsLocked(player, 0.5);
            Assert.False(corpse.CorpseConsumed);
            Game.StepKeystoneMechanicsLocked(player, 1.5);
        }
        finally
        {
            player.Clock.Stop();
            player.Character.Passives.Remove(discipleOfKitavaNode);
            player.StatSourcesCache = null;
        }
        Assert.True(corpse.CorpseConsumed);
        Assert.Equal(5500u, player.PlayerLife);
        Assert.Equal(5500u, player.PlayerMana);

        var kitavaSafe = Game.WithKeystoneMechanicStats(player, kitavaPassives, 4.5);
        Assert.Equal(0, kitavaSafe.GetValueOrDefault(Game.DiscipleOfKitavaDamageTakenFinalStat));
        Assert.Equal(1000, IncomingResourceDefences.Taken(1000, kitavaSafe.GetValueOrDefault));
        var kitavaExpired = Game.WithKeystoneMechanicStats(player, kitavaPassives, 5.6);
        Assert.Equal(10, kitavaExpired.GetValueOrDefault(Game.DiscipleOfKitavaDamageTakenFinalStat));
        Assert.Equal(1100, IncomingResourceDefences.Taken(1000, kitavaExpired.GetValueOrDefault));

        // 3. Nature's Patience: 2 Grasping Vines per second while stationary (cap 10); +2% double damage & 1% less damage taken/stack; moving clears.
        var naturesStats = new Dictionary<uint, int> { [Stat.KeystoneNaturesPresence] = 1 };
        player.Walk.Teleport(100, 100, 10.0);
        Assert.Equal(0, Game.WithKeystoneMechanicStats(player, naturesStats, 10.0).GetValueOrDefault(Stat.GraspingVineCount));
        var vinesAt1 = Game.WithKeystoneMechanicStats(player, naturesStats, 11.0);
        Assert.Equal(2, vinesAt1.GetValueOrDefault(Stat.GraspingVineCount));
        Assert.Equal(4, vinesAt1.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct));
        Assert.Equal(-16, vinesAt1.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal));
        Assert.Equal(1, vinesAt1.GetValueOrDefault(Stat.YourTravelSkillsAreDisabled));
        Assert.Equal(980, IncomingResourceDefences.Taken(1000, vinesAt1.GetValueOrDefault));
        var vinesAt6 = Game.WithKeystoneMechanicStats(player, naturesStats, 16.0);
        Assert.Equal(10, vinesAt6.GetValueOrDefault(Stat.GraspingVineCount));
        Assert.Equal(20, vinesAt6.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct));
        Assert.Equal(-80, vinesAt6.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal));
        Assert.Equal(1, vinesAt6.GetValueOrDefault(Stat.YourTravelSkillsAreDisabled));
        Assert.Equal(900, IncomingResourceDefences.Taken(1000, vinesAt6.GetValueOrDefault));

        player.Walk.Order(150, 100, 16.0);
        var movingVines = Game.WithKeystoneMechanicStats(player, naturesStats, 16.1);
        Assert.Equal(0, movingVines.GetValueOrDefault(Stat.GraspingVineCount));
        Assert.Equal(0, movingVines.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct));
        Assert.Equal(0, movingVines.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal));
        Assert.Equal(0, movingVines.GetValueOrDefault(Stat.YourTravelSkillsAreDisabled));
        Assert.Equal(1000, IncomingResourceDefences.Taken(1000, movingVines.GetValueOrDefault));
        player.Walk.Teleport(100, 100, 17.0);
        // Monster-hit vines (Nightmare map) share the buff: 3 vines, -8% movement each, broken by moving.
        Game.AddHitGraspingVinesLocked(player, 3, 17.5);
        var hitVines = Game.WithKeystoneMechanicStats(player, new Dictionary<uint, int>(), 17.5);
        Assert.Equal((3, -24, 1), (hitVines.GetValueOrDefault(Stat.GraspingVineCount),
            hitVines.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal), hitVines.GetValueOrDefault(Stat.YourTravelSkillsAreDisabled)));
        player.Walk.Order(150, 100, 17.6);
        // Vines break gradually (one per 0.25 s of travel, estimated): still 3 right after moving starts, a hit while moving adds, ~0.75 s breaks 3.
        Assert.Equal(3, Game.WithKeystoneMechanicStats(player, new Dictionary<uint, int>(), 17.7).GetValueOrDefault(Stat.GraspingVineCount));
        Game.AddHitGraspingVinesLocked(player, 2, 17.7);
        Assert.Equal(5, Game.WithKeystoneMechanicStats(player, new Dictionary<uint, int>(), 17.7).GetValueOrDefault(Stat.GraspingVineCount));
        Assert.Equal(2, Game.WithKeystoneMechanicStats(player, new Dictionary<uint, int>(), 18.35).GetValueOrDefault(Stat.GraspingVineCount));
        player.Walk.Teleport(100, 100, 19.0);

        // 4. Veteran's Awareness: non-Vaal Guard active -> +10% all ele res, +10% max ele res, +20% phys DR; expired within 4s -> 20% more dmg taken.
        var veteransStats = new Dictionary<uint, int> { [Stat.KeystoneVeteransAwareness] = 1 };
        var guard = Game.TriggeredGuards.GetValue(player, _ => new(player.ProjectileEpoch, Game.CombatLifetime));
        guard.Effect = "QuickGuard";
        guard.Until = 25.0;
        var guardActive = Game.WithKeystoneMechanicStats(player,
            Game.WithTriggeredGuard(player, new(veteransStats)), 21.0);
        Assert.Equal(10, guardActive.GetValueOrDefault(Stat.BaseResistAllElementsPct));
        Assert.Equal(10, guardActive.GetValueOrDefault(Stat.AdditionalMaximumAllElementalResistancesPct));
        Assert.Equal(20, ChargeEffects.Reduction(guardActive.GetValueOrDefault).Physical);
        Assert.Equal(0, guardActive.GetValueOrDefault(Game.VeteransAwarenessDamageTakenFinalStat));

        var guardExpired = Game.WithKeystoneMechanicStats(player, veteransStats, 26.0);
        Assert.Equal(0, guardExpired.GetValueOrDefault(Stat.BaseResistAllElementsPct));
        Assert.Equal(20, guardExpired.GetValueOrDefault(Game.VeteransAwarenessDamageTakenFinalStat));
        Assert.Equal(1200, IncomingResourceDefences.Taken(1000, guardExpired.GetValueOrDefault));
        double guardDamageCarry = 0;
        Assert.Equal(120, IncomingResourceDefences.TakenOverTime(100, guardExpired.GetValueOrDefault, ref guardDamageCarry));
        Assert.Equal(120, Game.DamagePlayerHitTyped(player, 100, 0, 0, 26.0, guardExpired,
            DamagePacket.Of(DamageType.Physical, 100, 100)));

        var guardAfter4s = Game.WithKeystoneMechanicStats(player, veteransStats, 29.5);
        Assert.Equal(0, guardAfter4s.GetValueOrDefault(Game.VeteransAwarenessDamageTakenFinalStat));
        Assert.Equal(1000, IncomingResourceDefences.Taken(1000, guardAfter4s.GetValueOrDefault));

        // Vaal Molten Shell must not trigger Veteran's Awareness.
        guard.Effect = "VaalMoltenShell";
        guard.Until = 35.0;
        var vaalGuard = Game.WithKeystoneMechanicStats(player, veteransStats, 31.0);
        Assert.Equal(0, vaalGuard.GetValueOrDefault(Stat.BaseResistAllElementsPct));
        Assert.Equal(0, Game.WithKeystoneMechanicStats(player, veteransStats, 36.0).GetValueOrDefault(Game.VeteransAwarenessDamageTakenFinalStat));
    }

    static void Ascendancy_and_Bloodline_stats_spellslinger_guardian_warcry_phys_to_fire_auras_chaos_ailments_and_regen_work()
    {
        using var registration = Game.InstallKeystoneMechanics();
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Clock.Stop();
        player.Walk.Teleport(100, 100, 0);

        // 1. spellslinger_cooldown_duration_+%
        f.Equip(("Spellslinger", 20), ("Arc", 20), ("Fireball", 20));
        ushort arcId = Game.GemSkillEffects(player).First(g => Program.Skills.EffectId(g.Effect) == "Arc").Id;
        var arcGem = Game.SupportedSkill(player, arcId);
        var slingerStats = new Dictionary<uint, int> { [Stat.SpellslingerCooldownDurationPlusPct] = 50 };
        Assert.Equal(50, Game.SpellslingerCooldownSpeedBonus(arcGem, slingerStats));

        // 2. guardian_warcry_grant_attack_cast_and_movement_speed_to_you_and_nearby_allies_+%
        player.RecentEvents.RecordAmount(StatConditions.UsedWarcry, 10.0);
        var guardianRaw = new Dictionary<uint, int>
        {
            [Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct] = 15,
        };
        var warcryActive = Game.WithKeystoneMechanicStats(player, guardianRaw, 11.0);
        Assert.Equal(15, warcryActive.GetValueOrDefault(Stat.AttackSpeedPlusPct));
        Assert.Equal(15, warcryActive.GetValueOrDefault(Stat.BaseCastSpeedPlusPct));
        Assert.Equal(15, warcryActive.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        var warcryExpired = Game.WithKeystoneMechanicStats(player, guardianRaw, 14.5);
        Assert.Equal(0, warcryExpired.GetValueOrDefault(Stat.AttackSpeedPlusPct));

        const ushort prayerOfGloryNode = 50356;
        player.Character.Passives.Add(prayerOfGloryNode);
        try
        {
            player.StatSourcesCache = null;
            Game.CharacterStatSources(player);
            var nearAllyStats = new Dictionary<uint, int>();
            Game.AddAllyGuardianWarcrySpeed(player, (130, 100), 11.0, nearAllyStats);
            Assert.Equal(15, nearAllyStats.GetValueOrDefault(Stat.AttackSpeedPlusPct));
            Assert.Equal(15, nearAllyStats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct));
            Assert.Equal(15, nearAllyStats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
            var farAllyStats = new Dictionary<uint, int>();
            Game.AddAllyGuardianWarcrySpeed(player, (200, 100), 11.0, farAllyStats);
            Assert.Empty(farAllyStats);
        }
        finally
        {
            player.Character.Passives.Remove(prayerOfGloryNode);
            player.StatSourcesCache = null;
        }

        // Passive-free 2-player party: NeedsKeystoneTick must allocate 0 bytes and return false; registering a
        // Guardian warcry bearer in the same instance activates peer aura and unregistering returns to 0-byte idle.
        {
            var inst = new InstanceState();
            var partyLayout = new AreaLayout(1, "party-test", 500, 500, 100, 100, null, []);
            var partyA = new Player(partyLayout, 1u, 1u) { Id = 1001u, Instance = inst, PlayerLife = 1000, Connection = { PlayerSent = true },
                Character = { Name = $"WarcryAlly{Guid.NewGuid():N}" }, LeagueModule = player.LeagueModule };
            var partyB = new Player(partyLayout, 2u, 1u) { Id = 1002u, Instance = inst, PlayerLife = 1000, Connection = { PlayerSent = true },
                Character = { Name = $"WarcryBearer{Guid.NewGuid():N}" }, LeagueModule = player.LeagueModule };
            inst.AddPlayer(partyA);
            inst.AddPlayer(partyB);
            partyA.Walk.Teleport(100, 100, 11.0);
            partyB.Walk.Teleport(120, 100, 11.0);
            Game.CharacterStatSources(partyA);
            Game.CharacterStatSources(partyB);
            // Expired guard entries stay around for their cooldown. A guard alone has no keystone tick.
            var expiredGuard = Game.TriggeredGuards.GetValue(partyA, _ => new(partyA.ProjectileEpoch, Game.CombatLifetime));
            expiredGuard.Effect = "QuickGuard";
            expiredGuard.Until = 0;
            // Warm up both paths and confirm old PlayersExcept scan allocated per tick while NeedsKeystoneTick allocates 0 B.
            _ = inst.PlayersExcept(partyA.Id);
            long legacyScanBefore = GC.GetAllocatedBytesForCurrentThread();
            _ = inst.PlayersExcept(partyA.Id);
            long legacyScanBytes = GC.GetAllocatedBytesForCurrentThread() - legacyScanBefore;
            Assert.True(legacyScanBytes > 0);
            Assert.False(Game.NeedsKeystoneTick(partyA));
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            bool needsIdle = Game.NeedsKeystoneTick(partyA);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Assert.False(needsIdle);
            Assert.Equal(0, allocAfter - allocBefore);
            Console.WriteLine($"[party-tick-alloc] legacy PlayersExcept={legacyScanBytes} B/tick, NeedsKeystoneTick={allocAfter - allocBefore} B/tick");
            Assert.True(Game.CurrentGameWork);
            var tick = Assert.Single(GameEvents.AreaTick.For(partyA).Select(select => select(partyA)),
                run => run == Game.TickKeystoneMechanics)!;
            Assert.True(tick(partyA, 0.03).IsCompletedSuccessfully);
            long beforeIdleTicks = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) _ = tick(partyA, 0.03);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - beforeIdleTicks);

            // Deidbellow is a current equipment source for the warcry stat. An idle wearer costs peers no allocations.
            using var waive = TestRequirements.Waive(partyB);
            var inventory = Game.ItemsOf(partyB);
            var helm = inventory.Add(PlayerInventories.Helmet, 0, 0, Game.Uniques.Create("Deidbellow", new Random(17))!);
            var bearerSources = Game.CharacterStatSources(partyB).Stats;
            Assert.Equal(20, bearerSources.GetValueOrDefault(Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct));
            long beforeIdleGuardian = GC.GetAllocatedBytesForCurrentThread();
            bool idleGuardian = Game.NeedsKeystoneTick(partyA);
            long idleGuardianBytes = GC.GetAllocatedBytesForCurrentThread() - beforeIdleGuardian;
            Assert.False(idleGuardian);
            Assert.Equal(0, idleGuardianBytes);
            partyB.RecentEvents.RecordAmount(StatConditions.UsedWarcry, Game.AreaTime(partyB));
            Assert.True(Game.NeedsKeystoneTick(partyA));
            var peerBuffed = Game.CharacterStatSources(partyA).Stats;
            Assert.Equal(20, peerBuffed.GetValueOrDefault(Stat.AttackSpeedPlusPct));
            Assert.Equal(20, peerBuffed.GetValueOrDefault(Stat.BaseCastSpeedPlusPct));
            Assert.Equal(20, peerBuffed.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

            // Unregister bearer and confirm partyA returns to 0-byte passive-free idle.
            inventory.Remove(PlayerInventories.Helmet, helm.Id);
            Game.CharacterStatSources(partyB);
            Assert.False(Game.NeedsKeystoneTick(partyA));
            long allocBefore2 = GC.GetAllocatedBytesForCurrentThread();
            Assert.False(Game.NeedsKeystoneTick(partyA));
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocBefore2);
            PlayerInventories.Forget(partyA.Character.Name!);
            PlayerInventories.Forget(partyB.Character.Name!);
        }

        // 3. local_nearby_enemies_base_physical_damage_%_to_convert_to_fire (Born under Fire / Kaom's Binding)
        var convStats = new Dictionary<uint, int>();
        int LocalNearby(uint key) => key == Stat.LocalNearbyEnemiesBasePhysicalDamagePctToConvertToFire ? 50 : 0;
        Game.ApplyNearbyEnemyPhysicalToFire(convStats, (120, 100), (100, 100), LocalNearby, alreadyAppliedFromPassiveBuffs: 0);
        Assert.Equal(50, convStats.GetValueOrDefault(Stat.BasePhysicalDamagePctToConvertToFire));
        convStats.Clear();
        Game.ApplyNearbyEnemyPhysicalToFire(convStats, (120, 100), (100, 100), LocalNearby, alreadyAppliedFromPassiveBuffs: 25);
        Assert.Equal(25, convStats.GetValueOrDefault(Stat.BasePhysicalDamagePctToConvertToFire));
        convStats.Clear();
        Game.ApplyNearbyEnemyPhysicalToFire(convStats, (200, 100), (100, 100), LocalNearby, alreadyAppliedFromPassiveBuffs: 0);
        Assert.Empty(convStats);

        // 4. base_your_auras_are_disabled (verified already wired on origin/main via OwnAuraRestriction)
        Assert.Equal(1, OwnAuraRestriction.Value(new Dictionary<uint, int> { [Stat.BaseYourAurasAreDisabled] = 1 }));

        // 5. chaos_damage_can_ignite_chill_and_shock (Chill & Shock via MonsterAilments.AilmentsOnHitLocked)
        var target = new SpawnedMonster("chaos-victim", new(110, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            Life = 1000,
            Level = 1,
        };
        player.Area.Monsters[500] = target;
        var chaosPacket = DamagePacket.Of(DamageType.Chaos, 500, 500);
        var noChaosAilments = new Dictionary<uint, int>
        {
            [Stat.ChanceToShockPct] = 100,
        };
        Game.AilmentsOnHitLocked(player, target, chaosPacket, spell: true, critical: false, criticalMultiplier: 150,
            noChaosAilments, skill: null, now: 1.0, new Random(1));
        Assert.Equal(0, target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 1.0));
        Assert.Equal(0, target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, 1.0));

        var withChaosAilments = new Dictionary<uint, int>
        {
            [Stat.ChaosDamageCanIgniteChillAndShock] = 1,
            [Stat.ChanceToShockPct] = 100,
        };
        Game.AilmentsOnHitLocked(player, target, chaosPacket, spell: true, critical: false, criticalMultiplier: 150,
            withChaosAilments, skill: null, now: 2.0, new Random(1));
        Assert.True(target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 2.0) > 0);
        Assert.True(target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, 2.0) > 0);

        // 6. life_recovery_from_regeneration_is_not_applied (forbids life regen recovery while leaving panel regen intact)
        var regenStats = new Dictionary<uint, int>
        {
            [Stat.BaseLifeRegenerationRatePerMinute] = 600,
            [Stat.LifeRecoveryFromRegenerationIsNotApplied] = 1,
        };
        Assert.True(Game.IsLifeRegenRecoverySuppressed(regenStats.GetValueOrDefault));
        var recoveryPanel = PanelStats.Recovery(regenStats.GetValueOrDefault, maxLife: 1000, maxMana: 100);
        Assert.Contains((Stat.TotalLifeRecoveryPerMinuteFromRegeneration, 600), recoveryPanel);
    }
}
