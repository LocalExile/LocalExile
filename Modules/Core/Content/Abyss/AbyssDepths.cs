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
        if (member.Frames.Running && member.Frames.WaitingFirstFrame(member))
        {
            // Let Joining and the first frame flush so IsAreaObjectPublished reflects any replayed legacy gate.
            if (member.Area.Owned)
            {
                member.Frames.AfterFirstFrame(member, () => { _ = AreaFrames.Start(() => ShowDepthGate(member, id, gate, label)); });
                return;
            }
            var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            member.Frames.AfterFirstFrame(member, () => firstFrame.TrySetResult());
            await Task.WhenAny(firstFrame.Task, member.Connection.WorldOutput.ClosedTask, member.Connection.Ended.Task);
            if (!Current(member)) return;
        }
        if (member.Area is { Owned: true } owned && owned.Delta.HasCreateFor(id, member))
        {
            // A same-frame removal would be held behind the pending create while the new create went out now.
            owned.Defer(a => _ = AreaFrames.Start(() => ShowDepthGate(member, id, gate, label)));
            return;
        }
        var (create, replace) = InstallDepthGate(member, id, gate);
        if (!create) return;
        bool created = false;
        try
        {
            bool published = member.Connection.WorldOutput.IsPublished(id)
                || member.Connection.IsAreaObjectPublished(id);
            if (published || (replace && !member.Connection.LockstepClient))
            {
                await Private(member, () => SendWorldRemoval(member, id,
                    $"Replace old Abyssal Depths {label} 0x{id:x}"));
                if (!Current(member)) return;
            }
            await Private(member, async () =>
            {
                created = await SendWorldCreate(member, id, () =>
                    InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(gate.Type), gate.Blob()),
                    $"0x02bb Abyssal Depths {label} ladder 0x{id:x} at ({gate.GridX}, {gate.GridY})",
                    wake: true, awaitBirth: false);
            });
        }
        finally
        {
            // A failed private create must remain retryable on reconciliation.
            if (!created)
                lock (member.Connection.ShownTransitions)
                    if (member.Layout.AreaTransitions.Any(t => t.Id == id && t.Transition == gate))
                        member.Connection.ShownTransitions.Remove(id);
        }
    }

    static readonly HashSet<uint> LegacyGateTypes = [InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath)];

    static bool IsDepthsArea(string id) =>
        id is "AbyssLeague" or "AbyssLeague2" or "AbyssLeagueBoss" or "AbyssLeagueBoss2";

    static AreaTransitionObject? DepthReturnGate(Player player, out uint id)
    {
        id = 0;
        if (!IsDepthsArea(player.Layout.Id) || MapRunOf(player)?.ReturnTo is not { } parent || player.Instance is not { } instance)
            return null;
        string text = instance.ContentState.GetOrAdd(ReturnKey, _ => player.TakeObjectId().ToString());
        if (!uint.TryParse(text, out id)) return null;
        var anchor = player.Layout.Anchor;
        var cell = player.Layout.Near((anchor.X + 6, anchor.Y));
        return DepthGate(cell, parent.Area, 3);
    }

    static async Task ShowDepthEntrance(Player player, State state)
    {
        var gate = DepthGate(state.PitCell, AreaTransitionCatalog.HashOf(state.DepthArea)!.Value, 2);
        foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player).Distinct())
            await ShowDepthGate(member, state.DepthEntrance, gate, "entrance");
        state.DepthGatePublished = true;
    }

    const string RewardReturnKey = "Abyss.LichReturn";

    internal static Task ShowRewardReturn(Player player, (int X, int Y) chest)
    {
        if (MapRunOf(player)?.ReturnTo is not { } parent || player.Instance is not { } instance)
            return Task.CompletedTask;
        string text = instance.ContentState.GetOrAdd(RewardReturnKey, _ => player.TakeObjectId().ToString());
        return uint.TryParse(text, out uint id)
            ? ShowDepthGate(player, id, DepthGate(player.Layout.Near(chest), parent.Area, 3), "reward return")
            : Task.CompletedTask;
    }

    static Task EnterDepthReturn(Player player) =>
        DepthReturnGate(player, out uint id) is { } gate
            ? ShowDepthGate(player, id, gate, "return")
            : Task.CompletedTask;

    internal static bool IsOutputFailure(Player player, Exception ex) =>
        ex is OutputWriteFailedException or System.Net.Sockets.SocketException or ObjectDisposedException
        || Program.OutputEnded(player) && ex is OperationCanceledException or InvalidOperationException;

    async Task ReconcileDepthReturn(Player player)
    {
        if (player.Instance is not { } instance || !IsMonsterRunner(player) || !Current(player)) return;
        var flag = _returnGateReconciled.GetOrCreateValue(instance);
        if (flag.Value) return;
        flag.Value = true;
        if (DepthReturnGate(player, out uint id) is not { } gate) return;
        foreach (var member in instance.PlayersExcept(player.Id).Prepend(player).Distinct())
        {
            try
            {
                await ShowDepthGate(member, id, gate, "return");
                await AbyssLich.RestoreRewardReturn(member);
            }
            catch (Exception ex) when (IsOutputFailure(member, ex)) { }
        }
    }

    /// <summary>Reconciles earned Abyssal Depths gates for a player whose unrelated area transfer failed while a pit completed.</summary>
    public async Task ReconcileDepthGates(Player player)
    {
        if (!Current(player)) return;
        await EnterDepthReturn(player);
        await AbyssLich.RestoreRewardReturn(player);
        foreach (var state in AllOf(player))
        {
            if (state.DepthEntrance == 0) continue;
            await state.Gate.WaitAsync();
            try
            {
                if (state.DepthEntrance != 0)
                    await ShowDepthGate(player, state.DepthEntrance,
                        DepthGate(state.PitCell, AreaTransitionCatalog.HashOf(state.DepthArea)!.Value, 2), "entrance");
            }
            finally { state.Gate.Release(); }
        }
    }

    async Task<bool> UseDepth(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var state = AllOf(player).FirstOrDefault(s => s.DepthEntrance != 0 && s.DepthEntrance == use.TargetId);
        bool Matches(string key) => player.Instance.ContentState.TryGetValue(key, out var value)
            && uint.TryParse(value, out uint id) && id == use.TargetId;
        bool returning = Matches(ReturnKey) || Matches(RewardReturnKey);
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
        // Movement speed changes (e.g. a flask expiring mid-walk) can extend ArrivesAt without cancelling walk.Action.
        while (PlayerActionCurrent(player, walk.Action))
        {
            double now = AreaTime(player);
            double remaining = player.Walk.ArrivesAt - now;
            if (remaining <= 1e-6) break;
            await AreaDelay(player, remaining);
            if (AreaTime(player) <= now) break;
        }
        if (!PlayerActionCurrent(player, walk.Action) || player.PlayerLife == 0 || !Current(player)) return true;
        bool InDepthGateReach() =>
            player.Walk.InReachOf(player.Walk.Position(AreaTime(player)), at, DepthGateReach, tolerance: 0);
        if (!InDepthGateReach())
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
                if (!PlayerActionCurrent(player, walk.Action) || player.PlayerLife == 0 || !Current(player)) return true;
                if (!InDepthGateReach())
                {
                    await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                        still: () => PlayerActionCurrent(player, walk.Action));
                    return true;
                }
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
