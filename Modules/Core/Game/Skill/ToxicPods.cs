using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Monsters are shared by the instance. Count the vines of every caster when updating movement.
    sealed class ToxicPod(int slow, int cap, double from, double until, double? withered, uint? source, int witheredResistances,
        ProjectileVector centre, int radius, KillLootSupport? loot)
    {
        public readonly int Slow = slow, Cap = cap;
        public readonly double From = from, Until = until;
        public double PaidThrough = from;
        public readonly double? Withered = withered;
        public readonly uint? Source = source;
        public readonly int WitheredResistances = witheredResistances;
        public readonly KillLootSupport? Loot = loot;
        public bool Covers((int X, int Y) cell) => (ProjectileSession.Vector(cell) - centre).Length <= radius;
        public bool Covers(SpawnedMonster monster, double at) => Covers(monster.Walk.Position(at));
    }
    readonly record struct PodVisit(ToxicPod Pod, double From, double Until)
    {
        public bool Closed { get; init; }

        // A completed visit already accounts for every crossing, including when
        // the pod expired around a stationary target. Only a live visit can move.
        public bool Covers(SpawnedMonster monster, double at) =>
            From <= at && at < Until && (Closed || at < monster.Walk.LastDisplacementAt || Pod.Covers(monster, at));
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

        void CloseVisit(int index, double now)
        {
            if (visits is null || index < offset) return;
            int i = index - offset;
            visits[i] = visits[i] with { Until = Math.Min(now, visits[i].Until), Closed = true };
        }

        public void Leave(ToxicPod pod, double now)
        {
            if (!Pods.Remove(pod, out int index) || visits is null) return;
            CloseVisit(index, now);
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
        // The live slow and Withered change immediately. The projectile pulse pays
        // only for visits since its previous payment, including visits already closed.
        sealed class PodExposure
        {
            public double? Since;
            public double ChangedAt;
            public List<(double From, double Until)>? Closed;
        }

        GameArea? podArea;
        readonly Dictionary<ToxicPod, Dictionary<SpawnedMonster, PodExposure>> podVictims = new(ReferenceEqualityComparer.Instance);
        readonly ConditionalWeakTable<SpawnedMonster, PodDamage> dotRemainders = new();
        sealed class PodDamage { public PendingDotDamage Damage; }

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

        // Covers all placements, including a first entry between pulses and pulls
        // that replace a walk without going through the knockback executor.
        void MoveAcrossPods(SpawnedMonster monster, double now)
        {
            foreach (var (pod, victims) in podVictims)
                if (now >= pod.Until) FinishPodVisit(pod, victims, monster, now);
                else if (pod.From <= now) UpdatePodVisit(pod, victims, monster, now);
        }

        // A pulse may run after both changes of team. Finish the hostile walk at conversion.
        // On return even a monster outside the pod needs a cursor past its allied steps.
        void ChangePodEligibility(SpawnedMonster monster, double now)
        {
            if (monster.Dead || monster.Life == 0 || monster.NonTargetable) return;
            foreach (var (pod, victims) in podVictims)
            {
                if (now < pod.PaidThrough) continue;
                if (!monster.Hostile) WalkAcrossPod(pod, victims, monster, Math.Min(now, pod.Until));
                victims.TryGetValue(monster, out var visit);
                if (visit is not null && now < visit.ChangedAt) continue;
                if (monster.Hostile || visit?.Since is not null)
                    SetPodCoverage(pod, victims, monster, Math.Min(now, pod.Until), visit,
                        monster.Hostile && now < pod.Until && pod.Covers(monster, now));
            }
        }

        readonly List<(double At, (int X, int Y) Cell)> podSteps = [];

        // Other effects can pay before a pulse, and a new order discards the old steps.
        // Walk every crossing once, including an exit and return within the same pulse.
        void WalkAcrossPods(SpawnedMonster monster, double now)
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.NonTargetable) return;
            foreach (var (pod, victims) in podVictims)
                if (pod.PaidThrough < now)
                {
                    WalkAcrossPod(pod, victims, monster, Math.Min(now, pod.Until));
                    if (now > pod.Until) FinishPodVisit(pod, victims, monster, now);
                }
        }

        // The area can replace the path after expiry but before the last projectile
        // pulse. Seal both a completed visit and a move into an already expired pod.
        static void FinishPodVisit(ToxicPod pod, Dictionary<SpawnedMonster, PodExposure> victims,
            SpawnedMonster monster, double now)
        {
            if (victims.TryGetValue(monster, out var visit) || pod.Covers(monster, now))
                SetPodCoverage(pod, victims, monster, pod.Until, visit, inside: false);
        }

        void WalkAcrossPod(ToxicPod pod, Dictionary<SpawnedMonster, PodExposure> victims, SpawnedMonster monster, double now)
        {
            double from = pod.PaidThrough;
            if (victims.TryGetValue(monster, out var visit)) from = Math.Max(from, visit.ChangedAt);
            if (from >= now || monster.Walk.ArrivesAt <= from) return;
            monster.Walk.Steps(from, now, podSteps);
            foreach (var step in podSteps)
            {
                bool inside = pod.Covers(step.Cell);
                if (inside != (visit?.Since is not null))
                    visit = SetPodCoverage(pod, victims, monster, step.At, visit, inside);
            }
        }

        PodExposure? UpdatePodVisit(ToxicPod pod, Dictionary<SpawnedMonster, PodExposure> victims,
            SpawnedMonster monster, double now)
        {
            bool eligible = monster.Hostile && !monster.Dead && monster.Life > 0 && !monster.NonTargetable;
            if (eligible && monster.Walk.HasPath) WalkAcrossPod(pod, victims, monster, now);
            victims.TryGetValue(monster, out var visit);
            if (visit is not null && (now < visit.ChangedAt || visit.ChangedAt >= pod.Until)) return visit;
            bool inside = eligible && pod.Covers(monster, now);
            if (inside == (visit?.Since is not null)) return visit;
            return SetPodCoverage(pod, victims, monster, now, visit, inside);
        }

        static PodExposure SetPodCoverage(ToxicPod pod, Dictionary<SpawnedMonster, PodExposure> victims,
            SpawnedMonster monster, double now, PodExposure? visit, bool inside)
        {
            visit ??= victims[monster] = new();
            visit.ChangedAt = now;
            if (inside)
            {
                visit.Since = now;
                AnyToxicVines = true;
                var vines = ToxicVines.GetOrCreateValue(monster);
                lock (vines.Pods) vines.Enter(pod, now);
                if (pod.Withered is not null) monster.PresentationChanged?.Invoke();
            }
            else if (visit.Since is double from)
            {
                if (pod.Loot is not null && from < now) (visit.Closed ??= []).Add((from, now));
                visit.Since = null;
                LeavePod(pod, monster, now);
            }
            return visit;
        }

        static void LeavePod(ToxicPod pod, SpawnedMonster m, double now)
        {
            if (!ToxicVines.TryGetValue(m, out var vines)) return;
            lock (vines.Pods) vines.Leave(pod, now);
            if (pod.Withered is not null) m.PresentationChanged?.Invoke();
        }

        void RetirePod(ToxicPod pod)
        {
            if (!podVictims.Remove(pod, out var victims)) return;
            if (podVictims.Count == 0 && podArea is { } area)
            {
                area.MonsterPlaced -= MoveAcrossPods;
                area.MonsterWalking -= WalkAcrossPods;
                area.MonsterHostilityChanged -= ChangePodEligibility;
                podArea = null;
            }
            double now = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            foreach (var (m, visit) in victims)
                if (visit.Since.HasValue) LeavePod(pod, m, now);
        }

        void ClearPods()
        {
            foreach (var pod in podVictims.Keys) RetirePod(pod);
        }

        public void PlaceToxicPod(ProjectileUse use, ProjectileVector centre, int radius, double duration,
            double dps, int slow, int cap, string? burst, double? withered = null, int witheredResistances = 0)
        {
            long previous = Runtime.Now, end = previous + Math.Max(1, ProjectileRuntime.Time(duration));
            var offense = use.Payload as ProjectileOffense;
            bool own = offense is { ActualCaster: null, FromTrapOrMine: false, FromTotem: false, Mirage: false };
            uint? source = own ? use.Owner.Id : null;
            bool playerOwned = own || offense is { Mirage: false } && (offense.FromTrapOrMine || offense.FromTotem);
            var pod = new ToxicPod(slow, cap, previous / (double)ProjectileRuntime.QuantaPerSecond,
                end / (double)ProjectileRuntime.QuantaPerSecond, withered, source,
                withered is not null && playerOwned ? Math.Min(0, witheredResistances) : 0, centre, radius,
                dps > 0 ? KillLootSupport.Read(offense?.SkillStats) : null);
            if (podArea is null)
            {
                podArea = Player.Area;
                podArea.MonsterPlaced += MoveAcrossPods;
                podArea.MonsterWalking += WalkAcrossPods;
                podArea.MonsterHostilityChanged += ChangePodEligibility;
            }
            var victims = podVictims[pod] = [];
            void Tick()
            {
                long now = Runtime.Now;
                if (use.Payload is ObjectProjectileOffense && use.CanEmit?.Invoke() == false)
                {
                    RetirePod(pod);
                    return;
                }
                double at = now / (double)ProjectileRuntime.QuantaPerSecond;
                foreach (var (id, monster) in Player.Area.Monsters.ToArray())
                {
                    var visit = UpdatePodVisit(pod, victims, monster, at);
                    if (visit is null) continue;
                    if (monster.Dead || monster.Life == 0 || monster.NonTargetable || !monster.Hostile)
                    {
                        // The area can have admitted this victim after the pulse time.
                        // UpdatePodVisit leaves that newer visit untouched.
                        if (visit.Since.HasValue) LeavePod(pod, monster, Math.Max(visit.ChangedAt, AreaTime(Player)));
                        victims.Remove(monster);
                        continue;
                    }
                    if (dps <= 0)
                    {
                        if (visit.Since is null && visit.ChangedAt <= at) victims.Remove(monster);
                        continue;
                    }
                    var carry = dotRemainders.GetOrCreateValue(monster);
                    if (visit.Closed is { Count: > 0 } closed)
                    {
                        // A walk observed on the area clock can run ahead of this projectile pulse.
                        int paid = 0;
                        while (paid < closed.Count && closed[paid].From < at)
                        {
                            var (from, until) = closed[paid];
                            carry.Damage.Accrue(monster, from, Math.Min(at, until), DamageType.Chaos, dps, Player);
                            if (until > at) { closed[paid] = (at, until); break; }
                            paid++;
                        }
                        closed.RemoveRange(0, paid);
                    }
                    if (visit.Since is double since && since < at)
                    {
                        carry.Damage.Accrue(monster, since, at, DamageType.Chaos, dps, Player);
                        visit.Since = at;
                    }
                    // Keep the crossing cursor visible during Accrue, which samples the same walk.
                    if (visit.Since is null && visit.ChangedAt <= at) victims.Remove(monster);
                    int damage = carry.Damage.Take(monster, DamageType.Chaos, out _, out double damageEnd);
                    if (damage == 0) continue;
                    uint lifeBefore = monster.Life;
                    uint shieldBefore = CaptureMonsterShieldForDotLocked(Player.Area, monster);
                    int lifeDamage = ApplyMonsterDotEnergyShieldLocked(Player.Area, monster, damage, chaos: true, AreaTime(Player));
                    uint life = monster.Life;
                    bool stage = false;
                    if (lifeDamage > 0)
                        using (new FloorDamageScope(
                            playerOwned ? FloorDamageSource.Direct(Player) : FloorDamageSource.Proxy(Player)))
                            (life, stage) = TakeOwnerDamageLocked(Player, monster, lifeDamage);
                    monster.Life = life;
                    if (!monster.EntranceGrace && !monster.NonTargetable) monster.Aggro = life > 0;
                    if (stage) CommitProjectileBossStage(this, id, monster, now);
                    if (life == 0)
                    {
                        CommitDotDeathLocked(Player.Area, id, monster, damageEnd);
                        SetStats(Player, id, [(Stat.HideMiniLifeBar, 1)]);
                        if (DotDeathKind(monster, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                            World(id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                                orderKey: Player.Connection.LockstepClient ? uint.MaxValue : 0u));
                        monster.LastHitBy = Player;
                        TryProliferateIgniteOnDotKillLocked(Player, Player, monster, at, damageEnd);
                        CollectVaalSoulAtDeathLocked(Player, monster);
                        Enqueue(() => DotKilled(Player, id, monster));
                    }
                    else if (!Player.Connection.LockstepClient)
                        World(id, InstanceProtocol.LifeUpdate(id, life));
                    ReportMonsterDotLocked(Player, id, monster, DamageType.Chaos, damage, lifeBefore, shieldBefore, at);
                }
                pod.PaidThrough = at;
                if (now < end) Runtime.Schedule(Math.Min(end, now + ProjectileRuntime.QuantaPerSecond / 10), Tick);
                else
                {
                    RetirePod(pod);
                    RainArt(centre, burst, 1, radius);
                    var burstUse = offense is null ? use : use with { Payload = offense with { MirageSource = null } };
                    Runtime.Impact(burstUse, centre, new("ToxicRainBurst", radius));
                }
            }
            Tick();
        }
    }
}

