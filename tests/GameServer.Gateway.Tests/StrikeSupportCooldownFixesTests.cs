using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StrikeSupportCooldownFixesTests
{
    [Fact]
    public async Task Melee_strike_hits_one_primary_target_and_supports_scale_pre_resolution_with_tag_checks()
    {
        var clock = new ViperStrikeMambaTests.AttackClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Use(new(1, "strike-fixes", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = fixture.Session;
        fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

        int fireInc = 0;
        int physInc = 0;
        using var statHook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            values[Stat.GlobalCannotCrit] = 1;
            if (fireInc != 0) values[Stat.FireDamagePlusPct] = values.GetValueOrDefault(Stat.FireDamagePlusPct) + fireInc;
            if (physInc != 0) values[Stat.PhysicalDamagePlusPct] = values.GetValueOrDefault(Stat.PhysicalDamagePlusPct) + physInc;
            return values;
        });

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            // 1. Melee Strike single-target selection (no 12-cell AoE sweep without Melee Splash).
            ushort heavyId = Assert.Single(fixture.Equip(("Heavy Strike", 1)));
            var primary = new SpawnedMonster("primary", new(106, 100, 0), 0, 0, 100_000) { ObjectId = 901, Hostile = true, NoRewards = true };
            var bystander = new SpawnedMonster("bystander", new(108, 100, 0), 0, 0, 100_000) { ObjectId = 902, Hostile = true, NoRewards = true };
            player.Area.Monsters[901] = primary;
            player.Area.Monsters[902] = bystander;
            player.Area.Grid.Set(new(901), (106, 100));
            player.Area.Grid.Set(new(902), (108, 100));

            Assert.True(await Game.CastGemSkill(player, heavyId, (100, 100), (106, 100), targetId: 901));
            Assert.True(primary.Life < primary.MaxLife, "Primary target should be hit by Heavy Strike.");
            Assert.Equal(bystander.MaxLife, bystander.Life);

            // Out-of-reach targeted Heavy Strike must not bypass melee reach.
            var farTarget = new SpawnedMonster("out of reach", new(65, 100, 0), 0, 0, 100_000) { ObjectId = 905, Hostile = true, NoRewards = true };
            player.Area.Monsters[905] = farTarget;
            player.Area.Grid.Set(new(905), (65, 100));
            clock.At = Math.Max(clock.At + .2, player.NextAttackAt + .05);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, heavyId, Game.GemSkillEffects(player).Single(g => g.Id == heavyId),
                (100, 100), (65, 100), immediate: true, targetId: 905);
            Assert.Equal(farTarget.MaxLife, farTarget.Life);
            player.Area.Monsters.Remove(905);

            // Criticals6 (+150% increased crit vs full life) is additive with SpellCriticalStrikeChancePlusPct, not a 2.5x MORE multiplier.
            var spellFullLifeStats = new Dictionary<uint, int>
            {
                [Stat.SpellCriticalStrikeChancePlusPct] = 400,
                [Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct] = 150,
            };
            var fullLifeMonster = new SpawnedMonster("full", new(106, 100, 0), 0, 0, 1000) { Life = 1000 };
            Assert.Equal(3900, Game.TargetStateCriticalChance(player, fullLifeMonster, 3000, spellFullLifeStats, null, spell: true, includeFullLifeIncrease: true));

            // Ground-aimed Heavy Strike near bystander hits only 1 target (bystander), leaving primary untouched.
            uint primaryBefore = primary.Life;
            clock.At = Math.Max(clock.At + .2, player.NextAttackAt + .05);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.True(await Game.CastGemSkill(player, heavyId, (100, 100), (109, 100), targetId: 0));
            Assert.Equal(primaryBefore, primary.Life);
            Assert.True(bystander.Life < bystander.MaxLife, "Ground-aimed strike should pick nearest hostile in reach.");

            // Linking Melee Splash allows splashing onto the nearby bystander.
            uint bystanderBefore = bystander.Life;
            ushort splashHeavyId = Assert.Single(fixture.Equip(("Heavy Strike", 1), ("Melee Splash Support", 1)));
            clock.At = Math.Max(clock.At + .2, player.NextAttackAt + .05);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.True(await Game.CastGemSkill(player, splashHeavyId, (100, 100), (106, 100), targetId: 901));
            Assert.True(bystander.Life < bystanderBefore, "Melee Splash should still splash nearby monsters.");

            // 2. Bloodthirst pre-resolution scaling (low life + armed weapon + effectiveness + increased phys).
            ushort bloodthirstSkill = Assert.Single(fixture.Equip(("Heavy Strike", 1), ("Bloodthirst Support", 1)));
            player.Pools = player.Pools with { Life = 10_000 };
            player.PlayerLife = 10_000;
            physInc = 100;
            var fullLifeHit = Game.SupportedHitFor(player, bloodthirstSkill, suppress: false);
            player.PlayerLife = 4_000; // Low Life (<= 50% of 10,000)
            var lowLifeHit = Game.SupportedHitFor(player, bloodthirstSkill, suppress: false);
            var unarmedLowLifeHit = Game.SupportedHitFor(player, bloodthirstSkill, suppress: false,
                weapon: new SkillCatalog.Unarmed(833, 2, 6, 6));
            var unarmedFullLifeHit = Game.SupportedHitFor(player, bloodthirstSkill, suppress: false,
                weapon: new SkillCatalog.Unarmed(833, 2, 6, 6));
            // 2% of 10,000 = 200 flat phys, scaled by Heavy Strike effectiveness (>1) and +100% increased phys (>400 delta).
            double addedPhysDelta = lowLifeHit[DamageType.Physical].Min - fullLifeHit[DamageType.Physical].Min;
            Assert.True(addedPhysDelta > 400, $"Expected Bloodthirst to scale with effectiveness and +100% phys, got delta {addedPhysDelta}.");
            Assert.Equal(unarmedFullLifeHit[DamageType.Physical].Min, unarmedLowLifeHit[DamageType.Physical].Min, 6);
            player.PlayerLife = 10_000;
            physInc = 0;

            // 3. Immolate pre-resolution scaling: burning target receives added fire scaled by AddedEffectiveness and FireDamagePlusPct.
            ushort immolateSkill = Assert.Single(fixture.Equip(("Heavy Strike", 1), ("Immolate Support", 20)));
            var immolateGem = Game.GemSkillEffects(player).Single(g => g.Id == immolateSkill);
            Assert.True(Game.SupportedSkill(player, immolateSkill).Stats.GetValueOrDefault(Stat.GlobalMinimumAddedFireDamageVsBurningEnemies) > 0);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var coldTarget = new SpawnedMonster("cold", new(106, 100, 0), 0, 0, 500_000) { ObjectId = 903, Hostile = true, NoRewards = true };
            var burnTarget = new SpawnedMonster("burn", new(106, 100, 0), 0, 0, 500_000) { ObjectId = 904, Hostile = true, NoRewards = true };
            burnTarget.Ignites.Add(Game.ProjectileWorldTime(player), 10, 10);
            player.Area.Monsters[903] = coldTarget;
            player.Area.Monsters[904] = burnTarget;
            fireInc = 0;
            await Game.AreaSkillHit(player, immolateSkill, immolateGem, (100, 100), (106, 100), immediate: true, targetId: 903);
            await Game.AreaSkillHit(player, immolateSkill, immolateGem, (100, 100), (106, 100), immediate: true, targetId: 904);
            long baseImmolateDelta = (long)(burnTarget.MaxLife - burnTarget.Life) - (long)(coldTarget.MaxLife - coldTarget.Life);
            Assert.True(baseImmolateDelta > 0);
            coldTarget.Life = coldTarget.MaxLife;
            burnTarget.Life = burnTarget.MaxLife;
            fireInc = 200; // +200% increased fire damage -> Immolate contribution should scale ~3x (not flat!).
            await Game.AreaSkillHit(player, immolateSkill, immolateGem, (100, 100), (106, 100), immediate: true, targetId: 903);
            await Game.AreaSkillHit(player, immolateSkill, immolateGem, (100, 100), (106, 100), immediate: true, targetId: 904);
            long scaledImmolateDelta = (long)(burnTarget.MaxLife - burnTarget.Life) - (long)(coldTarget.MaxLife - coldTarget.Life);
            Assert.True(scaledImmolateDelta > baseImmolateDelta * 2.2,
                $"Expected Immolate fire damage to scale with +200% increased fire damage (base={baseImmolateDelta}, scaled={scaledImmolateDelta}).");
            fireInc = 0;

            // 4. Awakened +1 <type> Skill Gem Level checks GemTags (Cold / Elemental).
            ushort EquipByBase(string activeName, int activeLevel, string supportName, int supportLevel)
            {
                Item GemItem(string name, int lvl)
                {
                    var type = Program.Items.Find(name)!;
                    return ItemCatalog.Create(type) with { GemExperience = Program.Items.Gem(type)!.ExperienceFor(lvl) };
                }
                uint weaponId = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).Single().Id;
                Game.ItemsOf(player).Change(PlayerInventories.Weapon1, weaponId, item => item with
                {
                    Sockets = [new(SocketColour.White, GemItem(activeName, activeLevel)), new(SocketColour.White, GemItem(supportName, supportLevel))],
                    Links = [2],
                });
                return Assert.Single(Game.GemSkillEffects(player)).Id;
            }
            ushort coldWithAwakenedCold = EquipByBase("Glacial Hammer", 1, "Awakened Added Cold Damage Support", 5);
            Assert.Equal(2, Game.SupportedSkill(player, coldWithAwakenedCold).Level);
            ushort physWithAwakenedCold = EquipByBase("Heavy Strike", 1, "Awakened Added Cold Damage Support", 5);
            Assert.Equal(1, Game.SupportedSkill(player, physWithAwakenedCold).Level);
            ushort fireWithAwakenedFocus = EquipByBase("Fireball", 1, "Awakened Elemental Focus Support", 5);
            Assert.Equal(2, Game.SupportedSkill(player, fireWithAwakenedFocus).Level);
            ushort physWithAwakenedFocus = EquipByBase("Heavy Strike", 1, "Awakened Elemental Focus Support", 5);
            Assert.Equal(1, Game.SupportedSkill(player, physWithAwakenedFocus).Level);

            // 5. Arrow Nova less-damage multiplier applies only to Projectile skills.
            var rainStat = new[] { (Stat.SupportRainProjectileDamagePlusPctFinal, -30) };
            Assert.Equal(0.70, GemSupportDamage.Multipliers(DamageTypeHistory.Physical, rainStat, new HashSet<int> { 0, 2 }).GeneralOrPhysical, 6);
            Assert.Equal(1.0, GemSupportDamage.Multipliers(DamageTypeHistory.Physical, rainStat, new HashSet<int> { 0, 19 }).GeneralOrPhysical, 6);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public void Cooldown_modifiers_alternate_ailment_threshold_and_knockback_on_crit_apply()
    {
        var skills = Program.Skills;
        int dashEffect = skills.EffectRow("Dash");
        int frostblinkEffect = skills.EffectRow("Frostblink");
        int fireballEffect = skills.EffectRow("Fireball");
        var empty = new Dictionary<uint, int>();

        // 1. SingleUseCooldown.ForSkill properly computes override/modifier/uses/final CDR instead of returning null.
        var fourSec = SingleUseCooldown.ForSkill(skills, Program.Stats, fireballEffect, 1, empty,
            new Dictionary<uint, int> { [Stat.SkillCooldownIs4Seconds] = 1 });
        Assert.NotNull(fourSec);
        Assert.Equal(4000, fourSec!.Value.BaseMilliseconds);
        Assert.Equal(1, fourSec.Value.Uses);

        var overridden = SingleUseCooldown.ForSkill(skills, Program.Stats, frostblinkEffect, 1,
            new Dictionary<uint, int>
            {
                [Stat.SkillCooldownTimeOverrideMs] = 2000,
                [Stat.VirtualCooldownModifierMs] = 500,
                [Stat.BaseAddedCooldownCount] = 1,
                [Stat.SupportDoubleNumberOfCooldownUses] = 1,
                [Stat.VirtualCooldownSpeedPlusPct] = 50,
                [Stat.BaseCooldownSpeedPlusPctFinal] = -20,
            }, empty);
        Assert.NotNull(overridden);
        Assert.Equal(2500, overridden!.Value.BaseMilliseconds);
        Assert.Equal(4, overridden.Value.Uses); // (1 native + 1 base added) * 2
        Assert.Equal(20, overridden.Value.RecoveryPercent); // 1.5 * 0.8 = 1.2 => +20%

        var dashExtra = SingleUseCooldown.ForSkill(skills, Program.Stats, dashEffect, 1,
            new Dictionary<uint, int> { [Stat.QuickDodgeAddedCooldownCount] = 1 }, empty);
        Assert.NotNull(dashExtra);
        Assert.Equal(skills.CooldownUses(dashEffect, 1) + 1, dashExtra!.Value.Uses);

        // 2. Alternate ailments use Monsters.AilmentThreshold instead of raw MaxLife.
        var bossVariety = new MonsterCatalog.Variety(0, "TestBoss", "TestBoss", "TestBoss", null, null,
            LifeMultiplier: 7200) { AilmentThreshold = 3000 };
        var boss = new SpawnedMonster("boss", new(105, 100, 0), 0, 0, 100_000)
        {
            Variety = bossVariety,
            Level = 80,
            Hostile = true,
        };
        var plain = new SpawnedMonster("plain", new(105, 100, 0), 0, 0, 100_000) { Hostile = true };
        var fireHit = DamagePacket.Of(DamageType.Fire, 5_000, 5_000);
        int AlwaysScorch(uint key) => key == Stat.VirtualAlwaysInflictScorch ? 1 : 0;
        var bossAdded = Game.AlternateAilmentsOnHitLocked(boss, fireHit, critical: false, now: 1, AlwaysScorch, new Random(1));
        var plainAdded = Game.AlternateAilmentsOnHitLocked(plain, fireHit, critical: false, now: 1, AlwaysScorch, new Random(1));
        Assert.Single(bossAdded);
        Assert.Single(plainAdded);
        Assert.True(bossAdded[0].Instance.Magnitude > plainAdded[0].Instance.Magnitude,
            $"Boss reduced AilmentThreshold should produce stronger Scorch ({bossAdded[0].Instance.Magnitude} vs {plainAdded[0].Instance.Magnitude}).");

        // 3. Knockback on Crit (Global, Bow, Staff, Wand).
        bool KnockedBack(bool crit, bool spell, Dictionary<uint, int> playerStats)
        {
            var player = new Player(new(1, "kb", 300, 300, 100, 100, (_, _) => true, []), 1, 1);
            player.Walk.Teleport(100, 100, 1);
            var target = new SpawnedMonster("target", new(105, 100, 0), 0, 0, 100_000) { Hostile = true };
            player.Area.Monsters[901] = target;
            Game.AilmentsOnHitLocked(player, target, DamagePacket.Of(DamageType.Physical, 100, 100), spell: spell,
                critical: crit, criticalMultiplier: 150, playerStats: playerStats, skill: null, now: 1, random: new Random(1));
            return target.KnockbackPending is not null;
        }

        Assert.True(KnockedBack(crit: true, spell: true, new() { [Stat.GlobalKnockbackOnCrit] = 1 }));
        Assert.False(KnockedBack(crit: false, spell: true, new() { [Stat.GlobalKnockbackOnCrit] = 1 }));
        Assert.True(KnockedBack(crit: true, spell: false, new() { [Stat.KnockbackOnCritWithBow] = 1, [Stat.MainHandWeaponType] = WeaponTypeStats.Bow }));
        Assert.False(KnockedBack(crit: true, spell: false, new() { [Stat.KnockbackOnCritWithBow] = 1, [Stat.MainHandWeaponType] = 11 }));
        Assert.True(KnockedBack(crit: true, spell: false, new() { [Stat.KnockbackOnCritWithStaff] = 1, [Stat.MainHandWeaponType] = 11 }));
        Assert.False(KnockedBack(crit: true, spell: false, new() { [Stat.KnockbackOnCritWithStaff] = 1, [Stat.MainHandWeaponType] = WeaponTypeStats.Bow }));
        Assert.True(KnockedBack(crit: true, spell: false, new() { [Stat.KnockbackOnCritWithWand] = 1, [Stat.MainHandWeaponType] = 6 }));
        Assert.False(KnockedBack(crit: true, spell: false, new() { [Stat.KnockbackOnCritWithWand] = 1, [Stat.MainHandWeaponType] = WeaponTypeStats.Bow }));
    }
}
