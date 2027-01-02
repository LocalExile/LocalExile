using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

static partial class UniquebeltsRules
{
    static readonly List<byte[]> EmptyMagebloodPackets = [];

    /// <summary>Mageblood's flask buffs as they should be now: the packets that end those no longer applied (moved, off the
    /// bar, the belt off, death) and start those missing, with no timer: the effect is permanent.</summary>
    internal static List<byte[]> StepMagebloodBuffs(Player player)
    {
        int left = 0, right = 0;
        bool active = false;
        if (player.PlayerLife > 0 && MagebloodBounds(player) is (var l and >= 0, var r) && (l > 0 || r > 0)
            && !UtilityFlasksDisabled(player))
        {
            (left, right, active) = (l, r, true);
        }
        if (!active && player.MagebloodBuffs.Count == 0) return EmptyMagebloodPackets;

        var items = ItemsFor(player);
        Dictionary<uint, (byte Slot, UtilityFlasks.Utility Utility)>? wanted = null;
        if (active)
        {
            wanted = new();
            foreach (var flask in MagebloodFlasks(ItemsOf(player).Items(PlayerInventories.Flask), left, right, items))
                if (items.ByHash(flask.Item.TypeHash) is { } type && items.UtilityFlaskOf(type) is { } utility)
                    wanted[flask.Id] = ((byte)flask.X, utility);
        }
        if (player.MagebloodBuffs.Count > 0)
            foreach (var (id, shown) in player.MagebloodBuffs.ToList())
            {
                if (wanted is not null && wanted.TryGetValue(id, out var still) && still.Slot == shown.Slot) continue;
                player.Area.Buffs.Clear(player.Id, shown.Row, player.Id, tag: shown.Buff);
                if (shown.Extra is ushort extra)
                    player.Area.Buffs.Clear(player.Id, shown.ExtraRow, player.Id, tag: extra);
                player.MagebloodBuffs.Remove(id);
            }
        if (wanted is not null)
            foreach (var (id, (slot, utility)) in wanted)
            {
                if (player.MagebloodBuffs.ContainsKey(id)) continue;
                ushort buff = player.NextBuff++;
                ushort? extra = utility.Extra is null ? null : player.NextBuff++;
                player.MagebloodBuffs[id] = (slot, buff, extra, utility.BuffRow, utility.Extra?.BuffRow ?? 0);
                player.Area.Buffs.Set(player.Id, Flasks.Buff(player.Id, buff, utility.BuffRow, slot,
                    seconds: null, values: null, visual: FlaskEffectVisual(player, slot)));
                if (utility.Extra is { } x && extra is ushort second)
                    player.Area.Buffs.Set(player.Id, new(x.BuffRow, player.Id, Tag: second));
            }
        return EmptyMagebloodPackets;
    }
}
