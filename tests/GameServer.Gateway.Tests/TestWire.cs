using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

/// <summary>
/// The seam tests read what the server wrote through. <c>Program.Outgoing</c> is an <c>Action&lt;Player, byte[]&gt;</c> (it
/// was the connection's ciphers before #1040), so a tap that wants one test connection's writes asks whether the
/// writing player is the one whose session holds its ciphers. (LD-2768 run 5: the call-shape port had left
/// <c>TestWire.Is(c, ciphers)</c> in about 40 taps, which compiles and is never true.)
/// </summary>
static class TestWire
{
    /// <summary>Whether <paramref name="writer"/> (the first argument of <c>Program.Outgoing</c>) is the player whose session uses <paramref name="ciphers"/>.</summary>
    public static bool Is(Player writer, ConnectionCiphers ciphers) => ReferenceEquals(writer.Connection.Session.Ciphers, ciphers);
}
