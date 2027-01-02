using GameServer.Core.Protocol.Instance;
using static Game;

internal sealed partial class EaterOfWorldsFight
{
    const string MarkerType = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossMavenOrbMarkers";
    readonly Dictionary<(int X, int Y), uint> markers = [];
    bool placedMarkers;
    double markersOffAt = double.PositiveInfinity;
    DoomSphere[] spentMarkers = [];

    // The Uber arena supplies 29 stationary ControlZones. Keep the same ids between
    // rounds and replay their shared states to returning viewers.
    async Task PlaceMarkers(Player player)
    {
        placedMarkers = true;
        if (QuestObjectTypes.Find(MarkerType) is not { AnimatedModel: MavenOrb + "rig.ao" } type
            || type.Components is not ["Positioned", "BaseEvents", "Animated", "StateMachine", "ControlZone"])
            return;

        foreach (var point in CampaignBossHelpers.AreaPlacements(player).Of(MarkerType))
        {
            if (!Running) return;
            var at = (point.X, point.Y);
            if (markers.ContainsKey(at)) continue;
            uint key = player.TakeObjectId();
            var create = MarkerCreate(key, at, new StateMachineData([0, 0, 0], 0));
            if (await PublishEffect(key, () => create, double.PositiveInfinity, () => Running))
                markers[at] = key;
        }
    }

    static byte[] MarkerCreate(uint key, (int X, int Y) at, StateMachineData state)
    {
        // On 3.29.3d changing the idle clip on an existing marker can leave an empty ring.
        // Let the ControlZone own the ring and render the floating shell separately.
        var marker = new QuestObject(at.X, at.Y,
            ["Positioned", "BaseEvents", "Animated", "StateMachine", "ControlZone"])
        {
            Scale = 0.5f, StateMachine = state
        };
        return InstanceEntities.CreateObject(key, InstanceEntities.ObjectTypeHash(MarkerType), marker.Blob());
    }

    async Task SetMarker(DoomSphere sphere, bool visible)
    {
        // In shared-state order: active=2 opens the charging ring, 1 closes it,
        // 0 turns the marker off. The last two fields are charged and charging.
        uint key = sphere.Marker;
        var state = new StateMachineData(!visible ? [0, 0, 0] : sphere.Charged
            ? [1, 1, 0] : [2, 0, sphere.Since.HasValue ? 1 : 0], 0);
        area.Objects.ReplaceCreate(key, MarkerCreate(key, sphere.At, state));
        await SendVisual(Present(), peer => SendWorldRecord(peer, key,
            InstanceEntities.StateMachineUpdate(key, 3, state), null));
    }

    async Task RetireMarkers()
    {
        markersOffAt = double.PositiveInfinity;
        foreach (var sphere in spentMarkers) await SetMarker(sphere, false);
        spentMarkers = [];
    }
}
