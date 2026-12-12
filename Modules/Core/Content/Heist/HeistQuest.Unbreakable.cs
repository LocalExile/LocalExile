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
            if (Ready(MagneticStorm))
            {
                await Start(MagneticStorm, Here);
                // rotating_projectiles_01 emits contact pairs at 100ms intervals.
                // Advance the opposite arms together and cap damage per turn.
                After(.900, () => State("magnetic_storm", 1));
                After(5.503, () => State("magnetic_storm", 0));
                if (props.Count == 0) return;
                var origin = Here;
                var ring = props.OrderBy(a => Math.Atan2(a.At.Y - origin.Y, a.At.X - origin.X)).ToArray();
                for (int i = 0; i < ring.Length; i++)
                {
                    var (id, at) = ring[i];
                    After(.900 + i * 4.6 / ring.Length, async () =>
                    {
                        await SendWorldRecord(p, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y,
                            origin.X, origin.Y, 0x4000, boss.NextSequence(), 0x0800, Id), "Unbreakable pylon discharge");
                        await Beam(id, at, Id, origin, 373, .9);
                        After(.9, async () =>
                        {
                            await Beam(id, at, Id, origin, 374, .25);
                            await Hit(11559, pos => Line(pos, at, origin) <= 4, .2);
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
                        After(.35, () => Hit(11562, pos => Line(pos, a.At, b.At) <= 3, .2));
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
                    After(1.741 - .920, () => Beam(a.ObjectId, left, b.ObjectId, right, 371, 1.1));
                    After(1.798 - .920, async () =>
                    {
                        var endA = Offset(left, angle, 35);
                        var endB = Offset(right, angle, 35);
                        await Slide(a, endA, 1);
                        await Slide(b, endB, 1);
                        await Hit(11552, pos => Line(pos, left, right) <= 4, .2);
                        After(1, async () =>
                        {
                            await Blast(11553, endA, 8, .2, a);
                            await Blast(11553, endB, 8, .2, b);
                            await Remove(a.ObjectId);
                            await Remove(b.ObjectId);
                        });
                    });
                });
            }
        }
    }
}
