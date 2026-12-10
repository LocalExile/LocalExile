using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

static partial class QuestobjectsRules
{
    // Izaro's arena (IzaroFights): the corridor's gate, his elevator and the arena's doors, then the trial. The gate is shut
    // until the player uses it (UseTrialObject): it opens and the way into the arena
    // shows. The arena's doors stand open until the trial starts. As the player comes into the arena room he (the day's
    // weapon, unique, the life the earlier trials left) rises on the elevator saying the arena's mechanic's line, the doors
    // shut, and he is out of the AI, untargetable and takes no hits (EntranceGrace: area skills reached him, live) until the
    // rise has played; then he fights, the life bar showing as he
    // aggroes. In a trial before the last his life stops at the next third (LifePhaseGate): he stops fighting, says his
    // line, walks to the elevator's middle once his swing is over, stands, turns untargetable (Transitionable 4) and goes
    // down on it (his Hide clip, the elevator's lower) while the doors open. The last trial he dies saying his line, and the
    // tier's flags are set. Either way the arena's ways out show (IzaroFights.Beaten, Game.TransitionFlag) and the run's
    // map loses his icon there. With the trial won in this instance the doors and the gate stand open, the elevator down.
    sealed class IzaroInstanceObjects
    {
        public readonly object Sync = new();
        public uint Lift, GateId;
        public readonly List<uint> Doors = [], Railings = [], SmallLifts = [], Statues = [];
        public bool TrialStarted;
    }

    static readonly RuleTable<InstanceState, IzaroInstanceObjects> IzaroObjects = new();

    static uint SharedIzaroId(List<uint> ids, int index, Player player)
    {
        while (ids.Count <= index) ids.Add(player.TakeObjectId());
        return ids[index];
    }

    static IEnumerable<Player> IzaroClients(Player player)
    {
        var instance = player.Instance;
        var seen = new HashSet<Player>();
        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent && seen.Add(player))
            yield return player;
        if (instance is not null)
        {
            foreach (var peer in instance.PlayersExcept(player.Id))
                if (!peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent && ReferenceEquals(peer.Instance, instance) && seen.Add(peer))
                    yield return peer;
            foreach (var peer in InGame.Keys)
                if (peer.HasClient && !peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent && ReferenceEquals(peer.Instance, instance) && seen.Add(peer))
                    yield return peer;
        }
    }

    static async Task BroadcastIzaro(Player player, byte[] bytes, string? log)
    {
        if (bytes.Length == 0) return;
        var previousView = Program.ViewOf.Value;
        bool logged = false;
        try
        {
            foreach (var peer in IzaroClients(player))
            {
                Program.ViewOf.Value = peer;
                try
                {
                    await Send(peer, logged ? (byte[])bytes.Clone() : bytes, logged ? null : log);
                    logged = true;
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            }
            if (!logged && !player.Closed && !player.LeavingArea)
            {
                Program.ViewOf.Value = player;
                try { await Send(player, bytes, log); }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    static async Task BroadcastIzaroRecord(Player player, uint targetId, byte[] bytes, string? log)
    {
        if (bytes.Length == 0) return;
        bool sent = false;
        foreach (var peer in IzaroClients(player))
        {
            bool isFirst = !sent;
            try
            {
                await global::Game.Private(peer, () => global::Game.SendWorldRecord(peer, targetId, isFirst ? bytes : (byte[])bytes.Clone(), isFirst ? log : null));
                sent = true;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
        if (!sent && !player.Closed && !player.LeavingArea)
        {
            try { await global::Game.Private(player, () => global::Game.SendWorldRecord(player, targetId, bytes, log)); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    static async Task BroadcastIzaroRemoval(Player player, uint targetId, string? log)
    {
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        try
        {
            bool logged = false;
            var members = IzaroClients(player).ToArray();
            if (members.Length == 0)
            {
                if (!player.Closed && !player.LeavingArea)
                    await global::Game.SendWorldRemoval(player, targetId, log);
                return;
            }
            await global::Game.SendToAreaMembers(members, async peer =>
            {
                bool isFirst = !logged;
                logged = true;
                await global::Game.SendWorldRemoval(peer, targetId, isFirst ? log : null);
            });
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    static void ClearIzaroBossBar(Player player, uint id)
    {
        BossBars(player).Remove(id);
        foreach (var peer in IzaroClients(player))
            BossBars(peer).Remove(id);
    }

    internal static async Task RunIzaroArena(Player player,
        List<AreaPopulation.RoomObject> all)
    {
        if (IzaroFights.For(player.Layout.Id, player.Seed) is not { } trial) return;
        string what = $"Izaro's trial {trial.Number} of {trial.Of}";
        var elevator = all.FirstOrDefault(o => o.Type == IzaroFights.Elevator);
        if (elevator is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {what}: no Elevator_Izaro in {player.Layout.Id} seed {player.Seed}");
            return;
        }
        var layout = player.Layout;
        bool beaten = player.Instance.HasState(IzaroFights.Beaten);
        var shared = IzaroObjects.GetOrCreateValue(player.Instance);
        uint lift;
        var arenaDoors = all.Where(o => o.Type == IzaroFights.ArenaDoor).ToList();
        var arenaRailings = all.Where(o => o.Type == IzaroFights.Railing).ToList();
        var gateObj = all.FirstOrDefault(o => o.Type == IzaroFights.Gate);
        uint gateId = 0;
        var doors = new List<(uint Id, AreaPopulation.RoomObject Door)>();
        var railings = new List<(uint Id, AreaPopulation.RoomObject At)>();
        bool startTrial;
        lock (shared.Sync)
        {
            if (shared.Lift == 0) shared.Lift = player.TakeObjectId();
            lift = shared.Lift;
            for (int i = 0; i < arenaDoors.Count; i++)
                doors.Add((SharedIzaroId(shared.Doors, i, player), arenaDoors[i]));
            for (int i = 0; i < arenaRailings.Count; i++)
                railings.Add((SharedIzaroId(shared.Railings, i, player), arenaRailings[i]));
            if (gateObj is not null)
            {
                if (shared.GateId == 0) shared.GateId = player.TakeObjectId();
                gateId = shared.GateId;
            }
            startTrial = !beaten && !shared.TrialStarted;
            if (startTrial) shared.TrialStarted = true;
        }
        await global::Game.Private(player, () => global::Game.SendWorldCreate(player, lift,
            () => InstanceEntities.CreateObject(lift, InstanceEntities.ObjectTypeHash(elevator.Type),
                IzaroFights.Blob(elevator.Type, elevator.Model, elevator.X, elevator.Y, elevator.Angle, beaten ? IzaroFights.Down : IzaroFights.Lowered)),
            $"0x02bb Izaro's elevator 0x{lift:x} at ({elevator.X}, {elevator.Y})", wake: true, awaitBirth: false));
        foreach (var (id, door) in doors)
        {
            await global::Game.Private(player, () => global::Game.SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(door.Type),
                    IzaroFights.Blob(door.Type, door.Model, door.X, door.Y, door.Angle, IzaroFights.DoorOpen)),
                $"0x02bb Izaro's arena door 0x{id:x} at ({door.X}, {door.Y}), open", wake: true, awaitBirth: false));
        }
        // The alcoves' railings stand up (a mechanic with monsters lowers them).
        foreach (var (id, railing) in railings)
        {
            await global::Game.Private(player, () => global::Game.SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(railing.Type),
                    IzaroFights.Blob(railing.Type, railing.Model, railing.X, railing.Y, railing.Angle, IzaroFights.RailingUp)),
                $"0x02bb alcove railing 0x{id:x} at ({railing.X}, {railing.Y})", wake: true, awaitBirth: false));
            CloseIzaroDoor(player, id, railing);
        }
        if (gateObj is { } gate)
        {
            bool open = beaten || player.Instance.HasState(IzaroFights.GateOpen);
            await global::Game.Private(player, () => global::Game.SendWorldCreate(player, gateId,
                () => InstanceEntities.CreateObject(gateId, InstanceEntities.ObjectTypeHash(gate.Type),
                    IzaroFights.Blob(gate.Type, gate.Model, gate.X, gate.Y, gate.Angle, open ? IzaroFights.GateOpened : IzaroFights.GateShut)),
                $"0x02bb Izaro's gate 0x{gateId:x} at ({gate.X}, {gate.Y}), {(open ? "open" : "shut")}", wake: true, awaitBirth: false));
            if (!open)
            {
                player.TrialObjects[gateId] = gate;
                CloseIzaroDoor(player, gateId, gate);
            }
        }
        var mechanics = await PlaceIzaroMechanics(player, trial, all, railings, beaten, shared, startTrial);
        if (all.FirstOrDefault(o => o.Type == PrefightSpeech) is { } speech && !player.Instance.HasState(PrefightSaid))
            _ = IzaroPrefight(player, layout, trial, speech);
        Console.WriteLine($"[gateway] {player.Connection.Remote} {what} in {player.Layout.Id}: {(beaten ? "won in this instance" : $"Izaro {trial.Variety} from {trial.StartPercent}% to {trial.LeavesAtPercent}%, mechanic {trial.Mechanic ?? "none"}")}, {doors.Count} door(s)");
        if (!startTrial) return;
        _ = IzaroTrial(player, layout, trial, elevator, lift, doors, mechanics);
    }

    // The corridor's gate used (UseTrialObject): it opens for good in this instance and the way into the arena shows (no
    // line: the original says none there, live 2026-11-08).
    internal static async Task OpenIzaroGate(Player player, uint id,
        AreaPopulation.RoomObject gate)
    {
        if (!player.Instance.SetState(IzaroFights.GateOpen)) return;
        await BroadcastIzaroRecord(player, id, InstanceEntities.TransitionableUpdate(id, IzaroFights.TransitionableIndex, IzaroFights.GateOpened),
            $"0x02bc Izaro's gate 0x{id:x} at ({gate.X}, {gate.Y}) opens");
        await BroadcastIzaroRecord(player, id, InstanceEntities.BlockageUpdate(id, false), null);
        OpenIzaroDoor(player, id);
        foreach (var peer in IzaroClients(player))
        {
            peer.TrialObjects.Remove(id);
            await UpdateShownTransitions(peer, "Izaro's gate opens");
        }
    }

    // A shut door's cells on the server's walk map (its hull, as the client's TriggerableBlockage closes it), and opened.
    static void CloseIzaroDoor(Player player, uint id, AreaPopulation.RoomObject door)
    {
        if (player.Layout.Walkable is not { } walk) return;
        var (halfX, halfY) = LabyrinthTrials.DoorHull(door.Model);
        var cells = LabyrinthTrials.HullCells(door.X, door.Y, door.Angle, halfX, halfY).Where(c => walk(c.X, c.Y)).ToHashSet();
        foreach (var peer in IzaroClients(player))
        {
            peer.DoorBarriers[id] = new HashSet<(int X, int Y)>(cells);
            peer.UpdateBarrier();
        }
    }

    static bool UpdateLiftBarrier(Player player, uint id, AreaPopulation.RoomObject lift, byte state)
    {
        bool moving = IzaroFights.LiftMoving(state);
        if (moving && player.Layout.Walkable is { } walk)
        {
            int r = IzaroFights.LiftRadius(lift.Type);
            var cells = new HashSet<(int X, int Y)>();
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (dx * dx + dy * dy <= r * r && walk(lift.X + dx, lift.Y + dy)) cells.Add((lift.X + dx, lift.Y + dy));
            foreach (var peer in IzaroClients(player))
            {
                peer.DoorBarriers[id] = new HashSet<(int X, int Y)>(cells);
                peer.UpdateBarrier();
            }
        }
        else OpenIzaroDoor(player, id);
        return moving;
    }

    // An elevator's state change, with its blockage: closed on the client (0x1c6) and on the server's walk map while it moves.
    static byte[] LiftState(Player player, uint id, AreaPopulation.RoomObject lift, byte state)
    {
        bool moving = UpdateLiftBarrier(player, id, lift, state);
        return [.. InstanceEntities.TransitionableUpdate(id, IzaroFights.TransitionableIndex, state), .. InstanceEntities.BlockageUpdate(id, moving)];
    }

    static async Task SendLiftState(Player player, uint id, AreaPopulation.RoomObject lift, byte state, string? log)
    {
        bool moving = UpdateLiftBarrier(player, id, lift, state);
        await BroadcastIzaroRecord(player, id, InstanceEntities.TransitionableUpdate(id, IzaroFights.TransitionableIndex, state), log);
        await BroadcastIzaroRecord(player, id, InstanceEntities.BlockageUpdate(id, moving), null);
    }

    static void OpenIzaroDoor(Player player, uint id)
    {
        foreach (var peer in IzaroClients(player))
        {
            peer.DoorBarriers.Remove(id);
            peer.UpdateBarrier();
        }
    }

    // He walks through his minions (the original, live): the client's Pathfinding reads this stat for its blocker filter
    // (0x141ea3618, as a Quartz Flask's, 13-items.md); without it they stopped his model while the server's walk went on.
    static IReadOnlyList<(uint Key, int Value)>? IzaroPhases =>
        Stat.VirtualPhaseThroughObjects is var phases ? [(phases, 1)] : null;

    // What Izaro says (S→C 0x1c7), from his object or (0) globally.
    static async Task IzaroSays(Player player, uint from, string? line)
    {
        if (line is null) return;
        if (IzaroFights.Speech(from, line) is { } speech) await BroadcastIzaro(player, speech, $"0x01c7 Izaro says {line}");
        else Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's line {line}: not in NPCTextAudio");
    }

    // The room before the arena's speech trigger (server only: IzaroSpeech/BossPrefight): as the player comes into its
    // room he says the trial's prefight line (Izaro<n>_Prefight), once per instance (the original, live).
    const string PrefightSpeech = "Metadata/Terrain/Labyrinth/Objects/IzaroSpeech/BossPrefight";
    static readonly string PrefightSaid = Quests.InstanceFlag("IzaroPrefight");

    static async Task IzaroPrefight(Player player, AreaLayout layout,
        IzaroFights.Trial trial, AreaPopulation.RoomObject speech)
    {
        bool Here() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Layout, layout);
        var room = ServerLevels.For(player.Layout.Id, player.Seed)?.Rooms
            .FirstOrDefault(r => speech.X >= r.X && speech.X < r.X + r.Width && speech.Y >= r.Y && speech.Y < r.Y + r.Height);
        if (room is null) return;
        try
        {
            await AreaDelay(player, 1);
            while (Here())
            {
                (int X, int Y) at;
                at = player.Walk.Position(AreaTime(player));
                if (at.X >= room.X && at.X < room.X + room.Width && at.Y >= room.Y && at.Y < room.Y + room.Height)
                {
                    if (player.Instance.SetState(PrefightSaid))
                        await IzaroSays(player, 0, $"Izaro{Math.Clamp(trial.Number, 1, 3)}_Prefight");
                    return;
                }
                await AreaDelay(player, 0.2);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    // His life's floor in a trial before the last (cannot_drop_below_%_life, S→C 0x1b3; the server's own floor is
    // LifePhaseGate): the boss bar draws UniqueBossFrameImmuneOverlay once his life is at it (3.29.3c: 0x14028f1e0 on each life
    // change, key 0xca8), as the original dims it while he leaves (live). is_hidden_monster (the client's other way to
    // the overlay), cannot_be_damaged, base_cannot_be_damaged and the invisible cannot_be_damaged buff did not change the
    // bar (live 2026-11-08).
    static void IzaroLifeFloor(Player player, uint izaro, IzaroFights.Trial trial)
    {
        if (!trial.Last) global::Game.SetStats(player, izaro, [(Stat.CannotDropBelowPctLife, trial.LeavesAtPercent)]);
    }

    // The Izaros this instance still has: the arena spawns his variety alone, so any monster of it is a leftover from an
    // earlier entry. He is retired rather than forgotten: dead, out of life so no hit lands on the body, with his actions
    // stopped, out of the instance's monsters and origins, and every player in the instance is told he is gone.
    static List<uint> LeftoverIzaro(Player player, IzaroFights.Trial trial)
    {
        var ids = new List<uint>();
        foreach (var (id, monster) in player.Area.Monsters)
        {
            // The Goddess of Justice on his back goes with him, or she would stay attached to a removed parent.
            if (monster.Variety?.Id != trial.Variety && monster.Variety?.Id != IzaroGoddess.Variety) continue;
            monster.Dead = true;
            monster.Life = 0;
            monster.ActionGeneration++;
            monster.NoRewards = true;   // retired, not killed: the fight that owned him is not won (IzaroTrial)
            ids.Add(id);
        }
        foreach (uint id in ids)
        {
            player.Area.Monsters.Remove(id);
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        }
        return ids;
    }

    // His second line at a trial's end (the arena's mechanic's, IzaroFinish…), after the first has played (the original:
    // both, one after the other).
    static async Task IzaroSaysLater(Player player, string? line, Func<bool> here)
    {
        if (line is null) return;
        await AreaDelay(player, IzaroFights.LineSeconds);
        if (!here()) return;
        try { await IzaroSays(player, 0, line); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    static async Task IzaroTrial(Player player, AreaLayout layout,
        IzaroFights.Trial trial, AreaPopulation.RoomObject elevator, uint lift, List<(uint Id, AreaPopulation.RoomObject Door)> doors,
        IzaroArena mechanics)
    {
        string what = $"Izaro's trial {trial.Number} of {trial.Of}";
        var instance = player.Instance;
        Player anchor = player;
        bool Here()
        {
            if (!anchor.Closed && !anchor.LeavingArea && ReferenceEquals(anchor.Layout, layout)
                && ReferenceEquals(anchor.Instance, instance))
                return true;
            if (global::Game.LiveAreaPlayer(anchor, instance) is { } next && ReferenceEquals(next.Layout, layout))
            {
                anchor = next;
                IzaroArenas.AddOrUpdate(anchor, mechanics);
                return true;
            }
            return false;
        }
        try
        {
            // The arena: the placed room the elevator is in (else 60 cells round it).
            var arena = ServerLevels.For(layout.Id, anchor.Seed)?.Rooms
                .FirstOrDefault(r => elevator.X >= r.X && elevator.X < r.X + r.Width && elevator.Y >= r.Y && elevator.Y < r.Y + r.Height);
            bool InArena((int X, int Y) p) => arena is { } r
                ? p.X >= r.X && p.X < r.X + r.Width && p.Y >= r.Y && p.Y < r.Y + r.Height
                : (p.X - elevator.X) * (double)(p.X - elevator.X) + (p.Y - elevator.Y) * (double)(p.Y - elevator.Y) <= 60 * 60;
            // A fight all players abandoned (died, or left the arena) starts over when someone walks in again: the
            // arena must not stay sealed with Izaro in it (the doors opened on a win only).
            while (Here() && await IzaroFight(() => anchor, layout, trial, elevator, lift, doors, mechanics, InArena, Here, what)) { }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!anchor.Closed) Console.WriteLine($"[gateway] {anchor.Connection.Remote} {what} stopped: {ServerLog.Describe(ex)}"); }
        finally
        {
            if (IzaroObjects.TryGetValue(instance, out var shared) && !instance.HasState(IzaroFights.Beaten))
                lock (shared.Sync) shared.TrialStarted = false;
        }
    }

    static bool AnyLiveInIzaroArena(Player anchor, AreaLayout layout, Func<(int X, int Y), bool> inArena)
    {
        foreach (var peer in IzaroClients(anchor))
            if (peer.PlayerLife > 0 && ReferenceEquals(peer.Layout, layout) && inArena(peer.Walk.Position(AreaTime(peer))))
                return true;
        return false;
    }

    // One attempt at the trial, from any live player coming into the arena to its end: true when all players abandoned it
    // and the arena was opened again (IzaroTrial starts over when someone comes back), false when the trial is over.
    static async Task<bool> IzaroFight(Func<Player> getAnchor, AreaLayout layout, IzaroFights.Trial trial, AreaPopulation.RoomObject elevator, uint lift,
        List<(uint Id, AreaPopulation.RoomObject Door)> doors, IzaroArena mechanics, Func<(int X, int Y), bool> InArena,
        Func<bool> Here, string what)
    {
        while (Here())
        {
            var current = getAnchor();
            if (AnyLiveInIzaroArena(current, layout, InArena)) break;
            await AreaDelay(current, 0.2);
        }
        if (!Here()) return false;
        var player = getAnchor();
        if (Monsters.Find(trial.Variety) is not { Supported: true } variety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {what}: {trial.Variety} cannot be created");
            return false;
        }
        byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(layout.Id, player.Seed), 1, 100);
        // An Izaro already up in this instance (a player who died and came back through the corridor, or a second
        // connection into the same instance) is taken down first: one Izaro, one life bar, one set of shutting doors
        // and one death belong to one fight (live 2026-11-11: two of him, both chasing the player).
        // Highest id first: the Goddess on his back was created after him and goes before him, as when he leaves.
        foreach (uint stale in LeftoverIzaro(player, trial).OrderByDescending(i => i))
        {
            ClearIzaroBossBar(player, stale);
            await BroadcastIzaroRemoval(player, stale, $"0x02bd Izaro 0x{stale:x} is gone");
        }
        uint izaro = await SpawnMonster(player, variety, level, MonsterRarity.Unique, elevator.X, elevator.Y,
            placement: MonsterPlacement.Established, lifePercent: trial.StartPercent, ownedLooks: variety.Weapons, extraStats: IzaroPhases,
            movement: IzaroFights.Movement);
        SpawnedMonster? boss;
        boss = player.Area.Monsters.GetValueOrDefault(izaro);
        if (boss is not null)
        {
            (boss.BusyUntil, boss.Aggro, boss.EntranceGrace, boss.ScriptHeld) = (double.PositiveInfinity, false, true, true);
            if (!trial.Last) boss.LifePhases = new([trial.LeavesAtPercent]);
        }
        if (boss is null) return false;
        await SpawnIzaroGoddess(player, mechanics, izaro, level, (elevator.X, elevator.Y));
        byte transitionable = (byte)variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
        // The rise: the elevator's raise and his Emerge (lift_raise_*), both about 10.7 s, with the mechanic's line; the
        // arena's doors shut. No life bar while he rises (the original, live): the boss bar waits for the fight
        // (EntranceGrace holds the AI's), the mini bar over him is hidden.
        IzaroLifeFloor(player, izaro, trial);
        global::Game.SetStats(player, izaro, [(Stat.HideMiniLifeBar, 1)]);
        await SendLiftState(player, lift, elevator, IzaroFights.Raising,
            $"0x02bc Izaro's elevator 0x{lift:x} rises, his life's floor {(trial.Last ? 0 : trial.LeavesAtPercent)}%");
        if (Emerges.SkillId is ushort emerge)
        {
            await BroadcastIzaroRecord(player, izaro,
                InstanceProtocol.ActionStarted(izaro, elevator.X, elevator.Y, elevator.X, elevator.Y, emerge, 0xffff, player.MonsterOrderFlags),
                $"0x01ab Izaro 0x{izaro:x} rises on the elevator{(mechanics.Goddess != 0 ? ", the Goddess of Justice on his back" : "")}");
            await BroadcastIzaroRecord(player, izaro, InstanceProtocol.ActionEnded(izaro), null);
            if (mechanics.Goddess != 0)
            {
                await BroadcastIzaroRecord(player, mechanics.Goddess,
                    InstanceProtocol.ActionStarted(mechanics.Goddess, elevator.X, elevator.Y, elevator.X, elevator.Y, emerge, 0xffff, player.MonsterOrderFlags), null);
                await BroadcastIzaroRecord(player, mechanics.Goddess, InstanceProtocol.ActionEnded(mechanics.Goddess), null);
            }
        }
        await IzaroSays(player, izaro, IzaroFights.StartLine(trial));
        // The arena's mechanic stopped with the attempt the party abandoned; it runs again with this one.
        mechanics.Over = false;
        RiseIzaroMechanics(player, mechanics, izaro, boss, Here);
        foreach (var (id, door) in doors)
        {
            await BroadcastIzaroRecord(player, id, InstanceEntities.TransitionableUpdate(id, IzaroFights.TransitionableIndex, IzaroFights.DoorShut),
                $"0x02bc Izaro's arena door 0x{id:x} at ({door.X}, {door.Y}) shuts");
            await BroadcastIzaroRecord(player, id, InstanceEntities.BlockageUpdate(id, true), null);
            CloseIzaroDoor(player, id, door);
        }
        long riseStart = Stopwatch.GetTimestamp();
        while (Here())
        {
            double remaining = IzaroFights.RiseSeconds - Stopwatch.GetElapsedTime(riseStart).TotalSeconds;
            if (remaining <= 0) break;
            await AreaDelay(getAnchor(), Math.Min(0.25, remaining));
        }
        if (!Here())
        {
            await AbandonIzaroTrial(getAnchor(), trial, elevator, lift, doors, mechanics);
            return false;
        }
        player = getAnchor();
        if (!AnyLiveInIzaroArena(player, layout, InArena))
        {
            await AbandonIzaroTrial(player, trial, elevator, lift, doors, mechanics);
            return true;
        }
        await SendLiftState(player, lift, elevator, IzaroFights.Raised, null);
        await BroadcastIzaroRecord(player, izaro, InstanceEntities.TransitionableUpdate(izaro, transitionable, IzaroFights.Fighting),
            $"0x02bc Izaro 0x{izaro:x} fights");
        global::Game.SetStats(player, izaro, [(Stat.HideMiniLifeBar, 0)]);
        (boss.BusyUntil, boss.Aggro, boss.EntranceGrace, boss.BossBarShown, boss.ScriptHeld) = (AreaTime(player), true, false, true, false);
        foreach (var peer in IzaroClients(player))
        {
            BossBars(peer).Add(izaro);
            await global::Game.Private(peer, () => ShowBossLifeBar(izaro, boss, peer));
        }
        await StartIzaroMechanics(player, mechanics, izaro, boss, Here);
        _ = IzaroSkills.Run(player, izaro, boss, Here);
        // The fight, until he dies (the last trial) or his life reaches the trial's end (the others).
        while (Here())
        {
            player = getAnchor();
            // Every party member died in the arena or left it: this attempt is over and the arena opens again, or it
            // would stay sealed with a fight nobody can reach.
            if (!AnyLiveInIzaroArena(player, layout, InArena))
            {
                await AbandonIzaroTrial(player, trial, elevator, lift, doors, mechanics);
                return true;
            }
            bool dead, retired, leaves = false;
            int action = 0;
            double free = 0;
            dead = boss.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(izaro), boss);
            retired = boss.NoRewards;   // taken down for another entry's fight (LeftoverIzaro)
            if (!dead && boss.LifePhases is { } gate && gate.Begin(boss.Life, boss.MaxLife))
            {
                leaves = true;
                free = boss.BusyUntil;   // the end of his swing, if one is on
                (boss.BusyUntil, boss.Aggro, boss.ScriptHeld) = (double.PositiveInfinity, false, true);
                boss.SwingGeneration = null;
                action = ++boss.ActionGeneration;
            }
            if (dead)
            {
                // Gone some other way: the trial is not won. A retired fight's mechanics stop with it.
                if (retired) { mechanics.Over = true; return false; }
                if (!trial.Last)
                {
                    // Not the last trial and he is gone before his life's end: nothing is won and nothing is carried, and
                    // the doors would stay shut with no fight in the arena. Open it again and start over.
                    await AbandonIzaroTrial(player, trial, elevator, lift, doors, mechanics);
                    return true;
                }
                Console.WriteLine($"[gateway] {player.Connection.Remote} {what}: Izaro 0x{izaro:x} dies");
                string? finish = await EndIzaroMechanics(player, mechanics);
                _ = IzaroGoddessFliesUp(player, mechanics);
                await IzaroSays(player, 0, IzaroFights.EndLine(trial));
                _ = IzaroSaysLater(player, finish, Here);
                await WinIzaroTrial(player, trial, doors);
                return false;
            }
            if (leaves)
            {
                string? finish = await EndIzaroMechanics(player, mechanics);
                _ = IzaroSaysLater(player, finish, Here);
                await IzaroLeaves(player, trial, elevator, lift, doors, izaro, boss, action, free, transitionable, mechanics, Here);
                return false;
            }
            await AreaDelay(player, 0.2);
        }
        await AbandonIzaroTrial(getAnchor(), trial, elevator, lift, doors, mechanics);
        return false;
    }

    // The player died in the arena or left it (a resurrect at the checkpoint puts them back outside): the attempt is over.
    // Izaro is taken down, the arena's mechanic stops where it is (nothing is carried to the run's later trials: the trial
    // was not won) and the elevator goes down and the doors open again, so the player can walk back in and try again.
    static async Task AbandonIzaroTrial(Player player, IzaroFights.Trial trial, AreaPopulation.RoomObject elevator, uint lift,
        List<(uint Id, AreaPopulation.RoomObject Door)> doors, IzaroArena mechanics)
    {
        mechanics.Over = true;
        // She goes before LeftoverIzaro looks for her variety, or she would be removed twice.
        uint goddessId = mechanics.Goddess;
        _ = IzaroGoddessGone(player, mechanics);
        if (goddessId != 0)
            await BroadcastIzaroRemoval(player, goddessId, $"0x02bd the Goddess of Justice 0x{goddessId:x} is gone");
        foreach (uint stale in LeftoverIzaro(player, trial).OrderByDescending(i => i))
        {
            ClearIzaroBossBar(player, stale);
            await BroadcastIzaroRemoval(player, stale, $"0x02bd Izaro 0x{stale:x} is gone");
        }
        if (mechanics.Izaro != 0) ClearIzaroBossBar(player, mechanics.Izaro);
        await ResetIzaroMechanicsOnAbandon(player, mechanics);
        await SendLiftState(player, lift, elevator, IzaroFights.Down, $"0x02bc Izaro's elevator 0x{lift:x} goes down");
        foreach (var (id, door) in doors)
        {
            await BroadcastIzaroRecord(player, id, InstanceEntities.TransitionableUpdate(id, IzaroFights.TransitionableIndex, IzaroFights.DoorOpen),
                $"0x02bc Izaro's arena door 0x{id:x} at ({door.X}, {door.Y}) opens");
            await BroadcastIzaroRecord(player, id, InstanceEntities.BlockageUpdate(id, false), null);
            OpenIzaroDoor(player, id);
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's trial {trial.Number}: the player left the fight, the arena opens again");
    }

    // A trial before the last ends: his line, his swing played out, the walk to the elevator's middle, a stand, then down on
    // the elevator while the doors open; he is gone when it is down.
    static async Task IzaroLeaves(Player player, IzaroFights.Trial trial,
        AreaPopulation.RoomObject elevator, uint lift, List<(uint Id, AreaPopulation.RoomObject Door)> doors, uint izaro, SpawnedMonster boss,
        int action, double free, byte transitionable, IzaroArena mechanics, Func<bool> here)
    {
        Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's trial {trial.Number}: Izaro 0x{izaro:x} at {boss.Life}/{boss.MaxLife} life leaves");
        await IzaroSays(player, izaro, IzaroFights.EndLine(trial));
        double said = AreaTime(player);
        // An order during his swing is lost on the client (live: he stood where he was): wait for its end.
        double swing = Math.Min(free, said + IzaroFights.SwingWaitSeconds) - said;
        if (swing > 0) await AreaDelay(player, swing + 0.1);
        if (!here()) return;
        double arrives = AreaTime(player);
        await BroadcastIzaroRecord(player, izaro, InstanceProtocol.ActionEnded(izaro), null);
        await SendMonsterAction(player, izaro, boss, action, () =>
        {
            double at = AreaTime(player);
            var from = boss.Walk.Position(at);
            boss.Walk.Order(elevator.X, elevator.Y, at);
            arrives = boss.Walk.ArrivesAt;
            return InstanceProtocol.ActionStarted(izaro, from.X, from.Y, elevator.X, elevator.Y, IzaroFights.MoveSkill, player.NextActionSequence(), player.MonsterOrderFlags);
        }, $"0x01ab Izaro 0x{izaro:x} walks to the elevator's middle ({elevator.X}, {elevator.Y})");
        // On the elevator, he stands a moment (and the line plays out) before it lowers.
        double wait = Math.Max(arrives + IzaroFights.StandSeconds, said + IzaroFights.LineSeconds) - AreaTime(player);
        if (wait > 0) await AreaDelay(player, Math.Min(wait, 15));
        if (!here()) return;
        await BroadcastIzaroRecord(player, izaro, InstanceEntities.TransitionableUpdate(izaro, transitionable, IzaroFights.Defeated),
            $"0x02bc Izaro 0x{izaro:x} goes down, the elevator lowers");
        await BroadcastIzaroRecord(player, izaro, InstanceProtocol.AnimationUpdate(izaro, 0, IzaroFights.LowerClip(trial.Weapon), 1), null);
        await SendLiftState(player, lift, elevator, IzaroFights.Lowering, null);
        await WinIzaroTrial(player, trial, doors);
        await AreaDelay(player, IzaroFights.LowerSeconds);
        boss.Dead = true;
        if (ReferenceEquals(player.Area.Monsters.GetValueOrDefault(izaro), boss)) player.Area.Monsters.Remove(izaro);
        uint goddessId = mechanics.Goddess;
        _ = IzaroGoddessGone(player, mechanics);
        if (global::Game.LiveAreaPlayer(player, player.Instance) is null) return;
        await SendLiftState(player, lift, elevator, IzaroFights.Down, null);
        if (goddessId != 0)
            await BroadcastIzaroRemoval(player, goddessId, $"0x02bd the Goddess of Justice 0x{goddessId:x} is gone");
        ClearIzaroBossBar(player, izaro);
        await BroadcastIzaroRemoval(player, izaro, $"0x02bd Izaro 0x{izaro:x} is gone");
    }

    // The trial won: the instance keeps it, the doors open, the ways out show, the run's map loses his icon there, and the
    // last trial sets the tier's flags.
    static async Task WinIzaroTrial(Player player, IzaroFights.Trial trial,
        List<(uint Id, AreaPopulation.RoomObject Door)> doors)
    {
        if (!player.Instance.SetState(IzaroFights.Beaten)) return;
        foreach (var (id, door) in doors)
        {
            await BroadcastIzaroRecord(player, id, InstanceEntities.TransitionableUpdate(id, IzaroFights.TransitionableIndex, IzaroFights.DoorOpen),
                $"0x02bc Izaro's arena door 0x{id:x} at ({door.X}, {door.Y}) opens");
            await BroadcastIzaroRecord(player, id, InstanceEntities.BlockageUpdate(id, false), null);
            OpenIzaroDoor(player, id);
        }
        foreach (var peer in IzaroClients(player))
        {
            await UpdateShownTransitions(peer, "Izaro's trial is won");
            if (peer.Character.Name is { Length: > 0 } character && LabyrinthDay.IzaroBeaten(character, trial.Number) is { } progress)
                await Send(peer, progress, $"0x01cb labyrinth progress: Izaro's trial {trial.Number} won");
            if (trial.Last) await SetQuestFlags(peer, IzaroFights.CompleteFlags(trial.Tier));
        }
        if (trial.Last) await DropTreasureKeys(player);
    }
}
