using GameServer.Gateway.Tests.Harness;

namespace GameServer.Gateway.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GlobalSingletonTests
{
    public const string Name = "GlobalSingletons";
}

/// <summary>
/// Headless simulated binary PoE client and campaign/endgame regression tests.
/// </summary>
[Collection(GlobalSingletonTests.Name)]
public sealed class SimulatedClientEndToEndTests
{
    [Fact]
    public async Task Simulated_tcp_client_completes_auth_gateway_lockstep_and_coop_party_sync()
    {
        using var stack = new InProcessServerStack("sim-wire");
        await CampaignEndgameDriver.RunWireAuthGatewayAndControlsAsync(stack);
        await CampaignEndgameDriver.RunTwoClientCoopAsync(stack);
    }

    [Fact]
    public async Task Campaign_quest_simulator_endgame_and_gameplay_fixes_hold()
    {
        using var stack = new InProcessServerStack("sim-campaign");
        await CampaignEndgameDriver.RunCampaignEndgameAndLabyrinthAsync(stack);
        CampaignEndgameDriver.RunCampaignItemAndMonsterFixes();
    }
}
