using GameServer.Core.Protocol.Instance;

public static class ChestAnimations
{
    // The opened creation is durable. The opening clip belongs only to the clients present for this click.
    public static async Task PlayOpen(Player player, uint id, uint clip)
    {
        if (!player.HasClient || player.Closed || player.LeavingArea) return;
        var bytes = InstanceProtocol.AnimationUpdate(id, 0, clip);
        string log = $"0x01b2 chest 0x{id:x} plays open clip {clip}";
        var previousView = Program.ViewOf.Value;
        var area = player.Area;
        if (area.Owned && player.Connection.WorldOutput.Started)
        {
            if ((previousView ?? area.Delta.ViewerOf(id, player)) is { } only)
                area.Delta.Add(id, bytes, log, only: only);
            else
            {
                area.Delta.Add(id, bytes, log, only: player);
                foreach (var peer in player.Instance.PlayersExcept(player.Id))
                    if (peer.HasClient && peer.Connection.WorldOutput.Started && ReferenceEquals(peer.Area, area))
                        area.Delta.Add(id, bytes, log, only: peer);
            }
            return;
        }
        Program.ViewOf.Value = player;
        try { await Game.SendWorldRecord(player, id, bytes, log); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            // A departing viewer may lose its last animation.
        }
        finally { Program.ViewOf.Value = previousView; }
    }
}
