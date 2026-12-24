using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryBladestorm = 10629;
    internal const int BladestormRadius = 20;
    internal const string BloodBladestormArt = "Metadata/Effects/Spells/blood_sand_storm/storm_BLOOD.ao";

    internal static bool IsBladestorm(string? effect) =>
        effect is "Bladestorm" or "BladestormAltX" or "BladestormAltY" or "BladestormRoyale";

    static void CreateBladestormLocked(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem admitted,
        AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical, (int X, int Y) at, (int X, int Y) aim,
        double interval, ushort sequence, double now, double radiusMore, double damageMore, RuthlessUse ruthless,
        bool? cryExerted, int? rallyingDamage, int otherWarcries, SkillCriticalRoll critical, uint? proxyId = null)
    {
        var stats = CharacterPlayerStats(player);
        int Own(uint key) => admitted.Stats.GetValueOrDefault(key);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault, Own,
            DurationKinds(player, gem.Effect));
        int limit = Own(Stat.BladestormMaximumNumberOfStormsAllowed);
        if (duration <= 0 || limit <= 0) return;
        var area = SkillAreaStats(player, admitted.Stats, gem.Effect, stats);
        int radius = (int)Math.Round(SkillArea.Radius(BladestormRadius, key => area.GetValueOrDefault(key), spell: false) * radiusMore);
        bool sand = player.Stance == StanceCatalog.SandSelection;
        int alternate = Own(Stat.BladestormCreateAlternateStanceStormPctChance);
        if (alternate > 0 && RandomRolls.Chance(alternate, 100, AreaRng(player))) sand = !sand;
        var stormStats = admitted.Stats;
        if (!sand)
            stormStats = new Dictionary<uint, int>(stormStats) { [Stat.BleedOnHitWithAttacksPct] = 100 };
        double more = Math.Max(0, 1 + Own(Stat.BladestormStormDamagePlusPctFinal) / 100d) * damageMore;
        var attack = CaptureExertedAreaAttack(player, gem.Id, admitted with { Stats = stormStats }, hand, weapon, offCritical,
            more, more, sand ? "sand storm" : "blood storm", cryExerted == true, otherWarcries, rallyingDamage, critical);
        if (proxyId is uint actor) attack = attack with { ProxyActor = (actor, at), MirageProxy = true };
        var session = ProjectilesFor(player);
        session.PlaceBladestorm(gem, attack, at, aim, sand, limit, radius, sequence, now, interval, duration, ruthless,
            cryExerted, rallyingDamage, Own(Stat.BladestormMovementSpeedPlusPctWhileInSandstorm), sand ? BlindEffectLess(stats) : 0,
            otherWarcries, Own(Stat.BladestormSandstormMovementSpeedPlusPct));
    }

    static (bool Blood, int MoveIncreased) BladestormBonuses(Player player)
    {
        var bonuses = player.ProjectileRuntime is ProjectileSession projectiles ? projectiles.BladestormOwnerBonuses : default;
        SkillDynamic.Record(SkillDynamicKey.Bladestorm, BladestormToken(bonuses));
        return bonuses;
    }

    internal static long BladestormToken(Player player) =>
        player.ProjectileRuntime is ProjectileSession projectiles ? BladestormToken(projectiles.BladestormOwnerBonuses) : 0;

    static long BladestormToken((bool Blood, int MoveIncreased) bonuses) =>
        (bonuses.Blood ? 1L : 0) | ((long)bonuses.MoveIncreased << 1);

    static readonly RuleTable<SpawnedMonster, SandstormBlind> SandstormBlinds = new();

    sealed class SandstormBlind
    {
        readonly Lock gate = new();
        readonly Dictionary<object, int> sources = [];
        int less;

        public int Less => Volatile.Read(ref less);

        public void Set(object source, int value)
        {
            lock (gate)
            {
                if (value > 0) sources[source] = value;
                else sources.Remove(source);
                int strongest = 0;
                foreach (int active in sources.Values) strongest = Math.Max(strongest, active);
                Volatile.Write(ref less, strongest);
            }
        }
    }

    static int SandstormBlindLess(SpawnedMonster monster) =>
        SandstormBlinds.TryGetValue(monster, out var blind) ? blind.Less : 0;

    static void SetMonsterAreaBlind(GameArea area, Player player, SpawnedMonster enemy, object source, int less, ushort tag,
        ushort row = FlaskGrounds.BlindedBuffRow)
    {
        if (less > 0) SandstormBlinds.GetOrCreateValue(enemy).Set(source, less);
        else if (SandstormBlinds.TryGetValue(enemy, out var blind)) blind.Set(source, 0);

        uint id = enemy.ObjectId;
        if (!area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, enemy)) return;
        uint owner = player.Id;
        if (ReferenceEquals(player.Area, area)) RecordAreaBlind(player, enemy, source, less > 0, area.Time);
        if (less > 0) area.Buffs.Set(id, new(row, owner, Tag: tag));
        else area.Buffs.Clear(id, row, owner, tag: tag);
        enemy.PresentationChanged?.Invoke();
    }

    public sealed partial class ProjectileSession
    {
        sealed record Bladestorm(Visual Visual, ProjectileVector Origin, ProjectileVector Destination, long Start,
            long TravelTime, long Expires, int Radius, bool Sand, int OwnerBonus, int BlindLess, int Effect, uint? ProxyId)
        {
            public (int X, int Y) Position(long at)
            {
                double progress = TravelTime > 0 ? Math.Clamp((at - Start) / (double)TravelTime, 0, 1) : 0;
                var position = Origin + (Destination - Origin) * progress;
                return ((int)Math.Round(position.X), (int)Math.Round(position.Y));
            }
        }

        List<Bladestorm>? bladestorms;
        internal (bool Blood, int MoveIncreased) BladestormOwnerBonuses { get; private set; }
        GameArea? sandBlindArea;
        Dictionary<SpawnedMonster, int>? stormBlind, sandTargets;
        long nextSandBlindUpdate;
        internal bool HasBladestormBlind => stormBlind is { Count: > 0 };

        internal void PlaceBladestorm(
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, RetainedAreaAttack attack,
            (int X, int Y) origin, (int X, int Y) aim, bool sand, int limit, int radius, ushort sequence, double now,
            double interval, double duration, RuthlessUse ruthless, bool? cryExerted, int? rallyingDamage, int moveIncreased,
            int blindLess, int otherWarcries = 0, int sandstormSpeedPct = 0)
        {
            bladestorms ??= [];
            uint? proxyId = attack.ProxyActor?.Id;
            while (bladestorms.Count(s => s.ProxyId == proxyId) >= limit)
                RemoveBladestorm(bladestorms.First(s => s.ProxyId == proxyId));
            // The Sand storm actors in MonsterVarieties move at 16 cells per second.
            double sandPace = 16 * Math.Max(0, 1 + sandstormSpeedPct / 100d);
            var destination = origin;
            if (sand && aim != origin && sandPace > 0)
            {
                var ray = (Vector(aim) - Vector(origin)).Unit * (duration * sandPace);
                var end = (origin.X + (int)Math.Round(ray.X), origin.Y + (int)Math.Round(ray.Y));
                var layout = Player.Layout;
                foreach (var cell in ClientPathfinder.Line(origin, end))
                {
                    if (cell.X < 0 || cell.Y < 0 || cell.X >= layout.GridW || cell.Y >= layout.GridH
                        || !layout.WalkableFor(cell.X, cell.Y, 0) || Player.Barrier.Contains(cell)) break;
                    destination = cell;
                }
            }
            var visual = new Visual(Player.TakeObjectId(), default);
            long start = Math.Max(Runtime.Now, ProjectileRuntime.Time(now));
            long expires = start + ProjectileRuntime.Time(duration);
            long travelTime = sandPace > 0 && destination != origin ? ProjectileRuntime.Time(Dist(origin, destination) / sandPace) : 0;
            var storm = new Bladestorm(visual, Vector(origin), Vector(destination), start, travelTime, expires,
                radius, sand, moveIncreased, blindLess, gem.Effect, proxyId);
            bladestorms.Add(storm);
            if (sand) nextSandBlindUpdate = 0;
            const string sandArt = "Metadata/Effects/Spells/blood_sand_storm/storm_SAND.ao";
            var effect = new EffectObject(origin.X, origin.Y, sand ? sandArt : BloodBladestormArt)
                { Flags0 = EffectObject.FixedRotation, Scale = radius / (float)BladestormRadius };
            Player.TrackProjectileObject(visual.Id);
            Create(visual.Id, () =>
            {
                if (visual.Ended) return null;
                visual.Created = true;
                return InstanceEntities.CreateObject(visual.Id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true);
            if (travelTime > 0)
                WorldRecords(visual.Id, () => visual.Created && !visual.Ended
                    ? [InstanceProtocol.MoveTo(visual.Id, destination.X, destination.Y,
                        (float)(travelTime / (double)ProjectileRuntime.QuantaPerSecond), InstanceProtocol.FollowTerrain)]
                    : null);

            Runtime.Schedule(expires, () => RemoveBladestorm(storm));
            double attackProgress = 0;
            long lastStep = start;
            SchedulePulse(start + ProjectileRuntime.TickQuanta);

            bool Current() => Active && !visual.Ended && Player.PlayerLife != 0;

            void SchedulePulse(long when)
            {
                if (when >= storm.Expires || radius <= 0) return;
                ScheduleContact(when, Current, () =>
                {
                    double liveInterval = WeaponStormAttackSeconds(Player, gem.Id, attack.Hand, attack.Gem);
                    if (!double.IsFinite(liveInterval) || liveInterval <= 0) liveInterval = interval * PlayerActionFactor(Player);
                    attackProgress += (when - lastStep) / (double)Math.Max(1, ProjectileRuntime.Time(liveInterval));
                    lastStep = when;
                    SchedulePulse(when + ProjectileRuntime.TickQuanta);
                    if (attackProgress < 1) return;
                    attackProgress -= 1;
                    var centre = storm.Position(when);
                    var pulseAttack = attack with { Weapon = HandWeapon(Player, attack.Hand) };
                    if (attack.Gem.BladestormBaseBleedMore is int baseMore)
                    {
                        int stanceMore = Player.Stance == StanceCatalog.SandSelection ? 0
                            : attack.Gem.Stats.GetValueOrDefault(Stat.ActiveSkillBleedingDamagePlusPctFinalInBloodStance);
                        var liveStats = new Dictionary<uint, int>(attack.Gem.Stats)
                        {
                            [Stat.ActiveSkillBleedingDamagePlusPctFinal] =
                                ActorScale.Saturate((100L + baseMore) * (100L + stanceMore) / 100 - 100),
                        };
                        pulseAttack = pulseAttack with { Gem = attack.Gem with { Stats = liveStats } };
                    }
                    var hit = AreaSkillHitStrike(Player, gem.Id, gem, centre, centre, immediate: true, sequence,
                        actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0,
                        criticalRoll: CaptureSkillCriticalRoll(Player, gem.Id), channelGeneration: null, targetId: 0,
                        repeat: 0, radiusOverride: radius, once: null, repeatDelay: 0, radiusMore: 1, sacrifice: null,
                        swingAt: null, triggeredCurrent: Current, discharge: null, strikeIndex: 0, firstContactAt: null,
                        ruthlessUse: ruthless, priorTargets: null, scaledBlastChaos: 0, singleStrikeTarget: null,
                        onHit: null, scheduledSession: this, cryExerted, prepaidRawExtra: 0, baseChaos: 0, hammer: null,
                        retainedAttack: pulseAttack, rallyingDamage: rallyingDamage, extraOtherWarcries: otherWarcries);
                    if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Bladestorm hit must not yield.");
                    hit.GetAwaiter().GetResult();
                });
            }
        }

        void ReconcileBladestorms()
        {
            if (bladestorms is null) return;
            if (Player.PlayerLife == 0)
                while (bladestorms.Count > 0) RemoveBladestorm(bladestorms[^1]);
            if (bladestorms.Count == 0)
            {
                PublishBladestormBonuses(default);
                ClearBladestormBlind();
                bladestorms = null;
                return;
            }

            long at = Runtime.Now;
            double seconds = at / (double)ProjectileRuntime.QuantaPerSecond;
            var ownerAt = Player.Walk.Position(seconds);
            int moveIncreased = 0;
            bool blood = false, hasSand = false;
            foreach (var storm in bladestorms)
            {
                hasSand |= storm.Sand;
                if (storm.ProxyId is not null || Dist(ownerAt, storm.Position(at)) > storm.Radius) continue;
                if (storm.Sand) moveIncreased = Math.Max(moveIncreased, storm.OwnerBonus);
                else blood = true;
            }
            PublishBladestormBonuses((blood, moveIncreased));
            if (!hasSand)
            {
                ClearBladestormBlind();
                return;
            }
            if (at < nextSandBlindUpdate) return;
            nextSandBlindUpdate = at + ProjectileRuntime.Time(.1);
            var area = Player.Area;
            var next = sandTargets ??= new(ReferenceEqualityComparer.Instance);
            next.Clear();
            foreach (var storm in bladestorms)
            {
                if (storm.BlindLess <= 0 || storm.Radius <= 0) continue;
                var centre = storm.Position(at);
                foreach (var (_, enemy) in area.MonstersNear(centre, storm.Radius))
                    if (enemy is { Hostile: true, Life: > 0, Dead: false }
                        && enemy.Mods.Effects[Stat.CannotBeBlinded] == 0
                        && Dist(enemy.Walk.Position(seconds), centre) <= storm.Radius)
                        next[enemy] = Math.Max(next.GetValueOrDefault(enemy), storm.BlindLess);
            }

            var prior = stormBlind ??= new(ReferenceEqualityComparer.Instance);
            bool sameArea = ReferenceEquals(sandBlindArea, area);
            foreach (var enemy in prior.Keys)
                if (!sameArea || !next.ContainsKey(enemy)) SetStormBlind(sandBlindArea!, enemy, 0);
            foreach (var (enemy, less) in next)
                if (!sameArea || prior.GetValueOrDefault(enemy) != less) SetStormBlind(area, enemy, less);
            sandBlindArea = area;
            (stormBlind, sandTargets) = (next, prior);
            prior.Clear();
        }

        void SetStormBlind(GameArea area, SpawnedMonster enemy, int less, object? source = null,
            ushort row = FlaskGrounds.BlindedBuffRow, ushort tag = (ushort)BuffTag.BladestormBlind)
            => SetMonsterAreaBlind(area, Player, enemy, source ?? this, less, tag, row);

        void ClearBladestormBlind()
        {
            if (stormBlind is not { Count: > 0 } prior) return;
            foreach (var enemy in prior.Keys) SetStormBlind(sandBlindArea!, enemy, 0);
            prior.Clear();
            sandBlindArea = null;
        }

        void PublishBladestormBonuses((bool Blood, int MoveIncreased) next)
        {
            if (next == BladestormOwnerBonuses) return;
            var previous = BladestormOwnerBonuses;
            BladestormOwnerBonuses = next;
            SkillDynamic.MarkChanged(Player, SkillDynamicKey.Bladestorm);
            ChangeBuff(1306, previous.MoveIncreased > 0, next.MoveIncreased > 0);
            ChangeBuff(1307, previous.Blood, next.Blood);
            MarkPlayerStats(Player, PlayerStatStep.AttackSpeed);
            if (previous.MoveIncreased != next.MoveIncreased && CurrentGameRules && !Player.Closed && !Player.LeavingArea)
                RecomputePoolsAndSpeed(Player);

            void ChangeBuff(ushort row, bool old, bool current)
            {
                if (old == current) return;
                if (current) Player.Area.Buffs.Set(Player.Id, new(row, Player.Id));
                else Player.Area.Buffs.Clear(Player.Id, row, Player.Id);
            }
        }

        internal void ReconcileStormWeapons()
        {
            if (bladestorms is { } blades)
                foreach (var storm in blades.Where(s => WeaponRestricted(Player, s.Effect) is not null).ToArray())
                    RemoveBladestorm(storm);
            if (rageVortices is { } vortices)
                foreach (var storm in vortices.Where(s => WeaponRestricted(Player, s.Effect) is not null).ToArray())
                    RemoveRageVortex(storm);
        }

        void ClearBladestorms()
        {
            if (bladestorms is { } active)
            {
                foreach (var storm in active)
                {
                    storm.Visual.Ended = true;
                    RetireSkillEffectObject(storm.Visual.Id);
                }
                bladestorms = null;
            }
            ClearBladestormBlind();
            PublishBladestormBonuses(default);
        }

        void RemoveBladestorm(Bladestorm storm)
        {
            var visual = storm.Visual;
            if (visual.Ended) return;
            visual.Ended = true;
            bladestorms?.Remove(storm);
            WorldRecords(visual.Id, () =>
            {
                Player.UntrackProjectileObject(visual.Id);
                return visual.Created ? [InstanceProtocol.RemoveObject(visual.Id)] : null;
            }, remove: true);
        }
    }
}
