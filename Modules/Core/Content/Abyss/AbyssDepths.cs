using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Abyss;

public sealed partial class AbyssEncounter
{
    // The pit's abyss_circle.ao is scenery. AbyssSubAreaTransition supplies the ladder,
    // selection height and targetability. Its reverse toggle disables clicks in state 1.
    const string DepthGateType = "Metadata/MiscellaneousObjects/Abyss/AbyssSubAreaTransition";
    const int DepthGateReach = 20;

    static AreaTransitionObject DepthGate((int X, int Y) cell, ushort destination, byte kind) =>
        new(cell.X, cell.Y, destination, Type: DepthGateType) { Kind = kind, TransitionState = 2 };

    static (bool Create, bool Replace) InstallDepthGate(Player member, uint id, AreaTransitionObject gate)
    {
        lock (member.Connection.ShownTransitions)
        {
            var old = member.Layout.AreaTransitions.FirstOrDefault(t => t.Id == id).Transition;
            bool replace = old != null && old != gate;
            if (replace) member.ReplaceAreaTransition(id, gate);
            else if (old == null) member.AddAreaTransition(id, gate);
            return (member.Connection.ShownTransitions.Add(id) || replace, replace);
        }
    }

    static async Task ShowDepthGate(Player member, uint id, AreaTransitionObject gate, string label)
    {
        if (!Current(member)) return;
        // Older instances also replayed the scenery as a shared world object on every re-entry.
        // Only retire that record for the earned transition, keeping its id and destination.
        if (member.Area is { } area && area.Objects.StaticPosition(id, LegacyGateTypes) == (gate.GridX, gate.GridY))
            area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, member);
        var (create, replace) = InstallDepthGate(member, id, gate);
        if (!create) return;
        if (replace && (!member.Connection.LockstepClient || member.Connection.WorldOutput.IsPublished(id)))
        {
            await Private(member, () => SendWorldRemoval(member, id, $"Replace old Abyssal Depths {label} 0x{id:x}"));
            if (!Current(member)) return;
        }
        await Private(member, () => SendWorldCreate(member, id, () =>
            InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(gate.Type), gate.Blob()),
            $"0x02bb Abyssal Depths {label} ladder 0x{id:x} at ({gate.GridX}, {gate.GridY})",
            wake: true, awaitBirth: false));
    }

    static readonly HashSet<uint> LegacyGateTypes = [InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath)];

    static async Task ShowDepthEntrance(Player player, State state)
    {
        var gate = DepthGate(state.PitCell, AreaTransitionCatalog.HashOf(state.DepthArea)!.Value, 2);
        foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player).Distinct())
            await ShowDepthGate(member, state.DepthEntrance, gate, "entrance");
        state.DepthGatePublished = true;
    }

    static async Task EnterDepthReturn(Player player)
    {
        if (player.Layout.Id is not ("AbyssLeague" or "AbyssLeague2" or "AbyssLeagueBoss" or "AbyssLeagueBoss2")
            || MapRunOf(player)?.ReturnTo is not { } parent) return;
        if (!player.Instance.ContentState.TryGetValue(ReturnKey, out var text))
            player.Instance.ContentState[ReturnKey] = text = player.TakeObjectId().ToString();
        uint id = uint.Parse(text);
        var cell = player.Layout.Near((player.Layout.SpawnX + 6, player.Layout.SpawnY));
        await ShowDepthGate(player, id, DepthGate(cell, parent.Area, 3), "return");
    }

    async Task<bool> UseDepth(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var state = AllOf(player).FirstOrDefault(s => s.DepthEntrance != 0 && s.DepthEntrance == use.TargetId);
        bool returning = player.Instance.ContentState.TryGetValue(ReturnKey, out var value) && uint.TryParse(value, out uint id) && id == use.TargetId;
        if (state is null && !returning) return false;
        var shown = player.Layout.AreaTransitions.FirstOrDefault(t => t.Id == use.TargetId).Transition;
        if (state is null && shown is null)
        {
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, current));
            return true;
        }
        var at = state?.PitCell ?? (shown!.GridX, shown.GridY);
        // The native ladder's interaction_distance_override is measured from its centre.
        if (player.PlayerLife == 0 || !Current(player)
            || !TryBeginObjectWalk(player, requestedAt, at.X, at.Y, DepthGateReach, out var walk, centreRange: true, tolerance: 0)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (!PlayerActionCurrent(player, walk.Action)) return true;
        if (Distance(walk.Stop, at) > DepthGateReach)
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, walk.Action));
            return true;
        }
        if (returning)
        {
            if (MapRunOf(player)?.ReturnTo is { } parent)
                await ChangeArea(player, new PendingTransfer(parent.Area, parent.Instance, false, ArriveAt: (parent.X, parent.Y))
                {
                    TransitionType = InstanceTransfer.TransitionMapPortal,
                }, "Abyssal Depths return");
            else
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, walk.Action));
        }
        else if (state is not null)
        {
            await state.Gate.WaitAsync();
            try
            {
            var origin = player.Instance;
            var pits = AllOf(player);
            var area = new MapDevice.MapArea(AreaTransitionCatalog.HashOf(state.DepthArea)!.Value, state.DepthArea, "Abyssal Depths", 0) { Level = state.Level };
            var run = new MapDevice.Run(MapOwnerOf(player) ?? CharacterName(player), area, MapMods.None,
                ReturnTo: new(player.Layout.Hash, player.InstanceNumber, at.X, at.Y)) { Atlas = false };
            await ChangeArea(player, new PendingTransfer(area.Hash16, state.DepthInstance, state.DepthInstance == 0, AtSpawn: true)
            {
                TransitionType = InstanceTransfer.TransitionMapPortal,
                Map = run,
                Done = response => { if (response.Ok) { state.DepthInstance = response.Instance; SaveSnapshot(origin, pits, state); } },
            }, "Abyssal Depths entrance");
            }
            finally { state.Gate.Release(); }
        }
        return true;
    }
}
