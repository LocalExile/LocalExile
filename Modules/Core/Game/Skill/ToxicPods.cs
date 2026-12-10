using System.Runtime.CompilerServices;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Monsters are shared by the instance. Count the vines of every caster when updating movement.
    sealed class ToxicPod(int slow, int cap, double until, double? withered, uint? source, int witheredResistances,
        ProjectileVector centre, int radius, KillLootSupport? loot)
    {
        public readonly int Slow = slow, Cap = cap;
        public readonly double Until = until;
        public readonly double? Withered = withered;
        public readonly uint? Source = source;
        public readonly int WitheredResistances = witheredResistances;
        public readonly KillLootSupport? Loot = loot;
        public bool Covers(SpawnedMonster monster, double at) =>
            (ProjectileSession.Vector(monster.Walk.Position(at)) - centre).Length <= radius;
    }
    static readonly RuleTable<SpawnedMonster, Dictionary<ToxicPod, double>> ToxicVines = new();

    static DegenLootSource? EarliestToxicPodLootAt(SpawnedMonster monster, double at)
    {
        if (!ToxicVines.TryGetValue(monster, out var pods)) return null;
        DegenLootSource? earliest = null;
        lock (pods)
            foreach (var (pod, start) in pods)
                if (pod.Loot is { } loot && start <= at && at < pod.Until && pod.Covers(monster, at))
                    earliest = DegenLootSource.Earliest(earliest, new(start, loot));
        return earliest;
    }

    internal static double ToxicWalkFactor(SpawnedMonster m)
    {
        if (!ToxicVines.TryGetValue(m, out var pods)) return 1;
        lock (pods)
        {
            int sum = 0, cap = 0;
            foreach (var (pod, _) in pods)
            {
                sum += pod.Slow;
                cap = Math.Max(cap, pod.Cap);
            }
            return 1 - Math.Clamp(Math.Min(sum, cap), 0, 99) / 100d;
        }
    }

    public sealed partial class ProjectileSession
    {
        readonly Dictionary<ToxicPod, HashSet<SpawnedMonster>> podVictims = new(ReferenceEqualityComparer.Instance);
        readonly ConditionalWeakTable<SpawnedMonster, PodDamage> dotRemainders = new();
        sealed class PodDamage { public double Fraction; }

        internal void RainArt(ProjectileVector at, string? ao, double duration, double? radius = null, float rotation = 0,
            uint? clip = null, (uint Clip, double Seconds)? endClip = null)
        {
            if (ao is not null) Effect((int)Math.Round(at.X), (int)Math.Round(at.Y), ao, ProjectileRuntime.Time(duration), radius,
                rotation: rotation, startClip: clip,
                endClip: endClip is { } end ? (end.Clip, ProjectileRuntime.Time(end.Seconds)) : null);
        }

        void LeavePod(ToxicPod pod, SpawnedMonster m)
        {
            if (!ToxicVines.TryGetValue(m, out var pods)) return;
            lock (pods) pods.Remove(pod);
            if (pod.Withered is not null) m.PresentationChanged?.Invoke();
        }

        void ClearPods()
        {
            foreach (var (pod, victims) in podVictims)
                foreach (var m in victims) LeavePod(pod, m);
            podVictims.Clear();
        }

        internal void PlaceToxicPod(ProjectileUse use, ProjectileVector centre, int radius, double duration,
            double dps, int slow, int cap, string? burst, double? withered = null, int witheredResistances = 0)
        {
            long previous = Runtime.Now, end = previous + Math.Max(1, ProjectileRuntime.Time(duration));
            var offense = use.Payload as ProjectileOffense;
            uint? source = offense is { ActualCaster: null, FromTrapOrMine: false, FromTotem: false, Mirage: false }
                ? use.Owner.Id : null;
            var pod = new ToxicPod(slow, cap, end / (double)ProjectileRuntime.QuantaPerSecond, withered, source,
                source is null ? 0 : witheredResistances, centre, radius,
                dps > 0 ? KillLootSupport.Read(offense?.SkillStats) : null);
            var victims = podVictims[pod] = [];
            void Tick()
            {
                long now = Runtime.Now;
                double at = now / (double)ProjectileRuntime.QuantaPerSecond;
                double seconds = (now - previous) / (double)ProjectileRuntime.QuantaPerSecond;
                previous = now;
                foreach (var (id, monster) in Player.Area.Monsters.ToArray())
                {
                    bool inside = monster.Hostile && !monster.Dead && monster.Life > 0
                        && pod.Covers(monster, at);
                    if (!inside)
                    {
                        if (victims.Remove(monster)) LeavePod(pod, monster);
                        continue;
                    }
                    if (victims.Add(monster))
                    {
                        var vines = ToxicVines.GetValue(monster, _ => new(ReferenceEqualityComparer.Instance));
                        lock (vines) vines.Add(pod, at - seconds);
                        if (pod.Withered is not null) monster.PresentationChanged?.Invoke();
                    }
                    var carry = dotRemainders.GetValue(monster, _ => new PodDamage());
                    double total = carry.Fraction + seconds * dps
                        * MonsterDotTakenOver(monster, DamageType.Chaos, at - seconds, at, at);
                    int damage = (int)Math.Clamp(Math.Floor(total), 0, int.MaxValue);
                    carry.Fraction = total - Math.Floor(total);
                    if (damage == 0) continue;
                    uint lifeBefore = monster.Life;
                    uint shieldBefore = CaptureMonsterShieldForDotLocked(Player.Area, monster);
                    int lifeDamage = ApplyMonsterDotEnergyShieldLocked(Player.Area, monster, damage, chaos: true, AreaTime(Player));
                    var (life, stage) = lifeDamage > 0 ? TakeOwnerDamageLocked(Player, monster, lifeDamage) : (monster.Life, false);
                    monster.Life = life;
                    monster.Aggro = life > 0;
                    if (stage) CommitProjectileBossStage(this, id, monster, now);
                    if (life == 0)
                    {
                        RecordDegenLoot(Player.Area, monster, Math.Min(at, Math.BitDecrement(pod.Until)));
                        SetStats(Player, id, [(Stat.HideMiniLifeBar, 1)]);
                        if (DotDeathKind(monster, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                            World(id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                                orderKey: Player.Connection.LockstepClient ? uint.MaxValue : 0u));
                        monster.Dead = true;
                        CleanupDeadMonsterLocked(Player.Area, id, monster);
                        monster.LastHitBy = Player;
                        CollectVaalSoulAtDeathLocked(Player, monster);
                        Enqueue(() => DotKilled(Player, id, monster));
                    }
                    else if (!Player.Connection.LockstepClient)
                        World(id, InstanceProtocol.LifeUpdate(id, life));
                    ReportMonsterDotLocked(Player, id, monster, DamageType.Chaos, damage, lifeBefore, shieldBefore, at);
                }
                if (now < end) Runtime.Schedule(Math.Min(end, now + ProjectileRuntime.QuantaPerSecond / 10), Tick);
                else
                {
                    foreach (var m in victims) LeavePod(pod, m);
                    podVictims.Remove(pod);
                    RainArt(centre, burst, 1, radius);
                    Runtime.Impact(use with { Payload = ((ProjectileOffense)use.Payload!) with { MirageSource = null } }, centre, new("ToxicRainBurst", radius));
                }
            }
            Tick();
        }
    }
}

