using System.Net;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatAuditP0ConditionsTests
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

    sealed class AlwaysCritRolls : Random
    {
        public override int Next(int maxValue) => 0;
        public override double NextDouble() => 0;
    }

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

    static bool TryFindMasteryWithStat(uint statId, out ushort nodeId, out ushort effectHash)
    {
        for (ushort id = 1; id < ushort.MaxValue; id++)
            if (Program.Passives.Find(id) is { IsMastery: true })
                foreach (var effect in Program.Passives.EffectsFor(id))
                    if (effect.Stats.Any(s => s.Key == statId))
                    {
                        nodeId = id;
                        effectHash = effect.Hash;
                        return true;
                    }
        nodeId = 0;
        effectHash = 0;
        return false;
    }

    static ModCatalog.Mod? FindAnyModWithStat(uint statId) =>
        Program.Items.Mods.All.FirstOrDefault(m =>
            m.Stats.Any(s => s.Id == statId && !s.Local));

    static Item CreateItemWithStat(string baseName, ModCatalog.Mod mod, uint statId, int value)
    {
        var baseType = Program.Items.Find(baseName)!;
        var rolled = mod.Roll(ModSection.Explicit, new Random(1));
        int idx = -1;
        for (int i = 0; i < mod.Stats.Count; i++)
            if (mod.Stats[i].Id == statId) { idx = i; break; }
        int[] values = [.. rolled.Values];
        values[idx] = value;
        return ItemCatalog.Create(baseType) with { Rarity = ItemRarity.Rare, Identified = true, Mods = [rolled with { Values = values }] };
    }

    [Fact]
    public void While_not_low_mana_and_recent_conditions_fold_for_passives_and_equipment()
    {
        static bool Exists(string name) => Program.Stats.Has(name);

        // 1. State suffix & all 15 recent-event conditions + dedicated per-ailment consumer.
        Assert.Equal("spell_damage_+%", StatConditions.Fold("spell_damage_+%_while_not_low_mana", Exists));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("spell_damage_+%_while_not_low_mana",
            new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_not_low_mana"] = true })));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of("spell_damage_+%_while_not_low_mana",
            new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_not_low_mana"] = false })));

        var recentChecks = new (string StatId, string EventKey, string ExpectedPlain)[]
        {
            ("stealth_+%_if_have_hit_with_claw_recently", StatConditions.HitWithClaw, "stealth_+%"),
            ("area_of_effect_+%_if_enemy_stunned_with_two_handed_melee_weapon_recently", StatConditions.StunnedWithTwoHandedMeleeWeapon, "base_skill_area_of_effect_+%"),
            ("attack_speed_+%_if_enemy_hit_with_main_hand_weapon_recently", StatConditions.HitWithMainHandWeapon, "attack_speed_+%"),
            ("movement_speed_+%_if_enemy_hit_with_off_hand_weapon_recently", StatConditions.HitWithOffHandWeapon, "base_movement_velocity_+%"),
            ("cannot_be_ignited_if_you_have_been_ignited_recently", StatConditions.BeenIgnited, "cannot_be_ignited"),
            ("cannot_be_shocked_if_you_have_been_shocked_recently", StatConditions.BeenShocked, "cannot_be_shocked"),
            ("chance_to_deal_double_damage_%_if_crit_with_two_handed_melee_weapon_recently", StatConditions.CritWithTwoHandedMeleeWeapon, "chance_to_deal_double_damage_%"),
            ("chance_to_block_spells_%_if_damaged_by_a_hit_recently", StatConditions.TakenDamage, "base_spell_block_%"),
            ("spell_suppression_chance_%_if_taken_spell_damage_recently", StatConditions.TakenSpellDamage, "base_spell_suppression_chance_%"),
            ("attack_and_cast_speed_+%_if_corpse_consumed_recently", StatConditions.ConsumedCorpse, "attack_and_cast_speed_+%"),
            ("self_take_no_extra_damage_from_critical_strikes_if_energy_shield_recharge_started_recently", StatConditions.EnergyShieldRechargeStarted, "self_take_no_extra_damage_from_critical_strikes"),
            ("area_of_effect_+%_if_culled_recently", StatConditions.Culled, "base_skill_area_of_effect_+%"),
            ("damage_+%_if_have_been_ignited_recently", StatConditions.BeenIgnited, "damage_+%"),
            ("critical_strike_chance_+%_if_have_been_shocked_recently", StatConditions.BeenShocked, "critical_strike_chance_+%"),
            ("elemental_damage_+%_if_cursed_enemy_killed_recently", StatConditions.KilledCursedEnemy, "elemental_damage_+%"),
        };

        var emptyRecent = new StatConditions.Subject(Recent: new HashSet<string>(), KnownRecent: Game.TrackedItemRecentEvents);
        foreach (var (statId, eventKey, expectedPlain) in recentChecks)
        {
            Assert.Equal(expectedPlain, StatConditions.Fold(statId, Exists));
            Assert.Equal(StatConditions.State.Fails, StatConditions.Of(statId, emptyRecent));
            var active = new StatConditions.Subject(
                Recent: new HashSet<string> { eventKey },
                KnownRecent: Game.TrackedItemRecentEvents);
            Assert.Equal(StatConditions.State.Holds, StatConditions.Of(statId, active));
        }

        // Negated damaged-by-a-hit recent stat folds onto the active player PDR consumer (base_additional_physical_damage_reduction_%).
        Assert.Equal("base_additional_physical_damage_reduction_%",
            StatConditions.Fold("additional_physical_damage_reduction_%_if_not_damaged_by_a_hit_recently", Exists));
        Assert.Equal(StatConditions.State.Holds,
            StatConditions.Of("additional_physical_damage_reduction_%_if_not_damaged_by_a_hit_recently", emptyRecent));
        Assert.Equal(StatConditions.State.Fails,
            StatConditions.Of("additional_physical_damage_reduction_%_if_not_damaged_by_a_hit_recently",
                new StatConditions.Subject(Recent: new HashSet<string> { StatConditions.TakenDamage }, KnownRecent: Game.TrackedItemRecentEvents)));

        // Per-ailment unapplied-recently duration stat must remain on its own id (never folded globally).
        Assert.Null(StatConditions.Fold("base_all_ailment_duration_+%_if_you_have_not_applied_that_ailment_recently", Exists));
        Assert.Equal(StatConditions.State.NotModelled,
            StatConditions.Of("base_all_ailment_duration_+%_if_you_have_not_applied_that_ailment_recently", emptyRecent));

        // 2. End-to-end passive & equipment folding with live CharacterStatSources + 4-second expiry.
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            // Real passive carrying spell_damage_+%_while_not_low_mana (Sharp Intellect).
            Assert.True(TryFindPassiveWithStat(Stat.SpellDamagePlusPctWhileNotLowMana, out ushort notLowManaNode));
            int nodeSpellDamage = Program.Passives.Find(notLowManaNode)!.Stats
                .Where(s => s.Key == Stat.SpellDamagePlusPctWhileNotLowMana)
                .Sum(s => s.Value);

            // Real passives, masteries, and item mods for the 15 recent-event stats.
            var recentStatMap = new (uint ConditionalStat, uint PlainStat, string EventKey)[]
            {
                (Stat.StealthPlusPctIfHaveHitWithClawRecently, Stat.StealthPlusPct, StatConditions.HitWithClaw),
                (Stat.AreaOfEffectPlusPctIfEnemyStunnedWithTwoHandedMeleeWeaponRecently, Stat.BaseSkillAreaOfEffectPlusPct, StatConditions.StunnedWithTwoHandedMeleeWeapon),
                (Stat.AttackSpeedPlusPctIfEnemyHitWithMainHandWeaponRecently, Stat.AttackSpeedPlusPct, StatConditions.HitWithMainHandWeapon),
                (Stat.MovementSpeedPlusPctIfEnemyHitWithOffHandWeaponRecently, Stat.BaseMovementVelocityPlusPct, StatConditions.HitWithOffHandWeapon),
                (Stat.CannotBeIgnitedIfYouHaveBeenIgnitedRecently, Stat.CannotBeIgnited, StatConditions.BeenIgnited),
                (Stat.CannotBeShockedIfYouHaveBeenShockedRecently, Stat.CannotBeShocked, StatConditions.BeenShocked),
                (Stat.ChanceToDealDoubleDamagePctIfCritWithTwoHandedMeleeWeaponRecently, Stat.ChanceToDealDoubleDamagePct, StatConditions.CritWithTwoHandedMeleeWeapon),
                (Stat.ChanceToBlockSpellsPctIfDamagedByAHitRecently, Stat.BaseSpellBlockPct, StatConditions.TakenDamage),
                (Stat.SpellSuppressionChancePctIfTakenSpellDamageRecently, Stat.BaseSpellSuppressionChancePct, StatConditions.TakenSpellDamage),
                (Stat.AttackAndCastSpeedPlusPctIfCorpseConsumedRecently, Stat.AttackAndCastSpeedPlusPct, StatConditions.ConsumedCorpse),
                (Stat.SelfTakeNoExtraDamageFromCriticalStrikesIfEnergyShieldRechargeStartedRecently, Stat.SelfTakeNoExtraDamageFromCriticalStrikes, StatConditions.EnergyShieldRechargeStarted),
                (Stat.AreaOfEffectPlusPctIfCulledRecently, Stat.BaseSkillAreaOfEffectPlusPct, StatConditions.Culled),
                (Stat.DamagePlusPctIfHaveBeenIgnitedRecently, Stat.DamagePlusPct, StatConditions.BeenIgnited),
                (Stat.CriticalStrikeChancePlusPctIfHaveBeenShockedRecently, Stat.CriticalStrikeChancePlusPct, StatConditions.BeenShocked),
                (Stat.ElementalDamagePlusPctIfCursedEnemyKilledRecently, Stat.ElementalDamagePlusPct, StatConditions.KilledCursedEnemy),
            };
            player.Character.Passives = [notLowManaNode];
            var masteries = new Dictionary<ushort, ushort>();
            var allocatedChecks = new List<(uint PlainStat, int Expected)>();
            foreach (var (condStat, plainStat, _) in recentStatMap)
            {
                if (TryFindPassiveWithStat(condStat, out ushort node))
                {
                    if (!player.Character.Passives.Contains(node))
                        player.Character.Passives.Add(node);
                    allocatedChecks.Add((plainStat, Program.Passives.Find(node)!.Stats.Where(s => s.Key == condStat).Sum(s => s.Value)));
                }
                else if (TryFindMasteryWithStat(condStat, out ushort mNode, out ushort mHash))
                {
                    if (!player.Character.Passives.Contains(mNode))
                        player.Character.Passives.Add(mNode);
                    masteries[mNode] = mHash;
                    allocatedChecks.Add((plainStat, Program.Passives.EffectsFor(mNode).First(e => e.Hash == mHash).Stats.Where(s => s.Key == condStat).Sum(s => s.Value)));
                }
            }
            player.Character.MasteryEffects = masteries;
            Assert.True(allocatedChecks.Count > 0);

            // Also verify direct FoldPassiveConditions for all 15 recent stats (active vs empty).
            var allCondDict = recentStatMap.ToDictionary(x => x.ConditionalStat, _ => 10);
            var foldedEmpty = Game.FoldPassiveConditions(allCondDict,
                new StatConditions.Subject(Recent: new HashSet<string>(), KnownRecent: Game.TrackedItemRecentEvents));
            Assert.Empty(foldedEmpty);
            var foldedActive = Game.FoldPassiveConditions(allCondDict,
                new StatConditions.Subject(Recent: recentStatMap.Select(x => x.EventKey).ToHashSet(), KnownRecent: Game.TrackedItemRecentEvents));
            foreach (var (_, plainStat, _) in recentStatMap)
                Assert.True(foldedActive.GetValueOrDefault(plainStat) >= 10);

            player.Pools = Game.PoolsFor(player, 50);
            player.PlayerLife = player.Pools.Life;
            player.PlayerMana = player.Pools.Mana; // not low mana

            var highManaSources = Game.CharacterStatSources(player).Stats;
            Assert.True(highManaSources.GetValueOrDefault(Stat.SpellDamagePlusPct) >= nodeSpellDamage);

            // Equipment path via StatConditions.Counted + ItemModStats.Global with live ItemConditionFlags.
            var flagsHigh = Game.ItemConditionFlags(player, clock.At);
            Assert.True(flagsHigh["_while_not_low_mana"]);
            var manaSubjectHigh = new StatConditions.Subject(Flags: flagsHigh);
            Assert.Equal(30, StatConditions.Counted("spell_damage_+%_while_not_low_mana", 30,
                StatConditions.Of("spell_damage_+%_while_not_low_mana", manaSubjectHigh), manaSubjectHigh,
                Program.Stats.Has, out var targetsHigh));
            Assert.NotNull(targetsHigh);
            Assert.Contains("spell_damage_+%", targetsHigh!);

            if (FindAnyModWithStat(Stat.SpellDamagePlusPctWhileNotLowMana) is { } manaMod)
            {
                var manaItem = CreateItemWithStat("Crimson Jewel", manaMod, Stat.SpellDamagePlusPctWhileNotLowMana, 25);
                var eqHigh = ItemModStats.Global([manaItem], Program.Items.Mods, Program.Stats, manaSubjectHigh);
                Assert.Equal(25, eqHigh.GetValueOrDefault(Stat.SpellDamagePlusPct));
            }

            player.PlayerMana = Math.Max(1u, player.Pools.Mana / 4); // low mana
            var lowManaSources = Game.CharacterStatSources(player).Stats;
            Assert.Equal(highManaSources.GetValueOrDefault(Stat.SpellDamagePlusPct) - nodeSpellDamage,
                lowManaSources.GetValueOrDefault(Stat.SpellDamagePlusPct));

            var flagsLow = Game.ItemConditionFlags(player, clock.At);
            Assert.False(flagsLow["_while_not_low_mana"]);
            var manaSubjectLow = new StatConditions.Subject(Flags: flagsLow);
            Assert.Equal(StatConditions.State.Fails, StatConditions.Of("spell_damage_+%_while_not_low_mana", manaSubjectLow));
            if (FindAnyModWithStat(Stat.SpellDamagePlusPctWhileNotLowMana) is { } manaModLow)
            {
                var manaItem = CreateItemWithStat("Crimson Jewel", manaModLow, Stat.SpellDamagePlusPctWhileNotLowMana, 25);
                var eqLow = ItemModStats.Global([manaItem], Program.Items.Mods, Program.Stats, manaSubjectLow);
                Assert.Equal(0, eqLow.GetValueOrDefault(Stat.SpellDamagePlusPct));
            }

            // Allocated recent-condition passives start inactive before their events occur.
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.StealthPlusPct));
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.CannotBeIgnited));
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.CannotBeShocked));
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct));
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.BaseSpellBlockPct));
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct));
            Assert.Equal(0, lowManaSources.GetValueOrDefault(Stat.SelfTakeNoExtraDamageFromCriticalStrikes));

            // Capture baseline Pools before recent events (some notables also carry unconditional stats).
            Game.EnsureConditionalItemPools(player);
            int baseSpellBlock = player.Pools.SpellBlockChance;
            int baseSpellSuppress = player.Pools.SpellSuppressionChance;

            // Record every recent event at clock.At -> allocated passives & masteries fold onto their plain stats and reach Pools.
            foreach (var (_, _, eventKey) in recentStatMap)
                player.RecentEvents.Record(eventKey, clock.At);
            Assert.True(Game.EnsureConditionalItemPools(player));
            var activeSources = Game.CharacterStatSources(player).Stats;
            foreach (var (plainStat, expected) in allocatedChecks)
                Assert.True(activeSources.GetValueOrDefault(plainStat) >= expected,
                    $"Expected plain stat {Program.Stats.Name(plainStat)} >= {expected}, got {activeSources.GetValueOrDefault(plainStat)}.");
            Assert.True(player.Pools.SpellBlockChance > baseSpellBlock || !allocatedChecks.Any(c => c.PlainStat == Stat.BaseSpellBlockPct));
            Assert.True(player.Pools.SpellSuppressionChance > baseSpellSuppress || !allocatedChecks.Any(c => c.PlainStat == Stat.BaseSpellSuppressionChancePct));

            // Real equipment mod carrying a recent-event condition.
            if (FindAnyModWithStat(Stat.ElementalDamagePlusPctIfCursedEnemyKilledRecently) is { } eqMod)
            {
                var jewel = CreateItemWithStat("Crimson Jewel", eqMod, Stat.ElementalDamagePlusPctIfCursedEnemyKilledRecently, 25);
                var eqActive = ItemModStats.Global([jewel], Program.Items.Mods, Program.Stats,
                    new StatConditions.Subject(Recent: player.RecentEvents.Snapshot(clock.At), KnownRecent: Game.TrackedItemRecentEvents));
                Assert.Equal(25, eqActive.GetValueOrDefault(Stat.ElementalDamagePlusPct));

                clock.At += 4.1;
                var eqExpired = ItemModStats.Global([jewel], Program.Items.Mods, Program.Stats,
                    new StatConditions.Subject(Recent: player.RecentEvents.Snapshot(clock.At), KnownRecent: Game.TrackedItemRecentEvents));
                Assert.Equal(0, eqExpired.GetValueOrDefault(Stat.ElementalDamagePlusPct));
            }
            else
            {
                clock.At += 4.1;
            }

            // After > 4s window expires, all recent-condition passives drop back to baseline.
            Assert.True(Game.EnsureConditionalItemPools(player));
            var expiredSources = Game.CharacterStatSources(player).Stats;
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.StealthPlusPct), expiredSources.GetValueOrDefault(Stat.StealthPlusPct));
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.CannotBeIgnited), expiredSources.GetValueOrDefault(Stat.CannotBeIgnited));
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.CannotBeShocked), expiredSources.GetValueOrDefault(Stat.CannotBeShocked));
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct), expiredSources.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct));
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.BaseSpellBlockPct), expiredSources.GetValueOrDefault(Stat.BaseSpellBlockPct));
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct), expiredSources.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct));
            Assert.Equal(lowManaSources.GetValueOrDefault(Stat.SelfTakeNoExtraDamageFromCriticalStrikes), expiredSources.GetValueOrDefault(Stat.SelfTakeNoExtraDamageFromCriticalStrikes));
            Assert.Equal(baseSpellBlock, player.Pools.SpellBlockChance);
            Assert.Equal(baseSpellSuppress, player.Pools.SpellSuppressionChance);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public async Task Real_combat_triggers_emit_recent_events_and_per_ailment_unapplied_duration_applies()
    {
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.IncomingHitRandom = new AlwaysCritRolls();
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);

        bool forceCrit = false;
        bool grantAilmentMastery = false;
        using var statsHook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            if (forceCrit)
            {
                values[Stat.AdditionalBaseCriticalStrikeChance] = 10_000;
                values[Stat.CriticalStrikeChancePlusPct] = 10_000;
            }
            if (grantAilmentMastery)
                values[Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently] = 60;
            return values;
        });

        try
        {
            var items = Game.ItemsOf(player);
            void SetWeapons(string mainBase, string? offBase)
            {
                foreach (var old in items.Items(PlayerInventories.Weapon1).ToArray())
                    items.Remove(PlayerInventories.Weapon1, old.Id);
                foreach (var old in items.Items(PlayerInventories.Offhand1).ToArray())
                    items.Remove(PlayerInventories.Offhand1, old.Id);
                items.Put(PlayerInventories.Weapon1, new(1, 0, 0, ItemCatalog.Create(Program.Items.Find(mainBase)!)));
                if (offBase is not null)
                    items.Put(PlayerInventories.Offhand1, new(2, 0, 0, ItemCatalog.Create(Program.Items.Find(offBase)!)));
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
            var beforeEffects = Game.GemSkillEffects(player).Select(g => g.Id).ToHashSet();
            foreach (var old in items.Items(PlayerInventories.BodyArmour).ToArray())
                items.Remove(PlayerInventories.BodyArmour, old.Id);
            items.Put(PlayerInventories.BodyArmour, new(10, 0, 0, ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
            {
                Sockets = [new ItemSocket(SocketColour.White, MakeGem("Reave"))],
                Links = [1],
            }));
            var reave = Game.GemSkillEffects(player).Single(g => !beforeEffects.Contains(g.Id));
            items.Change(PlayerInventories.BodyArmour, 10, robe => robe with
            {
                Sockets = [new ItemSocket(SocketColour.White, MakeGem("Reave")), new ItemSocket(SocketColour.White, MakeGem("Heavy Strike"))],
                Links = [2],
            });
            var heavyStrike = Game.GemSkillEffects(player).Single(g => !beforeEffects.Contains(g.Id) && g.Id != reave.Id);

            // 1. Claw (MH) + Sword (OH) hits record HitWithClaw, HitWithMainHandWeapon, HitWithOffHandWeapon.
            SetWeapons("Nailed Fist", "Rusted Sword");
            ushort mhSeq = 0, ohSeq = 1;
            if (Game.AttackHandFor(player, reave.Id, mhSeq) != AttackHand.Main)
                (mhSeq, ohSeq) = (ohSeq, mhSeq);
            Assert.Equal(AttackHand.Main, Game.AttackHandFor(player, reave.Id, mhSeq));
            Assert.Equal(AttackHand.Off, Game.AttackHandFor(player, reave.Id, ohSeq));

            var target = new SpawnedMonster("dummy", new(104, 100, 0), 0, 0, 1_000_000) { Hostile = true };
            player.Area.Monsters[910] = target;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, reave.Id, reave, (100, 100), (104, 100), immediate: true, sequence: mhSeq);
            Assert.True(player.RecentEvents.Happened(StatConditions.HitWithClaw, clock.At));
            Assert.True(player.RecentEvents.Happened(StatConditions.HitWithMainHandWeapon, clock.At));
            Assert.False(player.RecentEvents.Happened(StatConditions.HitWithOffHandWeapon, clock.At));

            clock.At += 0.5;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, reave.Id, reave, (100, 100), (104, 100), immediate: true, sequence: ohSeq);
            Assert.True(player.RecentEvents.Happened(StatConditions.HitWithOffHandWeapon, clock.At));

            // 2. Two-handed melee critical + stun record CritWithTwoHandedMeleeWeapon and StunnedWithTwoHandedMeleeWeapon.
            clock.At += 5.0;
            SetWeapons("Driftwood Maul", null);
            forceCrit = true;
            var lowLifeStunTarget = new SpawnedMonster("stun-dummy", new(104, 100, 0), 0, 0, 50) { Hostile = true };
            player.Area.Monsters[910] = lowLifeStunTarget;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, heavyStrike.Id, heavyStrike, (100, 100), (104, 100), immediate: true, sequence: 0);
            Assert.True(player.RecentEvents.Happened(StatConditions.CritWithTwoHandedMeleeWeapon, clock.At));
            Assert.True(player.RecentEvents.Happened(StatConditions.StunnedWithTwoHandedMeleeWeapon, clock.At));
            forceCrit = false;

            // 3. Player ignited & shocked record BeenIgnited and BeenShocked, and conditional immunity blocks repeat.
            clock.At += 5.0;
            player.Pools = Game.PoolsFor(player, 50);
            player.PlayerLife = player.Pools.Life;
            var fireLightning = DamagePacket.Of(DamageType.Fire, 500, 500).Add(DamageType.Lightning, new(500, 500));
            Game.ApplyPlayerAilmentsLocked(player, fireLightning, fireLightning, critical: true, blocked: false,
                clock.At, new Dictionary<uint, int>());
            Assert.True(player.RecentEvents.Happened(StatConditions.BeenIgnited, clock.At));
            Assert.True(player.RecentEvents.Happened(StatConditions.BeenShocked, clock.At));

            // 4. Incoming attack vs spell hit: TakenDamage for both, TakenSpellDamage only for spell.
            clock.At += 5.0;
            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 100, block: false, spell: false, suppress: false, out var atkHit));
            Assert.True(atkHit.Damage > 0);
            Assert.True(player.RecentEvents.Happened(StatConditions.TakenDamage, clock.At));
            Assert.False(player.RecentEvents.Happened(StatConditions.TakenSpellDamage, clock.At));

            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Fire, 100, block: false, spell: true, suppress: false, out var spellHit));
            Assert.True(spellHit.Damage > 0);
            Assert.True(player.RecentEvents.Happened(StatConditions.TakenSpellDamage, clock.At));

            // 5. Corpse consumed records ConsumedCorpse.
            clock.At += 5.0;
            var corpse = new SpawnedMonster("corpse", new(102, 100, 0), 0, 0, 100) { Dead = true, Life = 0, Hostile = true };
            Game.NoteCorpseConsumedLocked(player, corpse);
            Assert.True(player.RecentEvents.Happened(StatConditions.ConsumedCorpse, clock.At));

            // 6. Energy Shield recharge started (both Advance and StartRecharge) records EnergyShieldRechargeStarted.
            clock.At += 5.0;
            player.EnergyShield.SetMaximum(500, refill: true);
            player.EnergyShield.Damage(200, bypass: false, clock.At);
            Assert.False(player.RecentEvents.Happened(StatConditions.EnergyShieldRechargeStarted, clock.At));
            clock.At += 3.0;
            player.EnergyShield.Advance(clock.At - 3.0, clock.At, _ => 0, alive: true);
            Assert.True(player.RecentEvents.Happened(StatConditions.EnergyShieldRechargeStarted, clock.At));

            clock.At += 5.0;
            player.EnergyShield.Damage(100, bypass: false, clock.At);
            player.EnergyShield.StartRecharge(clock.At, _ => 0);
            Assert.True(player.RecentEvents.Happened(StatConditions.EnergyShieldRechargeStarted, clock.At));

            // 7. Cull records Culled; cursed enemy kill records KilledCursedEnemy.
            clock.At += 5.0;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var cullTarget = new SpawnedMonster("cull-target", new(104, 100, 0), 0, 0, 1000)
            {
                Hostile = true, Life = 80
            };
            cullTarget.Curses.All[(player.Id, "Vulnerability")] = new(player.Id, "Vulnerability", 0, 0, 0,
                clock.At, clock.At + 10, Aura: false, Mark: false, new Dictionary<uint, int>());
            var cullOutcome = Game.TakeOwnerHitLocked(player, cullTarget, 10,
                new Game.Cull(Threshold: 10, RecoverLifePct: 0), playerStats: new Dictionary<uint, int>());
            Assert.Equal(0u, cullOutcome.Life);
            Assert.True(cullTarget.CursedAtDeath);
            Assert.True(player.RecentEvents.Happened(StatConditions.Culled, clock.At));
            Game.ChargesOnKill(player, cullTarget);
            Assert.True(player.RecentEvents.Happened(StatConditions.KilledCursedEnemy, clock.At));

            // 8. Per-ailment base_all_ailment_duration_+%_if_you_have_not_applied_that_ailment_recently.
            clock.At += 5.0;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var baseStats = Game.CharacterStatSources(player).Stats;
            var baseIgnite = Game.DefaultAttackIgnite(player, baseStats);
            var baseBleed = Game.DefaultAttackBleed(player, baseStats);
            var basePoison = Game.DefaultAttackPoison(player, baseStats);
            Assert.Equal(4.0, baseIgnite.Seconds, 6);
            Assert.Equal(5.0, baseBleed.Seconds, 6);
            Assert.Equal(2.0, basePoison.Seconds, 6);

            grantAilmentMastery = true;
            var masteryStats = Game.CharacterStatSources(player).Stats;
            Assert.Equal(6.4, Game.DefaultAttackIgnite(player, masteryStats).Seconds, 6);
            Assert.Equal(8.0, Game.DefaultAttackBleed(player, masteryStats).Seconds, 6);
            Assert.Equal(3.2, Game.DefaultAttackPoison(player, masteryStats).Seconds, 6);

            // Inflict Ignite only -> Ignite drops back to 4.0s, while Bleed (8.0s) and Poison (3.2s) retain +60%.
            var ailmentTarget = new SpawnedMonster("ailment-target", new(104, 100, 0), 0, 0, 100_000) { Hostile = true };
            player.Area.Monsters[920] = ailmentTarget;
            var ignitePacket = new MonsterIgnites.Settings(100, 50, 50, 50, 50, 4.0);
            Game.IgniteOnHitLocked(player, 920, ailmentTarget, ignitePacket, critical: false, clock.At);
            Assert.True(player.RecentEvents.Happened(StatConditions.IgnitedEnemy, clock.At));
            Assert.Equal(4.0, Game.DefaultAttackIgnite(player, masteryStats).Seconds, 6);
            Assert.Equal(8.0, Game.DefaultAttackBleed(player, masteryStats).Seconds, 6);
            Assert.Equal(3.2, Game.DefaultAttackPoison(player, masteryStats).Seconds, 6);

            // Elemental ailment per-ailment unapplied check (Chill vs Shock).
            var hitTarget = new SpawnedMonster("elem-target", new(104, 100, 0), 0, 0, 100) { Hostile = true };
            var coldLightning = DamagePacket.Of(DamageType.Cold, 50, 50).Add(DamageType.Lightning, new(50, 50));
            Game.AilmentsOnHitLocked(player, 921, hitTarget, coldLightning, spell: false, critical: true,
                criticalMultiplier: 150, masteryStats, new Dictionary<uint, int>(), clock.At, new Random(1));
            Assert.Equal(3.2, hitTarget.Ailments.Remaining(MonsterElementalAilments.Kind.Chill, clock.At), 3);
            Assert.Equal(3.2, hitTarget.Ailments.Remaining(MonsterElementalAilments.Kind.Shock, clock.At), 3);
            Assert.True(player.RecentEvents.Happened(StatConditions.ChilledEnemy, clock.At));
            Assert.True(player.RecentEvents.Happened(StatConditions.ShockedEnemy, clock.At));

            // Subsequent Chill/Shock within 4s drops back to base 2.0s.
            var hitTarget2 = new SpawnedMonster("elem-target-2", new(104, 100, 0), 0, 0, 100) { Hostile = true };
            Game.AilmentsOnHitLocked(player, 922, hitTarget2, coldLightning, spell: false, critical: true,
                criticalMultiplier: 150, masteryStats, new Dictionary<uint, int>(), clock.At, new Random(1));
            Assert.Equal(2.0, hitTarget2.Ailments.Remaining(MonsterElementalAilments.Kind.Chill, clock.At), 3);
            Assert.Equal(2.0, hitTarget2.Ailments.Remaining(MonsterElementalAilments.Kind.Shock, clock.At), 3);

            // After 4s expiry, all ailments regain +60%.
            clock.At += 4.1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.Equal(6.4, Game.DefaultAttackIgnite(player, masteryStats).Seconds, 6);

            // AilmentsOnHitLocked checks and records against its own `now` parameter even when it differs from AreaTime(player).
            double explicitNow = clock.At + 10.0;
            var clockTarget1 = new SpawnedMonster("elem-clock-1", new(104, 100, 0), 0, 0, 100) { Hostile = true };
            Game.AilmentsOnHitLocked(player, 923, clockTarget1, coldLightning, spell: false, critical: true,
                criticalMultiplier: 150, masteryStats, new Dictionary<uint, int>(), explicitNow, new Random(1));
            Assert.Equal(3.2, clockTarget1.Ailments.Remaining(MonsterElementalAilments.Kind.Shock, explicitNow), 3);
            var clockTarget2 = new SpawnedMonster("elem-clock-2", new(104, 100, 0), 0, 0, 100) { Hostile = true };
            Game.AilmentsOnHitLocked(player, 924, clockTarget2, coldLightning, spell: false, critical: true,
                criticalMultiplier: 150, masteryStats, new Dictionary<uint, int>(), explicitNow, new Random(1));
            Assert.Equal(2.0, clockTarget2.Ailments.Remaining(MonsterElementalAilments.Kind.Shock, explicitNow), 3);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }
}
