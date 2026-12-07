using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatRound2BigUniquesTests
{
    sealed class SequenceRandom(params int[] values) : Random
    {
        int _index;

        public override int Next(int minValue, int maxValue)
        {
            if (maxValue <= minValue) return minValue;
            int raw = values[_index++ % values.Length];
            return Math.Clamp(raw, minValue, maxValue - 1);
        }

        public override double NextDouble() => 0.5;
    }

    sealed class FixedClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Big_uniques_adorned_fulcrum_tainted_pact_and_dissolution_work_end_to_end()
    {
        The_adorned_and_the_fulcrum_work_through_real_paths();
        Tainted_pact_and_dissolution_of_the_flesh_work_through_real_paths();
    }

    static void The_adorned_and_the_fulcrum_work_through_real_paths()
    {
        var catalog = Program.Items;
        var mods = catalog.Mods;

        // 1. The Adorned: corrupted magic jewels (standard + Abyss) scale explicit stats truncated toward zero.
        ushort adornedMod = mods.ById("CorruptedMagicJewelModEffectUnique__1")!.Hash;
        ushort maceMod = mods.ById("MaceDamageJewel")!.Hash;
        ushort abyssLifeMod = mods.ById("AbyssJewelAddedLife1")!.Hash;
        ushort implicitChaosMod = mods.ById("ChaosResistJewelCorrupted")!.Hash;

        var crimsonBase = ItemCatalog.Create(catalog.Find("Crimson Jewel")!);
        var abyssBase = ItemCatalog.Create(catalog.Find("Searching Eye Jewel")!);
        var clusterBase = ItemCatalog.Create(catalog.Find("Large Cluster Jewel")!);

        var adornedA = crimsonBase with
        {
            Rarity = ItemRarity.Unique,
            Corrupted = true,
            Mods = [new(ModSection.Explicit, adornedMod, [100])],
        };
        var adornedB = crimsonBase with
        {
            Rarity = ItemRarity.Unique,
            Corrupted = true,
            Mods = [new(ModSection.Explicit, adornedMod, [50])],
        };
        static InventoryItem Inv(uint id, Item item) => new(id, 0, 0, item);
        Assert.Equal(150, Game.AdornedPercent([Inv(1, adornedA), Inv(2, adornedB)], mods));

        var corruptedMagic = crimsonBase with
        {
            Rarity = ItemRarity.Magic,
            Corrupted = true,
            Mods =
            [
                new(ModSection.Implicit, implicitChaosMod, [3]),
                new(ModSection.Explicit, maceMod, [15]),
            ],
        };
        var corruptedAbyss = abyssBase with
        {
            Rarity = ItemRarity.Magic,
            Corrupted = true,
            Mods = [new(ModSection.Explicit, abyssLifeMod, [25])],
        };
        var uncorruptedMagic = corruptedMagic with { Corrupted = false };
        var corruptedRare = corruptedMagic with { Rarity = ItemRarity.Rare };
        var corruptedNormal = corruptedMagic with { Rarity = ItemRarity.Normal };
        var corruptedCluster = clusterBase with
        {
            Rarity = ItemRarity.Magic,
            Corrupted = true,
            Mods =
            [
                new(ModSection.Implicit, implicitChaosMod, [3]),
                new(ModSection.Explicit, maceMod, [15]),
            ],
        };

        var passiveJewels = new[] { adornedA, adornedB, corruptedMagic, corruptedAbyss, uncorruptedMagic, corruptedRare, corruptedNormal, corruptedCluster };
        var passiveInvJewels = passiveJewels.Select((j, idx) => Inv((uint)(idx + 1), j)).ToArray();
        int adornedPct = Game.AdornedPercent(passiveInvJewels, mods);
        var scaled = passiveJewels.Select(j => Game.AdornedJewel(j, adornedPct, catalog)).ToArray();

        // Standard/Abyss corrupted magic jewels scale both implicit (3 * 250 / 100 = 7) and explicit (15 * 250 / 100 = 37).
        Assert.Equal([7], scaled[2].Mods[0].Values);
        Assert.Equal([37], scaled[2].Mods[1].Values);
        var negativeMagic = corruptedMagic with { Mods = [new(ModSection.Explicit, maceMod, [-15])] };
        Assert.Equal([-37], Game.AdornedJewel(negativeMagic, 150, catalog).Mods[0].Values);
        // Cached copy preserves reference identity for StatSourcesKey across repeated stat builds.
        Assert.Same(scaled[2], Game.AdornedJewel(corruptedMagic, 150, catalog));
        Assert.Same(scaled[3], Game.AdornedJewel(corruptedAbyss, 150, catalog));
        Assert.Same(scaled[7], Game.AdornedJewel(corruptedCluster, 150, catalog));
        // Abyssal magic corrupted jewel scales: 25 * 250 / 100 = 62.
        Assert.Equal([62], scaled[3].Mods[0].Values);
        // Uncorrupted magic, rare, and normal jewels are untouched.
        Assert.Same(uncorruptedMagic, scaled[4]);
        Assert.Same(corruptedRare, scaled[5]);
        Assert.Same(corruptedNormal, scaled[6]);
        // Cluster corrupted magic jewel scales implicit only (3 -> 7), leaving explicit (15) untouched.
        Assert.Equal([7], scaled[7].Mods[0].Values);
        Assert.Equal([15], scaled[7].Mods[1].Values);

        var jewelGlobal = ItemModStats.Global([scaled[2], scaled[3]], mods, Program.Stats);
        Assert.Equal(37, jewelGlobal[Stat.MaceDamagePlusPct]);
        Assert.Equal(7, jewelGlobal[Stat.BaseChaosDamageResistancePct]);
        Assert.Equal(62, jewelGlobal[Stat.BaseMaximumLife]);

        // Verify Progression.CharacterStatSources uses consolidated Game.AdornedJewel and reuses cached scaled copy on 2nd build.
        using (var adornedFixture = new TriggeredSummonTests.Fixture())
        {
            var ap = adornedFixture.Player;
            var jewelSlots = Enumerable.Range(0, 60)
                .Select(slot => (Slot: slot, Node: Program.Passives.JewelNodeForSlot(slot)))
                .Where(x => x.Node.HasValue)
                .Take(3)
                .Select(x => (x.Slot, Node: x.Node!.Value))
                .ToArray();
            foreach (var slot in jewelSlots) ap.Character.Passives.Add(slot.Node);
            var pinv = Game.ItemsOf(ap);
            pinv.Put(PlayerInventories.PassiveJewels, new(101, (byte)jewelSlots[0].Slot, 0, adornedA));
            pinv.Put(PlayerInventories.PassiveJewels, new(102, (byte)jewelSlots[1].Slot, 0, corruptedMagic));
            pinv.Put(PlayerInventories.PassiveJewels, new(103, (byte)jewelSlots[2].Slot, 0, corruptedAbyss));
            var build1 = Game.CharacterStatSources(ap);
            Assert.Equal(30, build1.Stats[Stat.MaceDamagePlusPct]); // 15 * 200 / 100
            Assert.Equal(50, build1.Stats[Stat.BaseMaximumLife]);   // 25 * 200 / 100
            var cachedBefore = Game.AdornedJewel(corruptedMagic, 100, catalog);
            var build2 = Game.CharacterStatSources(ap);
            Assert.Equal(30, build2.Stats[Stat.MaceDamagePlusPct]);
            Assert.Same(cachedBefore, Game.AdornedJewel(corruptedMagic, 100, catalog));

            // Socketed corrupted magic cluster jewel: implicit (+3% chaos res) scales to +6% with 100% Adorned
            // through CharacterStatSources, while its explicit cluster passive stat stays unscaled.
            int largeClusterSlot = Enumerable.Range(0, 60)
                .First(slot => Program.Passives.JewelNodeForSlot(slot) is ushort n && !jewelSlots.Any(j => j.Slot == slot)
                    && Program.Passives.ClusterCellSize(slot) == 2);
            ushort largeClusterNode = Program.Passives.JewelNodeForSlot(largeClusterSlot)!.Value;
            ap.Character.Passives.Add(largeClusterNode);
            var baseCluster = ClusterJewels.Create(catalog.Find("Large Cluster Jewel")!, null, 8, 0,
                [mods.ById("AfflictionJewelSmallPassivesGrantChaosRes2")!])!;
            var socketedCluster = baseCluster with
            {
                Rarity = ItemRarity.Magic,
                Corrupted = true,
                Mods = [.. baseCluster.Mods, new(ModSection.Implicit, implicitChaosMod, [3])],
            };
            pinv.Remove(PlayerInventories.PassiveJewels, 102);
            pinv.Put(PlayerInventories.PassiveJewels, new(104, (byte)largeClusterSlot, 0, socketedCluster));
            var clusterLayout = ClusterJewelLayout.For(largeClusterSlot, socketedCluster)!;
            ushort firstSmallNode = (ushort)(clusterLayout.Base + clusterLayout.ByOffset.First(p => p.Value == ClusterJewelLayout.Kind.Small).Key);
            ap.Character.ClusterPassives.Add(firstSmallNode);
            ap.MarkStatsDirty(StatInput.Items);
            var clusterWithAdorned = Game.CharacterStatSources(ap);
            // +6% from scaled implicit (3 * 200 / 100) + 4% from unscaled 1 allocated small passive = 10%.
            Assert.Equal(10, clusterWithAdorned.Stats[Stat.BaseChaosDamageResistancePct]);
            // Without The Adorned: +3% from unscaled implicit + 4% from unscaled small passive = 7%.
            pinv.Remove(PlayerInventories.PassiveJewels, 101);
            ap.MarkStatsDirty(StatInput.Items);
            var clusterWithoutAdorned = Game.CharacterStatSources(ap);
            Assert.Equal(7, clusterWithoutAdorned.Stats[Stat.BaseChaosDamageResistancePct]);
        }

        // 2. The Fulcrum: elemental_ailments_reflected_to_self reflects Ignite, Chill, Freeze, Shock.
        var player = SpellTotemExecutionTests.PlayerOf("FulcrumPlayer");
        player.Pools = player.Pools with { Life = 1000, FireResistance = 0, FireMaxResistance = 75 };
        player.PlayerLife = 1000;
        var fulcrumStats = new Dictionary<uint, int>
        {
            [Stat.ElementalAilmentsReflectedToSelf] = 1,
        };

        var monsterEffects = new List<MonsterElementalAilments.Effect>
        {
            new(MonsterElementalAilments.Kind.Chill, 0, 2, 20),
            new(MonsterElementalAilments.Kind.Freeze, 0, 1, 100),
            new(MonsterElementalAilments.Kind.Shock, 0, 2, 30),
        };
        Assert.True(Game.FilterReflectedElementalAilments(monsterEffects, fulcrumStats, ownedHit: true));
        Assert.Equal(3, monsterEffects.Count);
        Game.ReflectAilmentsLocked(player, monsterEffects, now: 0, fulcrumStats, new SequenceRandom(99));
        Assert.Equal(20, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, 0.5));
        Assert.Equal(100, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, 0.5));
        Assert.Equal(30, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, 0.5));

        Game.ReflectIgniteToSelfLocked(player, dps: 100, seconds: 4, now: 0, fulcrumStats, new SequenceRandom(99));
        Assert.Equal(100, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, 0.5));
        // Reflected shock (30% increased damage taken) amplifies reflected ignite: 100 * 1.3 = 130 over 1s.
        Game.AdvancePlayerAilmentsLocked(player, 0, 1, fulcrumStats);
        Assert.Equal(870u, player.PlayerLife);

        // UnaffectedByIgnite keeps the ignite status while dealing 0 burn damage; ImmuneToShock blocks shock.
        player.ElementalAilments.Clear();
        player.PlayerLife = 1000;
        var protectedStats = new Dictionary<uint, int>
        {
            [Stat.ElementalAilmentsReflectedToSelf] = 1,
            [Stat.UnaffectedByIgnite] = 1,
            [Stat.ImmuneToShock] = 1,
        };
        Game.ReflectAilmentsLocked(player, monsterEffects, now: 2, protectedStats, new SequenceRandom(99));
        Game.ReflectIgniteToSelfLocked(player, dps: 100, seconds: 4, now: 2, protectedStats, new SequenceRandom(99));
        Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, 2.5));
        Assert.Equal(100, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, 2.5));
        Game.AdvancePlayerAilmentsLocked(player, 2, 3, protectedStats);
        Assert.Equal(1000u, player.PlayerLife);

        // Without ElementalAilmentsReflectedToSelf, ShocksReflectedToSelf keeps only Shock.
        var shockOnlyEffects = new List<MonsterElementalAilments.Effect>
        {
            new(MonsterElementalAilments.Kind.Chill, 0, 2, 20),
            new(MonsterElementalAilments.Kind.Shock, 0, 2, 25),
        };
        Assert.True(Game.FilterReflectedElementalAilments(shockOnlyEffects,
            new Dictionary<uint, int> { [Stat.ShocksReflectedToSelf] = 1 }, ownedHit: true));
        Assert.Single(shockOnlyEffects);
        Assert.Equal(MonsterElementalAilments.Kind.Shock, shockOnlyEffects[0].Kind);

        // 3. The Fulcrum: elemental_damage_additional_rolls_lucky_shocked makes Fire/Cold/Lightning lucky while shocked.
        var packet = DamagePacket.Of(DamageType.Physical, 10, 100)
            .Add(DamageType.Fire, new DamageRange(10, 100))
            .Add(DamageType.Cold, new DamageRange(10, 100))
            .Add(DamageType.Lightning, new DamageRange(10, 100))
            .Add(DamageType.Chaos, new DamageRange(10, 100));

        var unshockedRolls = HitRollModifiers.From(k => k == Stat.ElementalDamageAdditionalRollsLuckyShocked ? 1 : 0);
        var rolledUnshocked = unshockedRolls.RollOutgoingHit(packet, new SequenceRandom(15, 90));
        Assert.Equal(15, rolledUnshocked[DamageType.Physical].Min);
        Assert.Equal(90, rolledUnshocked[DamageType.Lightning].Min);
        Assert.Equal(15, rolledUnshocked[DamageType.Cold].Min);

        var shockedRolls = HitRollModifiers.From(k =>
            k is Stat.ElementalDamageAdditionalRollsLuckyShocked or Stat.IsShocked ? 1 : 0);
        // Order in DamageTypes.ConversionOrder: Physical(1 roll=15), Lightning(2 rolls: 90,15->90), Cold(15,90->90), Fire(15,90->90), Chaos(1 roll=15).
        var rolledShocked = shockedRolls.RollOutgoingHit(packet, new SequenceRandom(15, 90, 15, 15, 90, 15, 90, 15));
        Assert.Equal(15, rolledShocked[DamageType.Physical].Min);
        Assert.Equal(90, rolledShocked[DamageType.Lightning].Min);
        Assert.Equal(90, rolledShocked[DamageType.Cold].Min);
        Assert.Equal(90, rolledShocked[DamageType.Fire].Min);
        Assert.Equal(15, rolledShocked[DamageType.Chaos].Min);

        // Converted physical origin is preserved across Fulcrum lucky elemental roll: 50 fire with 30 converted physical + 25% Bloodlust = 57.5.
        var convertedFire = DamagePacket.Empty
            .Add(DamageType.Fire, new DamageRange(0, 60), physicalOrigin: true)
            .Add(DamageType.Fire, new DamageRange(0, 40), physicalOrigin: false);
        var luckyConverted = shockedRolls.RollOutgoingHit(convertedFire, new SequenceRandom(20, 50));
        Assert.Equal(50, luckyConverted[DamageType.Fire].Min, 6);
        var withBloodlust = luckyConverted.ScalePhysicalOrigin(1.25);
        Assert.Equal(57.5, withBloodlust[DamageType.Fire].Min, 6);

        // 3b. The Fulcrum lucky elemental rolls reach self-cast Storm Brand and Armageddon Brand through real brand activation.
        long MeasureFulcrumBrand(string gemName, string effectId, bool shocked, bool sapped = false)
        {
            var clock = new FixedClock();
            using var brandFixture = new TriggeredSummonTests.Fixture(clock);
            var prevCtx = Game.AreaUpdateContext.Value;
            Game.AreaUpdateContext.Value = new(brandFixture.Lifetime, clock);
            try
            {
                var bp = brandFixture.Player;
                bp.God = true;
                bp.Walk.Teleport(100, 100, 0);
                if (sapped) bp.RuleAilments.Add((int)Game.AlternateKind.Sap, 0, 1000, 20);
                uint fulcrumLuckStat = Stat.ElementalDamageAdditionalRollsLuckyShocked;
                var staffBase = ItemCatalog.Create(catalog.Find("Ezomyte Staff")!);
                var fulcrumStaffMod = mods.All.First(m => m.Stats.Any(s => s.Id == fulcrumLuckStat));
                var fulcrumStaff = staffBase with
                {
                    Rarity = ItemRarity.Unique,
                    Identified = true,
                    Mods = [new(ModSection.Explicit, fulcrumStaffMod.Hash, [1]),
                        new(ModSection.Explicit, mods.ById("CannotCrit")!.Hash, [1])],
                };
                foreach (var existing in Game.ItemsOf(bp).Items(PlayerInventories.Weapon1).ToArray())
                    Game.ItemsOf(bp).Remove(PlayerInventories.Weapon1, existing.Id);
                Game.ItemsOf(bp).Put(PlayerInventories.Weapon1, new(401, 0, 0, fulcrumStaff));
                var brandIds = brandFixture.Equip((gemName, 20));
                ushort skillId = brandIds.Single(id => Program.Skills.EffectId(Game.SupportedSkill(bp, id).Effect) == effectId);

                long total = 0;
                for (int i = 0; i < 20; i++)
                {
                    bp.Area.Monsters.Clear();
                    bp.ElementalAilments.Clear();
                    bp.Pools = bp.Pools with { Life = 1000 };
                    bp.PlayerLife = 1000;
                    double castAt = clock.At;
                    if (shocked)
                    {
                        var shockHit = DamagePacket.Of(DamageType.Lightning, 500, 500);
                        bp.ElementalAilments.Apply(shockHit, shockHit, critical: true, 1000, castAt, _ => 0, new SequenceRandom(99));
                        Assert.True(bp.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, castAt) > 0);
                    }
                    bp.MarkStatsDirty(StatInput.Items);
                    var target = new SpawnedMonster("brand target", new(105, 100, 0), 0, 0, 100_000) { ObjectId = 801, Hostile = true };
                    bp.Area.Monsters[801] = target;
                    Assert.True(Game.CastGemSkill(bp, skillId, (100, 100), (105, 100)).GetAwaiter().GetResult());
                    for (int step = 0; step < 10; step++)
                    {
                        clock.At += 0.25;
                        brandFixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                        Game.TickBrands(bp, clock.At).GetAwaiter().GetResult();
                    }
                    total += 100_000u - target.Life;
                }
                return total;
            }
            finally
            {
                Game.AreaUpdateContext.Value = prevCtx;
            }
        }

        long stormUnshocked = MeasureFulcrumBrand("Storm Brand", "StormBrand", shocked: false);
        long stormShocked = MeasureFulcrumBrand("Storm Brand", "StormBrand", shocked: true);
        Assert.True(stormUnshocked > 0 && stormShocked > stormUnshocked,
            $"Expected shocked Fulcrum Storm Brand ({stormShocked}) > unshocked ({stormUnshocked})");
        long stormSapped = MeasureFulcrumBrand("Storm Brand", "StormBrand", shocked: false, sapped: true);
        // All fixtures use the same area seed. A 20% Sap reduces the damage once, with whole-number rounding per hit.
        Assert.InRange(stormSapped / (double)stormUnshocked, 0.79, 0.81);

        long armaUnshocked = MeasureFulcrumBrand("Armageddon Brand", "ArmageddonBrand", shocked: false);
        long armaShocked = MeasureFulcrumBrand("Armageddon Brand", "ArmageddonBrand", shocked: true);
        Assert.True(armaUnshocked > 0 && armaShocked > armaUnshocked,
            $"Expected shocked Fulcrum Armageddon Brand ({armaShocked}) > unshocked ({armaUnshocked})");
    }

    static void Tainted_pact_and_dissolution_of_the_flesh_work_through_real_paths()
    {
        // 1. Tainted Pact: Chaos DoT heals Life while actively Life Leeching, clamped to MaxLife, without touching ES.
        var player = SpellTotemExecutionTests.PlayerOf("TaintedDissolutionPlayer");
        player.Pools = player.Pools with { Life = 1000, ChaosResistance = 0, ChaosMaxResistance = 75 };
        player.EnergyShield.SetMaximum(300, refill: true);
        player.PlayerLife = 500;

        var taintedStats = new Dictionary<uint, int>
        {
            [Stat.ChaosDamageOverTimeHealsWhileLeechingLife] = 1,
        };
        Game.ConfigureLeech(player, _ => 0, onLowLife: false);
        var leech = Game.LeechOf(player);
        leech.Hit(now: 0, amounts: (300, 0, 0), lifeFull: false, manaFull: true, shieldFull: true);
        Assert.True(leech.Active(0.1).Life);

        int lifeDmg = Game.DamagePlayerChaosOverTime(player, 120, 0.1, taintedStats);
        Assert.Equal(0, lifeDmg);
        Assert.Equal(300u, player.EnergyShield.Current);
        Assert.Equal(620u, player.PlayerLife);

        // Ground chaos degen check: ApplyGroundDegenOverTime suppresses chaos ground loss and exposes chaosGroundDamage for healing.
        Assert.True(PlayerDamageTaken.IsHealingChaosOverTime(player, 0.1, taintedStats));
        player.Degens.Set("test_chaos_ground", DamageType.Chaos, 120);
        double trapCarry = 0, physTrapCarry = 0;
        int groundLoss = Game.ApplyGroundDegenOverTime(player, 0.0, 0.1, 1.0, trapTakenFactor: 1.0,
            default, healsElemental: false, taintedStats.GetValueOrDefault, ref trapCarry, ref physTrapCarry,
            out _, out double chaosGroundDamage, taintedStats);
        Assert.Equal(0, groundLoss);
        Assert.Equal(120.0, chaosGroundDamage, 6);
        player.Degens.Set("test_chaos_ground", DamageType.Chaos, 0);

        // Once life leech stops, chaos DoT damages normally again (bypasses ES).
        leech.Clear(10.0);
        Assert.False(leech.Active(10.1).Life);
        int normalChaosDmg = Game.DamagePlayerChaosOverTime(player, 120, 10.1, taintedStats);
        Assert.Equal(120, normalChaosDmg);

        // 2. Dissolution of the Flesh: final more maximum Life multiplier.
        decimal combinedMore = DissolutionOfTheFlesh.CombineLifeMorePct(10m, 30); // 1.10 * 1.30 = 1.43 -> +43%
        var classInfo = Program.Skills.ClassFor(0);
        var poolsBase = CharacterStats.For(classInfo, 1, new CharacterStats.Bonus(Life: 100, LifeMorePct: 10m));
        var poolsDissolution = CharacterStats.For(classInfo, 1, new CharacterStats.Bonus(Life: 100, LifeMorePct: combinedMore));
        Assert.True(poolsDissolution.Life > poolsBase.Life);

        // 3. Dissolution of the Flesh: damage reserves Life instead of direct subtraction, clears after X ms, kills at maxLife.
        player.Pools = player.Pools with { Life = 1000 };
        player.PlayerLife = 700; // Missing 300 life (e.g. paid skill cost)
        player.EnergyShield.SetMaximum(200, refill: true);
        var dissolutionStats = new Dictionary<uint, int>
        {
            [Stat.ReserveLifeInsteadOfLossFromDamageForXMs] = 2000,
        };

        // Hit of 200 physical: 200 goes to Dissolution reservation (cap becomes 800), PlayerLife stays 700!
        int directLoss = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, 200, now: 20.0, dissolutionStats);
        Assert.Equal(0, directLoss);
        Assert.Equal(200, DissolutionOfTheFlesh.ReservedLife(player));
        Assert.Equal(200u, player.PlayerReservedLife);
        Assert.Equal(700u, player.PlayerLife);

        // Another 300 damage at t=21.0: total reserved = 500, unreserved = 500 -> PlayerLife clamps 700 -> 500.
        int clampedLoss = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, 300, now: 21.0, dissolutionStats);
        Assert.Equal(200, clampedLoss);
        player.PlayerLife -= (uint)clampedLoss;
        Assert.Equal(500, DissolutionOfTheFlesh.ReservedLife(player));
        Assert.Equal(500u, player.PlayerReservedLife);
        Assert.Equal(500u, player.PlayerLife);

        // Before 2000 ms (t=22.9): still reserved.
        Assert.False(DissolutionOfTheFlesh.Step(player, 22.9, dissolutionStats));
        Assert.Equal(500, DissolutionOfTheFlesh.ReservedLife(player));

        // After 2000 ms without life damage (t=23.0): reservation clears, current Life stays 500 (not refilled).
        Assert.True(DissolutionOfTheFlesh.Step(player, 23.0, dissolutionStats));
        Assert.Equal(0, DissolutionOfTheFlesh.ReservedLife(player));
        Assert.Equal(0u, player.PlayerReservedLife);
        Assert.Equal(500u, player.PlayerLife);

        // Lethal check: reserving >= maxLife (600 + 500 >= 1000) reduces PlayerLife to 0 cleanly and resets.
        int partLoss = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, 600, now: 25.0, dissolutionStats);
        player.PlayerLife -= (uint)partLoss;
        Assert.Equal(400u, player.PlayerLife);
        int lethalLoss = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, 500, now: 25.5, dissolutionStats);
        Assert.Equal(400, lethalLoss);
        player.PlayerLife -= (uint)lethalLoss;
        Assert.Equal(0u, player.PlayerLife);
        DissolutionOfTheFlesh.Reset(player);
        Assert.Equal(0, DissolutionOfTheFlesh.ReservedLife(player));
        Assert.Equal(0u, player.PlayerReservedLife);

        var eternalYouthStats = new Dictionary<uint, int>
        {
            [Stat.ReserveLifeInsteadOfLossFromDamageForXMs] = 2000,
            [Stat.KeystoneEternalYouth] = 1,
        };
        // 4. Dissolution routes Siphoning Charges & Vaal Temptation through normal recovery tick (1000 max, 100 current, 150 dmg -> 150 reserved, alive at 100).
        using (var recoveryFixture = new TriggeredSummonTests.Fixture())
        {
            var rp = recoveryFixture.Player;
            double manaCarry = 0;
            rp.Pools = rp.Pools with { Life = 1000 };
            rp.EnergyShield.SetMaximum(0, refill: false);
            rp.PlayerLife = 100;
            rp.Siphoning.Rules = Game.CombatLifetime;
            rp.Siphoning.Epoch = rp.ProjectileEpoch;
            rp.Siphoning.Pending = 150;
            Game.CompleteResourceRecoveryLocked(rp, 30.0, 31.0, dissolutionStats, 0, 0, 100, ref manaCarry);
            Assert.Equal(150, DissolutionOfTheFlesh.ReservedLife(rp));
            Assert.Equal(100u, rp.PlayerLife);
            DissolutionOfTheFlesh.Reset(rp);

            rp.PlayerLife = 100;
            Game.StartVaalTemptation(rp, 1, 32.0, 2.0, 9000); // 150 physical DoT/s
            Game.CompleteResourceRecoveryLocked(rp, 32.0, 33.0, dissolutionStats, 0, 0, 100, ref manaCarry);
            Assert.Equal(150, DissolutionOfTheFlesh.ReservedLife(rp));
            Assert.Equal(100u, rp.PlayerLife);
            DissolutionOfTheFlesh.Reset(rp);

            // 6. Dissolution + Eternal Youth: at 500/1000 life, a hit reserving 100 leaving current life at 500 does not interrupt recharge.
            rp.Pools = rp.Pools with { Life = 1000 };
            rp.EnergyShield.SetMaximum(0, refill: false);
            rp.PlayerLife = 500;
            // Prime Eternal Youth recharge so it is actively recharging at t=50.0.
            Assert.True(Game.AdvanceKeystoneRecovery(rp, 47.0, 50.0, needsLife: true, eternalYouthStats.GetValueOrDefault) > 0);
            int eyLoss = Game.DamagePlayerHitTyped(rp, 100, 0, 0, 50.0, eternalYouthStats, DamagePacket.Of(DamageType.Physical, 100, 100));
            Assert.Equal(0, eyLoss);
            Assert.Equal(100, DissolutionOfTheFlesh.ReservedLife(rp));
            Assert.Equal(500u, rp.PlayerLife);
            Assert.True(Game.AdvanceKeystoneRecovery(rp, 50.0, 50.5, needsLife: true, eternalYouthStats.GetValueOrDefault) > 0);
            DissolutionOfTheFlesh.Reset(rp);

            // 7. Dissolution + Dark Effigy redirect: 100/1000 Life, 150 redirected damage -> survive at 100 Life with 150 reserved.
            var effigyClock = new FixedClock { At = 0.0 };
            using (var effigyFixture = new TriggeredSummonTests.Fixture(effigyClock))
            {
                var ep = effigyFixture.Player;
                var dissolutionJewelMod = Program.Items.Mods.All.First(m => m.Stats.Any(s => s.Id == Stat.ReserveLifeInsteadOfLossFromDamageForXMs));
                var dissolutionJewel = ItemCatalog.Create(Program.Items.Find("Crimson Jewel")!) with
                {
                    Rarity = ItemRarity.Unique,
                    Identified = true,
                    Mods = [new(ModSection.Explicit, dissolutionJewelMod.Hash, [2000])],
                };
                var effigySocket = Enumerable.Range(0, 60)
                    .Select(slot => (Slot: slot, Node: Program.Passives.JewelNodeForSlot(slot)))
                    .First(x => x.Node.HasValue);
                ep.Character.Passives.Add(effigySocket.Node!.Value);
                Game.ItemsOf(ep).Put(PlayerInventories.PassiveJewels, new(701, (byte)effigySocket.Slot, 0, dissolutionJewel));
                ep.Character.DescendancyRow = 2;
                ep.Character.DescendancyNodes = [45727]; // Soul Splitting (Dark Effigy)
                ep.MarkStatsDirty(StatInput.Passives);
                var prevEffigyCtx = Game.AreaUpdateContext.Value;
                Game.AreaUpdateContext.Value = new(effigyFixture.Lifetime, effigyClock);
                try
                {
                    var effigySkill = Game.GemSkillEffects(ep).Single(g => Game.SkillsFor(ep).EffectId(g.Effect) == "SummonDarkEffigy");
                    Assert.True(Game.TryBeginSkillCooldownUse(ep, effigySkill.Id, effigySkill.Effect, Game.CooldownForSkill(ep, effigySkill.Id),
                        instant: false, () => { }, out var effigyTicket));
                    Assert.True(Game.CastGemSkill(ep, effigySkill.Id, (100, 100), (120, 100), cooldownUse: effigyTicket).GetAwaiter().GetResult());
                    ep.Pools = ep.Pools with { Life = 1000 };
                    ep.EnergyShield.SetMaximum(0, refill: false);
                    ep.PlayerLife = 100;
                    var beamEnemy = new SpawnedMonster("Piety", new(232, 100, 0), 0, 0, 1000) { ObjectId = 905, Hostile = true };
                    ep.Area.Monsters[905] = beamEnemy;
                    // Beam hits Dark Effigy for 75/tick x 2 ticks (150 redirected to owner at 100% redirect).
                    var effigyBeam = new MonsterAttack(0, 1, 120, DamagePacket.Of(DamageType.Physical, 75, 75)) { Secondary = true };
                    Game.RunPietyBeam(ep, 905, beamEnemy, effigyBeam, beamEnemy.ActionGeneration, 1, effigyClock.At, 0.3, (232, 100), (120, 100)).GetAwaiter().GetResult();
                    Assert.Equal(100u, ep.PlayerLife);
                    Assert.Equal(150, DissolutionOfTheFlesh.ReservedLife(ep));
                }
                finally
                {
                    Game.AreaUpdateContext.Value = prevEffigyCtx;
                }
                DissolutionOfTheFlesh.Reset(ep);
            }

            // 8. Dissolution + Vaal Immortal Call: 1/1000 Life, Vaal IC active, 900 physical hit -> 900 reserved, stays at 1 Life.
            rp.God = true;
            recoveryFixture.Equip(("Vaal Immortal Call", 1));
            var vicGem = Game.GemSkillEffects(rp).Single(g => Game.SkillsFor(rp).EffectId(g.Effect) == "VaalImmortalCall");
            Game.RefreshVaalSouls(rp);
            for (int i = 0; i < 100; i++) rp.VaalSouls.Gain();
            var vicPlan = Game.CooldownFor(rp, vicGem.Effect, vicGem.Level, vicGem.Quality);
            Assert.True(Game.TryBeginSkillCooldownUse(rp, vicGem.Id, vicGem.Effect, vicPlan, false, () => rp.ActionCount++, out var vicTicket));
            Assert.True(Game.CastGemSkill(rp, vicGem.Id, (100, 100), (120, 100), cooldownUse: vicTicket).GetAwaiter().GetResult());
            double vicAt = Game.AreaTime(rp);
            Assert.True(Game.VaalImmortalCallActive(rp, vicAt));
            rp.God = false;
            rp.Pools = rp.Pools with { Life = 1000 };
            rp.EnergyShield.SetMaximum(0, refill: false);
            rp.PlayerLife = 1;
            int vicLoss = Game.DamagePlayerHitTyped(rp, 900, 0, 0, vicAt, dissolutionStats, DamagePacket.Of(DamageType.Physical, 900, 900));
            Assert.Equal(0, vicLoss);
            Assert.Equal(1u, rp.PlayerLife);
            Assert.Equal(900, DissolutionOfTheFlesh.ReservedLife(rp));
            DissolutionOfTheFlesh.Reset(rp);
        }

        // 9. The recovery step owns the lethal reservation until it commits death. Use a fresh
        // actor so the preceding Vaal cast's queued output cannot reconcile this actor's pools.
        using (var groundFixture = new TriggeredSummonTests.Fixture(waiveRequirements: false))
        {
            var rp = groundFixture.Player;
            rp.Pools = rp.Pools with { Life = 1000 };
            rp.EnergyShield.SetMaximum(0, refill: false);
            rp.PlayerLife = 500;
            Assert.True(Game.AdvanceKeystoneRecovery(rp, 77.0, 80.0, needsLife: true, eternalYouthStats.GetValueOrDefault) > 0);
            rp.Degens.Set("test_ey_ground", DamageType.Physical, 100);
            double eyTrapCarry = 0, eyPhysCarry = 0;
            int eyRawTrap = Game.ApplyGroundDegenOverTime(rp, 80.0, 81.0, 1.0, 1.0, default, false,
                eternalYouthStats.GetValueOrDefault, ref eyTrapCarry, ref eyPhysCarry, out _, out _, eternalYouthStats);
            Assert.Equal(100, eyRawTrap);
            uint eyLifeCap = 1000;
            var (eyDissActive, _, eyGroundLoss) = Game.ResolveRecoveryOverTimeLoss(
                rp, 0, eyRawTrap, 81.0, eternalYouthStats, eternalYouthStats.GetValueOrDefault, ref eyLifeCap);
            Assert.True(eyDissActive);
            Assert.Equal(0, eyGroundLoss);
            Assert.Equal(900u, eyLifeCap);
            Assert.Equal(100, DissolutionOfTheFlesh.ReservedLife(rp));
            Assert.Equal(500u, rp.PlayerLife);
            Assert.True(Game.AdvanceKeystoneRecovery(rp, 81.0, 81.5, needsLife: true, eternalYouthStats.GetValueOrDefault) > 0);
            rp.Degens.Set("test_ey_ground", DamageType.Physical, 0);
            DissolutionOfTheFlesh.Reset(rp);

            // A lethal ground reservation must survive through recovery until the trap death is committed.
            var (_, _, lethalGroundLoss) = Game.ResolveRecoveryOverTimeLoss(
                rp, 0, 1000, 82.0, eternalYouthStats, eternalYouthStats.GetValueOrDefault, ref eyLifeCap);
            Assert.Equal(500, lethalGroundLoss);
            Assert.Equal(0u, eyLifeCap);
            Assert.Equal(500u, rp.PlayerLife);
            Assert.Equal(1000u, rp.PlayerReservedLife);
        }

        // 5. Dissolution turns off cancellable life-reserving aura so a 600 hit at 1000 max / 500 aura leaves 400 life & 600 reserved.
        player.Pools = player.Pools with { Life = 1000 };
        player.PlayerLife = 500;
        player.Auras[10] = new(10, 1, "Grace", "Grace", 1, 143, 0, ManaPercent: 5000, Level: 20, ReservesLife: true);
        Assert.Equal(500, Game.LifeReservationFor(player, player.Auras.Values).Reserved);
        int auraHitLoss = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, 600, now: 40.0, dissolutionStats);
        player.PlayerLife -= (uint)auraHitLoss;
        Assert.False(player.Auras.ContainsKey(10));
        Assert.Equal(600, DissolutionOfTheFlesh.ReservedLife(player));
        Assert.Equal(400u, player.PlayerLife);
        DissolutionOfTheFlesh.Reset(player);
    }
}
