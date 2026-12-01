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
        var stats = GolemData.Skill(SkillsFor(p), effect, level).Stats;
        // Geometry data supplies the shape's reach and spread; field interpretation is checked against the native art.
        double radius = SkillArea.Radius(Math.Max(1, geometry.IntOrNull("__col6") ?? 16), stats.GetValueOrDefault, true);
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
            if (!state.Started)
            {
                body.Walk.SetSpeed(40, now);
                var far = p.Layout.Near((aim.X + (aim.X - here.X) * 3, aim.Y + (aim.Y - here.Y) * 3));
                body.Walk.Order(far.X, far.Y, now);
                await SendWorldRecord(p, state.Id, InstanceProtocol.ActionStarted(state.Id, here.X, here.Y, far.X, far.Y,
                    0x2909, body.NextSequence(), p.MonsterOrderFlags), "Ultimatum blade flight");
            }
            var attack = DaemonAttack(p, config, live.Level, body.Kit[0].Attack.SkillId) with
                { CorruptedBlood = new(1, 5, 0, 66) };
            var shape = DaemonGeometry(p, config, live.Level);
            var previous = state.Started ? body.Walk.Position(Math.Max(0, now - .5)) : here;
            bool Swept((int X, int Y) at)
            {
                double dx = here.X - previous.X, dy = here.Y - previous.Y;
                double length = dx * dx + dy * dy;
                double t = length > 0 ? Math.Clamp(((at.X - previous.X) * dx + (at.Y - previous.Y) * dy) / length, 0, 1) : 0;
                double x = at.X - previous.X - t * dx, y = at.Y - previous.Y - t * dy;
                return x * x + y * y <= shape.Radius * shape.Radius;
            }
            foreach (var peer in Challengers(p, live))
                await ArenaHazards.Hit(peer, state.Id, body, attack, Swept,
                    () => !stopped && live.Run.Current == UltimatumRun.Stage.Fighting && !body.Dead);
            if (config.Rank == 4)
            {
                int patches = Math.Max(1, (int)Math.Ceiling(Distance(previous, here) / 7));
                for (int n = 1; n <= patches; n++)
                    await LeaveBladeBlood(p, live, state, body,
                        ((int)(previous.X + (here.X - previous.X) * n / (double)patches),
                         (int)(previous.Y + (here.Y - previous.Y) * n / (double)patches)), now);
            }
            live.Daemons[index] = state with { Started = true, Next = now + .5 };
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
        _ = MonsterSwing(target, state.Id, body, generation, use: native);
        double delay = config.Kind == UltimatumTables.DaemonKind.Frost ? config.Rank == 1 ? .5 : .25
            : config.Rank == 4 ? .5 : 1;
        live.DaemonCasts.Add(new(state.Id, state.Hash, generation, now + delay, here.X, here.Y, aim.X, aim.Y));
        live.Daemons[index] = state with { Started = true, Next = body.BusyUntil + .5,
            Until = config.Kind == UltimatumTables.DaemonKind.Frost ? now + delay + .2 : state.Until };
    }

    static MonsterAttack DaemonAttack(Player p, UltimatumTables.DaemonConfig config, byte level, ushort skill)
    {
        int effect = config.Variety.GrantedEffects![0];
        var stats = GolemData.Skill(SkillsFor(p), effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        return BossKits.AttackFor(p, config.Variety, level, effect, skill) with
        { NoContact = false, Effect = effect, Ailments = IncomingAilmentSettings(Get) };
    }

    async Task TickDaemonCasts(Player p, Live live, double now)
    {
        foreach (var cast in live.DaemonCasts.Where(c => c.At <= now).ToArray())
        {
            live.DaemonCasts.Remove(cast);
            if (!p.Area.Monsters.TryGetValue(cast.Source, out var body) || body.Dead || body.ActionGeneration != cast.Generation
                || UltimatumTables.Daemon(cast.Hash) is not { } config) continue;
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
            if (config.Kind == UltimatumTables.DaemonKind.Frost) await DaemonCharge(p, body, cast.Source, 2);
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

    async Task LeaveBladeBlood(Player p, Live live, Daemon state, SpawnedMonster source, (int X, int Y) at, double now)
    {
        if (GroundKindOf("Blood") is not { } kind || live.BladeBlood.Count >= 256) return;
        var native = GolemData.Skill(SkillsFor(p), source.Variety!.GrantedEffects![1], live.Level).Stats;
        double radius = SkillArea.Radius((int)Math.Ceiling(kind.ArtCells), native.GetValueOrDefault, true);
        double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        uint art = p.TakeObjectId();
        await SendWorldCreate(p, art, () => InstanceEntities.CreateObject(art, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
            new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds)
                { Team = 1, Scale = (float)(radius / Math.Max(.1, kind.ArtCells)) }.Blob()), "Ultimatum blade blood ground",
            afterCreation: () => [InstanceProtocol.EnterWakeZone(art)]);
        live.BladeBlood.Add(new(art, at.X, at.Y, radius, now + seconds,
            native.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute) / 60d));
    }

    public sealed record BladeGround(uint Art, int X, int Y, double Radius, double Until, double PhysicalPerSecond);
}
