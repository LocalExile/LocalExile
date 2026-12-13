using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        const int DanaiBlast = 11511, LightningSweep = 11513, Flicker = 11514, ChargedFlicker = 11515;

        async Task DanaiAttack()
        {
            var target = Target();
            var from = Here;
            double distance = Dist(from, target);
            int flicker = State("charged") ? ChargedFlicker : Flicker;
            int effect;
            if (distance is > 0 and <= 45 && Ready(flicker)) effect = flicker;
            else if (distance <= 37 && Ready(LightningSweep)) effect = LightningSweep;
            else if (Ready(DanaiBlast)) effect = DanaiBlast;
            else return;

            var catalog = SkillsFor(p);
            var clip = catalog.MonsterContact(boss.Variety!.Id, SkillCatalog.EffectAnimationName(effect)!, 0);
            if (clip?.FirstEvent("geotrigger") is not { } trigger) return;
            double angle = Math.Atan2(target.Y - from.Y, target.X - from.X);
            var destination = from;

            if (effect is Flicker or ChargedFlicker)
            {
                int offset = GolemData.Skill(catalog, effect, boss.Level).Stats[Stat.TeleportAdditionalDistanceBetweenSelfAndTarget];
                var at = Offset(target, angle, offset);
                int size = LivingCollision.Size(boss);
                bool Floor(int x, int y) => p.Layout.WalkableFor(x, y, size) && !p.Barrier.Contains((x, y));
                var blockers = p.MonsterPlacementBlockers(Id);
                if (CollisionEscape.Clear(at, p.Layout.GridW, p.Layout.GridH, Floor, blockers, size)) destination = at;
                else if (CollisionEscape.Find(at, p.Layout.GridW, p.Layout.GridH, Floor, blockers,
                    maxRadius: 6, moverSize: size) is { } clear) destination = clear;
                else
                {
                    Delay(flicker, .5);
                    return;
                }
            }

            await Start(effect, target);
            int action = boss.ActionGeneration;
            bool Active() => Current && !boss.Dead && boss.ActionGeneration == action;
            if (effect == DanaiBlast)
            {
                // lightning_strike is a burst at the caster. The later
                // geotrigger is a line, not another copy of that burst.
                if (clip.FirstEvent("lightning_strike") is { } strike)
                    After(strike.Ms / 1000d, () => DanaiHit(11518, from, target, action));
                var origin = Offset(from, angle, trigger.Point?.ForwardCells ?? 0);
                After(trigger.Ms / 1000d, () => DanaiHit(11519, origin, Offset(origin, angle, 10), action));
            }
            else if (effect == LightningSweep)
            {
                if (clip.FirstEvent("move") is { } move && clip.FirstEvent("temp_end_move") is { } end)
                {
                    var at = Offset(from, angle, move.Point?.ForwardCells ?? 0);
                    if (p.Layout.WalkableFor(at.X, at.Y, LivingCollision.Size(boss)) && !p.Barrier.Contains(at))
                        After(move.Ms / 1000d, () =>
                        {
                            if (Active()) boss.Walk.Slide(at.X, at.Y, (end.Ms - move.Ms) / 1000d, now);
                            return Task.CompletedTask;
                        });
                }
                After(trigger.Ms / 1000d, async () =>
                {
                    if (!Active()) return;
                    var origin = Here;
                    await DanaiHit(11520, origin, Offset(origin, angle, 10), action);
                    if (Active()) await SweepBolts(origin, angle, action);
                });
            }
            else if (clip.FirstEvent("teleport_in") is { } arrive)
            {
                After(arrive.Ms / 1000d, () =>
                {
                    if (!Active()) return Task.CompletedTask;
                    boss.Walk.Teleport(destination.X, destination.Y, now);
                    return SendWorldRecord(p, Id, InstanceProtocol.Teleport(Id, destination.X, destination.Y,
                        worldZ: InstanceProtocol.FollowTerrainZ), "Nashta flicker", still: Active);
                });
                After(trigger.Ms / 1000d, () => DanaiHit(effect == ChargedFlicker ? 11522 : 11521, destination, target, action));
            }
        }

        async Task DanaiHit(int effect, Cell origin, Cell aim, int action)
        {
            bool Active() => Current && !boss.Dead && boss.ActionGeneration == action;
            if (!Active()) return;
            if (boss.Kit.FirstOrDefault(k => k.Effect == effect)?.Attack is not { } hit) return;
            var catalog = SkillsFor(p);
            var shape = Geometry(catalog, effect);
            var stats = GolemData.Skill(catalog, effect, boss.Level).Stats;
            if (shape.IntOrNull("BuffDefinition") is > 0 and var buff)
                hit = hit with { HitDebuffs = [new((ushort)buff, new Dictionary<uint, int>(), stats[Stat.BaseSkillEffectDuration] / 1000d)] };
            double scale = (1 + SkillArea.RadiusPercent(stats.GetValueOrDefault, hit.Spell) / 100d) * boss.Effects.AreaScaleFactor;
            await SendWorldRecord(p, Id, InstanceProtocol.InstantAction(Id, hit.SkillId, aim.X, aim.Y, origin,
                sequence: boss.Sequence, triggered: true), $"Nashta triggered {effect}", still: Active);
            foreach (var member in Party)
                await ArenaHazards.Hit(member, Id, boss, hit, at => Contains(shape, origin, aim, at, scale),
                    () => Active() && member.Instance == instance);
        }

        async Task SweepBolts(Cell origin, double angle, int action)
        {
            // GeometryTrigger 219 scatters 32 bolts in the 30–60 cell
            // sector beyond the cleave. One pattern is shared by all viewers.
            var catalog = SkillsFor(p);
            var pattern = ClientTables.Table("GeometryTrigger").By("Id")[catalog.BehaviourVariation(11512)].Single();
            int effect = pattern.Int("GrantedEffect");
            if (boss.Kit.FirstOrDefault(k => k.Effect == effect)?.Attack is not { } bolt) return;
            double arc = pattern.Int("__col9") * Math.PI / 180;
            int inner = pattern.Int("__col8"), outer = pattern.Int("__col7");
            var random = new Random(unchecked((int)Id ^ boss.Sequence));
            bool Active() => Current && !boss.Dead && boss.ActionGeneration == action;
            var spots = new Cell[pattern.Int("__col3")];
            for (int i = 0; i < spots.Length && Active(); i++)
            {
                double radius = Math.Sqrt(inner * inner + random.NextDouble() * (outer * outer - inner * inner));
                var at = spots[i] = Offset(origin, angle + (random.NextDouble() - .5) * arc, radius);
                await SendWorldRecord(p, Id, InstanceProtocol.InstantAction(Id, bolt.SkillId, at.X, at.Y, origin,
                    sequence: boss.Sequence, triggered: true), "Nashta sweep bolt", still: Active);
            }
            foreach (var member in Party)
                await ArenaHazards.Hit(member, Id, boss, bolt, at => spots.Any(s => Dist(at, s) <= bolt.Range),
                    () => Active() && member.Instance == instance);
        }
    }
}
