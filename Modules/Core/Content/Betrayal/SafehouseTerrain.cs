using System.Text.Json;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Betrayal;

internal static partial class Safehouses
{
    // Only the actual raid instance receives its frozen roster. The default graph stays empty for a
    // direct visit without a board. The first target owns targetroom1 and surplus members use the halls.
    internal static IReadOnlyList<(ushort Plugin, byte[] State)>? Terrain(AreaStatsRequest request)
    {
        if (request.Map is not { } map || map.Area.Hash16 != request.Area
            || map.ContentData?.GetValueOrDefault(Key) is not { } text
            || AreaTerrainPlugins.Of(request.Area) is not { Name: SafehouseGeneration.PluginId } plugin
            || JsonSerializer.Deserialize<Raid>(text) is not { Members.Length: > 0 } raid) return null;
        var targets = raid.Members.OrderByDescending(m => m.Row == raid.Leader).Take(SafehouseGeneration.Capacity)
            .Select(m => checked((byte)m.Row)).ToArray();
        return [(plugin.Id, SafehouseGeneration.Encode(targets))];
    }
}
