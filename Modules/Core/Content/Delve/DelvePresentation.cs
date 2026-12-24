using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    const string StartCircleModel = "Metadata/Effects/Spells/monsters_effects/labyrinth/skeleton_king/circles_of_virtue/aoe_circle.ao";
    const string CompletionModel = "Metadata/Terrain/Doodads/Leagues/Delve/DelveWaypointObject_paua.ao";

    static async Task ResetPresentation(IPlayer player, State state)
    {
        await RemoveStartBoundary(player, state, immediate: true);
        if (state.DestinationLight != 0)
        {
            uint id = state.DestinationLight;
            state.DestinationLight = 0;
            await RemoveSceneObject(player, id);
        }
        if (state.CompletionEffect != 0)
        {
            uint id = state.CompletionEffect;
            state.CompletionEffect = 0;
            await RemoveSceneObject(player, id);
        }
    }

    static (int X, int Y) ValidateTriggerCell(AreaLayout layout, (int X, int Y) at)
    {
        if (layout.Walkable is not { } walkable || walkable(at.X, at.Y)) return at;
        (int X, int Y)? best = null;
        long bestDist2 = long.MaxValue;
        void Check(long x, long y)
        {
            if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) return;
            int ix = (int)x, iy = (int)y;
            if (!walkable(ix, iy)) return;
            long dx = x - at.X, dy = y - at.Y, d2 = dx * dx + dy * dy;
            if (d2 < bestDist2) { bestDist2 = d2; best = (ix, iy); }
        }
        for (int r = 1; r <= 20 && (long)r * r < bestDist2; r++)
        {
            for (int d = -r; d <= r; d++)
            {
                Check((long)at.X - r, (long)at.Y + d);
                Check((long)at.X + r, (long)at.Y + d);
                if (d > -r && d < r)
                {
                    Check((long)at.X + d, (long)at.Y - r);
                    Check((long)at.X + d, (long)at.Y + r);
                }
            }
        }
        return best ?? at;
    }

    static async Task ShowStartBoundary(IPlayer player, State state, (int X, int Y) at, Func<bool>? valid = null)
    {
        if (state.StartTrigger != 0 && state.StartTriggerAt == at) return;
        int gen = Interlocked.Increment(ref state.StartTriggerGen);
        var real = PlayerOf(player);
        var area = real.Area;
        var instance = real.Instance;
        await RemoveStartBoundaryCore(player, state, immediate: true);
        if (real.Closed || real.LeavingArea || real.PendingTransfer is not null
            || !ReferenceEquals(real.Area, area) || !ReferenceEquals(real.Instance, instance)
            || (valid is not null && !valid()) || Volatile.Read(ref state.StartTriggerGen) != gen) return;
        uint id = WorldOf(player).NewObjectId();
        if (!await global::Game.SendWorldCreate(real, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(DelveRobotTriggerObject.MetadataPath), new DelveRobotTriggerObject(at.X, at.Y).Blob()),
            $"0x02bb DelveRobotTrigger at {at}: step inside to start the Crawler",
            still: () => !real.Closed && !real.LeavingArea && real.PendingTransfer is null
                && ReferenceEquals(real.Area, area) && ReferenceEquals(real.Instance, instance)
                && (valid is null || valid()) && Volatile.Read(ref state.StartTriggerGen) == gen && Volatile.Read(ref state.StartTrigger) == 0)) return;
        if (real.Closed || real.LeavingArea || real.PendingTransfer is not null
            || !ReferenceEquals(real.Area, area) || !ReferenceEquals(real.Instance, instance)
            || (valid is not null && !valid()) || Volatile.Read(ref state.StartTriggerGen) != gen || state.StartTrigger != 0)
        {
            if (!real.Closed && !real.LeavingArea && ReferenceEquals(real.Area, area) && ReferenceEquals(real.Instance, instance))
                await RemoveSceneObject(player, id);
            return;
        }
        state.StartTrigger = id;
        state.StartTriggerAt = at;
    }

    static Task RemoveStartBoundary(IPlayer player, State state, bool immediate = false)
    {
        Interlocked.Increment(ref state.StartTriggerGen);
        return RemoveStartBoundaryCore(player, state, immediate);
    }

    static async Task RemoveStartBoundaryCore(IPlayer player, State state, bool immediate)
    {
        if (state.StartTrigger == 0) return;
        uint id = state.StartTrigger;
        state.StartTrigger = 0;
        state.StartTriggerAt = null;
        var real = PlayerOf(player);
        if (real.Closed || real.LeavingArea) return;
        if (immediate)
        {
            await RemoveSceneObject(player, id);
            return;
        }
        await global::Game.SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 3, 2),
            "0x02bc DelveRobotTrigger state 1->2");
        global::Game.RemoveAfterDelay(real, id, 2.0, $"0x02bd remove DelveRobotTrigger 0x{id:x}");
    }

    static async Task EnsureDestinationLight(IPlayer player, State state, (int X, int Y) at)
    {
        if (state.DestinationLight != 0) return;
        uint id = WorldOf(player).NewObjectId();
        state.DestinationLight = id;
        // One ordinary path lamp fills the parked cart's immediate shadow without flooding the arena.
        await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(DelveTrailLightObject.MetadataPath), new DelveTrailLightObject(at.X, at.Y).Blob()),
            "Permanent completed Delve checkpoint light");
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id));
        RegisterTrailLight(PlayerOf(player), state, id, at);
    }

    static async Task PlayCompletionEffect(IPlayer player, State state, (int X, int Y) at)
    {
        if (state.CompletionEffect != 0) return;
        uint id = WorldOf(player).NewObjectId();
        state.CompletionEffect = id;
        await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(at.X, at.Y, CompletionModel).Blob()),
            "Delve checkpoint activation effect");
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id));
        // Native Waypoint_rig clip 0, activate (966 ms), plays Audio/.../RobotCart/End once at time zero.
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1), "Delve completion sound: RobotCart/End");
    }
}
