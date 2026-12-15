using GameServer.Core;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const int Whip = 577, DelayBlast = 11555, Slam = 11556, SlamCone = 11557;

    static MonsterAttack AutomatonAttack(Player p, MonsterCatalog.Variety type, MonsterKitSkill skill)
    {
        var attack = skill.Attack;
        // DelayBlast is an EffectDrivenSpell. Leaving a ranged action with
        // no projectile on the AI made it fire DefaultArrow instead.
        if (skill.Effect == DelayBlast) return attack with { Ranged = false, StationaryAttack = true };
        if (skill.Effect is not (Whip or Slam)) return attack;
        var clip = SkillsFor(p).MonsterContact(type.Id, skill.Effect == Whip ? "Melee" : "GroundSlam", 0);
        return attack with
        {
            StationaryAttack = true,
            Release = clip?.ContactFraction is { } f ? new(clip.Animation, f, clip.Point, false) : attack.Release,
        };
    }

    static bool AutomatonContact(Player p, uint id, SpawnedMonster m, MonsterAttack attack, CancellationToken stop)
    {
        var clip = SkillsFor(p).MonsterContact(m.Variety!.Id, attack.Effect == Whip ? "Melee" : "GroundSlam", 0);
        if (clip?.FirstEvent("contact") == null) return false;
        double now = AreaTime(p), factor = MonsterActionFactor(m, now);
        if (factor > 0)
            _ = AutomatonStrikes(p, id, m, attack, clip, m.ActionGeneration, p.Walk.Position(now),
                now, MonsterSwingSeconds(p, m, now) / factor, stop);
        return true;
    }

    static async Task AutomatonStrikes(Player p, uint id, SpawnedMonster m, MonsterAttack attack,
        SkillCatalog.MonsterClipContact clip, int action, Cell target,
        double start, double seconds, CancellationToken stop)
    {
        var instance = p.Instance;
        bool Active() => !stop.IsCancellationRequested && p.Instance == instance && MonsterActionCurrent(p, id, m, action);
        async Task Strike(MonsterAttack hit, Func<Cell, bool> inside)
        {
            foreach (var member in p.Frames.MemberCount > 1 ? p.Frames.Players() : [p])
                await ArenaHazards.Hit(member, id, m, hit, inside, () => Active() && member.Instance == instance);
        }

        int swing = 0;
        foreach (var e in clip.Events)
        {
            if (e.Name != "contact") continue;
            double at = start + e.Fraction(clip.LengthMs) * seconds;
            if (!await WaitMonsterActionTime(p, id, m, action, at) || !Active()) return;
            var here = m.Walk.Position(AreaTime(p));
            double angle = Math.Atan2(target.Y - here.Y, target.X - here.X);
            if (attack.Effect == Whip)
            {
                // UnbreakableMk1.ao Melee.whip_01 has two 120-degree cones
                // with opposite offsets, independently timed on the rig.
                double facing = angle + (swing++ == 0 ? -.541052 : .506145);
                double dx = Math.Cos(facing), dy = Math.Sin(facing);
                await Strike(attack, pos =>
                {
                    double d = Dist(here, pos);
                    return d <= 400 / WorldUnits.PerCell && (pos.X - here.X) * dx + (pos.Y - here.Y) * dy >= .5 * d;
                });
                continue;
            }

            if (e.Point is not { } point) return;
            var center = (X: here.X + (int)Math.Round(point.ForwardCells * Math.Cos(angle) - point.X / WorldUnits.PerCell * Math.Sin(angle)),
                          Y: here.Y + (int)Math.Round(point.ForwardCells * Math.Sin(angle) + point.X / WorldUnits.PerCell * Math.Cos(angle)));
            var catalog = SkillsFor(p);
            var stats = GolemData.Skill(catalog, Slam, m.Level).Stats;
            double scale = (1 + SkillArea.RadiusPercent(stats.GetValueOrDefault, false) / 100d) * m.Effects.AreaScaleFactor;
            double radius = Geometry(catalog, Slam).Int("__col6") * scale;
            await Strike(attack, pos => Dist(pos, center) <= radius);
            if (!Active() || m.Kit.FirstOrDefault(s => s.Effect == SlamCone)?.Attack is not { } cone) return;
            // Geometry 624 is a 120° annular sector. Interpret its 14/18
            // bounds as the rim of 623's 14-cell circle and the outer radius.
            // Give the common edge to the circle so a target only takes one hit.
            var shape = Geometry(catalog, SlamCone);
            double outer = shape.Int("__col7") * scale;
            double threshold = Math.Cos(shape.Int("__col23") * Math.PI / 360);
            double x = Math.Cos(angle), y = Math.Sin(angle);
            await Strike(BossKits.ApplyNativeConversion(cone), pos =>
            {
                double d = Dist(pos, center);
                return d > radius && d <= outer && (pos.X - center.X) * x + (pos.Y - center.Y) * y >= threshold * d;
            });
        }
    }

    sealed partial class Fight
    {
        async Task LightningBlast(Cell target)
        {
            var catalog = SkillsFor(p);
            var spell = ClientTables.Table("EffectDrivenSkill").By("__col0")[catalog.BehaviourVariation(DelayBlast)].Single();
            // The native cast creates MiscAnimated 4845 on delayblast_01's
            // contact. mk_lightningblast.ao has its own circular contact 1.4253s later.
            double radius = spell.Int("__col18") * boss.Effects.AreaScaleFactor;
            var actor = boss;
            var started = Start(DelayBlast, target);
            int action = actor.ActionGeneration;
            await started;
            After(.065409 + 1.4253, () => boss == actor && actor.ActionGeneration == action
                ? Blast(DelayBlast, target, radius) : Task.CompletedTask);
        }
    }
}
