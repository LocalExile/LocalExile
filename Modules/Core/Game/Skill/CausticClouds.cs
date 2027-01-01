using System.Runtime.CompilerServices;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public static double CausticGroundDps(Func<uint, int> get, Func<uint, int> own)
    {
        if (DamageStats.ProhibitedOverTime(DamageType.Chaos, get)) return 0;
        double increased = DamageStats.GlobalDamageIncrease(get) + get(Stat.ChaosDamagePlusPct) + get(Stat.AreaDamagePlusPct)
            + get(Stat.ProjectileDamagePlusPct) + get(Stat.DamageOverTimePlusPct) + get(Stat.ChaosDamageOverTimePlusPct)
            + get(Stat.CausticArrowDamagePlusPct) + get(Stat.CausticArrowDamageOverTimePlusPct);
        double more = ProjectileDotMore(own);
        foreach (var stat in new[]
        {
            Stat.SupportVoidManipulationChaosDamagePlusPctFinal,
            Stat.SupportRapidDecayDamageOverTimePlusPctFinal,
            Stat.SupportEfficacyDamageOverTimePlusPctFinal,
            Stat.SupportPhysChaosProjectileChaosDamageOverTimePlusPctFinal,
            Stat.SupportAreaConcentrateAreaDamagePlusPctFinal,
            Stat.CrueltyDamageOverTimePlusPctFinal,
            Stat.SupportManaforgedArrowsDamagePlusPctFinal,
        }) more *= Math.Max(0, 1 + own(stat) / 100d);
        return Math.Max(0, get(Stat.BaseChaosDamageToDealPerMinute) / 60d) * more * Math.Max(0, 1 + increased / 100)
            * Math.Max(0, 1 + ((double)get(Stat.DotMultiplierPlus) + get(Stat.ChaosDotMultiplierPlus)
                + get(Stat.DotMultiplierPlusWithBowSkills)) / 100)
            * Game.SupportedDotMore(DamageType.Chaos, get);
    }

    static readonly uint[] FireGroundMore =
    [
        Stat.SupportBurningDamagePlusPctFinal, Stat.SupportGemElementalDamagePlusPctFinal,
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal, Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal, Stat.SupportReducedDurationDamagePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal, Stat.ActiveSkillDamagePlusPctFinal,
        Stat.ActiveSkillFireDamagePlusPctFinal, Stat.ActiveSkillElementalDamagePlusPctFinal,
        Stat.UniqueReplicaTheStampedeTravelSocketedSkillDamagePlusPctFinal,
        Stat.SupportCrabTotemDamagePlusPctFinal,
    ];

    public static double FireSpellGroundDps(Player player, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster,
        IReadOnlyDictionary<uint, int> stats, double seconds, int basePerMin,
        bool mine = false, bool trap = false, bool totem = false, bool playerCaster = true)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (basePerMin <= 0 || DamageStats.ProhibitedOverTime(DamageType.Fire, Get)) return 0;
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.FireDamagePlusPct)
            + Get(Stat.ElementalDamagePlusPct) + Get(Stat.DamageOverTimePlusPct)
            + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPctWithSpells) + Get(Stat.AreaDamagePlusPct);
        if (mine || trap)
            increased += (double)Get(mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct) + Get(Stat.TrapOrMineDamagePlusPct);
        if (totem) increased += Get(Stat.TotemDamagePlusPct);
        if (own.GetValueOrDefault(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
            increased += DamageStats.SpellIncrease(Get);
        double more = DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal))
            * (playerCaster ? InspirationElementalDamageFactor(player, own) : 1);
        foreach (uint stat in FireGroundMore) more *= Math.Max(0, 1 + own.GetValueOrDefault(stat) / 100d);
        if (mine || trap)
        {
            foreach (uint stat in new[]
            {
                Stat.SupportTrapAndMineDamagePlusPctFinal, Stat.SupportTrapDamagePlusPctFinal,
                Stat.SupportGemMineDamagePlusPctFinal, Stat.SupportRemoteMine2DamagePlusPctFinal,
                Stat.SupportClustertrapDamagePlusPctFinal, Stat.SupportMultithrowDamagePlusPctFinal,
                Stat.SupportLocusMineDamagePlusPctFinal,
            }) more *= Math.Max(0, 1 + own.GetValueOrDefault(stat) / 100d);
            more *= Math.Max(0, 1 + Get(Stat.SkitterbotsTrapMineDamagePlusPctFinal) / 100d);
        }
        if (totem)
            more *= Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportAdditionalTotemDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportFocusedBallistaTotemDamagePlusPctFinal) / 100d);
        double dotMultiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d);
        double dps = basePerMin / 60d * Math.Max(0, 1 + increased / 100d) * more * dotMultiplier
            * Game.SupportedDotMore(DamageType.Fire, Get);
        return new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Fire, dps, seconds)).DamagePerSecond;
    }

    // 3.29.3c 0x142196f20 lays burning patches of radius 6..7 cells every 5 cells along Flame Dash's from -> to segment
    // when 0x02c8 arrives. Register the matching server fire DamageGround segment without spawning a duplicate visual.
    internal static void PlaceFlameDashGround(Player player, (int X, int Y) from, (int X, int Y) to,
        ushort skillId, int effect, double now, IReadOnlyDictionary<uint, int>? casterOverride = null,
        IReadOnlyDictionary<uint, int>? ownOverride = null, bool proxy = false, bool mine = false, bool trap = false,
        TotemState.Totem? totem = null, double damageMore = 1)
    {
        var own = ownOverride ?? SupportedSkill(player, skillId).Stats;
        var caster = casterOverride ?? CharacterPlayerStats(player);
        var stats = SkillAreaStats(player, own, effect, caster);
        double seconds = FlameDashGroundSeconds(player, skillId, effect, own, caster);
        int radius = SkillArea.Radius(7, key => stats.GetValueOrDefault(key), spell: true);
        double dps = FireSpellGroundDps(player, own, caster, stats, seconds,
            own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute), mine, trap, totem is not null) * damageMore;
        if (dps <= 0 || seconds <= 0 || radius <= 0) return;
        var loot = KillLootSupport.Read(own);

        void Commit(GameArea area)
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) return;
            using (ProjectileMutation(player))
            {
                var session = ProjectilesFor(player);
                if (session.Active)
                    session.AddBurningGroundSegment(new(from.X, from.Y), new(to.X, to.Y), radius, seconds, dps,
                        ProjectileRuntime.Time(now), loot, proxy: proxy, totem: totem);
            }
        }
        var area = player.Area;
        if (area.Driven && !area.Owned) area.Defer(Commit);
        else Commit(area);
    }

    public static double PlaceCompanionFlameDashGround(ProjectileSession session, (int X, int Y) from, (int X, int Y) to,
        ushort skill, int effect, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, double damageMore = 1)
    {
        if (!session.Active || from == to) return 0;
        var player = session.Player;
        var stats = NonPlayerSkillAreaStats(player, own, effect, caster);
        double seconds = FlameDashGroundSeconds(player, skill, effect, own, caster);
        int radius = SkillArea.Radius(7, stats.GetValueOrDefault, spell: true);
        double dps = FireSpellGroundDps(player, own, caster, stats, seconds,
            own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute), playerCaster: false) * damageMore;
        if (dps > 0 && radius > 0 && seconds > 0)
            session.AddBurningGroundSegment(ProjectileSession.Vector(from), ProjectileSession.Vector(to), radius, seconds, dps,
                session.Runtime.Now, KillLootSupport.Read(own));
        return seconds;
    }

    public sealed partial class ProjectileSession
    {
        enum FlameWallBurn { None, Primary, Secondary }

        sealed record DamageGround(ProjectileSession Source, ProjectileVector Centre, double Radius, long Start, long End,
            DamageType Type, double Dps, Visual? Visual, uint ChillSource, IReadOnlyDictionary<uint, int>? ChillStats,
            KillLootSupport? Loot)
        {
            public readonly HashSet<SpawnedMonster> Chilled = [];
            public ProjectileVector CurrentCentre = Centre;
            public ProjectileVector? SegmentEnd { get; init; }
            public GroundMovement? Movement { get; init; }
            public SpawnedMonster? MotionAnchor { get; init; }
            public bool Desecrated { get; init; }
            /// <summary>The skill that placed it (the ambient damage source's when it was placed), for damage
            /// reports.</summary>
            public string? Skill { get; init; } = DamageSourceScope.Current?.Skill;
            public int TarSlow { get; set; }
            public int OilSlow { get; set; }
            public readonly Dictionary<SpawnedMonster, (long Start, long Through)>? Contacts = Dps > 0 ? [] : null;

            public long End { get; set; } = End;
            public double StartRadius { get; init; }
            public long Linger { get; init; }
            public FlameWallBurn WallBurn { get; init; }
            public PlacedSkills.Ground? Placement { get; init; }
            public SiphoningLinks? Siphoning { get; init; }
            public bool Proxy { get; init; }
            public TotemState.Totem? Totem { get; init; }
            public bool Registered;
            public Dictionary<SpawnedMonster, (uint Id, long Since, long Until)>? Residue;

            public void Mark(uint id, SpawnedMonster monster, long since)
            {
                var residue = Residue ??= [];
                long until = since + Linger;
                if (residue.TryGetValue(monster, out var old) && old.Id == id && since <= old.Until)
                {
                    since = Math.Min(since, old.Since);
                    until = Math.Max(until, old.Until);
                }
                residue[monster] = (id, since, until);
            }
        }

        static double GroundRadiusAt(DamageGround ground, long at)
        {
            if (ground.StartRadius <= 0 || ground.StartRadius >= ground.Radius || ground.End <= ground.Start)
                return ground.Radius;
            double progress = Math.Clamp((double)(at - ground.Start) / (ground.End - ground.Start), 0d, 1d);
            return ground.StartRadius + (ground.Radius - ground.StartRadius) * progress;
        }

        static bool GroundCoversPoint(DamageGround ground, ProjectileVector point, double radius)
        {
            if (ground.SegmentEnd is not { } end)
                return (point - ground.CurrentCentre).Length <= radius;
            double ax = ground.CurrentCentre.X, ay = ground.CurrentCentre.Y;
            double dx = end.X - ax, dy = end.Y - ay;
            double lenSq = dx * dx + dy * dy;
            double t = lenSq > 0 ? Math.Clamp(((point.X - ax) * dx + (point.Y - ay) * dy) / lenSq, 0d, 1d) : 0d;
            double px = ax + dx * t - point.X, py = ay + dy * t - point.Y;
            return px * px + py * py <= radius * radius;
        }

        sealed class GroundDamageCarry
        {
            public double Fire, Cold, Chaos, Physical, Desecrated, WallPrimary, WallSecondary, Siphoning;
        }

        sealed class AreaDamageGrounds
        {
            public readonly List<DamageGround> Grounds = [];
            public readonly ConditionalWeakTable<SpawnedMonster, GroundDamageCarry> Remainders = new();
            public long Previous, Next;
        }

        static readonly RuleTable<GameArea, AreaDamageGrounds> DamageGroundsByArea = new();
        static readonly long DamageGroundInterval = ProjectileRuntime.QuantaPerSecond / 10;
        GameArea? damageGroundArea;
        bool groundFallbackScheduled;

        internal static DegenLootSource? EarliestDamageGroundLootAt(GameArea area, SpawnedMonster monster, double at)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return null;
            long sample = ProjectileRuntime.Time(at);
            var point = Vector(monster.Walk.Position(at));
            DegenLootSource? earliest = null;
            foreach (var ground in state.Grounds)
                if (ground.Loot is { } loot && ground.Contacts is { } contacts && contacts.TryGetValue(monster, out var contact)
                    && contact.Start <= sample && ActiveDamageGround(ground)
                    && (sample < ground.End && GroundCoversPoint(ground, point, GroundRadiusAt(ground, sample))
                        || ground.Residue is { } residue && residue.TryGetValue(monster, out var mark)
                            && mark.Since <= sample && sample < mark.Until))
                    earliest = DegenLootSource.Earliest(earliest, new(contact.Start / (double)ProjectileRuntime.QuantaPerSecond, loot));
            return earliest;
        }

        static bool ActiveDamageGround(DamageGround ground) => ground.Source.Active
            && (ground.Totem is not { } totem || SpellTotemCurrent(ground.Source.Player, totem))
            && (ground.Placement is not { } placement || !placement.Cancelled && ground.Source.Player.PlayerLife > 0)
            && (ground.Siphoning is null || ground.Source.Player.PlayerLife > 0)
            && (ground.MotionAnchor is not { } actor || !actor.Dead && actor.Life > 0
                && ReferenceEquals(ground.Source.Player.Area.Monsters.GetValueOrDefault(actor.ObjectId), actor));

        internal static bool OnBurningDamageGround(GameArea area, SpawnedMonster target, double now)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return false;
            long at = ProjectileRuntime.Time(now);
            var atCell = Vector(target.Walk.Position(now));
            foreach (var ground in state.Grounds)
            {
                if (ground.Type != DamageType.Fire || ground.Dps <= 0 || !ActiveDamageGround(ground) || ground.Start > at) continue;
                if (at < ground.End && GroundCoversPoint(ground, atCell, ground.Radius)) return true;
                if (ground.Residue is { } residue && residue.TryGetValue(target, out var mark)
                    && mark.Since <= at && at < mark.Until)
                    return true;
            }
            return false;
        }

        internal static bool OnOwnedChillingDamageGround(Player owner, (int X, int Y) position, double now)
        {
            if (!DamageGroundsByArea.TryGetValue(owner.Area, out var state)) return false;
            long at = ProjectileRuntime.Time(now);
            var point = Vector(position);
            return state.Grounds.Any(ground => ground.ChillStats is not null && ground.Start <= at && at < ground.End
                && ReferenceEquals(ground.Source.Player, owner) && ActiveDamageGround(ground)
                && GroundCoversPoint(ground, point, GroundRadiusAt(ground, at)));
        }

        internal static bool OnChillingDamageGround(GameArea area, SpawnedMonster target, double now)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return false;
            long at = ProjectileRuntime.Time(now);
            var atCell = Vector(target.Walk.Position(now));
            foreach (var ground in state.Grounds)
            {
                if (ground.ChillStats is null || !ActiveDamageGround(ground) || ground.Start > at || at >= ground.End) continue;
                if (GroundCoversPoint(ground, atCell, GroundRadiusAt(ground, at))) return true;
            }
            return false;
        }

        void ClearDamageGrounds()
        {
            if (damageGroundArea is not { } area) return;
            damageGroundArea = null;
            groundFallbackScheduled = false;
            // Chills and siphoning links survive a parked driver. Capture the old state before
            // a rules reload empties its table. Visual retirement has its own driver check.
            if (!DamageGroundsByArea.TryGetValue(area, out var state)) return;
            if (area.Driven && !area.Owned) area.Defer(a => RemoveDamageGrounds(a, state));
            else RemoveDamageGrounds(area, state);
        }

        void RemoveDamageGrounds(GameArea area, AreaDamageGrounds state)
        {
            for (int i = state.Grounds.Count - 1; i >= 0; i--)
            {
                var ground = state.Grounds[i];
                if (!ReferenceEquals(ground.Source, this)) continue;
                state.Grounds.RemoveAt(i);
                ground.Registered = false;
                RemoveDamageGround(area, ground);
            }
            if (state.Grounds.Count == 0) state.Remainders.Clear();
        }

        static void RemoveDamageGround(GameArea area, DamageGround ground)
        {
            RemoveSiphoningLinks(area, ground);
            foreach (var monster in ground.Chilled)
                RemoveGroundChill(ground, monster, ProjectileWorldTime(ground.Source.Player));
            ground.Chilled.Clear();
            if (ground.Visual is not { Ended: false } visual) return;
            var source = ground.Source;
            bool made = visual.End();
            if (!source.Active)
            {
                // A retired session cannot run its output queue. Invalidate owns the same visual
                // in unremoved, including when its create is still being written.
                source.RemoveInactive(visual, made);
                source.unremoved.TryRemove(new(visual.Id, visual));
                return;
            }
            if (area.Owned && area.Driven)
            {
                if (!source.unremoved.TryRemove(new(visual.Id, visual))) return;
                if (!source.Player.UntrackProjectileObject(visual.Id, visual.Registration) || !made) return;
                if (visual.ClaimRemoval()) RemoveFromArea(visual);
                return;
            }
            source.RemoveVisual(visual, () =>
            {
                if (!source.Player.UntrackProjectileObject(visual.Id, visual.Registration) || !made) return null;
                byte[] remove = InstanceProtocol.RemoveObject(visual.Id);
                return visual.GroundEffect ? [InstanceEntities.GroundEffectUpdate(visual.Id, 0, 0f), remove] : [remove];
            });
        }

        static void RemoveGroundChill(DamageGround ground, SpawnedMonster monster, double now)
        {
            monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, ground.ChillSource);
            EndGlacialCageAuraChill(monster, ground.Source.Player.Id, ground.ChillSource, now);
        }

        internal void PlaceCausticCloud(ProjectileVector centre, ProjectileOffense.CausticCloudSpec spec, KillLootSupport loot) =>
            PlaceDamageGround(centre, spec.Radius, spec.Duration, DamageType.Chaos, spec.Dps, Runtime.Now, spec.ArtVariation, loot: loot);

        public void PlaceDamageGround(ProjectileVector centre, double radius, double seconds, DamageType type,
            double dps, long start, int artVariation = 0, IReadOnlyDictionary<uint, int>? chillStats = null,
            double linger = 0, KillLootSupport? loot = null, bool proxy = false, TotemState.Totem? totem = null,
            bool desecrated = false, int tarSlow = 0, int oilSlow = 0, SpawnedMonster? motionAnchor = null, string? groundArt = null)
        {
            if (radius <= 0 || seconds <= 0 || dps <= 0 && chillStats is null && tarSlow <= 0 && oilSlow <= 0) return;
            var kind = GroundKindOf(groundArt ?? (oilSlow > 0 ? "Oil" : tarSlow > 0 ? "Tar" : desecrated ? "Desecration" : type switch
            {
                DamageType.Fire => "Fire",
                DamageType.Cold => "Maelstorm",
                DamageType.Physical => "Blood",
                _ => "CausticCloud",
            }), artVariation);
            var visual = CreateDamageGroundVisual(centre, radius, seconds, kind);
            var placed = AddDamageGround(centre, radius, seconds, type, dps, start, visual, chillStats,
                desecrated: desecrated, linger: ProjectileRuntime.Time(linger), loot: loot, proxy: proxy, totem: totem, motionAnchor: motionAnchor);
            placed.TarSlow = tarSlow;
            placed.OilSlow = oilSlow;
        }

        Visual? CreateDamageGroundVisual(ProjectileVector centre, double radius, double seconds, GroundKind? kind)
        {
            Visual? visual = null;
            if (kind is { Art.Length: > 0 })
            {
                uint id = Player.TakeObjectId();
                visual = unremoved[id] = new Visual(id, default, Player.Area) { GroundEffect = !kind.UseEffectObject };
                visual.Registration = Player.RegisterProjectileObject(id,
                    visual.GroundEffect ? InstanceEntities.GroundEffectUpdate(id, 0, 0f) : null);
                float scale = kind.ArtCells > 0 ? (float)(radius / kind.ArtCells) : 1;
                int x = (int)Math.Round(centre.X), y = (int)Math.Round(centre.Y);
                Create(id, () =>
                {
                    if (!visual.TryCreate()) return null;
                    return kind.UseEffectObject
                        ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                            new EffectObject(x, y, kind.Art) { Flags0 = EffectObject.FixedRotation, Scale = scale }.Blob())
                        : InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                            new GroundEffectObject(x, y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 0 }.Blob());
                }, wake: true);
            }
            return visual;
        }

        internal static (int Tar, int Oil) GroundSlow(GameArea area, SpawnedMonster monster, double now)
        {
            if (!monster.Hostile || !DamageGroundsByArea.TryGetValue(area, out var state)) return (0, 0);
            long at = ProjectileRuntime.Time(now);
            var point = Vector(monster.Walk.Position(now));
            int slow = 0, oil = 0;
            foreach (var ground in state.Grounds)
                if ((ground.TarSlow > slow || ground.OilSlow > oil) && ground.Start <= at && at < ground.End
                    && ActiveDamageGround(ground) && GroundCoversPoint(ground, point, ground.Radius))
                {
                    slow = Math.Max(slow, ground.TarSlow);
                    oil = Math.Max(oil, ground.OilSlow);
                }
            return (slow, oil);
        }

        internal void AddBurningGroundSegment(ProjectileVector from, ProjectileVector to, double radius,
            double seconds, double dps, long start, KillLootSupport loot, bool proxy = false,
            TotemState.Totem? totem = null) =>
            AddDamageGround(from, radius, seconds, DamageType.Fire, dps, start, segmentEnd: to, loot: loot,
                proxy: proxy, totem: totem);

        internal void AddChillingGround((int X, int Y) centre, int radius, double seconds, IReadOnlyDictionary<uint, int> stats,
            bool proxy = false)
        {
            if (Active && radius > 0 && seconds > 0)
                AddDamageGround(Vector(centre), radius, seconds, DamageType.Cold, dps: 0, Runtime.Now, chillStats: stats, proxy: proxy);
        }

        internal void AddPlacedBurningGround(PlacedSkills.Ground placement, GroundKind? kind)
        {
            var centre = Vector(placement.At);
            double seconds = placement.Until - placement.Created;
            var visual = CreateDamageGroundVisual(centre, placement.Radius, seconds, kind);
            AddDamageGround(centre, placement.Radius, seconds, DamageType.Fire, placement.DamagePerSecond,
                ProjectileRuntime.Time(placement.Created), visual, placement: placement);
        }

        DamageGround AddDamageGround(ProjectileVector centre, double radius, double seconds, DamageType type,
            double dps, long start, Visual? visual = null, IReadOnlyDictionary<uint, int>? chillStats = null,
            GroundMovement? movement = null, bool desecrated = false, ProjectileVector? segmentEnd = null,
            long linger = 0, FlameWallBurn wallBurn = FlameWallBurn.None, PlacedSkills.Ground? placement = null,
            SiphoningLinks? siphoning = null, KillLootSupport? loot = null, double startRadius = 0, bool proxy = false, SpawnedMonster? motionAnchor = null,
            TotemState.Totem? totem = null)
        {
            var area = Player.Area;
            var state = DamageGroundsByArea.GetOrCreateValue(area);
            start = Math.Max(start, Math.Max(Runtime.Now, state.Grounds.Count == 0 ? 0 : state.Previous));
            long end = start + Math.Max(1, ProjectileRuntime.Time(seconds));
            uint chillSource = chillStats is null ? 0 : visual?.Id ?? Player.TakeObjectId();
            if (movement is { Limit: > 0 })
            {
                var matching = state.Grounds.Where(g => ReferenceEquals(g.Source, this)
                    && g.Movement?.Effect == movement.Effect).ToArray();
                foreach (var oldest in matching.Take(matching.Length - movement.Limit + 1))
                {
                    state.Grounds.Remove(oldest);
                    oldest.Registered = false;
                    RemoveDamageGround(area, oldest);
                }
            }
            var ground = new DamageGround(this, centre, radius, start, end, type, dps, visual, chillSource, chillStats, loot)
            {
                StartRadius = startRadius,
                MotionAnchor = motionAnchor,
                Movement = movement, Desecrated = desecrated, SegmentEnd = segmentEnd, Linger = linger, WallBurn = wallBurn,
                Placement = placement,
                Siphoning = siphoning,
                Proxy = proxy,
                Totem = totem,
            };
            RegisterDamageGround(area, state, ground, start, end);
            return ground;
        }

        void RegisterDamageGround(GameArea area, AreaDamageGrounds state, DamageGround ground, long start, long end)
        {
            damageGroundArea = area;
            if (state.Grounds.Count == 0)
            {
                state.Previous = start;
                state.Next = start + DamageGroundInterval;
            }
            ground.Registered = true;
            state.Grounds.Add(ground);
            state.Next = Math.Min(state.Next, end);
            if (!AreaRunsGame(Player) && !groundFallbackScheduled)
            {
                groundFallbackScheduled = true;
                Runtime.Schedule(Math.Max(Runtime.Now + 1, state.Next), TickFallbackDamageGrounds);
            }
        }

        void TickFallbackDamageGrounds()
        {
            if (damageGroundArea is not { } area || !DamageGroundsByArea.TryGetValue(area, out var state)
                || AreaRunsGame(Player))
            {
                groundFallbackScheduled = false;
                return;
            }
            AdvanceDamageGrounds(area, Runtime.Now);
            groundFallbackScheduled = state.Grounds.Any(ground => ReferenceEquals(ground.Source, this));
            if (groundFallbackScheduled) Runtime.Schedule(Math.Max(Runtime.Now + 1, state.Next), TickFallbackDamageGrounds);
        }

        internal static void AdvanceAreaDamageGrounds(GameArea area) => AdvanceDamageGrounds(area, ProjectileRuntime.Time(area.Time));

        static void AdvanceDamageGrounds(GameArea area, long now)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0 || now < state.Next) return;
            long previous = state.Previous;
            var boundaries = new SortedSet<long> { now };
            foreach (var ground in state.Grounds)
            {
                if (previous < ground.Start && ground.Start < now) boundaries.Add(ground.Start);
                if (previous < ground.End && ground.End < now) boundaries.Add(ground.End);
                if (ground.Residue is { } residue)
                    foreach (var (_, since, until) in residue.Values)
                    {
                        if (previous < since && since < now) boundaries.Add(since);
                        if (previous < until && until < now) boundaries.Add(until);
                    }
            }
            foreach (long through in boundaries)
            {
                if (through > previous) ApplyDamageGrounds(area, state, previous, through);
                previous = through;
            }
            state.Previous = now;
            state.Next = now + DamageGroundInterval;
            for (int i = state.Grounds.Count - 1; i >= 0; i--)
            {
                var ground = state.Grounds[i];
                if (now < ground.End && ActiveDamageGround(ground))
                {
                    state.Next = Math.Min(state.Next, ground.End);
                    continue;
                }
                RemoveDamageGround(area, ground);
                if (ActiveDamageGround(ground) && ground.Residue is { } residue)
                {
                    foreach (var (monster, mark) in residue)
                        if (mark.Until <= now || !DamageGroundTarget(monster)
                            || area.Monsters.GetValueOrDefault(mark.Id) != monster)
                            residue.Remove(monster);
                    if (residue.Count > 0)
                    {
                        foreach (var (_, _, until) in residue.Values) state.Next = Math.Min(state.Next, until);
                        continue;
                    }
                }
                state.Grounds.RemoveAt(i);
                ground.Registered = false;
            }
            if (state.Grounds.Count == 0) state.Remainders.Clear();
        }

        sealed class GroundExposure(SpawnedMonster monster)
        {
            public readonly SpawnedMonster Monster = monster;
            public DamageGround? Fire, Cold, Chaos, Physical, Desecrated, WallPrimary, WallSecondary, Siphoning;
            public DegenLootSource? Loot;

            public void Consider(DamageGround ground, long from, long to)
            {
                if (ground.Contacts is { } contacts)
                {
                    long start = contacts.TryGetValue(Monster, out var contact) && contact.Through == from ? contact.Start : from;
                    contacts[Monster] = (start, to);
                    if (ground.Loot is { } loot)
                        Loot = DegenLootSource.Earliest(Loot, new(start / (double)ProjectileRuntime.QuantaPerSecond, loot));
                }
                switch (ground.Type)
                {
                    case DamageType.Fire:
                        if (ground.WallBurn == FlameWallBurn.Primary)
                        {
                            if (ground.Dps > (WallPrimary?.Dps ?? 0)) WallPrimary = ground;
                        }
                        else if (ground.WallBurn == FlameWallBurn.Secondary)
                        {
                            if (ground.Dps > (WallSecondary?.Dps ?? 0)) WallSecondary = ground;
                        }
                        else if (ground.Dps > (Fire?.Dps ?? 0)) Fire = ground;
                        break;
                    case DamageType.Cold:
                        if (ground.Siphoning is not null)
                        {
                            if (ground.Dps > (Siphoning?.Dps ?? 0)) Siphoning = ground;
                        }
                        else if (ground.Dps > (Cold?.Dps ?? 0)) Cold = ground;
                        break;
                    case DamageType.Chaos:
                        if (ground.Desecrated)
                        {
                            if (ground.Dps > (Desecrated?.Dps ?? 0)) Desecrated = ground;
                        }
                        else if (ground.Dps > (Chaos?.Dps ?? 0)) Chaos = ground;
                        break;
                    case DamageType.Physical:
                        if (ground.Dps > (Physical?.Dps ?? 0)) Physical = ground;
                        break;
                }
            }
        }

        static bool DamageGroundTarget(SpawnedMonster monster) =>
            monster is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, NonTargetable: false }
            && monster.Effects[Stat.BaseCannotBeDamaged] == 0;

        static void ApplyDamageGrounds(GameArea area, AreaDamageGrounds state, long from, long to)
        {
            double at = to / (double)ProjectileRuntime.QuantaPerSecond;
            double seconds = (to - from) / (double)ProjectileRuntime.QuantaPerSecond;
            var exposures = new SortedDictionary<uint, GroundExposure>();
            var siphoningTargets = new Dictionary<DamageGround, List<KeyValuePair<uint, SpawnedMonster>>>();
            var claimed = new HashSet<(Player Owner, uint Target)>();
            for (int index = state.Grounds.Count - 1; index >= 0; index--)
            {
                var field = state.Grounds[index];
                if (field.Siphoning is null || !ActiveDamageGround(field) || from < field.Start || from >= field.End) continue;
                var targets = SelectSiphoningTargets(area, field, at);
                var owner = field.Source.Player;
                if (targets.Any(target => claimed.Contains((owner, target.Key))))
                {
                    state.Grounds.RemoveAt(index);
                    field.Registered = false;
                    RemoveDamageGround(area, field);
                    continue;
                }
                foreach (var target in targets) claimed.Add((owner, target.Key));
                siphoningTargets.Add(field, targets);
            }
            foreach (var ground in state.Grounds)
            {
                if (ground.TarSlow > 0 || ground.OilSlow > 0 || !ActiveDamageGround(ground) || from < ground.Start) continue;
                if (ground.Residue is { } residue)
                    foreach (var (monster, mark) in residue)
                    {
                        if (from >= mark.Until || !DamageGroundTarget(monster)
                            || area.Monsters.GetValueOrDefault(mark.Id) != monster)
                            residue.Remove(monster);
                        else if (from >= mark.Since)
                            Expose(mark.Id, monster, ground);
                    }
                if (from >= ground.End) continue;
                if (ground.Movement is not null) MoveColdGround(area, ground, at, seconds);
                if (ground.MotionAnchor is { } anchor)
                {
                    var spot = anchor.Walk.Position(at);
                    if (ground.CurrentCentre != Vector(spot))
                    {
                        ground.CurrentCentre = Vector(spot);
                        if (ground.Visual is { } moving)
                            ground.Source.World(moving.Id, InstanceProtocol.MoveTo(moving.Id, spot.X, spot.Y,
                                (float)seconds, InstanceProtocol.FollowTerrain));
                    }
                }
                var linked = siphoningTargets.GetValueOrDefault(ground);
                if (linked is not null) ApplySiphoningTargets(area, ground, at, linked);
                double chillLeft = (ground.End - to) / (double)ProjectileRuntime.QuantaPerSecond;
                if (linked is null) chillLeft = Math.Min(.2, chillLeft);
                double radius = GroundRadiusAt(ground, to);
                bool Covers(SpawnedMonster monster) => DamageGroundTarget(monster)
                    && (linked is not null ? linked.Any(target => ReferenceEquals(target.Value, monster))
                        : GroundCoversPoint(ground, Vector(monster.Walk.Position(at)), radius));
                if (ground.ChillStats is not null)
                    ground.Chilled.RemoveWhere(monster =>
                    {
                        if (chillLeft > 0 && Covers(monster)) return false;
                        RemoveGroundChill(ground, monster, at);
                        return true;
                    });
                (double queryX, double queryY, double queryRadius) = ground.SegmentEnd is { } end
                    ? ((ground.CurrentCentre.X + end.X) * 0.5, (ground.CurrentCentre.Y + end.Y) * 0.5,
                        (end - ground.CurrentCentre).Length * 0.5 + radius)
                    : (ground.CurrentCentre.X, ground.CurrentCentre.Y, radius);
                foreach (var (id, monster) in linked ?? area.MonstersNear((queryX, queryY), queryRadius))
                {
                    if (!Covers(monster)) continue;
                    if (ground.ChillStats is { } chill && chillLeft > 0)
                    {
                        uint owner = ground.Source.Player.Id;
                        int ChillStat(uint key)
                        {
                            int value = PanelStats.Of(key, chill.GetValueOrDefault);
                            return linked is null && key == Stat.VirtualChillEffectPlusPct
                                ? ActorScale.Saturate((long)value + chill.GetValueOrDefault(Stat.ChilledGroundEffectPlusPct))
                                : value;
                        }
                        var applied = monster.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Chill, ground.ChillSource, chillLeft, at,
                            ChillStat, key => monster.Effects[key],
                            linked is null && chill.GetValueOrDefault(Stat.ChilledGroundBaseMagnitudeOverride) is > 0 and var magnitude
                                ? magnitude : null,
                            coldTakenFromChill: linked is null && ChillingAreaIncreasesColdTaken(chill), owner: owner);
                        if (applied is not null)
                            ground.Chilled.Add(monster);
                        else
                        {
                            ground.Chilled.Remove(monster);
                            EndGlacialCageAuraChill(monster, owner, ground.ChillSource, at);
                        }
                    }
                    if (ground.Dps <= 0) continue;
                    if (ground.Linger > 0)
                        ground.Mark(id, monster, to);
                    Expose(id, monster, ground);
                }
                if (ground.Contacts is { } contacts)
                    foreach (var (monster, contact) in contacts)
                        if (contact.Through != to) contacts.Remove(monster);
            }

            void Expose(uint id, SpawnedMonster monster, DamageGround ground)
            {
                if (!exposures.TryGetValue(id, out var exposure)) exposures.Add(id, exposure = new(monster));
                exposure.Consider(ground, from, to);
            }

            foreach (var (id, exposure) in exposures)
            {
                var monster = exposure.Monster;
                var carry = state.Remainders.GetOrCreateValue(monster);
                DamageGround? winner = null;
                long firstContact = long.MaxValue;
                int Accrue(DamageGround? ground, ref double fraction)
                {
                    if (ground is null) return 0;
                    double applied = seconds * ground.Dps * MonsterDotTakenOver(monster, ground.Type, at - seconds, at, at);
                    long contact = ground.Contacts?[monster].Start ?? from;
                    if (applied > 0 && contact < firstContact)
                    {
                        winner = ground;
                        firstContact = contact;
                    }
                    double total = fraction + applied;
                    double whole = Math.Floor(total);
                    fraction = total - whole;
                    return (int)Math.Clamp(whole, 0, int.MaxValue);
                }
                int fire = Accrue(exposure.Fire, ref carry.Fire);
                int cold = Accrue(exposure.Cold, ref carry.Cold);
                int chaos = Accrue(exposure.Chaos, ref carry.Chaos);
                int physical = Accrue(exposure.Physical, ref carry.Physical);
                int desecrated = Accrue(exposure.Desecrated, ref carry.Desecrated);
                int wallPrimary = Accrue(exposure.WallPrimary, ref carry.WallPrimary);
                int wallSecondary = Accrue(exposure.WallSecondary, ref carry.WallSecondary);
                int siphoning = Accrue(exposure.Siphoning, ref carry.Siphoning);
                int damage = ActorScale.Saturate((long)fire + cold + chaos + physical + desecrated + wallPrimary + wallSecondary + siphoning);
                if (damage == 0) continue;
                StoreBrineRotLocked(monster, damage);
                uint lifeBefore = monster.Life;
                uint shieldBefore = CaptureMonsterShieldForDotLocked(area, monster);
                int lifeDamage = AbsorbMonsterEnergyShieldLocked(area, monster, damage, ActorScale.Saturate((long)chaos + desecrated), at);
                if (lifeDamage <= 0 && !GameEvents.MonsterDamageOverTime.Any) continue;
                if (winner is null) continue;
                var source = winner.Source;
                var player = source.Player;
                if (lifeDamage <= 0)
                {
                    ReportGroundDotsLocked(player, id, monster, exposure, physical, fire, cold,
                        chaos, desecrated, wallPrimary, wallSecondary, siphoning,
                        lifeBefore, shieldBefore, at);
                    continue;
                }
                var (life, stage) = TakeOwnerDamageLocked(player, monster, lifeDamage);
                monster.Life = life;
                monster.Aggro = life > 0;
                if (stage) CommitProjectileBossStage(source, id, monster, to);
                if (life == 0)
                {
                    if (exposure.Loot is { } loot) RecordDegenLoot(area, monster, at, loot);
                    SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
                    if (DotDeathKind(monster, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                        source.World(id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                            orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u));
                    monster.Dead = true;
                    monster.LastHitBy = player;
                    CleanupDeadMonsterLocked(area, id, monster);
                    CollectVaalSoulAtDeathLocked(player, monster);
                    if (winner.Siphoning is not null)
                    {
                        OwnedKillLocked(monster, life);
                        source.Enqueue(() => MonsterKilled(player, id, monster, byMinion: true, byHit: false));
                    }
                    else source.Enqueue(() => DotKilled(player, id, monster));
                }
                else if (!player.Connection.LockstepClient)
                    source.World(id, InstanceProtocol.LifeUpdate(id, life));
                if (GameEvents.MonsterDamageOverTime.Any)
                    ReportGroundDotsLocked(player, id, monster, exposure, physical, fire, cold,
                        chaos, desecrated, wallPrimary, wallSecondary, siphoning,
                        lifeBefore, shieldBefore, at);
            }
        }

        // One tick can sum several grounds (a plain ground, flame walls, siphoning, desecrated ground), each placed by
        // its own skill: it is reported once per (type, placing skill), the parts summing to the tick, the tick's life
        // and shield loss shared out by damage and the killing blow on the last part. Every ground tick is kind "dot"
        // (a burning ground's fire is not an ignite). Where one type's damage was accrued from several grounds at once
        // (several cold grounds of different kinds), AddShared splits it by each ground's rate, so each placing skill
        // keeps its own share instead of the strongest ground taking it all.
        static void ReportGroundDotsLocked(Player player, uint id, SpawnedMonster monster, GroundExposure exposure,
            int physical, int fire, int cold, int chaos, int desecrated, int wallPrimary, int wallSecondary,
                int siphoning,
            uint lifeBefore, uint shieldBefore, double at)
        {
            var parts = new List<(DamageType Type, string? Skill, int Amount)>(8);
            void Add(DamageType type, DamageGround? ground, int amount)
            {
                if (amount <= 0) return;
                string? skill = ground?.Skill;
                for (int i = 0; i < parts.Count; i++)
                    if (parts[i].Type == type && parts[i].Skill == skill)
                    {
                        parts[i] = (type, skill, ActorScale.Saturate((long)parts[i].Amount + amount));
                        return;
                    }
                parts.Add((type, skill, amount));
            }
            // One type's accrued damage from several grounds: shared by rate (largest remainders), each to its own
            // skill.
            void AddShared(DamageType type, ReadOnlySpan<DamageGround?> grounds, int amount)
            {
                if (amount <= 0) return;
                double total = 0;
                foreach (var g in grounds) if (g is { Dps: > 0 }) total += g.Dps;
                if (!(total > 0) || !double.IsFinite(total)) { Add(type, grounds.Length == 1 ? grounds[0] : null,
                    amount); return; }
                Span<int> shares = stackalloc int[grounds.Length];
                int given = 0;
                for (int i = 0; i < grounds.Length; i++)
                {
                    shares[i] = grounds[i] is { Dps: > 0 } g ? (int)Math.Floor(amount * (g.Dps / total)) : 0;
                    given += shares[i];
                }
                for (; given < amount; given++)
                {
                    int best = -1;
                    double bestLeft = -1;
                    for (int i = 0; i < grounds.Length; i++)
                        if (grounds[i] is { Dps: > 0 } g
                            && amount * (g.Dps / total) - shares[i] is var left && left > bestLeft)
                            (best, bestLeft) = (i, left);
                    shares[best]++;
                }
                for (int i = 0; i < grounds.Length; i++) Add(type, grounds[i], shares[i]);
            }
            Add(DamageType.Physical, exposure.Physical, physical);
            Add(DamageType.Fire, exposure.Fire, fire);
            AddShared(DamageType.Cold, [exposure.Cold], cold);
            Add(DamageType.Chaos, exposure.Chaos, chaos);
            Add(DamageType.Chaos, exposure.Desecrated, desecrated);
            Add(exposure.WallPrimary?.Type ?? DamageType.Fire, exposure.WallPrimary, wallPrimary);
            Add(exposure.WallSecondary?.Type ?? DamageType.Fire, exposure.WallSecondary, wallSecondary);
            Add(exposure.Siphoning?.Type ?? DamageType.Cold, exposure.Siphoning, siphoning);
            if (parts.Count == 0) return;
            parts.Sort((x, y) => x.Type.CompareTo(y.Type));

            long sum = 0;
            foreach (var part in parts) sum += part.Amount;
            int lifeLost = (int)Math.Min(int.MaxValue, Math.Max(0L, (long)lifeBefore - monster.Life));
            int shieldLost = shieldBefore > 0
                ? (int)Math.Min(int.MaxValue, Math.Max(0L, (long)shieldBefore - MonsterEnergyShieldOf(monster).Current))
                : 0;
            bool killed = lifeBefore > 0 && monster.Life == 0;
            long acc = 0;
            int prevLife = 0, prevShield = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                bool last = i == parts.Count - 1;
                acc += parts[i].Amount;
                int nextLife = last ? lifeLost : (int)Math.Round(lifeLost * ((double)acc / sum));
                int nextShield = last ? shieldLost : (int)Math.Round(shieldLost * ((double)acc / sum));
                GameEvents.RunMonsterDamageOverTime(new MonsterDamageOverTime(
                    player, id, monster, parts[i].Type, parts[i].Amount,
                    nextLife - prevLife, nextShield - prevShield,
                    killed && last, at) { Source = new DamageSource("dot", parts[i].Skill) });
                prevLife = nextLife;
                prevShield = nextShield;
            }
        }
    }
}
