using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.CosmeticsAndPets;

/// <summary>Coalesces S→C 0x204 tracker-stat record updates on the area tick. Kill and pickup handlers only mark record
/// ids; at most four update batches a second go to a client, and only when the panel has records to refresh.</summary>
public sealed class MtxTrackerUpdates : IDisposable
{
    sealed class Pending
    {
        public readonly HashSet<uint> Records = [];
        public long LastSentMs;
    }

    static readonly long MinIntervalMs = 250;
    readonly ConditionalWeakTable<Player, Pending> _pending = new();

    internal void Changed(Player player, IReadOnlyList<uint> recordIds)
    {
        if (recordIds.Count == 0 || player.Closed || player.LeavingArea) return;
        var pending = _pending.GetValue(player, static _ => new Pending());
        lock (pending) foreach (uint id in recordIds) pending.Records.Add(id);
    }

    internal async Task Tick(Player player, double _)
    {
        if (!_pending.TryGetValue(player, out var pending)) return;
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref pending.LastSentMs) < MinIntervalMs) return;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        uint[] ids;
        lock (pending)
        {
            if (pending.Records.Count == 0) return;
            ids = [.. pending.Records];
            pending.Records.Clear();
        }
        Volatile.Write(ref pending.LastSentMs, now);
        foreach (uint id in ids)
        {
            if (LocalShopFeature.FindRecord(player, id) is not { } record) continue;
            await CosmeticsFeature.SendTrackerRecordUpsert(player, record, "tracker stats changed");
        }
    }

    public void Dispose() { }
}
