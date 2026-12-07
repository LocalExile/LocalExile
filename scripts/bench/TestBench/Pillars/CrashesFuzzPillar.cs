using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace LocalExile.TestBench.Pillars;

/// <summary>
/// Pillar 8 (Crashes &amp; Bugs): runs a deterministic malformed-packet and closed-window exploit fuzzer over real
/// encrypted TCP while a healthy second client stays connected and responsive in the same instance. Asserts zero
/// unhandled exceptions, zero server crashes, and clean isolation of misbehaving connections.
/// </summary>
internal static class CrashesFuzzPillar
{
    public static async Task RunAsync(Dictionary<string, object> metrics, int seed)
    {
        using var stack = new InProcessServerStack("crashes-fuzz");
        await using var healthy = stack.CreateClient();

        // 1. Bring up a healthy bystander client in Lioneye's Watch.
        BenchAssert.Equal(LoginServerSession.ResultOk, (await healthy.LoginAsync($"bench_ok_{seed}", "ok-pass-1").ConfigureAwait(false)).Result, "Healthy login failed");
        BenchAssert.Equal(LoginServerSession.ResultOk, (await healthy.CreateCharacterAsync("BenchHealthy", "Standard", "DexDefault").ConfigureAwait(false)).Result, "Healthy create failed");
        var okInfo = await healthy.PlayAsync("BenchHealthy").ConfigureAwait(false);
        await healthy.ConnectGatewayAsync(okInfo).ConfigureAwait(false);
        await healthy.EnterAreaAndVerifyFramesAsync().ConfigureAwait(false);
        var healthyPlayer = await stack.WaitForLivePlayerAsync("BenchHealthy").ConfigureAwait(false);

        // 2. Closed-window & out-of-bounds gameplay exploit probes (must never throw or corrupt state).
        int closedWindowProbes = 0;
        await using (var attacker = stack.CreateClient())
        {
            BenchAssert.Equal(LoginServerSession.ResultOk, (await attacker.LoginAsync($"bench_atk_{seed}", "atk-pass-1").ConfigureAwait(false)).Result, "Attacker login failed");
            BenchAssert.Equal(LoginServerSession.ResultOk, (await attacker.CreateCharacterAsync("BenchAttacker", "Standard", "StrDefault").ConfigureAwait(false)).Result, "Attacker create failed");
            var atkInfo = await attacker.PlayAsync("BenchAttacker").ConfigureAwait(false);
            await attacker.ConnectGatewayAsync(atkInfo).ConfigureAwait(false);
            await attacker.EnterAreaAndVerifyFramesAsync().ConfigureAwait(false);

            // Attempt item pickups/placements/sockets/stash/NPC actions against nonexistent items/tabs/closed windows.
            await attacker.SendPickUpItemAsync(PlayerInventories.InventoryId(PlayerInventories.MainInventory), 0xDEAD_BEEF).ConfigureAwait(false);
            await attacker.SendPlaceItemAsync(PlayerInventories.InventoryId(PlayerInventories.MainInventory), 255, 255).ConfigureAwait(false);
            await attacker.SendSocketGemAsync(PlayerInventories.InventoryId(PlayerInventories.Weapon1), 0xBAD0_0001, 99).ConfigureAwait(false);
            await attacker.SendUnsocketGemAsync(PlayerInventories.InventoryId(PlayerInventories.Weapon1), 0xBAD0_0001, 99).ConfigureAwait(false);
            await attacker.SendUseFlaskAsync(99).ConfigureAwait(false);
            await attacker.SendRequestStashTabAsync(9999).ConfigureAwait(false);
            await attacker.SendLockstepUseOnObjectAsync(0x7FFF_FFFF, 0x0266).ConfigureAwait(false);
            await attacker.SendNpcDialogueCloseAsync().ConfigureAwait(false);
            closedWindowProbes = 8;
            await Task.Delay(120).ConfigureAwait(false);

            // Attacker must still be alive or cleanly closed — never crashed Gateway.
            await attacker.DropGatewayAbruptlyAsync().ConfigureAwait(false);
        }

        // 3. Deterministic malformed / truncated / unknown-opcode TCP fuzzing across multiple short-lived sessions.
        var rng = new Random(seed);
        int fuzzSessions = 8;
        for (int i = 0; i < fuzzSessions; i++)
        {
            await using var bad = stack.CreateClient();
            string acc = $"bench_fz_{seed}_{i}";
            string chr = $"BenchFuzz{(char)('A' + i)}";
            BenchAssert.Equal(LoginServerSession.ResultOk, (await bad.LoginAsync(acc, "fz-pass").ConfigureAwait(false)).Result, $"Fuzz login {i} failed");
            BenchAssert.Equal(LoginServerSession.ResultOk, (await bad.CreateCharacterAsync(chr, "Standard", "DexDefault").ConfigureAwait(false)).Result, $"Fuzz create {i} failed");
            var info = await bad.PlayAsync(chr).ConfigureAwait(false);
            await bad.ConnectGatewayAsync(info).ConfigureAwait(false);
            await bad.EnterAreaAndVerifyFramesAsync().ConfigureAwait(false);

            byte[] garbage = i switch
            {
                0 => [0xFF, 0xFE],                                    // unknown 2-byte opcode
                1 => [0x00, 0x28, 0x01, 0x02],                        // truncated PickUpItem (4 of 13 bytes)
                2 => [0x00, 0x2A, 0xFF, 0xFF, 0xFF],                  // truncated PlaceItem
                3 => [0x00, 0x93, 0xFF, 0xFF, 0x00, 0x41],            // oversized WStr length in PartyInvite
                _ => RandomBytes(rng, rng.Next(2, 64)),               // random encrypted payload
            };
            try
            {
                await bad.SendEncryptedAsync(garbage).ConfigureAwait(false);
                await Task.Delay(35).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                // Server cleanly closing the bad socket is expected behavior.
            }
            await bad.DropGatewayAbruptlyAsync().ConfigureAwait(false);
        }

        // 4. Verify healthy client is completely undisturbed after all exploit probes + fuzz sessions!
        await Task.Delay(100).ConfigureAwait(false);
        BenchAssert.True(!healthyPlayer.Closed, "Healthy client was disconnected by fuzzing another connection");
        long wireBefore = healthy.DecryptedWireBytes;
        await healthy.SendTickAsync(42).ConfigureAwait(false);
        await healthy.WaitForPongWithValidHncAsync(wireBefore).ConfigureAwait(false);
        await healthy.ExitToCharacterSelectAsync().ConfigureAwait(false);

        BenchAssert.Equal(0, stack.ModuleErrors.Count, $"Module errors during fuzzing: {string.Join("; ", stack.ModuleErrors)}");
        metrics["closed_window_probes"] = closedWindowProbes;
        metrics["fuzz_sessions"] = fuzzSessions;
        metrics["healthy_bystander_ok"] = true;
    }

    static byte[] RandomBytes(Random rng, int len)
    {
        byte[] b = new byte[len];
        rng.NextBytes(b);
        return b;
    }
}
