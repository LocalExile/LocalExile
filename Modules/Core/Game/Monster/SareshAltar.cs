using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using static Game;

public static class SareshAltar
{
    public const string Type = "Metadata/MiscellaneousObjects/Descendancy/SareshDescensionObject";
    public const string Bloodline = "Necromantic";
    const string Saresh = "Metadata/Monsters/FaridunLeague/FaridunSareshBoss/Saresh_";
    const string Victory = "FaridunLeagueBoss.SareshDefeated";
    static readonly uint TypeHash = InstanceEntities.ObjectTypeHash(Type);
    static readonly Store<InstanceState, Altar> Altars = new();

    sealed class Altar
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Id;
        public int X, Y, Reach;
    }

    public static bool GrantsVictory(string area, string variety) =>
        area == SareshPhase.Area && variety == Saresh;

    /// <summary>Any kill of Saresh (the player's hit, a minion, totem, trap, mine or a damage over time) wins the fight:
    /// the players present become eligible for the Saresh Bloodline, and the altar appears.</summary>
    public static void Killed(KillContext kill)
    {
        var player = kill.Player;
        if (!GrantsVictory(player.Layout.Id, kill.VarietyId) || player.Instance is not { } instance
            || !instance.SetState(Victory)) return;
        if (Descendancies.Find(Bloodline) is { } bloodline)
            RecordBloodlineDefeat(player, bloodline.Index);
        kill.Later(() =>
        {
            var actor = ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea
                ? player
                : instance.World.Runner is { Closed: false, LeavingArea: false } runner
                    && ReferenceEquals(runner.Instance, instance) ? runner : null;
            return actor is not null ? OnPlayerEntered(actor) : Task.CompletedTask;
        });
    }

    public static async Task OnPlayerEntered(Player player)
    {
        if (player.Layout.Id != SareshPhase.Area || player.Instance is not { } instance || !instance.HasState(Victory)
            || player.Closed || player.LeavingArea
            || QuestObjectTypes.Find(Type) is not { } type
            || !QuestObject.CanSerialize(type.Components, haveStateMachine: true))
            return;
        var area = player.Area;
        var altar = Altars.GetValue(instance, _ => new());
        await altar.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Area, area) || player.Closed || player.LeavingArea
                || altar.Id != 0 && area.Objects.Has(altar.Id)) return;
            var placements = new QuestObjectTypes.AreaPlacements(player.Layout.Id, player.Seed, []);
            if (placements.Of(Type).FirstOrDefault() is not { } placement) return;
            (altar.X, altar.Y, altar.Reach) = (placement.X, placement.Y, type.Size);
            // After a module reload the instance keeps its victory and the altar's object; take it back, not a second one.
            uint existing = area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == TypeHash).Id;
            if (existing != 0)
            {
                altar.Id = existing;
                return;
            }
            if (altar.Id == 0) altar.Id = instance.World.TakeObjectId();
            uint id = altar.Id;
            var obj = new QuestObject(altar.X, altar.Y, type.Components)
            {
                Rotation = placement.Rotation,
                StateMachine = new StateMachineData([1, 1], 0, ["enabled", "visible"]),
            };
            bool created = await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, TypeHash, obj.Blob()),
                "Reveal the Saresh Bloodline altar after victory",
                still: () => ReferenceEquals(player.Instance, instance) && !player.LeavingArea,
                wake: true, awaitBirth: false);
            if (created) await RegisterStationaryCollision(player, id, Type, altar.X, altar.Y, placement.Rotation);
        }
        finally { altar.Gate.Release(); }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != SareshPhase.Area || player.Instance is not { } instance) return false;
        if (!Altars.TryGetValue(instance, out var known) || known.Id == 0) await OnPlayerEntered(player);
        if (!Altars.TryGetValue(instance, out var altar) || altar.Id == 0 || altar.Id != use.TargetId
            || !player.Area.Objects.Has(altar.Id)) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, altar.X, altar.Y, altar.Reach, out var walk))
            return true;

        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, altar.X, altar.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: altar.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerWalk.InWalkUpRange(stop, (altar.X, altar.Y), altar.Reach)
            && Descendancies.Find(Bloodline) is { } bloodline)
            await TryOpenBloodlineAltar(player, bloodline.Index);
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }
}
