using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        const int Artillery = 11589, Geysers = 11590, Wave = 11592;

        async Task Admiral()
        {
            var target = Target();
            int effect = Ready(Artillery) ? Artillery : Ready(Geysers) ? Geysers : Ready(Wave) ? Wave : 0;
            if (effect == 0)
            {
                if (Ready(Dash) && Dist(Here, target) > 12) await DashThrust(target);
                else await AdmiralDodge(target);
                return;
            }

            var catalog = SkillsFor(p);
            var clip = catalog.MonsterContact(boss.Variety!.Id, SkillCatalog.EffectAnimationName(effect)!, 0);
            if (clip?.FirstEvent("contact") is not { } contact) return;
            var actor = boss;
            var started = Start(effect, target);
            int action = actor.ActionGeneration;
            await started;
            // Interruptions cancel the cast. A released hazard outlives the
            // casting action and is owned by the encounter until cleanup.
            if (effect == Wave && clip.FirstEvent("sheathe") is { } hide && clip.FirstEvent("unsheathe") is { } show)
            {
                After(hide.Ms / 1000d, () => actor.ActionGeneration == action ? State("sword_drawn", 0) : Task.CompletedTask);
                After(show.Ms / 1000d, () => State("sword_drawn", 1));
            }
            After(contact.Ms / 1000d, async () =>
            {
                if (boss != actor || actor.ActionGeneration != action || actor.Dead) return;
                if (effect == Artillery) await CannonBarrage(target);
                else if (effect == Geysers) GeyserField();
                else if (clip.FirstEvent("move_daemons") is { } move)
                    await TidalWave(target, (move.Ms - contact.Ms) / 1000d);
            });
        }

        async Task TidalWave(Cell target, double delay)
        {
            const int damage = 11594;
            var catalog = SkillsFor(p);
            var move = ClientTables.Table("MoveDaemon").By("__col0")[catalog.BehaviourVariation(Wave)].Single();
            double angle = Math.Atan2(target.Y - Here.Y, target.X - Here.X);
            // MoveDaemon 67: one wave. Interpret the columns as forward
            // offset, run length and speed, in cells and cells/second.
            var from = Offset(Here, angle, move.Int("__col8"));
            int travel = move.Int("__col3");
            double seconds = (double)travel / move.Int("__col2");
            var to = Offset(from, angle, travel);
            if (await Summon(move.Int("MonsterVarietiesKeys"), from) is not { } wave) return;
            uint id = wave.ObjectId;
            await SendWorldRecord(p, id, InstanceProtocol.Orientation(id, MathF.Atan2(to.X - from.X, from.Y - to.Y)),
                "Darnaw tidal wave facing");
            await SendWorldRecord(p, id, InstanceProtocol.ActorAnimation(id, 1.5f, 43), "Darnaw tidal wave emerges");
            After(delay, () => Slide(wave, to, seconds));

            var shape = Geometry(catalog, damage);
            var hit = AdmiralHit(wave, damage);
            // wave.ao: six geotriggers 325 model units behind the crest
            // in start (1.5s), then the same six on each idle loop (1s).
            // Hit only the newly swept portion of the rectangle on each pass.
            double front = double.NegativeInfinity;
            for (double start = 0; start < delay + seconds; start += start == 0 ? 1.5 : 1)
            for (int i = 1; i <= 6; i++)
            {
                double t = start + (i == 1 ? .150846 : .15 * i);
                if (t > delay + seconds) break;
                double offset = Math.Max(0, t - delay) * travel / seconds - 325 / WorldUnits.PerCell;
                double edge = offset + shape.Int("__col6"), previous = front;
                if (edge <= previous) continue;
                front = edge;
                double cos = Math.Cos(angle), sin = Math.Sin(angle);
                double half = shape.Int("__col7") / 2d;
                After(t, () => hit(at =>
                {
                    double x = at.X - from.X, y = at.Y - from.Y;
                    double along = x * cos + y * sin;
                    return along >= offset && along > previous && along <= edge && Math.Abs(y * cos - x * sin) <= half;
                }));
            }
            After(delay + seconds, async () =>
            {
                await SendWorldRecord(p, id, InstanceProtocol.ActorAnimation(id, 1.5f, 6), "Darnaw tidal wave ends");
                After(1.5, () => Remove(id));
            });
        }
    }
}
