using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>The kill hook only reports; the encounter owns the inbox so a death before the first Step is not lost.</summary>
[Trait("contract", "authored-content")]
public sealed class GemlingLegionEncounterTests
{
    [Fact]
    public async Task Reported_deaths_before_the_first_step_stay_on_the_encounter_in_order()
    {
        using var harness = new MonsterAiHarness(layout: new AreaLayout(1, GemlingLegionEncounter.Area,
            100, 100, 10, 10, (_, _) => true, []));
        var player = harness.Player;
        player.Connection.PlayerSent = false; // The host creates the live object; Step does not create the fight yet.
        var encounter = await LiveEncounter(player);

        await GemlingLegionEncounter.OnMonsterKilled(Kill(player, 0x4001, GemlingLegionEncounter.Fireball));
        await GemlingLegionEncounter.OnMonsterKilled(Kill(player, 0x4002, GemlingLegionEncounter.Earthquake));
        await GemlingLegionEncounter.OnMonsterKilled(Kill(player, 0x4003, "Metadata/Monsters/Zombies/Zombie"));

        Assert.True(encounter.TryTakeReportedDeath(out uint first));
        Assert.True(encounter.TryTakeReportedDeath(out uint second));
        Assert.Equal(0x4001u, first);
        Assert.Equal(0x4002u, second);
        Assert.False(encounter.TryTakeReportedDeath(out _));
    }

    [Fact]
    public async Task Stop_clears_reports_that_no_step_consumed()
    {
        using var harness = new MonsterAiHarness(layout: new AreaLayout(1, GemlingLegionEncounter.Area,
            100, 100, 10, 10, (_, _) => true, []));
        var player = harness.Player;
        player.Connection.PlayerSent = false;
        var encounter = await LiveEncounter(player);

        encounter.ReportDeath(0x5001);
        encounter.Stop();

        Assert.False(encounter.TryTakeReportedDeath(out _));
    }

    static async Task<GemlingLegionEncounter> LiveEncounter(Player player)
    {
        var row = new EncounterRegistration(GemlingLegionEncounter.Area, nameof(GemlingLegionEncounter),
            context => new GemlingLegionEncounter(context));
        await Game.StepRows(player.Area, player, [row]);
        Assert.True(Game.TryGetLiveEncounter(player.Area, nameof(GemlingLegionEncounter), out var live));
        return Assert.IsType<GemlingLegionEncounter>(live);
    }

    static MonsterKill Kill(Player player, uint id, string varietyId) =>
        new(player, new MonsterInfo(varietyId, varietyId, 68, MonsterRarity.Normal, 100, 100) { ObjectId = id });
}
