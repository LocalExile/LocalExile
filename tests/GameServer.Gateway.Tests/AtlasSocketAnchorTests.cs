using GameServer.Core;
using GameServer.Modding;
using GameServer.Modules.Atlas;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class AtlasSocketAnchorTests
{
    [Fact]
    public void Atlas_socket_anchors_remain_visible_without_completing_maps_or_bonus_objectives()
    {
        AtlasProgress.LoadAtlasProgressData();
        int[] sockets = [136, 137, 138, 139];
        var none = new HashSet<string>();
        bool Bit(byte[] message, int row, bool bonus = false) =>
            (message[7 + (bonus ? 22 : 0) + row / 8] & (1 << (row & 7))) != 0;
        foreach (var message in new[] { AtlasProgress.FullMessage(none, none), AtlasProgress.EmptyMessage(),
                     AtlasProgress.EmptyMessage(4, clearWitnessed: true) })
        {
            Assert.All(sockets, row => Assert.True(Bit(message, row), $"Atlas socket anchor {row} is hidden"));
            Assert.All(AtlasProgress.Maps, node => Assert.False(Bit(message, node.Row)));
            Assert.All(message.Skip(7 + 22).Take(22), value => Assert.Equal(0, value));
        }
        var chateau = AtlasProgress.Find("Chateau")!;
        var completed = new HashSet<string> { chateau.Id, "MavenBoss" };
        byte[] progress = AtlasProgress.FullMessage(completed, new HashSet<string> { chateau.Id }, 4);
        Assert.Equal(4, progress[4]);
        Assert.All(sockets, row => Assert.True(Bit(progress, row)));
        Assert.True(Bit(progress, chateau.Row));
        Assert.True(Bit(progress, chateau.Row, bonus: true));
        Assert.False(Bit(progress, AtlasProgress.Find("MavenBoss")!.Row, bonus: true));
        Assert.All(AtlasProgress.Maps.Where(n => !completed.Contains(n.Id)), node => Assert.False(Bit(progress, node.Row)));
        Assert.Equal(2, completed.Count);
    }

}
