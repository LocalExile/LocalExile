using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenarySunderEffect = 11276;
    static readonly RuleTable<SpawnedMonster, SunderWave> MercenarySunderWaves = new();

    public sealed partial class ProjectileSession
    {
        internal int SunderWaveGeneration { get; set; }
    }

    // NewSunder (ActionTypes row 464) gives the wave and its victim-centred shockwaves separate contacts.
    public sealed class SunderWave
    {
        internal const ushort Action = 0x5fdd;
        const int FirstImpactDistance = 7, WaveBaseRadius = 9, ShockwaveBaseRadius = 12;
        const int BaseStepDistance = 10, RedirectRange = 120;
        // The client times each step from a fixed 250 ms scaled by sunder_wave_delay_+% (Game.exe 0x141a748a0 and
        // 0x1413cd7bc: 250 * max(1, 100 + delay%) / 100 in integer milliseconds); it never reads base_sunder_wave_delay_ms
        // (400, or 300 for SunderAltY), so the server steps on the client's clock instead.
        const int ClientStepDelayMs = 250;

        readonly Player player;
        readonly ProjectileSession? session;
        readonly int epoch;
        readonly int? generation;
        readonly SpawnedMonster? mercenary;
        readonly int maxSegments, minimumSegments, radiusGrowth, baseRadiusPlus, shockwaveLimit;
        readonly double interval, waveScale;
        readonly int shockwaveRadius;
        readonly Func<uint, (int X, int Y), bool>? filter;
        readonly uint excluded;
        readonly uint? onlyTarget;
        readonly ISet<uint>? once;
        readonly HashSet<uint> waveTargets = [];
        readonly List<(uint Id, (int X, int Y) At)> emitters = [];
        readonly Func<int, int, int> terrain;
        (int X, int Y) centre;
        (double X, double Y) direction;
        double dueAt;
        int segments, headingSegments, redirects;

        internal bool IsShockwave { get; private set; }
        public double ShockwaveMore { get; }
        internal int ShockwaveRadius => shockwaveRadius;
        public double DueAt => dueAt;
        internal (int X, int Y) Centre => centre;
        public bool HasWaveSegments => headingSegments < maxSegments && !Superseded;

        public SunderWave(Player player, (int X, int Y) from, (int X, int Y) aim,
            IReadOnlyDictionary<uint, int> skillStats, IReadOnlyDictionary<uint, int> areaStats,
            double radiusFactor, int epoch, uint excluded, uint? onlyTarget, ISet<uint>? once,
            Func<uint, (int X, int Y), bool>? filter, bool mirage = false, SpawnedMonster? mercenary = null)
        {
            this.player = player;
            this.epoch = epoch;
            this.excluded = excluded;
            this.onlyTarget = onlyTarget;
            this.once = once;
            this.filter = filter;
            this.mercenary = mercenary;
            session = mercenary is null ? ProjectilesFor(player) : null;
            direction = GroundSlamWave.Direction(from, aim);
            if (direction == default) direction = (1, 0);
            dueAt = AreaTime(player);
            maxSegments = skillStats.GetValueOrDefault(Stat.SunderWaveMaxSteps);
            minimumSegments = skillStats.GetValueOrDefault(Stat.SunderWaveMinSteps);
            if (!mirage && mercenary is null && minimumSegments > 0) generation = ++session!.SunderWaveGeneration;
            radiusGrowth = skillStats.GetValueOrDefault(Stat.SunderWaveRadiusPlusPerStep);
            baseRadiusPlus = areaStats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus);
            interval = Math.Max(FrameMs / 1000d, StepDelayMs(skillStats.GetValueOrDefault(Stat.SunderWaveDelayPlusPct)) / 1000d);
            shockwaveLimit = skillStats.GetValueOrDefault(Stat.SunderShockwaveLimitPerCascade);
            redirects = skillStats.GetValueOrDefault(Stat.SunderNumberOfFakeChains);
            ShockwaveMore = Math.Max(0, 1 + skillStats.GetValueOrDefault(Stat.ShockwaveSlamExplosionDamagePlusPctFinal) / 100d);
            waveScale = RadiusScale(Stat.SunderWaveAreaOfEffectPlusPct);
            shockwaveRadius = Math.Max(0, (int)Math.Floor((ShockwaveBaseRadius + baseRadiusPlus) *
                RadiusScale(Stat.SunderShockwaveAreaOfEffectPlusPct)));

            double RadiusScale(uint bonus)
            {
                int specific = areaStats.GetValueOrDefault(bonus);
                int Get(uint key) => areaStats.GetValueOrDefault(key) + (key == SkillArea.Increase ? specific : 0);
                double scale = Math.Floor(100 * Math.Sqrt(SkillArea.Modifier(Get, spell: false))) / 100;
                return scale * Math.Max(0, 1 + Get(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d) * radiusFactor;
            }

            var layout = player.Layout;
            var barrier = player.Barrier;
            terrain = (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
                && layout.WalkableFor(x, y, 0) && !barrier.Contains((x, y)) ? 1 : 0;
            // The attack's contact marker is projected seven cells in front of the attacker.
            var impact = Offset(from, FirstImpactDistance);
            centre = ClientPathfinder.LineBelow(from, impact, terrain, 1, out var floor) ? floor : impact;
        }

        internal static int StepDelayMs(int delayPlusPct) => ClientStepDelayMs * Math.Max(1, 100 + delayPlusPct) / 100;

        bool Active => CurrentGameWork && session is { Active: true } && player.ProjectileActive(epoch) && player.PlayerLife > 0;
        bool Superseded => segments >= minimumSegments && (generation is int use && session is { } active
            && use != active.SunderWaveGeneration
            || mercenary is not null && MercenarySunderWaves.TryGetValue(mercenary, out var latest) && latest != this);

        public void RecordEmitter(uint id, (int X, int Y) at) => emitters.Add((id, at));

        internal async Task<bool> AppendContacts(List<(uint Id, SpawnedMonster M)> targets)
        {
            int before = targets.Count;
            while (Active)
            {
                if (emitters.Count > 0)
                {
                    using (ProjectileMutation(player))
                    {
                        if (!Active) return false;
                        AppendShockwaves(targets);
                    }
                    if (targets.Count > before) return true;
                }

                if (!HasWaveSegments || !await WaitProjectileTime(player, dueAt, epoch)) return false;

                using (ProjectileMutation(player))
                {
                    if (!Active || !AppendWaveSegment(targets)) return false;
                }
                if (targets.Count > before) return true;
            }
            return false;
        }

        internal bool NextSegment(out int radius)
        {
            radius = 0;
            if (!HasWaveSegments || segments > 0 && !TryAdvance()) return false;
            radius = Math.Max(0, (int)Math.Floor((WaveBaseRadius + baseRadiusPlus + segments * radiusGrowth) * waveScale));
            segments++;
            headingSegments++;
            dueAt += interval;
            IsShockwave = false;
            return true;
        }
        public bool AppendWaveSegment(List<(uint Id, SpawnedMonster M)> targets, bool triggerOwnerSpikes = true)
        {
            if (!NextSegment(out int radius)) return false;
            if (triggerOwnerSpikes) TriggerEarthshatterSpikesLocked(player, centre, radius, ProjectileWorldTime(player));
            Collect(targets, centre, radius);
            return true;
        }

        public void AppendShockwaves(List<(uint Id, SpawnedMonster M)> targets)
        {
            if (emitters.Count == 0) return;
            IsShockwave = true;
            foreach (var (id, at) in TakeShockwaveOrigins())
                Collect(targets, at, shockwaveRadius, id);
        }

        internal IEnumerable<(uint Id, (int X, int Y) At)> TakeShockwaveOrigins()
        {
            if (emitters.Count == 0) yield break;
            int count = Math.Min(emitters.Count, shockwaveLimit);
            var rng = AreaRng(player);
            for (int i = 0; i < count; i++)
            {
                int pick = rng.Next(i, emitters.Count);
                (emitters[i], emitters[pick]) = (emitters[pick], emitters[i]);
                yield return emitters[i];
            }
            if (redirects > 0) TryRedirect();
            emitters.Clear();
        }

        void Collect(List<(uint Id, SpawnedMonster M)> targets, (int X, int Y) at, int radius, uint emitter = 0)
        {
            if (radius <= 0) return;
            double now = ProjectileWorldTime(player);
            foreach (var (id, monster) in player.Area.MonstersNear(at, radius))
            {
                if (id == emitter || !Admits(id, monster)) continue;
                if (!IsShockwave && (waveTargets.Contains(id) || once?.Contains(id) == true)) continue;
                var position = monster.Walk.Position(now);
                if (!ClientPathfinder.InReach(at, position, 0, radius, LivingCollision.Size(monster), terrain, precision: 1)
                    || filter?.Invoke(id, position) == false) continue;
                if (!IsShockwave)
                {
                    waveTargets.Add(id);
                    once?.Add(id);
                }
                targets.Add((id, monster));
            }
        }

        internal bool WaveHit(uint id) => waveTargets.Contains(id);
        internal void MarkWaveTarget(uint id) => waveTargets.Add(id);

        internal bool Covers((int X, int Y) origin, (int X, int Y) at, int radius) =>
            ClientPathfinder.InReach(origin, at, 0, radius, 0, terrain, precision: 1);

        bool Admits(uint id, SpawnedMonster monster) => id != excluded && (onlyTarget is null || id == onlyTarget)
            && monster is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false };

        bool TryAdvance()
        {
            int distance = Math.Max(1, (int)Math.Floor((BaseStepDistance + 2 * segments + baseRadiusPlus) * waveScale));
            while (true)
            {
                var next = Offset(centre, distance);
                if (!ClientPathfinder.LineBelow(centre, next, terrain, 1))
                {
                    centre = next;
                    return true;
                }
                if (!TryRedirect(distance)) return false;
            }
        }

        (int X, int Y) Offset((int X, int Y) from, int cells) => Offset(from, direction, cells);

        static (int X, int Y) Offset((int X, int Y) from, (double X, double Y) heading, int cells) =>
            (from.X + (int)Math.Floor(heading.X * cells + .5), from.Y + (int)Math.Floor(heading.Y * cells + .5));

        bool TryRedirect(int stepDistance = 0)
        {
            if (redirects <= 0) return false;
            double now = ProjectileWorldTime(player);
            (int X, int Y)? target = null;
            int eligible = 0;
            var rng = AreaRng(player);
            if (mercenary is null)
            {
                foreach (var (id, monster) in player.Area.MonstersNear(centre, RedirectRange))
                    if (Admits(id, monster)) Consider(id, monster.Walk.Position(now));
            }
            else
                foreach (var (id, at) in MercenaryCombatTargets(AreaPlayers(player).Where(peer => !peer.Paused && peer.Connection.PlayerSent),
                             player.Area, mercenary, now))
                    Consider(id, at);

            void Consider(uint id, (int X, int Y) at)
            {
                if (waveTargets.Contains(id) || at == centre || !Covers(centre, at, RedirectRange)
                    || filter?.Invoke(id, at) == false) return;
                if (stepDistance > 0 && ClientPathfinder.LineBelow(centre,
                        Offset(centre, GroundSlamWave.Direction(centre, at), stepDistance), terrain, 1)) return;
                if (rng.Next(++eligible) == 0) target = at;
            }
            if (target is not { } heading) return false;
            direction = GroundSlamWave.Direction(centre, heading);
            headingSegments = 0;
            redirects--;
            return true;
        }
    }

    static async Task ReleaseMercenarySunder(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        ushort sequence, (int X, int Y) from, (int X, int Y) aim)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenarySunderEffect, monster.Level).Stats;
        var wave = new SunderWave(player, from, aim, stats, stats, monster.Effects.AreaScaleFactor,
            player.ProjectileEpoch, excluded: 0, onlyTarget: null, once: null, filter: null, mercenary: monster);
        MercenarySunderWaves.AddOrUpdate(monster, wave);
        var shock = attack with { Damage = attack.Damage.Scale(wave.ShockwaveMore), AreaRadius = wave.ShockwaveRadius };
        System.Diagnostics.Debug.Assert(wave.HasWaveSegments && wave.ShockwaveRadius > 0);
        bool Alive() => MonsterAreaAlive(area, id, monster) && monster.Hostile;
        bool Current(Player peer) => ReferenceEquals(peer.Area, area) && Alive();
        while (Alive() && wave.HasWaveSegments)
        {
            var view = AreaViewer(player, instance, area);
            if (view is null) return;
            double delay = wave.DueAt - AreaTime(view);
            if (delay > 0) await AreaClockDelay(area, delay);
            if (!Alive()) return;
            view = AreaViewer(player, instance, area);
            if (view is null) return;
            var peers = AreaPlayersIn(instance, area).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
            var candidates = Array.Empty<(uint Id, (int X, int Y) Position)>();
            int radius = 0;
            await SendWorldBatch(view, [], _ =>
            {
                if (Alive() && wave.NextSegment(out radius))
                    candidates = MercenaryCombatTargets(peers, area, monster, AreaTime(view)).DistinctBy(t => t.Id).ToArray();
                return null;
            });
            if (radius <= 0) return;

            var at = wave.Centre;
            var targets = candidates.Where(t => !wave.WaveHit(t.Id) && wave.Covers(at, t.Position, radius))
                .Select(t => t.Id).ToHashSet();
            HashSet<uint> contacts = [];
            if (targets.Count > 0)
                foreach (var peer in peers)
                    await MonsterPeerAreaHit(peer, area, id, monster, attack with { AreaRadius = radius }, at, radius, sequence,
                        hitOnce: contacts, coverage: pos => wave.Covers(at, pos, radius), current: () => Current(peer), targets: targets);
            if (contacts.Count == 0) continue;

            (uint Id, (int X, int Y) At)[] origins = [];
            view = AreaViewer(player, instance, area);
            if (view is null) return;
            await SendWorldBatch(view, [], _ =>
            {
                if (!Alive()) return null;
                foreach (var target in candidates.Where(target => contacts.Contains(target.Id)))
                {
                    wave.MarkWaveTarget(target.Id);
                    wave.RecordEmitter(target.Id, target.Position);
                }
                origins = wave.TakeShockwaveOrigins().ToArray();
                return null;
            });
            foreach (var (emitter, centre) in origins)
            {
                var splash = candidates.Where(t => t.Id != emitter).Select(t => t.Id).ToHashSet();
                contacts.Clear();
                foreach (var peer in AreaPlayersIn(instance, area))
                    await MonsterPeerAreaHit(peer, area, id, monster, shock, centre, wave.ShockwaveRadius, sequence,
                        hitOnce: contacts, coverage: pos => wave.Covers(centre, pos, wave.ShockwaveRadius),
                        current: () => Current(peer), targets: splash);
            }
        }
    }

    static void ScheduleMirageSunder(Player player, uint actor,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, AttackHand hand, SupportedGem admitted,
        SkillCatalog.Unarmed weapon, SkillCriticalRoll critical, (int X, int Y) from, (int X, int Y) to, double now, double damageFactor)
    {
        var session = ProjectilesFor(player);
        var area = SkillAreaStats(player, admitted.Stats, gem.Effect);
        var wave = new SunderWave(player, from, to, admitted.Stats, area, 1, player.ProjectileEpoch,
            excluded: 0, onlyTarget: null, once: null, filter: null, mirage: true);
        var attack = CaptureAreaAttack(player, gem.Id, admitted, hand, weapon, null,
            damageFactor, damageFactor, "wave") with { ProxyActor = (actor, from), MirageProxy = true };
        var shock = attack with
        {
            Phase = "shockwave",
            HitMore = attack.HitMore * wave.ShockwaveMore,
            AilmentMore = attack.AilmentMore * wave.ShockwaveMore,
        };
        bool Current() => session.Active && player.PlayerLife > 0;
        void RecordEmitter(uint id)
        {
            if (player.Area.Monsters.TryGetValue(id, out var enemy) && !enemy.Invulnerable)
                wave.RecordEmitter(id, enemy.Walk.Position(ProjectileWorldTime(player)));
        }
        void Release(IReadOnlyList<(uint Id, SpawnedMonster M)> targets, RetainedAreaAttack source, Action<uint>? onHit)
        {
            if (targets.Count == 0) return;
            var centre = wave.Centre;
            var hit = AreaSkillHitForUse(RuthlessUse.None, player, gem.Id, gem, centre, centre, immediate: true, sequence: 0xffff,
                criticalRoll: critical, triggeredCurrent: Current, scheduledSession: session, retainedAttack: source,
                contactTargets: targets.Select(t => t.Id).ToArray(), onDirectHit: onHit, allowMeleeSplash: false);
            if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled mirage Sunder must not yield.");
            hit.GetAwaiter().GetResult();
        }
        void Schedule(double when) => session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(when)), Advance);
        void Advance()
        {
            if (!Current()) return;
            var targets = new List<(uint Id, SpawnedMonster M)>();
            if (!wave.AppendWaveSegment(targets)) return;
            Release(targets, attack, RecordEmitter);
            targets.Clear();
            wave.AppendShockwaves(targets);
            Release(targets, shock, null);
            if (wave.HasWaveSegments) Schedule(wave.DueAt);
        }

        Schedule(now);
    }
}
