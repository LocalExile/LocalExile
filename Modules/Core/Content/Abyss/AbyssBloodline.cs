using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Abyss;

static class AbyssBloodline
{
    const string Arena = "AbyssLeagueBoss3";
    const string Boss = "Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss";
    const string Crystal = "Metadata/MiscellaneousObjects/Descendancy/AbyssDescensionObject";
    internal const string DefeatKey = "Abyss.ZorathDefeated";
    static readonly uint CrystalType = InstanceEntities.ObjectTypeHash(Crystal);

    sealed class Altar
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Id;
        public int X, Y, Reach;
    }

    static readonly ConditionalWeakTable<GameArea, Altar> Altars = new();

    public static void Killed(KillContext kill)
    {
        var player = kill.Player;
        if (player.Layout.Id != Arena || kill.VarietyId != Boss || kill.Monster.Rarity != MonsterRarity.Unique
            || !player.Instance.ContentState.TryAdd(DefeatKey, "1")) return;
        if (Descendancies.Find("Abyssal") is { } bloodline)
            RecordBloodlineDefeat(player, bloodline.Index);
        kill.Later(() => Entered(player));
        kill.Later(() => AbyssReclamation.Entered(player));
    }

    public static async Task Entered(Player player)
    {
        if (player.Layout.Id != Arena || player.Instance is not { } instance
            || !instance.ContentState.ContainsKey(DefeatKey) || player.Closed || player.LeavingArea) return;
        var area = player.Area;
        var altar = Altars.GetOrCreateValue(area);
        await altar.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Area, area) || player.Closed || player.LeavingArea
                || altar.Id != 0 && area.Objects.Has(altar.Id)) return;
            var point = player.Layout.Level?.RoomObjects.FirstOrDefault(p => p.Type.Equals(Crystal, StringComparison.OrdinalIgnoreCase));
            var type = ObjectTypes.All().FirstOrDefault(t => t.Type == Crystal);
            if (point is null || type.Type is null
                || ObjectTypes.StateMachine(type.Row, ObjectTypes.SharedStates()) is not { } states) return;
            var obj = new QuestObject(point.X, point.Y, ObjectTypes.Components(type.Row), point.Rotation)
            {
                StateMachine = states.Set("enabled", 1).Set("visible", 1),
            };
            altar.X = point.X;
            altar.Y = point.Y;
            altar.Reach = Math.Max(1, StationaryCollision.Resolve(Crystal).Size);
            if (altar.Id == 0)
            {
                altar.Id = area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == CrystalType).Id;
                if (altar.Id != 0) return;
            }
            if (altar.Id == 0) altar.Id = player.TakeObjectId();
            uint id = altar.Id;
            byte[] packet = InstanceEntities.CreateObject(id, CrystalType, obj.Blob());
            await SendWorldCreate(player, id, () => packet, "Zorath's Phylacteric Crystal", wake: true, awaitBirth: false);
        }
        finally { altar.Gate.Release(); }
    }

    public static async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != Arena) return false;
        if (!Altars.TryGetValue(player.Area, out _)) await Entered(player);
        if (!Altars.TryGetValue(player.Area, out var altar) || altar.Id == 0
            || altar.Id != use.TargetId || !player.Area.Objects.Has(altar.Id)) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, altar.X, altar.Y, altar.Reach, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                altar.X, altar.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: altar.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerWalk.InWalkUpRange(stop, (altar.X, altar.Y), altar.Reach)
            && Descendancies.Find("Abyssal") is { } bloodline)
            await TryOpenBloodlineAltar(player, bloodline.Index);
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }
}
