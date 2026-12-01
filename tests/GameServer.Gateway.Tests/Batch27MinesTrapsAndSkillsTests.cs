using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch27MinesTrapsAndSkillsTests
{
    [Fact]
    public void Batch27_mine_chain_range_arming_trap_formations_and_wickedness_no_spread_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var skills = Game.SkillsFor(player);
        double now = Game.AreaTime(player);
        int effect = skills.EffectRow("IceNova");
        var empty = new Dictionary<uint, int>();

        // S-238-Range: DetonateMinesLocked ignores unarmed mines and stops chaining across out-of-range gaps.
        var near = new PlacedSkills.Placed(1001, 0, effect, (105, 100), true, now - 0.1, now + 10,
            DamagePacket.Of(DamageType.Cold, 50, 50), empty, 0, 0, false, 0);
        var linked = new PlacedSkills.Placed(1002, 0, effect, (130, 100), true, now - 0.1, now + 10,
            DamagePacket.Of(DamageType.Cold, 50, 50), empty, 0, 0, false, 0);
        var far = new PlacedSkills.Placed(1003, 0, effect, (220, 100), true, now - 0.1, now + 10,
            DamagePacket.Of(DamageType.Cold, 50, 50), empty, 0, 0, false, 0);
        var unarmed = new PlacedSkills.Placed(1004, 0, effect, (110, 100), true, now + 1.0, now + 10,
            DamagePacket.Of(DamageType.Cold, 50, 50), empty, 0, 0, false, 0) { Landed = false, LandAt = now + 1.0 };
        player.Placed.All[near.Id] = near;
        player.Placed.All[linked.Id] = linked;
        player.Placed.All[far.Id] = far;
        player.Placed.All[unarmed.Id] = unarmed;
        Game.DetonateMinesLocked(player, now);
        Assert.False(double.IsPositiveInfinity(near.DetonateAt));
        Assert.False(double.IsPositiveInfinity(linked.DetonateAt));
        Assert.True(double.IsPositiveInfinity(far.DetonateAt));
        Assert.True(double.IsPositiveInfinity(unarmed.DetonateAt));
        player.Placed.All.Clear();

        // S-279: Multiple Traps places traps in a perpendicular line and Locus Mine places mines in an arc.
        var rng = new Random(1);
        var line0 = Game.PlacedThrowPoint((100, 100), (140, 100), 0, 3, 0, multiFlags: 2, locusArc: false, rng);
        var line1 = Game.PlacedThrowPoint((100, 100), (140, 100), 1, 3, 0, multiFlags: 2, locusArc: false, rng);
        var line2 = Game.PlacedThrowPoint((100, 100), (140, 100), 2, 3, 0, multiFlags: 2, locusArc: false, rng);
        Assert.Equal((140, 92), line0);
        Assert.Equal((140, 100), line1);
        Assert.Equal((140, 108), line2);

        var arc0 = Game.PlacedThrowPoint((100, 100), (140, 100), 0, 3, 0, multiFlags: 0, locusArc: true, rng);
        var arc1 = Game.PlacedThrowPoint((100, 100), (140, 100), 1, 3, 0, multiFlags: 0, locusArc: true, rng);
        var arc2 = Game.PlacedThrowPoint((100, 100), (140, 100), 2, 3, 0, multiFlags: 0, locusArc: true, rng);
        Assert.Equal((140, 100), arc1);
        Assert.True(arc0.X < arc1.X && arc2.X < arc1.X);
        Assert.Equal(-1, Math.Sign(arc0.Y - arc1.Y));
        Assert.Equal(1, Math.Sign(arc2.Y - arc1.Y));

        // S-111: Essence Drain of Wickedness (EssenceDrainAltY) is not spread by Contagion.
        var normalEd = new MonsterEssenceDrain.Cast(100, 4.0, 0, 0x4201, player);
        var wickedEd = new MonsterEssenceDrain.Cast(100, 4.0, 0, 0x4202, player);
        Assert.True(Game.EssenceDrainCanSpread(normalEd));
        Game.EssenceDrainCast(player, 0x4202, skills.EffectRow("EssenceDrainAltY"));
        Assert.False(Game.EssenceDrainCanSpread(wickedEd));
    }
}
