using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class EldritchPresenceAndFlaskAffixesTests
{
    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    sealed class FixedRollRandom(int fixedInt, double fixedDouble) : Random
    {
        public override int Next(int maxValue) => Math.Clamp(fixedInt, 0, Math.Max(0, maxValue - 1));
        public override int Next(int minValue, int maxValue) => Math.Clamp(fixedInt, minValue, Math.Max(minValue, maxValue - 1));
        public override double NextDouble() => fixedDouble;
    }

    static Item ModItem(string baseName, ItemRarity rarity, params (string ModId, int[] Values)[] mods)
    {
        var item = ItemCatalog.Create(Program.Items.Find(baseName)!);
        var built = new List<ItemMod>(item.Mods);
        foreach (var (modId, values) in mods)
        {
            var def = Assert.IsType<ModCatalog.Mod>(Program.Items.Mods.ById(modId));
            built.Add(new(ModSection.Implicit, def.Hash, values));
        }
        return item with { Rarity = rarity, Identified = true, Mods = built };
    }

    [Fact]
    public void Unique_enemy_presence_eldritch_mods_gate_worn_equipment_stats_on_presence()
    {
        var clock = new TestClock { At = 10.0 };
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
        player.Walk.Teleport(100, 100, clock.At);
        player.Area.Grid.Set(new(player.Id), (100, 100));
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        using var waived = TestRequirements.Waive(player);

        try
        {
            var inv = PlayerInventories.For(player.Character.Name!, Program.Items);
            var presenceGloves = ModItem("Titan Gauntlets", ItemRarity.Rare,
                ("IncreasedAttackSpeedEldritchImplicitUniquePresence1", [8, 1]));
            inv.Add(PlayerInventories.Gloves, 0, 0, presenceGloves);

            // No Unique in presence -> Eldritch attack speed implicit is suppressed.
            Game.StepPlayerStats(player);
            var withoutUnique = Game.CharacterPlayerStats(player);
            int baseAttackSpeed = withoutUnique.GetValueOrDefault(Stat.AttackSpeedPlusPct);

            // Spawn Unique within 80-cell presence -> live StepPlayerStats invalidates Sources and activates implicit.
            var boss = new SpawnedMonster("unique-presence", new(115, 100, 0), 0, 0, 10_000)
            {
                Hostile = true, ObjectId = 901, Rarity = MonsterRarity.Unique,
            };
            player.Area.Monsters[901] = boss;
            player.Area.Grid.Set(new(901), (115, 100));

            clock.At += 0.1;
            Game.StepPlayerStats(player);
            var inPresence = Game.CharacterPlayerStats(player);
            Assert.Equal(baseAttackSpeed + 8, inPresence.GetValueOrDefault(Stat.AttackSpeedPlusPct));

            // Move Unique outside 80-cell presence -> live StepPlayerStats turns implicit back off.
            clock.At += 0.1;
            boss.Walk.Teleport(250, 100, clock.At);
            player.Area.Grid.Set(new(901), (250, 100));
            Game.StepPlayerStats(player);
            var outOfPresence = Game.CharacterPlayerStats(player);
            Assert.Equal(baseAttackSpeed, outOfPresence.GetValueOrDefault(Stat.AttackSpeedPlusPct));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public async Task Combat_flask_affixes_gate_slot_cleanse_instant_recovery_kill_charges_and_onslaught()
    {
        var clock = new TestClock { At = 20.0 };
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);

        var extraStats = new Dictionary<uint, int>
        {
            [Stat.RemoveShockOnFlaskUse] = 1,
            [Stat.FlasksDispelBurning] = 1,
            [Stat.CannotUseFlaskInFifthSlot] = 1,
            [Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife] = 1,
            [Stat.ManaFlaskRecoveryIsInstantWhileOnLowMana] = 1,
            [Stat.RecoverPctMaximumLifeOnManaFlaskUse] = 15,
            [Stat.UniqueJewelFlaskChargesGainedPlusPctFinalFromKills] = 30,
            [Stat.GainOnslaughtDuringLifeFlaskEffect] = 1,
        };
        using var statHook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            var next = new Dictionary<uint, int>(values);
            foreach (var (k, v) in extraStats) next[k] = next.GetValueOrDefault(k) + v;
            return next;
        });

        try
        {
            var rng = new FixedRollRandom(0, 0.0);
            int Get(uint key) => extraStats.GetValueOrDefault(key);

            // 1. Fifth flask slot block via production SpendFlask.
            var inv = Game.ItemsOf(player);
            foreach (var existing in inv.Items(PlayerInventories.Flask).ToArray())
                inv.Remove(PlayerInventories.Flask, existing.Id);
            var lifeBase = Program.Items.Find("Small Life Flask")!;
            var lifeType = Program.Items.FlaskOf(lifeBase)!;
            var lifeFlaskItem = ItemCatalog.Create(lifeBase) with { Charges = lifeType.MaxCharges };
            var slot4 = inv.Add(PlayerInventories.Flask, 3, 0, lifeFlaskItem)!;
            var slot5 = inv.Add(PlayerInventories.Flask, 4, 0, lifeFlaskItem)!;
            Assert.Null(await Game.SpendFlask(player, slot5, lifeType, 4));
            Assert.NotNull(await Game.SpendFlask(player, slot4, lifeType, 3));

            // 2. RemoveShockOnFlaskUse + FlasksDispelBurning.
            player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Shock, 25, 4, clock.At, _ => 0, rng);
            player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Ignite, 50, 4, clock.At, _ => 0, rng);
            Assert.True(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At) > 0);
            Assert.True(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At) > 0);

            Game.ApplyCombatFlaskUseCleansesLocked(player, Get, clock.At);
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At));
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At));

            // 3. Instant recovery on Low Life (unscaled by flask duration, respects custom threshold) & Foreboding Low Mana.
            var manaBase = Program.Items.Find("Small Mana Flask")!;
            var manaType = Program.Items.FlaskOf(manaBase)!;
            var manaItem = ItemCatalog.Create(manaBase);
            int GetWithDurationAndThreshold(uint key) => key switch
            {
                Stat.FlaskDurationPlusPct => 100,
                Stat.LowLifeThresholdPctOverride => 60,
                _ => Get(key),
            };
            var lowLifeUse = FlaskRecovery.For(lifeType, lifeFlaskItem, new Dictionary<uint, int>(),
                GetWithDurationAndThreshold, life: 550, maxLife: 1000, playerLevel: 1, finalMultiplier: 1,
                lifeAmountMultiplier: 1, mana: 500, maxMana: 500);
            Assert.Equal(0, lowLifeUse.Life, 6);
            Assert.Equal(0, lowLifeUse.Seconds, 6);
            Assert.Equal(lifeType.LifePerUse, lowLifeUse.InstantLife, 6);

            var forebodingLocal = new Dictionary<uint, int>
            {
                [Stat.LocalFlaskManaRecoveryOccursInstantlyAtEndOfFlaskEffect] = 1,
            };
            var lowManaForeboding = FlaskRecovery.For(manaType, manaItem, forebodingLocal,
                GetWithDurationAndThreshold, life: 1000, maxLife: 1000, playerLevel: 1, finalMultiplier: 1,
                lifeAmountMultiplier: 1, mana: 200, maxMana: 500);
            Assert.Equal(0, lowManaForeboding.Mana, 6);
            Assert.Equal(0, lowManaForeboding.ManaAtEnd, 6);
            Assert.Equal(0, lowManaForeboding.Seconds, 6);
            Assert.Equal(manaType.ManaPerUse, lowManaForeboding.InstantMana, 6);

            // 4. RecoverPctMaximumLifeOnManaFlaskUse: respects Vaal Pact and Petrified Blood non-flask cap.
            player.PlayerLife = Math.Max(1u, player.PlayerMaxLife / 4);
            uint beforeLife = player.PlayerLife;
            uint recovered = Game.ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask: true, Get);
            Assert.True(recovered > 0);
            Assert.Equal(beforeLife + recovered, player.PlayerLife);
            Assert.Equal(0u, Game.ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask: false, Get));
            Assert.Equal(0u, Game.ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask: true,
                key => key == Stat.KeystoneVaalPact ? 1 : Get(key)));
            player.PetrifiedBlood.Activate(1, 0, 80, 40, 0, 35, 50, 1, clock.At);
            player.PlayerLife = Math.Max(1u, player.PlayerMaxLife / 2);
            Assert.Equal(0u, Game.ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask: true, Get));
            player.PetrifiedBlood.Suspend();

            // 5. More Flask Charges from Kills via shared ScaledKillFlaskCharges + production GainKillCharges.
            Assert.Equal(1.3, Game.KillFlaskChargesMoreMultiplier(extraStats), 6);
            Assert.Equal(11.0 * 1.3, Game.ScaledKillFlaskCharges(player, MonsterRarity.Unique, 0, extraStats), 6);
            foreach (var existing in inv.Items(PlayerInventories.Flask).ToArray())
                inv.Remove(PlayerInventories.Flask, existing.Id);
            var emptyFlask = inv.Add(PlayerInventories.Flask, 0, 0, lifeFlaskItem with { Charges = 0 })!;
            await Game.GainKillCharges(player, MonsterRarity.Unique, "test unique kill");
            var afterKill = inv.Items(PlayerInventories.Flask).Single(i => i.Id == emptyFlask.Id);
            Assert.Equal(14, afterKill.Item.Charges);

            // 6. GainOnslaughtDuringLifeFlaskEffect wired through real worn item -> ChargeOnslaught -> HasOnslaught.
            var onslaughtRing = ModItem("Iron Ring", ItemRarity.Unique, ("GainOnslaughtDuringLifeFlaskUnique__1", [1]));
            Game.ItemsOf(player).Add(PlayerInventories.Ring1, 0, 0, onslaughtRing);
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CurrentlyHasOnslaught));
            Assert.False(Game.ChargeOnslaughtActive(player));
            player.FlaskEffects.Start(new(0, 1, 1, 50, 0, clock.At, clock.At + 4));
            Assert.Equal(1, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CurrentlyHasOnslaught));
            Assert.True(Game.ChargeOnslaughtActive(player));
            Assert.NotEmpty(Game.ChargeOnslaughtSources(player, _ => 0));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }
}
