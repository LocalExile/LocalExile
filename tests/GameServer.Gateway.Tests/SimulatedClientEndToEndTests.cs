using GameServer.Gateway.Tests.Harness;

namespace GameServer.Gateway.Tests;

/// <summary>
/// End-to-end headless simulated PoE binary client suite (single [Fact] to stay strictly within the PR test budget):
/// exercises real TCP Auth + Gateway + Salsa20 + HNC + AreaFrames lockstep wire protocol, Acts 1–10 Campaign ->
/// Labyrinth -> Epilogue/Kirac -> Atlas, Core Gameplay (gems, crafting, Orb of Chance, MonsterMods, ordinary totem
/// targeting), and 2-client TCP co-op party sync.
/// </summary>
public sealed class SimulatedClientEndToEndTests
{
    [Fact]
    public async Task Simulated_client_exercises_auth_gateway_campaign_endgame_gameplay_and_coop()
    {
        using var stack = new InProcessServerStack("sim-e2e");
        await CampaignEndgameDriver.RunWireAuthGatewayAndControlsAsync(stack);
        await CampaignEndgameDriver.RunCampaignEndgameAndLabyrinthAsync(stack);
        await CampaignEndgameDriver.RunCoreGameplayAndBugFixesAsync();
        await CampaignEndgameDriver.RunTwoClientCoopAsync(stack);
    }
}
