using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Gateway.Tests.Harness;
using GameServer.Modules.Social;

namespace GameServer.Gateway.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GlobalSingletonTests
{
    public const string Name = "GlobalSingletons";
}

/// <summary>
/// Headless simulated binary PoE client test exercising real loopback TCP Auth + Control + Gateway,
/// Salsa20/HNC encryption, lockstep frames, movement, stash, Pantheon, SQLite saves, and 2-client co-op party sync.
/// </summary>
[Collection(GlobalSingletonTests.Name)]
public sealed class SimulatedClientEndToEndTests
{
    [Fact]
    public async Task Simulated_tcp_client_completes_auth_gateway_lockstep_and_coop_party_sync()
    {
        byte[] sentinelMask = Enumerable.Range(0, 64).Select(i => (byte)(0xC5 ^ i)).ToArray();
        byte[] sampleKey = Enumerable.Range(0, 64).Select(i => (byte)(i * 3 + 1)).ToArray();
        using var baselineScope = HncSender.ScopedMaskForTests(sentinelMask);
        byte[] expectedDerived = HncSender.DeriveKey(sampleKey);

        using (var stack = new InProcessServerStack("sim-wire"))
        {
            Assert.NotEqual(expectedDerived, HncSender.DeriveKey(sampleKey));

            // 1. Solo real TCP Auth -> Create -> Play -> Gateway handshake -> lockstep inputs -> clean save/disconnect.
            await using (var client = stack.CreateClient())
            {
                Assert.Equal(LoginServerSession.ResultOk, (await client.LoginAsync("sim_solo_account", "test-pass-123")).Result);
                Assert.Equal(LoginServerSession.ResultOk, (await client.CreateCharacterAsync("SimExileOne", "Standard", "DexDefault")).Result);

                var assign = await client.PlayAsync("SimExileOne");
                Assert.Equal((ushort)stack.GatewayPort, assign.U16_30);
                Assert.Equal(stack.DefaultStartAreaHash, assign.AreaHash);

                var area = await client.ConnectGatewayAsync(assign);
                Assert.Equal(stack.DefaultStartAreaHash, area.AreaHash);
                Assert.True(client.DecryptedWireBytes > 0);

                await client.EnterAreaAndVerifyFramesAsync();

                var live = stack.LivePlayer("SimExileOne");
                Assert.NotNull(live);
                Assert.True(live.Connection.PlayerSent);

                await client.SendLockstepMoveStartAsync(6, 0);
                await client.SendLockstepMoveUpdateAsync(10, 0);
                await client.SendLockstepMoveStopAsync();
                await client.SendBindSkillAsync(2, 0x2909);

                await client.SendRequestStashTabAsync(0);
                await stack.WaitForOutgoingAsync("SimExileOne", p => p.Id == InstanceStash.TabLoadedId);

                live.Character.QuestFlags.Add("a6q1-KilledBoss");
                byte brineWire = PantheonCatalog.Default.Wire("TheBrineKing");
                Assert.NotEqual((byte)0, brineWire);
                await client.SendChoosePantheonAsync(brineWire);

                long beforeTick2 = client.DecryptedWireBytes;
                await client.SendTickAsync(2);
                await client.WaitForPongWithValidHncAsync(beforeTick2);

                await client.ExitToCharacterSelectAsync();
                await live.Connection.Ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await client.DisconnectGatewayAsync();

                Assert.NotNull(CharacterSaves.Load("SimExileOne"));
            }

            // 2. Real 2-client TCP co-op in shared town AreaFrames + PartyInvite/PartyAccept wire sync.
            await using var c1 = stack.CreateClient();
            await using var c2 = stack.CreateClient();

            Assert.Equal(LoginServerSession.ResultOk, (await c1.LoginAsync("sim_coop_1", "coop-pass-1")).Result);
            Assert.Equal(LoginServerSession.ResultOk, (await c2.LoginAsync("sim_coop_2", "coop-pass-2")).Result);
            Assert.Equal(LoginServerSession.ResultOk, (await c1.CreateCharacterAsync("CoopLeader", "Standard", "DexDefault")).Result);
            Assert.Equal(LoginServerSession.ResultOk, (await c2.CreateCharacterAsync("CoopMember", "Standard", "IntDefault")).Result);

            var area1 = await c1.ConnectGatewayAsync(await c1.PlayAsync("CoopLeader"));
            var area2 = await c2.ConnectGatewayAsync(await c2.PlayAsync("CoopMember"));
            Assert.Equal(area1.InstanceId, area2.InstanceId);
            Assert.Equal(area1.AreaHash, area2.AreaHash);

            await c1.EnterAreaAndVerifyFramesAsync();
            await c2.EnterAreaAndVerifyFramesAsync();

            var p1 = stack.LivePlayer("CoopLeader")!;
            var p2 = stack.LivePlayer("CoopMember")!;
            Assert.Same(p1.Instance, p2.Instance);
            Assert.Equal(2, p1.Frames.Players().Length);

            await c1.SendPartyInviteAsync("CoopMember");
            await stack.WaitForOutgoingAsync("CoopMember", p => p.Id == InstanceSocial.PartyInfoId);
            uint partyId = PartyRoster.PartyOf(p1);
            Assert.NotEqual(0u, partyId);

            stack.ClearOutgoing("CoopLeader");
            stack.ClearOutgoing("CoopMember");
            await c2.SendPartyAcceptAsync(partyId);
            await stack.WaitForOutgoingAsync("CoopLeader", p => p.Id == InstanceSocial.PartyInfoId);
            await stack.WaitForOutgoingAsync("CoopMember", p => p.Id == InstanceSocial.PartyInfoId);
            Assert.Equal(partyId, PartyRoster.PartyOf(p2));

            await Task.WhenAll(c1.ExitToCharacterSelectAsync(), c2.ExitToCharacterSelectAsync());
            await Task.WhenAll(p1.Connection.Ended.Task, p2.Connection.Ended.Task).WaitAsync(TimeSpan.FromSeconds(10));
            await c1.DisconnectGatewayAsync();
            await c2.DisconnectGatewayAsync();

            Assert.NotNull(CharacterSaves.Load("CoopLeader"));
            Assert.NotNull(CharacterSaves.Load("CoopMember"));
        }

        // Regression: InProcessServerStack.Dispose restores the previous global HncSender test mask.
        Assert.Equal(expectedDerived, HncSender.DeriveKey(sampleKey));
    }
}
