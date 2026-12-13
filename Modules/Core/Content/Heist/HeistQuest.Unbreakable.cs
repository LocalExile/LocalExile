using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        const int Rifle = 11549, MagneticStorm = 11558;

        async Task Automaton()
        {
            // A reload retires the contact queue, but the actor and its
            // attached effects survive. An idle actor cannot still be charging.
            if (State("magnetic_storm")) await State("magnetic_storm", 0);
            if (Ready(MagneticStorm))
            {
                var origin = Here;
                var target = Target();
                await Start(MagneticStorm, target);
                MagneticContacts(origin, target);
                if (props.Count == 0) return;
                var ring = props.OrderBy(a => Math.Atan2(a.At.Y - origin.Y, a.At.X - origin.X)).ToArray();
                for (int i = 0; i < ring.Length; i++)
                {
                    var (id, at) = ring[i];
                    After(.900 + i * 4.6 / ring.Length, async () =>
                    {
                        await SendWorldRecord(p, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y,
                            origin.X, origin.Y, 0x4000, boss.NextSequence(), 0x0800, Id), "Unbreakable pylon discharge");
                        // mk_pylons.ao cast_01 releases the pylon's own
                        // TriggerBeam, distinct from the boss's slowing cones.
                        const double contact = 1.98116;
                        await Beam(id, at, Id, origin, 373, contact);
                        After(contact, async () =>
                        {
                            await Beam(id, at, Id, origin, 374, .25);
                            await Hit(11565, pos => Line(pos, at, origin) <= 4);
                        });
                    });
                }
                // beam_start, tendrils / tendrils2 and beam_end at 5.979,
                // 6.0–10.0 and 10.458. Do not count both arms at their joint.
                for (int i = 0; i < ring.Length; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + ring.Length / 2) % ring.Length];
                    After(5.979 + i * 4.479 / ring.Length, async () =>
                    {
                        await Beam(Id, origin, a.Id, a.At, 372, .55);
                        await Beam(Id, origin, b.Id, b.At, 372, .55);
                        // GeometryTrigger 223/224 dispatch identical 11562/3
                        // hits. Use the union of the two visible paths once.
                        After(.35, () => Hit(11562, pos => Line(pos, origin, a.At) <= 3
                            || Line(pos, origin, b.At) <= 3, .2));
                    });
                }
            }
            else if (Ready(Rifle))
            {
                var target = Target();
                var origin = Here;
                double angle = Math.Atan2(target.Y - origin.Y, target.X - origin.X);
                await Start(Rifle, target);
                After(.920, async () =>
                {
                    var left = Offset(target, angle + Math.PI / 2, 20);
                    var right = Offset(target, angle - Math.PI / 2, 20);
                    var a = await Summon(8782, left);
                    var b = await Summon(8783, right);
                    if (a == null || b == null) return;
                    var catalog = SkillsFor(p);
                    int emerge = Geometry(catalog, 11554).Int("__col6");
                    double beam = Geometry(catalog, 11552).Int("__col7") / 2d;
                    double zap = Geometry(catalog, 11553).Int("__col7") / 2d;
                    await Blast(11554, left, emerge, .75, a);
                    await Blast(11554, right, emerge, .75, b);
                    After(1.741 - .920, () => Beam(a.ObjectId, left, b.ObjectId, right, 371, 1.1));
                    After(1.798 - .920, async () =>
                    {
                        var endA = Offset(left, angle, 35);
                        var endB = Offset(right, angle, 35);
                        await Slide(a, endA, 1);
                        await Slide(b, endB, 1);
                        await Hit(11552, pos => Line(pos, left, right) <= beam, .75);
                        After(1, async () =>
                        {
                            await Hit(11553, pos => Line(pos, left, endA) <= zap, .75, a);
                            await Hit(11553, pos => Line(pos, right, endB) <= zap, .75, b);
                            await Remove(a.ObjectId);
                            await Remove(b.ObjectId);
                        });
                    });
                });
            }
            else if (Ready(DelayBlast)) await LightningBlast(Target());
        }
    }
}
