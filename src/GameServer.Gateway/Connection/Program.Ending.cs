using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Ending a connection from another one. The framework holds the connections and the game module the rules, so a rule
/// that lets one connection hold a character ends the one it replaces here: the client is told why, its stream is closed
/// so its own loop finishes, and the caller waits until everything it saves is written.
/// </summary>
public partial class Program
{
    /// <summary>How long a connection that was ended may take to finish its cleanup and save before the one waiting on it
    /// gives up (<see cref="EndAsync"/> then throws <see cref="TimeoutException"/>).</summary>
    public static readonly TimeSpan EndingTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Ends <paramref name="player"/> and completes after its cleanup, its save included (<see cref="Connection.Ended"/>).
    /// <paramref name="message"/> reaches the client first, when it still can. A connection that is already ending is
    /// waited for, not ended twice. Throws <see cref="TimeoutException"/> when its cleanup does not finish within
    /// <see cref="EndingTimeout"/> (a hung handler), so the caller can refuse instead of waiting for ever.
    /// </summary>
    public static async Task EndAsync(Player player, string reason, string? message = null)
    {
        if (!player.Closed && !player.Connection.Ended.Task.IsCompleted)
            player.Connection.SetCloseReasonIfUnset(reason);
        if (!player.Closed && player.Connection.TryBeginEndingNotification())
        {
            try
            {
                if (message is { Length: > 0 } && player.Connection.Outbox is { } outbox)
                {
                    try { await outbox(InstanceChat.ChatLine(message), $"0x0017 chat line \"{message}\""); }
                    catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
                }
            }
            finally
            {
                player.Closed = true;
                if (!player.Connection.Ended.Task.IsCompleted)
                    player.Connection.Disconnect();
            }
        }
        // Closed stops the frame loops (WorldOutput.Close); closing the stream is what ends the pending read.
        // Only close the stream once Closed is true so a concurrent caller cannot abort the winner's 0x0017 send
        // mid-flight while still covering paths that set Closed outside Program.Handle without calling Disconnect().
        else if (player.Closed && !player.Connection.Ended.Task.IsCompleted)
            player.Connection.Disconnect();
        await player.Connection.Ended.Task.WaitAsync(EndingTimeout);
    }
}
