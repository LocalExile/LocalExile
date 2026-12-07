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
            var withoutUnique = Game.CharacterPlayerStats(player);
            int baseAttackSpeed = withoutUnique.GetValueOrDefault(Stat.AttackSpeedPlusPct);

            // Spawn Unique within 80-cell presence -> implicit activates.
            var boss = new SpawnedMonster("unique-presence", new(115, 100, 0), 0, 0, 10_000)
            {
                Hostile = true, ObjectId = 901, Rarity = MonsterRarity.Unique,
            };
            player.Area.Monsters[901] = boss;
            player.Area.Grid.Set(new(901), (115, 100));

            var inPresence = Game.CharacterPlayerStats(player);
            Assert.Equal(baseAttackSpeed + 8, inPresence.GetValueOrDefault(Stat.AttackSpeedPlusPct));

            // Move Unique outside 80-cell presence -> implicit turns back off.
            boss.Walk.Teleport(250, 100, clock.At);
            player.Area.Grid.Set(new(901), (250, 100));
            var outOfPresence = Game.CharacterPlayerStats(player);
            Assert.Equal(baseAttackSpeed, outOfPresence.GetValueOrDefault(Stat.AttackSpeedPlusPct));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public void Combat_flask_affixes_gate_slot_cleanse_instant_recovery_kill_charges_isolated_effect_and_onslaught()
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
            [Stat.MagicFlaskEffectPlusPctIfNoFlasksAdjacent] = 20,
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

            // 1. Fifth flask slot block.
            Assert.False(Game.IsFlaskSlotBlockedByAffix(3, Get));
            Assert.True(Game.IsFlaskSlotBlockedByAffix(4, Get));

            // 2. RemoveShockOnFlaskUse + FlasksDispelBurning.
            player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Shock, 25, 4, clock.At, _ => 0, rng);
            player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Ignite, 50, 4, clock.At, _ => 0, rng);
            Assert.True(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At) > 0);
            Assert.True(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At) > 0);

            Game.ApplyCombatFlaskUseCleansesLocked(player, Get, clock.At);
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At));
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At));

            // 3. Instant recovery on Low Life / Low Mana.
            Assert.True(Game.IsLifeFlaskInstantOnLowLife(isLifeFlask: true, currentLife: 400, maxLife: 1000, Get));
            Assert.False(Game.IsLifeFlaskInstantOnLowLife(isLifeFlask: true, currentLife: 600, maxLife: 1000, Get));
            Assert.True(Game.IsManaFlaskInstantOnLowMana(isManaFlask: true, currentMana: 250, maxMana: 500, Get));
            Assert.False(Game.IsManaFlaskInstantOnLowMana(isManaFlask: true, currentMana: 300, maxMana: 500, Get));

            // 4. RecoverPctMaximumLifeOnManaFlaskUse.
            player.PlayerLife = Math.Max(1u, player.PlayerMaxLife / 2);
            uint beforeLife = player.PlayerLife;
            uint recovered = Game.ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask: true, Get);
            Assert.True(recovered > 0);
            Assert.Equal(beforeLife + recovered, player.PlayerLife);
            Assert.Equal(0u, Game.ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, isManaFlask: false, Get));

            // 5. More Flask Charges from Kills.
            Assert.Equal(1.3, Game.KillFlaskChargesMoreMultiplier(extraStats), 6);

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
