using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public class BladefallTrarthusTests
{
    // #584: the client times Bladefall of Trarthus' volleys by the virtual bladefall_volley_frequency_ms in the skill record;
    // 0 hung it on the first use. The original server's figures at 691 maximum mana: a volley every ~625 ms and
    // mana_spent_per_minute 2073, and each volley's ground blade in the blob below (its base-data entry left out).
    [Fact]
    public void Volley_interval_mana_spent_and_ground_blade_match_the_original_server()
    {
        var skills = new SkillCatalog();
        int effect = skills.EffectRow(BladefallVolleys.EffectId);
        Assert.True(effect >= 0);
        var own = skills.EffectStats(effect, 1).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        var stats = new StatCatalog();
        int Own(string name) => stats.Key(name) is uint key ? own.GetValueOrDefault(key) : 0;
        Assert.Equal(700, Own("bladefall_base_volley_frequency_ms"));
        Assert.Equal(300, Own("base_mana_cost_%_per_minute"));

        Assert.Equal(625, BladefallVolleys.FrequencyMs(Own("bladefall_base_volley_frequency_ms"),
            Own("bladefall_volley_frequency_+%_per_100_maximum_mana"), 691));
        Assert.Equal(700, BladefallVolleys.FrequencyMs(700, 2, 99));
        Assert.Equal(2073, BladefallVolleys.ManaPerMinute(Own("base_mana_cost_%_per_minute"), 691));
        var conn = new Player(new(1, "bladefall", 100, 100, 100, 100, null, []), 1, 1);
        var state = conn.BladefallTrarthus = new(1, 2, 3) { CostPerMinute = 300 };
        Assert.Equal(5, Game.BladefallManaSpent(conn, 1));
        state.ManaCostPctPerMinute = 300;
        conn.Pools = conn.Pools with { Mana = 600 };
        Assert.Equal(30, Game.BladefallManaSpent(conn, 1));
        conn.Pools = conn.Pools with { Mana = 900 };
        Assert.Equal(45, Game.BladefallManaSpent(conn, 1));
        conn.Pools = conn.Pools with { Mana = 600 };
        Assert.Equal(30, Game.BladefallManaSpent(conn, 1));
        state.PaysLife = true;
        Assert.Equal(0, Game.BladefallManaSpent(conn, 1));
        Assert.Equal(0u, Lifetap.PayOngoingLife(4, .75, ref state.LifeCostCarry, out bool exhausted));
        Assert.False(exhausted);
        Assert.Equal(1u, Lifetap.PayOngoingLife(4, .5, ref state.LifeCostCarry, out exhausted));
        Assert.Equal(.25, state.LifeCostCarry);
        Assert.Equal(2u, Lifetap.PayOngoingLife(3, 5, ref state.LifeCostCarry, out exhausted));
        Assert.True(exhausted);
        Assert.NotNull(BladefallVolleys.BuffRow(BladefallVolleys.CostBuff));
        Assert.NotNull(BladefallVolleys.BuffRow(BladefallVolleys.BladesBuff));

        var blade = new GroundBladeObject(386, 321, BitConverter.UInt32BitsToSingle(0x3f5cb72e), 7781).Blob();
        Assert.Equal(Convert.FromHexString(
            "0200" + "82010000" + "41010000" + "2EB75C3F" + "0100" + "0000"
            + "0B" + "651E0000" + "02000000" + "00000000" + "0000803F" + "01" + "01000000" + "00"), blade);

        Assert.Equal([0], GroundBladeObject.Landed());
        Assert.Equal([0x03, 0x98, 0x0f, 0x00, 0x00], GroundBladeObject.Landed(3992));

        Assert.Equal([7776], Game.Art.MiscAnimatedRows("bladefall_ground_blade_audio", 1));
        Assert.Equal([7775], Game.Art.MiscAnimatedRows("bladefall_ground_blade_audio", 2));
        Assert.Equal([7777, 7778, 7779, 7780], Game.Art.MiscAnimatedRows("bladefall_ground_blade_audio", 5));
        Assert.Equal([7782], Game.Art.MiscAnimatedRows("bladefall_ground_blade_audio", 6));
        Assert.Equal([7783], Game.Art.MiscAnimatedRows("bladefall_ground_blade_audio", 7));

        Assert.Equal([3992], Game.Art.MiscAnimatedRows("bladefall_ground_blade", 1));
        Assert.Equal([3993, 3994, 3995, 3996], Game.Art.MiscAnimatedRows("bladefall_ground_blade", 5));
        Assert.Contains("rain_of_blades/trarthan_impact.ao", Game.Art.Animated("bladefall_aoe", 1));
        Assert.Contains("bladefall_saw/bladefall.ao", Game.Art.Animated("bladefall", 5));
    }
}
