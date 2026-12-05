using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class EquipmentAndUniqueFlaskTests
{
    static Item ModItem(string baseName, ItemRarity rarity, params (string ModId, int[] Values)[] mods)
    {
        var item = ItemCatalog.Create(Program.Items.Find(baseName)!);
        var built = new List<ItemMod>(item.Mods);
        foreach (var (modId, values) in mods)
        {
            var def = Assert.IsType<ModCatalog.Mod>(Program.Items.Mods.ById(modId));
            built.Add(new(ModSection.Explicit, def.Hash, values));
        }
        return item with { Rarity = rarity, Mods = built };
    }

    [Fact]
    public async Task Unique_and_map_flasks_apply_wise_oak_without_wire_leak_and_scale_charges()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new CastClock { At = 10 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        var overrides = new Dictionary<uint, int>
        {
            [Stat.BaseFireDamageResistancePct] = 40,
            [Stat.BaseColdDamageResistancePct] = 20,
            [Stat.BaseLightningDamageResistancePct] = 0,
        };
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
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            var wiseOak = ModItem("Bismuth Flask", ItemRarity.Unique,
                ("FlaskElementalPenetrationOfHighestResistUnique__1", [8]),
                ("FlaskElementalDamageTakenOfLowestResistUnique__1", [-6])) with { Charges = 40 };
            items.Add(PlayerInventories.Flask, 0, 0, wiseOak);
            Game.RecomputePoolsAndSpeed(player);

            await Game.UseFlask(player, 0);

            var stats = Game.CharacterPlayerStats(player);
            Assert.Equal(8, stats.GetValueOrDefault(Stat.BaseReduceEnemyFireResistancePct));
            Assert.Equal(0, stats.GetValueOrDefault(Stat.BaseReduceEnemyColdResistancePct));
            Assert.Equal(0, stats.GetValueOrDefault(Stat.BaseReduceEnemyLightningResistancePct));
            Assert.Equal(-6, stats.GetValueOrDefault(Stat.LightningDamageTakenPlusPct));
            Assert.Equal(0, stats.GetValueOrDefault(Stat.FireDamageTakenPlusPct));
            Assert.Equal(0, stats.GetValueOrDefault(Stat.ColdDamageTakenPlusPct));

            // Wise Oak's local flask stats must never enter the player's StatMap or leak onto 0x01b3.
            Assert.False(stats.ContainsKey(Stat.LocalUniqueFlaskElementalPenetrationPctOfHighestUncappedResistanceType));
            Assert.False(stats.ContainsKey(Stat.LocalUniqueFlaskElementalDamageTakenPlusPctOfLowestUncappedResistanceType));
            var clientStats = Game.ClientStats(player, [.. Game.FinalPlayerStats(player)]);
            Assert.DoesNotContain(clientStats, s => s.Item1 == Stat.LocalUniqueFlaskElementalPenetrationPctOfHighestUncappedResistanceType);
            Assert.DoesNotContain(clientStats, s => s.Item1 == Stat.LocalUniqueFlaskElementalDamageTakenPlusPctOfLowestUncappedResistanceType);

            // Outside a map (MapFlaskChargeGain == 0), finite GainFlaskCharges still applies player charge gain multipliers.
            overrides[Stat.ChargesGainedPlusPct] = 100;
            Game.RecomputePoolsAndSpeed(player);
            var flaskRow = items.Items(PlayerInventories.Flask).Single();
            items.Change(PlayerInventories.Flask, flaskRow.Id, f => f with { Charges = 0 });
            await Game.GainFlaskCharges(player, 10, "player multiplier test");
            Assert.Equal(20, items.Items(PlayerInventories.Flask).Single().Item.Charges);
            overrides.Remove(Stat.ChargesGainedPlusPct);
            Game.RecomputePoolsAndSpeed(player);

            // Map less flask effect & reduced flask charges gained scale active flask stats and finite charge gains.
            var mapMods = new MapMods(new Dictionary<uint, int>
            {
                [Stat.MapPlayerFlaskEffectPlusPctFinal] = -50,
                [Stat.MapPlayerChargesGainedPlusPct] = -50,
            });
            player.Instance.OpenedWith(new("test", new(player.Layout.Hash, "MapTest", "MapTest", 1), mapMods));
            flaskRow = items.Items(PlayerInventories.Flask).Single();
            items.Change(PlayerInventories.Flask, flaskRow.Id, f => f with { Charges = 40 });
            await Game.UseFlask(player, 0);

            var mapStats = Game.CharacterPlayerStats(player);
            Assert.Equal(4, mapStats.GetValueOrDefault(Stat.BaseReduceEnemyFireResistancePct));
            Assert.Equal(-3, mapStats.GetValueOrDefault(Stat.LightningDamageTakenPlusPct));

            flaskRow = items.Items(PlayerInventories.Flask).Single();
            items.Change(PlayerInventories.Flask, flaskRow.Id, f => f with { Charges = 0 });
            await Game.GainFlaskCharges(player, 10, "map test");
            Assert.Equal(5, items.Items(PlayerInventories.Flask).Single().Item.Charges);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    [Fact]
    public async Task Soul_Catcher_sends_no_mana_recovery_rate_while_its_effect_blocks_mana_recovery()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new CastClock { At = 10 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);
            var soulCatcher = new UniqueCatalog(Program.Items).Create("Soul Catcher", new Random(5))!;
            items.Add(PlayerInventories.Flask, 0, 0, soulCatcher with { Charges = 100 });
            Game.RecomputePoolsAndSpeed(player);

            // The client steps its globe by mana_recovery_per_minute and clamps only at the maximum.
            int Sent() => Game.ClientStats(player, [.. Game.FinalPlayerStats(player)])
                .Single(s => s.Item1 == Stat.ManaRecoveryPerMinute).Item2;
            Assert.True(Sent() > 0);

            await Game.UseFlask(player, 0);
            var stats = Game.CharacterPlayerStats(player);
            Assert.Equal(1, stats.GetValueOrDefault(Stat.NoManaRecovery));
            Assert.Equal(0, PanelStats.ManaPerMinute(stats.GetValueOrDefault, player.Pools.Mana));
            Assert.True(Game.ClientManaRecoveryZeroed(player));
            Assert.Equal(0, Sent());

            // Past the effect's end the real rate goes out again.
            clock.At = player.UtilityFlaskEffects.All().Max(e => e.Ends) + 1;
            Assert.False(Game.ClientManaRecoveryZeroed(player));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    [Fact]
    public async Task Equipment_skills_and_doomfletch_apply_added_physical_flame_touched_dousing_and_spirit_charges()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new CastClock { At = 10 };
        var previous = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        var overrides = new Dictionary<uint, int>
        {
            [Stat.GainNoInherentBonusFromStrength] = 1,
            [Stat.AttackMinimumAddedPhysicalDamage] = 20,
            [Stat.AttackMaximumAddedPhysicalDamage] = 20,
        };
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
            foreach (var existing in items.EquipmentSnapshot().ToArray())
                items.Remove(existing.Row, existing.Item.Id);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            // 1. Doomfletch scales BOTH weapon base physical and flat added physical damage across hit, panel, skill, and ignite paths.
            var fireballGem = Program.Items.FindGem("Fireball")!.Value;
            var fireballItem = ItemCatalog.Create(fireballGem.Type) with
            {
                GemVariant = fireballGem.Variant.Index,
                GemExperience = Program.Items.Gem(fireballGem.Type)!.ExperienceFor(1),
            };
            var doomfletch = ModItem("Short Bow", ItemRarity.Unique,
                ("LocalPhysicalDamageAddedAsEachElementUnique__1", [100])) with
            {
                Sockets = [new(SocketColour.White, fireballItem)],
                Links = [1],
            };
            items.Add(PlayerInventories.Weapon1, 0, 0, doomfletch);
            Game.RecomputePoolsAndSpeed(player);

            var weapon = Game.WeaponFor(player);
            var stats = Game.CharacterPlayerStats(player);
            var basePhys = weapon.LocalDamage![DamageType.Physical];
            var expectedRange = new DamageRange(basePhys.Min + 20, basePhys.Max + 20);
            var accuracy = new AttackAccuracyProfile(Game.PlayerAccuracy(player, stats));
            int Get(uint key) => stats.GetValueOrDefault(key);

            var hit = SupportedAttackDamage.Hit(weapon, Get, new HashSet<int> { 0, 2 }, accuracy);
            Assert.Equal(expectedRange, hit[DamageType.Physical]);
            Assert.Equal(expectedRange, hit[DamageType.Fire]);
            Assert.Equal(expectedRange, hit[DamageType.Cold]);
            Assert.Equal(expectedRange, hit[DamageType.Lightning]);

            var skillHit = AttackSkillHit.Resolve(weapon, stats, [], Program.Stats, accuracy, 10_000, projectile: true);
            Assert.Equal(expectedRange, skillHit[DamageType.Fire]);
            Assert.Equal(expectedRange, skillHit[DamageType.Cold]);
            Assert.Equal(expectedRange, skillHit[DamageType.Lightning]);

            var weaponStats = Game.WeaponStats(player, weapon, stats).ToDictionary(kv => kv.Item1, kv => kv.Item2);
            Assert.Equal((int)Math.Floor(expectedRange.Min), weaponStats[Stat.MainHandMinimumFireDamage]);
            Assert.Equal((int)Math.Floor(expectedRange.Max), weaponStats[Stat.MainHandMaximumFireDamage]);
            Assert.Equal((int)Math.Floor(expectedRange.Min), stats[Stat.MainHandMinimumFireDamage]);
            Assert.Equal((int)Math.Floor(expectedRange.Max), stats[Stat.MainHandMaximumFireDamage]);
            Assert.Equal((int)Math.Floor(expectedRange.Min), stats[Stat.MainHandMinimumColdDamage]);
            Assert.Equal((int)Math.Floor(expectedRange.Min), stats[Stat.MainHandMinimumLightningDamage]);

            var ignite = Game.DefaultAttackIgnite(player, stats, weapon);
            Assert.Equal(expectedRange.Min * 0.9, ignite.Min, 3);
            Assert.Equal(expectedRange.Max * 0.9, ignite.Max, 3);

            // 2. Approaching Flames toggles Flame-Touched + Adrenaline + _while_burning, and a Dousing recovery flask dispels it.
            var boots = ModItem("Iron Greaves", ItemRarity.Unique,
                ("GrantsTouchOfFireUnique__1", []),
                ("FireDamageTakenFireTouchedUnique__1", [6000]),
                ("GainAdrenalineFireTouchedGainUnique__1", [1]),
                ("LoseAdrenalineFireTouchedLossUnique__1", [1]));
            items.Add(PlayerInventories.Boots, 0, 0, boots);
            player.PlayerSkillsCache = null;
            Game.RecomputePoolsAndSpeed(player);

            var flameSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "ApproachingFlames");
            Assert.True(Game.TryBeginSkillCooldownUse(player, flameSkill.Id, flameSkill.Effect,
                Game.CooldownForSkill(player, flameSkill.Id), false, () => { }, out var cooldownTicket));
            Assert.True(await Game.CastGemSkill(player, flameSkill.Id, (100, 100), (100, 100), cooldownUse: cooldownTicket));

            var burningStats = Game.CharacterPlayerStats(player);
            Assert.Equal(1, burningStats.GetValueOrDefault(Stat.AffectedByTouchOfFire));
            Assert.True(player.WardBreak.SustainedAdrenaline);
            Assert.True(burningStats.GetValueOrDefault(Stat.DamagePlusPct) >= 100);
            Assert.True(Game.ItemConditionFlags(player, clock.At)[Game.BurningItemCondition]);

            var dousingFlask = ModItem("Small Life Flask", ItemRarity.Magic,
                ("FlaskDispellsBurning1", [1])) with { Charges = 21 };
            items.Add(PlayerInventories.Flask, 0, 0, dousingFlask);
            player.PlayerLife = player.PlayerMaxLife;
            await Game.UseFlask(player, 0);

            var afterDouse = Game.CharacterPlayerStats(player);
            Assert.Equal(0, afterDouse.GetValueOrDefault(Stat.AffectedByTouchOfFire));
            Assert.False(player.WardBreak.SustainedAdrenaline);
            Assert.False(Game.ItemConditionFlags(player, clock.At)[Game.BurningItemCondition]);

            // 3. Lightpoacher grants a Spirit Charge on kill and triggers Spirit Burst on cast, consuming the charge.
            var lightpoacher = ModItem("Great Crown", ItemRarity.Unique,
                ("LocalDisplayGrantLevelXSpiritBurstUnique__1", [20]),
                ("GainSpiritChargeOnKillChanceUnique__1", [100]),
                ("MaximumSpiritChargesPerAbyssJewelEquippedUnique__1", [1]),
                ("PhysAddedAsEachElementPerSpiritChargeUnique__1", [5]));
            items.Add(PlayerInventories.Helmet, 0, 0, lightpoacher);
            var stygian = ItemCatalog.Create(Program.Items.Find("Stygian Vise")!);
            var eye = ItemCatalog.Create(Program.Items.Find("Hypnotic Eye Jewel")!);
            items.Add(PlayerInventories.Belt, 0, 0, stygian with { Sockets = [stygian.Sockets[0] with { Gem = eye }] });
            player.PlayerSkillsCache = null;
            Game.RecomputePoolsAndSpeed(player);

            var spiritBurstSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "SpiritBurst");
            var monster = new SpawnedMonster("zombie", new(115, 100, 1), 100, 8, 100) { Hostile = true, Level = 70 };
            Game.ChargesOnKill(player, monster);

            var chargedStats = Game.CharacterPlayerStats(player);
            Assert.Equal(1, chargedStats.GetValueOrDefault(Stat.CurrentSpiritCharges));
            Assert.True(chargedStats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsFire) >= 5);

            ushort fireballId = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "Fireball").Id;
            Assert.True(await Game.CastGemSkill(player, fireballId, (100, 100), (160, 100)));
            clock.At += .05;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CurrentSpiritCharges));
            Assert.Contains(fixture.Session.Runtime.Projectiles,
                p => p.Use.Payload is ProjectileOffense offense
                    && (offense.Label.Contains("Spirit", StringComparison.OrdinalIgnoreCase)
                        || p.Profile.Id.Contains("Spirit", StringComparison.OrdinalIgnoreCase)));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    [Fact]
    public async Task Olroth_ward_conversion_bypass_recovery_restore_and_dot_reduction_work()
    {
        var clock = new CastClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var overTimeMore = IncomingResourceDefences.HandOverOverTimeMoreStat(Stat.DamageTakenOverTimePlusPctFinal);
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
            using var waive = TestRequirements.Waive(player);
            player.Use(new(1, "ward-test", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
            player.Walk.Teleport(100, 100, clock.At);
            player.Connection.PlayerSent = player.Connection.PlayerObjectCreated = true;
            player.ProjectileRuntimeState = fixture.Session;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            player.Character.DescendancyRow = 10;
            player.Character.DescendancyNodes.Add(8138); // Olroth Bloodline: Boon of the Mountain
            var chest = ModItem("Full Wyrmscale", ItemRarity.Normal);
            Game.ItemsOf(player).Add(PlayerInventories.BodyArmour, 0, 0, chest);
            var sword = ItemCatalog.Create(Program.Items.Find("Gnarled Branch")!) with
            {
                Sockets = [new(SocketColour.Blue, ItemCatalog.Create(Program.Items.Find("Frozen Legion")!))],
                Links = [1],
            };
            Game.ItemsOf(player).Change(PlayerInventories.Weapon1,
                Assert.Single(Game.ItemsOf(player).Items(PlayerInventories.Weapon1)).Id, _ => sword);
            var baseDef = Game.EquippedBaseDefences(player);
            Assert.True(baseDef.Armour > 0 && baseDef.Evasion > 0);

            overrides[Stat.WardInsteadOfPctBodyArmourAndEvasion] = 50;
            overrides[Stat.GlobalDefencesPlusPct] = 100;
            overrides[Stat.WardFromArmourItemPlusPct] = 100;
            overrides[Stat.DamageTakenBypassesWardIfHitsDealLessThanPctOfWard] = 15;
            overrides[Stat.WardDelayRecoveryPlusPctPerEnemyHitTakenRecently] = 30;
            overrides[Stat.RestoreWardOnHitPct] = 100;
            overrides[Stat.GlobalAlwaysHit] = 1;
            overrides[Stat.BaseMaximumLife] = 100_000;
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.PlayerMaxLife;

            var convertedDef = Game.EquippedBaseDefences(player, key => overrides.GetValueOrDefault(key));
            uint expectedWard = WardState.Max(0, 100, convertedDef.Ward, 100);
            Assert.True(expectedWard >= 300);
            Assert.Equal(expectedWard, player.Pools.Ward);
            Assert.Equal(expectedWard, player.Ward.Maximum);
            Assert.False(player.Ward.Broken);

            // Boon of the Mountain: -50% DoT taken only while Ward is unbroken.
            double carry = 0;
            var stats = Game.CharacterPlayerStats(player);
            Assert.Equal(-50, stats.GetValueOrDefault(Stat.DamageTakenOverTimePlusPctFinal));
            Assert.Equal(50, IncomingResourceDefences.TakenOverTime(100, k => stats.GetValueOrDefault(k), ref carry));

            // Actual incoming hits < 15% of Ward bypass Ward in IncomingDamage and record RecentEnemyHits (+60% recovery speed).
            var hitter = new SpawnedMonster("hitter", new(101, 100, 0), 0, 0, 1000)
            {
                Level = 10,
                EncounterStats = new Dictionary<uint, int> { [Stat.GlobalAlwaysHit] = 1 },
            };
            int smallAmount = (int)(expectedWard / 10);
            var smallAttack = new MonsterAttack(0, 1, 10, DamagePacket.Of(DamageType.Physical, smallAmount, smallAmount));
            Assert.NotNull(Game.CommitMonsterHitLocked(player, 1, hitter, smallAttack, clock.At, (100, 100), (101, 100), checkRange: false));
            Assert.False(player.Ward.Broken);
            Assert.NotNull(Game.CommitMonsterHitLocked(player, 1, hitter, smallAttack, clock.At, (100, 100), (101, 100), checkRange: false));
            Assert.False(player.Ward.Broken);
            Assert.Equal(2, player.RecentEnemyHits.Count(clock.At));

            Game.RecomputePoolsAndSpeed(player);
            stats = Game.CharacterPlayerStats(player);
            Assert.Equal(60, stats.GetValueOrDefault(Stat.WardDelayRecoveryPlusPct));
            int largeAmount = (int)(expectedWard * 2);
            var (remPhys, _, _) = Game.AbsorbPlayerWard(player, largeAmount, 0, 0, clock.At, stats);
            Assert.Equal(largeAmount - (int)expectedWard, remPhys);
            Assert.True(player.Ward.Broken);
            Assert.Equal(clock.At + 2.0 / 1.6, player.Ward.RestoresAt, 6);

            // Breaking Ward ends Boon of the Mountain DoT reduction.
            var brokenStats = Game.CharacterPlayerStats(player);
            Assert.Equal(0, brokenStats.GetValueOrDefault(Stat.DamageTakenOverTimePlusPctFinal));
            carry = 0;
            Assert.Equal(100, IncomingResourceDefences.TakenOverTime(100, k => brokenStats.GetValueOrDefault(k), ref carry));

            // Frozen Legion statue hit (ownerContact=false) must NOT restore broken Ward even at 100% RestoreWardOnHitPct.
            // Extend Ward delay beyond the statue sweep duration so natural timeout does not restore it mid-test.
            overrides[Stat.BaseWardDelayOverride] = 10_000;
            Game.RecomputePoolsAndSpeed(player);
            player.Ward.Restore();
            clock.At += 0.1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Game.AbsorbPlayerWard(player, largeAmount, 0, 0, clock.At, Game.CharacterPlayerStats(player));
            Assert.True(player.Ward.Broken);
            var target = new SpawnedMonster("dummy", new(100, 100, 0), 0, 0, 10000)
                { Hostile = true, ObjectId = 801, Life = 10000 };
            player.Area.Monsters[801] = target;
            player.Area.Grid.Set(new(801), (100, 100));
            var frozenSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "FrozenLegion");
            Assert.True(Game.TryBeginSkillCooldownUse(player, frozenSkill.Id, frozenSkill.Effect,
                Game.CooldownForSkill(player, frozenSkill.Id), false, () => { }, out var frozenTicket));
            Assert.True(await Game.CastGemSkill(player, frozenSkill.Id, (100, 100), (105, 100), cooldownUse: frozenTicket));
            for (int step = 0; step < 50 && target.Life == 10000; step++)
            {
                clock.At += 0.1;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.Session.Enqueue(() => { drained.TrySetResult(); return Task.CompletedTask; });
                await drained.Task;
            }
            Assert.True(target.Life < 10000);
            Assert.True(player.Ward.Broken);

            // Player's own hit restores broken Ward and re-enables Boon of the Mountain.
            Assert.NotNull(Game.ApplyMonsterHitLocked(player, target, 10, playerStats: stats));
            Assert.False(player.Ward.Broken);
            Assert.Equal(expectedWard, player.Ward.Current);
            var restoredStats = Game.CharacterPlayerStats(player);
            Assert.Equal(-50, restoredStats.GetValueOrDefault(Stat.DamageTakenOverTimePlusPctFinal));

            await CheckRampageWardContacts(fixture, clock, overrides);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    static async Task CheckRampageWardContacts(TriggeredSummonTests.Fixture fixture, CastClock clock,
        Dictionary<uint, int> overrides)
    {
        var player = fixture.Player;
        var world = player.RampageWorld;
        // Drive the same per-frame worker as the server, with its clock under test control.
        Assert.True(player.OwnedCombatWorker.TryStart(player, fixture.Lifetime, world.SourceOwner, world, out _));
        overrides[RampageSession.KillSource] = 1;
        world.Enable();
        void BreakWard()
        {
            player.Ward.Restore();
            Game.AbsorbPlayerWard(player, (int)player.Ward.Maximum, 0, 0, clock.At, Game.CharacterPlayerStats(player));
            Assert.True(player.Ward.Broken);
        }
        uint targetId = player.TakeObjectId();
        var target = new SpawnedMonster("Rampage target", new(175, 170, 0), 0, 0, 100_000)
            { ObjectId = targetId, Hostile = true, Level = 1 };
        player.Area.Monsters[targetId] = target;
        player.Area.Grid.Set(new(targetId), (175, 170));
        foreach (var kind in new[] { RampageCatalog.WeaponKind.Dagger, RampageCatalog.WeaponKind.Bow })
        {
            var plan = Game.RampageData.AnimatedWeapons.Single(w => w.Kind == kind).Variety;
            uint id = player.TakeObjectId();
            var actor = new SpawnedMonster(plan.Id, new(170, 170, 0), 0, 0, 1000)
                { ObjectId = id, OwnerId = player.Id, Hostile = false, AlliedMinion = true,
                    Variety = Game.Monsters.Find(plan.Row.ToString()), Level = 100 };
            player.Area.Monsters[id] = actor;
            player.Area.Grid.Set(new(id), (170, 170));
            world.Actors[id] = new(id, world.Epoch, kind, actor.Level, clock.At + 10, clock.At, plan.Skills[0].Row);
            BreakWard();
            uint before = target.Life;
            await Game.AdvanceRampageEffects(player);
            clock.At += .5;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AdvanceRampageEffects(player);
            Assert.True(target.Life < before, $"Rampage {kind} did not hit the target.");
            Assert.True(player.Ward.Broken, $"Rampage {kind} restored the owner's Ward.");
            world.Actors.Remove(id);
            player.Area.Monsters.Remove(id);
            player.Area.Grid.Remove(new(id));
        }

        // Direct Rampage effects use the owner's hit for both the area pulse and the projectile contact.
        foreach (var kind in new[] { RampageCatalog.Kind.RippleNova, RampageCatalog.Kind.StunNova })
        {
            BreakWard();
            var nova = Game.RampageData.Tiers.Single(t => t.Effect == kind);
            uint id = player.TakeObjectId();
            player.Area.Monsters[id] = new(nova.Daemon.Id, new(175, 170, 0), 0, 0, 1000)
                { ObjectId = id, OwnerId = player.Id, Hostile = false, AlliedMinion = true };
            world.Jobs.Add(new(clock.At, world.Epoch, id, nova, RampageExecution.Steps(nova, 100)[0], (175, 170), 100));
            await Game.AdvanceRampageEffects(player);
            clock.At += .25;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.False(player.Ward.Broken, $"Direct Rampage {kind} did not restore Ward.");
        }
    }

    sealed class CastClock : IPlayerUpdateSchedule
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
