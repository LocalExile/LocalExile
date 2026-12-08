using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Harvest;

public static partial class OshabiEncounter
{
    const string BattleVineMarker = "Metadata/Terrain/Leagues/Harvest/Objects/OshabiBattleVineSummonerDaemonMarker";
    const string TeleportBloom = "oshabi_teleport_bloom";
    const ushort HarvestRootBeam = 310;
    const double BloomSeconds = 1.5, BloomRadius = 20;

    static readonly string[] RootStates =
    [
        "section_type", "activate", "pulse_forwards", "pulse_backwards", "idle_epk",
        "current_colour", "crown_of_thorns", "pod_pulse", TeleportBloom,
    ];

    static bool IsBloomRoot(string type) => type is OshabiRootPathObject.TypePath or VineEndType or BattleVineMarker;

    internal static bool BloomReaches((int X, int Y) landing, (int X, int Y) root) =>
        ArenaHazards.Distance(landing, root) <= BloomRadius;

    internal static void TeleportContact(Player player, uint id, SpawnedMonster boss, int parent, string name, double now)
    {
        if (parent != BossMoves.OshabiTeleportSlam || name != "contact" || boss.Variety?.Id != BossId
            || !Encounters.TryGetValue(player.Instance, out var encounter) || encounter.State is not { } state
            || state.Boss != id || !encounter.Running)
            return;
        var landing = boss.Walk.Position(now);
        var roots = state.BloomRoots.Count > 0 ? state.BloomRoots : state.VineEnds;
        if (roots.Count == 0 && player.Layout.Level is { } level)
            roots = [.. level.RoomObjects.Where(o => IsBloomRoot(o.Type)).Select(o => (o.X, o.Y)).Distinct()];
        int colour = state.Colours[state.Stage];
        foreach (var root in roots.Where(root => BloomReaches(landing, root)))
            _ = AreaFrames.Start(() => BloomRoot(player, encounter, boss, root, (state.Tree.X, state.Tree.Y), colour));
    }

    static async Task BloomRoot(Player player, Encounter encounter, SpawnedMonster boss, (int X, int Y) root,
        (int X, int Y) tree, int colour)
    {
        var instance = player.Instance;
        uint id = player.TakeObjectId();
        var from = ArenaHazards.Toward(root, tree, 8);
        var states = new StateMachineData(new int[RootStates.Length], 0, RootStates)
            .Set("section_type", 2).Set("activate", 2).Set("current_colour", colour).Set(TeleportBloom, 1);
        var obj = new OshabiRootPathObject(new(from.X, from.Y, 0, root.X * BeamEffectObject.WorldPerCell,
            root.Y * BeamEffectObject.WorldPerCell, 0, HarvestRootBeam), states);
        bool Current() => encounter.Running && !boss.Dead && ReferenceEquals(player.Instance, instance);
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(OshabiRootPathObject.TypePath), obj.Blob()), null,
                wake: true, awaitBirth: false, still: Current))
            return;
        await AreaDelay(player, BloomSeconds);
        if (!ReferenceEquals(player.Instance, instance))
        {
            if (instance.Presence.InGamePlayers().FirstOrDefault(peer => ReferenceEquals(peer.Instance, instance)) is not { } peer) return;
            player = peer;
        }
        await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, OshabiRootPathObject.StateMachineComponentIndex,
            states.Set(TeleportBloom, 0)), null);
        await SendWorldRemoval(player, id, null);
    }
}
