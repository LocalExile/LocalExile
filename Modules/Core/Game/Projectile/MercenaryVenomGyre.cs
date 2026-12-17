using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryVenomGyre = 10849, MercenaryWhirlingBlades = 329;
    const ushort HostileVenomGyreBuff = 1410;
    static readonly RuleTable<SpawnedMonster, List<HostileVenomBlade>> HostileVenomBlades = new();

    internal sealed record HostileVenomGyreCapture(int Capacity, int ReleaseLimit, int RetainPct, long Lifetime,
        double ReturnMore, double ReleaseMore)
    {
        internal static HostileVenomGyreCapture From(Func<uint, int> get) =>
            new(Math.Clamp(get(Stat.MaximumNumberOfSnappingAdderProjectiles), 0, 256),
                Math.Clamp(get(Stat.SnappingAdderMaximumProjectilesReleased), 0, 256),
                Math.Clamp(get(Stat.SnappingAdderPctChanceToRetainProjectileOnRelease), 0, 100),
                ProjectileRuntime.Time(get(Stat.BaseSkillEffectDuration) / 1000d),
                ProjectileReturn.DamageMore(get),
                Math.Max(0, 1 + get(Stat.SnappingAdderReleasedProjectileDamagePlusPctFinal) / 100d));
    }

    internal sealed record HostileVenomBlade(ProjectileUse Use, HostileProjectileOffense Shot, HostileVenomGyreCapture Capture, long Expires);

    static void ClearHostileVenomGyre(GameArea area, uint id, SpawnedMonster caster)
    {
        if (!HostileVenomBlades.TryGetValue(caster, out _)) return;
        HostileVenomBlades.Remove(caster);
        area.Buffs.Clear(id, HostileVenomGyreBuff, id);
    }

    internal static void ScheduleHostileVenomGyreRelease(Player player, uint id, SpawnedMonster caster, int action,
        (int X, int Y) from, (int X, int Y) to, double start, double seconds)
    {
        if (!HostileVenomBlades.TryGetValue(caster, out var blades) || blades.Count == 0) return;
        var area = player.Area;
        var session = ProjectilesFor(player);
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, caster, action);
        session.ScheduleContact(ProjectileRuntime.Time(start), Current, () =>
        {
            session.ShowHostileVenomGyre(id, caster, area, blades);
            if (blades.Count == 0) return;

            var origin = ProjectileSession.Vector(from);
            var path = ProjectileSession.Vector(to) - origin;
            var selected = blades.Take(blades[0].Capture.ReleaseLimit).ToArray();
            for (int i = 0; i < selected.Length; i++)
            {
                var blade = selected[i];
                double progress = i / (double)selected.Length;
                var position = origin + path * progress;
                var direction = path.Unit.Rotate(progress * Math.Tau);
                session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(seconds * progress),
                    Current, () => session.ReleaseHostileVenomGyre(id, caster, area, blades, blade, position, direction));
            }
        });
    }

    public sealed partial class ProjectileSession
    {
        void CatchHostileVenomGyre(ProjectileUse use, HostileProjectileOffense shot)
        {
            if (shot.HostileVenomGyre is not { Capacity: > 0, Lifetime: > 0 } capture
                || !MonsterPresent(Player, shot.MonsterId, shot.Monster) || !shot.Monster.Hostile) return;
            var blades = HostileVenomBlades.GetOrCreateValue(shot.Monster);
            blades.RemoveAll(blade => blade.Expires <= Runtime.Now);
            if (blades.Count >= capture.Capacity) return;

            var area = Player.Area;
            long expires = Runtime.Now + capture.Lifetime;
            blades.Add(new(use, shot, capture, expires));
            ShowHostileVenomGyre(shot.MonsterId, shot.Monster, area, blades);
            ScheduleContact(expires, () => ReferenceEquals(Player.Area, area)
                && MonsterPresent(Player, shot.MonsterId, shot.Monster),
                () => ShowHostileVenomGyre(shot.MonsterId, shot.Monster, area, blades));
        }

        internal void ShowHostileVenomGyre(uint id, SpawnedMonster caster, GameArea area, List<HostileVenomBlade> blades)
        {
            if (!HostileVenomBlades.TryGetValue(caster, out var current) || !ReferenceEquals(blades, current)) return;
            blades.RemoveAll(blade => blade.Expires <= Runtime.Now);
            if (blades.Count == 0)
            {
                ClearHostileVenomGyre(area, id, caster);
                return;
            }
            double remaining = (blades.Max(blade => blade.Expires) - Runtime.Now) / (double)ProjectileRuntime.QuantaPerSecond;
            area.Buffs.Set(id, new(HostileVenomGyreBuff, id,
                blades[0].Shot.Attack.SkillId, U68: Buff.Seconds(remaining), Stacks: (ushort)blades.Count));
        }

        internal void ReleaseHostileVenomGyre(uint id, SpawnedMonster caster, GameArea area, List<HostileVenomBlade> blades,
            HostileVenomBlade blade, ProjectileVector origin, ProjectileVector direction)
        {
            if (blade.Expires <= Runtime.Now || !blades.Contains(blade)) return;
            if (AreaRng(Player).Next(100) >= blade.Capture.RetainPct)
            {
                blades.Remove(blade);
                ShowHostileVenomGyre(id, caster, area, blades);
            }

            var profile = blade.Use.Profile with
            {
                Id = VenomGyreReleased, Count = 1, HideVisual = false, Returns = false, CannotReturn = true,
                ReturnChancePercent = 0, ReturnRolls = null, ParallelOrigins = null, NativeVolley = null, SequentialDelay = 0,
            };
            var shot = blade.Shot with
            {
                HostileVenomGyre = null,
                Label = "mercenary Venom Gyre released blade",
                Attack = blade.Shot.Attack with { Damage = blade.Shot.Attack.Damage.Scale(blade.Capture.ReleaseMore) },
                Presentation = MonsterProjectilePresentation(SkillsFor(Player).Clips(profile.Id), profile.Range / profile.Speed),
            };
            var owner = ActorKey(id, caster);
            ReleaseNow(blade.Use with
            {
                Profile = profile, Owner = owner, Emitter = owner, Origin = origin, Aim = origin + direction * profile.Range,
                Payload = shot, CanEmit = null, ReturnAnchor = null, ReturnPoint = null,
                ProjectileTargets = null, ProjectileSpeeds = null, ProjectilePayloads = null,
            });
        }
    }
}
