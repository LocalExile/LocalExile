using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatAuditP0CombatWiringTests
{
    [Fact]
    public async Task Stat_audit_p0_combat_wiring_covers_chilled_double_damage_blind_block_and_projectile_armour()
    {
        await Weapon_local_chilled_double_damage_and_blind_apply_only_to_that_weapon_hits();
        Global_reduce_enemy_block_and_projectile_armour_mitigate_real_combat_hits();
    }

    async Task Weapon_local_chilled_double_damage_and_blind_apply_only_to_that_weapon_hits()
    {
        // 1. Direct HitRollModifiers + BlindHitInput semantics (zero allocation for weapon-local attack modifiers).
        var weaponLocal = new Dictionary<uint, int>
        {
            [Stat.LocalDoubleDamageToChilledEnemies] = 1,
            [Stat.LocalChanceToBlindOnHitPct] = 100,
        };
        var emptyStats = new Dictionary<uint, int>();
        var packet = DamagePacket.Of(DamageType.Physical, 100, 100);
        const double now = 10.0;

        var unchilled = new SpawnedMonster("unchilled", new(104, 100, 0), 0, 0, 10_000) { Hostile = true };
        var chilled = new SpawnedMonster("chilled", new(104, 100, 0), 0, 0, 10_000) { Hostile = true };
        chilled.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4.0, now, _ => 0, _ => 0);
        Assert.True(chilled.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0);

        var modifiers = HitRollModifiers.From(_ => 0).ForWeapon(weaponLocal);
        Assert.Equal(100, modifiers.Against(unchilled, now).RollOutgoingHit(packet, new Random(1)).MinTotal);
        Assert.Equal(200, modifiers.Against(chilled, now).RollOutgoingHit(packet, new Random(1)).MinTotal);
        Assert.Equal(100, HitRollModifiers.From(_ => 0).ForWeapon(null).Against(chilled, now).RollOutgoingHit(packet, new Random(1)).MinTotal);

        var blindWithWeapon = BlindHitInput.Capture(emptyStats, null, weaponLocal);
        var blindWithoutWeapon = BlindHitInput.Capture(emptyStats, null, null);
        Assert.Equal(100, blindWithWeapon.Chance(spell: false, critical: false));
        Assert.Equal(0, blindWithWeapon.Chance(spell: true, critical: false));
        Assert.Equal(0, blindWithoutWeapon.Chance(spell: false, critical: false));
        Assert.True(Game.HitDebuffRolls(emptyStats.GetValueOrDefault, spell: false, critical: false, new ZeroRandom()) == (false, false));
        Assert.True(Game.BlindRoll(k => weaponLocal.GetValueOrDefault(k), spell: false, critical: false, new ZeroRandom()));
        Assert.False(Game.BlindRoll(k => weaponLocal.GetValueOrDefault(k), spell: true, critical: false, new ZeroRandom()));

        // 2. End-to-end Gateway combat: dual-wield Frostbreath/Blind in MainHand vs plain OffHand + spell control.
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock();
        var previousContext = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);

        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            values[Stat.GlobalCannotCrit] = 1;
            return values;
        });

        try
        {
            var items = Game.ItemsOf(player);
            Item MaceWith(params (string ModId, int Value)[] mods)
            {
                var mace = ItemCatalog.Create(Program.Items.Find("Ornate Mace")!);
                var rolled = new ItemMod[mods.Length];
                for (int i = 0; i < mods.Length; i++)
                {
                    var def = Program.Items.Mods.All.First(m => m.Id == mods[i].ModId);
                    var r = def.Roll(ModSection.Explicit, new Random(1));
                    rolled[i] = r with { Values = [.. r.Values.Select(_ => mods[i].Value)] };
                }
                return mace with { Rarity = rolled.Length > 0 ? ItemRarity.Unique : ItemRarity.Normal, Mods = rolled };
            }

            var oldMh = items.Items(PlayerInventories.Weapon1).Single().Id;
            items.Remove(PlayerInventories.Weapon1, oldMh);
            var mhMace = MaceWith(("LocalDoubleDamageToChilledEnemiesUnique__1", 1), ("BlindingHitUniqueWand1", 100));
            items.Put(PlayerInventories.Weapon1, new(1, 0, 0, mhMace));
            items.Put(PlayerInventories.Offhand1, new(2, 0, 0, MaceWith()));

            ushort[] skills = fixture.Equip(("Heavy Strike", 1), ("Shock Nova", 1));
            var effects = Game.GemSkillEffects(player);
            var heavyStrike = effects.Single(g => g.Id == skills[0]);
            var shockNova = effects.Single(g => g.Id == skills[1]);

            // Choose sequences that reliably select MainHand vs OffHand.
            ushort mhSeq = 0, ohSeq = 1;
            if (Game.AttackHandFor(player, heavyStrike.Id, mhSeq) != AttackHand.Main)
                (mhSeq, ohSeq) = (ohSeq, mhSeq);
            Assert.Equal(AttackHand.Main, Game.AttackHandFor(player, heavyStrike.Id, mhSeq));
            Assert.Equal(AttackHand.Off, Game.AttackHandFor(player, heavyStrike.Id, ohSeq));

            // 2a. MainHand hit on unchilled target: normal damage + blinds via LocalChanceToBlindOnHitPct.
            const uint unchilledId = 901;
            var targetA = new SpawnedMonster("target-a", new(104, 100, 0), 0, 0, 1_000_000) { Hostile = true };
            player.Area.Monsters[unchilledId] = targetA;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, heavyStrike.Id, heavyStrike, (100, 100), (104, 100), immediate: true, sequence: mhSeq);
            uint mhUnchilledDmg = targetA.MaxLife - targetA.Life;
            Assert.True(mhUnchilledDmg > 0);
            Assert.True(Game.Blinded(player, unchilledId, clock.At));

            // 2b. MainHand hit on chilled target: double damage!
            const uint chilledId = 902;
            var targetB = new SpawnedMonster("target-b", new(104, 100, 0), 0, 0, 1_000_000) { Hostile = true };
            targetB.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 10.0, clock.At, _ => 0, _ => 0);
            player.Area.Monsters.Remove(unchilledId);
            player.Area.Monsters[chilledId] = targetB;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, heavyStrike.Id, heavyStrike, (100, 100), (104, 100), immediate: true, sequence: mhSeq);
            uint mhChilledDmg = targetB.MaxLife - targetB.Life;
            // Ornate Mace damage spread is narrow (~1.38x max/min), so 2x double damage is always well above 1.45x.
            Assert.True(mhChilledDmg > mhUnchilledDmg * 1.45,
                $"Expected chilled MH hit ({mhChilledDmg}) to deal double damage vs unchilled ({mhUnchilledDmg}).");
            Assert.True(Game.Blinded(player, chilledId, clock.At));

            // 2c. OffHand hit with plain mace on chilled, unblinded target: NOT doubled and NOT blinded.
            const uint ohTargetId = 903;
            var targetC = new SpawnedMonster("target-c", new(104, 100, 0), 0, 0, 1_000_000) { Hostile = true };
            targetC.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 10.0, clock.At, _ => 0, _ => 0);
            player.Area.Monsters.Remove(chilledId);
            player.Area.Monsters[ohTargetId] = targetC;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, heavyStrike.Id, heavyStrike, (100, 100), (104, 100), immediate: true, sequence: ohSeq);
            uint ohChilledDmg = targetC.MaxLife - targetC.Life;
            Assert.True(ohChilledDmg > 0);
            Assert.True(ohChilledDmg < mhChilledDmg * 0.75,
                $"Expected plain OH hit ({ohChilledDmg}) not to double like Frostbreath MH ({mhChilledDmg}).");
            Assert.False(Game.Blinded(player, ohTargetId, clock.At));

            // 2d. Spell hit while holding MH blind weapon: does NOT blind.
            const uint spellTargetId = 904;
            var targetD = new SpawnedMonster("target-d", new(104, 100, 0), 0, 0, 1_000_000) { Hostile = true };
            player.Area.Monsters.Remove(ohTargetId);
            player.Area.Monsters[spellTargetId] = targetD;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, shockNova.Id, shockNova, (100, 100), (104, 100), immediate: true);
            Assert.True(targetD.Life < targetD.MaxLife);
            Assert.False(Game.Blinded(player, spellTargetId, clock.At));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousContext;
        }
    }

    void Global_reduce_enemy_block_and_projectile_armour_mitigate_real_combat_hits()
    {
        // 1. global_reduce_enemy_block_% (Block Chance Reduction Support quality & gear) without double counting.
        SpawnedMonster Blocker(int block, int spellBlock = 0) =>
            new("blocker", new(100, 100, 0), 0, 0, 1000)
            {
                Mods = new([], [], new(new Dictionary<uint, int>
                {
                    [Stat.MonsterBaseBlockPct] = block,
                    [Stat.BaseSpellBlockPct] = spellBlock,
                })),
            };

        var zero = new ZeroRandom();
        var threshold40 = new FixedNextRandom(40);
        var threshold41 = new FixedNextRandom(41);

        var skillQualityOnly = new Dictionary<uint, int>
        {
            [Stat.SupportReduceEnemyBlockAndSpellBlockPct] = 29,
            [Stat.GlobalReduceEnemyBlockPct] = 5,
        };
        var attackerGearOnly = new Dictionary<uint, int>
        {
            [Stat.GlobalReduceEnemyBlockPct] = 25,
        };
        var attacker50 = new Dictionary<uint, int>
        {
            [Stat.GlobalReduceEnemyBlockPct] = 50,
        };

        // 75 - 29 (support) - 5 (quality) = 41% attack block -> roll 40 blocks, roll 41 passes.
        Assert.True(Game.MonsterBlocks(Blocker(75), threshold40, spell: false, now: 1, skillQualityOnly));
        Assert.False(Game.MonsterBlocks(Blocker(75), threshold41, spell: false, now: 1, skillQualityOnly));
        // Spell block: support_reduce_enemy_block_and_spell_block_% applies (75 - 29 = 46%), global_reduce_enemy_block_% does not.
        Assert.True(Game.MonsterBlocks(Blocker(0, spellBlock: 75), threshold41, spell: true, now: 1, skillQualityOnly, attacker50));

        // Attacker gear (50%) + skill quality (5%) + support (29%) = 84% > 75% -> never blocks; same dict passed twice never double-counts.
        Assert.False(Game.MonsterBlocks(Blocker(75), zero, spell: false, now: 1, skillQualityOnly, attacker50));
        Assert.True(Game.MonsterBlocks(Blocker(75), threshold40, spell: false, now: 1, attackerGearOnly, attackerGearOnly));

        // Real Block Chance Reduction Support (level 1, 20% quality) carries 5% GlobalReduceEnemyBlockPct into SupportedSkill,
        // and physical_damage_reduction_rating_+%_against_projectiles scales effective armour ONLY on incoming projectile hits.
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var items = Game.ItemsOf(player);
        var gemType = Program.Items.FindGem("Block Chance Reduction Support")!.Value;
        var gemInfo = Program.Items.Gem(gemType.Type)!;
        var supportGem = ItemCatalog.Create(gemType.Type) with
        {
            GemVariant = gemType.Variant.Index,
            GemExperience = gemInfo.ExperienceFor(1),
            Quality = 20,
        };
        var hsType = Program.Items.FindGem("Heavy Strike")!.Value;
        var hsGem = ItemCatalog.Create(hsType.Type) with { GemVariant = hsType.Variant.Index };
        uint hostId = items.Items(PlayerInventories.Weapon1).Single().Id;
        items.Change(PlayerInventories.Weapon1, hostId, w => w with
        {
            Sockets = [new ItemSocket(SocketColour.Red, hsGem), new ItemSocket(SocketColour.Blue, supportGem)],
            Links = [2],
        });
        ushort hsId = Game.GemSkillEffects(player).Single(g => g.Name == "Heavy Strike").Id;
        var supported = Game.SupportedSkill(player, hsId);
        Assert.Equal(5, supported.Stats.GetValueOrDefault(Stat.GlobalReduceEnemyBlockPct));
        Assert.True(supported.Stats.GetValueOrDefault(Stat.SupportReduceEnemyBlockAndSpellBlockPct) > 0);
        Assert.False(Game.MonsterBlocks(Blocker(15), zero, spell: false, now: 1, supported.Stats, attacker: null));

        // 2. physical_damage_reduction_rating_+%_against_projectiles scales effective armour ONLY on incoming projectile hits.
        player.Pools = new(20, 5000, 1000, 0, 0, Armour: 1000, ArmourPct: 100, Evasion: 0, BlockChance: 0, SpellBlockChance: 0);
        player.PlayerLife = 5000;
        player.IncomingHitRandom = new ZeroRandom();
        using var scope = new Game.PlayerStatScope(player, fresh: true);
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.PhysicalDamageReductionRatingPlusPctAgainstProjectiles] = 200;
            values[Stat.CannotEvade] = 1;
            values[Stat.SelfTakeNoExtraDamageFromCriticalStrikes] = 1;
            return values;
        });
        {
            var stats = Game.PlayerStatValues(player);
            var panel = PanelStats.Defence(k => stats.GetValueOrDefault(k), player.Pools, referenceDamage: 1000, referenceAccuracy: null)
                .ToDictionary(x => x.Stat, x => x.Value);
            Assert.Equal(2000, panel[Stat.PhysicalDamageReductionRatingAgainstProjectiles]);
            Assert.Equal(1, panel[Stat.ArmourDiffersAgainstProjectiles]);
            Assert.Equal(1000, Game.IncomingArmourLocked(player, relevant: true, priorContacts: 0, stats, projectile: false).EffectiveArmour);
            Assert.Equal(2000, Game.IncomingArmourLocked(player, relevant: true, priorContacts: 0, stats, projectile: true).EffectiveArmour);

            var attacker = new SpawnedMonster("hitter", new(104, 100, 0), 0, 0, 1000) { Hostile = true, Level = 20 };
            var physDamage = DamagePacket.Of(DamageType.Physical, 1000, 1000);
            var meleeAttack = new MonsterAttack(1, 1.0, 10, physDamage) { Ranged = false, Spell = false };
            var projAttack = meleeAttack with
            {
                Ranged = true,
                Projectile = new SkillCatalog.MonsterProjectileInfo("test-projectile", Speed: 50, Lobbed: false, CollisionRadius: 2),
            };

            var meleeOutcome = Game.CommitMonsterHitLocked(player, 910, attacker, meleeAttack, now: 5.0, (100, 100), (104, 100), checkRange: false);
            Assert.NotNull(meleeOutcome);
            Assert.Equal(1000, meleeOutcome.Armour.EffectiveArmour);
            Assert.Equal(PlayerHitMitigation.AfterResistance(player.Pools, DamageType.Physical, 1000, effectiveArmour: 1000), meleeOutcome.Damage);

            player.PlayerLife = 5000;
            var projOutcome = Game.CommitMonsterHitLocked(player, 911, attacker, projAttack, now: 6.0, (100, 100), (104, 100), checkRange: false);
            Assert.NotNull(projOutcome);
            Assert.Equal(2000, projOutcome.Armour.EffectiveArmour);
            Assert.Equal(PlayerHitMitigation.AfterResistance(player.Pools, DamageType.Physical, 1000, effectiveArmour: 2000), projOutcome.Damage);
            Assert.True(projOutcome.Damage < meleeOutcome.Damage);

            // 3. Hot-path zero-allocation guard after JIT warmup.
            var blocker = Blocker(75);
            var dummyPacket = DamagePacket.Of(DamageType.Physical, 100, 100);
            var weaponLocal = new Dictionary<uint, int>
            {
                [Stat.LocalDoubleDamageToChilledEnemies] = 1,
                [Stat.LocalChanceToBlindOnHitPct] = 50,
            };
            var chilled = new SpawnedMonster("warm", new(100, 100, 0), 0, 0, 1000);
            chilled.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4.0, 1.0, _ => 0, _ => 0);

            // Warmup JIT
            var baseRolls = HitRollModifiers.From(_ => 0);
            var weaponRoll = baseRolls.ForWeapon(weaponLocal);
            _ = weaponRoll.Against(chilled, 1.0).ApplyDamageMultiplier(dummyPacket, zero);
            _ = chilled.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 1.0);
            _ = BlindHitInput.Capture(stats, null, weaponLocal);
            _ = Game.MonsterBlocks(blocker, threshold41, spell: false, now: 1.0, skillQualityOnly, attackerGearOnly);
            _ = PanelStats.ProjectileArmour(player.Pools, 200);

            long t0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = baseRolls.ForWeapon(weaponLocal);
            long t1 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = weaponRoll.Against(chilled, 1.0);
            long t2 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = chilled.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 1.0);
            long t3 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = BlindHitInput.Capture(stats, null, weaponLocal);
            long t4 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = Game.MonsterBlocks(blocker, threshold41, spell: false, now: 1.0, skillQualityOnly, attackerGearOnly);
            long t5 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = PanelStats.ProjectileArmour(player.Pools, 200);
            long t6 = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal((0L, 0L, 0L, 0L, 0L, 0L), (t1 - t0, t2 - t1, t3 - t2, t4 - t3, t5 - t4, t6 - t5));
        }
    }

    sealed class ZeroRandom : Random
    {
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue) => minValue;
        public override double NextDouble() => 0;
    }

    sealed class FixedNextRandom(int value) : Random
    {
        public override int Next(int maxValue) => Math.Min(value, maxValue - 1);
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}
