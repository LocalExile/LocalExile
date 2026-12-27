using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
    readonly record struct PodVisit(ToxicPod Pod, double From, double Until)
    {
        // A displacement replaces the walk. Earlier visits have already recorded
        // coverage on the old path and cannot be tested against the new position.
        public bool Covers(SpawnedMonster monster, double at) =>
            From <= at && at < Until && (at < monster.Walk.LastDisplacementAt || Pod.Covers(monster, at));
    }

    sealed class ToxicVineSet
    {
        // Absolute index of each pod's latest visit, or -1 for slow-only pods.
        public readonly Dictionary<ToxicPod, int> Pods = new(ReferenceEqualityComparer.Instance);
        public double ResistanceUntil = double.NegativeInfinity;

        // The projectile clock can retire a pod before a damage pass samples it. Keep the
        // visits in application order for the stack cap, separate from the live movement slow.
        List<PodVisit>? visits;
        int firstLive, offset;
        double retiredThrough = double.NegativeInfinity;

        public void Enter(ToxicPod pod, double from)
        {
            int index = pod.Withered is null && pod.Loot is null ? -1 : offset + (visits?.Count ?? 0);
            if (!Pods.TryAdd(pod, index) || index < 0) return;
            (visits ??= []).Add(new(pod, from, pod.Until));
            if (pod.WitheredResistances < 0)
                Volatile.Write(ref ResistanceUntil, Math.Max(ResistanceUntil, pod.Until));
        }

        // A target can leave and re-enter between two projectile pulses.
        public void Displaced(SpawnedMonster monster, double now)
        {
            if (visits is null) return;
            foreach (var (pod, index) in Pods)
            {
                if (index < 0 || now >= pod.Until) continue;
                bool active = index >= offset && now < visits[index - offset].Until;
                if (active == pod.Covers(monster, now)) continue;
                if (active) CloseVisit(index, now);
                else
                {
                    Pods[pod] = offset + visits.Count;
                    visits.Add(new(pod, now, pod.Until));
                }
            }
        }

        void CloseVisit(int index, double now)
        {
            if (visits is null || index < offset) return;
            int i = index - offset;
            if (now < visits[i].Until) visits[i] = visits[i] with { Until = now };
        }

        public void Leave(ToxicPod pod, double now)
        {
            if (!Pods.Remove(pod, out int index) || visits is null) return;
            if (now < pod.Until) CloseVisit(index, now);
            while (firstLive < visits.Count && visits[firstLive].Until <= now)
                retiredThrough = Math.Max(retiredThrough, visits[firstLive++].Until);
            int stale = 0;
            while (stale < firstLive && visits[stale].Until <= now - 10) stale++;
            if (stale == 0) return;
            visits.RemoveRange(0, stale);
            firstLive -= stale;
            offset += stale;
        }

        public ReadOnlySpan<PodVisit> Visits(double from)
        {
            var all = CollectionsMarshal.AsSpan(visits);
            return from >= retiredThrough ? all[firstLive..] : all;
        }
    }
    static readonly RuleTable<SpawnedMonster, ToxicVineSet> ToxicVines = new();
    static volatile bool AnyToxicVines;

    static bool HasToxicWitherResistancePods(SpawnedMonster m, double now) =>
        AnyToxicVines && ToxicVines.TryGetValue(m, out var vines) && now < Volatile.Read(ref vines.ResistanceUntil);

    static DegenLootSource? EarliestToxicPodLootAt(SpawnedMonster monster, double at)
    {
        if (!ToxicVines.TryGetValue(monster, out var vines)) return null;
        DegenLootSource? earliest = null;
        lock (vines.Pods)
            foreach (var visit in vines.Visits(at))
                if (visit.Pod.Loot is { } loot && visit.Covers(monster, at))
                    earliest = DegenLootSource.Earliest(earliest, new(visit.From, loot));
        return earliest;
    }

    internal static double ToxicWalkFactor(SpawnedMonster m)
    {
        if (!ToxicVines.TryGetValue(m, out var vines)) return 1;
        lock (vines.Pods)
        {
            int sum = 0, cap = 0;
            foreach (var (pod, _) in vines.Pods)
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

        public void RainArt(ProjectileVector at, string? ao, double duration, double? radius = null, float rotation = 0,
            uint? clip = null, (uint Clip, double Seconds)? endClip = null)
        {
            if (ao is not null) Effect((int)Math.Round(at.X), (int)Math.Round(at.Y), ao, ProjectileRuntime.Time(duration), radius,
                rotation: rotation, startClip: clip,
                endClip: endClip is { } end ? (end.Clip, ProjectileRuntime.Time(end.Seconds)) : null);
        }

        public void TravelEffect((int X, int Y) from, (int X, int Y) to, string ao, double seconds)
        {
            Effect(from.X, from.Y, ao, ProjectileRuntime.Time(seconds),
                captureMovement: move => move(to.X, to.Y, (float)seconds));
        }

        void LeavePod(ToxicPod pod, SpawnedMonster m)
        {
            if (!ToxicVines.TryGetValue(m, out var vines)) return;
            lock (vines.Pods) vines.Leave(pod, Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
            if (pod.Withered is not null) m.PresentationChanged?.Invoke();
        }

        void ClearPods()
        {
            foreach (var (pod, victims) in podVictims)
                foreach (var m in victims) LeavePod(pod, m);
            podVictims.Clear();
        }

        public void PlaceToxicPod(ProjectileUse use, ProjectileVector centre, int radius, double duration,
            double dps, int slow, int cap, string? burst, double? withered = null, int witheredResistances = 0)
        {
            long previous = Runtime.Now, end = previous + Math.Max(1, ProjectileRuntime.Time(duration));
            var offense = use.Payload as ProjectileOffense;
            bool own = offense is { ActualCaster: null, FromTrapOrMine: false, FromTotem: false, Mirage: false };
            uint? source = own ? use.Owner.Id : null;
            bool playerOwned = own || offense is { Mirage: false } && (offense.FromTrapOrMine || offense.FromTotem);
            var pod = new ToxicPod(slow, cap, end / (double)ProjectileRuntime.QuantaPerSecond, withered, source,
                withered is not null && playerOwned ? Math.Min(0, witheredResistances) : 0, centre, radius,
                dps > 0 ? KillLootSupport.Read(offense?.SkillStats) : null);
            var victims = podVictims[pod] = [];
            void Tick()
            {
                long now = Runtime.Now;
                if (use.Payload is ObjectProjectileOffense && use.CanEmit?.Invoke() == false)
                {
                    foreach (var m in victims) LeavePod(pod, m);
                    podVictims.Remove(pod);
                    return;
                }
                double at = now / (double)ProjectileRuntime.QuantaPerSecond;
                double seconds = (now - previous) / (double)ProjectileRuntime.QuantaPerSecond;
                previous = now;
                foreach (var (id, monster) in Player.Area.Monsters.ToArray())
                {
                    bool inside = monster.Hostile && !monster.Dead && monster.Life > 0 && !monster.NonTargetable
                        && pod.Covers(monster, at);
                    if (!inside)
                    {
                        if (victims.Remove(monster)) LeavePod(pod, monster);
                        continue;
                    }
                    if (victims.Add(monster))
                    {
                        AnyToxicVines = true;
                        var vines = ToxicVines.GetValue(monster, _ => new());
                        lock (vines.Pods) vines.Enter(pod, at - seconds);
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
                    var burstUse = offense is null ? use : use with { Payload = offense with { MirageSource = null } };
                    Runtime.Impact(burstUse, centre, new("ToxicRainBurst", radius));
                }
            }
            Tick();
        }
    }
}

