using GameServer.Core.Projectiles;

// A bounded ground sweep followed by the eruption. The server approximates the strip as a straight segment.
public static class VolcanicFissureSweep
{
    public static (int X, int Y) End(AreaLayout layout, (int X, int Y) from, (int X, int Y) aim, int radius)
    {
        var direction = GroundSlamWave.Direction(from, aim);
        double distance = Math.Min(Game.Dist(from, aim), GroundSlamWave.Length(radius));
        var last = from;
        for (int i = 1; i <= Math.Ceiling(distance); i++)
        {
            double step = Math.Min(i, distance);
            var next = (X: (int)Math.Round(from.X + direction.X * step), Y: (int)Math.Round(from.Y + direction.Y * step));
            if (!layout.WalkableFor(next.X, next.Y, 0)) break;
            last = next;
        }
        return last;
    }

    public static double ContactDistance((int X, int Y) from, (int X, int Y) end, (int X, int Y) target, int radius)
    {
        var origin = new ProjectileVector(from.X, from.Y);
        var path = new ProjectileVector(end.X, end.Y) - origin;
        return ContactDistance(origin, path.Unit, 0, path.Length, target, radius);
    }

    internal static double ContactDistance(ProjectileVector origin, ProjectileVector direction, double start, double end,
        (int X, int Y) target, int radius)
    {
        var relative = new ProjectileVector(target.X, target.Y) - origin;
        double along = Math.Clamp(relative.Dot(direction), start, end);
        var offset = relative - direction * along;
        return offset.Dot(offset) <= (double)radius * radius ? along : double.PositiveInfinity;
    }
}

public static partial class Game
{
    internal const string VaalVolcanicFissureEffect = "VaalVolcanicFissure";

    static bool IsVolcanicFissure(int effect) => Skills.EffectId(effect) == "VolcanicFissure";

    static bool IsDirectedFissure(string? effect) => effect is "VolcanicFissureAltX" or VaalVolcanicFissureEffect;

    static void ScheduleVolcanicFissureSweep(Player player, ProjectileSession session, (int X, int Y) from,
        (int X, int Y) end, int radius, double now, Func<bool> current, Func<SpawnedMonster, bool> eligible,
        Action<KeyValuePair<uint, SpawnedMonster>> hit)
    {
        var origin = ProjectileSession.Vector(from);
        var path = ProjectileSession.Vector(end) - origin;
        var direction = path.Unit;
        double step = GroundSlamWave.CellsPerSecond * FrameMs / 1000d;
        var struck = new HashSet<uint>();
        Sweep(0);

        void Sweep(double start)
        {
            double next = Math.Min(path.Length, start + step);
            session.ScheduleContact(ProjectileRuntime.Time(now + GroundSlamWave.AdvanceSeconds(next)), current, () =>
            {
                double contactAt = ProjectileWorldTime(player);
                var middle = origin + direction * ((start + next) / 2);
                foreach (var entry in player.Area.MonstersNear((middle.X, middle.Y), radius + (next - start) / 2))
                {
                    var target = entry.Value;
                    if (target.WorldHidden || !eligible(target) || struck.Contains(entry.Key)) continue;
                    var at = target.Walk.Position(contactAt);
                    if (!double.IsFinite(VolcanicFissureSweep.ContactDistance(origin, direction, start, next, at, radius))) continue;
                    struck.Add(entry.Key);
                    hit(entry);
                }
                if (next < path.Length) Sweep(next);
            });
        }
    }

    static void ScheduleFissureEruption(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) end, double now, int epoch, SkillCriticalRoll roll,
        ushort sequence, int repeat, double more, bool cryExerted, bool seismicExerted, double radiusMore,
        int? rallyingDamage, int fistArea = 0, ProjectileUse? prepared = null, uint? mirage = null, bool arrived = false,
        SupportedGem? slam = null, AttackHand hand = default, SkillCatalog.Unarmed? weapon = null, int? offCritical = null,
        TotemState.Totem? totem = null, Func<bool>? current = null)
    {
        var origin = ProjectileSession.Vector(end);
        var direction = (origin - ProjectileSession.Vector(from)).Unit;
        var aim = direction.Length > 0 ? origin + direction * 20 : origin + new ProjectileVector(20, 0);
        var target = ((int)Math.Round(aim.X), (int)Math.Round(aim.Y));
        SupportedGem? source = null;
        if (fistArea != 0)
        {
            var supported = SupportedSkill(player, skillId);
            source = supported with { Stats = WithIncreasedSkillArea(supported.Stats, fistArea) };
        }
        var use = prepared ?? CaptureGemProjectile(player, session, skillId, gem, target, roll, weaponHand: null, sequence: sequence,
            cryExerted: cryExerted, repeat: repeat, capturedSkill: source, otherWarcryExertions: seismicExerted ? 1 : 0, rallyingDamage: rallyingDamage,
            seismicExerted: seismicExerted, totem: totem);
        var shot = (ProjectileOffense)use.Payload!;
        if (weapon is not null && slam is { } parent && parent.Stats.GetValueOrDefault(Stat.SupportCrystalfallChanceToTriggerCrystalfallOnHitPct) > 0)
        {
            shot = shot with
            {
                CrystalfallContact = (enemy, at) => TriggerSlamSupportLocked(player, skillId, parent, hand, weapon,
                    offCritical, enemy.Walk.Position(at), at, Stat.SupportCrystalfallChanceToTriggerCrystalfallOnHitPct,
                    "TriggeredSupportCrystalfall"),
            };
        }
        var profile = use.Profile with
        {
            NativeVolley = new() { Angles = RandomVolleyAngles(sequence, use.Profile.Count, mirage ?? totem?.Id ?? player.Id, aim - origin, (uint)repeat) },
            EndArea = use.Profile.EndArea is { } area ? area with { Radius = area.Radius * radiusMore } : null
        };
        double travel = arrived ? 0 : GroundSlamWave.AdvanceSeconds(Dist(from, end));
        session.Schedule(ProjectileRuntime.Time(now + travel),
            () => player.ProjectileActive(epoch) && player.PlayerLife > 0 && current?.Invoke() != false,
            () => use with
            {
                Origin = origin, Aim = aim, Profile = profile,
                Payload = shot.ScaleHitAndAilmentDamage(more),
            },
            released: () =>
            {
                if (!arrived && mirage is null && totem is null && profile.EndArea is { Radius: > 0 } eruption)
                    TriggerEarthshatterSpikesLocked(player, end, eruption.Radius, ProjectileWorldTime(player));
            });
    }
}
