using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public sealed class ChargeWorldRuleTests
{
    [Fact]
    public void Kill_rolls_match_the_original_sequence_after_a_rule_is_renamed()
    {
        InTestWorld(edit =>
        {
            int Chance(uint stat) => stat switch
            {
                Stat.EnduranceChargeOnKillPct => 17,
                Stat.AddFrenzyChargeOnKillPctChance => 31,
                Stat.AddPowerChargeOnKillPctChance => 43,
                Stat.PowerFrenzyOrEnduranceChargeOnKillPct => 67,
                Stat.EnduranceChargeOnKillPercentChanceWhileHoldingShield => 59,
                Stat.AddFrenzyChargeOnKillPctChanceWhileDualWielding => 29,
                Stat.ChanceToGainPowerChargeOnKillingFrozenEnemyPct => 23,
                Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct => 71,
                Stat.GainFrenzyChargeOnKillVsEnemiesWith5PlusPoisonsPct => 37,
                Stat.GainPowerChargeOnKillVsEnemiesWithLessThan5PoisonsPct => 53,
                _ => 0
            };
            var original = new Dictionary<(int Seed, bool Frozen, int Case), (ChargeType[] Types, int Next)>();
            int CaseIndex(int poisons, bool frozen, WeaponProfile w) => (poisons * 2 + (frozen ? 1 : 0)) * 3 + (w.Shield ? 1 : w.DualWield ? 2 : 0);
            for (int seed = 0; seed < 64; seed++)
            {
                var before = new Random(seed);
                foreach (int poisons in new[] { 0, 4, 5, 6 })
                foreach (bool frozen in new[] { false, true })
                foreach (var weapon in new WeaponProfile[] { default, new() { Shield = true }, new() { DualWield = true } })
                {
                    var kill = new ChargeEvent.Kill(MonsterRarity.Normal, Frozen: frozen, Poisons: poisons);
                    var gains = ChargeGains.Roll(kill, Chance, weapon, before);
                    original[(seed, frozen, CaseIndex(poisons, frozen, weapon))] = ([.. gains.Select(g => g.Type)], before.Next());
                }
            }
            // Move the first basic rule to the end alphabetically, keeping its explicit position.
            edit("""
                PRAGMA defer_foreign_keys = ON;
                UPDATE fx_rules SET id = 'zzz_endurance' WHERE id = 'charge_on_kill_endurance';
                UPDATE fx_rule_sources SET rule = 'zzz_endurance' WHERE rule = 'charge_on_kill_endurance';
                UPDATE fx_rule_when SET rule = 'zzz_endurance' WHERE rule = 'charge_on_kill_endurance';
                UPDATE fx_rule_if SET rule = 'zzz_endurance' WHERE rule = 'charge_on_kill_endurance';
                UPDATE fx_rule_do SET rule = 'zzz_endurance' WHERE rule = 'charge_on_kill_endurance';
                """);
            for (int seed = 0; seed < 64; seed++)
            {
                var after = new Random(seed);
                foreach (int poisons in new[] { 0, 4, 5, 6 })
                foreach (bool frozen in new[] { false, true })
                foreach (var weapon in new WeaponProfile[] { default, new() { Shield = true }, new() { DualWield = true } })
                {
                    var kill = new ChargeEvent.Kill(MonsterRarity.Normal, Frozen: frozen, Poisons: poisons);
                    var gains = ChargeGains.Roll(kill, Chance, weapon, after);
                    var (types, next) = original[(seed, frozen, CaseIndex(poisons, frozen, weapon))];
                    Assert.Equal(types, gains.Select(g => g.Type));
                    Assert.Equal(next, after.Next());
                }
            }
        });
    }

    [Fact]
    public void Reload_applies_combined_conditions_charge_type_and_enabled_flag()
    {
        InTestWorld(edit =>
        {
            // This world alone requires a shield for the frozen Power source. Frenzy is an independent control.
            edit("""
                INSERT INTO fx_rule_if (rule, ord, condition, args)
                VALUES ('charge_on_kill_vs_frozen_1_power', 2, 'equipment', '{"is":"holding_shield"}');
                """);
            int Chance(uint stat) => stat is Stat.ChanceToGainPowerChargeOnKillingFrozenEnemyPct
                or Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct ? 100 : 0;
            void Check(bool shield, bool frozen, params ChargeType[] expected)
            {
                var gains = ChargeGains.Roll(new ChargeEvent.Kill(MonsterRarity.Normal, Frozen: frozen),
                    Chance, new() { Shield = shield }, new Random(1));
                Assert.Equal(expected, gains.Select(g => g.Type));
            }
            Check(false, false);
            Check(true, false);
            if (EffectRules.Enabled) Check(false, true, ChargeType.Frenzy);
            else Check(false, true, ChargeType.Power, ChargeType.Frenzy);
            Check(true, true, ChargeType.Power, ChargeType.Frenzy);

            edit("""UPDATE fx_rule_do SET args = '{"charge":"frenzy"}' WHERE rule = 'charge_on_kill_vs_frozen_1_power';""");
            Check(true, true, EffectRules.Enabled ? ChargeType.Frenzy : ChargeType.Power, ChargeType.Frenzy);
            edit("UPDATE fx_rules SET enabled = 0 WHERE id = 'charge_on_kill_vs_frozen_1_power';");
            if (EffectRules.Enabled) Check(true, true, ChargeType.Frenzy);
            else Check(true, true, ChargeType.Power, ChargeType.Frenzy);

            // Removing a live timer shifts the following slots. Power keeps its progress and the restored Frenzy
            // starts fresh. The startup fallback keeps both original timers running across both world edits.
            var timers = new ChargeGains.Timers();
            int Rate(uint stat) => stat is Stat.GainXFrenzyChargesPerSecond or Stat.GainXPowerChargesPerSecond ? 1 : 0;
            var random = new Random(1668);
            ChargeType[] Tick(double seconds) => [.. timers.Advance(seconds, Rate, false, false, random).Select(g => g.Type)];
            ChargeType[] due = EffectRules.Enabled ? [ChargeType.Power] : [ChargeType.Frenzy, ChargeType.Power];
            Assert.Empty(Tick(.75));
            edit("UPDATE fx_rules SET enabled = 0 WHERE id = 'frenzy_charges_each_second';");
            Assert.Equal(due, Tick(.25));
            Assert.Empty(Tick(.5));
            edit("UPDATE fx_rules SET enabled = 1 WHERE id = 'frenzy_charges_each_second';");
            Assert.Equal(due, Tick(.5));
            Assert.Equal(EffectRules.Enabled ? [ChargeType.Frenzy] : Array.Empty<ChargeType>(), Tick(.5));
        });
    }

    [Fact]
    public void Maligaro_uses_active_poisons_at_death_and_reloads_its_threshold()
    {
        InTestWorld(edit =>
        {
            int Chance(uint stat) => stat is Stat.GainPowerChargeOnKillVsEnemiesWithLessThan5PoisonsPct
                or Stat.GainFrenzyChargeOnKillVsEnemiesWith5PlusPoisonsPct ? 100 : 0;
            void Check(int count, ChargeType expected)
            {
                var kill = new ChargeEvent.Kill(MonsterRarity.Normal, Poisons: count);
                Assert.Equal(expected, Assert.Single(ChargeGains.Roll(kill, Chance, default, new Random(1))).Type);
            }

            var poisons = new MonsterPoisons();
            Check(poisons.Stacks(0), ChargeType.Power);
            for (int i = 0; i < 4; i++) poisons.Add(0, 1, 2);
            Check(poisons.Stacks(0), ChargeType.Power);
            poisons.Add(0, 1, 1);
            Check(poisons.Stacks(0), ChargeType.Frenzy);
            Check(poisons.Stacks(1), ChargeType.Power); // The fifth stack expired before death.
            poisons.Add(1, 1, 2);
            poisons.Add(1, 1, 2);
            Check(poisons.Stacks(1), ChargeType.Frenzy);

            poisons.RememberDeath(1);
            poisons.ClearAtDeath(3);
            Check(poisons.StacksAtDeath(4), ChargeType.Frenzy); // Delayed hit-kill callback.

            Check(3, ChargeType.Power);
            edit("""
                UPDATE fx_rule_if SET args = '{"at_least":3}'
                WHERE rule IN ('maligaro_poison_frenzy', 'maligaro_poison_power') AND condition = 'enemy_poison_count_at_death';
                """);
            Check(2, ChargeType.Power);
            Check(3, EffectRules.Enabled ? ChargeType.Frenzy : ChargeType.Power);
        });
    }

    [Fact]
    public void A_lethal_poison_tick_awards_the_charge_for_the_count_at_death()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var target = new SpawnedMonster("poisoned", new(105, 100, 0), 0, 0, 25) { Hostile = true };
        for (int i = 0; i < 5; i++) target.Poisons.Add(0, 10, 1);
        // The monster dies at 0.5 seconds. By the time the kill callback runs, all five stacks have expired.
        Assert.Equal(50, target.Poisons.Advance(2, 1, lifeAtStart: 25));
        target.Poisons.ClearAtDeath(2, poisonDeath: true);
        Assert.Equal(0, target.Poisons.Stacks(2));

        var player = fixture.Player;
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(player, owner))
            {
                values[Stat.GainPowerChargeOnKillVsEnemiesWithLessThan5PoisonsPct] = 100;
                values[Stat.GainFrenzyChargeOnKillVsEnemiesWith5PlusPoisonsPct] = 100;
            }
            return values;
        });
        Game.ChargesOnKill(player, target);
        var charges = Game.ChargesOf(player);
        charges.Step(2, _ => 0, () => default, alive: true, moving: false, inTown: false, new Random(1));
        Assert.Equal(1, charges.Effective(ChargeType.Frenzy));
        Assert.Equal(0, charges.Effective(ChargeType.Power));
    }

    [Fact]
    public void Ice_Bite_uses_the_minions_supported_skill_and_the_same_world_rule_as_the_player()
    {
        InTestWorld(edit =>
        {
            using var fixture = new TriggeredSummonTests.Fixture();
            var player = fixture.Player;
            var amulet = Game.Uniques.Create("Maligaro's Cruelty", new Random(1))!;
            Game.ItemsOf(player).Add(PlayerInventories.Amulet, 0, 0, amulet);
            ushort unlinked = Assert.Single(fixture.Equip(("Summon Stone Golem", 20)));
            var unlinkedStats = Game.SupportedSkill(player, unlinked).Stats;
            ushort source = Assert.Single(fixture.Equip(("Summon Stone Golem", 20), ("Ice Bite Support", 20),
                ("Power Charge On Critical Support", 20)));
            var stats = Game.SupportedSkill(player, source).Stats;
            int frenzy = stats[Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct];
            int power = stats[Stat.AddPowerChargeOnCriticalStrikePct];
            Assert.InRange(frenzy, 1, 99);
            Assert.InRange(power, 1, 99);
            Assert.True(Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.GainPowerChargeOnKillVsEnemiesWithLessThan5PoisonsPct) > 0);

            var body = new SpawnedMonster("golem", new(100, 100, 0), 0, 0, 100);
            var fighter = new GolemState.Golem(901, body, Game.GolemData.Find("SummonStoneGolem")!, source);
            var target = new SpawnedMonster("enemy", new(103, 100, 0), 0, 0, 100) { Hostile = true };
            void Check(bool critical, bool killed, IReadOnlyDictionary<uint, int> skill, int expectedFrenzyChance)
            {
                for (int seed = 0; seed < 64; seed++)
                {
                    var expected = new Random(seed);
                    var actual = new Random(seed);
                    bool gainPower = critical && RandomRolls.Chance(skill.GetValueOrDefault(Stat.AddPowerChargeOnCriticalStrikePct), 100, expected);
                    bool gainFrenzy = RandomRolls.Chance(expectedFrenzyChance, 100, expected);
                    fighter.CombatCharges = null;
                    Game.MinionHitChargesLocked(player, fighter, target, skill, critical, killed, 1, actual);
                    Assert.Equal(gainPower ? 1 : 0, fighter.CombatCharges?.Held(ChargeType.Power) ?? 0);
                    Assert.Equal(gainFrenzy ? 1 : 0, fighter.CombatCharges?.Held(ChargeType.Frenzy) ?? 0);
                    Assert.Equal(expected.Next(), actual.Next());
                }
                Assert.False(Game.ChargesOf(player).Pending);
            }
            void PlayerCanGain(bool expected)
            {
                var gains = ChargeGains.Roll(new ChargeEvent.Kill(MonsterRarity.Normal, Frozen: true),
                    key => key == Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct ? 100 : 0, default, new Random(1));
                Assert.Equal(expected, gains.Any(g => g.Type == ChargeType.Frenzy));
            }
            Check(false, true, stats, 0);
            target.Ailments.Shatter();
            Check(false, false, stats, 0);
            Check(true, true, stats, frenzy);
            Check(false, true, unlinkedStats, 0);
            PlayerCanGain(true);

            edit("UPDATE fx_rules SET enabled = 0 WHERE id = 'charge_on_kill_vs_frozen_2_frenzy';");
            Check(true, true, stats, EffectRules.Enabled ? 0 : frenzy);
            PlayerCanGain(!EffectRules.Enabled);

            edit("""
                UPDATE fx_rules SET enabled = 1 WHERE id = 'charge_on_kill_vs_frozen_2_frenzy';
                DELETE FROM fx_rule_when WHERE rule = 'charge_on_kill_vs_frozen_2_frenzy' AND ord = 1;
                """);
            Check(true, true, stats, EffectRules.Enabled ? 0 : frenzy);
            PlayerCanGain(true);
        });
    }

    [Fact]
    public async Task Player_and_monster_hits_preserve_charge_order_rng_and_recipient()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        int Actor(uint stat) => stat switch
        {
            Stat.AddFrenzyChargeOnSkillHitPct => 20,
            Stat.AddPowerChargeOnHitPct => 36,
            Stat.AddPowerChargeOnSkillHitPct => 50,
            Stat.AddPowerChargeOnCriticalStrikePct => 27,
            _ => 0
        };
        int Skill(uint stat) => stat switch
        {
            Stat.AddFrenzyChargeOnSkillHitPct => 10,
            Stat.AddPowerChargeOnHitPct => 8,
            Stat.AddPowerChargeOnSkillHitPct => 17,
            _ => 0
        };
        for (int seed = 0; seed < 64; seed++)
        {
            var expected = new Random(seed);
            var actual = new Random(seed);
            foreach (bool critical in new[] { false, true })
            {
                var hit = new ChargeEvent.Hit(critical, false, true, MonsterRarity.Normal, Skill: Skill);
                Assert.Equal(ChargeWorldRuleReference.Roll(hit, Actor, default, expected),
                    ChargeGains.Roll(hit, Actor, default, actual));
                Assert.Equal(expected.Next(), actual.Next());
            }

            // The generic Power chance belongs to players, even when present on the monster.
            var attacker = HitChargeMonster(31, 67);
            bool frenzy = RandomRolls.Chance(31, 100, expected);
            bool power = RandomRolls.Chance(67, 100, expected);
            Game.MonsterChargesOnHitDealtLocked(fixture.Player, 0, attacker, false, false, 1, actual);
            Assert.Equal((0, frenzy ? 1 : 0, power ? 1 : 0), Game.MonsterChargesOf(attacker));
            Assert.Equal(expected.Next(), actual.Next());

            Game.MonsterChargesOnHitDealtLocked(fixture.Player, 0, attacker, false, true, 2, actual);
            Assert.Equal((0, frenzy ? 1 : 0, power ? 1 : 0), Game.MonsterChargesOf(attacker));
            Assert.Equal(expected.Next(), actual.Next());
        }

        var owner = fixture.Player;
        ushort skill = Assert.Single(fixture.Equip(("Summon Flame Golem", 20)));
        uint id = await Game.SummonGolem(owner, skill, Game.GolemData.Find("SummonFlameGolem")!, (105, 100));
        var golem = owner.Golems.All[id];
        var golemAttacker = HitChargeMonster(100, 100);
        var spell = new MonsterAttack(0x4000, 1, 100, DamagePacket.Of(DamageType.Chaos, 10, 10)) { Spell = true };
        Assert.True(Game.GolemTakeHitLocked(owner, golem, 401, golemAttacker, spell, 2));
        Assert.Equal((0, 1, 1), Game.MonsterChargesOf(golemAttacker));
        Assert.Equal(0, golem.CombatCharges?.Held(ChargeType.Frenzy) ?? 0);
        Assert.Equal(0, golem.CombatCharges?.Held(ChargeType.Power) ?? 0);
        Assert.False(Game.ChargesOf(owner).Pending);
    }

    [Fact]
    public void Disabling_one_hit_rule_on_reload_changes_both_actors()
    {
        InTestWorld(edit =>
        {
            using var fixture = new TriggeredSummonTests.Fixture();
            void Check(bool frenzy)
            {
                // Half the chance comes from the character and half from the skill it actually used.
                int Half(uint stat) => stat is Stat.AddFrenzyChargeOnSkillHitPct or Stat.AddPowerChargeOnHitPct
                    or Stat.AddPowerChargeOnSkillHitPct ? 50 : 0;
                var hit = new ChargeEvent.Hit(false, false, true, MonsterRarity.Normal, Skill: Half);
                var gains = ChargeGains.Roll(hit, Half, default, new Random(2));
                string[] expected = frenzy ? ["add_frenzy_charge_on_skill_hit_%", "add_power_charge_on_hit_%",
                    "add_power_charge_on_skill_hit_%"] : ["add_power_charge_on_hit_%", "add_power_charge_on_skill_hit_%"];
                Assert.Equal(expected, gains.Select(g => g.Source));
                var attacker = HitChargeMonster(100, 100);
                Game.MonsterChargesOnHitDealtLocked(fixture.Player, 0, attacker, false, false, 1, new Random(2));
                Assert.Equal((0, frenzy ? 1 : 0, 1), Game.MonsterChargesOf(attacker));
            }
            Check(true);
            edit("UPDATE fx_rules SET enabled = 0 WHERE id = 'frenzy_on_skill_hit';");
            Check(!EffectRules.Enabled);

            edit("UPDATE fx_rules SET position = 40 WHERE id = 'power_on_hit';");
            var hit = new ChargeEvent.Hit(false, false, true, MonsterRarity.Normal);
            var power = ChargeGains.Roll(hit, stat => stat is Stat.AddPowerChargeOnHitPct
                or Stat.AddPowerChargeOnSkillHitPct ? 100 : 0, default, new Random(2));
            string[] order = EffectRules.Enabled ? ["add_power_charge_on_skill_hit_%", "add_power_charge_on_hit_%"]
                : ["add_power_charge_on_hit_%", "add_power_charge_on_skill_hit_%"];
            Assert.Equal(order, power.Select(g => g.Source));
        });
    }

    [Fact]
    public void Every_charge_event_rolls_the_world_rules_as_the_original_rules_did()
    {
        // Random events, weapons and stats (negative, 0, partial, 100 and more, on the character and on the used skill):
        // the world rows award the same charges as the C# lists and leave the random draws where those left them.
        uint[] stats = ChargeWorldRuleReference.StatsUnderTest;
        int[] values = [-3, 0, 1, 37, 99, 100, 150];
        WeaponProfile[] weapons = [default, new() { Shield = true }, new() { DualWield = true }, new() { Wand = true },
            new() { Claw = true }, new() { Dagger = true }, new() { Bow = true }];
        MonsterRarity[] rarities = [MonsterRarity.Normal, MonsterRarity.Magic, MonsterRarity.Rare, MonsterRarity.Unique];
        var pick = new Random(1375);
        T One<T>(T[] items) => items[pick.Next(items.Length)];
        bool Coin() => pick.Next(2) == 0;
        Dictionary<uint, int> Some() => stats.Where(_ => pick.Next(3) == 0).ToDictionary(s => s, _ => One(values));
        Func<uint, int>? Skill()
        {
            if (Coin()) return null;
            var own = Some();
            return own.GetValueOrDefault;
        }
        ChargeEvent Event() => pick.Next(6) switch
        {
            0 => new ChargeEvent.Kill(One(rarities), Coin(), pick.Next(8), Skill()),
            1 => new ChargeEvent.Hit(Coin(), Coin(), One<bool?>([null, true, false]), One(rarities),
                One<string?>([null, "Sweep", "IceSpear", "PowerSiphon", "Frenzy", "Fireball"]), Skill(), Coin(), Coin(),
                Coin(), Coin(), Coin(), Coin(), Coin()) { NoArmour = Coin(), NoEvasion = Coin() },
            2 => new ChargeEvent.WhenHit(Coin()),
            3 => new ChargeEvent.Block(Coin()),
            4 => new ChargeEvent.Stun(Coin(), Skill())
                { SkillEffect = One<string?>([null, "Sweep", "GroundSlam", "VaalGroundSlam"]) },
            _ => new ChargeEvent.SkillUse(Coin(), Coin(), Coin(), Coin()),
        };
        var rules = EffectRules.Fast;
        for (int i = 0; i < 4000; i++)
        {
            var character = Some();
            var e = Event();
            var weapon = One(weapons);
            var expected = new Random(i);
            var actual = new Random(i);
            Assert.Equal(ChargeWorldRuleReference.Roll(e, character.GetValueOrDefault, weapon, expected),
                ChargeGains.Roll(e, character.GetValueOrDefault, weapon, actual));
            Assert.Equal(expected.Next(), actual.Next());
        }
        // The monster's and the minion's copies of two of those lines are the same rows.
        Assert.Equal([(Stat.ChanceToGainEnduranceChargeWhenHitPct, ChargeType.Endurance)], rules.MonsterWhenHitCharges);
        Assert.Equal([Stat.AddPowerChargeOnCriticalStrikePct], rules.MinionHitCharges.Select(r => r.Stat));
    }

    [Fact]
    public void Charge_rows_that_break_the_order_or_ask_for_unknown_facts_fail_validation()
    {
        var world = GameData.Current;
        GameDataStore.FxRuleRow Row(string id) => Assert.Single(world.FxRules, r => r.Id == id);
        void Refused(string why, params GameDataStore.FxRuleRow[] changed)
        {
            var ids = changed.Select(r => r.Id).ToHashSet();
            var error = Assert.Throws<InvalidDataException>(() => EffectRules.Validate(
                world with { FxRules = [.. world.FxRules.Where(r => !ids.Contains(r.Id)), .. changed] }));
            Assert.Contains(why, error.Message);
        }
        const string rare = "chance_to_gain_power_charge_on_rare_or_unique_enemy_hit_%";
        Refused("position 110 is already taken for hit", Row(rare) with { Position = 110 });
        Refused("already has a hit charge rule", Row(rare) with { Id = "second_copy", Position = 999 });
        Refused("unsupported critical condition for kill", Row("charge_on_kill_power") with
            { If = [.. Row("charge_on_kill_power").If, (0, "critical", false, "{}")] });
        Refused("unsupported enemy_frozen condition for when_hit", Row("add_frenzy_charge_when_hit_%") with
            { If = [.. Row("add_frenzy_charge_when_hit_%").If, (0, "enemy_frozen", false, "{}")] });
        Refused("minion or monster charge rule needs a chance", Row("chance_to_gain_endurance_charge_on_crit_%") with
            { When = [("hit", "{}"), ("hit", """{"who":"monster"}""")] });
        Refused("gains one named charge", Row("power_frenzy_or_endurance_charge_on_kill_%") with
            { When = [("kill", "{}"), ("kill", """{"who":"minion"}""")] });
        Refused("expected a position", Row(rare) with { Position = null });
        EffectRules.Validate(world);
    }

    static SpawnedMonster HitChargeMonster(int frenzy, int power)
    {
        var monster = new SpawnedMonster("attacker", new(100, 100, 0), 0, 0, 1000) { Hostile = true };
        monster.SetTemporaryStats("on hit", new Dictionary<uint, int>
        {
            [Stat.AddFrenzyChargeOnSkillHitPct] = frenzy,
            [Stat.AddPowerChargeOnHitPct] = 100,
            [Stat.AddPowerChargeOnSkillHitPct] = power
        });
        return monster;
    }

    internal static void InTestWorld(Action<Action<string>> test)
    {
        string path = Path.ChangeExtension(TestEnvironment.ScratchWorld, Guid.NewGuid() + ".db");
        try
        {
            GameData.Open(path);
            using var db = SqlUpdater.Open(path);
            void Edit(string sql)
            {
                using var transaction = db.BeginTransaction();
                using var command = db.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                command.ExecuteNonQuery();
                transaction.Commit();
                GameData.Reload("effect rule test");
            }
            test(Edit);
        }
        finally
        {
            GameData.Open(TestEnvironment.ScratchWorld);
        }
    }
}
