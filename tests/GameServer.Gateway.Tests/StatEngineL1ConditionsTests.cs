using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatEngineL1ConditionsTests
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

    sealed class AlwaysZeroRolls : Random
    {
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue) => minValue;
        public override double NextDouble() => 0;
    }

    static ModCatalog.Mod? FindModWithStat(uint statId) =>
        Program.Items.Mods.All.FirstOrDefault(m => m.Stats.Any(s => s.Id == statId));

    static bool TryFindPassiveWithStat(uint statId, out ushort nodeId)
    {
        for (ushort id = 1; id < ushort.MaxValue; id++)
            if (Program.Passives.Find(id) is { IsMastery: false, Stats: { } stats } && stats.Any(s => s.Key == statId))
            {
                nodeId = id;
                return true;
            }
        nodeId = 0;
        return false;
    }

    static ItemMod MakeMod(ModCatalog.Mod mod, uint statId, int value)
    {
        int[] values = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
            values[i] = mod.Stats[i].Id == statId ? value
                : mod.Stats[i].Id is Stat.UniqueLocalMaximumAddedFireDamageWhenInMainHand
                    or Stat.UniqueLocalMaximumAddedColdDamageWhenInOffHand ? value + 10 : 0;
        return new(ModSection.Explicit, mod.Hash, values);
    }

    static Item MakeGem(string name)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(1),
        };
    }

    [Fact]
    public void StatConditions_folds_evaluates_and_runs_live_player_conditions()
    {
        StatConditions_folds_and_evaluates_batch7_predicates_and_consumers();
        Live_player_conditions_oath_of_the_maji_hands_nearby_channel_and_zero_alloc();
    }

    static void StatConditions_folds_and_evaluates_batch7_predicates_and_consumers()
    {
        static bool Exists(string name) => Program.Stats.Has(name);

        // 1. Table-driven fold + Subject evaluation + true/false/deferred controls across Batch 7 predicates.
        var table = new (string StatId, string? ExpectedFold, StatConditions.Subject TrueSubject, StatConditions.Subject FalseSubject,
            int InputValue, int ExpectedValue)[]
        {
            ("always_ignite_while_burning", "always_ignite",
                new(Flags: new Dictionary<string, bool> { ["_while_burning"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_burning"] = false }), 1, 1),
            ("cannot_be_chilled_while_burning", "cannot_be_chilled",
                new(Flags: new Dictionary<string, bool> { ["_while_burning"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_burning"] = false }), 1, 1),
            ("physical_damage_%_to_add_as_random_element_while_ignited", "physical_damage_%_to_add_as_random_element",
                new(Flags: new Dictionary<string, bool> { ["_while_ignited"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_ignited"] = false }), 30, 30),
            ("energy_shield_regeneration_%_per_minute_while_shocked", "base_energy_shield_regeneration_rate_per_minute_%",
                new(Flags: new Dictionary<string, bool> { ["_while_shocked"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_shocked"] = false }), 180, 180),
            ("chilled_while_bleeding", null,
                new(Flags: new Dictionary<string, bool> { ["_while_bleeding"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_bleeding"] = false }), 1, 1),
            ("chilled_while_poisoned", null,
                new(Flags: new Dictionary<string, bool> { ["_while_poisoned"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_poisoned"] = false }), 1, 1),
            ("chance_to_block_attacks_%_while_channelling", "additional_block_%",
                new(Flags: new Dictionary<string, bool> { ["_while_channelling"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_channelling"] = false }), 15, 15),
            ("support_storm_barrier_damage_taken_when_hit_+%_final_while_channelling", "support_storm_barrier_damage_taken_when_hit_+%_final",
                new(Flags: new Dictionary<string, bool> { ["_while_channelling"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_channelling"] = false }), -8, -8),
            ("%_chance_to_gain_endurance_charge_each_second_while_channelling", null,
                new(Flags: new Dictionary<string, bool> { ["_while_channelling"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_channelling"] = false }), 25, 25),
            ("movement_velocity_+%_while_no_gems_in_boots", "base_movement_velocity_+%",
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_boots"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_boots"] = false }), 30, 30),
            ("action_speed_cannot_be_reduced_below_base_while_no_gems_in_boots", "action_speed_cannot_be_reduced_below_base",
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_boots"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_boots"] = false }), 1, 1),
            ("cannot_receive_elemental_ailments_while_no_gems_in_body_armour", "cannot_receive_elemental_ailments",
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_body_armour"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_body_armour"] = false }), 1, 1),
            ("cannot_be_stunned_while_no_gems_in_helmet", "cannot_be_stunned",
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_helmet"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_helmet"] = false }), 1, 1),
            ("self_take_no_extra_damage_from_critical_strikes_while_no_gems_in_gloves", "self_take_no_extra_damage_from_critical_strikes",
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_gloves"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_gloves"] = false }), 1, 1),
            ("body_armour_defences_doubled_while_no_gems_in_body_armour", null,
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_body_armour"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_no_gems_in_body_armour"] = false }), 1, 1),
            ("attack_speed_+%_if_rare_or_unique_enemy_nearby", "attack_speed_+%",
                new(Flags: new Dictionary<string, bool> { ["_if_rare_or_unique_enemy_nearby"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_if_rare_or_unique_enemy_nearby"] = false }), 16, 16),
            ("critical_strike_multiplier_+_if_rare_or_unique_enemy_nearby", "base_critical_strike_multiplier_+",
                new(Flags: new Dictionary<string, bool> { ["_if_rare_or_unique_enemy_nearby"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_if_rare_or_unique_enemy_nearby"] = false }), 25, 25),
            ("mana_recovery_rate_+%_while_affected_by_a_mana_flask", "mana_recovery_rate_+%",
                new(Flags: new Dictionary<string, bool> { ["_while_affected_by_a_mana_flask"] = true }),
                new(Flags: new Dictionary<string, bool> { ["_while_affected_by_a_mana_flask"] = false }), 20, 20),
            ("unique_local_minimum_added_fire_damage_when_in_main_hand", "local_minimum_added_fire_damage",
                new(Value: k => k == "in_main_hand" ? 1 : 0),
                new(Value: k => k == "in_main_hand" ? 0 : 1), 15, 15),
            ("unique_local_maximum_added_fire_damage_when_in_main_hand", "local_maximum_added_fire_damage",
                new(Value: k => k == "in_main_hand" ? 1 : 0),
                new(Value: k => k == "in_main_hand" ? 0 : 1), 30, 30),
            ("unique_local_minimum_added_cold_damage_when_in_off_hand", "local_minimum_added_cold_damage",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 12, 12),
            ("unique_local_maximum_added_cold_damage_when_in_off_hand", "local_maximum_added_cold_damage",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 24, 24),
            ("unique_local_minimum_added_chaos_damage_when_in_off_hand", "local_minimum_added_chaos_damage",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 18, 18),
            ("unique_local_maximum_added_chaos_damage_when_in_off_hand", "local_maximum_added_chaos_damage",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 36, 36),
            ("attacks_num_of_additional_chains_when_in_main_hand", "attacks_num_of_additional_chains",
                new(Value: k => k == "in_main_hand" ? 1 : 0),
                new(Value: k => k == "in_main_hand" ? 0 : 1), 2, 2),
            ("attacks_number_of_additional_projectiles_when_in_off_hand", "attacks_number_of_additional_projectiles",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 1, 1),
            ("additional_block_chance_%_when_in_off_hand", "additional_block_%",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 8, 8),
            ("unique_spell_block_%_when_in_off_hand", "base_spell_block_%",
                new(Value: k => k == "in_off_hand" ? 1 : 0),
                new(Value: k => k == "in_off_hand" ? 0 : 1), 10, 10),
            ("unique_ignite_chance_%_when_in_main_hand", "base_chance_to_ignite_%",
                new(Value: k => k == "in_main_hand" ? 1 : 0),
                new(Value: k => k == "in_main_hand" ? 0 : 1), 100, 100),
            ("damage_+1%_per_X_strength_when_in_main_hand", null,
                new(Value: k => k == "in_main_hand" ? 1 : 0),
                new(Value: k => k == "in_main_hand" ? 0 : 1), 8, 8),
            ("-%_of_your_elemental_damage_cannot_be_reflected_while_affected_by_purity_of_elements", "%_of_your_elemental_damage_cannot_be_reflected",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "purity_of_elements" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), -75, 75),
            ("-%_of_your_physical_damage_cannot_be_reflected_while_affected_by_determination", "%_of_your_physical_damage_cannot_be_reflected",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "determination" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), -60, 60),
            ("regenerate_%_life_over_1_second_when_hit_while_affected_by_vitality", "virtual_regenerate_%_life_over_1_second_when_hit",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "vitality" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 15, 15),
            ("unaffected_by_conductivity_while_affected_by_purity_of_lightning", "virtual_unaffected_by_conductivity",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "purity_of_lightning" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 1, 1),
            ("unaffected_by_elemental_weakness_while_affected_by_purity_of_elements", "virtual_unaffected_by_elemental_weakness",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "purity_of_elements" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 1, 1),
            ("unaffected_by_enfeeble_while_affected_by_grace", "virtual_unaffected_by_enfeeble",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "grace" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 1, 1),
            ("unaffected_by_flammability_while_affected_by_purity_of_fire", "virtual_unaffected_by_flammability",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "purity_of_fire" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 1, 1),
            ("unaffected_by_frostbite_while_affected_by_purity_of_ice", "virtual_unaffected_by_frostbite",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "purity_of_ice" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 1, 1),
            ("energy_shield_regeneration_rate_per_minute_%_while_affected_by_discipline", "base_energy_shield_regeneration_rate_per_minute_%",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "discipline" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 150, 150),
            ("blind_enemies_when_hit_while_affected_by_grace_%_chance", "blind_enemies_when_hit_%_chance",
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "grace" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 40, 40),
            ("critical_strike_chance_+%_against_enemies_on_consecrated_ground_while_affected_by_zealotry", null,
                new(Auras: new HashSet<string>(StringComparer.Ordinal) { "zealotry" }),
                new(Auras: new HashSet<string>(StringComparer.Ordinal)), 110, 110),
            ("chance_to_deal_double_damage_%_while_focused", "chance_to_deal_double_damage_%",
                new(Flags: new Dictionary<string, bool> { ["_while_focused"] = true },
                    NamedConditions: new HashSet<string>(StringComparer.Ordinal) { "_while_focused" }),
                new(Flags: new Dictionary<string, bool> { ["_while_focused"] = false },
                    NamedConditions: new HashSet<string>(StringComparer.Ordinal) { "_while_focused" }), 10, 10),
        };

        foreach (var row in table)
        {
            Assert.Equal(row.ExpectedFold, StatConditions.Fold(row.StatId, Exists));
            Assert.Equal(StatConditions.State.Holds, StatConditions.Of(row.StatId, row.TrueSubject));
            Assert.Equal(StatConditions.State.Fails, StatConditions.Of(row.StatId, row.FalseSubject));
            Assert.Equal(row.ExpectedValue, StatConditions.ValueForFold(row.StatId, row.InputValue));
        }

        // Dedicated live-timed/deferred checks
        Assert.Equal(StatConditions.State.None, StatConditions.Of("wither_area_of_effect_+%_every_second_while_channelling_up_to_+200%", default));
        Assert.Null(StatConditions.Fold("wither_area_of_effect_+%_every_second_while_channelling_up_to_+200%", Exists));
        Assert.False(PlayerHitRecovery.UnsupportedStat(Stat.CannotBeStunnedWhileNoGemsInHelmet));

        // 2. Downstream stat consumers: random-element gain, attack chains, elemental immunity + self-chill, periodic channel endurance charges.
        var conversion = DamageStats.Conversion(new Dictionary<uint, int>
        {
            [Stat.PhysicalDamagePctToAddAsRandomElement] = 100,
        }, Program.Stats, attack: true);
        Assert.True(conversion.HasRandomElementGain);
        Assert.Equal(100, conversion.PhysicalRandomElementGain);

        var baseProfile = GatewayProjectileDefaults.Create("Metadata/Projectiles/Arrow", _ => 0, 100);
        var attackChains = GatewayProjectileModifiers.Resolve(baseProfile, k => k == Stat.AttacksNumOfAdditionalChains ? 2 : 0, attack: true);
        var spellChains = GatewayProjectileModifiers.Resolve(baseProfile, k => k == Stat.AttacksNumOfAdditionalChains ? 2 : 0, attack: false);
        Assert.Equal(baseProfile.Chain + 2, attackChains.Chain);
        Assert.Equal(baseProfile.Chain, spellChains.Chain);

        var ailments = new PlayerElementalAilments();
        ailments.Apply(DamagePacket.Of(DamageType.Cold, 500, 500), DamagePacket.Of(DamageType.Cold, 500, 500),
            false, 1000, now: 10, _ => 0, new AlwaysZeroRolls());
        Assert.True(ailments.Snapshot(10).Chill > 0);
        ailments.Reconcile(k => k == Stat.CannotReceiveElementalAilments ? 1 : 0);
        Assert.Equal(0, ailments.Snapshot(10).Chill);
        // Venopuncture and Icefang use one held chill, scaled by effect on self and suspended by flask immunity.
        int ReducedChill(uint stat) => stat == Stat.ChillEffectivenessOnSelfPlusPct ? -50 : 0;
        foreach (uint holder in new[] { Stat.ChilledWhileBleeding, Stat.ChilledWhilePoisoned })
        {
            ailments.HoldChill(holder, 10, 30, 10, ReducedChill);
            Assert.Equal(5, ailments.Snapshot(10).Chill);
            Assert.True(ailments.RemoveOrProtectChillFreeze(11, 4));
            ailments.HoldChill(holder, 10, 30, 12, ReducedChill);
            Assert.Equal(0, ailments.Snapshot(12).Chill);
            ailments.HoldChill(holder, 10, 30, 15, ReducedChill);
            Assert.Equal(5, ailments.Snapshot(15).Chill);
            ailments.Clear();
        }

        var charges = new ChargeSession();
        charges.Observe(k => k == Stat.PctChanceToGainEnduranceChargeEachSecondWhileChannelling ? 100 : 0);
        charges.Step(10, null, () => default, alive: true, moving: false, inTown: false, new AlwaysZeroRolls(), false, channelling: false);
        charges.Step(12, null, () => default, alive: true, moving: false, inTown: false, new AlwaysZeroRolls(), false, channelling: false);
        Assert.Equal(0, charges.Effective(ChargeType.Endurance));
        charges.Step(13.1, null, () => default, alive: true, moving: false, inTown: false, new AlwaysZeroRolls(), false, channelling: true);
        Assert.Equal(1, charges.Effective(ChargeType.Endurance));
    }

    void Live_player_conditions_oath_of_the_maji_hands_nearby_channel_and_zero_alloc()
    {
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);

        // 1. Oath of the Maji doubled Body Armour defences (AR/EV/ES/Ward) & gemless armour slot flags.
        Assert.True(TryFindPassiveWithStat(Stat.BodyArmourDefencesDoubledWhileNoGemsInBodyArmour, out ushort majiNode));
        player.Character.Passives = [majiNode];
        var bareBody = ItemCatalog.Create(Program.Items.Find("Triumphant Lamellar")!);
        var bareBoots = ItemCatalog.Create(Program.Items.Find("Silk Slippers")!);
        var bareGloves = ItemCatalog.Create(Program.Items.Find("Silk Gloves")!);
        var bareHelmet = ItemCatalog.Create(Program.Items.Find("Hubris Circlet")!);

        items.Put(PlayerInventories.BodyArmour, new(10, 0, 0, bareBody));
        items.Put(PlayerInventories.Boots, new(11, 0, 0, bareBoots));
        items.Put(PlayerInventories.Gloves, new(12, 0, 0, bareGloves));
        items.Put(PlayerInventories.Helmet, new(13, 0, 0, bareHelmet));

        var bareFlags = Game.ItemConditionFlags(player, clock.At);
        Assert.True(bareFlags["_while_no_gems_in_body_armour"]);
        Assert.True(bareFlags["_while_no_gems_in_boots"]);
        Assert.True(bareFlags["_while_no_gems_in_gloves"]);
        Assert.True(bareFlags["_while_no_gems_in_helmet"]);

        var bareBodyDef = ItemDefences.Calculate(bareBody, catalog.Defences(Program.Items.Find("Triumphant Lamellar")!)!.Value, catalog.Mods);
        var poolsGemless = Game.PoolsFor(player, 1);

        var gem = MakeGem("Reave");
        items.Change(PlayerInventories.BodyArmour, 10, b => b with { Sockets = [new ItemSocket(SocketColour.White, gem)], Links = [1] });
        items.Change(PlayerInventories.Boots, 11, b => b with { Sockets = [new ItemSocket(SocketColour.White, gem)], Links = [1] });
        items.Change(PlayerInventories.Gloves, 12, b => b with { Sockets = [new ItemSocket(SocketColour.White, gem)], Links = [1] });
        items.Change(PlayerInventories.Helmet, 13, b => b with { Sockets = [new ItemSocket(SocketColour.White, gem)], Links = [1] });

        var socketedFlags = Game.ItemConditionFlags(player, clock.At);
        Assert.False(socketedFlags["_while_no_gems_in_body_armour"]);
        Assert.False(socketedFlags["_while_no_gems_in_boots"]);
        Assert.False(socketedFlags["_while_no_gems_in_gloves"]);
        Assert.False(socketedFlags["_while_no_gems_in_helmet"]);

        var poolsSocketed = Game.PoolsFor(player, 1);
        Assert.True(poolsGemless.Armour > poolsSocketed.Armour);
        Assert.Equal((int)bareBodyDef.Armour, poolsGemless.Armour - poolsSocketed.Armour);
        Assert.True(poolsGemless.Evasion > poolsSocketed.Evasion);

        // CharacterStats direct check for ES + Ward doubling under DoubleBodyDefences.
        var zeroStatsClass = new SkillCatalog.ClassInfo(3, 0, 0, 0);
        var statsPlain = CharacterStats.For(zeroStatsClass, 1, new(Armour: 100, BodyArmour: 100,
            Evasion: 100, BodyEvasion: 100, EnergyShield: 50, BodyEnergyShield: 50, BodyWard: 40) { EquipmentWard = 40 }, null);
        var statsDoubled = CharacterStats.For(zeroStatsClass, 1, new(Armour: 100, BodyArmour: 100,
            Evasion: 100, BodyEvasion: 100, EnergyShield: 50, BodyEnergyShield: 50, DoubleBodyDefences: true, BodyWard: 40) { EquipmentWard = 40 }, null);
        Assert.Equal(200, statsDoubled.Armour);
        Assert.Equal(statsPlain.Evasion + 100, statsDoubled.Evasion);
        Assert.Equal(100, (int)statsDoubled.EnergyShield);
        Assert.Equal(80u, statsDoubled.Ward);

        // 2. Main-hand vs Off-hand weapon slot evaluation (global + local + Strength divisor).
        var chainMod = FindModWithStat(Stat.AttacksNumOfAdditionalChainsWhenInMainHand);
        var projMod = FindModWithStat(Stat.AttacksNumberOfAdditionalProjectilesWhenInOffHand);
        var localFireMod = FindModWithStat(Stat.UniqueLocalMinimumAddedFireDamageWhenInMainHand);
        var localColdMod = FindModWithStat(Stat.UniqueLocalMinimumAddedColdDamageWhenInOffHand);
        var strMod = FindModWithStat(Stat.DamagePlus1PctPerXStrengthWhenInMainHand);
        var armourMod = FindModWithStat(Stat.PhysicalDamageReductionRatingPlus1PctPerXStrengthWhenInOffHand);
        Assert.NotNull(chainMod);
        Assert.NotNull(projMod);
        Assert.NotNull(localFireMod);
        Assert.NotNull(localColdMod);
        Assert.NotNull(strMod);
        Assert.NotNull(armourMod);

        var swordBase = Program.Items.Find("Rusted Sword")!;
        var multiWeapon = ItemCatalog.Create(swordBase) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods =
            [
                MakeMod(chainMod!, Stat.AttacksNumOfAdditionalChainsWhenInMainHand, 1),
                MakeMod(projMod!, Stat.AttacksNumberOfAdditionalProjectilesWhenInOffHand, 2),
                MakeMod(localFireMod!, Stat.UniqueLocalMinimumAddedFireDamageWhenInMainHand, 15),
                MakeMod(localColdMod!, Stat.UniqueLocalMinimumAddedColdDamageWhenInOffHand, 12),
                MakeMod(strMod!, Stat.DamagePlus1PctPerXStrengthWhenInMainHand, 8),
                MakeMod(armourMod!, Stat.PhysicalDamageReductionRatingPlus1PctPerXStrengthWhenInOffHand, 16),
            ],
        };
        var plainSword = ItemCatalog.Create(swordBase);
        player.God = true; // 1000+ Strength for Doon Cuebiyari divisor check
        player.Pools = Game.PoolsFor(player, 80);
        foreach (var old in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, old.Id);
        foreach (var old in items.Items(PlayerInventories.Offhand1).ToArray()) items.Remove(PlayerInventories.Offhand1, old.Id);
        items.Put(PlayerInventories.Weapon1, new(101, 0, 0, multiWeapon));
        items.Put(PlayerInventories.Offhand1, new(102, 0, 0, plainSword));
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);

        var mainSources = Game.StatSourceValues(player);
        Assert.Equal(1, mainSources.GetValueOrDefault(Stat.AttacksNumOfAdditionalChains));
        Assert.Equal(0, mainSources.GetValueOrDefault(Stat.AttacksNumberOfAdditionalProjectiles));
        Assert.True(mainSources.GetValueOrDefault(Stat.DamagePlusPct) >= 125);
        var mainHandWeapon = Game.WeaponIn(player, Game.ActiveMainHand(player))!;
        int mainArmour = Game.PoolsFor(player, 1).Armour;
        Assert.True(mainHandWeapon.LocalDamage![DamageType.Fire].Min >= 15);
        Assert.Equal(0, mainHandWeapon.LocalDamage[DamageType.Cold].Min);

        items.Remove(PlayerInventories.Weapon1, 101);
        items.Remove(PlayerInventories.Offhand1, 102);
        items.Put(PlayerInventories.Weapon1, new(101, 0, 0, plainSword));
        items.Put(PlayerInventories.Offhand1, new(102, 0, 0, multiWeapon));
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);

        var offSources = Game.StatSourceValues(player);
        Assert.Equal(0, offSources.GetValueOrDefault(Stat.AttacksNumOfAdditionalChains));
        Assert.Equal(2, offSources.GetValueOrDefault(Stat.AttacksNumberOfAdditionalProjectiles));
        Assert.True(offSources.GetValueOrDefault(Stat.DamagePlusPct) < mainSources.GetValueOrDefault(Stat.DamagePlusPct));
        var offHandWeapon = Game.WeaponIn(player, Game.ActiveOffHand(player))!;
        Assert.Equal(0, offHandWeapon.LocalDamage![DamageType.Fire].Min);
        Assert.True(offHandWeapon.LocalDamage[DamageType.Cold].Min >= 12);
        Assert.True(Game.PoolsFor(player, 1).Armour > mainArmour);

        var wings = new UniqueCatalog(catalog).Create("Wings of Entropy", new Random(1805));
        Assert.NotNull(wings);
        items.Remove(PlayerInventories.Offhand1, 102);
        items.Remove(PlayerInventories.Weapon1, 101);
        items.Put(PlayerInventories.Weapon1, new(101, 0, 0, wings!));
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.True(Game.WeaponProfileFor(player).DualWield);
        Assert.Equal(AttackHand.Main, Game.DefaultAttackHand(player, 2));
        Assert.Equal(AttackHand.Off, Game.DefaultAttackHand(player, 3));
        var fireHand = Game.HandWeapon(player, AttackHand.Main).LocalDamage!;
        var chaosHand = Game.HandWeapon(player, AttackHand.Off).LocalDamage!;
        Assert.True(fireHand[DamageType.Fire].Min > 0 && chaosHand[DamageType.Chaos].Min > 0);
        Assert.Equal(0, fireHand[DamageType.Chaos].Max);
        Assert.Equal(0, chaosHand[DamageType.Fire].Max);
        var displayed = Game.CharacterPlayerStats(player);
        Assert.True(displayed.GetValueOrDefault(Stat.OffHandMinimumChaosDamage) > 0);
        Assert.Equal(0, displayed.GetValueOrDefault(Stat.MainHandMaximumChaosDamage));

        // 3. Nearby Rare/Unique monster, Channelling, Mana flask, and Hit-Regen when hit + zero-alloc check.
        var zombie = Game.Monsters!.Find("Metadata/Monsters/Zombies/Zombie");
        var normalMob = new SpawnedMonster("n", new(110, 100, 0), 0, 0, 100) { ObjectId = 1, Hostile = true, Life = 100, Variety = zombie, Rarity = MonsterRarity.Normal };
        var farRare = new SpawnedMonster("fr", new(300, 100, 0), 0, 0, 100) { ObjectId = 2, Hostile = true, Life = 100, Variety = zombie, Rarity = MonsterRarity.Rare };
        var nearRare = new SpawnedMonster("nr", new(120, 100, 0), 0, 0, 100) { ObjectId = 3, Hostile = true, Life = 100, Variety = zombie, Rarity = MonsterRarity.Rare };
        player.Area.Monsters[1] = normalMob;
        player.Area.Monsters[2] = farRare;
        Assert.False(Game.ItemConditionFlags(player, clock.At).ContainsKey("_if_rare_or_unique_enemy_nearby"));
        var nearbySpeed = Program.Items.Mods.ById("JunMaster2AttackSpeedPercentIfRareOrUniqueEnemyNearby1h3")!;
        items.Change(PlayerInventories.Weapon1, 101, sword => sword with
        {
            Mods = [new(ModSection.Explicit, nearbySpeed.Hash, [11])],
        });
        Assert.False(Game.ItemConditionFlags(player, clock.At)["_if_rare_or_unique_enemy_nearby"]);
        player.Area.Monsters[3] = nearRare;
        Assert.True(Game.ItemConditionFlags(player, clock.At)["_if_rare_or_unique_enemy_nearby"]);

        int gen = Game.BeginPaidChannel(player, 1, 1, player.ActionCount, 1);
        var channelFlags = Game.ItemConditionFlags(player, clock.At);
        Assert.True(channelFlags["_while_channelling"]);
        Assert.False(channelFlags["_while_not_channelling"]);
        Game.ChannelReleased(player, clock.At);
        Assert.False(Game.ItemConditionFlags(player, clock.At)["_while_channelling"]);

        player.FlaskEffects.Start(new Flasks.Effect(0, 1, 0, 0, 20, clock.At, clock.At + 10));
        Assert.True(Game.ItemConditionFlags(player, clock.At)["_while_affected_by_a_mana_flask"]);

        Game.UnhingedHitRecoveryLocked(player, clock.At, new Dictionary<uint, int>
        {
            [Stat.VirtualRegeneratePctLifeOver1SecondWhenHit] = 15,
        });
        Assert.True(player.HitRegenRecovery.Take(clock.At + 0.5) > 0);

        // Zero-allocation hot-path verification for RareOrUniqueEnemyNearbyLocked.
        _ = Game.RareOrUniqueEnemyNearbyLocked(player, clock.At);
        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            _ = Game.RareOrUniqueEnemyNearbyLocked(player, clock.At);
        long afterAlloc = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, afterAlloc - beforeAlloc);

        var updates = new PlayerUpdatesState(fixture.Lifetime, clock);
        player.PlayerUpdatesState = updates;
        Assert.True(player.PlayerUpdatesWorker.TryStart(player, updates.Rules, null, updates, out updates.Generation));
        Game.StepPlayerStats(player);
        int speedWithRare = Game.PlayerStat(player, Stat.AttackSpeedPlusPct);
        player.Area.Monsters.Remove(3);
        Game.StepPlayerStats(player);
        Assert.Equal(speedWithRare - 11, Game.PlayerStat(player, Stat.AttackSpeedPlusPct));
        player.Area.Monsters[3] = nearRare;
        Game.StepPlayerStats(player);
        Assert.Equal(speedWithRare, Game.PlayerStat(player, Stat.AttackSpeedPlusPct));
        }
        finally
        {
            Game.AreaUpdateContext.Value = null;
        }
    }
}
