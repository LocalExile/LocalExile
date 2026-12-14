using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

public static class BestiaryCove
{
    public const string AreaId = "BestiaryLeague_CrabBoss";
    const int PoolSize = 4; // BestiaryCrabBossWaterBlockage.ot object_size
    const string Pool = "Metadata/MiscellaneousObjects/Bestiary/BestiaryCrabBossWaterBlockage";
    static readonly string Drained = Quests.InstanceFlag("bestiary:cove-drained");

    // crab_1.tgr marks the cave's transition_up as teleport3disabled. The paired exit stays usable.
    internal sealed class Gates : Quests.Act
    {
        public override int Number => 1;
        public override IReadOnlyList<Quests.Quest> Table { get; } =
            [new Quests.Quest("bestiary-cove") { new Quests.DisabledTeleportRule(AreaId, Drained) }];
    }

    sealed class View(uint id, int x, int y, byte component, SpawnedMonster? boss)
    {
        public readonly uint Id = id;
        public readonly int X = x, Y = y;
        public readonly byte Component = component;
        public SpawnedMonster? Boss = boss;
        public bool Blocked, Faded;
        // ESTIMATED: the room and pool define the initial state and fadeout, not the encounter trigger.
        // Bind the brief seal to actual sand travel, never to damage thresholds or a second timer.
        public bool Sealed => Boss is { Dead: false, Life: > 0, States: { } states }
            && states.IndexOf("generic1") is >= 0 and var index && states.SharedStates[index] == 2;
    }

    static readonly ConditionalWeakTable<Player, View> Views = new();

    static SpawnedMonster? FindBoss(Player player) =>
        player.Area.Monsters.Values.FirstOrDefault(m => m.Variety?.Id == Craiceann.Boss)
        ?? player.Area.DormantMonsters.Values.FirstOrDefault(m => m.Variety?.Id == Craiceann.Boss);

    static void ResolveBoss(Player player, View view)
    {
        if (view.Boss is { } boss && (ReferenceEquals(player.Area.Monsters.GetValueOrDefault(boss.ObjectId), boss)
            || ReferenceEquals(player.Area.DormantMonsters.GetValueOrDefault(boss.ObjectId), boss)))
            return;
        if (FindBoss(player) is { } found) view.Boss = found;
    }

    public static void Killed(KillContext kill)
    {
        if (kill.Player.Layout.Id == AreaId && kill.VarietyId == Craiceann.Boss)
            kill.Player.Instance.SetState(Drained);
    }

    public static async Task Entered(Player player)
    {
        if (player.Layout.Id != AreaId || Views.TryGetValue(player, out _) || player.Layout.Level is not { } level
            || level.RoomObjects.FirstOrDefault(o => o.Type == Pool) is not { } at
            || QuestObjectTypes.Find(Pool) is not { } info || !QuestObject.CanSerialize(info.Components)) return;

        int component = info.Components.ToList().IndexOf("Transitionable");
        if (component < 0) return;
        uint id = player.TakeObjectId();
        var view = new View(id, at.X, at.Y, (byte)component, FindBoss(player));
        view.Faded = player.Instance.HasState(Drained);
        view.Blocked = !view.Faded && view.Sealed;
        var pool = new QuestObject(at.X, at.Y, info.Components, at.Rotation,
            float.IsFinite(at.Z) ? at.Z : null, TransitionState: (byte)(view.Faded ? 2 : 1), Blocked: view.Blocked)
        {
            Awake = true, Scale = at.Scale, Flipped = at.Flip,
        };
        await Private(player, async () =>
        {
            if (!await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Pool), pool.Blob()),
                $"0x02bb Craiceann's Cove water pool 0x{id:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false)
                || player.Closed || player.LeavingArea) return;
            Views.AddOrUpdate(player, view);
            if (view.Blocked) await Block(player, view);
        });
    }

    static Task Block(Player p, View view)
    {
        p.SetBlocker(view.Id, view.X, view.Y, PoolSize);
        return WorldOf(p).PushOutOfCollision();
    }

    public static async Task Refresh(Player p)
    {
        if (p.Closed || p.LeavingArea || !Views.TryGetValue(p, out var view) || view.Faded) return;
        ResolveBoss(p, view);
        if (view.Boss is { Dead: true } or { Life: 0 }) p.Instance.SetState(Drained);
        bool drained = p.Instance.HasState(Drained);
        bool blocked = !drained && view.Sealed;
        if (blocked != view.Blocked)
        {
            view.Blocked = blocked;
            if (blocked) await Block(p, view);
            else p.RemoveBlocker(view.Id);
            await Private(p, () => SendWorldRecord(p, view.Id, InstanceEntities.BlockageUpdate(view.Id, blocked),
                $"Craiceann pool blocked={blocked}"));
        }
        if (!drained) return;
        view.Faded = true;
        await Private(p, () => SendWorldRecord(p, view.Id,
            InstanceEntities.TransitionableUpdate(view.Id, view.Component, 2), "Craiceann pool fadeout"));
        await UpdateShownTransitions(p, "Craiceann defeated");
    }

    public static void Clear()
    {
        foreach (var (player, view) in Views)
            if (view.Blocked) player.RemoveBlocker(view.Id);
        Views.Clear();
    }

    public static Task Leaving(Player p, string reason)
    {
        if (p.PendingTransfer is null || p.Closed) RemoveView(p);
        return Task.CompletedTask;
    }

    public static Task TransferResolved(Player p, PendingTransfer _, ControlResponse result)
    {
        if (result.Ok || p.Closed) RemoveView(p);
        return Task.CompletedTask;
    }

    static void RemoveView(Player p)
    {
        if (Views.TryGetValue(p, out var view) && Views.Remove(p) && view.Blocked) p.RemoveBlocker(view.Id);
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Layout.Id != AreaId) return false;
        var gates = player.Layout.AreaTransitions;
        var (_, self) = gates.FirstOrDefault(g => g.Id == use.TargetId);
        if (self?.TeleportTo is null) return false;
        // teleport2 is the arena mouth. teleport3 has no partner and otherwise returns to its own room.
        // The cave's regular return (teleport1) and the raft never depend on the water.
        bool entering = self.TeleportNumber == 2;
        if (!entering && (!self.LayoutDisabled || self.TeleportNumber != 3)) return false;
        if (!TransitionShown(player, use.TargetId, self)) return true;
        Views.TryGetValue(player, out var pool);
        if (pool is not null && !pool.Faded) ResolveBoss(player, pool);
        if (entering && (pool is null || pool.Faded)) return false;
        bool Closed() => entering && pool is { Sealed: true };
        if (Closed()) return true;
        var exit = entering ? self : gates.FirstOrDefault(g => g.Transition.TeleportNumber == 1).Transition;
        if (exit?.TeleportTo is null) return false;
        var near = player.Layout.Near((self.GridX, self.GridY));
        if (!TryBeginObjectWalk(player, at, near.X, near.Y, 13, out var walk)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (!PlayerWalk.InWalkUpRange(walk.Stop, near, 13)) return true;
        var (tx, ty) = GateArrival(player.Layout, exit);
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !PlayerActionCurrent(player, walk.Action) || Closed()) return true;
            player.Walk.Teleport(tx, ty, ProjectileWorldTime(player));
            RememberLocalGateCheckpoint(player, exit, walk.Stop, (tx, ty));
        }
        await SendTransitionFade(player, (tx, ty), $"Craiceann's Cove gate 0x{use.TargetId:x}");
        if (player.Connection.WorldOutput.Closed) return true;
        if (await SendWorldRecord(player, player.Id, () => InstanceProtocol.Teleport(player.Id, tx, ty, worldZ: InstanceProtocol.FollowTerrainZ),
            $"0x01b7 player through Craiceann's gate 0x{use.TargetId:x} to ({tx}, {ty})",
            still: () => PlayerActionCurrent(player, walk.Action)))
            await GameEvents.RunLocalGateUsed(player);
        return true;
    }
}
