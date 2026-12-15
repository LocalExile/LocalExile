using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    static ClientRow Geometry(SkillCatalog catalog, int effect) =>
        ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(effect)].Single();

    // Directed attacks lock the aim at cast start. Test players and their
    // companions at contact, including party members outside melee range.
    static bool Contains(ClientRow shape, Cell origin, Cell aim, Cell at, double scale = 1)
    {
        double range = shape.Int("__col6") * scale;
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double x = at.X - origin.X, y = at.Y - origin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (shape.Int("__col4") == 1) return x * x + y * y <= range * range;
        if (length == 0) return at == origin;
        double forward = (x * dx + y * dy) / length;
        if (shape.Int("__col4") == 3)
            return forward >= 0 && forward <= range && Math.Abs(x * dy - y * dx) <= shape.Int("__col7") * scale * length / 2;
        double distance = Math.Sqrt(x * x + y * y);
        return distance <= range && forward >= distance * Math.Cos(shape.Int("__col23") * Math.PI / 360);
    }

    static MonsterAttack Directed(Player p, MonsterCatalog.Variety type, MonsterKitSkill skill)
    {
        if (type.Row == Unbreakable) return AutomatonAttack(p, type, skill);
        var attack = skill.Attack;
        if (skill.Effect is not (7213 or 7214 or 7215 or 11572 or 11646 or 11647)) return attack;
        var catalog = SkillsFor(p);
        int effect = attack.ComboSteps is [var first, ..] ? first.ChildEffect : skill.Effect;
        if (SkillCatalog.ActionTypeId(effect) != "GeometryAttack") return attack;
        var geometry = Geometry(catalog, effect);
        var clip = catalog.MonsterContact(type.Id, SkillCatalog.EffectAnimationName(skill.Effect)!, 0);
        return attack with
        {
            StationaryAttack = true, Range = geometry.Int("__col6"),
            Seconds = clip is { LengthMs: > 0 } ? clip.LengthMs / 1000d : attack.Seconds,
            Release = clip?.ContactFraction is { } fraction ? new(clip.Animation, fraction, clip.Point, false) : attack.Release,
        };
    }

    static bool OwnContact(Player p, uint id, SpawnedMonster m, MonsterAttack attack, CancellationToken stop)
    {
        switch (m.Variety?.Row, attack.Effect)
        {
            case (Unbreakable, 577 or 11556):
                return AutomatonContact(p, id, m, attack, stop);
            case (8799 or 8800, 11640 or 11641):
                // Retain the ordinary kit's alternating bolt and cone. Both
                // use cast_01, the cone has no stand-alone animation.
                if (attack.Release == null || m.Kit is not [_, { ContinuationOnly: true }] || (m.Sequence & 1) != 0) return false;
                break;
            case (Jamanra, 7213 or 7214 or 7215) when attack.Release != null:
            case (Friedrich, TarolloMelee) when attack.ComboSteps is { Count: > 0 }:
            case (Darnaw, 11572) when attack.ComboSteps is { Count: > 0 }:
            case (Vic or Vinny, 11646 or 11647) when attack.ComboSteps is { Count: > 0 }:
                break;
            default: return false;
        }
        double now = AreaTime(p), factor = MonsterActionFactor(m, now);
        if (factor > 0)
            _ = Contacts(p, id, m, attack, m.ActionGeneration, m.Sequence, p.Walk.Position(now),
                now, MonsterSwingSeconds(p, m, now) / factor, stop);
        return true;
    }

    static async Task Contacts(Player p, uint id, SpawnedMonster m, MonsterAttack attack, int action,
        ushort sequence, Cell aim, double start, double seconds, CancellationToken stop)
    {
        var instance = p.Instance;
        bool Current() => !stop.IsCancellationRequested && p.Instance == instance && MonsterActionCurrent(p, id, m, action);
        if (attack.ComboSteps is { Count: > 0 } steps)
        {
            foreach (var step in steps)
                if (!await Contact(step.ChildAttack, step.ChildEffect, step.Fraction, triggered: true)) return;
        }
        else if (m.Variety?.Row is 8799 or 8800)
            await Contact(m.Kit[1].Attack, m.Kit[1].Effect, attack.Release!.Fraction, triggered: true);
        else await Contact(attack, attack.Effect!.Value, attack.Release!.Fraction, triggered: false);

        async Task<bool> Contact(MonsterAttack hit, int effect, double fraction, bool triggered)
        {
            if (!await WaitMonsterActionTime(p, id, m, action, start + seconds * fraction) || !Current()) return false;
            if (triggered && !await SendMonsterAction(p, id, m, action, () => InstanceProtocol.InstantAction(id,
                hit.SkillId, aim.X, aim.Y, targetObjectId: p.Id, sequence: sequence, triggered: true),
                $"Heist {m.Label} triggered {effect}")) return false;
            var origin = m.Walk.Position(AreaTime(p));
            var shape = Geometry(SkillsFor(p), effect);
            bool Inside(Cell at) => Contains(shape, origin, aim, at, m.Effects.AreaScaleFactor);
            foreach (var member in p.Frames.MemberCount > 1 ? p.Frames.Players() : [p])
                await ArenaHazards.Hit(member, id, m, hit, Inside, () => Current() && member.Instance == instance);
            return true;
        }
    }
}
