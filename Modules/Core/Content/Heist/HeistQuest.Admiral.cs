using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        const int Artillery = 11589, Geysers = 11590, Wave = 11592;

        // The three Admiral actions have separate 25s cooldowns. Spread their
        // first uses across that interval. Contacts are the AdmiralDarnaw.act
        // clips summon_cannon_01, geyser_01 and waves_epic_01, in seconds.
        async Task Admiral()
        {
            var target = Target();
            if (Ready(Artillery))
            {
                await Start(Artillery, target);
                After(2.009, async () =>
                {
                    for (int i = 0; i < props.Count; i++)
                    {
                        var cannon = props[i];
                        var at = i == 0 ? target : Offset(target, Math.Tau * i / (props.Count - 1), 24);
                        await Cannon(cannon.Id, p.Layout.Near(at));
                    }
                });
            }
            else if (Ready(Geysers))
            {
                await Start(Geysers, target);
                After(2.856, async () =>
                {
                    foreach (var member in Party)
                        if (!member.Closed && !member.LeavingArea && member.Instance == instance && member.PlayerLife > 0)
                            await Geyser(member.Walk.Position(now));
                });
            }
            else if (Ready(Wave))
            {
                await Start(Wave, target);
                After(.399, () => State("sword_drawn", 0));
                After(1.318, async () =>
                {
                    if (await Summon(8792, Here) is not { } wave) return;
                    await SendWorldRecord(p, wave.ObjectId, InstanceProtocol.ActorAnimation(wave.ObjectId, 1.5f, 43),
                        "Darnaw tidal wave emerges");
                    After(2.671 - 1.318, () => Surge(wave, target));
                });
                After(4.499, () => State("sword_drawn", 1));
            }
        }

        async Task Cannon(uint id, Cell at)
        {
            var cannon = new StateMachineData([0, 0], 0, ["cannon_fire_mode", "fire_cannon"]).Set("cannon_fire_mode", 1);
            await Change(id, cannon.Set("fire_cannon", 1));
            await Animate(id, 0);
            var marker = new StateMachineData([0], 0, ["despawn"]);
            uint warning = await Object("AdmiralDarnawCannoballMarker", at, marker);
            if (warning == 0) return;
            await Animate(warning, 0);
            After(1, async () =>
            {
                await Animate(warning, 2);
                await Change(id, cannon.Set("fire_cannon", 0));
                await Animate(id, 1);
            });
            After(Cast(11598), async () =>
            {
                await Change(warning, marker.Set("despawn", 1));
                await Animate(warning, 1);
                await Blast(11602, at, 11, .75);
                After(1, () => Remove(warning));
            });
        }

        async Task Geyser(Cell at)
        {
            var state = new StateMachineData([0, 0], 0, ["despawn", "appear"]);
            uint id = await Object("AdmiralDarnawGeyser", at, state);
            if (id == 0) return;
            await Animate(id, 2);
            After(1, async () =>
            {
                await Change(id, state.Set("appear", 1));
                await Animate(id, 1);
                await Blast(11604, at, 10, .5);
            });
            After(2, async () =>
            {
                await Change(id, state.Set("despawn", 1));
                await Animate(id, 0);
            });
            After(3, () => Remove(id));
        }

        async Task Surge(SpawnedMonster wave, Cell target)
        {
            var from = wave.Walk.Position(now);
            var to = p.Layout.Near(Offset(from, Math.Atan2(target.Y - from.Y, target.X - from.X), 96));
            double duration = Cast(Wave) - 2.671;
            await Slide(wave, to, duration);
            // The wave's geotrigger contacts are 150ms apart. A swept strip
            // covers the intervening cells without hitting stationary players
            // repeatedly as successive strips pass.
            for (double t = .15; t < duration + .15; t += .15)
            {
                double start = (t - .15) / duration, end = Math.Min(t / duration, 1);
                After(t, () => Hit(11594, pos =>
                {
                    double x = to.X - from.X, y = to.Y - from.Y;
                    double u = ((pos.X - from.X) * x + (pos.Y - from.Y) * y) / Math.Max(1, x * x + y * y);
                    return u >= start && u < end && Line(pos, from, to) <= 15;
                }, .25, wave));
            }
            After(duration + .15, () => Remove(wave.ObjectId));
        }
    }
}
