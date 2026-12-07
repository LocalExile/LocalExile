using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace LocalExile.TestBench.Pillars;

/// <summary>
/// Pillar 1 (Predictive &amp; Lockstep): runs identical movement and skill-action sequences over real encrypted TCP
/// in BOTH Lockstep (0x018e/0x0192/0x0195 + 0x02b7 frames) and Predictive (0x0025 + 0x01ab echoes) modes,
/// verifying HNC zero-byte integrity, mode detection, frame pacing, and zero unexpected teleports/stalls.
/// </summary>
internal static class LockstepPredictivePillar
{
    public static async Task RunAsync(Dictionary<string, object> metrics, int seed)
    {
        using var stack = new InProcessServerStack("lockstep-predictive");
        ushort combatHash = AreaTransitionCatalog.HashOf("1_1_2") ?? stack.DefaultStartAreaHash;
        stack.DefaultStartAreaHash = combatHash;

        // 1. Lockstep mode over real encrypted TCP.
        int lockstepFrames;
        double lockstepMovedCells;
        int lockstepTeleports;
        await using (var client = stack.CreateClient())
        {
            var login = await client.LoginAsync($"bench_ls_{seed}", "bench-pass-1").ConfigureAwait(false);
            BenchAssert.Equal(LoginServerSession.ResultOk, login.Result, "Lockstep Auth login failed");
            var created = await client.CreateCharacterAsync("BenchLockstep", "Standard", "DexDefault").ConfigureAwait(false);
            BenchAssert.Equal(LoginServerSession.ResultOk, created.Result, "Lockstep char create failed");

            var info = await client.PlayAsync("BenchLockstep").ConfigureAwait(false);
            await client.ConnectGatewayAsync(info).ConfigureAwait(false);
            await client.EnterAreaAndVerifyFramesAsync(expectLockstepFrames: true).ConfigureAwait(false);

            var live = await stack.WaitForLivePlayerAsync("BenchLockstep").ConfigureAwait(false);
            var startPos = live.Walk.Position(Game.AreaTime(live));
            var (dx1, dy1) = FindWalkableDelta(live.Layout, startPos, 14, 28);
            var (dx2, dy2) = FindWalkableDelta(live.Layout, (startPos.X + dx1, startPos.Y + dy1), 10, 22);
            int tpBefore = stack.OutgoingFor("BenchLockstep").Count(p => p.Id == InstanceProtocol.TeleportId);

            // Send Lockstep move start (relative dx/dy!) -> update -> stop -> verify LockstepConfirmed + HNC pong + 0x2b7 frames.
            await client.SendLockstepMoveStartAsync(dx1, dy1).ConfigureAwait(false);
            await Task.Delay(250).ConfigureAwait(false);
            await client.SendLockstepMoveUpdateAsync(dx2, dy2).ConfigureAwait(false);
            await Task.Delay(250).ConfigureAwait(false);
            await client.SendLockstepMoveStopAsync().ConfigureAwait(false);
            await Task.Delay(80).ConfigureAwait(false);

            long offsetBeforePong = client.DecryptedWireBytes;
            await client.SendTickAsync(2).ConfigureAwait(false);
            await client.WaitForPongWithValidHncAsync(offsetBeforePong).ConfigureAwait(false);

            BenchAssert.True(live.Connection.LockstepClient && live.Connection.LockstepConfirmed,
                "Lockstep client must confirm Lockstep mode on 0x018e");
            var endPos = live.Walk.Position(Game.AreaTime(live));
            lockstepMovedCells = double.Hypot(endPos.X - startPos.X, endPos.Y - startPos.Y);
            var outgoing = stack.OutgoingFor("BenchLockstep");
            lockstepFrames = outgoing.Count(p => p.Id == InstanceProtocol.FrameEndId);
            lockstepTeleports = outgoing.Count(p => p.Id == InstanceProtocol.TeleportId) - tpBefore;

            BenchAssert.True(lockstepFrames >= 4, $"Expected >= 4 lockstep 0x2b7 frames, got {lockstepFrames}");
            BenchAssert.True(lockstepMovedCells > 2.0, $"Lockstep player barely moved ({lockstepMovedCells:0.00} cells)");
            BenchAssert.Equal(0, lockstepTeleports, "Lockstep normal walk must not trigger unexpected 0x1b7 teleport");

            await client.ExitToCharacterSelectAsync().ConfigureAwait(false);
        }

        // 2. Predictive mode over real encrypted TCP.
        int predictiveEchoes;
        double predictiveMovedCells;
        int predictiveTeleports;
        await using (var client = stack.CreateClient())
        {
            var login = await client.LoginAsync($"bench_pr_{seed}", "bench-pass-1").ConfigureAwait(false);
            BenchAssert.Equal(LoginServerSession.ResultOk, login.Result, "Predictive Auth login failed");
            var created = await client.CreateCharacterAsync("BenchPredict", "Standard", "DexDefault").ConfigureAwait(false);
            BenchAssert.Equal(LoginServerSession.ResultOk, created.Result, "Predictive char create failed");

            var info = await client.PlayAsync("BenchPredict").ConfigureAwait(false);
            await client.ConnectGatewayAsync(info).ConfigureAwait(false);
            await client.EnterAreaAndVerifyFramesAsync(expectLockstepFrames: false).ConfigureAwait(false);

            var live = await stack.WaitForLivePlayerAsync("BenchPredict").ConfigureAwait(false);
            var startPos = live.Walk.Position(Game.AreaTime(live));
            var (pdx1, pdy1) = FindWalkableDelta(live.Layout, startPos, 14, 28);
            var (pdx2, pdy2) = FindWalkableDelta(live.Layout, (startPos.X + pdx1, startPos.Y + pdy1), 10, 22);
            int tpBefore = stack.OutgoingFor("BenchPredict").Count(p => p.Id == InstanceProtocol.TeleportId);

            // Send Predictive 0x0025 walk orders (absolute x/y) -> verify server switches to Predictive and echoes 0x1ab.
            await client.SendPredictiveSkillAtLocationAsync(startPos.X + pdx1, startPos.Y + pdy1, skillId: 0x2909, sequence: 1).ConfigureAwait(false);
            await stack.WaitForOutgoingAsync("BenchPredict", p => p.Id == InstanceProtocol.ActionStartedId).ConfigureAwait(false);
            await Task.Delay(250).ConfigureAwait(false);
            await client.SendPredictiveSkillAtLocationAsync(startPos.X + pdx1 + pdx2, startPos.Y + pdy1 + pdy2, skillId: 0x2909, sequence: 2).ConfigureAwait(false);
            await Task.Delay(250).ConfigureAwait(false);

            long offsetBeforePong = client.DecryptedWireBytes;
            await client.SendTickAsync(2).ConfigureAwait(false);
            await client.WaitForPongWithValidHncAsync(offsetBeforePong).ConfigureAwait(false);

            BenchAssert.True(!live.Connection.LockstepClient, "Predictive 0x0025 must switch connection to Predictive mode");
            var endPos = live.Walk.Position(Game.AreaTime(live));
            predictiveMovedCells = double.Hypot(endPos.X - startPos.X, endPos.Y - startPos.Y);
            var outgoing = stack.OutgoingFor("BenchPredict");
            predictiveEchoes = outgoing.Count(p => p.Id == InstanceProtocol.ActionStartedId);
            predictiveTeleports = outgoing.Count(p => p.Id == InstanceProtocol.TeleportId) - tpBefore;

            BenchAssert.True(predictiveEchoes >= 2, $"Expected >= 2 predictive 0x1ab action echoes, got {predictiveEchoes}");
            BenchAssert.True(predictiveMovedCells > 2.0, $"Predictive player barely moved ({predictiveMovedCells:0.00} cells)");
            BenchAssert.Equal(0, predictiveTeleports, "Predictive normal walk must not trigger unexpected 0x1b7 teleport");

            await client.ExitToCharacterSelectAsync().ConfigureAwait(false);
        }

        BenchAssert.Equal(0, stack.ModuleErrors.Count, $"Module errors: {string.Join("; ", stack.ModuleErrors)}");
        metrics["lockstep_frames"] = lockstepFrames;
        metrics["lockstep_moved_cells"] = Math.Round(lockstepMovedCells, 2);
        metrics["predictive_echoes"] = predictiveEchoes;
        metrics["predictive_moved_cells"] = Math.Round(predictiveMovedCells, 2);
        metrics["unexpected_teleports"] = lockstepTeleports + predictiveTeleports;
    }

    static (int Dx, int Dy) FindWalkableDelta(AreaLayout layout, (int X, int Y) origin, int minDist, int maxDist)
    {
        for (int r = minDist; r <= maxDist; r += 3)
            for (int deg = 0; deg < 360; deg += 30)
            {
                int dx = (int)Math.Round(r * Math.Cos(deg * Math.PI / 180.0));
                int dy = (int)Math.Round(r * Math.Sin(deg * Math.PI / 180.0));
                if (layout.WalkableFor(origin.X + dx, origin.Y + dy, 0)
                    && GameServer.Core.World.ClientPathfinder.FindPath(origin, (origin.X + dx, origin.Y + dy),
                        (x, y) => layout.WalkableFor(x, y, 0), layout.GridW, layout.GridH).Count >= 3)
                    return (dx, dy);
            }
        return (12, 0);
    }
}
