using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryConvictionWave = 10478, MercenaryReturningConvictionWave = 10479;

    static bool IsWaveOfConviction(string? effect) => effect is "WaveOfConviction" or "WaveOfConvictionAltX"
        or "WaveOfConvictionAltY" or "WaveOfConvictionRoyale";

    public sealed partial class ProjectileSession
    {
        readonly Dictionary<uint, object> convictionWaves = [];

        public void ReleaseConvictionWave(uint actor, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) from, (int X, int Y) aim, Func<bool> current,
            Action<(int X, int Y), int, Func<uint, (int X, int Y), bool>> hit, int repeat = 0, bool playerCaster = true)
        {
            var area = playerCaster
                ? SkillAreaStats(Player, own, effect, caster)
                : NonPlayerSkillAreaStats(Player, own, effect, caster);
            int extra = repeat * own.GetValueOrDefault(SkillArea.IncreasedPerRepeat);
            if (extra != 0) area[SkillArea.Increase] = area.GetValueOrDefault(SkillArea.Increase) + extra;
            int radiusPct = SkillArea.RadiusPercent(area.GetValueOrDefault, spell: true);
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, effect)) + .15;
            bool returning = SkillsFor(Player).BehaviourVariation(effect) == 1;
            var origin = returning && caster.GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0 ? aim : from;
            ScheduleConvictionWave(actor, origin, aim, returning, radiusPct, duration, current, (scan, covers, seen) =>
            {
                double now = ProjectileWorldTime(Player);
                HashSet<uint>? contacts = null;
                foreach (var (id, monster) in Player.Area.MonstersNear(origin, scan))
                {
                    if (seen.Contains(id) || monster is not { Hostile: true, Dead: false, Life: > 0,
                        OwnerId: null, Invulnerable: false, Asleep: false, WorldHidden: false } || MonsterAsleep(Player, id)
                        || !covers(monster.Walk.Position(now))) continue;
                    seen.Add(id);
                    (contacts ??= []).Add(id);
                }
                if (contacts is { } admitted)
                    hit(origin, scan, (id, _) => admitted.Contains(id));
            });
        }

        internal void ReleaseMonsterConvictionWave(uint actor, SpawnedMonster monster, MonsterAttack attack,
            (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
        {
            if (attack.Effect is not int effect) return;
            var area = Player.Area;
            var own = GolemData.Skill(SkillsFor(Player), effect, monster.Level).Stats;
            int Get(uint key) => own.GetValueOrDefault(key) + monster.Effects[key];
            int radiusPct = SkillArea.RadiusPercent(Get, spell: true, monster.Effects.AreaScaleFactor * monster.Effects.AreaScaleFactor);
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                key => monster.Effects[key], own.GetValueOrDefault) + .15;
            System.Diagnostics.Debug.Assert(own.GetValueOrDefault(Stat.BaseSkillEffectDuration) > 0);
            bool Current() => ReferenceEquals(Player.Area, area)
                && ReferenceEquals(area.Monsters.GetValueOrDefault(actor), monster);
            ScheduleConvictionWave(actor, origin, aim, effect == MercenaryReturningConvictionWave, radiusPct, duration,
                Current, (scan, covers, seen) =>
                {
                    var peers = AreaPlayers(Player).ToArray();
                    Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, actor, monster,
                        attack, origin, scan, sequence, coverage: covers, current: Current, admitContact: AdmitContact))));

                    bool AdmitContact(uint entity)
                    {
                        lock (seen) return seen.Add(entity);
                    }
                });
        }

        void ScheduleConvictionWave(uint actor, (int X, int Y) origin, (int X, int Y) aim, bool returning,
            int radiusPct, double duration, Func<bool> current,
            Action<int, Func<(int X, int Y), bool>, HashSet<uint>> contacts)
        {
            // Purge (3.29.3c 0x141b3ef70, 0x141b4022a): duration and area determine the advancing edge.
            double fullReach = Math.Floor(16 + duration * (6 + 43 * (1 + radiusPct / 100d)));
            int reach = (int)Math.Min(125, fullReach);
            duration *= reach / fullReach;
            var direction = GroundSlamWave.Direction(origin, aim);
            if (direction == default) direction = (1, 0);
            var token = new object();
            convictionWaves[actor] = token;
            long began = Runtime.Now;
            long outward = Math.Max(1, ProjectileRuntime.Time(returning ? duration / 2 : duration));
            long step = Math.Max(1, ProjectileRuntime.Time(FrameSeconds));
            var seen = new HashSet<uint>();
            var start = Vector(origin);
            Sweep(began, 0, inward: false);

            void Sweep(long legStart, double previous, bool inward)
            {
                if (convictionWaves.GetValueOrDefault(actor) != token) return;
                if (!Active || !current())
                {
                    convictionWaves.Remove(actor);
                    return;
                }

                double fraction = Math.Clamp((Runtime.Now - legStart) / (double)outward, 0, 1);
                double front = reach * (inward ? 1 - fraction : fraction);
                double inner = Math.Min(previous, front), outer = Math.Max(previous, front);
                contacts((int)Math.Ceiling(outer), Covers, seen);

                bool Covers((int X, int Y) point)
                {
                    double distance = Dist(point, origin);
                    return distance >= inner && distance <= outer
                        && (returning || GroundSlamWave.Covers(direction, origin, point, 45, outer))
                        && TraceTerrain(start, Vector(point)) is null;
                }

                if (fraction < 1)
                {
                    Runtime.Schedule(Math.Min(Runtime.Now + step, legStart + outward), () => Sweep(legStart, front, inward));
                }
                else if (returning && !inward)
                {
                    // Each pass gets one contact per enemy. The return starts after the outer edge, including
                    // when a target stood on the turnaround during the outgoing pass.
                    seen = [];
                    long turn = Runtime.Now;
                    Runtime.Schedule(turn + Math.Min(step, outward), () => Sweep(turn, reach, inward: true));
                }
                else convictionWaves.Remove(actor);
            }
        }

        void ClearConvictionWaves() => convictionWaves.Clear();
    }
}
