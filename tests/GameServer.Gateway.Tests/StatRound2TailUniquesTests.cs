using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatRound2TailUniquesTests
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

    sealed class FixedRng : Random
    {
        public override int Next(int minValue, int maxValue) => minValue;
        public override double NextDouble() => 0.0;
    }

    [Fact]
    public void Tail_uniques_flasks_curses_and_dynamic_scaling_work_end_to_end()
    {
        ChargeEffects_UtilityFlasks_Curses_And_AlreadyWired_Uniques_Operate_EndToEnd();
        DynamicScaling_CurseHistory_And_ElementalGemHelpers_Evaluate_Accurately();
        MantraTracksBuffChangesInTheStatFrame();
        AssertDefiledForcesRefreshesAnExistingIgnite();
    }

    static void AssertDefiledForcesRefreshesAnExistingIgnite()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        ushort skill = Assert.Single(fixture.Equip(("Elemental Weakness", 20)));
        var curse = Game.SupportedSkill(player, skill);
        var monster = new SpawnedMonster("curse target", new(110, 100, 0), 0, 0, 100_000) { Hostile = true };
        double now = Game.AreaTime(player);
        var defiledForces = new Dictionary<uint, int> { [Stat.RefreshDurationOfShockChillIgniteOnEnemyWhenCursingEnemy] = 1 };

        Assert.True(monster.Ignites.Add(now, 100, 4));
        Assert.True(Game.ApplyCurseLocked(player, monster, skill, now + 3, aura: false, captured: curse, sources: defiledForces));
        Assert.True(monster.Ignites.IgnitedAt(now + 5));
        Assert.False(monster.Ignites.IgnitedAt(now + 7.1));
    }


    static void MantraTracksBuffChangesInTheStatFrame()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        int slot = Enumerable.Range(0, 60).First(s => Program.Passives.JewelNodeForSlot(s).HasValue);
        player.Character.Passives.Add(Program.Passives.JewelNodeForSlot(slot)!.Value);
        var mantra = ItemCatalog.Create(Program.Items.Find("Crimson Jewel")!) with
        {
            Rarity = ItemRarity.Unique, Identified = true,
            Mods = [new(ModSection.Explicit, Program.Items.Mods.ById("FireDamagePerBuffUniqueJewel17")!.Hash, [4, 10])],
        };
        Game.ItemsOf(player).Put(PlayerInventories.PassiveJewels, new(107, (byte)slot, 0, mantra));
        var updates = new PlayerUpdatesState(fixture.Lifetime, Game.PlayerUpdatesSchedule);
        player.PlayerUpdatesState = updates;
        try
        {
            Assert.True(player.PlayerUpdatesWorker.TryStart(player, updates.Rules, null, updates, out updates.Generation));
            Game.StepPlayerStats(player);
            Game.StepPlayerStats(player);
            Assert.True(Game.StatsPublishedByFrame(player));
            int before = Game.PlayerStat(player, Stat.AttackMinimumAddedFireDamage);
            player.Area.Buffs.Set(player.Id, new(1302, player.Id));
            Game.StepPlayerStats(player);
            Assert.Equal(before + 4, Game.PlayerStat(player, Stat.AttackMinimumAddedFireDamage));
            player.Area.Buffs.Clear(player.Id, 1302, player.Id);
            Game.StepPlayerStats(player);
            Assert.Equal(before, Game.PlayerStat(player, Stat.AttackMinimumAddedFireDamage));
        }
        finally { player.RetirePlayerUpdates(); }
    }

    static void ChargeEffects_UtilityFlasks_Curses_And_AlreadyWired_Uniques_Operate_EndToEnd()
    {
        // 1. Precursor's Emblem max-charge bonuses in the Game module (Charges.cs via CharacterPlayerStats).
        using (var chargeFixture = new TriggeredSummonTests.Fixture())
        {
            var cp = chargeFixture.Player;
            cp.PlayerLife = 1000;
            var ringBase = ItemCatalog.Create(Program.Items.Find("Iron Ring")!);
            var mods = Program.Items.Mods;
            ushort stunMod = mods.All.First(m => m.Stats.Any(s => s.Id == Stat.CannotBeStunnedWhileAtMaxEnduranceCharges)).Hash;
            ushort vpMod = mods.All.First(m => m.Stats.Any(s => s.Id == Stat.GainVaalPactWhileAtMaximumEnduranceCharges)).Hash;
            ushort momMod = mods.All.First(m => m.Stats.Any(s => s.Id == Stat.GainMindOverMatterWhileAtMaximumPowerCharges)).Hash;
            var precursorRing = ringBase with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    new(ModSection.Explicit, stunMod, [1]),
                    new(ModSection.Explicit, vpMod, [1]),
                    new(ModSection.Explicit, momMod, [1]),
                ],
            };
            Game.ItemsOf(cp).Put(PlayerInventories.Ring1, new(301, 0, 0, precursorRing));
            var charges = Game.ChargesOf(cp);
            var endLimits = charges.Limits(ChargeType.Endurance);
            var powLimits = charges.Limits(ChargeType.Power);

            // Below max: none active.
            charges.State.Set(ChargeType.Endurance, endLimits.Maximum - 1, 0, endLimits);
            charges.State.Set(ChargeType.Power, powLimits.Maximum - 1, 0, powLimits);
            cp.MarkStatsDirty(StatInput.Items);
            var belowMax = Game.CharacterPlayerStats(cp);
            Assert.Equal(0, belowMax.GetValueOrDefault(Stat.BaseCannotBeStunned));
            Assert.Equal(0, belowMax.GetValueOrDefault(Stat.KeystoneVaalPact));
            Assert.Equal(0, belowMax.GetValueOrDefault(Stat.KeystoneManaShield));

            // At max ordinary charges: all 3 active.
            charges.State.Set(ChargeType.Endurance, endLimits.Maximum, 0, endLimits);
            charges.State.Set(ChargeType.Power, powLimits.Maximum, 0, powLimits);
            cp.MarkStatsDirty(StatInput.Items);
            var atMax = Game.CharacterPlayerStats(cp);
            Assert.Equal(1, atMax[Stat.BaseCannotBeStunned]);
            Assert.Equal(1, atMax[Stat.KeystoneVaalPact]);
            Assert.Equal(1, atMax[Stat.KeystoneManaShield]);

            // Converted charges do not count as standard maximum charges.
            var brutalMod = mods.All.First(m => m.Stats.Any(s => s.Id == Charges.ConversionFlag(ChargeType.Endurance))).Hash;
            var absorptionMod = mods.All.First(m => m.Stats.Any(s => s.Id == Charges.ConversionFlag(ChargeType.Power))).Hash;
            Game.ItemsOf(cp).Put(PlayerInventories.Belt, new(302, 0, 0, ItemCatalog.Create(Program.Items.Find("Leather Belt")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [new(ModSection.Explicit, brutalMod, [1]), new(ModSection.Explicit, absorptionMod, [1])],
            }));
            cp.MarkStatsDirty(StatInput.Items);
            var convertedMax = Game.CharacterPlayerStats(cp);
            Assert.Equal(0, convertedMax.GetValueOrDefault(Stat.BaseCannotBeStunned));
            Assert.Equal(0, convertedMax.GetValueOrDefault(Stat.KeystoneVaalPact));
            Assert.Equal(0, convertedMax.GetValueOrDefault(Stat.KeystoneManaShield));
        }

        // 2. Precursor's Emblem gain-to-maximum chances via ChargeSession.
        var session = new ChargeSession();
        var toMaxStats = new Dictionary<uint, int>
        {
            [Stat.GainMaximumPowerChargesOnPowerChargeGainedPctChance] = 100,
            [Stat.GainMaximumFrenzyChargesOnFrenzyChargeGainedPctChance] = 100,
        };
        session.Observe(k => toMaxStats.GetValueOrDefault(k));
        session.Enqueue(new ChargeEvent.Grant(ChargeType.Power, 1, "test"));
        session.Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, 1, "test"));
        session.Step(10.0, k => toMaxStats.GetValueOrDefault(k), () => default, alive: true, moving: false, inTown: false, new FixedRng());
        Assert.Equal(3, session.Effective(ChargeType.Power));
        Assert.Equal(3, session.Effective(ChargeType.Frenzy));

        // 3. Cinderswallow Urn / Betrayal veiled flask stats through UtilityFlasks.DuringEffectSources & RawStats.
        var flaskLocal = new Dictionary<uint, int>
        {
            [Stat.LocalFlaskLifeRegenerationPerMinutePctDuringFlaskEffect] = 180,
            [Stat.LocalFlaskNumberOfAdditionalCursesAllowedDuringEffect] = 1,
            [Stat.LocalFlaskPhysicalDamageCanIgniteDuringEffect] = 1,
            [Stat.LocalFlaskIgnitedEnemiesDuringEffectHaveMalediction] = 1,
            [Stat.LocalFlaskLifeLeechOnDamageTakenPctPermyriadDuringFlaskEffect] = 1500,
        };
        var flaskSources = UtilityFlasks.DuringEffectSources(flaskLocal, 1.0);
        var flaskRaw = UtilityFlasks.RawStats(flaskSources.Select(s => (s.Stat, s.Value)), Program.Stats)
            .ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(180, flaskRaw[Stat.LifeRegenerationRatePerMinutePct]);
        Assert.Equal(1, flaskRaw[Stat.NumberOfAdditionalCursesAllowed]);
        Assert.Equal(1, flaskRaw[Stat.BasePhysicalDamageCanIgnite]);
        Assert.Equal(1, flaskRaw[Stat.IgnitedEnemiesHaveMalediction]);
        Assert.Equal(1500, flaskRaw[Stat.LifeLeechOnDamageTakenPctPermyriad]);

        // 4. Watcher's Eye Grace/Discipline via ItemModStats + StatConditions.
        var items = Program.Items;
        var watcher = ItemCatalog.Create(items.Find("Prismatic Jewel")!) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods =
            [
                new(ModSection.Explicit, items.Mods.ById("GraceBlindEnemiesWhenHit")!.Hash, [40]),
                new(ModSection.Explicit, items.Mods.ById("DisciplineEnergyShieldRegen")!.Hash, [120]),
            ],
        };
        var noAuras = ItemModStats.Global([watcher], items.Mods, Program.Stats,
            new StatConditions.Subject(Auras: new HashSet<string>(StringComparer.Ordinal)));
        Assert.Equal(0, noAuras.GetValueOrDefault(Stat.BlindEnemiesWhenHitPctChance));
        Assert.Equal(0, noAuras.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinutePct));

        var graceAndDiscipline = ItemModStats.Global([watcher], items.Mods, Program.Stats,
            new StatConditions.Subject(Auras: new HashSet<string>(["grace", "discipline"], StringComparer.Ordinal)));
        Assert.Equal(40, graceAndDiscipline[Stat.BlindEnemiesWhenHitPctChance]);
        Assert.Equal(120, graceAndDiscipline[Stat.BaseEnergyShieldRegenerationRatePerMinutePct]);

        // 5. Live Player fixture: LeechOnHitTakenLocked, Curses (additional curse + TargetsAreUnaffectedByYourHexes),
        //    BaseSpellProjectileBlockPct panel/pool projection, and StationaryArmour.
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var player = fixture.Player;
            player.Pools = Game.PoolsFor(player, 80);
            player.PlayerLife = 1000;
            Game.ConfigureLeech(player, _ => 0, onLowLife: false);

            // Activate a live utility flask carrying Cinderswallow's physical-ignite, Malediction, and leech-on-hit-taken crafts.
            var silverFlask = new UtilityFlasks.Utility(0, 0, "flask_utility_silver", [], 10.0, 20, 60);
            player.UtilityFlaskEffects.Start(new UtilityFlasks.Active(
                ItemId: 777, Slot: 0, Name: "Cinderswallow Urn", Flask: silverFlask, Buff: 1, ExtraBuff: null,
                Stats: flaskSources, Started: clock.At, Ends: clock.At + 10.0));

            // 5a. Nonlethal Boneshatter-style physical self-hit through ApplySelfHitLocked creates active life leech.
            player.PlayerLife = 600;
            Game.ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Physical, 150, 150), clock.At);
            Assert.True(player.PlayerLife > 0);
            Assert.True(Game.LeechOf(player).Active(clock.At).Life);

            // 5a-2. Partially blocked hit that still deals damage (Glancing Blows 65% taken) still triggers Cinderswallow leech,
            //       whereas a fully blocked 0-damage hit does not.
            Game.LeechOf(player).Clear(clock.At);
            player.PlayerLife = 600;
            player.IncomingHitRandom = new FixedRng();
            ushort glancingMod = items.Mods.ById("KeystoneGlancingBlowsUnique__1___")!.Hash;
            ushort blockChanceMod = items.Mods.All.First(m => m.Stats.Any(s => s.Id == Stat.AdditionalBlockPct)).Hash;
            Game.ItemsOf(player).Put(PlayerInventories.Ring2, new(355, 0, 0, ItemCatalog.Create(items.Find("Iron Ring")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [new(ModSection.Explicit, blockChanceMod, [75]), new(ModSection.Explicit, glancingMod, [1])],
            }));
            player.MarkStatsDirty(StatInput.Items);
            player.Pools = Game.PoolsFor(player, 80) with { Life = 1000 };
            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 200, block: true, spell: false, suppress: false, out var partialBlock));
            Assert.True(partialBlock.Blocked && partialBlock.Damage > 0, $"Expected blocked hit with damage > 0, got blocked={partialBlock.Blocked}, dmg={partialBlock.Damage}");
            Assert.True(Game.LeechOf(player).Active(clock.At).Life);

            Game.ItemsOf(player).Remove(PlayerInventories.Ring2, 355);
            Game.ItemsOf(player).Put(PlayerInventories.Ring2, new(356, 0, 0, ItemCatalog.Create(items.Find("Iron Ring")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [new(ModSection.Explicit, blockChanceMod, [75])],
            }));
            player.MarkStatsDirty(StatInput.Items);
            player.Pools = Game.PoolsFor(player, 80) with { Life = 1000 };
            Game.LeechOf(player).Clear(clock.At);
            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 200, block: true, spell: false, suppress: false, out var fullBlock));
            Assert.True(fullBlock.Blocked && fullBlock.Damage == 0);
            Assert.False(Game.LeechOf(player).Active(clock.At).Life);
            Game.ItemsOf(player).Remove(PlayerInventories.Ring2, 356);
            player.MarkStatsDirty(StatInput.Items);

            // 5b. Pure physical critical hit with Cinderswallow physical-ignite + Malediction crafts ignites and applies Malediction to an uncursed enemy.
            var purePhys = DamagePacket.Of(DamageType.Physical, 200, 200);
            var igniteRows = AilmentPanelStats.Compute(
                new AilmentPanelStats.Context(Hand: "main_hand", Spell: false),
                purePhys, new DamageConversion(), flaskRaw.GetValueOrDefault, 0);
            var igniteSettings = MonsterIgnites.Settings.From(igniteRows, "main_hand", flaskRaw.GetValueOrDefault);
            Assert.True(igniteSettings.CanIgnite(purePhys));
            Assert.True(igniteSettings.CriticalMin > 0);
            var igniteTarget = new SpawnedMonster("cinderswallow target", new(112, 100, 0), 0, 0, 100_000) { Hostile = true };
            player.Area.Monsters[501] = igniteTarget;
            Assert.NotNull(Game.IgniteOnHitLocked(player, 501, igniteTarget, igniteSettings, critical: true, clock.At, playerIgnite: true));
            Assert.True(igniteTarget.Ignites.IgnitedAt(clock.At));
            Assert.False(igniteTarget.HasCurses);
            Assert.True(igniteTarget.Ignites.HasMalediction(clock.At));
            Assert.Equal(1.10, Game.MonsterDamageTaken(igniteTarget, spell: false, clock.At, elemental: false, hit: true, chaos: false, overTime: false), 6);
            Game.EnemyDebuffsTick(player, clock.At).GetAwaiter().GetResult();
            Assert.True(player.Area.Buffs.Has(501, 1091, 501));
            player.Area.Monsters.Remove(501);

            // 5c. Minion Instability ignite must NOT receive the owner's Cinderswallow Malediction.
            var miTarget = new SpawnedMonster("mi target", new(102, 100, 0), 0, 0, 100_000) { Hostile = true };
            player.Area.Monsters[502] = miTarget;
            var miMonster = new SpawnedMonster("mi minion", new(100, 100, 0), 0, 0, 1000) { Hostile = false, Life = 200 };
            var miGolem = new GolemState.Golem(902, miMonster, Game.GolemData.Find("SummonFlameGolem")! with { Kind = "RagingSpirit" }, 0);
            miGolem.Player[Stat.KeystoneMinionInstability] = 1;
            miGolem.Player[Stat.RagingSpiritsAlwaysIgnite] = 1;
            Assert.True(Game.MinionInstabilityLocked(player, miGolem, clock.At));
            Assert.True(miTarget.Ignites.IgnitedAt(clock.At));
            Assert.False(miTarget.Ignites.HasMalediction(clock.At));
            Assert.Equal(1.0, Game.MonsterDamageTaken(miTarget, spell: false, clock.At, elemental: false, hit: true, chaos: false, overTime: false), 6);
            player.Area.Monsters.Remove(502);
            player.UtilityFlaskEffects.End(clock.At + 20.0, true, out _);

            var ids = fixture.Equip(("Vulnerability", 20), ("Elemental Weakness", 20));
            var vuln = Game.SupportedSkill(player, ids[0]);
            var ew = Game.SupportedSkill(player, ids[1]);
            var monster = new SpawnedMonster("curse target", new(110, 100, 0), 0, 0, 100_000) { Hostile = true };

            // Without extra curse limit: 2nd hex replaces 1st; Vulnerability reduces physical resistance / adds taken.
            Assert.True(Game.ApplyCurseLocked(player, monster, ids[0], clock.At, aura: false, captured: vuln,
                sources: new Dictionary<uint, int>()));
            Assert.True(monster.Effects[Stat.PhysicalDamageTakenPlusPct] > 0);
            Assert.True(Game.ApplyCurseLocked(player, monster, ids[1], clock.At, aura: false, captured: ew,
                sources: flaskRaw));
            // With NumberOfAdditionalCursesAllowed == 1 from flaskRaw: both curses coexist.
            Assert.Equal(2, monster.Curses.All.Count);

            // TargetsAreUnaffectedByYourHexes keeps the hex active while suppressing all recipient hex stats.
            var unaffectedTarget = new SpawnedMonster("unaffected", new(115, 100, 0), 0, 0, 100_000) { Hostile = true };
            var unaffectedStats = new Dictionary<uint, int> { [Stat.TargetsAreUnaffectedByYourHexes] = 1 };
            Assert.True(Game.ApplyCurseLocked(player, unaffectedTarget, ids[0], clock.At, aura: false, captured: vuln,
                sources: unaffectedStats));
            Assert.True(unaffectedTarget.Curses.HasActive(clock.At));
            Assert.Equal(0, unaffectedTarget.Effects[Stat.PhysicalDamageTakenPlusPct]);

            // Already-wired BaseSpellProjectileBlockPct panel projection.
            var blockPanel = PanelStats.FromPools(
                k => k == Stat.BaseSpellProjectileBlockPct ? 18 : 0,
                player.Pools with { SpellBlockChance = 20, SpellBlockChanceMax = 75 });
            Assert.Contains(blockPanel, p => p.Stat == Stat.SpellProjectileBlockPct && p.Value == 38);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    static void DynamicScaling_CurseHistory_And_ElementalGemHelpers_Evaluate_Accurately()
    {
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var player = fixture.Player;
            player.Pools = Game.PoolsFor(player, 80);

            // 1. Balance of Terror: Elemental Weakness cast in past 10s -> PhysicalDamagePctToAddAsRandomElement.
            var ewMod = Program.Items.Mods.ById("ElementalWeaknessPhysicalAsRandomElementUnique__1")!;
            var botJewel = ItemCatalog.Create(Program.Items.Find("Crimson Jewel")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [new(ModSection.Explicit, ewMod.Hash, [35])],
            };
            var emptyRecent = new StatConditions.Subject(Recent: new HashSet<string>(), KnownRecent: Game.TrackedItemRecentEvents);
            Assert.Equal(0, ItemModStats.Global([botJewel], Program.Items.Mods, Program.Stats, emptyRecent)
                .GetValueOrDefault(Stat.GainPlusPctPhysicalDamageAsRandomElementIfCastElementalWeaknessInPast10Seconds));

            Game.RecordCompletedCurseCast(player, "ElementalWeakness", 100.0);
            var activeRecent = new StatConditions.Subject(
                Recent: new HashSet<string>(player.RecentEvents.Snapshot(105.0)),
                KnownRecent: Game.TrackedItemRecentEvents);
            var itemHeld = ItemModStats.Global([botJewel], Program.Items.Mods, Program.Stats, activeRecent);
            Assert.Equal(35, itemHeld[Stat.GainPlusPctPhysicalDamageAsRandomElementIfCastElementalWeaknessInPast10Seconds]);

            var map = new PlainStatMap(new Dictionary<uint, int>(itemHeld));
            Game.ApplyCurseCastDamageBonuses(player, map, 105.0);
            Assert.Equal(35, map[Stat.PhysicalDamagePctToAddAsRandomElement]);

            var expiredMap = new PlainStatMap(new Dictionary<uint, int>(itemHeld));
            Game.ApplyCurseCastDamageBonuses(player, expiredMap, 111.0);
            Assert.Equal(0, expiredMap.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsRandomElement));

            // 2. Shield conversion helpers in DynamicScalingStats.
            var shieldStats = new Dictionary<uint, int>
            {
                [Stat.EvasionRatingPlusPer5MaximumEnergyShieldOnShield] = 20,
                [Stat.MaximumEnergyShieldPlusPer5ArmourOnShield] = 2,
            };
            var (evasionFromEs, esFromArmour) = DynamicScalingStats.ShieldConversionBonuses(
                shieldArmour: 254m, shieldEnergyShield: 54, k => shieldStats.GetValueOrDefault(k));
            Assert.Equal(200, evasionFromEs);  // (54 / 5) * 20 = 10 * 20
            Assert.Equal(100, esFromArmour);   // (254 / 5) * 2 = 50 * 2

            // 3. Mantra of Flames active buff counting & added fire damage.
            player.Auras[1] = new(1, 1, "Grace", "Grace", 1, 143, 0, 0, 20);
            player.Auras[2] = new(2, 2, "Determination", "Determination", 2, 142, 0, 0, 20);
            player.PassiveBuffs[1094] = 1; // Tailwind
            var buffMap = new PlainStatMap(new Dictionary<uint, int>
            {
                [Stat.MinimumAddedFireAttackDamagePerActiveBuff] = 4,
                [Stat.MaximumAddedFireAttackDamagePerActiveBuff] = 10,
                [Stat.MinimumAddedFireSpellDamagePerActiveBuff] = 2,
                [Stat.MaximumAddedFireSpellDamagePerActiveBuff] = 6,
                [Stat.CurrentFortification] = 10,
                [Stat.CurrentRage] = 50,
                [Stat.CurrentRampageStacks] = 100,
            });
            // Rage and Rampage are counters, not buffs, so only Grace + Determination + Tailwind + Fortification = 4 count.
            int buffCount = DynamicScalingStats.CountActiveBuffs(player, buffMap, clock.At);
            Assert.Equal(4, buffCount);
            DynamicScalingStats.ApplyActiveBuffStats(player, buffMap, clock.At);
            Assert.Equal(16, buffMap[Stat.AttackMinimumAddedFireDamage]);
            Assert.Equal(40, buffMap[Stat.AttackMaximumAddedFireDamage]);
            Assert.Equal(8, buffMap[Stat.SpellMinimumAddedFireDamage]);
            Assert.Equal(24, buffMap[Stat.SpellMaximumAddedFireDamage]);

            // 3b. Mantra of Flames counts guard buffs (Steelskin 1302, Immortal Call 110, Arcane Cloak 1484),
            //     Feeding Frenzy (1372), and Trauma (1873) with 0 heap allocation per CountActiveBuffs call.
            player.Auras.Clear();
            player.PassiveBuffs.Clear();
            var soleMantraBase = new Dictionary<uint, int>
            {
                [Stat.MinimumAddedFireAttackDamagePerActiveBuff] = 4,
                [Stat.MaximumAddedFireAttackDamagePerActiveBuff] = 10,
                [Stat.MinimumAddedFireSpellDamagePerActiveBuff] = 2,
                [Stat.MaximumAddedFireSpellDamagePerActiveBuff] = 6,
            };
            Assert.Equal(0, DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At));
            foreach (var (_, buffRow) in new[]
            {
                ("QuickGuard", (ushort)1302),
                ("ImmortalCall", (ushort)110),
                ("ArcaneCloak", (ushort)1484),
                ("FeedingFrenzy", (ushort)1372),
                ("Trauma", (ushort)1873),
            })
            {
                player.Area.Buffs.Set(player.Id, new(buffRow, player.Id, U68: Buff.Seconds(3.0)));
                var activeGuardMap = new PlainStatMap(new Dictionary<uint, int>(soleMantraBase));
                Assert.Equal(1, DynamicScalingStats.CountActiveBuffs(player, activeGuardMap, clock.At));
                DynamicScalingStats.ApplyActiveBuffStats(player, activeGuardMap, clock.At);
                Assert.Equal(4, activeGuardMap[Stat.AttackMinimumAddedFireDamage]);
                Assert.Equal(10, activeGuardMap[Stat.AttackMaximumAddedFireDamage]);
                Assert.Equal(2, activeGuardMap[Stat.SpellMinimumAddedFireDamage]);
                Assert.Equal(6, activeGuardMap[Stat.SpellMaximumAddedFireDamage]);

                player.Area.Buffs.Clear(player.Id, buffRow, player.Id);
                var expiredGuardMap = new PlainStatMap(new Dictionary<uint, int>(soleMantraBase));
                Assert.Equal(0, DynamicScalingStats.CountActiveBuffs(player, expiredGuardMap, clock.At + 4.0));
                DynamicScalingStats.ApplyActiveBuffStats(player, expiredGuardMap, clock.At + 4.0);
                Assert.Equal(0, expiredGuardMap.GetValueOrDefault(Stat.AttackMinimumAddedFireDamage));
                Assert.Equal(0, expiredGuardMap.GetValueOrDefault(Stat.SpellMinimumAddedFireDamage));
            }
            // Feeding Frenzy + Trauma + Steelskin simultaneously -> 3 buffs (+12 min fire attack), 0 B allocated.
            player.Area.Buffs.Set(player.Id, new(1302, player.Id, U68: Buff.Seconds(3.0)));
            player.Area.Buffs.Set(player.Id, new(1372, player.Id, U68: Buff.Seconds(3.0)));
            player.Area.Buffs.Set(player.Id, new(1873, player.Id, U68: Buff.Seconds(3.0), Stacks: 1));
            Assert.Equal(3, DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At));
            _ = DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At); // warm static table
            long beforeCountAlloc = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
                _ = DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At);
            long afterCountAlloc = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(0, afterCountAlloc - beforeCountAlloc);
            player.Area.Buffs.Clear(player.Id, 1302, player.Id);
            player.Area.Buffs.Clear(player.Id, 1372, player.Id);
            player.Area.Buffs.Clear(player.Id, 1873, player.Id);

            // A single ground or source link has both runtime state and an area buff row.
            player.FlaskGrounds.SetConsecrated(true, () => 1);
            player.Area.Buffs.Set(player.Id, new(FlaskGrounds.ConsecratedBuffRow, player.Id));
            Assert.Equal(1, DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At));
            player.FlaskGrounds.SetConsecrated(false, () => 1);
            player.Area.Buffs.Clear(player.Id, FlaskGrounds.ConsecratedBuffRow, player.Id);
            player.Links.Add(new(901, 1, "FlameLink") { SourceRow = 1948 });
            player.Area.Buffs.Set(player.Id, new(1948, player.Id, Tag: 1));
            Assert.Equal(1, DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At));
            player.Links.Remove(901);
            player.Area.Buffs.Clear(player.Id, 1948, player.Id, tag: 1);

            // Three fortifying hits grant twelve stacks with three independent lifetimes behind one icon.
            var fortification = Game.FortificationOf(player);
            for (int i = 0; i < 3; i++)
            {
                double at = clock.At + i * .2;
                Assert.True(fortification.State.TryGrantFromHit(at, 4, 0));
                fortification.Read(at);
                Game.SendFortification(player).GetAwaiter().GetResult();
                Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FortificationBuffRow));
                Assert.Equal(i + 1, DynamicScalingStats.CountActiveBuffs(player, Game.CharacterPlayerStats(player), at));
            }
            fortification.Clear();
            Game.SendFortification(player).GetAwaiter().GetResult();

            // Uncounted buff entries must not crowd a counted buff out of the scan.
            for (ushort tag = 1; tag <= 64; tag++)
                player.Area.Buffs.Set(player.Id, new(10, player.Id, Tag: tag));
            player.Area.Buffs.Set(player.Id, new(11, player.Id));
            Assert.Equal(1, DynamicScalingStats.CountActiveBuffs(player, soleMantraBase, clock.At));
            player.Area.Buffs.ClearRow(player.Id, 10);
            player.Area.Buffs.Clear(player.Id, 11, player.Id);

            // 3c. Desecrated Ground protection stays on the wearer and does not shield an unprotected golem in the same ground.
            var desecrateBootMod = Program.Items.Mods.ById("UniqueUnaffectedByDesecratedGround__1")!;
            if (desecrateBootMod is not null)
            {
                var desecrateBoots = ItemCatalog.Create(Program.Items.Find("Silk Slippers")!) with
                {
                    Rarity = ItemRarity.Unique,
                    Identified = true,
                    Mods = [new(ModSection.Explicit, desecrateBootMod.Hash, [1])],
                };
                Game.ItemsOf(player).Put(PlayerInventories.Boots, new(99, 0, 0, desecrateBoots));
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            }
            Assert.True(DynamicScalingStats.UnaffectedByDesecratedGround(player));
            player.Pools = player.Pools with { Life = 1000, ChaosResistance = 0 };
            player.EnergyShield.SetMaximum(0, refill: false);
            player.PlayerLife = 1000;
            player.Walk.Teleport(100, 100, clock.At);
            var golemMonster = new SpawnedMonster("test golem", new(100, 100, 0), 0, 0, 1000) { Hostile = false, Life = 1000 };
            var golem = new GolemState.Golem(901, golemMonster, Game.GolemData.Find("SummonFlameGolem")!, 0);
            player.Golems.All[901] = golem;
            var exp = new ArenaHazards.Exposure { Last = clock.At };
            ArenaHazards.Ground(player, exp, clock.At + 1.0, (at, isMinion) =>
                (!isMinion && DynamicScalingStats.UnaffectedByDesecratedGround(player))
                    ? DamagePacket.Empty
                    : DamagePacket.Of(DamageType.Chaos, 100, 100),
                () => true).GetAwaiter().GetResult();
            Assert.Equal(1000u, player.PlayerLife);
            Assert.True(golem.Monster.Life < 1000u);
            player.Golems.All.Remove(901);
            Game.ItemsOf(player).Remove(PlayerInventories.Boots, 99);
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);

            // 4. Bound By Destiny 2-Elder Unnerve aura: applies 1.10x spell damage taken within 25 cells and ends outside radius.
            var elderMod = Program.Items.Mods.ById("NearbyEnemiesAreUnnerved2ElderItemsUnique__1")!;
            var bbdJewel = ItemCatalog.Create(Program.Items.Find("Prismatic Jewel")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [new(ModSection.Explicit, elderMod.Hash, [1])],
            };
            var elderHat = ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with { Influences = ItemInfluence.Elder };
            var oneElder = ItemModStats.Global([elderHat, bbdJewel], Program.Items.Mods, Program.Stats);
            var twoElder = ItemModStats.Global([elderHat, elderHat, bbdJewel], Program.Items.Mods, Program.Stats);
            Assert.Equal(0, DynamicScalingStats.NearbyUnnerveRadius(oneElder));
            Assert.Equal(25, DynamicScalingStats.NearbyUnnerveRadius(twoElder));

            var bbdSocket = Enumerable.Range(0, 60)
                .Select(slot => (Slot: slot, Node: Program.Passives.JewelNodeForSlot(slot)))
                .First(x => x.Node.HasValue);
            player.Character.Passives.Add(bbdSocket.Node!.Value);
            var bbdInv = Game.ItemsOf(player);
            bbdInv.Put(PlayerInventories.PassiveJewels, new(451, (byte)bbdSocket.Slot, 0, bbdJewel));
            bbdInv.Put(PlayerInventories.Helmet, new(452, 0, 0, elderHat));
            bbdInv.Put(PlayerInventories.Ring1, new(453, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Ring")!) with { Influences = ItemInfluence.Elder }));
            player.PlayerLife = 1000;
            player.MarkStatsDirty(StatInput.Items);
            player.Walk.Teleport(100, 100, clock.At);
            var unnerveTarget = new SpawnedMonster("unnerve target", new(110, 100, 0), 0, 0, 100_000) { Hostile = true };
            player.Area.Monsters[509] = unnerveTarget;
            player.Area.Grid.Set(new(player.Id), (100, 100));
            player.Area.Grid.Set(new(509), (110, 100));
            player.Area.Zones.Update(moved: true);
            Game.EnemyDebuffsTick(player, clock.At).GetAwaiter().GetResult();
            player.Area.Zones.Update(moved: true);
            Game.EnemyDebuffsTick(player, clock.At + 0.1).GetAwaiter().GetResult();
            Assert.Equal(1.10, Game.MonsterDamageTaken(unnerveTarget, spell: true, clock.At + 0.1, elemental: true, hit: true, chaos: false, overTime: false), 6);
            Assert.Equal(1.00, Game.MonsterDamageTaken(unnerveTarget, spell: false, clock.At + 0.1, elemental: true, hit: true, chaos: false, overTime: false), 6);
            // Leave the 25-cell radius -> spell damage bonus ends.
            unnerveTarget.Walk.Teleport(140, 100, clock.At + 0.5);
            player.Area.Grid.Set(new(509), (140, 100));
            player.Area.Zones.Update(moved: true);
            Game.EnemyDebuffsTick(player, clock.At + 0.5).GetAwaiter().GetResult();
            Assert.Equal(1.00, Game.MonsterDamageTaken(unnerveTarget, spell: true, clock.At + 0.5, elemental: true, hit: true, chaos: false, overTime: false), 6);
            player.Area.Monsters.Remove(509);
            bbdInv.Remove(PlayerInventories.PassiveJewels, 451);
            bbdInv.Remove(PlayerInventories.Helmet, 452);
            bbdInv.Remove(PlayerInventories.Ring1, 453);
            player.MarkStatsDirty(StatInput.Items);

            // 5. Venarius' Astrolabe 6-unique-influence elemental skill & support gem level gating.
            Assert.Equal(new[] { "fire", "cold", "lightning" }, SkillGemLevel.ElementalTags);
            var astrolabe = ItemCatalog.Create(Program.Items.Find("Amber Amulet")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    new(ModSection.Explicit, Program.Items.Mods.ById("InfluenceElementalSkillGemLevelUnique__1")!.Hash, [2]),
                    new(ModSection.Explicit, Program.Items.Mods.ById("InfluenceElementalSupportGemLevelUnique__1")!.Hash, [1]),
                ],
            };
            var inv = Game.ItemsOf(player);
            inv.Put(PlayerInventories.Amulet, new(11, 0, 0, astrolabe));
            inv.Put(PlayerInventories.Gloves, new(12, 0, 0, ItemCatalog.Create(Program.Items.Find("Titan Gauntlets")!) with { Influences = ItemInfluence.Elder }));
            inv.Put(PlayerInventories.Helmet, new(13, 0, 0, ItemCatalog.Create(Program.Items.Find("Hubris Circlet")!) with { Influences = ItemInfluence.Shaper }));
            inv.Put(PlayerInventories.BodyArmour, new(14, 0, 0, ItemCatalog.Create(Program.Items.Find("Triumphant Lamellar")!) with { Influences = ItemInfluence.Crusader }));
            inv.Put(PlayerInventories.Boots, new(15, 0, 0, ItemCatalog.Create(Program.Items.Find("Silk Slippers")!) with { Influences = ItemInfluence.Redeemer }));
            inv.Put(PlayerInventories.Belt, new(16, 0, 0, ItemCatalog.Create(Program.Items.Find("Leather Belt")!) with { Influences = ItemInfluence.Hunter }));
            Assert.Equal(0, Game.CharacterStatSources(player).Stats.GetValueOrDefault(SkillGemLevel.ElementalSkillGems));
            inv.Put(PlayerInventories.Ring1, new(17, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Ring")!) with { Influences = ItemInfluence.Warlord }));
            var sixSources = Game.CharacterStatSources(player).Stats;
            Assert.Equal(2, sixSources[SkillGemLevel.ElementalSkillGems]);
            Assert.Equal(1, sixSources[SkillGemLevel.ElementalSupportGems]);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }
}
