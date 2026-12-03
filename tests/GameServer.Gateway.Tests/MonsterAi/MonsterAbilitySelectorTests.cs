using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 4 parity: the utility selector must choose the same kit effect as the legacy BossKits heuristic on
/// the same state. The corpus freezes the shapes the legacy selector cares about: rotation, min range, cooldown groups,
/// line of sight, triggers, fallback, and rarity. Real boss kits are checked through the game module.</summary>
public sealed class MonsterAbilitySelectorTests
{
    static MonsterAttack Melee(ushort id, double range = 8) =>
        new(id, 1.5, range, DamagePacket.Empty);

    static MonsterAttack Ranged(ushort id, double range = 45) =>
        new(id, 1.5, range, DamagePacket.Empty) { Ranged = true, Spell = true };

    static SpawnedMonster Monster(MonsterKitSkill[] kit, MonsterRarity rarity = MonsterRarity.Normal)
    {
        var monster = new SpawnedMonster("ability", new PlayerWalk(0, 0, 8), 60, 2, 100)
        {
            Kit = kit,
            Attack = kit[0].Attack,
            Rarity = rarity,
        };
        return monster;
    }

    static SpawnedMonster Clone(SpawnedMonster source)
    {
        var clone = new SpawnedMonster(source.Label, new PlayerWalk(0, 0, 8), source.AggroRange, source.StopRange,
            source.MaxLife)
        {
            Attack = source.Attack,
            Kit = source.Kit,
            Rarity = source.Rarity,
            Variety = source.Variety,
            Level = source.Level,
        };
        clone.LastSpecialAt = source.LastSpecialAt;
        clone.LastPlainAt = source.LastPlainAt;
        clone.HasKitState = source.HasKitState;
        foreach (var (effect, at) in source.KitReadyAt) clone.KitReadyAt[effect] = at;
        if (source.KitReadyAtSlot is { } slots) clone.KitReadyAtSlot = (double[])slots.Clone();
        if (source.KitCooldownGroupReadyAt is { } groups) clone.KitCooldownGroupReadyAt = new(groups);
        foreach (var (effect, damage) in source.KitDamageTaken) clone.KitDamageTaken[effect] = damage;
        if (source.LifePhases is { } phases)
        {
            var gate = new LifePhaseGate([50]);
            for (int i = 0; i < phases.Completed; i++)
            {
                gate.Begin(0, 1);
                gate.Finish();
            }
            clone.LifePhases = gate;
        }
        return clone;
    }

    static void AssertSameChoice(SpawnedMonster template, double now, double distance, bool rangedBlocked = false,
        Func<MonsterAttack, bool>? usable = null, Action<SpawnedMonster>? prepare = null)
    {
        var legacyMonster = Clone(template);
        prepare?.Invoke(legacyMonster);
        var utilityMonster = Clone(template);
        prepare?.Invoke(utilityMonster);
        var legacyContext = new MonsterAbilityContext(null, 0, legacyMonster, now, distance, usable, false, rangedBlocked);
        var utilityContext = new MonsterAbilityContext(null, 0, utilityMonster, now, distance, usable, false, rangedBlocked);

        var legacy = LegacyAbilitySelector.Default.Select(legacyContext);
        var utility = UtilityAbilitySelector.Default.Select(utilityContext);

        Assert.Equal(legacy?.SkillId, utility?.SkillId);
    }

    [Fact]
    public void Rotation_prefers_a_ready_special_then_the_least_recently_used_swing()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000), 0),
            new(200, Melee(0x4001), 0),
            new(300, Ranged(0x4002, 60), 30),
        ];
        var monster = Monster(kit);

        AssertSameChoice(monster, now: 0, distance: 40);
        AssertSameChoice(monster, now: 0, distance: 2);

        // The special is spent; the two swings rotate by the time each was last used.
        monster.LastSpecialAt = 0;
        monster.KitReadyAt[300] = 30;
        monster.KitReadyAtSlot = [0, 0, 30];
        AssertSameChoice(monster, now: 1, distance: 2);

        monster.LastPlainAt = 1;
        monster.KitReadyAt[100] = 1;
        monster.KitReadyAtSlot = [1, 0, 30];
        AssertSameChoice(monster, now: 2, distance: 2);
    }

    [Fact]
    public void Min_range_excludes_a_ranged_skill_up_close()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001), 0) { MinRange = 20 },
        ];
        var monster = Monster(kit);

        AssertSameChoice(monster, now: 0, distance: 10);
        AssertSameChoice(monster, now: 0, distance: 30);
    }

    [Fact]
    public void A_cooldown_group_locks_its_members_until_the_group_is_ready()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001), 6) { CooldownGroup = 7 },
            new(300, Ranged(0x4002), 6) { CooldownGroup = 7 },
        ];
        var monster = Monster(kit);
        monster.LastSpecialAt = 10;
        monster.KitReadyAtSlot = [0, 16, 16];
        monster.KitReadyAt[200] = 16;
        monster.KitReadyAt[300] = 16;
        monster.KitCooldownGroupReadyAt = new() { [7] = 16 };

        AssertSameChoice(monster, now: 13, distance: 30);
        AssertSameChoice(monster, now: 16, distance: 30);
    }

    [Fact]
    public void A_blocked_ranged_shot_gives_way_to_a_melee_swing()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001), 0),
        ];
        var monster = Monster(kit);

        AssertSameChoice(monster, now: 0, distance: 5, rangedBlocked: true);
        AssertSameChoice(monster, now: 0, distance: 5, rangedBlocked: false);
    }

    [Fact]
    public void A_trigger_fires_only_after_its_damage_threshold()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001), 0) { TriggerThreshold = 100 },
        ];
        var monster = Monster(kit);

        monster.KitDamageTaken[200] = 50;
        AssertSameChoice(monster, now: 0, distance: 5);
        monster.KitDamageTaken[200] = 100;
        AssertSameChoice(monster, now: 0, distance: 5);
    }

    [Fact]
    public void A_teleport_opener_matches_legacy()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001, 40), 0) { IsTeleport = true },
        ];
        var monster = Monster(kit);

        AssertSameChoice(monster, now: 1, distance: 20, prepare: BossKits.OpenWithTeleport);

        var clone = Clone(monster);
        BossKits.OpenWithTeleport(clone);
        var chosen = UtilityAbilitySelector.Default.Select(new(null, 0, clone, 1, 20));
        Assert.Equal((ushort)0x4001, chosen?.SkillId);
    }

    [Fact]
    public void A_ranged_default_burst_matches_legacy()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Ranged(0x4000, 40), 0),
            new(200, Melee(0x4001, 8), 0),
        ];
        var monster = Monster(kit);

        AssertSameChoice(monster, now: 0.1, distance: 20,
            prepare: m => BossKits.Consume(m, m.Kit[0].Attack, 0));

        var clone = Clone(monster);
        BossKits.Consume(clone, clone.Kit[0].Attack, 0);
        var chosen = UtilityAbilitySelector.Default.Select(new(null, 0, clone, 0.1, 20));
        Assert.Equal((ushort)0x4000, chosen?.SkillId);
    }

    [Fact]
    public void The_fallback_matches_when_nothing_is_ready_or_in_reach()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001, 60), 30),
        ];
        var monster = Monster(kit);
        monster.LastSpecialAt = 0;
        monster.KitReadyAt[200] = 30;
        monster.KitReadyAtSlot = [0, 30];

        AssertSameChoice(monster, now: 1, distance: 40);
    }

    [Theory]
    [InlineData(MonsterRarity.Normal)]
    [InlineData(MonsterRarity.Magic)]
    [InlineData(MonsterRarity.Rare)]
    [InlineData(MonsterRarity.Unique)]
    public void Rarity_does_not_change_the_selected_effect(MonsterRarity rarity)
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001, 40), 12),
        ];
        var monster = Monster(kit, rarity);
        AssertSameChoice(monster, now: 0, distance: 5);
        AssertSameChoice(monster, now: 0, distance: 25);
    }

    [Fact]
    public void Select_does_not_allocate_per_tick()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001, 40), 12),
        ];
        var monster = Monster(kit);
        var context = new MonsterAbilityContext(null, 0, monster, 0, 5);
        for (int i = 0; i < 16; i++) UtilityAbilitySelector.Default.Select(context);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) UtilityAbilitySelector.Default.Select(context);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(before, after);
    }

    [Fact]
    public void The_choice_reports_the_standard_gate_scores()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
        ];
        var monster = Monster(kit);
        var context = new MonsterAbilityContext(null, 0, monster, 0, 5);

        var choice = UtilityAbilitySelector.Default.Choose(context);

        Assert.NotNull(choice);
        Assert.Equal(0x4000, choice.Attack.SkillId);
        Assert.Equal(MonsterAbilityConsiderations.Gates.Count, choice.Considerations.Count);
        Assert.All(choice.Considerations, c => Assert.Equal(1, c.Score));
    }

    [Fact]
    public void The_planner_uses_the_selector_seam_behind_the_flag()
    {
        using var harness = new MonsterAiHarness();
        var melee = Melee(0x4000, 8);
        var special = Ranged(0x4001, 40);
        var monster = new SpawnedMonster("kit", new PlayerWalk(100, 100, 8), 60, 2, 1000)
        {
            Attack = melee,
            Kit = [new MonsterKitSkill(100, melee, 0), new MonsterKitSkill(200, special, 5)],
            Aggro = true,
            SpawnAnchor = (100, 100),
        };
        harness.Player.Area.Monsters[0x5001] = monster;
        bool previous = Game.MonsterAiNextForced;
        try
        {
            Game.MonsterAiNextForced = true;
            harness.Plan(0);
            Assert.Equal(special.SkillId, monster.Attack?.SkillId);
        }
        finally
        {
            Game.MonsterAiNextForced = previous;
        }
    }

    [Fact]
    public void Real_boss_kits_match_the_legacy_selector()
    {
        InGame(player =>
        {
            var catalog = Game.SkillsFor(player);
            foreach (var (id, level) in new[]
                     {
                         ("Metadata/Monsters/Brute/BossBrute", (byte)60),
                         ("Metadata/Monsters/seawitchillusion/BossMerveil", (byte)60),
                     })
            {
                var variety = Assert.IsType<MonsterCatalog.Variety>(Game.Monsters.Find(id));
                int defaultEffect = Game.MavenNucleus.CombatEffect(catalog, variety);
                var kit = BossKits.Kit(player, variety, level, defaultEffect, unique: true);
                Assert.NotEmpty(kit);
                var template = new SpawnedMonster("boss", new PlayerWalk(0, 0, 8), 60, 2, 100)
                {
                    Kit = kit,
                    Attack = kit[0].Attack,
                    Variety = variety,
                    Level = level,
                };
                foreach (double now in new[] { 1d, 12d })
                    foreach (double distance in new[] { 2d, 12d, 30d, 80d })
                    {
                        AssertSameChoice(template, now: now, distance: distance);
                    }
            }
        });
    }

    [Fact]
    public void Arakaali_phase_restriction_matches_legacy()
    {
        InGame(player =>
        {
            var catalog = Game.SkillsFor(player);
            var variety = Assert.IsType<MonsterCatalog.Variety>(
                Game.Monsters.Find("Metadata/Monsters/VaalSpiderGod/Arakaali"));
            var kit = BossKits.Kit(player, variety, 55, Game.MavenNucleus.CombatEffect(catalog, variety));
            Assert.NotEmpty(kit);
            var template = new SpawnedMonster("Arakaali", new PlayerWalk(0, 0, 8), 60, 2, 1000)
            {
                Kit = kit,
                Attack = kit[0].Attack,
                Variety = variety,
                Level = 55,
            };

            foreach (int completed in new[] { 0, 1 })
            {
                var phases = new LifePhaseGate([50]);
                for (int i = 0; i < completed; i++)
                {
                    phases.Begin(0, 1);
                    phases.Finish();
                }
                template.LifePhases = phases;
                foreach (double distance in new[] { 2d, 20d, 60d })
                    foreach (double now in new[] { 1d, 12d })
                    {
                        AssertSameChoice(template, now: now, distance: distance);
                    }
            }
        });
    }

    /// <summary>Runs the body with the game module mounted on a connection of its own, as BossKitsTests does.</summary>
    static void InGame(Action<Player> body)
    {
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
            body(new Player(new(1, "ability", 100, 100, 10, 10, null, []), 1, 1));
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
        }
    }
}
