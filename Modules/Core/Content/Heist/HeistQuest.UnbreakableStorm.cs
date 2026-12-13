using GameServer.Core;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        // Each pair of rotating_projectiles_01 magnetic_storm events is
        // a pair of 30° cones. Count entry into the sweep, not every frame
        // within it. BuffDefinitions owns the ten-stack limit and expiry.
        void MagneticContacts(Cell origin, Cell target)
        {
            const int field = 11559;
            var catalog = SkillsFor(p);
            var clip = catalog.MonsterContact(boss.Variety!.Id, "SpellAreaOfEffectLightning", 0);
            if (clip?.FirstEvent("start_magnetic_storm") is not { } start
                || clip.FirstEvent("end_magnetic_storm") is not { } end) return;
            After(start.Ms / 1000d, () => State("magnetic_storm", 1));
            After(end.Ms / 1000d, () => State("magnetic_storm", 0));

            var shape = Geometry(catalog, field);
            var stats = GolemData.Skill(catalog, field, boss.Level).Stats;
            var slow = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = shape.Ints("BuffValues").Single() };
            var attack = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, boss.Variety, boss.Level, field, 0x4000)) with
            {
                Effect = field,
                Debuffs = [new((ushort)shape.Int("BuffDefinition"), slow, stats[Stat.BaseSkillEffectDuration] / 1000d)],
            };
            double facing = Math.Atan2(target.Y - origin.Y, target.X - origin.X);
            double reach = shape.Int("__col6") * boss.Effects.AreaScaleFactor;
            double cosine = Math.Cos(shape.Int("__col23") * Math.PI / 360);
            var actor = boss;
            int action = actor.ActionGeneration;
            (double X, double Y) Direction(ContactPoint point)
            {
                double angle = facing + Math.Atan2(point.X, -point.Y);
                return (Math.Cos(angle), Math.Sin(angle));
            }
            Func<Cell, bool>? previous = null;
            foreach (var pair in clip.Events.Where(e => e.Name == "magnetic_storm").Chunk(2))
            {
                if (pair is not [{ Point: { } a }, { Point: { } b }]) continue;
                var left = Direction(a);
                var right = Direction(b);
                bool Inside(Cell at)
                {
                    double d = Dist(origin, at);
                    if (d > reach) return false;
                    double x = at.X - origin.X, y = at.Y - origin.Y;
                    return x * left.X + y * left.Y >= d * cosine || x * right.X + y * right.Y >= d * cosine;
                }
                var prior = previous;
                previous = Inside;
                After(pair[0].Ms / 1000d, async () =>
                {
                    bool Entered(Cell at) => Inside(at) && prior?.Invoke(at) != true;
                    foreach (var member in Party)
                        await ArenaHazards.Hit(member, Id, actor, attack, Entered,
                            () => Current && boss == actor && !actor.Dead && actor.ActionGeneration == action
                                && member.Instance == instance, .2);
                });
            }
        }
    }
}
