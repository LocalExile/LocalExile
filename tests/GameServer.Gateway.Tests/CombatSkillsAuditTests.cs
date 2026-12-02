using GameServer.Core.Accounts;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class CombatSkillsAuditTests
{
    [Fact]
    public async Task Dark_Effigy_takes_enemy_hazard_hits_and_transfers_beam_hits_back_to_the_player()
    {
        var clock = new StepClock();
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        player.Character.DescendancyRow = 2;
        player.Character.DescendancyNodes = [45727];
        player.MarkStatsDirty(StatInput.Passives);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            var skill = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "SummonDarkEffigy");
            Assert.True(Game.TryBeginSkillCooldownUse(player, skill.Id, skill.Effect, Game.CooldownForSkill(player, skill.Id),
                instant: false, () => { }, out var ticket));
            Assert.True(await Game.CastGemSkill(player, skill.Id, (100, 100), (120, 100), cooldownUse: ticket));
            var effigy = Assert.Single(player.Area.Monsters.Values);
            uint life = player.PlayerLife, effigyLife = effigy.Life;
            // The caster is outside the beam's 120-cell reach. Only the effigy stands in its path.
            var enemy = new SpawnedMonster("Piety", new(232, 100, 0), 0, 0, 1000) { ObjectId = 901, Hostile = true };
            player.Area.Monsters[901] = enemy;
            var beam = new MonsterAttack(0, 1, 120, DamagePacket.Of(DamageType.Physical, 10, 10)) { Secondary = true };
            await Game.RunPietyBeam(player, 901, enemy, beam, enemy.ActionGeneration, 1, clock.At, .3,
                (232, 100), (120, 100));
            Assert.Equal(life - 20u, player.PlayerLife);
            Assert.Equal(effigyLife, effigy.Life);

            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 100, block: false, spell: true, suppress: false, out var hit));
            Assert.True(hit.Damage > 0);
            Assert.Equal(life - 20u, player.PlayerLife);
            Assert.Equal(effigyLife - (uint)hit.Damage, effigy.Life);
            Assert.Equal(100, Game.DamagePlayerHitTyped(player, 100, 0, 0, clock.At, new Dictionary<uint, int>(),
                DamagePacket.Of(DamageType.Physical, 100, 100)));
            Assert.Equal(effigyLife - (uint)hit.Damage, effigy.Life);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    [Fact]
    public async Task Flicker_Strike_is_single_target_caps_on_hit_frenzy_per_use_gates_targeted_clicks_and_splashes_overlap()
    {
        var clock = new StepClock();
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        // Sight wall at x == 115 blocks splash LOS to monsters beyond it.
        player.Use(new(1, "combat-skills-audit", 300, 300, 100, 100, (x, _) => x != 115, []) { Sight = (x, _) => x == 115 ? 0 : 2 });
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = f.Session;
        f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

        var items = Game.ItemsOf(player);
        var host = Assert.Single(items.Items(PlayerInventories.Weapon1));
        items.Change(PlayerInventories.Weapon1, host.Id, _ => ItemCatalog.Create(Program.Items.Find("Rusted Sword")!));

        int extraStrikes = 0;
        int splashEnabled = 0;
        int frenzyOnHitPct = 0;
        using var sources = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, player))
            {
                values[Stat.GlobalAlwaysHit] = 1;
                values[Stat.GlobalCannotCrit] = 1;
                values[Stat.AttackMinimumAddedPhysicalDamage] = values[Stat.AttackMaximumAddedPhysicalDamage] = 500;
                if (extraStrikes > 0) values[Stat.MeleeAttackNumberOfSpiritStrikes] = extraStrikes;
                if (splashEnabled > 0) values[Stat.MeleeSplash] = 1;
                if (frenzyOnHitPct > 0) values[Stat.AddFrenzyChargeOnSkillHitPct] = frenzyOnHitPct;
            }
            return values;
        });

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            SpawnedMonster Monster(uint id, int x, int y = 100)
            {
                var m = new SpawnedMonster("target", new(x, y, 0), 0, 0, 1_000_000)
                {
                    ObjectId = id,
                    Hostile = true,
                    NoRewards = true,
                };
                player.Area.Monsters[id] = m;
                player.Area.Grid.Set(new(id), (x, y));
                return m;
            }

            void Advance(double seconds)
            {
                double until = clock.At + seconds;
                while (clock.At < until)
                {
                    clock.At += 0.025;
                    f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                }
            }

            ushort flicker = Assert.Single(f.Equip(("Flicker Strike", 1)));
            int flickerEffect = Game.GemSkillEffects(player).Single(g => g.Id == flicker).Effect;

            async Task CastFlicker(uint targetId, (int X, int Y) landing, (int X, int Y) targetAt, ushort seq)
            {
                player.Walk.Teleport(landing.X, landing.Y, clock.At);
                Assert.True(Game.TryBeginSkillCooldownUse(player, flicker, flickerEffect,
                    Game.CooldownForSkill(player, flicker), false, () => { }, out var ticket, requestedAt: clock.At));
                Assert.True(await Game.CastGemSkill(player, flicker, landing, targetAt, targetId: targetId,
                    sequence: seq, cooldownUse: ticket));
                Advance(1.0);
            }

            // 1. Base Flicker Strike is strictly single-target (does NOT AoE an adjacent monster 3 cells away).
            var primary = Monster(901, 104);
            var adjacent = Monster(902, 107);
            await CastFlicker(901, (104, 100), (104, 100), 1);
            uint singleHitDamage = primary.MaxLife - primary.Life;
            Assert.True(singleHitDamage > 0, "Flicker Strike should hit its primary target.");
            Assert.Equal(adjacent.MaxLife, adjacent.Life);

            // 2. Targeted Flicker Strike clicks (CastOn) respect AttackReady and refuse early re-casts.
            Advance(2.5); // cooldown ready, but AttackReady is NOT ready
            player.NextAttackAt = clock.At + 5.0;
            player.Walk.Teleport(100, 100, clock.At);
            var farTarget = Monster(903, 120);
            await Game.CastOn(player, new InstanceTransfer.UseSkillOnObject(903, flicker, 2, 0), farTarget, clock.At);
            Assert.Equal((100, 100), player.Walk.Position(clock.At));
            Assert.Equal(farTarget.MaxLife, farTarget.Life);

            // 3. Melee Splash respects MeleeArcSight LOS (blocked by sight wall at x == 115).
            player.Area.Monsters.Clear();
            player.NextAttackAt = clock.At;
            splashEnabled = 1;
            var losPrimary = Monster(905, 106, 100);
            var losVisible = Monster(906, 112, 100);   // dist 6 from losPrimary, clear LOS
            var behindWall = Monster(907, 117, 100);   // dist 11 from losPrimary (<= 14 + 2), blocked by wall at x == 115
            await CastFlicker(905, (106, 100), (106, 100), 3);
            Assert.True(losPrimary.Life < losPrimary.MaxLife);
            Assert.True(losVisible.Life < losVisible.MaxLife);
            Assert.Equal(behindWall.MaxLife, behindWall.Life);

            // 4. Tribal Fury / Melee Splash + Ancestral Call: distinct strike splashes CAN overlap onto the same enemy,
            //    and add_frenzy_charge_on_skill_hit_% grants at most 1 charge per use.
            Advance(2.5);
            // Drain and clear any charges from earlier Flicker uses so we measure ONLY this 6-hit swing.
            var chargeSession = Game.ChargesOf(player);
            var priorStats = Game.CharacterPlayerStats(player);
            chargeSession.Step(clock.At, priorStats.GetValueOrDefault, () => Game.WeaponProfileFor(player),
                alive: true, moving: false, inTown: false, new Random(1));
            chargeSession.Die();
            player.Area.Monsters.Clear();
            player.NextAttackAt = clock.At;
            extraStrikes = 1;
            frenzyOnHitPct = 100;

            var strikeA = Monster(911, 100, 100);       // primary strike target (landing at (100, 100))
            var strikeB = Monster(912, 111, 100);       // dist 11 from landing (> 9.95 -> Ancestral Call spirit target, <= 14+2 splash of A)
            var sharedVictim = Monster(913, 105, 100);  // dist 5 from A, dist 6 from B (takes BOTH A's splash and B's splash!)

            await CastFlicker(911, (100, 100), (100, 100), 4);

            uint dmgA = strikeA.MaxLife - strikeA.Life;
            uint dmgB = strikeB.MaxLife - strikeB.Life;
            uint dmgShared = sharedVictim.MaxLife - sharedVictim.Life;
            // A takes direct + B's splash, B takes spirit + A's splash, sharedVictim takes A's splash + B's splash:
            // ALL THREE targets receive 2 hits (~2x singleHitDamage)!
            Assert.InRange(dmgA, singleHitDamage * 180 / 100, singleHitDamage * 220 / 100);
            Assert.InRange(dmgB, singleHitDamage * 180 / 100, singleHitDamage * 220 / 100);
            Assert.InRange(dmgShared, singleHitDamage * 180 / 100, singleHitDamage * 220 / 100);

            // Step queued charge events: 100% add_frenzy_charge_on_skill_hit_% across 6 hits in one swing grants ONLY 1 Frenzy Charge.
            var stats = Game.CharacterPlayerStats(player);
            var step = chargeSession.Step(clock.At, stats.GetValueOrDefault, () => Game.WeaponProfileFor(player),
                alive: true, moving: false, inTown: false, new Random(1));
            Assert.Equal(1, chargeSession.State.Held(ChargeType.Frenzy));

            // Direct unit check for ChargeGains.Roll once-per-use gate on non-primary hit.
            var nonPrimary = new ChargeEvent.Hit(false, false, true, MonsterRarity.Normal, "FlickerStrike",
                stat => stat == Stat.AddFrenzyChargeOnSkillHitPct ? 100 : 0, Primary: false);
            Assert.Empty(ChargeGains.Roll(nonPrimary, _ => 0, default, new Random(1)));
            Assert.Empty(ChargeGains.Roll(nonPrimary, _ => 0, default, new Random(1), ChargeGains.LegacyRules(nonPrimary)));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public async Task Cleave_dual_wield_ailments_Assured_Strike_reach_and_Dash_cast_time_and_active_stun_immunity()
    {
        var clock = new StepClock();
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        player.Use(new(1, "combat-skills-audit-2", 300, 300, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = f.Session;
        f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

        int assuredStrike = 0;
        int bleedChance = 0;
        using var sources = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, player))
            {
                values[Stat.GlobalAlwaysHit] = 1;
                values[Stat.GlobalCannotCrit] = 1;
                if (assuredStrike > 0) values[Stat.MeleeRangePlusWhileAtLeast5EnemiesNearby] = assuredStrike;
                if (bleedChance > 0) values[Stat.BleedOnHitWithAttacksPct] = bleedChance;
            }
            return values;
        });

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            // 1. Cleave dual-wield ailments: 60% MH + 60% OH (NOT 100% MH only).
            var items = Game.ItemsOf(player);
            var mainHost = Assert.Single(items.Items(PlayerInventories.Weapon1));
            var weakMain = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!);
            items.Change(PlayerInventories.Weapon1, mainHost.Id, _ => weakMain);
            ushort cleave = Assert.Single(f.Equip(("Cleave", 1)));
            bleedChance = 100;

            var singleTarget = new SpawnedMonster("single", new(106, 100, 0), 0, 0, 1_000_000) { ObjectId = 801, Hostile = true, NoRewards = true };
            player.Area.Monsters[801] = singleTarget;
            player.Area.Grid.Set(new(801), (106, 100));
            Assert.True(await Game.CastGemSkill(player, cleave, (100, 100), (106, 100), targetId: 801));
            double singleBleedDps = singleTarget.Bleeds.PerSecond(clock.At);
            Assert.True(singleBleedDps > 0);

            // Equip an identical Rusted Sword in off-hand: merged 60% MH + 60% OH = 1.2x single MH bleed!
            var offSword = items.Add(PlayerInventories.Offhand1, 0, 0, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!));
            clock.At += 2.0;
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var dualTarget = new SpawnedMonster("dual", new(106, 100, 0), 0, 0, 1_000_000) { ObjectId = 802, Hostile = true, NoRewards = true };
            player.Area.Monsters.Clear();
            player.Area.Monsters[802] = dualTarget;
            player.Area.Grid.Set(new(802), (106, 100));
            Assert.True(await Game.CastGemSkill(player, cleave, (100, 100), (106, 100), targetId: 802));
            double dualBleedDps = dualTarget.Bleeds.PerSecond(clock.At);
            // Verify with a much stronger off-hand (Eternal Sword 41-68 vs Rusted Sword 4-9) so even min-vs-max roll is >= 2.5x.
            items.Remove(PlayerInventories.Offhand1, offSword.Id);
            items.Add(PlayerInventories.Offhand1, 0, 0, ItemCatalog.Create(Program.Items.Find("Eternal Sword")!));
            clock.At += 2.0;
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var strongOffTarget = new SpawnedMonster("strongOff", new(106, 100, 0), 0, 0, 1_000_000) { ObjectId = 803, Hostile = true, NoRewards = true };
            player.Area.Monsters.Clear();
            player.Area.Monsters[803] = strongOffTarget;
            player.Area.Grid.Set(new(803), (106, 100));
            Assert.True(await Game.CastGemSkill(player, cleave, (100, 100), (106, 100), targetId: 803));
            double strongOffBleedDps = strongOffTarget.Bleeds.PerSecond(clock.At);
            Assert.True(strongOffBleedDps > singleBleedDps * 2.5,
                $"Dual-wield Cleave bleed ({strongOffBleedDps:0.##}) should include 60% of Eternal Sword off-hand (single Rusted Sword was {singleBleedDps:0.##}).");
            Assert.True(dualBleedDps > 0);

            // 2. Assured Strike: melee_range_+_while_at_least_5_enemies_nearby adds +4 reach only when >=5 hostile enemies are within 60 cells.
            player.Area.Monsters.Clear();
            assuredStrike = 4;
            var weapon = Game.WeaponFor(player);
            int baseReach = Game.MeleeSkillReach(player, weapon, -1);
            for (uint i = 0; i < 4; i++)
                player.Area.Monsters[820 + i] = new SpawnedMonster("near", new(110 + (int)i, 100, 0), 0, 0, 1000) { Hostile = true };
            // 5th monster too far (70 cells > 60) does NOT activate Assured Strike.
            player.Area.Monsters[829] = new SpawnedMonster("far", new(170, 100, 0), 0, 0, 1000) { Hostile = true };
            Assert.Equal(baseReach, Game.MeleeSkillReach(player, weapon, -1));
            // 5th monster within 60 cells activates +4 melee strike range!
            player.Area.Monsters[824] = new SpawnedMonster("fifth", new(140, 100, 0), 0, 0, 1000) { Hostile = true };
            Assert.Equal(baseReach + 4, Game.MeleeSkillReach(player, weapon, -1));

            // 3. Dash: unmodified 150ms cast time, no permanent global stun immunity when merely socketed,
            //    and active stun/interrupt/knockback immunity ONLY during Dash's 150ms execution window.
            ushort dash = Assert.Single(f.Equip(("Dash", 1)));
            int dashEffect = Game.GemSkillEffects(player).Single(g => g.Id == dash).Effect;
            Assert.True(SpellCastTiming.IsCastTimeUnmodified(Program.Skills, dashEffect));
            Assert.Equal(150, SpellCastTiming.ForSkill(Program.Skills, dashEffect, increasedCastSpeed: 200)!.Value.DurationMilliseconds);
            Assert.Equal(150, SpellCastTiming.ForSkill(Program.Skills, dashEffect, increasedCastSpeed: -90)!.Value.DurationMilliseconds);

            // Merely having Dash socketed must NOT grant stun immunity.
            Assert.False(Game.ActiveSkillCannotBeStunned(player, clock.At));
            Assert.NotNull(Game.CommitPlayerHitRecoveryLocked(player, (int)player.PlayerMaxLife, clock.At));
            clock.At += 2.0;
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            // Actively executing Dash grants stun, interrupt, and knockback immunity for its 150ms cast window.
            Assert.True(Game.TryCommitDashUse(player, dash, dashEffect, (130, 100), out var receipt, clock.At));
            Assert.NotNull(receipt);
            Assert.True(Game.ActiveSkillCannotBeStunned(player, clock.At + 0.05));
            Assert.True(Game.ActiveSkillCannotBeInterrupted(player, clock.At + 0.05));
            Assert.True(Game.ActiveSkillCannotBeKnockedBack(player, clock.At + 0.05));
            Assert.Null(Game.CommitPlayerHitRecoveryLocked(player, (int)player.PlayerMaxLife, clock.At + 0.05));

            // After Dash's 150ms cast window ends, stun immunity expires and incoming hits can stun again.
            Assert.False(Game.ActiveSkillCannotBeStunned(player, clock.At + 0.20));
            Assert.NotNull(Game.CommitPlayerHitRecoveryLocked(player, (int)player.PlayerMaxLife, clock.At + 0.20));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    sealed class StepClock : IPlayerUpdateSchedule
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
