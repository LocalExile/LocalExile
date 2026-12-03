using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatAuditP1CoreTests
{
    [Fact]
    public async Task Ascendancy_minion_charge_flask_blind_herald_and_abyssal_jewel_stats_follow_production_rules()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock();
        var previous = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);

        int flaskNoConsumePct = 0;
        int additionalPoisonPct = 0;
        int blindEnemyCritPct = 0;
        int heraldAshPct = 0;
        int heraldIcePct = 0;
        int heraldLightPct = 0;
        int heraldAgonyPct = 0;
        int heraldOfDoom = 0;
        int lifePerAbyssal = 0;
        int manaPerAbyssal = 0;

        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            values[Stat.ManaReservationEfficiencyPlusPct] = 200;
            if (flaskNoConsumePct != 0) values[Stat.FlasksPctChanceToNotConsumeCharges] = flaskNoConsumePct;
            if (additionalPoisonPct != 0) values[Stat.AdditionalPoisonChancePctWhenInflictingPoison] = additionalPoisonPct;
            if (blindEnemyCritPct != 0) values[Stat.EnemiesYouBlindHaveCriticalStrikeChancePlusPct] = blindEnemyCritPct;
            if (heraldAshPct != 0) values[Stat.HeraldOfAshBuffEffectPlusPct] = heraldAshPct;
            if (heraldIcePct != 0) values[Stat.HeraldOfIceBuffEffectPlusPct] = heraldIcePct;
            if (heraldLightPct != 0) values[Stat.HeraldOfLightBuffEffectPlusPct] = heraldLightPct;
            if (heraldAgonyPct != 0) values[Stat.HeraldOfAgonyBuffEffectPlusPct] = heraldAgonyPct;
            if (heraldOfDoom != 0) values[Stat.KeystoneHeraldOfDoom] = heraldOfDoom;
            if (lifePerAbyssal != 0) values[Stat.MaximumLifePlusPctPerAbyssalJewelAffectingYou] = lifePerAbyssal;
            if (manaPerAbyssal != 0) values[Stat.MaximumManaPlusPctPerAbyssalJewelAffectingYou] = manaPerAbyssal;
            return values;
        });

        try
        {
            // 1. minion_maximum_life_%_to_add_as_maximum_energy_shield (GolemModifiers + GolemPools.Calculate).
            var zombieVariety = Game.Monsters.Find("Metadata/Monsters/RaisedZombies/RaisedZombieStandard")!;
            var zombieDef = new GolemCatalog.Definition(0, "RaiseZombie", "Zombie", zombieVariety.Id, 0, [], false, false, IsGolem: false);
            var zombie = new GolemState.Golem(1, null!, zombieDef, 1);
            var basePools = Game.GolemPools.Calculate(Game.Monsters, zombieVariety, 70, zombie,
                new Dictionary<uint, int>(), Game.GolemModifiers(player, zombie, new Dictionary<uint, int>()).Effects);
            var esPlayerStats = new Dictionary<uint, int> { [Stat.MinionMaximumLifePctToAddAsMaximumEnergyShield] = 20 };
            var esPools = Game.GolemPools.Calculate(Game.Monsters, zombieVariety, 70, zombie,
                esPlayerStats, Game.GolemModifiers(player, zombie, esPlayerStats).Effects);
            Assert.Equal(0, basePools.MaximumEnergyShield);
            Assert.Equal(esPools.MaximumLife * 0.2, esPools.MaximumEnergyShield, 4);

            // 2. flasks_%_chance_to_not_consume_charges through real Game.UseFlask / SpendFlask.
            var items = Game.ItemsOf(player);
            foreach (var existingFlask in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existingFlask.Id);
            var flaskType = Program.Items.Find("Quicksilver Flask")!;
            var flaskCharges = Program.Items.FlaskChargesOf(flaskType)!;
            var flaskItem = ItemCatalog.Create(flaskType) with { Charges = flaskCharges.MaxCharges };
            uint quicksilverId = items.NewItemId();
            items.Put(PlayerInventories.Flask, new(quicksilverId, 0, 0, flaskItem));

            flaskNoConsumePct = 100;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            await Game.UseFlask(player, 0);
            Assert.Equal(flaskCharges.MaxCharges, items.Items(PlayerInventories.Flask).Single().Item.Charges);
            Assert.NotNull(player.UtilityFlaskEffects.Of(quicksilverId));

            flaskNoConsumePct = 0;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            await Game.UseFlask(player, 0);
            Assert.Equal(flaskCharges.MaxCharges - flaskCharges.ChargesPerUse,
                items.Items(PlayerInventories.Flask).Single().Item.Charges);

            items.Change(PlayerInventories.Flask, quicksilverId, i => i with { Charges = 0 });
            flaskNoConsumePct = 100;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            int beforeEmptyUse = items.Items(PlayerInventories.Flask).Single().Item.Charges;
            await Game.UseFlask(player, 0);
            Assert.Equal(0, beforeEmptyUse);
            Assert.Equal(0, items.Items(PlayerInventories.Flask).Single().Item.Charges);
            flaskNoConsumePct = 0;

            // 3. additional_poison_chance_%_when_inflicting_poison.
            var poisonTarget = new SpawnedMonster("poison dummy", new(104, 100, 0), 0, 0, 1_000_000)
            { Hostile = true, Rarity = MonsterRarity.Normal };
            player.Area.Monsters[901] = poisonTarget;
            var poisonSettings = new MonsterPoisons.Settings(100, 10, 10, 10, 10, 2);
            var hitPacket = DamagePacket.Of(DamageType.Chaos, 100, 100);
            var poisonStats = new Dictionary<uint, int> { [Stat.BaseChanceToPoisonOnHitPct] = 100 };
            Game.AilmentsOnHitLocked(player, 901, poisonTarget, hitPacket, false, false, 100,
                poisonStats, null, clock.At, new Random(1), poison: poisonSettings);
            Assert.Equal(1, poisonTarget.Poisons.Stacks(clock.At));

            poisonStats[Stat.AdditionalPoisonChancePctWhenInflictingPoison] = 100;
            Game.AilmentsOnHitLocked(player, 901, poisonTarget, hitPacket, false, false, 100,
                poisonStats, null, clock.At, new Random(1), poison: poisonSettings);
            Assert.Equal(3, poisonTarget.Poisons.Stacks(clock.At));

            // >100% chance is capped at 100% (one additional poison per hit, no overflow).
            poisonStats[Stat.AdditionalPoisonChancePctWhenInflictingPoison] = 200;
            Game.AilmentsOnHitLocked(player, 901, poisonTarget, hitPacket, false, false, 100,
                poisonStats, null, clock.At, new Random(1), poison: poisonSettings);
            Assert.Equal(5, poisonTarget.Poisons.Stacks(clock.At));

            poisonStats[Stat.CannotInflictAdditionalPoisons] = 1;
            Game.AilmentsOnHitLocked(player, 901, poisonTarget, hitPacket, false, false, 100,
                poisonStats, null, clock.At, new Random(1), poison: poisonSettings);
            Assert.Equal(6, poisonTarget.Poisons.Stacks(clock.At));

            // 4. gain_maximum_endurance_charges_on_endurance_charge_gained_%_chance respecting ChargeMaxima.LimitsOf.
            var chargeStats = new Dictionary<uint, int>
            {
                [Stat.MaxEnduranceCharges] = 2,
                [Stat.GainMaximumEnduranceChargesOnEnduranceChargeGainedPctChance] = 100,
            };
            int ReadCharge(uint k) => chargeStats.GetValueOrDefault(k);
            var chargeSession = new ChargeSession();
            chargeSession.Observe(ReadCharge);
            chargeSession.Admit(1, [new ChargeEvent.Grant(ChargeType.Endurance, 1, "test")],
                ReadCharge, () => default, alive: true, new Random(1));
            Assert.Equal(ChargeMaxima.Of(ChargeType.Endurance, ReadCharge), chargeSession.Effective(ChargeType.Endurance));
            Assert.Equal(5, chargeSession.Effective(ChargeType.Endurance));

            // 5. enemies_you_blind_have_critical_strike_chance_+%.
            var critStats = new Dictionary<uint, int> { [Stat.CriticalStrikeChancePlusPct] = 1900 };
            var attacker = new SpawnedMonster("crit mob", new(101, 100, 0), 0, 0, 100_000)
            {
                Hostile = true,
                Rarity = MonsterRarity.Normal,
                Mods = new MonsterModSet([], [], new MonsterModEffects(critStats)),
            };
            attacker.ObjectId = 902;
            player.Area.Monsters[902] = attacker;
            var mobAttack = new MonsterAttack(1, 1.0, 10, DamagePacket.Of(DamageType.Physical, 10, 10));
            blindEnemyCritPct = -2000;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            var unblindedHit = Game.CommitMonsterHitLocked(player, 902, attacker, mobAttack, clock.At,
                (101, 100), (100, 100), checkRange: false);
            Assert.NotNull(unblindedHit);
            Assert.True(unblindedHit!.Critical);

            Assert.True(Game.InflictMonsterBlind(player, 902, attacker, clock.At, (100, 0, 4)));
            var blindedHit = Game.CommitMonsterHitLocked(player, 902, attacker, mobAttack, clock.At,
                (101, 100), (100, 100), checkRange: false);
            Assert.NotNull(blindedHit);
            Assert.False(blindedHit!.Critical);

            attacker = new SpawnedMonster("normal mob", new(101, 100, 0), 0, 0, 100_000)
            { Hostile = true, Rarity = MonsterRarity.Normal };
            attacker.ObjectId = 903;
            player.Area.Monsters[903] = attacker;
            blindEnemyCritPct = -100;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            Assert.True(Game.InflictMonsterBlind(player, 903, attacker, clock.At, (100, 0, 4)));
            for (int i = 0; i < 40; i++)
            {
                player.PlayerLife = player.PlayerMaxLife;
                var hit = Game.CommitMonsterHitLocked(player, 903, attacker, mobAttack, clock.At,
                    (101, 100), (100, 100), checkRange: false);
                Assert.NotNull(hit);
                Assert.False(hit!.Critical);
            }
            blindEnemyCritPct = 0;

            // 6. Per-Herald buff effect stats + keystone_herald_of_doom (Lone Messenger).
            //    Use body armour + weapon so all 5 gems fit in socketed links.
            player.Pools = new(100, 5000, 5000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000);
            var armourType = Program.Items.Find("Plate Vest")!;
            var armour = ItemCatalog.Create(armourType) with
            {
                Sockets =
                [
                    new(SocketColour.White, Gem("Herald of Ash", 20)),
                    new(SocketColour.White, Gem("Herald of Ice", 20)),
                    new(SocketColour.White, Gem("Herald of Purity", 20)),
                    new(SocketColour.White, Gem("Herald of Agony", 20)),
                ],
                Links = [4],
            };
            items.Add(PlayerInventories.BodyArmour, 0, 0, armour);
            fixture.Equip(("Grace", 20));
            var gems = Game.GemSkillEffects(player).ToDictionary(g => g.Name, g => g);
            ushort graceId = gems["Grace"].Id;

            async Task Toggle(string name)
            {
                var g = gems[name];
                var res = Game.SupportedReservationCost(player, g.Id);
                Assert.NotNull(res);
                Assert.True(await Game.ToggleAura(player, g.Id, g.Effect, g.Name, res!.Value, g.Level, g.Quality));
            }
            await Toggle("Herald of Ash");
            await Toggle("Herald of Ice");
            await Toggle("Herald of Purity");
            await Toggle("Herald of Agony");
            await Toggle("Grace");

            int StatOf(uint stat) => Game.FinalPlayerStats(player).FirstOrDefault(s => s.Item1 == stat).Item2;
            int baseAshFire = StatOf(Stat.PhysicalDamagePctToAddAsFire);
            int baseIceCold = StatOf(Stat.AttackMinimumAddedColdDamage);
            int basePurityPhys = StatOf(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal);
            int baseAgonyPoison = StatOf(Stat.HeraldOfAgonyPoisonDamagePlusPctFinal);
            Assert.True(baseAshFire > 0 && baseIceCold > 0 && basePurityPhys > 0 && baseAgonyPoison > 0);
            Assert.Contains(player.Auras.Values, a => a.EffectId == "Grace");

            heraldAshPct = 100;
            heraldIcePct = 100;
            heraldLightPct = 100;
            heraldAgonyPct = 100;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            Assert.Equal(baseAshFire * 2, StatOf(Stat.PhysicalDamagePctToAddAsFire));
            Assert.Equal(baseIceCold * 2, StatOf(Stat.AttackMinimumAddedColdDamage));
            Assert.Equal(basePurityPhys * 2, StatOf(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal));
            Assert.Equal(baseAgonyPoison * 2, StatOf(Stat.HeraldOfAgonyPoisonDamagePlusPctFinal));

            var baseIceHit = Game.ReservationHitPacket(player, player.Auras.Values.Single(a => a.EffectId == "HeraldOfIce"));

            heraldOfDoom = 1;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            Game.ReconcileOwnAuras(player, validateSkills: true);
            Assert.DoesNotContain(player.Auras.Values, a => a.EffectId == "Grace");
            Assert.True(Game.OwnAuraSkillRestricted(player, gems["Grace"].Effect, graceId));
            // Lone Messenger: "You can only have one Herald" — trims excess Heralds and refuses adding a second.
            var remainingHerald = Assert.Single(player.Auras.Values, a => a.IsHerald);
            Assert.Equal("HeraldOfAsh", remainingHerald.EffectId);
            var iceGem = gems["Herald of Ice"];
            var iceRes = Game.SupportedReservationCost(player, iceGem.Id)!.Value;
            Assert.False(await Game.ToggleAura(player, iceGem.Id, iceGem.Effect, iceGem.Name, iceRes, iceGem.Level, iceGem.Quality));
            Assert.Equal((int)Math.Round(baseAshFire * 2 * 1.5, MidpointRounding.AwayFromZero), StatOf(Stat.PhysicalDamagePctToAddAsFire));
            Assert.Equal(0, StatOf(Stat.AttackMinimumAddedColdDamage));
            Assert.Equal(0, StatOf(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal));
            Assert.Equal(0, StatOf(Stat.HeraldOfAgonyPoisonDamagePlusPctFinal));

            // Turn off Ash, turn on Ice: verify 50% more buff effect + 100% more Herald hit damage on Ice.
            var ashGem = gems["Herald of Ash"];
            var ashRes = Game.SupportedReservationCost(player, ashGem.Id)!.Value;
            Assert.True(await Game.ToggleAura(player, ashGem.Id, ashGem.Effect, ashGem.Name, ashRes, ashGem.Level, ashGem.Quality));
            Assert.True(await Game.ToggleAura(player, iceGem.Id, iceGem.Effect, iceGem.Name, iceRes, iceGem.Level, iceGem.Quality));
            Assert.Equal((int)Math.Round(baseIceCold * 2 * 1.5, MidpointRounding.AwayFromZero), StatOf(Stat.AttackMinimumAddedColdDamage));
            var loneIceHit = Game.ReservationHitPacket(player, player.Auras.Values.Single(a => a.EffectId == "HeraldOfIce"));
            Assert.Equal(baseIceHit.MinTotal * 2, loneIceHit.MinTotal, 4);
            heraldAshPct = heraldIcePct = heraldLightPct = heraldAgonyPct = heraldOfDoom = 0;

            // 7. maximum_life_+%_per_abyssal_jewel_affecting_you & maximum_mana_+%_per_abyssal_jewel_affecting_you.
            var eye = ItemCatalog.Create(Program.Items.Find("Murderous Eye Jewel")!);
            var jewelNode = Program.Passives.JewelNodeForSlot(1)!.Value;
            player.Character.Passives.Add(jewelNode);
            items.Put(PlayerInventories.PassiveJewels, new(items.NewItemId(), 1, 0, eye));
            var vise = ItemCatalog.Create(Program.Items.Find("Stygian Vise")!);
            vise = vise with { Sockets = [vise.Sockets[0] with { Gem = eye }] };
            items.Add(PlayerInventories.Belt, 0, 0, vise);
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            var basePoolResult = Game.PoolsFor(player, 100);
            lifePerAbyssal = 10;
            manaPerAbyssal = 15;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            var boostedPoolResult = Game.PoolsFor(player, 100);
            Assert.True(boostedPoolResult.Life > basePoolResult.Life);
            Assert.True(boostedPoolResult.Mana > basePoolResult.Mana);
            var bonusDiff = Game.PassiveBonus(new Dictionary<uint, int>
            {
                [Stat.NumberOfAbyssJewels] = 2,
                [Stat.MaximumLifePlusPctPerAbyssalJewelAffectingYou] = 10,
                [Stat.MaximumManaPlusPctPerAbyssalJewelAffectingYou] = 15,
            }, default, default);
            Assert.Equal(20, bonusDiff.LifePct);
            Assert.Equal(30, bonusDiff.ManaPct);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public async Task Keystone_barbed_tips_and_support_gem_p1_stats_work_end_to_end()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock();
        var previous = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);

        int barbedTips = 0;
        int rageMinPer10 = 0;
        int rageMaxPer10 = 0;
        int rageMinAt10 = 0;
        int rageMaxAt10 = 0;
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            if (barbedTips != 0) values[Stat.KeystoneBarbedTips] = barbedTips;
            if (rageMinPer10 != 0) values[Stat.AttackMinimumAddedPhysicalDamagePer10Rage] = rageMinPer10;
            if (rageMaxPer10 != 0) values[Stat.AttackMaximumAddedPhysicalDamagePer10Rage] = rageMaxPer10;
            if (rageMinAt10 != 0) values[Stat.AttackMinimumAddedPhysicalDamageWithAtLeast10Rage] = rageMinAt10;
            if (rageMaxAt10 != 0) values[Stat.AttackMaximumAddedPhysicalDamageWithAtLeast10Rage] = rageMaxAt10;
            return values;
        });

        try
        {
            // 1. keystone_barbed_tips: cannot pierce/fork/chain + attack projectiles always bleed, maim, knock back.
            var items = Game.ItemsOf(player);
            var bow = ItemCatalog.Create(Program.Items.Find("Short Bow")!);
            var oldWeapon = items.Items(PlayerInventories.Weapon1).Single();
            items.Remove(PlayerInventories.Weapon1, oldWeapon.Id);
            items.Add(PlayerInventories.Weapon1, 0, 0, bow);

            ushort splitArrowId = Assert.Single(fixture.Equip(("Split Arrow", 20), ("Pierce Support", 20), ("Fork Support", 20), ("Chain Support", 20)));
            var panelStats = new Dictionary<uint, int>(Game.SupportedSkill(player, splitArrowId).Stats);
            Game.ApplyProjectilePanelStats(Game.SupportedSkill(player, splitArrowId).Effect, panelStats);
            Assert.Equal(0, panelStats[Stat.VirtualProjectilesCannotPierce]);
            Assert.Equal(0, panelStats[Stat.VirtualProjectilesCannotFork]);
            Assert.Equal(0, panelStats[Stat.VirtualProjectilesCannotChain]);

            barbedTips = 1;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            var barbedPanel = new Dictionary<uint, int>(Game.SupportedSkill(player, splitArrowId).Stats)
            {
                [Stat.KeystoneBarbedTips] = 1,
            };
            Game.ApplyProjectilePanelStats(Game.SupportedSkill(player, splitArrowId).Effect, barbedPanel);
            Assert.Equal(1, barbedPanel[Stat.VirtualProjectilesCannotPierce]);
            Assert.Equal(1, barbedPanel[Stat.VirtualProjectilesCannotFork]);
            Assert.Equal(1, barbedPanel[Stat.VirtualProjectilesCannotChain]);
            Assert.Equal(0, barbedPanel[Stat.ProjectileNumberOfTargetsToPierce]);
            Assert.Equal(0, barbedPanel[Stat.VirtualNumberOfForksForProjectilesFinal]);
            Assert.Equal(0, barbedPanel[Stat.VirtualNumberOfChainsForProjectiles]);
            var barbedSelected = PanelStats.Selected(
                k => k == Stat.KeystoneBarbedTips ? 1 : 0, _ => 0, mainProjectileAttack: true)
                .ToDictionary(x => x.Stat, x => x.Value);
            Assert.Equal(100, barbedSelected[Stat.VirtualTotalMainHandChanceToBleedOnHitPct]);
            Assert.Equal(100, barbedSelected[Stat.MainHandMaimOnHitPct]);

            var target = new SpawnedMonster("barbed dummy", new(115, 100, 0), 0, 0, 1_000_000)
            { Hostile = true, Rarity = MonsterRarity.Normal };
            player.Area.Monsters[910] = target;
            target.Walk.Teleport(115, 100, clock.At);

            Assert.True(await Game.CastGemSkill(player, splitArrowId, (100, 100), (115, 100), sequence: 1));
            for (int step = 0; step < 200; step++)
            {
                clock.At += 0.01;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                if (target.Bleeds.Burning) break;
            }
            Assert.True(target.Bleeds.Burning);
            Assert.True(target.MaimedUntil > clock.At);
            Assert.True(target.Walk.Position(clock.At).X > 115 || target.KnockbackPending is not null);
            barbedTips = 0;

            // 2. Rage Support 4 added physical damage stats (per 10 Rage & at least 10 Rage).
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            double physBeforeRage = Game.SupportedHitFor(player, splitArrowId, suppress: false)[DamageType.Physical].Min;

            rageMinPer10 = 10;
            rageMaxPer10 = 20;
            rageMinAt10 = 30;
            rageMaxAt10 = 50;
            player.Rage.Clear();
            player.Rage.Gain(5, clock.At, new());
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            double physAt5Rage = Game.SupportedHitFor(player, splitArrowId, suppress: false)[DamageType.Physical].Min;
            Assert.Equal(physBeforeRage * 1.05, physAt5Rage, 6);

            player.Rage.Gain(20, clock.At, new()); // 25 Rage -> 2 * 10 + 30 = +50 min flat (before effectiveness/scaling)
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            var hitAt25Rage = Game.SupportedHitFor(player, splitArrowId, suppress: false)[DamageType.Physical];
            Assert.True(hitAt25Rage.Min > physBeforeRage * 1.25 * 2);
            Assert.True(hitAt25Rage.Max - hitAt25Rage.Min > 50);

            var spellAdded = DamageStats.RawAdded(DamagePacket.Empty, key => key switch
            {
                Stat.CurrentRage => 25,
                Stat.EffectiveRageForPerRageEffects => 25,
                Stat.AttackMinimumAddedPhysicalDamagePer10Rage => 10,
                Stat.AttackMaximumAddedPhysicalDamagePer10Rage => 20,
                Stat.AttackMinimumAddedPhysicalDamageWithAtLeast10Rage => 30,
                Stat.AttackMaximumAddedPhysicalDamageWithAtLeast10Rage => 50,
                _ => 0,
            }, spell: true);
            Assert.Equal(0, spellAdded.MinTotal);
            rageMinPer10 = rageMaxPer10 = rageMinAt10 = rageMaxAt10 = 0;
            player.Rage.Clear();

            // 3. disable_skill_if_melee_attack & disable_skill_if_weapon_not_bow.
            //    Use weapon/skill pairs that pass WeaponRestricted so the support disable rules are tested directly.
            var sword = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!);
            var wand = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1")!);
            void EquipWeapon(Item weapon)
            {
                var current = items.Items(PlayerInventories.Weapon1).Single();
                items.Change(PlayerInventories.Weapon1, current.Id, i => weapon with { Sockets = i.Sockets, Links = i.Links });
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            }

            EquipWeapon(sword);
            ushort bladeTrap = Assert.Single(fixture.Equip(("Blade Trap", 1)));
            var bladeTrapGem = Game.GemSkillEffects(player).Single(g => g.Id == bladeTrap);
            Assert.Null(Game.WeaponRestricted(player, bladeTrapGem.Effect));
            Assert.Null(Game.GemSkillInstanceDisabled(player, bladeTrapGem.Effect, bladeTrap));

            ushort bladeTrapMine = Assert.Single(fixture.Equip(("Blade Trap", 1), ("High-Impact Mine Support", 1)));
            var bladeTrapMineGem = Game.GemSkillEffects(player).Single(g => g.Id == bladeTrapMine);
            Assert.Null(Game.WeaponRestricted(player, bladeTrapMineGem.Effect));
            Assert.Contains("melee weapons", Game.GemSkillInstanceDisabled(player, bladeTrapMineGem.Effect, bladeTrapMine));

            ushort fireballMine = Assert.Single(fixture.Equip(("Fireball", 1), ("High-Impact Mine Support", 1)));
            var fireballMineGem = Game.GemSkillEffects(player).Single(g => g.Id == fireballMine);
            Assert.Null(Game.GemSkillInstanceDisabled(player, fireballMineGem.Effect, fireballMine));

            EquipWeapon(wand);
            ushort frenzyMirage = Assert.Single(fixture.Equip(("Frenzy", 1), ("Mirage Archer Support", 1)));
            var frenzyMirageGem = Game.GemSkillEffects(player).Single(g => g.Id == frenzyMirage);
            Assert.Null(Game.WeaponRestricted(player, frenzyMirageGem.Effect));
            Assert.Contains("requires a bow", Game.GemSkillInstanceDisabled(player, frenzyMirageGem.Effect, frenzyMirage));

            EquipWeapon(bow);
            Assert.Null(Game.GemSkillInstanceDisabled(player, frenzyMirageGem.Effect, frenzyMirage));

            // 4. minimum_number_of_projectiles_to_fire_is_1 (Pinpoint / Locus Mine).
            var clampedProfile = GatewayProjectileSkillProfiles.Resolve("Fireball", "Metadata/Projectiles/Fireball",
                key => key switch
                {
                    Stat.NumberOfAdditionalProjectiles => -3,
                    Stat.MinimumNumberOfProjectilesToFireIs1 => 1,
                    _ => 0,
                }, 10, attack: false);
            Assert.Equal(1, clampedProfile.Count);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    static Item Gem(string name, int level)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(level),
        };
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
