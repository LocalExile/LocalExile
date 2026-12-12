using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string Sculpture = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/CatarinaSculpture";
    const string SculptureKey = "Betrayal.Catarina.sculpture";

    // Take the same party snapshot for DefeatedCatarina and the Bloodline. Death packets
    // and kill rewards can yield long enough for a guest to leave or another to enter.
    static List<Player> Witnesses(Player p)
    {
        var witnesses = Clients(p);
        if (Descendancies.Find("Catarina") is { } bloodline)
            RecordBloodlineDefeat(p, bloodline.Index, witnesses);
        return witnesses;
    }

    static async Task RevealSculpture(Player p, List<Player> witnesses)
    {
        foreach (var peer in witnesses) await Investigation.Mark(peer, 536); // DefeatedCatarina
        if (Descendancies.Find("Catarina") == null) return;
        if (p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Sculpture) is not { } at) return;
        var type = ObjectTypes.All().FirstOrDefault(t => t.Type == Sculpture);
        if (type.Type == null || ObjectTypes.StateMachine(type.Row, ObjectTypes.SharedStates()) is not { } states) return;
        uint id = p.Instance.World.TakeObjectId();
        var altar = new QuestObject(at.X, at.Y, ObjectTypes.Components(type.Row), at.Rotation)
        {
            InteractionFlags = 1,
            StateMachine = states.Set("enabled", 1).Set("visible", 1).Set("fight_finished", 1),
        };
        if (await SendWorldCreate(p, id, () => BetrayalWire.Create(id, Sculpture, altar.Blob()),
            $"0x02bb Catarina Bloodline sculpture at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
            p.Instance.ContentState[SculptureKey] = id.ToString();
    }

    static async Task<bool> UseSculpture(Player p, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (p.Layout.Id != MastermindArea || !p.Instance.ContentState.TryGetValue(SculptureKey, out var text)
            || !uint.TryParse(text, out uint id) || id != use.TargetId || !p.Area.Objects.Has(id)
            || p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Sculpture) is not { } at) return false;
        const int reach = 6;
        if (!Current(p) || p.PlayerLife == 0 || !TryBeginObjectWalk(p, requestedAt, at.X, at.Y, reach, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(p, p.Id, InstanceProtocol.ActionStarted(p.Id, here.X, here.Y, at.X, at.Y, use.SkillId,
                use.Sequence, use.Flags, targetObjectId: id), null, still: () => PlayerActionCurrent(p, action));
        if (arrive > now) await AreaDelay(p, arrive - now);
        if (!PlayerActionCurrent(p, action) || !Current(p)) return true;
        if (p.PlayerLife > 0 && PlayerWalk.InWalkUpRange(stop, (at.X, at.Y), reach) && Descendancies.Find("Catarina") is { } bloodline)
            await TryOpenBloodlineAltar(p, bloodline.Index);
        await SendWorldRecord(p, p.Id, InstanceProtocol.ActionEnded(p.Id), null, still: () => PlayerActionCurrent(p, action));
        return true;
    }
}
