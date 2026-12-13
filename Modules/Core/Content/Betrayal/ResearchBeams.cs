using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string BeamTarget = "Metadata/Monsters/LeagueBetrayal/BetrayalScientistBeamTarget";
    const int ReflectionSkill = 8903; // BetrayalScientistReflectionBeam
    static readonly StateMachineData PylonOff = new([0], 0, ["scientistbeam"]);
    static readonly StateMachineData PylonOn = PylonOff.Set("scientistbeam", 1);

    // This server-only target has Life but no monster variety or Actor. Follow
    // its .ot order and use the room's own Animated override for the pedestal.
    static byte[] PylonBody(PlacedTileObject point)
    {
        var w = new BlobWriter().U8(0).U8(0).Positioned(point.X, point.Y, point.Rotation, blocking: false);
        if (string.IsNullOrEmpty(point.Model)) w.U8(0);
        else w.U8(1).WStr32(point.Model);
        w.Stats([]).U32(0).U32(0).U8(0).U16(0);
        for (int i = 0; i < 3; i++) w.U32(i == 0 ? 1u : 0u).U32(0).U16(0).U32(0).U32(0);
        w.U8(0); // Life flags
        PylonOff.Write(w);
        return w.U8(0).ToArray(); // trailing object task count
    }

    internal sealed record Pylon(uint Id, int X, int Y)
    {
        public uint Beam { get; set; }
    }

    internal sealed record Reflection(uint Scientist, Pylon[] Targets)
    {
        public int Action { get; set; }
        public (int X, int Y) Origin { get; set; }
        public double Ready { get; set; }
        public double? Contact { get; set; }
    }

    internal sealed record Reflectors(Reflection[] Paths)
    {
        internal double CheckAt;
        internal double Duration, Delay;
        internal readonly ConditionalWeakTable<Player, ArenaHazards.Exposure> Exposure = new();
        internal DamagePacket? Damage;

        // A crossing of two legs is still one exposure. The two-cell half-width,
        // nearest-neighbour order and use of the secondary duration per bounce
        // are estimates. Use exactly the endpoints of the active visual segments.
        internal DamagePacket At((int X, int Y) pos, bool minion)
        {
            foreach (var path in Paths)
            {
                var from = path.Origin;
                foreach (var p in path.Targets)
                {
                    if (p.Beam == 0) break;
                    if (ProjectileGeometry.Contact(new(from.X - pos.X, from.Y - pos.Y), new(p.X - pos.X, p.Y - pos.Y), 2) != null)
                        return Damage!;
                    from = (p.X, p.Y);
                }
            }
            return DamagePacket.Empty;
        }
    }

    // 6open_03, 6open_bend_03 and 8open_01 each have two Conduits. Give each
    // reflector to the nearer one in its own room before chaining the targets.
    static async Task<Reflectors?> PlaceReflectors(Player player, List<(uint Id, PlacedTileObject Point)> conduits,
        IReadOnlyList<PlacedTileObject> objects)
    {
        var paths = new List<Reflection>();
        uint Nearest(PlacedTileObject target)
        {
            uint id = 0;
            double best = double.PositiveInfinity;
            foreach (var (agent, point) in conduits)
            {
                if (!ReferenceEquals(point.SourceRoom, target.SourceRoom)) continue;
                double distance = Distance((target.X, target.Y), (point.X, point.Y));
                if (distance < best) (best, id) = (distance, agent);
            }
            return id;
        }
        var groups = objects.Where(o => o.Type == BeamTarget).ToLookup(Nearest);
        foreach (var (agent, point) in conduits)
        {
            var remaining = groups[agent].ToList();
            var path = new List<Pylon>();
            var at = (point.X, point.Y);
            while (remaining.MinBy(p => Distance(at, (p.X, p.Y))) is { } target)
            {
                remaining.Remove(target);
                uint anchor = player.Instance.World.TakeObjectId();
                if (!await SendWorldCreate(player, anchor, () => BetrayalWire.Create(anchor, BeamTarget, PylonBody(target)),
                    "0x02bb Research reflector", wake: true, awaitBirth: false)) continue;
                path.Add(new(anchor, target.X, target.Y));
                at = (target.X, target.Y);
            }
            if (path.Count != 0) paths.Add(new(agent, [.. path]));
        }
        return paths.Count > 0 ? new([.. paths]) : null;
    }

    static async Task<bool> AdvanceBeams(Player player, Live live, double now, bool fighting)
    {
        if (live.Beams is not { } field || fighting && now < field.CheckAt) return false;
        field.CheckAt = now + .1;
        var catalog = SkillsFor(player);
        int level = catalog.MaxLevelAt(ReflectionSkill, live.Run.Level);
        if (field.Damage == null)
        {
            var stats = catalog.EffectStats(ReflectionSkill, level);
            int Get(uint key) => stats.FirstOrDefault(s => s.Item1 == key).Item2;
            double rate = Get(Stat.BaseLightningDamageToDealPerMinute) / 60d;
            field.Damage = DamagePacket.Of(DamageType.Lightning, rate, rate);
            field.Duration = Get(Stat.BaseSkillEffectDuration) / 1000d;
            field.Delay = Get(Stat.BaseSecondarySkillEffectDuration) / 1000d;
        }
        List<Player>? clients = null;
        bool changed = false, active = false;
        foreach (var path in field.Paths)
        {
            var body = player.Area.Monsters.GetValueOrDefault(path.Scientist);
            bool alive = fighting && body is { Dead: false, Life: > 0, Hostile: true };
            if (path.Contact is not double at)
            {
                if (!alive || now < path.Ready || now < body!.BusyUntil || now < body.FlinchUntil
                    || body.ClientSwingAt != null || body.ScriptHeld) continue;
                double speed = MonsterActionFactor(body, now);
                if (speed <= 0) continue;
                var origin = body.Walk.Position(now);
                bool Near(Player p)
                {
                    var cell = p.Walk.Position(now);
                    return p.PlayerLife > 0 && !InGracePeriod(p) && Distance(cell, origin) <= 55
                        && (p.Layout.Sight == null || !ClientPathfinder.LineBelow(origin, cell, p.Layout.Sight, 1));
                }
                clients ??= Clients(player);
                if (!clients.Any(Near) || catalog.MonsterContact(body.Variety!.Id, "SpellBuff", body.Sequence)?.ContactFraction is not double contact)
                    continue;
                double duration = catalog.CastTimeMs(ReflectionSkill) / 1000d / speed;
                path.Origin = origin;
                path.Contact = now + duration * contact;
                path.Ready = now + catalog.CooldownMs(ReflectionSkill, level) / 1000d;
                path.Action = unchecked(++body.ActionGeneration - body.RecipientDeathInvalidations);
                body.Walk.StopAt(now);
                body.SwingGeneration = body.ActionGeneration;
                body.BusyUntil = now + duration;
                await SendWorldRecord(player, path.Scientist, InstanceProtocol.ActorAnimation(path.Scientist,
                    (float)duration, (byte)SkillCatalog.EffectAnimationRow(ReflectionSkill)!), "0x01d1 Research reflection");
                changed = true;
                continue;
            }
            if (!alive || now >= at + field.Duration || path.Targets[0].Beam == 0
                && path.Action != unchecked(body!.ActionGeneration - body.RecipientDeathInvalidations))
            {
                foreach (var target in path.Targets)
                {
                    if (target.Beam == 0) break;
                    await SendWorldRemoval(player, target.Beam, "remove Research beam");
                    await SendWorldRecord(player, target.Id, InstanceEntities.StateMachineUpdate(target.Id, 6, PylonOff),
                        "Research reflector off");
                    target.Beam = 0;
                }
                path.Contact = null;
                changed = true;
                continue;
            }
            var start = path.Origin;
            uint source = path.Scientist;
            foreach (var target in path.Targets)
            {
                if (now < at) break;
                if (target.Beam == 0)
                {
                    var beam = new BeamEffectObject(start.X, start.Y, source, target.X * BeamEffectObject.WorldPerCell,
                        target.Y * BeamEffectObject.WorldPerCell, target.Id, 119); // MiscBeams.BetrayalScientistBeam
                    uint id = player.Instance.World.TakeObjectId();
                    if (!await SendWorldCreate(player, id, () => BetrayalWire.Create(id, BeamEffectObject.TypePath, beam.Blob()),
                        "0x02bb Research reflection beam", wake: true, awaitBirth: false)) break;
                    target.Beam = id;
                    await SendWorldRecord(player, target.Id, InstanceEntities.StateMachineUpdate(target.Id, 6, PylonOn),
                        "Research reflector on");
                    changed = true;
                }
                active = true;
                start = (target.X, target.Y);
                source = target.Id;
                at += field.Delay;
            }
        }
        if (!fighting) live.Beams = null;
        if (!active) field.Exposure.Clear();
        else foreach (var peer in clients ?? Clients(player))
            await ArenaHazards.Ground(peer, field.Exposure.GetOrCreateValue(peer), now, field.At,
                () => ReferenceEquals(peer.Instance, player.Instance) && Current(peer));
        return changed || !fighting;
    }
}
