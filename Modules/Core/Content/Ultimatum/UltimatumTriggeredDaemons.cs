using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    public sealed record DaemonCast(uint Source, ushort Hash, int Generation, double At, int X, int Y, int AimX, int AimY);

    static double DaemonInterval(Player p, UltimatumTables.DaemonConfig config, byte level)
    {
        if (config.Interval > 0) return config.Interval;
        if (config.Kind is not (UltimatumTables.DaemonKind.Frost or UltimatumTables.DaemonKind.Saw)) return 0;
        int effectLevel = SkillsFor(p).MonsterEffectLevel(config.EmitterEffect, level);
        double native = SkillsFor(p).CooldownMs(config.EmitterEffect, effectLevel) / 1000d;
        return native > 0 ? native : config.Rank == 1 ? 4 : 2;
    }

    static (double Radius, double Angle) DaemonGeometry(Player p, UltimatumTables.DaemonConfig config, byte level)
    {
        int effect = config.Variety.GrantedEffects![0];
        int behaviour = ClientTables.Table("GrantedEffects")[effect].Int("SkillID");
        var geometry = ClientTables.Table("GeometryAttack").FirstOrDefault(r => r.Int("Id") == behaviour);
        // Geometry data supplies the shape's reach and spread; field interpretation is checked against the native art.
        double radius = SawBlades.Radius(p, config.Variety, level);
        return (radius, config.Kind == UltimatumTables.DaemonKind.Flame ? Math.Max(1, geometry.IntOrNull("__col23") ?? 30) : 180);
    }

    async Task TickTriggeredDaemon(Player p, Live live, int index, Daemon state,
        UltimatumTables.DaemonConfig config, SpawnedMonster body, double now)
    {
        if (now < state.Next) return;
        var here = body.Walk.Position(now);
        var target = Challengers(p, live).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer))
            .MinBy(peer => Distance(here, peer.Walk.Position(now)));
        if (target is null) return;
        var aim = target.Walk.Position(now);
        double distance = Distance(here, aim);
        if (config.Kind == UltimatumTables.DaemonKind.Saw)
        {
            if (!state.Started) await SawBlades.Launch(p, state.Id, body, here, aim, now, "Ultimatum blade flight");
            var previous = await SawBlades.Sweep(p, state.Id, body, config.Variety, live.Level, 66, state.Started, here, now,
                Challengers(p, live), () => !stopped && live.Run.Current == UltimatumRun.Stage.Fighting && !body.Dead, ModifierDamageFactor(p));
            if (config.Rank == 4)
                await SawBlades.Trail(p, body, live.Level, live.BladeBlood, previous, here, now, "Ultimatum blade blood ground",
                    null, null, live.Checkpoint);
            lock (live.Checkpoint) live.Daemons[index] = state with { Started = true, Next = now + .5 };
            return;
        }
        if (config.Kind == UltimatumTables.DaemonKind.Frost && state.Started) return;
        if (distance > 12)
        {
            if (config.Kind == UltimatumTables.DaemonKind.Flame && config.Rank >= 3 && now >= body.Walk.ArrivesAt)
            {
                body.Walk.Order(aim.X, aim.Y, now);
                await SendWorldRecord(p, state.Id, InstanceProtocol.ActionStarted(state.Id, here.X, here.Y, aim.X, aim.Y,
                    0x2909, body.NextSequence(), p.MonsterOrderFlags), "Ultimatum skull pursues challenger");
            }
            return;
        }
        var native = body.Kit[0].Attack;
        int generation = ++body.ActionGeneration;
        body.Walk.StopAt(now); body.BusyUntil = now + native.Seconds;
        if (config.Kind == UltimatumTables.DaemonKind.Frost) await DaemonCharge(p, body, state.Id, 1);
        else _ = MonsterSwing(target, state.Id, body, generation, use: native);
        double delay = config.Kind == UltimatumTables.DaemonKind.Frost ? config.Rank == 1 ? .5 : .25
            : config.Rank == 4 ? .5 : 1;
        lock (live.Checkpoint)
        {
            live.DaemonCasts.Add(new(state.Id, state.Hash, generation, now + delay, here.X, here.Y, aim.X, aim.Y));
            live.Daemons[index] = state with { Started = true, Next = body.BusyUntil + .5,
                Until = config.Kind == UltimatumTables.DaemonKind.Frost ? now + delay + .2 : state.Until };
        }
    }

    static MonsterAttack DaemonAttack(Player p, UltimatumTables.DaemonConfig config, byte level, ushort skill)
    {
        return ModifierAttack(p, SawBlades.Attack(p, config.Variety, level, skill));
    }

    async Task TickDaemonCasts(Player p, Live live, double now)
    {
        foreach (var cast in live.DaemonCasts.Where(c => c.At <= now).ToArray())
        {
            lock (live.Checkpoint) live.DaemonCasts.Remove(cast);
            if (!p.Area.Monsters.TryGetValue(cast.Source, out var body) || body.Dead || body.ActionGeneration != cast.Generation
                || UltimatumTables.Daemon(cast.Hash) is not { } config) continue;
            // FrostInfectionDaemon.act plays explode_01 with an immediate contact.
            // Its charge is the warning. Only play the blast on release.
            if (config.Kind == UltimatumTables.DaemonKind.Frost)
            {
                await DaemonCharge(p, body, cast.Source, 2);
                _ = MonsterSwing(p, cast.Source, body, cast.Generation, use: body.Kit[0].Attack);
            }
            var shape = DaemonGeometry(p, config, live.Level);
            var attack = DaemonAttack(p, config, live.Level, body.Kit[0].Attack.SkillId);
            bool Inside((int X, int Y) at)
            {
                double dx = at.X - cast.X, dy = at.Y - cast.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length > shape.Radius) return false;
                if (config.Kind != UltimatumTables.DaemonKind.Flame || length == 0) return true;
                double ax = cast.AimX - cast.X, ay = cast.AimY - cast.Y, direction = Math.Sqrt(ax * ax + ay * ay);
                return direction == 0 || (ax * dx + ay * dy) / (direction * length) >= Math.Cos(Math.Min(180, shape.Angle) * Math.PI / 180);
            }
            foreach (var peer in Challengers(p, live))
                await ArenaHazards.Hit(peer, cast.Source, body, attack, Inside,
                    () => !stopped && live.Run.Current == UltimatumRun.Stage.Fighting && !body.Dead);
        }
    }

    static Task DaemonCharge(Player p, SpawnedMonster body, uint id, int value)
    {
        if (body.States is not { } states || body.Variety is not { } variety) return Task.CompletedTask;
        int component = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (component < 0) return Task.CompletedTask;
        body.States = states.Set("charged", value);
        return SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, (byte)component, body.States), "Ultimatum pustule charge");
    }
}
