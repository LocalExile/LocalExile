using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int SiphoningBaseRadius = 30;
    internal static bool IsSiphoningTrap(string? id) =>
        id is "SiphoningTrap" or "SiphoningTrapAltX" or "SiphoningTrapAltY" or "SiphoningTrapRoyale";

    static void ThrowSiphoningTrapFromMine(Player player, PlacedSkills.Placed mine, double now, double more, WorldRecordBuilder bytes)
    {
        if (mine.TrapPayload is not { } proxy) return;
        var gem = SupportedSkill(player, mine.Skill);
        int limit = PlacedSkillLimit(player, gem, mine: false);
        if (limit == 0) return;
        var target = PlacedSpellTarget(player, mine.At, PlacedThrowMaxRange, now).Value;
        var aim = target?.Walk.Position(now) ?? mine.At;
        if (ClampPlacedThrowAim(player.Layout, mine.At, aim) is not { } at) return;
        var caster = mine.Offense?.Caster ?? CharacterPlayerStats(player);
        int Get(uint key) => GolemStat(mine.Own, key) + GolemStat(caster, key);
        double flight = PlacedFlightSeconds(false, Get);
        double land = now + flight;
        uint id = player.TakeObjectId();
        var trap = WithPlacedDistiller(mine, new PlacedSkills.Placed(id, mine.Skill, mine.Effect, at, false, land,
            land + PlacedDurationSeconds(false, Get), mine.Damage, mine.Own, 0, 0, false, 0)
        {
            TrapProtectedUntil = TrapProtectionDeadline(now, Get),
            EnemiesCanTrigger = Get(Stat.TrapsCannotBeTriggeredByEnemies) == 0,
            LandAt = land, PlacedAt = now, Landed = false, Offense = mine.Offense, Source = mine.Source,
            TriggerRadius = TrapTriggerRadius(Get), TrapRepeatChance = Get(Stat.TrapPctChanceToTriggerTwice),
            EffectDurationSeconds = mine.EffectDurationSeconds, OuterDeviceDamageMore = more,
        });
        while (player.Placed.All.Values.Count(p => !p.Mine) >= limit)
            RemovePlacedLocked(player, player.Placed.All.Values.Where(p => !p.Mine).MinBy(p => p.Id)!, bytes);
        player.Placed.All.Add(id, trap);
        player.Placed.Dirty = true;
        player.Minions.StatRevision++;
        player.RecentEvents.Record(StatConditions.PlacedTrapOrMine, now);
        var stats = PlacedObjectStats(false, flight);
        AddPlacedInvulnerableStats(caster, false, stats);
        var trapObject = new TrapMineObject(mine.At.X, mine.At.Y, false, [proxy], stats);
        bytes.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(PlacedObjectPath(false, Get)), trapObject.Blob()));
        bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
        foreach (var record in PlacedThrowRecords(player, id, mine.At, at, flight)) bytes.Presentation(id, record);
        bool detonation = CanDetonateMines(player);
        bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id,
            [new(id, mine.Skill, PlacedMinionType(false))], detonation));
        player.Placed.DetonationPublished = detonation;
    }

    public sealed partial class ProjectileSession
    {
        const ushort SiphoningDebuffRow = 1120, SiphoningRegenerationRow = 1121, SiphoningProxySkill = 0x4000;

        sealed class SiphoningLinks(PlacedSkills.Placed trap, IReadOnlyDictionary<uint, int> stats)
        {
            public readonly PlacedSkills.Placed Trap = trap;
            public readonly int Limit = Math.Max(0, stats.GetValueOrDefault(Stat.IceSiphonTrapMaxBeamTargets));
            public readonly uint[] Art = [(uint)stats.GetValueOrDefault(Stat.SkillArtVariation)];
            public readonly Dictionary<uint, SpawnedMonster> Targets = [];
            public int RegeneratingFor;

            public int Regeneration(uint perEnemy, uint withAny, int count) => count == 0 ? 0
                : ActorScale.Saturate((long)count * Trap.Own.GetValueOrDefault(perEnemy) + Trap.Own.GetValueOrDefault(withAny));
        }

        internal void StartSiphoningTrap(PlacedSkills.Placed placed, double now, double more)
        {
            if (!Active || placed.EffectDurationSeconds <= 0) return;
            var caster = placed.Offense?.Caster ?? CharacterPlayerStats(Player);
            var own = placed.Own;
            var stats = SkillAreaStats(Player, own, placed.Effect, caster);
            int Get(uint key) => stats.GetValueOrDefault(key);
            int baseRadius = SkillArea.BaseRadius(SkillsFor(Player).EffectId(placed.Effect), own.GetValueOrDefault);
            int radius = SkillArea.Radius(baseRadius, Get, spell: true);
            var links = new SiphoningLinks(placed, stats);
            if (links.Limit == 0 || radius <= 0) return;

            double dps = ColdGroundDps(Get, own.GetValueOrDefault, spell: true, mine: false, trap: true, liveSupports: true)
                * Math.Max(0, 1 + Get(Stat.IceSiphonTrapDamagePlusPct) / 100d)
                * LifetapDamageOverTimeMore(Player, now, own.GetValueOrDefault)
                * InspirationElementalDamageMore(Player, own.GetValueOrDefault(Stat.ElementalDamagePlusPctFinalPerRighteousCharge))
                * more;
            dps = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(
                new(DamageType.Cold, dps, placed.EffectDurationSeconds)).DamagePerSecond;
            stats[Stat.VirtualChillEffectPlusPct] = ActorScale.Saturate((long)Get(Stat.VirtualChillEffectPlusPct)
                + Get(Stat.IceSiphonTrapChillEffectPlusPct));
            AddDamageGround(Vector(placed.At), radius, placed.EffectDurationSeconds, DamageType.Cold, dps, Runtime.Now,
                chillStats: stats, siphoning: links, proxy: true);
            if (ServerTrace.Skills)
                Console.WriteLine($"[gateway] siphoning trap 0x{placed.Id:x} limit={links.Limit} "
                    + $"radius={radius} duration={placed.EffectDurationSeconds:0.###} dps={dps:0.###}");
        }

        static List<KeyValuePair<uint, SpawnedMonster>> SelectSiphoningTargets(GameArea area, DamageGround field, double at)
        {
            var links = field.Siphoning!;
            var trap = links.Trap;
            var owner = field.Source.Player;
            return area.MonstersNear(trap.At, field.Radius)
                .Where(entry => DamageGroundTarget(entry.Value) && !entry.Value.Asleep && !entry.Value.WorldHidden)
                .Select(entry => (Entry: entry, Position: entry.Value.Walk.Position(at)))
                .Where(target => GroundCoversPoint(field, Vector(target.Position), field.Radius)
                    && MeleeArcSight(owner, trap.At, target.Position))
                .OrderBy(target => Dist(target.Position, trap.At)).ThenBy(target => target.Entry.Key)
                .Take(links.Limit).Select(target => target.Entry).ToList();
        }

        static void ApplySiphoningTargets(GameArea area, DamageGround field, double at,
            List<KeyValuePair<uint, SpawnedMonster>> nearest)
        {
            var links = field.Siphoning!;
            var trap = links.Trap;
            double left = field.End / (double)ProjectileRuntime.QuantaPerSecond - at;
            if (left > 0)
            {
                foreach (var (id, old) in links.Targets)
                    if (!nearest.Any(target => target.Key == id && ReferenceEquals(target.Value, old)))
                        area.Buffs.Clear(id, SiphoningDebuffRow, trap.Id);
                foreach (var (id, monster) in nearest)
                {
                    if (links.Targets.TryGetValue(id, out var old) && ReferenceEquals(old, monster)) continue;
                    area.Buffs.Keep(id, new(SiphoningDebuffRow, trap.Id, SiphoningProxySkill,
                        Values: [(uint)trap.At.X, (uint)trap.At.Y,
                            (uint)Math.Clamp(field.Dps * 60, 0, uint.MaxValue), 0, 0],
                        U68: Buff.Seconds(left), List: links.Art));
                }
                links.Targets.Clear();
                foreach (var (id, monster) in nearest) links.Targets[id] = monster;
                SetSiphoningRegeneration(area, field, nearest.Count, left);
            }
        }

        static void SetSiphoningRegeneration(GameArea area, DamageGround field, int targets, double left)
        {
            var links = field.Siphoning!;
            var owner = field.Source.Player;
            var trap = links.Trap;
            int life = links.Regeneration(Stat.SkillLifeRegenerationPerMinutePerAffectedEnemy,
                Stat.SkillLifeRegenerationPerMinuteWithAtLeast1AffectedEnemy, targets);
            int mana = links.Regeneration(Stat.SkillManaRegenerationPerMinutePerAffectedEnemy,
                Stat.SkillManaRegenerationPerMinuteWithAtLeast1AffectedEnemy, targets);
            int taken = ActorScale.Saturate((long)trap.Own.GetValueOrDefault(Stat.IceSiphonTrapDamageTakenPlusPctPerBeam) * targets);
            if (life == 0 && mana == 0 && taken == 0) targets = 0;
            if (targets == links.RegeneratingFor) return;
            links.RegeneratingFor = targets;
            if (targets == 0)
            {
                area.RemoveStatBuff(new(owner.Id), links);
                area.Buffs.Clear(owner.Id, SiphoningRegenerationRow, trap.Id);
                return;
            }
            area.SetStatBuff(new(owner.Id), links, new Dictionary<uint, int>
            {
                [Stat.BaseLifeRegenerationRatePerMinute] = life,
                [Stat.BaseManaRegenerationRatePerMinute] = mana,
                [Stat.BaseDamageTakenPlusPct] = taken,
            });
            area.Buffs.Keep(owner.Id, new(SiphoningRegenerationRow, trap.Id, SiphoningProxySkill,
                Values: [(uint)trap.At.X, (uint)trap.At.Y, unchecked((uint)life), unchecked((uint)taken), unchecked((uint)mana), 0],
                U68: Buff.Seconds(left), List: links.Art, KeepInstance: true));
        }

        static void RemoveSiphoningLinks(GameArea area, DamageGround field)
        {
            if (field.Siphoning is not { } links) return;
            SetSiphoningRegeneration(area, field, 0, 0);
            foreach (uint id in links.Targets.Keys) area.Buffs.Clear(id, SiphoningDebuffRow, links.Trap.Id);
            links.Targets.Clear();
        }
    }
}
