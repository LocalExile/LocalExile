using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static bool IsWhirlingBlades(string? effect) =>
        effect?.StartsWith("WhirlingBlades", StringComparison.Ordinal) == true;

    // All seven class rigs use leave_ground at 33 ms and hit_ground at 433 ms in their 1100 ms flurry clips.
    // 433/1100 is total elapsed time from clip start (0 ms) to hit_ground (433 ms); 400/1100 would be the
    // leave_ground -> hit_ground travel window. Scaled by attack time and travelled distance / 55 (0x141b5d9a0).
    static double WhirlingBladesDuration(double attackSeconds, (int X, int Y) start, (int X, int Y) landing) =>
        Math.Max(TickSeconds, attackSeconds * (Dist(start, landing) / 55d) * (433d / 1100d));

    // Keep the input-time direction relative to the player, even if both walkers advanced during admission.
    // Socket input can precede the next simulation boundary. Sample both paths at the same instant,
    // allowing up to one tick ahead or 250 ms of history without changing the committed movement clock.
    internal static (int X, int Y) WhirlingBladesAim(PlayerWalk player, PlayerWalk monster, (int X, int Y) from,
        double now, double? readAt)
    {
        double aimAt = readAt is double at && double.IsFinite(at) && at > 0
            ? Math.Clamp(at, now - .25, now + TickSeconds) : now;
        // In mixed-mode areas only the runner's monster may be capped at the current frame.
        aimAt = Math.Min(player.FrameOf?.Invoke(aimAt)?.Start ?? aimAt, monster.FrameOf?.Invoke(aimAt)?.Start ?? aimAt);
        var origin = player.Position(aimAt);
        var target = monster.Position(aimAt);
        return (from.X + (target.X - origin.X), from.Y + (target.Y - origin.Y));
    }

    internal readonly record struct WhirlingBladesInput(SpawnedMonster.AreaBinding Binding, (int X, int Y) Offset);

    // A new walk order discards the previous segment. Save the direction before a hold can outlive it.
    static WhirlingBladesInput? BufferWhirlingBlades(Player player, InstanceTransfer.UseSkillOnObject use, long readAt)
    {
        var skills = SkillsFor(player);
        if (!skills.IsGemSkill(use.SkillId)) return null;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
        if (gem.Name is null || !IsWhirlingBlades(skills.EffectId(gem.Effect))) return null;
        using var gate = ProjectileMutation(player, advance: false);
        if (player.Area.Monsters.GetValueOrDefault(use.TargetId) is not { Binding: { } binding } m) return null;
        return new(binding, WhirlingBladesAim(player.Walk, m.Walk, default, ProjectileWorldTime(player), player.RawClockAt(readAt)));
    }

    static (int X, int Y) WhirlingBladesOffset(int variation, int dx, int dy)
    {
        int least = variation switch { 1 => 55, 2 => 25, _ => 40 }, most = variation == 2 ? 25 : 55;
        long d2 = (long)dx * dx + (long)dy * dy;
        float length = MathF.Sqrt(d2);
        float f = d2 < least * least ? least / length : d2 > most * most ? most / length : 1f;
        return ((int)MathF.Floor(dx * f + .5f), (int)MathF.Floor(dy * f + .5f));
    }

    const int WhirlingGroundRange = 120;

    static (int X, int Y)? WhirlingBladesPeerAim(Player player, ushort skill, ushort sequence, int effect,
        (int X, int Y) from, (int X, int Y) aim)
    {
        long dx = aim.X - from.X, dy = aim.Y - from.Y;
        if (dx * dx + dy * dy <= WhirlingGroundRange * WhirlingGroundRange) return aim;

        // The start check follows the raw aim, while the slide follows the rounded offset.
        // Two aims with identical landings can pass on opposite sides of a nearby wall.
        long reach = WhirlingBladesStartReach(player, skill, sequence, effect);
        int variation = SkillsFor(player).BehaviourVariation(effect);
        var offset = WhirlingBladesOffset(variation, (int)dx, (int)dy);
        (int X, int Y)? TryAim(int x, int y)
        {
            if (x * x + y * y > WhirlingGroundRange * WhirlingGroundRange
                || WhirlingBladesOffset(variation, x, y) != offset) return null;
            var point = (from.X + x, from.Y + y);
            return WhirlingBladesPathOpen(player, from, point, reach) ? point : null;
        }
        if (TryAim(2 * offset.X, 2 * offset.Y) is { } twice) return twice;

        // Search only rays through the offset's rounding cell (each axis within half a cell).
        // For a fixed major coordinate, the two opposite corners bound the minor coordinate.
        bool steep = Math.Abs(dy) > Math.Abs(dx);
        int major = Math.Abs(steep ? offset.Y : offset.X), minor = Math.Abs(steep ? offset.X : offset.Y);
        for (int i = WhirlingGroundRange; i > 0; i--)
        {
            int low = Math.Max(0, i * (2 * minor - 1) / (2 * major + 1));
            int high = i * (2 * minor + 1) / (2 * major - 1);
            for (int j = low; j <= high; j++)
                if (TryAim(Math.Sign(dx) * (steep ? j : i), Math.Sign(dy) * (steep ? i : j)) is { } point)
                    return point;
        }
        // A wall can cut different offsets to exactly the same slide. Only on failure of
        // the exact search, compare the travelled cells once per distinct rounded offset.
        var path = WhirlingBladesPath(player, from, offset).ToArray();
        if (path.Length == 1 || path[^1] == (from.X + offset.X, from.Y + offset.Y)) return null;
        var matches = new Dictionary<(int, int), bool>();
        (int X, int Y)? best = null;
        double bestAngle = double.PositiveInfinity;
        // At each major coordinate try the two rays nearest the input first. Moving out
        // on either side only increases the angle, so stop once it cannot improve the echo.
        long along = Math.Abs(steep ? dy : dx), across = steep ? dx : dy;
        for (int i = 1; i <= WhirlingGroundRange; i++)
        {
            int below = (int)Math.Floor(i * (double)across / along);
            for (int side = -1; side <= 1; side += 2)
            {
                for (int j = side < 0 ? below : below + 1; Math.Abs(j) <= WhirlingGroundRange; j += side)
                {
                    long dot = i * along + j * across;
                    if (dot <= 0) break;
                    double angle = Math.Abs(i * across - j * along) / (double)dot;
                    if (angle >= bestAngle) break;
                    if (i * i + j * j > WhirlingGroundRange * WhirlingGroundRange) continue;
                    int x = steep ? j : Math.Sign(dx) * i, y = steep ? Math.Sign(dy) * i : j;
                    var candidate = WhirlingBladesOffset(variation, x, y);
                    if (!matches.TryGetValue(candidate, out bool same))
                        matches[candidate] = same = WhirlingBladesPath(player, from, candidate).SequenceEqual(path);
                    if (!same || !WhirlingBladesPathOpen(player, from, (from.X + x, from.Y + y), reach)) continue;
                    best = (from.X + x, from.Y + y);
                    bestAngle = angle;
                    break;
                }
            }
        }
        return best;
    }

    static IEnumerable<(int X, int Y)> WhirlingBladesPath(Player player, (int X, int Y) from, (int X, int Y) offset)
    {
        yield return from;
        foreach (var cell in ClientPathfinder.Line(from, (from.X + offset.X, from.Y + offset.Y)))
        {
            if (cell == from) continue;
            if (!WhirlingBladesCanStand(player, cell)) yield break;
            yield return cell;
        }
    }

    static bool WhirlingBladesCanStand(Player player, (int X, int Y) cell)
    {
        var layout = player.Layout;
        return (layout.GridW <= 0 || layout.GridH <= 0
            || cell.X >= 0 && cell.Y >= 0 && cell.X < layout.GridW && cell.Y < layout.GridH
                && layout.WalkableFor(cell.X, cell.Y, LivingCollision.PlayerSize))
            && !player.Barrier.Contains(cell);
    }

    // Whether the client starts a Whirling Blades use; it discards one it refuses (keep +0x240 is false). Its start check
    // (0x141b5dfe0) walks the line from the player to the aim (0x141b63610): a cell the player cannot stand on refuses
    // the use, until a cell lies beyond the weapon's reach (0x141b58670) plus the player's size (Positioned +0x1e3); that
    // cell is checked first. The attack check that follows (0x141b59920, 0x141942130) refuses a ground aim more than 120
    // cells away. Live 2026-12-08: the client discarded 9 uses into walls and 7 at 120 to 133 cells; the server had
    // dashed on all of them.
    static bool WhirlingBladesStarts(Player player, ushort skill, ushort sequence, int effect, (int X, int Y) from,
        (int X, int Y) aim, bool atObject)
    {
        long dx = aim.X - from.X, dy = aim.Y - from.Y;
        if (!atObject && dx * dx + dy * dy > WhirlingGroundRange * WhirlingGroundRange) return false;
        return WhirlingBladesPathOpen(player, from, aim, WhirlingBladesStartReach(player, skill, sequence, effect));
    }

    static long WhirlingBladesStartReach(Player player, ushort skill, ushort sequence, int effect)
    {
        var weapon = HandWeapon(player, AttackHandFor(player, skill, sequence));
        return MeleeSkillReach(player, weapon, effect, SupportedSkill(player, skill).Stats) + LivingCollision.PlayerSize;
    }

    static bool WhirlingBladesPathOpen(Player player, (int X, int Y) from, (int X, int Y) aim, long reach)
    {
        foreach (var cell in ClientPathfinder.Line(from, aim))
        {
            if (!WhirlingBladesCanStand(player, cell)) return false;
            long cx = cell.X - from.X, cy = cell.Y - from.Y;
            if (cx * cx + cy * cy > reach * reach) return true;
        }
        return true;
    }

    static bool WhirlingBladesTarget(SpawnedMonster? monster) =>
        monster is { Hostile: true, Dead: false, Life: > 0, Asleep: false, OwnerId: null, WorldHidden: false };

    static void ScheduleWhirlingBlades(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) start, (int X, int Y) landing, ushort sequence, int action, int interruption,
        CooldownUseTicket? ticket, double? swingAt, SkillCriticalRoll critical, bool exerted, int? rallyingDamage)
    {
        if (start == landing) return;

        // BladeFlurry (0x815b) gathers contacts on the resolved slide, with five cells of clearance plus target size,
        // then sorts by squared distance from the start (3.29.3c 0x141b5cc70 / 0x141b6aa60 / 0x141b5d7d0).
        const int reach = 5, maximumTargets = 100;
        const double contactClearance = 10;
        using var gate = ProjectileMutation(player);
        var session = ProjectilesFor(player);
        var source = SupportedSkill(player, gem.Id);
        double now = ProjectileWorldTime(player);
        // All seven class rigs use leave_ground at 33 ms and hit_ground at 433 ms in their 1100 ms flurry clips.
        // Native movement scales that window by attack time and travelled distance / 55 (0x141b5d9a0).
        double length = Dist(start, landing);
        double scale = SupportedAttackSeconds(player, gem.Id, sequence) * length / 55;
        double takeoff = (swingAt ?? now) + scale * (33d / 1100);
        double travel = scale * (400d / 1100);
        bool Current() => PlayerStateAllowsAction(player) && player.ActionCount == action
            && player.ActionInterruptionGeneration == interruption && (ticket?.Current(player) ?? true)
            && SameTriggerSource(source, SupportedSkill(player, gem.Id))
            && GemSkillInstanceDisabled(player, gem.Effect, gem.Id) is null;
        session.ScheduleVenomGyreRelease(start, landing, takeoff, travel, Current);
        var cells = ClientPathfinder.Line(start, landing).ToArray();
        var sightBarrier = player.SightBarrier;
        var midpoint = ((start.X + landing.X) / 2, (start.Y + landing.Y) / 2);
        var targets = new List<(uint Id, SpawnedMonster Monster, double Distance)>();
        foreach (var (id, monster) in player.Area.MonstersNear(midpoint, length / 2 + reach + 1))
        {
            if (!WhirlingBladesTarget(monster)) continue;
            var at = monster.Walk.Position(now);
            int size = LivingCollision.Size(monster);
            if (size < 0) continue;
            int margin = reach + size;
            if (!cells.Any(cell => Math.Max(Math.Abs(at.X - cell.X), Math.Abs(at.Y - cell.Y)) < margin)
                || !MeleeArcSight(player, start, at)
                || sightBarrier.Count != 0 && ClientPathfinder.Line(start, at).Any(sightBarrier.Contains)) continue;
            targets.Add((id, monster, Dist(start, at)));
        }
        if (targets.Count == 0) return;

        foreach (var (id, monster, distance) in targets.OrderBy(target => target.Distance).Take(maximumTargets))
        {
            // The update releases a target when travelled^2 + 10 exceeds its stored squared distance.
            // On the final animation event any remaining contact is attempted at the landing.
            double fraction = Math.Min(1, Math.Sqrt(Math.Max(0, distance * distance - 10)) / length);
            var from = (X: (int)Math.Floor(start.X + (landing.X - start.X) * fraction + .5),
                Y: (int)Math.Floor(start.Y + (landing.Y - start.Y) * fraction + .5));
            session.ScheduleContact(ProjectileRuntime.Time(takeoff + travel * fraction), Current, () =>
            {
                if (!WhirlingBladesTarget(monster) || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), monster))
                    return;
                var at = monster.Walk.Position(ProjectileWorldTime(player));
                if (Dist(from, at) > contactClearance + LivingCollision.Size(monster)) return;
                var hit = AreaSkillHitForUse(null, player, gem.Id, gem, from, from, immediate: true, sequence: sequence,
                    actionToken: action, cooldownUse: ticket, criticalRoll: critical, scheduledSession: session,
                    triggeredCurrent: Current, cryExerted: exerted, rallyingDamage: rallyingDamage, contactTargets: [id]);
                if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Whirling Blades contact must not yield.");
                hit.GetAwaiter().GetResult();
            });
        }
    }
}
