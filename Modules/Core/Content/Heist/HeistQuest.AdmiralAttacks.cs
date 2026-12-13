using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        const int Dash = 11577, Thrust = 11579, Mortars = 11581;
        int? dashOffset;

        // DashToTarget moves the actor on the client. Slide only its server
        // estimate between the clip events, without a second movement order.
        async Task DashThrust(Cell target)
        {
            var from = Here;
            var catalog = SkillsFor(p);
            double distance = Dist(from, target);
            dashOffset ??= GolemData.Skill(catalog, Dash, boss.Level).Stats.GetValueOrDefault(Stat.WalkEmergeExtraDistance);
            double travel = distance + dashOffset.Value;
            if (travel <= 0 || boss.Kit.FirstOrDefault(k => k.Effect == Dash)?.Attack is not { } dash
                || distance > dash.Range) return;
            double angle = Math.Atan2(target.Y - from.Y, target.X - from.X);
            var to = Offset(from, angle, travel);
            if (!p.Layout.WalkableFor(to.X, to.Y, 1) || p.Barrier.Contains(to)) return;
            var clip = catalog.MonsterContact(boss.Variety!.Id, SkillCatalog.EffectAnimationName(Dash)!, 0);
            if (clip?.FirstEvent("leave_ground") is not { } leave || clip.FirstEvent("geotrigger") is not { } land
                || land.Ms <= leave.Ms || catalog.MonsterProjectile(Mortars) is not { } mortar
                || boss.Kit.FirstOrDefault(k => k.Effect == Thrust)?.Attack is not { } thrust
                || boss.Kit.FirstOrDefault(k => k.Effect == Mortars)?.Attack is not { } payload) return;
            var actor = boss;
            var started = Start(Dash, target);
            int action = actor.ActionGeneration;
            ushort sequence = actor.Sequence;
            await started;
            bool Active() => Current && boss == actor && !actor.Dead && actor.ActionGeneration == action;
            if (!Active()) return;
            After(leave.Ms / 1000d, () =>
            {
                if (Active()) boss.Walk.Slide(to.X, to.Y, (land.Ms - leave.Ms) / 1000d, now);
                return Task.CompletedTask;
            });

            // dash_stab_01 has four pairs of "mortars", each with its own
            // direction. Treat the two contacts as the pair, not two volleys.
            var row = ClientTables.Table("MonsterMortar").By("Id")[catalog.BehaviourVariation(Mortars)].Single();
            var stats = GolemData.Skill(catalog, Mortars, boss.Level).Stats;
            var shot = mortar with
            {
                Count = 1,
                AreaRadius = SkillArea.Radius(row.Int("__col10"), stats.GetValueOrDefault, true) * boss.Effects.AreaScaleFactor,
                LandingArt = ClientTables.Table("MiscAnimated")[row.Int("ImpactAnimation")].Text("AOFile"),
            };
            int index = 0;
            foreach (var e in clip.Events)
            {
                if (e.Name != "mortars" || e.Point is not { } point) continue;
                var offset = point.Scaled(boss.Variety.ModelScale);
                var origin = Offset(from, angle, travel * (e.Ms - leave.Ms) / (land.Ms - leave.Ms));
                var aim = Offset(Offset(origin, angle, offset.ForwardCells), angle + Math.PI / 2, offset.X / WorldUnits.PerCell);
                var cell = ProjectileSession.Vector(origin);
                var end = MonsterMortarTarget(cell, cell, ProjectileSession.Vector(aim), mortar.MinimumRange,
                    mortar.SpreadRadius, sequence, Id, index++);
                var hit = payload with
                {
                    Projectile = shot,
                    Release = new(clip.Animation, e.Fraction(clip.LengthMs), offset, false),
                };
                After(e.Ms / 1000d, () =>
                {
                    if (!Active()) return Task.CompletedTask;
                    var runner = p.PlayerLife > 0 ? p : Party.FirstOrDefault(m =>
                        m.Instance == instance && m.PlayerLife > 0 && !m.LeavingArea && !m.Closed);
                    if (runner != null)
                        LaunchMonsterProjectile(runner, Id, boss, hit, shot, action, ((int)end.X, (int)end.Y),
                            sequence: sequence, releasedFrom: origin);
                    return Task.CompletedTask;
                });
            }

            After(land.Ms / 1000d, async () =>
            {
                if (!Active()) return;
                boss.Walk.Teleport(to.X, to.Y, now);
                var origin = Offset(to, angle, land.Point?.ForwardCells ?? 0);
                var aim = Offset(origin, angle, distance);
                await SendWorldRecord(p, Id, InstanceProtocol.InstantAction(Id, thrust.SkillId, aim.X, aim.Y, origin,
                    sequence: sequence, triggered: true), "Darnaw dash thrust", still: Active);
                var shape = Geometry(catalog, Thrust);
                var stats = GolemData.Skill(catalog, Thrust, boss.Level).Stats;
                double scale = (1 + SkillArea.RadiusPercent(stats.GetValueOrDefault, false) / 100d) * boss.Effects.AreaScaleFactor;
                foreach (var member in Party)
                    await ArenaHazards.Hit(member, Id, boss, thrust, at => Contains(shape, origin, aim, at, scale),
                        () => Active() && member.Instance == instance);
            });
        }
    }
}
