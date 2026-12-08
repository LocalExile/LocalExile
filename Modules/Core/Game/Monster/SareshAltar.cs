using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using static Game;

public static class SareshAltar
{
    public const string Type = "Metadata/MiscellaneousObjects/Descendancy/SareshDescensionObject";
    public const string Bloodline = "Necromantic";
    const string Saresh = "Metadata/Monsters/FaridunLeague/FaridunSareshBoss/Saresh_";
    const string Victory = "FaridunLeagueBoss.SareshDefeated";
    static readonly Store<InstanceState, Altar> Altars = new();

    sealed record Altar(uint Id, int X, int Y, int Reach);

    public static bool GrantsVictory(string area, string variety) =>
        area == SareshPhase.Area && variety == Saresh;

    public static Task OnMonsterKilled(MonsterKill kill)
    {
        if (!GrantsVictory(kill.Player.Layout.Id, kill.Monster.VarietyId)) return Task.CompletedTask;
        kill.Player.Instance.SetState(Victory);
        return OnPlayerEntered(kill.Player);
    }

    public static async Task OnPlayerEntered(Player player)
    {
        var instance = player.Instance;
        if (player.Layout.Id != SareshPhase.Area || !instance.HasState(Victory)
            || Altars.TryGetValue(instance, out _)
            || QuestObjectTypes.Find(Type) is not { } type
            || !QuestObject.CanSerialize(type.Components, haveStateMachine: true))
            return;

        var placements = new QuestObjectTypes.AreaPlacements(player.Layout.Id, player.Seed, []);
        if (placements.Of(Type).FirstOrDefault() is not { } placement) return;
        bool reserved = false;
        var altar = Altars.GetValue(instance, _ =>
        {
            reserved = true;
            return new(instance.World.TakeObjectId(), placement.X, placement.Y, type.Size);
        });
        if (!reserved) return;

        var obj = new QuestObject(altar.X, altar.Y, type.Components)
        {
            Rotation = placement.Rotation,
            StateMachine = new StateMachineData([1, 1], 0, ["enabled", "visible"]),
        };
        bool created = await SendWorldCreate(player, altar.Id,
            () => InstanceEntities.CreateObject(altar.Id, InstanceEntities.ObjectTypeHash(Type), obj.Blob()),
            "Reveal the Saresh Bloodline altar after victory",
            still: () => ReferenceEquals(player.Instance, instance) && !player.LeavingArea,
            wake: true, awaitBirth: false);
        if (created) await RegisterStationaryCollision(player, altar.Id, Type, altar.X, altar.Y, placement.Rotation);
        else Altars.Remove(instance);
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!Altars.TryGetValue(player.Instance, out var altar) || altar.Id != use.TargetId) return false;
        if (player.LeavingArea || !TryBeginObjectWalk(player, requestedAt, altar.X, altar.Y, altar.Reach, out var walk))
            return true;

        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, altar.X, altar.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: altar.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        if (PlayerWalk.InWalkUpRange(stop, (altar.X, altar.Y), altar.Reach)
            && Descendancies.Find(Bloodline) is { } bloodline)
            await OpenDescendancySelector(player, bloodline.Index);
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }
}
