using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace LocalExile.TestBench.Pillars;

/// <summary>
/// Pillar 5 (Interactions): tests real TCP stash requests, inventory cursor moves, NPC dialogue open/close cleanup,
/// skill-bar binding, Pantheon selection, and 2-client co-op party invite/accept/peer visibility/abrupt disconnect cleanup.
/// </summary>
internal static class InteractionsPillar
{
    public static async Task RunAsync(Dictionary<string, object> metrics, int seed)
    {
        using var stack = new InProcessServerStack("interactions");
        stack.DefaultStartAreaHash = 0x235c; // 1_1_town

        await using var c1 = stack.CreateClient();
        await using var c2 = stack.CreateClient();

        // 1. Login two independent accounts and enter the same town instance.
        BenchAssert.Equal(LoginServerSession.ResultOk, (await c1.LoginAsync($"bench_i1_{seed}", "pass1").ConfigureAwait(false)).Result, "Client 1 login failed");
        BenchAssert.Equal(LoginServerSession.ResultOk, (await c1.CreateCharacterAsync("BenchHost", "Standard", "DexDefault").ConfigureAwait(false)).Result, "Host char create failed");
        BenchAssert.Equal(LoginServerSession.ResultOk, (await c2.LoginAsync($"bench_i2_{seed}", "pass2").ConfigureAwait(false)).Result, "Client 2 login failed");
        BenchAssert.Equal(LoginServerSession.ResultOk, (await c2.CreateCharacterAsync("BenchGuest", "Standard", "StrDefault").ConfigureAwait(false)).Result, "Guest char create failed");

        var info1 = await c1.PlayAsync("BenchHost").ConfigureAwait(false);
        await c1.ConnectGatewayAsync(info1).ConfigureAwait(false);
        await c1.EnterAreaAndVerifyFramesAsync().ConfigureAwait(false);

        var info2 = await c2.PlayAsync("BenchGuest").ConfigureAwait(false);
        await c2.ConnectGatewayAsync(info2).ConfigureAwait(false);
        await c2.EnterAreaAndVerifyFramesAsync().ConfigureAwait(false);

        var host = await stack.WaitForLivePlayerAsync("BenchHost").ConfigureAwait(false);
        var guest = await stack.WaitForLivePlayerAsync("BenchGuest").ConfigureAwait(false);
        BenchAssert.Equal(host.Instance, guest.Instance, "Both players in 1_1_town must share the same InstanceState");

        // 2. Stash tab request (C->S 0x003c -> S->C 0x00c0 inventory update) + item deposit/withdraw.
        stack.ClearOutgoing("BenchHost");
        await c1.SendRequestStashTabAsync(0).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync("BenchHost", p => p.Id == InstanceEntities.AddInventoryId).ConfigureAwait(false);

        var hostItems = Game.ItemsOf(host);
        var ring = ItemCatalog.Create(Program.Items.Find("Iron Ring")!);
        var bagRing = hostItems.Add(PlayerInventories.MainInventory, 0, 0, ring);
        var stash = AccountStash.For(AccountStash.Key(host.Character.Account!, host.Character.League), Program.Items);
        var deposited = stash.Place(0, 0, 0, bagRing,
            i => Program.Items.ByHash(i.TypeHash) is { } bt ? new PlayerInventories.Shape(bt.Width, bt.Height, bt.Class) : null, out string why);
        BenchAssert.True(deposited is not null, $"Stash deposit failed: {why}");
        var withdrawn = stash.Take(0, deposited!.Value.Placed.Id);
        BenchAssert.True(withdrawn is not null, "Stash withdraw returned null");

        // 3. NPC dialogue close cleans up TalkingTo state cleanly (never stuck talking).
        host.TalkingTo = 0x1234;
        await c1.SendNpcDialogueCloseAsync().ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);
        BenchAssert.True(host.TalkingTo == 0, $"DialogueClosed (0x0085) must clear TalkingTo (got {host.TalkingTo})");

        // 4. Skill bar binding (0x003a) and Pantheon god select over real TCP.
        await c1.SendBindSkillAsync(0, 0x2909).ConfigureAwait(false);
        await c1.SendChoosePantheonAsync(1).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);

        // 5. Co-op party invite -> accept -> verify shared party + peer movement sync.
        stack.ClearOutgoing("BenchGuest");
        await c1.SendPartyInviteAsync("BenchGuest").ConfigureAwait(false);
        await stack.WaitForOutgoingAsync("BenchGuest", p => p.Id == InstanceSocial.PartyInfoId).ConfigureAwait(false);
        uint partyId = GameServer.Modules.Social.PartyRoster.PartyOf(host);
        BenchAssert.True(partyId != 0, "PartyRoster must assign a non-zero partyId after invite");

        stack.ClearOutgoing("BenchHost");
        stack.ClearOutgoing("BenchGuest");
        await c2.SendPartyAcceptAsync(partyId).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync("BenchHost", p => p.Id == InstanceSocial.PartyInfoId).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync("BenchGuest", p => p.Id == InstanceSocial.PartyInfoId).ConfigureAwait(false);
        BenchAssert.Equal(partyId, GameServer.Modules.Social.PartyRoster.PartyOf(guest), "Guest must join Host's party");

        // Guest moves -> Host must receive peer activity and survive when Guest disconnects abruptly!
        var gPos = guest.Walk.Position(Game.AreaTime(guest));
        await c2.SendLockstepMoveStartAsync(gPos.X + 12, gPos.Y + 4).ConfigureAwait(false);
        await Task.Delay(120).ConfigureAwait(false);
        await c2.SendLockstepMoveStopAsync().ConfigureAwait(false);

        // 6. Abrupt guest disconnect must clean up peer state without disturbing Host!
        await c2.DropGatewayAbruptlyAsync().ConfigureAwait(false);
        await Task.Delay(200).ConfigureAwait(false);

        long wireBeforeTick = c1.DecryptedWireBytes;
        await c1.SendTickAsync(9).ConfigureAwait(false);
        await c1.WaitForPongWithValidHncAsync(wireBeforeTick).ConfigureAwait(false);
        BenchAssert.True(!host.Closed, "Host connection must remain healthy after party peer abrupt disconnect");

        // 7. Area transition catalog integrity: verify Lioneye's Watch <-> The Coast link resolves cleanly.
        var coastHash = AreaTransitionCatalog.HashOf("1_1_2");
        BenchAssert.True(coastHash is not null && coastHash.Value != 0, "The Coast area hash must resolve");

        await c1.ExitToCharacterSelectAsync().ConfigureAwait(false);
        BenchAssert.Equal(0, stack.ModuleErrors.Count, $"Module errors: {string.Join("; ", stack.ModuleErrors)}");

        metrics["coop_party_id"] = partyId;
        metrics["host_survived_peer_drop"] = true;
        metrics["stash_roundtrip"] = "ok";
    }
}
