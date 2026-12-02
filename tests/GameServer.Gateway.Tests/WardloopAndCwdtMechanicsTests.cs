using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class WardloopAndCwdtMechanicsTests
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
        return item with { Rarity = rarity, Identified = true, Mods = built };
    }

    static async Task Drain(Game.ProjectileSession session)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
        await done.Task;
    }

    static Item SocketedGem(string name, int level = 1)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(level),
        };
    }

    [Fact]
    public async Task Olroth_progenesis_self_hit_wardloop_and_spectre_skills_work()
    {
        await AssertOlrothProgenesisAndWardloopTimingAsync();
        await AssertAnnihilatingLightAndSelfHitUniquesTriggerCwdtAsync();
        await AssertSpectralSpiritsAndPermanentMinionRetirementTriggerHeartboundAsync();
        await AssertSyndicateOperativeDaggerVolleyAsync();
        await AssertRedemptionSentryTrickshotAsync();
    }

    static async Task AssertOlrothProgenesisAndWardloopTimingAsync()
    {
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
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
            // 1. Olroth's Resolve: keeps Ward unbroken on hit and scales -70% less Ward with flask effect.
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);
            overrides[Stat.BaseWard] = 1000;
            Game.RecomputePoolsAndSpeed(player);
            Assert.Equal(1000u, player.Pools.Ward);

            var olroth = ModItem("Iron Flask", ItemRarity.Unique,
                ("FlaskWardUnbreakableDuringEffectUnique__1", [1]),
                ("FlaskMoreWardUnique1", [-70])) with { Charges = 60 };
            var olrothSlot = items.Add(PlayerInventories.Flask, 0, 0, olroth);
            await Game.UseFlask(player, 0);
            // Iron Flask adds +200 Ward during effect -> (1000 + 200) * 0.30 = 360.
            Assert.Equal(360u, player.Pools.Ward);
            Assert.Equal(360u, player.Ward.Current);
            Assert.Equal(1, Game.CharacterPlayerStats(player)[Stat.WardDoesNotBreak]);

            Assert.Equal(0, Game.DamagePlayerHit(player, 200, 0, clock.At, Game.PlayerStatValues(player),
                DamagePacket.Of(DamageType.Physical, 200, 200)));
            Assert.False(player.Ward.Broken);
            Assert.Equal(360u, player.Ward.Current);

            // With 20% increased flask effect: Iron Flask's +200 -> +240 Ward and -70% -> -84%, leaving floor(1240 * 0.16) = 198 Ward.
            overrides[Stat.FlaskEffectPlusPct] = 20;
            items.Change(PlayerInventories.Flask, olrothSlot.Id, item => item with { Charges = 60 });
            await Game.UseFlask(player, 0);
            Assert.Equal(198u, player.Pools.Ward);

            // 2. Progenesis: prevents & defers hit life loss over 4s across all life, even when Petrified Blood is inactive.
            player.UtilityFlaskEffects.End(clock.At + 100, all: true, out _);
            overrides.Clear();
            items.Remove(PlayerInventories.Flask, olrothSlot.Id);
            var progenesis = ModItem("Amethyst Flask", ItemRarity.Unique,
                ("LifeLossToPreventDuringFlaskEffectToLoseOverTimeUnique__1", [25])) with { Charges = 60 };
            items.Add(PlayerInventories.Flask, 0, 0, progenesis);
            Game.RecomputePoolsAndSpeed(player);
            Assert.Equal(0u, player.Pools.Ward);
            await Game.UseFlask(player, 0);
            Assert.Equal(25, Game.CharacterPlayerStats(player)[Stat.LifeLossPctToPreventToLoseOverTime]);
            Assert.False(player.PetrifiedBlood.Active);

            player.PlayerLife = player.PlayerMaxLife;
            int immediate = Game.DamagePlayerHit(player, 200, 0, clock.At, Game.PlayerStatValues(player),
                DamagePacket.Of(DamageType.Physical, 200, 200));
            Assert.Equal(150, immediate);
            Assert.Equal(750, player.PetrifiedBlood.Display(clock.At).PerMinute);
            Assert.Equal(50.0, player.PetrifiedBlood.Take(clock.At + 4.0), 6);
            Assert.Equal(0.0, player.PetrifiedBlood.Take(clock.At + 5.0), 6);

            // 3. Minion duration scaling + same-frame CWDT (Forbidden Rite, Heartbound weapon swap/death) + Spell CDR.
            player.UtilityFlaskEffects.End(clock.At + 100, all: true, out _);
            items.Remove(PlayerInventories.Flask, items.Items(PlayerInventories.Flask).Single().Id);
            var bodyType = Program.Items.Find("Simple Robe")!;
            var body = ItemCatalog.Create(bodyType) with
            {
                Sockets =
                [
                    new(SocketColour.White, SocketedGem("Shock Nova", 1)),
                    new(SocketColour.White, SocketedGem("Cast when Damage Taken Support", 1)),
                ],
                Links = [2],
            };
            items.Add(PlayerInventories.BodyArmour, 0, 0, body);
            f.Equip(("Forbidden Rite", 1), ("Summon Skeletons", 1));
            var gems = Game.GemSkillEffects(player);
            ushort riteId = gems.Single(g => Program.Skills.EffectId(g.Effect) == "ForbiddenRite").Id;
            ushort novaId = gems.Single(g => Program.Skills.EffectId(g.Effect) == "ShockNova").Id;

            int skelEffect = Program.Skills.EffectRow("SummonSkeletons");
            Assert.True(Game.DurationKinds(player, skelEffect).HasFlag(SkillDurationModifiers.Kinds.Minion));
            Assert.Equal(30.0, SkillDurationModifiers.Seconds(20_000,
                k => k == Stat.BaseMinionDurationPlusPct ? 50 : 0, _ => 0, Game.DurationKinds(player, skelEffect)), 6);

            // Place a target monster so Shock Nova has an aim & check Spell CDR halves the 250ms CWDT cooldown to 125ms.
            var target = new SpawnedMonster("cwdt-target", new(104, 100, 0), 0, 0, 100_000)
                { Hostile = true, Life = 100_000 };
            player.Area.Monsters[910] = target;
            overrides[Stat.BaseMaximumLife] = 10_000;
            overrides[Stat.BaseMaximumMana] = 10_000;
            overrides[Stat.BaseSpellCooldownSpeedPlusPct] = 100;
            overrides[Stat.BaseChaosDamageResistancePct] = 0;
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.Pools.Life;
            player.PlayerMana = player.Pools.Mana;
            uint manaBefore = player.PlayerMana;
            uint novaCost = (uint)Game.SupportedStats(player, novaId)[Stat.ManaCost];
            uint riteCost = (uint)Game.SupportedStats(player, riteId)[Stat.ManaCost];
            Assert.True(await Game.CastGemSkill(player, riteId, (100, 100), (104, 100)));
            // Advance past Forbidden Rite cast time so backlash triggers CWDT Shock Nova on the same frame.
            while (player.PlayerMana > manaBefore - riteCost - novaCost && clock.At < 15)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            Assert.Equal(manaBefore - riteCost - novaCost, player.PlayerMana);

            // At +0.120s (below 0.125s), Shock Nova CWDT is still on cooldown; at +0.130s, it fires again.
            int novaThreshold = Game.SupportedSkill(player, novaId).Stats[Stat.CastOnDamageTakenThreshold];
            double triggerAt = clock.At;
            clock.At = triggerAt + 0.120;
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            uint manaAfterFirst = player.PlayerMana;
            Game.RecordDamageTakenTriggers(player, novaThreshold, clock.At);
            Game.ReleaseDamageTakenTriggers(player, f.Session);
            await Drain(f.Session);
            Assert.Equal(manaAfterFirst, player.PlayerMana);

            clock.At = triggerAt + 0.130;
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            Game.RecordDamageTakenTriggers(player, novaThreshold, clock.At);
            Game.ReleaseDamageTakenTriggers(player, f.Session);
            await Drain(f.Session);
            Assert.Equal(manaAfterFirst - novaCost, player.PlayerMana);
        }
        finally { Game.AreaUpdateContext.Value = previous; }

        // Isolate Heartbound Loop weapon-swap CWDT in a fresh fixture so prior async CWDT casts cannot mutate RecentEvents mid-summon.
        var swapClock = new TestClock { At = 10 };
        using var swapFixture = new TriggeredSummonTests.Fixture(swapClock);
        var swapPlayer = swapFixture.Player;
        var swapPrevious = Game.AreaUpdateContext.Value;
        swapPlayer.ProjectileRuntime = swapFixture.Session;
        swapPlayer.Walk.Teleport(100, 100, swapClock.At);
        Game.AreaUpdateContext.Value = new(swapFixture.Lifetime, swapClock);

        var swapOverrides = new Dictionary<uint, int>();
        using var swapStatSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, swapPlayer)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in swapOverrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        try
        {
            var swapBody = ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
            {
                Sockets =
                [
                    new(SocketColour.White, SocketedGem("Shock Nova", 1)),
                    new(SocketColour.White, SocketedGem("Cast when Damage Taken Support", 1)),
                ],
                Links = [2],
            };
            Game.ItemsOf(swapPlayer).Add(PlayerInventories.BodyArmour, 0, 0, swapBody);
            swapFixture.Equip(("Summon Skeletons", 1));
            var swapGems = Game.GemSkillEffects(swapPlayer);
            ushort swapSkelId = swapGems.Single(g => Program.Skills.EffectId(g.Effect) == "SummonSkeletons").Id;
            ushort swapNovaId = swapGems.Single(g => Program.Skills.EffectId(g.Effect) == "ShockNova").Id;
            uint swapNovaCost = (uint)Game.SupportedStats(swapPlayer, swapNovaId)[Stat.ManaCost];
            swapOverrides[Stat.BaseMaximumLife] = 10_000;
            swapOverrides[Stat.BaseMaximumMana] = 10_000;
            swapOverrides[Stat.PhysicalDamageTakenOnMinionDeath] = 600;
            Game.RecomputePoolsAndSpeed(swapPlayer);
            swapPlayer.PlayerLife = swapPlayer.Pools.Life;
            swapPlayer.PlayerMana = swapPlayer.Pools.Mana;

            var skelDef = Game.SummonData.Find("SummonSkeletons")!;
            uint skelActor = await Game.SummonFighter(swapPlayer, swapSkelId, skelDef, (100, 100));
            Assert.NotEqual(0u, skelActor);
            Assert.Single(swapPlayer.Summons.Fighters);

            uint lifeBeforeSwap = swapPlayer.PlayerLife;
            uint manaBeforeSwap = swapPlayer.PlayerMana;
            await Game.OnClientMessages([(InstanceProtocol.SwapWeaponsId, [0x00, (byte)InstanceProtocol.SwapWeaponsId, 1])], [], swapPlayer);
            await Drain(swapFixture.Session);
            Assert.Empty(swapPlayer.Summons.Fighters);
            Assert.Equal(lifeBeforeSwap - 600u, swapPlayer.PlayerLife);
            Assert.Equal(manaBeforeSwap - swapNovaCost, swapPlayer.PlayerMana);
        }
        finally { Game.AreaUpdateContext.Value = swapPrevious; }
    }

    static async Task AssertAnnihilatingLightAndSelfHitUniquesTriggerCwdtAsync()
    {
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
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
            // 1. The Annihilating Light: triples elemental skills only.
            var lightMods = HitRollModifiers.From(s => s == Stat.ElementalSkillsDealTripleDamage ? 1 : 0);
            Assert.Equal(100, lightMods.ForSkill(_ => 0, spell: true, elementalSkill: true).TripleDamageChance);
            Assert.Equal(0, lightMods.ForSkill(_ => 0, spell: true, elementalSkill: false).TripleDamageChance);
            var samplePacket = DamagePacket.Of(DamageType.Fire, 100, 100);
            Assert.Equal(300, lightMods.ForSkill(_ => 0, spell: true, elementalSkill: true).RollOutgoingHit(samplePacket, new Random(1))[DamageType.Fire].Min);
            Assert.Equal(100, lightMods.ForSkill(_ => 0, spell: false, elementalSkill: false).RollOutgoingHit(samplePacket, new Random(1))[DamageType.Fire].Min);

            // Set up CWDT Shock Nova in Body Armour + active skills in Weapon1.
            var body = ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
            {
                Sockets =
                [
                    new(SocketColour.White, SocketedGem("Shock Nova", 1)),
                    new(SocketColour.White, SocketedGem("Cast when Damage Taken Support", 1)),
                ],
                Links = [2],
            };
            Game.ItemsOf(player).Add(PlayerInventories.BodyArmour, 0, 0, body);
            f.Equip(("Fireball", 20), ("Heavy Strike", 1), ("Ground Slam", 1));
            var gems = Game.GemSkillEffects(player);
            ushort fireballId = gems.Single(g => Program.Skills.EffectId(g.Effect) == "Fireball").Id;
            ushort heavyStrikeId = gems.Single(g => Program.Skills.EffectId(g.Effect) == "HeavyStrike").Id;
            ushort groundSlamId = gems.Single(g => Program.Skills.EffectId(g.Effect) == "GroundSlam").Id;
            ushort novaId = gems.Single(g => Program.Skills.EffectId(g.Effect) == "ShockNova").Id;
            uint novaCost = (uint)Game.SupportedStats(player, novaId)[Stat.ManaCost];
            Assert.True(Game.SupportedSkill(player, novaId).Stats[Stat.CastOnDamageTakenThreshold] <= 550);

            // 2. Eye of Innocence: 100 Fire damage mitigated by 50% Fire Res -> 50 on player ignite; 0 on minion ignite.
            overrides[Stat.BaseMaximumLife] = 10_000;
            overrides[Stat.BaseMaximumMana] = 10_000;
            overrides[Stat.FireDamageTakenWhenEnemyIgnited] = 100;
            overrides[Stat.BaseFireDamageResistancePct] = 50;
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.Pools.Life;
            player.PlayerMana = player.Pools.Mana;
            var igniteVictim = new SpawnedMonster("ignite-target", new(104, 100, 0), 0, 0, 100_000)
                { Hostile = true, Life = 100_000 };
            player.Area.Monsters[920] = igniteVictim;
            uint life = player.PlayerLife;
            var igniteSettings = new MonsterIgnites.Settings(100, 100, 100, 100, 100, 4);
            Assert.NotNull(Game.IgniteOnHitLocked(player, 920, igniteVictim, igniteSettings, critical: false, clock.At, playerIgnite: false));
            Assert.Equal(life, player.PlayerLife);
            Assert.NotNull(Game.IgniteOnHitLocked(player, 920, igniteVictim, igniteSettings, critical: false, clock.At, playerIgnite: true));
            Assert.Equal(life - 50u, player.PlayerLife);
            overrides.Remove(Stat.FireDamageTakenWhenEnemyIgnited);

            // 3. Scold's Bridle: 400% of mana actually paid upfront, including when triggered.
            overrides[Stat.SelfPhysicalDamageOnSkillUsePctManaCost] = 400;
            life = player.PlayerLife;
            Assert.True(Game.PayMana(player, fireballId, out uint freeMana, out _, 0, triggered: true));
            Assert.Equal(0u, freeMana);
            Assert.Equal(life, player.PlayerLife);
            Assert.True(Game.PayMana(player, fireballId, out uint nonUpfrontMana, out _, 100, upfront: false));
            Assert.True(nonUpfrontMana > 0);
            Assert.Equal(life, player.PlayerLife);
            Assert.True(Game.PayMana(player, fireballId, out uint paidMana, out _, 100, triggered: true));
            Assert.True(paidMana > 0);
            Assert.Equal(life - paidMana * 4, player.PlayerLife);
            life = player.PlayerLife;
            Assert.True(Game.PayMana(player, fireballId, out paidMana, out _));
            Assert.True(paidMana > 0);
            Assert.Equal(life - paidMana * 4, player.PlayerLife);
            overrides.Remove(Stat.SelfPhysicalDamageOnSkillUsePctManaCost);

            // 4. Scale the Hiltless weapon mod to 600 reflected physical damage to cross the CWDT threshold in one hit.
            clock.At += 1;
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            overrides[Stat.GlobalAlwaysHit] = 1;
            var inventory = Game.ItemsOf(player);
            var originalWeapon = inventory.Items(PlayerInventories.Weapon1).Single();
            var reflectionMod = Program.Items.Mods.ById("ReflectPhysicalDamageToSelfOnHitUnique__1")!;
            Assert.NotNull(inventory.Change(PlayerInventories.Weapon1, originalWeapon.Id,
                weapon => weapon with { Mods = [.. weapon.Mods, new(ModSection.Explicit, reflectionMod.Hash, [600])] }));
            life = player.PlayerLife;
            uint mana = player.PlayerMana;
            uint targetLifeBefore = igniteVictim.Life;
            player.NextAttackAt = 0;
            Assert.True(await Game.CastGemSkill(player, heavyStrikeId, (100, 100), (104, 100), 920));
            while (igniteVictim.Life == targetLifeBefore && clock.At < 20)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            uint heavyCost = (uint)Game.SupportedStats(player, heavyStrikeId)[Stat.ManaCost];
            Assert.Equal(life - 600u, player.PlayerLife);
            Assert.Equal(mana - heavyCost - novaCost, player.PlayerMana);

            overrides[Stat.CannotTakeReflectedPhysicalDamage] = 1;
            life = player.PlayerLife;
            targetLifeBefore = igniteVictim.Life;
            player.NextAttackAt = 0;
            clock.At += 1;
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            await Drain(f.Session);
            Assert.True(await Game.CastGemSkill(player, heavyStrikeId, (100, 100), (104, 100), 920));
            while (igniteVictim.Life == targetLifeBefore && clock.At < 25)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            Assert.Equal(life, player.PlayerLife);
            Assert.NotNull(inventory.Change(PlayerInventories.Weapon1, originalWeapon.Id, _ => originalWeapon.Item));
            overrides.Remove(Stat.CannotTakeReflectedPhysicalDamage);

            // 5. Echoes of Creation: 15% of MaxLife per warcry exerting an attack (2 cries = 30% -> 3000 dmg -> CWDT).
            clock.At += 1;
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            overrides[Stat.SelfPhysicalDamageOnSkillUsePctMaxLifePerWarcryExertingAction] = 15;
            Game.ApplyIntimidatingCryLocked(player, new Dictionary<uint, int>
                { [Stat.SkillEmpowersNextXMeleeAttacks] = 2 }, new Dictionary<uint, int>(), clock.At);
            Game.GrantSeismicCryExertsLocked(player, new Dictionary<uint, int>
                { [Stat.SkillEmpowersNextXMeleeAttacks] = 2 }, new Dictionary<uint, int>());
            life = player.PlayerLife;
            mana = player.PlayerMana;
            targetLifeBefore = igniteVictim.Life;
            player.NextAttackAt = 0;
            Assert.True(await Game.CastGemSkill(player, groundSlamId, (100, 100), (104, 100), 920));
            while (igniteVictim.Life == targetLifeBefore && clock.At < 30)
            {
                clock.At += 0.05;
                f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
                await Drain(f.Session);
            }
            uint echoDamage = (uint)((long)player.PlayerMaxLife * 15 * 2 / 100);
            uint slamCost = (uint)Game.SupportedStats(player, groundSlamId)[Stat.ManaCost];
            Assert.Equal(life - echoDamage, player.PlayerLife);
            Assert.Equal(mana - slamCost - novaCost, player.PlayerMana);
            overrides.Remove(Stat.SelfPhysicalDamageOnSkillUsePctMaxLifePerWarcryExertingAction);

            // 6. Replica Tulfall: 1200 Cold damage on reaching max Power Charges, mitigated by 50% Cold Res -> 600 -> CWDT.
            clock.At += 1;
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            await Drain(f.Session);
            overrides[Stat.SelfColdDamageOnReachingMaximumPowerCharges] = 1200;
            overrides[Stat.BaseColdDamageResistancePct] = 50;
            Game.RecomputePoolsAndSpeed(player);
            var charges = Game.ChargesOf(player);
            var statsSnapshot = Game.CharacterPlayerStats(player);
            charges.Observe(k => statsSnapshot.GetValueOrDefault(k));
            life = player.PlayerLife;
            mana = player.PlayerMana;
            // Grant up to maximum (3) directly via session.Step so reaching max fires ChargeSideEffectsLocked.
            charges.Enqueue(new ChargeEvent.Grant(ChargeType.Power, 3, "test"));
            var step = charges.Step(clock.At, k => statsSnapshot.GetValueOrDefault(k), () => default(WeaponProfile),
                alive: true, moving: false, inTown: false, new Random(1));
            Assert.True(step.Log.Any(l => l.Contains("self_cold_damage_on_reaching_maximum_power_charges", StringComparison.Ordinal)),
                $"ByFrame={Game.StatsPublishedByFrame(player)}, SnapCold={statsSnapshot.GetValueOrDefault(Stat.SelfColdDamageOnReachingMaximumPowerCharges)}, ValCold={Game.PlayerStatValues(player).GetValueOrDefault(Stat.SelfColdDamageOnReachingMaximumPowerCharges)}, SrcCold={Game.StatSourceValues(player).GetValueOrDefault(Stat.SelfColdDamageOnReachingMaximumPowerCharges)}, ObsCold={charges.ObservedStat(ChargeTriggers.ColdDamageOnMaximumPower)}, Log=[{string.Join(" | ", step.Log)}]");
            using (Game.ProjectileMutation(player, advance: false))
                Game.ChargeSideEffectsLocked(player, charges, clock.At);
            await Drain(f.Session);
            Assert.Equal(life - 600u, player.PlayerLife);
            Assert.Equal(mana - novaCost, player.PlayerMana);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    static async Task AssertSyndicateOperativeDaggerVolleyAsync()
    {
        using var f = new MinionUtilityTests.Fixture();
        var clock = new TestClock { At = 1 };
        var outer = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        try
        {
            var session = Game.ProjectilesFor(f.Player);
            f.Equip(("Raise Spectre", 20));
            ushort skill = Game.GemSkillEffects(f.Player).Single().Id;
            var definition = Game.SummonData.Find("RaiseSpectre")!;
            uint spectreId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
                restoredVariety: "Metadata/Monsters/LeagueBetrayal/BetrayalSecretPolice2Spectre_");
            var fighter = f.Player.Summons.Fighters[spectreId];
            f.Player.Walk.Teleport(100, 100, 0);
            var enemy = new SpawnedMonster("enemy", new(140, 100, 0), 100, 3, 5000) { Hostile = true };
            f.Player.Area.Monsters[920] = enemy;

            var cast = Assert.Single(fighter.Abilities, a => a.Effect == 8003);
            Assert.True(cast.Attack.Range >= 60);
            Assert.True(cast.Attack.Ranged);
            Assert.True(Game.SpectreActionAllowed(fighter, cast, false, false, 40));
            if (fighter.Abilities.FirstOrDefault(a => a.Effect == 406) is { } melee)
                Assert.False(Game.SpectreActionAllowed(fighter, melee, false, false, 5));

            var waves = fighter.Abilities.Where(a => a.Effect is 6525 or 6526 or 6527).ToArray();
            Assert.Equal(3, waves.Length);
            Assert.All(waves, wave =>
            {
                Assert.True(wave.Attack.Range >= 56);
                Assert.True(wave.Attack.Ranged);
                Assert.False(Game.SpectreActionAllowed(fighter, wave, false, false, 40));
            });

            Game.GolemStepLocked(f.Player, fighter, clock.At);
            var reserved = Assert.IsType<GolemState.Action>(fighter.Pending);
            Assert.Equal(8003, reserved.Ability.Effect);
            Assert.Contains(f.Player.Minions.OutputQueue, o => o.TargetId == fighter.Id && o.Kind == PlayerMinions.OutputKind.GolemAction);

            Assert.True(Game.ReleaseSpectreRoleLocked(f.Player, fighter, reserved, clock.At));
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            var daggers = session.Runtime.Projectiles
                .Where(p => p.Use.Emitter.Id == fighter.Id && p.Profile.Id == "Metadata/Projectiles/BetrayalSecretPoliceDagger")
                .ToArray();
            Assert.Equal(3, daggers.Length);
            Assert.Equal(3, daggers.Select(p => Math.Round(Math.Atan2(p.Direction.Y, p.Direction.X), 3)).Distinct().Count());
        }
        finally
        {
            Game.AreaUpdateContext.Value = outer;
        }
    }

    static async Task AssertRedemptionSentryTrickshotAsync()
    {
        using var f = new MinionUtilityTests.Fixture();
        var clock = new TestClock { At = 1 };
        var outer = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        try
        {
            var session = Game.ProjectilesFor(f.Player);
            f.Equip(("Raise Spectre", 20));
            ushort skill = Game.GemSkillEffects(f.Player).Single().Id;
            var definition = Game.SummonData.Find("RaiseSpectre")!;
            uint spectreId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
                restoredVariety: "Metadata/Monsters/AtlasExiles/EyrieInfluenceMonsters/EyrieSeraphArcherSpectre");
            var fighter = f.Player.Summons.Fighters[spectreId];
            f.Player.Walk.Teleport(100, 100, 0);
            var enemy = new SpawnedMonster("enemy", new(150, 100, 0), 100, 3, 5000) { Hostile = true };
            f.Player.Area.Monsters[921] = enemy;

            var basicArrow = Assert.Single(fighter.Abilities, a => a.Effect == 529);
            Assert.Equal("Metadata/Projectiles/AtlasEyrieArcherArrow", basicArrow.Projectile?.Metadata);
            Assert.True(Game.SpectreActionAllowed(fighter, basicArrow, false, false, 50));

            var mortar = Assert.Single(fighter.Abilities, a => a.Effect == 4493);
            Assert.True(Game.SpectreActionAllowed(fighter, mortar, false, false, 50));

            var scatter = Assert.Single(fighter.Abilities, a => a.Effect == 1858);
            Assert.True(Game.SpectreActionAllowed(fighter, scatter, false, false, 50));

            var spawnCrystal = Assert.Single(fighter.Abilities, a => a.Effect == 9855);
            var crystalImpact = Assert.Single(fighter.Abilities, a => a.Effect == 7063);
            Assert.False(Game.SpectreActionAllowed(fighter, spawnCrystal, false, false, 50));
            Assert.False(Game.SpectreActionAllowed(fighter, crystalImpact, false, false, 50));

            var trickshot = Assert.Single(fighter.Abilities, a => a.Effect == 8124);
            Assert.Equal(15, trickshot.Cooldown);
            Assert.True(trickshot.Attack.Range >= 70);
            Assert.True(trickshot.Attack.Ranged);
            Assert.True(Game.SpectreActionAllowed(fighter, trickshot, false, false, 50));

            Assert.True(Game.ReleaseSpectreRoleLocked(f.Player, fighter,
                new GolemState.Action(trickshot, 921, enemy, (150, 100), clock.At, 1), clock.At));
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            var emitted = session.Runtime.Projectiles.Where(p => p.Use.Emitter.Id == fighter.Id).ToArray();
            Assert.Single(emitted, p => p.Profile.Id == "Metadata/Projectiles/AtlasEyrieArcherSnipeTrickshot");
            var shatter = emitted.Where(p => p.Profile.Id == "Metadata/Projectiles/AtlasEyrieArcherShatterProjectile").ToArray();
            Assert.True(shatter.Length >= 3);
            Assert.True(shatter.Select(p => Math.Round(Math.Atan2(p.Direction.Y, p.Direction.X), 3)).Distinct().Count() >= 3);
        }
        finally
        {
            Game.AreaUpdateContext.Value = outer;
        }
    }

    static async Task AssertSpectralSpiritsAndPermanentMinionRetirementTriggerHeartboundAsync()
    {
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = f.Session;
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);

        try
        {
            var items = Game.ItemsOf(player);
            items.Remove(PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1).Single().Id);

            // Equip Heartbound Loop (350 physical damage taken on minion death) + Essence of Insanity weapon (3 Spectral Spirits).
            var ring = ModItem("Moonstone Ring", ItemRarity.Unique, ("PhysicalDamageToSelfOnMinionDeathUniqueRing33", [350]));
            items.Add(PlayerInventories.Ring1, 0, 0, ring);
            var insanityWand = ModItem("Driftwood Wand", ItemRarity.Rare, ("SpiritMinionEssence1", [3]));
            var wandSlot = items.Add(PlayerInventories.Weapon1, 0, 0, insanityWand);

            using var lifeSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
                ReferenceEquals(p, player)
                    ? new Dictionary<uint, int>(s) { [Stat.BaseMaximumLife] = s.GetValueOrDefault(Stat.BaseMaximumLife) + 10_000 }
                    : s);
            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.PlayerMaxLife;

            // PlayerMinionsTick runs TickEquippedItemMinions and spawns 3 permanent Spectral Spirits.
            await Game.PlayerMinionsTick(player, clock.At);
            Assert.Equal(3, player.Summons.Fighters.Count(kv => kv.Value.Definition.Kind == "SpectralSpirit"));

            // 1. Weapon swap retires all 3 Spectral Spirits and immediately deals 3 * 350 = 1050 physical self-damage.
            uint lifeBeforeSwap = player.PlayerLife;
            await Game.OnClientMessages([(InstanceProtocol.SwapWeaponsId, [0x00, (byte)InstanceProtocol.SwapWeaponsId, 1])], [], player);
            await Drain(f.Session);
            Assert.Empty(player.Summons.Fighters);
            Assert.Equal(lifeBeforeSwap - 1050u, player.PlayerLife);

            // Swap back -> re-spawn 3 Spectral Spirits -> direct unequip via SendEquipment also triggers 3 * 350 = 1050 damage.
            await Game.OnClientMessages([(InstanceProtocol.SwapWeaponsId, [0x00, (byte)InstanceProtocol.SwapWeaponsId, 0])], [], player);
            await Game.PlayerMinionsTick(player, clock.At + 0.1);
            Assert.Equal(3, player.Summons.Fighters.Count(kv => kv.Value.Definition.Kind == "SpectralSpirit"));

            uint lifeBeforeUnequip = player.PlayerLife;
            IReadOnlyList<Game.PlayerSkillSource> beforeSpiritUnequip;
            using (Game.ProjectileMutation(player, advance: false))
                beforeSpiritUnequip = Game.CaptureGemSourceRowsLocked(player);
            items.Remove(PlayerInventories.Weapon1, wandSlot.Id);
            using (Game.ProjectileMutation(player, advance: false))
                Game.ReconcileEquipmentSourceLifetimesLocked(player, beforeSpiritUnequip);
            await Game.SendEquipment(player, items);
            await Drain(f.Session);
            Assert.Empty(player.Summons.Fighters);
            Assert.Equal(lifeBeforeUnequip - 1050u, player.PlayerLife);

            // 2. Permanent Stone Golem retirement triggers Heartbound Loop immediately via SendEquipment.
            var socketed = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!) with
            {
                Sockets = [new(SocketColour.White, SocketedGem("Summon Stone Golem", 1))],
                Links = [1],
            };
            var gemWand = items.Add(PlayerInventories.Weapon1, 0, 0, socketed);
            await Game.SendEquipment(player, items);
            ushort golemSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "SummonStoneGolem").Id;
            uint golemId = await Game.SummonGolem(player, golemSkill, Game.GolemData.Find("SummonStoneGolem")!, (100, 100));
            Assert.NotEqual(0u, golemId);
            Assert.Single(player.Golems.All);

            uint lifeBeforeGolemSwap = player.PlayerLife;
            IReadOnlyList<Game.PlayerSkillSource> beforeGolemUnequip;
            using (Game.ProjectileMutation(player, advance: false))
                beforeGolemUnequip = Game.CaptureGemSourceRowsLocked(player);
            items.Remove(PlayerInventories.Weapon1, gemWand.Id);
            using (Game.ProjectileMutation(player, advance: false))
                Game.ReconcileEquipmentSourceLifetimesLocked(player, beforeGolemUnequip);
            await Game.SendEquipment(player, items);
            await Drain(f.Session);
            Assert.Empty(player.Golems.All);
            Assert.Equal(lifeBeforeGolemSwap - 350u, player.PlayerLife);

            // 3. Summon Skitterbots are immortal aura bots: unequipping them in combat MUST NOT trigger Heartbound Loop.
            var skitterWand = items.Add(PlayerInventories.Weapon1, 0, 0, ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!) with
            {
                Sockets = [new(SocketColour.White, SocketedGem("Summon Skitterbots", 1))],
                Links = [1],
            });
            await Game.SendEquipment(player, items);
            var skitter = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "SummonSkitterbots");
            player.Auras[skitter.Id] = new(skitter.Id, skitter.Effect, "SummonSkitterbots", "Summon Skitterbots", 1, 0, 0, 0);
            await Game.PlayerMinionsTick(player, clock.At + 0.2);
            Assert.Equal(2, player.Reservations.Fighters.Count);

            uint lifeBeforeSkitterUnequip = player.PlayerLife;
            IReadOnlyList<Game.PlayerSkillSource> beforeSkitterUnequip;
            using (Game.ProjectileMutation(player, advance: false))
                beforeSkitterUnequip = Game.CaptureGemSourceRowsLocked(player);
            items.Remove(PlayerInventories.Weapon1, skitterWand.Id);
            using (Game.ProjectileMutation(player, advance: false))
                Game.ReconcileEquipmentSourceLifetimesLocked(player, beforeSkitterUnequip);
            await Game.SendEquipment(player, items);
            await Drain(f.Session);
            Assert.Empty(player.Reservations.Fighters);
            Assert.Equal(lifeBeforeSkitterUnequip, player.PlayerLife);

            // 4. In Town, unequipping a minion gem MUST NOT trigger Heartbound Loop self-damage.
            clock.At += 10.0;
            var townWand = items.Add(PlayerInventories.Weapon1, 0, 0, socketed);
            await Game.SendEquipment(player, items);
            ushort townGolemSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "SummonStoneGolem").Id;
            uint townGolemId = await Game.SummonGolem(player, townGolemSkill, Game.GolemData.Find("SummonStoneGolem")!, (100, 100));
            Assert.NotEqual(0u, townGolemId);
            Assert.Single(player.Golems.All);

            player.Use(new(0x235c, "1_1_town", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
            Assert.True(Game.InTown(player));

            uint lifeInTown = player.PlayerLife;
            IReadOnlyList<Game.PlayerSkillSource> beforeTownUnequip;
            using (Game.ProjectileMutation(player, advance: false))
                beforeTownUnequip = Game.CaptureGemSourceRowsLocked(player);
            items.Remove(PlayerInventories.Weapon1, townWand.Id);
            using (Game.ProjectileMutation(player, advance: false))
                Game.ReconcileEquipmentSourceLifetimesLocked(player, beforeTownUnequip);
            await Game.SendEquipment(player, items);
            await Drain(f.Session);
            Assert.Empty(player.Golems.All);
            Assert.Equal(lifeInTown, player.PlayerLife);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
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
