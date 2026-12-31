using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string VaalBladeVortexEffect = "VaalBladeVortex";

    // Art/Models/Effects/dancing_daggers/version_03/rig.amd (0-based order): end (0.541 s), loop (0.958 s), start (0.791 s).
    // sword_combined.ao defaults to danceingdaggers_start (once), so without these the ring freezes after opening.
    internal const uint VaalBladeVortexEndClip = 0, VaalBladeVortexLoopClip = 1, VaalBladeVortexStartClip = 2;
    internal const double VaalBladeVortexStartSeconds = 0.791, VaalBladeVortexEndSeconds = 0.541;

    // Our pursuit tuning, the strongbox daemon's vortex too: the gem data supplies damage radius and hit cadence,
    // but no pursuit values.
    internal const double VaalBladeVortexSeekRange = 55;
    internal const double VaalBladeVortexSeekSpeed = 23;

    public sealed partial class ProjectileSession
    {
        internal void ReleaseVaalBladeVortex(SupportedGem source, IReadOnlyDictionary<uint, int> caster,
            (int X, int Y) origin, Func<bool> current, Action<(int X, int Y), int> hit)
        {
            int Own(uint stat) => source.Stats.GetValueOrDefault(stat);
            var area = SkillAreaStats(Player, source.Stats, source.Effect, caster);
            int radius = SkillArea.Radius(SkillArea.BaseRadius(VaalBladeVortexEffect, area.GetValueOrDefault),
                area.GetValueOrDefault, spell: true);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, Own, DurationKinds(Player, source.Effect));
            int baseInterval = Own(Stat.BaseBladeVortexHitRateMs);
            if (radius <= 0 || duration <= 0 || baseInterval <= 0) return;
            // The ten blades are intrinsic to this effect. They never join the player's orbiting blades.
            double rate = Math.Max(.01, 1 + (Own(Stat.BladeVortexHitRatePlusPctPerBlade)
                + (double)caster.GetValueOrDefault(Stat.BladeVortexHitRatePlusPctPerBlade)) * .1);
            long spacing = Math.Max(1, ProjectileRuntime.Time(baseInterval / (1000 * rate)));
            long lifetime = ProjectileRuntime.Time(duration);
            long expires = Runtime.Now + lifetime;
            var position = Vector(origin);
            Action? remove = null;
            Action<int, int, float>? move = null;
            Effect(origin.X, origin.Y, "Metadata/Effects/Spells/dancing_daggers/sword_combined.ao", lifetime, radius,
                positionedFlags0: EffectObject.FixedRotation,
                startClip: VaalBladeVortexStartClip,
                thenClip: (VaalBladeVortexLoopClip, ProjectileRuntime.Time(VaalBladeVortexStartSeconds)),
                endClip: (VaalBladeVortexEndClip, ProjectileRuntime.Time(VaalBladeVortexEndSeconds)),
                captureRemoval: action => remove = action, captureMovement: action => move = action);
            Advance(Runtime.Now + spacing);

            void Advance(long due)
            {
                if (due > expires) return;
                float seconds = (float)((due - Runtime.Now) / (double)ProjectileRuntime.QuantaPerSecond);
                var next = SeekVaalBladeVortexTarget(position, seconds);
                var at = ((int)Math.Round(next.X), (int)Math.Round(next.Y));
                if (at != ((int)Math.Round(position.X), (int)Math.Round(position.Y)))
                    move?.Invoke(at.Item1, at.Item2, seconds);
                Runtime.Schedule(due, () =>
                {
                    if (!current() || Player.PlayerLife == 0)
                    {
                        remove?.Invoke();
                        return;
                    }
                    position = next;
                    if (!Player.Paused) hit(at, radius);
                    Advance(Runtime.Now + spacing);
                });
            }
        }

        ProjectileVector SeekVaalBladeVortexTarget(ProjectileVector position, double seconds)
        {
            double now = ProjectileWorldTime(Player);
            double distance = VaalBladeVortexSeekRange;
            uint nearest = 0;
            ProjectileVector next = position;
            foreach (var (id, monster) in Player.Area.MonstersNear((position.X, position.Y), VaalBladeVortexSeekRange))
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null,
                    Invulnerable: false, Asleep: false, WorldHidden: false }
                    || MonsterAsleep(Player, id) || ArenaHazards.Untargetable(Player, monster)) continue;
                var aim = Vector(monster.Walk.Position(now));
                var direction = aim - position;
                double length = direction.Length;
                if (length > distance || length == distance && nearest != 0 && id > nearest
                    || TraceTerrain(position, aim) is not null) continue;
                var step = length == 0 ? position : TryStepVaalBladeVortex(position, direction.Unit, Math.Min(length, VaalBladeVortexSeekSpeed * seconds));
                if (step is not { } chosen) continue;
                distance = length;
                nearest = id;
                next = chosen;
            }
            return next;
        }

        ProjectileVector? TryStepVaalBladeVortex(ProjectileVector position, ProjectileVector unit, double move)
        {
            if (WalkableStep(position + unit * move) is { } direct) return direct;
            if (unit.X != 0 && WalkableStep(new(position.X + unit.X * move, position.Y)) is { } slideX) return slideX;
            if (unit.Y != 0 && WalkableStep(new(position.X, position.Y + unit.Y * move)) is { } slideY) return slideY;
            return null;

            ProjectileVector? WalkableStep(ProjectileVector candidate)
            {
                var cell = ((int)Math.Round(candidate.X), (int)Math.Round(candidate.Y));
                return Player.Layout.WalkableFor(cell.Item1, cell.Item2, 0) && !Player.Barrier.Contains(cell)
                    ? candidate : null;
            }
        }
    }
}
