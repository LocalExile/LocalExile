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

    // crab_1.tgr gives the cave a third gate, teleport3disabled, with no gate it pairs with; no opener is known (none
    // in crab_1.tgr or the Bestiary .ot files). The cave's way back up is teleport1. A disabled gate is shown unless a
    // rule keeps it shut; this flag is never set, so the third gate stays hidden. The rule hides every disabled gate in
    // the area, and this is the Cove's only one.
    static readonly string CaveGateNeverSet = Quests.InstanceFlag("bestiary:cove-cave-gate");
    internal sealed class Gates : Quests.Act
    {
        public override int Number => 1;
        public override IReadOnlyList<Quests.Quest> Table { get; } =
            [new Quests.Quest("bestiary-cove") { new Quests.DisabledTeleportRule(AreaId, CaveGateNeverSet) }];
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
        ?? player.Area.DormantRoster.Values.FirstOrDefault(m => m.Variety?.Id == Craiceann.Boss);

    static void ResolveBoss(Player player, View view)
    {
        if (view.Boss is { } boss && (ReferenceEquals(player.Area.Monsters.GetValueOrDefault(boss.ObjectId), boss)
            || ReferenceEquals(player.Area.DormantRoster.GetValueOrDefault(boss.ObjectId), boss)))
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
        // teleport2 is the arena mouth, sealed while the boss is under the sand. The cave's way back (teleport1) and
        // the raft never depend on the water.
        if (self?.TeleportTo is null || self.TeleportNumber != 2) return false;
        if (!TransitionShown(player, use.TargetId, self)) return true;
        if (!Views.TryGetValue(player, out var pool) || pool.Faded) return false;
        ResolveBoss(player, pool);
        bool Closed() => pool.Sealed;
        if (Closed()) return true;
        var near = player.Layout.Near((self.GridX, self.GridY));
        if (!TryBeginObjectWalk(player, at, near.X, near.Y, 13, out var walk)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (!PlayerWalk.InWalkUpRange(walk.Stop, near, 13)) return true;
        var (tx, ty) = GateArrival(player.Layout, self);
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !PlayerActionCurrent(player, walk.Action) || Closed()) return true;
            player.Walk.Teleport(tx, ty, ProjectileWorldTime(player));
            RememberLocalGateCheckpoint(player, self, walk.Stop, (tx, ty));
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
