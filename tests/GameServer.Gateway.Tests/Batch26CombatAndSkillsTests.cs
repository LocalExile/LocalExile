using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch26CombatAndSkillsTests
{
    [Fact]
    public void Batch26_mark_on_hit_cooldown_and_overloaded_intensity_scale_and_activate_cleanly()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var skills = Game.SkillsFor(player);

        // S-275: Mark on Hit trigger cooldown uses support cooldown divided by cooldown recovery rate.
        int markEffect = skills.EffectRow("AssassinsMark");
        var markGem = new Game.SupportedGem(markEffect, 20, 0, [], new Dictionary<uint, int>());
        double baseCd = Game.MarkOnHitCooldownSeconds(player, markGem, new Dictionary<uint, int>());
        double fastCd = Game.MarkOnHitCooldownSeconds(player, markGem, new Dictionary<uint, int>
        {
            [Stat.VirtualCooldownSpeedPlusPct] = 100,
        });
        Assert.Equal(4.0, baseCd, 4);
        Assert.Equal(2.0, fastCd, 4);

        // S-278: Overloaded Intensity activates for 10s after losing 6 Intensity stacks and projects spell crit bonuses.
        int spellEffect = skills.EffectRow("Fireball");
        var ovStats = new Dictionary<uint, int>
        {
            [Stat.VirtualSkillGainsIntensity] = 1,
            [Stat.VirtualMaximumIntensity] = 3,
            [Stat.VirtualIntensityLossMsWhileMovingInterval] = 500,
            [Stat.Of("gain_overloaded_intensity_for_x_ms_after_losing_6_intensity")] = 10000,
            [Stat.Of("additional_critical_strike_chance_per_overloaded_intensity")] = 100,
            [Stat.Of("critical_strike_multiplier_+_per_overloaded_intensity")] = 40,
        };
        var ovGem = new Game.SupportedGem(spellEffect, 20, 0, [], ovStats);
        double t = Game.AreaTime(player);
        for (int i = 0; i < 3; i++) Game.GainIntensity(player, ovGem);
        player.Walk.Teleport(105, 100, t + 0.1);
        Assert.False(Game.OverloadedIntensityActive(player, t + 0.1));

        for (int i = 0; i < 3; i++) Game.GainIntensity(player, ovGem);
        player.Walk.Teleport(110, 100, t + 0.2);
        Assert.True(Game.OverloadedIntensityActive(player, t + 0.2));

        var projected = Game.ApplyCurrentIntensity(player, 0x4100, ovGem);
        Assert.Equal(100, projected.Stats[Stat.SpellAdditionalCriticalStrikeChancePermyriad]);
        Assert.Equal(40, projected.Stats[Stat.BaseCriticalStrikeMultiplierPlus]);
    }
}
