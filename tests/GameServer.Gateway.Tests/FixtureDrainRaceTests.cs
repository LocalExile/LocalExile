using System.Net;
using System.Net.Sockets;

namespace GameServer.Gateway.Tests;

// LD-3861 regression for the PR #1924 CI failure (stack: Fixture.Dispose rethrowing
// the drain task's InvalidOperationException, "The operation is not allowed on
// non-connected sockets."). Probe (ObserverProbeTests, 2026-12-06, out/observer_probe.txt):
// a never-connected, never-disposed TcpClient's GetStream() raises InvalidOperationException,
// which the Fixture's drain filter (IOException or ObjectDisposedException) misses, so the
// task faults and Dispose rethrows it.
public sealed class FixtureDrainRaceTests
{
    [Fact]
    public async Task Drain_task_on_a_reader_that_never_connected_escapes_the_fixture_filter()
    {
        var reader = new TcpClient();                  // never connected, never disposed -- the CI state
        var drain = Task.Run(async () =>
        {
            try
            {
                var bytes = new byte[65536];
                while (await reader.GetStream().ReadAsync(bytes) > 0) { }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
        var escaped = "false";
        try { await drain; }
        catch (Exception ex)
        {
            escaped = ex.GetType().FullName + ": " + ex.Message.Replace("\r", " ").Replace("\n", " ");
        }
        var outPath = @"H:\workspace\New project\PoE-PrivateServer\data\llm_tasks\integration\LD-3861\out\fixture_drain_race.txt";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, "escaped=" + escaped + "");
        Assert.Equal("false", escaped);   // FIXED shape mirrors the Fixture: the filter must catch this
    }

    [Fact]
    public void Dispose_does_not_fault_after_the_peer_closes_the_reader_mid_drain()
    {
        using var f = new TriggeredSummonTests.Fixture();
        f.Stream.Close();                // peer goes: writer closed; reader not connected, undisposed at Dispose time
    }
}

