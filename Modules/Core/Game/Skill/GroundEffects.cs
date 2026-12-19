using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static readonly uint[] CausticGroundMore =
    [
        Stat.SupportVoidManipulationChaosDamagePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal,
        Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.SupportPhysChaosProjectileChaosDamageOverTimePlusPctFinal,
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal,
        Stat.SupportManaforgedArrowsDamagePlusPctFinal,
    ];

    public static double CausticGroundDps(Func<uint, int> get, Func<uint, int> own)
    {
        if (DamageStats.Prohibited(DamageType.Chaos, get)) return 0;
        double increased = DamageStats.GlobalDamageIncrease(get) + get(Stat.ChaosDamagePlusPct) + get(Stat.AreaDamagePlusPct)
            + get(Stat.ProjectileDamagePlusPct) + get(Stat.DamageOverTimePlusPct) + get(Stat.ChaosDamageOverTimePlusPct)
            + get(Stat.CausticArrowDamagePlusPct) + get(Stat.CausticArrowDamageOverTimePlusPct);
        double more = ProjectileDotMore(own);
        for (int i = 0; i < CausticGroundMore.Length; i++)
            more *= Math.Max(0, 1 + own(CausticGroundMore[i]) / 100d);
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

    static double FireSpellGroundDps(Player player, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster,
        IReadOnlyDictionary<uint, int> stats, double seconds, int basePerMin)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (basePerMin <= 0 || DamageStats.Prohibited(DamageType.Fire, Get)) return 0;
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.FireDamagePlusPct)
            + Get(Stat.ElementalDamagePlusPct) + Get(Stat.DamageOverTimePlusPct)
            + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct) + Get(Stat.AreaDamagePlusPct);
        if (own.GetValueOrDefault(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
            increased += DamageStats.SpellIncrease(Get);
        double more = DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal))
            * InspirationElementalDamageFactor(player, own);
        for (int i = 0; i < FireGroundMore.Length; i++)
            more *= Math.Max(0, 1 + own.GetValueOrDefault(FireGroundMore[i]) / 100d);
        double dotMultiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)) / 100d);
        double dps = basePerMin / 60d * Math.Max(0, 1 + increased / 100d) * more * dotMultiplier
            * Game.SupportedDotMore(DamageType.Fire, Get);
        return new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Fire, dps, seconds)).DamagePerSecond;
    }

    // 3.29.3c 0x142196f20 lays burning patches of radius 6..7 cells every 5 cells along Flame Dash's from -> to segment
    // when 0x02c8 arrives. Register the matching server fire DamageGround segment without spawning a duplicate visual.
    internal static void PlaceFlameDashGround(Player player, (int X, int Y) from, (int X, int Y) to,
        ushort skillId, int effect, double now)
    {
        var own = SupportedSkill(player, skillId).Stats;
        var caster = CharacterPlayerStats(player);
        var stats = SkillAreaStats(player, own, effect, caster);
        double seconds = FlameDashGroundSeconds(player, skillId, effect, own, caster);
        int radius = SkillArea.Radius(7, key => stats.GetValueOrDefault(key), spell: true);
        double dps = FireSpellGroundDps(player, own, caster, stats, seconds, own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute));
        if (dps <= 0 || seconds <= 0 || radius <= 0) return;
        var loot = KillLootSupport.Read(own);

        void Commit(World area)
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) return;
            using (ProjectileMutation(player))
            {
                var session = ProjectilesFor(player);
                if (session.Active)
                    session.AddBurningGroundSegment(new(from.X, from.Y), new(to.X, to.Y), radius, seconds, dps, ProjectileRuntime.Time(now), loot);
            }
        }
        var area = player.Area;
        if (area.Driven && !area.Owned) area.Defer(Commit);
        else Commit(area);
    }

    /// <summary>
    /// Unified PoE-native ground effect engine (<c>GroundEffect</c> component <c>0x141e1cfd0</c>, placement dedup
    /// <c>0x142196470</c>/<c>0x142197610</c>, 23×23 tile spatial index matching <see cref="SpatialGrid"/>).
    /// Ticks once per 30 Hz area frame (<see cref="AdvanceAreaDamageGrounds"/>) with exact partial-tick overlap,
    /// zero steady-state allocations, and highest-DPS-per-group stacking.
    /// </summary>
    public sealed partial class ProjectileSession
    {
        // Caustic Arrow's GroundEffects row: CausticCloud variation 2 (or worn ground_caustic_art_variation: Celestial 7, Oblivion 13).
        const int CausticArrowGroundVariation = 2;
        static readonly RuleTable<ProjectileUse, List<ProjectileVector>> CausticImpacts = new();

        uint cachedCausticArtGem;
        int cachedCausticArtValue = -1;
        int CausticArtVariation(uint gem)
        {
            if (gem == 0) return 0;
            if (gem == cachedCausticArtGem && cachedCausticArtValue >= 0) return cachedCausticArtValue;
            cachedCausticArtGem = gem;
            return cachedCausticArtValue = SkillCosmeticStat(Player, gem, Stat.GroundCausticArtVariation);
        }

        sealed class CausticGroundPlan
        {
            public IReadOnlyDictionary<uint, int>? PlayerStats;
            public long GraphRuleRuns = -1;
            public bool RecentMine;
            public bool IsCaustic;
            public double Duration;
            public double Dps;
            public int Radius;
            public int ArtVariation;
            public KillLootSupport Loot;
        }

        void CausticGroundOnImpact(ProjectileEvent value)
        {
            var p = value.Projectile;
            bool contact = value.Kind == ProjectileEventKind.Hit && value.Stage == "direct";
            bool stop = value.Kind == ProjectileEventKind.End && value.Reason is ProjectileEndReason.Enemy
                or ProjectileEndReason.Terrain or ProjectileEndReason.Distance or ProjectileEndReason.Lifetime
                or ProjectileEndReason.Landing && !(value.Reason == ProjectileEndReason.Enemy && value.HitTarget is not null);
            if (!(contact || stop) || p.Use.Payload is not ProjectileOffense shot) return;
            var player = CharacterPlayerStats(Player);
            long runs = Player.StatsComp.Graph?.RuleRuns ?? -1;
            bool recentMine = shot.FromMine && Player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(Player));
            var cg = shot.CachedCausticGround as CausticGroundPlan;
            if (cg is null || !ReferenceEquals(cg.PlayerStats, player) || cg.GraphRuleRuns != runs || cg.RecentMine != recentMine)
            {
                cg = new CausticGroundPlan
                {
                    PlayerStats = player,
                    GraphRuleRuns = runs,
                    RecentMine = recentMine,
                };
                if (SkillsFor(Player).EffectId(shot.Effect)?.StartsWith("CausticArrow", StringComparison.Ordinal) == true)
                {
                    var own = shot.SkillStats;
                    if (own.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute) > 0)
                    {
                        int Own(uint stat) => own.GetValueOrDefault(stat);
                        int PlayerStat(uint stat) => player.GetValueOrDefault(stat);
                        int Get(uint stat) => Own(stat) + PlayerStat(stat);
                        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), PlayerStat,
                            k => k == Stat.SkillEffectDurationPlusPct ? Own(k) + Get(Stat.CausticArrowDurationPlusPct) : Own(k),
                            DurationKinds(Player, shot.Effect));
                        if (duration > 0)
                        {
                            bool trap = shot.FromTrapOrMine && !shot.FromMine;
                            double baseDps = ChaosGroundDps(Get, Own, Stat.CausticArrowDamagePlusPct, shot.FromTotem, trap, shot.FromMine, recentMine);
                            double dps = new SkillDamageContext(SkillHitKind.Attack, shot.ActualCaster ?? player)
                                .OverTime(new(DamageType.Chaos, baseDps * shot.DotProfileMore * (shot.Mirage ? MirageDamageFactor(own) : 1), duration))
                                .DamagePerSecond;
                            int worn = CausticArtVariation(shot.Gem);
                            int radius = shot.FromTrapOrMine
                                ? SkillArea.Radius(20, SkillAreaStats(Player, own, shot.Effect, shot.ActualCaster ?? player).GetValueOrDefault, false)
                                : SkillArea.Radius(20, Get, false);
                            cg.IsCaustic = true;
                            cg.Duration = duration;
                            cg.Dps = dps;
                            cg.Radius = radius;
                            cg.ArtVariation = worn > 0 ? worn : CausticArrowGroundVariation;
                            cg.Loot = KillLootSupport.Read(own);
                        }
                    }
                }
                shot.CachedCausticGround = cg;
            }
            if (!cg.IsCaustic) return;
            var placed = CausticImpacts.GetOrCreateValue(p.Use);
            for (int i = 0; i < placed.Count; i++)
                if ((placed[i] - value.Position).Length < cg.Radius / 3.0) return;
            placed.Add(value.Position);
            PlaceDamageGround(value.Position, cg.Radius, cg.Duration, DamageType.Chaos, cg.Dps, Runtime.Now,
                artVariation: cg.ArtVariation, loot: cg.Loot);
        }

        enum FlameWallBurn { None, Primary, Secondary }

        sealed record DamageGround(ProjectileSession Source, ProjectileVector Centre, double Radius, long Start, long End,
            DamageType Type, double Dps, Visual? Visual, uint ChillSource, IReadOnlyDictionary<uint, int>? ChillStats,
            KillLootSupport? Loot)
        {
            public readonly HashSet<SpawnedMonster> Chilled = [];
            public ProjectileVector CurrentCentre = Centre;
            public ProjectileVector? SegmentEnd { get; init; }
            public GroundMovement? Movement { get; init; }
            public bool Desecrated { get; init; }
            public readonly Dictionary<SpawnedMonster, (long Start, long Through)>? Contacts = Loot.HasValue ? [] : null;

            public double Radius { get; set; } = Radius;
            public double Dps { get; set; } = Dps;
            public long End { get; set; } = End;
            public ushort VisualArtRow { get; init; }
            public double StartRadius { get; init; }
            public long Linger { get; init; }
            public FlameWallBurn WallBurn { get; init; }
            public PlacedSkills.Ground? Placement { get; init; }
            public SiphoningLinks? Siphoning { get; init; }
            public bool Proxy { get; init; }
            public TotemState.Totem? Totem { get; init; }
            public bool Registered;
            public int TileMinX, TileMaxX, TileMinY, TileMaxY;
            public bool IndexedInTiles;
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
            {
                double cdx = point.X - ground.CurrentCentre.X, cdy = point.Y - ground.CurrentCentre.Y;
                return cdx * cdx + cdy * cdy <= radius * radius;
            }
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
            public readonly Dictionary<uint, GroundDamageCarry> Remainders = [];
            public readonly Dictionary<uint, GroundExposure> Exposures = [];
            public readonly List<uint> ExposedIds = [];
            public readonly Stack<GroundExposure> ExposurePool = [];
            public readonly List<SpawnedMonster> ChillRemoveScratch = [];
            public long Previous;

            /// <summary>Registers <paramref name="ground"/> directly into <c>area.SpatialGrid</c> as a rank-2
            /// (<see cref="SpatialGrid.RankNonBlocking"/>) multi-tile spatial entry (1:1 PoE <c>World + 0x180</c>).</summary>
            public void IndexGround(World area, DamageGround ground)
            {
                if (ground.IndexedInTiles) UnindexGround(area, ground);
                double r = ground.Radius;
                double minX = ground.CurrentCentre.X, maxX = minX;
                double minY = ground.CurrentCentre.Y, maxY = minY;
                if (ground.SegmentEnd is { } end)
                {
                    if (end.X < minX) minX = end.X;
                    if (end.X > maxX) maxX = end.X;
                    if (end.Y < minY) minY = end.Y;
                    if (end.Y > maxY) maxY = end.Y;
                }
                int tx0 = SpatialGrid.TileCoord((int)Math.Floor(minX - r));
                int tx1 = SpatialGrid.TileCoord((int)Math.Ceiling(maxX + r));
                int ty0 = SpatialGrid.TileCoord((int)Math.Floor(minY - r));
                int ty1 = SpatialGrid.TileCoord((int)Math.Ceiling(maxY + r));
                ground.TileMinX = tx0; ground.TileMaxX = tx1;
                ground.TileMinY = ty0; ground.TileMaxY = ty1;
                ground.IndexedInTiles = true;
                area.SpatialGrid.AddAreaObject(new EntityId(ground.Visual?.Id ?? 0), tx0, tx1, ty0, ty1,
                    (int)Math.Round(ground.CurrentCentre.X), (int)Math.Round(ground.CurrentCentre.Y),
                    (int)Math.Ceiling(r), ground, SpatialGrid.RankNonBlocking);
            }

            public void UnindexGround(World area, DamageGround ground)
            {
                if (!ground.IndexedInTiles) return;
                ground.IndexedInTiles = false;
                area.SpatialGrid.RemoveAreaObject(ground.TileMinX, ground.TileMaxX, ground.TileMinY, ground.TileMaxY, ground);
            }

            public GroundExposure RentExposure(SpawnedMonster monster)
            {
                if (ExposurePool.Count > 0)
                {
                    var e = ExposurePool.Pop();
                    e.Reset(monster);
                    return e;
                }
                return new GroundExposure(monster);
            }

            public void ReturnExposures()
            {
                foreach (var kv in Exposures)
                {
                    kv.Value.Clear();
                    ExposurePool.Push(kv.Value);
                }
                Exposures.Clear();
                ExposedIds.Clear();
            }
        }

        static readonly RuleTable<World, AreaDamageGrounds> DamageGroundsByArea = new();
        World? damageGroundArea;

        internal static DegenLootSource? EarliestDamageGroundLootAt(World area, SpawnedMonster monster, double at)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return null;
            var cell = monster.Walk.Position(at);
            var ctx = (Sample: ProjectileRuntime.Time(at), Point: Vector(cell), Monster: monster, Earliest: (DegenLootSource?)null);
            area.ForEachGroundAt(cell, ref ctx,
                static (in SpatialGrid.SpatialEntry e, ref (long Sample, ProjectileVector Point, SpawnedMonster Monster, DegenLootSource? Earliest) c) =>
                {
                    if (e.Entity is not DamageGround ground) return true;
                    if (ground.Loot is { } loot && ground.Contacts is { } contacts && contacts.TryGetValue(c.Monster, out var contact)
                        && contact.Start <= c.Sample && ActiveDamageGround(ground)
                        && (c.Sample < ground.End && GroundCoversPoint(ground, c.Point, GroundRadiusAt(ground, c.Sample))
                            || ground.Residue is { } residue && residue.TryGetValue(c.Monster, out var mark)
                                && mark.Since <= c.Sample && c.Sample < mark.Until))
                        c.Earliest = DegenLootSource.Earliest(c.Earliest, new(contact.Start / (double)ProjectileRuntime.QuantaPerSecond, loot));
                    return true;
                });
            return ctx.Earliest;
        }

        static bool ActiveDamageGround(DamageGround ground) => ground.Source.Active
            && (ground.Totem is not { } totem || SpellTotemCurrent(ground.Source.Player, totem))
            && (ground.Placement is not { } placement || !placement.Cancelled && ground.Source.Player.PlayerLife > 0)
            && (ground.Siphoning is null || ground.Source.Player.PlayerLife > 0);

        internal static bool OnBurningDamageGround(World area, SpawnedMonster target, double now)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return false;
            var cell = target.Walk.Position(now);
            var ctx = (At: ProjectileRuntime.Time(now), Cell: Vector(cell), Target: target, Found: false);
            area.ForEachGroundAt(cell, ref ctx,
                static (in SpatialGrid.SpatialEntry e, ref (long At, ProjectileVector Cell, SpawnedMonster Target, bool Found) c) =>
                {
                    if (e.Entity is not DamageGround ground) return true;
                    if (ground.Type != DamageType.Fire || ground.Dps <= 0 || !ActiveDamageGround(ground) || ground.Start > c.At) return true;
                    if (c.At < ground.End && GroundCoversPoint(ground, c.Cell, ground.Radius)
                        || ground.Residue is { } residue && residue.TryGetValue(c.Target, out var mark)
                            && mark.Since <= c.At && c.At < mark.Until)
                    {
                        c.Found = true;
                        return false;
                    }
                    return true;
                });
            return ctx.Found;
        }

        internal static bool OnOwnedChillingDamageGround(Player owner, (int X, int Y) position, double now)
        {
            var area = owner.Area;
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return false;
            var ctx = (At: ProjectileRuntime.Time(now), Point: Vector(position), Owner: owner, Found: false);
            area.ForEachGroundAt(position, ref ctx,
                static (in SpatialGrid.SpatialEntry e, ref (long At, ProjectileVector Point, Player Owner, bool Found) c) =>
                {
                    if (e.Entity is not DamageGround ground) return true;
                    if (ground.ChillStats is not null && ground.Start <= c.At && c.At < ground.End
                        && ReferenceEquals(ground.Source.Player, c.Owner) && ActiveDamageGround(ground)
                        && GroundCoversPoint(ground, c.Point, GroundRadiusAt(ground, c.At)))
                    {
                        c.Found = true;
                        return false;
                    }
                    return true;
                });
            return ctx.Found;
        }

        internal static bool OnChillingDamageGround(World area, SpawnedMonster target, double now)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return false;
            var cell = target.Walk.Position(now);
            var ctx = (At: ProjectileRuntime.Time(now), Cell: Vector(cell), Found: false);
            area.ForEachGroundAt(cell, ref ctx,
                static (in SpatialGrid.SpatialEntry e, ref (long At, ProjectileVector Cell, bool Found) c) =>
                {
                    if (e.Entity is not DamageGround ground) return true;
                    if (ground.ChillStats is null || !ActiveDamageGround(ground) || ground.Start > c.At || c.At >= ground.End) return true;
                    if (GroundCoversPoint(ground, c.Cell, GroundRadiusAt(ground, c.At)))
                    {
                        c.Found = true;
                        return false;
                    }
                    return true;
                });
            return ctx.Found;
        }

        void ClearDamageGrounds()
        {
            if (damageGroundArea is not { } area) return;
            damageGroundArea = null;
            if (area.Driven && !area.Owned) area.Defer(RemoveDamageGrounds);
            else RemoveDamageGrounds(area);
        }

        void RemoveDamageGrounds(World area)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state)) return;
            for (int i = state.Grounds.Count - 1; i >= 0; i--)
            {
                var ground = state.Grounds[i];
                if (!ReferenceEquals(ground.Source, this)) continue;
                state.Grounds.RemoveAt(i);
                state.UnindexGround(area, ground);
                ground.Registered = false;
                RemoveDamageGround(area, ground);
            }
            if (state.Grounds.Count == 0) state.Remainders.Clear();
        }

        static void RemoveDamageGround(World area, DamageGround ground)
        {
            RemoveSiphoningLinks(area, ground);
            foreach (var monster in ground.Chilled)
                RemoveGroundChill(ground, monster, ProjectileWorldTime(ground.Source.Player));
            ground.Chilled.Clear();
            if (ground.Visual is not { Ended: false } visual) return;
            visual.Ended = true;
            ground.Source.Player.UntrackProjectileObject(visual.Id);
            if (!visual.Created) return;
            byte[] endGround = InstanceEntities.GroundEffectUpdate(visual.Id, 0, 0f);
            if (area.Driven)
            {
                area.Delta.Add(visual.Id, endGround);
                area.Delta.RemoveSharedObject(visual.Id, InstanceProtocol.RemoveObject(visual.Id));
            }
            else ground.Source.WorldRecords(visual.Id, () => [endGround, InstanceProtocol.RemoveObject(visual.Id)], remove: true);
        }

        static void RemoveGroundChill(DamageGround ground, SpawnedMonster monster, double now)
        {
            monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, ground.ChillSource);
            EndGlacialCageAuraChill(monster, ground.Source.Player.Id, ground.ChillSource, now);
        }

        internal void PlaceCausticCloud(ProjectileVector centre, ProjectileOffense.CausticCloudSpec spec, KillLootSupport loot) =>
            PlaceDamageGround(centre, spec.Radius, spec.Duration, DamageType.Chaos, spec.Dps, Runtime.Now, spec.ArtVariation, loot: loot);

        // PoE 0x142196470 / 0x142197610 spatial dedup: check the center 23×23 tile for an existing static ground of
        // the same source/type/subkind within spacing min(radius/2 + 1, 5) and compatible radius (|r1-r2| < 4 or
        // 0.8333 <= r1/r2 <= 1.2). If matched, refresh duration & DPS in place via GroundEffectUpdate instead of
        // creating duplicate GroundEffect objects.
        bool TryRefreshStaticDamageGround(ProjectileVector centre, double radius, double seconds, DamageType type,
            double dps, long start, bool desecrated, FlameWallBurn wallBurn, IReadOnlyDictionary<uint, int>? chillStats,
            ushort artRow)
        {
            var area = Player.Area;
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return false;
            double spacing = Math.Min(radius * 0.5 + 1.0, 5.0);
            double spacingSq = spacing * spacing;
            long now = Math.Max(start, Math.Max(Runtime.Now, state.Previous));
            long newEnd = now + Math.Max(1, ProjectileRuntime.Time(seconds));
            var cell = ((int)Math.Round(centre.X), (int)Math.Round(centre.Y));
            var ctx = (Session: this, Type: type, Desecrated: desecrated, WallBurn: wallBurn,
                HasChill: chillStats is not null, ArtRow: artRow, Now: now, Centre: centre,
                SpacingSq: spacingSq, Radius: radius, Matched: (DamageGround?)null);
            area.ForEachGroundAt(cell, ref ctx,
                static (in SpatialGrid.SpatialEntry e,
                    ref (ProjectileSession Session, DamageType Type, bool Desecrated, FlameWallBurn WallBurn,
                        bool HasChill, ushort ArtRow, long Now, ProjectileVector Centre,
                        double SpacingSq, double Radius, DamageGround? Matched) c) =>
                {
                    if (e.Entity is not DamageGround g) return true;
                    if (!ReferenceEquals(g.Source, c.Session) || g.Type != c.Type || g.Desecrated != c.Desecrated
                        || g.WallBurn != c.WallBurn || g.Movement is not null || g.SegmentEnd is not null
                        || g.Placement is not null || g.Siphoning is not null || g.Totem is not null
                        || (g.ChillStats is not null) != c.HasChill
                        || (c.ArtRow != 0 && g.VisualArtRow != 0 && g.VisualArtRow != c.ArtRow))
                        return true;
                    if (c.Now >= g.End || !ActiveDamageGround(g)) return true;
                    double dx = g.CurrentCentre.X - c.Centre.X, dy = g.CurrentCentre.Y - c.Centre.Y;
                    if (dx * dx + dy * dy > c.SpacingSq) return true;
                    double rDiff = Math.Abs(g.Radius - c.Radius);
                    double ratio = g.Radius > 0 ? c.Radius / g.Radius : 0;
                    if (rDiff >= 4.0 && (ratio < 0.8333333 || ratio > 1.2)) return true;
                    c.Matched = g;
                    return false;
                });
            if (ctx.Matched is not { } matched) return false;
            bool radiusGrew = radius > matched.Radius;
            if (radiusGrew) matched.Radius = radius;
            if (dps > matched.Dps) matched.Dps = dps;
            if (newEnd > matched.End) matched.End = newEnd;
            if (radiusGrew) state.IndexGround(area, matched);
            if (matched.Visual is { Ended: false, Created: true } vis && matched.VisualArtRow != 0)
            {
                float remaining = (float)Math.Max(0.05, (matched.End - now) / (double)ProjectileRuntime.QuantaPerSecond);
                byte[] update = InstanceEntities.GroundEffectUpdate(vis.Id, 1, remaining);
                if (area.Driven) area.Delta.Add(vis.Id, update);
                else World(vis.Id, update);
            }
            return true;
        }

        internal void PlaceDamageGround(ProjectileVector centre, double radius, double seconds, DamageType type,
            double dps, long start, int artVariation = 0, IReadOnlyDictionary<uint, int>? chillStats = null,
            double linger = 0, KillLootSupport? loot = null, bool proxy = false, TotemState.Totem? totem = null,
            bool desecrated = false)
        {
            if (radius <= 0 || seconds <= 0 || dps <= 0 && chillStats is null) return;
            var kind = GroundKindOf(desecrated ? "Desecration" : type switch
            {
                DamageType.Fire => "Fire",
                DamageType.Cold => "Maelstorm",
                DamageType.Physical => "Blood",
                _ => "CausticCloud",
            }, artVariation);
            ushort artRow = kind is { Art.Length: > 0 } ? (ushort)kind.ArtRow : (ushort)0;
            if (totem is null && linger <= 0
                && TryRefreshStaticDamageGround(centre, radius, seconds, type, dps, start, desecrated,
                    FlameWallBurn.None, chillStats, artRow))
                return;
            Visual? visual = null;
            if (kind is { Art.Length: > 0 })
            {
                uint id = Player.TakeObjectId();
                visual = new Visual(id, default);
                Player.TrackProjectileObject(id);
                float scale = kind.ArtCells > 0 ? (float)(radius / kind.ArtCells) : 1;
                var ground = new GroundEffectObject((int)Math.Round(centre.X), (int)Math.Round(centre.Y),
                    kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 0 };
                Create(id, () =>
                {
                    if (visual.Ended) return null;
                    visual.Created = true;
                    return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), ground.Blob());
                }, wake: true);
            }
            AddDamageGround(centre, radius, seconds, type, dps, start, visual, chillStats,
                desecrated: desecrated, linger: ProjectileRuntime.Time(linger), loot: loot, proxy: proxy, totem: totem,
                visualArtRow: artRow);
        }

        internal void AddBurningGroundSegment(ProjectileVector from, ProjectileVector to, double radius,
            double seconds, double dps, long start, KillLootSupport loot) =>
            AddDamageGround(from, radius, seconds, DamageType.Fire, dps, start, segmentEnd: to, loot: loot);

        internal void AddChillingGround((int X, int Y) centre, int radius, double seconds, IReadOnlyDictionary<uint, int> stats,
            bool proxy = false)
        {
            if (Active && radius > 0 && seconds > 0)
                AddDamageGround(Vector(centre), radius, seconds, DamageType.Cold, dps: 0, Runtime.Now, chillStats: stats, proxy: proxy);
        }

        internal void AddPlacedBurningGround(PlacedSkills.Ground placement) =>
            AddDamageGround(Vector(placement.At), placement.Radius, placement.Until - placement.Created, DamageType.Fire,
                placement.DamagePerSecond, ProjectileRuntime.Time(placement.Created), placement: placement);

        DamageGround AddDamageGround(ProjectileVector centre, double radius, double seconds, DamageType type,
            double dps, long start, Visual? visual = null, IReadOnlyDictionary<uint, int>? chillStats = null,
            GroundMovement? movement = null, bool desecrated = false, ProjectileVector? segmentEnd = null,
            long linger = 0, FlameWallBurn wallBurn = FlameWallBurn.None, PlacedSkills.Ground? placement = null,
            SiphoningLinks? siphoning = null, KillLootSupport? loot = null, double startRadius = 0, bool proxy = false,
            TotemState.Totem? totem = null, ushort visualArtRow = 0)
        {
            var area = Player.Area;
            var state = DamageGroundsByArea.GetOrCreateValue(area);
            start = Math.Max(start, Math.Max(Runtime.Now, state.Grounds.Count == 0 ? 0 : state.Previous));
            long end = start + Math.Max(1, ProjectileRuntime.Time(seconds));
            uint chillSource = chillStats is null ? 0 : visual?.Id ?? Player.TakeObjectId();
            if (movement is { Limit: > 0 })
            {
                int count = 0;
                for (int i = 0; i < state.Grounds.Count; i++)
                    if (ReferenceEquals(state.Grounds[i].Source, this) && state.Grounds[i].Movement?.Effect == movement.Effect)
                        count++;
                int toRemove = count - movement.Limit + 1;
                for (int i = 0; toRemove > 0 && i < state.Grounds.Count; )
                {
                    var g = state.Grounds[i];
                    if (ReferenceEquals(g.Source, this) && g.Movement?.Effect == movement.Effect)
                    {
                        state.Grounds.RemoveAt(i);
                        state.UnindexGround(area, g);
                        g.Registered = false;
                        RemoveDamageGround(area, g);
                        toRemove--;
                    }
                    else i++;
                }
            }
            var ground = new DamageGround(this, centre, radius, start, end, type, dps, visual, chillSource, chillStats, loot)
            {
                VisualArtRow = visualArtRow,
                StartRadius = startRadius,
                Movement = movement, Desecrated = desecrated, SegmentEnd = segmentEnd, Linger = linger, WallBurn = wallBurn,
                Placement = placement,
                Siphoning = siphoning,
                Proxy = proxy,
                Totem = totem,
            };
            RegisterDamageGround(area, state, ground, start, end);
            return ground;
        }

        void RegisterDamageGround(World area, AreaDamageGrounds state, DamageGround ground, long start, long end)
        {
            damageGroundArea = area;
            if (state.Grounds.Count == 0) state.Previous = start;
            ground.Registered = true;
            state.Grounds.Add(ground);
            state.IndexGround(area, ground);
        }

        internal static void AdvanceAreaDamageGrounds(World area)
        {
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return;
            long now = ProjectileRuntime.Time(area.Time);
            long previous = state.Previous;
            if (now <= previous) return;

            ApplyDamageGrounds(area, state, previous, now);
            state.Previous = now;

            for (int i = state.Grounds.Count - 1; i >= 0; i--)
            {
                var ground = state.Grounds[i];
                if (now < ground.End && ActiveDamageGround(ground))
                    continue;
                RemoveDamageGround(area, ground);
                if (ActiveDamageGround(ground) && ground.Residue is { } residue)
                {
                    foreach (var (monster, mark) in residue)
                        if (mark.Until <= now || !DamageGroundTarget(monster)
                            || area.Monsters.GetValueOrDefault(mark.Id) != monster)
                            residue.Remove(monster);
                    if (residue.Count > 0) continue;
                }
                state.Grounds.RemoveAt(i);
                state.UnindexGround(area, ground);
                ground.Registered = false;
            }
            if (state.Grounds.Count == 0) state.Remainders.Clear();
        }

        sealed class GroundExposure(SpawnedMonster monster)
        {
            public SpawnedMonster Monster = monster;
            public DamageGround? Fire, Cold, Chaos, Physical, Desecrated, WallPrimary, WallSecondary, Siphoning;
            public double FireSec, ColdSec, ChaosSec, PhysicalSec, DesecratedSec, WallPrimarySec, WallSecondarySec, SiphoningSec;
            public DegenLootSource? Loot;

            public void Reset(SpawnedMonster monster)
            {
                Monster = monster;
                Fire = Cold = Chaos = Physical = Desecrated = WallPrimary = WallSecondary = Siphoning = null;
                FireSec = ColdSec = ChaosSec = PhysicalSec = DesecratedSec = WallPrimarySec = WallSecondarySec = SiphoningSec = 0;
                Loot = null;
            }

            public void Clear()
            {
                Monster = null!;
                Fire = Cold = Chaos = Physical = Desecrated = WallPrimary = WallSecondary = Siphoning = null;
                Loot = null;
            }

            public void Consider(DamageGround ground, long activeFrom, long activeTo, double overlapSeconds)
            {
                if (ground.Contacts is { } contacts && ground.Loot is { } loot)
                {
                    long start = contacts.TryGetValue(Monster, out var contact) && contact.Through == activeFrom ? contact.Start : activeFrom;
                    contacts[Monster] = (start, activeTo);
                    Loot = DegenLootSource.Earliest(Loot, new(start / (double)ProjectileRuntime.QuantaPerSecond, loot));
                }
                switch (ground.Type)
                {
                    case DamageType.Fire:
                        if (ground.WallBurn == FlameWallBurn.Primary)
                        {
                            if (ground.Dps > (WallPrimary?.Dps ?? 0)) { WallPrimary = ground; WallPrimarySec = overlapSeconds; }
                        }
                        else if (ground.WallBurn == FlameWallBurn.Secondary)
                        {
                            if (ground.Dps > (WallSecondary?.Dps ?? 0)) { WallSecondary = ground; WallSecondarySec = overlapSeconds; }
                        }
                        else if (ground.Dps > (Fire?.Dps ?? 0)) { Fire = ground; FireSec = overlapSeconds; }
                        break;
                    case DamageType.Cold:
                        if (ground.Siphoning is not null)
                        {
                            if (ground.Dps > (Siphoning?.Dps ?? 0)) { Siphoning = ground; SiphoningSec = overlapSeconds; }
                        }
                        else if (ground.Dps > (Cold?.Dps ?? 0)) { Cold = ground; ColdSec = overlapSeconds; }
                        break;
                    case DamageType.Chaos:
                        if (ground.Desecrated)
                        {
                            if (ground.Dps > (Desecrated?.Dps ?? 0)) { Desecrated = ground; DesecratedSec = overlapSeconds; }
                        }
                        else if (ground.Dps > (Chaos?.Dps ?? 0)) { Chaos = ground; ChaosSec = overlapSeconds; }
                        break;
                    case DamageType.Physical:
                        if (ground.Dps > (Physical?.Dps ?? 0)) { Physical = ground; PhysicalSec = overlapSeconds; }
                        break;
                }
            }
        }

        static bool DamageGroundTarget(SpawnedMonster monster) =>
            monster is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
            && monster.Effects[Stat.BaseCannotBeDamaged] == 0;

        struct GroundQueryContext
        {
            public AreaDamageGrounds State;
            public DamageGround Ground;
            public double Radius;
            public double At;
            public double ChillLeft;
            public long ActiveFrom;
            public long ActiveTo;
            public long To;
            public double OverlapSeconds;
        }

        static void ExposeGround(AreaDamageGrounds state, uint id, SpawnedMonster monster, DamageGround ground,
            long activeFrom, long activeTo, double overlapSeconds)
        {
            if (!state.Exposures.TryGetValue(id, out var exposure))
            {
                exposure = state.RentExposure(monster);
                state.Exposures.Add(id, exposure);
                state.ExposedIds.Add(id);
            }
            exposure.Consider(ground, activeFrom, activeTo, overlapSeconds);
        }

        static void ApplyGroundChill(DamageGround ground, SpawnedMonster monster, double chillLeft, double at, bool isLinked)
        {
            var chill = ground.ChillStats!;
            uint owner = ground.Source.Player.Id;
            int ChillStat(uint key)
            {
                int value = PanelStats.Of(key, chill.GetValueOrDefault);
                return !isLinked && key == Stat.VirtualChillEffectPlusPct
                    ? ActorScale.Saturate((long)value + chill.GetValueOrDefault(Stat.ChilledGroundEffectPlusPct))
                    : value;
            }
            var applied = monster.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Chill, ground.ChillSource, chillLeft, at,
                ChillStat, key => monster.Effects[key],
                !isLinked && chill.GetValueOrDefault(Stat.ChilledGroundBaseMagnitudeOverride) is > 0 and var magnitude
                    ? magnitude : null,
                coldTakenFromChill: !isLinked && ChillingAreaIncreasesColdTaken(chill), owner: owner);
            if (applied is { } effect)
            {
                if (ground.Chilled.Add(monster) && !ground.Proxy && ground.Siphoning is null)
                    RecoverLifeOnNewChillLocked(ground.Source.Player, monster, effect);
                ground.Source.Player.RecentEvents.Record(StatConditions.ChilledEnemy, at);
                RecordGlacialCageAuraChill(monster, owner, ground.ChillSource, at, effect.Until,
                    chill.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill));
            }
            else
            {
                ground.Chilled.Remove(monster);
                EndGlacialCageAuraChill(monster, owner, ground.ChillSource, at);
            }
        }

        static void ApplyDamageGrounds(World area, AreaDamageGrounds state, long from, long to)
        {
            double at = to / (double)ProjectileRuntime.QuantaPerSecond;
            try
            {
                for (int gi = 0; gi < state.Grounds.Count; gi++)
                {
                    var ground = state.Grounds[gi];
                    if (!ActiveDamageGround(ground) || ground.Start >= to) continue;
                    if (ground.Residue is { } residue)
                    {
                        foreach (var (monster, mark) in residue)
                        {
                            if (from >= mark.Until || !DamageGroundTarget(monster)
                                || area.Monsters.GetValueOrDefault(mark.Id) != monster)
                                residue.Remove(monster);
                            else if (mark.Since < to)
                            {
                                long rFrom = Math.Max(from, mark.Since);
                                long rTo = Math.Min(to, mark.Until);
                                if (rTo > rFrom)
                                    ExposeGround(state, mark.Id, monster, ground, rFrom, rTo,
                                        (rTo - rFrom) / (double)ProjectileRuntime.QuantaPerSecond);
                            }
                        }
                    }
                    if (from >= ground.End) continue;
                    long activeFrom = Math.Max(from, ground.Start);
                    long activeTo = Math.Min(to, ground.End);
                    if (activeTo <= activeFrom) continue;
                    double overlapSeconds = (activeTo - activeFrom) / (double)ProjectileRuntime.QuantaPerSecond;
                    if (ground.Movement is not null)
                    {
                        var beforeCentre = ground.CurrentCentre;
                        MoveColdGround(area, ground, at, overlapSeconds);
                        if (SpatialGrid.TileCoord((int)Math.Round(beforeCentre.X)) != SpatialGrid.TileCoord((int)Math.Round(ground.CurrentCentre.X))
                            || SpatialGrid.TileCoord((int)Math.Round(beforeCentre.Y)) != SpatialGrid.TileCoord((int)Math.Round(ground.CurrentCentre.Y)))
                            state.IndexGround(area, ground);
                    }
                    var linked = ground.Siphoning is not null ? SiphoningTargets(area, ground, at) : null;
                    double chillLeft = (ground.End - to) / (double)ProjectileRuntime.QuantaPerSecond;
                    if (linked is null) chillLeft = Math.Min(.2, chillLeft);
                    double radius = GroundRadiusAt(ground, to);
                    if (ground.ChillStats is not null && ground.Chilled.Count > 0)
                    {
                        state.ChillRemoveScratch.Clear();
                        foreach (var monster in ground.Chilled)
                        {
                            bool covered = chillLeft > 0 && DamageGroundTarget(monster)
                                && (linked is not null ? linked.Any(target => ReferenceEquals(target.Value, monster))
                                    : GroundCoversPoint(ground, Vector(monster.Walk.Position(at)), radius));
                            if (!covered) state.ChillRemoveScratch.Add(monster);
                        }
                        for (int ci = 0; ci < state.ChillRemoveScratch.Count; ci++)
                        {
                            var m = state.ChillRemoveScratch[ci];
                            ground.Chilled.Remove(m);
                            RemoveGroundChill(ground, m, at);
                        }
                        state.ChillRemoveScratch.Clear();
                    }
                    if (linked is not null)
                    {
                        foreach (var (id, monster) in linked)
                        {
                            if (!DamageGroundTarget(monster)) continue;
                            if (ground.ChillStats is not null && chillLeft > 0)
                                ApplyGroundChill(ground, monster, chillLeft, at, isLinked: true);
                            if (ground.Dps <= 0) continue;
                            if (ground.Linger > 0) ground.Mark(id, monster, to);
                            ExposeGround(state, id, monster, ground, activeFrom, activeTo, overlapSeconds);
                        }
                    }
                    else
                    {
                        // Fast skip for static overlapping grounds (e.g. rapid-fire Caustic Arrow clouds stacked at the
                        // same location): if an earlier ground of the same damage bucket this tick has >= DPS, covers
                        // the full [activeFrom, activeTo] window, and geometrically encloses this circle, every monster
                        // inside this circle is already exposed to a stronger/equal ground in this bucket.
                        if (ground.Dps > 0 && ground.Movement is null && ground.ChillStats is null && ground.SegmentEnd is null
                            && ground.Linger == 0 && ground.Contacts is null && ground.Residue is null && state.Grounds.Count > 1)
                        {
                            bool subsumed = false;
                            for (int pi = 0; pi < gi; pi++)
                            {
                                var prev = state.Grounds[pi];
                                if (prev.Type != ground.Type || prev.WallBurn != ground.WallBurn || prev.Desecrated != ground.Desecrated
                                    || prev.Dps < ground.Dps || prev.Movement is not null || prev.SegmentEnd is not null
                                    || prev.Start > activeFrom || prev.End < activeTo || !ActiveDamageGround(prev))
                                    continue;
                                double prevRadius = GroundRadiusAt(prev, to);
                                double slack = prevRadius - radius;
                                if (slack < 0) continue;
                                double dx = prev.CurrentCentre.X - ground.CurrentCentre.X;
                                double dy = prev.CurrentCentre.Y - ground.CurrentCentre.Y;
                                if (dx * dx + dy * dy <= slack * slack)
                                {
                                    subsumed = true;
                                    break;
                                }
                            }
                            if (subsumed) continue;
                        }
                        (double queryX, double queryY, double queryRadius) = ground.SegmentEnd is { } end
                            ? ((ground.CurrentCentre.X + end.X) * 0.5, (ground.CurrentCentre.Y + end.Y) * 0.5,
                                (end - ground.CurrentCentre).Length * 0.5 + radius)
                            : (ground.CurrentCentre.X, ground.CurrentCentre.Y, radius);
                        var qctx = new GroundQueryContext
                        {
                            State = state,
                            Ground = ground,
                            Radius = radius,
                            At = at,
                            ChillLeft = chillLeft,
                            ActiveFrom = activeFrom,
                            ActiveTo = activeTo,
                            To = to,
                            OverlapSeconds = overlapSeconds,
                        };
                        area.ForEachMonsterNear((queryX, queryY), queryRadius, ref qctx,
                            static (uint id, SpawnedMonster monster, ref GroundQueryContext c) =>
                            {
                                if (!DamageGroundTarget(monster)
                                    || !GroundCoversPoint(c.Ground, Vector(monster.Walk.Position(c.At)), c.Radius))
                                    return true;
                                if (c.Ground.ChillStats is not null && c.ChillLeft > 0)
                                    ApplyGroundChill(c.Ground, monster, c.ChillLeft, c.At, isLinked: false);
                                if (c.Ground.Dps <= 0) return true;
                                if (c.Ground.Linger > 0) c.Ground.Mark(id, monster, c.To);
                                ExposeGround(c.State, id, monster, c.Ground, c.ActiveFrom, c.ActiveTo, c.OverlapSeconds);
                                return true;
                            });
                    }
                    if (ground.Contacts is { } contacts)
                        foreach (var (monster, contact) in contacts)
                            if (contact.Through != activeTo) contacts.Remove(monster);
                }

                if (state.ExposedIds.Count > 1) state.ExposedIds.Sort();
                for (int ei = 0; ei < state.ExposedIds.Count; ei++)
                {
                    uint id = state.ExposedIds[ei];
                    var exposure = state.Exposures[id];
                    var monster = exposure.Monster;
                    if (!state.Remainders.TryGetValue(id, out var carry))
                        state.Remainders[id] = carry = new();
                    static int Accrue(SpawnedMonster m, DamageGround? ground, double sec, double atTime, ref double fraction)
                    {
                        if (ground is null || sec <= 0) return 0;
                        double total = fraction + sec * ground.Dps
                            * MonsterDotTakenOver(m, ground.Type, atTime - sec, atTime, atTime);
                        double whole = Math.Floor(total);
                        fraction = total - whole;
                        return (int)Math.Clamp(whole, 0, int.MaxValue);
                    }
                    int fire = Accrue(monster, exposure.Fire, exposure.FireSec, at, ref carry.Fire);
                    int cold = Accrue(monster, exposure.Cold, exposure.ColdSec, at, ref carry.Cold);
                    int chaos = Accrue(monster, exposure.Chaos, exposure.ChaosSec, at, ref carry.Chaos);
                    int physical = Accrue(monster, exposure.Physical, exposure.PhysicalSec, at, ref carry.Physical);
                    int desecrated = Accrue(monster, exposure.Desecrated, exposure.DesecratedSec, at, ref carry.Desecrated);
                    int wallPrimary = Accrue(monster, exposure.WallPrimary, exposure.WallPrimarySec, at, ref carry.WallPrimary);
                    int wallSecondary = Accrue(monster, exposure.WallSecondary, exposure.WallSecondarySec, at, ref carry.WallSecondary);
                    int siphoning = Accrue(monster, exposure.Siphoning, exposure.SiphoningSec, at, ref carry.Siphoning);
                    int damage = ActorScale.Saturate((long)fire + cold + chaos + physical + desecrated + wallPrimary + wallSecondary + siphoning);
                    if (damage == 0) continue;
                    uint lifeBefore = monster.Life;
                    uint shieldBefore = CaptureMonsterShieldForDotLocked(area, monster);
                    int lifeDamage = AbsorbMonsterEnergyShieldLocked(area, monster, damage, ActorScale.Saturate((long)chaos + desecrated), at);
                    if (lifeDamage <= 0 && !GameEvents.MonsterDamageOverTime.Any) continue;
                    int groundDamage = Math.Max(Math.Max(physical, desecrated), Math.Max(fire, Math.Max(cold, chaos)));
                    var source = (siphoning > Math.Max(groundDamage, Math.Max(wallPrimary, wallSecondary)) ? exposure.Siphoning
                        : wallSecondary >= wallPrimary && wallSecondary > groundDamage ? exposure.WallSecondary
                        : wallPrimary > groundDamage ? exposure.WallPrimary
                        : desecrated > Math.Max(Math.Max(physical, fire), Math.Max(cold, chaos)) ? exposure.Desecrated
                        : physical > Math.Max(fire, Math.Max(cold, chaos)) ? exposure.Physical
                        : fire >= cold && fire >= chaos ? exposure.Fire : cold >= chaos ? exposure.Cold : exposure.Chaos)!.Source;
                    var player = source.Player;
                    if (lifeDamage <= 0)
                    {
                        ReportGroundDotsLocked(player, id, monster, exposure, physical, fire, cold,
                            ActorScale.Saturate((long)chaos + desecrated), wallPrimary, wallSecondary, siphoning,
                            lifeBefore, shieldBefore, at);
                        continue;
                    }
                    var (life, stage) = TakeOwnerDamageLocked(player, monster, lifeDamage);
                    monster.Life = life;
                    monster.Aggro = life > 0;
                    if (stage) CommitProjectileBossStage(source, id, monster, to);
                    if (life == 0)
                    {
                        state.Remainders.Remove(id);
                        if (exposure.Loot is { } loot) RecordDegenLoot(area, monster, at, loot);
                        SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
                        if (DotDeathKind(monster, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                            source.World(id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                                orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u));
                        monster.Dead = true;
                        monster.LastHitBy = player;
                        CleanupDeadMonsterLocked(area, id, monster);
                        CollectVaalSoulAtDeathLocked(player, monster);
                        source.Enqueue(() => DotKilled(player, id, monster));
                    }
                    else
                    {
                        area.Life.Changed(id, InstanceProtocol.LifeReasonDegen);
                    }
                    if (GameEvents.MonsterDamageOverTime.Any)
                        ReportGroundDotsLocked(player, id, monster, exposure, physical, fire, cold,
                            ActorScale.Saturate((long)chaos + desecrated), wallPrimary, wallSecondary, siphoning,
                            lifeBefore, shieldBefore, at);
                }
            }
            finally
            {
                state.ReturnExposures();
            }
        }

        static void ReportGroundDotsLocked(Player player, uint id, SpawnedMonster monster, GroundExposure exposure,
            int physical, int fire, int cold, int chaos, int wallPrimary, int wallSecondary, int siphoning,
            uint lifeBefore, uint shieldBefore, double at)
        {
            Span<int> byType = stackalloc int[5];
            byType[(int)DamageType.Physical] = physical;
            byType[(int)DamageType.Fire] = fire;
            byType[(int)DamageType.Cold] = cold;
            byType[(int)DamageType.Chaos] = chaos;
            static void AddExtra(Span<int> totals, DamageGround? g, int amount)
            {
                if (g is not null && amount > 0) totals[(int)g.Type] = ActorScale.Saturate((long)totals[(int)g.Type] + amount);
            }
            AddExtra(byType, exposure.WallPrimary, wallPrimary);
            AddExtra(byType, exposure.WallSecondary, wallSecondary);
            AddExtra(byType, exposure.Siphoning, siphoning);

            long sum = 0;
            int lastPositive = -1;
            for (int i = 0; i < 5; i++)
            {
                if (byType[i] > 0) { sum += byType[i]; lastPositive = i; }
            }
            if (sum <= 0) return;

            int lifeLost = (int)Math.Min(int.MaxValue, Math.Max(0L, (long)lifeBefore - monster.Life));
            int shieldLost = shieldBefore > 0
                ? (int)Math.Min(int.MaxValue, Math.Max(0L, (long)shieldBefore - MonsterEnergyShieldOf(monster).Current))
                : 0;
            bool killed = lifeBefore > 0 && monster.Life == 0;
            long acc = 0;
            int prevLife = 0, prevShield = 0;
            for (int i = 0; i <= lastPositive; i++)
            {
                int amt = byType[i];
                if (amt <= 0) continue;
                acc += amt;
                int nextLife = i == lastPositive ? lifeLost : (int)Math.Round(lifeLost * ((double)acc / sum));
                int nextShield = i == lastPositive ? shieldLost : (int)Math.Round(shieldLost * ((double)acc / sum));
                GameEvents.RunMonsterDamageOverTime(new MonsterDamageOverTime(
                    player, id, monster, (DamageType)i, amt,
                    nextLife - prevLife, nextShield - prevShield,
                    killed && i == lastPositive, at));
                prevLife = nextLife;
                prevShield = nextShield;
            }
        }
    }
}
