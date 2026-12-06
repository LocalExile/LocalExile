using GameServer.Core.Projectiles;

namespace GameServer.Gateway.Tests;

public sealed class SlamSweepTests
{
    [Fact]
    public void Slams_use_distance_along_their_ground_sweep()
    {
        Assert.Equal(1.4, GroundSlamWave.CloseHitMultiplier(0, 60, 40), 10);
        Assert.Equal(1.2, GroundSlamWave.CloseHitMultiplier(30, 60, 40), 10);
        Assert.Equal(1, GroundSlamWave.CloseHitMultiplier(60, 60, 40), 10);

        var layout = new AreaLayout(1, "test", 100, 100, 10, 10, (x, _) => x < 30, []);
        var end = VolcanicFissureSweep.End(layout, (10, 10), (70, 10), 12);
        Assert.Equal((29, 10), end);
        Assert.Equal(9, VolcanicFissureSweep.ContactDistance((10, 10), end, (19, 16), 8));
        Assert.Equal(double.PositiveInfinity, VolcanicFissureSweep.ContactDistance((10, 10), end, (19, 19), 8));

        var fissure = Game.ResolveProjectileDefinition(Program.Skills.EffectRow("VolcanicFissure"));
        Assert.NotNull(fissure);
        var profile = fissure.Parameters.Resolve(key => key == Stat.BaseNumberOfProjectiles ? 5 : 0, 60, false);
        Assert.Equal(5, profile.Count);
        Assert.True(profile.Lobbed);
        Assert.False(profile.DirectDamage);
        Assert.NotNull(profile.EndArea);
    }

    [Fact]
    public async Task Slam_wave_and_melee_area_scale_with_aoe_and_fist_of_war()
    {
        // Increasing the area radius and the gem's flat extension lengthens the wave.
        Assert.Equal(60, GroundSlamWave.Length(12, 0), 6);
        Assert.Equal(70, GroundSlamWave.Length(22, gemBasePlus: 10), 6);
        Assert.True(GroundSlamWave.Length(46, gemBasePlus: 10) > 140);
        Assert.True(GroundSlamWave.Length(27, gemBasePlus: 10) > 85);

        Assert.Equal(20, SkillArea.BaseRadius("Cleave", _ => 0));
        Assert.Equal(18, SkillArea.BaseRadius("Earthshatter", _ => 0));
        Assert.Equal(12, SkillArea.BaseRadius("Sunder", _ => 0));

        // Pulverise more area multiplies SkillArea.Radius.
        int baseRadius = SkillArea.Radius(18, _ => 0, spell: false);
        int withPulverise = SkillArea.Radius(18, k => k == Stat.SupportPulveriseAreaOfEffectPlusPctFinal ? 54 : 0, spell: false);
        Assert.True(withPulverise > baseRadius);

        // Area check helper covers all Slam / Sweep melee gems.
        Assert.True(Program.Skills.IsArea(Program.Skills.EffectRow("GroundSlam")));
        Assert.True(Program.Skills.IsArea(Program.Skills.EffectRow("Sunder")));
        Assert.True(Program.Skills.IsArea(Program.Skills.EffectRow("Earthquake")));

        var clock = new ViperStrikeMambaTests.AttackClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Use(new(1, "ice-crash-area-test", 350, 350, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerSent = player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = fixture.Session;
        fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        using var stats = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            values[Stat.GlobalCannotCrit] = 1;
            values[Stat.AttackMinimumAddedPhysicalDamage] = values[Stat.AttackMaximumAddedPhysicalDamage] = 1600;
            return values;
        });
        ushort id = Assert.Single(fixture.Equip(("Ice Crash", 1), ("Fist of War Support", 20), ("Increased Area of Effect Support", 20)));
        var supportStats = Game.SupportedSkill(player, id).Stats;
        Assert.Equal(59, supportStats.GetValueOrDefault(Stat.SupportAncestralSlamBigHitAreaPlusPct));
        Assert.Equal(49, supportStats.GetValueOrDefault(SkillArea.BaseIncreased));
        var inner = Target(901, 125);
        var inOuterRing = Target(902, 143);
        var pastOuterRing = Target(903, 147);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            Assert.True(await Game.CastGemSkill(player, id, (100, 100), (100, 100)));
            Assert.True(player.FistOfWarAt.ContainsKey(id));
            Assert.True(inner.Life < inner.MaxLife);
            Assert.True(inOuterRing.Life < inOuterRing.MaxLife);
            Assert.Equal(pastOuterRing.MaxLife, pastOuterRing.Life);
        }
        finally { Game.AreaUpdateContext.Value = previous; }

        SpawnedMonster Target(uint id, int x)
        {
            var target = new SpawnedMonster("Ice Crash witness", new(x, 100, 0), 0, 0, 100_000)
                { ObjectId = id, Hostile = true, NoRewards = true };
            player.Area.Monsters.Add(id, target);
            player.Area.Grid.Set(new(id), (x, 100));
            return target;
        }
    }
}
