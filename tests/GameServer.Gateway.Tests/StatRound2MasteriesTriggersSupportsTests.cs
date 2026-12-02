using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatRound2MasteriesTriggersSupportsTests
{
    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 100.0;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    sealed class ZeroRng : Random
    {
        public override int Next(int minValue, int maxValue) => minValue;
        public override double NextDouble() => 0.0;
    }

    [Fact]
    public async Task Round2_combat_masteries_triggers_cruelty_and_supports_work()
    {
        Safe_hit_kill_block_triggers_and_debuff_masteries_work();
        await Combat_masteries_bleed_aggravate_ailment_caps_and_support_gems_work();
        await Smite_melee_kill_grants_Fortification();
    }

    static void Safe_hit_kill_block_triggers_and_debuff_masteries_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock();
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var rng = new ZeroRng();
            player.PlayerLife = 500;

            // 1. gain_arcane_surge_on_kill_chance_%
            var killSurgeStats = new Dictionary<uint, int> { [Stat.GainArcaneSurgeOnKillChancePct] = 100 };
            Assert.False(player.SupportGems.ArcaneSurgeActiveAt(clock.At));
            Assert.True(Game.ArcaneSurgeOnKillLocked(player, clock.At, rng, killSurgeStats));
            Assert.True(player.SupportGems.ArcaneSurgeActiveAt(clock.At));

            // Expire Arcane Surge before charge-gated hit tests.
            clock.At += 10.0;
            Assert.False(player.SupportGems.ArcaneSurgeActiveAt(clock.At));

            // 2. Max-charge on-hit triggers (Arcane Surge / Onslaught / Intimidate)
            var hitChargeStats = new Dictionary<uint, int>
            {
                [Stat.GainArcaneSurgeOnHitChanceWithSpellsWhileAtMaximumPowerChargesPct] = 100,
                [Stat.GainOnslaughtOnHitChanceWhileAtMaximumFrenzyChargesPct] = 100,
                [Stat.IntimidateOnHitChanceWithAttacksWhileAtMaximumEnduranceChargesPct] = 100,
            };
            var target = new SpawnedMonster("target", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };

            // Below max charges: none trigger.
            Game.MasteryMechanics.OnHitChargeBuffsLocked(player, hitChargeStats, null, target, spell: true, attack: true, clock.At, rng);
            Assert.False(player.SupportGems.ArcaneSurgeActiveAt(clock.At));
            Assert.False(Game.KillOnslaughtOf(player).Applied);
            Assert.True(target.IntimidatedUntil <= clock.At);

            // Grant max Power, Frenzy, Endurance charges via real ChargeSession.Admit.
            var charges = Game.ChargesOf(player);
            charges.Admit(clock.At,
            [
                new ChargeEvent.Grant(ChargeType.Power, 3, "test"),
                new ChargeEvent.Grant(ChargeType.Frenzy, 3, "test"),
                new ChargeEvent.Grant(ChargeType.Endurance, 3, "test"),
            ], k => hitChargeStats.GetValueOrDefault(k), () => default, alive: true, rng);

            // Trap/mine hits (personalBuffs: false) must not grant personal Arcane Surge or Onslaught, but can still Intimidate.
            Game.MasteryMechanics.OnHitChargeBuffsLocked(player, hitChargeStats, null, target, spell: true, attack: true, clock.At, rng, personalBuffs: false);
            Assert.False(player.SupportGems.ArcaneSurgeActiveAt(clock.At));
            Assert.True(Game.KillOnslaughtOf(player).Until <= clock.At);
            Assert.True(target.IntimidatedUntil > clock.At);
            target.IntimidatedUntil = 0;

            Game.MasteryMechanics.OnHitChargeBuffsLocked(player, hitChargeStats, null, target, spell: true, attack: false, clock.At, rng);
            Assert.True(player.SupportGems.ArcaneSurgeActiveAt(clock.At));
            var onslaught = Game.KillOnslaughtOf(player);
            Assert.True(onslaught.Until > clock.At);
            onslaught.Present(clock.At, alive: true, hidden: false);
            Assert.True(onslaught.Applied);
            Assert.True(target.IntimidatedUntil <= clock.At); // spell does not trigger attack-only intimidate

            Game.MasteryMechanics.OnHitChargeBuffsLocked(player, hitChargeStats, null, target, spell: false, attack: true, clock.At, rng);
            Assert.True(target.IntimidatedUntil > clock.At);

            // 3. Block triggers: Unholy Might (default 3s + explicit ms) & Intimidate while holding shield
            var blockStats = new Dictionary<uint, int>
            {
                [Stat.ChanceToGainUnholyMightOnBlockPct] = 100,
                [Stat.IntimidateEnemiesFor4SecondsOnBlockWhileHoldingAShield] = 1,
            };
            var attacker = new SpawnedMonster("attacker", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };

            // Without shield: Unholy Might grants, Intimidate does NOT grant.
            Assert.True(Game.ApplyOnBlockEffectsLocked(player, blockStats, attacker, clock.At, holdingShield: false, random: rng));
            Assert.Equal(1, Game.PlayerStatValues(player).GetValueOrDefault(Stat.HasUnholyMight));
            Assert.True(attacker.IntimidatedUntil <= clock.At);

            // Default 3s duration expires after 3.1s.
            clock.At += 3.1;
            Assert.Equal(0, Game.PlayerStatValues(player).GetValueOrDefault(Stat.HasUnholyMight));

            // With explicit ms and shield held: grants both for explicit duration and intimidates attacker.
            blockStats[Stat.ChanceToGainUnholyMightOnBlockMs] = 6000;
            Assert.True(Game.ApplyOnBlockEffectsLocked(player, blockStats, attacker, clock.At, holdingShield: true, random: rng));
            Assert.True(attacker.IntimidatedUntil >= clock.At + 3.9);
            clock.At += 4.5;
            Assert.Equal(1, Game.PlayerStatValues(player).GetValueOrDefault(Stat.HasUnholyMight));

            // 4. Fortification on Melee Kill vs Rare/Unique (direct + scheduled CommitProjectileKill meleeKill path)
            var fortStats = new Dictionary<uint, int> { [Stat.GainXFortificationOnKillingRareOrUniqueMonster] = 10 };
            var normalMob = new SpawnedMonster("n", new(100, 100, 0), 0, 0, 100) { Rarity = MonsterRarity.Normal };
            var rareMob = new SpawnedMonster("r", new(100, 100, 0), 0, 0, 100) { Rarity = MonsterRarity.Rare };
            Assert.False(Game.FortificationOnMeleeKillLocked(player, normalMob, meleeKill: true, clock.At, fortStats));
            Assert.False(Game.FortificationOnMeleeKillLocked(player, rareMob, meleeKill: false, clock.At, fortStats));
            Assert.True(Game.FortificationOnMeleeKillLocked(player, rareMob, meleeKill: true, clock.At, fortStats));
            Assert.Equal(10, Game.FortificationOf(player).Read(clock.At).Current);

            using (GameEvents.PlayerStatSources.Add("Game", (p, s) =>
                ReferenceEquals(p, player) ? new Dictionary<uint, int>(s)
                {
                    [Stat.GainXFortificationOnKillingRareOrUniqueMonster] = 20,
                } : s))
            {
                Game.CharacterStatSources(player);
                var variety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
                var projRare = new SpawnedMonster("proj-rare", new(100, 100, 0), 0, 0, 100)
                {
                    Hostile = true,
                    Dead = true,
                    Life = 0,
                    Rarity = MonsterRarity.Rare,
                    Variety = variety,
                    Level = 10,
                };
                var session = Game.ProjectilesFor(player);
                long atQuanta = checked((long)Math.Round(clock.At * 120000));
                Game.CommitProjectileKill(session, 7001u, projRare, atQuanta, rng, playerKill: true, skillStats: null, meleeKill: true);
                Assert.Equal(20, Game.FortificationOf(player).Read(clock.At).Current);
            }

            // 5. Base main-hand maim, off-hand blind, claw hand life/mana gains
            var handPlayerStats = new Dictionary<uint, int>
            {
                [Stat.BaseMainHandMaimOnHitPct] = 100,
                [Stat.BaseOffHandChanceToBlindOnHitPct] = 100,
                [Stat.MainHandClawLifeGainOnHit] = 42,
                [Stat.OffHandClawManaGainOnHit] = 17,
            };
            var mainMerged = Game.WithWeaponHandDebuffStats(null, handPlayerStats, null, offHand: false);
            var offMerged = Game.WithWeaponHandDebuffStats(null, handPlayerStats, null, offHand: true);
            Assert.Equal(100, mainMerged!.GetValueOrDefault(Stat.LocalMaimOnHitPct));
            Assert.Equal(0, offMerged?.GetValueOrDefault(Stat.LocalMaimOnHitPct) ?? 0);

            var baseBlind = BlindHitInput.Capture(handPlayerStats);
            Assert.Equal(0, Game.WithWeaponHandBlind(baseBlind, handPlayerStats, null, offHandUsed: false).Chance(spell: false, critical: false));
            Assert.Equal(100, Game.WithWeaponHandBlind(baseBlind, handPlayerStats, null, offHandUsed: true).Chance(spell: false, critical: false));

            var clawWeapon = new SkillCatalog.Unarmed(500, 10, 20, 11) { ItemClass = "Claw" };
            var swordWeapon = new SkillCatalog.Unarmed(500, 10, 20, 11) { ItemClass = "One Hand Sword" };
            var baseLeech = new LeechSources(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty) { Attack = true };
            Assert.Equal((42, 0, 0), Game.MasteryMechanics.WithClawHandGain(baseLeech, handPlayerStats, clawWeapon, offHand: false).GainOnHit);
            Assert.Equal((0, 17, 0), Game.MasteryMechanics.WithClawHandGain(baseLeech, handPlayerStats, clawWeapon, offHand: true).GainOnHit);
            Assert.Equal((0, 0, 0), Game.MasteryMechanics.WithClawHandGain(baseLeech, handPlayerStats, swordWeapon, offHand: false).GainOnHit);

            // 6. Grasping vines on hit + Hinder chaos damage taken
            var debuffTarget = new SpawnedMonster("hindered", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
            var debuffStats = new Dictionary<uint, int>
            {
                [Stat.AddXGraspingVinesOnHit] = 3,
                [Stat.SpellsChanceToHinderOnHitPct] = 100,
                [Stat.HinderEnemyChaosDamageTakenPlusPct] = 15,
            };
            Game.HitDebuffsOnHitLocked(debuffTarget, k => debuffStats.GetValueOrDefault(k), spell: true, critical: false, clock.At, rng);
            Assert.Equal(0.85, Game.GraspingVinesWalkFactor(player.Area, 99u, debuffTarget, clock.At), precision: 4);
            Assert.Equal(15, Game.HinderChaosDamageTakenPct(debuffTarget, clock.At));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    static async Task Combat_masteries_bleed_aggravate_ailment_caps_and_support_gems_work()
    {
        using (var battle = new ArrowRainAndMirageTests.Battle("Ethereal Knives"))
        {
            battle.StatOverrides[Stat.AggravateBleedingOlderThanMsOnHit] = 4000;
            var gem = Game.GemSkillEffects(battle.Player).Single();
            var use = Game.CaptureGemProjectile(battle.Player, battle.Session, gem.Id, gem, (180, 100),
                Game.CaptureSkillCriticalRoll(battle.Player, gem.Id));
            Assert.True(battle.Enemy.Bleeds.Add(-5, 50, 15));
            battle.Enemy.Bleeds.Advance(0, factor: 1, aggravatedExtra: 2);
            uint life = battle.Enemy.Life;
            battle.Session.Runtime.Release(use);
            battle.Session.Runtime.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(1));
            Assert.True(battle.Enemy.Life < life);
            Assert.Equal(50, battle.Enemy.Bleeds.Advance(1, factor: 1, aggravatedExtra: 2));
        }

        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock();
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var rng = new ZeroRng();

            // 1. Aggravate bleeding older than ms & on exerted attack
            var bleedTarget = new SpawnedMonster("bleeder", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
            var bleedSettings = new MonsterIgnites.Settings(100, 50, 50, 50, 50, 8.0) { AggravateOlderThanMs = 4000 };
            Assert.True(bleedTarget.Bleeds.TryApply(bleedSettings, critical: false, clock.At, 0, false, rng, out _));
            Assert.False(bleedTarget.Bleeds.HasActiveOlderThan(clock.At + 2.0, 4.0));
            Assert.False(Game.MasteryMechanics.ApplyMasteryBleedAggravateLocked(bleedTarget, bleedSettings, exerted: false, null, null, clock.At + 2.0, rng));
            Assert.True(bleedTarget.Bleeds.HasActiveOlderThan(clock.At + 4.5, 4.0));
            Assert.True(Game.MasteryMechanics.ApplyMasteryBleedAggravateLocked(bleedTarget, bleedSettings, exerted: false, null, null, clock.At + 4.5, rng));

            // Exerted hit on an unbled target inflicts an ordinary (non-aggravated) bleed; a 2nd exerted hit aggravates it.
            var exertBleedTarget = new SpawnedMonster("exertbleed", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
            var exertStats = new Dictionary<uint, int> { [Stat.AggravateBleedingOnExertedAttackHitChancePct] = 100 };
            var baseBleed = new MonsterIgnites.Settings(100, 50, 50, 50, 50, 8.0);
            Game.BleedOnHitLocked(player, 7100u, exertBleedTarget, baseBleed, critical: false, clock.At,
                reflect: false, playerOwned: true, playerStats: exertStats, skillStats: null, physicalHit: true, exerted: true);
            Assert.Equal(50, exertBleedTarget.Bleeds.Advance(clock.At + 1.0, factor: 1.0, aggravatedExtra: 2.0));
            Game.BleedOnHitLocked(player, 7100u, exertBleedTarget, baseBleed, critical: false, clock.At + 1.0,
                reflect: false, playerOwned: true, playerStats: exertStats, skillStats: null, physicalHit: true, exerted: true);
            Assert.Equal(150, exertBleedTarget.Bleeds.Advance(clock.At + 2.0, factor: 1.0, aggravatedExtra: 2.0));

            // 2. Bleed DoT multiplier per Impale (sole modifier passes HasAnyHitModifier + TargetStateSnapshot 34-output Deconstruct ABI)
            var impaleOnlyStats = new Dictionary<uint, int> { [Stat.BleedDotMultiplierPlusPerImpaleOnEnemy] = 6 };
            Assert.True(TargetStateModifiers.HasAnyHitModifier(impaleOnlyStats.GetValueOrDefault));
            var snap = new TargetStateSnapshot(
                Ignited: false, Burning: false, Chilled: false, Frozen: false, Shocked: false, Bleeding: false, PoisonStacks: 0,
                Scorched: false, Brittle: false, Sapped: false, Blinded: false, Cursed: false, Marked: false, Hindered: false,
                Maimed: false, Intimidated: false, Unnerved: false, Taunted: false, Impaled: true, CoveredInAsh: false,
                Withered: false, Stunned: false, Excommunicated: false, HasLightningExposure: false, HasEnergyShield: false,
                LowLife: false, FullLife: true, Rare: false, Unique: false, NoEvasion: false, OnConsecratedGround: false,
                Nearby: true, PresenceSeconds: 0, CurseCount: 2)
            {
                ImpaleStacks = 5,
            };
            var (dIgnited, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, dImpaled, _, _, _, _, _, _, _, _, _, _, _, _, _, _, dCurseCount) = snap;
            Assert.False(dIgnited);
            Assert.True(dImpaled);
            Assert.Equal(2, dCurseCount);
            Assert.Equal(5, snap.ImpaleStacks);
            Assert.Equal(30, Game.MasteryMechanics.BleedDotMultiplierPerImpale(snap.ImpaleStacks, impaleOnlyStats));
            var manaShock = new Dictionary<uint, int>
            {
                [Stat.AdditiveManaModifiersApplyToShockEffectAt30PctValue] = 1,
                [Stat.MaximumManaPlusPct] = 100,
                [Stat.ShockEffectPlusPct] = 12,
            };
            Game.MasteryMechanics.ApplyManaModifiersToShockEffect(manaShock);
            Assert.Equal(42, manaShock[Stat.ShockEffectPlusPct]);

            var maceMastery = new Dictionary<uint, int> { [Stat.AllDamageFromMaceAndSceptreAlsoChills] = 1 };
            Assert.True(Game.MasteryMechanics.WeaponAllDamageCanChill(maceMastery, null, spell: false, new(500, 10, 20, 11) { ItemClass = "One Hand Mace" }));
            Assert.True(Game.MasteryMechanics.WeaponAllDamageCanChill(maceMastery, null, spell: false, new(500, 10, 20, 11) { ItemClass = "Sceptre" }));
            Assert.False(Game.MasteryMechanics.WeaponAllDamageCanChill(maceMastery, null, spell: false, new(500, 10, 20, 11) { ItemClass = "One Hand Sword" }));

            var swordMastery = new Dictionary<uint, int> { [Stat.WhileUsingSwordReduceEnemyBlockPct] = 20 };
            Assert.Equal(20, Game.MasteryMechanics.SwordReduceEnemyBlockPct(swordMastery, null, new(500, 10, 20, 11) { ItemClass = "Two Hand Sword" }, spell: false));
            Assert.Equal(0, Game.MasteryMechanics.SwordReduceEnemyBlockPct(swordMastery, null, new(500, 10, 20, 11) { ItemClass = "One Hand Mace" }, spell: false));

            // 3. Cannot have more than 1 damaging / non-damaging ailment on player (including Strongbox ApplyPlayerAilmentsLocked & reflected bleed)
            var capStats = new Dictionary<uint, int>
            {
                [Stat.CannotHaveMoreThan1DamagingAilment] = 1,
                [Stat.CannotHaveMoreThan1NonDamagingAilment] = 1,
            };
            using (GameEvents.PlayerStatSources.Add("Game", (p, s) =>
                ReferenceEquals(p, player) ? new Dictionary<uint, int>(s)
                {
                    [Stat.CannotHaveMoreThan1DamagingAilment] = 1,
                    [Stat.CannotHaveMoreThan1NonDamagingAilment] = 1,
                } : s))
            {
                player.PlayerLife = 1000;
                player.StatSourcesCache = null;
                Game.CharacterStatSources(player);
                // Shocked player hit by a Freezing Strongbox keeps Shock without gaining Freeze.
                Game.ApplyPlayerAilmentsLocked(player, clock.At, a =>
                    a.Inflict(PlayerElementalAilments.Kind.Shock, 20, 4.0, clock.At, _ => 0, rng));
                Assert.True(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At) > 0);
                Game.ApplyPlayerAilmentsLocked(player, clock.At, a =>
                    a.Inflict(PlayerElementalAilments.Kind.Freeze, 100, 3.0, clock.At, _ => 0, rng));
                Assert.True(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At) > 0);
                Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, clock.At));

                // Poisoned player inflicting reflected bleed keeps only Poison (reflected bleed rejected).
                Assert.True(player.IncomingAilments.ApplyPoison(clock.At, 20, 4.0));
                Assert.False(player.IncomingAilments.Bleeding(clock.At));
                var reflectVictim = new SpawnedMonster("reflect-bleed", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
                Game.BleedOnHitLocked(player, 7101u, reflectVictim, new(100, 40, 40, 40, 40, 4.0), critical: false, clock.At,
                    reflect: true, playerOwned: true, playerStats: capStats);
                Assert.True(reflectVictim.Bleeds.IgnitedAt(clock.At));
                Assert.True(player.IncomingAilments.PoisonStacks(clock.At) > 0);
                Assert.False(player.IncomingAilments.Bleeding(clock.At));

                // Icefang's held chill runs in recovery. Shock blocks it until the shock expires.
                var icefang = new Dictionary<uint, int>(capStats) { [Stat.ChilledWhilePoisoned] = 1 };
                player.IncomingAilments.Clear();
                Assert.True(player.IncomingAilments.ApplyPoison(clock.At, 1, 10));
                Game.AdvancePlayerAilmentsLocked(player, clock.At, clock.At + .1, icefang);
                Assert.Equal(0, player.ElementalAilments.Snapshot(clock.At + .1).Chill);
                Game.AdvancePlayerAilmentsLocked(player, clock.At + .1, clock.At + 5, icefang);
                Assert.Equal(10, player.ElementalAilments.Snapshot(clock.At + 5).Chill);
                player.ElementalAilments.Clear();
                player.IncomingAilments.Clear();

                // A single strike adds two poisons to the enemy, but only its first can reflect.
                var reflectPoison = new Dictionary<uint, int>(capStats)
                {
                    [Stat.PoisonReflectedToSelf] = 1, [Stat.BaseChanceToPoisonOnHitPct] = 100,
                    [Stat.AdditionalPoisonsPlusToApplyVsNonPoisonedEnemies] = 1,
                };
                Game.AilmentsOnHitLocked(player, 7101u, reflectVictim, DamagePacket.Of(DamageType.Physical, 100, 100),
                    spell: false, critical: false, criticalMultiplier: 150, reflectPoison, null, clock.At, rng,
                    poison: new(100, 10, 10, 10, 10, 2));
                Assert.Equal(2, reflectVictim.Poisons.Stacks(clock.At));
                Assert.Equal(1, player.IncomingAilments.PoisonStacks(clock.At));

                // Held ground and hit ailments share the cap in both directions. Leaving releases it.
                var holder = new object();
                var groundStats = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 };
                void Shock() => Game.ApplyPlayerAilmentsLocked(player, clock.At, a =>
                    a.Inflict(PlayerElementalAilments.Kind.Shock, 20, 4, clock.At, _ => 0, rng));
                Shock();
                await Game.HoldPlayerDebuff(player, holder, Game.ChilledGroundBuff, 7102u, groundStats);
                Assert.False(Game.HasPlayerDebuff(player, Game.ChilledGroundBuff));
                player.ElementalAilments.Clear();
                await Game.HoldPlayerDebuff(player, holder, Game.ChilledGroundBuff, 7102u, groundStats);
                Assert.True(Game.HasPlayerDebuff(player, Game.ChilledGroundBuff));
                Shock();
                Assert.Equal(0, player.ElementalAilments.Snapshot(clock.At).Shock);
                await Game.ReleasePlayerDebuff(player, holder);
                Shock();
                Assert.Equal(20, player.ElementalAilments.Snapshot(clock.At).Shock);
            }

            // 4. Arrow crit by travel distance, Trap life on trigger, Armour movement penalty + ignore
            var arrowStats = new Dictionary<uint, int> { [Stat.ArrowCriticalStrikeChancePlusPctMaxAsDistanceTravelledIncreases] = 100 };
            Assert.Equal(0, Game.MasteryMechanics.ArrowDistanceCriticalIncrease(10, arrowStats, null, spell: false, isBow: true));
            Assert.Equal(50, Game.MasteryMechanics.ArrowDistanceCriticalIncrease(40, arrowStats, null, spell: false, isBow: true));
            Assert.Equal(100, Game.MasteryMechanics.ArrowDistanceCriticalIncrease(90, arrowStats, null, spell: false, isBow: true));
            Assert.Equal(0, Game.MasteryMechanics.ArrowDistanceCriticalIncrease(90, arrowStats, null, spell: true, isBow: true));

            player.Pools = player.Pools with { Life = 1000 };
            player.PlayerLife = 400;
            Game.MasteryMechanics.RecoverOnTrapTriggeredLocked(player, new Dictionary<uint, int> { [Stat.GainXLifeOnTrapTriggeredByAnEnemy] = 75 });
            Assert.Equal(475u, player.PlayerLife);

            Game.ItemsOf(player).Add(PlayerInventories.BodyArmour, 0, 0, ItemCatalog.Create(Program.Items.Find("Plate Vest")!));
            Assert.True(Game.MasteryMechanics.ArmourMovementPenaltyPct(player, new Dictionary<uint, int>()) < 0);
            Assert.Equal(0, Game.MasteryMechanics.ArmourMovementPenaltyPct(player, new Dictionary<uint, int> { [Stat.IgnoreArmourMovementPenalties] = 1 }));

            // 5. Support gems & chaos duration: hits_grant_cruelty, chaos_skill_effect_duration_+%
            Assert.True(Game.MasteryMechanics.GrantsCruelty(new Dictionary<uint, int> { [Stat.HitsGrantCruelty] = 1 }));
            ushort edSkill = Assert.Single(fixture.Equip(("Essence Drain", 1)));
            var edBase = Game.SupportedSkill(player, edSkill);
            var edOwn = new Dictionary<uint, int>(edBase.Stats)
            {
                [Stat.ChaosSkillEffectDurationPlusPct] = 40,
            };
            Game.MasteryMechanics.ApplyChaosSkillDuration(player, edBase.Effect, edOwn);
            Assert.True(edOwn.GetValueOrDefault(SkillDurationModifiers.IncreasedDuration) >= 40);

            // Spot-check already wired avoid_blind_%
            Assert.False(Game.InflictPlayerBlind(player, 4.0, playerStats: new Dictionary<uint, int> { [Stat.AvoidBlindPct] = 100 }));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    static async Task Smite_melee_kill_grants_Fortification()
    {
        var clock = new TestClock { At = 1 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Use(new(1, "smite-fortification", 350, 350, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = fixture.Session;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            using var mastery = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (ReferenceEquals(player, owner))
                {
                    values[Stat.GainXFortificationOnKillingRareOrUniqueMonster] = 20;
                    values[Stat.GlobalAlwaysHit] = 1;
                }
                return values;
            });
            ushort skill = Assert.Single(fixture.Equip(("Smite", 1)));
            var target = new SpawnedMonster("Smite target", new(108, 100, 0), 0, 0, 1)
            {
                ObjectId = 941, Rarity = MonsterRarity.Rare, NoRewards = true,
                Variety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie"),
            };
            player.Area.Monsters[target.ObjectId] = target;
            player.Area.Grid.Set(new(target.ObjectId), (108, 100));
            fixture.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            Assert.True(await Game.CastGemSkill(player, skill, (100, 100), (108, 100), target.ObjectId));
            clock.At += 1;
            fixture.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            Assert.True(target.Dead);
            Assert.Equal(20, Game.FortificationOf(player).Read(clock.At).Current);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }
}
