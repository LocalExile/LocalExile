using System.Reflection;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class AscendancyParityTests
{
    const ushort AssassinMistwalkerNode = 28782;
    const ushort AssassinToxicDeliveryNode = 19598;
    const ushort InquisitorInstrumentsOfZealNode = 13851;
    const ushort DeadeyeFocalPointNode = 5443;
    const ushort DeadeyeFarShotNode = 45313;
    const ushort DeadeyeEndlessMunitionsNode = 26067;
    const ushort DeadeyeOccupyingForceNode = 2872;
    const ushort ChieftainNgamahuNode = 50692;
    const ushort OccultistVileBastionNode = 37492;
    const ushort OccultistUnhallowedRiteNode = 5502;
    const ushort ElementalistLiegeOfThePrimordialNode = 56461;
    const ushort GladiatorMoreThanSkillNode = 2598;
    const ushort GuardianMarshalOfDivinityNode = 3458;
    const ushort SaboteurPyromaniacNode = 16940;
    const ushort SaboteurDemolitionsSpecialistNode = 39834;
    const ushort SaboteurBombSpecialistNode = 47778;

    static void SetAscendancy(Player player, int classRow, string ascendancyName, params ushort[] nodes)
    {
        player.Character.ClassRow = classRow;
        player.Character.MainAscendancy = new(new(AscendancyFamily.Normal, ascendancyName, AscendancyCatalog.Revision), nodes);
        player.MarkStatsDirty(StatInput.Passives);
    }

    static SpawnedMonster SpawnEnemy(Player player, uint id, (int X, int Y) at, int maxLife = 10_000)
    {
        var monster = new SpawnedMonster("parity target", new(at.X, at.Y, 0), 60, 4, (uint)maxLife)
        {
            ObjectId = id,
            Hostile = true,
            Life = (uint)maxLife,
            Rarity = MonsterRarity.Rare,
            Attack = new(0x2909, 1.0, 10, DamagePacket.Of(DamageType.Physical, new(100, 100))),
        };
        player.Area.Monsters[id] = monster;
        player.Area.Grid.Set(new(id), at);
        return monster;
    }

    static Task TickPlaced(Player player, double now) =>
        (Task)typeof(Game).GetMethod("PlacedSkillsTick", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [player, now])!;

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 10;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task All_newly_completed_ordinary_ascendancy_notables_execute_in_combat()
    {
        using var ascendancyEventRules = Game.InstallAscendancyEventRules();
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        using var ascendancyBuffsHook = Game.InstallAscendancyBuffs();
        var player = fixture.Player;
        var previousAreaContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            player.Walk.Teleport(100, 100, 0);
            player.Area.Grid.Set(new(player.Id), (100, 100));
            player.Area.Zones.Update(moved: true);

            // 1. Assassin: Mistwalker (Elusive critical extra-damage immunity) + Toxic Delivery (recent poison duration scaling).
            SetAscendancy(player, 5, "Assassin", AssassinMistwalkerNode, AssassinToxicDeliveryNode);
            var assassinBeforeElusive = Game.CharacterStatSources(player).Stats;
            Assert.Equal(0, assassinBeforeElusive.GetValueOrDefault(Stat.SelfTakeNoExtraDamageFromCriticalStrikes));
            Game.GainElusiveOnCrit(player);
            Assert.True(Game.ElusiveFactor(player) > 0);
            var assassinStats = Game.CharacterStatSources(player).Stats;
            Assert.Equal(1, assassinStats[Stat.SelfTakeNoExtraDamageFromCriticalStrikes]);

            var poisonInput = new Dictionary<uint, int>(assassinStats) { [Stat.BaseChanceToPoisonOnHitPct] = 100 };
            var basePoison = Game.DefaultAttackPoison(player, poisonInput);
            Assert.True(basePoison.Seconds > 0);
            var poisonTarget = SpawnEnemy(player, 801, (105, 100));
            var poisonRng = new Random(1);
            for (int i = 0; i < 4; i++)
                Assert.True(Game.TryPoisonOnHitLocked(player, poisonTarget, DamagePacket.Of(DamageType.Chaos, 100, 100),
                    spell: false, critical: false, poisonInput, null, basePoison, clock.At, poisonRng, default, out _, out _));
            player.Area.Monsters.Remove(801);
            player.Area.Grid.Remove(new(801));
            Assert.Equal(5, Game.CharacterStatSources(player).Stats[Stat.PoisonDurationPlusPctPerPoisonAppliedRecently]);
            double scaledPoisonSec = Game.DefaultAttackPoison(player, poisonInput).Seconds;
            Assert.Equal(basePoison.Seconds * 1.2, scaledPoisonSec, 6);

            // 2. Inquisitor: Instruments of Zeal (attacks -> Fanatic Charges -> 4s Fanaticism buff on hand-cast spells).
            clock.At = 30;
            SetAscendancy(player, 6, "Inquisitor", InquisitorInstrumentsOfZealNode);
            ushort fireballSkill = Assert.Single(fixture.Equip(("Fireball", 20)));
            var fireballGem = Game.GemSkillEffects(player).Single(g => g.Id == fireballSkill);
            var baseFireballStats = Game.MergeSkillStats(Game.CharacterStatSources(player).Stats, Game.SupportedStats(player, fireballSkill));
            int baseFireballMana = ManaRecoveryRules.Cost(
                (int)Game.ManaCost(Program.Stats, Game.SkillsFor(player), fireballGem.Effect, fireballGem.Level, 0),
                k => baseFireballStats.GetValueOrDefault(k), channelled: false);
            for (int i = 0; i < 4; i++)
            {
                clock.At += 1.1;
                Game.RecordFanaticismAttack(player, clock.At);
                Game.StepAscendancyBuffsLocked(player, clock.At);
            }
            Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FanaticismBuffRow));
            double fanaticismStart = clock.At;
            var fanaticPlayerStats = Game.CharacterStatSources(player).Stats;
            Assert.Equal(Game.FanaticismBonusValue, fanaticPlayerStats[Stat.FanaticismHandCastSpeedPlusPctFinal]);
            Assert.Equal(Game.FanaticismBonusValue, fanaticPlayerStats[Stat.FanaticismHandCastAreaOfEffectPlusPct]);
            Assert.Equal(-Game.FanaticismBonusValue, fanaticPlayerStats[Stat.FanaticismHandCastManaCostPlusPct]);
            var fanaticFireballStats = Game.MergeSkillStats(fanaticPlayerStats, Game.SupportedStats(player, fireballSkill));
            int fanaticFireballMana = ManaRecoveryRules.Cost(
                (int)Game.ManaCost(Program.Stats, Game.SkillsFor(player), fireballGem.Effect, fireballGem.Level, 0),
                k => fanaticFireballStats.GetValueOrDefault(k), channelled: false);
            Assert.True(fanaticFireballMana < baseFireballMana);
            // 75% less Cost multiplies after increases: 100 base with 100% increased costs 200, under Fanaticism 50.
            var costStats = new Dictionary<uint, int> { [Stat.ManaCostPlusPct] = 100, [Stat.CastingSpell] = 1 };
            Assert.Equal(200, ManaRecoveryRules.Cost(100, k => costStats.GetValueOrDefault(k), channelled: false));
            costStats[Stat.FanaticismHandCastManaCostPlusPct] = -Game.FanaticismBonusValue;
            Assert.Equal(50, ManaRecoveryRules.Cost(100, k => costStats.GetValueOrDefault(k), channelled: false));
            // A native life cost (Exsanguinate's 16) takes the same 75% less.
            var lifeCostStats = new Dictionary<uint, int> { [Stat.CastingSpell] = 1 };
            Assert.Equal(16, ManaRecoveryRules.LifeCost(16, k => lifeCostStats.GetValueOrDefault(k)));
            lifeCostStats[Stat.FanaticismHandCastManaCostPlusPct] = -Game.FanaticismBonusValue;
            Assert.Equal(4, ManaRecoveryRules.LifeCost(16, k => lifeCostStats.GetValueOrDefault(k)));
            // Charges keep coming during Fanaticism; reaching the maximum again restarts its five seconds.
            for (int i = 0; i < 4; i++)
            {
                clock.At += 1.1;
                Game.RecordFanaticismAttack(player, clock.At);
                Game.StepAscendancyBuffsLocked(player, clock.At);
                Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FanaticismBuffRow));
            }
            clock.At = fanaticismStart + Game.FanaticismDurationSeconds + 0.5;
            Game.StepAscendancyBuffsLocked(player, clock.At);
            Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FanaticismBuffRow));
            clock.At += Game.FanaticismDurationSeconds + 0.1;
            Game.StepAscendancyBuffsLocked(player, clock.At);
            Assert.False(player.Area.Buffs.HasRow(player.Id, Game.FanaticismBuffRow));

            // 3. Deadeye: Focal Point, Far Shot, Endless Munitions, Occupying Force.
            clock.At = 50;
            SetAscendancy(player, 3, "Deadeye",
                DeadeyeFocalPointNode, DeadeyeFarShotNode, DeadeyeEndlessMunitionsNode, DeadeyeOccupyingForceNode);
            var deadeyeStats = Game.CharacterStatSources(player).Stats;
            Assert.Equal(2, deadeyeStats[Stat.NumberOfAdditionalProjectiles]);
            Assert.Equal(1, deadeyeStats[Stat.MirageArchersDoNotAttach]);
            Assert.True(deadeyeStats[Stat.AdditionalMaxMirageArchers] >= 2);
            Assert.True(deadeyeStats[Stat.DeadeyeProjectileDamagePlusPctFinalMaxAsDistanceTravelledIncreases] >= 30);

            var markedEnemy = SpawnEnemy(player, 810, (120, 100));
            var nearMarkedAttacker = SpawnEnemy(player, 811, (130, 100));
            var farAttacker = SpawnEnemy(player, 812, (260, 100));
            player.Area.Zones.Update(moved: true);
            ushort markSkill = Assert.Single(fixture.Equip(("Sniper's Mark", 20)));
            var markGem = Game.SupportedSkill(player, markSkill);
            Assert.True(Game.ApplyCurseLocked(player, markedEnemy, markSkill, clock.At, aura: false, markGem, deadeyeStats));
            Assert.Equal(0.75, Game.FocalPointNearMarkedFactor(player, nearMarkedAttacker, clock.At, k => deadeyeStats.GetValueOrDefault(k)), 6);
            Assert.Equal(1.0, Game.FocalPointNearMarkedFactor(player, farAttacker, clock.At, k => deadeyeStats.GetValueOrDefault(k)), 6);

            // Endless Munitions: two additional projectiles (its only 3.29 stat).
            var arrowProfile = GatewayProjectileModifiers.Resolve(
                new ProjectileProfile("arrow"), k => deadeyeStats.GetValueOrDefault(k), attack: true, arrows: true);
            Assert.Equal(3, arrowProfile.Count);
            player.Area.Monsters.Clear();
            player.Area.Grid.Remove(new(810));
            player.Area.Grid.Remove(new(811));
            player.Area.Grid.Remove(new(812));

            // 5. Chieftain: Ngamahu, Flame's Advance converts non-unique Large-radius jewel damage stats to Fire + BaseStrength.
            clock.At = 90;
            var tree = Game.PassivesFor(player);
            var items = Game.ItemsOf(player);
            byte socketSlot = 0;
            ushort socketNode = 0;
            uint[] transformableDamageStats =
            [
                Stat.PhysicalDamagePlusPct, Stat.ColdDamagePlusPct, Stat.LightningDamagePlusPct, Stat.ChaosDamagePlusPct,
            ];
            ushort radiusTarget = 0;
            uint nonFireStat = 0;
            int nonFireValue = 0;
            for (byte slot = 0; slot < 21 && radiusTarget == 0; slot++)
            {
                if (tree.JewelNodeForSlot(slot) is not ushort candSocket) continue;
                foreach (ushort nid in tree.NodesInRadius(candSocket, RadiusJewelCatalogue.LargeRadius))
                {
                    if (nid == candSocket || tree.Find(nid) is not { } n) continue;
                    if (n.IsKeystone || n.IsMastery || n.IsAscendancy || n.IsJewelSocket) continue;
                    var match = n.Stats.FirstOrDefault(s => transformableDamageStats.Contains(s.Key) && s.Value > 0);
                    if (match.Key != 0)
                    {
                        socketSlot = slot;
                        socketNode = candSocket;
                        radiusTarget = n.GraphId;
                        nonFireStat = match.Key;
                        nonFireValue = match.Value;
                        break;
                    }
                }
            }
            Assert.NotEqual((ushort)0, radiusTarget);
            player.Character.Passives.Add(socketNode);
            player.Character.Passives.Add(radiusTarget);
            var crimsonDef = Program.Items.Find("Crimson Jewel")!;
            var magicJewel = new Item(crimsonDef.Hash, crimsonDef.Components, crimsonDef.VisualIdentity) { Rarity = ItemRarity.Magic };
            items.Put(PlayerInventories.PassiveJewels, new(1001, socketSlot, 0, magicJewel));
            SetAscendancy(player, 0, "Chieftain");
            var preNgamahu = Game.CharacterStatSources(player);
            int fireBefore = preNgamahu.Stats.GetValueOrDefault(Stat.FireDamagePlusPct);
            long baseStrBefore = preNgamahu.Attributes.Strength;
            Assert.True(preNgamahu.Stats.GetValueOrDefault(nonFireStat) >= nonFireValue);

            SetAscendancy(player, 0, "Chieftain", ChieftainNgamahuNode);
            var withNgamahu = Game.CharacterStatSources(player);
            Assert.Equal(fireBefore + nonFireValue, withNgamahu.Stats.GetValueOrDefault(Stat.FireDamagePlusPct));
            Assert.Equal(baseStrBefore + 4, withNgamahu.Attributes.Strength);
            Assert.Equal(preNgamahu.Stats.GetValueOrDefault(nonFireStat) - nonFireValue, withNgamahu.Stats.GetValueOrDefault(nonFireStat));

            var uniqueJewel = magicJewel with { Rarity = ItemRarity.Unique };
            items.Remove(PlayerInventories.PassiveJewels, 1001);
            items.Put(PlayerInventories.PassiveJewels, new(1001, socketSlot, 0, uniqueJewel));
            player.MarkStatsDirty(StatInput.Passives);
            var withUniqueJewel = Game.CharacterStatSources(player);
            Assert.Equal(fireBefore, withUniqueJewel.Stats.GetValueOrDefault(Stat.FireDamagePlusPct));
            Assert.Equal(baseStrBefore, withUniqueJewel.Attributes.Strength);
            items.Remove(PlayerInventories.PassiveJewels, 1001);
            player.Character.Passives.Remove(socketNode);
            player.Character.Passives.Remove(radiusTarget);

            // Divine Judgement (13164) in socket 18's Large radius: its 50% increased elemental damage becomes fire.
            ushort socket18 = tree.JewelNodeForSlot(18)!.Value;
            Assert.Contains((ushort)13164, tree.NodesInRadius(socket18, RadiusJewelCatalogue.LargeRadius));
            player.Character.Passives.Add(socket18);
            player.Character.Passives.Add(13164);
            items.Put(PlayerInventories.PassiveJewels, new(1002, 18, 0, magicJewel));
            SetAscendancy(player, 0, "Chieftain");
            var beforeJudgement = Game.CharacterStatSources(player).Stats;
            SetAscendancy(player, 0, "Chieftain", ChieftainNgamahuNode);
            var withJudgement = Game.CharacterStatSources(player).Stats;
            Assert.True(withJudgement.GetValueOrDefault(Stat.ElementalDamagePlusPct)
                <= beforeJudgement.GetValueOrDefault(Stat.ElementalDamagePlusPct) - 50);
            Assert.True(withJudgement.GetValueOrDefault(Stat.FireDamagePlusPct)
                >= beforeJudgement.GetValueOrDefault(Stat.FireDamagePlusPct) + 50);
            items.Remove(PlayerInventories.PassiveJewels, 1002);
            player.Character.Passives.Remove(socket18);
            player.Character.Passives.Remove(13164);

            // A magic Large Cluster Jewel in ordinary socket 20 is a non-unique jewel too: main-tree passive 28887 in its
            // Large radius gains Strength.
            ushort socket20 = tree.JewelNodeForSlot(20)!.Value;
            Assert.Contains((ushort)28887, tree.NodesInRadius(socket20, RadiusJewelCatalogue.LargeRadius));
            player.Character.Passives.Add(socket20);
            player.Character.Passives.Add(28887);
            var largeClusterType = Program.Items.Find("Large Cluster Jewel")!;
            var largeClusterTheme = ClusterJewels.FindTheme(largeClusterType.Cluster!, "affliction_dagger_and_claw_damage")!;
            var largeCluster = ClusterJewels.Create(largeClusterType, largeClusterTheme, 8, 2,
                [Program.Items.Mods.ById("AfflictionNotableFanofBlades_")!])! with { Rarity = ItemRarity.Magic };
            SetAscendancy(player, 0, "Chieftain", ChieftainNgamahuNode);
            long strengthBeforeCluster = Game.CharacterStatSources(player).Attributes.Strength;
            items.Put(PlayerInventories.PassiveJewels, new(1003, 20, 0, largeCluster));
            Assert.Equal(strengthBeforeCluster + 4, Game.CharacterStatSources(player).Attributes.Strength);
            items.Change(PlayerInventories.PassiveJewels, 1003, _ => Game.Uniques.Create("Voices", new Random(1))!);
            Assert.Equal(strengthBeforeCluster, Game.CharacterStatSources(player).Attributes.Strength);
            items.Change(PlayerInventories.PassiveJewels, 1003, _ => largeCluster);
            Assert.Equal(strengthBeforeCluster + 4, Game.CharacterStatSources(player).Attributes.Strength);
            items.Remove(PlayerInventories.PassiveJewels, 1003);
            Assert.Equal(strengthBeforeCluster, Game.CharacterStatSources(player).Attributes.Strength);
            player.Character.Passives.Remove(socket20);
            player.Character.Passives.Remove(28887);

            // 6. Occultist: Vile Bastion (stun immune with ES > 0) + Unhallowed Rite (Spirit Infusion channelling stacks).
            clock.At = 110;
            SetAscendancy(player, 1, "Occultist", OccultistVileBastionNode, OccultistUnhallowedRiteNode);
            var occultistStats = Game.CharacterStatSources(player).Stats;
            Assert.Equal(0, PlayerHitRecovery.Chance(500, 1000, k => occultistStats.GetValueOrDefault(k),
                new PlayerHitRecovery.HitContext(Melee: true, PhysicalShare: 1.0, HasCurrentEnergyShield: true)));
            Assert.True(PlayerHitRecovery.Chance(500, 1000, k => occultistStats.GetValueOrDefault(k),
                new PlayerHitRecovery.HitContext(Melee: true, PhysicalShare: 1.0, HasCurrentEnergyShield: false)) > 0);

            ushort incinerateSkill = Assert.Single(fixture.Equip(("Incinerate", 20)));
            var incinerateGem = Game.GemSkillEffects(player).Single(g => g.Id == incinerateSkill);
            var baseChannelStats = Game.MergeSkillStats(Game.CharacterStatSources(player).Stats, Game.SupportedStats(player, incinerateSkill));
            int baseChannelMana = ManaRecoveryRules.Cost(
                (int)Game.ManaCost(Program.Stats, Game.SkillsFor(player), incinerateGem.Effect, incinerateGem.Level, 0),
                k => baseChannelStats.GetValueOrDefault(k), channelled: true);
            var baseChannelHit = Game.SupportedHitFor(player, incinerateSkill, suppress: false);

            player.ActionCount = 1;
            player.Connection.LockstepClient = false;
            Game.BeginPaidChannel(player, incinerateSkill, incinerateGem.Effect, player.ActionCount, 1);
            for (int i = 0; i < 4; i++)
            {
                clock.At += 0.55;
                Game.StepAscendancyBuffsLocked(player, clock.At);
            }
            Assert.True(player.Area.Buffs.HasRow(player.Id, Game.SpiritInfusionBuffRow));
            var infusionPlayerStats = Game.CharacterStatSources(player).Stats;
            var infusionStats = Game.MergeSkillStats(infusionPlayerStats, Game.SupportedStats(player, incinerateSkill));
            int esDelay = infusionPlayerStats[Stat.EnergyShieldDelayMinusPct];
            Assert.Equal(3 * Game.SpiritInfusionEsDelayPerStack, esDelay);
            int infusedChannelMana = ManaRecoveryRules.Cost(
                (int)Game.ManaCost(Program.Stats, Game.SkillsFor(player), incinerateGem.Effect, incinerateGem.Level, 0),
                k => infusionStats.GetValueOrDefault(k), channelled: true);
            Assert.True(infusedChannelMana > baseChannelMana);
            var infusedChannelHit = Game.SupportedHitFor(player, incinerateSkill, suppress: false);
            Assert.Equal(baseChannelHit[DamageType.Fire].Min * 1.15, infusedChannelHit[DamageType.Fire].Min, 3);

            // Cancel active channel generation and advance past decay delay.
            player.PaidChannel = null;
            clock.At += Game.SpiritInfusionDecayDelaySeconds + Game.SpiritInfusionDecayIntervalSeconds + 0.1;
            Game.StepAscendancyBuffsLocked(player, clock.At);
            Assert.Equal(2 * Game.SpiritInfusionEsDelayPerStack,
                Game.CharacterStatSources(player).Stats[Stat.EnergyShieldDelayMinusPct]);

            // 7. Elementalist: Liege of the Primordial (an enemy-killed Golem is resummoned after 4 s; without it, it stays dead).
            {
                var elemClock = new TestClock { At = 130 };
                using var elemFixture = new TriggeredSummonTests.Fixture(elemClock);
                var elemPlayer = elemFixture.Player;
                var outerAreaContext = Game.AreaUpdateContext.Value;
                Game.AreaUpdateContext.Value = new(elemFixture.Lifetime, elemClock);
                try
                {
                    SetAscendancy(elemPlayer, 1, "Elementalist", ElementalistLiegeOfThePrimordialNode);
                    _ = Game.CharacterStatSources(elemPlayer);
                    ushort golemSkill = Assert.Single(elemFixture.Equip(("Summon Flame Golem", 20)));
                    Assert.True(Game.SupportedSkill(elemPlayer, golemSkill).RequirementsMet);
                    uint golemId = await Game.SummonGolem(elemPlayer, golemSkill, Game.GolemData.Find("SummonFlameGolem")!, (105, 100));
                    Assert.NotEqual(0u, golemId);
                    var golem = elemPlayer.Golems.All[golemId];
                    var golemKiller = SpawnEnemy(elemPlayer, 820, (105, 100));
                    var lethalHit = new MonsterAttack(0x4000, 1, 10, DamagePacket.Of(DamageType.Chaos, 5_000_000, 5_000_000)) { Spell = true };
                    Assert.True(Game.GolemTakeHitLocked(elemPlayer, golem, golemKiller.ObjectId, golemKiller, lethalHit, elemClock.At));
                    Assert.True(golem.Monster.Dead);
                    Assert.Equal(elemClock.At + 4.0, golem.ReviveAt, 6);
                    elemPlayer.Golems.Restored = true;
                    elemClock.At += 4.0;
                    await Game.GolemsTick(elemPlayer, elemClock.At);
                    var resummoned = Assert.Single(elemPlayer.Golems.All.Values);
                    Assert.False(resummoned.Monster.Dead);
                    Assert.NotSame(golem, resummoned);

                    // As in the game, without the node a golem killed by an enemy stays dead and leaves the roster.
                    SetAscendancy(elemPlayer, 1, "Elementalist");
                    _ = Game.CharacterStatSources(elemPlayer);
                    Assert.True(Game.GolemTakeHitLocked(elemPlayer, resummoned, golemKiller.ObjectId, golemKiller, lethalHit, elemClock.At));
                    Assert.True(resummoned.Monster.Dead);
                    Assert.False(double.IsFinite(resummoned.ReviveAt));
                    elemClock.At += 10.0;
                    await Game.GolemsTick(elemPlayer, elemClock.At);
                    Assert.Empty(elemPlayer.Golems.All);
                }
                finally
                {
                    Game.AreaUpdateContext.Value = outerAreaContext;
                }
            }

            // 7b. The owner's own detonation (Death Wish) is not a kill for Liege, yet a raised Dark Marionette still
            // reforms after its native delay.
            {
                var marionetteClock = new TestClock { At = 140 };
                using var marionetteFixture = new TriggeredSummonTests.Fixture(marionetteClock);
                var owner = marionetteFixture.Player;
                var outerAreaContext = Game.AreaUpdateContext.Value;
                Game.AreaUpdateContext.Value = new(marionetteFixture.Lifetime, marionetteClock);
                try
                {
                    ushort spectreSource = Assert.Single(marionetteFixture.Equip(("Raise Spectre", 20)));
                    var marionette = Game.Monsters.Find("Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Mannequin/MannequinMid")!;
                    owner.Area.Monsters[960] = new("corpse", new(100, 100, 0), 100, 3, 1000)
                        { Hostile = true, Dead = true, Life = 0, Variety = marionette };
                    uint spectreId = await Game.SummonFighter(owner, spectreSource, Game.SummonData.Find("RaiseSpectre")!, (100, 100), 960);
                    Assert.NotEqual(0u, spectreId);
                    var spectre = owner.Summons.Fighters[spectreId];
                    int reformMs = spectre.Monster.Mods.Effects[Stat.ReviveSpectreIfKilledByEnemiesMs];
                    Assert.True(reformMs > 0);
                    Game.GolemDieLocked(owner, spectre, marionetteClock.At, ownerConsumed: true);   // Death Wish's detonation
                    Assert.Equal(marionetteClock.At + reformMs / 1000d, spectre.ReviveAt, 6);
                    marionetteClock.At += reformMs / 1000d + 0.1;
                    await Game.SummonsTick(owner, marionetteClock.At);
                    Assert.Contains(owner.Summons.Fighters.Values, f => !f.Monster.Dead && f.Monster.Life > 0);
                }
                finally
                {
                    Game.AreaUpdateContext.Value = outerAreaContext;
                }
            }

            // 8. Gladiator: More Than Skill (lucky block after recent block).
            clock.At = 150;
            SetAscendancy(player, 4, "Gladiator", GladiatorMoreThanSkillNode);
            var gladBefore = Game.CharacterStatSources(player).Stats;
            Assert.Equal(0, gladBefore.GetValueOrDefault(Stat.BaseBlockLuck));
            player.RecentEvents.Record(StatConditions.Blocked, clock.At);
            player.MarkStatsDirty(StatInput.RecentEvents);
            var gladAfter = Game.CharacterStatSources(player).Stats;
            Assert.True(gladAfter[Stat.BaseBlockLuck] > 0);

            // 9. Guardian: Marshal of Divinity (inflict max 2 Hallowing Flame, ally/minion consumes 1 for +25% phys->fire, +10%/stack phys->lightning up to 80%).
            clock.At = 170;
            SetAscendancy(player, 6, "Guardian", GuardianMarshalOfDivinityNode);
            var guardianStats = Game.CharacterStatSources(player).Stats;
            var hallowTarget = SpawnEnemy(player, 830, (108, 100), maxLife: 50_000);
            for (int i = 0; i < 3; i++)
                Game.HallowOnMeleeHit(player, hallowTarget, guardianStats, clock.At);
            // The Guardian's own hits never consume its flames (ReminderText 424): both stacks stay.
            var selfRoll = DamagePacket.Of(DamageType.Physical, 100, 100);
            Assert.False(Game.TryConsumeHallowingFlameLocked(player, hallowTarget, ref selfRoll, clock.At));
            Assert.False(Game.TryConsumeHallowingFlameLocked(player, hallowTarget, ref selfRoll, clock.At));
            Assert.True(hallowTarget.HallowingFlameUntil > clock.At);
            long consumedBefore = player.RecentEvents.Amount(Game.HallowingFlameConsumedEvent, clock.At);
            // A skeleton archer's avoided arrow leaves both flames available for the next successful attacks.
            ushort skeletonSource = Assert.Single(fixture.Equip(("Summon Skeletons of Archers", 20)));
            uint skeletonId = await Game.SummonFighter(player, skeletonSource, Game.SummonData.Find("SummonSkeletonsAltX")!, (100, 100));
            var skeleton = player.Summons.Fighters[skeletonId];
            var arrow = skeleton.Abilities.First(a => a.Projectile is not null && !a.Attack.Spell);
            hallowTarget.SetTemporaryStats("avoid", new Dictionary<uint, int> { [Stat.BaseAvoidProjectilesPctChance] = 100 });
            player.ProjectileRuntimeState = fixture.Session;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Game.GolemAbilityContactLocked(player, skeleton, new(arrow, 830, hallowTarget, (108, 100), clock.At, 1), clock.At);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At) + 1);
            Assert.NotEmpty(fixture.Session.Runtime.Projectiles);
            clock.At += .5;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.Equal(hallowTarget.MaxLife, hallowTarget.Life);
            Assert.Equal(consumedBefore, player.RecentEvents.Amount(Game.HallowingFlameConsumedEvent, clock.At));
            hallowTarget.RemoveTemporaryStats("avoid");
            // Another player's attack consumes one stack for 25% of its physical as extra fire.
            using (var allyFixture = new TriggeredSummonTests.Fixture())
            {
                var allyRoll = DamagePacket.Of(DamageType.Physical, 100, 100);
                Assert.True(Game.TryConsumeHallowingFlameLocked(allyFixture.Player, hallowTarget, ref allyRoll, clock.At));
                Assert.Equal(25, allyRoll[DamageType.Fire].Min, 6);
            }
            // The Guardian's minion consumes the other; the Guardian counts that consumption once.
            var minionRoll = DamagePacket.Of(DamageType.Physical, 100, 100);
            Assert.True(Game.TryConsumeHallowingFlameLocked(player, hallowTarget, ref minionRoll, clock.At, isMinion: true));
            Assert.Equal(consumedBefore + 1, player.RecentEvents.Amount(Game.HallowingFlameConsumedEvent, clock.At));
            var spentRoll = DamagePacket.Of(DamageType.Physical, 100, 100);
            Assert.False(Game.TryConsumeHallowingFlameLocked(player, hallowTarget, ref spentRoll, clock.At, isMinion: true));
            Assert.Equal(consumedBefore + 1, player.RecentEvents.Amount(Game.HallowingFlameConsumedEvent, clock.At));
            for (int i = 0; i < 8; i++)
                player.RecentEvents.RecordAmount(Game.HallowingFlameConsumedEvent, clock.At);
            player.MarkStatsDirty(StatInput.RecentEvents);
            Assert.Equal(80, Game.CharacterStatSources(player).Stats[Stat.PhysicalDamagePctToAddAsLightning]);

            // 10. Saboteur: Pyromaniac, Demolitions Specialist (mine hinders nearby hostile), Bomb Specialist (1.5x area hit).
            clock.At = 190;
            SetAscendancy(player, 5, "Saboteur",
                SaboteurPyromaniacNode, SaboteurDemolitionsSpecialistNode, SaboteurBombSpecialistNode);
            for (int i = 0; i < 12; i++)
                player.RecentEvents.RecordAmount(StatConditions.TriggeredTrap, clock.At);
            player.MarkStatsDirty(StatInput.RecentEvents);
            var sabStats = Game.CharacterStatSources(player).Stats;
            Assert.True(sabStats[Stat.LifeRegenerationRatePerMinutePct] >= 600);
            var sabAreaMod = HitRollModifiers.From(k => sabStats.GetValueOrDefault(k)).ForSkill(_ => 0, spell: true, area: true);
            var sabNonAreaMod = HitRollModifiers.From(k => sabStats.GetValueOrDefault(k)).ForSkill(_ => 0, spell: true, area: false);
            bool saw100 = false, saw150 = false;
            var bombRng = new Random(1);
            for (int i = 0; i < 64; i++)
            {
                double rolledArea = sabAreaMod.RollOutgoingHit(DamagePacket.Of(DamageType.Fire, 100, 100), bombRng)[DamageType.Fire].Min;
                if (Math.Abs(rolledArea - 100.0) < 1e-6) saw100 = true;
                else if (Math.Abs(rolledArea - 150.0) < 1e-6) saw150 = true;
                Assert.Equal(100.0, sabNonAreaMod.RollOutgoingHit(DamagePacket.Of(DamageType.Fire, 100, 100), new Random(i))[DamageType.Fire].Min, 6);
            }
            Assert.True(saw100 && saw150);

            ushort mineSkill = Assert.Single(fixture.Equip(("Pyroclast Mine", 20)));
            var from = player.Walk.Position(clock.At);
            var nearMineEnemy = SpawnEnemy(player, 840, (from.X + 12, from.Y));
            Assert.True(await Game.CastGemSkill(player, mineSkill, from, (from.X + 12, from.Y)));
            var mine = Assert.Single(player.Placed.All.Values);
            Assert.True(mine.Mine);
            clock.At = mine.LandAt + 0.01;
            await TickPlaced(player, clock.At);
            Assert.Equal(clock.At + 2.0, nearMineEnemy.HinderedUntil, 6);

            // 11. Fatal Flourish (Uber Eldritch Duelist): non-travel attacks repeat once and the final repeat deals 60%
            // more. A ranged attack repeats too: one paid Lightning Arrow use releases twice, a full attack time apart.
            Game.AreaUpdateContext.Value = null;
            using (var bow = new ArrowRainAndMirageTests.Battle("Lightning Arrow", "Double Strike"))
            {
                bow.StatOverrides[Stat.NonTravelAttackSkillRepeatCount] = 1;
                bow.StatOverrides[Stat.DuelistHiddenAscendancyAttackSkillFinalRepeatDamagePlusPctFinal] = 60;
                var archer = bow.Player;
                var arrowGem = Game.GemSkillEffects(archer).Single(g => g.Name == "Lightning Arrow");
                ushort strike = Game.GemSkillEffects(archer).Single(g => g.Name == "Double Strike").Id;
                Assert.Equal((0, 1, 1), (Game.MeleeAttackRepeats(archer, arrowGem.Id), Game.RangedAttackRepeats(archer, arrowGem.Id),
                    Game.AttackRepeats(archer, arrowGem.Id)));
                // The client's bow action repeats from the published count, as the melee one does.
                Assert.Equal(1, Assert.Single(Assert.Single(Game.PlayerSkills(archer), s => s.Id == arrowGem.Id).Stats!,
                    s => s.Key == Stat.AttackRepeatCount).Value);
                // Melee keeps its own repeat and final-repeat more.
                Assert.Equal((1, 0), (Game.MeleeAttackRepeats(archer, strike), Game.RangedAttackRepeats(archer, strike)));
                Assert.Equal(1.6, Game.MeleeRepeatDamageMore(archer, strike, 1), 6);

                double start = Game.AreaTime(archer);
                double seconds = Game.SupportedAttackSeconds(archer, arrowGem.Id);
                double release = Game.AttackReleaseDelay(Game.AttackContactDelay(archer, seconds, false));
                Assert.True(await Game.CastGemSkill(archer, arrowGem.Id, (100, 100), (100, 180)));
                uint paidMana = archer.PlayerMana;
                Assert.True(paidMana < 1000);
                var releases = new Dictionary<long, ProjectileUse>();
                void Observe()
                {
                    foreach (var arrow in bow.Session.Runtime.Projectiles)
                        releases.TryAdd(arrow.UseId, arrow.Use);
                }
                bow.Session.AdvanceTo(ProjectileRuntime.Time(start + release + .01));
                Observe();
                var first = Assert.Single(releases.Values);
                Assert.Equal(1u, first.RepeatsLeft);
                bow.Session.AdvanceTo(ProjectileRuntime.Time(start + seconds + release + .01));
                Observe();
                Assert.Equal(2, releases.Count);
                var final = releases.Values.Single(u => u.RepeatsLeft == 0);
                double firstHit = Assert.IsType<ProjectileOffense>(first.Payload).Hit.MaxTotal;
                Assert.True(firstHit > 0);
                Assert.Equal(firstHit * 1.6, Assert.IsType<ProjectileOffense>(final.Payload).Hit.MaxTotal, 3);
                bow.Session.AdvanceTo(ProjectileRuntime.Time(start + 3 * seconds + release));
                Observe();
                Assert.Equal(2, releases.Count);
                Assert.Equal(paidMana, archer.PlayerMana);
            }
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousAreaContext;
        }
    }
}
