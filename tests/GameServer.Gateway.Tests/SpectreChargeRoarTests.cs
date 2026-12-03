using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class SpectreChargeRoarTests
{
    [Theory]
    [InlineData("MonkeyChiefBloodParasite", 1607, ChargeType.Power)]
    [InlineData("MonkeyChiefBloodEnrage", 1598, ChargeType.Frenzy)]
    public async Task Chieftain_uses_roar_at_enemies_and_grants_timed_charges_to_nearby_minions(string variety, int effect, ChargeType type)
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        ushort skill = Game.GemSkillEffects(f.Player).Single().Id;
        var definition = Game.SummonData.Find("RaiseSpectre")!;
        const string path = "Metadata/Monsters/BloodChieftain/";
        uint spectre = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
            restoredVariety: path + variety);
        uint other = await Game.SummonFighter(f.Player, skill, definition, (185, 100),
            restoredVariety: path + variety);
        var caster = f.Player.Summons.Fighters[spectre];
        var distant = f.Player.Summons.Fighters[other];
        f.Player.Walk.Teleport(100, 100, 0);
        f.Player.Area.Monsters[920] = new("enemy", new(103, 100, 0), 100, 3, 1000) { Hostile = true };

        Game.GolemStepLocked(f.Player, caster, 1);
        var cast = Assert.IsType<GolemState.Action>(caster.Pending);
        Assert.Equal(effect, cast.Ability.Effect);
        Assert.Equal(6, cast.Ability.Cooldown);
        var melee = caster.Abilities.Single(a => a.Id == "MeleeAtAnimationSpeed");
        Game.GolemAbilityContactLocked(f.Player, caster, cast, 2);
        Assert.Equal(1, caster.CombatCharges!.Held(type));
        Assert.Null(distant.CombatCharges);
        Assert.Contains(f.Player.Minions.OutputQueue, output => output.WorldId == caster.Id && output.Packet.Length > 0);
        var attack = Game.GolemAbilities(f.Player, caster.Monster.Variety!, caster.Monster.Level, caster, caster.Player, 2)
            .Single(a => a.Id == melee.Id);
        if (type == ChargeType.Frenzy)
        {
            Assert.Equal(melee.Attack.Damage.MaxTotal * 1.04, attack.Attack.Damage.MaxTotal, 6);
            Assert.Equal(melee.Attack.Seconds / 1.04, attack.Attack.Seconds, 6);
        }
        else
        {
            var stats = Game.GolemModifiers(f.Player, caster, caster.Player, 2);
            Assert.Equal(caster.Monster.Mods.Effects[Stat.CriticalStrikeChancePlusPct] + 50, stats.Effects[Stat.CriticalStrikeChancePlusPct]);
            Assert.Equal(500, Game.GolemCriticalChance(melee, caster.Monster.Mods));
            Assert.Equal(750, Game.GolemCriticalChance(attack, stats));
        }

        Game.GolemAbilityContactLocked(f.Player, caster, cast, 8);
        Assert.Equal(2, caster.CombatCharges.Held(type));
        Assert.Equal(18, caster.CombatCharges.ExpiresAt(type));
        Game.GolemStepLocked(f.Player, caster, 18);
        Assert.Null(caster.CombatCharges);
    }

    [Fact]
    public async Task Spectre_unending_hunger_skill_filter_and_popular_kits_work()
    {
        await Unending_hunger_threshold_grants_spectre_soul_eater_on_kill_and_expires();
        await Spectre_filter_blocks_unplayable_and_range_clamping_stubs_with_zero_hot_path_alloc();
        await Druidic_alchemist_flask_launches_chaos_projectile_and_harpy_screech_hits_nearby();
    }

    static async Task Unending_hunger_threshold_grants_spectre_soul_eater_on_kill_and_expires()
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        var player = f.Player;
        var tree = Program.Passives;
        int intSlot = -1;
        ushort socket = 0;
        for (int slot = 0; slot < 25; slot++)
        {
            if (tree.JewelNodeForSlot(slot) is not ushort cand) continue;
            int intInRadius = 0;
            foreach (ushort node in tree.NodesInRadius(cand, 1200))
                if (node != cand && tree.Find(node) is { IsAscendancy: false, IsStart: false, IsJewelSocket: false, IsMastery: false, IsProxy: false, IsExpansion: false } p)
                    foreach (var st in p.Stats)
                        if (st.Key == Stat.BaseIntelligence) intInRadius += st.Value;
            if (intInRadius >= 40) { intSlot = slot; socket = cand; break; }
        }
        Assert.True(intSlot >= 0);

        var jewel = ItemCatalog.Create(Program.Items.Find("Cobalt Jewel")!);
        var jewelMod = Program.Items.Mods.ById("ChanceForSpectersToGainSoulEaterOnKillUnique__1")!;
        jewel = jewel with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = [new(ModSection.Explicit, jewelMod.Hash, [100])],
        };
        Game.ItemsOf(player).Add(PlayerInventories.PassiveJewels, (byte)intSlot, 0, jewel);
        player.Character.Passives.Add(socket);
        player.MarkStatsDirty(StatInput.Passives);
        var pStats = Game.CharacterPlayerStats(player);
        Assert.Equal(100, pStats.GetValueOrDefault(Stat.SpectresGainSoulEaterFor20SecondsOnKillPctChance));

        ushort skill = Game.GemSkillEffects(player).Single().Id;
        uint sid = await Game.SummonFighter(player, skill, Game.SummonData.Find("RaiseSpectre")!, (100, 100),
            restoredVariety: "Metadata/Monsters/BloodChieftain/MonkeyChiefBloodParasite");
        var spectre = player.Summons.Fighters[sid];
        player.Walk.Teleport(100, 100, 0);

        var enemyVariety = Assert.IsType<MonsterCatalog.Variety>(Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite"));
        SpawnedMonster HostileAt(int x, int y) => new("Target", new(x, y, 0), 100, 3, 1) { Hostile = true, Variety = enemyVariety };
        var victim1 = HostileAt(102, 100);
        var victim2 = HostileAt(102, 100);
        player.Area.Monsters[930] = victim1;
        player.Area.Monsters[931] = victim2;
        var melee = spectre.Abilities.Single(a => a.Id == "MeleeAtAnimationSpeed");

        // Kill 1 triggers 20s Soul Eater aura (without feeding a soul from the triggering kill itself).
        Game.GolemAbilityContactLocked(player, spectre, new(melee, 930, victim1, (102, 100), 1.0, 1), 1.0);
        Assert.True(victim1.Dead);
        Assert.True(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterAuraRow));

        // Kill 2 within SoulEaterRadius feeds 1 Soul Eater stack (+5% attack/cast speed).
        Game.GolemAbilityContactLocked(player, spectre, new(melee, 931, victim2, (102, 100), 2.0, 2), 2.0);
        Assert.True(victim2.Dead);
        Assert.True(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterBuffRow));
        var buffed = Game.GolemModifiers(player, spectre, pStats, 2.0);
        var baseline = Game.GolemModifiers(player, spectre, pStats, 22.5);
        Assert.Equal(baseline.Effects[Stat.AttackSpeedPlusPct] + 5, buffed.Effects[Stat.AttackSpeedPlusPct]);
        Game.GolemStepLocked(player, spectre, 22.5);
        Assert.False(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterAuraRow));
        Assert.False(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterBuffRow));
    }

    static async Task Spectre_filter_blocks_unplayable_and_range_clamping_stubs_with_zero_hot_path_alloc()
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        ushort skill = Game.GemSkillEffects(f.Player).Single().Id;
        var definition = Game.SummonData.Find("RaiseSpectre")!;

        uint scoutId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
            restoredVariety: "Metadata/Monsters/LeagueHeist/Robot/RobotClockworkGolemColdSpectre");
        var scout = f.Player.Summons.Fighters[scoutId];
        var stubNothing = scout.Abilities.Single(a => a.Id == "DoLiterallyNothing");
        var stubStance = scout.Abilities.Single(a => a.Id == "ChangeToStance1Heist");
        var bolt = scout.Abilities.Single(a => a.Id == "MPSHeistRobotClockworkGolemBasicProjectile");
        Assert.False(Game.SpectreActionAllowed(scout, stubNothing, false, false, 40));
        Assert.False(Game.SpectreActionAllowed(scout, stubStance, false, false, 40));
        Assert.True(Game.SpectreActionAllowed(scout, bolt, false, false, 40));

        uint archmageId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
            restoredVariety: "Metadata/Monsters/Axis/AxisCasterSolarisChampion");
        var archmage = f.Player.Summons.Fighters[archmageId];
        var triggeredInferno = archmage.Abilities.Single(a => a.Id == "MonsterWordOfInferno");
        var fireball = archmage.Abilities.Single(a => a.Id == "MonsterFireball3Parallel");
        Assert.False(Game.SpectreActionAllowed(archmage, triggeredInferno, false, false, 40));
        Assert.True(Game.SpectreActionAllowed(archmage, fireball, false, false, 40));

        uint blasphemerId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
            restoredVariety: "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/GeofriMid_");
        var blasphemer = f.Player.Summons.Fighters[blasphemerId];
        var smite = blasphemer.Abilities.Single(a => a.Id == "AzmeriGeofriSmite");
        Assert.True(Game.SpectreActionAllowed(blasphemer, smite, false, false, 10));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            _ = Game.SpectreActionAllowed(scout, stubNothing, false, false, 40);
            _ = Game.SpectreActionAllowed(scout, bolt, false, false, 40);
            _ = Game.SpectreActionAllowed(archmage, triggeredInferno, false, false, 40);
            _ = Game.SpectreActionAllowed(blasphemer, smite, false, false, 10);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
    }

    static async Task Druidic_alchemist_flask_launches_chaos_projectile_and_harpy_screech_hits_nearby()
    {
        using var f = new MinionUtilityTests.Fixture();
        var clock = new TestClock { At = 1 };
        var outer = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        try
        {
            var session = Game.ProjectilesFor(f.Player);
            f.Player.ProjectileRuntimeState = session;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            f.Equip(("Raise Spectre", 20));
            ushort skill = Game.GemSkillEffects(f.Player).Single().Id;
            var definition = Game.SummonData.Find("RaiseSpectre")!;
            f.Player.Walk.Teleport(100, 100, 0);

            uint druidId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
                restoredVariety: "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/FlaskloverHigh");
            var druid = f.Player.Summons.Fighters[druidId];
            var flaskCast = druid.Abilities.Single(a => a.Id == "MPSAncestralDruidFlask");
            var flaskExplode = druid.Abilities.Single(a => a.Id == "GSAncestralDruidFlaskExplode");
            Assert.True(Game.SpectreActionAllowed(druid, flaskCast, false, false, 30));
            Assert.False(Game.SpectreActionAllowed(druid, flaskExplode, false, false, 30));

            var target1 = new SpawnedMonster("Target", new(125, 100, 0), 100, 3, 5000) { Hostile = true };
            f.Player.Area.Monsters[940] = target1;
            Assert.True(Game.ReleaseSpectreRoleLocked(f.Player, druid,
                new GolemState.Action(flaskCast, 940, target1, (125, 100), clock.At, 1), clock.At));
            clock.At += 0.05;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.Contains(session.Runtime.Projectiles, p => p.Use.Emitter.Id == druid.Id);

            uint harpyId = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
                restoredVariety: "Metadata/Monsters/LeagueHellscape/DemonFaction/HellscapeDemonElite1Spectre");
            var harpy = f.Player.Summons.Fighters[harpyId];
            var screechCast = harpy.Abilities.Single(a => a.Id == "EASHellscapeDemonElite1Screech");
            var screechImpact = harpy.Abilities.Single(a => a.Id == "GSHellscapeDemonElite1Screech");
            Assert.True(Game.SpectreActionAllowed(harpy, screechCast, false, false, 15));
            Assert.False(Game.SpectreActionAllowed(harpy, screechImpact, false, false, 15));

            var target2 = new SpawnedMonster("Target", new(112, 100, 0), 100, 3, 5000) { Hostile = true };
            f.Player.Area.Monsters[941] = target2;
            Assert.True(Game.ReleaseSpectreRoleLocked(f.Player, harpy,
                new GolemState.Action(screechCast, 941, target2, (112, 100), clock.At, 1), clock.At));
            Assert.True(target2.Life < 5000);
        }
        finally
        {
            Game.AreaUpdateContext.Value = outer;
        }
    }

    [Fact]
    public async Task Spectre_corpse_targeting_smite_aura_and_turtle_boon_work()
    {
        await Raise_spectre_targets_highlighted_corpse_in_lockstep_and_refuses_invalid_highlighted_corpse();
        await Perfect_blasphemer_prioritizes_smite_and_grants_scaled_smite_aura_to_player();
    }

    static async Task Raise_spectre_targets_highlighted_corpse_in_lockstep_and_refuses_invalid_highlighted_corpse()
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        var player = f.Player;
        player.Walk.Teleport(100, 100, 0);
        ushort skill = Game.GemSkillEffects(player).Single().Id;
        var definition = Game.SummonData.Find("RaiseSpectre")!;

        var geofri = Game.Monsters.Find("Metadata/Monsters/LeagueAzmeri/SpecialCorpses/GeofriHigh")!;
        var turtle = Game.Monsters.Find("Metadata/Monsters/LeagueAzmeri/SpecialCorpses/TurtleHigh")!;
        SpawnedMonster Corpse(uint id, MonsterCatalog.Variety variety, MonsterRarity rarity = MonsterRarity.Normal)
        {
            var m = new SpawnedMonster(variety.Name, new(102, 100, 0), 100, 3, 0)
            {
                Variety = variety with { LifeData = variety.LifeData with { CorpseUsable = true } },
                ObjectId = id,
                Hostile = true,
                Dead = true,
                CreatedAsCorpse = true,
                Rarity = rarity,
            };
            player.Area.Monsters[id] = m;
            return m;
        }

        var first = Corpse(0x8000001u, geofri);
        var highlighted = Corpse(0x8000002u, turtle);
        var uniqueCorpse = Corpse(0x8000003u, geofri, MonsterRarity.Unique);

        // Lockstep 0x018f on a highlighted corpse must keep its object target instead of dropping it to ground aim.
        byte[] packet = new GameServer.Core.Protocol.Login.LoginWriter()
            .U16(InstanceProtocol.LockstepUseOnObjectId)
            .U32(highlighted.ObjectId).U16(skill).U16(0x0409).U8(0).ToArray();
        Game.OnLockstepRequest(player, InstanceProtocol.LockstepUseOnObjectId, packet);
        Assert.Equal(highlighted.ObjectId, player.LockstepSkill.Target);
        Assert.True(player.LockstepSkill.KeepObjectTarget);

        // Raising with explicit target selects the highlighted corpse even when another corpse shares the exact cell.
        uint summoned = await Game.SummonFighter(player, skill, definition, (102, 100), target: highlighted.ObjectId);
        Assert.NotEqual(0u, summoned);
        Assert.Equal(turtle.Row, player.Summons.Fighters[summoned].Monster.Variety?.Row);
        Assert.True(highlighted.CorpseConsumed);
        Assert.False(first.CorpseConsumed);

        // Explicitly targeting an un-raisable (Unique) corpse refuses instead of silently raising a neighboring corpse.
        uint refused = await Game.SummonFighter(player, skill, definition, (102, 100), target: uniqueCorpse.ObjectId);
        Assert.Equal(0u, refused);
        Assert.False(first.CorpseConsumed);
    }

    static async Task Perfect_blasphemer_prioritizes_smite_and_grants_scaled_smite_aura_to_player()
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        var player = f.Player;
        player.Walk.Teleport(100, 100, 0);
        ushort skill = Game.GemSkillEffects(player).Single().Id;
        var definition = Game.SummonData.Find("RaiseSpectre")!;

        uint sid = await Game.SummonFighter(player, skill, definition, (100, 100),
            restoredVariety: "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/GeofriHigh");
        var blasphemer = player.Summons.Fighters[sid];
        player.Area.Monsters[950] = new("enemy", new(103, 100, 0), 100, 3, 50000) { Hostile = true };

        // Step past its 3 wandering hexproof curse summons (4159, 4162, 4165); then it must prioritize AzmeriGeofriSmite (9639).
        GolemState.Action? smiteCast = null;
        double t = 1;
        for (int i = 0; i < 6; i++)
        {
            Game.GolemStepLocked(player, blasphemer, t);
            var next = Assert.IsType<GolemState.Action>(blasphemer.Pending);
            blasphemer.Pending = null;
            if (next.Ability.Effect == 9639)
            {
                smiteCast = next;
                break;
            }
            Game.GolemAbilityContactLocked(player, blasphemer, next, t + 0.2);
            blasphemer.Monster.BusyUntil = 0;
            t += 3;
        }
        Assert.NotNull(smiteCast);

        Game.GolemAbilityContactLocked(player, blasphemer, smiteCast!, t + 0.5);
        Game.PlaceWalkers([player], t + 0.5, player.Area.Grid);
        player.Area.Zones.Update(true);

        var stats = Game.CharacterPlayerStats(player);
        Assert.True(stats.GetValueOrDefault(Stat.GlobalMaximumAddedLightningDamage) > 100,
            $"Expected scaled Blasphemer Smite lightning damage, got {stats.GetValueOrDefault(Stat.GlobalMaximumAddedLightningDamage)}");
        Assert.True(player.Area.Buffs.HasRow(player.Id, 1171));

        // Guardian Turtle grants Rongokurai's Boon (2376) even when the player is at full life.
        uint tid = await Game.SummonFighter(player, skill, definition, (100, 100),
            restoredVariety: "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/TurtleHigh");
        var turtle = player.Summons.Fighters[tid];
        // First casts Determination (2001), next casts Rongokurai's Boon (6861).
        Game.GolemStepLocked(player, turtle, t + 1);
        var detCast = Assert.IsType<GolemState.Action>(turtle.Pending);
        Assert.Equal(2001, detCast.Ability.Effect);
        Game.GolemAbilityContactLocked(player, turtle, detCast, t + 1.5);
        turtle.Pending = null;
        turtle.Monster.BusyUntil = 0;

        Game.GolemStepLocked(player, turtle, t + 5);
        var boonCast = Assert.IsType<GolemState.Action>(turtle.Pending);
        Assert.Equal(6861, boonCast.Ability.Effect);
        Game.GolemAbilityContactLocked(player, turtle, boonCast, t + 5.5);
        Assert.True(player.Area.Buffs.HasRow(player.Id, 2376));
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
