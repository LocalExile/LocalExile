using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        async Task BloodAttacks(int phase)
        {
            var target = Target();
            if (Ready(Leap) && await BloodLeap(phase == 3, target)) return;
            if (Ready(MortarCast)) await BloodVolley(phase, target, MortarCast);
            else if (Ready(Barrage)) await BloodVolley(phase, target, Barrage);
        }

        async Task<bool> BloodLeap(bool enraged, Cell target)
        {
            var from = Here;
            double distance = Dist(from, target);
            if (distance <= 12 || distance > 45) return false;
            var catalog = SkillsFor(p);
            var offset = GolemData.Skill(catalog, Leap, boss.Level).Stats.GetValueOrDefault(Stat.WalkEmergeExtraDistance);
            if (distance + offset <= 0) return false;
            var to = Offset(from, Math.Atan2(target.Y - from.Y, target.X - from.X), distance + offset);
            if (!p.Layout.WalkableFor(to.X, to.Y, 1) || p.Barrier.Contains(to)) return false;
            // FreidrichTarollo.ao shares the two movement events between
            // leapslam_01 and enraged_leapslam_01. Only the latter has smash
            // at 1.30548 s, absent from monster_stance_clips (no contact key).
            var clip = catalog.MonsterContact(boss.Variety!.Id, "Teleport", 0);
            if (clip?.FirstEvent("leave_ground") is not { } leave || clip.FirstEvent("hit_ground") is not { } land
                || clip.FirstEvent("swing") is not { } swing) return false;
            int radius = ClientTables.Table("EffectDrivenSkill").By("__col0")[catalog.BehaviourVariation(LeapImpact)].Single().Int("__col18");
            var start = Start(Leap, target);
            OnCast(leave.Ms / 1000d, () =>
            {
                boss.Walk.Slide(to.X, to.Y, (land.Ms - leave.Ms) / 1000d, now);
                return Task.CompletedTask;
            });
            OnCast(land.Ms / 1000d, () =>
            {
                boss.Walk.Teleport(to.X, to.Y, now);
                return Impact(LeapImpact, at => Dist(at, to) <= radius * boss.Effects.AreaScaleFactor);
            });
            var effect = enraged ? LeapSmash : LeapSwing;
            var shape = Geometry(catalog, effect);
            OnCast(enraged ? 1.30548 : swing.Ms / 1000d, () => Impact(effect, at => Contains(shape, to, target, at, boss.Effects.AreaScaleFactor)));
            await start;
            return true;

            async Task Impact(int child, Func<Cell, bool> inside)
            {
                if (boss.Kit.FirstOrDefault(k => k.Effect == child)?.Attack is not { } hit) return;
                await SendWorldRecord(p, Id, InstanceProtocol.InstantAction(Id, hit.SkillId, target.X, target.Y,
                    to, sequence: boss.Sequence, triggered: true), "Heist Tarollo leap");
                foreach (var member in Party)
                    await ArenaHazards.Hit(member, Id, boss, hit, inside, () => Current && !boss.Dead && member.Instance == instance);
            }
        }

        Task BloodVolley(int phase, Cell target, int cast)
        {
            var catalog = SkillsFor(p);
            var clip = catalog.MonsterContact(boss.Variety!.Id, SkillCatalog.EffectAnimationName(cast)!, 0);
            int effect = cast == MortarCast ? FirstMortar + phase - 1 : Barrage;
            if (clip == null || boss.Kit.FirstOrDefault(k => k.Effect == effect)?.Attack is not { } hit)
                return Task.CompletedTask;
            SkillCatalog.MonsterProjectileInfo shot;
            if (cast == MortarCast)
            {
                if (catalog.MonsterProjectile(effect) is not { } mortar) return Task.CompletedTask;
                var row = ClientTables.Table("MonsterMortar").By("Id")[catalog.BehaviourVariation(effect)].Single();
                var stats = GolemData.Skill(catalog, effect, boss.Level).Stats;
                shot = mortar with
                {
                    // The parent is EmptyActionAttack. It has no native mortar
                    // count, so these three contacts use visible server shots.
                    Count = 1, Variation = 0, Lobbed = true,
                    AreaRadius = SkillArea.Radius(row.Int("__col10"), stats.GetValueOrDefault, true) * boss.Effects.AreaScaleFactor,
                    LandingArt = ClientTables.Table("MiscAnimated")[row.Int("ImpactAnimation")].Text("AOFile"),
                };
            }
            else
            {
                string metadata = "Metadata/Projectiles/HeistFreidrichBloodShardBarrage" + (phase == 1 ? "" : phase.ToString());
                if (catalog.Projectile(metadata) is not { } art) return Task.CompletedTask;
                shot = new(art.Id, art.Speed, false, catalog.ProjectileContactCells(art.Id) ?? 1);
            }

            var origin = Here;
            var start = Start(cast, target);
            int index = 0;
            foreach (var e in clip.Events)
            {
                if (e.Name != "contact" && !(e.Name == "second_form" && phase >= 2)) continue;
                var offset = e.Point?.Scaled(boss.Variety.ModelScale);
                var attack = hit with { Projectile = shot, Release = new(clip.Animation, e.Fraction(clip.LengthMs), offset, false) };
                int shotIndex = index++;
                OnCast(Cast(cast) * e.Fraction(clip.LengthMs), () =>
                {
                    var runner = p.PlayerLife > 0 && !InGracePeriod(p) ? p : Party.FirstOrDefault(m =>
                        m.Instance == instance && m.PlayerLife > 0 && !m.LeavingArea && !m.Closed && !InGracePeriod(m));
                    if (runner == null) return Task.CompletedTask;
                    var aim = Target();
                    var from = origin;
                    if (offset is { } point)
                    {
                        double angle = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
                        from = Offset(Offset(origin, angle, point.ForwardCells), angle + Math.PI / 2, point.X / WorldUnits.PerCell);
                    }
                    if (shot.Lobbed)
                    {
                        // maintain_projectile_direction_when_using_contact_position
                        var cell = ProjectileSession.Vector(origin);
                        var release = ProjectileSession.Vector(from);
                        var end = MonsterMortarTarget(cell, release, ProjectileSession.Vector(aim) + release - cell,
                            shot.MinimumRange, shot.SpreadRadius, boss.Sequence, Id, shotIndex);
                        aim = ((int)end.X, (int)end.Y);
                    }
                    LaunchMonsterProjectile(runner, Id, boss, attack, shot, boss.ActionGeneration, aim,
                        sequence: boss.Sequence, releasedFrom: from);
                    return Task.CompletedTask;
                });
            }
            return start;
        }
    }
}
