using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

internal sealed class ConditionsAndMasteriesPass3Tests
{
    static Player NewPlayer(string name) => new(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
    {
        Character = { Name = name + Guid.NewGuid().ToString("N"), ClassRow = 1 }, Instance = new(),
        LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        PlayerLife = 100,
    };

    static ushort[] MasteryNodes(string effect) => [.. Enumerable.Range(1, ushort.MaxValue - 1).Select(i => (ushort)i)
        .Where(i => Program.Passives.Find(i) is { IsMastery: true } && Program.Passives.EffectsFor(i).Any(e => e.Id == effect))];

    static void SelectMastery(Player player, string effect, int index = 0)
    {
        ushort node = MasteryNodes(effect)[index];
        player.Character.Passives.Add(node);
        player.Character.MasteryEffects = new Dictionary<ushort, ushort>(player.Character.MasteryEffects)
        {
            [node] = Program.Passives.EffectsFor(node).Single(e => e.Id == effect).Hash,
        };
    }

    internal async Task StatConditions_folds_masteries_weapon_suffixes_recent_events_curses_and_conditional_passive_pools()
    {
        bool Exists(string name) => Program.Stats.Has(name);

        // Spellbreaker reads shield at the hit. A second hit in the same frame can see a different shield total.
        var trickster = NewPlayer("Spellbreaker");
        trickster.Character.Passives.Add(17236);
        trickster.Character.MainAscendancy = new(new AscendancyIdentity(AscendancyFamily.Normal, "Trickster",
            AscendancyCatalog.Revision), [41891]);
        trickster.Pools = Game.PoolsFor(trickster, 70);
        Assert.True(trickster.Pools.EnergyShield > 0);
        trickster.EnergyShield.SetMaximum(trickster.Pools.EnergyShield, true);
        Assert.Equal(55, Game.Suppression(trickster).Effect);
        trickster.EnergyShield.Spend(1);
        Assert.Equal(40, Game.Suppression(trickster).Effect);
        trickster.EnergyShield.SetMaximum(trickster.Pools.EnergyShield, true);
        Assert.Equal(55, Game.Suppression(trickster).Effect);

        // 1. All 9 fold fixes + collateral exemptions.
        Assert.Equal("dot_multiplier_+", StatConditions.Fold("damage_over_time_multiplier_+_if_enemy_killed_recently", Exists));
        Assert.Equal("critical_strike_chance_+%", StatConditions.Fold("global_critical_strike_chance_while_dual_wielding_+%", Exists));
        Assert.Equal("additional_block_%", StatConditions.Fold("chance_to_block_attacks_%_while_channelling", Exists));
        Assert.Equal("avoid_all_elemental_status_%", StatConditions.Fold("avoid_ailments_%_while_holding_shield", Exists));
        Assert.Equal("self_take_no_extra_damage_from_critical_strikes",
            StatConditions.Fold("cannot_be_crit_if_you_have_been_stunned_recently", Exists));
        Assert.Equal(["base_life_leech_from_attack_damage_permyriad", "base_mana_leech_from_attack_damage_permyriad"],
            StatConditions.FoldAll("life_and_mana_leech_from_attack_damage_permyriad_if_killed_recently", Exists));
        Assert.Equal(["attack_speed_+%", "base_cast_speed_+%", "base_movement_velocity_+%"],
            StatConditions.FoldAll("attack_cast_movement_speed_+%_if_taken_a_savage_hit_recently", Exists));
        Assert.Null(StatConditions.Fold("gain_phasing_if_suppressed_spell_recently", Exists));
        Assert.Null(StatConditions.Fold("nearby_enemies_have_cold_exposure_while_you_are_affected_by_herald_of_ice", Exists));
        Assert.Null(StatConditions.Fold("nearby_enemies_have_lightning_exposure_while_you_are_affected_by_herald_of_thunder", Exists));

        // Collateral fixes: Bleeding1 and PanelStats.WhileMoving stats stay intact in both movement states.
        var stationary = new StatConditions.Subject(Flags: new Dictionary<string, bool>
        {
            ["_while_moving"] = false, ["_while_stationary"] = true,
        });
        var moving = new StatConditions.Subject(Flags: new Dictionary<string, bool>
        {
            ["_while_moving"] = true, ["_while_stationary"] = false,
        });
        foreach (string kept in new[]
        {
            "no_extra_bleed_damage_while_moving",
            "life_regeneration_rate_per_minute_%_while_moving",
            "life_regeneration_rate_per_minute_%_while_stationary",
            "mana_regeneration_rate_+%_while_moving",
        })
        {
            Assert.Equal(StatConditions.State.None, StatConditions.Of(kept, stationary));
            Assert.Equal(StatConditions.State.None, StatConditions.Of(kept, moving));
            Assert.Null(StatConditions.Fold(kept, Exists));
        }

        // Weapon-holding suffixes: cast speed folds cleanly, dedicated staff/bow crit stats stay dedicated.
        var staff = new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_holding_staff"] = true });
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("cast_speed_+%_while_holding_staff", staff));
        Assert.Equal("cast_speed_+%", StatConditions.Fold("cast_speed_+%_while_holding_staff", Exists));
        Assert.Null(StatConditions.Fold("global_critical_strike_chance_+%_while_holding_staff", Exists));
        Assert.Null(StatConditions.Fold("global_critical_strike_multiplier_+_while_holding_staff", Exists));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("damage_+%_while_wielding_wand",
            new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_wielding_wand"] = true })));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("attack_ailment_damage_+%_while_wielding_bow",
            new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_wielding_bow"] = true })));

        // New RecentEvents families.
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("you_and_allies_additional_spell_block_%_if_cast_spell_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.CastSpell })));
        Assert.Equal("base_spell_block_%", StatConditions.Fold("you_and_allies_additional_spell_block_%_if_cast_spell_recently", Exists));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("you_and_allies_additional_block_%_if_have_attacked_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.Attacked })));
        Assert.Equal("additional_block_%", StatConditions.Fold("you_and_allies_additional_block_%_if_have_attacked_recently", Exists));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("you_and_nearby_allies_armour_+_if_have_impaled_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.Impaled })));
        Assert.Equal("base_physical_damage_reduction_rating", StatConditions.Fold("you_and_nearby_allies_armour_+_if_have_impaled_recently", Exists));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("movement_speed_+%_if_have_not_taken_damage_recently",
            new StatConditions.Subject(Recent: new HashSet<string>())));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of("movement_speed_+%_if_have_not_taken_damage_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.TakenDamage })));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("mana_regeneration_rate_per_minute_%_if_inflicted_exposure_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.InflictedExposure })));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("life_regeneration_%_per_minute_if_stunned_an_enemy_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.StunnedEnemy })));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("mana_regeneration_rate_+%_if_enemy_frozen_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.FrozeEnemy })));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("gain_onslaught_if_you_have_swapped_stance_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.ChangedStance })));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("attack_speed_+%_if_cast_a_mark_spell_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.CastMarkSpell })));
        Assert.Equal(StatConditions.State.None, StatConditions.Of("has_onslaught_if_totem_summoned_recently",
            new StatConditions.Subject(Recent: new HashSet<string>())));
        Assert.Null(StatConditions.Fold("has_onslaught_if_totem_summoned_recently", Exists));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("damage_+%_if_summoned_a_totem_recently",
            new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.SummonedTotem })));

        // 2. _while_cursed activates for ANY active player curse (e.g. Temporal Chains debuff), not only Vulnerability.
        using var wire = new PartyFollowerTests.Wire();
        var player = NewPlayer("cursed-passive-refresh");
        player.Connection.Session = new("cursed-passive-refresh", wire.Stream, wire.Ciphers);
        player.Clock.Stop();
        player.Pools = Game.PoolsFor(player, 20);
        player.PlayerLife = player.Pools.Life;
        Assert.False(Game.ItemConditionFlags(player, 0)["_while_cursed"]);
        Assert.True(Game.ItemConditionFlags(player, 0)["_while_not_cursed"]);
        await Game.AddPlayerDebuff(player, 69, 99, new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 10 }, 5);
        Assert.True(Game.ItemConditionFlags(player, 0)["_while_cursed"]);
        Assert.False(Game.ItemConditionFlags(player, 0)["_while_not_cursed"]);

        // 3. Conditional passive pool refresh (Evasion3 + Suppression5) + zero ItemModStats.Sum on unchanged lookup.
        using var fixture = new TriggeredSummonTests.Fixture();
        var runner = fixture.Player;
        runner.Clock.Stop();
        SelectMastery(runner, "Evasion3");
        SelectMastery(runner, "Suppression5");
        runner.Pools = Game.PoolsFor(runner, 20);
        runner.PlayerLife = runner.Pools.Life;
        Assert.Equal(10, runner.Pools.MovementVelocityPct);
        Assert.False(runner.SourcePhasing);

        // Prime state then verify unchanged lookup does zero ItemModStats.Sum calls.
        Game.EnsureConditionalItemPools(runner);
        long sumsBefore = ItemModStats.SumsOnThisThread;
        Assert.False(Game.EnsureConditionalItemPools(runner));
        Assert.Equal(sumsBefore, ItemModStats.SumsOnThisThread);

        // Taking damage drops Evasion3's +10% movement speed; suppressing a spell enables Suppression5 phasing + 8% suppression.
        double now = Game.AreaTime(runner);
        runner.RecentEvents.Record(StatConditions.TakenDamage, now);
        runner.RecentEvents.Record(StatConditions.SuppressedSpell, now);
        Assert.True(Game.EnsureConditionalItemPools(runner));
        Assert.Equal(0, runner.Pools.MovementVelocityPct);
        Assert.True(runner.SourcePhasing);
        Assert.Equal(8, runner.Pools.SpellSuppressionChance);
    }

    internal async Task Polymath_NoEnergyShield_ES_caps_weapon_spell_crit_and_warcry_masteries_work()
    {
        // 1. Trickster Polymath + Knowledge Barrier count distinct mastery groups once.
        var lifeNodes = MasteryNodes("Life1");
        var evasionNodes = MasteryNodes("Evasion3");
        var passives = new Dictionary<uint, int>
        {
            [Stat.TricksterDamagePlusPctFinalPerDifferentMastery] = 2,
            [Stat.RecoverPctLifeOnKillPerDifferentMastery] = 1,
            [Stat.RecoverPctManaOnKillPerDifferentMastery] = 1,
            [Stat.RecoverPctEsOnKillPerDifferentMastery] = 1,
            [Stat.EnergyShieldRechargeRatePlusPctPerDifferentMastery] = 6,
        };
        // Two Life masteries (same group) + one Evasion mastery (different group) => 2 different mastery types.
        MasteryCounts.Apply(passives, [lifeNodes[0], lifeNodes[1], evasionNodes[0]], Program.Passives);
        Assert.Equal(3, passives[Stat.NumberOfMasteriesAllocated]);
        Assert.Equal(2, passives[Stat.NumberOfDifferentMasteries]);
        Assert.Equal(2, passives[Stat.RecoverPctMaximumLifeOnKill]);
        Assert.Equal(2, passives[Stat.RecoverPctMaximumManaOnKill]);
        Assert.Equal(2, passives[Stat.RecoverEnergyShieldPctOnKill]);
        Assert.Equal(12, passives[Stat.EnergyShieldRechargeRatePlusPct]);

        // 2. Stat.NoEnergyShield zeros Max ES, while Ghost Dance / Divine Shield preserve Max ES (recovery ceilings only).
        var witch = Program.Skills.ClassFor(3);
        var baselineEs = CharacterStats.For(witch, 20, Game.PassiveBonus(new Dictionary<uint, int>
        {
            [Stat.BaseMaximumEnergyShield] = 500,
        }, default, default)).EnergyShield;
        Assert.True(baselineEs >= 500u);
        var noEsBonus = Game.PassiveBonus(new Dictionary<uint, int>
        {
            [Stat.BaseMaximumEnergyShield] = 500,
            [Stat.NoEnergyShield] = 1,
        }, default, default);
        Assert.Equal(0u, CharacterStats.For(witch, 20, noEsBonus).EnergyShield);

        var ghostDanceBonus = Game.PassiveBonus(new Dictionary<uint, int>
        {
            [Stat.BaseMaximumEnergyShield] = 500,
            [Stat.BaseEvasionRating] = 185,
            [Stat.KeystoneGhostDance] = 1,
        }, default, default);
        Assert.Equal(baselineEs, CharacterStats.For(witch, 20, ghostDanceBonus).EnergyShield);

        var divineShieldBonus = Game.PassiveBonus(new Dictionary<uint, int>
        {
            [Stat.BaseMaximumEnergyShield] = 500,
            [Stat.BasePhysicalDamageReductionRating] = 120,
            [Stat.KeystoneDivineShield] = 1,
        }, default, default);
        Assert.Equal(baselineEs, CharacterStats.For(witch, 20, divineShieldBonus).EnergyShield);

        // 3. Weapon-condition global crit applies to spells; attack-only dual-wield crit does not.
        var critStats = new Dictionary<uint, int>
        {
            [Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingStaff] = 40,
            [Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingStaff] = 30,
            [Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingBow] = 50,
            [Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingBow] = 25,
            [Stat.CriticalStrikeChanceWhileWieldingShieldPlusPct] = 35,
            [Stat.CriticalStrikeChanceWhileDualWieldingPlusPct] = 60,
            [Stat.CriticalStrikeMultiplierWhileDualWieldingPlus] = 20,
        };
        var staffBonus = Game.PassiveBonus(critStats, default(WeaponProfile) with { Staff = true }, default);
        Assert.Equal(40, staffBonus.SpellCriticalStrikeChancePct);
        Assert.Equal(30, staffBonus.SpellCriticalStrikeMultiplier);
        var bowBonus = Game.PassiveBonus(critStats, default(WeaponProfile) with { Bow = true }, default);
        Assert.Equal(50, bowBonus.SpellCriticalStrikeChancePct);
        Assert.Equal(25, bowBonus.SpellCriticalStrikeMultiplier);
        var shieldBonus = Game.PassiveBonus(critStats, default(WeaponProfile) with { Shield = true }, default);
        Assert.Equal(35, shieldBonus.SpellCriticalStrikeChancePct);
        var dualBonus = Game.PassiveBonus(critStats, default(WeaponProfile) with { DualWield = true }, default);
        Assert.Equal(0, dualBonus.SpellCriticalStrikeChancePct);
        Assert.Equal(0, dualBonus.SpellCriticalStrikeMultiplier);
        Assert.Equal(60, dualBonus.CriticalStrikeChancePct);
        Assert.Equal(20, dualBonus.CriticalStrikeMultiplier);

        // 4. Warcry2 (recover 15% max life) and Warcry5 (remove Bleed, Poison, Ignite) on WarcryReleased.
        var warcryPlayer = NewPlayer("warcry-masteries");
        warcryPlayer.Clock.Stop();
        SelectMastery(warcryPlayer, "Warcry2", index: 0);
        SelectMastery(warcryPlayer, "Warcry5", index: 1);
        warcryPlayer.Pools = Game.PoolsFor(warcryPlayer, 50);
        warcryPlayer.PlayerLife = warcryPlayer.PlayerMaxLife / 2;
        uint lifeBefore = warcryPlayer.PlayerLife;
        double t = Game.AreaTime(warcryPlayer);
        warcryPlayer.IncomingAilments.ApplyBleed(t, 20, 5);
        warcryPlayer.IncomingAilments.ApplyPoison(t, 20, 5);
        var fireHit = DamagePacket.Of(DamageType.Fire, 50, 50);
        warcryPlayer.ElementalAilments.Apply(fireHit, fireHit, critical: true, warcryPlayer.PlayerMaxLife, t, _ => 0, new Random(1));
        Assert.True(warcryPlayer.IncomingAilments.Bleeding(t));
        Assert.Equal(1, warcryPlayer.IncomingAilments.PoisonStacks(t));
        Assert.True(warcryPlayer.ElementalAilments.Snapshot(t).Ignite);

        await Game.WarcryReleased(warcryPlayer, (100, 100), 30, warcryPlayer.ProjectileEpoch);
        uint expectedGain = (uint)Math.Floor(warcryPlayer.PlayerMaxLife * 0.15);
        Assert.Equal(lifeBefore + expectedGain, warcryPlayer.PlayerLife);
        Assert.False(warcryPlayer.IncomingAilments.Bleeding(t));
        Assert.Equal(0, warcryPlayer.IncomingAilments.PoisonStacks(t));
        Assert.False(warcryPlayer.ElementalAilments.Snapshot(t).Ignite);
    }
}
