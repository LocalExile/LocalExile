using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string VaalAncestralWarchiefEffect = "VaalAncestralWarchief";
    internal const int MercenaryVaalWarchiefEffect = 9584;

    const ushort VaalWarchiefBuff = 673; // slam_ancestor_totem_melee_damage
    sealed record VaalWarchiefBuffState(int Bonus);
    static readonly RuleTable<Player, VaalWarchiefBuffState> SentVaalWarchiefBuff = new();

    static int VaalWarchiefActivationRange(Player player, TotemState.Totem totem) =>
        TotemSources.TryGetValue(totem, out var source)
            && SkillsFor(player).EffectId(totem.Effect) == VaalAncestralWarchiefEffect
            ? ResolveAncestorTotemActivationRange(source.Skill.Stats) : 0;

    static bool VaalWarchiefInRange(Player player, TotemState.Totem totem, double now) =>
        VaalWarchiefActivationRange(player, totem) is > 0 and var range
            && Dist(totem.At, player.Walk.Position(now)) <= range;

    static int VaalWarchiefMeleeBonus(Player player, double now)
    {
        if (player.PlayerLife == 0) return 0;
        int best = 0;
        foreach (var totem in player.Totems.All)
        {
            if (!totem.Alive(now) || !InZone(player, player.Id, TotemAuraZones, totem.Id, player.Id)
                || VaalWarchiefActivationRange(player, totem) == 0 || !TotemSources.TryGetValue(totem, out var source)) continue;
            best = Math.Max(best, GolemStat(source.Skill.Stats, Stat.SlamAncestorTotemGrantOwnerMeleeDamagePlusPctFinal));
            StatsChangeIn(totem.Until - now);
        }
        return best;
    }

    static void SyncVaalWarchiefBuff(Player player, double now, WorldRecordBuilder bytes)
    {
        int bonus = VaalWarchiefMeleeBonus(player, now);
        if (SentVaalWarchiefBuff.TryGetValue(player, out var sent) && sent.Bonus == bonus) return;
        if (bonus > 0)
        {
            SentVaalWarchiefBuff.AddOrUpdate(player, new(bonus));
            player.Area.Buffs.Set(player.Id, BuffRows.Spec(VaalWarchiefBuff, player.Id,
                new Dictionary<uint, int> { [Stat.SlamAncestorTotemGrantedMeleeDamagePlusPctFinal] = bonus }));
        }
        else
        {
            bool wasSent = SentVaalWarchiefBuff.Remove(player);
            if (!wasSent && !player.Area.Buffs.Has(player.Id, VaalWarchiefBuff, player.Id)) return;
            player.Area.Buffs.Clear(player.Id, VaalWarchiefBuff, player.Id);
        }
        MarkPlayerStats(player, PlayerStatStep.TotemAura);
        bytes.World(player.Id, PlayerStatsOffFrames(player));
    }

    static GameServer.Core.World.DamagePacket WithVaalWarchiefBuff(GameServer.Core.World.DamagePacket hit, Func<uint, int> get)
    {
        int bonus = get(Stat.SlamAncestorTotemGrantedMeleeDamagePlusPctFinal);
        return bonus == 0 ? hit : hit.Scale(1 + bonus / 100d);
    }

    static void ReleaseVaalWarchiefSlam(Player player, ProjectileSession session, TotemState.Totem totem,
        (int X, int Y) aim, ushort sequence)
    {
        double now = ProjectileWorldTime(player);
        if (!VaalWarchiefInRange(player, totem, now)) return;
        var skill = SupportedSkill(player, totem.SkillId);
        int radius = SkillRadius(player, skill.Stats, spell: false, totem.Effect);
        var from = totem.At;
        var direction = GroundSlamWave.Direction(from, aim);
        // The exported stats give the attack's area and target range. Use the strike radius
        // as the leap threshold and the ordinary slam's cone to approximate the cascade.
        double reach = WarchiefCascadeReach(radius, TotemTargetRange(player, totem.SkillId));
        if (Dist(from, aim) > radius)
        {
            var landing = WarchiefLanding(aim, direction, totem.BodySize);
            if (player.Layout.WalkableFor(landing.X, landing.Y, totem.BodySize) && !player.Barrier.Contains(landing))
            {
                totem.Relocate(landing);
                player.SetObjectBlocker(totem.Id, landing.X, landing.Y, totem.BodySize, true, null, blocksPlayer: false);
                PresentNearby(player);
                session.World(totem.Id, InstanceProtocol.Teleport(totem.Id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ));
            }
        }

        var centre = totem.At;
        double angle = GroundSlamWave.HalfAngle(skill.Stats.GetValueOrDefault);
        TotemNovaLocked(player, session, totem, centre, reach, sequence, covers: at =>
            WarchiefCascadeCovers(centre, at, direction, radius, angle, reach));
    }

    static double WarchiefCascadeReach(double radius, double range) =>
        Math.Max(radius, Math.Min(range, GroundSlamWave.Length((int)Math.Round(radius))));

    static (int X, int Y) WarchiefLanding((int X, int Y) aim, (double X, double Y) direction, int bodySize)
    {
        int clearance = Math.Max(2, bodySize + 2);
        return ((int)Math.Round(aim.X - direction.X * clearance), (int)Math.Round(aim.Y - direction.Y * clearance));
    }

    static bool WarchiefCascadeCovers((int X, int Y) centre, (int X, int Y) at, (double X, double Y) direction,
        double radius, double angle, double reach) =>
        Dist(centre, at) <= radius || GroundSlamWave.Covers(direction, centre, at, angle, reach);

    static async Task RunMercenaryWarchiefSlam(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds, (int X, int Y) aim)
    {
        double release = StanceContact(player, monster, attack, sequence) ?? .5;
        if (!await WaitMonsterActionTime(player, id, monster, action, startedAt + seconds * release)) return;

        var centre = monster.Walk.Position(AreaTime(player));
        var direction = GroundSlamWave.Direction(centre, aim);
        double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
        double reach = WarchiefCascadeReach(radius, attack.Range);
        if (Dist(centre, aim) > radius && monster.Variety is { } variety)
        {
            int bodySize = Math.Clamp(variety.ObjectSize - 1, -1, 127);
            var landing = WarchiefLanding(aim, direction, bodySize);
            if (player.Layout.WalkableFor(landing.X, landing.Y, bodySize) && !player.Barrier.Contains(landing))
            {
                if (!await SendMonsterAction(player, id, monster, action, () =>
                {
                    monster.Walk.Teleport(landing.X, landing.Y, AreaTime(player));
                    return InstanceProtocol.Teleport(id, landing.X, landing.Y);
                })) return;
                centre = landing;
            }
        }
        var stats = NativeMonsterSkillStats(SkillsFor(player), MercenaryVaalWarchiefEffect, monster.Level);
        double angle = GroundSlamWave.HalfAngle(key => NativeMonsterStat(stats, key));
        await MonsterAreaHit(player, id, monster, attack, action, centre, reach, sequence, reaveFrom: null,
            coverage: at => WarchiefCascadeCovers(centre, at, direction, radius, angle, reach));
    }

    static bool EarthbreakerInRange(Player player, TotemState.Totem totem, double now)
    {
        var skill = SupportedSkill(player, totem.SkillId);
        int range = ResolveAncestorTotemActivationRange(skill.Stats);
        return range <= 0 || Dist(totem.At, player.Walk.Position(now)) <= range;
    }

    sealed class EarthbreakerFissure { public bool Pending; }
    static readonly RuleTable<TotemState.Totem, EarthbreakerFissure> EarthbreakerFissures = new();

    static void ReleaseEarthbreakerSlam(Player player, ProjectileSession session, TotemState.Totem totem,
        (int X, int Y) aim, uint targetId, ushort sequence)
    {
        double now = ProjectileWorldTime(player);
        if (!EarthbreakerInRange(player, totem, now)) return;
        var skill = SupportedSkill(player, totem.SkillId);
        int radius = Math.Max(14, SkillRadius(player, skill.Stats, spell: false, totem.Effect));
        var origin = totem.At;
        var lifetime = CombatLifetime;
        bool Current() => ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem);
        if (SkillsFor(player).ActionHash(totem.Effect) == GroundSlamWave.Action)
        {
            var direction = GroundSlamWave.Direction(origin, aim);
            double reach = GroundSlamWave.Length(radius, skill.Stats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus));
            double angle = GroundSlamWave.HalfAngle(skill.Stats.GetValueOrDefault);
            var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
            foreach (var target in player.Area.MonstersNear(origin, reach))
            {
                var at = target.Value.Walk.Position(now);
                if (!TotemTargetable(target.Value) || !MonsterFlight.IsMeleeReachable(target.Value)
                    || !GroundSlamWave.Covers(direction, origin, at, angle, reach)) continue;
                double distance = Dist(origin, at);
                double scale = GroundSlamWave.CloseHitMultiplier(distance, reach,
                    skill.Stats.GetValueOrDefault(Stat.GroundslamDamageToCloseTargetsPlusPctFinal));
                session.ScheduleContact(ProjectileRuntime.Time(now + GroundSlamWave.AdvanceSeconds(distance)), Current,
                    () => TotemNovaLocked(player, session, totem, origin, reach, sequence, damageMore: scale,
                        covers: cell => GroundSlamWave.Covers(direction, origin, cell, angle, reach),
                        targetFilter: (id, _) => player.Area.Monsters.TryGetValue(id, out var live) && ReferenceEquals(live, target.Value),
                        sharedCritical: critical, ailmentDamageMore: 1, selected: [target]));
            }
            return;
        }
        string? effect = SkillsFor(player).EffectId(totem.Effect);
        if (effect == "VolcanicFissure")
        {
            ReleaseEarthbreakerFissure(player, session, totem, skill, aim, radius, now, sequence, Current);
            return;
        }
        if (IsConsecratedPath(effect))
        {
            double attackMore = 1;
            if (effect == "ConsecratedPathAltX")
            {
                int charges = EffectiveEnduranceCharges(player);
                int areaPerCharge = skill.Stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectPlusPctFinalPerEnduranceCharge);
                int damagePerCharge = skill.Stats.GetValueOrDefault(Stat.ActiveSkillAttackDamagePlusPctFinalPerEnduranceCharge);
                radius = (int)Math.Round(radius * SkillArea.RadiusMultiplier(ActorScale.Saturate((long)areaPerCharge * charges)));
                attackMore = Math.Max(0, 1 + damagePerCharge * (double)charges / 100);
            }
            const uint travel = Stat.HolyPathTeleportRangePlusPct;
            int increased = ActorScale.Saturate((long)skill.Stats.GetValueOrDefault(travel)
                + CharacterPlayerStats(player).GetValueOrDefault(travel));
            var path = PlanConsecratedPath(player, origin, aim, targetId, radius, increased, now, totem.BodySize);
            if (path.Landing != origin)
            {
                totem.Relocate(path.Landing);
                player.SetObjectBlocker(totem.Id, path.Landing.X, path.Landing.Y, totem.BodySize, true, null, blocksPlayer: false);
                session.World(totem.Id, InstanceProtocol.Teleport(totem.Id, path.Landing.X, path.Landing.Y));
            }
            CreateConsecratedPathGroundLocked(player, path.Impact, skill.Stats, now);
            TotemNovaLocked(player, session, totem, path.Impact, radius, sequence, damageMore: attackMore, ailmentDamageMore: 1);
            return;
        }
        double targetRange = TotemTargetRange(player, totem.SkillId);
        bool earthquake = skill.Stats.GetValueOrDefault(Stat.IsPlayerEarthquake) != 0;
        var centre = earthquake || Dist(origin, aim) > targetRange ? origin : aim;
        var roll = CaptureSkillCriticalRoll(player, totem.SkillId);
        TotemNovaLocked(player, session, totem, centre, radius, sequence, sharedCritical: roll, ailmentDamageMore: 1);
        if (!earthquake) return;
        var fissure = EarthbreakerFissures.GetOrCreateValue(totem);
        if (fissure.Pending) return;
        fissure.Pending = true;
        var aftershock = EarthquakeAftershock(player, skill);
        session.ScheduleContact(ProjectileRuntime.Time(now + aftershock.Seconds), () => true, () =>
        {
            fissure.Pending = false;
            if (Current())
                TotemNovaLocked(player, session, totem, centre, aftershock.Radius, sequence, damageMore: aftershock.HitMore,
                    sharedCritical: roll, ailmentDamageMore: aftershock.AilmentMore);
        });
    }

    static void ReleaseEarthbreakerFissure(Player player, ProjectileSession session, TotemState.Totem totem,
        SupportedGem skill, (int X, int Y) aim, int radius, double now, ushort sequence, Func<bool> current)
    {
        var gem = GemSkillEffects(player).First(g => g.Id == totem.SkillId);
        var from = totem.At;
        var end = VolcanicFissureSweep.End(player.Layout, from, aim, radius);
        var origin = ProjectileSession.Vector(from);
        var path = ProjectileSession.Vector(end) - origin;
        var direction = path.Unit;
        double step = GroundSlamWave.CellsPerSecond * FrameMs / 1000d;
        var struck = new HashSet<uint>();
        var roll = CaptureSkillCriticalRoll(player, totem.SkillId);

        Sweep(0);
        ScheduleFissureEruption(player, session, totem.SkillId, gem, from, end, now, player.ProjectileEpoch, roll,
            sequence, repeat: 0, more: 1, cryExerted: false, seismicExerted: false, radiusMore: 1,
            rallyingDamage: null, totem: totem, current: current);

        void Sweep(double start)
        {
            double next = Math.Min(path.Length, start + step);
            session.ScheduleContact(ProjectileRuntime.Time(now + GroundSlamWave.AdvanceSeconds(next)), current, () =>
            {
                double contactAt = ProjectileWorldTime(player);
                var middle = origin + direction * ((start + next) / 2);
                foreach (var entry in player.Area.MonstersNear((middle.X, middle.Y), radius + (next - start) / 2))
                {
                    var target = entry.Value;
                    if (!TotemTargetable(target) || target.WorldHidden || struck.Contains(entry.Key)) continue;
                    var at = target.Walk.Position(contactAt);
                    if (!double.IsFinite(VolcanicFissureSweep.ContactDistance(origin, direction, start, next, at, radius))) continue;
                    struck.Add(entry.Key);
                    TotemNovaLocked(player, session, totem, end, radius, sequence, sharedCritical: roll,
                        capturedGem: skill, selected: [entry]);
                }
                if (next < path.Length) Sweep(next);
            });
        }
    }
}
