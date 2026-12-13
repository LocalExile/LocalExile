using GameServer.Core;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    // The slam has a forward contact offset. Each whirl contact is centred
    // on the actor's current point along its MoveEventType, not the target.
    static MonsterKitSkill TwinArea(Player p, byte level, MonsterKitSkill skill)
    {
        if (skill.Attack.ComboSteps is not [var first, ..] steps) return skill;
        var catalog = SkillsFor(p);
        var shape = Geometry(catalog, first.ChildEffect);
        var stats = GolemData.Skill(catalog, first.ChildEffect, level).Stats;
        var child = first.ChildAttack with
        {
            AreaAtSelf = true, AreaHitsAllPlayers = true,
            AreaRadius = SkillArea.Radius(shape.Int("__col6"), stats.GetValueOrDefault, false),
        };
        if (shape.IntOrNull("BuffDefinition") is { } row)
        {
            var stop = new Dictionary<uint, int>
            {
                [Stat.ImmobilisedByElderPct] = shape.Ints("BuffValues").Single(), [Stat.NoMovementSpeed] = 1,
            };
            child = child with { HitDebuffs = [new((ushort)row, stop, stats[Stat.BaseSkillEffectDuration] / 1000d)] };
        }
        if (stats.GetValueOrDefault(Stat.GlobalMaimOnHit) > 0)
        {
            var slow = new Dictionary<uint, int> { [Stat.MovementVelocityPlusPct] = -30 };
            child = child with { HitDebuffs = [new(MaimedBuffRow, slow, MaimSeconds)] };
        }
        var contacts = steps.Select(step => step with { ChildAttack = child }).ToArray();
        return skill with { Attack = skill.Attack with { ComboSteps = contacts } };
    }

    sealed partial class Fight
    {
        async Task TwinDodge()
        {
            const int back = 11618, left = 11619, right = 11620;
            if (!Ready(back) || boss.Walk.MovementBlocked(now)) return;
            var from = Here;
            var target = Target();
            var catalog = SkillsFor(p);
            int distance = dodgeDistance ??= GolemData.Skill(catalog, back, boss.Level).Stats[Stat.MonsterDodgeDistance];
            if (target == from || Dist(from, target) > distance) return;
            int child = row == Vic ? 11621 : 11622;
            if (boss.Kit.FirstOrDefault(s => s.Effect == child)?.Attack is not { } payload
                || BossKits.ArtShot(catalog, child, boss.Level) is not { } shot) return;

            if (!DodgeLane(target, distance, back, left, right, out int effect, out var end)) return;

            // The ACT maps DodgeLeft to roll_right and vice versa. All three
            // VanceTwins clips land at 1s and have temp_contact at 1166ms.
            // roll_right has no additional AO contact offset.
            if (!boss.SkillIds.Any(s => s.Effect == effect)) return;
            var actor = boss;
            var started = Start(effect, end);
            int action = actor.ActionGeneration;
            ushort sequence = actor.Sequence;
            Delay(back, Cooldown(effect));
            actor.Walk.Slide(end.X, end.Y, 1, now);
            await started;
            After(1.166, () =>
            {
                if (!Current || boss != actor || actor.Dead || actor.ActionGeneration != action) return Task.CompletedTask;
                var runner = Party.FirstOrDefault(m => m.Instance == instance && m.PlayerLife > 0 && !m.LeavingArea && !m.Closed);
                if (runner == null) return Task.CompletedTask;
                MonsterRelease release = effect switch
                {
                    back => new("crossbow_roll_back_01", 1.166 / 2, new(-10.81f, -78.97f, -85.52f), false),
                    right => new("crossbow_roll_left_01", 1.166 / 2, new(-8.27f, -83.92f, -86.08f), false),
                    _ => new("crossbow_roll_right_01", 1.166 / 2, null, false),
                };
                var hit = payload with
                {
                    Ranged = true, Projectile = shot, ReleaseEffect = null,
                    Release = release with { Point = release.Point?.Scaled(actor.Variety!.ModelScale) },
                };
                LaunchMonsterProjectile(runner, Id, actor, hit, shot, action, Target(), sequence: sequence);
                return Task.CompletedTask;
            });
        }
    }
}
