using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class StatEngineL1ReflectAilmentTests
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

    static Item ModItem(string baseName, ItemRarity rarity, params (string ModId, int[] Values)[] mods)
    {
        var item = ItemCatalog.Create(Program.Items.Find(baseName)!);
        var built = new List<ItemMod>(item.Mods);
        foreach (var (modId, values) in mods)
        {
            var def = Assert.IsType<ModCatalog.Mod>(Program.Items.Mods.ById(modId));
            built.Add(new(ModSection.Explicit, def.Hash, values));
        }
        return item with { Rarity = rarity, Identified = true, Mods = built };
    }

    static async Task Drain(Game.ProjectileSession session)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
        await done.Task;
    }

    void Ailment_avoidance_transfers_cursed_enemy_immunity_and_unaffected_by_damaging_ailments()
    {
        // Verify Stormshroud + Ancestral Vision live application (both ordinary and alternate Scorch/Brittle) + Doedre's Tongue + Shadowed Blood.
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var prevContext = Game.AreaUpdateContext.Value;
        player.ProjectileRuntime = f.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);

        var overrides = new Dictionary<uint, int>();
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        try
        {
            overrides[Stat.BaseMaximumLife] = 10_000;
            overrides[Stat.CannotEvade] = 1;
            overrides[Stat.BaseFireDamageResistancePct] = -50; // ensure ignite/scorch thresholds easily met
            overrides[Stat.BaseColdDamageResistancePct] = -50;
            overrides[Stat.BaseLightningDamageResistancePct] = -50;
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.Pools.Life;

            // Both client aliases report the same capped suppression. Transfer the uncapped equipment value once.
            overrides[Stat.BaseSpellSuppressionChancePct] = 120;
            overrides[Stat.SpellSuppressionChanceModifiersApplyToAvoidAllElementalAilmentsAtPctValue] = 50;
            Game.RecomputePoolsAndSpeed(player);
            var vision = Game.CharacterPlayerStats(player);
            Assert.Equal(100, vision[Stat.BaseSpellSuppressionChancePct]);
            Assert.Equal(100, vision[Stat.SpellSuppressionChancePct]);
            Assert.Equal(60, vision[Stat.AvoidFreezePct]);
            Assert.Equal(60, vision[Stat.AvoidAllElementalStatusPct]);

            // Stormshroud transfers only shock-specific avoidance. The existing shock row already includes it.
            overrides[Stat.HasAvoidShockAsAvoidAllElementalAilments] = 1;
            overrides[Stat.BaseAvoidShockPct] = 50;
            overrides[Stat.BaseSpellSuppressionChancePct] = 100;
            Game.RecomputePoolsAndSpeed(player);
            var combined = Game.CharacterPlayerStats(player);
            Assert.Equal(100, combined[Stat.AvoidShockPct]);
            Assert.Equal(100, combined[Stat.AvoidIgnitePct]);
            Assert.Equal(100, combined[Stat.AvoidAllElementalStatusPct]);

            var elemPacket = DamagePacket.Of(DamageType.Fire, 1200, 1200)
                .Add(DamageType.Cold, new(1200, 1200))
                .Add(DamageType.Lightning, new(1200, 1200));
            var mob = new SpawnedMonster("ailment-mob", new(102, 100, 0), 0, 0, 10_000)
            {
                Hostile = true,
                Mods = new([], [], new(new Dictionary<uint, int>
                {
                    [Stat.AlwaysIgnite] = 1,
                    [Stat.AlwaysFreeze] = 1,
                    [Stat.AlwaysShock] = 1,
                    [Stat.ChanceToScorchPct] = 100,
                    [Stat.ChanceToInflictFrostburnPct] = 100,
                })),
            };
            player.Area.Monsters[950] = mob;
            var allElemAttack = new MonsterAttack(1, 1.0, 20, elemPacket) { Ailments = new(100, 100, 100, 0, 0, 0) };
            var outcome = Game.CommitMonsterHitLocked(player, 950, mob, allElemAttack, clock.At, (102, 100), (100, 100), checkRange: false);
            Assert.NotNull(outcome);
            Assert.False(player.ElementalAilments.HasEffects);
            Assert.Equal(0, player.RuleAilments.Magnitude((int)Game.AlternateKind.Scorch, clock.At));
            Assert.Equal(0, player.RuleAilments.Magnitude((int)Game.AlternateKind.Brittle, clock.At));

            // Remove avoidance transfers; test CannotReceiveElementalAilmentsFromCursedEnemies (Doedre's Tongue).
            overrides.Remove(Stat.BaseAvoidShockPct);
            overrides.Remove(Stat.HasAvoidShockAsAvoidAllElementalAilments);
            overrides.Remove(Stat.BaseSpellSuppressionChancePct);
            overrides.Remove(Stat.SpellSuppressionChanceModifiersApplyToAvoidAllElementalAilmentsAtPctValue);
            overrides[Stat.CannotReceiveElementalAilmentsFromCursedEnemies] = 1;
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.PlayerMaxLife;

            // Uncursed monster still inflicts ignite/shock/freeze/scorch.
            Game.CommitMonsterHitLocked(player, 950, mob, allElemAttack, clock.At + 0.2, (102, 100), (100, 100), checkRange: false);
            Assert.True(player.ElementalAilments.Snapshot(clock.At + 0.2).Ignite);
            Assert.True(player.ElementalAilments.Snapshot(clock.At + 0.2).Shock > 0);
            player.ElementalAilments.Clear();
            player.RuleAilments.RemoveActive((int)Game.AlternateKind.Scorch, clock.At + 0.2);
            player.RuleAilments.RemoveActive((int)Game.AlternateKind.Brittle, clock.At + 0.2);

            // Cursed monster cannot inflict ordinary or alternate elemental ailments.
            mob.Curses.Put(new(player.Id, "Vulnerability", 0, 79, 1, clock.At, clock.At + 10, false, false, new Dictionary<uint, int>()), 1);
            player.PlayerLife = player.PlayerMaxLife;
            Game.CommitMonsterHitLocked(player, 950, mob, allElemAttack, clock.At + 0.3, (102, 100), (100, 100), checkRange: false);
            Assert.False(player.ElementalAilments.HasEffects);
            Assert.Equal(0, player.RuleAilments.Magnitude((int)Game.AlternateKind.Scorch, clock.At + 0.3));
            Assert.Equal(0, player.RuleAilments.Magnitude((int)Game.AlternateKind.Brittle, clock.At + 0.3));

            // 3. UnaffectedByDamagingAilments (Shadowed Blood): Ignite + Bleed + Poison states remain active, 0 damage/no death.
            overrides.Clear();
            overrides[Stat.BaseMaximumLife] = 1000;
            overrides[Stat.UnaffectedByDamagingAilments] = 1;
            Game.RecomputePoolsAndSpeed(player);
            player.ElementalAilments.Clear();
            player.IncomingAilments.Clear();
            player.PlayerLife = 1; // lethal check: must survive at 1 HP

            var igniteSettings = new PlayerElementalAilments.HitSettings(100, 0, 0, 0, 0, 0);
            var igniteStats = Game.CharacterPlayerStats(player);
            Game.ApplyPlayerAilmentsLocked(player, DamagePacket.Of(DamageType.Fire, 500, 500),
                DamagePacket.Of(DamageType.Fire, 500, 500), false, false, clock.At + 1.0, igniteStats, igniteSettings);
            player.IncomingAilments.ApplyBleed(clock.At + 1.0, 200, 4.0, 950);
            player.IncomingAilments.ApplyPoison(clock.At + 1.0, 200, 4.0, 950);
            Assert.True(player.ElementalAilments.Snapshot(clock.At + 1.0).Ignite);
            Assert.True(player.IncomingAilments.Bleeding(clock.At + 1.0));
            Assert.Equal(1, player.IncomingAilments.PoisonStacks(clock.At + 1.0));

            int dealtProtected = Game.AdvancePlayerAilmentsLocked(player, clock.At + 1.0, clock.At + 2.0, igniteStats);
            Assert.Equal(0, dealtProtected);
            Assert.Equal(1u, player.PlayerLife);
            Assert.True(player.ElementalAilments.Snapshot(clock.At + 2.0).Ignite);
            Assert.True(player.IncomingAilments.Bleeding(clock.At + 2.0));
            Assert.Equal(1, player.IncomingAilments.PoisonStacks(clock.At + 2.0));

            // Removing UnaffectedByDamagingAilments deals lethal DoT damage immediately on advance.
            overrides.Remove(Stat.UnaffectedByDamagingAilments);
            var unprotectedStats = Game.CharacterPlayerStats(player);
            Game.AdvancePlayerAilmentsLocked(player, clock.At + 2.0, clock.At + 3.0, unprotectedStats);
            Assert.Equal(0u, player.PlayerLife);
        }
        finally
        {
            Game.AreaUpdateContext.Value = prevContext;
        }
    }

    [Fact]
    public async Task Reflect_mitigation_punishment_rings_flask_and_melee_thorns_work_end_to_end()
    {
        Ailment_avoidance_transfers_cursed_enemy_immunity_and_unaffected_by_damaging_ailments();
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var prevContext = Game.AreaUpdateContext.Value;
        player.ProjectileRuntime = f.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);

        var overrides = new Dictionary<uint, int>();
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        try
        {
            var items = Game.ItemsOf(player);
            overrides[Stat.BaseMaximumLife] = 10_000;
            overrides[Stat.GlobalAlwaysHit] = 1;
            overrides[Stat.CannotEvade] = 1;
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.Pools.Life;

            // 1. Table-driven reflect mitigation reduction % (Balance of Terror Punishment 10s, Masteries, Watcher's Eye, Sibyl's Lament, Cinderswallow Urn).
            var sibylLeft = ModItem("Coral Ring", ItemRarity.Unique, ("LeftRingSlotElementalReflectDamageTakenUniqueRing10", [-100]));
            var sibylRight = ModItem("Coral Ring", ItemRarity.Unique, ("RightRingSlotPhysicalReflectDamageTakenUniqueRing10", [-100]));
            var cinderswallow = ModItem("Silver Flask", ItemRarity.Unique, ("JunMasterVeiledLocalFlaskReducedReflectDuringEffect", [-80])) with { Charges = 60 };
            foreach (var old in items.Items(PlayerInventories.Flask).ToArray()) items.Remove(PlayerInventories.Flask, old.Id);
            items.Add(PlayerInventories.Flask, 0, 0, cinderswallow);

            // Mastery / Watcher's Eye physical & elemental reflect reduction
            overrides[Stat.PctOfYourPhysicalDamageCannotBeReflected] = 60;
            overrides[Stat.PctOfYourElementalDamageCannotBeReflected] = 75;
            Assert.Equal(60, Game.PlayerReflectReductionPct(player, DamageType.Physical, Game.CharacterPlayerStats(player), clock.At));
            Assert.Equal(75, Game.PlayerReflectReductionPct(player, DamageType.Fire, Game.CharacterPlayerStats(player), clock.At));

            // Sibyl's Lament Left Ring -> Elemental 100%, Right Ring -> Physical 100%
            overrides.Clear();
            overrides[Stat.BaseMaximumLife] = 10_000;
            overrides[Stat.GlobalAlwaysHit] = 1;
            overrides[Stat.CannotEvade] = 1;
            var leftEntry = items.Put(PlayerInventories.Ring1, new(501, 0, 0, sibylLeft));
            var rightEntry = items.Put(PlayerInventories.Ring2, new(502, 0, 0, sibylRight));
            Assert.Equal(100, Game.PlayerReflectReductionPct(player, DamageType.Cold, Game.CharacterPlayerStats(player), clock.At));
            Assert.Equal(100, Game.PlayerReflectReductionPct(player, DamageType.Physical, Game.CharacterPlayerStats(player), clock.At));
            items.Remove(PlayerInventories.Ring1, leftEntry.Id);
            items.Remove(PlayerInventories.Ring2, rightEntry.Id);

            // Cinderswallow Urn active flask -> 80% reflect reduction during effect
            await Game.UseFlask(player, 0);
            Assert.Equal(80, Game.PlayerReflectReductionPct(player, DamageType.Physical, Game.CharacterPlayerStats(player), clock.At));
            Assert.Equal(80, Game.PlayerReflectReductionPct(player, DamageType.Lightning, Game.CharacterPlayerStats(player), clock.At));
            player.UtilityFlaskEffects.End(clock.At + 100, all: true, out _);

            // Balance of Terror Punishment 10s + live Combat.cs hit against Rare monster with PhysicalThornsBaseDamage
            f.Equip(("Heavy Strike", 1));
            var heavyId = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "HeavyStrike").Id;
            var rareMob = new SpawnedMonster("reflect-rare", new(104, 100, 0), 0, 0, 100_000)
            {
                Hostile = true,
                Rarity = MonsterRarity.Rare,
                Mods = new([], [], new(new Dictionary<uint, int> { [Stat.PhysicalThornsBaseDamage] = 500 })),
            };
            player.Area.Monsters[960] = rareMob;

            // Unmitigated rare thorns hit takes 500 damage.
            player.PlayerLife = player.PlayerMaxLife;
            player.NextAttackAt = 0;
            uint targetBefore = rareMob.Life;
            Assert.True(await Game.CastGemSkill(player, heavyId, (100, 100), (104, 100), 960));
            while (rareMob.Life == targetBefore && clock.At < 20)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            Assert.Equal(player.PlayerMaxLife - 500u, player.PlayerLife);

            // Cast Punishment + Balance of Terror jewel stat -> 0 reflected damage for 10s; expires after 10s.
            overrides[Stat.ImmuneToReflectDamageIfCastPunishmentInPast10Seconds] = 1;
            Game.RecordCompletedCurseCast(player, "Punishment", clock.At);
            clock.At += 0.2;
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Drain(f.Session);
            player.PlayerLife = player.PlayerMaxLife;
            player.NextAttackAt = 0;
            targetBefore = rareMob.Life;
            Assert.True(await Game.CastGemSkill(player, heavyId, (100, 100), (104, 100), 960));
            while (rareMob.Life == targetBefore && clock.At < 25)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            Assert.Equal(player.PlayerMaxLife, player.PlayerLife);

            // After 10s window expires, reflect damage applies again.
            clock.At += 11.0;
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Drain(f.Session);
            player.PlayerLife = player.PlayerMaxLife;
            player.NextAttackAt = 0;
            targetBefore = rareMob.Life;
            Assert.True(await Game.CastGemSkill(player, heavyId, (100, 100), (104, 100), 960));
            while (rareMob.Life == targetBefore && clock.At < 40)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            Assert.Equal(player.PlayerMaxLife - 500u, player.PlayerLife);
            overrides.Remove(Stat.ImmuneToReflectDamageIfCastPunishmentInPast10Seconds);

            // Map Thorns can be evaded: with +100% evade chance and a fresh entropy counter the Thorns packet is dropped.
            overrides.Remove(Stat.CannotEvade);
            overrides[Stat.ChanceToEvadeAttacksPct] = 100;
            player.EvasionEntropy = 0;
            player.LastEvasionAt = clock.At;
            player.PlayerLife = player.PlayerMaxLife;
            player.NextAttackAt = 0;
            targetBefore = rareMob.Life;
            Assert.True(await Game.CastGemSkill(player, heavyId, (100, 100), (104, 100), 960));
            while (rareMob.Life == targetBefore && clock.At < 60)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            Assert.Equal(player.PlayerMaxLife, player.PlayerLife);
            Assert.NotEqual(0, player.EvasionEntropy); // the evade roll ran
            overrides.Remove(Stat.ChanceToEvadeAttacksPct);
            overrides[Stat.CannotEvade] = 1;

            // Percentage reflect on the map and its normal monster stacks without either rare-only thorns buff.
            player.Area.Monsters.Remove(960);
            var area = new MapDevice.MapArea(player.Layout.Hash, "MapWorldsStrand", "Strand", 1);
            var map = new MapMods(new Dictionary<uint, int> { [Stat.MapMonstersReflectPctPhysicalDamage] = 20 });
            player.Instance.OpenedWith(new MapDevice.Run(player.Character.Name!, area, map));
            var reflector = new SpawnedMonster("projectile-reflect", new(125, 100, 0), 0, 0, 100_000)
            {
                Hostile = true,
                Mods = new([], [], new(new Dictionary<uint, int> { [Stat.MapMonstersReflectPctPhysicalDamage] = 30 })),
            };
            player.Area.Monsters[961] = reflector;
            player.Area.Grid.Set(new(961), (125, 100));
            overrides[Stat.MinimumPhysicalDamageToReflectToSelfOnAttack] = 80;
            var shot = new ProjectileOffense(DamagePacket.Of(DamageType.Physical, 100, 100),
                Spell: false, Accuracy: 1000, CriticalChance: 0, CriticalMultiplier: 150, Label: "reflect")
            {
                AlwaysHits = true, WeaponAttack = true,
            };
            var projectile = new ProjectileProfile("reflect") { Speed = 120, Range = 60, Radius = 2, Lifetime = ProjectileRuntime.Time(1) };
            async Task CheckProjectile(ProjectileOffense offense, uint expectedLoss)
            {
                player.PlayerLife = player.PlayerMaxLife;
                uint before = reflector.Life;
                f.Session.Runtime.Release(new ProjectileUse(projectile, new(player.Id), new(player.Id), 1, new(100, 100), new(125, 100))
                    { Seed = 1, Payload = offense });
                for (int i = 0; i < 60 && reflector.Life == before; i++)
                {
                    clock.At += 0.02;
                    f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                    await Drain(f.Session);
                }
                Assert.Equal(before - 100u, reflector.Life);
                Assert.Equal(player.PlayerMaxLife - expectedLoss, player.PlayerLife);
            }
            await CheckProjectile(shot, 130); // A weapon attack returns 50 from the monster and 80 from the item.
            await CheckProjectile(shot with { Spell = true, WeaponAttack = false }, 50);
            await CheckProjectile(shot with { FromTotem = true }, 0);
            await CheckProjectile(shot with { FromTrapOrMine = true }, 0);
            await CheckProjectile(shot with { Mirage = true }, 0);
            overrides[Stat.PctOfYourPhysicalDamageCannotBeReflected] = 50;
            await CheckProjectile(shot, 65);
            overrides[Stat.PctOfYourPhysicalDamageCannotBeReflected] = 100;
            await CheckProjectile(shot, 0);

            // 2. Table-driven melee attacker thorns (*_damage_to_return_to_melee_attacker) vs melee & ranged monster attacks.
            var thornsCases = new (uint StatId, uint? MaxStatId, int Amount)[]
            {
                (Stat.PhysicalDamageToReturnToMeleeAttacker, null, 120),
                (Stat.FireDamageToReturnToMeleeAttacker, null, 100),
                (Stat.ColdDamageToReturnToMeleeAttacker, null, 90),
                (Stat.LightningDamageToReturnToMeleeAttacker, null, 80),
                (Stat.ChaosDamageToReturnToMeleeAttacker, null, 60),
                (Stat.MinimumPhysicalDamageToReturnToMeleeAttacker, Stat.MaximumPhysicalDamageToReturnToMeleeAttacker, 110),
                (Stat.MinimumLightningDamageToReturnToMeleeAttacker, Stat.MaximumLightningDamageToReturnToMeleeAttacker, 70),
            };
            var meleeAttack = new MonsterAttack(1, 1.0, 20, DamagePacket.Of(DamageType.Physical, 10, 10));
            var rangedAttack = meleeAttack with { Ranged = true };
            foreach (var t in thornsCases)
            {
                overrides.Clear();
                overrides[Stat.BaseMaximumLife] = 10_000;
                overrides[Stat.CannotEvade] = 1;
                overrides[t.StatId] = t.Amount;
                if (t.MaxStatId is uint maxStat) overrides[maxStat] = t.Amount;
                Game.RecomputePoolsAndSpeed(player);
                player.PlayerLife = player.PlayerMaxLife;

                var attacker = new SpawnedMonster("thorns-mob", new(102, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
                player.Area.Monsters[970] = attacker;

                // Ranged hit must NOT trigger melee thorns.
                Game.CommitMonsterHitLocked(player, 970, attacker, rangedAttack, clock.At + 1, (102, 100), (100, 100), checkRange: false);
                Assert.Equal(1000u, attacker.Life);

                // Melee hit MUST return exact thorns damage to attacker.
                Game.CommitMonsterHitLocked(player, 970, attacker, meleeAttack, clock.At + 2, (102, 100), (100, 100), checkRange: false);
                Assert.Equal((uint)(1000 - t.Amount), attacker.Life);
            }
        }
        finally
        {
            Game.AreaUpdateContext.Value = prevContext;
        }
    }
}
