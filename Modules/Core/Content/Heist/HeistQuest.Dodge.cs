using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        int? dodgeDistance;

        bool DodgeLane(Cell target, int distance, int back, int left, int right, out int effect, out Cell landing)
        {
            var from = Here;
            // Local choice of lane. Try the retreat first, then either side.
            // Never move through a wall or land in another actor's footprint.
            double facing = Math.Atan2(target.Y - from.Y, target.X - from.X);
            int size = LivingCollision.Size(boss);
            bool Floor(int x, int y) => p.Layout.WalkableFor(x, y, size) && !p.Barrier.Contains((x, y));
            var blockers = p.MonsterPlacementBlockers(Id);
            bool Clear(double angle, out Cell end)
            {
                end = Offset(from, angle, distance);
                if (!CollisionEscape.Clear(end, p.Layout.GridW, p.Layout.GridH, Floor, blockers, size)) return false;
                for (int i = 1; i < distance; i++)
                {
                    var at = Offset(from, angle, i);
                    if (!Floor(at.X, at.Y)) return false;
                }
                return true;
            }

            if (Clear(facing + Math.PI, out landing)) effect = back;
            else if (Clear(facing + Math.PI / 2, out landing)) effect = left;
            else if (Clear(facing - Math.PI / 2, out landing)) effect = right;
            else { effect = 0; return false; }
            return true;
        }

        async Task AdmiralDodge(Cell target)
        {
            const int back = 11583, left = 11585, right = 11587;
            if (!Ready(back) || boss.Walk.MovementBlocked(now) || target == Here || Dist(Here, target) > boss.Variety!.AttackRange)
                return;
            var catalog = SkillsFor(p);
            int distance = dodgeDistance ??= GolemData.Skill(catalog, back, boss.Level).Stats[Stat.MonsterDodgeDistance];
            if (!DodgeLane(target, distance, back, left, right, out int effect, out var end)
                || !boss.SkillIds.Any(s => s.Effect == effect)) return;
            var clip = catalog.MonsterContact(boss.Variety.Id, SkillCatalog.EffectAnimationName(effect)!, 0);
            if (clip?.FirstEvent("leave_ground") is not { } leave || clip.FirstEvent("hit_ground") is not { } land
                || land.Ms <= leave.Ms) return;
            await Start(effect, end);
            Delay(back, Cooldown(effect));
            int action = boss.ActionGeneration;
            After(leave.Ms / 1000d, () =>
            {
                if (boss.ActionGeneration == action && !boss.Dead)
                    boss.Walk.Slide(end.X, end.Y, (land.Ms - leave.Ms) / 1000d, now);
                return Task.CompletedTask;
            });
        }
    }
}
