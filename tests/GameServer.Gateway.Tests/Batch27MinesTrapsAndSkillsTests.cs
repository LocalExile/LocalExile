using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch27MinesTrapsAndSkillsTests
{
    [Fact]
    public async Task Batch27_mine_chain_range_arming_trap_formations_and_wickedness_no_spread_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var skills = Game.SkillsFor(player);
        double now = Game.AreaTime(player);
        int effect = skills.EffectRow("IceNova");
        var empty = new Dictionary<uint, int>();

        // Each detonation can pick up a newly armed mine, but cannot reach through an earlier detonation.
        PlacedSkills.Placed Mine(uint id, int x, double delay = 0)
        {
            var mine = new PlacedSkills.Placed(id, 0, effect, (x, 100), true, now + delay, now + 10,
                DamagePacket.Of(DamageType.Cold, 50, 50), empty, 0, 0, false, 0)
                { Landed = delay == 0, LandAt = now + delay };
            player.Placed.All[id] = mine;
            return mine;
        }
        player.Walk.Teleport(100, 100, now);
        var near = Mine(1001, 105);
        var linked = Mine(1002, 130);
        var far = Mine(1003, 220);
        var landing = Mine(1004, 158, .1);
        var otherSide = Mine(1005, 72);
        var smoke = Game.SupportedSkill(player, Assert.Single(f.Equip(("Smoke Mine", 1))));
        var smoke1 = near with { Id = 1006, At = (100, 100), Effect = smoke.Effect, Own = smoke.Stats };
        var smoke2 = near with { Id = 1007, At = (220, 100), Effect = smoke.Effect, Own = smoke.Stats };
        player.Placed.All[smoke1.Id] = smoke1;
        player.Placed.All[smoke2.Id] = smoke2;
        Game.DetonateMinesLocked(player, now);
        Assert.Equal(now, near.DetonateAt);
        await Game.PlayerMinionsTick(player, now);
        Assert.DoesNotContain(near.Id, player.Placed.All.Keys);
        Assert.DoesNotContain(smoke1.Id, player.Placed.All.Keys);
        Assert.Equal(double.PositiveInfinity, smoke2.DetonateAt);
        Assert.True(linked.DetonateAt > now && double.IsFinite(linked.DetonateAt));
        Assert.Equal(double.PositiveInfinity, landing.DetonateAt);
        Assert.Equal(double.PositiveInfinity, far.DetonateAt);

        // A second use can start a distant sequence while the first one's next mine is counting down.
        player.Walk.Teleport(220, 100, now + .21);
        Game.DetonateMinesLocked(player, now + .21);
        await Game.PlayerMinionsTick(player, now + .21);
        Assert.DoesNotContain(far.Id, player.Placed.All.Keys);
        Assert.DoesNotContain(smoke2.Id, player.Placed.All.Keys);
        Assert.Equal(0, far.Chain);
        await Game.PlayerMinionsTick(player, linked.DetonateAt);
        Assert.Equal(1, linked.Chain);
        Assert.True(landing.DetonateAt > linked.DetonateAt && double.IsFinite(landing.DetonateAt));
        await Game.PlayerMinionsTick(player, landing.DetonateAt);
        Assert.Equal(2, landing.Chain);
        Assert.Same(otherSide, Assert.Single(player.Placed.All.Values));
        player.Placed.All.Clear();

        // Multiple Traps runs from the thrower to the cursor, with more spread on a longer throw.
        var rng = new Random(1);
        (int X, int Y) Line((int X, int Y) aim, int index) =>
            Game.PlacedThrowPoint((100, 100), aim, index, 3, 0, multiFlags: 2, locusArc: false, rng);
        var target = (X: 142, Y: 121);
        var line0 = Line(target, 0);
        var line1 = Line(target, 1);
        var line2 = Line(target, 2);
        Assert.Equal(target, line2);
        Assert.True(100 < line0.X && line0.X < line1.X && line1.X < line2.X);
        Assert.Equal(line0.X - 100, 2 * (line0.Y - 100));
        Assert.Equal((line1.X - line0.X, line1.Y - line0.Y), (line2.X - line1.X, line2.Y - line1.Y));
        Assert.True(Line((112, 106), 1).X - Line((112, 106), 0).X < line1.X - line0.X);
        Assert.Equal((100, 100), Line((100, 100), 0));

        var arc0 = Game.PlacedThrowPoint((100, 100), (140, 100), 0, 3, 0, multiFlags: 0, locusArc: true, rng);
        var arc1 = Game.PlacedThrowPoint((100, 100), (140, 100), 1, 3, 0, multiFlags: 0, locusArc: true, rng);
        var arc2 = Game.PlacedThrowPoint((100, 100), (140, 100), 2, 3, 0, multiFlags: 0, locusArc: true, rng);
        Assert.Equal((140, 100), arc1);
        Assert.True(arc0.X < arc1.X && arc2.X < arc1.X);
        Assert.Equal(-1, Math.Sign(arc0.Y - arc1.Y));
        Assert.Equal(1, Math.Sign(arc2.Y - arc1.Y));

        // S-111: Essence Drain of Wickedness (EssenceDrainAltY) is not spread by Contagion.
        var edSkills = f.Equip(("Essence Drain", 1), ("Essence Drain of Wickedness", 1));
        MonsterEssenceDrain.Cast Cast(ushort skill) => Game.EssenceDrainCast(player, skill, Game.SupportedSkill(player, skill).Effect)!;
        var normalEd = Cast(edSkills[0]);
        var wickedEd = Cast(edSkills[1]);
        var drains = new MonsterEssenceDrain();
        drains.Apply(now, wickedEd with { DamagePerSecond = 200 });
        Assert.Null(drains.ForHitSpread(now));
        drains.Apply(now, normalEd with { DamagePerSecond = 100 });
        Assert.Equal(wickedEd.SkillId, drains.Active!.SkillId);
        Assert.Equal(normalEd.SkillId, drains.ForHitSpread(now)!.SkillId);
        drains.Clear();
        Assert.Equal(normalEd.SkillId, drains.TakeSpread(now)!.SkillId);
    }

    [Fact]
    public async Task Batch27_claw_crit_cold_snap_growth_channel_aim_retire_and_proliferated_ignite_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var skills = Game.SkillsFor(player);
        double now = Game.AreaTime(player);

        // S-314-followup: Spectral Wolf/Tiger inherit player claw crit chance and multiplier via their implicit stats.
        uint clawCritChance = Stat.Of("claw_critical_strike_chance_+%");
        uint clawCritMult = Stat.Of("claw_critical_strike_multiplier_+");
        uint applyChance = Stat.Of("modifiers_to_claw_critical_strike_chance_apply_minion_critical_strike_chance");
        uint applyMult = Stat.Of("modifiers_to_claw_critical_strike_multiplier_apply_minion_critical_strike_multiplier");
        var playerStats = new Dictionary<uint, int>(Game.CharacterPlayerStats(player))
        {
            [clawCritChance] = 80,
            [clawCritMult] = 45,
        };
        var def = Game.GolemData.Find("SummonFlameGolem")!;
        var wolf = new GolemState.Golem(0xB101, null!, def, 1)
        {
            Own = new Dictionary<uint, int> { [applyChance] = 1, [applyMult] = 1 },
        };
        var plainGolem = new GolemState.Golem(0xB102, null!, def, 1);
        var wolfMods = Game.GolemModifiers(player, wolf, playerStats, now);
        var plainMods = Game.GolemModifiers(player, plainGolem, playerStats, now);
        Assert.Equal(80, wolfMods.Effects[Stat.CriticalStrikeChancePlusPct] - plainMods.Effects[Stat.CriticalStrikeChancePlusPct]);
        Assert.Equal(45, wolfMods.Effects[Stat.BaseCriticalStrikeMultiplierPlus] - plainMods.Effects[Stat.BaseCriticalStrikeMultiplierPlus]);

        // S-229-GroundTiming: Cold Snap ground grows linearly from secondary radius (start) to tertiary radius (end).
        ushort coldSnapSkill = f.Equip(("Cold Snap", 20)).First();
        var coldSnapGem = Game.SupportedSkill(player, coldSnapSkill);
        int coldSnapEffect = coldSnapGem.Effect;
        var session = Game.ProjectilesFor(player);
        double placedAt = Game.ProjectileWorldTime(player);
        session.PlaceColdSnapGround((coldSnapSkill, coldSnapEffect, "ColdSnap", 20, 0, 0), (100, 100), coldSnapGem, 1.0);
        Assert.True(Game.ProjectileSession.OnOwnedChillingDamageGround(player, (112, 100), placedAt + 0.05));
        Assert.False(Game.ProjectileSession.OnOwnedChillingDamageGround(player, (124, 100), placedAt + 0.05));
        Assert.True(Game.ProjectileSession.OnOwnedChillingDamageGround(player, (124, 100), placedAt + 4.5));

        // S-151-moving-retire: A moving channel retiring on silence stops player.Walk and clears ChannelSkill.
        int cycloneEffect = skills.EffectRow("Cyclone");
        player.Walk.Teleport(100, 100, now);
        player.Walk.Order(200, 100, now);
        player.ActionCount = 7;
        player.ChannelSkill = 0x4302;
        player.ChannelMovement = (0x4302, -30);
        player.LastChannelUpdateAt = now - 5.0;
        await Game.RunChannel(player, 0x4302, (0x4302, cycloneEffect, "Cyclone", 1, 0, 0), 7, (200, 100));
        Assert.Equal(0, player.ChannelSkill);
        Assert.Equal(player.Walk.Position(now), player.Walk.Position(now + 10));

        var clock = new ChargedDashTests.HeldClock { At = Game.AreaTime(player) + 1 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            player.Connection.LockstepClient = false;
            player.Walk.Teleport(200, 200, clock.At);
            ushort tendrils = Assert.Single(f.Equip(("Lightning Tendrils", 20)));
            var east = Target(9041, 210);
            var west = Target(9042, 190);
            Assert.True(await Game.CastGemSkill(player, tendrils, (200, 200), (220, 200)));
            Assert.InRange(east.Life, 1u, east.MaxLife - 1);
            Assert.Equal(west.MaxLife, west.Life);
            uint eastAfterFirstPulse = east.Life;
            await Game.RetargetAction(player, west.ObjectId);
            clock.Advance(Game.SupportedChannelSeconds(player, tendrils)!.Value + .01);
            Assert.InRange(west.Life, 1u, west.MaxLife - 1);
            Assert.Equal(eastAfterFirstPulse, east.Life);

            SpawnedMonster Target(uint id, int x)
            {
                var monster = new SpawnedMonster("Tendrils target", new(x, 200, 0), 0, 0, 100_000)
                    { ObjectId = id, Hostile = true, NoRewards = true };
                player.Area.Monsters[id] = monster;
                player.Area.Grid.Set(new(id), (x, 200));
                return monster;
            }
        }
        finally
        {
            Game.ChannelReleased(player, clock.At);
            clock.Advance(1);
            Game.AreaUpdateContext.Value = previous;
            player.Area.Monsters.Remove(9041);
            player.Area.Monsters.Remove(9042);
        }

        // S-294: Proliferated ignite preserves DamageTakenPct and source attribution from the spreading monster.
        var src = new SpawnedMonster("src", new(100, 100, 1), 1000, 8, 1000) { Hostile = true, Life = 1000 };
        var dst = new SpawnedMonster("dst", new(110, 100, 1), 1000, 8, 1000) { Hostile = true, Life = 1000 };
        player.Area.Monsters[9101] = src;
        player.Area.Monsters[9102] = dst;
        var peer = new Player(player.Layout, 2, 2)
        {
            Instance = player.Instance, PlayerLife = 1000, Connection = { PlayerSent = true },
            Character = { Name = player.Character.Name + "Peer" },
        };
        player.Instance.AddPlayer(peer);
        double igniteAt = Game.ProjectileWorldTime(player) - 1;
        var spreading = new MonsterIgnites.Settings(100, 100, 100, 100, 100, 4, Spread: 20);
        Assert.True(src.Ignites.TryApply(spreading, false, igniteAt, 0, false, new Random(1), 10, out _, peer));
        src.Ignites.Add(igniteAt, 50, 8, aggravated: false, spread: 0, damageTakenPct: 25);
        src.LastHitBy = dst.LastHitBy = player;
        Game.MonsterAilmentChangesLocked(player, igniteAt);
        Assert.Equal(10, dst.Ignites.DamageTaken(igniteAt));
        src.Dead = true;
        src.Life = 0;
        src.Ignites.Clear();
        Game.MonsterAilmentChangesLocked(player, igniteAt + .25);
        Assert.Equal(10, dst.Ignites.DamageTaken(igniteAt + .25));
        dst.Life = 5;
        await Game.BurnIgnited(player);
        Assert.True(dst.Dead);
        Assert.Same(peer, dst.LastHitBy);
        Assert.False(peer.KillShares.IsEmpty);
        player.Area.Monsters.Remove(9101);
        player.Area.Monsters.Remove(9102);
    }
}
