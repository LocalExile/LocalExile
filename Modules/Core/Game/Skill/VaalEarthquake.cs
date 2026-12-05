using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const string VaalEarthquakeEffect = "VaalEarthquake";

    public sealed partial class ProjectileSession
    {
        const ushort VaalEarthquakeBuff = 1155;
        const ushort VaalEarthquakeStationary = 1156;
        const string VaalEarthquakeCrack = "Metadata/Effects/Spells/quake_slam/lod/marker_animations.ao";
        const string VaalEarthquakeAftershock = "Metadata/Effects/Spells/quake_slam/lod/quakeslamshockwave.ao";

        sealed class VaalEarthquakeRun(GameArea area, ushort skill, double until, double delay, int maximum,
            Func<bool> current, Action<(int X, int Y)> step, Action<(int X, int Y)> aftershock, int radius)
        {
            public readonly GameArea Area = area;
            public readonly ushort Skill = skill;
            public readonly double Until = until, Delay = delay;
            public readonly int Maximum = maximum, Radius = radius;
            public readonly Func<bool> Current = current;
            public readonly Action<(int X, int Y)> Step = step, Aftershock = aftershock;
            public double Distance, Phase;
            public int Teleports, Eruptions;
            public double Loop = .8, Left = .233, Right = .633;
            public Action? RemoveCrack;
            public bool Pending, Walking, BuffsActive;
        }

        VaalEarthquakeRun? vaalEarthquake;

        internal void StartVaalEarthquake((int X, int Y) point, ushort skill, double now, double delay,
            double duration, int maximum, Func<bool> current, Action<(int X, int Y)> step,
            Action<(int X, int Y)> aftershock, int radius)
        {
            if (!Active || !current() || maximum <= 0) return;
            ClearVaalEarthquake();
            var run = new VaalEarthquakeRun(Player.Area, skill, now + duration, delay, maximum, current,
                step, aftershock, radius)
            {
                Distance = Player.Walk.TravelledCells(now),
                Teleports = Player.Walk.TeleportCount,
            };
            string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO")
                ?? SkillsFor(Player).ClassFor(Player.Character.ClassRow).AnimatedObject;
            var weapon = AnimationWeaponProfileFor(Player);
            var left = Animations.SkillAnimationEventBounds(ao, weapon, "run", "footstepleft");
            var right = Animations.SkillAnimationEventBounds(ao, weapon, "run", "footstepright");
            if (left is { LengthMs: > 0 } l && right is { } r && l.Name == r.Name)
                (run.Loop, run.Left, run.Right) = (l.LengthMs / 1000d, l.EarliestMs / 1000d, r.EarliestMs / 1000d);

            vaalEarthquake = run;
            if (duration > 0)
            {
                run.BuffsActive = true;
                run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeBuff, Player.Id, skill, U68: Buff.Seconds(duration)));
                run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeStationary, Player.Id, skill, U68: Buff.Seconds(duration)));
            }
            CrackVaalEarthquake(run, point);
        }

        void CrackVaalEarthquake(VaalEarthquakeRun run, (int X, int Y) point)
        {
            long delay = ProjectileRuntime.Time(run.Delay);
            run.Pending = true;
            Effect(point.X, point.Y, VaalEarthquakeCrack, delay, run.Radius,
                captureRemoval: remove => run.RemoveCrack = remove);
            Runtime.Schedule(Runtime.Now + delay, () =>
            {
                if (!ReferenceEquals(vaalEarthquake, run)) return;
                run.Pending = false;
                run.RemoveCrack?.Invoke();
                run.RemoveCrack = null;
                if (!run.Current()) { ClearVaalEarthquake(); return; }
                Effect(point.X, point.Y, VaalEarthquakeAftershock, ProjectileRuntime.Time(.26), run.Radius);
                run.Aftershock(point);
                if (++run.Eruptions >= run.Maximum) ClearVaalEarthquake();
            });
        }

        void TickVaalEarthquake(double now)
        {
            if (vaalEarthquake is not { } run) return;
            if (!run.Current()) { ClearVaalEarthquake(); return; }
            if (now >= run.Until)
            {
                ClearVaalEarthquakeBuffs(run);
                if (!run.Pending) ClearVaalEarthquake();
                return;
            }

            double distance = Player.Walk.TravelledCells(now);
            double walked = Math.Max(0, distance - run.Distance);
            run.Distance = distance;
            int teleports = Player.Walk.TeleportCount;
            if (teleports != run.Teleports)
            {
                run.Teleports = teleports;
                run.Phase = 0;
                return;
            }

            bool walking = now < Player.Walk.ArrivesAt && Player.Walk.Speed > 0;
            if (walking != run.Walking)
            {
                run.Walking = walking;
                if (walking) run.Area.Buffs.Clear(Player.Id, VaalEarthquakeStationary, Player.Id);
                else run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeStationary, Player.Id, run.Skill,
                    U68: Buff.Seconds(run.Until - now)));
            }

            double before = run.Phase;
            double after = before + walked / WalkSpeed;
            run.Phase = walking ? after : 0;
            int Count(double phase) => (int)(Math.Floor((after - phase) / run.Loop)
                - Math.Floor((before - phase) / run.Loop));
            int steps = Count(run.Left) + Count(run.Right);
            if (steps == 0 || PlayerActionBlocked(Player, now, now)) return;

            var point = Player.Walk.Position(now);
            for (int i = 0; i < steps && run.Current(); i++)
            {
                run.Step(point);
                if (!run.Pending) CrackVaalEarthquake(run, point);
            }
        }

        void ClearVaalEarthquakeBuffs(VaalEarthquakeRun run)
        {
            if (!run.BuffsActive) return;
            run.BuffsActive = false;
            run.Area.Buffs.Clear(Player.Id, VaalEarthquakeBuff, Player.Id);
            run.Area.Buffs.Clear(Player.Id, VaalEarthquakeStationary, Player.Id);
        }

        void ClearVaalEarthquake()
        {
            if (vaalEarthquake is not { } run) return;
            vaalEarthquake = null;
            run.RemoveCrack?.Invoke();
            ClearVaalEarthquakeBuffs(run);
        }
    }
}
